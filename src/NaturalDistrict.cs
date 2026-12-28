using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace DspLayoutPlanner
{
    internal sealed partial class SurfacePower
    {
        internal int DistrictModel { get; private set; }

        internal static bool SolarCandidate(float light,bool paid)
        {
            return light>0 && !float.IsInfinity(light) && (light>=1.15f || paid);
        }

        private static bool CanPriceSun(PlanetData surface,GameHistoryData tech)
        {
            if (!tech.ItemUnlocked(NaturalPower.Panel)) return false;
            var worker=AutomationActor.Current;
            // On dim worlds spend only already-paid panels. A launch or
            // science silicon reservation must not fund an optional strip.
            return SolarCandidate(surface.luminosity,worker!=null && worker.factory==surface.factory &&
                worker.package!=null && worker.package.GetItemCount(NaturalPower.Panel)>=2);
        }

        internal static bool HasNaturalOption(PlanetData surface,GameHistoryData tech)
        {
            return surface!=null && (NaturalPower.Lava(surface) && tech.ItemUnlocked(NaturalPower.GeothermalPlant) ||
                CanPriceSun(surface,tech));
        }

        private static Vector3 PointOf(PowerSimulation.Node n)
        {
            return new Vector3(n.Position.X,n.Position.Y,n.Position.Z);
        }

        private bool AddGeneration(int grid,List<BuildPreview> proposed,BuildPreview b)
        {
            var node=new PowerSimulation.Node{Position=Position(b.lpos),Connect=b.desc.powerConnectDistance,Wind=IsWind(b.item),
                Clearance=Clearance(b.desc)};
            if(existing.Any(n=>PowerSimulation.Conflicts(n,node) || n.Network!=grid && WouldConnect(n,node))) return false;
            if(!existing.Any(n=>n.Network==grid && WouldConnect(n,node)) &&
                !proposed.Any(p=>Vector3.Distance(p.lpos,b.lpos)<=Math.Max(p.desc.powerConnectDistance,node.Connect))) return false;
            if(!CanPlace(b.item,b.lpos,proposed.ToArray())) return false;
            proposed.Add(b);
            if(LandingGround.Fits(factory,proposed.ToArray())) return true;
            proposed.RemoveAt(proposed.Count-1);
            return false;
        }

        // The first import tower can run on an isolated fractional grid. Its
        // charger still owes the full configured load when a factory joins it.
        // Repay that debt in reachable waves, independently of the ordinary
        // twelve-node site search. No forecast watts enter the next quotation.
        internal static int ImportWave(long design,long firmPower,long turbine,long production)
        {
            if (design<=0 || firmPower<0 || turbine<=0 || production<0) return 0;
            long gap=PhaseADecisions.GridQuote.Required(design+production)-firmPower;
            return gap<=0 ? 0 : (int)Math.Min(PlanetPowerSites.MaxAdditions,1+(gap-1)/turbine);
        }

        internal AutoBuilder ImportBank(Player worker,StationComponent dock,SurfaceOutlet[] stock)
        {
            var owner=RemoteIndustry.Current;
            var ps=factory.powerSystem;
            if (!Scoped || owner==null || !owner.Scaling || !owner.Owns(planet,dock) ||
                dock.pcId<=0 || dock.pcId>=ps.consumerCursor || planet.aux==null ||
                !GameMain.history.TechUnlocked(1312)) return null;
            var pc=ps.consumerPool[dock.pcId];
            int grid=pc.networkId;
            var wind=equipment.FirstOrDefault(IsWind);
            if (pc.id!=dock.pcId || pc.entityId!=dock.entityId || grid<=0 ||
                !demand.ContainsKey(grid) || wind==null) return null;
            var furnace=LDB.items.Select(2302);
            if (furnace==null || furnace.prefabDesc==null) return null;
            long load=demand[grid]+Phase.ReservedDraw(grid);
            long allowance=4*(furnace.prefabDesc.workEnergyPerTick+2*ImportStationPower.FeedArmLoad());
            AutoBuilder order=null;
            SurfaceSupply.TrySites(()=> (order=WindBank(worker,stock,grid,wind,load,allowance,factory.entityPool[dock.entityId].pos,dock.gid))!=null);
            return order;
        }

        internal PowerOffer DebtBank(Player worker,SurfaceOutlet[] stock,int grid,long work)
        {
            var wind=equipment.FirstOrDefault(IsWind);
            if (!Scoped || grid<=0 || work<=0 || wind==null || planet.aux==null ||
                !demand.ContainsKey(grid) || !firm.ContainsKey(grid)) return null;
            TargetGrid=grid;
            Offer=null;
            SurfaceSupply.TrySites(()=>{
                WindBank(worker,stock,grid,wind,demand[grid]+Phase.ReservedDraw(grid),work,worker.position,0);
                return Offer!=null;
            });
            return Offer;
        }

        private AutoBuilder WindBank(Player worker,SurfaceOutlet[] stock,int grid,ItemProto wind,
            long load,long allowance,Vector3 pad,int gid)
        {
            int count=ImportWave(load,firm[grid],WindCapacity(wind.prefabDesc.genEnergyPerTick),allowance);
            count=Math.Min(count,WindRetirement.Allowance(factory,grid));
            if (count==0) return null;
            var roots=existing.Where(n=>n.Network==grid).Select(PointOf)
                .OrderByDescending(p=>(p-pad).sqrMagnitude).ToArray();
            var placed=new List<BuildPreview>();
            var seen=new HashSet<Vector3>();
            var todo=new Queue<Vector3>(roots);
            BeginPlacementSurvey();
            float reach=worker.mecha.buildArea-2;
            while (todo.Count>0 && placed.Count(p=>p.item.ID==wind.ID)<count)
            {
                var anchor=todo.Dequeue();
                if (placed.Count>0 && (anchor-placed[0].lpos).sqrMagnitude>reach*reach*.36f) continue;
                var rot=Maths.SphericalRotation(anchor,0);
                foreach (float radius in new[]{12f,14f,10f})
                {
                    for (int i=0;i<24;i++)
                    {
                        float angle=i*Mathf.PI/12;
                        var pos=planet.aux.Snap(anchor+radius*(rot.Right()*Mathf.Cos(angle)+rot.Forward()*Mathf.Sin(angle)),true);
                        if (!seen.Add(pos) || gid>0 && (pos-pad).sqrMagnitude<18*18 ||
                            placed.Count>0 && (pos-placed[0].lpos).sqrMagnitude>reach*reach*.49f) continue;
                        var part=NaturalPower.Part(wind.ID,pos);
                        if (ConflictsWithPendingWind(PowerNode(wind,pos)) || !AddGeneration(grid,placed,part)) continue;
                        todo.Enqueue(pos);
                        if (placed.Count==count) break;
                    }
                    if (placed.Count==count) break;
                }
            }
            AutoBuilder order=null;
            while (placed.Count>0)
            {
                var parts=placed.ToArray();
                if (JoinsOnly(factory,parts,grid) && Phase.CanBuild(parts))
                    order=NaturalOrder(worker,stock,wind.ID,parts,(gid==0 ? "공장 전력망 증설 · " : "수입 기지 전력망 증설 · ")+grid);
                if (order!=null || Offer!=null) break;
                placed.RemoveRange(placed.Count/2,placed.Count-placed.Count/2);
            }
            // Commission directly from the paid kit. Recursively building a
            // turbine factory would itself require the missing power.
            if (order!=null) order.CommissioningPower=true;
            Debug.Log("DSP Layout Planner site search: import grid tick="+GameMain.gameTick+" gid="+gid+" grid="+grid+
                " design="+load+" firm="+firm[grid]+" allowance="+allowance+" requested="+count+" wave="+placed.Count);
            return order;
        }

        private BuildPreview[] Strip(int id,Vector3 anchor,int length,int sign)
        {
            var proposed=new List<BuildPreview>();
            var pole=LDB.items.Select(NaturalPower.Pole);
            if(pole==null || pole.prefabDesc==null) return null;
            var equator=planet.aux.Snap(new Vector3(anchor.x,0,anchor.z).normalized*planet.realRadius,true);
            float step=.84f*pole.prefabDesc.powerConnectDistance;
            if(step<=PowerSimulation.NodeSpacing || (equator-anchor).magnitude>2*step) return null;
            if((equator-anchor).magnitude>step)
            {
                var pad=planet.aux.Snap(anchor+equator,true);
                if(!AddGeneration(id,proposed,NaturalPower.Part(NaturalPower.Pole,pad))) return null;
            }
            if(Math.Abs(anchor.y)>PowerSimulation.NodeSpacing &&
                !AddGeneration(id,proposed,NaturalPower.Part(NaturalPower.Panel,equator))) return null;
            foreach(var unit in NaturalPower.Equator(planet,equator,length,sign))
            {
                if(!AddGeneration(id,proposed,unit)) break;
                if(proposed.Count(p=>p.item.ID==NaturalPower.Panel)>=length) break;
            }
            return proposed.Count(p=>p.item.ID==NaturalPower.Panel)>=2 ? proposed.ToArray() : null;
        }

        private AutoBuilder NaturalOrder(Player worker,SurfaceOutlet[] stock,int model,BuildPreview[] parts,string description)
        {
            if(parts==null || parts.Length==0 || !SurfaceSupply.KeepsMiners(factory,parts)) return null;
            var cost=parts.GroupBy(p=>p.item.ID).ToDictionary(g=>g.Key,g=>g.Count());
            if(!cost.All(p=>worker.package.GetItemCount(p.Key)>=p.Value))
            {
                bool paid;
                var budget=new ConstructionBudget(worker,new SurfaceSupply(planet,GameMain.history,stock));
                double minutes=budget.Estimate(cost,out paid);
                if(!paid || minutes>4) return null;
            }
            float reach=worker.mecha.buildArea-2;
            var target=parts[parts.Length/2].lpos;
            Vector3 stand=worker.position;
            float meters;
            if(!ConstructionWorksite.CanBuild(stand,parts,reach) &&
                (!SurfaceGround.TryApproach(planet,worker.position,target,Math.Min(9,reach*.65f),out stand,out meters) ||
                !ConstructionWorksite.CanBuild(stand,parts,reach))) return null;
            DistrictModel=model;
            if (Scoped && TargetGrid>0)
            {
                Offer=new PowerOffer(PhaseADecisions.Step.District,parts,stand,
                    ()=>new AutoBuilder(parts,stand,description,stock,0.1));
                return null;
            }
            return new AutoBuilder(parts,stand,description,stock,0.1);
        }

        private AutoBuilder PlanNatural(Player worker,SurfaceOutlet[] stock)
        {
            if(!HasNaturalOption(planet,GameMain.history) || planet.aux==null || planet.data==null || worker.mecha.buildArea<9)
                return null;
            bool vent=NaturalPower.Lava(planet) && GameMain.history.ItemUnlocked(NaturalPower.GeothermalPlant);
            bool sunny=CanPriceSun(planet,GameMain.history);
            Vector3[] sky=null;
            var ps=factory.powerSystem;
            foreach(int id in demand.Keys.Where(k=>demand[k]>0 && (TargetGrid==0 || k==TargetGrid))
                .OrderByDescending(k=>demand[k]-firm[k]).ThenBy(k=>k).Take(6))
            {
                var net=ps.netPool[id];
                if(net==null || net.generators==null || ps.genPool==null) continue;
                long target=Scoped ? PhaseADecisions.GridQuote.Required(demand[id]+Phase.ReservedDraw(id)) :
                    (long)Math.Ceiling(demand[id]*1.15);
                long solarFloor=NaturalPower.SolarCapacity(factory,net,true);
                long mean=NaturalPower.SolarCapacity(factory,net,false);
                long current=DistrictCapacity(id);
                long needed=target-current;
                if(needed>0 && vent)
                {
                    var candidates=existing.Where(n=>n.Network==id).Select(PointOf)
                        .OrderBy(p=>Math.Abs(planet.data.QueryModifiedHeight(p.normalized)-planet.radius-planet.waterHeight))
                        .ThenBy(p=>(p-worker.position).sqrMagnitude).Take(8);
                    foreach(var anchor in candidates)
                    foreach(var site in NaturalPower.Vents(planet,anchor).Take(6))
                    {
                        var row=new List<BuildPreview>();
                        if(!AddGeneration(id,row,site)) continue;
                        long watts=NaturalPower.Geothermal(planet,site.lpos,site.lrot)*60;
                        if (Scoped && watts<=0) continue;
                        var order=NaturalOrder(worker,stock,NaturalPower.GeothermalPlant,row.ToArray(),
                            "용암 지열발전소 연결 · 예상 "+(watts/1000)+" kW");
                        if(order!=null || Offer!=null) return order;
                        break;
                    }
                }
                // Use the average only for the fuel-saving decision. Emergency
                // service and retirement continue to use the simultaneous floor.
                if(!sunny || planet.star==null) continue;
                long baseline=Math.Max(0,firm[id]-solarFloor);
                long gap=Scoped ? needed : target-(Math.Min(current,baseline)+mean);
                if(gap<=0 || net.consumerRatio<.95 && fuelLines.Length>0) continue;
                if(sky==null) sky=StellarExposure.Directions(planet,GameMain.gameTick);
                int count=(int)Math.Max(2,Math.Min(6,Math.Ceiling(gap/
                    Math.Max(1.0,LDB.items.Select(NaturalPower.Panel).prefabDesc.genEnergyPerTick*.5*planet.luminosity))));
                var anchors=existing.Where(n=>n.Network==id).Select(PointOf)
                    .Where(p=>Math.Abs(p.y)<26).OrderBy(p=>Math.Abs(p.y)).ThenBy(p=>(p-worker.position).sqrMagnitude);
                var prior=net.generators.Select(g=>ps.genPool[g]).Where(g=>g.photovoltaic && g.id>0 && g.networkId==id)
                    .Select(g=>new Vector3(g.x,g.y,g.z)).ToArray();
                var old=NaturalPower.ArrayOutput(sky,prior,planet.luminosity);
                BuildPreview[] best=null; double score=0;
                foreach(var anchor in anchors.Take(16))
                foreach(int sign in new[]{1,-1})
                {
                    var parts=Strip(id,anchor,count,sign);
                    if(parts==null) continue;
                    var addition=parts.Where(p=>p.item.ID==NaturalPower.Panel).Select(b=>b.lpos);
                    if (planet.luminosity<1.15f && (addition.Count()>worker.package.GetItemCount(NaturalPower.Panel) ||
                        NaturalPower.MarginalFloor(sky,prior,addition,planet.luminosity)<=0)) continue;
                    var power=NaturalPower.ArrayOutput(sky,prior.Concat(addition),planet.luminosity);
                    double value=(Scoped ? Math.Min(gap,NaturalPower.MarginalFloor(sky,prior,addition,planet.luminosity)) :
                        Math.Min(gap,power[1]-old[1])+Math.Max(0,power[0]-old[0]))/
                        (parts.Length+.1+(anchor-worker.position).magnitude/120);
                    if(value>score) { best=parts; score=value; }
                }
                if(best!=null)
                {
                    int units=best.Count(p=>p.item.ID==NaturalPower.Panel);
                    var order=NaturalOrder(worker,stock,NaturalPower.Panel,best,
                        "적도 태양광 발전 구역 연장 · 패널 "+units+"대 · 일사량 "+planet.luminosity.ToString("P0"));
                    if(order!=null) return order;
                }
            }
            return null;
        }
    }
}
