using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace DspLayoutPlanner
{
    internal sealed class FactoryPowerSite
    {
        internal BuildPreview[] Production;
        internal Vector3 Center, Stand;
        internal float Reach, Walk;
        internal int Product, Turn, Transfers;
        internal int Grid;
        internal List<PowerSimulation.Margin> Margins;
        internal SurfaceOutlet[] DistrictStock;
        internal bool RecurringLoad;
        internal bool Requote;
        internal sealed class Probes
        {
            private int remaining=8;
            private readonly HashSet<string> visited=new HashSet<string>();
            private static string Footprint(FactoryPowerSite site)
            {
                return site.Grid+"/"+site.Product+"/"+site.Turn+"/"+site.Center.ToString("F4")+"/"+
                    string.Join(";",site.Production.Select(p=>p.item.ID+":"+p.recipeId+":"+p.lpos.ToString("F4")+
                        ":"+p.lpos2.ToString("F4")+":"+p.lrot.ToString("F4")).OrderBy(key=>key));
            }
            internal IEnumerable<FactoryPowerSite> Take(List<FactoryPowerSite> tight,List<FactoryPowerSite> large,int limit)
            {
                if (remaining==0) yield break;
                var pool=tight.Concat(large).GroupBy(Footprint).Where(g=>!visited.Contains(g.Key))
                    .Select(g=>g.First()).ToList();
                var selected=Dispersed(pool,Math.Min(remaining,limit)).ToArray();
                if (limit==4 && selected.Length>0 && !selected.Any(tight.Contains))
                {
                    var local=pool.FirstOrDefault(tight.Contains);
                    if (local!=null) selected[0]=local;
                }
                foreach (var site in selected)
                {
                    visited.Add(Footprint(site));
                    --remaining;
                    yield return site;
                }
            }
        }

        internal static IEnumerable<FactoryPowerSite> Dispersed(List<FactoryPowerSite> candidates,int budget)
        {
            var sorted=candidates.OrderBy(s=>s.Margins==null ? 0 :
                s.Margins.Where(m=>m.Fundable).Select(m=>m.LiveGap).DefaultIfEmpty(long.MaxValue).Min())
                .ThenBy(s=>s.Transfers).ThenBy(s=>s.Production.Length).ThenBy(s=>s.Walk).ToArray();
            var points=sorted.Select(s=>new PowerSimulation.Point(s.Center.x,s.Center.y,s.Center.z)).ToArray();
            return PowerSimulation.DiverseSites(points,budget).Select(i=>sorted[i]);
        }
    }

    internal sealed class DistrictRowRequired : ProductionSiteUnavailable
    {
        internal readonly FactoryPowerSite Site;
        internal readonly PowerOffer Row;
        internal DistrictRowRequired(FactoryPowerSite site,PowerOffer row) : base("연결 전력망의 연료 발전 설비를 먼저 증설합니다.")
        { Site=site; Row=row; }
    }

    internal sealed class StagedPowerRequired : ProductionSiteUnavailable
    {
        internal readonly FactoryPowerSite Site;
        internal readonly BuildPreview[] Power;
        internal StagedPowerRequired(FactoryPowerSite site, BuildPreview[] power) : base("공장 가동 전력망을 먼저 증설합니다.")
        { Site=site; Power=power; }
    }

    internal sealed partial class SurfacePower
    {
        private readonly HashSet<int> surveyedRows=new HashSet<int>();
        internal void RequireDistrict(FactoryPowerSite site)
        {
            if (!Scoped || site.Margins==null || site.DistrictStock==null) return;
            foreach (var bill in site.Margins.Where(m=>m.Fundable).OrderByDescending(m=>m.Draw))
            {
                if (bill.Grids.All(surveyedRows.Contains)) continue;
                surveyedRows.UnionWith(bill.Grids);
                var current=new SurfacePower(planet,GameMain.history) { Phase=Phase, RouteFuelRow=site.RecurringLoad };
                var row=current.QuoteComponent(AutomationActor.Current,site.DistrictStock,bill,site.Production);
                if (row==null || !Phase.Claim()) continue;
                site.Grid=current.TargetGrid;
                site.Requote=true;
                Debug.Log("DSP Layout Planner site search: dense tick="+GameMain.gameTick+" grid="+site.Grid+
                    " work="+bill.Draw+" item="+row.Parts.First(p=>p.desc.isPowerGen).item.ID+
                    " plants="+row.Parts.Count(p=>p.desc.isPowerGen)+" load="+site.Product+" component="+bill);
                throw new DistrictRowRequired(site,row);
            }
        }
        internal bool CanStageWind(long operatingLoad, out bool large)
        {
            large=false;
            var wind=equipment.FirstOrDefault(IsWind);
            if(wind==null || operatingLoad<=0) return false;
            long gain=WindCapacity(wind.prefabDesc.genEnergyPerTick);
            large=operatingLoad>gain*PlanetPowerSites.MaxAdditions;
            return gain>0;
        }

        internal BuildPreview[] PlanGridExpansion(FactoryPowerSite site)
        {
            return PlanGridLoad(site,1);
        }

        internal BuildPreview[] PlanGridLoad(FactoryPowerSite site,double minimumPower)
        {
            var wind=equipment.FirstOrDefault(IsWind);
            if(wind==null || WindCapacity(wind.prefabDesc.genEnergyPerTick)<=0) return null;
            // First cover the building sockets and reserve the existing network's full load.
            // Additional generation must join a network which reaches this production site.
            int cost; long draw;
            var coverage=Plan(site.Production,site.Center,site.Stand,site.Reach,out draw,out cost,0);
            if(coverage==null)
            {
                // Even idle draw can exceed a small wind district. Locate the sockets first.
                // The complete operating load is still tested before any part is purchased.
                var sockets=site.Production.Where(p=>p.desc.isPowerConsumer).Select(p=>new PowerSimulation.Load {
                    Position=Position(p.lpos), Work=1, NewConstruction=true}).ToArray();
                coverage=PlanForLoads(site.Production,site.Center,site.Stand,site.Reach,sockets,false,out draw,out cost);
            }
            if(coverage==null || coverage.Any(p=>!p.desc.isPowerNode || p.desc.isPowerGen && !IsWind(p.item))) return null;
            var loads=Loads(site.Production,minimumPower,null);
            var stand=Position(site.Stand);
            float reach=site.Reach+wind.prefabDesc.powerConnectDistance+1;
            // Distant members of an existing grid are already included in its measured reserve.
            // Only local nodes can physically connect a new turbine or supply one of these sockets.
            var current=existing.Where(n=>stand.DistanceSquared(n.Position)<=Math.Pow(reach+n.Connect,2) ||
                loads.Any(l=>l.Position.DistanceSquared(n.Position)<=n.Cover*n.Cover)).ToArray();
            var spare=current.Select(n=>n.Network).Distinct().ToDictionary(id=>id,id=>firm[id]-demand[id]);
            var allLoads=loads.Concat(disconnected.Where(l=>stand.DistanceSquared(l.Position)<=reach*reach ||
                current.Any(n=>l.Position.DistanceSquared(n.Position)<=n.Cover*n.Cover))).ToArray();
            var coverageNodes=coverage.Select(p=>PowerNode(p.item,p.lpos)).ToArray();
            bool covered=MeetsMargin(site,coverage);
            if (covered && PowerSimulation.CanServe(current,spare,allLoads,coverageNodes) &&
                WindRetirement.Fits(factory,coverage)) return coverage;
            RequireDistrict(site);
            var relevant=new HashSet<int>(current.Where(n=>loads.Any(l=>n.Position.DistanceSquared(l.Position)<=n.Cover*n.Cover) ||
                coverageNodes.Any(p=>WouldConnect(p,n))).Select(n=>n.Network));
            var live=current.Where(n=>relevant.Contains(n.Network)).ToArray();
            var rotation=Maths.SphericalRotation(site.Center,0);
            Vector3 east=rotation.Right(),north=rotation.Forward();
            var candidates=new List<BuildPreview>();
            var seen=new HashSet<Vector3>();
            float maxRadius=site.Reach+(site.Center-site.Stand).magnitude;
            for(float radius=8;radius<maxRadius+2;radius+=11.5f)
            {
                int samples=Mathf.CeilToInt(2*Mathf.PI*radius/5.5f);
                for(int i=0;i<samples;i++)
                {
                    float angle=2*Mathf.PI*i/samples;
                    var point=planet.aux.Snap(site.Center+radius*(Mathf.Cos(angle)*east+Mathf.Sin(angle)*north),true);
                    if((point-site.Stand).sqrMagnitude>site.Reach*site.Reach || !seen.Add(point)) continue;
                    var n=PowerNode(wind,point);
                    if(current.Any(e=>PowerSimulation.Conflicts(n,e)) || ConflictsWithPendingWind(n) || !CanPlace(wind,point,site.Production)) continue;
                    var r=Maths.SphericalRotation(point,0);
                    candidates.Add(new BuildPreview {item=wind,desc=wind.prefabDesc,lpos=point,lpos2=point,lrot=r,lrot2=r,parameters=new int[0]});
                }
            }
            // A turbine can bridge the production district to a neighboring ILS charger.
            // Try the sites that preserve the boundary first. Joining the grids is still
            // legal when the complete bank can cover both districts' operating loads.
            if(NaturalPower.MayFloat(planet,wind.prefabDesc))
                candidates=candidates.OrderByDescending(p=>NaturalPower.Water(planet,p.lpos)).ToList();
            var neighbors=current.Where(n=>!relevant.Contains(n.Network) && spare[n.Network]<0).ToArray();
            if(neighbors.Length>0)
            {
                var separate=candidates.Where(p=>{
                    var node=PowerNode(wind,p.lpos);
                    return !neighbors.Any(n=>WouldConnect(node,n));
                }).ToArray();
                if(separate.Length<candidates.Count)
                {
                var bank=FundGrid(site,wind,current,spare,allLoads,live,coverage,coverageNodes,separate);
                    if(bank!=null) return bank;
                }
            }
            return FundGrid(site,wind,current,spare,allLoads,live,coverage,coverageNodes,candidates.ToArray());
        }

        private BuildPreview[] FundGrid(FactoryPowerSite site,ItemProto wind, PowerSimulation.Node[] current,
            Dictionary<int,long> spare, PowerSimulation.Load[] allLoads, PowerSimulation.Node[] live,
            BuildPreview[] coverage, PowerSimulation.Node[] coverageNodes, BuildPreview[] candidates)
        {
            bool dense=AutomationActor.IsCompanion && RemoteIndustry.Current!=null &&
                RemoteIndustry.Current.Scaling && GameMain.history.TechUnlocked(1704) &&
                RemoteIndustry.Current.OreDock(planet,1004) &&
                site.Production.Any(p=>p.desc.isPowerConsumer && (p.desc.workEnergyPerTick>=200000 ||
                    p.item.ID==2312 || p.item.ID==2311));
            int bridge=live.Select(n=>n.Network).Distinct().Select(id=>WindRetirement.Allowance(factory,id))
                .DefaultIfEmpty(int.MaxValue).Min();
            var additions=coverage.ToList();
            var nodes=coverageNodes.ToList();
            for(;;)
            {
                bool added=false;
                for(int i=0;i<candidates.Length;i++)
                {
                    var part=candidates[i];
                    if(part==null) continue;
                    var node=PowerNode(wind,part.lpos);
                    if(nodes.Any(n=>PowerSimulation.Conflicts(n,node))) { candidates[i]=null; continue; }
                    if(!live.Any(n=>WouldConnect(n,node)) && !nodes.Any(n=>WouldConnect(n,node))) continue;
                    // A district with no sustainable burner still has to pass
                    // the full component quote. The construction wave limit
                    // is not a cap on total connected generation. Reprice
                    // the installed bank before releasing the consumer.
                    if (dense && site.Margins==null && additions.Count>=PlanetPowerSites.MaxAdditions ||
                        bridge<int.MaxValue && additions.Count(p=>p.item.ID==2203)>=bridge) return null;
                    candidates[i]=null; added=true; additions.Add(part); nodes.Add(node);
                    if (PowerSimulation.CanServe(current,spare,allLoads,nodes.ToArray()) &&
                        MeetsMargin(site,additions.ToArray())) return additions.ToArray();
                }
                if(!added) return null;
            }
        }

        private PowerSimulation.Node PowerNode(ItemProto item,Vector3 pos)
        {
            var desc=item.prefabDesc;
            return new PowerSimulation.Node {Position=Position(pos),Connect=desc.powerConnectDistance,Cover=desc.powerCoverRadius,
                Clearance=Clearance(desc),Wind=IsWind(item),Generation=IsWind(item)?WindCapacity(desc.genEnergyPerTick):0};
        }
    }

    internal sealed class FactoryPowerExpansion : IDisposable
    {
        internal PhaseAState Phase;
        private readonly StagedPowerRequired plan;
        private readonly SurfaceOutlet[] supplies;
        internal AutoBuilder Job { get; private set; }
        internal int Built { get; private set; }
        internal FactoryPowerSite Site { get { return plan.Site; } }
        internal string Status { get { return "공장 전력망 증설 "+Built+"/"+plan.Power.Length+"개"+(Job==null?"":"\n"+Job.Status); } }
        internal FactoryPowerExpansion(StagedPowerRequired plan,SurfaceOutlet[] supplies,bool resuming = false)
        {
            this.supplies=supplies;
            this.plan=resuming ? new StagedPowerRequired(plan.Site,plan.Power.Where(part=>!WorkingNode(AutomationActor.Planet.factory,part)).ToArray()) : plan;
        }

        private static bool WorkingNode(PlanetFactory factory,BuildPreview part)
        {
            var ps=factory.powerSystem;
            if (factory.entityPool==null || ps==null || ps.nodePool==null) return false;
            var entity=factory.entityPool.Take(factory.entityCursor).FirstOrDefault(e=>e.id>0 && e.protoId==part.item.ID &&
                (e.pos-part.lpos).sqrMagnitude<0.05f);
            return entity.powerNodeId>0 && entity.powerNodeId<ps.nodePool.Length && ps.nodePool[entity.powerNodeId].networkId>0 &&
                (!part.desc.windForcedPower || entity.powerGenId>0 && ps.genPool!=null &&
                    entity.powerGenId<ps.genPool.Length && ps.genPool[entity.powerGenId].wind);
        }

        internal bool Tick()
        {
            if(Job!=null)
            {
                Job.Tick();
                if(!Job.Complete) return false;
                var factory=AutomationActor.Planet.factory;
                foreach(var part in plan.Power.Skip(Built).Take(PlanetPowerSites.MaxAdditions))
                {
                    if(!WorkingNode(factory,part))
                        throw new ProductionSiteUnavailable("지불한 선행 발전 설비의 실제 전력망 연결이 확인되지 않았습니다.");
                }
                Job.Dispose(); Job=null;
                Built=Math.Min(Built+PlanetPowerSites.MaxAdditions,plan.Power.Length);
            }
            if(Built==plan.Power.Length)
            {
                long work; int cost;
                var planner=new SurfacePower(AutomationActor.Planet,GameMain.history) { Phase=Phase };
                var required=planner.Plan(Site.Production,Site.Center,Site.Stand,Site.Reach,out work,out cost);
                if (required==null || required.Length>0 || !planner.MeetsMargin(Site,required))
                    throw new ProductionSiteUnavailable("선행 전력망의 실설치 후 공장 전체 부하를 공급할 수 없습니다.");
                return true;
            }
            var wave=plan.Power.Skip(Built).Take(PlanetPowerSites.MaxAdditions).ToArray();
            Job=new AutoBuilder(wave,Site.Stand,"고부하 공장용 전력 설비",supplies,1) { Phase=Phase };
            return false;
        }

        public void Dispose() { if(Job!=null) Job.Dispose(); }
    }
}
