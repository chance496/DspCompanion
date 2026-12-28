using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace DspLayoutPlanner
{
    internal static class PowerRelocation
    {
        // Reposition one unpaid tower in a partially built or restored order.
        // Preserve every consumer it covered, its planned neighbours and its
        // connections to the live grid. Never move a machine with a belt/arm.
        internal static bool Relocate(PlanetFactory f, BuildPreview[] pending, BuildPreview node,
            Vector3 stand, float reach)
        {
            if (!AutomationActor.IsCompanion || node==null || node.objId!=0 || !node.desc.isPowerNode ||
                (node.desc.isPowerGen && !node.desc.windForcedPower) || node.desc.isAccumulator || node.desc.isPowerCharger ||
                node.input!=null || node.output!=null || node.inputObjId!=0 || node.outputObjId!=0 ||
                node.coverObjId!=0 || !pending.Contains(node) ||
                pending.Any(p=>p.input==node || p.output==node)) return false;
            var planet=f.planet;
            var grid=f.powerSystem;
            Vector3 prior=node.lpos;
            float radius=planet.realRadius+0.2f;
            Vector3 origin=prior.normalized*radius;
            float cover=node.desc.powerCoverRadius;
            var links=new List<KeyValuePair<Vector3,float>>();
            Action<Vector3,float> preserve=(p,d)=>{
                Vector3 other=p.normalized*radius;
                if ((origin-other).sqrMagnitude<=d*d) links.Add(new KeyValuePair<Vector3,float>(other,d*d));
            };
            foreach (var p in pending)
            {
                if (p==node) continue;
                if (p.desc.isPowerNode) preserve(p.lpos,Math.Max(node.desc.powerConnectDistance,p.desc.powerConnectDistance));
                if (p.desc.isPowerConsumer) preserve(LabStack.PowerPosition(f,p),cover);
            }
            for (int i=1; i<grid.nodeCursor; i++)
            {
                var n=grid.nodePool[i];
                if (n.id==i && n.entityId>0 && n.entityId<f.entityCursor && f.entityPool[n.entityId].id==n.entityId)
                    preserve(f.entityPool[n.entityId].pos,Math.Max(n.connectDistance,node.desc.powerConnectDistance));
            }
            for (int i=1; i<grid.consumerCursor; i++)
                if (grid.consumerPool[i].id==i) preserve(grid.consumerPool[i].plugPos,cover);
            var oldEnd=node.lpos2;
            var oldRot=node.lrot;
            var oldRot2=node.lrot2;
            bool moved=false;
            try
            {
                foreach (var candidate in PlanetPowerSites.Near(planet,prior,node.desc.windForcedPower ? 10 : 6))
                {
                    if ((candidate-stand).sqrMagnitude>reach*reach || (candidate-prior).sqrMagnitude<0.25f) continue;
                    Vector3 center=candidate.normalized*radius;
                    if (links.Any(link=>(center-link.Key).sqrMagnitude>link.Value)) continue;
                    var rotation=Maths.SphericalRotation(candidate,0);
                    if (!SurfaceSupply.ClearMiner(f,node.desc,candidate) || !SurfaceGround.FacilityFits(planet,node.desc,candidate,rotation) ||
                        pending.Any(p=>p.desc.isEjector && !MuzzleClearance.Apart(f,p.lpos,node.desc,candidate,rotation))) continue;
                    node.lpos=node.lpos2=candidate;
                    node.lrot=node.lrot2=rotation;
                    if (!SurfaceSupply.OutsideFacility(stand,node,0.8f) || !LandingGround.Fits(f,pending)) continue;
                    node.nearestPowerObjId=null;
                    node.condition=EBuildCondition.Ok;
                    moved=true;
                    return true;
                }
                return false;
            }
            finally
            {
                if (!moved) { node.lpos=prior; node.lpos2=oldEnd; node.lrot=oldRot; node.lrot2=oldRot2; }
            }
        }
    }

    internal sealed partial class SurfacePower
    {
        private readonly PlanetData planet;
        private readonly PlanetFactory factory;
        private readonly ItemProto[] equipment, sorters;
        private readonly FuelLine[] fuelLines;
        private readonly bool thermalUnlocked;
        private ConstructionBudget powerBudget;
        private Dictionary<int, Dictionary<Vector3,bool>> siteSurvey;
        internal PhaseAState Phase;
        private bool Scoped { get { return Phase != null && Phase.Local(factory); } }
        internal int TargetGrid;
        internal void AccountStations(IEnumerable<StationComponent> fleet)
        {
            // Mature quotes already include each tower's metered load.
            if(PlayerStock.Grown(factory)) return;
            foreach(var group in fleet.Where(h=>h.pcId>0 && !FactoryStock.Foreign(factory,h.entityId)).GroupBy(h=>factory.powerSystem.consumerPool[h.pcId].networkId))
            {
                if(group.Key<=0 || !demand.ContainsKey(group.Key)) continue;
                var grid=factory.powerSystem.netPool[group.Key];
                long booked=group.Sum(h=>(long)factory.powerSystem.consumerPool[h.pcId].workEnergyPerTick);
                // Budget continuous drone traffic plus the current recharge.
                // Replace station ratings only in the full ledger, never subtract them from a peak.
                long design=OpeningDemand(factory,grid,0,true)-booked+group.Count()*25000L+75000L;
                long metered=OpeningLoad(factory,grid,0,false,25000L)+75000L;
                demand[group.Key]=Math.Min(demand[group.Key],Math.Min(design,metered));
                if(group.Count()>=12 && !PlayerStock.SharedHome(factory)) BookDistrict(grid);
            }
        }
        // Only station quotes on an established private grid. New consumers
        // still cost their full draw. Use the intact window, never a quiet tick.
        private void BookDistrict(PowerNetwork grid)
        {
            long peak,low;
            if(!StableWindow(grid,GameMain.gameTick,out peak,out low) || peak<=0 ||
                peak>=Math.Min(low,firm[grid.id]) || grid.consumerRatio<.9999) return;
            long booked=peak+Math.Max(300000L,peak/15);
            long before=demand[grid.id];
            if(booked>=before) return;
            demand[grid.id]=booked;
            var recent=studyLoads.GetOrCreateValue(grid);
            if(GameMain.gameTick-recent.LastQuote<36000) return;
            recent.LastQuote=GameMain.gameTick;
            UnityEngine.Debug.Log("DSP Layout Planner site search: district meter grid="+grid.id+" peakMW="+
                peak*.00006+" firmMW="+firm[grid.id]*.00006+" beforeMW="+before*.00006+" bookedMW="+booked*.00006);
        }
        // The general fuel ledger covers solid fuels. A private Heat row
        // can also carry load while its PLS and its generators hold hydrogen.
        internal void AccountHeat(int entity)
        {
            if(entity<=0 || entity>=factory.entityCursor || factory.entityPool[entity].protoId!=2204) return;
            var ps=factory.powerSystem;
            int id=factory.entityPool[entity].powerGenId;
            if(id<=0 || id>=ps.genCursor) return;
            var g=ps.genPool[id];
            if(g.id==id && g.entityId==entity && g.curFuelId==1120 && g.fuelEnergy>0 &&
                g.fuelId==1120 && g.fuelCount>0 && firm.ContainsKey(g.networkId))
                firm[g.networkId]+=Math.Min(g.genEnergyPerTick,g.capacityCurrentTick);
        }
        internal int BlockGrid()
        {
            return firm.Keys.Where(i=>i>0).OrderByDescending(i=>firm[i]).FirstOrDefault();
        }
        internal long BlockReserve(int id)
        {
            return id<=0 ? 0 : firm[id]-demand[id];
        }
        internal BuildPreview[] BlockPoles(BuildPreview[] layout,Vector3 center,Vector3 approach,float reach,int main,out long work)
        {
            return SprayPoles(layout,null,center,approach,reach,main,out work);
        }
        internal bool PowerProject,PlannedWindOnly;
        private bool plain;
        // The machines stand already, only the poles are new. They would
        // overlap with themselves in the clearance test.
        internal bool Standing;
        // Whether poles can carry this grid to the parts. The margin is not asked.
        internal bool CanLink(int main,BuildPreview[] layout,Vector3 center,float reach)
        {
            if(main<=0 || !firm.ContainsKey(main)) return false;
            long work,kept=firm[main];
            firm[main]=demand[main]+1000000000L;
            plain=true;
            try { return BlockPoles(layout,center,center,reach,main,out work)!=null; }
            finally { firm[main]=kept; plain=false; }
        }
        // The poles for that. A set of machines that runs for seconds at a
        // time is worth a connection, not a power station of its own.
        internal BuildPreview[] Link(int main,BuildPreview[] layout,Vector3 center,Vector3 approach,float reach)
        {
            if(main<=0 || !firm.ContainsKey(main)) return null;
            long work,kept=firm[main];
            firm[main]=demand[main]+1000000000L;
            plain=true;
            try { return BlockPoles(layout,center,approach,reach,main,out work); }
            finally { firm[main]=kept; plain=false; }
        }
        // A part of the factory that lost its connection. A few poles from the
        // main grid serve it better than turbines of its own.
        internal BuildPreview[] Join(int grid,out Vector3 centre)
        {
            const float far=60;
            centre=Vector3.zero;
            int main=BlockGrid();
            var pole=equipment.FirstOrDefault(m=>!m.prefabDesc.isPowerGen);
            if(pole==null || grid<=0 || main<=0 || grid==main || !firm.ContainsKey(grid) ||
                factory.powerSystem.netPool[main].consumerRatio<.999) return null;
            long need=Math.Max(0L,demand[grid]-firm[grid]);
            if(BlockReserve(main)<need+100000L)
            {
                UnityEngine.Debug.Log("DSP Layout Planner site search: grid join waits grid="+grid+" main="+main+
                    " needMW="+need*.00006+" spareMW="+BlockReserve(main)*.00006);
                return null;
            }
            var part=existing.Where(n=>n.Network==grid).Select(n=>new Vector3(n.Position.X,n.Position.Y,n.Position.Z)).ToArray();
            if(part.Length==0) return null;
            var middle=Vector3.zero;
            foreach(var p in part) middle+=p;
            middle/=part.Length;
            float radius=part.Max(p=>(p-middle).magnitude)+far;
            var ours=existing.Where(n=>n.Network==main).Select(n=>new Vector3(n.Position.X,n.Position.Y,n.Position.Z))
                .Where(p=>(p-middle).sqrMagnitude<radius*radius).ToArray();
            int step=(int)((long)part.Length*ours.Length/400000)+1;
            var pairs=new List<KeyValuePair<float,Vector3[]>>();
            for(int i=0;i<part.Length;i+=step)
            {
                float best=far*far;
                int at=-1;
                for(int k=0;k<ours.Length;k++)
                {
                    float q=(ours[k]-part[i]).sqrMagnitude;
                    if(q<best) { best=q; at=k; }
                }
                if(at>=0) pairs.Add(new KeyValuePair<float,Vector3[]>(best,new[]{ours[at],part[i]}));
            }
            BuildPreview[] poles=null;
            float metres=pairs.Count==0 ? -1 : Mathf.Sqrt(pairs.Min(p=>p.Key));
            foreach(var pair in pairs.OrderBy(p=>p.Key).Take(4))
            {
                poles=Relays(pole,pair.Value[0],pair.Value[1],8);
                if(poles==null) continue;
                centre=(pair.Value[0]+pair.Value[1])*.5f;
                centre=centre.normalized*pair.Value[1].magnitude;
                break;
            }
            UnityEngine.Debug.Log("DSP Layout Planner site search: grid join grid="+grid+" main="+main+" metres="+metres+
                " poles="+(poles==null ? -1 : poles.Length)+" needMW="+need*.00006);
            return poles;
        }
        private BuildPreview[] Relays(ItemProto pole,Vector3 from,Vector3 to,int most)
        {
            var d=pole.prefabDesc;
            float hop=d.powerConnectDistance-.2f;
            var accept=MuzzleClearance.PowerExtension(factory,new BuildPreview[0]);
            var relays=new List<BuildPreview>();
            var at=from;
            while((at-to).magnitude>=hop)
            {
                if(relays.Count>=most) return null;
                float left=(at-to).magnitude;
                BuildPreview next=null;
                foreach(bool last in new[]{true,false})
                {
                    if(last && left>=2*hop) continue;
                    var start=at;
                    var mid=last ? (start+to)*.5f : start+(to-start).normalized*(hop-2);
                    foreach(var p in PlanetPowerSites.Near(planet,mid,6).Where(p=>(p-start).magnitude<hop &&
                        (p-to).magnitude<(last ? hop : left-2)).OrderBy(p=>(p-mid).sqrMagnitude))
                    {
                        var model=new PowerSimulation.Node {Position=Position(p),Cover=d.powerCoverRadius,
                            Clearance=Clearance(d),Connect=d.powerConnectDistance};
                        if(existing.Any(n=>PowerSimulation.Conflicts(model,n)) ||
                            relays.Any(t=>(t.lpos-p).sqrMagnitude<12.26f) || !SurfaceSupply.ClearMiner(factory,d,p) || !FitsWorld(d,p)) continue;
                        var rot=Maths.SphericalRotation(p,0);
                        var one=new BuildPreview {item=pole,desc=d,lpos=p,lpos2=p,lrot=rot,lrot2=rot,
                            condition=EBuildCondition.Ok,parameters=new int[0]};
                        if(!accept(one)) continue;
                        next=one;
                        break;
                    }
                    if(next!=null) break;
                }
                if(next==null) return null;
                relays.Add(next);
                at=next.lpos;
            }
            return relays.Count==0 ? null : relays.ToArray();
        }
        // The add-ons have their own belt clearance check. Include their
        // loads and keep the relay outside their full build envelopes.
        internal BuildPreview[] SprayPoles(BuildPreview[] layout,BuildPreview[] addons,Vector3 center,
            Vector3 approach,float reach,int main,out long work)
        {
            var quote=new PoleQuote();
            foreach(int step in PoleSteps(layout,addons,center,approach,reach,main,quote,false)) { }
            work=quote.Work;
            return quote.Parts;
        }
        internal sealed class PoleQuote
        {
            internal long Work;
            internal BuildPreview[] Parts;
        }
        // Match the mature constructor's grid and projected nodes without
        // rebuilding the fuel and consumer ledgers just to verify a route.
        internal bool SamePoleGrid(int main)
        {
            var ps=factory.powerSystem;
            if(ps==null || ps.nodePool==null || ps.nodeCursor>ps.nodePool.Length ||
                ps.netPool==null || ps.netCursor>ps.netPool.Length || !PlayerStock.SliceHome(factory)) return false;
            int networks=0;
            for(int i=1;i<ps.netCursor;i++)
            {
                var net=ps.netPool[i];
                if(net==null || net.id!=i || net.generators==null || net.consumers==null) continue;
                if(!firm.ContainsKey(i)) return false;
                networks++;
            }
            if(networks!=firm.Count || networks>1 &&
                firm.Keys.OrderByDescending(i=>Firm(factory,ps.netPool[i])).First()!=main) return false;
            int index=0;
            for(int i=1;i<ps.nodeCursor;i++)
            {
                var node=ps.nodePool[i];
                if(node.id!=i || node.entityId<=0 || !firm.ContainsKey(node.networkId)) continue;
                if(node.entityId>=factory.entityCursor) return false;
                var entity=factory.entityPool[node.entityId];
                var item=LDB.items.Select(entity.protoId);
                if(entity.id!=node.entityId || item==null || item.prefabDesc==null) continue;
                if(entity.powerAccId>0 && FactoryStock.ReservedCell(factory,node.entityId)) continue;
                if(index>=existing.Count) return false;
                var prior=existing[index++];
                var pos=Position(entity.pos);
                if(prior.Network!=node.networkId || prior.Cover!=node.coverRadius || prior.Connect!=node.connectDistance ||
                    prior.Wind!=IsWind(item) || prior.Clearance!=Clearance(item.prefabDesc) ||
                    prior.Position.X!=pos.X || prior.Position.Y!=pos.Y || prior.Position.Z!=pos.Z) return false;
            }
            return index==existing.Count;
        }
        internal IEnumerable<int> PoleSteps(BuildPreview[] layout,BuildPreview[] addons,Vector3 center,
            Vector3 approach,float reach,int main,PoleQuote quote,bool generator)
        {
            int cost;
            var loads=Loads(addons==null ? layout : layout.Concat(addons).ToArray(),1,null);
            // A generator is a node rather than a consumer. Include its
            // position when routing the main-grid poles, with zero draw.
            if(layout.Any(p=>p.item.ID==2211 || PlannedWindOnly && p.item.ID==2204))
                loads=loads.Concat(layout.Where(p=>p.item.ID==2211 || PlannedWindOnly && p.item.ID==2204).Select(p=>new PowerSimulation.Load {
                    Position=Position(p.lpos), Work=0, NewConstruction=true })).ToArray();
            foreach(var load in loads)
                if(layout.Any(p=>p.desc.isStation && Position(p.lpos).DistanceSquared(load.Position)<.01f))
                    load.Work=ImportStationPower.MinimumCharge(layout.First(p=>p.desc.isStation).desc);
            quote.Work=loads.Sum(l=>l.Work);
            var pole=equipment.FirstOrDefault(m=>!m.prefabDesc.isPowerGen);
            if(pole==null || main<=0) yield break;
            // A generator row can use Link's plain routing without changing the ledger across yields.
            bool link=!PowerProject && BlockReserve(main)<quote.Work;
            if(link && (!generator || quote.Work>1000000000L)) yield break;
            var d=pole.prefabDesc;
            var relays=new List<BuildPreview>();
            var grid=existing.Where(n=>n.Network==main).ToList();
            var active=grid.Select(n=>new Vector3(n.Position.X,n.Position.Y,n.Position.Z)).ToList();
            var guns=layout.Where(p=>p.desc.isEjector).ToArray();
            bool pad=guns.Length!=0;
            // PowerSystem projects node and consumer positions onto the surface.
            // On a pad the legal strip at the edge of Tesla coverage can be very thin.
            float cover=d.powerCoverRadius-(pad ? .005f : .1f), hop=d.powerConnectDistance-.2f;
            var remaining=loads.Where(l=>!grid.Any(n=>n.Position.DistanceSquared(l.Position)<n.Cover*n.Cover))
                .Select(l=>new Vector3(l.Position.X,l.Position.Y,l.Position.Z)).Distinct().ToList();
            if(active.Count==0 || active.Min(p=>(p-center).magnitude)>reach+50) yield break;
            if(remaining.Count==0) { quote.Parts=relays.ToArray(); yield break; }
            yield return 1;
            var accept=MuzzleClearance.PowerExtension(factory,Standing ? new BuildPreview[0] : layout);
            Func<Vector3,bool> install=p=>{
                if(addons!=null && addons.Any(a=>(p-a.lpos).sqrMagnitude<6.76f)) return false;
                foreach(var gun in guns)
                    if(!MuzzleClearance.Apart(factory,gun.lpos,d,p,Quaternion.identity))
                    { MuzzleClearance.For(factory).Refusals++; return false; }
                var model=new PowerSimulation.Node {Position=Position(p),Cover=d.powerCoverRadius,
                    Clearance=Clearance(d),Connect=d.powerConnectDistance};
                if(existing.Any(n=>PowerSimulation.Conflicts(model,n)) ||
                    relays.Any(t=>(t.lpos-p).sqrMagnitude<12.26f) || !SurfaceSupply.ClearMiner(factory,d,p) || !FitsWorld(d,p)) return false;
                var rot=Maths.SphericalRotation(p,0);
                var part=new BuildPreview {item=pole,desc=d,lpos=p,lpos2=p,lrot=rot,lrot2=rot,
                    condition=EBuildCondition.Ok,parameters=new int[0]};
                if(!accept(part)) return false;
                relays.Add(part);
                return true;
            };
            // Preserve first-on-ties for both loads and nodes. Only the latest relay
            // can improve a load's nearest source after the first pass.
            var nearest=new Dictionary<Vector3,Vector3>();
            foreach(var load in remaining)
            {
                if(nearest.Count%8==0) yield return 1;
                var best=active[0];
                float distance=(load-best).sqrMagnitude;
                for(int i=1;i<active.Count;i++)
                {
                    float next=(load-active[i]).sqrMagnitude;
                    if(next<distance) { distance=next; best=active[i]; }
                }
                nearest.Add(load,best);
            }
            while(remaining.Count>0 && relays.Count<(Standing ? 4 : 26))
            {
                yield return 1;
                var target=remaining.OrderBy(p=>(p-nearest[p]).sqrMagnitude).First();
                var source=nearest[target];
                bool nearby=(source-target).magnitude<hop+cover;
                var mid=nearby ? target : source+(target-source).normalized*(hop-2);
                var sites=PlanetPowerSites.Near(planet,mid,nearby ? 10 : 7);
                if(pad && nearby) sites=sites.Concat(PlanetPowerSites.Covering(planet,target,cover,approach,reach+35)).Distinct();
                // Any alternate source is within hop + cover of the target.
                // Leave rounding slack here and keep the exact tests below.
                var close=nearby ? active.Where(x=>(x-target).magnitude<hop+cover+1).ToArray() : null;
                float limit=nearby ? cover : (source-target).magnitude-2;
                var ranked=new List<KeyValuePair<Vector3,int>>();
                int seen=0;
                foreach(var p in sites)
                {
                    if(++seen%64==0) yield return 1;
                    if((p-approach).magnitude<reach+35 && (p-target).magnitude<limit &&
                        ((p-source).magnitude<hop || nearby && close.Any(x=>(x-p).magnitude<hop)))
                        ranked.Add(new KeyValuePair<Vector3,int>(p,remaining.Count(x=>(p-x).magnitude<cover)));
                }
                var candidates=ranked.OrderByDescending(k=>k.Value).ThenBy(k=>(k.Key-target).sqrMagnitude).Select(k=>k.Key);
                if(pad && nearby && (source-target).magnitude>hop)
                    candidates=candidates.Concat(PlanetPowerSites.Near(planet,(source+target)*.5f,8).Where(p=>
                        (p-approach).magnitude<reach+35 && (p-source).magnitude<hop &&
                        (p-target).magnitude<(source-target).magnitude-2).OrderBy(p=>(p-target).sqrMagnitude));
                bool placed=false;
                int tries=0;
                foreach(var p in candidates)
                {
                    if(tries++%8==0) yield return 1;
                    if(install(p)) { placed=true; break; }
                }
                if(!placed) yield break;
                var latest=relays.Last().lpos;
                active.Add(latest);
                remaining.RemoveAll(x=>(x-latest).magnitude<cover);
                foreach(var load in remaining)
                    if((load-latest).sqrMagnitude<(load-nearest[load]).sqrMagnitude) nearest[load]=latest;
            }
            if(remaining.Count==0) quote.Parts=relays.ToArray();
            else if(addons==null && !plain && !link)
            {
                yield return 1;
                quote.Parts=PlanForLoads(layout,center,approach,reach,loads,false,out quote.Work,out cost,null,main);
            }
        }
        // Grow a connected field away from the reserved rectangle. Every
        // turbine has an earlier neighbour on the main grid within reach.
        // The factory rows need the land, so open water and the edge of its
        // shore come first, then the poles, then the rest.
        internal bool StockedWind;
        // A single belt must not have to repair every dead machine in sight.
        internal bool OwnLoads;
        // Ground that a well pad still needs. A field would take every
        // free cell around a seep and leave its crude without a tower.
        internal Vector3[] KeepClear;
        // Which of the coming rows, counted from the nearest, loses its
        // ground to a turbine at this spot. Zero for the room of a vein.
        internal Func<Vector3,int> RowRank;
        internal int RowRooms;
        private const float WellRoom=24f;
        private const float WindStep=10.6f;
        private static readonly float[] WindRings={11f,12.2f,13.6f,15.2f};
        // Two connected lines can form a useful batch within walking
        // range. Their outer edges leave 26 m for a row every 42 m.
        private bool WindLane(Vector3 pos)
        {
            float latitude=planet.realRadius*Mathf.Asin(Mathf.Clamp(pos.normalized.y,-1f,1f));
            float offset=Mathf.Abs(latitude-42f*Mathf.Round(latitude/42f));
            return Mathf.Abs(offset-6f)<=2f || Mathf.Abs(pos.normalized.y)>.96f;
        }
        private bool Coast(Vector3 pos)
        {
            if(NaturalPower.Water(planet,pos)) return true;
            var q=Maths.SphericalRotation(pos,0);
            for(int i=0;i<8;i++)
            {
                float angle=i*Mathf.PI/4;
                if(NaturalPower.Water(planet,pos+q*new Vector3(5f*Mathf.Cos(angle),0,5f*Mathf.Sin(angle)))) return true;
            }
            return false;
        }
        private static int WindCell(PowerSimulation.Point p,int x,int y,int z)
        {
            return (Mathf.FloorToInt(p.X/12f)+x+64)*65536+(Mathf.FloorToInt(p.Y/12f)+y+64)*256+
                Mathf.FloorToInt(p.Z/12f)+z+64;
        }
        internal sealed class WindQuote
        {
            internal int Target;
            // An ordinary field stops growing here. Zero means the usual ninety.
            internal int Most;
            internal bool FogSkipped;
            internal BuildPreview[] Parts;
            internal Vector3 Stand;
        }
        // Three thousand nodes with 192 spots each take seconds on a full
        // planet. Yield after a fixed amount of work, not after a time, so
        // that every machine finds the same field.
        private const int WindSlice=512;
        private bool NearWell(Vector3 spot)
        {
            if(KeepClear!=null)
                foreach(var k in KeepClear)
                    if((k-spot).sqrMagnitude<WellRoom*WellRoom) return true;
            return false;
        }
        internal IEnumerable<int> WindSurvey(int network,BuildPreview[] reserved,Vector3 center,WindQuote quote)
        {
            return SurfaceSupply.SurveySites(WindSites(network,reserved,center,quote),()=>quote.Parts==null);
        }

        private IEnumerable<int> WindSites(int network,BuildPreview[] reserved,Vector3 center,WindQuote quote)
        {
            var item=equipment.FirstOrDefault(IsWind);
            if(item==null || WindCapacity(item.prefabDesc.genEnergyPerTick)<=0) yield break;
            var d=item.prefabDesc;
            var district=MiningDistrict.In(factory);
            var foreign=new HashSet<Vector3>();
            var ps=factory.powerSystem;
            for(int i=1;i<ps.nodeCursor;i++)
            {
                if(i%256==0) yield return 1;
                var n=ps.nodePool[i];
                if(n.id==i && n.networkId==network && n.entityId>0 && n.entityId<factory.entityCursor &&
                    FactoryStock.Foreign(factory,n.entityId))
                {
                    var p=Position(factory.entityPool[n.entityId].pos);
                    foreign.Add(new Vector3(p.X,p.Y,p.Z));
                }
            }
            var points=existing.Where(n=>n.Network==network)
                .Select(n=>new Vector3(n.Position.X,n.Position.Y,n.Position.Z)).OrderBy(p=>(p-center).sqrMagnitude).ToArray();
            bool offshore=NaturalPower.MayFloat(planet,d);
            if(offshore) points=points.OrderByDescending(p=>NaturalPower.Water(planet,p)).ToArray();
            var cells=new Dictionary<int,List<PowerSimulation.Node>>();
            int count=0;
            foreach(var node in existing)
            {
                if(++count%256==0) yield return 1;
                int key=WindCell(node.Position,0,0,0);
                List<PowerSimulation.Node> cell;
                if(!cells.TryGetValue(key,out cell)) cells[key]=cell=new List<PowerSimulation.Node>();
                cell.Add(node);
            }
            Func<PowerSimulation.Node,bool> crowded=node=>{
                for(int x=-1;x<=1;x++) for(int y=-1;y<=1;y++) for(int z=-1;z<=1;z++)
                {
                    List<PowerSimulation.Node> cell;
                    if(cells.TryGetValue(WindCell(node.Position,x,y,z),out cell))
                        foreach(var n in cell) if(PowerSimulation.Conflicts(node,n)) return true;
                }
                return false;
            };
            BeginPlacementSurvey();
            float reach=Math.Min(16f,d.powerConnectDistance-.3f), span=StockedWind ? 125f : 90f;
            bool ashore=false;
            int work=0;
            // The passes differ in the shore, the row rooms and the order.
            // Everything else about a spot is asked once.
            var free=new Dictionary<Vector3,bool>();
            var clear=new Dictionary<Vector3,bool>();
            var around=new Dictionary<Vector3,List<Vector3>>();
            var field=new List<BuildPreview>();
            var queue=new Queue<Vector3>();
            bool privateField=quote.Target==0 && !PlayerStock.Grown(factory) && !PlayerStock.SharedHome(factory);
            for(int owner=0;owner<=(foreign.Count>0 ? 1 : 0);owner++)
            for(int stage=offshore ? 0 : 1;stage<=4;stage++)
            {
                bool lane=stage==1;
                if(lane && !privateField) continue;
                int pass=stage==0 ? 0 : lane ? 1 : stage-1;
                // A row needs the ground of four turbines in one piece. So
                // the gaps between the rows come first, then the ground of
                // the farthest rows, and any ground only when all that is
                // used up.
                if(!lane && RowRank==null && (pass==1 || pass==2) || pass==2 && RowRooms<=40) continue;
                int keep=RowRank==null || pass==3 ? 0 : pass==2 ? 40 : int.MaxValue;
                if(privateField && pass==0 && RowRank!=null) keep=int.MaxValue;
                if(pass>0 && !ashore)
                {
                    ashore=true;
                    points=points.OrderByDescending(p=>Math.Abs(p.y)>planet.realRadius*.87f).ToArray();
                }
                BuildPreview[] fallback=null;
                int alternatives=0;
                var seen=new HashSet<Vector3>();
                int limit=quote.Target>0 ? quote.Target : quote.Most>0 ? Math.Min(90,Math.Max(30,quote.Most)) : 90;
                foreach(var origin in points)
                {
                    if(foreign.Count>0 && foreign.Contains(origin)!=(owner==1)) continue;
                    field.Clear();
                    queue.Clear();
                    queue.Enqueue(origin);
                    while(queue.Count>0 && field.Count<limit)
                    {
                        var source=queue.Dequeue();
                        List<Vector3> spots;
                        if(!around.TryGetValue(source,out spots))
                        {
                            around[source]=spots=new List<Vector3>();
                            var q=Maths.SphericalRotation(source,0);
                            for(int j=0;j<48*WindRings.Length;j++)
                            {
                                if(work>=WindSlice) { work=0; yield return 1; }
                                work++;
                                float angle=j*2.399963f,ring=WindRings[j/48];
                                var spot=planet.aux.Snap(source+q*new Vector3(ring*Mathf.Cos(angle),0,ring*Mathf.Sin(angle)),true);
                                float step=(spot-source).magnitude;
                                if(step<WindStep || step>reach || (spot-center).sqrMagnitude<32*32) continue;
                                bool open;
                                if(!free.TryGetValue(spot,out open))
                                {
                                    var node=new PowerSimulation.Node { Position=Position(spot), Wind=true, Cover=d.powerCoverRadius,
                                        Connect=d.powerConnectDistance,Clearance=Clearance(d) };
                                    work+=2;
                                    free[spot]=open=!crowded(node) && !ConflictsWithPendingWind(node) && !NearWell(spot);
                                }
                                if(open) spots.Add(spot);
                            }
                        }
                        foreach(var pos in spots)
                        {
                            if(field.Count>=limit) break;
                            if(work>=WindSlice) { work=0; yield return 1; }
                            work++;
                            if((pos-origin).sqrMagnitude>span*span || !seen.Add(pos)) continue;
                            if(AutomationActor.IsCompanion && EnemyGround.Skip(factory,pos,"wind"))
                            { quote.FogSkipped=true; continue; }
                            bool close=false;
                            foreach(var t in field)
                                if((t.lpos-pos).sqrMagnitude<WindStep*WindStep) { close=true; break; }
                            if(close) continue;
                            work+=pass==0 ? 8 : 2;
                            if(lane && !WindLane(pos) || pass==0 && !Coast(pos) || keep>0 && RowRank(pos)<keep) continue;
                            bool fits;
                            if(!clear.TryGetValue(pos,out fits))
                            {
                                work+=120;
                                clear[pos]=fits=(district==null || district.Loss(pos,Clearance(d))<=0) && CanPlace(item,pos,reserved);
                            }
                            if(!fits) continue;
                            var rot=Maths.SphericalRotation(pos,0);
                            field.Add(new BuildPreview {item=item,desc=d,lpos=pos,lpos2=pos,lrot=rot,lrot2=rot,
                                condition=EBuildCondition.Ok,parameters=new int[0]});
                            queue.Enqueue(pos);
                        }
                    }
                    float walked; Vector3 approach;
                    work+=4;
                    if(field.Count>=(quote.Target>0 ? limit : pass<3 ? 24 : 30) && (fallback==null || field.Count>fallback.Length))
                    {
                        yield return 0;
                        var layout=field.ToArray();
                        if(SurfaceSupply.KeepsMiners(factory,layout) && MuzzleClearance.Layout(factory,layout) && LandingGround.Fits(factory,layout) &&
                            SurfaceGround.TryApproach(planet,AutomationActor.Current.position,field[0].lpos,5,out approach,out walked))
                        {
                            quote.Stand=approach;
                            fallback=layout;
                            if(quote.Target>0 || field.Count>=Math.Min(80,limit) || !StockedWind && field.Count>=(pass==0 ? 60 : 30))
                            {
                                if(privateField) UnityEngine.Debug.Log("DSP Layout Planner site search: wind ground stage="+stage+" count="+fallback.Length);
                                quote.Parts=fallback;
                                yield break;
                            }
                        }
                    }
                    if(fallback!=null && ++alternatives>=72) break;
                    if(work>=WindSlice) { work=0; yield return 1; }
                }
                // A smaller field on water is still better than a large one
                // on the ground of the next factory rows.
                if(fallback!=null)
                {
                    if(privateField) UnityEngine.Debug.Log("DSP Layout Planner site search: wind ground stage="+stage+" count="+fallback.Length);
                    quote.Parts=fallback;
                    yield break;
                }
            }
        }
        internal int CoveredGrid(BuildPreview[] layout)
        {
            int[] ids = Loads(layout,1,null).Select(load=>existing.Where(n=>
                n.Position.DistanceSquared(load.Position)<=n.Cover*n.Cover).Select(n=>n.Network)
                .DefaultIfEmpty(0).Min()).Distinct().ToArray();
            return ids.Length==1 ? ids[0] : 0;
        }
        // Reserve peak spray power when the quote wins, before fetching
        // the kit. A recycled entity index must not inherit a reservation.
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<PlanetFactory,Dictionary<int,long>>
            sprayPower=new System.Runtime.CompilerServices.ConditionalWeakTable<PlanetFactory,Dictionary<int,long>>();
        internal static bool BookSpray(PlanetFactory f,int[] machines,bool book)
        {
            if(book && machines.Any(i=>i<=0 || i>=f.entityCursor || f.entityPool[i].id!=i ||
                FactoryStock.Generation(f,i)<=0)) return false;
            var booked=sprayPower.GetOrCreateValue(f);
            foreach(int i in machines)
                if(book) booked[i]=FactoryStock.Generation(f,i);
                else booked.Remove(i);
            return true;
        }
        private static long ConsumerLoad(PlanetFactory f,PowerConsumerComponent c)
        {
            long work=Math.Max(c.workEnergyPerTick,c.idleEnergyPerTick);
            if(c.entityId<=0 || c.entityId>=f.entityCursor) return work;
            if(FactoryStock.Foreign(f,c.entityId))
            {
                var meter=CurrentMeter(f.powerSystem,c.networkId,c.id,c.entityId);
                if(meter!=null && meter.Grid>0 && meter.Rated!=c.workEnergyPerTick && PlayerStock.Grown(f)) return work;
                long actual=meter==null ? Math.Max(0L,c.requiredEnergy) : meter.Average;
                return meter!=null && GameMain.gameTick<meter.Ready && PlayerStock.Grown(f) ?
                    Math.Max(work,actual+actual/5) : actual+actual/5;
            }
            bool grown=PlayerStock.Grown(f);
            work=OwnRating(f,c,work,grown);
            if(!grown) return work;
            return MatureConsumer(f,c,work);
        }
        private static long OwnRating(PlanetFactory f,PowerConsumerComponent c,long work,bool grown)
        {
            if(!grown && AutoBuilder.CellPart(f,c.entityId)) return c.idleEnergyPerTick;
            var e=f.entityPool[c.entityId];
            int extra=e.assemblerId>0 ? f.factorySystem.assemblerPool[e.assemblerId].extraPowerRatio :
                e.labId>0 ? f.factorySystem.labPool[e.labId].extraPowerRatio : 0;
            Dictionary<int,long> booked;
            long stamp;
            if((e.assemblerId>0 || e.labId>0) && sprayPower.TryGetValue(f,out booked) &&
                booked.TryGetValue(c.entityId,out stamp) && stamp==FactoryStock.Generation(f,c.entityId))
                extra=Math.Max(extra,Cargo.powerTable[LDB.items.Select(1143).Ability]);
            return work+work*extra/1000;
        }
        private static long MatureConsumer(PlanetFactory f,PowerConsumerComponent c,long work)
        {
            var ps=f.powerSystem;
            SharedGrid s;
            OwnMeter m;
            long now=GameMain.gameTick,observed=Math.Max(0L,c.requiredEnergy);
            if(c.networkId>0 && c.networkId<ps.netCursor && ps.netPool[c.networkId]!=null &&
                sharedPower.TryGetValue(ps.netPool[c.networkId],out s) && s.Mature && now>=s.Sample && now-s.Sample<=300)
            {
                if(!s.Home.Own.TryGetValue(c.id,out m) || m.Entity!=c.entityId || m.Last!=s.Sample || m.Rated!=c.workEnergyPerTick ||
                    m.Serial!=FactoryStock.Generation(f,c.entityId) || now<m.Ready) return work;
                observed=m.Partial ? Math.Max(observed,m.Average) : m.Peak;
            }
            else
            {
                SharedHome home;
                if(sharedHomes.TryGetValue(f,out home) && home.Own.TryGetValue(c.id,out m) && now<m.Ready &&
                    m.Entity==c.entityId && m.Rated==c.workEnergyPerTick && m.Serial==FactoryStock.Generation(f,c.entityId)) return work;
            }
            return Math.Min(work,observed+observed/5);
        }
        internal static long Design(PlanetFactory f, PowerNetwork net)
        {
            if(PlayerStock.Grown(f)) return MatureDemand(f,net,Firm(f,net),0);
            return OpeningDemand(f,net,0,false);
        }

        private const double OpeningReserve=1.25;
        private const long NewMachineTicks=30*3600L;
        private sealed class Service
        {
            internal int Entity;
            internal long Serial,First,Last,Rated;
            internal bool Worked;
        }
        // No reading is taken while the companion is in the air. A short flight must not
        // throw away the readings of the last hour.
        private const long OpeningGap=36000;
        private sealed class OpeningGrid
        {
            internal readonly OwnMeter Draw=new OwnMeter();
            internal readonly Dictionary<int,Service> Machines=new Dictionary<int,Service>();
            internal long Rated,Young,Other,LowSince=-1,Checked,ClearSince=-1;
            internal bool Pending,Awake;
            // No new order before this tick: a short while after a refusal, longer after a started job.
            internal long Rest;
            internal bool Ready { get { return !Draw.Partial && Draw.Last-Draw.Ready>=20*3600L; } }
            internal void Record(PlanetFactory f,PowerConsumerComponent c,long tick)
            {
                Service m;
                long serial=FactoryStock.Generation(f,c.entityId);
                if(!Machines.TryGetValue(c.id,out m) || m.Entity!=c.entityId || m.Serial!=serial ||
                    m.Rated!=c.workEnergyPerTick || tick-m.Last>OpeningGap)
                    Machines[c.id]=m=new Service{Entity=c.entityId,Serial=serial,First=tick,Rated=c.workEnergyPerTick};
                m.Last=tick;
                if(c.requiredEnergy>c.idleEnergyPerTick) m.Worked=true;
                long work=OwnRating(f,c,Math.Max(c.workEnergyPerTick,c.idleEnergyPerTick),false);
                if(f.entityPool[c.entityId].stationId>0) work=Math.Min(work,25000L);
                Rated+=work;
                if(serial<=0 || tick-m.First<NewMachineTicks) Young+=work;
                else if(!m.Worked) Young+=work/4;
            }
            internal long Book(long rated,long young)
            {
                return Ready ? Math.Min(rated,(long)Math.Ceiling(Draw.Peak*OpeningReserve)+young) : rated;
            }
        }
        private static long OpeningDemand(PlanetFactory f,PowerNetwork net,int exclude,bool full)
        {
            return OpeningLoad(f,net,exclude,full,0);
        }
        // flat: what one station counts instead of its rating. The rating is what a full recharge
        // draws for half a minute, and the measured peak holds the real charging already.
        private static long OpeningLoad(PlanetFactory f,PowerNetwork net,int exclude,bool full,long flat)
        {
            SharedGrid s=null;
            long now=GameMain.gameTick;
            var o=!full && sharedPower.TryGetValue(net,out s) && !s.Mature && now>=s.Sample &&
                now-s.Sample<=OpeningGap ? s.Opening : null;
            long rated=0,young=0,other=0;
            var ps=f.powerSystem;
            foreach(int id in net.consumers.Distinct())
            {
                if(id<=0 || id==exclude || id>=ps.consumerCursor || id>=ps.consumerPool.Length) continue;
                var c=ps.consumerPool[id];
                if(c.id!=id || c.networkId!=net.id) continue;
                if(o==null || !o.Ready) { rated+=ConsumerLoad(f,c); continue; }
                long serial=FactoryStock.Generation(f,c.entityId);
                if(serial<=0 && FactoryStock.Foreign(f,c.entityId)) { other+=ConsumerLoad(f,c); continue; }
                if(c.entityId<=0 || c.entityId>=f.entityCursor) { other+=ConsumerLoad(f,c); continue; }
                long work=OwnRating(f,c,Math.Max(c.workEnergyPerTick,c.idleEnergyPerTick),false);
                if(flat>0 && f.entityPool[c.entityId].stationId>0) work=Math.Min(work,flat);
                rated+=work;
                // Recheck the live list. A paid preview can become a consumer between samples.
                Service m;
                if(!o.Machines.TryGetValue(id,out m) || m.Last!=o.Draw.Last || m.Entity!=c.entityId ||
                    m.Rated!=c.workEnergyPerTick || m.Serial<=0 || m.Serial!=serial ||
                    now-m.First<NewMachineTicks) young+=work;
                // It stood for half an hour without its material. A quarter stays booked.
                else if(!m.Worked) young+=work/4;
            }
            if(o==null || !o.Ready) return rated;
            long booked=o.Book(rated,young);
            if(exclude==0 && (rated-booked)*10>rated+other && (s.BookLog<0 || now-s.BookLog>=36000))
            {
                s.BookLog=now;
                UnityEngine.Debug.Log("DSP Layout Planner site search: load book tick="+now+" grid="+net.id+
                    " ratedMW="+(rated+other)*.00006+" peakMW="+o.Draw.Peak*.00006+" youngMW="+young*.00006+
                    " bookedMW="+(booked+other)*.00006+" capacityMW="+net.energyCapacity*.00006+
                    " samples="+(1+(o.Draw.Last-o.Draw.Ready)/300));
            }
            return booked+other;
        }
        private static long MatureDemand(PlanetFactory f,PowerNetwork net,long capacity,int exclude)
        {
            SharedGrid s;
            long now=GameMain.gameTick;
            bool sampled=sharedPower.TryGetValue(net,out s) && s.Mature && now>=s.Sample && now-s.Sample<=300;
            long load;
            if(sampled && s.Quoted==s.Sample && s.Size==net.consumers.Count) load=s.Load;
            else
            {
                load=net.consumers.Distinct().Sum(id=>{
                    if(id<=0 || id>=f.powerSystem.consumerCursor) return 0L;
                    var c=f.powerSystem.consumerPool[id];
                    return c.id==id && c.networkId==net.id ? ConsumerLoad(f,c) : 0L;
                });
                if(sampled) { s.Load=load; s.Size=net.consumers.Count; s.Quoted=s.Sample; }
            }
            long total=load+capacity/20;
            if(exclude>0 && exclude<f.powerSystem.consumerCursor)
            {
                var c=f.powerSystem.consumerPool[exclude];
                if(c.id==exclude && c.networkId==net.id) total=Math.Max(capacity/20,total-ConsumerLoad(f,c));
            }
            if(sampled && exclude==0 && s.Whole!=null && !s.Whole.Partial && s.Whole.Entity==net.id)
                total=Math.Max(total,s.Whole.Peak+s.Young+capacity/20);
            if(sampled && exclude==0 && s.Whole!=null && (s.Count>0 || total>load+capacity/20) &&
                (s.Logged<0 || now-s.Logged>=36000 || Math.Abs(s.Reported-total)>s.Reported/5))
            {
                s.Logged=now; s.Reported=total;
                UnityEngine.Debug.Log("DSP Layout Planner site search: honest demand grid="+net.id+
                    " firmMW="+capacity*.00006+" designMW="+s.Design*.00006+" demandMW="+total*.00006+" loadMW="+load*.00006+
                    " requiredMW="+net.energyRequired*.00006+" own="+s.Count+" fresh="+s.Fresh+
                    " youngMW="+s.Young*.00006+" peakTicks="+(s.Sample-s.Whole.Ready)+
                    " peakMW="+(s.Whole.Partial ? -1 : s.Whole.Peak*.00006));
            }
            return total;
        }
        // The planner and the mine need no site geometry, fuel-line search or poles.
        internal static long HomeReserve(PlanetFactory f,out int main)
        {
            main=0;
            var ps=f==null ? null : f.powerSystem;
            if(ps==null || ps.netPool==null || ps.consumerPool==null || ps.genPool==null) return 0;
            long best=-1;
            for(int i=1;i<ps.netCursor && i<ps.netPool.Length;i++)
            {
                var net=ps.netPool[i];
                if(net==null || net.id!=i || net.generators==null || net.consumers==null) continue;
                long capacity=Firm(f,net);
                if(capacity>best) { main=i; best=capacity; }
            }
            return main==0 ? 0 : best-MatureDemand(f,ps.netPool[main],best,0);
        }
        // Same selection and load as HomeReserve. Keep IDs, never a live
        // network enumerator, across ticks. An invalid quote has no callback.
        internal static IEnumerable<int> ReserveSteps(PlanetFactory f,Action<int,long> ready,Action<string,long> trace)
        {
            var ps=f.powerSystem;
            if(ps==null || ps.netPool==null || ps.genPool==null || ps.consumerPool==null) yield break;
            // Somebody who builds adds parts every few ticks. Each ID is checked
            // when it is read, new parts count from the next sample.
            Func<bool> valid=()=>f.powerSystem==ps && ps.netPool!=null && ps.genPool!=null && ps.consumerPool!=null;
            int main=0,work=0;
            long best=-1;
            PowerNetwork winner=null;
            var seen=new HashSet<int>();
            long began=System.Diagnostics.Stopwatch.GetTimestamp();
            for(int i=1;i<ps.netCursor && i<ps.netPool.Length;i++)
            {
                var net=ps.netPool[i];
                if(net==null || net.id!=i || net.generators==null || net.consumers==null) continue;
                long capacity=0;
                var ids=net.generators.ToArray();
                seen.Clear();
                foreach(int id in ids)
                {
                    if(id>0 && id<ps.genCursor && id<ps.genPool.Length && ps.genPool[id].id==id &&
                        ps.genPool[id].networkId==i && seen.Add(id))
                        capacity+=QuoteCapacity(f,id,trace);
                    if(++work<128) continue;
                    trace("plan.grid.generators",began);
                    yield return 0;
                    if(!valid() || i>=ps.netPool.Length || ps.netPool[i]!=net || net.id!=i || net.generators==null) yield break;
                    began=System.Diagnostics.Stopwatch.GetTimestamp();
                    work=0;
                }
                trace("plan.grid.generators",began);
                began=System.Diagnostics.Stopwatch.GetTimestamp();
                capacity+=NaturalPower.SolarCapacity(f,net,true)+Discharge(ps,net);
                trace("plan.grid.solar",began);
                if(capacity>best) { main=i; best=capacity; winner=net; }
                began=System.Diagnostics.Stopwatch.GetTimestamp();
            }
            if(main==0) { ready(0,0); yield break; }
            yield return 0;
            if(!valid() || main>=ps.netPool.Length || ps.netPool[main]!=winner || winner.id!=main || winner.consumers==null) yield break;
            began=System.Diagnostics.Stopwatch.GetTimestamp();
            SharedGrid s;
            long now=GameMain.gameTick;
            bool sampled=sharedPower.TryGetValue(winner,out s) && s.Mature && now>=s.Sample && now-s.Sample<=300;
            long sample=sampled ? s.Sample : -1;
            long load=0;
            if(!sampled || s.Quoted!=sample || s.Size!=winner.consumers.Count)
            {
                var ids=winner.consumers.ToArray();
                seen.Clear();
                work=0;
                foreach(int id in ids)
                {
                    if(id>0 && id<ps.consumerCursor && id<ps.consumerPool.Length && seen.Add(id))
                    {
                        var c=ps.consumerPool[id];
                        if(c.id==id && c.networkId==main) load+=ConsumerLoad(f,c);
                    }
                    if(++work<256) continue;
                    trace("plan.grid.consumers",began);
                    yield return 0;
                    if(!valid() || main>=ps.netPool.Length || ps.netPool[main]!=winner || winner.id!=main ||
                        winner.consumers==null) yield break;
                    if(sampled && (s.Sample!=sample || !s.Mature || GameMain.gameTick-sample>300)) yield break;
                    began=System.Diagnostics.Stopwatch.GetTimestamp();
                    work=0;
                }
                if(sampled && (s.Quoted!=sample || s.Size!=winner.consumers.Count))
                { s.Load=load; s.Size=winner.consumers.Count; s.Quoted=sample; }
            }
            long demand=sampled ? MatureDemand(f,winner,best,0) : load+best/20;
            trace("plan.grid.consumers",began);
            ready(main,best-demand);
        }
        internal static long Firm(PlanetFactory f, PowerNetwork net)
        {
            return net.generators.Distinct().Where(i=>i>0 && i<f.powerSystem.genCursor &&
                f.powerSystem.genPool[i].networkId==net.id).Sum(i=>FirmCapacity(f,i)) +
                NaturalPower.SolarCapacity(f,net,true) + Discharge(f.powerSystem,net);
        }
        // Exchangers that empty shipped accumulators. The capacity of the grid leaves them out.
        private static long Discharge(PowerSystem ps,PowerNetwork net)
        {
            if(net.exchangers==null || ps.excPool==null) return 0;
            long sum=0;
            foreach(int i in net.exchangers)
                if(i>0 && i<ps.excCursor && ps.excPool[i].id==i && ps.excPool[i].state<=-1f)
                    sum+=Math.Max(0L,ps.excPool[i].capsCurrentTick);
            return sum;
        }
        // A mine of the companion can hang on a grid that a person runs. Only the
        // consumers next to the mine count at full load, the rest as they draw now.
        internal static bool Carries(PlanetFactory f,int grid,int consumer,UnityEngine.Vector3 mine)
        {
            var ps=f.powerSystem;
            if(ps==null || ps.netPool==null || grid<=0 || grid>=ps.netCursor || consumer<=0 || consumer>=ps.consumerCursor) return false;
            var net=ps.netPool[grid];
            if(net==null || net.id!=grid || net.consumers==null || net.generators==null) return false;
            if(PlayerStock.Grown(f))
            {
                long capacity=Firm(f,net);
                return capacity>=MatureDemand(f,net,capacity,0);
            }
            long passing=Discharge(ps,net);
            bool foreign=passing>0 || net.consumers.Count>60;
            foreach(int i in net.generators)
            {
                if(foreign) break;
                if(i<=0 || i>=ps.genCursor) continue;
                var g=ps.genPool[i];
                foreign=g.id==i && !g.wind && !g.photovoltaic && !g.geothermal;
            }
            if(!foreign) return false;
            long own=0,other=0;
            foreach(int i in net.consumers)
            {
                if(i<=0 || i>=ps.consumerCursor) continue;
                var c=ps.consumerPool[i];
                if(c.id!=i || c.entityId<=0 || c.entityId>=f.entityCursor) continue;
                if(i==consumer || (f.entityPool[c.entityId].pos-mine).sqrMagnitude<120f*120f) own+=Math.Max(c.workEnergyPerTick,c.requiredEnergy);
                else other+=Math.Max(0L,c.requiredEnergy);
            }
            return net.energyCapacity+passing>=own+other+other/5;
        }
        // What a grid could still deliver on top of everything it feeds now.
        internal static long Spare(PlanetFactory f,int consumer)
        {
            var ps=f==null ? null : f.powerSystem;
            if(ps==null || ps.netPool==null || ps.consumerPool==null || consumer<=0 || consumer>=ps.consumerCursor || ps.consumerPool[consumer].id!=consumer) return 0;
            int grid=ps.consumerPool[consumer].networkId;
            var net=grid>0 && grid<ps.netCursor ? ps.netPool[grid] : null;
            if(net!=null && net.id==grid && PlayerStock.Grown(f))
            {
                if(net.generators==null || net.consumers==null || ps.genPool==null) return 0;
                long capacity=Firm(f,net);
                return capacity-MatureDemand(f,net,capacity,0);
            }
            return net==null || net.id!=grid ? 0 : Math.Max(0,net.energyCapacity+Discharge(ps,net)-net.energyRequired);
        }
        // A cold r41 line must be payable before the first 2211 is hot. On
        // grids with an intact service window reserve the observed peak plus
        // restart headroom. Never relax the public design or firm ledgers.
        internal static long StarterDemand(long design,long firmPower,long peak,long floor)
        {
            if (peak<=0 || floor<=0 || firmPower<=0 || peak>=floor || peak>=firmPower) return design;
            return Math.Min(design,PhaseADecisions.GridQuote.Required(peak));
        }

        internal static SurfacePower Starter(PlanetData world,GameHistoryData history)
        {
            var quote=new SurfacePower(world,history) { StartingFuel=true };
            var owner=RemoteIndustry.Current;
            if (PlayerStock.Grown(world.factory) || owner==null || !owner.ScalingSupply || !owner.Campaign.Local(world.factory)) return quote;
            var system=world.factory.powerSystem;
            foreach (int grid in quote.demand.Keys.ToArray())
            {
                long peak,low;
                var net=system.netPool[grid];
                if (!StableWindow(net,GameMain.gameTick,out peak,out low)) continue;
                quote.demand[grid]=StarterDemand(quote.demand[grid],quote.firm[grid],peak,low);
            }
            return quote;
        }
        internal bool CanRunTurn(BuildPreview miner,BuildPreview[] parts)
        {
            var nodes=parts.Where(p=>p.desc.isPowerNode).Select(p=>PowerNode(p.item,p.lpos)).ToArray();
            var loads=Loads(new[]{miner},1,null);
            var nearby=existing.Where(n=>nodes.Any(p=>WouldConnect(n,p)) ||
                loads.Any(l=>n.Position.DistanceSquared(l.Position)<=n.Cover*n.Cover)).ToArray();
            var spare=nearby.Select(n=>n.Network).Distinct().ToDictionary(id=>id,id=>firm[id]-demand[id]);
            return loads.Length==1 && PowerSimulation.CanServe(nearby,spare,loads.Concat(disconnected.Where(l=>
                nodes.Any(n=>n.Position.DistanceSquared(l.Position)<=n.Cover*n.Cover))).ToArray(),nodes);
        }

        internal bool StartingFuel;
        internal bool MeetsMargin(FactoryPowerSite site, BuildPreview[] additions)
        {
            if (site!=null && site.Margins!=null) site.Margins.Clear();
            if (!Scoped || stockedStudy) return true;
            if (additions==null || site==null || site.Production==null) return false;
            var parts=site.Production.Concat(additions).Distinct().ToArray();
            var nodes=new List<PowerSimulation.Node>();
            var spent=new HashSet<int>();
            foreach (var part in parts.Where(p=>p.desc.isPowerNode))
            {
                var node=PowerNode(part.item,part.lpos);
                if (part.desc.isPowerGen && !node.Wind)
                {
                    var arm=parts.FirstOrDefault(p=>p.desc.isInserter && p.output==part);
                    if (arm!=null && arm.parameters!=null && arm.parameters.Length>0)
                    {
                        var fuel=fuelLines.FirstOrDefault(l=>l.Pickup==arm.inputObjId &&
                            l.Plant.ID==part.item.ID && l.Fuel.ID==arm.filterId);
                        if (fuel==null || !spent.Add(fuel.SourceEntity)) return false;
                        // NetCapacity already subtracts the arm. It is counted as a consumer below.
                        node.Generation=Math.Max(0,fuel.NetCapacity(arm.item,arm.parameters[0]) +
                            Math.Max(arm.desc.workEnergyPerTick,arm.desc.idleEnergyPerTick));
                    }
                }
                nodes.Add(node);
            }
            var loads=Loads(parts,1,null).Concat(disconnected).Concat(Phase.Pending(parts)).ToArray();
            var nearby=existing.Where(n=>nodes.Any(p=>WouldConnect(n,p)) ||
                loads.Any(l=>n.Position.DistanceSquared(l.Position)<=n.Cover*n.Cover)).ToArray();
            if (StartingFuel)
                return PowerSimulation.StartingCircuit(nearby,firm,demand,loads,nodes.ToArray(),site.Margins);
            return PowerSimulation.WithMargin(nearby,firm,demand,loads,nodes.ToArray(),site.Margins);
        }

        private readonly List<PowerSimulation.Node> existing = new List<PowerSimulation.Node>();
        private readonly List<PowerSimulation.Load> disconnected = new List<PowerSimulation.Load>();
        private readonly Dictionary<int, long> firm = new Dictionary<int, long>();
        private readonly Dictionary<int, long> demand = new Dictionary<int, long>();
        private readonly bool stockedStudy;

        // Sample requests before brownout scaling. Generation is the
        // native amount produced, not the nameplate or fuel inventory.
        private sealed class Meter
        {
            private readonly long[] history=new long[24];
            private int cursor,count;
            private long total,last=-1;
            internal long Ready,Rated;
            internal int Entity,Grid;
            internal long Average { get { return count==0 ? 0 : total/count; } }
            internal void Add(long value,int entity,long tick)
            {
                if(entity!=Entity || tick<=last || tick-last>300)
                { count=cursor=0; total=0; Entity=entity; }
                if(count==history.Length) total-=history[cursor];
                else count++;
                total+=history[cursor]=Math.Max(0L,value);
                cursor=(cursor+1)%history.Length;
                last=tick;
            }
        }

        // Decreasing queue of two-minute means. Equal readings share one entry.
        private sealed class OwnMeter
        {
            private struct Reading { internal long Tick,Value; }
            private readonly List<Reading> peaks=new List<Reading>();
            private readonly Meter mean=new Meter();
            internal int Entity,Grid;
            internal long Ready,Last,Serial,Rated;
            private int samples;
            internal long Peak { get { return peaks[0].Value; } }
            internal bool Partial { get { return peaks.Count==0; } }
            internal long Average { get { return mean.Average; } }
            internal void Add(PowerConsumerComponent c,long serial,long tick,bool first)
            {
                Grid=c.networkId; Rated=c.workEnergyPerTick;
                AddReading(c.entityId,c.requiredEnergy,serial,tick,first);
            }
            internal void AddReading(int entity,long required,long serial,long tick,bool first)
            {
                Entity=entity; Serial=serial; Last=tick;
                mean.Add(required,Entity,tick);
                long value=mean.Average;
                if(first) Ready=tick;
                // A partial window after load is an estimate, not an hour-long peak.
                if(samples<24 && ++samples<24) return;
                while(peaks.Count>0 && tick-peaks[0].Tick>=216000) peaks.RemoveAt(0);
                while(peaks.Count>0 && peaks[peaks.Count-1].Value<=value) peaks.RemoveAt(peaks.Count-1);
                peaks.Add(new Reading{Tick=tick,Value=value});
            }
        }
        private sealed class SharedGrid
        {
            internal readonly Dictionary<int,Meter> Meters=new Dictionary<int,Meter>();
            internal SharedHome Home;
            internal int Consumers;
            internal readonly Meter Required=new Meter(),Capacity=new Meter();
            internal OwnMeter Whole;
            internal OpeningGrid Opening;
            internal long BookLog=-1;
            internal bool Mature;
            internal int Count,Fresh;
            internal long Design,Logged=-1,Reported,Quoted=-1,Load,Young;
            internal int Size;
            internal readonly Meter Gap=new Meter();
            internal long Sample=-1,Shortage;
            internal long FirmTick=-1,SampleFirm;
            internal bool Announced;
            internal int Generators;
            internal long Ordered=-1;
            internal void Record(int key,int entity,long value,long tick)
            {
                Meter m;
                if(!Meters.TryGetValue(key,out m)) Meters[key]=m=new Meter();
                if(!Mature) m.Ready=0;
                m.Add(value,entity,tick);
            }
        }
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<PowerNetwork,SharedGrid> sharedPower=
            new System.Runtime.CompilerServices.ConditionalWeakTable<PowerNetwork,SharedGrid>();

        internal static object NetworkBook(PowerNetwork net)
        {
            return sharedPower.GetOrCreateValue(net);
        }
        internal static void ForgetNetwork(PowerNetwork net)
        {
            sharedPower.Remove(net);
            studyLoads.Remove(net);
        }

        private static long Measured(PowerSystem ps,int grid,int key,int entity,long current)
        {
            var meter=CurrentMeter(ps,grid,key,entity);
            return meter==null ? Math.Max(0L,current) : meter.Average;
        }
        private static Meter CurrentMeter(PowerSystem ps,int grid,int key,int entity)
        {
            SharedGrid s;
            Meter m;
            if(ps!=null && ps.netPool!=null && grid>0 && grid<ps.netCursor && grid<ps.netPool.Length && ps.netPool[grid]!=null &&
                sharedPower.TryGetValue(ps.netPool[grid],out s) && s.Sample<=GameMain.gameTick &&
                GameMain.gameTick-s.Sample<=300 && (s.Mature && key>0 ? s.Home.Meters : s.Meters).TryGetValue(key,out m) &&
                m.Entity==entity)
                return m;
            return null;
        }

        // Consumer ids survive network merges. Generators and young-home readings stay on the grid.
        private sealed class SharedHome
        {
            internal long Seen=-1,Sample=-1,Pruned=-1;
            internal long ServiceTick=-1;
            internal int Seconds,Below97,Below90;
            internal readonly Dictionary<int,Meter> Meters=new Dictionary<int,Meter>();
            internal readonly Dictionary<int,OwnMeter> Own=new Dictionary<int,OwnMeter>();
            internal readonly List<OwnMeter> Young=new List<OwnMeter>();
        }
        internal static long LastBlockPlan=-1;
        private static bool LiveConsumer(PowerSystem ps,int id,int entity)
        {
            return id>0 && id<ps.consumerCursor && id<ps.consumerPool.Length &&
                ps.consumerPool[id].id==id && ps.consumerPool[id].entityId==entity;
        }
        internal static void PruneMeters(PlanetFactory f,long tick)
        {
            SharedHome home;
            if(f==null || tick==LastBlockPlan || !sharedHomes.TryGetValue(f,out home) ||
                home.Pruned>=0 && tick-home.Pruned<36000) return;
            var ps=f.powerSystem;
            if(ps==null || ps.consumerPool==null) return;
            home.Pruned=tick;
            var stale=new List<int>();
            foreach(var p in home.Own)
                if(!LiveConsumer(ps,p.Key,p.Value.Entity)) stale.Add(p.Key);
            foreach(int id in stale) home.Own.Remove(id);
            stale.Clear();
            foreach(var p in home.Meters)
                if(!LiveConsumer(ps,p.Key,p.Value.Entity)) stale.Add(p.Key);
            foreach(int id in stale) home.Meters.Remove(id);
        }
        internal static bool RanDry(PlanetFactory f,int entity)
        {
            var ps=f==null ? null : f.powerSystem;
            if(ps==null || ps.genPool==null || ps.netPool==null || f.entityPool==null ||
                entity<=0 || entity>=f.entityCursor || f.entityPool[entity].id!=entity ||
                f.entityPool[entity].protoId!=2211 || !FactoryStock.Foreign(f,entity)) return false;
            int k=f.entityPool[entity].powerGenId;
            if(k<=0 || k>=ps.genCursor || k>=ps.genPool.Length) return false;
            var g=ps.genPool[k];
            return g.id==k && g.entityId==entity && g.fuelCount<=0 && g.fuelEnergy<=0 &&
                Measured(ps,g.networkId,-k,entity,0)>0;
        }
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<PlanetFactory,SharedHome> sharedHomes=
            new System.Runtime.CompilerServices.ConditionalWeakTable<PlanetFactory,SharedHome>();
        internal static void SaveYoung(PlanetFactory f,BlockRecord power)
        {
            SharedHome home;
            if(f==null || !sharedHomes.TryGetValue(f,out home) || home.Young.Count==0 || !PlayerStock.Grown(f)) return;
            foreach(var m in home.Young)
            try
            {
                if(m.Ready<=GameMain.gameTick || FactoryStock.Generation(f,m.Entity)!=m.Serial) continue;
                var ids=new[]{m.Entity};
                var proof=FactoryStock.Proof(f,ids);
                var a=power.Add("young",ids);
                a.T=new[]{m.Serial,m.Ready,m.Rated}; a.Bytes=proof;
            }
            catch(Exception) { }
        }
        internal static void LoadYoung(PlanetFactory f,BlockRecord power)
        {
            var ps=f==null ? null : f.powerSystem;
            if(ps==null || ps.consumerPool==null || f.entityPool==null || power.Get("young")==null || !PlayerStock.Grown(f)) return;
            var home=sharedHomes.GetOrCreateValue(f);
            long now=GameMain.gameTick;
            int restored=0;
            foreach(var a in power.All("young").Take(400))
            try
            {
                if(a.I.Length!=1 || a.T.Length!=3 || a.T[0]<=0 || a.T[1]<=now || a.T[1]-now>648000) continue;
                int id=a.I[0];
                long serial=FactoryStock.Generation(f,id);
                // LoadPaid renumbers generations. Only an intact identity proof can bridge that change.
                if(serial<=0 || serial!=a.T[0] && !FactoryStock.ValidProof(f,a)) continue;
                int i=f.entityPool[id].powerConId;
                if(i<=0 || i>=ps.consumerCursor || i>=ps.consumerPool.Length) continue;
                var c=ps.consumerPool[i];
                if(c.id!=i || c.entityId!=id || c.workEnergyPerTick!=a.T[2]) continue;
                var m=home.Own[i]=new OwnMeter{Entity=id,Serial=serial,Ready=a.T[1],Rated=a.T[2],Last=now};
                if(home.Young.Count<400) home.Young.Add(m);
                restored++;
            }
            catch(Exception) { }
            UnityEngine.Debug.Log("DSP Layout Planner site search: power young restored="+restored);
        }
        internal static bool SharedHomeGrid(PlanetFactory f,long tick)
        {
            SharedHome home;
            return f!=null && sharedHomes.TryGetValue(f,out home) && home.Seen>=0 && tick>=home.Seen && tick-home.Seen<=300;
        }

        private static void SampleShared(PlanetFactory f,PowerNetwork net,long tick)
        {
            var ps=f.powerSystem;
            var s=sharedPower.GetOrCreateValue(net);
            if(tick==s.Sample) return;
            bool first=!s.Mature || tick<s.Sample || tick-s.Sample>300;
            bool tracked=s.Mature && s.Sample>=0 && tick>s.Sample && tick-s.Sample<=648000;
            bool kept=tracked && tick-s.Sample<=216000;
            s.Mature=PlayerStock.Grown(f);
            var owner=RemoteIndustry.Current;
            if(s.Mature || owner==null || owner.Campaign==null || owner.Campaign.Factory!=f) s.Opening=null;
            else if(s.Opening==null || tick<s.Sample || tick-s.Sample>OpeningGap || s.Opening.Draw.Entity!=net.id)
            {
                if(tick<s.Sample) s.BookLog=-1;
                s.Opening=new OpeningGrid();
            }
            var opening=s.Opening;
            long previous=opening==null ? 0 : opening.Book(opening.Rated,opening.Young);
            if(opening!=null) opening.Rated=opening.Young=opening.Other=0;
            if(tick<s.Sample || tick-s.Sample>300)
            {
                if(!tracked || !s.Mature) s.Meters.Clear();
                s.Ordered=-1; s.Announced=false;
            }
            if(first && s.Mature) s.Quoted=-1;
            s.Count=s.Fresh=0; s.Design=0;
            long young=0;
            s.Sample=tick;
            if(s.Mature)
            {
                s.Home=sharedHomes.GetOrCreateValue(f);
                if(s.Home.Sample!=tick) { s.Home.Young.Clear(); s.Home.Sample=tick; }
                s.Required.Add(net.energyRequired,net.id,tick);
                s.Capacity.Add(net.energyCapacity,net.id,tick);
            }
            long load=0;
            bool shared=false,joined=false;
            int rerated=0;
            foreach(int i in net.consumers)
            {
                if(i<=0 || i>=ps.consumerCursor || i>=ps.consumerPool.Length) continue;
                var c=ps.consumerPool[i];
                if(c.id!=i || c.networkId!=net.id || c.entityId<=0 || c.entityId>=f.entityCursor) continue;
                if(s.Mature) s.Design+=Math.Max(c.workEnergyPerTick,c.idleEnergyPerTick);
                if(!FactoryStock.Foreign(f,c.entityId))
                {
                    if(!s.Mature)
                    {
                        if(opening!=null) opening.Record(f,c,tick);
                        continue;
                    }
                    OwnMeter own;
                    long serial=FactoryStock.Generation(f,c.entityId);
                    bool known=s.Home.Own.TryGetValue(i,out own) && own.Entity==c.entityId && own.Serial==serial &&
                        own.Rated==c.workEnergyPerTick;
                    if(known && own.Grid>0 && own.Grid!=net.id) joined=true;
                    if(own!=null && own.Entity==c.entityId && own.Rated!=c.workEnergyPerTick) rerated++;
                    if(!known || tick-own.Last>300 || tick<own.Last)
                    {
                        long life=f.entityPool[c.entityId].stationId>0 ? 36000L : 648000L;
                        s.Home.Own[i]=own=new OwnMeter{Ready=known && tick>=own.Last ? own.Ready : tracked ? tick+life : tick};
                    }
                    own.Add(c,serial,tick,false);
                    s.Count++;
                    if(tick<own.Ready && !own.Partial && f.entityPool[c.entityId].stationId==0 &&
                        own.Peak*2>=Math.Max(c.workEnergyPerTick,c.idleEnergyPerTick)) own.Ready=tick;
                    if(tick<own.Ready)
                    {
                        if(serial>0 && s.Home.Young.Count<400) s.Home.Young.Add(own);
                        s.Fresh++;
                        young+=Math.Max(0L,Math.Max(c.workEnergyPerTick,c.idleEnergyPerTick)-Math.Max(0L,c.requiredEnergy));
                    }
                    continue;
                }
                shared=true;
                if(s.Mature)
                {
                    Meter meter;
                    if(!s.Home.Meters.TryGetValue(i,out meter) || meter.Entity!=c.entityId || meter.Rated!=c.workEnergyPerTick)
                    {
                        if(meter!=null && meter.Entity==c.entityId) rerated++;
                        s.Home.Meters[i]=meter=new Meter{Ready=tracked ? tick+36000 : tick,Rated=c.workEnergyPerTick};
                    }
                    else if(meter.Grid!=net.id) joined=true;
                    meter.Grid=net.id;
                    meter.Add(c.requiredEnergy,c.entityId,tick);
                    if(tick<meter.Ready)
                    {
                        s.Fresh++;
                        young+=Math.Max(0L,Math.Max(c.workEnergyPerTick,c.idleEnergyPerTick)-Math.Max(0L,c.requiredEnergy));
                    }
                }
                else
                {
                    s.Record(i,c.entityId,c.requiredEnergy,tick);
                    if(opening!=null)
                    {
                        long average=s.Meters[i].Average;
                        opening.Other+=average+average/5;
                    }
                }
                load+=Math.Max(0L,c.requiredEnergy);
            }
            if(s.Mature)
            {
                bool merge=joined && net.consumers.Count>s.Consumers;
                // The peak of the whole grid says nothing about a small rest of it.
                bool split=(long)net.consumers.Count*10<(long)s.Consumers*9;
                bool restart=!kept || s.Whole==null || s.Whole.Entity!=net.id || merge || split;
                if(restart) s.Whole=new OwnMeter();
                else if(first) s.Whole.Ready+=tick-s.Whole.Last;
                if(kept && (merge || split || first || rerated>0))
                    UnityEngine.Debug.Log("DSP Layout Planner site search: power window grid="+net.id+
                        " consumers="+s.Consumers+"->"+net.consumers.Count+" merged="+merge+
                        " observed="+(restart ? 0 : tick-s.Whole.Ready)+" fresh="+s.Fresh+" rerated="+rerated);
                s.Consumers=net.consumers.Count;
                s.Whole.AddReading(net.id,net.energyRequired,0,tick,restart);
            }
            if(opening!=null)
            {
                var meter=opening.Draw;
                long peak=opening.Ready ? meter.Peak : -1;
                meter.AddReading(net.id,Math.Max(0L,net.energyRequired-load),0,tick,meter.Entity==0);
                long booked=opening.Book(opening.Rated,opening.Young);
                if(booked+opening.Other<=Math.Min(net.energyCapacity,Firm(f,net))) opening.Awake=false;
                else if(peak>=0 && meter.Peak>peak && booked>previous) opening.Awake=true;
            }
            s.Young=young;
            if(shared) sharedHomes.GetOrCreateValue(f).Seen=tick;
            int count=0,photons=0;
            if(net.generators!=null && ps.genPool!=null)
                foreach(int i in net.generators)
                {
                    if(i<=0 || i>=ps.genCursor || i>=ps.genPool.Length) continue;
                    var g=ps.genPool[i];
                    if(g.id!=i || g.networkId!=net.id || g.entityId<=0 || g.entityId>=f.entityCursor) continue;
                    if(!FactoryStock.Foreign(f,g.entityId)) count++;
                    else if(!g.wind && !g.photovoltaic && !g.geothermal)
                    {
                        bool product=g.gamma && g.productId>0;
                        if(product) photons++;
                        s.Record(-i,g.entityId,product ? 0L : g.capacityCurrentTick,tick);
                    }
                }
            if(photons>0 && s.Mature && first)
                UnityEngine.Debug.Log("DSP Layout Planner site search: grid="+net.id+" photon receivers excluded="+photons);
            long gap=Math.Max(0L,net.energyRequired-net.energyCapacity);
            s.Gap.Add(Math.Min(load,gap),net.id,tick);
            s.Shortage=Math.Min(Math.Min(load,gap),s.Gap.Average);
            if(!s.Announced && s.Ordered>=0 && tick-s.Ordered<=216000 && count>s.Generators)
            {
                CompanionNews.Tell("coop.power");
                s.Announced=true;
                s.Ordered=-1;
            }
            s.Generators=count;
            if(s.Gap.Average==0) { s.Announced=false; s.Ordered=-1; }
        }

        // The machines of a mature home take turns. The sum of all their peaks can
        // exceed the station while a quarter of it is idle.
        private static bool Drawn(PowerNetwork net,long capacity,out long peak,out long booked)
        {
            SharedGrid s;
            long now=GameMain.gameTick;
            peak=booked=0;
            if(net==null || !sharedPower.TryGetValue(net,out s) || !s.Mature || s.Whole==null || s.Whole.Partial ||
                s.Whole.Entity!=net.id || now<s.Sample || now-s.Sample>300) return false;
            peak=Math.Max(net.energyRequired,s.Whole.Peak);
            booked=peak+s.Young+(s.Sample-s.Whole.Ready<216000 ? 3*capacity/20 : capacity/20);
            return true;
        }
        internal static long MeasuredReserve(PlanetFactory f,int grid,long honest)
        {
            var ps=f==null ? null : f.powerSystem;
            if(ps==null || ps.netPool==null || grid<=0 || grid>=ps.netCursor || grid>=ps.netPool.Length) return honest;
            var net=ps.netPool[grid];
            if(net==null || net.id!=grid || net.generators==null) return honest;
            SharedGrid s;
            if(!sharedPower.TryGetValue(net,out s) || !s.Mature || s.Whole==null || s.Whole.Partial) return honest;
            long now=GameMain.gameTick,peak,booked;
            if(s.FirmTick!=now)
            {
                s.SampleFirm=Firm(f,net);
                s.FirmTick=now;
            }
            return Drawn(net,s.SampleFirm,out peak,out booked) ? Math.Max(honest,s.SampleFirm-booked) : honest;
        }
        // Reduce only this quote. The cached demand still prices ordinary rows.
        internal void MeasureOrder(ref bool logged)
        {
            var ps=factory==null ? null : factory.powerSystem;
            if(ps==null || ps.netPool==null) return;
            foreach(var pair in firm)
            {
                int id=pair.Key;
                if(id<=0 || id>=ps.netCursor || id>=ps.netPool.Length) continue;
                var net=ps.netPool[id];
                long peak,booked;
                if(net==null || net.id!=id || !Drawn(net,pair.Value,out peak,out booked)) continue;
                long honest=demand[id];
                if(booked>=honest) continue;
                demand[id]=booked;
                if(logged) continue;
                logged=true;
                UnityEngine.Debug.Log("DSP Layout Planner site search: power order measured grid="+id+
                    " peakMW="+peak*.00006+" firmMW="+pair.Value*.00006+" honestMW="+honest*.00006+
                    " bookedMW="+booked*.00006);
            }
        }
        internal static bool ShortAverage(PowerNetwork net)
        {
            SharedGrid s;
            return net!=null && sharedPower.TryGetValue(net,out s) && s.Mature &&
                GameMain.gameTick-s.Sample<=300 && s.Required.Average>s.Capacity.Average;
        }
        internal static long SharedBudget(PowerNetwork net,bool order=false)
        {
            SharedGrid s;
            if(net==null || !sharedPower.TryGetValue(net,out s) || s.Sample>GameMain.gameTick ||
                GameMain.gameTick-s.Sample>300 || s.Shortage<=0 || net.energyCapacity>=net.energyRequired) return 0;
            if(order && !s.Announced) s.Ordered=GameMain.gameTick;
            long gap=Math.Min(s.Shortage,net.energyRequired-net.energyCapacity);
            return gap+gap/5;
        }

        // Without its charging stations the grid would have more than enough. They are patient.
        private static bool OnlyCharging(PlanetFactory f,PowerNetwork net)
        {
            long station=0;
            var ps=f.powerSystem;
            foreach(int id in net.consumers)
            {
                if(id<=0 || id>=ps.consumerCursor || id>=ps.consumerPool.Length) continue;
                var c=ps.consumerPool[id];
                if(c.id==id && c.networkId==net.id && c.entityId>0 && c.entityId<f.entityCursor &&
                    f.entityPool[c.entityId].stationId>0) station+=Math.Max(0L,c.requiredEnergy);
            }
            return station>0 && (net.energyRequired-station)*2<=net.energyCapacity;
        }

        private static void CheckService(PlanetFactory f,PowerNetwork net,long tick,ref double worst)
        {
            SharedGrid s;
            if(!sharedPower.TryGetValue(net,out s) || s.Opening==null || tick-s.Sample>300) return;
            var o=s.Opening;
            if(o.Rated>0 && net.energyRequired>0) worst=Math.Min(worst,net.consumerRatio);
            if(o.Rated==0 || net.energyRequired<=0 || net.consumerRatio>=.97 ||
                tick-o.Checked>60 || tick<o.Checked) o.LowSince=-1;
            o.Checked=tick;
            if(o.Rated>0 && net.energyRequired>0 && net.consumerRatio<.97 && o.LowSince<0) o.LowSince=tick;
            if(!o.Awake && o.LowSince<0)
            {
                o.Pending=false;
                if(o.ClearSince<0) o.ClearSince=tick;
                if(tick-o.ClearSince>=3600) o.Rest=0;
                return;
            }
            o.ClearSince=-1;
            if(tick<o.Rest || o.Pending || o.Rated<=0 || !o.Awake && tick-o.LowSince<=3600) return;
            if(!o.Awake && OnlyCharging(f,net))
            {
                o.Rest=tick+3600;
                if(tick-o.LowSince<=7200) UnityEngine.Debug.Log("DSP Layout Planner site search: load patient tick="+tick+" grid="+net.id+
                    " ratio="+net.consumerRatio+" capacityMW="+net.energyCapacity*.00006);
                return;
            }
            o.Pending=true;
            UnityEngine.Debug.Log("DSP Layout Planner site search: load short tick="+tick+" grid="+net.id+
                " awake="+o.Awake+" lowSec="+(o.LowSince<0 ? 0 : (tick-o.LowSince)/60)+
                " ratio="+net.consumerRatio+" bookedMW="+(o.Book(o.Rated,o.Young)+o.Other)*.00006+
                " capacityMW="+net.energyCapacity*.00006);
        }
        internal static void LoadOrdered(PlanetFactory f,int grid)
        {
            SharedGrid s;
            var ps=f.powerSystem;
            if(grid>0 && grid<ps.netCursor && ps.netPool[grid]!=null && sharedPower.TryGetValue(ps.netPool[grid],out s) &&
                s.Opening!=null) s.Opening.Rest=GameMain.gameTick+36000;
        }
        internal static int LoadAlert(PlanetFactory f)
        {
            var ps=f==null ? null : f.powerSystem;
            if(ps==null || ps.netPool==null || PlayerStock.Grown(f)) return 0;
            for(int id=1;id<ps.netCursor;id++)
            {
                var net=ps.netPool[id];
                SharedGrid s;
                if(net!=null && net.id==id && sharedPower.TryGetValue(net,out s) && s.Opening!=null &&
                    s.Opening.Pending && s.Opening.Rated>0 && GameMain.gameTick>=s.Opening.Checked &&
                    GameMain.gameTick-s.Opening.Checked<=60) return id;
            }
            return 0;
        }

        private sealed class StudyLoad
        {
            internal readonly long[] Recent = new long[30];
            internal long LastSecond = -1;
            internal long LastQuote;
            internal int Below,Run,Longest,Readings;
            internal readonly long[] Available = new long[30];
            internal int Count;
        }

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<PowerNetwork,StudyLoad> studyLoads =
            new System.Runtime.CompilerServices.ConditionalWeakTable<PowerNetwork,StudyLoad>();

        internal static void ObserveStudyPower(PlanetFactory factory, long tick)
        {
            if (factory == null || tick % 60 != 0 || factory.entityPool == null || factory.factorySystem == null ||
                factory.factorySystem.labPool == null || factory.powerSystem == null || factory.powerSystem.netPool == null ||
                factory.powerSystem.consumerPool == null) return;
            var system = factory.powerSystem;
            long second = tick / 60;
            double worst=1;
            for (int i = 1; i < system.netCursor; i++)
            {
                var net = system.netPool[i];
                if (net == null || net.id != i || net.consumers == null) continue;
                if(tick%300==0) SampleShared(factory,net,tick);
                CheckService(factory,net,tick,ref worst);
                if(net.energyRequired<=0) continue;
                var sample = studyLoads.GetOrCreateValue(net);
                if (sample.LastSecond == second) continue;
                if (sample.LastSecond != second - 1) sample.Count = 0;
                if(sample.LastSecond!=second-1) sample.Run=0;
                sample.LastSecond = second;
                if(net.consumers.Count>=500 && !PlayerStock.SharedHome(factory))
                {
                    sample.Readings++;
                    if(net.consumerRatio<.97)
                    {
                        sample.Below++;
                        sample.Longest=Math.Max(sample.Longest,++sample.Run);
                    }
                    else sample.Run=0;
                    if(sample.Readings>=1800 || sample.Run==5)
                    {
                        UnityEngine.Debug.Log("DSP Layout Planner site search: district service tick="+tick+" grid="+i+
                            " below97="+sample.Below+"/"+sample.Readings+" longestSec="+sample.Longest+
                            " ratio="+net.consumerRatio+" MW="+net.energyRequired*.00006+"/"+net.energyCapacity*.00006);
                        sample.Below=sample.Longest=sample.Readings=0;
                    }
                }
                sample.Recent[second % sample.Recent.Length] = ResearchDraw(factory, net);
                sample.Available[second % sample.Recent.Length] = net.energyCapacity;
                sample.Count = Math.Min(sample.Count + 1, sample.Recent.Length);
            }
            var owner=RemoteIndustry.Current;
            if(owner==null || owner.Campaign==null || owner.Campaign.Factory!=factory || PlayerStock.Grown(factory)) return;
            var home=sharedHomes.GetOrCreateValue(factory);
            if(home.ServiceTick==tick) return;
            home.ServiceTick=tick;
            home.Seconds++;
            if(worst<.97) home.Below97++;
            if(worst<.90) home.Below90++;
            if(tick%36000==0) UnityEngine.Debug.Log("DSP Layout Planner site search: load service tick="+tick+
                " seconds="+home.Seconds+" below97="+home.Below97+" below90="+home.Below90);
        }

        internal static bool StableWindow(PowerNetwork grid,long tick,out long peak,out long low)
        {
            peak=low=0;
            StudyLoad recent;
            if(!studyLoads.TryGetValue(grid,out recent) || recent.Count<recent.Recent.Length ||
                recent.LastSecond!=tick/60) return false;
            peak=Math.Max(grid.energyRequired,recent.Recent.Max());
            low=Math.Min(grid.energyCapacity,recent.Available.Min());
            return true;
        }

        internal static bool NeedsImports(PowerNetwork grid,long tick)
        {
            StudyLoad recent;
            if(grid==null || grid.id<=0 || !studyLoads.TryGetValue(grid,out recent) ||
                recent.Count<recent.Recent.Length || recent.LastSecond!=tick/60) return false;
            int under=0;
            for(int i=0;i<recent.Count;i++)
                if(recent.Available[i]>0 && recent.Recent[i]*1.05>=recent.Available[i]) under++;
            return under>=recent.Count*4/5 && grid.energyRequired>0 && grid.energyRequired*1.05>=grid.energyCapacity;
        }

        // Joules/tick available for retirement after restart headroom.
        internal static long FirmSpare(PlanetFactory f,PowerNetwork grid)
        {
            long peak,low;
            if(grid==null || grid.id<=0 || !StableWindow(grid,GameMain.gameTick,out peak,out low)) return 0;
            return Math.Max(0L,Math.Min(low,Firm(f,grid))-PhaseADecisions.GridQuote.Required(peak)-100000L);
        }
        private sealed class RodFeed
        {
            internal StationComponent Station;
            internal long Generation;
            internal int Count;
        }
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<PlanetFactory,Dictionary<int,RodFeed>>
            rodFeeds=new System.Runtime.CompilerServices.ConditionalWeakTable<PlanetFactory,Dictionary<int,RodFeed>>();
        internal static void BindFusion(PlanetFactory f,StationComponent station,int[] plants)
        {
            var map=rodFeeds.GetOrCreateValue(f);
            foreach(int id in plants)
                map[id]=new RodFeed {Station=station,Generation=FactoryStock.Generation(f,id),Count=plants.Length};
        }
        private static long BufferedFusion(PlanetFactory f,PowerGeneratorComponent g)
        {
            Dictionary<int,RodFeed> map;
            RodFeed feed;
            if(!rodFeeds.TryGetValue(f,out map) || !map.TryGetValue(g.entityId,out feed) ||
                feed.Station==null || feed.Station.storage==null || f.transport==null || f.transport.stationPool==null ||
                feed.Station.id<=0 || feed.Station.id>=f.transport.stationCursor || feed.Station.pcId<=0 ||
                feed.Station.pcId>=f.powerSystem.consumerCursor || f.powerSystem.consumerPool==null ||
                feed.Generation<=0 || FactoryStock.Generation(f,g.entityId)!=feed.Generation ||
                f.transport.GetStationComponent(feed.Station.id)!=feed.Station || g.networkId<=0 ||
                f.powerSystem.consumerPool[feed.Station.pcId].networkId!=g.networkId) return 0;
            // FactoryStock's freight survey can omit private block routes.
            // Credit a buffered route only with a rod at this plant AND
            // two full-load minutes for every sibling left at the PLS.
            double burn=ThermalFuelBudget.FullLoad(g.useFuelPerTick,LDB.items.Select(1802).HeatValue);
            int stock=feed.Station.storage.Where(s=>s.itemId==1802 && s.localLogic==ELogisticStorage.Demand)
                .Sum(s=>RemoteOreStation.Unreserved(s));
            return g.fuelId==1802 && g.fuelCount>0 && stock>=feed.Count*Math.Ceiling(2*burn) ?
                g.genEnergyPerTick : 0;
        }
        internal static long FirmCapacity(PlanetFactory factory,int id)
        {
            return QuoteCapacity(factory,id,null);
        }
        private static long QuoteCapacity(PlanetFactory factory,int id,Action<string,long> trace)
        {
            var system=factory.powerSystem;
            if(id<=0 || id>=system.genCursor || id>=system.genPool.Length) return 0L;
            PowerGeneratorComponent generator = system.genPool[id];
            if (generator.id != id) return 0L;
            if (generator.wind) return (long)(factory.planet.windStrength*(float)generator.genEnergyPerTick);
            if (generator.geothermal) return Math.Max(0L,generator.EnergyCap_GTH());
            if (generator.entityId <= 0 || generator.entityId >= factory.entityCursor) return 0L;
            var entity = factory.entityPool[generator.entityId];
            if (entity.id != generator.entityId || entity.powerGenId != id) return 0L;
            // The game rates a plant by the fuel it holds. An idle plant of a
            // person is spare power, whatever belt or station feeds it.
            if(generator.gamma && generator.productId>0) return 0L;
            if(!generator.photovoltaic && FactoryStock.Foreign(factory,generator.entityId))
                return Measured(system,generator.networkId,-id,generator.entityId,generator.capacityCurrentTick);
            if (entity.protoId==2204 && (generator.fuelEnergy>0 && generator.curFuelId==1114 ||
                generator.fuelCount>0 && generator.fuelId==1114) && FactoryStock.Generation(factory,entity.id)>0)
            {
                long oil=FactoryStock.OilPower(factory,generator);
                if (oil>=0) return oil;
            }
            if(entity.protoId==2204 && PlayerStock.Grown(factory) && generator.fuelEnergy>0 &&
                (generator.curFuelId==1120 || generator.curFuelId==1114) && generator.fuelId==generator.curFuelId &&
                generator.fuelCount>0) return Math.Min(generator.genEnergyPerTick,generator.capacityCurrentTick);
            if (!(generator.fuelEnergy > 0 && ThermalFuelBudget.Accepts(entity.protoId, generator.curFuelId) ||
                  generator.fuelCount > 0 && ThermalFuelBudget.Accepts(entity.protoId, generator.fuelId))) return 0L;
            // A full buffered fusion allowance already reaches the final cap.
            // Avoid waking the whole freight survey solely to reach it again.
            if(trace!=null && entity.protoId==2211 && BufferedFusion(factory,generator)==generator.genEnergyPerTick)
                return generator.genEnergyPerTick;
            long began=trace==null ? 0 : System.Diagnostics.Stopwatch.GetTimestamp();
            long supplied = 0;
            foreach (int item in ThermalFuelBudget.Fuels(entity.protoId))
            {
                var fuel = LDB.items.Select(item);
                if (fuel != null && (generator.fuelMask & fuel.FuelType) != 0)
                    supplied += ThermalFuelBudget.Capacity(generator.genEnergyPerTick, generator.useFuelPerTick, fuel.HeatValue,
                        FactoryStock.FuelRate(factory, id, item));
            }
            if(trace!=null) trace("plan.grid.fuel",began);
            if(entity.protoId==2211 && supplied<generator.genEnergyPerTick)
                supplied=Math.Max(supplied,BufferedFusion(factory,generator));
            return Math.Min(generator.genEnergyPerTick, supplied);
        }

        private static long ResearchDraw(PlanetFactory factory, PowerNetwork net)
        {
            long draw = net.energyRequired;
            // Stocked labs can all wake on the next delivery. Reserve their full draw
            // even during the brief idle gap between two studies or sorter cycles.
            foreach (int id in net.consumers)
            {
                if (id <= 0 || id >= factory.powerSystem.consumerCursor || id >= factory.powerSystem.consumerPool.Length) continue;
                var con = factory.powerSystem.consumerPool[id];
                if (con.id != id || con.entityId <= 0 || con.entityId >= factory.entityCursor || con.entityId >= factory.entityPool.Length) continue;
                var entity=factory.entityPool[con.entityId];
                if((entity.ejectorId>0 || entity.siloId>0) && !FactoryStock.Foreign(factory,con.entityId))
                    draw+=Math.Max(0,con.workEnergyPerTick-con.requiredEnergy);
                int lab = entity.labId;
                if (lab > 0 && !FactoryStock.Foreign(factory,con.entityId) && factory.factorySystem.labPool != null && lab < factory.factorySystem.labCursor &&
                    factory.factorySystem.labPool[lab].id == lab && factory.factorySystem.labPool[lab].researchMode)
                    draw += Math.Max(0, con.workEnergyPerTick - con.requiredEnergy);
            }
            return draw;
        }

        // This reservation expires with a finite, supplied batch. Existing loads use
        // the observed coincident peak (including standby research labs). The proposed
        // machines are added at their full promised load by PlanFactory as usual.
        internal static SurfacePower ForProduction(PlanetData planet, GameHistoryData history,
            bool continuous, long units, bool studyShipment, long localDemand, bool equipmentReceipt)
        {
            return new SurfacePower(planet, history, stockedStudy:(studyShipment || equipmentReceipt) && !continuous && units>0 &&
                localDemand <= ResearchSupply.OneLoadWindow);
        }
        internal bool UsesStudyPeak { get { return stockedStudy; } }

        internal SurfacePower(PlanetData planet, GameHistoryData history, int reassessConsumer = 0)
            : this(planet, history, reassessConsumer, false) {}

        internal SurfacePower(PlanetData planet, GameHistoryData history, bool stockedStudy)
            : this(planet, history, 0, stockedStudy) {}

        internal SurfacePower(PlanetData planet, GameHistoryData history, int reassessConsumer, bool stockedStudy)
            : this(planet,history,reassessConsumer,stockedStudy,null) {}

        // A finite starter is local to the plant placement search. Never
        // publish it to FuelLines, FactorySurvey or the firm power ledger.
        internal SurfacePower(PlanetData planet, GameHistoryData history, int reassessConsumer, bool stockedStudy,
            FuelLine opening)
        {
            this.planet = planet;
            this.stockedStudy = stockedStudy;
            factory = planet.factory;
            ItemProto[] available = LDB.items.dataArray.Where(item => item != null && item.prefabDesc != null &&
                history.ItemUnlocked(item.ID) && item.prefabDesc.isPowerNode).ToArray();
            equipment = new[]
            {
                available.Where(IsWind).OrderBy(item => item.Grade).ThenBy(item => item.ID).FirstOrDefault(),
                available.Where(item => !item.prefabDesc.isPowerGen && !item.prefabDesc.isPowerCharger &&
                    item.prefabDesc.powerCoverRadius > 0).OrderBy(item => item.Grade).ThenBy(item => item.ID).FirstOrDefault()
            }.Where(item => item != null).ToArray();

            fuelLines = opening==null ? FuelLines(factory, available).ToArray() : new[]{opening};
            thermalUnlocked = available.Any(item => item.ID == ThermalFuelBudget.Plant);
            sorters = fuelLines.Length == 0 ? new ItemProto[0] : LDB.items.dataArray.Where(i => i != null && i.prefabDesc != null &&
                i.prefabDesc.isInserter && i.prefabDesc.inserterSTT > 0 && history.ItemUnlocked(i.ID)).OrderBy(i => i.Grade).ToArray();
            PowerSystem system = factory.powerSystem;
            for (int index = 1; index < system.netCursor; index++)
            {
                PowerNetwork network = system.netPool[index];
                if (network == null || network.id != index || network.generators == null || network.consumers == null)
                    continue;
                if(PlayerStock.Grown(factory))
                {
                    firm[index]=Firm(factory,network);
                    demand[index]=MatureDemand(factory,network,firm[index],reassessConsumer);
                    continue;
                }
                firm[index] = network.generators.Sum(id=>FirmCapacity(factory,id))+NaturalPower.SolarCapacity(factory,network,true);
                demand[index]=OpeningDemand(factory,network,reassessConsumer,false);
                StudyLoad recent;
                if (stockedStudy && studyLoads.TryGetValue(network, out recent) && recent.Count >= 10 &&
                    GameMain.gameTick / 60 - recent.LastSecond <= 1)
                {
                    long peak = ResearchDraw(factory, network);
                    for (int age = 0; age < recent.Count; age++)
                        peak = Math.Max(peak, recent.Recent[(recent.LastSecond - age) % recent.Recent.Length]);
                    if (reassessConsumer > 0 && system.consumerPool[reassessConsumer].networkId == index)
                        peak -= system.consumerPool[reassessConsumer].requiredEnergy;
                    demand[index] = Math.Max(0, peak);
                }
            }
            for (int i = 1; i < system.nodeCursor; i++)
            {
                PowerNodeComponent node = system.nodePool[i];
                if (node.id != i || node.entityId <= 0 || !firm.ContainsKey(node.networkId))
                    continue;
                EntityData entity = factory.entityPool[node.entityId];
                ItemProto item = LDB.items.Select(entity.protoId);
                if (entity.id != node.entityId || item == null || item.prefabDesc == null)
                    continue;
                // Temporary cells cannot anchor a row after collection.
                if(entity.powerAccId>0 && FactoryStock.ReservedCell(factory,node.entityId)) continue;
                existing.Add(new PowerSimulation.Node
                {
                    Position = Position(entity.pos), Network = node.networkId, Connect = node.connectDistance,
                    Cover = node.coverRadius, Wind = IsWind(item), Clearance = Clearance(item.prefabDesc)
                });
            }
            foreach (int id in system.netPool[0].consumers)
            {
                PowerConsumerComponent consumer = system.consumerPool[id];
                if (consumer.id == id && id != reassessConsumer)
                    disconnected.Add(new PowerSimulation.Load
                    {
                        Position = Position(consumer.plugPos), Work = !FactoryStock.Foreign(factory,consumer.entityId) ?
                            Math.Max(consumer.workEnergyPerTick, consumer.idleEnergyPerTick) : ConsumerLoad(factory,consumer)
                    });
            }
        }

        internal static bool IsWind(ItemProto item)
        {
            return item.prefabDesc.isPowerGen && item.prefabDesc.windForcedPower;
        }

        internal string GenerationSummary(BuildPreview[] parts)
        {
            if (parts.Length == 0) return "기존 전력망 사용";
            var fired = parts.Where(p => p.desc.isInserter && p.output != null &&
                ThermalFuelBudget.Accepts(p.output.item.ID,p.filterId)).Select(p => {
                    var fuel = LDB.items.Select(p.filterId);
                    double rate = ThermalFuelBudget.FullLoad(p.output.desc.useFuelPerTick, fuel.HeatValue);
                    return string.Format("{0} · {1} 정격 {2:0.##}개/분", LayoutPlanner.ItemName(p.output.item.ID), LayoutPlanner.ItemName(fuel.ID), rate);
                }).Distinct().ToArray();
            if (fired.Length > 0) return string.Join(", ", fired);
            int turbines = parts.Count(p => IsWind(p.item));
            if (turbines == 0) return "전력 연결 설비 " + parts.Length + "개";
            string status = "풍력 " + turbines + "기";
            if (!thermalUnlocked) return status + " · 화력 미해금";
            int feeds = fuelLines.Where(line => line.Plant.ID == ThermalFuelBudget.Plant && line.Fuel.ID == ThermalFuelBudget.Graphite)
                .Select(line => line.SourceEntity).Distinct().Count();
            return status + " · 흑연 공급 후보 " + feeds + "곳";
        }

        internal sealed class FuelLine
        {
            internal ItemProto Plant, Fuel;
            internal SurfaceOutlet Outlet;
            internal int Pickup, BoxSlot = -1;
            internal double BoxRate;
            internal long StarterGeneration;
            internal int SourceEntity { get { return Outlet == null ? Pickup : Outlet.EntityId; } }
            internal Vector3 Position, Forward;

            internal long NetCapacity(ItemProto sorter, int span)
            {
                var desc = Plant.prefabDesc;
                double feed = Math.Min(Outlet == null ? BoxRate : Outlet.PerMinute, LayoutPlanner.SorterPerMinute(sorter, span));
                return ThermalFuelBudget.Capacity(desc.genEnergyPerTick, desc.useFuelPerTick, Fuel.HeatValue, feed)
                    - Math.Max(sorter.prefabDesc.workEnergyPerTick, sorter.prefabDesc.idleEnergyPerTick);
            }
        }

        internal static IEnumerable<FuelLine> FuelLines(PlanetFactory factory, IEnumerable<ItemProto> equipment)
        {
            var traffic = factory.cargoTraffic;
            var system = factory.factorySystem;
            HashSet<int> pickups = null, deposits = null;
            foreach (var plant in equipment)
            foreach (int id in ThermalFuelBudget.Fuels(plant.ID))
            {
                if (plant.prefabDesc.useFuelPerTick <= 0) continue;
                var fuel = LDB.items.Select(id);
                if (fuel == null || fuel.HeatValue <= 0 || (plant.prefabDesc.fuelMask & fuel.FuelType) == 0) continue;
                {
                    foreach (var box in MallStock.In(factory).Where(b => b.Item == id &&
                        (id!=1802 || FactoryStock.RodSource(factory,b.Entity,true))))
                    {
                        double spare = box.SpareExport(FactoryStock.RefillRate(factory, box.Entity));
                        var store = box.Find(factory);
                        if (store==null || !ThermalFuelBudget.FundedFeed(plant.ID,plant.prefabDesc.useFuelPerTick,
                            fuel.HeatValue,spare,Math.Max(0,store.GetItemCount(id)-(box.Exports==0 ? 0 : box.Protected)))) continue;
                        var entity = factory.entityPool[box.Entity];
                        var sockets = LDB.items.Select(entity.protoId).prefabDesc.slotPoses;
                        for (int slot = 0; sockets != null && slot < sockets.Length; slot++)
                            if (box.FreePort(factory, slot))
                                yield return new FuelLine { Plant = plant, Fuel = fuel, Pickup = box.Entity, BoxSlot = slot, BoxRate = spare,
                                    Position = entity.pos + entity.rot * sockets[slot].position, Forward = entity.rot * sockets[slot].forward };
                    }
                }
                foreach (var outlet in FactoryStock.SpareOutputs(factory, id))
                {
                    Vector3 forward;
                    if (id==1802 && !FactoryStock.RodSource(factory,outlet.EntityId,true)) continue;
                    if (outlet.PerMinute <= 0 || !outlet.TryGetOpenDirection(factory, out forward)) continue;
                    if (pickups == null)
                    {
                        pickups = new HashSet<int>(); deposits = new HashSet<int>();
                        for (int i = 1; i < system.inserterCursor; i++)
                        {
                            var arm = system.inserterPool[i];
                            if (arm.id != i) continue;
                            pickups.Add(arm.pickTarget); deposits.Add(arm.insertTarget);
                        }
                    }
                    if (pickups.Contains(outlet.EntityId)) continue;
                    if (plant.ID == ThermalFuelBudget.Plant)
                    {
                        yield return new FuelLine { Plant = plant, Fuel = fuel, Outlet = outlet, Pickup = outlet.EntityId,
                            Position = outlet.Position, Forward = forward };
                        continue;
                    }
                    // Reserve only measured surplus and keep the terminal available to extend to a rocket plant.
                    if (outlet.PerMinute + 0.000001 < ThermalFuelBudget.FullLoad(plant.prefabDesc.useFuelPerTick, fuel.HeatValue) ||
                        !outlet.HasCargo(factory)) continue;
                    yield return new FuelLine { Plant=plant,Fuel=fuel,Outlet=outlet,Pickup=outlet.EntityId,
                        Position=outlet.Position,Forward=forward };
                    var next = traffic.beltPool[factory.entityPool[outlet.EntityId].beltId];
                    while (!deposits.Contains(next.entityId) && next.mainInputId > 0 && next.mainInputId < traffic.beltCursor &&
                        (next.backInputId > 0 ? 1 : 0) + (next.leftInputId > 0 ? 1 : 0) + (next.rightInputId > 0 ? 1 : 0) == 1)
                    {
                        var previous = traffic.beltPool[next.mainInputId];
                        int idPickup = previous.entityId;
                        if (previous.id != next.mainInputId || previous.outputId != next.id || previous.segPathId != next.segPathId ||
                            idPickup <= 0 || idPickup >= factory.entityCursor || factory.entityPool[idPickup].beltId != previous.id ||
                            factory.entityPool[idPickup].id != idPickup || pickups.Contains(idPickup) || deposits.Contains(idPickup) ||
                            FactoryStock.PickupLoad(factory, idPickup) > 0) break;
                        var pos = factory.entityPool[idPickup].pos;
                        var direction = Vector3.ProjectOnPlane(factory.entityPool[next.entityId].pos - pos, pos.normalized).normalized;
                        if (direction.sqrMagnitude > 0.5f)
                            yield return new FuelLine { Plant = plant, Fuel = fuel, Outlet = outlet, Pickup = idPickup,
                                Position = pos, Forward = direction };
                        next = previous;
                    }
                }
            }
        }

        internal ItemProto CarriedStartupWind(ItemProto machine, out double fraction)
        {
            fraction = 1;
            var bag = AutomationActor.Current.package;
            if (existing.Count != 0 || disconnected.Count != 0 || bag.GetItemCount(machine.ID) < 1 ||
                machine.prefabDesc.workEnergyPerTick <= 0) return null;
            var wind = equipment.FirstOrDefault(p => IsWind(p) && bag.GetItemCount(p.ID) == 1);
            if (wind == null) return null;
            long watts = WindCapacity(wind.prefabDesc.genEnergyPerTick);
            double supplied = Math.Min(1, (double)watts / machine.prefabDesc.workEnergyPerTick);
            if (watts < machine.prefabDesc.idleEnergyPerTick || supplied < 0.1) return null;
            fraction = supplied;
            return wind;
        }

        internal BuildPreview PlaceStartupWind(ItemProto wind, BuildPreview[] layout, Vector3 center, Vector3 stand, float reach)
        {
            float cover = wind.prefabDesc.powerCoverRadius;
            var reserve=MiningDistrict.In(factory);
            BuildPreview chosen=null;
            int least=int.MaxValue;
            foreach (var pos in PlanetPowerSites.Covering(planet, center, cover, stand, reach))
            {
                if (!CanPlace(wind, pos, layout) ||
                    ConflictsWithPendingWind(new PowerSimulation.Node { Wind = true, Position = Position(pos) })) continue;
                int loss=reserve==null?0:reserve.Loss(pos,Clearance(wind.prefabDesc));
                if(loss>=least) continue;
                var rotation = Maths.SphericalRotation(pos, 0);
                chosen=new BuildPreview { item = wind, desc = wind.prefabDesc, lpos = pos, lpos2 = pos,
                    lrot = rotation, lrot2 = rotation, parameters = new int[0] };
                if(loss==0) break;
                least=loss;
            }
            return chosen;
        }

        internal BuildPreview[] Plan(BuildPreview[] layout, Vector3 center, Vector3 approach, float reach,
            out long work, out int cost, double minimumPower = 1, bool isolated = false)
        {
            return Plan(layout,center,approach,reach,out work,out cost,minimumPower,isolated,null);
        }

        internal BuildPreview[] Plan(BuildPreview[] layout, Vector3 center, Vector3 approach, float reach,
            out long work, out int cost, double minimumPower, bool isolated, BuildPreview passiveStation)
        {
            if(SurfaceSupply.SurveyingExits!=null || !AutomationActor.IsCompanion)
                return PlanForLoads(layout,center,approach,reach,Loads(layout,minimumPower,passiveStation),isolated,out work,out cost,passiveStation);
            long draw=0; int price=0;
            BuildPreview[] parts=null;
            bool ok=SurfaceSupply.TrySites(()=>{
                parts=PlanForLoads(layout,center,approach,reach,Loads(layout,minimumPower,passiveStation),isolated,out draw,out price,passiveStation);
                return parts!=null && SurfaceSupply.KeepsMiners(factory,parts);
            });
            work=draw; cost=price;
            return ok ? parts : null;
        }

        // Keep the ground of a planned row free of the new poles and turbines.
        internal BuildPreview[] PlanAround(BuildPreview[] layout, BuildPreview[] kept, Vector3 center, Vector3 approach, float reach,
            double minimumPower, bool isolated)
        {
            long work; int cost;
            return PlanForLoads(layout.Concat(kept).ToArray(), center, approach, reach, Loads(layout, minimumPower, null), isolated, out work, out cost);
        }

        private PowerSimulation.Load[] Loads(BuildPreview[] layout, double minimumPower, BuildPreview passiveStation)
        {
            return layout.Where(part => part.desc.isPowerConsumer && part != passiveStation)
                .Select(part => new PowerSimulation.Load
                {
                    Position = Position(LabStack.PowerPosition(factory, part)), Work = (long)Math.Ceiling(Math.Max(part.desc.workEnergyPerTick * minimumPower,
                        part.desc.idleEnergyPerTick)),
                    NewConstruction = true
                }).Where(load => load.Work > 0).ToArray();
        }

        // Ground in front of the new line's product chest. Poles and plants stay off it.
        internal BuildPreview[] ExitWay;
        internal BuildPreview[] PlanFactory(BuildPreview[] layout, Vector3 center, Vector3 stand, float reach,
            out long work, out int cost, out double extraWalk, out double droneMinutes)
        {
            var ground = ExitWay == null || ExitWay.Length == 0 ? layout : layout.Concat(ExitWay).ToArray();
            var best = Plan(ground, center, stand, reach, out work, out cost);
            var player = AutomationActor.Current;
            extraWalk = 0;
            droneMinutes = best == null ? 0 : ConstructionWorksite.PowerDispatchMinutes(player, stand, best);
            if (sorters.Length == 0 || best != null && !best.Any(p => p.desc.isPowerGen)) return best;
            if (player.mecha.walkSpeed <= 0) return best;
            var loads = Loads(layout, 1, null);
            var sites = fuelLines.Where(line => (line.Position - stand).sqrMagnitude > reach * reach)
                .GroupBy(line => new { line.Pickup, Plant = line.Plant.ID })
                .OrderBy(group => (group.First().Position - stand).sqrMagnitude);
            double bestTime = double.NaN;
            int windCount=best==null ? int.MaxValue : best.Count(p=>p.desc.windForcedPower);
            int replacementProbes=0;
            var nodes = existing.ToArray();
            var minimumBills = new Dictionary<int, double>();
            SurfaceWalkMap walks = null;
            foreach (var source in sites)
            {
                var origin = factory.entityPool[source.Key.Pickup].pos;
                var pickup = Position(source.First().Position);
                // The remote plant must feed a grid which already reaches the new district.
                // Separate districts need their own generation or a physical transmission link.
                var grids = new HashSet<int>(nodes.Where(n => n.Position.DistanceSquared(pickup) <= n.Cover * n.Cover).Select(n => n.Network));
                if (!nodes.Any(n => grids.Contains(n.Network) && loads.Any(l => l.Position.DistanceSquared(n.Position) <=
                    Math.Pow(n.Cover + reach, 2)))) continue;
                if (double.IsNaN(bestTime))
                {
                    if (powerBudget == null) powerBudget = new ConstructionBudget(player, new SurfaceSupply(planet, GameMain.history, FactoryStock.In(factory)));
                    bestTime = best == null ? double.PositiveInfinity : FundedMinutes(layout, best) + droneMinutes;
                }
                double speed = 60.0 * player.mecha.walkSpeed;
                double baseTime;
                if (!minimumBills.TryGetValue(source.Key.Plant, out baseTime))
                    minimumBills[source.Key.Plant] = baseTime = sorters.Min(arm => FundedMinutes(layout,
                        new[] { new BuildPreview { item = source.First().Plant }, new BuildPreview { item = arm } }));
                double nearest = source.Min(line => (line.Position - stand).magnitude);
                if (double.IsInfinity(baseTime)) continue;
                if (baseTime + 2 * Math.Max(0, nearest - reach) / speed >= bestTime &&
                    (windCount==0 || replacementProbes++>=3)) continue;
                var options = new List<PowerSimulation.Node>();
                var plants = new List<BuildPreview>();
                var arms = new Dictionary<int, BuildPreview>();
                AddThermalSites(ground, origin, reach, nodes, options, plants, arms, source);
                for (int i = 0; i < options.Count; i++)
                {
                    var generator = options[i];
                    var networks = nodes.Where(n => WouldConnect(n, generator)).Select(n => n.Network).Distinct().ToArray();
                    if (networks.Length != 1 || !grids.Contains(networks[0])) continue;
                    long gain = generator.Generation - disconnected.Where(l =>
                        l.Position.DistanceSquared(generator.Position) <= generator.Cover * generator.Cover).Sum(l => l.Work);
                    if (gain <= 0) continue;
                    var pair = new[] { plants[i], arms[i] };
                    if (walks == null)
                    {
                        walks = SurfaceGround.Map(planet, stand);
                        walks.BeginWorkSurvey();
                    }
                    var path = walks.FindWorkArea(plants[i].lpos, reach, p => ConstructionWorksite.CanBuild(p, pair, reach));
                    if (path == null) continue;
                    double travel = 2 * path.Length / speed;
                    if (windCount==0 && travel + FundedMinutes(layout, pair) >= bestTime) continue;
                    long localDraw; int localCost;
                    var local = PlanForLoads(ground.Concat(pair).ToArray(), center, stand, reach, loads, false, out localDraw,
                        out localCost, suppliedNetwork: networks[0], extraGeneration: gain);
                    if (local == null) continue;
                    var proposal = local.Concat(pair).ToArray();
                    double flights = ConstructionWorksite.PowerDispatchMinutes(player, path.Points.Last(), pair) +
                        ConstructionWorksite.PowerDispatchMinutes(player, stand, local);
                    double minutes = travel + FundedMinutes(layout, proposal) + flights;
                    int windNeeded=proposal.Count(p=>p.desc.windForcedPower);
                    if(!GridReserve.Prefer(minutes,windNeeded,bestTime,windCount)) continue;
                    windCount=windNeeded;
                    bestTime = minutes;
                    best = proposal;
                    cost = localCost + generator.Cost;
                    extraWalk = travel;
                    droneMinutes = flights;
                }
            }
            return best;
        }

        private double FundedMinutes(BuildPreview[] layout, BuildPreview[] additions)
        {
            bool funded;
            var bill = layout.Concat(additions).GroupBy(p => p.item.ID).ToDictionary(g => g.Key, g => g.Count());
            double minutes = powerBudget.Estimate(bill, out funded);
            return funded ? minutes : double.PositiveInfinity;
        }

        private BuildPreview[] PlanForLoads(BuildPreview[] layout, Vector3 center, Vector3 approach, float reach,
            PowerSimulation.Load[] consumers, bool isolated, out long work, out int cost, BuildPreview passiveStation = null,
            int suppliedNetwork = 0, long extraGeneration = 0)
        {
            work = consumers.Sum(load => load.Work);
            cost = 0;
            if (work == 0)
                return new BuildPreview[0];

            PowerSimulation.Point pivot = Position(center);
            var remote = consumers.Select(load => new Vector3(load.Position.X, load.Position.Y, load.Position.Z))
                .Where(socket => (socket - approach).sqrMagnitude > reach * reach).Distinct().ToArray();
            var remotePivots = remote.Select(Position).ToArray();
            float scope = reach * 2 + 8f;
            float maxConnect = equipment.Length == 0 ? 0 : equipment.Max(item => item.prefabDesc.powerConnectDistance);
            PowerSimulation.Node[] nearby = existing.Where(node =>
            {
                float limit = scope + Math.Max(maxConnect, Math.Max(node.Connect, node.Cover));
                return pivot.DistanceSquared(node.Position) <= limit * limit ||
                    remotePivots.Any(p => p.DistanceSquared(node.Position) <= limit * limit);
            }).ToArray();
            var passiveSocket = passiveStation == null ? default(PowerSimulation.Point) : Position(passiveStation.lpos);
            if (passiveStation != null && nearby.Any(node => node.Position.DistanceSquared(passiveSocket) <= (node.Cover + 0.15f) * (node.Cover + 0.15f)))
                return null;
            if (isolated && nearby.Any(node => consumers.Any(load => node.Position.DistanceSquared(load.Position) <= node.Cover * node.Cover)))
                return null;
            var reserved = new Dictionary<int, long>();
            PowerSimulation.Node[] connected = isolated ? new PowerSimulation.Node[0] : nearby;
            foreach (PowerSimulation.Node node in connected)
                reserved[node.Network] = firm[node.Network] - demand[node.Network];
            if (suppliedNetwork > 0)
            {
                if (!reserved.ContainsKey(suppliedNetwork)) return null;
                reserved[suppliedNetwork] += extraGeneration;
            }
            long maximumWind = equipment.Where(IsWind).Select(item => WindCapacity(item.prefabDesc.genEnergyPerTick))
                .DefaultIfEmpty(0L).Max();
            if ((isolated || fuelLines.Length == 0 || suppliedNetwork > 0) && work > reserved.Values.Sum(value => Math.Max(0L, value)) + maximumWind * PlanetPowerSites.MaxAdditions)
                return null;
            float loadScope = (scope + 30f) * (scope + 30f);
            PowerSimulation.Load[] loads = OwnLoads ? consumers : consumers.Concat(disconnected.Where(load =>
                pivot.DistanceSquared(load.Position) <= loadScope || remotePivots.Any(p => p.DistanceSquared(load.Position) <= loadScope))).ToArray();
            if (PowerSimulation.Find(connected, reserved, loads, new PowerSimulation.Node[0], 0, 1) != null)
                return new BuildPreview[0];

            var candidates = new List<PowerSimulation.Node>();
            var previews = new List<BuildPreview>();
            var sites = PlanetPowerSites.WithinReach(planet, center, approach, reach);
            if (equipment.Length > 0)
                foreach (var part in layout.Where(p => p.desc.isSilo || p.desc.isEjector))
                    sites = sites.Concat(PlanetPowerSites.Covering(planet, part.lpos,
                        equipment.Max(item => item.prefabDesc.powerCoverRadius), approach, reach));
            if (passiveStation != null && equipment.Length > 0)
            {
                float cover = equipment.Max(item => item.prefabDesc.powerCoverRadius);
                foreach (var part in layout.Where(p => p.desc.isPowerConsumer && p != passiveStation))
                    sites = sites.Concat(PlanetPowerSites.Covering(planet, LabStack.PowerPosition(factory, part), cover, approach, reach));
            }
            foreach (Vector3 socket in remote) sites = sites.Concat(PlanetPowerSites.WithinReach(planet, socket, socket, reach));
            var evaluated = new HashSet<Vector3>();
            var district=MiningDistrict.In(factory);
            Action<IEnumerable<Vector3>> addSites = positions =>
            {
              foreach (Vector3 position in positions)
              {
                if (!evaluated.Add(position)) continue;
                foreach (ItemProto item in equipment)
                {
                    PrefabDesc desc = item.prefabDesc;
                    bool wind = IsWind(item);
                    long generation = wind ? WindCapacity(desc.genEnergyPerTick) : 0L;
                    if (wind && (generation == 0 || PlannedWindOnly))
                        continue;
                    var candidate = new PowerSimulation.Node
                    {
                        Position = Position(position), Cover = desc.powerCoverRadius, Connect = desc.powerConnectDistance,
                        Wind = wind, Generation = generation, Clearance = Clearance(desc), Cost = EquipmentCost(item)
                    };
                    if (passiveStation != null && candidate.Position.DistanceSquared(passiveSocket) <= (candidate.Cover + 0.15f) * (candidate.Cover + 0.15f))
                        continue;
                    if (!CanPlace(item, position, layout) || nearby.Any(node => PowerSimulation.Conflicts(candidate, node) ||
                        (isolated && WouldConnect(candidate, node))) ||
                        ConflictsWithPendingWind(candidate))
                        continue;
                    Quaternion rotation = Maths.SphericalRotation(position, 0);
                        if(district!=null) candidate.Cost+=district.Loss(position,candidate.Clearance)*4;
                    if(wind && NaturalPower.Water(planet,position) && NaturalPower.MayFloat(planet,desc))
                        candidate.Cost=Math.Max(1,candidate.Cost-2);
                        candidates.Add(candidate);
                    previews.Add(new BuildPreview
                    {
                        item = item, desc = desc, lpos = position, lpos2 = position, lrot = rotation, lrot2 = rotation,
                        condition = EBuildCondition.Ok, parameters = new int[0]
                    });
                }
              }
            };
            addSites(sites);

            var fuelArms = new Dictionary<int, BuildPreview>();
            if (!isolated && passiveStation == null && suppliedNetwork == 0 && sorters.Length > 0)
                AddThermalSites(layout, approach, reach, connected, candidates, previews, fuelArms);
            Func<int[]> choose = () => consumers.All(load => connected.Any(n => n.Position.DistanceSquared(load.Position) <= n.Cover * n.Cover) ||
                candidates.Any(n => n.Position.DistanceSquared(load.Position) <= n.Cover * n.Cover))
                ? PowerSimulation.Find(connected, reserved, loads, candidates.ToArray(), PlanetPowerSites.MaxAdditions, PlanetPowerSites.BeamWidth) : null;
            int[] selected = choose();
            // A ring can miss a narrow row between a machine and an existing
            // tower. Rank snapped cells that actually serve uncovered sockets
            // before abandoning this factory pose or searching distant sites.
            if (selected==null && AutomationActor.IsCompanion && !isolated && equipment.Length>0)
            {
                var pole=equipment.FirstOrDefault(e=>!e.prefabDesc.isPowerGen);
                if (pole!=null)
                {
                    var desc=pole.prefabDesc;
                    var misses=consumers.Where(load=>!connected.Any(n=>
                        n.Position.DistanceSquared(load.Position)<=n.Cover*n.Cover)).ToArray();
                    var sockets=misses.Where(load=>!candidates.Any(n=>
                        n.Position.DistanceSquared(load.Position)<=n.Cover*n.Cover)).Take(4).ToArray();
                    int before=candidates.Count;
                    foreach(var target in sockets)
                    {
                        var at=target.Position;
                        var room=PlanetPowerSites.Near(planet,new Vector3(at.X,at.Y,at.Z),6)
                            .Where(p=>!evaluated.Contains(p) && (p-approach).sqrMagnitude<=reach*reach)
                            .Select(p=>new { Point=p, Pos=Position(p) })
                            .Where(p=>p.Pos.DistanceSquared(at)<=desc.powerCoverRadius*desc.powerCoverRadius &&
                                !nearby.Any(n=>n.Position.DistanceSquared(p.Pos)<PowerSimulation.NodeSpacing*PowerSimulation.NodeSpacing))
                            .OrderByDescending(p=>misses.Count(m=>p.Pos.DistanceSquared(m.Position)<=desc.powerCoverRadius*desc.powerCoverRadius))
                            .ThenByDescending(p=>connected.Any(n=>p.Pos.DistanceSquared(n.Position)<
                                Math.Pow(Math.Max(desc.powerConnectDistance,n.Connect),2)))
                            .ThenBy(p=>p.Pos.DistanceSquared(at))
                            .Where(p=>CanPlace(pole,p.Point,layout)).Take(6).Select(p=>p.Point);
                        addSites(room);
                    }
                    if (candidates.Count>before) selected=choose();
                }
            }
            if (selected == null && !isolated && passiveStation == null)
            {
                int originalCount = candidates.Count;
                var sockets = consumers.Select(load => new Vector3(load.Position.X, load.Position.Y, load.Position.Z));
                foreach (var socket in PlanetPowerSites.LoadDistricts(center, approach, reach, sockets))
                    addSites(PlanetPowerSites.WithinReach(planet, socket, approach, reach));
                if (candidates.Count > originalCount) selected = choose();
            }
            if (selected == null)
                return null;
            if (fuelArms.Count > 0)
            {
                // Compare the construction time of paid alternatives on grids which
                // have an actual fuel source. The geometry search ranks by parts cost.
                var player = AutomationActor.Current;
                if (powerBudget == null) powerBudget = new ConstructionBudget(player, new SurfaceSupply(planet, GameMain.history, FactoryStock.In(factory)));
                Func<int[], double> minutes = indices => {
                    var parts = indices.Select(i => previews[i]).Concat(indices.Where(fuelArms.ContainsKey).Select(i => fuelArms[i])).ToArray();
                    return FundedMinutes(layout, parts) + ConstructionWorksite.PowerDispatchMinutes(player, approach, parts);
                };
                double bestTime = minutes(selected);
                var kinds = fuelArms.Keys.Select(i => previews[i].item.ID).Distinct().ToList();
                if (selected.Any(fuelArms.ContainsKey)) kinds.Add(0);
                foreach (int kind in kinds)
                {
                    var choices = Enumerable.Range(0, candidates.Count).Where(i => candidates[i].Generation == 0 ||
                        (kind == 0 ? !fuelArms.ContainsKey(i) : previews[i].item.ID == kind)).ToArray();
                    if (selected.All(choices.Contains)) continue;
                    var alternative = PowerSimulation.Find(connected, reserved, loads, choices.Select(i => candidates[i]).ToArray(),
                        PlanetPowerSites.MaxAdditions, PlanetPowerSites.BeamWidth);
                    if (alternative == null) continue;
                    alternative = alternative.Select(i => choices[i]).ToArray();
                    double time = minutes(alternative);
                    if (GridReserve.Prefer(time,alternative.Count(i=>candidates[i].Wind),bestTime,
                        selected.Count(i=>candidates[i].Wind)))
                    { selected = alternative; bestTime = time; }
                }
            }
            cost = selected.Sum(index => candidates[index].Cost);
            return selected.OrderByDescending(index => candidates[index].Generation).Select(index => previews[index])
                .Concat(selected.Where(fuelArms.ContainsKey).Select(index => fuelArms[index])).ToArray();
        }

        private sealed class FuelPort
        {
            internal LaunchFeedPort Point;
            internal int Slot;
            internal bool? Clear, Open;
        }

        private Dictionary<FuelLine,FuelPort[][]> surveyedPorts;
        private static readonly float[] FireGaps = { 1.4f, 2.5f, 3f, 3.5f, 4.5f };
        private static readonly float[] FusionGaps = { 1.4f, 2.5f, 3.5f, 4.5f };

        private IEnumerable<FuelPort> PortsFor(FuelLine source, int side)
        {
            if (surveyedPorts == null) return EnumeratePorts(planet,source, side);
            FuelPort[][] sides;
            if (!surveyedPorts.TryGetValue(source, out sides))
                surveyedPorts[source] = sides = new FuelPort[2][];
            if (sides[side] == null) sides[side] = EnumeratePorts(planet,source, side).ToArray();
            return sides[side];
        }

        // A preference, not a reservation. The real generator order rechecks
        // free sockets, feed surplus, power network and current obstructions.
        internal static bool HasFuelPad(PlanetData planet,BuildPreview box,BuildPreview[] busy)
        {
            return FuelPads(planet,box,busy,1)>0;
        }

        internal static int FuelPads(PlanetData planet,BuildPreview box,BuildPreview[] busy,int limit)
        {
            var station=LDB.items.Select(ThermalFuelBudget.Plant);
            if(station==null || station.prefabDesc==null || station.prefabDesc.slotPoses==null ||
                box.desc.slotPoses==null || limit<1) return 0;
            var desc=station.prefabDesc;
            float clearance=Clearance(desc);
            var tested=new HashSet<Tuple<Vector3,Quaternion>>();
            var reserved=new List<Vector3>();
            for(int i=0;i<box.desc.slotPoses.Length;i++)
            {
                if(busy.Any(p=>p.output==box && p.outputToSlot==i || p.input==box && p.inputFromSlot==i)) continue;
                var slot=box.desc.slotPoses[i];
                var source=new FuelLine { Plant=station, BoxSlot=i, Position=box.lpos+box.lrot*slot.position,
                    Forward=box.lrot*slot.forward };
                foreach(var candidate in EnumeratePorts(planet,source,0))
                {
                    var port=candidate.Point;
                    if(!tested.Add(Tuple.Create(port.Center,port.Rotation)) ||
                        !SurfaceGround.FacilityFits(planet,desc,port.Center,port.Rotation)) continue;
                    if(reserved.Any(pos=>(port.Center-pos).sqrMagnitude<4*clearance*clearance)) continue;
                    if(!busy.Any(p=>p!=box && p.desc!=null && (p.desc.isInserter ?
                        ConstructionClearance.SorterDistanceSquared(p,port.Center)<(clearance+0.45f)*(clearance+0.45f) :
                        Vector3.Distance(p.lpos,port.Center)<Math.Max(clearance+Clearance(p.desc),
                            p.desc.isPowerNode ? PowerSimulation.NodeSpacing : 0))))
                    {
                        reserved.Add(port.Center);
                        if(reserved.Count>=limit) return limit;
                        break;
                    }
                }
            }
            return reserved.Count;
        }

        private static IEnumerable<FuelPort> EnumeratePorts(PlanetData planet,FuelLine source, int index)
        {
            bool rodPlant = source.Plant.ID != ThermalFuelBudget.Plant;
            var desc = source.Plant.prefabDesc;
            Vector3 side = source.BoxSlot >= 0 ? -source.Forward : Vector3.Cross(source.Position.normalized, source.Forward).normalized;
            if (index != 0) side = -side;
            for (int yaw = 0; yaw < 360; yaw += 90)
                for (int slot = 0; slot < desc.slotPoses.Length; slot++)
                    foreach (float gap in rodPlant ? FusionGaps : FireGaps)
                    {
                        LaunchFeedPort port;
                        bool valid = source.BoxSlot >= 0 || rodPlant ?
                            LaunchFeedPort.TryPlaceOnGrid(planet, source.Position, side, desc.slotPoses[slot], yaw, gap, out port) :
                            LaunchFeedPort.TryPlace(planet, source.Position, side, desc.slotPoses[slot], yaw, gap, out port);
                        if (valid) yield return new FuelPort { Point=port, Slot=slot };
                    }
        }

        private void AddThermalSites(BuildPreview[] layout, Vector3 stand, float reach, PowerSimulation.Node[] connected,
            List<PowerSimulation.Node> candidates, List<BuildPreview> previews, Dictionary<int, BuildPreview> arms,
            IEnumerable<FuelLine> sources = null, bool proven = false)
        {
            foreach (var source in sources ?? fuelLines)
            {
                var desc = source.Plant.prefabDesc;
                if(HelpStock!=null && !sorters.Any(s=>HelpCount(s.ID)>0)) continue;
                if (desc.slotPoses == null || desc.slotPoses.Length == 0) continue;
                if ((source.Position - stand).sqrMagnitude > reach * reach || layout.Any(p => p.inputObjId == source.SourceEntity || p.inputObjId == source.Pickup)) continue;
                var starterGrids = connected.Where(n => firm[n.Network] > 0 &&
                    n.Position.DistanceSquared(Position(source.Position)) <= n.Cover * n.Cover).Select(n => n.Network).Distinct().ToArray();
                // On an already-live grid a finished generating node may cover its own
                // fuel arm. Do not assume this when starting a disconnected network.
                if (starterGrids.Length == 0 && (sources == null || desc.powerCoverRadius <= 0)) continue;
                for (int side = 0; side < (source.BoxSlot >= 0 ? 1 : 2); side++)
                {
                    foreach (var location in PortsFor(source, side))
                    {
                        var port = location.Point;
                        int slot = location.Slot;
                        if ((port.Center - stand).sqrMagnitude > reach * reach || (port.End - stand).sqrMagnitude > reach * reach)
                            continue;
                        if (!location.Clear.HasValue)
                            location.Clear = SurfaceGround.FacilityFits(planet, desc, port.Center, port.Rotation);
                        if (!location.Clear.Value || !SurfaceSupply.ClearMiner(factory,desc,port.Center) ||
                            layout.Any(p => p.desc.isEjector && !MuzzleClearance.Apart(factory,p.lpos,desc,port.Center,port.Rotation) ||
                                Vector3.Distance(p.lpos, port.Center) < Clearance(p.desc) + Clearance(desc) ||
                                p.desc.isInserter && ConstructionClearance.SorterDistanceSquared(p,port.Center) <
                                    (Clearance(desc) + 0.45f) * (Clearance(desc) + 0.45f))) continue;
                        int span = port.Span;
                        ItemProto arm = (HelpStock==null ? sorters : sorters.Where(s=>HelpCount(s.ID)>0))
                            .OrderByDescending(s => source.NetCapacity(s, span)).First();
                        long net = source.NetCapacity(arm, span);
                        // The native inserter stops below 10% power. Do not rely on the
                        // generator's own future output to deliver its first fuel.
                        var starting = starterGrids;
                        if (starting.Length==0 && sources!=null &&
                            (port.Center-source.Position).sqrMagnitude<=desc.powerCoverRadius*desc.powerCoverRadius &&
                            (port.Center-port.End).sqrMagnitude<=desc.powerCoverRadius*desc.powerCoverRadius)
                        {
                            var site = new PowerSimulation.Node { Position = Position(port.Center), Connect = desc.powerConnectDistance };
                            starting=connected.Where(n=>firm[n.Network]>0 && WouldConnect(n,site))
                                .Select(n=>n.Network).Distinct().ToArray();
                        }
                        if (net <= 0 || !starting.Any(id => {
                            var grid = factory.powerSystem.netPool[id];
                        return (Scoped ? firm[id] : Math.Max(firm[id], grid.energyCapacity)) >=
                            0.1 * (grid.energyRequired + (double)arm.prefabDesc.workEnergyPerTick);
                        })) continue;
                        var machine = new BuildPreview { item = source.Plant, desc = desc, lpos = port.Center, lpos2 = port.Center,
                            lrot = port.Rotation, lrot2 = port.Rotation, parameters = new int[0] };
                        var rotation = Quaternion.LookRotation(port.Direction, source.Position.normalized);
                        var sorter = new BuildPreview { item = arm, desc = arm.prefabDesc, lpos = source.Position, lpos2 = port.End,
                            lrot = rotation, lrot2 = rotation, inputObjId = source.Pickup, inputFromSlot = source.BoxSlot, inputToSlot = 1,
                            output = machine, outputToSlot = slot, filterId = source.Fuel.ID, parameters = new[] { port.Span }, paramCount = 1 };
                        var node = new PowerSimulation.Node { Position = Position(port.Center), Cover = desc.powerCoverRadius,
                            Connect = desc.powerConnectDistance, Clearance = Clearance(desc), FuelSource = source.SourceEntity,
                            Generation = net, Cost = EquipmentCost(source.Plant) + EquipmentCost(arm) };
                        if (connected.Any(n => PowerSimulation.Conflicts(n, node))) continue;
                        if (proven && !Payable(machine, sorter)) { refusedPads++; continue; }
                        // Every quote meets this test at its end. A dead socket must not come back each time.
                        if (!proven && AutomationActor.IsCompanion)
                        {
                            if (!location.Open.HasValue) location.Open=LandingGround.Fits(factory,new[] { machine, sorter });
                            if (!location.Open.Value) continue;
                        }
                        arms.Add(candidates.Count, sorter);
                        candidates.Add(node);
                        previews.Add(machine);
                        break;
                    }
                }
            }
        }

        // The order is checked again right before it is paid. A socket that
        // fails there is no free site: counted as one it hid the fallback,
        // a coal line of its own, and was chosen again after every refusal.
        private int refusedPads;
        private bool Payable(BuildPreview plant, BuildPreview arm)
        {
            try { LandingGround.RequireUnpaid(factory, new[] { plant, arm }); return true; }
            catch (ProductionSiteUnavailable) { return false; }
        }

        internal int FirstShortfall(IEnumerable<int> entityIds, double minimumPower)
        {
            foreach (int entityId in entityIds)
                if (factory.entityPool[entityId].powerConId > 0 && AvailableFraction(entityId, true) + 0.0000001 < minimumPower)
                    return entityId;
            return 0;
        }

        internal BuildPreview[] PlanRepair(int entityId, Vector3 stand, float reach, double minimumPower = 1)
        {
            return RepairSteps(entityId, stand, reach, minimumPower).FirstOrDefault(parts => parts != null);
        }

        // A grown grid offers a hundred neighbourhoods of a tenth of a second
        // each. The crew of a finished row looks at them one after the other.
        internal sealed class RepairSearch
        {
            internal readonly int Entity;
            internal BuildPreview[] Parts;
            private int left = 160;
            private readonly SurfacePower source;
            private readonly IEnumerator<BuildPreview[]> steps;
            internal RepairSearch(SurfacePower power, int entity, Vector3 stand, float reach, double minimumPower)
            {
                Entity = entity;
                source = power;
                steps = power.RepairSteps(entity, stand, reach, minimumPower).GetEnumerator();
            }
            // Use the same wind and fuel limits as PlanForLoads. A fuelled plant
            // contributes only what its quoted feed and sorter can support.
            internal long PlannedCapacity()
            {
                long total=0;
                if(Parts!=null)
                    foreach(var p in Parts)
                    {
                        if(IsWind(p.item)) total+=source.WindCapacity(p.desc.genEnergyPerTick);
                        else if(p.desc.isInserter && p.output!=null && p.output.desc.isPowerGen &&
                            p.parameters!=null && p.parameters.Length>0)
                        {
                            var line=source.fuelLines.FirstOrDefault(l=>l.Plant.ID==p.output.item.ID &&
                                l.Pickup==p.inputObjId && l.BoxSlot==p.inputFromSlot && l.Fuel.ID==p.filterId);
                            if(line!=null) total+=Math.Max(0L,line.NetCapacity(p.item,p.parameters[0]));
                        }
                    }
                return total;
            }
            internal string HelpFailure()
            {
                if(source.HelpCount(2204)+source.HelpCount(2211)==0) return "plant";
                if(!new[]{2011,2012,2013,2014}.Any(id=>source.HelpCount(id)>0)) return "sorter";
                if(!source.fuelLines.Any(l=>source.HelpCount(l.Plant.ID)>0 &&
                    PlayerStock.CanConnect(source.factory,l.Pickup,l.Fuel.ID))) return "feed";
                return "site";
            }

            // False while neighbourhoods remain.
            internal bool Advance()
            {
                if(MuzzleClearance.WaitForGround(source.factory)) return false;
                long allowance=SearchBudget.Ticks(4);
                if(allowance<=0) return false;
                long stop = System.Diagnostics.Stopwatch.GetTimestamp() + allowance;
                do
                {
                    if (--left < 0 || !steps.MoveNext()) return true;
                    Parts = steps.Current;
                    if (Parts != null) return true;
                } while (System.Diagnostics.Stopwatch.GetTimestamp() < stop);
                return false;
            }
        }

        // A request uses the live gap without publishing it to automatic support.
        internal long HelpGap;
        internal Dictionary<int,int> HelpStock;
        internal static int RequestWind(long gap,long unit,int available,bool bench)
        {
            if(unit<=0 || gap<=0 || gap>unit*PlanetPowerSites.MaxAdditions) return 0;
            int count=(int)(1+(gap-1)/unit);
            return bench ? count : Math.Min(count,available+3);
        }
        private int HelpCount(int item)
        {
            int held;
            return HelpStock.TryGetValue(item,out held) ? held : 0;
        }
        private IEnumerable<BuildPreview[]> RequestSites(int grid,Vector3 stand,float reach)
        {
            if(grid<=0 || !firm.ContainsKey(grid)) yield break;
            var wind=equipment.FirstOrDefault(IsWind);
            long unit=wind==null ? 0 : WindCapacity(wind.prefabDesc.genEnergyPerTick);
            int count=Math.Min(WindRetirement.Allowance(factory,grid),
                RequestWind(HelpGap,unit,HelpCount(2203),AutoBuilder.HelpBench(factory)));
            var here=AutomationActor.Current.position;
            var map=SurfaceGround.Map(planet,here);
            // Small gaps favour wind. A fuel plant must have its own sustainable
            // feed and connect to this grid alone.
            for(int pass=0;pass<2;pass++)
            {
                if((pass==0)==(count>0 && HelpGap<=4*unit))
                {
                    if(count==0) continue;
                    var quote=new WindQuote { Target=count };
                    // Keep the proximity ordering without a station's 32 m exclusion yard.
                    int slices=0;
                    foreach(int step in WindSurvey(grid,new BuildPreview[0],stand-stand.normalized*35,quote))
                    {
                        if(++slices>72) break;
                        yield return null;
                    }
                    var field=new List<BuildPreview>();
                    if(quote.Parts!=null && quote.Parts.All(p=>AddGeneration(grid,field,p)) &&
                        AutoBuilder.WorksitesReachable(map,quote.Parts,here,reach))
                    { yield return quote.Parts; yield break; }
                    continue;
                }
                if(sorters.Length==0 || !sorters.Any(s=>HelpCount(s.ID)>0) ||
                    factory.powerSystem.netPool[grid].consumerRatio<.1) continue;
                var nodes=existing.ToArray();
                var parts=new List<BuildPreview>();
                var used=new HashSet<int>();
                long supplied=0;
                int probes=0;
                foreach(var line in fuelLines.Where(l=>(l.Plant.ID==2211 || l.Plant.ID==2204) && HelpCount(l.Plant.ID)>0)
                    .OrderByDescending(l=>l.Plant.ID==(HelpGap>50000 ? 2211 : 2204))
                    .ThenBy(l=>(l.Position-stand).sqrMagnitude))
                {
                    if(++probes>64) break;
                    if(used.Contains(line.SourceEntity) || HelpCount(line.Plant.ID)==0 ||
                        !PlayerStock.CanConnect(factory,line.Pickup,line.Fuel.ID) ||
                        line.Outlet!=null && (!line.Outlet.HasCargo(factory) || line.Outlet.PerMinute<
                            ThermalFuelBudget.FullLoad(line.Plant.prefabDesc.useFuelPerTick,line.Fuel.HeatValue))) continue;
                    var options=new List<PowerSimulation.Node>();
                    var plants=new List<BuildPreview>();
                    var arms=new Dictionary<int,BuildPreview>();
                    yield return null;
                    AddThermalSites(parts.ToArray(),line.Position,reach,nodes,options,plants,arms,new[]{line},true);
                    for(int i=0;i<options.Count;i++)
                    {
                        var site=options[i];
                        var grids=nodes.Where(n=>WouldConnect(n,site)).Select(n=>n.Network).Distinct().Take(2).ToArray();
                        if(grids.Length!=1 || grids[0]!=grid) continue;
                        var arm=arms[i];
                        var pair=new[]{plants[i],arm};
                        if(!LandingGround.Fits(factory,parts.Concat(pair).ToArray()) ||
                            !AutoBuilder.WorksitesReachable(map,pair,here,reach)) continue;
                        HelpStock[line.Plant.ID]--;
                        HelpStock[arm.item.ID]--;
                        parts.AddRange(pair);
                        used.Add(line.SourceEntity);
                        supplied+=site.Generation;
                        UnityEngine.Debug.Log("DSP Layout Planner site search: help power pad grid="+grid+
                            " plant="+line.Plant.ID+" fuel="+line.Fuel.ID+" pickup="+line.Pickup+" net="+site.Generation);
                        break;
                    }
                    if(supplied>=HelpGap || used.Count>=4 || !sorters.Any(s=>HelpCount(s.ID)>0)) break;
                }
                if(parts.Count>0) { yield return parts.ToArray(); yield break; }
            }
        }

        private IEnumerable<BuildPreview[]> RepairSteps(int entityId, Vector3 stand, float reach, double minimumPower)
        {
            if(HelpStock!=null)
            {
                var e=factory.entityPool[entityId];
                foreach(var group in RequestSites(factory.powerSystem.consumerPool[e.powerConId].networkId,stand,reach))
                    yield return group;
                yield break;
            }
            if (factory.entityPool == null || factory.powerSystem == null || factory.powerSystem.nodePool == null ||
                factory.powerSystem.consumerPool == null) yield break;
            EntityData entity = factory.entityPool[entityId];
            var consumer = factory.powerSystem.consumerPool[entity.powerConId];
            var item = LDB.items.Select(entity.protoId);
            var load = new BuildPreview { item = item, desc = item.prefabDesc, lpos = consumer.plugPos,
                lpos2 = consumer.plugPos, lrot = entity.rot, lrot2 = entity.rot };
            // Replace the existing draw with the actual plug and operating load at the commissioning target.
            var measured = new SurfacePower(planet, GameMain.history, consumer.id, stockedStudy) { Phase=Phase };
            var loads = new[] { new PowerSimulation.Load { Position = Position(consumer.plugPos), NewConstruction = true,
                Work = (long)Math.Ceiling(Math.Max(consumer.workEnergyPerTick * minimumPower, consumer.idleEnergyPerTick)) } };
            long work;
            int cost;
            var layout = new[] { load };
            var here = AutomationActor.Current.position;
            var walkMap = SurfaceGround.Map(planet, here);
            Func<BuildPreview[], bool> reachable = parts => parts != null && parts.Length > 0 &&
                AutoBuilder.WorksitesReachable(walkMap, parts, here, reach);
            if(FactoryStock.Foreign(factory,entityId))
                loads[0].Work=ConsumerLoad(factory,consumer);
            long budget=consumer.networkId>0 ? SharedBudget(factory.powerSystem.netPool[consumer.networkId]) : 0;
            int sharedGrid=budget>0 ? consumer.networkId : 0;
            if(budget>0)
            {
                long unit=equipment.Where(IsWind).Select(t=>WindCapacity(t.prefabDesc.genEnergyPerTick)).FirstOrDefault();
                if(unit<=0) yield break;
                if(budget<unit)
                {
                    UnityEngine.Debug.Log("DSP Layout Planner site search: shared support one turbine budget="+budget+" unit="+unit);
                    budget=unit;
                }
                // Price only the measured gap. A second pass can follow a
                // fresh sample after this group of turbines has started.
                int grid=consumer.networkId;
                long add=Math.Min(budget/unit,PlanetPowerSites.MaxAdditions)*unit;
                measured.OwnLoads=true;
                measured.demand[grid]=measured.firm[grid];
                loads[0].Work=add;
                var inRange=reachable;
                reachable=group=>inRange(group) && group.Where(p=>p.desc.isPowerGen)
                    .Sum(p=>WindCapacity(p.desc.genEnergyPerTick))<=budget;
            }
            BuildPreview[] supplement;
            if(consumer.networkId==0 && AutomationActor.IsCompanion)
            {
                long draw=Math.Max(consumer.requiredEnergy,Math.Max(consumer.workEnergyPerTick,consumer.idleEnergyPerTick));
                measured.edgeDraw=Math.Max(draw,loads[0].Work);
                supplement=measured.EdgePole(consumer.plugPos,stand,reach,layout);
                if(reachable(supplement))
                {
                    UnityEngine.Debug.Log("DSP Layout Planner site search: edge pole tick="+GameMain.gameTick+" entity="+entityId+
                        " item="+item.ID+" metres="+(supplement[0].lpos-consumer.plugPos).magnitude.ToString("0.0"));
                    yield return supplement;
                }
            }
            supplement = measured.PlanForLoads(layout, consumer.plugPos, stand, reach, loads, false, out work, out cost,null,sharedGrid);
            yield return reachable(supplement) ? supplement : null;
            // A crowded production row can still receive a new turbine or a connection to spare
            // generation through another tower on its actual grid. The builder walks to the selected site.
            var system = factory.powerSystem;
            var anchors = system.nodePool.Take(system.nodeCursor).Where(node => node.id > 0 && node.entityId > 0 &&
                consumer.networkId > 0 && node.networkId == consumer.networkId).Select(node => factory.entityPool[node.entityId].pos)
                .OrderBy(position => (position - consumer.plugPos).sqrMagnitude).ToArray();
            var searched = new List<Vector3> { stand };
            foreach (var anchor in new[] { consumer.plugPos }.Concat(anchors))
            {
                if (searched.Any(other => (other - anchor).sqrMagnitude < reach * reach * 0.25f)) continue;
                searched.Add(anchor);
                supplement = measured.PlanForLoads(layout, anchor, anchor, reach, loads, false, out work, out cost,null,sharedGrid);
                yield return reachable(supplement) ? supplement : null;
            }
            // Workshops built since the quote can consume the reserve of a whole row.
            // Try a connected bank on the grid edge when a local repair cannot cover it.
            if (consumer.networkId>0 && stockedStudy && sharedGrid==0)
                foreach (var anchor in anchors)
                {
                    var site=new FactoryPowerSite { Production=layout, Center=anchor, Stand=anchor, Reach=reach };
                    supplement=measured.PlanGridLoad(site,minimumPower);
                    yield return reachable(supplement) && LandingGround.Fits(factory,supplement) ? supplement : null;
                }
        }

        // The finished belts move the end of a sorter by a few centimetres. One that
        // was planned at the very edge of its pole may then lie outside of it. Bring
        // the same grid closer, and never join it with another one by the way.
        private long edgeDraw;
        private BuildPreview[] EdgePole(Vector3 plug, Vector3 stand, float reach, BuildPreview[] layout)
        {
            var pole=equipment.FirstOrDefault(m=>!m.prefabDesc.isPowerGen);
            if(pole==null) return null;
            var at=Position(plug);
            int grid=0;
            double gap=double.MaxValue;
            foreach(var n in existing)
            {
                if(n.Network<=0) continue;
                double outside=Math.Sqrt(n.Position.DistanceSquared(at))-n.Cover;
                if(outside<gap) { gap=outside; grid=n.Network; }
            }
            // A sorter draws less than one turbine makes and its row was quoted with it.
            if(grid==0 || gap<=0 || gap>1 || edgeDraw>5000 && BlockReserve(grid)<edgeDraw) return null;
            var d=pole.prefabDesc;
            float cover=d.powerCoverRadius-.2f;
            foreach(var p in PlanetPowerSites.Near(planet,plug,Mathf.CeilToInt(cover))
                .Where(p=>(p-stand).sqrMagnitude<=reach*reach).OrderBy(p=>(p-plug).sqrMagnitude))
            {
                var model=new PowerSimulation.Node { Position=Position(p),Cover=d.powerCoverRadius,
                    Connect=d.powerConnectDistance,Clearance=Clearance(d) };
                if(model.Position.DistanceSquared(at)>cover*cover || existing.Any(n=>PowerSimulation.Conflicts(model,n))) continue;
                var joined=existing.Where(n=>WouldConnect(model,n)).Select(n=>n.Network).Distinct().ToArray();
                if(joined.Length!=1 || joined[0]!=grid || !CanPlace(pole,p,layout)) continue;
                var rotation=Maths.SphericalRotation(p,0);
                return new[]{ new BuildPreview { item=pole,desc=d,lpos=p,lpos2=p,lrot=rotation,lrot2=rotation,
                    condition=EBuildCondition.Ok,parameters=new int[0] } };
            }
            return null;
        }

        internal double AvailableFraction(int entityId, bool windOnly)
        {
            PowerSystem system = factory.powerSystem;
            if (entityId <= 0 || entityId >= factory.entityCursor || factory.entityPool[entityId].id != entityId)
                return 0;
            int consumer = factory.entityPool[entityId].powerConId;
            if (consumer <= 0)
                return 0;
            int network = system.consumerPool[consumer].networkId;
            if (network <= 0 || !firm.ContainsKey(network))
                return 0;
            long available = windOnly ? firm[network] : Math.Max(firm[network], system.netPool[network].energyCapacity);
            return demand[network] == 0 ? 1 : Math.Min(1, (double)available / demand[network]);
        }

        private static bool WouldConnect(PowerSimulation.Node a, PowerSimulation.Node b)
        {
            float reach = Math.Max(a.Connect, b.Connect);
            return a.Position.DistanceSquared(b.Position) <= reach * reach;
        }

        private bool ConflictsWithPendingWind(PowerSimulation.Node candidate)
        {
            if (!candidate.Wind || factory.prebuildCount==0 || factory.prebuildPool==null)
                return false;
            for (int i = 1; i < factory.prebuildCursor; i++)
            {
                PrebuildData prebuild = factory.prebuildPool[i];
                if (prebuild.id != i || candidate.Position.DistanceSquared(Position(prebuild.pos)) >= 110.25f)
                    continue;
                ItemProto item = LDB.items.Select(prebuild.protoId);
                if (item != null && item.prefabDesc != null && IsWind(item))
                    return true;
            }
            return false;
        }

        private bool CanPlace(ItemProto item, Vector3 position, BuildPreview[] layout)
        {
            PrefabDesc desc = item.prefabDesc;
            float clearance = Clearance(desc);
            foreach (BuildPreview part in layout)
            {
                if (part.desc.isSilo || part.desc.isEjector)
                {
                    if(part.desc.isEjector && !MuzzleClearance.Apart(factory,part.lpos,desc,position,Quaternion.identity)) return false;
                    // A Tesla tower can cover the silo from beside its short face.
                    // The silo's circumscribed radius alone exceeds the tower's coverage.
                    if (!SurfaceSupply.OutsideFacility(position, part, clearance)) return false;
                    continue;
                }
                float safe = clearance + Clearance(part.desc);
                if (part.desc.isPowerNode && !part.desc.isAccumulator)
                    safe=Math.Max(safe,desc.windForcedPower && part.desc.windForcedPower ? PowerSimulation.WindSpacing :
                        desc.geothermal && part.desc.geothermal ? PowerSimulation.GeothermalSpacing : PowerSimulation.NodeSpacing);
                if ((part.lpos - position).sqrMagnitude < safe * safe ||
                    (part.desc.isInserter && ConstructionClearance.SorterDistanceSquared(part,position) < safe * safe))
                    return false;
            }

            if (!SurfaceSupply.ClearMiner(factory,desc,position)) return false;
            if (siteSurvey == null) return FitsWorld(desc, position);
            // KeyValuePair<int,Vector3> uses the runtime's ValueType equality
            // and can hash a whole planet's worth of positions by item alone.
            Dictionary<Vector3,bool> spots;
            if (!siteSurvey.TryGetValue(item.ID, out spots))
                siteSurvey.Add(item.ID, spots = new Dictionary<Vector3,bool>());
            bool fits;
            if (!spots.TryGetValue(position, out fits)) spots[position] = fits = FitsWorld(desc, position);
            return fits;
        }

        // One synchronous warehouse search may try hundreds of layouts over the same terrain.
        // Only the world's collider answer is shared; each proposed belt and sorter is tested above.
        internal void BeginPlacementSurvey()
        {
            siteSurvey = new Dictionary<int, Dictionary<Vector3,bool>>();
            surveyedPorts = new Dictionary<FuelLine,FuelPort[][]>();
        }

        private bool FitsWorld(PrefabDesc desc, Vector3 position)
        {
            Vector3 ground;
            if (!desc.geothermal && !NaturalPower.MayFloat(planet,desc) &&
                !SurfaceGround.TryDry(planet, position, out ground)) return false;
            Quaternion rotation = Maths.SphericalRotation(position, 0);
            if (!MuzzleClearance.Fits(factory,desc,position,rotation)) return false;
            if (!LandingGround.FacilityFits(factory, desc, position, rotation)) return false;
            if (!SurfaceGround.SupportsFacility(planet, desc, position, rotation)) return false;
            int obstacles = (1 << (int)Layer.BuildingCollider) | (1 << (int)Layer.BuildPreview) |
                (1 << (int)Layer.Vein) | SurfaceGround.Plants;
            return !ConstructionClearance.CheckBox(position + rotation * desc.buildCollider.pos, desc.buildCollider.ext,
                rotation * desc.buildCollider.q, obstacles, QueryTriggerInteraction.Collide);
        }

        private PowerSimulation.Point Position(Vector3 point)
        {
            point = point.normalized * (planet.realRadius + 0.2f);
            return new PowerSimulation.Point(point.x, point.y, point.z);
        }

        internal long FirmSpareAt(Vector3 point, float relayReach)
        {
            var target = Position(point);
            return existing.Where(node => node.Position.DistanceSquared(target) <=
                    Math.Pow(Math.Max(node.Cover, relayReach > 0 ? Math.Max(relayReach, node.Connect) : 0), 2))
                .Select(node => Math.Max(0L, firm[node.Network] - demand[node.Network])).DefaultIfEmpty(0L).Max();
        }

        internal bool OverloadedAt(Vector3 point)
        {
            var plug = Position(point);
            return existing.Any(n => demand[n.Network] > firm[n.Network] &&
                plug.DistanceSquared(n.Position) <= n.Cover * n.Cover);
        }

        internal Func<Vector3, bool> DepotCoverage(Vector3 source, float radius, long minimum)
        {
            var origin = Position(source);
            var funded = existing.Where(n => firm[n.Network] - demand[n.Network] >= minimum &&
                n.Position.DistanceSquared(origin) <= (radius + n.Cover) * (radius + n.Cover)).ToArray();
            if (funded.Length == 0) return null;
            return point =>
            {
                var plug = Position(point);
                return funded.Any(n => n.Position.DistanceSquared(plug) <= n.Cover * n.Cover);
            };
        }

        // A sorter shares the whole network's reserve with the other proposed arms.
        // Reuse the normal network priority when two coverage disks overlap.
        internal bool CanStartFuelLine(BuildPreview[] parts)
        {
            // Brownout is enough to move the first fuel. Do not count future generating capacity.
            foreach (var part in parts.Where(p => p.desc.isPowerConsumer))
            {
                var point = Position(LabStack.PowerPosition(factory, part));
                if (!existing.Any(n => n.Network > 0 && n.Position.DistanceSquared(point) <= n.Cover * n.Cover &&
                    factory.powerSystem.netPool[n.Network].energyCapacity > 0 &&
                    factory.powerSystem.netPool[n.Network].consumerRatio > 0)) return false;
            }
            return true;
        }

        internal bool ExistingGridServes(BuildPreview[] layout)
        {
            var loads = layout.Where(p => p.desc.isPowerConsumer).Select(p => new PowerSimulation.Load {
                Position = Position(LabStack.PowerPosition(factory, p)), Work = Math.Max(p.desc.workEnergyPerTick, p.desc.idleEnergyPerTick),
                NewConstruction = true
            }).ToArray();
            var nodes = existing.Where(n => loads.Any(l => n.Position.DistanceSquared(l.Position) <= n.Cover * n.Cover)).ToArray();
            var reserve = nodes.Select(n => n.Network).Distinct().ToDictionary(id => id, id => firm[id] - demand[id]);
            return PowerSimulation.CanServe(nodes, reserve, loads, new PowerSimulation.Node[0]) &&
                MeetsMargin(new FactoryPowerSite { Production=layout },new BuildPreview[0]);
        }

        private long WindCapacity(long nominal)
        {
            return (long)(planet.windStrength * (float)nominal);
        }

        private static float Clearance(PrefabDesc desc)
        {
            Vector3 ext = desc.buildCollider.ext;
            return Math.Max(0.55f, Mathf.Sqrt(ext.x * ext.x + ext.z * ext.z));
        }

        private static int EquipmentCost(ItemProto item)
        {
            RecipeProto recipe = item.handcraft;
            return recipe == null ? 1 : Math.Max(1, (recipe.ItemCounts.Sum() + item.handcraftProductCount - 1) /
                Math.Max(1, item.handcraftProductCount));
        }
    }
}
