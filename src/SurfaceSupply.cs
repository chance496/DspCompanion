using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Grid = DspLayoutPlanner.BeltSurfaceGrid;
using Cell = DspLayoutPlanner.BeltRouting.Cell;

namespace DspLayoutPlanner
{
    internal sealed partial class SurfaceSupply
    {
        internal SiteRecovery Recovery;
        private readonly Dictionary<int,List<MinerSite>> salvageSites=new Dictionary<int,List<MinerSite>>();

        // Only the recovery pass sees through paid objects. Keep the same
        // ground footprint and native vein fan as the normal bearing survey.
        private IEnumerable<int> SurveyRecovery(VeinData[] bank,VeinData[] nearby,Grid grid,List<MinerSite> sites)
        {
            var cells=new HashSet<Cell>();
            var d=miner.prefabDesc;
            var feet=new GroundFootprint(d);
            var local=new VeinData[nearby.Length];
            var hits=new List<int>();
            int work=0;
            foreach(var v in bank)
            {
                var origin=grid.Cell(v.pos);
                for(int x=-9;x<=9;x++)
                for(int y=-8;y<=8;y++)
                {
                    var c=new Cell(origin.X+x,origin.Y+y);
                    if(!grid.Contains(c)) continue;
                    var pos=grid.World(c);
                    float r=(pos-v.pos).sqrMagnitude;
                    if(r<25 || r>83 || !cells.Add(c)) continue;
                    int count=0;
                    foreach(var a in nearby)
                        if((a.pos-pos).sqrMagnitude<121) local[count++]=a;
                    var basis=Maths.SphericalRotation(pos,0);
                    for(int yaw=0;yaw<360;yaw+=10)
                    {
                        if(++work%48==0) yield return work;
                        var rot=basis*Quaternion.Euler(0,yaw,0);
                        if(feet.Overlaps(pos,rot,local,count)) continue;
                        var pose=new Pose(pos,rot);
                        hits.Clear();
                        bool matched=false,blocked=false;
                        long reserve=0;
                        for(int i=0;i<count;i++)
                        {
                            var a=local[i];
                            if(a.type==EVeinType.Oil || !MinerComponent.IsTargetVeinInRange(a.pos,pose,d)) continue;
                            if(a.productId!=v.productId || a.minerCount>=ProductionSimulation.MinerSockets)
                            { blocked=true; break; }
                            if(a.groupIndex==v.groupIndex) matched=true;
                            hits.Add(a.id);
                            reserve+=ProductionSimulation.SharedVeinReserve(a.amount,a.minerCount);
                        }
                        if(blocked || !matched || !Recovery.Facility(d,pos,rot)) continue;
                        sites.Add(new MinerSite {Position=pos,Rotation=rot,Yaw=yaw,Veins=hits.ToArray(),Reserve=reserve});
                    }
                }
            }
        }

        private bool SalvageTile(Vector3 point)
        {
            if(Recovery==null || !Dry(point)) return false;
            var belt=Preview(LDB.items.Select(2001),point,Maths.SphericalRotation(point,0));
            return Recovery.Fits(new[]{belt});
        }

        private sealed class OreExit
        {
            internal MinerSite Site;
            internal Cell Start, Next;
            internal int Heading, Slot;
            internal double Score;
        }

        // Reverse breadth-first search. Seed only straight, clear station
        // entries. Every predecessor then names a physical belt to the PLS.
        private sealed class OrePaths
        {
            internal readonly Grid Grid;
            private readonly SurfaceSupply owner;
            private readonly Dictionary<Cell,bool> terrain=new Dictionary<Cell,bool>();
            private readonly Dictionary<Cell,Vector3> points=new Dictionary<Cell,Vector3>();
            private readonly HashSet<Cell> taken=new HashSet<Cell>();
            private readonly List<BuildPreview> units=new List<BuildPreview>();
            private readonly Dictionary<Cell,Cell> next=new Dictionary<Cell,Cell>();
            private readonly Dictionary<Cell,int> ports=new Dictionary<Cell,int>();
            internal readonly Dictionary<Cell,int> Range=new Dictionary<Cell,int>();
            private readonly Queue<Cell> pending=new Queue<Cell>();
            private readonly List<KeyValuePair<Cell,int>> starts=new List<KeyValuePair<Cell,int>>();
            private BuildPreview tower;
            private Vector3 stand;
            private float radius;

            internal OrePaths(SurfaceSupply supply,Grid grid)
            {
                owner=supply; Grid=grid;
            }
            private Vector3 Point(Cell c)
            {
                Vector3 p;
                if(!points.TryGetValue(c,out p)) points.Add(c,p=Grid.World(c));
                return p;
            }
            internal bool Land(Cell c)
            {
                bool ok;
                if(!terrain.TryGetValue(c,out ok))
                    terrain.Add(c,ok=Grid.Contains(c) && (owner.GroundBeltClear(Point(c),0) || owner.SalvageTile(Point(c))));
                return ok;
            }
            internal void Reset(BuildPreview pad,Vector3 approach,float reach)
            {
                tower=pad; stand=approach; radius=reach*reach;
                taken.Clear(); units.Clear();
            }
            internal void Use(BuildPreview unit,Cell[] route)
            {
                units.Add(unit);
                taken.UnionWith(route);
            }
            private bool Open(Cell c)
            {
                if(taken.Contains(c) || !Land(c)) return false;
                var p=Point(c);
                if((p-stand).sqrMagnitude>radius ||
                    (p-tower.lpos).sqrMagnitude<196 && !OutsideFacility(p,tower,.5f)) return false;
                foreach(var m in units)
                    if((p-m.lpos).sqrMagnitude<49 && !OutsideFacility(p,m,.55f)) return false;
                return true;
            }
            internal IEnumerable<int> Flood(StationComponent dock,HashSet<int> busy,int distance)
            {
                pending.Clear(); next.Clear(); Range.Clear(); ports.Clear(); starts.Clear();
                for(int i=0;i<tower.desc.portPoses.Length;i++)
                {
                    if(busy.Contains(i) || dock!=null && !LocalInputFree(owner.planet.factory,dock,i)) continue;
                    var p=tower.desc.portPoses[i];
                    Cell end; int dir;
                    if(!Grid.TryPort(tower.lpos+tower.lrot*p.position,tower.lrot*p.forward,out end,out dir)) continue;
                    Cell lead=Grid.Step(end,dir);
                    if(!Grid.Neighbors(end,lead) || taken.Contains(end) || taken.Contains(lead) ||
                        Range.ContainsKey(end) || Range.ContainsKey(lead)) continue;
                    if(dock==null ? !Land(end) || !Land(lead) :
                        !owner.GroundBeltClear(Point(end),dock.entityId) || !owner.GroundBeltClear(Point(lead),dock.entityId)) continue;
                    starts.Add(new KeyValuePair<Cell,int>(end,dir));
                    ports[end]=i;
                    Range[end]=1; Range[lead]=2; next[lead]=end;
                    pending.Enqueue(lead);
                }
                int visits=0;
                while(pending.Count>0)
                {
                    var c=pending.Dequeue();
                    int length=Range[c]+1;
                    if(length>distance) break;
                    if(++visits%192==0) yield return visits;
                    for(int d=0;d<4;d++)
                    {
                        var n=Grid.Step(c,d);
                        if(Range.ContainsKey(n) || !Grid.Neighbors(c,n) || !Open(n)) continue;
                        next.Add(n,c); Range.Add(n,length); pending.Enqueue(n);
                    }
                }
            }
            // A ground flood cannot cross a live factory belt. Route from
            // all viable miner ports to all free station ports in one profile
            // search. Keep both native sockets level and recheck the sweep.
            internal IEnumerable<int> Cross(List<OreExit> exits,Dictionary<int,int> sockets,
                StationComponent dock,List<BuildPreview> layout,ItemProto belt,HashSet<int> busy)
            {
                int levels=Math.Min(2,BeltLevels());
                if(levels==0 || starts.Count==0) yield break;
                var f=owner.planet.factory;
                var goals=new Dictionary<KeyValuePair<Cell,int>,int>(BeltRouting.PortKeys);
                foreach(var p in starts)
                    goals[new KeyValuePair<Cell,int>(p.Key,p.Value^2)]=ports[p.Key];
                var sources=new Dictionary<KeyValuePair<Cell,int>,OreExit>(BeltRouting.PortKeys);
                int examined=0;
                foreach(var exit in exits.OrderByDescending(e=>e.Site.Veins.Length).ThenByDescending(e=>e.Site.Reserve))
                {
                    if(++examined%64==0) yield return 1;
                    if((exit.Site.Position-stand).sqrMagnitude>radius || !Open(exit.Start) || !Open(exit.Next)) continue;
                    var key=new KeyValuePair<Cell,int>(exit.Start,exit.Heading);
                    if(sources.ContainsKey(key)) continue;
                    bool full=false;
                    foreach(int id in exit.Site.Veins)
                    {
                        int n; sockets.TryGetValue(id,out n);
                        if(n+f.veinPool[id].minerCount>=ProductionSimulation.MinerSockets) full=true;
                    }
                    if(!full) sources.Add(key,exit);
                    if(sources.Count>=96) break;
                }
                var open=owner.FreeAtHeight(Grid,c=>ports.ContainsKey(c) || Open(c),layout,levels);
                var bridge=new BeltRouting.BridgeSearch { Ramp=RealRamp(Grid) };
                for(int retry=0;retry<3 && sources.Count>0;retry++)
                {
                    var profile=new BeltRouting.HeightRoute();
                    foreach(int step in bridge.Steps(sources.Keys,new BeltRouting.HeightGoals(goals.Keys),
                        (c,h)=>(Point(c)-stand).sqrMagnitude<=radius && open(c,h),Grid.Neighbors,levels,
                        LearnedPatterns.RampSteps,4600,profile)) yield return step;
                    var path=profile.Cells;
                    if(path==null || path.Length<3) yield break;
                    var first=new KeyValuePair<Cell,int>(path[0],BeltRouting.Heading(path[1].X-path[0].X,path[1].Y-path[0].Y));
                    OreExit selected;
                    if(!sources.TryGetValue(first,out selected)) yield break;
                    sources.Remove(first);
                    var site=selected.Site;
                    var machine=Preview(f.veinPool[site.Veins[0]].type==EVeinType.Oil ? owner.oilExtractor : owner.miner,
                        site.Position,site.Rotation);
                    machine.parameters=site.Veins; machine.paramCount=site.Veins.Length;
                    var belts=MakeProfile(belt,tower,Grid,profile);
                    if(belts==null) continue;
                    belts[0].input=machine; belts[0].inputFromSlot=selected.Slot;
                    int port=ports[path.Last()];
                    var tail=belts.Last();
                    tail.outputToSlot=port;
                    if(dock!=null) { tail.output=null; tail.outputObjId=dock.entityId; }
                    var forward=tower.lpos+tower.lrot*tower.desc.portPoses[port].position-tail.lpos;
                    tail.lrot=tail.lrot2=Quaternion.LookRotation(Vector3.ProjectOnPlane(forward,tail.lpos.normalized),tail.lpos.normalized);
                    int before=layout.Count;
                    layout.Add(machine); layout.AddRange(belts);
                    if(owner.Recovery==null ? !LandingGround.Fits(f,layout.ToArray()) : !owner.Recovery.Fits(layout.ToArray()))
                    {
                        layout.RemoveRange(before,layout.Count-before); continue;
                    }
                    busy.Add(port); Use(machine,path);
                    foreach(int id in site.Veins)
                    {
                        int n; sockets.TryGetValue(id,out n); sockets[id]=n+1;
                    }
                    yield break;
                }
            }

            // The cheapest path may come back through the miner itself.
            // Retry from all open ports with that footprint in the map.
            internal Cell[] Detour(OreExit exit,BuildPreview miner,out int port)
            {
                port=-1;
                var route=BeltRouting.FindFrom(starts,exit.Start,exit.Heading^2,c=>
                    Range.ContainsKey(c) && (c.Equals(exit.Start) || OutsideFacility(Point(c),miner,.45f)),
                    2200,Grid.Neighbors);
                if(route==null || route.Length<3 || route.Length!=route.Distinct().Count()) return null;
                port=ports[route[0]];
                Array.Reverse(route);
                return route;
            }
            internal Cell[] Route(OreExit exit,BuildPreview miner,out int port)
            {
                port=-1;
                var path=new List<Cell>{exit.Start};
                Cell at=exit.Next;
                while(true)
                {
                    if(at.Equals(exit.Start)) return null;
                    var p=Point(at);
                    if((p-miner.lpos).sqrMagnitude<49 && !OutsideFacility(p,miner,.42f)) return null;
                    path.Add(at);
                    if(ports.TryGetValue(at,out port)) return path.ToArray();
                    at=next[at];
                }
            }
        }

        // Geometry comes from the actual quote. Do not rescan the factory
        // and restore nearby colliders just to explain an unsuccessful yaw.
        internal string WellStatus(VeinData well)
        {
            return oilExtractor==null ? "no extractor" : "rate="+OilRate(well,0).ToString("0.#");
        }

        internal IEnumerable<int> OreGroup(VeinData[] bank,SurfacePower budget,List<Vector3> avoid,
            int limit,StationPlacement best,StationComponent dock)
        {
            return SurveySites(OreGroupSites(bank,budget,avoid,limit,best,dock),()=>best.Parts==null);
        }

        private IEnumerable<int> OreGroupSites(VeinData[] bank,SurfacePower budget,List<Vector3> avoid,
            int limit,StationPlacement best,StationComponent dock)
        {
            if(miner==null || bank.Length==0 || limit<=0) yield break;
            var f=planet.factory;
            var center=bank.Aggregate(Vector3.zero,(sum,v)=>sum+v.pos).normalized*planet.realRadius;
            float reach=player.mecha.buildArea-2;
            var grid=new Grid(planet,center,Vector3.zero,true,96);
            var paths=new OrePaths(this,grid);
            var sites=new List<MinerSite>();
            var radius=bank.Max(v=>(v.pos-center).magnitude)+22;
            var nearby=veins.Where(v=>(v.pos-center).sqrMagnitude<radius*radius).ToArray();
            bool oil=bank[0].type==EVeinType.Oil;
            var unit=oil ? oilExtractor : miner;
            if(oil)
            {
                if(unit==null || Recovery==null || bank[0].minerCount!=0) yield break;
                var pos=planet.aux.Snap(bank[0].pos,true);
                if(!Dry(pos)) yield break;
                for(int yaw=0;yaw<360;yaw+=90)
                {
                    var rot=Maths.SphericalRotation(pos,yaw);
                    if(Recovery.Facility(unit.prefabDesc,pos,rot))
                        sites.Add(new MinerSite {Position=pos,Rotation=rot,Yaw=yaw,Veins=new[]{bank[0].id},Reserve=bank[0].amount});
                }
            }
            else if(Recovery==null)
            {
                foreach(int step in MiningPlacement.PadSites(planet,miner.prefabDesc,bank,nearby,grid,sites))
                    yield return step;
            }
            else if(!salvageSites.TryGetValue(bank[0].groupIndex,out sites))
            {
                sites=new List<MinerSite>();
                foreach(int step in SurveyRecovery(bank,nearby,grid,sites)) yield return step;
                salvageSites[bank[0].groupIndex]=sites;
            }
            var exits=new List<OreExit>();
            int count=0;
            foreach(var site in sites)
            {
                if(++count%128==0) yield return count;
                for(int i=0;i<unit.prefabDesc.portPoses.Length;i++)
                {
                    var socket=unit.prefabDesc.portPoses[i];
                    Cell start; int heading;
                    if(!grid.TryPort(site.Position+site.Rotation*socket.position,site.Rotation*socket.forward,out start,out heading)) continue;
                    var next=Grid.Step(start,heading);
                    if(grid.Neighbors(start,next) && paths.Land(start) && paths.Land(next))
                        exits.Add(new OreExit { Site=site,Start=start,Next=next,Heading=heading,Slot=i });
                }
            }
            best.Poses=sites.Count; best.Exits=exits.Count;
            if(exits.Count==0) yield break;
            var tower=LDB.items.Select(2103);
            var belt=LDB.items.Select(2001);
            int tried=0,high=0,main=budget.BlockGrid();
            foreach(var pos in StationPlacement.OreSpots(player,center,tower,avoid,dock,Recovery,oil))
            {
                yield return 0;
                if(pos==Vector3.zero) continue;
                var station=Preview(tower,pos,dock==null ? Maths.SphericalRotation(pos,0) : f.entityPool[dock.entityId].rot);
                Vector3 stand;
                if(!SurfaceGround.TryStand(planet,(pos+center).normalized*planet.realRadius,out stand) ||
                    (pos-stand).magnitude>reach-9) continue;
                best.Spots++;
                paths.Reset(station,stand,reach);
                var layout=new List<BuildPreview>();
                if(dock==null) layout.Add(station);
                var busy=new HashSet<int>();
                var sockets=new Dictionary<int,int>();
                var ends=new List<int>();
                int taps=0;
                for(int lane=0;lane<limit;lane++)
                {
                    int depth=Math.Min(94,grid.Cell(pos).Distance(grid.Cell(center))+28);
                    foreach(int work in paths.Flood(dock,busy,depth)) yield return work;
                    if(paths.Range.Count<=2) break;
                    var ranked=new List<OreExit>();
                    int scanned=0;
                    foreach(var exit in exits)
                    {
                        if(++scanned%128==0) yield return 1;
                        int span;
                        if(!paths.Range.TryGetValue(exit.Next,out span) || !paths.Range.ContainsKey(exit.Start)) continue;
                        int gain=0;
                        foreach(int id in exit.Site.Veins)
                        {
                            int n; sockets.TryGetValue(id,out n);
                            if(n+f.veinPool[id].minerCount>=ProductionSimulation.MinerSockets) { gain=0; break; }
                            gain+=n==0 && f.veinPool[id].minerCount==0 ? 12 : 10;
                        }
                        if(gain==0) continue;
                        exit.Score=(double)gain/((tried%3==1 ? 180 : 70)+span);
                        ranked.Add(exit);
                    }
                    yield return 0;
                    int attempts=0,detours=0;
                    foreach(var exit in ranked.OrderByDescending(e=>e.Score).ThenByDescending(e=>e.Site.Reserve))
                    {
                        if(++attempts%8==0) yield return 0;
                        var site=exit.Site;
                        if((site.Position-stand).sqrMagnitude>reach*reach) continue;
                        var machine=Preview(unit,site.Position,site.Rotation);
                        machine.parameters=site.Veins; machine.paramCount=site.Veins.Length;
                        int port;
                        var route=paths.Route(exit,machine,out port);
                        if(route==null && detours<4 && site.Veins.Length>=3 &&
                            LandingGround.Fits(f,new[]{machine}.Concat(layout).ToArray()))
                        {
                            detours++;
                            route=paths.Detour(exit,machine,out port);
                        }
                        if(route==null) continue;
                        var belts=MakeBelt(belt,station,route,grid);
                        belts[0].input=machine; belts[0].inputFromSlot=exit.Slot;
                        var tail=belts.Last();
                        tail.outputToSlot=port;
                        if(dock!=null) { tail.output=null; tail.outputObjId=dock.entityId; }
                        var forward=pos+station.lrot*station.desc.portPoses[port].position-tail.lpos;
                        tail.lrot=tail.lrot2=Quaternion.LookRotation(Vector3.ProjectOnPlane(forward,tail.lpos.normalized),tail.lpos.normalized);
                        int before=layout.Count;
                        layout.Add(machine); layout.AddRange(belts);
                        if(Recovery==null ? !LandingGround.Fits(f,layout.ToArray()) : !Recovery.Fits(layout.ToArray()))
                        {
                            layout.RemoveRange(before,layout.Count-before);
                            continue;
                        }
                        foreach(int id in site.Veins)
                        {
                            int n; sockets.TryGetValue(id,out n); sockets[id]=n+1;
                        }
                        busy.Add(port); paths.Use(machine,route);
                        ends.Add(before); taps+=machine.paramCount;
                        break;
                    }
                    if(ends.Count<=lane && Recovery!=null && tried<(oil ? 12 : 4) && lane<3)
                    {
                        int before=layout.Count;
                        foreach(int step in paths.Cross(exits,sockets,dock,layout,belt,busy)) yield return step;
                        if(layout.Count>before)
                        {
                            ends.Add(before); taps+=layout[before].paramCount;
                        }
                    }
                    if(ends.Count<=lane) break;
                }
                if(ends.Count>0) best.Routed++;
                while(ends.Count>0 && taps>=high)
                {
                    yield return 0;
                    var snapshot=layout.ToArray();
                    long load;
                    bool clear=Recovery==null || LandingGround.Fits(f,snapshot);
                    if(!clear)
                    {
                        int[] remove;
                        var plan=Recovery.Quote(snapshot,stand,reach,out remove);
                        if(plan!=null)
                        {
                            if(taps>high || plan.Length<best.Parts.Length)
                            { best.Parts=plan; best.Remove=remove; best.Stand=stand; high=taps; }
                            break;
                        }
                    }
                    var poles=clear ? budget.BlockPoles(snapshot,pos,stand,reach,main,out load) : null;
                    if(poles!=null)
                    {
                        var all=poles.Concat(layout).ToArray();
                        if(KeepsMiners(f,all) && LandingGround.Fits(f,all) &&
                            (RemoteIndustry.Current==null || !RemoteIndustry.Current.LocalRoutes.ConnectedStudy || WindRetirement.Fits(f,all)))
                        {
                            if(taps>high || all.Length<best.Parts.Length)
                            { best.Parts=all; best.Remove=null; best.Stand=stand; high=taps; }
                            break;
                        }
                    }
                    int cut=ends.Last(); ends.RemoveAt(ends.Count-1);
                    taps-=layout[cut].paramCount;
                    layout.RemoveRange(cut,layout.Count-cut);
                }
                if(oil)
                {
                    if(high>0 || ++tried>=20) break;
                    continue;
                }
                if(++tried>=6 && (high>=12 || limit<4 || sites.Count<32 || bank.Length<13) || tried>=10 ||
                    tried>=3 && high>=Math.Min(19,limit*5)) break;
            }
        }

        // Quote the miner and the supply station as one order. A vein
        // near a pad need not have any routable miner orientation.
        internal string RawReason { get; private set; }
        internal BuildPreview[] RawPad(BuildPreview[] planned,Vector3 stand,SurfacePower budget,int item)
        {
            var result=new LinkQuote();
            foreach(int step in RawSteps(planned,stand,budget,item,result)) { }
            return result.Path;
        }
        internal IEnumerable<int> RawSteps(BuildPreview[] planned,Vector3 stand,SurfacePower budget,int item,LinkQuote result)
        {
            var station=planned.First(p=>p.desc.isStation);
            var grid=new Grid(planet,station.lpos);
            var combined=new List<BuildPreview>{station};
            var used=new HashSet<int>();
            BuildPreview[] best=null;
            int outletsBuilt=0,ports=0,routed=0,blocked=0,unpowered=0;
            float reach=player.mecha.buildArea-2;
            bool fluid=item==1007 || item==1000;
            if(!fluid)
            {
                if(miner==null || !HasOre(item)) { RawReason="no ore or miner"; yield break; }
                // The direct exporter ranks by vein count and reserves
                // distinct veins, approach cells and station sockets.
                var export=PlanExport(station,LDB.items.Select(2001),item,540,3,130,stand,reach);
                if(export!=null)
                {
                    var layout=export.Parts.Concat(new[]{station}).ToArray();
                    long load;
                    var poles=budget.BlockPoles(layout,station.lpos,stand,reach,budget.BlockGrid(),out load);
                    if(poles!=null && LandingGround.Fits(planet.factory,poles.Concat(layout).ToArray()))
                    {
                        best=poles.Concat(layout).ToArray();
                        RawReason="direct rate="+export.PerMinute;
                        if(export.Parts.Count(p=>p.desc.veinMiner)>=2) { result.Path=best; yield break; }
                    }
                }
            }
            // Re-anchor the grid on a short straight lead-in if the
            // direct station grid could not reach a second vein bank.
            for(int i=0;i<station.desc.portPoses.Length;i++)
            {
                yield return 1;
                var pose=station.desc.portPoses[i];
                BeltRouting.Cell at; int heading;
                if(!grid.TryPort(station.lpos+station.lrot*pose.position,station.lrot*pose.forward,out at,out heading)) continue;
                var step=Grid.Step(at,heading);
                var lane=MakeBelt(LDB.items.Select(2001),station,new[]{Grid.Step(step,heading),step,at},grid);
                lane.Last().outputToSlot=i;
                var path=lane.Concat(combined).ToList();
                ports++;
                var feed=new LinkQuote();
                foreach(int slice in PumpFeedSteps(lane[0],item,!fluid,item==1007 ? 1 : 30,fluid ? 1 : 600,
                    path,used,stand,reach,feed)) yield return slice;
                var branch=feed.Path;
                if(branch==null) continue;
                routed++;
                var all=branch.Concat(path).ToArray();
                if(!LandingGround.Fits(planet.factory,all)) { blocked++; continue; }
                yield return 1;
                long draw;
                var poles=budget.BlockPoles(all,station.lpos,stand,reach,budget.BlockGrid(),out draw);
                // A seep beyond the end of the grid can run on its own turbines.
                int cost;
                if(poles==null && fluid) poles=budget.Plan(all,station.lpos,stand,reach,out draw,out cost,.5);
                if(poles==null) { unpowered++; continue; }
                var powered=poles.Concat(all).ToArray();
                if(!LandingGround.Fits(planet.factory,powered)) { blocked++; continue; }
                if(fluid || best==null || all.Where(p=>p.desc.veinMiner).Sum(p=>p.paramCount)>
                    best.Where(p=>p.desc.veinMiner).Sum(p=>p.paramCount))
                    best=powered;
                combined=all.ToList();
                foreach(var machine in branch.Where(p=>p.desc.veinMiner || p.desc.oilMiner))
                    if(machine.parameters!=null) used.UnionWith(machine.parameters);
                if(++outletsBuilt>=3 || item==1007 && outletsBuilt==2) break;
            }
            RawReason="ports="+ports+" routed="+routed+" blocked="+blocked+" unpowered="+unpowered;
            result.Path=best;
        }

        internal AutoBuilder PumpInlet(StationComponent destination,int fluid)
        {
            return PumpInlet(destination,fluid,false);
        }

        internal AutoBuilder PumpInlet(StationComponent destination,int fluid,bool extendMine)
        {
            var quote=new LinkQuote();
            foreach(int step in PumpSteps(destination,fluid,extendMine,quote)) { }
            return quote.Job;
        }

        internal sealed class LinkStats
        {
            internal int Sites,Ports,Routes,Fits;
        }
        internal sealed class LinkQuote
        {
            internal AutoBuilder Job;
            internal BuildPreview Last;
            internal BuildPreview[] Path,Site;
            internal LinkStats Stats;
            internal PlayerStock.End[] Ends;
            internal Dictionary<KeyValuePair<BeltRouting.Cell,int>,int> Inlets;
            internal bool Proven,PowerMissing;
            internal GroundNews.Bounds Area;
        }

        internal IEnumerable<int> PumpSteps(StationComponent destination,int fluid,bool extendMine,LinkQuote quote)
        {
            return SurveySites(PumpStepsSites(destination,fluid,extendMine,quote),()=>quote.Job==null);
        }

        private IEnumerable<int> PumpStepsSites(StationComponent destination,int fluid,bool extendMine,LinkQuote quote)
        {
            if(extendMine && (miner==null || !HasOre(fluid))) yield break;
            var f=planet.factory;
            var e=f.entityPool[destination.entityId];
            var model=LDB.items.Select(e.protoId).prefabDesc;
            var grid=new Grid(planet,e.pos);
            float reach=player.mecha.buildArea-2;
            Vector3 stand;
            if(!StationPlacement.TryApproach(planet,player.position,e.pos,model,out stand)) yield break;
            var power=RemoteIndustry.Current.LocalRoutes.Blocks.QuotedGrid();
            for(int i=0;i<model.portPoses.Length;i++)
            {
                if(!LocalInputFree(f,destination,i)) continue;
                yield return 1;
                var socket=model.portPoses[i];
                BeltRouting.Cell at; int heading;
                if(!grid.TryPort(e.pos+e.rot*socket.position,e.rot*socket.forward,out at,out heading)) continue;
                var path=new[]{Grid.Step(Grid.Step(at,heading),heading),Grid.Step(at,heading),at};
                var lane=MakeBelt(LDB.items.Select(2001),null,path,grid);
                var tail=lane.Last();
                tail.outputObjId=e.id; tail.outputToSlot=i;
                tail.lrot=tail.lrot2=Quaternion.LookRotation(Vector3.ProjectOnPlane(tail.lpos-lane[1].lpos,tail.lpos.normalized),tail.lpos.normalized);
                quote.Path=null;
                bool ore=miner!=null && HasOre(fluid);
                foreach(int step in PumpFeedSteps(lane[0],fluid,ore,ore && !extendMine ? 120 : 30,
                    ore ? (extendMine ? 600 : 14400) : 1,lane.ToList(),new HashSet<int>(),stand,reach,quote)) yield return step;
                var pump=quote.Path;
                if(pump==null) continue;
                var parts=pump.Concat(lane).ToArray();
                if(!LandingGround.Fits(f,parts)) continue;
                quote.Area.Include(f,parts);
                yield return 1;
                if(!LocalInputFree(f,destination,i)) continue;
                long work; int cost;
                var poles=power.BlockPoles(parts,e.pos,stand,reach,power.BlockGrid(),out work);
                if(poles==null && !extendMine) poles=power.Plan(parts,e.pos,stand,reach,out work,out cost,.25);
                if(poles==null)
                {
                    if(power.BlockReserve(power.BlockGrid())<work) quote.PowerMissing=true;
                    continue;
                }
                var plan=poles.Concat(parts).ToArray();
                if(!KeepsMiners(f,plan) || !LandingGround.Fits(f,plan)) continue;
                quote.Job=new AutoBuilder(plan,stand,"Fluid",FactoryStock.In(f),.5);
                yield break;
            }
        }

        private IEnumerable<int> PumpFeedSteps(BuildPreview head,int item,bool solid,double rate,long amount,
            List<BuildPreview> occupied,HashSet<int> used,Vector3 stand,float reach,LinkQuote quote)
        {
            var grid=new Grid(planet,head.lpos,head.output.lpos-head.lpos);
            if(grid.Cell(head.output.lpos).X<=0) yield break;
            if(solid)
            {
                var goal=new BeltRouting.Cell(-1,0);
                if((grid.World(goal)-head.lpos).sqrMagnitude<.4f) yield break;
                var ore=OreSites(grid,goal,head.lpos,item,rate,amount,used,stand,reach);
                foreach(int step in RouteSourceSteps(miner,head,grid,ore,occupied,stand,reach,quote)) yield return step;
                yield break;
            }
            if(oilExtractor!=null && HasOil(item))
            {
                var oil=OilSites(grid,item,rate,amount,used,stand,reach);
                foreach(int step in RouteSourceSteps(oilExtractor,head,grid,oil,occupied,stand,reach,quote)) yield return step;
                if(quote.Path!=null) yield break;
            }
            if(waterPump==null || !HasWater(item) ||
                ProductionSimulation.MiningPerMinute(waterPump.prefabDesc.minerPeriod,miningSpeed,1)<rate) yield break;
            var sites=new List<MinerSite>();
            foreach(int step in WaterSteps(grid,stand,reach,15,sites)) yield return step;
            foreach(int step in RouteSourceSteps(waterPump,head,grid,sites,occupied,stand,reach,quote)) yield return step;
        }

        private StationComponent localDestination;
        private Dictionary<KeyValuePair<BeltRouting.Cell,int>,Func<BuildPreview[],BuildPreview[]>> localExports;
        internal static bool LocalInputFree(PlanetFactory f,StationComponent s,int port)
        {
            if (port<0 || port>=s.slots.Length || s.slots[port].beltId!=0 || s.slots[port].storageIdx!=0) return false;
            bool output; int peer,index;
            f.ReadObjectConn(s.entityId,port,out output,out peer,out index);
            return peer==0;
        }

        // Whether a new belt can start at this tail at all. That does not
        // depend on where its tower stands.
        private bool oilTail;
        internal bool TailOpen(SurfaceOutlet source)
        {
            var quote=new LinkQuote();
            foreach(int step in TailSteps(source,quote)) { }
            return quote.Proven;
        }
        // The sockets are in the long sides, 2.12 m and 0.87 m from the centre.
        // The plant stands along the belt with its 8.3 m and reaches 4.1 m away.
        private bool OilPair(List<BuildPreview> parts,BuildPreview tap,BuildPreview opposite)
        {
            var item=LDB.items.Select(2204);
            var d=item.prefabDesc;
            var across=Vector3.Cross(tap.lpos.normalized,tap.lrot.Forward()).normalized;
            foreach (var side in new[]{across,-across})
            {
                bool placed=false;
                for (int yaw=0;yaw<360 && !placed;yaw+=90)
                {
                    for (int slot=0;slot<d.slotPoses.Length && !placed;slot++)
                    foreach (float gap in new[]{1.4f,2.4f,3.3f})
                    {
                        LaunchFeedPort port;
                        if (!LaunchFeedPort.TryPlaceOnGrid(planet,tap.lpos,side,d.slotPoses[slot],yaw,gap,out port) ||
                            !SurfaceGround.FacilityFits(planet,d,port.Center,port.Rotation)) continue;
                        var sorter=inserters.FirstOrDefault(s=>LayoutPlanner.SorterPerMinute(s,port.Span)>=
                            ThermalFuelBudget.FullLoad(d.useFuelPerTick,LDB.items.Select(1114).HeatValue));
                        if (sorter==null) continue;
                        var plant=Preview(item,port.Center,port.Rotation);
                        var arm=Preview(sorter,tap.lpos,Quaternion.LookRotation(port.Direction,tap.lpos.normalized));
                        arm.lpos2=port.End; arm.input=tap; arm.inputFromSlot=-1; arm.inputToSlot=1;
                        arm.output=plant; arm.outputToSlot=slot; arm.filterId=1114;
                        arm.parameters=new[]{port.Span}; arm.paramCount=1;
                        if (!LandingGround.Fits(planet.factory,parts.Concat(new[]{plant,arm}).ToArray())) continue;
                        parts.Add(plant); parts.Add(arm); placed=true; break;
                    }
                }
                if (!placed) return false;
                tap=opposite; // Independent taps avoid intersecting sorter sweeps.
            }
            return true;
        }

        internal IEnumerable<PowerOffer> OilLane(SurfacePower power,PhaseAState phase,FactorySurvey.OilBank bank,
            SurfaceOutlet[] stock,BuildPreview[] reserved)
        {
            var f=planet.factory;
            var end=bank.End;
            bank.Retry=GameMain.gameTick+10800;
            Vector3 forward;
            // The line that asks for power may have planned this very belt end for itself.
            if (!end.TryGetOpenDirection(f,out forward) || (LDB.items.Select(2204).prefabDesc.fuelMask &
                LDB.items.Select(1114).FuelType)==0 || bank.Burn<=0 || end.Position.magnitude>planet.realRadius+.5f ||
                reserved!=null && reserved.Any(p=>p.inputObjId==end.EntityId))
            {
                Debug.Log("DSP Layout Planner site search: oil lane tick="+GameMain.gameTick+" bank="+bank.Tank+
                    " stock="+bank.Stock+" grid="+bank.Grid+" tested=0 closed or no fuel");
                yield break;
            }
            JointRouting=GravityRouting=ExtendedRouting=oilTail=true;
            boxFeeds.Clear();
            var grid=new Grid(planet,end.Position,forward,true,LinkExtent);
            var belt=LDB.items.Select(end.BeltItem);
            int tested=0,foot=0,off=0,path=0,fit=0,reach=0,kit=0,again=0;
            Func<string> log=()=>"DSP Layout Planner site search: oil lane tick="+GameMain.gameTick+
                " bank="+bank.Tank+" tail="+end.EntityId+" grid="+bank.Grid+" stock="+bank.Stock+"/"+bank.Capacity+
                " prior="+bank.Plants.Count+" load="+bank.Load.ToString("0.000")+" incoming="+bank.Incoming.ToString("0.0")+
                " shortage="+(reserved!=null)+" tested="+tested+" footprint="+foot+" gridMiss="+off+
                " noRoute="+path+" fit="+fit+" reach="+reach+" kit="+kit+" reroute="+again;
            var free=new Dictionary<Cell,bool>();
            var empty=new List<BuildPreview>();
            Func<Cell,bool> clear=c=>IsOpen(c,grid,free,empty,end.Position,float.PositiveInfinity);
            var starts=DistantPorts(grid,1114,.01,1,new HashSet<int>(),new List<StockFeeder>(),clear,false);
            if (starts.Count==0) { Debug.Log(log()+" noPort"); yield break; }
            float range=player.mecha.buildArea-2;
            var bridge=new BeltRouting.BridgeSearch();
            // One paid trip takes at most two pairs. Leave a straight lead for the next trip.
            for (int pairs=bank.Pairs;pairs>0;pairs--)
            for (int radius=8;radius<=60 && path+fit+reach+kit<(pairs==2 ? 12 : 24);radius+=4)
            for (int angle=0;angle<360;angle+=15)
            for (int dir=0;dir<4;dir++)
            {
                if (path+fit+reach+kit>=(pairs==2 ? 12 : 24)) continue;
                if ((tested++ & 3)==0) yield return null;
                var entry=grid.Cell(end.Position+Maths.SphericalRotation(end.Position,angle).Forward()*radius);
                var cells=new List<Cell>{entry};
                if (!clear(entry)) { foot++; continue; }
                // Seven tiles are about 8.8 m, one plant along the belt. Adjust at
                // band changes and let the real colliders decide the final fit.
                int pitch=7;
                var c=entry;
                for (int i=1;i<=pitch*(pairs-1)+4;i++)
                {
                    var next=Grid.Step(c,dir);
                    if (!grid.Neighbors(c,next) || !clear(next)) break;
                    cells.Add(next); c=next;
                    if (i==pitch && pitch<10 && (grid.World(c)-grid.World(entry)).sqrMagnitude<74) pitch++;
                }
                if (cells.Count<pitch*(pairs-1)+5) { foot++; continue; }
                var lane=MakeBelt(belt,null,cells.ToArray(),grid);
                FaceOut(lane);
                var tail=lane.Last();
                tail.parameters=new[]{1114,0}; tail.paramCount=2;
                var parts=lane.ToList();
                if (!OilPair(parts,lane[1],lane[2]) || pairs==2 && !OilPair(parts,lane[1+pitch],lane[2+pitch]) ||
                    !SpurClear(tail,parts)) { foot++; continue; }
                if (!power.OilGrid(parts,bank.Grid)) { off++; continue; }
                yield return null;
                var goal=Grid.Step(entry,dir^2);
                if (!grid.Neighbors(goal,entry) || !clear(goal)) { path++; continue; }
                var targets=new BeltRouting.HeightGoals(new[]{new KeyValuePair<Cell,int>(goal,dir)});
                var shut=new HashSet<Cell>();
                ForgetRefusals(grid);
                bridge.Ramp=RealRamp(grid);
                // The lane runs along the plants. A circle around them would close it.
                var light=parts.Where(p=>!p.desc.isPowerGen).ToList();
                var plants=parts.Where(p=>p.desc.isPowerGen).ToArray();
                Func<Cell,bool> open=tile=>!shut.Contains(tile) && clear(tile) && ClearsPlan(grid.World(tile),light) &&
                    plants.All(p=>OutsideFacility(grid.World(tile),p,.5f));
                BuildPreview[] layout=null;
                for (int attempt=0;attempt<4;attempt++)
                {
                    var profile=new BeltRouting.HeightRoute();
                    int levels=BeltLevels();
                    foreach (int step in bridge.Steps(starts.Keys,targets,FreeAtHeight(grid,open,parts,levels),
                        grid.Neighbors,levels,LearnedPatterns.RampSteps,24000,profile)) yield return null;
                    if (profile.Cells==null)
                        foreach (int step in FindProfile(grid,parts,open,starts.Keys,targets,32000,profile)) yield return null;
                    var route=profile.Cells;
                    if (route==null || route.Length<2) break;
                    var lead=MakeProfile(belt,lane[0],grid,profile);
                    if (lead==null)
                    {
                        if (!AvoidRamp(belt,grid,profile)) break;
                        again++; continue;
                    }
                    lead[0].inputObjId=end.EntityId; lead[0].inputFromSlot=0;
                    var all=lead.Concat(parts).ToArray();
                    if (LandingGround.Fits(f,all)) { layout=all; break; }
                    int lo=0,hi=lead.Length;
                    while (hi-lo>1)
                    {
                        yield return null;
                        int mid=(lo+hi)/2;
                        if (LandingGround.Fits(f,lead.Take(mid).Concat(parts).ToArray())) lo=mid; else hi=mid;
                    }
                    if (!(profile.Rise[lo]>0 ? refusedRise : shut).Add(route[lo])) break;
                    again++;
                }
                if (layout==null) { path++; continue; }
                if (!KeepsMiners(f,layout) || !SpurClear(tail,layout.ToList()) ||
                    reserved!=null && !LandingGround.Fits(f,reserved.Concat(layout).ToArray())) { fit++; continue; }
                Vector3 stand; float walk;
                if (!SurfaceGround.Map(planet,player.position).TryApproach((end.Position+tail.lpos).normalized*planet.realRadius,
                    7f,out stand,out walk,p=>ConstructionWorksite.CanBuild(p,layout,range))) { reach++; continue; }
                yield return null;
                if (!phase.CanBuild(layout)) { kit++; continue; }
                if (FactoryStock.Generation(f,end.EntityId)<=0 || !FactoryStock.Available(f,end) || end.Stored(f)<=0 ||
                    FactoryStock.PickupLoad(f,end.EntityId)>0 || !SurfacePower.JoinsOnly(f,layout,bank.Grid)) { Debug.Log(log()+" changed"); yield break; }
                float metres=layout.Where(p=>p.desc.isBelt && p.output!=null).Sum(p=>(p.output.lpos-p.lpos).magnitude);
                Debug.Log(log()+" pairs="+pairs+" distance="+(lane[1].lpos-end.Position).magnitude+
                    " metres="+(metres+(layout[0].lpos-end.Position).magnitude)+" burn="+bank.Burn);
                yield return new PowerOffer(PhaseADecisions.Step.District,layout,stand,
                    ()=>new AutoBuilder(layout,stand,"정제유 화력 발전 단지",stock,.1,beltSource:end)
                        { Phase=phase,CommissioningPower=true });
                yield break;
            }
            // The ground around this tail changes slowly.
            bank.Retry=GameMain.gameTick+36000;
            Debug.Log(log()+" pairs=0");
        }

        internal IEnumerable<int> TailSteps(SurfaceOutlet source,LinkQuote quote)
        {
            var f=planet.factory; Vector3 forward;
            if (!source.SelfFed || source.Finite || source.SharedEnd==null && FactoryStock.Generation(f,source.EntityId)<=0 ||
                FactoryStock.PickupLoad(f,source.EntityId)>0 || !FactoryStock.Available(f,source) ||
                !source.TryGetOpenDirection(f,out forward)) yield break;
            var pos=f.entityPool[source.EntityId].pos;
            JointRouting=GravityRouting=ExtendedRouting=true;
            oilTail=true;
            boxFeeds.Clear();
            var grid=new Grid(planet,pos,forward,true,LinkExtent);
            var ground=new Dictionary<BeltRouting.Cell,bool>();
            var pending=new List<BuildPreview>();
            Func<BeltRouting.Cell,bool> open=c=>IsOpen(c,grid,ground,pending,pos,float.PositiveInfinity);
            localExports=DistantPorts(grid,source.ItemId,.01,1,new HashSet<int>(),new List<StockFeeder>(),open,true);
            if(localExports.Count==0 && source.SharedEnd!=null)
                foreach(int step in ArmSockets(source.SharedEnd,grid,open))
                {
                    if(localExports.Count>0) break;
                    yield return step;
                }
            quote.Proven=localExports.Count>0;
        }

        private ItemProto TailSorter()
        {
            var f=planet.factory;
            foreach(int id in new[]{2014,2013,2012,2011})
                if(GameMain.history.ItemUnlocked(id) && (RemoteIndustry.Spendable(player,id)>0 ||
                    MallStock.CollectableCount(f,id)>0)) return LDB.items.Select(id);
            return null;
        }
        private void ArmSocket(int pick,int slot,Vector3 socket,int span,ItemProto sorter,int item,
            BeltRouting.Cell tile,int heading)
        {
            var key=new KeyValuePair<BeltRouting.Cell,int>(tile,heading);
            if(localExports.ContainsKey(key)) return;
            localExports[key]=belts=>{
                belts[0].inputObjId=0;
                var arm=BoxFeedPort.Export(pick,slot,socket,span,sorter,item,belts[0]);
                return new[]{arm}.Concat(belts).ToArray();
            };
        }
        private IEnumerable<int> ArmSockets(PlayerStock.End end,Grid grid,Func<BeltRouting.Cell,bool> open)
        {
            var f=planet.factory;
            var sorter=TailSorter();
            if(sorter==null) yield break;
            foreach(int pick in end.Picks(f,0))
            {
                if(!end.Unextended(f) || !GroundNews.Live(f,pick)) yield break;
                var socket=f.entityPool[pick].pos;
                var center=grid.Cell(socket);
                if(!grid.Contains(center)) continue;
                int heading=grid.Heading(center,f.entityPool[pick].rot*Vector3.forward);
                foreach(int side in new[]{(heading+1)&3,(heading+3)&3})
                {
                    var tile=center;
                    for(int span=1;span<=3;span++)
                    {
                        yield return 1;
                        tile=Grid.Step(tile,side);
                        if(!open(tile) || Math.Abs(grid.World(tile).magnitude-socket.magnitude)>.25f) continue;
                        foreach(int dir in new[]{heading,heading^2,side})
                        {
                            var next=Grid.Step(tile,dir);
                            if(open(next) && grid.Neighbors(tile,next))
                                ArmSocket(pick,-1,socket,span,sorter,end.Item,tile,dir);
                        }
                    }
                }
            }
            if(end.CubeBox<=0 || !end.FullBox(f,end.CubeBox)) yield break;
            var box=new MallStock.Box{Entity=end.CubeBox,Item=end.Item};
            var entity=f.entityPool[box.Entity];
            var shape=Preview(LDB.items.Select(entity.protoId),entity.pos,entity.rot);
            var poses=shape.desc.slotPoses;
            for(int slot=0;poses!=null && slot<poses.Length && slot<12;slot++)
            {
                yield return 1;
                if(!GroundNews.Live(f,box.Entity) || !box.FreePort(f,slot)) continue;
                var socket=entity.pos+entity.rot*poses[slot].position;
                foreach(var port in BoxFeedPort.Candidates(grid,socket,entity.rot*poses[slot].forward,planet,entity.pos))
                    if(OutsideFacility(grid.World(port.Tile),shape) && open(port.Tile))
                        ArmSocket(box.Entity,slot,socket,port.Span,sorter,end.Item,port.Tile,port.Heading);
            }
        }

        // One new paid belt per flow. Do not divert an existing tap or a
        // shared depot. Finite matrix reserves are eligible only for study.
        internal AutoBuilder LocalExport(StationComponent destination,int item,MallStock.Box box,
            SurfaceOutlet source,SurfaceOutlet[] known,out BuildPreview last)
        {
            var quote=new LinkQuote();
            foreach(int step in ExportSteps(destination,item,box,source,known,quote)) { }
            last=quote.Last;
            return quote.Job;
        }

        internal IEnumerable<int> ExportSteps(StationComponent destination,int item,MallStock.Box box,
            SurfaceOutlet source,SurfaceOutlet[] known,LinkQuote quote)
        {
            return SurveySites(ExportStepsSites(destination,item,box,source,known,quote),()=>quote.Job==null && !quote.Proven);
        }

        private IEnumerable<int> ExportStepsSites(StationComponent destination,int item,MallStock.Box box,
            SurfaceOutlet source,SurfaceOutlet[] known,LinkQuote quote)
        {
            var f=planet.factory;
            quote.Path=null;
            bool depot=box!=null;
            int id=depot ? box.Entity : source.EntityId;
            long paid=FactoryStock.Generation(f,id);
            bool shared=!depot && source.SharedEnd!=null && source.SharedEnd.Open(f);
            if (!shared && (paid<=0 || !FactoryStock.RodSource(f,id,false) && item==1802)) yield break;
            var pos=f.entityPool[id].pos;
            Vector3 forward=Vector3.zero;
            if (!depot && (!source.SelfFed || source.Finite || source.ItemId!=item ||
                FactoryStock.PickupLoad(f,id)>0 || !FactoryStock.Available(f,source) ||
                !source.TryGetOpenDirection(f,out forward))) yield break;
            bool matrix=item>=6001 && item<=6005;
            bool block=RemoteIndustry.Current!=null && RemoteIndustry.Current.LocalRoutes.Blocks!=null;
            Func<MallStock.Box,bool> allowed=b=>b!=null && b.Entity==id && b.Item==item &&
                (block ? PlanetaryFreight.BlockWorks.Share(f,b) : b.Exports==0 && b.Find(f)!=null && (matrix || !MatrixBuffers.Reserved(f,id)) &&
                FactoryStock.Generation(f,id)==paid && (FactoryStock.BoxRate(f,id)>0 ||
                matrix && b.PickupCount(f)>=25)) && FactoryStock.Generation(f,id)==paid;
            if (depot && !allowed(box)) yield break;
            var belt=LDB.items.Select(2001);
            JointRouting=GravityRouting=ExtendedRouting=true;
            var grid=new Grid(planet,pos,forward,true,LinkExtent);
            var pending=new List<BuildPreview>();
            var ground=new Dictionary<BeltRouting.Cell,bool>();
            Func<BeltRouting.Cell,bool> open=c=>IsOpen(c,grid,ground,pending,pos,float.PositiveInfinity);
            if(quote.Site!=null)
            {
                // Keep the tower out of both circular caches (ground and height).
                // Open only straight socket runs inside its oriented footprint.
                var tower=quote.Site.FirstOrDefault(p=>p.desc.isStation);
                if(tower==null || tower.desc.portPoses==null) yield break;
                pending.AddRange(quote.Site.Where(p=>p!=tower));
                var sockets=new HashSet<BeltRouting.Cell>();
                quote.Inlets=new Dictionary<KeyValuePair<BeltRouting.Cell,int>,int>(BeltRouting.PortKeys);
                for(int i=0;i<tower.desc.portPoses.Length;i++)
                {
                    yield return 1;
                    if(pending.Any(p=>p.output==tower && p.outputToSlot==i)) continue;
                    var pose=tower.desc.portPoses[i];
                    BeltRouting.Cell tile; int direction;
                    if(!grid.TryPort(tower.lpos+tower.lrot*pose.position,tower.lrot*pose.forward,out tile,out direction) ||
                        !open(tile)) continue;
                    quote.Inlets[new KeyValuePair<BeltRouting.Cell,int>(tile,direction^2)]=i;
                    sockets.UnionWith(SocketCells(grid,tile,direction,tower));
                }
                if(quote.Stats!=null) quote.Stats.Ports+=quote.Inlets.Count;
                if(quote.Inlets.Count==0) yield break;
                var terrain=open;
                open=c=>grid.Contains(c) && (sockets.Contains(c) || OutsideFacility(grid.World(c),tower,.5f)) && terrain(c);
            }
            boxFeeds.Clear();
            double drawRate=block && depot && !matrix ? (item==1101 ? 150 : item==1104 || item==1301 ? 100 : 60) : .01;
            if (depot) { boxFeeds[box]=Math.Max(1,drawRate); if(block) sharedRates[id]=boxFeeds[box]; }
            localDestination=destination;
            oilTail=!depot;
            localExports=DistantPorts(grid,item,drawRate,1,new HashSet<int>(),new List<StockFeeder>(),open,false);
            bool straightOrTurn=localExports.Count>0;
            if(shared && !straightOrTurn)
                foreach(int step in ArmSockets(source.SharedEnd,grid,open)) yield return step;
            if (localExports.Count==0)
            {
                if(quote.Site==null) Debug.Log("DSP Layout Planner site search: planetary no source socket item="+item+" entity="+id);
                yield break;
            }
            foreach(int step in ReturnSteps(destination,belt,grid,pending,ground,open,localExports.Keys,depot ? 0 : id,null,quote))
                yield return step;
            if(shared && quote.Path==null && straightOrTurn)
            {
                // A free lead can still be enclosed one cell farther on.
                localExports.Clear();
                foreach(int step in ArmSockets(source.SharedEnd,grid,open)) yield return step;
                if(localExports.Count>0)
                    foreach(int step in ReturnSteps(destination,belt,grid,pending,ground,open,localExports.Keys,0,null,quote))
                        yield return step;
            }
            var link=quote.Path;
            // A meridian anchored on the warehouse can have no legal
            // neighbour across a tropic at the far end. Reproject both
            // endpoints onto the same native grid at the other end, then
            // at the midpoint. Every leg still needs native adjacency,
            // slope, sorter and construction clearance.
            if (depot && (matrix || RemoteIndustry.Current!=null && RemoteIndustry.Current.LocalRoutes.Blocks!=null) && link==null)
            {
                var dock=f.entityPool[destination.entityId].pos;
                foreach (var anchor in new[]{dock,(dock+pos).normalized*planet.realRadius})
                {
                    if (anchor.sqrMagnitude<1) continue;
                    grid=new Grid(planet,anchor,Vector3.zero,true,LinkExtent);
                    ground.Clear();
                    localExports=DistantPorts(grid,item,drawRate,1,new HashSet<int>(),new List<StockFeeder>(),open,false);
                    if (localExports.Count==0) continue;
                    foreach(int step in ReturnSteps(destination,belt,grid,pending,ground,open,localExports.Keys,0,null,quote))
                        yield return step;
                    link=quote.Path;
                    if (link!=null) break;
                }
            }
            // AutoBuilder walks long elevated routes in sections. A first
            // study belt may need to cross the old production district.
            if (link==null || link.Length>(matrix ? 380 : 160))
            {
                if(quote.Site==null) Debug.Log("DSP Layout Planner site search: planetary route unavailable item="+item+" entity="+id+
                    " metres="+(f.entityPool[destination.entityId].pos-pos).magnitude+" ports="+localExports.Count+
                    " length="+(link==null ? 0 : link.Length));
                yield break;
            }
            quote.Area.Include(f,link);
            yield return 1;
            if(quote.Site==null && !LocalInputFree(f,destination,link[link.Length-1].outputToSlot) ||
                FactoryStock.Generation(f,id)!=paid || (depot ? !allowed(box) :
                FactoryStock.PickupLoad(f,id)>0 || !FactoryStock.Available(f,source) ||
                block && !shared && !PlayerStock.CanConnect(f,id,item))) yield break;
            var pickup=shared ? link.FirstOrDefault(p=>p.desc.isInserter) : null;
            if(pickup!=null)
            {
                source.SharedEnd.Pick=pickup.inputObjId;
                if(!source.SharedEnd.CanPick(f,pickup)) yield break;
                yield return 0;
            }
            else if(shared) source.SharedEnd.Pick=0;
            if (depot || pickup!=null)
            {
                long draw=0; int cost;
                var power=block ? RemoteIndustry.Current.LocalRoutes.Blocks.QuotedGrid() : new SurfacePower(planet,GameMain.history);
                power.OwnLoads=block;
                // A pole in the paid pad quote will already stand when the arm goes up.
                bool covered=quote.Site!=null && pickup!=null && quote.Site.Any(p=>p.desc.isPowerNode &&
                    (p.lpos-pickup.lpos).sqrMagnitude<p.desc.powerCoverRadius*p.desc.powerCoverRadius);
                var poles=covered ? new BuildPreview[0] : block ?
                    power.BlockPoles(link,pos,pos,player.mecha.buildArea-2,power.BlockGrid(),out draw) : null;
                if(poles==null) poles=power.Plan(link,pos,pos,player.mecha.buildArea-2,out draw,out cost,block ? .15 : 1);
                if(quote.Site!=null && !covered && (poles==null || poles.Length>0 &&
                    !LandingGround.Fits(f,quote.Site.Concat(poles).Concat(link).ToArray())))
                {
                    if(poles!=null && quote.Stats!=null) quote.Stats.Fits++;
                    poles=power.PlanAround(link,quote.Site,pos,pos,player.mecha.buildArea-2,block ? .15 : 1,false);
                }
                if(poles!=null) link=poles.Concat(link).ToArray();
                if (poles==null || !LandingGround.Fits(f,quote.Site==null ? link : quote.Site.Concat(link).ToArray()))
                {
                    if(poles!=null && quote.Stats!=null) quote.Stats.Fits++;
                    if(poles==null && power.BlockReserve(power.BlockGrid())<draw) quote.PowerMissing=true;
                    if(quote.Site==null) PlanetaryFreight.BlockWorks.Log("box link power="+(poles!=null)+" id="+id+
                        " cause="+(poles!=null ? "clearance" : quote.PowerMissing ? "power" : "poles"));
                    yield break;
                }
            }
            if(!KeepsMiners(f,link)) yield break;
            quote.Last=link.Last();
            Vector3 stand; float walked;
            if (!SurfaceGround.TryApproach(planet,player.position,pos,5,out stand,out walked)) yield break;
            if(quote.Site!=null) { quote.Path=link; quote.Proven=true; yield break; }
            var builder=new AutoBuilder(link,stand,"행성 물류 공급 벨트",known ?? FactoryStock.In(f),block ? .5 : 1,beltSource:source)
                { CommissioningPower=true, ExpeditionEquipment=true };
            if (depot) builder.CheckDedicatedExport=allowed;
            if(pickup!=null)
            {
                builder.TailArm=source.SharedEnd;
                PlanetaryFreight.BlockWorks.Log("end sorter item="+item+" entity="+id+" pick="+pickup.inputObjId+
                    " grade="+pickup.item.ID+" span="+pickup.parameters[0]);
            }
            quote.Job=builder;
        }

        // Limit every ingredient and the discharge independently. The
        // native clearance check still validates the assembled stack.
        internal static int ModuleFloors(double cycles,int output,int peakInput,int unlocked,double arm)
        {
            if (!(cycles>0) || output<=0 || peakInput<=0 || unlocked<=1 || !(arm>0)) return 1;
            double peak=cycles*Math.Max(peakInput,output);
            return Math.Max(1,(int)Math.Min(unlocked,Math.Min(Math.Ceiling(30/(cycles*output)),
                Math.Floor(Math.Min(360,arm)/peak))));
        }

        // Reserve a filtered discharge with a dedicated, separately paid
        // depot. An r41 plant may never share the r83 rod warehouse.
        private bool DepotForModule(Grid grid,BuildPreview machine,List<BuildPreview> layout,
            HashSet<int> occupied,RecipeProto recipe,Vector3 stand,float reach)
        {
            int product=recipe.Results[0];
            var belt=LDB.items.Select(2001);
            double rate=LayoutPlanner.CyclesPerMinute(machine.item,recipe)*recipe.ResultCounts[0];
            if (machine.desc.isLab) rate*=layout.Count(x=>x.desc.isLab);
            var sockets=ResearchPort.Sockets(grid,machine.lpos,machine.lrot,machine.desc.slotPoses,
                k=>!occupied.Contains(k),machine.desc.isLab ? planet : null);
            foreach (var socket in sockets)
            {
                var sorter=inserters.FirstOrDefault(s=>LayoutPlanner.SorterPerMinute(s,socket.Span)>=rate);
                if (sorter==null) continue;
                var tiles=new List<BeltRouting.Cell>();
                var cursor=socket.Tile;
                var ground=new Dictionary<BeltRouting.Cell,bool>();
                for (int length=0;length<4;length++,cursor=Grid.Step(cursor,socket.Heading))
                {
                    if (!OutsideFacility(grid.World(cursor),machine) ||
                        !IsOpen(cursor,grid,ground,layout,stand,reach)) break;
                    tiles.Add(cursor);
                }
                if (tiles.Count<3) continue;
                var lane=MakeBelt(belt,null,tiles.ToArray(),grid);
                var end=lane.Last();
                end.lrot=end.lrot2=Quaternion.LookRotation(Vector3.ProjectOnPlane(end.lpos-lane[lane.Length-2].lpos,
                    end.lpos.normalized),end.lpos.normalized);
                end.SetOneParameter(product);
                var arm=BoxFeedPort.Export(0,socket.Slot,socket.Socket,socket.Span,sorter,product,lane[0]);
                arm.input=machine;
                var row=layout.Concat(lane).Concat(new[]{arm}).ToArray();
                var depot=MallStock.PlanProductDepot(planet,row,product,rate,storage,inserters);
                if (depot==null || !LandingGround.Fits(planet.factory,row.Concat(depot).ToArray())) continue;
                layout.AddRange(lane); layout.Add(arm); layout.AddRange(depot);
                return true;
            }
            return false;
        }

        // Quote every socket together. The complete layout, including every
        // inlet, must pass the native arm, power and clearance checks.
        internal AutoBuilder ReaderHub(StationComponent station,int[] colors,int recipeId,SurfaceOutlet[] known,
            out BuildPreview reader,out BuildPreview[] heads)
        {
            AutoBuilder result=null;
            BuildPreview unit=null; BuildPreview[] starts=null;
            TrySites(()=> (result=ReaderHubSites(station,colors,recipeId,known,out unit,out starts))!=null);
            reader=unit; heads=starts;
            return result;
        }

        private AutoBuilder ReaderHubSites(StationComponent station,int[] colors,int recipeId,SurfaceOutlet[] known,
            out BuildPreview reader,out BuildPreview[] heads)
        {
            reader=null; heads=null;
            var f=planet.factory; var e=f.entityPool[station.entityId];
            var recipe=recipeId==0 ? null : LDB.recipes.Select(recipeId);
            bool study=recipeId==0;
            bool matrix=recipe!=null && recipe.Results.Length==1 && recipe.Results[0]>=6001 && recipe.Results[0]<=6005;
            int building=study || matrix ? 2901 : recipeId==65 || recipeId==59 || recipeId==66 ? 2302 :
                recipeId==40 ? 2310 : 2303;
            var lab=LDB.items.Select(building); var belt=LDB.items.Select(2001);
            if (!GameMain.history.ItemUnlocked(building) || (study ? colors.Length!=5 :
                recipe==null || !recipe.Items.SequenceEqual(colors) || !GameMain.history.RecipeUnlocked(recipeId))) return null;
            var hub=LDB.items.Select(e.protoId).prefabDesc;
            if (lab==null || belt==null || inserters.Length==0 || !study && !LayoutPlanner.Supports(lab,recipe)) return null;
            bool starter=recipeId==41 || recipeId==103 || recipeId==66 || recipeId==59 || recipeId==65;
            var power=starter ? SurfacePower.Starter(planet,GameMain.history) : new SurfacePower(planet,GameMain.history);
            if (starter) power.Phase=RemoteIndustry.Current.Campaign;
            var grid=new Grid(planet,e.pos);
            var origin=grid.Cell(e.pos);
            var exits=new List<ResearchPort.Endpoint>();
            for (int i=0;i<hub.portPoses.Length;i++)
            {
                var pose=hub.portPoses[i]; BeltRouting.Cell tile; int heading;
                if (LocalInputFree(f,station,i) &&
                    grid.TryPort(e.pos+e.rot*pose.position,e.rot*pose.forward,out tile,out heading) &&
                    GroundBeltClear(grid.World(tile),e.id))
                    exits.Add(new ResearchPort.Endpoint { Slot=i,Tile=tile,Heading=heading });
            }
            if (exits.Count<colors.Length) return null;
            float reach=player.mecha.buildArea-2;
            double speed=inserters.Max(x=>LayoutPlanner.SorterPerMinute(x,1));
            int levels=matrix ? ModuleFloors(LayoutPlanner.CyclesPerMinute(lab,recipe),recipe.ResultCounts[0],
                recipe.ItemCounts.Max(),LabStack.HeightLimit(lab.prefabDesc,GameMain.history),speed) : 1;
            int attempts=0, best=0;
            for (int floors=levels;floors>0;floors=floors>1 ? 1 : 0)
            foreach (int distance in new[]{10,12,14,16})
            for (int dir=0;dir<8;dir++)
            {
                Vector3 point=grid.World(new BeltRouting.Cell(origin.X+Mathf.RoundToInt(distance*Mathf.Cos(dir*Mathf.PI/4)),
                    origin.Y+Mathf.RoundToInt(distance*Mathf.Sin(dir*Mathf.PI/4))));
                var rotation=Maths.SphericalRotation(point,0);
                if (!SurfaceGround.FacilityFits(planet,lab.prefabDesc,point,rotation) ||
                    lab.prefabDesc.isLab && !ResearchLab.SiteAvailable(planet,point)) continue;
                Vector3 stand; float walked;
                if (!SurfaceGround.TryApproach(planet,player.position,point,6,out stand,out walked)) continue;
                var unit=Preview(lab,point,rotation);
                unit.parameters=study ? new[]{2,0} : lab.prefabDesc.isLab ? LabStack.MatrixParameters(false) : new[]{0};
                unit.paramCount=unit.parameters.Length;
                unit.recipeId=recipeId;
                var layout=new List<BuildPreview> {unit};
                var support=unit;
                for (int n=1;n<floors;n++)
                {
                    var upper=Preview(lab,support.lpos+rotation*lab.prefabDesc.lapJoint,rotation);
                    upper.parameters=LabStack.MatrixParameters(false);
                    upper.paramCount=upper.parameters.Length;
                    upper.recipeId=recipeId;
                    upper.input=support;
                    upper.inputFromSlot=LabStack.TopSlot;
                    upper.inputToSlot=LabStack.BottomSlot;
                    layout.Add(upper);
                    support=upper;
                }
                var outputs=new List<ResearchPort.Endpoint>(exits);
                var starts=new List<BuildPreview>();
                var occupied=new HashSet<int>();
                attempts++;
                foreach (int color in colors)
                {
                    var sockets=ResearchPort.Sockets(grid,point,rotation,lab.prefabDesc.slotPoses,
                        k=>!occupied.Contains(k),planet).ToArray();
                    var ground=new Dictionary<BeltRouting.Cell,bool>();
                    Func<BeltRouting.Cell,bool> open=cell=>OutsideFacility(grid.World(cell),unit) &&
                        IsOpen(cell,grid,ground,layout,stand,reach,outputs.Any(x=>x.Tile.Equals(cell)) ? e.id : 0);
                    ResearchPort.Route route;
                    double need=study ? 40 : floors*LayoutPlanner.CyclesPerMinute(lab,recipe)*recipe.ItemCounts[starts.Count];
                    var path=ConnectInlet(grid,belt,outputs,sockets,need,speed,open,layout,stand,reach,false,!study,out route);
                    if (path==null || path.Length<2 || path.Length>32) break;
                    path[0].inputObjId=e.id; path[0].inputFromSlot=route.Source.Slot;
                    var end=path.Last();
                    end.lrot=end.lrot2=Quaternion.LookRotation(Vector3.ProjectOnPlane(
                        grid.World(Grid.Step(route.Lab.Tile,route.Lab.Heading))-end.lpos,end.lpos.normalized),end.lpos.normalized);
                    var arm=MatrixSorter(end.lpos,route.Lab.Socket,route.Lab.Span,color,route.Rate);
                    arm.input=end; arm.inputFromSlot=-1; arm.output=unit; arm.outputToSlot=route.Lab.Slot;
                    layout.AddRange(path); layout.Add(arm);
                    occupied.Add(route.Lab.Slot); starts.Add(path[0]); outputs.RemoveAll(x=>x.Slot==route.Source.Slot);
                }
                best=Math.Max(best,starts.Count);
                if (starts.Count!=colors.Length || !study && !DepotForModule(grid,unit,layout,occupied,recipe,stand,reach)) continue;
                long watts; int cost;
                var poles=power.Plan(layout.ToArray(),point,stand,reach,out watts,out cost);
                if (poles==null || starter && !power.MeetsMargin(new FactoryPowerSite {Production=layout.ToArray()},poles)) continue;
                var parts=poles.Concat(layout).ToArray();
                if (!KeepsMiners(f,parts) || !LandingGround.Fits(f,parts)) continue;
                reader=unit; heads=starts.ToArray();
                return new AutoBuilder(parts,stand,study ? "다섯 색 매트릭스 통합 연구소" : "행성 물류 생산 시설",known,1,station)
                    { MatrixProduction=!study && unit.desc.isLab, ExpeditionEquipment=true, CommissioningPower=true, FuelConstruction=starter };
            }
            Debug.Log("DSP Layout Planner site search: planetary reader sites="+attempts+" best="+best+" exits="+exits.Count);
            return null;
        }
    }

    internal sealed partial class SurfaceSupply
    {
        private sealed class Rejection { internal Vector3 Position; internal Quaternion Rotation; internal long Until; }
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<PlanetFactory, List<Rejection>> rejected =
            new System.Runtime.CompilerServices.ConditionalWeakTable<PlanetFactory, List<Rejection>>();
        internal static void RejectMine(PlanetFactory factory, Vector3 position, Quaternion rotation)
        {
            var sites = rejected.GetValue(factory, key => new List<Rejection>());
            sites.RemoveAll(r => r.Until <= GameMain.gameTick);
            sites.Add(new Rejection { Position = position, Rotation = rotation, Until = GameMain.gameTick + 36000 });
        }

        private bool Rejected(MinerSite site)
        {
            List<Rejection> sites;
            return rejected.TryGetValue(planet.factory, out sites) && sites.Any(r => r.Until > GameMain.gameTick &&
                (r.Position - site.Position).sqrMagnitude < 0.05f && Math.Abs(Quaternion.Dot(r.Rotation, site.Rotation)) > 0.998f);
        }
        private readonly PlanetData planet;
        private readonly VeinData[] veins;
        private readonly ItemProto miner, oilExtractor, waterPump;
        private readonly float miningSpeed, miningCost;
        private readonly SurfaceOutlet[] outlets;
        private readonly ItemProto storage;
        private sealed class BoxPorts
        {
            internal PrefabDesc Shape;
            internal Vector3 Position;
            internal Quaternion Rotation;
            internal int[] Spans;
        }
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<StorageComponent, BoxPorts> boxPorts =
            new System.Runtime.CompilerServices.ConditionalWeakTable<StorageComponent, BoxPorts>();
        private readonly Dictionary<MallStock.Box, double> boxFeeds = new Dictionary<MallStock.Box, double>();
        private readonly HashSet<int> blockedExports;
        private readonly HashSet<int> examinedBoxes = new HashSet<int>();

        internal int[] ExaminedBoxes(int item)
        {
            return boxFeeds.Keys.Where(b => b.Item == item && examinedBoxes.Contains(b.Entity)).Select(b => b.Entity).ToArray();
        }
        private readonly ItemProto[] inserters;
        private readonly Player player;
        private readonly Dictionary<int, double> pickupLoads = new Dictionary<int, double>();
        private readonly Dictionary<int, bool> externalRoutes = new Dictionary<int, bool>();
        private readonly SurfaceGround.Snapshot relayMaps = new SurfaceGround.Snapshot();

        internal sealed class StockFeeder
        {
            internal BuildPreview Storage;
            internal int Item, Count, Delivered;
            internal bool SplitDelivery;
            internal int RefillBatch;
            internal int Outstanding { get { return Count - Delivered; } }
            internal double PerMinute;
            internal SurfaceOutlet Upstream;
            internal bool Refill;
            internal long? DeliveryLimit;
            internal long PlannedInput;
            internal double DeliveryMinutes;
        }

        internal sealed class ExportExpansion
        {
            internal BuildPreview[] Parts;
            internal double PerMinute;
        }

        internal sealed class MinePlan
        {
            internal BuildPreview[] Parts;
            internal SurfaceWalkMap.Path Approach;
            internal BuildPreview Tail;
            internal int ExistingMiner;
            internal Dictionary<int,long> PrivateGrid;
            internal double MinimumPower = 1;
            internal Vector3 Stand;
            internal double PerMinute;
        }

        internal string MineFailure { get; private set; }

        internal sealed class StationOutletPlan
        {
            internal BuildPreview[] Parts;
            internal Vector3 Stand;
            internal SurfaceWalkMap.Path Escape;
            internal int Port;
        }

        internal string StationOutletFailure { get; private set; }
        internal StationOutletPlan PlanStationOutlet(StationComponent station, ItemProto belt, Vector3 origin, Vector3 toward, float reach)
        {
            return PlanOutlet(station,belt,origin,toward,reach,false);
        }

        // The cheapest two tiles can end directly against another station
        // socket. Price the next straight section and lateral approaches
        // too. This is a preference only. Each purchased belt, including
        // every extra tile, still goes through normal placement and payment.
        internal static double OutletPenalty(int length,int forward,int sides)
        {
            return (4-forward)*16+(6-sides)*3+Math.Max(0,7-length)*2;
        }

        internal StationOutletPlan PlanOutlet(StationComponent station,ItemProto belt,Vector3 origin,
            Vector3 toward,float reach,bool ore)
        {
            StationOutletPlan result=null;
            TrySites(()=> (result=StationSpur(station,belt,origin,toward,reach,ore))!=null);
            return result;
        }

        private StationOutletPlan StationSpur(StationComponent station,ItemProto belt,Vector3 origin,
            Vector3 toward,float reach,bool ore)
        {
            PlanetFactory factory = planet.factory;
            EntityData entity = factory.entityPool[station.entityId];
            ItemProto hub = LDB.items.Select(entity.protoId);
            if (hub == null || hub.prefabDesc.portPoses == null || station.slots == null)
                return null;
            var structure = Preview(hub, entity.pos, entity.rot);
            var grid = new Grid(planet, entity.pos);
            Vector3 startGround;
            SurfaceWalkMap.Path escape;
            if (!SurfaceGround.TryWorkOrigin(planet, origin, entity.pos, out startGround, out escape))
            {
                StationOutletFailure = "수입 벨트에 접근할 수 있는 출발 지점을 찾지 못했습니다.";
                return null;
            }
            var walkMap = SurfaceGround.Map(planet, startGround);
            var occupied = new List<BuildPreview>();
            StationOutletPlan best = null;
            double score = double.PositiveInfinity;
            int freePorts = 0, walkable = 0, aligned = 0, entered = 0;
            for (int port = 0; port < Math.Min(hub.prefabDesc.portPoses.Length, station.slots.Length); port++)
            {
                bool output;
                int connection, otherPort;
                factory.ReadObjectConn(station.entityId, port, out output, out connection, out otherPort);
                if (station.slots[port].beltId != 0 || connection != 0)
                    continue;
                freePorts++;
                Pose pose = hub.prefabDesc.portPoses[port];
                Vector3 exit = entity.pos + entity.rot * pose.position;
                Vector3 outward = entity.rot * pose.forward;
                SurfaceWalkMap.Path approach = walkMap.Find(exit + outward * 4) ??
                    walkMap.FindWorkArea(exit, reach, point => (point-exit).sqrMagnitude < (reach-3)*(reach-3));
                if (approach == null)
                    continue;
                walkable++;
                Vector3 stand = approach.Points[approach.Points.Length - 1];
                BeltRouting.Cell start = grid.Cell(exit + outward * 1.1f);
                Vector3 headOffset = grid.World(start) - exit;
                if (headOffset.magnitude < 0.45f || headOffset.magnitude > 1.9f || Vector3.Dot(headOffset.normalized, outward) < 0.7f)
                    continue;
                aligned++;
                int heading = grid.Heading(start, outward);
                var open = new Dictionary<BeltRouting.Cell, bool>();
                var cells = new List<BeltRouting.Cell>();
                BeltRouting.Cell cursor = start;
                var socket = SocketCells(grid, start, heading, structure);
                for (int length = 0; length < (ore ? 12 : 6) && IsOpen(cursor, grid, open, occupied, stand, reach,
                    socket.Contains(cursor) ? station.entityId : 0); length++, cursor = Grid.Step(cursor, heading))
                {
                    if (length == 0) entered++;
                    cells.Add(cursor);
                    if (cells.Count < 2 || !OutsideFacility(grid.World(cursor), structure, 0.5f))
                        continue;
                    double cost = SurfaceGround.ArcLength(planet, grid.World(cursor), toward) + approach.Length * 0.2 + cells.Count * 0.5;
                    if (ore)
                    {
                        var probe=cursor;
                        var clear=new Dictionary<BeltRouting.Cell,bool>();
                        int forward=0,sides=0;
                        for (int step=1;step<=4;step++)
                        {
                            probe=Grid.Step(probe,heading);
                            if (!IsOpen(probe,grid,clear,occupied,stand,reach)) break;
                            forward++;
                            if (step==1) continue;
                            if (IsOpen(Grid.Step(probe,(heading+1)%4),grid,clear,occupied,stand,reach)) sides++;
                            if (IsOpen(Grid.Step(probe,(heading+3)%4),grid,clear,occupied,stand,reach)) sides++;
                        }
                        if (RemoteIndustry.Current!=null && RemoteIndustry.Current.Scaling &&
                        RemoteIndustry.Current.Owns(planet,station) && forward<2) continue;
                    cost+=OutletPenalty(cells.Count,forward,sides);
                    }
                    if (cost >= score)
                        continue;
                    BuildPreview[] parts = MakeBelt(belt, null, cells.ToArray(), grid);
                    parts[0].inputObjId = station.entityId;
                    parts[0].inputFromSlot = port;
                    BuildPreview tail = parts[parts.Length - 1];
                    Vector3 direction = Vector3.ProjectOnPlane(grid.World(Grid.Step(cursor, heading)) - tail.lpos, tail.lpos.normalized);
                    tail.lrot = tail.lrot2 = Quaternion.LookRotation(direction, tail.lpos.normalized);
                    if (!PreservesExits(factory,parts)) continue;
                best = new StationOutletPlan { Parts = parts, Stand = stand, Port = port, Escape = escape };
                    score = cost;
                }
            }
            if (best == null) StationOutletFailure = string.Format("물류 기지 출구 부족 · 빈 포트 {0}, 접근 {1}, 벨트 정렬 {2}, 접속 {3}",
                freePorts, walkable, aligned, entered);
            return best;
        }

        internal SurfaceSupply(PlanetData planet, GameHistoryData history, SurfaceOutlet[] outlets = null,
            bool includeLocked = false, ItemProto preferredMiner = null, HashSet<int> excludedBoxes = null)
            : this(planet,history,outlets,includeLocked,preferredMiner,excludedBoxes,false,false) { }

        internal static SurfaceSupply ForLink(PlanetData planet,SurfaceOutlet tail,bool pump)
        {
            // LocalExport discards the default box feeds. Neither a box
            // nor a belt needs a copy of the planet's vein pool.
            return new SurfaceSupply(planet,GameMain.history,tail==null ? null : new[]{tail},false,null,null,true,!pump);
        }

        private SurfaceSupply(PlanetData planet,GameHistoryData history,SurfaceOutlet[] outlets,bool includeLocked,
            ItemProto preferredMiner,HashSet<int> excludedBoxes,bool linkOnly,bool noVeins)
        {
            this.planet = planet;
            player = AutomationActor.Current;
            this.outlets = outlets ?? new SurfaceOutlet[0];
            blockedExports=excludedBoxes;
            miningSpeed = history.miningSpeedScale;
            miningCost = GameMain.data != null && GameMain.data.gameDesc != null && GameMain.data.gameDesc.isInfiniteResource
                ? 0f : history.miningCostRate;
            ItemProto[] equipment = LDB.items.dataArray.Where(item => item != null && item.prefabDesc != null &&
                (includeLocked || history.ItemUnlocked(item.ID))).OrderByDescending(item => history.ItemUnlocked(item.ID))
                .ThenBy(item => item.Grade).ThenBy(item => item.ID).ToArray();
            miner = preferredMiner ?? equipment.FirstOrDefault(IsMiner);
            oilExtractor = equipment.FirstOrDefault(IsOilExtractor);
            waterPump = equipment.FirstOrDefault(item => IsWaterPump(item) && item.prefabDesc.waterTypes.Contains(planet.waterItemId));
            storage = equipment.FirstOrDefault(IsStockStorage);
            inserters = equipment.Where(item => item.prefabDesc.isInserter && item.prefabDesc.inserterSTT > 0).ToArray();
            PlanetFactory factory = planet.factory;
            if (!linkOnly && storage != null && inserters.Length > 0)
            {
                double beltLimit = equipment.Where(i => i.prefabDesc.isBelt).Select(LayoutPlanner.BeltPerMinute).DefaultIfEmpty(0).Max();
                foreach (var box in MallStock.In(factory).Where(b => (excludedBoxes == null || !excludedBoxes.Contains(b.Entity)) &&
                    (b.Item!=1802 || FactoryStock.RodSource(factory,b.Entity,false))))
                {
                    double feed = ExportCapacity(box, beltLimit);
                    if (feed > 0) boxFeeds.Add(box, feed);
                }
            }
            veins = noVeins ? Array.Empty<VeinData>() : Enumerable.Range(1, factory.veinCursor - 1).Where(id => factory.veinPool[id].id == id && factory.veinPool[id].amount > 0)
                .Select(id => factory.veinPool[id]).ToArray();
        }

        internal FactorySiteMap.Anchor[] SiteAnchors(RecipeProto recipe)
        {
            var wanted = new HashSet<int>(recipe.Items);
            var deposits = veins.Where(v => wanted.Contains(v.productId) &&
                (v.type == EVeinType.Oil ? oilExtractor != null && v.minerCount == 0 : miner != null))
                .GroupBy(v => new { v.productId, v.groupIndex }).Select(group =>
                    new FactorySiteMap.Anchor { Item = group.Key.productId,
                        Position = group.Aggregate(Vector3.zero, (sum, v) => sum + v.pos).normalized * planet.realRadius });
            var boxes = boxFeeds.Keys.Where(b => wanted.Contains(b.Item)).Select(b =>
                new FactorySiteMap.Anchor { Item = b.Item, Position = planet.factory.entityPool[b.Entity].pos });
            return deposits.Concat(boxes).Concat(outlets.Where(o => wanted.Contains(o.ItemId) && o.PerMinute > 0)
                .Select(o => new FactorySiteMap.Anchor { Item = o.ItemId, Position = o.Position, ProducerRecipe = o.ProducerRecipe })).ToArray();
        }

        // A tiny finite trickle must not steer a continuous site toward a
        // source that cannot pay for a full lane. Retain deposit candidates.
        internal FactorySiteMap.Anchor[] RatedAnchors(RecipeProto recipe,int product,double target)
        {
            var all=SiteAnchors(recipe);
            int output=recipe.ResultCounts[Array.IndexOf(recipe.Results,product)];
            var result=new List<FactorySiteMap.Anchor>();
            foreach (var group in all.GroupBy(a=>a.Item))
            {
                int id=group.Key;
                double rate=target*recipe.ItemCounts[Array.IndexOf(recipe.Items,id)]/output;
                var eligible=new HashSet<Vector3>(outlets.Where(o=>o.ItemId==id && !o.Finite &&
                    o.FreeRate(PickupLoad(o.EntityId))+.0001>=rate).Select(o=>o.Position));
                foreach (var pair in boxFeeds)
                    if (pair.Key.Item==id && pair.Value+.0001>=rate)
                        eligible.Add(planet.factory.entityPool[pair.Key.Entity].pos);
                result.AddRange(eligible.Count==0 || HasOre(id) || HasOil(id) || HasWater(id) ?
                    group : group.Where(a=>eligible.Contains(a.Position)));
            }
            return result.ToArray();
        }

        internal static bool IsMiner(ItemProto item)
        {
            PrefabDesc desc = item.prefabDesc;
            return desc.veinMiner && !desc.isVeinCollector && desc.minerPeriod > 0 && desc.portPoses != null && desc.portPoses.Length > 0;
        }

        internal bool HasOre(int item)
        {
            return veins.Any(vein => vein.type != EVeinType.Oil && vein.productId == item);
        }

        internal bool HasOil(int item)
        {
            return veins.Any(vein => vein.type == EVeinType.Oil && vein.productId == item);
        }

        internal bool FreeWell(int item)
        {
            return oilExtractor!=null && veins.Any(vein=>vein.type==EVeinType.Oil &&
                vein.productId==item && vein.minerCount==0);
        }

        internal bool HasWater(int item)
        {
            return item > 0 && planet.waterItemId == item && planet.landPercent < 1f;
        }

        internal static bool IsOilExtractor(ItemProto item)
        {
            PrefabDesc desc = item.prefabDesc;
            return desc.oilMiner && desc.minerPeriod > 0 && desc.portPoses != null && desc.portPoses.Length > 0;
        }

        internal static bool IsWaterPump(ItemProto item)
        {
            PrefabDesc desc = item.prefabDesc;
            return desc.minerType == EMinerType.Water && desc.minerPeriod > 0 && desc.portPoses != null && desc.portPoses.Length > 0 &&
                desc.waterTypes != null && desc.waterTypes.Length > 0;
        }

        internal static bool IsBuffer(ItemProto item)
        {
            return item.prefabDesc.isTank && item.prefabDesc.fluidStorageCount > 0 &&
                item.prefabDesc.portPoses != null && item.prefabDesc.portPoses.Length >= 2;
        }

        internal static bool IsStockStorage(ItemProto item)
        {
            PrefabDesc desc = item.prefabDesc;
            return desc.isStorage && desc.storageCol > 0 && desc.storageRow > 0 && desc.slotPoses != null && desc.slotPoses.Length > 0;
        }

        internal double ImportedCapacity(int item, long quantity)
        {
            ItemProto proto = LDB.items.Select(item);
            if (storage == null || proto == null || !ExpeditionSimulation.BoundedSupply(quantity, player.package.GetItemCount(item),
                (long)storage.prefabDesc.storageRow * storage.prefabDesc.storageCol * proto.StackSize))
                return 0;
            return inserters.Select(sorter => LayoutPlanner.SorterPerMinute(sorter, 1)).DefaultIfEmpty(0).Max();
        }

        internal double PackedCapacity(int item, long quantity)
        {
            return storage != null && quantity > 0 && LDB.items.Select(item) != null
                ? inserters.Select(sorter => LayoutPlanner.SorterPerMinute(sorter, 1)).DefaultIfEmpty(0).Max() : 0;
        }

        internal double BoxCapacity(int item)
        {
            return boxFeeds.Where(pair => pair.Key.Item == item).Select(pair => pair.Value).DefaultIfEmpty(0).Max();
        }

        internal double FirstWorkshopRate(RecipeProto recipe, int product, double requested)
        {
            int yield = recipe.ResultCounts[Array.IndexOf(recipe.Results, product)];
            for (int i = 0; i < recipe.Items.Length; i++)
            {
                double delivered = OutletCapacity(recipe.Items[i]);
                if (delivered > 0) requested = Math.Min(requested, delivered * yield / recipe.ItemCounts[i]);
            }
            return requested;
        }

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<PlanetFactory,
            Dictionary<int,SharedDepot>> installedDepots=new System.Runtime.CompilerServices.ConditionalWeakTable<
                PlanetFactory,Dictionary<int,SharedDepot>>();

        // The sum of the outlets of one paid bank is the demand of
        // its common terminal. A second arm can transiently fill its
        // own conveyor faster, but it has no independent consumer.
        internal sealed class SharedDepot
        {
            private readonly long generation;
            private readonly int entity, item;
            private readonly double budget;
            private readonly Dictionary<int,long> arms=new Dictionary<int,long>();
            private double used;
            private sealed class Draw
            {
                internal int Product;
                internal double Rate;
            }
            private readonly Dictionary<int,Draw> draws=new Dictionary<int,Draw>();

            // Both sorters may fill empty belts at nameplate during startup.
            // Once built, charge each closed recipe branch once against the
            // common order. Never offer its temporary slack as another export.
            internal static double BranchLimit(double maximum,double paid,double total,double budget)
            {
                return paid>0 && total>=paid && total<=budget+.0001 && !double.IsInfinity(budget)
                    ? Math.Min(maximum,paid) : maximum;
            }

            internal static double AssignedDraw(PlanetFactory f,MallStock.Box box,int arm,
                FactoryThroughput.Lane lane,double maximum)
            {
                Dictionary<int,SharedDepot> map;
                SharedDepot bank;
                Draw claim;
                if (box.Exports<2 || box.UnfilteredExport || lane.Unknown || lane.Item!=box.Item ||
                    !installedDepots.TryGetValue(f,out map) || !map.TryGetValue(box.Entity,out bank) ||
                    box.Item!=bank.item || bank.arms.Count!=box.Exports || bank.generation<=0 ||
                    FactoryStock.Generation(f,box.Entity)!=bank.generation || !bank.draws.TryGetValue(arm,out claim) ||
                    bank.arms.Any(a=>a.Value<=0 || FactoryStock.Generation(f,a.Key)!=a.Value) ||
                    lane.Ports.Count(p=>!p.Take)!=1 || !lane.Ports.Any(p=>p.Take)) return maximum;
                foreach (var p in lane.Ports.Where(p=>p.Take))
                    if (p.Filter!=box.Item || p.Machine==null || p.Machine.Product!=claim.Product ||
                        !FactoryStock.MeteredPart(f,p.Machine.Entity) || !FactoryStock.MeteredPart(f,p.Picker))
                        return maximum;
                return BranchLimit(maximum,claim.Rate,bank.used,bank.budget);
            }

            // The metered branches reserve throughput, not inventory. Rebind the
            // budget only when the original box and all its arms still match.
            internal static void SaveBanks(PlanetFactory f,BlockRecord root)
            {
                Dictionary<int,SharedDepot> map;
                if(!installedDepots.TryGetValue(f,out map)) return;
                foreach(var b in map.Values)
                {
                    if(b.generation<=0 || FactoryStock.Generation(f,b.entity)!=b.generation || b.arms.Count==0 ||
                        b.arms.Any(a=>a.Value<=0 || FactoryStock.Generation(f,a.Key)!=a.Value || !b.draws.ContainsKey(a.Key))) continue;
                    var ids=new[]{b.entity}.Concat(b.arms.Keys).ToArray();
                    var proof=FactoryStock.Proof(f,ids);
                    if(proof.Length!=32) continue;
                    var r=root.Add("depot",ids);
                    r.Bytes=proof;
                    r.D=new[]{b.budget,b.used};
                    var rows=r.Add("draw",new[]{b.item}.Concat(b.arms.Keys.Select(k=>b.draws[k].Product)).ToArray());
                    rows.D=b.arms.Keys.Select(k=>b.draws[k].Rate).ToArray();
                }
            }
            internal static void LoadBanks(PlanetFactory f,BlockRecord root)
            {
                if(!root.All("depot").Any()) return;
                installedDepots.Remove(f);
                foreach(var r in root.All("depot"))
                {
                    var rows=r.Get("draw");
                    if(r.I.Length<2 || r.D.Length!=2 || rows==null || rows.I.Length!=r.I.Length ||
                        rows.D.Length!=r.I.Length-1 || r.I.Distinct().Count()!=r.I.Length ||
                        !FactoryStock.ValidProof(f,r) || r.I.Any(id=>FactoryStock.Generation(f,id)<=0) ||
                        f.entityPool[r.I[0]].storageId<=0 || rows.D.Any(d=>!(d>0) || double.IsInfinity(d)) ||
                        !(r.D[0]>0) || double.IsInfinity(r.D[0]) || !(Math.Abs(rows.D.Sum()-r.D[1])<.0001))
                    { BlockRecord.Drop("shared depot"); continue; }
                    var bank=new SharedDepot(f,r.I[0],rows.I[0],r.D[0]) { used=r.D[1] };
                    for(int i=1;i<r.I.Length;i++)
                    {
                        int id=r.I[i];
                        if(f.entityPool[id].inserterId<=0) break;
                        bank.arms[id]=FactoryStock.Generation(f,id);
                        bank.draws[id]=new Draw { Product=rows.I[i],Rate=rows.D[i-1] };
                    }
                    if(bank.arms.Count==rows.D.Length) installedDepots.GetOrCreateValue(f)[bank.entity]=bank;
                }
            }

            internal SharedDepot(PlanetFactory f,int box,int product,double rate)
            {
                entity=box; item=product; budget=rate;
                generation=FactoryStock.Generation(f,box);
            }

            // Meter the net contents of this paid depot before its first
            // export. A refill cannot create a second, public allowance.
            private SavedWork feed;
            private long started;
            private int original;
            private double observed;
            internal void Watch(PlanetFactory f,SavedWork work)
            {
                if (work==null || !work.ByCompanion || generation<=0) return;
                feed=work;
                started=GameMain.gameTick;
                original=f.factoryStorage.storagePool[f.entityPool[entity].storageId].GetItemCount(item);
            }
            internal void ReleaseFeed() { feed=null; }
            internal static double MeasuredShare(double booked,double surveyed,double proven,
                double spent,int stock,bool intact)
            {
                if (intact && stock>=Math.Ceiling(10*booked) && proven>surveyed)
                    surveyed=Math.Min(booked,proven);
                return Residual(booked,surveyed,spent);
            }
            private bool Connected(PlanetFactory f)
            {
                if (feed==null || feed.Retiring || feed.Invalidated) return false;
                foreach (int id in feed.Owners)
                {
                    if (!FactoryStock.MeteredPart(f,id)) return false;
                    var e=f.entityPool[id];
                    if ((e.inserterId>0 || e.assemblerId>0) &&
                        FactorySurvey.NetworkFraction(f.powerSystem,e.powerConId,id)<.95) return false;
                }
                return ConstructionRecovery.RequiredConnections(f,feed);
            }

            // Survey and construction must use the same signed depot. A
            // process row is metered without becoming a public matrix source.
            internal bool OwnsFeed(PlanetFactory f,int id,int material)
            {
                return generation>0 && entity==id && item==material &&
                    FactoryStock.Generation(f,id)==generation && FactoryStock.MeteredPart(f,id) &&
                    f.entityPool[id].storageId>0 && !FactoryStock.PowerRods(f,id);
            }

            internal static void IncludePlastic(PlanetFactory f,Dictionary<int,SharedDepot> banks)
            {
                Dictionary<int,SharedDepot> map;
                if (!installedDepots.TryGetValue(f,out map)) return;
                foreach (var pair in map)
                {
                    var b=pair.Value;
                    if (b.item!=1115 || b.budget<42 || b.arms.Count!=1 || b.used<30 ||
                        b.budget-b.used<6 || !b.OwnsFeed(f,pair.Key,1115)) continue;
                    // Remaining() rechecks the actual arm, stock and flow.
                    banks[pair.Key]=b;
                }
            }

            internal static double UnclaimedProcessorRate(int product,int exports,long elapsed,int initial,int held)
            {
                // Until the first arm is installed there is no Commit to
                // sample a private r51. Only net new cargo proves a rate.
                return product==1303 && exports==0 && elapsed>=3600 && initial>=0 && held>initial
                    ? 3600.0*(held-initial)/elapsed : 0;
            }

            internal double Remaining(PlanetFactory f,MallStock.Box box)
            {
                if (!OwnsFeed(f,box.Entity,box.Item) || box.UnfilteredExport ||
                    box.Exports!=arms.Count || box.Find(f)==null ||
                    arms.Any(a=>FactoryStock.Generation(f,a.Key)!=a.Value)) return 0;
                double live=FactoryStock.BoxRate(f,entity);
                if (feed==null || live+.0001>=budget) return Residual(budget,live,used);
                int held=box.Find(f).GetItemCount(item);
                double unclaimed=UnclaimedProcessorRate(item,arms.Count,GameMain.gameTick-started,original,held);
                return MeasuredShare(budget,live,Math.Max(observed,unclaimed),used,held,Connected(f));
            }

            internal static double Residual(double quote,double inlet,double assigned)
            {
                return assigned>=0 && inlet>0 && quote>0 ? Math.Max(0,Math.Min(inlet,quote)-assigned) : 0;
            }

            internal void Commit(PlanetFactory f,SupplyChainPlan.Order consumer)
            {
                var recipe=consumer.Recipe;
                int input=Array.IndexOf(recipe.Inputs,item);
                if (input<0 || generation<=0 || FactoryStock.Generation(f,entity)!=generation) return;
                var sys=f.factorySystem;
                for (int i=1;i<sys.inserterCursor;i++)
                {
                    var arm=sys.inserterPool[i];
                    if (arm.id!=i || arm.pickTarget!=entity || arm.bidirectional || arm.filter!=item ||
                        arms.ContainsKey(arm.entityId) || !FactoryStock.MeteredPart(f,arm.entityId)) continue;
                    long elapsed=GameMain.gameTick-started;
                    if (arms.Count==0 && feed!=null && elapsed>=3600 && Connected(f))
                    {
                        int held=f.factoryStorage.storagePool[f.entityPool[entity].storageId].GetItemCount(item);
                        observed=3600.0*Math.Max(0,held-original)/elapsed;
                        Debug.Log("DSP Layout Planner site search: gravity meter tick="+GameMain.gameTick+
                            " box="+entity+" item="+item+" booked="+budget+" measured="+observed+" held="+held);
                    }
                    arms.Add(arm.entityId,FactoryStock.Generation(f,arm.entityId));
                    double flow=consumer.PerMinute*recipe.InputCounts[input]/
                        recipe.OutputCounts[Array.IndexOf(recipe.Outputs,consumer.Product)];
                    used+=flow;
                    draws.Add(arm.entityId,new Draw { Product=consumer.Product,Rate=flow });
                    installedDepots.GetOrCreateValue(f)[entity]=this;
                    FactoryStock.Changed(f);
                }
            }
        }

        private readonly Dictionary<int,double> sharedRates=new Dictionary<int,double>();
        internal void IncludeShared(Dictionary<int,SharedDepot> banks)
        {
            if (banks==null || banks.Count==0) return;
            foreach (var box in MallStock.In(planet.factory))
            {
                SharedDepot bank;
                if (!banks.TryGetValue(box.Entity,out bank) ||
                    blockedExports!=null && blockedExports.Contains(box.Entity)) continue;
                boxFeeds.Remove(box);
                double left=bank.Remaining(planet.factory,box);
                if (left<=0) continue;
                sharedRates[box.Entity]=left;
                double rated=ExportCapacity(box,LayoutPlanner.BeltPerMinute(LDB.items.Select(2001)));
                if (rated>0) boxFeeds[box]=rated;
            }
        }

        internal SupplyChainPlan.Feed[] InstalledFeeds(int item)
        {
            var boxes = boxFeeds.Where(p => p.Key.Item == item).Select(p => new SupplyChainPlan.Feed {
                Entity = p.Key.Entity, PerMinute = p.Value });
            return boxes.Concat(outlets.Where(o=>o.ItemId==item && !o.Finite && o.SelfFed && o.PerMinute>0)
                .Select(o=>new SupplyChainPlan.Feed { Entity=o.EntityId, PerMinute=o.FreeRate(PickupLoad(o.EntityId)) })
                .Where(feed=>feed.PerMinute>0)).ToArray();
        }

        internal double OutletCapacity(int item)
        {
            double relayLimit = storage == null ? 0 : inserters.Select(sorter => LayoutPlanner.SorterPerMinute(sorter, 1))
                .DefaultIfEmpty(0).Max();
            double best = BoxCapacity(item);
            foreach (var outlet in outlets.Where(o => o.ItemId == item && !o.Finite))
            {
                double reserved = PickupLoad(outlet.EntityId);
                double relay = Math.Min(relayLimit, Math.Max(0, outlet.PerMinute - reserved));
                best = Math.Max(best, relay);
                // The placement pass tests the actual belt route before committing this direct feed.
                best = Math.Max(best, outlet.FreeRate(reserved));
            }
            return best;
        }

        internal double RawCapacity(int item, long extractionUnits)
        {
            VeinData[] available = veins.Where(vein => vein.productId == item).ToArray();
            double required = Math.Ceiling(Math.Max(0, miningCost) * (double)extractionUnits);
            double ore = miner == null ? 0 : ProductionSimulation.MiningPerMinute(miner.prefabDesc.minerPeriod, miningSpeed,
                available.Where(vein => vein.type != EVeinType.Oil).GroupBy(vein => vein.groupIndex)
                    .Where(group => group.Sum(vein => ProductionSimulation.SharedVeinReserve(vein.amount, vein.minerCount)) >= required)
                    .Select(group => group.Count()).DefaultIfEmpty(0).Max());
            double oil = oilExtractor == null ? 0 : available.Where(vein => vein.type == EVeinType.Oil && vein.minerCount == 0)
                .Select(vein => OilRate(vein, extractionUnits)).DefaultIfEmpty(0).Max();
            double water = waterPump == null || !HasWater(item) ? 0 : ProductionSimulation.MiningPerMinute(waterPump.prefabDesc.minerPeriod, miningSpeed, 1);
            return Math.Max(ore, Math.Max(oil, water));
        }

        internal ItemProto ExtractorFor(int item)
        {
            if (HasOre(item)) return miner;
            if (HasOil(item)) return oilExtractor;
            return HasWater(item) ? waterPump : null;
        }

        private double OilRate(VeinData vein, long extractionUnits)
        {
            return ProductionSimulation.OilPerMinute(oilExtractor.prefabDesc.minerPeriod, miningSpeed, vein.amount,
                VeinData.oilSpeedMultiplier, miningCost, extractionUnits);
        }

        // Extend a paid, open tail through the same routed inlet, tank,
        // outlet and native clearance checks as the initial refinery.
        internal AutoBuilder ExtendSibling(Player worker,SurfaceOutlet source,SurfaceOutlet[] known)
        {
            AutoBuilder result=null;
            if (source.ItemId==1114 && FactoryStock.OilServed(planet.factory,source.EntityId)) return null;
            TrySites(()=> (result=ExtendSiblingSites(worker,source,known))!=null);
            return result;
        }

        private AutoBuilder ExtendSiblingSites(Player worker,SurfaceOutlet source,SurfaceOutlet[] known)
        {
            var f=planet.factory;
            Vector3 forward,stand;
            float distance, reach=worker.mecha.buildArea-2;
            if (!source.TryGetOpenDirection(f,out forward) || !FactoryStock.Available(f,source) ||
                FactoryStock.PickupLoad(f,source.EntityId)>0 ||
                !SurfaceGround.TryApproach(planet,worker.position,source.Position,5f,out stand,out distance)) return null;
            var tank=LDB.items.dataArray.Where(p=>p!=null && p.prefabDesc!=null &&
                GameMain.history.ItemUnlocked(p.ID) && IsBuffer(p)).OrderBy(p=>p.Grade).FirstOrDefault();
            if (tank==null) return null;
            // One full bank stops the hydrogen of a whole Red line. Try both
            // sides and a longer pipe before giving the line up, and use the
            // walk for a second tank when it fits.
            foreach (bool far in new[]{false,true})
            foreach (float turn in new[]{0f,90f,-90f})
            {
                var heading=Quaternion.AngleAxis(turn,source.Position.normalized)*forward;
                var tail=Preview(LDB.items.Select(source.BeltItem),source.Position,Quaternion.LookRotation(heading,source.Position.normalized));
                var parts=ExtendIntoTank(tail,tank,source.ItemId,new List<BuildPreview>(),stand,reach,far);
                if (parts==null || tail.output==null) continue;
                tail.output.inputObjId=source.EntityId;
                tail.output.inputFromSlot=0;
                if (!KeepsMiners(f,parts) || !LandingGround.Fits(f,parts)) continue;
                var end=parts[parts.Length-1];
                var more=ExtendIntoTank(end,tank,source.ItemId,new List<BuildPreview>(parts),stand,reach);
                if (more!=null && end.output!=null)
                {
                    var pair=parts.Concat(more).ToArray();
                    if (KeepsMiners(f,pair) && LandingGround.Fits(f,pair)) { end.paramCount=0; end.parameters=null; parts=pair; }
                    else { end.output=null; end.outputToSlot=0; }
                }
                return new AutoBuilder(parts,stand,LayoutPlanner.ItemName(source.ItemId)+" 부산물 저장 탱크 증설",
                    known,0.1,beltSource:source) { MatrixProduction=true };
            }
            return null;
        }

        internal AutoBuilder TurnToTank(Player worker,SurfaceOutlet source,SurfaceOutlet[] known)
        {
            AutoBuilder result=null;
            TrySites(()=> (result=TurnToTankSites(worker,source,known))!=null);
            return result;
        }

        private AutoBuilder TurnToTankSites(Player worker,SurfaceOutlet source,SurfaceOutlet[] known)
        {
            var f=planet.factory;
            Vector3 forward,stand;
            float distance,reach=worker.mecha.buildArea-2;
            if (!source.PressuredTank(f) || !source.TryGetOpenDirection(f,out forward) ||
                FactoryStock.PickupLoad(f,source.EntityId)>0 ||
                !SurfaceGround.TryApproach(planet,worker.position,source.Position,5f,out stand,out distance)) return null;
            var tank=LDB.items.dataArray.Where(p=>p!=null && p.prefabDesc!=null &&
                GameMain.history.ItemUnlocked(p.ID) && IsBuffer(p)).OrderBy(p=>p.Grade).FirstOrDefault();
            if (tank==null) return null;
            foreach (float turn in new[]{0f,90f,-90f})
            {
                var heading=Quaternion.AngleAxis(turn,source.Position.normalized)*forward;
                var tail=Preview(LDB.items.Select(source.BeltItem),source.Position,
                    Quaternion.LookRotation(heading,source.Position.normalized));
                var parts=ExtendIntoTank(tail,tank,1120,new List<BuildPreview>(),stand,reach);
                if (parts==null || tail.output==null) continue;
                tail.output.inputObjId=source.EntityId;
                tail.output.inputFromSlot=0;
                if (KeepsMiners(f,parts) && LandingGround.Fits(f,parts))
                    return new AutoBuilder(parts,stand,LayoutPlanner.ItemName(1120)+" H2 reserve",
                        known,0.1,beltSource:source) { MatrixProduction=true };
            }
            return null;
        }

        internal BuildPreview[] PlanBuffers(BuildPreview[] layout, RecipeProto recipe, int product, long quantity,
            ItemProto tank, Vector3 approach, float reach, out int buffered)
        {
            buffered = 0;
            int productIndex = Array.IndexOf(recipe.Results, product);
            var occupied = new List<BuildPreview>(layout);
            var added = new List<BuildPreview>();
            foreach (BuildPreview tail in layout.Where(part => part.desc.isBelt && part.output == null && part.paramCount > 0))
            {
                int item = tail.parameters[0];
                int index = Array.IndexOf(recipe.Results, item);
                ItemProto fluid = LDB.items.Select(item);
                if (index < 0 || item == product || fluid == null || !fluid.IsFluid)
                    continue;
                if (tank == null)
                    return null;
                long needs = ProductionSimulation.CoProductForOutput(quantity, recipe.ResultCounts[productIndex], recipe.ResultCounts[index]);
                int capacity = tank.prefabDesc.fluidStorageCount;
                if (capacity<=0) return null;
                long tankCount = Math.Max(1, needs / capacity + (needs % capacity == 0 ? 0 : 1));
                // Put each new tank inside the current construction reach. Stop as soon as a whole
                // reserve will not fit and allow the caller to try a different factory footprint.
                BuildPreview outlet = tail;
                for (long i = 0; i < tankCount; i++)
                {
                    BuildPreview[] extension = ExtendIntoTank(outlet, tank, item, occupied, approach, reach);
                    if (extension == null)
                        return null;
                    occupied.AddRange(extension);
                    added.AddRange(extension);
                    outlet = extension[extension.Length - 1];
                    buffered = checked(buffered + capacity);
                }
            }
            return added.ToArray();
        }

        private static readonly int[] nearRows={ 0, 3, -3, 6, -6, 9, -9 };
        private static readonly int[] farRows={ 0, 6, -6, 12, -12, 18, -18, 24, -24 };
        internal BuildPreview[] ExtendIntoTank(BuildPreview tail, ItemProto tank, int item, List<BuildPreview> occupied,
            Vector3 approach, float reach, bool far=false)
        {
            BuildPreview prior = occupied.FirstOrDefault(part => part.desc.isBelt && part.output == tail);
            Vector3 forward = prior == null ? tail.lrot.Forward() : tail.lpos - prior.lpos;
            var grid = new Grid(planet, tail.lpos, forward);
            PrefabDesc desc = tank.prefabDesc;
            var free = new Dictionary<BeltRouting.Cell, bool>();
            Func<BeltRouting.Cell, bool> open = c => IsOpen(c, grid, free, occupied, approach, reach);
            var origin = new BeltRouting.Cell(0, 0);
            if (!open(new BeltRouting.Cell(1, 0))) return null;
            foreach (int row in far ? farRows : nearRows)
            for (int dx = far ? 18 : 4; dx <= (far ? 36 : 16); dx+=far ? 3 : 1)
            {
                var cell = new BeltRouting.Cell(dx, row);
                if (!grid.Contains(cell))
                    continue;
                Vector3 pos = grid.World(cell);
                if (!Dry(pos) || (pos - approach).sqrMagnitude > reach * reach)
                    continue;
                for (int yaw = 0; yaw < 360; yaw += 90)
                {
                    Quaternion rot = Maths.SphericalRotation(pos, yaw);
                    if (!FreeForFacility(pos, rot, desc, occupied) || !SurfaceGround.FacilityFits(planet, desc, pos, rot))
                        continue;
                    int inlet, outlet;
                    BeltRouting.Cell entry, exit;
                    if (!FindTankPort(desc, grid, pos, rot, 2, out inlet, out entry) ||
                        !FindTankPort(desc, grid, pos, rot, 0, out outlet, out exit) ||
                        entry.X < 1 || entry.X >= dx || exit.X <= dx)
                        continue;
                    var output = Enumerable.Range(exit.X, 3).Select(x => new BeltRouting.Cell(x, exit.Y)).ToArray();
                    if (!open(entry) || output.Any(c => !open(c)))
                        continue;
                    // Stay on the inlet side of the tank. A path through its future footprint
                    // is clear in the current scene but cannot be built after the tank is placed.
                    var route = FindRoute(grid, origin, 0, entry, c => c.X > 0 && c.X <= entry.X &&
                        Math.Abs(c.Y - row) <= 14 && open(c));
                    if (route == null) continue;
                    BuildPreview buffer = Preview(tank, pos, rot);
                    BuildPreview[] incoming = MakeBelt(tail.item, buffer, route.Skip(1).ToArray(), grid);
                    incoming[incoming.Length - 1].outputToSlot = inlet;
                    BuildPreview[] outgoing = MakeBelt(tail.item, null, output, grid);
                    outgoing[0].input = buffer;
                    outgoing[0].inputFromSlot = outlet;
                    outgoing[outgoing.Length - 1].parameters = new[] { item, 0 };
                    outgoing[outgoing.Length - 1].paramCount = 2;
                    tail.output = incoming[0];
                    tail.outputToSlot = 1;
                    return new[] { buffer }.Concat(incoming).Concat(outgoing).ToArray();
                }
            }
            return null;
        }

        private static bool FindTankPort(PrefabDesc desc, Grid grid, Vector3 position, Quaternion rotation, int direction,
            out int port, out BeltRouting.Cell cell)
        {
            for (int i = 0; i < desc.portPoses.Length; i++)
            {
                Pose candidate = desc.portPoses[i];
                Vector3 forward = rotation * candidate.forward;
                Vector3 projected = position + rotation * candidate.position;
                int heading;
                if (grid.TryPort(projected, forward, out cell, out heading) && heading == direction)
                {
                    port = i;
                    return true;
                }
            }
            port = 0;
            cell = default(BeltRouting.Cell);
            return false;
        }

        internal sealed class OpeningFeed
        {
            internal int Item, Cells;
            internal double Rate, Cost, Saving;
            internal string Value;
            internal BuildPreview Head;
            internal BuildPreview[] Parts;
        }

        // ReserveExports credits a closed box branch's spare flow back at its
        // origin. A filtered pickup AFTER all consumers makes the surplus local.
        internal BuildPreview[] Junction(OpeningFeed feed,BuildPreview[] production)
        {
            var lane=new List<BuildPreview>();
            for(var p=feed.Head;p!=null;p=p.output) lane.Add(p);
            var tail=lane.Last();
            if (tail.outputObjId!=0) return null;
            tail.parameters=new[]{feed.Item,0};
            tail.paramCount=2;
            if (!feed.Parts[0].desc.isInserter) return new BuildPreview[0];
            int last=production.Where(p=>p.desc.isInserter && p.input!=null).Select(p=>lane.IndexOf(p.input))
                .DefaultIfEmpty(-1).Max();
            bool spread=BootstrapPolicy.Start(planet.factory).Spread;
            Func<BuildPreview,bool> after=p=>!lane.Contains(p) || lane.IndexOf(p)>last;
            var depot=MallStock.PlanProductDepot(planet,production,feed.Item,1,storage,inserters,spread ? after : null);
            if (depot==null) return spread ? new BuildPreview[0] : null;
            if (depot.Any(p=>p.desc.isInserter && lane.Contains(p.input) && lane.IndexOf(p.input)<=last)) return null;
            feed.Cells+=depot.Count(p=>p.desc.isBelt);
            feed.Parts=feed.Parts.Concat(depot).ToArray();
            return depot;
        }

        internal sealed class InletPlan
        {
            internal int Fed, Total;
            internal bool RequireAll;
            internal int AvoidableTransfers;
            internal List<OpeningFeed> OpeningFeeds;
            internal bool Extended;
            internal int BeltHeight;
            internal List<StockFeeder> Stock;
            internal List<int> Missing;
            internal BuildPreview[] Parts;
        }

        internal bool MixedInlet(BuildPreview[] layout,RecipeProto recipe,double rate,long units,
            Vector3 approach,float reach,InletPlan plan)
        {
            var head=layout.FirstOrDefault(p=>p.desc.isBelt && p.paramCount>0 && p.parameters[0]==recipe.Items[0]);
            if(head==null || head.output==null || recipe.ResultCounts[0]<=0) return false;
            var arms=layout.Where(p=>p.desc.isInserter && p.output!=null && p.output.recipeId==recipe.ID).ToArray();
            if(arms.Length!=1) return false;
            double flow=rate*recipe.ItemCounts.Sum()/recipe.ResultCounts[0];
            var parts=FindStudyStockFeed(head,flow,new List<BuildPreview>(layout),approach,reach);
            if(parts==null || !parts[0].desc.isStorage || parts.Count(p=>p.desc.isInserter)!=1) return false;
            arms[0].filterId=0;
            foreach(var p in parts) if(p.desc.isInserter) p.filterId=0;
            var loads=new List<StockFeeder>();
            for(int i=0;i<recipe.Items.Length;i++)
            {
                var count=ProductionSimulation.CoProductForOutput(units,recipe.ResultCounts[0],recipe.ItemCounts[i]);
                bool split;
                if(count<=0 || count>int.MaxValue || !CanSupplyShipment(loads,recipe.Items[i],count,out split) ||
                    split) return false;
                loads.Add(new StockFeeder{Item=recipe.Items[i],Storage=parts[0],Count=(int)count});
            }
            plan.Fed=plan.Total=loads.Count;
            plan.Stock=loads;
            plan.Parts=parts;
            plan.Missing=new List<int>();
            return true;
        }

        internal bool HasBeltSource(int item)
        {
            return BoxCapacity(item) > 0 || outlets.Any(o => o.ItemId == item && o.FreeRate(PickupLoad(o.EntityId)) > 0);
        }

        // Supplies for a one-off lot change when a whole input becomes
        // deliverable. A growing partial stack does not change the layout.
        internal bool DescribeLot(int item,long amount,System.Text.StringBuilder key)
        {
            bool funded=ImportedCapacity(item,amount)>0;
            key.Append(funded ? 'Y' : 'N');
            foreach(var source in outlets.Where(o=>o.ItemId==item).OrderBy(o=>o.EntityId))
            {
                double claimed=PickupLoad(source.EntityId);
                bool stocked=source.Finite && source.Stored(planet.factory)>=amount;
                key.Append('#').Append(source.EntityId).Append(source.Finite ? (stocked ? 'F' : 'E') : 'C')
                    .Append(Math.Round(source.PerMinute-claimed,3));
                funded|=stocked && claimed==0;
            }
            return funded;
        }

        // Mirror the inlet choice below. A different carrying limit only matters up to
        // this shipment. Local stock below the required amount is still insufficient.
        internal bool DescribeShipment(int item,long amount,int simultaneous,System.Text.StringBuilder key)
        {
            bool renewable=RemoteProcurement.CanGet(planet.factory,item);
            int held=player.package.GetItemCount(item);
            if(renewable)
            {
                long room=held+(long)RemoteProcurement.CargoRoom(player,item,simultaneous+1);
                key.Append("R").Append(Math.Min(room,amount));
                return room>0;
            }
            bool delivered=held>=amount;
            bool split=false;
            bool warehouse=!delivered && CanSupplyShipment(new List<StockFeeder>(),item,amount,out split);
            key.Append(delivered ? 'P' : split ? 'S' : warehouse ? 'W' : 'X');
            return delivered || warehouse;
        }

        internal bool JointRouting, GravityRouting, ExtendedRouting, PurpleRouting;
        internal int MetalInlet;
        internal bool ScaleRepair;
        internal static bool PreferSecondGrade(int span,double need,double first,double second)
        {
            return span>=2 && span<=3 && need>first+.0001 && second+.0001>=need && first>0;
        }

        private ItemProto RepairSorter(ItemProto chosen,int span,double demand)
        {
            if (!ScaleRepair || chosen==null || chosen.ID!=2011 || span<2) return chosen;
            var next=inserters.FirstOrDefault(p=>p.ID==2012);
            return next!=null && PreferSecondGrade(span,demand,LayoutPlanner.SorterPerMinute(chosen,span),
                LayoutPlanner.SorterPerMinute(next,span)) ? next : chosen;
        }
        private int rejectedSpans, reroutedSpans;
        internal int DistantAttempts, NoMouth, NoPort, NoPath, Linked;
        internal int BlueUnfunded, BlueNoBox, BlueReordered;
        private int outsideGrid, offGrid, closedTail, blockedFirst, blockedSecond;
        private int LinkExtent
        {
            get { return JointRouting ? Math.Max(320,planet.aux.activeGrid.segment*5/2+8) : 320; }
        }
        internal string LinkSummary()
        {
            return DistantAttempts+"/"+NoMouth+"/"+NoPort+"/"+NoPath+"/"+Linked+
                ", exits="+outsideGrid+"/"+offGrid+"/"+closedTail+"/"+blockedFirst+"/"+blockedSecond+
                (GravityRouting ? ", routeChecks="+rejectedSpans+"/"+reroutedSpans : "");
        }

        // Cached per factory. Only an open vein miner has an approach to protect.
        internal sealed class MineExit
        {
            internal int Id, Slot, Heading, Attempts, FailedAt;
            internal Vector3 Position;
            internal Quaternion Rotation;
            internal Cell Start;
            internal Vector3[] Keep;
            internal long Full=-1, Retry, Logged=-1;
            internal bool Cooling;
            internal int[] Shared;
            internal bool Declined, Told;

            internal bool Ready(PlanetFactory f)
            {
                if(Attempts<2) return true;
                if(!Cooling && GameMain.gameTick<Retry) return false;
                if(GameMain.gameTick<Retry && !GroundNews.Touched(f,FailedAt,Position,14))
                {
                    FailedAt=GroundNews.Revision(f);
                    return false;
                }
                Attempts=0;
                return true;
            }

            internal void Attempt(PlanetFactory f)
            {
                Attempts++;
                Cooling=false;
                FailedAt=GroundNews.Revision(f);
                Retry=GameMain.gameTick+216000;
            }
        }

        private sealed class MinerBook
        {
            internal readonly Dictionary<int,MineExit> Known=new Dictionary<int,MineExit>();
            internal readonly List<MineExit> Open=new List<MineExit>();
            internal int Revision=-1,Terrain,Cursor,Deposits;
            internal long Observed=-1;
        }
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<PlanetFactory,MinerBook> miners=
            new System.Runtime.CompilerServices.ConditionalWeakTable<PlanetFactory,MinerBook>();

        internal static bool MineWork(PlanetFactory f)
        {
            var worker=AutomationActor.Current;
            var owner=RemoteIndustry.Current;
            return AutomationActor.IsCompanion && worker!=null && MineSurface(f) && worker.factory==f &&
                worker.package!=null && worker.package.grids!=null && f.powerSystem!=null && f.entityConnPool!=null &&
                AutomationActor.Planet==f.planet && !worker.sailing && worker.isAlive && !RemoteIndustry.Visiting(worker) &&
                (owner==null || !owner.PendingRemote && (owner.CollectionInterrupted==null || !owner.CollectionInterrupted()) &&
                    (owner.LocalRoutes.Blocks==null || !owner.LocalRoutes.Blocks.HasWish));
        }

        private static bool SameMiner(PlanetFactory f,MineExit x)
        {
            if(x.Id<=0 || !GroundNews.Live(f,x.Id)) return false;
            var e=f.entityPool[x.Id];
            return e.minerId>0 && e.pos.Equals(x.Position) && e.rot.Equals(x.Rotation);
        }

        private static MinerBook MineBook(PlanetFactory f)
        {
            var book=miners.GetOrCreateValue(f);
            var s=f.factorySystem;
            int revision=GroundNews.Revision(f),terrain=GroundNews.Terrain(f);
            if(book.Revision==revision && book.Terrain==terrain && book.Cursor==s.minerCursor && book.Deposits==f.veinCount)
                return book;
            book.Open.Clear();
            foreach(var id in book.Known.Keys.ToArray())
                if(!SameMiner(f,book.Known[id])) book.Known.Remove(id);
            for(int i=1;i<s.minerCursor;i++)
            {
                var m=s.minerPool[i];
                if(m.id!=i || m.type!=EMinerType.Vein || m.entityId<=0 || !GroundNews.Live(f,m.entityId)) continue;
                var e=f.entityPool[m.entityId];
                if(e.minerId!=i || e.stationId!=0) continue;
                MineExit x;
                book.Known.TryGetValue(e.id,out x);
                if(m.insertTarget!=0 || m.veinCount<=0 || m.veins==null)
                {
                    if(x!=null) x.Full=-1;
                    continue;
                }
                if(f.veinPool==null || !m.veins.Take(m.veinCount).Any(v=>v>0 && v<f.veinCursor &&
                    f.veinPool[v].id==v && f.veinPool[v].amount>0)) continue;
                if(x==null) book.Known[e.id]=x=new MineExit { Id=e.id,Position=e.pos,Rotation=e.rot };
                if(x.Keep==null || terrain!=book.Terrain || GroundNews.Touched(f,book.Revision,e.pos,14))
                    ReserveMine(f,x,e);
                book.Open.Add(x);
            }
            book.Revision=revision; book.Terrain=terrain; book.Cursor=s.minerCursor; book.Deposits=f.veinCount;
            return book;
        }

        private static void ReserveMine(PlanetFactory f,MineExit x,EntityData e)
        {
            x.Keep=new Vector3[0];
            x.Slot=-1;
            var item=LDB.items.Select(e.protoId);
            if(item==null || item.prefabDesc==null || item.prefabDesc.portPoses==null) return;
            var grid=new Grid(f.planet,e.pos);
            var ports=item.prefabDesc.portPoses;
            for(int i=0;i<ports.Length;i++)
            {
                var port=ports[i];
                var lip=e.pos+e.rot*port.position;
                Cell start; int heading;
                if(!grid.TryPort(lip,e.rot*port.forward,out start,out heading))
                {
                    if(i==0) x.Keep=new[]{lip,grid.World(start),grid.World(Grid.Step(start,heading))};
                    continue;
                }
                x.Slot=i; x.Start=start; x.Heading=heading;
                var p=grid.World(start);
                x.Keep=new[]{lip,p,grid.World(Grid.Step(start,heading))};
                bool second=false;
                // Keep one actual continuation, including the two tiles SpurClear checks.
                foreach(int h in OutletHeadings(heading))
                {
                    var end=Grid.Step(start,h);
                    if(!FreeStep(f,grid,start,end)) continue;
                    var q=grid.World(end);
                    if(!second) { x.Keep[2]=q; second=true; }
                    if(ClearLead(h,true,(a,b)=>{
                        var first=Grid.Step(end,a);
                        var next=Grid.Step(first,b);
                        if(!FreeStep(f,grid,end,first) || !FreeStep(f,grid,first,next)) return false;
                        x.Keep=new[]{lip,p,q,grid.World(first),grid.World(next)};
                        return true;
                    })) return;
                }
                return;
            }
        }

        private static int[] OutletHeadings(int h) { return new[]{h,(h+1)&3,(h+3)&3}; }

        private static bool FreeStep(PlanetFactory f,Grid grid,Cell a,Cell b)
        {
            if(!grid.Contains(b) || !grid.Neighbors(a,b)) return false;
            Vector3 p=grid.World(b);
            const int mask=(1<<(int)Layer.BuildingCollider)|(1<<(int)Layer.Vein)|(1<<(int)Layer.Prebuild);
            var center=p+p.normalized*.4f;
            return SurfaceGround.CarriesBelt(f.planet,p) && LandingGround.BeltFits(f,center,0) &&
                !ConstructionClearance.CheckSphere(center,.48f,mask,QueryTriggerInteraction.Collide);
        }

        private static bool MineSurface(PlanetFactory f)
        {
            return AutomationActor.IsCompanion && f!=null && f.planet!=null && f.planet==AutomationActor.Planet &&
                f.planet.aux!=null && f.factorySystem!=null && f.factorySystem.minerPool!=null && f.entityPool!=null;
        }

        internal static void ObserveMiners(PlanetFactory f,long tick)
        {
            if(!MineSurface(f) || !ConstructionClearance.PoolsValid(f)) return;
            var book=MineBook(f);
            foreach(var x in book.Open)
            {
                if(!SameMiner(f,x) || f.entityPool[x.Id].minerId>=f.factorySystem.minerCursor)
                { book.Revision=-1; continue; }
                if(x.Attempts>=2 && x.FailedAt!=book.Revision) x.Ready(f);
                var m=f.factorySystem.minerPool[f.entityPool[x.Id].minerId];
                if(m.insertTarget!=0 || m.veinCount<=0) book.Revision=-1;
                if(m.productCount<50 || m.insertTarget!=0 || m.veinCount<=0) x.Full=-1;
                else if(x.Full<0 || book.Observed<tick-1 || book.Observed>tick) x.Full=tick;
            }
            book.Observed=tick;
        }

        private static bool SharedReady(PlanetFactory f,MineExit x)
        {
            return x!=null && !x.Declined && PlayerStock.FromPlayer!=PlayerStock.Policy.None &&
                x.Full>=0 && GameMain.gameTick-x.Full>=36000 && SameMiner(f,x) &&
                f.factorySystem.minerPool[f.entityPool[x.Id].minerId].productCount>=50;
        }

        internal static bool SharedCut(PlanetFactory f,int id)
        {
            MinerBook book;
            MineExit x;
            return f!=null && miners.TryGetValue(f,out book) && book.Known.TryGetValue(id,out x) && x.Declined;
        }

        internal static bool SharedLane(PlanetFactory f,int id,int[] parts)
        {
            MineExit x;
            if(!MineSurface(f) || f.cargoTraffic==null || !MineBook(f).Known.TryGetValue(id,out x) ||
                x.Declined || !SameMiner(f,x) || !FactoryStock.Foreign(f,id) ||
                PlayerStock.FromPlayer==PlayerStock.Policy.None || parts==null || parts.Length==0) return false;
            int next=f.factorySystem.minerPool[f.entityPool[id].minerId].insertTarget;
            var traffic=f.cargoTraffic;
            foreach(int part in parts)
            {
                if(part<=0 || next!=part || !GroundNews.Live(f,part) || FactoryStock.Generation(f,part)<=0) return false;
                int belt=f.entityPool[part].beltId;
                if(belt<=0 || belt>=traffic.beltCursor || traffic.beltPool[belt].entityId!=part) return false;
                int output=traffic.beltPool[belt].outputId;
                if(output<0 || output>=traffic.beltCursor) return false;
                next=output>0 ? traffic.beltPool[output].entityId : 0;
            }
            return next==0;
        }

        internal static void ShareMine(PlanetFactory f,int id,int ore,int[] parts)
        {
            MineExit x;
            if(!MineBook(f).Known.TryGetValue(id,out x) || x.Declined || !SameMiner(f,x)) return;
            x.Shared=parts;
            x.Full=-1;
            if(!x.Told) CompanionNews.Tell("coop.use",ore);
            x.Told=true;
        }

        internal static void MineRemoved(PlanetFactory f,int id)
        {
            MinerBook b;
            if(f==null || id<=0 || !miners.TryGetValue(f,out b)) return;
            b.Known.Remove(id);
            foreach(var x in b.Known.Values)
                if(x.Shared!=null && Array.IndexOf(x.Shared,id)>=0) { x.Declined=true; x.Shared=null; }
            b.Revision=-1;
        }

        internal static void MineRecords(PlanetFactory f,BlockRecord root,bool load)
        {
            if(f==null || root==null) return;
            try
            {
                MinerBook b;
                if(load)
                {
                    foreach(var r in root.All("sharedMiner"))
                    {
                        if(r.I.Length<2 || r.D.Length!=7) continue;
                        var x=new MineExit { Id=r.I[0],Told=true,Declined=r.I[1]!=0,Shared=r.I.Skip(2).ToArray(),
                            Position=r.Point(),Rotation=new Quaternion((float)r.D[3],(float)r.D[4],(float)r.D[5],(float)r.D[6]) };
                        if(!SameMiner(f,x)) continue;
                        b=miners.GetOrCreateValue(f);
                        MineExit prior;
                        if(!b.Known.TryGetValue(x.Id,out prior) || !prior.Told || x.Declined) b.Known[x.Id]=x;
                        b.Revision=-1;
                    }
                }
                else if(miners.TryGetValue(f,out b))
                {
                    root.Children.RemoveAll(r=>r.Key=="sharedMiner");
                    foreach(var x in b.Known.Values)
                    {
                        if(!x.Declined && !x.Told || !SameMiner(f,x)) continue;
                        var r=root.Add("sharedMiner",new[]{x.Id,x.Declined ? 1 : 0}.Concat(x.Shared ?? new int[0]).ToArray());
                        var p=x.Position; var q=x.Rotation;
                        r.D=new double[]{p.x,p.y,p.z,q.x,q.y,q.z,q.w};
                    }
                }
            }
            catch(Exception error) { BlockRecord.Drop("shared miner "+error.Message); }
        }

        // A second search is local to the job that exhausted its alternatives.
        // Never leave a relaxed reservation in force across an iterator yield.
        internal sealed class OutletSurvey
        {
            internal bool Relax;
            internal int Refused;
            internal readonly HashSet<int> Yielded=new HashSet<int>();
        }
        [ThreadStatic] internal static OutletSurvey SurveyingExits;
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<BuildPreview,HashSet<MineExit>> concessions=
            new System.Runtime.CompilerServices.ConditionalWeakTable<BuildPreview,HashSet<MineExit>>();

        // Only unpaid block plans recheck reservations on load. Bind each
        // concession to the exact preview and to the unchanged miner.
        internal static void PlanExits(PlanetFactory f,BuildPreview[] parts,BlockRecord record,bool load)
        {
            try
            {
                if(load)
                {
                    foreach(var row in record.All("minerExit"))
                    {
                        if(row.I.Length!=1 || row.T.Length!=1 || row.T[0]<0 || row.T[0]>=parts.Length ||
                            !FactoryStock.ValidProof(f,row)) continue;
                        int id=row.I[0];
                        var book=miners.GetOrCreateValue(f);
                        MineExit x;
                        if(!book.Known.TryGetValue(id,out x) || !SameMiner(f,x))
                        {
                            var e=f.entityPool[id];
                            if(e.minerId<=0) continue;
                            book.Known[id]=x=new MineExit { Id=id,Position=e.pos,Rotation=e.rot };
                            book.Revision=-1;
                        }
                        concessions.GetOrCreateValue(parts[row.T[0]]).Add(x);
                    }
                    return;
                }
                for(int i=0;i<parts.Length;i++)
                {
                    HashSet<MineExit> granted;
                    if(!concessions.TryGetValue(parts[i],out granted)) continue;
                    foreach(var x in granted)
                    {
                        if(!SameMiner(f,x)) continue;
                        var row=record.Add("minerExit",x.Id);
                        row.T=new long[]{i};
                        row.Bytes=FactoryStock.Proof(f,row.I);
                    }
                }
            }
            catch(Exception error) { BlockRecord.Drop("miner exit "+error.Message); }
        }

        internal static bool TrySites(Func<bool> find)
        {
            if(SurveyingExits!=null || !AutomationActor.IsCompanion) return find();
            var survey=new OutletSurvey();
            try
            {
                SurveyingExits=survey;
                if(find()) return true;
                if(survey.Refused==0) return false;
                survey.Relax=true;
                return find();
            }
            finally { SurveyingExits=null; }
        }

        internal static IEnumerable<T> SurveySites<T>(IEnumerable<T> sites,Func<bool> retry=null)
        {
            var survey=new OutletSurvey();
            for(;;)
            {
                using(var it=sites.GetEnumerator())
                for(;;)
                {
                    bool more;
                    var prior=SurveyingExits;
                    try
                    {
                        SurveyingExits=prior ?? survey;
                        more=it.MoveNext();
                    }
                    catch(ProductionSiteUnavailable error)
                    {
                        if(survey.Refused==0 || survey.Relax || error is StagedPowerRequired ||
                            error is DistrictRowRequired) throw;
                        break;
                    }
                    finally { SurveyingExits=prior; }
                    if(!more)
                    {
                        if(survey.Relax || survey.Refused==0 || retry==null || !retry()) yield break;
                        break;
                    }
                    yield return it.Current;
                }
                survey.Relax=true;
            }
        }

        private static bool Refuse(MineExit x,PrefabDesc desc)
        {
            if(SurveyingExits!=null) SurveyingExits.Refused=x.Id;
            if(x.Logged<0 || GameMain.gameTick-x.Logged>=3600)
            {
                Debug.Log("DSP Layout Planner site search: outlet kept free miner="+x.Id+" refused="+
                    (desc.isBelt ? "belt" : desc.isPowerNode ? "power" : "facility"));
                x.Logged=GameMain.gameTick;
            }
            return false;
        }

        internal static bool ClearMiner(PlanetFactory f,PrefabDesc desc,Vector3 pos)
        {
            if(!MineSurface(f) || SurveyingExits!=null && SurveyingExits.Relax) return true;
            float safe=Clearance(desc)+.36f;
            foreach(var x in MineBook(f).Open)
                foreach(var tile in x.Keep)
                    if((pos-tile).sqrMagnitude<safe*safe) return Refuse(x,desc);
            return true;
        }

        internal static bool KeepsMiners(PlanetFactory f,BuildPreview[] parts,int turning=0)
        {
            if(!MineSurface(f) || parts==null) return true;
            foreach(var x in MineBook(f).Open)
            {
                if(x.Id==turning) continue;
                foreach(var p in parts)
                {
                    if(p==null || p.desc==null) continue;
                    float safe=Clearance(p.desc)+.36f;
                    foreach(var tile in x.Keep)
                    {
                        if((p.lpos-tile).sqrMagnitude>=safe*safe &&
                            (!p.desc.isInserter || (p.lpos2-tile).sqrMagnitude>=safe*safe)) continue;
                        if(parts.Any(b=>b!=null && b.desc!=null && b.desc.isBelt && b.inputObjId==x.Id)) goto nextMiner;
                        HashSet<MineExit> prior;
                        if(concessions.TryGetValue(p,out prior) && prior.Contains(x)) break;
                        if(SurveyingExits==null || !SurveyingExits.Relax) return Refuse(x,p.desc);
                        concessions.GetOrCreateValue(p).Add(x);
                        if(SurveyingExits.Yielded.Add(x.Id))
                            Debug.Log("DSP Layout Planner site search: outlet yielded miner="+x.Id+" reason=last site");
                        break;
                    }
                }
                nextMiner:;
            }
            return true;
        }

        private sealed class Discharge
        {
            internal SurfaceOutlet Tail;
            internal long Generation;
            internal Vector3 First, Second;
        }
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<PlanetFactory,List<Discharge>>
            exits=new System.Runtime.CompilerServices.ConditionalWeakTable<PlanetFactory,List<Discharge>>();

        internal static void ReserveExit(PlanetFactory f,SurfaceOutlet outlet)
        {
            int item=outlet.ItemId;
            Vector3 forward;
            long generation=FactoryStock.Generation(f,outlet.EntityId);
            if (generation<=0 || item!=1004 && item!=1003 && item!=1120 && item!=1121 ||
                !outlet.TryGetOpenDirection(f,out forward)) return;
            var grid=new Grid(f.planet,outlet.Position,forward,true);
            var claims=exits.GetOrCreateValue(f);
            claims.RemoveAll(c=>c.Tail.EntityId==outlet.EntityId);
            claims.Add(new Discharge { Tail=outlet,Generation=generation,
                First=grid.World(new BeltRouting.Cell(1,0)),Second=grid.World(new BeltRouting.Cell(2,0)) });
            Debug.Log("DSP Layout Planner site search: reserve exit tick="+GameMain.gameTick+
                " item="+item+" belt="+outlet.EntityId);
        }

        internal static bool ExitClear(bool connected,bool first,bool second)
        {
            return connected || first && second;
        }

        // A reservation protects empty ground only. Extending the actual
        // belt consumes it. A replaced station or edited tail loses it.
        internal static bool PreservesExits(PlanetFactory f,BuildPreview[] plan)
        {
            List<Discharge> claims;
            if (!KeepsMiners(f,plan)) return false;
            if (f==null || !exits.TryGetValue(f,out claims) || claims.Count==0 ||
                !AutomationActor.IsCompanion) return true;
            List<BuildPreview> parts=null;
            for (int i=claims.Count-1;i>=0;i--)
            {
                var claim=claims[i];
                int id=claim.Tail.EntityId;
                Vector3 forward;
                if (FactoryStock.Generation(f,id)!=claim.Generation ||
                    !claim.Tail.TryGetOpenDirection(f,out forward))
                { claims.RemoveAt(i); continue; }
                if (parts==null) parts=new List<BuildPreview>(plan);
                bool first=ClearsPlan(claim.First,parts),second=ClearsPlan(claim.Second,parts);
                if (ExitClear((!first || !second) && plan.Any(p=>p.desc.isBelt && p.inputObjId==id),first,second)) continue;
                var owner=RemoteIndustry.Current;
                var dock=FactoryStock.Freight(f).ReceiverForBelt(id,claim.Tail.ItemId);
                if (owner!=null && dock!=null && owner.Owns(f.planet,dock)) return false;
            }
            return true;
        }

        // A terminal with spare capacity can be walled in. Use the same
        // snapped neighbours and collision checks as the construction route.
        // A turn at the old end needs a straight second cell, whereas a
        // straight first cell can bend on the new belt.
        internal bool ProcessRouting;
        internal bool EnduranceOre;
        // A late fuel plant must survive hours of motor demand. A ten-minute
        // ignition bill is too short to protect a continuously feeding vein.
        internal static long ReserveForFuel(int ore,double rate,long lot)
        {
            return ore==1001 ? Math.Max(lot,(long)Math.Ceiling(720*Math.Max(30,rate))) : lot;
        }
        internal static bool CheckDischarge(int item)
        {
            return item==1106 || item==1103 || item==1121 || item==1006 ||
                item==1003 || item==1004 || item==1120 || item==1116 || item==1007;
        }

        internal static bool ClearLead(int forward,bool turn,Func<int,int,bool> check)
        {
            if (check(forward,forward) || check(forward,(forward+1)&3) || check(forward,(forward+3)&3))
                return true;
            return turn && (check((forward+1)&3,(forward+1)&3) || check((forward+3)&3,(forward+3)&3));
        }

        internal Dictionary<int,long> YellowSources;
        private bool CanTurnProcess(SurfaceOutlet source)
        {
            var f=planet.factory;
            long paid;
            if (YellowSources!=null && YellowSources.TryGetValue(source.EntityId,out paid) && paid>0 &&
                FactoryStock.Generation(f,source.EntityId)==paid && FactoryStock.MatrixPart(f,source.EntityId) &&
                !source.Finite && PickupLoad(source.EntityId)==0 && FactoryStock.Available(f,source)) return true;
            return (ProcessRouting && CheckDischarge(source.ItemId) ||
                PurpleRouting && PurpleTail(source.ItemId) && FactoryStock.MatrixPart(f,source.EntityId) &&
                source.HasCargo(f)) && source.SelfFed && !source.Finite &&
                FactoryStock.Generation(f,source.EntityId)>0 && PickupLoad(source.EntityId)==0 &&
                FactoryStock.Available(f,source);
        }

        internal bool ProductLeads(BuildPreview[] layout,BuildPreview[] production)
        {
            var ends=new HashSet<BuildPreview>();
            foreach(var arm in layout)
            {
                if(!arm.desc.isInserter || arm.output==null || !arm.output.desc.isBelt) continue;
                var end=arm.output;
                for(int i=0;i<production.Length && end.output!=null && end.output.desc.isBelt;i++) end=end.output;
                if(end.output==null && end.outputObjId==0) ends.Add(end);
            }
            if(ends.Count==0) return true;
            var parts=production.ToList();
            return ends.All(end=>production.Any(p=>p.input==end) ||
                !production.Any(p=>p.desc.isBelt && p.output==end) || SpurClear(end,parts) &&
                Yard(new Grid(planet,end.lpos,Vector3.zero,true),parts,end.lpos)>=60);
        }

        // A product chest needs a way out as much as the end of a belt does. The way comes back as ghosts of belts,
        // so that the poles and plants planned after it leave it open. Null: the chest is walled in.
        internal BuildPreview[] ChestExit(BuildPreview box,BuildPreview[] production)
        {
            var poses=box.desc.slotPoses;
            var belt=LDB.items.Select(2001);
            if (poses==null || poses.Length==0 || belt==null) return new BuildPreview[0];
            var parts=production.Where(p=>p!=box).ToList();
            var grid=new Grid(planet,box.lpos,Vector3.zero,true);
            var free=new Dictionary<BeltRouting.Cell,bool>();
            Func<BeltRouting.Cell,bool> open=cell=>IsOpen(cell,grid,free,parts,box.lpos,float.PositiveInfinity) &&
                OutsideFacility(grid.World(cell),box,.45f);
            for (int slot=0;slot<poses.Length;slot++)
            {
                if (production.Any(p=>p.output==box && p.outputToSlot==slot || p.input==box && p.inputFromSlot==slot)) continue;
                var socket=box.lpos+box.lrot*poses[slot].position;
                foreach (var port in BoxFeedPort.Candidates(grid,socket,box.lrot*poses[slot].forward,planet,box.lpos))
                {
                    var next=Grid.Step(port.Tile,port.Heading);
                    if (!grid.Neighbors(port.Tile,next) || !open(port.Tile) || !open(next)) continue;
                    // A pole between the chest and a tile two or three steps away stands in the arm.
                    var door=grid.World(port.Tile);
                    bool longArm=(door-socket).sqrMagnitude>2.5f;
                    if (longArm && parts.Any(p=>p.desc.isPowerNode && NearSpan(p.lpos,socket,door))) continue;
                    var back=new Dictionary<BeltRouting.Cell,BeltRouting.Cell>{{port.Tile,port.Tile},{next,port.Tile}};
                    var line=new Queue<BeltRouting.Cell>();
                    line.Enqueue(next);
                    var here=next;
                    while (line.Count>0 && back.Count<=60)
                    {
                        here=line.Dequeue();
                        for (int d=0;d<4;d++)
                        {
                            next=Grid.Step(here,d);
                            if (back.ContainsKey(next) || !grid.Neighbors(here,next) || !open(next)) continue;
                            back.Add(next,here); line.Enqueue(next);
                        }
                    }
                    // A dead end is one only for a belt that begins on this tile. From another tile the way may lead across it.
                    if (back.Count<=60) continue;
                    var way=new List<BuildPreview>();
                    if (longArm) way.Add(Preview(belt,(door+socket)*.5f,Quaternion.identity));
                    while (true)
                    {
                        way.Add(Preview(belt,grid.World(here),Quaternion.identity));
                        if (here.Equals(back[here])) return way.ToArray();
                        here=back[here];
                    }
                }
            }
            return null;
        }

        private static bool NearSpan(Vector3 pos,Vector3 a,Vector3 b)
        {
            var d=b-a;
            float t=Mathf.Clamp01(Vector3.Dot(pos-a,d)/Mathf.Max(.01f,d.sqrMagnitude));
            return (pos-(a+d*t)).sqrMagnitude<.81f;
        }

        private int Yard(Grid grid,List<BuildPreview> parts,Vector3 pos)
        {
            // IsOpen keeps its answers together with the parts, so every count needs its own table.
            var free=new Dictionary<BeltRouting.Cell,bool>();
            var origin=grid.Cell(pos);
            var seen=new HashSet<BeltRouting.Cell>{origin};
            var line=new Queue<BeltRouting.Cell>();
            line.Enqueue(origin);
            while (line.Count>0 && seen.Count<=60)
            {
                var here=line.Dequeue();
                for (int d=0;d<4;d++)
                {
                    var next=Grid.Step(here,d);
                    if (seen.Contains(next) || !grid.Contains(next) || !grid.Neighbors(here,next) ||
                        !IsOpen(next,grid,free,parts,pos,float.PositiveInfinity)) continue;
                    seen.Add(next); line.Enqueue(next);
                }
            }
            return seen.Count-1;
        }

        private bool SpurClear(BuildPreview tail,List<BuildPreview> parts)
        {
            var parent=parts.FirstOrDefault(p=>p.desc.isBelt && p.output==tail);
            if (parent==null) return false;
            var grid=new Grid(planet,tail.lpos,tail.lpos-parent.lpos,true);
            var origin=grid.Cell(tail.lpos);
            var free=new Dictionary<BeltRouting.Cell,bool>();
            return ClearLead(grid.Heading(origin,tail.lpos-parent.lpos),true,(a,b)=>{
                var first=Grid.Step(origin,a);
                var next=Grid.Step(first,b);
                return grid.Neighbors(origin,first) && grid.Neighbors(first,next) &&
                    IsOpen(first,grid,free,parts,tail.lpos,10) && IsOpen(next,grid,free,parts,tail.lpos,10);
            });
        }

        private bool Lead(SurfaceOutlet source,HashSet<Vector3> keep)
        {
            Vector3 forward;
            if (!source.TryGetOpenDirection(planet.factory,out forward)) return false;
            var grid=new Grid(planet,source.Position,forward,true);
            var origin=grid.Cell(source.Position);
            return ClearLead(grid.Heading(origin,forward),CanTurnProcess(source),(a,b)=>{
                var first=Grid.Step(origin,a);
                var second=Grid.Step(first,b);
                if (!grid.Contains(first) || !grid.Contains(second) || !grid.Neighbors(origin,first) ||
                    !grid.Neighbors(first,second)) return false;
                var p=grid.World(first);
                var q=grid.World(second);
                if (Math.Abs(Maths.SphericalSlopeRatio(source.Position,p))>.1f ||
                    !GroundBeltClear(p,0) || !GroundBeltClear(q,0)) return false;
                if (keep!=null) { keep.Add(p); keep.Add(q); }
                return true;
            });
        }

        // Meter a box only through a free export slot with a viable arm
        // and a dry lead-out. Keep the maximum of the alternatives, never
        // their sum. Actual placement still validates the entire route.
        private double BoxLead(MallStock.Box box,double rate)
        {
            var f=planet.factory;
            if (FactoryStock.Generation(f,box.Entity)<=0 || box.Find(f)==null) return 0;
            var e=f.entityPool[box.Entity];
            var grid=new Grid(planet,e.pos,Vector3.zero,true);
            var shape=Preview(LDB.items.Select(e.protoId),e.pos,e.rot);
            var poses=shape.desc.slotPoses;
            double best=0;
            for (int slot=0;slot<poses.Length;slot++)
            {
                if (!box.FreePort(f,slot)) continue;
                var socket=e.pos+e.rot*poses[slot].position;
                foreach (var port in BoxFeedPort.Candidates(grid,socket,e.rot*poses[slot].forward,planet,e.pos))
                {
                    var next=Grid.Step(port.Tile,port.Heading);
                    if (!grid.Contains(port.Tile) || !grid.Contains(next) || !grid.Neighbors(port.Tile,next) ||
                        !OutsideFacility(grid.World(port.Tile),shape) || !GroundBeltClear(grid.World(port.Tile),0) ||
                        !GroundBeltClear(grid.World(next),0)) continue;
                    foreach (var arm in inserters)
                    {
                        double q=Math.Min(rate,LayoutPlanner.SorterPerMinute(arm,port.Span));
                        if (q<=best || ExportSorter(box,port.Span,q)==null) continue;
                        best=q;
                        if (best>=rate) return best;
                    }
                }
            }
            return best;
        }

        internal SupplyChainPlan.Feed[] ProcessFeeds(int item)
        {
            var offers=InstalledFeeds(item);
            if (!CheckDischarge(item)) return offers;
            var allowed=new List<SupplyChainPlan.Feed>();
            foreach (var candidate in offers)
            {
                var feed=candidate;
                var tail=outlets.FirstOrDefault(o=>o.EntityId==candidate.Entity && o.ItemId==item);
                if (tail!=null)
                {
                    if (!Lead(tail,null)) continue;
                }
                else
                {
                    var box=boxFeeds.Keys.FirstOrDefault(b=>b.Entity==candidate.Entity);
                    if (box==null || (feed.PerMinute=BoxLead(box,feed.PerMinute))<=0) continue;
                }
                allowed.Add(feed);
            }
            if (allowed.Count!=offers.Length)
                Debug.Log("DSP Layout Planner site search: preflight tick="+GameMain.gameTick+" item="+item+
                    " rejected="+string.Join("/",offers.Where(a=>!allowed.Any(b=>b.Entity==a.Entity)).Select(a=>a.Entity))+
                    " open="+allowed.Count);
            return allowed.ToArray();
        }

        private readonly HashSet<Vector3> approaches=new HashSet<Vector3>();

        internal void KeepApproaches(SurfaceOutlet[] future)
        {
            foreach (var source in future)
            {
                if (ProcessRouting && CheckDischarge(source.ItemId)) { Lead(source,approaches); continue; }
                Vector3 forward;
                if (!source.TryGetOpenDirection(planet.factory,out forward)) continue;
                var grid=new Grid(planet,source.Position,forward,true);
                for (int x=1;x<=2;x++)
                {
                    var tile=new BeltRouting.Cell(x,0);
                    if (!grid.Neighbors(new BeltRouting.Cell(x-1,0),tile) || !GroundBeltClear(grid.World(tile),0)) break;
                    approaches.Add(grid.World(tile));
                }
            }
        }

        private Vector3[] inletKeepouts;

        internal static bool ClearsApproach(Vector3 point,Vector3[] reserved)
        {
            if (reserved==null) return true;
            // Same clearance as ClearsPlan for a belt tile.
            const float distance=.45f+.36f;
            for (int i=0;i<reserved.Length;i++)
                if ((point-reserved[i]).sqrMagnitude<distance*distance) return false;
            return true;
        }

        // A complete route that occupies a sibling's last two approach
        // tiles cannot pass LeavesApproaches. Feed that constraint into
        // the search, before any of its ground paths are committed.
        internal void GuardInlets(BuildPreview[] layout,int product,int[] ingredients)
        {
            var future=new HashSet<Vector3>(approaches);
            List<Discharge> claims;
            var f=planet.factory;
            if (exits.TryGetValue(f,out claims))
                foreach (var claim in claims)
                {
                    Vector3 forward;
                    if (ingredients.Contains(claim.Tail.ItemId) ||
                        FactoryStock.Generation(f,claim.Tail.EntityId)!=claim.Generation ||
                        !claim.Tail.TryGetOpenDirection(f,out forward)) continue;
                    future.Add(claim.First);
                    future.Add(claim.Second);
                }
            foreach (var tail in layout.Where(p=>p.desc.isBelt && p.output==null &&
                p.paramCount>0 && p.parameters[0]==product))
            {
                var prior=layout.FirstOrDefault(p=>p.desc.isBelt && p.output==tail);
                if (prior==null) continue;
                var grid=new Grid(planet,tail.lpos,tail.lpos-prior.lpos,true);
                var first=new BeltRouting.Cell(1,0);
                if (!grid.Neighbors(new BeltRouting.Cell(0,0),first) ||
                    !GroundBeltClear(grid.World(first),0)) continue;
                future.Add(grid.World(first));
                foreach (int direction in new[]{0,1,3})
                {
                    var next=Grid.Step(first,direction);
                    if (!grid.Neighbors(first,next) || !GroundBeltClear(grid.World(next),0)) continue;
                    future.Add(grid.World(next));
                    break;
                }
            }
            if(MineSurface(f) && (SurveyingExits==null || !SurveyingExits.Relax))
                foreach(var x in MineBook(f).Open)
                    if(!layout.Any(p=>p.desc.isBelt && p.inputObjId==x.Id))
                        future.UnionWith(x.Keep);
            inletKeepouts=future.ToArray();
        }

        private bool ClearInlet(Vector3 point)
        {
            if(ClearsApproach(point,inletKeepouts)) return true;
            if(SurveyingExits!=null && SurveyingExits.Refused==0 && MineSurface(planet.factory))
                foreach(var x in MineBook(planet.factory).Open)
                    if(!ClearsApproach(point,x.Keep)) { SurveyingExits.Refused=x.Id; break; }
            return false;
        }

        internal void EndInletSurvey() { inletKeepouts=null; }

        internal bool LeavesApproaches(BuildPreview[] proposal)
        {
            if (!PreservesExits(planet.factory,proposal)) return false;
            if (approaches.Count==0) return true;
            var layout=new List<BuildPreview>(proposal);
            return approaches.All(p=>ClearsPlan(p,layout));
        }

        // Preserve room for the first extension and one legal second
        // ground tile. Verify the complete bend when connecting the input.
        internal bool CanExtend(BuildPreview[] proposal,int product)
        {
            var occupied=new List<BuildPreview>(proposal);
            foreach (var tail in proposal.Where(b=>b.desc.isBelt && b.output==null &&
                b.paramCount>0 && b.parameters[0]==product))
            {
                var prev=proposal.FirstOrDefault(b=>b.desc.isBelt && b.output==tail);
                if (prev==null) continue;
                var grid=new Grid(planet,tail.lpos,tail.lpos-prev.lpos,true);
                var free=new Dictionary<BeltRouting.Cell,bool>();
                var first=new BeltRouting.Cell(1,0);
                if (!grid.Neighbors(new BeltRouting.Cell(0,0),first) ||
                    !IsOpen(first,grid,free,occupied,tail.lpos,10)) continue;
                if (GravityRouting && product==1121)
                {
                    if (CanReturn(tail,prev,occupied)) return true;
                    continue;
                }
                foreach (int d in new[]{0,1,3})
                {
                    var next=Grid.Step(first,d);
                    if (grid.Neighbors(first,next) && IsOpen(next,grid,free,occupied,tail.lpos,10)) return true;
                }
            }
            return false;
        }

        // A connected three-input row can box in the discharge. The other
        // end of the same independent, unpaid output lane is a second exit.
        internal static bool ReverseProductLane(BuildPreview[] parts, int product)
        {
            var ends=parts.Where(p=>p.desc.isBelt && p.output==null && p.paramCount>0 &&
                p.parameters!=null && p.parameters[0]==product).ToArray();
            if (ends.Length!=1) return false;
            var lane=new List<BuildPreview>();
            var end=ends[0];
            for (var p=end;p!=null;)
            {
                if (p.objId!=0 || p.input!=null || p.inputObjId!=0 || p.outputObjId!=0 || lane.Contains(p)) return false;
                lane.Add(p);
                var prior=parts.Where(q=>q.desc.isBelt && q.output==p).ToArray();
                if (prior.Length>1) return false;
                p=prior.FirstOrDefault();
            }
            if (lane.Count<2 || parts.Any(p=>lane.Contains(p.input))) return false;
            var arms=parts.Where(p=>p.desc.isInserter && lane.Contains(p.output)).ToArray();
            if (arms.Length==0 || arms.Any(p=>p.objId!=0 || p.filterId!=product ||
                p.input==null || p.input.recipeId<=0 || p.outputObjId!=0)) return false;
            var head=lane[lane.Count-1];
            if (head.paramCount!=0) return false;
            foreach (var arm in arms) arm.outputOffset=-arm.outputOffset;
            head.parameters=end.parameters;
            head.paramCount=end.paramCount;
            end.parameters=new int[0];
            end.paramCount=0;
            for (int i=0;i<lane.Count;i++)
            {
                var tile=lane[i];
                tile.output=tile==head ? null : lane[i+1];
                tile.outputToSlot=tile==head ? 0 : 1;
                tile.lrot=tile.lrot2=Quaternion.AngleAxis(180,tile.lpos.normalized)*tile.lrot;
            }
            return true;
        }

        private bool CanConnect(SurfaceOutlet source, int item, double rate, long quantity, HashSet<int> used,
            List<StockFeeder> stock)
        {
            return source.ItemId == item && source.FreeRate(PickupLoad(source.EntityId)) + 0.0001 >= rate &&
                (!source.Finite || quantity > 0 && source.Stored(planet.factory) >= quantity) &&
                !used.Contains(source.EntityId) &&
                !stock.Any(feeder => feeder.Upstream != null && feeder.Upstream.EntityId == source.EntityId);
        }

        internal IEnumerable<int> PlanInlets(BuildPreview[] layout, RecipeProto recipe, int product, double target, long productionUnits,
            Vector3 approach, float reach, HashSet<int> packed,
            InletPlan result, bool continuous, bool distant, int maximumRecurring, bool localStudyLot,
            bool sliced, BuildPreview constrained = null)
        {
            int fed=0, total=0, avoidable=0;
            var stock = new List<StockFeeder>();
            var missingItems = new List<int>();
            var used = new HashSet<int>();
            var usedOutlets = new HashSet<int>();
            var planned = new List<BuildPreview>(layout);
            var supply = new List<BuildPreview>();
            var unrouted = new List<Tuple<BuildPreview, double, long, bool>>();
            var incoming = new HashSet<BuildPreview>(layout.Where(part => part.desc.isBelt && part.output != null)
                .Select(part => part.output));
            int productIndex = Array.IndexOf(recipe.Results, product);
            var machinesByBase = layout.Where(p => p.recipeId == recipe.ID).ToLookup(LabStack.PlannedBase);
            double nominal = layout.Where(part => part.recipeId == recipe.ID && LayoutPlanner.Supports(part.item, recipe))
                .Sum(part => LayoutPlanner.CyclesPerMinute(part.item, recipe) * recipe.ResultCounts[productIndex]);
            double duty = nominal > 0 ? Math.Min(1, target / nominal) : 1;
            var heads = layout.Where(part => part.desc.isBelt && !incoming.Contains(part));
            if (constrained != null) heads = heads.OrderByDescending(head => head == constrained);
            foreach (BuildPreview head in heads)
            {
                if (head.paramCount == 0)
                    continue;
                int item = head.parameters[0];
                int ingredient = Array.IndexOf(recipe.Items, item);
                if (ingredient < 0)
                    continue;
                // Every input is mandatory in a paid research order. An invalid
                // footprint cannot be rescued by a more expensive shuttle route.
                if (localStudyLot && missingItems.Count>0) break;
                var lane = new HashSet<BuildPreview>();
                for (BuildPreview belt = head; belt != null; belt = belt.output)
                    lane.Add(belt);
                double rate = duty * layout.Where(part => part.desc.isInserter && lane.Contains(part.input))
                    .Select(part => part.output).Distinct().SelectMany(machine => machinesByBase[machine])
                    .Sum(machine => recipe.ItemCounts[ingredient] * LayoutPlanner.CyclesPerMinute(machine.item, recipe));
                if (GravityRouting && item==MetalInlet)
                    {
                        double totalInput=nominal*recipe.ItemCounts[ingredient]/recipe.ResultCounts[productIndex];
                        if (totalInput>0 && duty>0)
                            rate=Math.Max(rate,ProductionChain.MetalDraw(recipe.ID,item,15)*rate/(totalInput*duty));
                    }
                if (rate <= 0)
                    continue;
                total++;
                if (head.output == null)
                {
                    missingItems.Add(item);
                    continue;
                }
                long amount = ProductionSimulation.CoProductForOutput(productionUnits, recipe.ResultCounts[productIndex],
                    recipe.ItemCounts[ingredient]);
                bool reserved = localStudyLot && packed.Contains(item);
                bool hasSource = !(reserved && DedicatedCargo) &&
                    (boxFeeds.Any(p => p.Key.Item == item && p.Value + 0.0001 >= rate && !usedOutlets.Contains(p.Key.Entity)) ||
                     outlets.Any(o => CanConnect(o, item, rate, amount, usedOutlets, stock)));
                BuildPreview[] feeder = null;
                if (hasSource)
                {
                    feeder = FindOutletFeed(head, item, rate, amount, planned, usedOutlets, stock, approach, reach);
                    if (feeder == null || feeder.Length > 2)
                    {
                        var boxRoute = FindBoxFeed(head, item, rate, planned, usedOutlets, approach, reach);
                        if (boxRoute != null && (feeder == null || boxRoute.Length < feeder.Length)) feeder = boxRoute;
                    }
                    // A snapped socket can be locally free but leave an
                    // illegal final turn. Let the distant search reprice it.
                    if (GravityRouting && feeder!=null &&
                        !LandingGround.Fits(planet.factory,feeder.Concat(planned).ToArray()))
                    {
                        rejectedSpans++;
                        feeder=null;
                    }
                    if (continuous && feeder == null && (recipe.Items.Length > 1 || item==1003 || item==1004 ||
                        GravityRouting && (item==1120 || item==1121)))
                        feeder = FeedFromOtherEnd(head, layout, item, rate, amount, planned, usedOutlets, stock, approach, reach);
                }
                if (!reserved && feeder == null && miner != null && HasOre(item) &&
                    !(hasSource && distant && sliced && continuous && outlets.Any(o=>
                        o.SelfFed && (o.SharedMine || PickupLoad(o.EntityId)>0) &&
                        CanConnect(o,item,rate,amount,usedOutlets,stock))))
                    feeder = FindFeeder(head, item, rate, amount, planned, used, approach, reach);
                if (!reserved && feeder == null && ((oilExtractor != null && HasOil(item)) || (waterPump != null && HasWater(item))))
                    feeder = FindFluidSource(head, item, rate, amount, planned, used, approach, reach);
                // Quote a fully automatic route without reserving the same
                // material in a shuttle. Keep room for the local ports first.
                bool extract = sliced && feeder == null && !reserved && !packed.Contains(item) &&
                    (miner != null && HasOre(item) || oilExtractor != null && HasOil(item) || waterPump != null && HasWater(item));
                if (feeder == null && distant && (hasSource || extract))
                {
                    unrouted.Add(Tuple.Create(head, rate, amount, extract));
                    continue;
                }
                if (feeder == null && reserved)
                {
                    bool split=false;
                    bool funded = amount > 0 && CanSupplyShipment(stock, item, amount,out split);
                    var inlet = funded ? FindStudyStockFeed(head, rate, planned, approach, reach) : null;
                    // A previous box can occupy the last usable socket for a
                    // different color. Try that color first once, before giving
                    // up the entire site. Both passes quote new unpaid parts.
                    if (inlet==null && product==6001)
                    {
                        if (funded) BlueNoBox++; else BlueUnfunded++;
                    }
                    if (inlet == null && funded && constrained == null &&
                        (recipe.Items.Length >= 4 && stock.Count >= 2 || product==6001 && sliced && !continuous &&
                        stock.Count==1 && recipe.Items.Length==2 && recipe.Items.All(packed.Contains) &&
                        !StationSupply.HasOwnedHub(planet)))
                    {
                        if (product==6001) yield return 0;
                        foreach (var step in PlanInlets(layout, recipe, product, target, productionUnits, approach, reach,
                            packed, result, continuous, distant, maximumRecurring, true, sliced, head)) yield return step;
                        if (product==6001 && result.Fed==2 && result.Total==2) BlueReordered++;
                        yield break;
                    }
                    if (inlet == null) { missingItems.Add(item); continue; }
                    if (hasSource) avoidable++;
                    stock.Add(new StockFeeder { Storage = inlet[0], Item = item, Count = checked((int)amount),
                        SplitDelivery=split });
                    planned.AddRange(inlet);
                    supply.AddRange(inlet);
                    fed++;
                    continue;
                }
                int shipments = stock.Count;
                if (!continuous && feeder == null && ImportedCapacity(item, amount) >= rate &&
                    amount + stock.Where(feed => feed.Item == item).Sum(feed => (long)feed.Count) <= player.package.GetItemCount(item))
                {
                    feeder = FindStockFeed(head, rate, planned, approach, reach);
                    if (feeder != null)
                        stock.Add(new StockFeeder { Storage = feeder[0], Item = item, Count = (int)amount });
                }
                // A fully supplied incumbent already bounds the number of repeat trips.
                // One-time deliveries below can still beat it even when a shuttle cannot.
                if (!continuous && feeder == null && storage != null &&
                    LayoutPlacementScore.MayAddRelay(avoidable,maximumRecurring) &&
                    (localStudyLot || maximumRecurring == int.MaxValue || stock.Count(f => f.Refill) < maximumRecurring) &&
                    outlets.Any(source => source.ItemId == item && (localStudyLot || !HeldForStudy(source)) &&
                        source.CanRelay(planet.factory,amount,rate,PickupLoad(source.EntityId))))
                {
                    BuildPreview[] transfer = localStudyLot ? FindStudyStockFeed(head, rate, planned, approach, reach) :
                        FindStockFeed(head, rate, planned, approach, reach);
                    ItemProto material = LDB.items.Select(item);
                    var route = new RelayRoute { Study=localStudyLot };
                    if (transfer != null && material != null)
                        foreach (var step in SurveyRelay(item, rate, amount, usedOutlets, stock, approach, transfer[0].lpos, route, sliced))
                            yield return step;
                    if (route.Source != null)
                    {
                        double travel = 2 * route.Metres / Math.Max(1, player.mecha.walkSpeed);
                        int count = ProductionSimulation.RelayBatch(rate, travel, recipe.ItemCounts[ingredient], amount, material.StackSize);
                        bool bounded = localStudyLot || route.Source.Finite;
                        bool moreTrips = !bounded || amount > count;
                        if (count > 0 && (!moreTrips || stock.Count(f => f.Refill) < maximumRecurring))
                        {
                            feeder = transfer;
                            stock.Add(new StockFeeder { Storage = transfer[0], Item = item, Count = count, PerMinute = rate,
                                Upstream = route.Source, Refill = moreTrips, PlannedInput = amount, DeliveryLimit = bounded ? (long?)amount : null,
                                // The opening shipment stays small. Later trips may fill the bag.
                                RefillBatch = moreTrips && !localStudyLot && (AutomationActor.IsCompanion ||
                                    StudyCargo.Parcel(material)>material.StackSize) ?
                                    (int)Math.Max(count,Math.Min(amount,StudyCargo.Parcel(material))) : 0,
                                DeliveryMinutes = bounded ? travel / 60 * Math.Ceiling(amount / (double)count) : 0 });
                        }
                    }
                }
                if (!continuous && feeder == null && packed.Contains(item) && PackedCapacity(item, amount) >= rate)
                {
                    int held = player.package.GetItemCount(item);
                    int already = stock.Where(feed => feed.Item == item).Sum(feed => feed.Count);
                    bool renewable;
                    if (!externalRoutes.TryGetValue(item, out renewable))
                        externalRoutes.Add(item, renewable = RemoteProcurement.CanGet(planet.factory, item));
                    // SupplyChainPlan credits physical reserves as well as
                    // carried stock. Only a finite, fully funded shipment can
                    // use those reserves after the automatic routes failed.
                        bool split=false;
                        bool warehouse = sliced && !renewable && amount > held - already &&
                            CanSupplyShipment(stock, item, amount, out split);
                    int carrying = warehouse ? checked((int)amount + already) :
                        renewable ? held + RemoteProcurement.CargoRoom(player, item, packed.Count + 1) : held;
                    long capacity = (long)storage.prefabDesc.storageRow * storage.prefabDesc.storageCol * LDB.items.Select(item).StackSize;
                    int count = ExpeditionSimulation.DepotBatch(Math.Max(0, amount - already), capacity, Math.Max(0, carrying - already),
                        recipe.ItemCounts[ingredient]);
                    if (count > 0 && (renewable || count >= amount - already))
                    {
                        feeder = warehouse ? FindStudyStockFeed(head, rate, planned, approach, reach) :
                            FindStockFeed(head, rate, planned, approach, reach);
                        if (feeder != null)
                                stock.Add(new StockFeeder { Storage = feeder[0], Item = item, Count = count,
                                    PerMinute = rate, Refill = renewable, SplitDelivery=split });
                    }
                }
                if (feeder == null)
                {
                    missingItems.Add(item);
                    continue;
                }
                if (stock.Count > shipments && (hasSource || extract || stock[shipments].Upstream != null)) avoidable++;
                if (feeder[0].desc.veinMiner || feeder[0].desc.oilMiner)
                {
                    foreach (int id in feeder[0].parameters)
                        used.Add(id);
                }
                else if (feeder[0].inputObjId != 0)
                    usedOutlets.Add(feeder[0].inputObjId);
                planned.AddRange(feeder);
                supply.AddRange(feeder);
                fed++;
            }
            // Required inputs can only lose clearance as more belts are
            // installed. Check their last two tiles before any long A* search.
            bool mandatory=result.RequireAll && distant && continuous && sliced;
            if (JointRouting && (mandatory || YellowSources!=null && distant)) DistantAttempts++;
            if(mandatory && unrouted.Count>1 && missingItems.Count==0)
            {
                var entrances=new BeltRouting.HeightGoals[unrouted.Count];
                var supplyChecks=new Func<bool>[unrouted.Count];
                for(int n=0;n<unrouted.Count;n++)
                {
                    yield return 0;
                    var lane=unrouted[n];
                    var inlet=lane.Item1;
                    var grid=new Grid(planet,inlet.lpos,inlet.output.lpos-inlet.lpos,true,LinkExtent);
                    if(grid.Cell(inlet.output.lpos).X<=0) continue;
                    var free=new Dictionary<BeltRouting.Cell,bool>();
                    Func<BeltRouting.Cell,bool> open=c=>IsOpen(c,grid,free,planned,inlet.lpos,float.PositiveInfinity);
                    entrances[n]=InletApproach(grid,inlet,planned,open);
                    // Miners and pumps may start a line without an existing output.
                    supplyChecks[n]=()=>lane.Item4 || DistantPorts(grid,inlet.parameters[0],lane.Item2,
                        lane.Item3,usedOutlets,stock,open,true).Count>0;
                }
                var order=BeltRouting.RequiredInlets(entrances,n=>{
                    if (entrances[n]==null) NoMouth++; else NoPort++;
                    missingItems.Add(unrouted[n].Item1.parameters[0]);
                },
                    n=>supplyChecks[n]());
                unrouted=order.Select(n=>unrouted[n]).ToList();
            }
            foreach (var lane in unrouted)
            {
                if(mandatory && missingItems.Count>0) break;
                int item = lane.Item1.parameters[0];
                if (sliced) yield return 0;
                var routed = new RoutedFeed();
                foreach (int step in DistantFeed(lane.Item1, item, lane.Item2, lane.Item3, planned, usedOutlets, stock,
                    lane.Item4 ? used : null, routed))
                    if (sliced) yield return step;
                var feeder = routed.Parts;
                if (feeder == null) { missingItems.Add(item); continue; }
                if (result.OpeningFeeds!=null && (feeder.Length>64 || !ConstructionWorksite.CanBuild(approach,feeder,reach)))
                {
                    int cells=feeder.Count(p=>p.desc.isBelt);
                    result.OpeningFeeds.Add(new OpeningFeed {Item=item,Cells=cells,Rate=lane.Item2,
                        Head=lane.Item1,Parts=feeder});
                    if (cells>LongestFeed) { missingItems.Add(item); break; }
                }
                result.BeltHeight = Math.Max(result.BeltHeight, routed.Height);
                result.Extended = true;
                if (feeder[0].desc.veinMiner || feeder[0].desc.oilMiner) used.UnionWith(feeder[0].parameters);
                else if (feeder[0].inputObjId > 0) usedOutlets.Add(feeder[0].inputObjId);
                planned.AddRange(feeder);
                supply.AddRange(feeder);
                fed++;
            }
            result.Fed=fed;
            result.Total=total;
            result.AvoidableTransfers=avoidable;
            result.Stock=stock;
            result.Missing=missingItems;
            result.Parts=supply.ToArray();
        }

        private BuildPreview[] FeedFromOtherEnd(BuildPreview head, BuildPreview[] machines, int item, double rate, long amount,
            List<BuildPreview> occupied, HashSet<int> used, List<StockFeeder> stock, Vector3 stand, float reach)
        {
            var lane = new List<BuildPreview>();
            for (var part = head; part != null; part = part.output)
            {
                if (!part.desc.isBelt || part.input != null || part.inputObjId != 0 || part.outputObjId != 0) return null;
                lane.Add(part);
            }
            if (lane.Count < 2) return null;
            var end = lane[lane.Count - 1];
            var probe = Preview(end.item, end.lpos, end.lrot);
            probe.output = lane[lane.Count - 2];
            var feed = FindOutletFeed(probe, item, rate, amount, occupied, used, stock, stand, reach);
            if (feed == null || feed.Length > 2)
            {
                var fromBox = FindBoxFeed(probe, item, rate, occupied, used, stand, reach);
                if (fromBox != null && (feed == null || fromBox.Length < feed.Length)) feed = fromBox;
            }
            if (feed == null) return null;
            // The sorter remains on the same physical tile. Its longitudinal pickup offset
            // changes sign because cargo now moves the opposite way through that tile.
            foreach (var arm in machines.Where(p => p.desc.isInserter && lane.Contains(p.input))) arm.inputOffset = -arm.inputOffset;
            end.parameters = head.parameters;
            end.paramCount = head.paramCount;
            head.parameters = new int[0];
            head.paramCount = 0;
            for (int i = 0; i < lane.Count; i++)
            {
                var belt = lane[i];
                belt.output = i == 0 ? null : lane[i - 1];
                belt.outputToSlot = i == 0 ? 0 : 1;
                belt.lrot = Quaternion.AngleAxis(180, belt.lpos.normalized) * belt.lrot;
                belt.lrot2 = belt.lrot;
            }
            feed[feed.Length - 1].output = end;
            return feed;
        }

        internal IEnumerable<int> PlateLink(BuildPreview[] lane,double rate,RoutedFeed result)
        {
            var depot=MallStock.PlanProductDepot(planet,lane,1104,rate,storage,inserters);
            if (depot==null) yield break;
            yield return 0;
            var end=lane.Concat(depot).ToList();
            if (!LandingGround.Fits(planet.factory,end.ToArray())) yield break;
            DistantAttempts++;
            foreach(int step in DistantFeed(lane[0],1104,rate,0,end,new HashSet<int>(),new List<StockFeeder>(),null,result))
                yield return step;
            if (result.Parts!=null) result.Parts=result.Parts.Concat(end).ToArray();
        }

        private IEnumerable<int> DistantFeed(BuildPreview head, int item, double rate, long amount,
            List<BuildPreview> occupied, HashSet<int> used, List<StockFeeder> stock, HashSet<int> deposits, RoutedFeed result)
        {
            var grid = new Grid(planet, head.lpos, head.output.lpos - head.lpos, true, LinkExtent);
            if (grid.Cell(head.output.lpos).X <= 0) yield break;
            var free = new Dictionary<BeltRouting.Cell, bool>();
            var area=new PlanArea(occupied);
            Func<BeltRouting.Cell, bool> open = cell => IsOpen(cell, grid, free, occupied, head.lpos, float.PositiveInfinity,area:area);
            var goals = InletApproach(grid, head, occupied, open);
            if (goals == null) { NoMouth++; yield break; }
            // All orientations of the junction must honour the same
            // reservation. A failed path is a site miss, not a new supplier.
            if (item==1303 && ExtendedRouting && ProcessorTails!=null && ProcessorTails.Count>0)
            {
                var fresh=DistantPorts(grid,item,rate,amount,used,stock,open,false,ProcessorTails);
                foreach (var step in ConnectOverGround(grid,head,occupied,fresh,open,goals,result)) yield return step;
                if (result.Parts!=null || DistantAttempts<=3)
                    Debug.Log("DSP Layout Planner site search: processor inlet tick="+GameMain.gameTick+
                        " ports="+fresh.Count+" dedicated="+(result.Parts!=null)+
                        " tail="+(result.Parts==null ? 0 : result.Parts[0].inputObjId));
                if (result.Parts!=null) Linked++;
                else if (fresh.Count==0) NoPort++;
                else NoPath++;
                yield break;
            }
            var ports=DistantPorts(grid,item,rate,amount,used,stock,open,false);
            foreach (var step in ConnectOverGround(grid, head, occupied, ports, open, goals, result)) yield return step;
            if (result.Parts!=null) Linked++;
            else if (ports.Count==0) NoPort++;
            else
            {
                NoPath++;
                if (ExtendedRouting && NoPath<=6)
                    Debug.Log("DSP Layout Planner site search: junction route tick="+GameMain.gameTick+
                        " item="+item+" ports="+ports.Count+" nearest="+ports.Keys.Min(k=>goals.Estimate(k.Key)));
            }
            if (result.Parts != null || deposits == null) yield break;
            yield return 0;
            foreach (var step in ConnectExtraction(grid, head, item, rate, amount, occupied, deposits, open, goals, result))
                yield return step;
        }

        internal static bool PurpleTail(int item)
        {
            return item==1106 || item==1123 || item==1124 || item==1113 || item==1115 || item==1303 || item==1402;
        }
        internal static bool TurnMatrixTail(int item,bool selfFed,bool finite)
        {
            return selfFed && !finite && (item==1303 || item==1304 || item==1305 || item==1209 || item==1204 || item==1123);
        }
        internal HashSet<int> ProcessorTails;
        internal static bool ChipSource(int item,int entity,HashSet<int> reserved,bool recurring,bool finite,double draw)
        {
            return item!=1303 || reserved==null || reserved.Count==0 ||
                reserved.Contains(entity) && recurring && !finite && draw==0;
        }
        private Dictionary<KeyValuePair<BeltRouting.Cell,int>,Func<BuildPreview[],BuildPreview[]>> DistantPorts(
            Grid grid,int item,double rate,long amount,HashSet<int> used,List<StockFeeder> stock,
            Func<BeltRouting.Cell,bool> open,bool firstOnly,HashSet<int> only=null)
        {
            var factory = planet.factory;
            var ports = new Dictionary<KeyValuePair<BeltRouting.Cell, int>, Func<BuildPreview[], BuildPreview[]>>(BeltRouting.PortKeys);
            if (item==1303 && ExtendedRouting && ProcessorTails!=null && ProcessorTails.Count>0)
                only=ProcessorTails;
            foreach (var source in outlets.Where(o => CanConnect(o, item, rate, amount, used, stock)))
            {
                Vector3 forward;
                if (only!=null && (!only.Contains(source.EntityId) || !source.SelfFed || source.Finite ||
                    !FactoryStock.MatrixPart(factory,source.EntityId) || FactoryStock.PickupLoad(factory,source.EntityId)>0 ||
                    !source.HasCargo(factory))) continue;
                if (!source.TryGetOpenDirection(factory, out forward)) { closedTail++; continue; }
                var tile = grid.Cell(source.Position);
                if (!grid.Contains(tile)) { outsideGrid++; continue; }
                if(source.SharedEnd!=null && source.Position.magnitude>planet.realRadius+.5f)
                {
                    // Leave a high tail level. Descend only on new, straight
                    // cells before handing off to the usual ground search.
                    int levels=BeltLevels(),height=Mathf.RoundToInt((source.Position.magnitude-grid.World(tile).magnitude)/BeltFloor);
                    int rise=height*LearnedPatterns.RampSteps;
                    if(height<=0 || height>levels || (Above(grid.World(tile),rise)-source.Position).sqrMagnitude>.04f) continue;
                    int straight=grid.Heading(tile,forward);
                    var clear=FreeAtHeight(grid,open,new List<BuildPreview>(),levels);
                    foreach(int turn in new[]{0,1,3,5,7})
                    {
                        int dir=(straight+turn)&3,extra=turn>3 ? 1 : 0;
                        var lead=new BeltRouting.HeightRoute {Cells=new BeltRouting.Cell[rise+3+extra],Rise=new int[rise+3+extra]};
                        var cursor=tile;
                        int i=0;
                        for(;i<lead.Cells.Length;i++)
                        {
                            var cell=Grid.Step(cursor,i<extra ? straight : dir);
                            int h=Math.Min(rise,Math.Max(0,rise+1+extra-i));
                            if(!grid.Neighbors(cursor,cell) || !clear(cell,h)) break;
                            lead.Cells[i]=cursor=cell; lead.Rise[i]=h;
                        }
                        var start=Grid.Step(cursor,dir);
                        var belt=LDB.items.Select(2001);
                        if(i!=lead.Cells.Length || !grid.Neighbors(cursor,start) || !open(start) ||
                            MakeProfile(belt,null,grid,lead)==null) continue;
                        ports[new KeyValuePair<BeltRouting.Cell,int>(start,dir)]=belts=>{
                            belts[0].inputObjId=0;
                            var prefix=MakeProfile(belt,belts[0],grid,lead);
                            prefix[0].inputObjId=source.EntityId;
                            prefix[0].inputFromSlot=0;
                            return prefix.Concat(belts).ToArray();
                        };
                        if(firstOnly) return ports;
                    }
                    continue;
                }
                if ((grid.World(tile) - source.Position).sqrMagnitude > 0.25f) { offGrid++; continue; }
                int heading = grid.Heading(tile, forward);
                var first = Grid.Step(tile, heading);
                Func<BuildPreview[],BuildPreview[]> attach=belts=>
                {
                    belts[0].inputObjId=source.EntityId;
                    belts[0].inputFromSlot=0;
                    return belts;
                };
                if (source.SharedEnd!=null || only!=null || NewExtractor || oilTail && item==1114 || CanTurnProcess(source))
                {
                    // A straight start can be open for two cells but enclosed
                    // beyond them. Also price either level turn at the tail.
                    foreach (int side in new[]{(heading+1)&3,(heading+3)&3})
                    {
                        var start=Grid.Step(tile,side);
                        var next=Grid.Step(start,side);
                        if (grid.Neighbors(tile,start) && open(start) && grid.Neighbors(start,next) && open(next) &&
                            Math.Abs(Maths.SphericalSlopeRatio(source.Position,grid.World(start)))<=.1f)
                            ports[new KeyValuePair<BeltRouting.Cell,int>(start,side)]=attach;
                        next=Grid.Step(first,side);
                        if (grid.Neighbors(tile,first) && open(first) && grid.Neighbors(first,next) && open(next) &&
                            Math.Abs(Maths.SphericalSlopeRatio(source.Position,grid.World(first)))<=.1f)
                            ports[new KeyValuePair<BeltRouting.Cell,int>(first,side)]=attach;
                    }
                }
                if (!grid.Neighbors(tile, first) || !open(first) ||
                    Math.Abs(Maths.SphericalSlopeRatio(source.Position, grid.World(first))) > 0.1f)
                {
                    blockedFirst++;
                    // A paid, open discharge can turn at the last
                    // tile. Require a level, straight lead-out and leave
                    // occupied lanes and existing sorter pickups untouched.
                    bool station=(GravityRouting || AutomationActor.IsCompanion && RemoteIndustry.Current!=null &&
                        RemoteIndustry.Current.Scaling && (item==1003 || item==1004)) &&
                        (item==1120 || item==1121 || item==1003 || item==1004) &&
                        FactoryStock.Generation(factory,source.EntityId)>0 &&
                        FactoryStock.Freight(factory).IdleDischarge(source.EntityId,item);
                    if (station || source.SharedEnd!=null || oilTail && item==1114 && source.SelfFed && !source.Finite && source.HasCargo(factory) ||
                        ExtendedRouting && TurnMatrixTail(item,source.SelfFed,source.Finite) &&
                        FactoryStock.Generation(factory,source.EntityId)>0 &&
                        FactoryStock.MatrixPart(factory,source.EntityId) &&
                        PickupLoad(source.EntityId)==0 && source.HasCargo(factory))
                    {
                        foreach (int side in new[]{(heading+1)&3,(heading+3)&3})
                        {
                            var start=Grid.Step(tile,side);
                            var next=Grid.Step(start,side);
                            if (!grid.Neighbors(tile,start) || !open(start) ||
                                !grid.Neighbors(start,next) || !open(next) ||
                                Math.Abs(Maths.SphericalSlopeRatio(source.Position,grid.World(start)))>.1f) continue;
                            ports[new KeyValuePair<BeltRouting.Cell,int>(start,side)]=attach;
                            if (firstOnly) return ports;
                        }
                    }
                    continue;
                }
                // Leave the existing output straight. If a later building
                // blocked tile two, allow a level bend on the new first tile.
                // The complete curve still goes through native clearance.
                if (JointRouting)
                {
                    var second=Grid.Step(first,heading);
                    if (!grid.Neighbors(first,second) || !open(second))
                    {
                        blockedSecond++;
                        foreach (int side in new[]{(heading+1)&3,(heading+3)&3})
                        {
                            var next=Grid.Step(first,side);
                            if (!grid.Neighbors(first,next) || !open(next)) continue;
                            ports[new KeyValuePair<BeltRouting.Cell,int>(first,side)]=attach;
                            if (firstOnly) return ports;
                        }
                        continue;
                    }
                }
                ports[new KeyValuePair<BeltRouting.Cell,int>(first,heading)]=attach;
                if (firstOnly) return ports;
            }
            if (only!=null || NewExtractor) return ports;
            foreach (var pair in boxFeeds.Where(p => p.Key.Item == item && p.Value + 0.0001 >= rate && !used.Contains(p.Key.Entity)))
            {
                var box = pair.Key;
                if (box.Find(factory) == null) continue;
                examinedBoxes.Add(box.Entity);
                var entity = factory.entityPool[box.Entity];
                if (!grid.Contains(grid.Cell(entity.pos))) continue;
                var shape = Preview(LDB.items.Select(entity.protoId), entity.pos, entity.rot);
                var poses = shape.desc.slotPoses;
                for (int i = 0; i < poses.Length; i++)
                {
                    int slot = i;
                    if (!box.FreePort(factory, slot)) continue;
                    var socket = entity.pos + entity.rot * poses[slot].position;
                    foreach (var port in BoxFeedPort.Candidates(grid, socket, entity.rot * poses[slot].forward,
                        GravityRouting ? planet : null,entity.pos))
                    {
                        var key = new KeyValuePair<BeltRouting.Cell, int>(port.Tile, port.Heading);
                        if (ports.ContainsKey(key) || !OutsideFacility(grid.World(port.Tile), shape) || !open(port.Tile)) continue;
                        var sorter = (cubeLink || item==1109 && sharedRates.ContainsKey(box.Entity) ? ExportSorter(box, port.Span, LinkArm(port.Span,rate)) : null) ?? ExportSorter(box, port.Span, rate);
                        if (sorter==null) continue;
                        Func<BuildPreview[],BuildPreview[]> export=belts=>new[] {
                            BoxFeedPort.Export(box.Entity,slot,socket,port.Span,sorter,item,belts[0]) }.Concat(belts).ToArray();
                        ports.Add(key,export);
                        if(firstOnly && ports.Count>0) return ports;
                    }
                }
            }
            return ports;
        }

        internal bool StudyReceiverInputs;
        internal bool DedicatedCargo;
        private bool CanSupplyShipment(List<StockFeeder> stock, int item, long amount,out bool split)
        {
            split=false;
            if (storage == null || amount > int.MaxValue ||
                amount > (long)storage.prefabDesc.storageRow * storage.prefabDesc.storageCol * LDB.items.Select(item).StackSize) return false;
            var bill = new Dictionary<int,int>{{item,(int)amount}};
            foreach (var other in stock)
            {
                if (other.Upstream != null || other.Refill) continue;
                int assigned;
                bill.TryGetValue(other.Item,out assigned);
                if (other.Count > int.MaxValue - assigned) return false;
                bill[other.Item] = assigned + other.Count;
            }
            if(StudyCargo.Fits(player,bill,true,StudyReceiverInputs)) return true;
            // One cargo bay, several deliveries. Only quote a finite, fully
            // paid research batch with dedicated receiving storage.
            if(!AutomationActor.IsCompanion) return false;
            foreach(var part in bill)
            {
                int held=player.package.GetItemCount(part.Key);
                if(held + (long)MallStock.CollectableCount(player.factory,part.Key) < part.Value) return false;
                if(held==0 && ReactorFuel.Room(player.package,LDB.items.Select(part.Key))<=0 &&
                    !CompanionLocker.AvailableForTrip(player)) return false;
            }
            split=true;
            return true;
        }

        private BuildPreview[] FindStudyStockFeed(BuildPreview head, double rate, List<BuildPreview> occupied, Vector3 approach, float reach)
        {
            if (storage == null || !inserters.Any(s => LayoutPlanner.SorterPerMinute(s, 1) + 0.0001 >= rate)) return null;
            var direct = FindStockFeed(head, rate, occupied, approach, reach);
            if (direct != null) return direct;
            // Move the pickup end away from a wide machine, paying for every additional tile.
            var grid = new Grid(planet, head.lpos, head.output.lpos - head.lpos);
            var free = new Dictionary<BeltRouting.Cell, bool>();
            var route = new List<BeltRouting.Cell>();
            int limit = occupied.Count(p => p.desc.isStorage) >= 3 ? 12 : 4;
            for (int length = 1; length <= limit; length++)
            {
                var cell = new BeltRouting.Cell(-length, 0);
                if (!IsOpen(cell, grid, free, occupied, approach, reach)) break;
                route.Insert(0, cell);
                var belts = MakeBelt(head.item, head, route.ToArray(), grid);
                belts[0].parameters = new[] { head.parameters[0] };
                belts[0].paramCount = 1;
                var feeder = FindStockFeed(belts[0], rate, occupied.Concat(belts).ToList(), approach, reach);
                if (feeder != null) return feeder.Concat(belts).ToArray();
            }
            return null;
        }

        private BuildPreview[] FindStockFeed(BuildPreview head, double rate, List<BuildPreview> occupied, Vector3 approach, float reach)
        {
            var grid = new Grid(planet, head.lpos, head.output.lpos - head.lpos);
            PrefabDesc desc = storage.prefabDesc;
            Vector3 east = (head.output.lpos - head.lpos).normalized;
            for (int row = 2; row <= 6; row++)
                foreach (int side in new[] { -1, 1 })
                    for (int x = -2; x <= 2; x++)
                    {
                        var cell = new BeltRouting.Cell(x, side * row);
                        if (!grid.Contains(cell))
                            continue;
                        Vector3 position = grid.World(cell);
                        if ((position - approach).sqrMagnitude > reach * reach || !Dry(position))
                            continue;
                        for (int yaw = 0; yaw < 360; yaw += 90)
                        {
                            Quaternion rotation = Maths.SphericalRotation(position, yaw);
                            if (!FreeForFacility(position, rotation, desc, occupied))
                                continue;
                            for (int slot = 0; slot < desc.slotPoses.Length; slot++)
                            {
                                Pose port = desc.slotPoses[slot];
                                Vector3 start = position + rotation * port.position;
                                Vector3 delta = head.lpos - start;
                                Vector3 heading = Vector3.ProjectOnPlane(delta, head.lpos.normalized).normalized;
                                if (Math.Abs(Vector3.Dot(heading, east)) > 0.15f || Vector3.Dot(heading, rotation * port.forward) < 0.9f ||
                                    delta.magnitude < 0.93f || delta.magnitude > 3.15f || !Dry(start))
                                    continue;
                                int distance = Math.Max(1, Mathf.RoundToInt(delta.magnitude + 0.3f));
                                ItemProto sorter = inserters.FirstOrDefault(item => LayoutPlanner.SorterPerMinute(item, distance) >= rate);
                                if (sorter == null)
                                    continue;
                                BuildPreview input = Preview(storage, position, rotation);
                                Quaternion toward = Quaternion.LookRotation(heading, head.lpos.normalized);
                                BuildPreview link = Preview(sorter, start, toward);
                                link.lpos2 = head.lpos;
                                link.inputFromSlot = slot;
                                link.inputToSlot = 1;
                                link.outputToSlot = -1;
                                link.input = input;
                                link.output = head;
                                link.filterId = head.parameters[0];
                                link.parameters = new[] { distance };
                                link.paramCount = 1;
                                return new[] { input, link };
                            }
                        }
                    }
            return null;
        }

        // Merge locally separated D2 at the owned demand station. The existing
        // output sorter and the r104 connection remain in service throughout.
        internal static bool OpenReturn(PlanetFactory f,StationComponent dock,int port)
        {
            var owner=RemoteIndustry.Current;
            if (owner==null || !owner.Owns(f.planet,dock) || dock.slots==null ||
                port<0 || port>=dock.slots.Length || dock.slots[port].beltId!=0 ||
                !FreightNetwork.StandingDemand(dock,1121) || StationFeed.HasActive(dock,1121) ||
                !FreightNetwork.HasOutlet(dock,1121)) return false;
            bool send; int other,slot;
            f.ReadObjectConn(dock.entityId,port,out send,out other,out slot);
            return other==0;
        }

        // Test the actual ILS inlet and bridge before committing the collider.
        // Two open tiles at the output do not guarantee a way back to the hub.
        private bool CanReturn(BuildPreview tail,BuildPreview prev,List<BuildPreview> occupied)
        {
            var owner=RemoteIndustry.Current;
            if (owner==null) return false;
            var dock=owner.Standing(planet,1121).FirstOrDefault(h=>FreightNetwork.HasOutlet(h,1121));
            if (dock==null) return false;
            var grid=new Grid(planet,tail.lpos,tail.lpos-prev.lpos,true,LinkExtent);
            var ground=new Dictionary<BeltRouting.Cell,bool>();
            Func<BeltRouting.Cell,bool> free=cell=>IsOpen(cell,grid,ground,occupied,tail.lpos,float.PositiveInfinity);
            var first=new BeltRouting.Cell(1,0);
            if (!free(first) || Math.Abs(Maths.SphericalSlopeRatio(tail.lpos,grid.World(first)))>.1f) return false;
            var starts=new List<KeyValuePair<BeltRouting.Cell,int>>();
            foreach (int direction in new[]{0,1,3})
            {
                var next=Grid.Step(first,direction);
                if (grid.Neighbors(first,next) && free(next))
                {
                    starts.Add(new KeyValuePair<BeltRouting.Cell,int>(first,direction));
                    if (direction==0) break;
                }
            }
            return starts.Count!=0 && ReturnPath(dock,tail.item,grid,occupied,ground,free,starts,0,tail)!=null;
        }

        internal AutoBuilder ReturnDeuterium(SurfaceOutlet source,StationComponent dock,SurfaceOutlet[] known)
        {
            var f=planet.factory;
            Vector3 forward;
            if (source==null || source.ItemId!=1121 || !source.SelfFed || source.Finite ||
                !FactoryStock.Available(f,source) || FactoryStock.PickupLoad(f,source.EntityId)>0 ||
                FactoryStock.Generation(f,source.EntityId)<=0 || !source.TryGetOpenDirection(f,out forward)) return null;
            var belt=LDB.items.Select(source.BeltItem);
            if (belt==null || !GameMain.history.ItemUnlocked(belt.ID)) return null;
            JointRouting=GravityRouting=ExtendedRouting=true;
            var grid=new Grid(planet,source.Position,forward,true,LinkExtent);
            var occupied=new List<BuildPreview>();
            var ground=new Dictionary<BeltRouting.Cell,bool>();
            Func<BeltRouting.Cell,bool> free=cell=>IsOpen(cell,grid,ground,occupied,source.Position,float.PositiveInfinity);
            var ports=DistantPorts(grid,1121,1,1,new HashSet<int>(),new List<StockFeeder>(),free,false);
            if (ports.Count==0) return null;
            var path=ReturnPath(dock,belt,grid,occupied,ground,free,ports.Keys,source.EntityId,null);
            if (path==null) return null;
            Debug.Log("DSP Layout Planner site search: conversion belt tick="+GameMain.gameTick+
                " source="+source.EntityId+" gid="+dock.gid+" port="+path.Last().outputToSlot+" tiles="+path.Length);
            return new AutoBuilder(path,source.Position,"중수소 생산 벨트 · 수입 기지 연결",known,1,beltSource:source)
                { ReturnStation=dock,ReturnTail=path.Last() };
        }

        private BuildPreview[] ReturnPath(StationComponent dock,ItemProto belt,Grid grid,List<BuildPreview> occupied,
            Dictionary<BeltRouting.Cell,bool> ground,Func<BeltRouting.Cell,bool> free,
            IEnumerable<KeyValuePair<BeltRouting.Cell,int>> starts,int entity,BuildPreview pending)
        {
            var quote=new LinkQuote();
            foreach(int step in ReturnSteps(dock,belt,grid,occupied,ground,free,starts,entity,pending,quote)) { }
            return quote.Path;
        }

        private IEnumerable<int> ReturnSteps(StationComponent dock,ItemProto belt,Grid grid,List<BuildPreview> occupied,
            Dictionary<BeltRouting.Cell,bool> ground,Func<BeltRouting.Cell,bool> free,
            IEnumerable<KeyValuePair<BeltRouting.Cell,int>> starts,int entity,BuildPreview pending,LinkQuote quote)
        {
            var f=planet.factory;
            var site=quote.Site==null ? null : quote.Site.FirstOrDefault(p=>p!=null && p.desc!=null && p.desc.isStation);
            if(site==null && dock==null) yield break;
            var hub=site==null ? f.entityPool[dock.entityId] :
                new EntityData {pos=site.lpos,rot=site.lrot,protoId=(short)site.item.ID};
            var poses=LDB.items.Select(hub.protoId).prefabDesc.portPoses;
            if (poses==null) yield break;
            var goals=site==null ? new Dictionary<KeyValuePair<BeltRouting.Cell,int>,int>(BeltRouting.PortKeys) :
                new Dictionary<KeyValuePair<BeltRouting.Cell,int>,int>(quote.Inlets,BeltRouting.PortKeys);
            for (int i=0;site==null && i<poses.Length;i++)
            {
                if (localDestination==null ? !OpenReturn(f,dock,i) :
                    localDestination!=dock || !LocalInputFree(f,dock,i)) continue;
                BeltRouting.Cell tile; int direction;
                if (!grid.TryPort(hub.pos+hub.rot*poses[i].position,hub.rot*poses[i].forward,out tile,out direction) ||
                    !GroundBeltClear(grid.World(tile),hub.id)) continue;
                ground[tile]=true;
                goals[new KeyValuePair<BeltRouting.Cell,int>(tile,direction^2)]=i;
            }
            // Search all free inlets together. A failed sweep invalidates
            // only that port. Never authorize a prebuild by distance alone.
            var bridge=new BeltRouting.BridgeSearch { Ramp=RealRamp(grid) };
            int levels=BeltLevels();
            var clear=FreeAtHeight(grid,free,occupied,levels);
            for (int attempt=0;attempt<(site!=null || localDestination!=null ? 12 : 4) && goals.Count>0;attempt++)
            {
                var profile=new BeltRouting.HeightRoute();
                var targets=new BeltRouting.HeightGoals(goals.Keys);
                if(attempt>0) yield return 1;
                if(levels!=BeltLevels()) clear=FreeAtHeight(grid,free,occupied,levels=BeltLevels());
                foreach (int step in bridge.Steps(starts,targets,
                    clear,grid.Neighbors,levels,
                    LearnedPatterns.RampSteps,24000,profile)) yield return 1;
                if (profile.Cells==null)
                    foreach (int step in FindProfile(grid,occupied,free,starts,targets,
                        site!=null || localDestination!=null ? 64000 : 18000,profile)) yield return 1;
                var route=profile.Cells;
                if (route==null || route.Length<2) break;
                var end=route.Last();
                var before=route[route.Length-2];
                var key=new KeyValuePair<BeltRouting.Cell,int>(end,BeltRouting.Heading(end.X-before.X,end.Y-before.Y));
                int port;
                if (!goals.TryGetValue(key,out port)) break;
                goals.Remove(key);
                if(quote.Stats!=null) quote.Stats.Routes++;
                var link=MakeProfile(belt,null,grid,profile);
                if (link==null) continue;
                link[0].inputObjId=entity;
                link[0].inputFromSlot=0;
                var tail=link.Last();
                tail.outputObjId=hub.id;
                if(site!=null) tail.output=site;
                tail.outputToSlot=port;
                tail.lrot=tail.lrot2=Quaternion.LookRotation(Vector3.ProjectOnPlane(
                    tail.lpos-link[link.Length-2].lpos,tail.lpos.normalized),tail.lpos.normalized);
                if (pending==null)
                {
                    if (localExports!=null)
                    {
                        var keyStart=new KeyValuePair<BeltRouting.Cell,int>(route[0],BeltRouting.Heading(
                            route[1].X-route[0].X,route[1].Y-route[0].Y));
                        Func<BuildPreview[],BuildPreview[]> attach;
                        if (!localExports.TryGetValue(keyStart,out attach)) continue;
                        link=attach(link);
                    }
                    if (LandingGround.Fits(f,site==null ? link : quote.Site.Concat(link).ToArray()))
                    { quote.Path=link; yield break; }
                    if(quote.Stats!=null) quote.Stats.Fits++;
                    continue;
                }
                pending.output=link[0];
                try
                {
                    if (LandingGround.Fits(f,occupied.Concat(link).ToArray())) { quote.Path=link; yield break; }
                }
                finally { pending.output=null; }
            }
        }

        internal AutoBuilder PlanBoxInlet(MallStock.Box box, SurfaceOutlet outlet, double rate, SurfaceOutlet[] sources)
        {
            var factory = planet.factory;
            Vector3 forward;
            if (box.Find(factory) == null || !outlet.TryGetOpenDirection(factory, out forward)) return null;
            var entity = factory.entityPool[box.Entity];
            float reach = player.mecha.buildArea - 2;
            Vector3 stand; float walked;
            Vector3 center = (outlet.Position + entity.pos).normalized * planet.realRadius;
            if (!SurfaceGround.Map(planet, player.position).TryApproach(center, 5f, out stand, out walked,
                p => (p - entity.pos).magnitude <= reach - 3 && (p - outlet.Position).magnitude <= reach - 1)) return null;
            var link = BoxInlet(box, outlet.Position, forward, LDB.items.Select(outlet.BeltItem), rate, outlet.PerMinute,
                stand, reach, new BuildPreview[0]);
            if (link == null) return null;
            link[0].inputObjId = outlet.EntityId;
            long watts; int cost;
            var power = new SurfacePower(planet, GameMain.history).Plan(link, entity.pos, stand, reach, out watts, out cost);
            var arm = link[link.Length - 1];
            double expected = Math.Min(outlet.PerMinute, LayoutPlanner.SorterPerMinute(arm.item, arm.parameters[0]));
            return power == null ? null : new AutoBuilder(power.Concat(link).ToArray(), stand,
                LayoutPlanner.ItemName(box.Item) + " 기존 보관함 추가 입고", sources, 1, beltSource: outlet, stockItem: box.Item,
                stockRate: rate > 0 ? rate : expected, destination: box);
        }

        internal BuildPreview[] ConnectPlannedOutput(MallStock.Box box, BuildPreview[] production, double rate, Vector3 stand, float reach,
            out double connected,BuildPreview[] reserved=null)
        {
            connected = 0;
            var tail = production.FirstOrDefault(p => p.desc.isBelt && p.output == null && p.paramCount > 0 && p.parameters[0] == box.Item);
            if (tail == null) return null;
            var previous = production.FirstOrDefault(p => p.desc.isBelt && p.output == tail);
            if (previous == null) return null;
            var link = BoxInlet(box, tail.lpos, (tail.lpos - previous.lpos).normalized, tail.item, 0, rate, stand, reach,
                reserved==null ? production : production.Concat(reserved).ToArray());
            if (link == null) return null;
            var arm = link[link.Length - 1];
            connected = Math.Min(rate, LayoutPlanner.SorterPerMinute(arm.item, arm.parameters[0]));
            tail.output = link[0];
            tail.outputFromSlot = 0;
            tail.outputToSlot = 1;
            return link;
        }

        private BuildPreview[] BoxInlet(MallStock.Box box, Vector3 position, Vector3 forward, ItemProto belt,
            double minimum, double available, Vector3 stand, float reach, BuildPreview[] planned)
        {
            var factory = planet.factory;
            if (box.Find(factory) == null || inserters.Length == 0 || available + 0.0001 < minimum) return null;
            var target = factory.entityPool[box.Entity];
            if ((target.pos - stand).sqrMagnitude > (reach + 3) * (reach + 3)) return null;
            var structure = Preview(LDB.items.Select(target.protoId), target.pos, target.rot);
            var grid = new Grid(planet, position, forward);
            var occupied = planned.ToList();
            var cache = new Dictionary<BeltRouting.Cell, bool>();
            var source = grid.Cell(position);
            var arms = minimum<=0 && planned.Length==0 && AutomationActor.IsCompanion ?
                MallStock.ReserveArms(player,inserters) : inserters;
            return MakeBoxInlet(grid, position, forward, belt, target.id, structure, box.Item, minimum, available, arms,
                i => box.FreePort(factory, i) && (target.pos + target.rot * structure.desc.slotPoses[i].position - stand).sqrMagnitude <= reach * reach &&
                    !planned.Any(p => p.inputObjId == target.id && p.inputFromSlot == i || p.outputObjId == target.id && p.outputToSlot == i),
                c => grid.Contains(c) && !c.Equals(source) && OutsideFacility(grid.World(c), structure) && IsOpen(c, grid, cache, occupied, stand, reach));
        }

        internal static BuildPreview[] MakeBoxInlet(Grid grid, Vector3 position, Vector3 forward, ItemProto belt, int entity,
            BuildPreview box, int item, double minimum, double available, ItemProto[] sorters, Func<int, bool> free, Func<BeltRouting.Cell, bool> clear)
        {
            BeltRouting.Cell start; int heading;
            if (!grid.TryPort(position, forward, out start, out heading) || sorters.Length == 0) return null;
            double fastest = sorters.Max(s => LayoutPlanner.SorterPerMinute(s, 1));
            double target = Math.Min(available, LayoutPlanner.BeltPerMinute(belt));
            if (Math.Min(fastest, target) + 0.0001 < minimum || target <= 0) return null;
            var outputs = new[] { new ResearchPort.Endpoint { Tile = start, Heading = heading } };
            var inputs = ResearchPort.Sockets(grid, box.lpos, box.lrot, box.desc.slotPoses, free);
            var route = ResearchPort.Connect(outputs, inputs, minimum > 0 ? minimum : target, fastest, clear);
            if (route == null || route.Rate + 0.0001 < minimum) return null;
            var port = route.Lab;
            var sorter = sorters.First(s => LayoutPlanner.SorterPerMinute(s, port.Span) + 0.0001 >= route.Rate);
            var belts = MakeBelt(belt, null, route.Cells, grid);
            var tail = belts[belts.Length - 1];
            tail.lrot = tail.lrot2 = Quaternion.LookRotation(Vector3.ProjectOnPlane(
                grid.World(Grid.Step(port.Tile, port.Heading)) - tail.lpos, tail.lpos.normalized), tail.lpos.normalized);
            var arm = Preview(sorter, tail.lpos, Quaternion.LookRotation(Vector3.ProjectOnPlane(port.Socket - tail.lpos, tail.lpos.normalized), tail.lpos.normalized));
            arm.lpos2 = port.Socket; arm.input = tail; arm.inputFromSlot = -1; arm.inputToSlot = 1;
            arm.outputObjId = entity; arm.outputToSlot = port.Slot; arm.filterId = item;
            arm.parameters = new[] { port.Span }; arm.paramCount = 1;
            return belts.Concat(new[] { arm }).ToArray();
        }

        // Connect an existing research tower to a dedicated output box. Route
        // from the free lab socket so the last two cells form a level pickup.
        internal AutoBuilder StudyTrunk(ResearchLab lab,int item,SurfaceOutlet[] known)
        {
            AutoBuilder result=null;
            TrySites(()=> (result=StudyTrunkSites(lab,item,known))!=null);
            return result;
        }

        private AutoBuilder StudyTrunkSites(ResearchLab lab,int item,SurfaceOutlet[] known)
        {
            return StudyRoutes(lab,item,known,0).FirstOrDefault(job=>job!=null);
        }

        internal IEnumerable<AutoBuilder> StudyRoutes(ResearchLab lab,int item,SurfaceOutlet[] known,long demand,
            MatrixBuffers.Input input=null,MallStock.Box restock=null,MallStock.Box source=null)
        {
            return FeedRoutes(lab,item,known,demand,input,restock,source,0);
        }

        internal StationComponent YellowHub;
        internal bool YellowDelivery, YellowBoxes;
        // Only from a chest that holds plenty.
        internal bool FullOnly;
        private bool CubeSource(MallStock.Box b,int least)
        {
            return b.Exports==0 && !FullOnly || b.Stocked(planet.factory,least);
        }

        // Start outside the recessed socket so that the height search may
        // turn or climb only after the straight, station-attached prefix.
        private void YellowPorts(Grid grid,ItemProto belt,Func<Cell,bool> open,
            Dictionary<KeyValuePair<Cell,int>,Func<BuildPreview[],BuildPreview[]>> starts)
        {
            var f=planet.factory;
            var e=f.entityPool[YellowHub.entityId];
            var tower=Preview(LDB.items.Select(e.protoId),e.pos,e.rot);
            for(int i=0;i<tower.desc.portPoses.Length;i++)
            {
                if(!LocalInputFree(f,YellowHub,i)) continue;
                var pose=tower.desc.portPoses[i];
                Cell tile; int dir;
                if(!grid.TryPort(e.pos+e.rot*pose.position,e.rot*pose.forward,out tile,out dir)) continue;
                var socket=SocketCells(grid,tile,dir,tower);
                var lead=new List<Cell>();
                do
                {
                    if(!GroundBeltClear(grid.World(tile),socket.Contains(tile) ? e.id : 0)) break;
                    lead.Add(tile);
                    tile=Grid.Step(tile,dir);
                } while(grid.Contains(tile) && (socket.Contains(tile) || lead.Count<2));
                if(lead.Count<2 || socket.Contains(tile) || !open(tile)) continue;
                int port=i;
                starts[new KeyValuePair<Cell,int>(tile,dir)]=lane=>{
                    var prefix=MakeBelt(belt,lane[0],lead.ToArray(),grid);
                    prefix[0].inputObjId=e.id;
                    prefix[0].inputFromSlot=port;
                    return prefix.Concat(lane).ToArray();
                };
            }
        }

        // With a machine the belt starts only at an open tail, never at a box.
        internal IEnumerable<AutoBuilder> FeedRoutes(ResearchLab lab,int item,SurfaceOutlet[] known,long demand,
            MatrixBuffers.Input input,MallStock.Box restock,MallStock.Box source,int machine)
        {
            var f=planet.factory;
            if (f==null || f!=player.factory || inserters.Length==0 || input!=null && !input.Intact() ||
                machine<=0 && lab==null && input==null && restock==null ||
                restock!=null && restock.Find(f)==null || lab!=null && (!lab.Working() ||
                LabStack.BaseEntity(f,lab.Entity)!=lab.Entity)) yield break;
            var target=f.entityPool[machine>0 ? machine : restock!=null ? restock.Entity : input!=null ? input.Box.id :
                item>=6003 && lab.SharedDepot() ? lab.StorageEntity : lab.Entity];
            long paid=FactoryStock.Generation(f,target.id);
            if (paid<=0) yield break;
            int reader=machine>0 ? machine : restock!=null ? restock.Entity : input!=null ? input.Machine.id : lab.Entity;
            relieved=input!=null ? target.id : 0;
            pickupLoads.Clear();
            Func<int,bool> freePort=slot=>{
                if (FactoryStock.Generation(f,target.id)!=paid) return false;
                if (machine>0) return MatrixBuffers.OpenInlet(f,machine,item,slot);
                if (restock!=null) return restock.Find(f)!=null && restock.FreePort(f,slot) &&
                    !MatrixBuffers.FedBox(f,target.id,item,2);
                if (lab!=null) return lab.FreeInlet(target.id,slot);
                if (!input.Intact() || MatrixBuffers.FedBox(f,target.id,item)) return false;
                bool output; int other,otherSlot;
                f.ReadObjectConn(target.id,slot,out output,out other,out otherSlot);
                return other==0;
            };
            var belt=MiningBelt();
            Vector3 stand; float walked;
            if (belt==null || !SurfaceGround.TryApproach(planet,player.position,target.pos,7,out stand,out walked)) yield break;
            var shape=Preview(LDB.items.Select(target.protoId),target.pos,target.rot);
            boxFeeds.Clear();
            if(YellowHub==null && (YellowSources==null || YellowBoxes))
            foreach (var b in MallStock.In(f).Where(b=>machine<=0 && b.Item==item && b.Find(f)!=null &&
                FactoryStock.Generation(f,b.Entity)>0 && (restock!=null ? b.Entity==source.Entity && b.CanBranch(f) :
                    input==null ? CubeSource(b,200) && (item>=6003 ||
                    b.PickupCount(f)>=5 || FactoryStock.BoxRate(f,b.Entity)>0) : input.CanDraw(f,b))))
            {
                boxFeeds[b]=1;
                if(input!=null && input.FromFull(f,b,60) || restock!=null && b.Exports>0 ||
                    input==null && restock==null && b.Exports>0 && b.Stocked(f,200)) sharedRates[b.Entity]=MatrixBuffers.Input.FullDraw;
            }
            // A second belt from the same chest brings nothing new, and it takes the last free side that
            // another chest could use.
            if (lab!=null && boxFeeds.Count>0 && MatrixBuffers.FedBox(f,target.id,item,1,target.labId>0))
            {
                var linked=StudySurplus.LinkedBoxes(f,target.id,item);
                if (!FullOnly || boxFeeds.Keys.Any(b=>!linked.Contains(b.Entity)))
                    foreach (var b in boxFeeds.Keys.Where(b=>linked.Contains(b.Entity)).ToArray())
                    {
                        boxFeeds.Remove(b);
                        sharedRates.Remove(b.Entity);
                    }
            }
            if (YellowHub==null && boxFeeds.Count==0 && outlets.Length==0) yield break;
            var quoted=boxFeeds.Keys.Select(b=>b.Entity).Concat(outlets.Select(o=>o.EntityId)).Distinct()
                .ToDictionary(id=>id,id=>FactoryStock.Generation(f,id));
            JointRouting=GravityRouting=ExtendedRouting=true;
            cubeLink=true;
            // The grid snaps latitude crossings along its central meridian.
            // A blocked crossing at the lab can be open at the source.
            if(YellowHub!=null) quoted[YellowHub.entityId]=FactoryStock.Generation(f,YellowHub.entityId);
            var origin=YellowHub!=null ? f.entityPool[YellowHub.entityId].pos : boxFeeds.Count>0 ? f.entityPool[boxFeeds.Keys.First().Entity].pos : outlets[0].Position;
            int attempts=0,paths=0,fit=0,powered=0,ports=0,ends=0,refused=0;
            int miners=0,poled=0,gone=0;
            foreach (var center in new[]{target.pos,origin})
            {
                var grid=new Grid(planet,center,Vector3.zero,true,LinkExtent);
                var occupied=new List<BuildPreview>{shape};
                var free=new Dictionary<Cell,bool>();
                // Places that the last test refused, only known in this grid.
                ForgetRefusals(grid);
                var shut=new HashSet<Cell>();
                int again=0;
                Func<Cell,bool> open=c=>!shut.Contains(c) && IsOpen(c,grid,free,occupied,target.pos,float.PositiveInfinity);
                var slots=ResearchPort.Sockets(grid,target.pos,target.rot,shape.desc.slotPoses,freePort,planet);
                var goals=EligiblePorts(slots.Where(p=>open(p.Tile)).OrderBy(p=>p.Span).ToArray(),1,
                    inserters.Max(i=>LayoutPlanner.SorterPerMinute(i,1)));
                var starts=DistantPorts(grid,item,1,1,new HashSet<int>(),new List<StockFeeder>(),open,false);
                if(YellowHub!=null) YellowPorts(grid,belt,open,starts);
                var power=new SurfacePower(planet,GameMain.history,stockedStudy:true);
                var bridge=new BeltRouting.BridgeSearch { Ramp=RealRamp(grid) };
                ports+=starts.Count; ends+=goals.Count;
                // One search across all free sockets. Do not exhaust the budget
                // on ten approaches to the same side of a crowded tower.
                bool alternate=false,bridgesOnly=false;
                while (starts.Count>0 && goals.Count>0 && attempts<10)
                {
                    attempts++;
                    yield return null;
                    var profile=new BeltRouting.HeightRoute();
                    var targets=new BeltRouting.HeightGoals(goals.Keys);
                    int levels=BeltLevels();
                    if (!alternate)
                        foreach (int step in bridge.Steps(starts.Keys,targets,FreeAtHeight(grid,open,occupied,levels),
                            grid.Neighbors,levels,LearnedPatterns.RampSteps,48000,profile)) yield return null;
                    if (levels!=BeltLevels()) profile.Cells=null;
                    if (profile.Cells==null)
                        foreach (int step in FindProfile(grid,occupied,open,starts.Keys,targets,alternate ? 18000 : 64000,profile)) yield return null;
                    // Forty-eight thousand states are a small yard. The way around a whole factory needs more.
                    if (profile.Cells==null && !alternate && levels==BeltLevels())
                    {
                        foreach (int step in bridge.Steps(starts.Keys,targets,FreeAtHeight(grid,open,occupied,levels),
                            grid.Neighbors,levels,LearnedPatterns.RampSteps,240000,profile)) yield return null;
                        if (levels!=BeltLevels()) profile.Cells=null;
                        if (profile.Cells!=null)
                            Debug.Log("DSP Layout Planner site search: long way found tick="+GameMain.gameTick+" item="+item+
                                " to="+target.id+" cells="+profile.Cells.Length);
                    }
                    var route=profile.Cells;
                    if (route==null || route.Length<2)
                    {
                        if (!alternate) break;
                        bridgesOnly=true;
                        alternate=false;
                        continue;
                    }
                    alternate=!bridgesOnly && !alternate;
                    paths++;
                    int end=route.Length-1;
                    var last=new KeyValuePair<Cell,int>(route[end],BeltRouting.Heading(
                        route[end].X-route[end-1].X,route[end].Y-route[end-1].Y));
                    var first=new KeyValuePair<Cell,int>(route[0],BeltRouting.Heading(
                        route[1].X-route[0].X,route[1].Y-route[0].Y));
                    ResearchPort.Endpoint port;
                    Func<BuildPreview[],BuildPreview[]> attach;
                    if (!goals.TryGetValue(last,out port) || !starts.TryGetValue(first,out attach)) break;
                    goals.Remove(last);
                    if (route.Length>LongestFeed || !freePort(port.Slot)) continue;
                    var lane=MakeProfile(belt,null,grid,profile);
                    if (lane==null)
                    {
                        // The free end is not at fault. Search again without this ramp.
                        if (again>=6 || !AvoidRamp(belt,grid,profile)) { starts.Remove(first); continue; }
                        goals[last]=port;
                        again++; refused++; attempts--;
                        continue;
                    }
                    FaceOut(lane);
                    var tail=lane[end];
                    var arm=MatrixSorter(tail.lpos,port.Socket,port.Span,item,LinkArm(port.Span,1));
                    arm.input=tail; arm.inputFromSlot=-1; arm.outputObjId=target.id; arm.outputToSlot=port.Slot;
                    var link=attach(lane).Concat(new[]{arm}).ToArray();
                    if (YellowHub!=null && (link.Length-1>LongestFeed || !LocalInputFree(f,YellowHub,link[0].inputFromSlot))) continue;
                    if (!LandingGround.Fits(f,link))
                    {
                        // Find the first part that is refused, then search around it.
                        int sound=0,bad=link.Length;
                        while (again<6 && bad-sound>1)
                        {
                            yield return null;
                            int middle=(sound+bad)/2;
                            if (LandingGround.Fits(f,link.Take(middle).ToArray())) sound=middle; else bad=middle;
                        }
                        int at=again<6 ? Array.IndexOf(lane,link[bad-1]) : -1;
                        if (at<=0 || at>=end || !(profile.Rise[at]>0 ? refusedRise : shut).Add(route[at]))
                        {
                            if (at<end && (again>=6 || link[bad-1]!=arm)) starts.Remove(first);
                            continue;
                        }
                        goals[last]=port;
                        again++; refused++; attempts--;
                        continue;
                    }
                    fit++;
                    long draw; int cost;
                    var poles=power.Plan(link,target.pos,stand,player.mecha.buildArea-2,out draw,out cost);
                    if (poles==null) continue;
                    powered++;
                    var parts=poles.Concat(link).ToArray();
                    if (!KeepsMiners(f,parts)) { miners++; continue; }
                    if (!LandingGround.Fits(f,parts)) { poled++; continue; }
                    var id=link[0].inputObjId;
                    long generation;
                    gone++;
                    if (!quoted.TryGetValue(id,out generation) || generation<=0 || FactoryStock.Generation(f,id)!=generation) continue;
                    if (link[0].desc.isInserter && !MallStock.In(f).Any(b=>b.Entity==id && b.Item==item && b.Find(f)!=null &&
                        (restock!=null ? b.Entity==source.Entity && b.CanBranch(f) : input==null ? CubeSource(b,60) &&
                        (item>=6003 || b.PickupCount(f)>=5 || FactoryStock.BoxRate(f,b.Entity)>0) : input.CanDraw(f,b)) &&
                        b.FreePort(f,link[0].inputFromSlot))) continue;
                    // Compare installation and first transit with repeated trips for
                    // the same studies. A chest can serve every attached stack.
                    double distance=SurfaceGround.ArcLength(planet,f.entityPool[id].pos,target.pos);
                    double minutes=(walked+distance)/Math.Max(1,player.mecha.walkSpeed)/60+
                        link.Length*(.5/60+1/LayoutPlanner.BeltPerMinute(belt));
                    double trips=Math.Ceiling(demand/(double)ResearchSupply.DeliveryBatch);
                    double saving=trips*(2*distance/Math.Max(1,player.mecha.walkSpeed)+2)/60;
                    if (lab!=null && demand>0 && minutes>saving) continue;
                    Debug.Log("DSP Layout Planner site search: study tick="+GameMain.gameTick+" belt="+item+
                        " box="+id+" lab="+reader+" length="+link.Length+" to="+target.id+
                        " setup="+minutes.ToString("F1")+" trips="+saving.ToString("F1")+" refused="+refused+
                        " arm="+arm.item.ID+"/"+port.Span+(link[0].desc.isInserter ? " from="+link[0].item.ID+"/"+link[0].parameters[0] : ""));
                    var job=new AutoBuilder(parts,stand,machine>0 ? LayoutPlanner.ItemName(item)+" 공급 벨트" : "연구 공급 벨트",
                        known,1,stationBeltStart:YellowHub,stockItem:item,researchInlet:lab)
                        { StockedStudyPower=true, AsQuoted=true, MatrixProduction=machine>0, RelievedInlet=relieved };
                    if(YellowHub!=null)
                    {
                        job.YellowOutlet=link[0];
                        job.LocalPortReady=()=>FactoryStock.Generation(f,id)==generation && input.Intact() &&
                            StationFeed.Live(f,YellowHub,YellowHub.id,YellowHub.gid,id) && !StationFeed.HasActive(YellowHub,item);
                    }
                    if(YellowSources!=null || YellowDelivery)
                    {
                        double metres=0;
                        foreach(var b in link.Where(x=>x.desc.isBelt && x.output!=null)) metres+=(b.lpos-b.output.lpos).magnitude;
                        job.YellowDetails=" port="+(YellowHub==null ? -1 : link[0].inputFromSlot)+" box="+target.id+
                            " distance="+distance.ToString("F0")+" metres="+metres.ToString("F0")+" item="+item+" from="+id;
                    }
                    job.CheckDedicatedExport=b=>b.Entity==id && b.Item==item && FactoryStock.Generation(f,id)==generation &&
                        (job.PaidStudyLink || (restock!=null ? b.CanBranch(f) : input==null ? CubeSource(b,60) : input.FromFull(f,b,20) || input.CanDraw(f,b) &&
                            CanShareBox(b,link[0].item,link[0].parameters[0],b.SpareExport(FactoryStock.RefillRate(f,id)))));
                    if (lab==null) job.MatrixInlet=p=>p.outputObjId==target.id && p.filterId==item && freePort(p.outputToSlot);
                    if(CompanionNews.Listening && AutomationActor.IsCompanion && target.storageId>0 &&
                        (restock!=null || lab!=null && item>=6003 && item<=6005 && target.id==lab.StorageEntity))
                        job.MarkStudyInlet(arm,id,generation,target.id,paid,restock!=null);
                    yield return job;
                    yield break;
                }
            }
            if(YellowSources!=null || YellowDelivery)
                Debug.Log("DSP Layout Planner site search: home yellow tick="+GameMain.gameTick+" port=-1 box="+target.id+
                    " distance="+SurfaceGround.ArcLength(planet,origin,target.pos).ToString("F0")+" metres=0 item="+item+
                    " result="+(ends==0 ? "no free sorter socket" : ports==0 ? "no start" : paths==0 ? "no path" :
                    fit==0 ? "clearance or span" : powered==0 ? "power" : "final checks"));
            Debug.Log("DSP Layout Planner site search: study tick="+GameMain.gameTick+" missed="+item+
                " lab="+reader+" ports="+attempts+" to="+target.id+" starts="+ports+" goals="+ends+
                " paths="+paths+" fits="+fit+" powered="+powered+" refused="+refused+" last="+miners+"/"+poled+"/"+gone);
            yield break;
        }

        internal AutoBuilder PlanResearchInlet(ResearchLab lab, int item, double demand, SurfaceOutlet[] supplies)
        {
            if (!lab.Working()) return null;
            var factory = planet.factory;
            var target = factory.entityPool[lab.Entity];
            var footprint = Preview(LDB.items.Select(target.protoId), target.pos, target.rot);
            Vector3 stand;
            SurfaceOutlet outlet;
            BuildPreview[] poles = null;
            var power = new SurfacePower(planet, GameMain.history);
            var layout = ResearchBelt(footprint, target.id, slot => lab.FreeInlet(target.id, slot), item, demand,
                new List<BuildPreview>(), false, out stand, out outlet, (parts, position) => {
                    long watts; int cost;
                    poles = power.Plan(parts, target.pos, position, player.mecha.buildArea - 2, out watts, out cost);
                    if (poles == null) return false;
                    var export = parts.FirstOrDefault(p => p.desc.isInserter && p.input == null && p.inputObjId > 0);
                    if (export == null) return true;
                    var box = MallStock.In(factory).FirstOrDefault(b => b.Entity == export.inputObjId && b.Item == item);
                    if (box == null || CanShareBox(box,export.item,export.parameters[0],box.SpareExport(FactoryStock.RefillRate(factory,box.Entity)))) return true;
                    var route = SurfaceGround.FindPath(planet,player.position,position);
                    if (route == null) return false;
                    var bill = parts.Concat(poles).ToArray();
                    bool funded;
                    double minutes = new ConstructionBudget(player,this).Estimate(bill.GroupBy(p => p.item.ID)
                        .ToDictionary(g => g.Key,g => g.Count()),out funded) +
                        (route.Length / Math.Max(0.1f,player.mecha.walkSpeed) + ConstructionWorksite.BatchSeconds(player,bill)) / 60;
                    return funded && minutes < ResearchLab.StoredStudySaving(factory,box);
                });
            if (layout == null) return null;
            return new AutoBuilder(poles.Concat(layout).ToArray(), stand, LayoutPlanner.ItemName(item) +
                " 연구소 투입 벨트·분류기 연결", supplies, 1, beltSource: outlet, stockItem: item, researchInlet: lab);
        }

        internal BuildPreview[] ResearchBelt(BuildPreview footprint, int entityId, Func<int, bool> freeSlot, int item, double demand,
            List<BuildPreview> pending, bool requireFullRate, out Vector3 approach, out SurfaceOutlet outlet,
            Func<BuildPreview[], Vector3, bool> accept = null, bool productionInlet = false)
        {
            approach = Vector3.zero;
            outlet = null;
            bool fuelRoute = entityId > 0 && footprint.item.ID == ThermalFuelBudget.Plant && item == ThermalFuelBudget.Graphite;
            if (demand <= 0 || !fuelRoute && !productionInlet && Array.IndexOf(LabComponent.matrixIds, item) < 0 || inserters.Length == 0) return null;
            // A matrix producer can take raw ingredients through a free
            // sorter port. Only a research-mode lab can spend a finite
            // reserve of already paid cubes in lieu of a continuous feeder.
            if (productionInlet && (entityId <= 0 || !footprint.desc.isAssembler && !footprint.desc.isLab)) return null;
            bool studyInlet = footprint.desc.isLab && !productionInlet && entityId > 0 && !requireFullRate;
            var factory = planet.factory;
            var belt = LDB.items.dataArray.Where(p => p != null && p.prefabDesc != null && p.prefabDesc.isBelt &&
                GameMain.history.ItemUnlocked(p.ID)).OrderBy(p => p.Grade).FirstOrDefault();
            if (belt == null) return null;
            float reach = player.mecha.buildArea - 2;
            // A second inlet on an existing researcher can spend a finite reserve
            // already earmarked for the same technology. Its sorter rating is only a
            // design limit here. FactoryStock still measures the sustainable refill.
            var boxes = boxFeeds.Where(p => p.Key.Item == item && p.Value > 0).ToDictionary(p => p.Key,p => p.Value);
            if (studyInlet)
                foreach (var box in MallStock.In(factory).Where(b => b.Item == item && ResearchLab.StoredStudySaving(factory,b) > 0))
                    boxes[box] = demand;
            var sources = outlets.Where(o => o.ItemId == item && o.SelfFed && !o.Finite && o.PerMinute > 0)
                .Select(o => new { Outlet = o, Box = (MallStock.Box)null, Position = o.Position, Rate = o.FreeRate(PickupLoad(o.EntityId)) })
                .Where(p=>p.Rate>0)
                .Concat(boxes
                    .Select(p => new { Outlet = (SurfaceOutlet)null, Box = p.Key, Position = factory.entityPool[p.Key.Entity].pos, Rate = p.Value }))
                .Where(p => (p.Position - footprint.lpos).magnitude < reach * 2 && (!requireFullRate || p.Rate + 0.0001 >= demand))
                .OrderByDescending(p => Math.Min(demand, p.Rate)).ThenBy(p => (p.Position - footprint.lpos).sqrMagnitude).ToArray();
            var grid = new Grid(planet, footprint.lpos);
            var walk = SurfaceGround.Map(planet, player.position);
            var studyPlanet = footprint.desc.isLab ? planet : null;
            var inputs = ResearchPort.Sockets(grid, footprint.lpos, footprint.lrot, footprint.desc.slotPoses, freeSlot, studyPlanet).ToArray();
            double fastest = inserters.Max(p => LayoutPlanner.SorterPerMinute(p, 1));
            foreach (var source in sources)
            {
                Vector3 stand; float walked;
                Vector3 mid = (source.Position + footprint.lpos).normalized * planet.realRadius;
                if (!walk.TryApproach(mid, 5, out stand, out walked, p => (p - footprint.lpos).magnitude <= reach - 3 &&
                    (p - source.Position).magnitude <= reach - 1)) continue;
                BuildPreview origin = null;
                IEnumerable<ResearchPort.Endpoint> outputs;
                if (source.Box != null)
                {
                    var entity = factory.entityPool[source.Box.Entity];
                    origin = Preview(LDB.items.Select(entity.protoId), entity.pos, entity.rot);
                    outputs = ResearchPort.Sockets(grid, entity.pos, entity.rot, origin.desc.slotPoses, i => source.Box.FreePort(factory, i), studyPlanet);
                }
                else
                {
                    Vector3 forward; BeltRouting.Cell start; int heading;
                    if (!source.Outlet.TryGetOpenDirection(factory, out forward) || !grid.TryPort(source.Position, forward, out start, out heading) ||
                        Math.Abs(Maths.SphericalSlopeRatio(source.Position,grid.World(start))) > 0.1f) continue;
                    outputs = new[] { new ResearchPort.Endpoint { Tile = start, Slot = -1, Heading = heading } };
                }
                var free = new Dictionary<BeltRouting.Cell, bool>();
                var blocked = grid.Cell(source.Position);
                Func<BeltRouting.Cell, bool> clear = c => !c.Equals(blocked) && OutsideFacility(grid.World(c), footprint) &&
                    (origin == null || OutsideFacility(grid.World(c), origin)) && IsOpen(c, grid, free, pending, stand, reach);
                double rate = Math.Min(demand, Math.Min(source.Rate, LayoutPlanner.BeltPerMinute(belt)));
                ResearchPort.Route route;
                var belts = ConnectInlet(grid, belt, outputs, inputs, rate, fastest, clear, pending, stand, reach,
                    entityId > 0, requireFullRate, out route);
                if (belts == null || requireFullRate && route.Rate + 0.0001 < demand) continue;
                var layout = new List<BuildPreview>(belts);
                if (source.Box == null) belts[0].inputObjId = source.Outlet.EntityId;
                else
                {
                    var sorter = ExportSorter(source.Box, route.Source.Span, route.Rate);
                    if (sorter == null && studyInlet && ResearchLab.StoredStudySaving(factory,source.Box) > 0)
                        sorter = inserters.FirstOrDefault(s => !(s.prefabDesc.inserterGrade > 3 && GameMain.history.inserterBidirectional) &&
                            LayoutPlanner.SorterPerMinute(s,route.Source.Span) + 0.0001 >= route.Rate);
                    if (sorter == null) continue;
                    if (ScaleRepair && source.Box.Exports==0)
                        sorter=RepairSorter(sorter,route.Source.Span,demand);
                    var export = BoxFeedPort.Export(source.Box.Entity, route.Source.Slot, route.Source.Socket, route.Source.Span, sorter, item, belts[0]);
                    layout.Add(export);
                }
                var tail = belts[belts.Length - 1];
                tail.lrot = tail.lrot2 = Quaternion.LookRotation(Vector3.ProjectOnPlane(
                    grid.World(Grid.Step(route.Lab.Tile, route.Lab.Heading)) - tail.lpos, tail.lpos.normalized), tail.lpos.normalized);
                var input = MatrixSorter(tail.lpos, route.Lab.Socket, route.Lab.Span, item, route.Rate);
                if (ScaleRepair)
                {
                    input.item=RepairSorter(input.item,route.Lab.Span,demand);
                    input.desc=input.item.prefabDesc;
                }
                input.input = tail; input.inputFromSlot = -1;
                if (entityId == 0) input.output = footprint;
                input.outputObjId = entityId; input.outputToSlot = route.Lab.Slot;
                layout.Add(input);
                var parts = layout.ToArray();
                if (accept != null && !accept(parts, stand)) continue;
                approach = stand;
                outlet = source.Outlet;
                return parts;
            }
            return null;
        }

        // A depleted miner can be much farther from the next viable patch
        // than a single build stand. Work backwards from a free filtered arm
        // on the original consumer. The ordinary builder pays and walks each
        // section, including any elevated crossing and both power endpoints.
        internal BuildPreview[] ReplacementInlet(BuildPreview target,CompanionSupport.Request request,
            Func<BuildPreview[],Vector3,bool> accept,out Vector3 stand)
        {
            stand=Vector3.zero;
            if (miner==null || inserters.Length==0 || !HasOre(request.Item) ||
                !request.Exhausted(planet.factory)) return null;
            var belt=MiningBelt();
            float walked;
            if (belt==null || !SurfaceGround.TryApproach(planet,player.position,target.lpos,6,out stand,out walked)) return null;
            JointRouting=GravityRouting=ExtendedRouting=true;
            var grid=new Grid(planet,target.lpos);
            var slots=ResearchPort.Sockets(grid,target.lpos,target.lrot,target.desc.slotPoses,
                i=>request.FreePort(planet.factory,i),planet);
            var free=new Dictionary<BeltRouting.Cell,bool>();
            var occupied=new List<BuildPreview> { target };
            foreach (var port in slots.OrderBy(x=>x.Span).Take(24))
            {
                var before=Grid.Step(port.Tile,(port.Heading+2)%4);
                if (!IsOpen(before,grid,free,occupied,stand,24) || !IsOpen(port.Tile,grid,free,occupied,stand,24)) continue;
                var lane=MakeBelt(belt,null,new[]{before,port.Tile},grid);
                var tail=lane[1];
                tail.lrot=tail.lrot2=lane[0].lrot;
                var arm=MatrixSorter(tail.lpos,port.Socket,port.Span,request.Item,request.Demand);
                arm.input=tail; arm.inputFromSlot=-1; arm.outputObjId=request.Entity; arm.outputToSlot=port.Slot;
                var plan=new List<BuildPreview> {lane[0],tail,arm};
                var head=lane[0];
                var routeGrid=new Grid(planet,head.lpos,tail.lpos-head.lpos,true,LinkExtent);
                if (routeGrid.Cell(tail.lpos).X<=0) continue;
                var ground=new Dictionary<BeltRouting.Cell,bool>();
                Func<BeltRouting.Cell,bool> open=c=>IsOpen(c,routeGrid,ground,plan,head.lpos,float.PositiveInfinity);
                var goals=InletApproach(routeGrid,head,plan,open);
                if (goals==null) continue;
                var feed=new RoutedFeed();
                if (outlets.Length==1 && NewExtractor)
                {
                    // The reserved tail is on a second, independently powered
                    // site. Only that paid, still unclaimed belt is available.
                    var ports=DistantPorts(routeGrid,request.Item,request.Demand,1,
                        new HashSet<int>(),new List<StockFeeder>(),open,false);
                    foreach (var step in ConnectOverGround(routeGrid,head,plan,ports,open,goals,feed)) { }
                    if (feed.Parts==null || feed.Parts[0].inputObjId!=outlets[0].EntityId) continue;
                }
                else
                {
                    foreach (var step in ConnectExtraction(routeGrid,head,request.Item,request.Demand,
                        (long)Math.Ceiling(120*request.Demand),plan,new HashSet<int>(),open,goals,feed)) { }
                    if (feed.Parts==null || !feed.Parts.Any(x=>x.desc.veinMiner)) continue;
                }
                var all=feed.Parts.Concat(plan).ToArray();
                if (accept(all,stand)) return all;
            }
            return null;
        }
        internal BuildPreview[] PlanOreInlet(BuildPreview target, CompanionSupport.Request request, float reach,
            Func<BuildPreview[],Vector3,bool> accept, out Vector3 stand)
        {
            stand = Vector3.zero;
            if (miner == null || inserters.Length == 0 || !HasOre(request.Item)) return null;
            var belt = MiningBelt();
            if (belt == null) return null;
            var nearest = veins.Where(v => v.productId == request.Item && v.type != EVeinType.Oil)
                .OrderBy(v => (v.pos - target.lpos).sqrMagnitude).First();
            if ((nearest.pos - target.lpos).magnitude > 2 * reach) return null;
            float walked;
            Vector3 middle = (nearest.pos + target.lpos).normalized * planet.realRadius;
            if (!SurfaceGround.TryApproach(planet, player.position, middle, 5, out stand, out walked)) return null;
            if ((stand - target.lpos).magnitude > reach - 2) return null;
            var grid = new Grid(planet, target.lpos);
            var slots = ResearchPort.Sockets(grid,target.lpos,target.lrot,target.desc.slotPoses,
                slot => request.FreePort(planet.factory,slot));
            var free = new Dictionary<BeltRouting.Cell,bool>();
            var occupied = new List<BuildPreview> { target };
            foreach (var port in slots.OrderBy(p => (grid.World(p.Tile) - nearest.pos).sqrMagnitude).Take(8))
            {
                var before = Grid.Step(port.Tile,(port.Heading+2)%4);
                if (!IsOpen(before,grid,free,occupied,stand,reach) || !IsOpen(port.Tile,grid,free,occupied,stand,reach)) continue;
                var lane = MakeBelt(belt,null,new[] { before,port.Tile },grid);
                var end = lane[1];
                end.lrot = end.lrot2 = lane[0].lrot;
                double rate = Math.Min(request.Demand, Math.Min(LayoutPlanner.BeltPerMinute(belt),
                    inserters.Max(p => LayoutPlanner.SorterPerMinute(p,port.Span))));
                if (rate <= 0) continue;
                var feed = FindFeeder(lane[0],request.Item,rate,(long)Math.Ceiling(10*rate),
                    occupied.Concat(lane).ToList(),new HashSet<int>(),stand,reach);
                if (feed == null) continue;
                var arm = MatrixSorter(end.lpos,port.Socket,port.Span,request.Item,rate);
                arm.input = end; arm.inputFromSlot = -1;
                arm.outputObjId = request.Entity; arm.outputToSlot = port.Slot;
                var result = feed.Concat(lane).Concat(new[] { arm }).ToArray();
                if (accept(result,stand)) return result;
            }
            return null;
        }

        private const double LinkRate=90;
        private bool cubeLink;
        private double LinkArm(int span,double rate)
        {
            if(!AutomationActor.IsCompanion) return rate;
            return Math.Max(rate,Math.Min(LinkRate,inserters.Max(i=>LayoutPlanner.SorterPerMinute(i,span))));
        }

        private BuildPreview MatrixSorter(Vector3 from, Vector3 to, int span, int item, double rate)
        {
            var sorter = inserters.First(p => LayoutPlanner.SorterPerMinute(p, span) + 0.0001 >= rate);
            var rotation = Quaternion.LookRotation(Vector3.ProjectOnPlane(to - from, from.normalized), from.normalized);
            var arm = Preview(sorter, from, rotation);
            arm.lpos2 = to; arm.inputToSlot = 1; arm.filterId = item;
            arm.parameters = new[] { span }; arm.paramCount = 1;
            return arm;
        }

        private double ExportCapacity(MallStock.Box box, double beltLimit)
        {
            var factory = planet.factory;
            double available;
            bool shared=sharedRates.TryGetValue(box.Entity,out available);
            if (!shared) available=box.SpareExport(FactoryStock.RefillRate(factory, box.Entity));
            if (available <= 0 || beltLimit <= 0) return 0;
            var store = box.Find(factory);
            var entity = factory.entityPool[box.Entity];
            var item = LDB.items.Select(entity.protoId);
            if (store == null || item == null || item.prefabDesc.slotPoses == null || entity.pos.sqrMagnitude < 1) return 0;
            // The planet grid fixes the possible sorter spans. Occupied sockets and the supply budget can change at any tick.
            var ports = boxPorts.GetValue(store, key => new BoxPorts());
            if (ports.Shape != item.prefabDesc || ports.Position != entity.pos || ports.Rotation != entity.rot)
            {
                var grid = new Grid(planet, entity.pos, Vector3.zero, true);
                var shape = Preview(item, entity.pos, entity.rot);
                var masks = new int[item.prefabDesc.slotPoses.Length];
                foreach (var port in ResearchPort.Sockets(grid, entity.pos, entity.rot, item.prefabDesc.slotPoses, slot => true))
                    if (OutsideFacility(grid.World(port.Tile), shape)) masks[port.Slot] |= 1 << port.Span;
                ports.Shape = item.prefabDesc; ports.Position = entity.pos; ports.Rotation = entity.rot; ports.Spans = masks;
            }
            int spans = 0;
            for (int slot = 0; slot < ports.Spans.Length; slot++)
                if (ports.Spans[slot] != 0 && box.FreePort(factory, slot)) spans |= ports.Spans[slot];
            double fastest = 0;
            foreach (var sorter in inserters)
                for (int span = 1; span <= 3; span++)
                    if ((spans & (1 << span)) != 0 && (shared || CanShareBox(box, sorter, span, available)))
                        fastest = Math.Max(fastest, LayoutPlanner.SorterPerMinute(sorter, span));
            return Math.Min(available, Math.Min(fastest, beltLimit));
        }

        private ItemProto ExportSorter(MallStock.Box box, int span, double demand)
        {
            double available;
            bool shared=sharedRates.TryGetValue(box.Entity,out available);
            if (!shared) available=box.SpareExport(FactoryStock.RefillRate(planet.factory, box.Entity));
            return inserters.FirstOrDefault(i => LayoutPlanner.SorterPerMinute(i, span) + 0.0001 >= demand &&
                (shared ? available+.0001>=demand : CanShareBox(box, i, span, available)));
        }

        internal static bool CanShareBox(MallStock.Box box, ItemProto sorter, int span, double available)
        {
            if (box.Exports == 0) return true;
            if (span <= 0) return false;
            int grade = sorter.prefabDesc.inserterGrade;
            if (grade > 3 && GameMain.history.inserterBidirectional) return false;
            int stacks = grade > 3 ? Math.Max(GameMain.history.inserterStackInput, GameMain.history.inserterStackOutput) :
                grade == 3 ? GameMain.history.inserterStackCountObsolete : 1;
            return MallStock.Box.MaximumDraw(LayoutPlanner.SorterPerMinute(sorter, span), grade >= 3, stacks) <= available + 0.0001;
        }

        private BuildPreview[] FindBoxFeed(BuildPreview head, int item, double rate, List<BuildPreview> occupied,
            HashSet<int> used, Vector3 approach, float reach)
        {
            if (BoxCapacity(item) + 0.0001 < rate) return null;
            var factory = planet.factory;
            var grid = new Grid(planet, head.lpos, head.output.lpos - head.lpos, true);
            var goal = new BeltRouting.Cell(-1, 0);
            var free = new Dictionary<BeltRouting.Cell, bool>();
            BuildPreview[] best = null;
            // Every legal port (including an adjacent one) must end at an
            // open cell. Reject an occupied inlet before enumerating boxes.
            if (!IsOpen(goal,grid,free,occupied,approach,reach)) return null;
            var area=new PlanArea(occupied);
            foreach (var pair in boxFeeds.Where(p => p.Key.Item == item && p.Value + 0.0001 >= rate && !used.Contains(p.Key.Entity)))
            {
                var box = pair.Key;
                if (box.Find(factory) == null) continue;
                examinedBoxes.Add(box.Entity);
                var entity = factory.entityPool[box.Entity];
                if ((entity.pos - approach).magnitude > reach + 6) continue;
                var structure = Preview(LDB.items.Select(entity.protoId), entity.pos, entity.rot);
                var poses = structure.desc.slotPoses;
                var ports = new Dictionary<KeyValuePair<BeltRouting.Cell, int>, Func<BuildPreview, BuildPreview>>(BeltRouting.PortKeys);
                for (int portIndex = 0; portIndex < poses.Length; portIndex++)
                {
                    int slot = portIndex;
                    if (!box.FreePort(factory, slot)) continue;
                    Vector3 start = entity.pos + entity.rot * poses[slot].position, outward = entity.rot * poses[slot].forward;
                    if ((start - approach).sqrMagnitude > reach * reach) continue;
                    foreach (var port in BoxFeedPort.Candidates(grid, start, outward,
                        GravityRouting ? planet : null,entity.pos))
                    {
                        var sorter = ExportSorter(box, port.Span, rate);
                        if (sorter == null || !OutsideFacility(grid.World(port.Tile), structure) ||
                            !IsOpen(port.Tile, grid, free, occupied, approach, reach,area:area)) continue;
                        if (best != null && port.Tile.Distance(goal) + 2 >= best.Length) continue;
                        var key = new KeyValuePair<BeltRouting.Cell, int>(port.Tile, port.Heading);
                        if (!ports.ContainsKey(key))
                            ports.Add(key, belt => BoxFeedPort.Export(entity.id, slot, start, port.Span, sorter, item, belt));
                    }
                }
                // Every port on this particular depot shares the same terrain, reach and
                // building footprint. Explore common belt cells once even when all ports fail.
                var passable = new Dictionary<BeltRouting.Cell, bool>();
                Func<BeltRouting.Cell, bool> open = cell =>
                {
                    bool ok;
                    if (!passable.TryGetValue(cell, out ok))
                        passable.Add(cell, ok = IsOpen(cell, grid, free, occupied, approach, reach,area:area) && OutsideFacility(grid.World(cell), structure));
                    return ok;
                };
                int maxTiles = best == null ? 64 : Math.Min(64, best.Length - 2);
                var route = BeltRouting.FindDepotRoute(ports.Keys, goal, 0, open, grid.Neighbors, maxTiles);
                if (route != null)
                {
                    int direction = route.Length == 1 ? 0 : BeltRouting.Heading(route[1].X - route[0].X, route[1].Y - route[0].Y);
                    var key = new KeyValuePair<BeltRouting.Cell, int>(route[0], direction);
                    var belts = MakeBelt(head.item, head, route, grid);
                    best = new[] { ports[key](belts[0]) }.Concat(belts).ToArray();
                }
            }
            return best;
        }

        private BuildPreview[] FindOutletFeed(BuildPreview head, int item, double rate, long quantity, List<BuildPreview> occupied,
            HashSet<int> used, List<StockFeeder> stock, Vector3 approach, float reach)
        {
            if (outlets.Length == 0)
                return null;
            var grid = new Grid(planet, head.lpos, head.output.lpos - head.lpos, true);
            var goal = new BeltRouting.Cell(-1, 0);
            if (grid.Cell(head.output.lpos).X <= 0)
                return null;
            var free = new Dictionary<BeltRouting.Cell, bool>();
            BuildPreview[] best = null;
            foreach (SurfaceOutlet outlet in outlets.Where(source => CanConnect(source, item, rate, quantity, used, stock))
                .OrderBy(source => (source.Position - head.lpos).sqrMagnitude))
            {
                Vector3 forward;
                if (!outlet.TryGetOpenDirection(planet.factory, out forward))
                    continue;
                BeltRouting.Cell sourceCell = grid.Cell(outlet.Position);
                if (!grid.Contains(sourceCell) || (grid.World(sourceCell) - outlet.Position).sqrMagnitude > 0.25f)
                    continue;
                int heading = grid.Heading(sourceCell, forward);
                BeltRouting.Cell start = Grid.Step(sourceCell, heading);
                Func<BeltRouting.Cell, bool> open = cell => !cell.Equals(sourceCell) &&
                    IsOpen(cell, grid, free, occupied, approach, reach);
                BeltRouting.Cell[] route = null;
                int[] sides = { (heading + 1) & 3, (heading + 3) & 3 };
                if (!grid.Neighbors(sourceCell, start) || !open(start) ||
                    Math.Abs(Maths.SphericalSlopeRatio(outlet.Position, grid.World(start))) > 0.1f)
                {
                    // The companion's own waiting end can leave sideways when
                    // a later building stands directly in front of it.
                    if (FactoryStock.Generation(planet.factory, outlet.EntityId) <= 0 || PickupLoad(outlet.EntityId) > 0)
                        continue;
                    foreach (int side in sides)
                    {
                        BeltRouting.Cell first = Grid.Step(sourceCell, side);
                        BeltRouting.Cell next = Grid.Step(first, side);
                        if (!grid.Neighbors(sourceCell, first) || !open(first) || !grid.Neighbors(first, next) || !open(next) ||
                            Math.Abs(Maths.SphericalSlopeRatio(outlet.Position, grid.World(first))) > 0.1f)
                            continue;
                        BeltRouting.Cell[] turned = FindRoute(grid, first, side, goal, open);
                        if (turned != null && (route == null || turned.Length < route.Length)) route = turned;
                    }
                }
                else
                {
                    route = FindRoute(grid, start, heading, goal, open);
                    // Something stands two tiles ahead. The first new tile can
                    // still turn there, as it does in a long supply run.
                    BeltRouting.Cell second = Grid.Step(start, heading);
                    if (route == null && (!grid.Neighbors(start, second) || !open(second)))
                        foreach (int side in sides)
                        {
                            BeltRouting.Cell[] turned = FindRoute(grid, start, side, goal, open);
                            if (turned != null && (route == null || turned.Length < route.Length)) route = turned;
                        }
                }
                if (route == null || (best != null && best.Length <= route.Length))
                    continue;
                best = MakeBelt(head.item, head, route, grid);
                best[0].inputObjId = outlet.EntityId;
                best[0].inputFromSlot = 0;
            }
            return best;
        }

        private sealed class RelayRoute
        {
            internal bool Study;
            internal SurfaceOutlet Source;
            internal float Metres;
        }

        // Both legs used to run multiple complete path searches inside a
        // single MoveNext. Share the construction survey's frame budget and
        // keep a small set of maps, invalidated on relevant world changes.
        private IEnumerable<int> SurveyRelay(int item, double rate, long units, HashSet<int> used, List<StockFeeder> stock,
            Vector3 approach, Vector3 destination, RelayRoute result, bool sliced)
        {
            SurfaceOutlet best = null;
            float bestDistance = float.PositiveInfinity;
            Vector3 pickupStand = Vector3.zero;
            var relayWalkMap = relayMaps.Get(planet, approach, true);
            foreach (SurfaceOutlet source in outlets.Where(outlet => outlet.ItemId == item && !used.Contains(outlet.EntityId) &&
                (result.Study || !HeldForStudy(outlet))).OrderBy(outlet => (outlet.Position - approach).sqrMagnitude))
            {
                if (SurfaceGround.ArcLength(planet, approach, source.Position) - 5 >= bestDistance)
                    break;
                double already = PickupLoad(source.EntityId) + stock
                    .Where(feeder => feeder.Upstream != null && feeder.Upstream.EntityId == source.EntityId).Sum(feeder => feeder.PerMinute);
                Vector3 forward;
                if (!source.CanRelay(planet.factory,units,rate,already) || !source.TryGetOpenDirection(planet.factory, out forward)) continue;
                var pickup=new SurfaceWalkMap.Approach();
                foreach(var step in relayWalkMap.AssessTransfer(source.Position,pickup,sliced)) yield return step;
                if (pickup.Stand.sqrMagnitude>0 && pickup.Length<bestDistance)
                {
                    best = source;
                    bestDistance = pickup.Length;
                    pickupStand = pickup.Stand;
                }
            }
            if (best==null) yield break;
            var deliveryWalkMap = relayMaps.Get(planet, pickupStand, true);
            var drop=new SurfaceWalkMap.Approach();
            foreach(var step in deliveryWalkMap.AssessTransfer(destination,drop,sliced)) yield return step;
            if (drop.Stand.sqrMagnitude<=0) yield break;
            result.Source=best;
            result.Metres=drop.Length;
        }

        // The worker never collects from the tail of a paid matrix line. A
        // kit order that quotes one waits for a load it may not take.
        private bool HeldForStudy(SurfaceOutlet source)
        {
            var industry=RemoteIndustry.Current;
            return AutomationActor.IsCompanion && industry!=null && industry.LocalRoutes!=null &&
                industry.LocalRoutes.Blocks!=null && FactoryStock.MatrixPart(planet.factory,source.EntityId);
        }

        // The chest whose hand deliveries this belt is to replace.
        private int relieved;
        private double PickupLoad(int entity)
        {
            double reserved;
            if (!pickupLoads.TryGetValue(entity, out reserved))
                pickupLoads.Add(entity, reserved = FactoryStock.LoadBeside(planet.factory, entity, relieved));
            return reserved;
        }

        private BuildPreview[] FindFeeder(BuildPreview head, int item, double rate, long quantity, List<BuildPreview> occupied,
            HashSet<int> used, Vector3 approach, float reach)
        {
            var grid = new Grid(planet, head.lpos, head.output.lpos - head.lpos);
            BeltRouting.Cell goal = new BeltRouting.Cell(-1, 0);
            if (grid.Cell(head.output.lpos).X <= 0 || (grid.World(goal) - head.lpos).sqrMagnitude < 0.4f)
                return null;

            List<MinerSite> candidates = OreSites(grid, goal, head.lpos, item, rate, quantity, used, approach, reach);
            return RouteSource(miner, head, grid, candidates, occupied, approach, reach);
        }

        private List<MinerSite> OreSites(Grid grid, BeltRouting.Cell goal, Vector3 destination, int item, double rate, long quantity,
            HashSet<int> used, Vector3 approach, float reach)
        {
            if (EnduranceOre) quantity=ReserveForFuel(item,rate,quantity);
            var found=MiningPlacement.Survey(planet, miner.prefabDesc, veins, grid, goal, destination, item, rate, quantity,
                miningSpeed, miningCost, used, approach, reach).Where(site => !Rejected(site)).ToList();
            return OwnBanksFirst(found,s=>s);
        }

        // The player's field is left alone while another one is as good a
        // place. Without one both mine it, a vein does not belong to anybody.
        private List<T> OwnBanksFirst<T>(List<T> sites,Func<T,MinerSite> of)
        {
            if (occupiedBanks==null || occupiedBanks.Count==0 && takenVeins.Count==0) return sites;
            var free=sites.Where(s=>OwnBank(of(s))).ToList();
            return free.Count>0 ? free : sites;
        }

        private ItemProto MiningBelt()
        {
            return LDB.items.dataArray.Where(proto => proto != null && proto.prefabDesc != null && proto.prefabDesc.isBelt &&
                GameMain.history.ItemUnlocked(proto.ID)).OrderByDescending(proto => player.package.GetItemCount(proto.ID) >= 2)
                .ThenBy(proto => proto.Grade).ThenBy(proto => proto.ID).FirstOrDefault();
        }

        // Only miners of the companion itself, with at least this much ore a minute.
        internal bool OwnMiners;
        // Belts have no length limit in the game. Up to here their price decides.
        internal const int LongestFeed=900;
        internal double LeastRate;
        internal MinePlan PlanMiningOutput(int item, int quantity, Vector3 origin)
        {
            var belt = MiningBelt();
            return belt == null ? null : ConnectMiningOutput(item, quantity, belt, SurfaceGround.Map(planet, origin), player.mecha.buildArea - 2f);
        }

        private HashSet<int> occupiedBanks,takenVeins;
        internal void ProtectOpeningBanks()
        {
            occupiedBanks=new HashSet<int>(veins.GroupBy(v=>(int)v.groupIndex).Where(g=>TakenBank(g)).Select(g=>g.Key));
            takenVeins=new HashSet<int>(veins.Where(PlayerBank).Select(v=>v.id));
        }

        // A large field feeds both. The veins under the player's miners stay theirs,
        // and a third of the field stays open for the next one.
        private bool TakenBank(IEnumerable<VeinData> bank)
        {
            int all=0,theirs=0,open=0;
            foreach (var v in bank)
            {
                if (v.amount<=0) continue;
                all++;
                if (PlayerBank(v)) theirs++;
                else if (v.minerCount==0) open++;
            }
            return theirs>0 && (2*theirs>all || 3*open<all);
        }

        private bool OwnMined(VeinData v) { return v.minerCount>0 && !PlayerBank(v); }

        private bool OwnBank(MinerSite site)
        {
            return occupiedBanks==null || !site.Veins.Any(id=>takenVeins.Contains(id) ||
                occupiedBanks.Contains(planet.factory.veinPool[id].groupIndex));
        }

        private bool PlayerBank(VeinData v)
        {
            var f=planet.factory;
            return v.minerCount>0 && (v.minerId0>0 && FactoryStock.Foreign(f,v.minerId0) ||
                v.minerId1>0 && FactoryStock.Foreign(f,v.minerId1) || v.minerId2>0 && FactoryStock.Foreign(f,v.minerId2) ||
                v.minerId3>0 && FactoryStock.Foreign(f,v.minerId3));
        }

        internal IEnumerable<Tuple<int,Vector3>> OpeningCenters(int product,Vector3 iron,Vector3 copper)
        {
            var hint=BootstrapPolicy.Start(planet.factory);
            if (product==1101 || product==1104 || product==1102)
            {
                int bank=product==1104 ? hint.Copper : hint.Iron;
                Vector3 other=product==1104 ? iron : copper;
                if (other.sqrMagnitude==0)
                {
                    int partner=product==1104 ? hint.Iron : hint.Copper;
                    if (partner>0) other=veins.FirstOrDefault(v=>v.groupIndex==partner).pos;
                    if (other.sqrMagnitude==0) other=iron.sqrMagnitude>0 ? iron : copper;
                }
                var groups=veins.Where(v=>v.productId==(product==1104 ? 1002 : 1001))
                    .GroupBy(v=>v.groupIndex).Where(g=>!TakenBank(g))
                    .Select(g=>Tuple.Create((int)g.Key,g.Aggregate(Vector3.zero,(p,v)=>p+v.pos).normalized*planet.realRadius))
                    .OrderByDescending(g=>g.Item1==bank).ThenBy(g=>(g.Item2-other).sqrMagnitude).ToArray();
                if (bank>0 && !groups.Any(g=>g.Item1==bank))
                    Debug.Log("DSP Layout Planner site search: opening partner item="+product+" bank="+bank+" result=depleted-or-occupied");
                if (bank==0 && other.sqrMagnitude==0) yield break;
                foreach(var group in groups.Take(3)) yield return group;
            }
            else if (iron.sqrMagnitude>0)
            {
                bool both=product==6001 || product==1202 || product==1301;
                yield return Tuple.Create(0,both && copper.sqrMagnitude>0 ?
                    (iron+copper).normalized*planet.realRadius : iron);
            }
        }

        internal int OpeningPatch(int item,Vector3 origin,float reach,int normal)
        {
            if ((item!=1001 && item!=1002) || !AutomationActor.IsCompanion || planet.galaxy==null ||
                planet.id!=planet.galaxy.birthPlanetId || StationSupply.HasOwnedHub(planet)) return 0;
            var f=planet.factory;
            var hint=BootstrapPolicy.Start(f);
            if (!hint.Paired)
            {
                var banks=veins.Where(v=>v.productId==1001 || v.productId==1002 ||
                    v.productId==1005 || v.productId==1006).GroupBy(v=>v.groupIndex)
                    .Where(g=>!TakenBank(g))
                    .Select(g=>new {Id=g.Key,Item=g.First().productId,Busy=g.Any(OwnMined),
                        Position=g.Aggregate(Vector3.zero,(sum,v)=>sum+v.pos).normalized*planet.realRadius,
                        Reserve=g.Sum(v=>ProductionSimulation.SharedVeinReserve(v.amount,v.minerCount))})
                    .OrderByDescending(b=>b.Busy).ThenByDescending(b=>b.Id==normal)
                    .ThenBy(b=>(b.Position-origin).sqrMagnitude).ToArray();
                var iron=banks.FirstOrDefault(b=>b.Item==1001);
                var copper=banks.FirstOrDefault(b=>b.Item==1002);
                if (iron==null || copper==null) return 0;
                hint.Paired=true;
                // Preserve the first choice if it can already share a stand
                // with an available partner, including a second nearby bank.
                var initial=item==1001 ? iron : copper;
                var second=item==1001 ? copper : iron;
                if ((initial.Position-second.Position).magnitude>2*reach)
                {
                    // Do not move an installed mine or redirect to a player's occupied bank.
                    bool keep=banks.Any(b=>b.Item==second.Item && (!second.Busy || b.Busy) &&
                        (b.Position-initial.Position).magnitude<=2*reach);
                    var nearby=banks.Where(b=>b.Item==1005 || b.Item==1006).ToArray();
                    var pair=(from i in banks where i.Item==1001 && (iron.Busy ? i==iron : !i.Busy)
                        from c in banks where c.Item==1002 && (copper.Busy ? c==copper : !c.Busy)
                        let distance=SurfaceGround.ArcLength(planet,i.Position,c.Position)
                        let first=item==1001 ? i : c
                        where (!keep || first==initial) && distance<=120 && Math.Min(i.Reserve,c.Reserve)>=3600*miningCost &&
                            SurfaceGround.ArcLength(planet,origin,first.Position)<=30*player.mecha.walkSpeed+
                            SurfaceGround.ArcLength(planet,origin,initial.Position)
                        let other=nearby.Where(b=>(b.Position-i.Position).magnitude<=120).Select(b=>b.Item).Distinct().Count()
                        orderby other descending,distance,(first.Position-origin).sqrMagnitude
                        select new {i,c}).FirstOrDefault();
                    if (pair!=null)
                    {
                        iron=pair.i; copper=pair.c;
                        hint.Redirect=true;
                    }
                }
                // A reachable default can still have a closer partner. Keep
                // the first bank and compare only unoccupied alternatives.
                if (!hint.Redirect && !second.Busy && SurfaceGround.ArcLength(planet,initial.Position,second.Position)>120)
                {
                    var close=banks.Where(b=>b.Item==second.Item && !b.Busy && b.Reserve>=3600*miningCost &&
                        SurfaceGround.ArcLength(planet,initial.Position,b.Position)<=120)
                        .OrderBy(b=>(b.Position-initial.Position).sqrMagnitude).FirstOrDefault();
                    if (close!=null)
                    {
                        if (item==1001) copper=close; else iron=close;
                        hint.Redirect=true;
                    }
                }
                float distanceMetres=SurfaceGround.ArcLength(planet,iron.Position,copper.Position);
                if (distanceMetres<=120) { hint.Iron=iron.Id; hint.Copper=copper.Id; }
                // The ordinary input survey covers a 26 m ring on each side.
                // The plate lines stand several metres outside their fields.
                // Two close fields need the same care: the survey that only looks at the
                // walk puts the next plates wherever the worker happens to stand.
                hint.Spread=hint.Redirect || distanceMetres>42 || hint.Iron>0;
                Debug.Log("DSP Layout Planner site search: opening pair iron="+iron.Id+" copper="+copper.Id+
                    " metres="+distanceMetres.ToString("0.#")+" preferred="+hint.Redirect+
                    " remembered="+(hint.Iron>0)+" spread="+hint.Spread);
            }
            if (!hint.Spread && !hint.Redirect) return 0;
            int group=item==1001 ? hint.Iron : hint.Copper;
            if (group<=0 || group==normal || veins.Any(v=>v.productId==item && OwnMined(v)) ||
                TakenBank(veins.Where(v=>v.groupIndex==group))) return 0;
            var otherBank=item==1001 ? hint.Copper : hint.Iron;
            var partner=veins.FirstOrDefault(v=>v.groupIndex==otherBank);
            if (hint.Spread && partner.id>0 && veins.Any(v=>v.groupIndex==otherBank && OwnMined(v)))
                return group;
            if (partner.id==0 || veins.Any(v=>v.productId==partner.productId && OwnMined(v) && v.groupIndex!=otherBank) ||
                veins.Any(v=>v.groupIndex==normal && (v.pos-partner.pos).magnitude<=2*reach)) return 0;
            return group;
        }

        internal MinePlan PlanBootstrapMine(int item, int quantity, Vector3 origin)
        {
            return PlanRatedMine(item,quantity,origin,0);
        }

        // Replacing an exhausted miner requires an independent, paid
        // extractor. A survey for a spare socket on the old one is
        // useful for ordinary jobs, but cannot satisfy this repair.
        internal bool NewExtractor;
        internal bool SkipOutlets;
        internal MinePlan PlanRatedMine(int item,int quantity,Vector3 origin,double minimum)
        {
            MinePlan result=null;
            TrySites(()=> (result=RatedSite(item,quantity,origin,minimum))!=null);
            return result;
        }

        private MinePlan RatedSite(int item,int quantity,Vector3 origin,double minimum)
        {
            if (miner == null || !HasOre(item))
                return null;
            SurfaceWalkMap.Path escape = null;
            Vector3 walkOrigin;
            bool onGround = SurfaceGround.TryStand(planet, origin, out walkOrigin);
            if (!onGround)
            {
                Vector3 nearest = veins.Where(v => v.productId == item).OrderBy(v => (v.pos-origin).sqrMagnitude).First().pos;
                onGround = SurfaceGround.TryWorkOrigin(planet, origin, nearest, out walkOrigin, out escape);
            }
            if (onGround) origin = walkOrigin;
            var walkMap = SurfaceGround.Map(planet, origin);
            walkMap.BeginWorkSurvey();
            var power = NewExtractor ? SurfacePower.Starter(planet, GameMain.history) :
                new SurfacePower(planet, GameMain.history);
            if (NewExtractor && RemoteIndustry.Current!=null) power.Phase=RemoteIndustry.Current.Campaign;
            ItemProto belt = MiningBelt();
            float reach = player.mecha.buildArea - 2f;
            var existing = NewExtractor || SkipOutlets || !onGround || belt == null ? null : ConnectMiningOutput(item, quantity, belt, walkMap, reach);
            if (existing != null && existing.PerMinute+0.0001>=minimum) { existing.Approach = escape; return existing; }
            float standDistance = Clearance(miner.prefabDesc) + 1.5f;
            if (!NewExtractor && AutomationActor.IsCompanion && (item==1001 || item==1002) &&
                planet.galaxy!=null && planet.id==planet.galaxy.birthPlanetId && !StationSupply.HasOwnedHub(planet))
                ProtectOpeningBanks();
            // Another field than the player's is worth up to a minute of walking.
            var sites = MiningPlacement.BootstrapSites(planet, miner.prefabDesc, veins, item, quantity, miningSpeed, miningCost,
                origin, reach, standDistance, player.mecha.walkSpeed).Where(s=>s.Rate+0.0001>=minimum)
                .OrderBy(site => site.LowerSeconds+(OwnBank(site.Site) ? 0 : 60))
                .ThenByDescending(site => site.Site.Reserve).ToArray();
            double fraction;
            var wind = power.CarriedStartupWind(miner, out fraction);
            if(minimum>0 && fraction<1) wind=null;
            var plan = wind == null || !onGround ? null : PickMineSite(sites, quantity, belt, walkMap, power, reach, standDistance, wind, fraction);
            if (onGround && plan == null) plan = PickMineSite(sites, quantity, belt, walkMap, power, reach, standDistance, null, 1);
            if (plan!=null && !NewExtractor && minimum==0 && AutomationActor.IsCompanion && (item==1001 || item==1002))
            {
                int bank=planet.factory.veinPool[plan.Parts.First(p=>p.desc.veinMiner).parameters[0]].groupIndex;
                int preferred=OpeningPatch(item,origin,reach,bank);
                if (preferred>0)
                {
                    var candidates=sites.Where(s=>planet.factory.veinPool[s.Site.Veins[0]].groupIndex==preferred && OwnBank(s.Site)).ToArray();
                    var chosen=wind==null ? null : PickMineSite(candidates,quantity,belt,walkMap,power,reach,standDistance,wind,fraction);
                    if (chosen==null) chosen=PickMineSite(candidates,quantity,belt,walkMap,power,reach,standDistance,null,1);
                    bool returning=BootstrapPolicy.Start(planet.factory).Spread && veins.Any(v=>OwnMined(v) &&
                        v.productId==(item==1001 ? 1002 : 1001));
                    if (chosen!=null && (plan.Tail==null || chosen.Tail!=null) && (returning || chosen.PerMinute>=plan.PerMinute) &&
                        SurfaceGround.ArcLength(planet,origin,chosen.Stand)<=(returning ? 120 : 30)*player.mecha.walkSpeed+
                            SurfaceGround.ArcLength(planet,origin,plan.Stand)) plan=chosen;
                    Debug.Log("DSP Layout Planner site search: opening miner item="+item+" original="+bank+
                        " preferred="+preferred+" selected="+(plan==chosen ? preferred : bank)+
                        " reason="+(plan==chosen ? "paired" : chosen==null ? "no-site" : "output-or-walk"));
                }
            }
            if (plan != null) { plan.Approach = escape; return plan; }
            // A narrow ring around the ore can be inaccessible even when another
            // dry stand within drone range is reachable from the landing site.
            var alternatives = new Dictionary<Vector3,SurfaceWalkMap.Path>();
            if (!onGround) walkMap = null;
            if (wind != null) plan = PickMineSite(sites, quantity, belt, walkMap, power, reach, standDistance, wind, fraction, alternatives);
            if (plan == null) plan = PickMineSite(sites, quantity, belt, walkMap, power, reach, standDistance, null, 1, alternatives);
            if (plan != null && escape != null && (plan.Approach == null || plan.Approach.FlightAltitude <= 0)) plan.Approach = escape;
            return plan;
        }

        // The two tiles in front of a new, still unused belt end.
        private BuildPreview[] LeadTiles(BuildPreview tail, List<BuildPreview> parts, ItemProto belt)
        {
            var parent = parts.FirstOrDefault(p => p.desc.isBelt && p.output == tail);
            if (parent == null || belt == null) return new BuildPreview[0];
            var grid = new Grid(planet, tail.lpos, tail.lpos - parent.lpos, true);
            var cell = grid.Cell(tail.lpos);
            int heading = grid.Heading(cell, tail.lpos - parent.lpos);
            var free = new Dictionary<BeltRouting.Cell, bool>();
            var lead = new List<BuildPreview>();
            for (int i = 0; i < 2; i++)
            {
                var next = Grid.Step(cell, heading);
                if (!grid.Contains(next) || !grid.Neighbors(cell, next) || !IsOpen(next, grid, free, parts, tail.lpos, 10)) break;
                lead.Add(Preview(belt, grid.World(next), tail.lrot));
                cell = next;
            }
            return lead.ToArray();
        }

        private MinePlan PickMineSite(MiningPlacement.BootstrapSite[] sites, int quantity, ItemProto belt, SurfaceWalkMap walkMap,
            SurfacePower power, float reach, float standDistance, ItemProto carriedWind, double fraction,
            Dictionary<Vector3,SurfaceWalkMap.Path> alternatives = null)
        {
            MinePlan best = null;
            double bestTime = double.PositiveInfinity;
            int bestPowerCost = int.MaxValue;
            bool bestHasSpur = false;
            int fitting = 0, reachable = 0;
            var spurBelt = belt ?? LDB.items.Select(2001);
            var reserve=MiningDistrict.In(planet.factory);
            foreach (var candidate in sites)
            {
                if (alternatives == null && (spurBelt == null || bestHasSpur) && candidate.LowerSeconds > bestTime + 0.001)
                    break;
                MinerSite site = candidate.Site;
                var parts = new List<BuildPreview>();
                if (Rejected(site) || !Dry(site.Position) || !SurfaceGround.SupportsFacility(planet, miner.prefabDesc, site.Position, site.Rotation) ||
                    !FreeForFacility(site.Position, site.Rotation, miner.prefabDesc, parts))
                    continue;
                fitting++;
                Vector3 stand;
                float walked;
                SurfaceWalkMap.Path approach = null;
                if (alternatives == null)
                {
                    if (!MiningPlacement.TryApproach(walkMap, site, standDistance, reach, out stand, out walked)) continue;
                }
                else
                {
                    if (!alternatives.TryGetValue(site.Position, out approach))
                    {
                        approach = MineWorkArea(walkMap, site.Position, standDistance, reach);
                        alternatives.Add(site.Position, approach);
                    }
                    if (approach == null) continue;
                    stand = approach.Points.Last();
                    walked = approach.FlightAltitude > 0 ? (float)(approach.FlightSeconds * player.mecha.walkSpeed) : approach.Length;
                }
                reachable++;
                BuildPreview machine = Preview(miner, site.Position, site.Rotation);
                machine.parameters = site.Veins;
                machine.paramCount = site.Veins.Length;
                parts.Add(machine);
                // Leave a usable port and two belt tiles when logistics is still locked. Test the
                // same snapped grid that the existing-miner connection will use after research.
                BuildPreview tail = spurBelt == null || spurBelt.prefabDesc == null ? null :
                    AddBootstrapBelt(machine, spurBelt, new Grid(planet, machine.lpos), stand, reach, parts);
                if (NewExtractor && tail==null) continue;
                if (ProcessRouting && (tail==null || !SpurClear(tail,parts))) continue;
                if (tail == null && bestHasSpur) continue;
                bool addsOutlet = tail != null && best != null && !bestHasSpur;
                double rate = ProductionSimulation.MiningPerMinute(miner.prefabDesc.minerPeriod, miningSpeed * (float)fraction, site.Veins.Length);
                if (tail != null && belt != null) rate = Math.Min(rate, LayoutPlanner.BeltPerMinute(belt));
                double time = MiningPlacement.Seconds(quantity, rate, walked, player.mecha.walkSpeed);
                if(reserve!=null)
                {
                    // Compare the next stack too. An immediately cheap one-vein
                    // stop should not consume both of the long-term mining pads.
                    int blocked=reserve.Loss(site.Position,4.5f,site.Veins);
                    time+=Math.Min(30,Math.Max(1,quantity))*60.0/Math.Max(1,rate)+blocked;
                }
                if (!addsOutlet && time > bestTime + 0.001)
                    continue;
                long powerDemand;
                int addedPower;
                BuildPreview[] generators;
                // A belt has to leave this end later. Do not put the mine's
                // own pole or turbine there unless there is no other place.
                BuildPreview[] bare = parts.ToArray();
                BuildPreview[] guarded = tail == null ? bare : bare.Concat(LeadTiles(tail, parts, spurBelt)).ToArray();
                if (carriedWind != null)
                {
                    var generator = power.PlaceStartupWind(carriedWind, guarded, site.Position, stand, reach);
                    if (generator == null && guarded.Length > bare.Length)
                        generator = power.PlaceStartupWind(carriedWind, bare, site.Position, stand, reach);
                    if (generator == null) continue;
                    generators = new[] { generator };
                    addedPower = 0;
                }
                else
                {
                    generators = power.Plan(guarded, site.Position, stand, reach, out powerDemand, out addedPower);
                    if (generators == null && guarded.Length > bare.Length)
                        generators = power.Plan(bare, site.Position, stand, reach, out powerDemand, out addedPower);
                }
                if (NewExtractor && generators!=null &&
                    (!WindRetirement.Fits(planet.factory,generators) ||
                    !power.MeetsMargin(new FactoryPowerSite { Production=parts.ToArray() },generators))) continue;
                if (generators == null || !addsOutlet && Math.Abs(time - bestTime) <= 0.001 && addedPower >= bestPowerCost)
                    continue;
                if (NewExtractor)
                {
                    var complete=generators.Concat(parts).ToArray();
                    if (!LandingGround.Fits(planet.factory,complete) ||
                        power.Phase==null || !power.Phase.CanBuild(complete)) continue;
                }
                if(!KeepsMiners(planet.factory,generators.Concat(parts).ToArray())) continue;
                bestTime = time;
                bestPowerCost = addedPower;
                bestHasSpur = tail != null;
                if (belt == null) { parts.RemoveAll(part => part.desc.isBelt); tail = null; }
                best = new MinePlan { Parts = generators.Concat(parts).ToArray(), Tail = tail, Stand = stand, PerMinute = rate, MinimumPower = fraction,
                    Approach = approach != null && approach.Length > 0 ? approach : null };
            }
            if (best == null) MineFailure = string.Format("광맥 배치 {0}곳 · 설치 가능 {1}곳 · 접근 가능 {2}곳 · 전력 연결 0곳", sites.Length, fitting, reachable);
            return best;
        }

        private SurfaceWalkMap.Path MineWorkArea(SurfaceWalkMap map, Vector3 center, float clearance, float reach)
        {
            Func<Vector3,bool> canBuild = point => {
                float distance = (center - point).sqrMagnitude;
                return distance >= clearance * clearance && distance < reach * reach;
            };
            Vector3 here;
            if (SurfaceGround.TryStand(planet, player.position, out here) && canBuild(here))
                return new SurfaceWalkMap.Path { Points = new[] {here} };
            var ground = map == null ? null : map.FindWorkArea(center, reach, canBuild);
            return ground ?? SurfaceGround.FlightPath(player, center, reach, canBuild);
        }

        internal static bool IdlePlayerMine(PlanetFactory f)
        {
            return MineSurface(f) && PlayerStock.FromPlayer!=PlayerStock.Policy.None &&
                MineBook(f).Open.Any(x=>SharedReady(f,x) && FactoryStock.Foreign(f,x.Id));
        }

        internal static bool MayAttach(PlanetFactory f,int id)
        {
            if(!AutomationActor.IsCompanion) return true;
            if(!MineWork(f)) return false;
            if(FactoryStock.Generation(f,id)>0) return true;
            MineExit x;
            return MineBook(f).Known.TryGetValue(id,out x) && x.Shared!=null && SharedReady(f,x) && FactoryStock.Foreign(f,id);
        }

        internal static void MarkAttempt(PlanetFactory f,int id,bool shared)
        {
            MineExit x;
            if(!MineBook(f).Known.TryGetValue(id,out x)) return;
            x.Attempt(f);
            if(shared) x.Shared=new int[0];
        }

        // The player can cut the head before the last drone returns.
        internal static void WatchBelt(PlanetFactory f,int id,int belt)
        {
            MinerBook b; MineExit x;
            if(f!=null && id>0 && miners.TryGetValue(f,out b) && b.Known.TryGetValue(id,out x) &&
                x.Shared!=null && !x.Declined && SameMiner(f,x)) x.Shared=x.Shared.Concat(new[]{belt}).ToArray();
        }

        internal static void RestOutlet(PlanetFactory f,int id)
        {
            MineExit x;
            MinerBook b;
            if(miners.TryGetValue(f,out b) && b.Known.TryGetValue(id,out x))
            {
                x.Cooling=true;
                x.FailedAt=GroundNews.Revision(f);
                x.Retry=GameMain.gameTick+216000;
            }
        }

        internal bool RecheckOutlet(MinePlan plan)
        {
            return OpenLane(plan.Parts,plan.Stand,player.mecha.buildArea-2) &&
                plan.Parts.All(p=>GroundBeltClear(p.lpos,p.inputObjId) || (p.lpos.magnitude>planet.realRadius+.5f &&
                    BeltCellClear(p.lpos+p.lpos.normalized*.4f,0)));
        }

        internal bool TurnReady(BuildPreview machine,MinePlan plan,int consumer)
        {
            if(!SurfaceGround.SupportsFacility(planet,machine.desc,machine.lpos,machine.lrot) ||
                !SpurClear(plan.Tail,plan.Parts.ToList()) ||
                !plan.Parts.Where(p=>p.desc.isBelt).All(p=>SurfaceGround.CarriesBelt(planet,p.lpos))) return false;
            var power=new SurfacePower(planet,GameMain.history,consumer);
            return power.CanRunTurn(machine,plan.Parts);
        }

        internal bool SharedMiners;
        internal OutletRepair Blocked;

        internal sealed class OutletRepair
        {
            internal MineExit Exit;
            internal long Generation;
            internal int Ore, Quantity;
            internal ItemProto Belt;
            internal Vector3 Stand;
            internal double Rate;
            internal MinePlan Result;
            internal readonly Dictionary<int,long> Remove=new Dictionary<int,long>();
            internal BuildPreview[] Clearance;

            internal bool Current(PlanetFactory f)
            {
                if(!SameMiner(f,Exit) || Generation<=0 || FactoryStock.Generation(f,Exit.Id)!=Generation ||
                    f.factorySystem==null || f.factorySystem.minerPool==null || f.veinPool==null) return false;
                int n=f.entityPool[Exit.Id].minerId;
                if(n>=f.factorySystem.minerCursor) return false;
                var m=f.factorySystem.minerPool[n];
                if(m.id!=n || m.entityId!=Exit.Id || m.insertTarget!=0 || m.veinCount<=0 || m.veins==null ||
                    m.productCount>0 && m.productId!=Ore || !m.veins.Take(m.veinCount).Any(v=>v>0 && v<f.veinCursor &&
                        f.veinPool[v].id==v && f.veinPool[v].amount>0 && f.veinPool[v].productId==Ore)) return false;
                for(int i=0;i<16;i++)
                {
                    int peer,slot; bool output;
                    f.ReadObjectConn(Exit.Id,i,out output,out peer,out slot);
                    if(peer!=0) return false;
                }
                return true;
            }
        }

        private static BuildPreview[] OutletLane(ItemProto belt,Grid grid,Cell[] route,int slot,int id,BuildPreview machine)
        {
            var lane=MakeBelt(belt,null,route,grid);
            lane[0].input=machine;
            lane[0].inputObjId=id;
            lane[0].inputFromSlot=slot;
            FaceOut(lane);
            return lane;
        }

        private static void FaceOut(BuildPreview[] lane)
        {
            var tail=lane.Last();
            tail.lrot=tail.lrot2=Quaternion.LookRotation(tail.lpos-lane[lane.Length-2].lpos,tail.lpos.normalized);
        }

        private bool OpenLane(BuildPreview[] lane,Vector3 stand,float reach)
        {
            return ConstructionWorksite.CanBuild(stand,lane,reach) && PreservesExits(planet.factory,lane) &&
                LandingGround.Fits(planet.factory,lane) && SpurClear(lane.Last(),lane.ToList());
        }

        // A bend can save even a miner with only the first tile open.
        private BuildPreview[] ShortBend(MineExit x,ItemProto belt,Vector3 stand,float reach)
        {
            if(x==null || x.Slot<0) return null;
            var f=planet.factory;
            int peer,slot; bool output;
            f.ReadObjectConn(x.Id,x.Slot,out output,out peer,out slot);
            var grid=new Grid(planet,x.Position);
            if(peer!=0 || !GroundBeltClear(grid.World(x.Start),x.Id)) return null;
            foreach(int h in OutletHeadings(x.Heading).Skip(1))
            {
                var end=Grid.Step(x.Start,h);
                if(!GroundBeltClear(grid.World(end),0)) continue;
                var lane=OutletLane(belt,grid,new[]{x.Start,end},x.Slot,x.Id,null);
                if(OpenLane(lane,stand,reach)) return lane;
            }
            return null;
        }

        private IEnumerable<int> MinerDetour(OutletRepair job,Grid grid,float reach)
        {
            var x=job.Exit;
            if(!GroundBeltClear(grid.World(x.Start),x.Id)) yield break;
            int levels=BeltLevels();
            var starts=OutletHeadings(x.Heading).Select(h=>new KeyValuePair<Cell,int>(x.Start,h)).ToArray();
            var free=FreeAtHeight(grid,c=>c.Equals(x.Start) || GroundBeltClear(grid.World(c),0),new List<BuildPreview>(),levels);
            foreach(int h in OutletHeadings(x.Heading))
            {
                var goal=x.Start;
                for(int i=0;i<10;i++) goal=Grid.Step(goal,h);
                var route=new BeltRouting.HeightRoute();
                foreach(int step in BeltRouting.FindHeights(starts,new BeltRouting.HeightGoals(goal,h),free,grid.Neighbors,
                    levels,LearnedPatterns.CrossingLevel,LearnedPatterns.RampSteps,360,route,CanLift)) yield return step;
                if(route.Cells==null || route.Cells.Length<2 || route.Cells.Length>24) continue;
                var lane=MakeProfile(job.Belt,null,grid,route);
                if(lane==null) continue;
                lane[0].inputObjId=x.Id;
                lane[0].inputFromSlot=x.Slot;
                FaceOut(lane);
                if(!OpenLane(lane,job.Stand,reach)) continue;
                job.Result=new MinePlan {ExistingMiner=x.Id,Parts=lane,Tail=lane.Last(),Stand=job.Stand,PerMinute=job.Rate};
                yield break;
            }
        }

        private IEnumerable<int> PowerObstacles(Vector3 point)
        {
            var f=planet.factory;
            if(f.hashSystemStatic!=null)
            {
                var ids=new int[128];
                int n=f.hashSystemStatic.GetEntitiesInAreaNonAlloc(point,8,ref ids,f.entityPool);
                for(int i=0;i<n && i<ids.Length;i++) yield return ids[i];
                if(n>0 && n<ids.Length) yield break;
            }
            if(f.powerSystem!=null)
            {
                var ps=f.powerSystem;
                for(int i=1;i<ps.nodeCursor;i++)
                    if(ps.nodePool[i].id==i) yield return ps.nodePool[i].entityId;
            }
        }

        internal IEnumerable<int> RepairRoutes()
        {
            var job=Blocked;
            var x=job.Exit;
            var f=planet.factory;
            float reach=player.mecha.buildArea-2;
            var grid=new Grid(planet,x.Position);
            if(!job.Current(f)) yield break;
            if(x.Slot>=0)
            {
                foreach(int step in MinerDetour(job,grid,reach)) yield return step;
                if(job.Result!=null) yield break;
                var near=new List<int>();
                int scanned=0;
                foreach(int id in PowerObstacles(grid.World(x.Start)))
                {
                    if(++scanned%64==0) yield return 0;
                    if(id<=0 || !GroundNews.Live(f,id)) continue;
                    var e=f.entityPool[id];
                    if((e.protoId==2201 || e.protoId==2203) && e.powerNodeId>0 &&
                        (e.pos-grid.World(x.Start)).sqrMagnitude<64 && FactoryStock.Generation(f,id)>0 &&
                        !AutoBuilder.MotorReserved(f,id) && !LegacyCleanup.PendingNear(f,id)) near.Add(id);
                }
                if(near.Count>0)
                foreach(int h in OutletHeadings(x.Heading))
                {
                    var end=Grid.Step(x.Start,h);
                    foreach(int a in OutletHeadings(h))
                    foreach(int b in a==h ? OutletHeadings(a) : new[]{a})
                    {
                        yield return 0;
                        var third=Grid.Step(end,a);
                        var route=new[]{x.Start,end,third,Grid.Step(third,b)};
                        if(route.Any(c=>!SurfaceGround.CarriesBelt(planet,grid.World(c)))) continue;
                        var lane=OutletLane(job.Belt,grid,route,x.Slot,x.Id,null);
                        if(!ConstructionWorksite.CanBuild(job.Stand,lane,reach) || !PreservesExits(f,lane)) continue;
                        var ids=new HashSet<int>(near.Where(id=>GroundNews.Live(f,id) &&
                            lane.Any(p=>(p.lpos-f.entityPool[id].pos).sqrMagnitude<12.25f)));
                        if(ids.Count==0 || !LandingGround.FitsAfterRecovery(f,lane,ids,true)) continue;
                        foreach(int id in ids.ToArray())
                        {
                            ids.Remove(id);
                            if(ids.Count==0 ? !LandingGround.Fits(f,lane) :
                                !LandingGround.FitsAfterRecovery(f,lane,ids,true)) ids.Add(id);
                        }
                        if(ids.Count==0 || ids.Count>3 || !MuzzleClearance.Layout(f,lane,ids)) continue;
                        if(job.Result!=null && ids.Count>=job.Remove.Count) continue;
                        job.Remove.Clear();
                        foreach(int id in ids) job.Remove.Add(id,FactoryStock.Generation(f,id));
                        job.Clearance=lane;
                        var pair=OutletLane(job.Belt,grid,new[]{x.Start,end},x.Slot,x.Id,null);
                        job.Result=new MinePlan {ExistingMiner=x.Id,Parts=pair,Tail=pair[1],Stand=job.Stand,PerMinute=job.Rate};
                    }
                }
            }
            if(job.Result==null)
                foreach(int step in TurnSites()) yield return step;
        }

        // Survey the same patch with a private copy of its socket counts. Only
        // the old miner is invisible to the clearance proof.
        internal IEnumerable<int> TurnSites()
        {
            var job=Blocked;
            var f=planet.factory;
            var x=job.Exit;
            if(!job.Current(f) || miner==null || miner.ID!=f.entityPool[x.Id].protoId) yield break;
            var m=f.factorySystem.minerPool[f.entityPool[x.Id].minerId];
            var own=new HashSet<int>(m.veins.Take(m.veinCount));
            var local=veins.Where(v=>(v.pos-x.Position).sqrMagnitude<36*36).ToArray();
            for(int i=0;i<local.Length;i++)
                if(own.Contains(local[i].id) && local[i].minerCount>0) local[i].minerCount--;
            var grid=new Grid(planet,x.Position);
            var d=miner.prefabDesc;
            float reach=player.mecha.buildArea-2;
            var power=new SurfacePower(planet,GameMain.history,m.pcId);
            var gone=new HashSet<int>{x.Id};
            var sites=MiningPlacement.Survey(planet,d,local,grid,grid.Cell(x.Position),x.Position,job.Ore,
                LeastRate,job.Quantity,miningSpeed,miningCost,new HashSet<int>(),x.Position,20);
            foreach(var site in sites.Where(s=>s.Veins.Any(own.Contains)).OrderByDescending(s=>s.Veins.Length)
                .ThenBy(s=>s.Distance).Take(96))
            {
                yield return 0;
                if(!Dry(site.Position) || !SurfaceGround.SupportsFacility(planet,d,site.Position,site.Rotation) ||
                    Rejected(site) || !CurrentTargets(site.Veins,own)) continue;
                var machine=Preview(miner,site.Position,site.Rotation);
                machine.parameters=site.Veins;
                machine.paramCount=site.Veins.Length;
                if(!LandingGround.FitsAfterRecovery(f,new[]{machine},gone,false)) continue;
                var g=new Grid(planet,site.Position);
                int slot;
                var cells=MiningPlacement.OutputSpur(g,site.Position,site.Rotation,d.portPoses,i=>true,
                    c=>Dry(g.World(c)),c=>Dry(g.World(c)),out slot);
                if(cells==null) continue;
                var lane=OutletLane(job.Belt,g,cells,slot,0,machine);
                var layout=new[]{machine}.Concat(lane).ToArray();
                if(!LandingGround.FitsAfterRecovery(f,layout,gone,false) ||
                    !KeepsMiners(f,layout,x.Id) || !SpurClear(lane[1],layout.ToList())) continue;
                long work; int cost;
                var supply=power.Plan(layout,site.Position,job.Stand,reach,out work,out cost);
                if(supply==null) continue;
                var all=supply.Concat(layout).ToArray();
                if(supply.Any(p=>!p.desc.isPowerNode || p.desc.isPowerGen && !SurfacePower.IsWind(p.item)) ||
                    !ConstructionWorksite.CanBuild(job.Stand,all,reach) || !KeepsMiners(f,all,x.Id) ||
                    !SpurClear(lane[1],all.ToList()) || !MuzzleClearance.Layout(f,all,gone) ||
                    !LandingGround.FitsAfterRecovery(f,all,gone,true) || !WindRetirement.Fits(f,supply)) continue;
                job.Remove.Clear();
                job.Remove.Add(x.Id,job.Generation);
                job.Clearance=all;
                job.Result=new MinePlan {Parts=all,Tail=lane[1],Stand=job.Stand,PerMinute=Math.Min(
                    LayoutPlanner.BeltPerMinute(job.Belt),ProductionSimulation.MiningPerMinute(d.minerPeriod,miningSpeed,site.Veins.Length))};
                yield break;
            }
        }

        internal bool CurrentTargets(int[] ids,HashSet<int> old)
        {
            var f=planet.factory;
            long reserve=0;
            foreach(int id in ids)
            {
                if(id<=0 || id>=f.veinCursor) return false;
                var v=f.veinPool[id];
                int count=Math.Max(0,v.minerCount-(old.Contains(id) ? 1 : 0));
                if(v.id!=id || v.amount<=0 || v.productId!=Blocked.Ore || count>=ProductionSimulation.MinerSockets) return false;
                reserve+=ProductionSimulation.SharedVeinReserve(v.amount,count);
            }
            return reserve>=Blocked.Quantity*miningCost;
        }

        // A factory follows the mine it is fed from. The first one has no other source, so an idle
        // mine of the player far away would draw it, and all that follow, away from the other ores.
        private static List<Vector3> OwnWorks(PlanetFactory f,out float limit)
        {
            limit=200f;
            var machines=new List<Vector3>();
            var mines=new List<Vector3>();
            for(int i=1;i<f.entityCursor;i++)
            {
                var e=f.entityPool[i];
                if(e.id!=i || e.assemblerId<=0 && e.minerId<=0 || FactoryStock.Generation(f,i)<=0) continue;
                (e.assemblerId>0 ? machines : mines).Add(e.pos);
            }
            if(machines.Count>0) return machines;
            limit=80f;
            if(mines.Count==0) mines.Add(AutomationActor.Current.position);
            return mines;
        }

        private MinePlan ConnectMiningOutput(int item, int quantity, ItemProto belt, SurfaceWalkMap walk, float reach)
        {
            var factory = planet.factory;
            if(AutomationActor.IsCompanion && !MineWork(factory)) return null;
            var book=MineSurface(factory) ? MineBook(factory) : null;
            var system = factory.factorySystem;
            MinePlan best = null;
            double bestTime = double.PositiveInfinity;
            List<Vector3> works=null;
            float spurLimit=0;
            bool distant=false;
            for (int i = 1; i < system.minerCursor; i++)
            {
                var m = system.minerPool[i];
                if (m.id != i || m.type != EMinerType.Vein || m.insertTarget != 0 || m.veins == null ||
                    m.entityId <= 0 || m.entityId >= factory.entityCursor || m.period <= 0) continue;
                var entity = factory.entityPool[m.entityId];
                if (entity.id != m.entityId || entity.minerId != i || entity.stationId != 0) continue;
                MineExit exit=null;
                if(book!=null) book.Known.TryGetValue(entity.id,out exit);
                if(AutomationActor.IsCompanion)
                {
                    if(SharedMiners ? !SharedReady(factory,exit) || !FactoryStock.Foreign(factory,entity.id) :
                        FactoryStock.Generation(factory,entity.id)<=0) continue;
                    if(exit!=null && !exit.Ready(factory)) continue;
                }
                else if (OwnMiners && FactoryStock.Generation(factory,entity.id)<=0 ||
                    PlayerStock.FromPlayer==PlayerStock.Policy.None && FactoryStock.Foreign(factory,entity.id)) continue;
                if (factory.veinPool == null) continue;
                var covered = m.veins.Take(m.veinCount).Where(v => v > 0 && v < factory.veinCursor && factory.veinPool[v].id == v &&
                    factory.veinPool[v].amount > 0).ToArray();
                if (covered.Length == 0 || covered.Any(v => factory.veinPool[v].productId != item) ||
                    covered.Sum(v => ProductionSimulation.SharedVeinReserve(factory.veinPool[v].amount,
                        Math.Max(0, factory.veinPool[v].minerCount - 1))) < quantity * miningCost)
                    continue;
                // Without a belt the queue is full and the game throttles it to two percent.
                double rate = Math.Min(LayoutPlanner.BeltPerMinute(belt), 3600.0 * Math.Floor(m.speed * (m.speedDamper > 0 ? 1.0 : 0.0) *
                    FactorySurvey.NetworkFraction(factory.powerSystem, m.pcId, m.entityId) * miningSpeed * covered.Length) / m.period);
                if (rate <= 0 || rate+0.0001<LeastRate) continue;
                if(SharedMiners && AutomationActor.IsCompanion)
                {
                    if(works==null) works=OwnWorks(factory,out spurLimit);
                    float near=works.Min(p=>(p-entity.pos).magnitude);
                    if(near>spurLimit)
                    {
                        if(!distant) Debug.Log("DSP Layout Planner site search: outlet player too far miner="+entity.id+" ore="+item+
                            " meters="+(int)near+" limit="+(int)spurLimit+" tick="+GameMain.gameTick);
                        distant=true;
                        continue;
                    }
                }
                var machine = Preview(LDB.items.Select(entity.protoId), entity.pos, entity.rot);
                Vector3 stand; float walked;
                if (!walk.TryApproach(entity.pos, Clearance(machine.desc) + 1.5f, out stand, out walked)) continue;
                double time = MiningPlacement.Seconds(quantity, rate, walked, player.mecha.walkSpeed);
                if (time >= bestTime) continue;
                var parts = new List<BuildPreview>();
                var tail = AddBootstrapBelt(machine, belt, new Grid(planet, entity.pos), stand, reach, parts, entity.id);
                if(tail!=null)
                {
                    parts[0].input=null;
                    parts[0].inputObjId=entity.id;
                }
                if(tail==null || (ProcessRouting || OwnMiners || SharedMiners) && !SpurClear(tail,parts) ||
                    !KeepsMiners(factory,parts.ToArray()) || (OwnMiners || SharedMiners) && !LandingGround.Fits(factory,parts.ToArray()))
                {
                    if(!OwnMiners && !SharedMiners) continue;
                    var bend=ShortBend(exit,belt,stand,reach);
                    if(bend==null)
                    {
                        if(OwnMiners && exit!=null && Blocked==null)
                            Blocked=new OutletRepair { Exit=exit,Generation=FactoryStock.Generation(factory,entity.id),Ore=item,
                                Quantity=quantity,Belt=belt,Stand=stand,Rate=rate };
                        continue;
                    }
                    Debug.Log("DSP Layout Planner site search: outlet blocked miner="+entity.id+" by=straight path, bent start");
                    parts=bend.ToList();
                    tail=bend.Last();
                }
                bestTime = time;
                best = new MinePlan { ExistingMiner = entity.id, Parts = parts.ToArray(), Tail = tail, Stand = stand, PerMinute = rate };
            }
            return best;
        }

        internal bool AddReceiverBelt(BuildPreview receiver, ItemProto belt, Grid grid, Vector3 stand, float reach,
            List<BuildPreview> parts)
        {
            var free = new Dictionary<BeltRouting.Cell,bool>();
            var empty = new List<BuildPreview>();
            for (int i = 0; i < receiver.desc.portPoses.Length; i++)
            {
                Pose port = receiver.desc.portPoses[i];
                BeltRouting.Cell cell;
                int heading;
                if (!grid.TryPort(receiver.lpos + receiver.lrot * port.position,receiver.lrot * port.forward,out cell,out heading)) continue;
                int count = SocketCells(grid,cell,heading,receiver).Count + 2;
                if (count > 10) continue;
                var path = new List<BeltRouting.Cell>();
                while (path.Count < count && IsOpen(cell,grid,free,empty,stand,reach))
                {
                    path.Add(cell);
                    cell = Grid.Step(cell,heading);
                }
                if (path.Count != count || !OutsideFacility(grid.World(path[count-1]),receiver,0.5f)) continue;
                var lane = MakeBelt(belt,null,path.ToArray(),grid);
                lane[0].input = receiver;
                lane[0].inputFromSlot = i;
                lane[count-1].lrot = lane[count-1].lrot2 = lane[count-2].lrot;
                parts.AddRange(lane);
                return true;
            }
            return false;
        }

        private BuildPreview AddBootstrapBelt(BuildPreview machine, ItemProto belt, Grid grid, Vector3 stand, float reach,
            List<BuildPreview> parts, int existingEntity = 0)
        {
            var free = new Dictionary<BeltRouting.Cell, bool>();
            var freeBeyondPort = new Dictionary<BeltRouting.Cell, bool>();
            var obstacles = new List<BuildPreview>();
            int slot;
            var route = MiningPlacement.OutputSpur(grid, machine.lpos, machine.lrot, machine.desc.portPoses, i =>
            {
                if (existingEntity == 0) return true;
                bool output; int linked, linkedSlot;
                planet.factory.ReadObjectConn(existingEntity, i, out output, out linked, out linkedSlot);
                return linked == 0;
            }, c => IsOpen(c, grid, free, obstacles, stand, reach, existingEntity), c => IsOpen(c, grid, freeBeyondPort, parts, stand, reach), out slot);
            if (route == null) return null;
            BuildPreview[] lane = MakeBelt(belt, null, route, grid);
            lane[0].input = machine;
            lane[0].inputFromSlot = slot;
            lane[1].lrot = lane[1].lrot2 = Quaternion.LookRotation(lane[1].lpos - lane[0].lpos, lane[1].lpos.normalized);
            parts.AddRange(lane);
            return lane[1];
        }

        internal ExportExpansion PlanExport(BuildPreview station, ItemProto belt, int item, double desired, int minerLimit, int beltLimit,
            Vector3 approach, float reach)
        {
            if (miner == null || minerLimit <= 0 || beltLimit <= 0 || !HasOre(item))
                return null;
            var grid = new Grid(planet, station.lpos);
            var occupied = new List<BuildPreview> { station };
            var added = new List<BuildPreview>();
            var used = new HashSet<int>();
            var connected = new HashSet<int>();
            double rate = 0;
            // Ports are independent, so every added lane reserves a different port and vein set.
            for (int lane = 0; lane < minerLimit && (lane == 0 || rate + 0.0001 < desired); lane++)
            {
                BuildPreview[] best = null;
                int bestPort = -1;
                double bestRate = 0;
                var obstacles = occupied.Where(part => part != station).ToList();
                var open = new Dictionary<BeltRouting.Cell, bool>();
                var sites = OreSites(grid, grid.Cell(station.lpos), station.lpos, item, 0, 0, used, approach, reach)
                    .Where(site => Dry(site.Position) && FreeForFacility(site.Position, site.Rotation, miner.prefabDesc, occupied) &&
                        SurfaceGround.SupportsFacility(planet, miner.prefabDesc, site.Position, site.Rotation)).ToArray();
                for (int index = 0; index < station.desc.portPoses.Length; index++)
                {
                    if (connected.Contains(index))
                        continue;
                    Pose port = station.desc.portPoses[index];
                    Vector3 world = station.lpos + station.lrot * port.position;
                    Vector3 outward = station.lrot * port.forward;
                    BeltRouting.Cell goal = grid.Cell(world + outward * 1.1f);
                    Vector3 pathEnd = grid.World(goal);
                    Vector3 offset = pathEnd - world;
                    if (offset.magnitude < 0.45f || offset.magnitude > 1.9f || Vector3.Dot(offset.normalized, outward) < 0.7f)
                        continue;
                    int heading = grid.Heading(goal, outward);
                    var socket = SocketCells(grid, goal, heading, station);
                    Func<BeltRouting.Cell, bool> available = cell => IsOpen(cell, grid, open, obstacles, approach, reach) &&
                        (socket.Contains(cell) || OutsideFacility(grid.World(cell), station, 0.5f));
                    if (!available(goal))
                        continue;
                    int arrival = heading ^ 2;
                    foreach (MinerSite site in sites.OrderByDescending(site => site.Veins.Length).ThenBy(site => grid.Cell(site.Position).Distance(goal))
                        .ThenByDescending(site => site.Reserve).Take(18))
                    {
                        double mined = ProductionSimulation.MiningPerMinute(miner.prefabDesc.minerPeriod, miningSpeed, site.Veins.Length);
                        double laneRate = LogisticsSimulation.MiningLaneRate(mined, LayoutPlanner.BeltPerMinute(belt), 1);
                        if (laneRate + 0.0001 < bestRate)
                            continue;
                        BuildPreview[] path = RouteExportPort(site, station, belt, index, world, goal, arrival, grid, available, beltLimit);
                        if (path == null || best != null && Math.Abs(laneRate - bestRate) < 0.0001 && path.Length >= best.Length)
                            continue;
                        best = path;
                        bestPort = index;
                        bestRate = laneRate;
                    }
                }
                if (best == null)
                    break;
                connected.Add(bestPort);
                foreach (int vein in best[0].parameters)
                    used.Add(vein);
                occupied.AddRange(best);
                added.AddRange(best);
                beltLimit -= best.Length - 1;
                rate += bestRate;
            }
            return rate > 0 ? new ExportExpansion { Parts = added.ToArray(), PerMinute = rate } : null;
        }

        private BuildPreview[] RouteExportPort(MinerSite site, BuildPreview station, ItemProto belt, int stationPort, Vector3 portPosition,
            BeltRouting.Cell goal, int arrival, Grid grid, Func<BeltRouting.Cell, bool> open, int beltLimit)
        {
            BuildPreview[] best = null;
            PrefabDesc desc = miner.prefabDesc;
            for (int index = 0; index < desc.portPoses.Length; index++)
            {
                Pose port = desc.portPoses[index];
                Vector3 world = site.Position + site.Rotation * port.position;
                Vector3 forward = site.Rotation * port.forward;
                BeltRouting.Cell start = grid.Cell(world + forward * 1.1f);
                Vector3 offset = grid.World(start) - world;
                if (offset.magnitude < 0.45f || offset.magnitude > 1.9f || Vector3.Dot(offset.normalized, forward) < 0.7f || !open(start))
                    continue;
                float safe = Clearance(desc) + 0.35f;
                int heading = grid.Heading(start, forward);
                BeltRouting.Cell[] route = FindRoute(grid, start, heading, goal, cell =>
                    (grid.World(cell) - site.Position).sqrMagnitude >= safe * safe && open(cell), arrival);
                if (route == null || route.Length > beltLimit || best != null && route.Length + 1 >= best.Length)
                    continue;

                BuildPreview source = Preview(miner, site.Position, site.Rotation);
                source.parameters = site.Veins;
                source.paramCount = site.Veins.Length;
                BuildPreview[] belts = MakeBelt(belt, station, route, grid);
                belts[0].input = source;
                belts[0].inputFromSlot = index;
                BuildPreview tail = belts[belts.Length - 1];
                tail.outputToSlot = stationPort;
                Vector3 facing = Vector3.ProjectOnPlane(portPosition - tail.lpos, tail.lpos.normalized).normalized;
                tail.lrot = tail.lrot2 = Quaternion.LookRotation(facing, tail.lpos.normalized);
                best = new[] { source }.Concat(belts).ToArray();
            }
            return best;
        }

        internal static bool OutsideFacility(Vector3 position, BuildPreview facility, float clearance = 0.1f)
        {
            ColliderData collider = facility.desc.buildCollider;
            Vector3 center = facility.lpos + facility.lrot * collider.pos;
            Vector3 offset = Quaternion.Inverse(facility.lrot * collider.q) * (position - center);
            return Math.Abs(offset.x) >= collider.ext.x + clearance || Math.Abs(offset.z) >= collider.ext.z + clearance;
        }

        internal static HashSet<BeltRouting.Cell> SocketCells(Grid grid, BeltRouting.Cell first, int heading, BuildPreview hub)
        {
            // The ILS sockets lie inside its rectangular build footprint. Reserve only
            // the straight segment in front of this socket until it exits that footprint.
            var socket = new HashSet<BeltRouting.Cell>();
            for (var cell = first; grid.Contains(cell) && !OutsideFacility(grid.World(cell), hub, 0.5f); cell = Grid.Step(cell,heading))
                socket.Add(cell);
            return socket;
        }

        private BuildPreview[] FindFluidSource(BuildPreview head, int item, double rate, long needed, List<BuildPreview> occupied,
            HashSet<int> used, Vector3 approach, float reach)
        {
            var grid = new Grid(planet, head.lpos, head.output.lpos - head.lpos);
            if (grid.Cell(head.output.lpos).X <= 0)
                return null;
            if (oilExtractor != null && HasOil(item))
            {
                var sites = OilSites(grid, item, rate, needed, used, approach, reach);
                var oil = RouteSource(oilExtractor, head, grid, sites, occupied, approach, reach);
                if (oil != null) return oil;
            }
            if (waterPump == null || !HasWater(item) || ProductionSimulation.MiningPerMinute(waterPump.prefabDesc.minerPeriod, miningSpeed, 1) < rate)
                return null;
            return RouteSource(waterPump, head, grid, WaterSites(grid, approach, reach, 15), occupied, approach, reach);
        }

        private List<MinerSite> OilSites(Grid grid, int item, double rate, long needed, HashSet<int> used, Vector3 approach, float reach)
        {
            var goal = new BeltRouting.Cell(-1, 0);
            var candidates = new List<MinerSite>();
            foreach (VeinData well in veins.Where(vein => vein.type == EVeinType.Oil && vein.productId == item &&
                vein.minerCount == 0 && !used.Contains(vein.id) && OilRate(vein, needed) >= rate))
            {
                Vector3 position = planet.aux.Snap(well.pos, true);
                BeltRouting.Cell cell = grid.Cell(position);
                if ((position - approach).sqrMagnitude > reach * reach || !grid.Contains(cell))
                    continue;
                for (int angle = 0; angle < 360; angle += 90)
                    candidates.Add(new MinerSite
                    {
                        Position = position, Rotation = Maths.SphericalRotation(position, angle), Yaw = angle,
                        Veins = new[] { well.id }, Distance = cell.Distance(goal), Reserve = well.amount
                    });
            }
            return candidates;
        }

        private List<MinerSite> WaterSites(Grid grid, Vector3 approach, float reach, int radius)
        {
            var candidates = new List<MinerSite>();
            foreach(int step in WaterSteps(grid,approach,reach,radius,candidates)) { }
            return candidates;
        }
        private IEnumerable<int> WaterSteps(Grid grid,Vector3 approach,float reach,int radius,List<MinerSite> candidates)
        {
            var goal = new BeltRouting.Cell(-1, 0);
            // Check for a shoreline by sampling both surfaces before matching the exact pump footprint.
            PrefabDesc desc = waterPump.prefabDesc;
            for (int y = -radius; y <= radius; y += 2)
            {
                yield return 1;
                for (int x = -radius - 3; x <= radius - 3; x += 2)
                {
                    var cell = new BeltRouting.Cell(x, y);
                    if (!grid.Contains(cell))
                        continue;
                    Vector3 floor = grid.World(cell);
                    if ((floor - approach).sqrMagnitude > reach * reach ||
                        Dry(grid.World(new BeltRouting.Cell(x + 2, y))) == Dry(grid.World(new BeltRouting.Cell(x - 2, y))) &&
                        Dry(grid.World(new BeltRouting.Cell(x, y + 2))) == Dry(grid.World(new BeltRouting.Cell(x, y - 2))))
                        continue;
                    for (int dy = 0; dy <= 1; dy++)
                        for (int dx = 0; dx <= 1; dx++)
                            for (int angle = 0; angle < 360; angle += 90)
                            {
                                var candidate = new BeltRouting.Cell(x + dx, y + dy);
                                Vector3 position = grid.World(candidate);
                                Quaternion rotation = Maths.SphericalRotation(position, angle);
                                if (!grid.Contains(candidate) || !MatchesWaterFootprint(desc, position, rotation))
                                    continue;
                                candidates.Add(new MinerSite
                                {
                                    Position = position, Rotation = rotation, Yaw = angle, Veins = new int[0], Distance = candidate.Distance(goal)
                                });
                            }
                }
            }
        }

        private bool MatchesWaterFootprint(PrefabDesc desc, Vector3 position, Quaternion rotation)
        {
            // Shoreline interpolation in the physics mesh can straddle
            // a bank. Check the terrain at each pad and intake as well.
            float surfaceHeight=planet.radius+planet.waterHeight;
            foreach (Vector3 point in desc.landPoints)
            {
                Vector3 land = position + rotation * new Vector3(point.x, 0f, point.z);
                if (!Dry(land) || planet.data!=null && planet.data.QueryHeight(land.normalized)<=surfaceHeight)
                    return false;
            }
            foreach (Vector3 point in desc.waterPoints)
            {
                Vector3 water = position + rotation * new Vector3(point.x, planet.waterHeight, point.z);
                Vector3 up = water.normalized;
                if (planet.data!=null && planet.data.QueryHeight(up)>=surfaceHeight-0.27f) return false;
                if (AutomationActor.Away)
                {
                    if (planet.waterItemId==0 || planet.data==null ||
                        planet.radius+planet.waterHeight-planet.data.QueryModifiedHeight(up)<=0.27f) return false;
                    continue;
                }
                var ray = new Ray(water + up * 3f, -up);
                RaycastHit surface, ground;
                if (!Physics.Raycast(ray, out surface, 5f, 1 << (int)Layer.Water, QueryTriggerInteraction.Collide) ||
                    (Physics.Raycast(ray, out ground, 5f, (1 << (int)Layer.Terrain) | (1 << (int)Layer.Platform), QueryTriggerInteraction.Collide) &&
                        ground.distance - surface.distance <= 0.27f))
                    return false;
            }
            return desc.waterPoints.Length > 0;
        }

        private BuildPreview[] RouteSource(ItemProto equipment, BuildPreview head, Grid grid, List<MinerSite> candidates,
            List<BuildPreview> occupied, Vector3 approach, float reach)
        {
            var quote=new LinkQuote();
            foreach(int step in RouteSourceSteps(equipment,head,grid,candidates,occupied,approach,reach,quote)) { }
            return quote.Path;
        }
        private IEnumerable<int> RouteSourceSteps(ItemProto equipment, BuildPreview head, Grid grid, List<MinerSite> candidates,
            List<BuildPreview> occupied, Vector3 approach, float reach, LinkQuote quote)
        {
            PrefabDesc desc = equipment.prefabDesc;
            BeltRouting.Cell goal = new BeltRouting.Cell(-1, 0);
            var tried = new HashSet<Tuple<BeltRouting.Cell, int>>();
            var free = new Dictionary<BeltRouting.Cell, bool>();
            BuildPreview[] best = null;
            long largestReserve = 0;
            var reserve=desc.veinMiner?MiningDistrict.In(planet.factory):null;
            double bestScore=double.PositiveInfinity;
            int afloat=0;
            Func<MinerSite,double> access=site=>reserve==null ? 0 :
                12.0/Math.Max(1,site.Veins.Length)+reserve.Loss(site.Position,4.5f,site.Veins);
            foreach (MinerSite site in candidates.OrderBy(value => value.Distance+access(value)).ThenByDescending(value => value.Reserve))
            {
                if (!tried.Add(Tuple.Create(grid.Cell(site.Position), site.Yaw)))
                    continue;
                if (tried.Count-afloat > 24 || (best != null && site.Distance+access(site)>bestScore+6))
                    break;
                if ((site.Position - approach).sqrMagnitude > reach * reach ||
                    (desc.minerType != EMinerType.Water && !Dry(site.Position)) || !FreeForFacility(site.Position, site.Rotation, desc, occupied))
                    continue;
                // The game wants ground under every foot, not only in the middle.
                if (desc.minerType != EMinerType.Water && !SurfaceGround.SupportsFacility(planet,desc,site.Position,site.Rotation))
                {
                    afloat++;
                    NoteAfloat(equipment,site.Position);
                    if ((afloat&7)==0) yield return 1;
                    continue;
                }

                for (int portIndex = 0; portIndex < desc.portPoses.Length; portIndex++)
                {
                    Pose port = desc.portPoses[portIndex];
                    Vector3 portPosition = site.Position + site.Rotation * port.position;
                    Vector3 forward = site.Rotation * port.forward;
                    BeltRouting.Cell start;
                    int heading;
                    if (!grid.TryPort(portPosition, forward, out start, out heading) ||
                        !IsOpen(start, grid, free, occupied, approach, reach))
                        continue;

                    yield return 1;
                    float safe = Clearance(desc) + 0.35f;
                    if(!grid.Contains(goal)) continue;
                    BeltRouting.Cell[] route=null;
                    foreach(var cells in BeltRouting.FindSteps(start,heading,goal,0,cell =>
                        (grid.World(cell) - site.Position).sqrMagnitude >= safe * safe &&
                        IsOpen(cell, grid, free, occupied, approach, reach),720,grid.Neighbors,96))
                    {
                        if(cells==null) yield return 1;
                        else route=cells;
                    }
                    if (route==null || route.Length>64 || route.Distinct().Count()!=route.Length)
                        continue;
                    double score=route.Length+access(site);
                    if(reserve!=null)
                        foreach(var cell in route) score+=reserve.Loss(grid.World(cell),0.4f,site.Veins);
                    if (best == null || score < bestScore || (score==bestScore && site.Reserve > largestReserve))
                    {
                        best = MakeFeeder(equipment, head, route, grid, site, portIndex);
                        bestScore=score;
                        largestReserve = site.Reserve;
                    }
                }
            }
            quote.Path=best;
        }

        private static long afloatNote=-1;
        private static void NoteAfloat(ItemProto equipment, Vector3 at)
        {
            long now=GameMain.gameTick;
            if (afloatNote>=0 && now>=afloatNote && now<afloatNote+18000) return;
            afloatNote=now;
            Debug.Log("DSP Layout Planner site search: miner foot over water tick="+now+" item="+equipment.ID+" at="+at.ToString("F2"));
        }

        private static BuildPreview[] MakeFeeder(ItemProto equipment, BuildPreview head, BeltRouting.Cell[] route, Grid grid, MinerSite site, int port)
        {
            BuildPreview mining = Preview(equipment, site.Position, site.Rotation);
            mining.parameters = site.Veins;
            mining.paramCount = site.Veins.Length;
            BuildPreview[] belt = MakeBelt(head.item, head, route, grid);
            belt[0].input = mining;
            belt[0].inputFromSlot = port;
            return new[] { mining }.Concat(belt).ToArray();
        }

        private static BeltRouting.Cell[] FindRoute(Grid grid, BeltRouting.Cell start, int heading, BeltRouting.Cell goal,
            Func<BeltRouting.Cell, bool> open, int arrival = 0)
        {
            if (!grid.Contains(goal))
                return null;
            BeltRouting.Cell[] route = BeltRouting.Find(start, heading, goal, arrival, open, 720, grid.Neighbors);
            return route != null && route.Length <= 64 && route.Distinct().Count() == route.Length ? route : null;
        }

        internal static BuildPreview[] MakeBelt(ItemProto item, BuildPreview output, BeltRouting.Cell[] route, Grid grid)
        {
            var feeder = new BuildPreview[route.Length];
            for (int i = route.Length - 1; i >= 0; i--)
            {
                Vector3 position = grid.World(route[i]);
                Vector3 next = output == null ? grid.World(new BeltRouting.Cell(route[i].X + 1, route[i].Y)) : output.lpos;
                // The approach and exit retain a heading along a vertical
                // column. A repeated map cell has no horizontal direction.
                if(i+1<route.Length && route[i].Equals(route[i+1]))
                {
                    int exit=i+1;
                    while(exit<route.Length && route[i].Equals(route[exit]))exit++;
                    if(exit>=route.Length)throw new InvalidOperationException("A belt lift requires a level exit.");
                    next=grid.World(route[exit]);
                }
                Vector3 forward = Vector3.ProjectOnPlane(next - position, position.normalized).normalized;
                BuildPreview belt = Preview(item, position, Quaternion.LookRotation(forward, position.normalized));
                belt.output = output;
                belt.outputToSlot = 1;
                belt.inputToSlot = 1;
                feeder[i] = belt;
                output = belt;
            }
            return feeder;
        }

        private static BuildPreview Preview(ItemProto item, Vector3 position, Quaternion rotation)
        {
            return new BuildPreview
            {
                item = item, desc = item.prefabDesc, lpos = position, lpos2 = position, lrot = rotation, lrot2 = rotation,
                condition = EBuildCondition.Ok, parameters = new int[0]
            };
        }

        private bool IsOpen(BeltRouting.Cell cell, Grid grid, Dictionary<BeltRouting.Cell, bool> free,
            List<BuildPreview> occupied, Vector3 approach, float reach, int connectedEntity = 0, PlanArea area = null)
        {
            if (!grid.Contains(cell))
                return false;
            bool clear;
            if (free.TryGetValue(cell, out clear))
                return clear;
            Vector3 world = grid.World(cell);
            clear = (world - approach).sqrMagnitude <= reach * reach && ClearInlet(world) && (area==null ? ClearsPlan(world,occupied) : area.Clear(world)) &&
                    GroundBeltClear(world,connectedEntity);
            free.Add(cell, clear);
            return clear;
        }

        // A route sees a fixed plan, even if construction elsewhere changes. Cache only
        // this plan's geometry. Terrain and live entities still use the revision-aware map.
        private sealed class PlanArea
        {
            private struct Obstacle
            {
                internal Vector3 Point;
                internal float Squared;
            }
            private readonly List<BuildPreview> parts;
            private Obstacle[] points;
            private Vector3 low,high;
            private int count,queries;

            internal PlanArea(List<BuildPreview> occupied) { parts=occupied; }

            private void Add(Vector3 p,float radius)
            {
                points[count++]=new Obstacle { Point=p,Squared=radius*radius };
                // Leave a margin for single-precision rounding at a cell boundary.
                float r=radius+0.001f;
                low.x=Math.Min(low.x,p.x-r); low.y=Math.Min(low.y,p.y-r); low.z=Math.Min(low.z,p.z-r);
                high.x=Math.Max(high.x,p.x+r); high.y=Math.Max(high.y,p.y+r); high.z=Math.Max(high.z,p.z+r);
            }

            internal bool Clear(Vector3 p)
            {
                if (points==null)
                {
                    if (++queries<6 || parts.Count<3) return ClearsPlan(p,parts);
                    points=new Obstacle[parts.Count*2];
                    low=high=parts[0].lpos;
                    foreach (var part in parts)
                    {
                        float radius=Clearance(part.desc)+0.36f;
                        Add(part.lpos,radius);
                        if(part.desc.isInserter) Add(part.lpos2,radius);
                    }
                }
                if (p.x<low.x || p.x>high.x || p.y<low.y || p.y>high.y || p.z<low.z || p.z>high.z) return true;
                for(int i=0;i<count;i++)
                {
                    float dx=points[i].Point.x-p.x;
                    if(dx*dx>=points[i].Squared) continue;
                    float dy=points[i].Point.y-p.y, dz=points[i].Point.z-p.z;
                    if(dx*dx+dy*dy+dz*dz<points[i].Squared) return false;
                }
                return true;
            }
        }

        // Avoid a closure and a boxed enumerator for every newly visited
        // tile. Keep both sorter ends in the test before probing the terrain.
        private static bool ClearsPlan(Vector3 point, List<BuildPreview> occupied)
        {
            foreach (var part in occupied)
            {
                float safe = Clearance(part.desc) + 0.36f;
                if ((part.lpos - point).sqrMagnitude < safe * safe ||
                    (part.desc.isInserter && (part.lpos2 - point).sqrMagnitude < safe * safe)) return false;
            }
            return true;
        }

        // Adjacent blueprints and multiple ramps revisit the same world cells.
        // Detached planners on one factory share an exact-coordinate cache. Unity
        // collider queries and attachment exceptions always use the full probe.
        private sealed class BeltMap
        {
            private struct Slot
            {
                internal Vector3 Center;
                internal int Stamp;
                internal bool Ground;
            }
            // Four ways per bucket, 1 MiB per factory that actually routes remotely.
            private const int BucketBits=16;
            private readonly Slot[] cells=new Slot[4<<BucketBits];
            private SurfaceGround.SiteState state;
            private int generation, replace;

            internal bool Clear(SurfaceSupply survey,Vector3 center,bool ground=false)
            {
                var factory=survey.planet.factory;
                if(!state.Matches(factory))
                {
                    state=new SurfaceGround.SiteState(factory);
                    if(generation==int.MaxValue)
                    {
                        Array.Clear(cells,0,cells.Length);
                        generation=0;
                    }
                    generation++;
                }
                uint hash=unchecked((uint)center.GetHashCode()*2654435761u);
                if(ground) hash^=0x9e3779b9u;
                int start=(int)(hash>>(32-BucketBits))*4;
                int free=start;
                for(;free<start+4;free++)
                {
                    int stamp=cells[free].Stamp;
                    if(stamp!=generation && stamp!=-generation) break;
                    if(cells[free].Ground!=ground || !cells[free].Center.Equals(center)) continue;
                    survey.ReusedTiles++;
                    return stamp>0;
                }
                bool clear=ground ? SurfaceGround.CarriesBelt(survey.planet,center) &&
                    ConstructionClearance.RemoteBeltFits(factory,center+center.normalized*.4f,0) :
                    ConstructionClearance.RemoteBeltFits(factory,center,0);
                if(free==start+4) free=start+(unchecked(replace++)&3);
                cells[free]=new Slot {Center=center, Ground=ground, Stamp=clear ? generation : -generation};
                return clear;
            }
        }
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<PlanetFactory,BeltMap> beltMaps=
            new System.Runtime.CompilerServices.ConditionalWeakTable<PlanetFactory,BeltMap>();
        private BeltMap beltSpace;
        internal int BeltChecks { get; private set; }
        internal int ReusedTiles { get; private set; }

        // Keep the exact unraised point in the key. Ground and elevated routes can
        // occupy the same coordinates, but only a ground route asks what is below.
        private bool GroundBeltClear(Vector3 point,int connectedEntity)
        {
            if(connectedEntity!=0 || !AutomationActor.Away || ++BeltChecks<64)
                return SurfaceGround.CarriesBelt(planet,point) && TestBeltCell(point+point.normalized*.4f,connectedEntity);
            if(beltSpace==null) beltSpace=beltMaps.GetOrCreateValue(planet.factory);
            return beltSpace.Clear(this,point,true);
        }

        private bool BeltCellClear(Vector3 center,int connectedEntity)
        {
            if(connectedEntity!=0 || !AutomationActor.Away || ++BeltChecks<64)
                return TestBeltCell(center,connectedEntity);
            if(beltSpace==null) beltSpace=beltMaps.GetOrCreateValue(planet.factory);
            return beltSpace.Clear(this,center);
        }

        // This small cache only replaces the local obstacle-index probe.
        // Never reuse the raycast, physics, capsule, attachment or plan result.
        private struct TileResult
        {
            internal Vector3 Center;
            internal int Stamp;
        }
        private sealed class LocalTiles
        {
            private readonly TileResult[] cells=new TileResult[4096];
            private int revision;
            private Player actor;
            private SurfaceGround.SiteState state;

            internal bool Clear(PlanetFactory f,Vector3 center)
            {
                if(actor!=AutomationActor.Current || !state.Matches(f))
                {
                    actor=AutomationActor.Current;
                    state=new SurfaceGround.SiteState(f);
                    if(revision==int.MaxValue) { Array.Clear(cells,0,cells.Length); revision=0; }
                    revision++;
                }
                int i=(int)(unchecked((uint)center.GetHashCode()*2654435761u)>>20);
                int stamp=cells[i].Stamp;
                if(PlanCost.Enabled) PlanCost.TileChecks++;
                if((stamp==revision || stamp==-revision) && cells[i].Center.Equals(center))
                {
                    if(PlanCost.Enabled) PlanCost.TileHits++;
                    return stamp>0;
                }
                bool clear=ConstructionClearance.BeltFits(f,center,0);
                cells[i]=new TileResult { Center=center,Stamp=clear ? revision : -revision };
                return clear;
            }
        }
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<PlanetFactory,LocalTiles> localMaps=
            new System.Runtime.CompilerServices.ConditionalWeakTable<PlanetFactory,LocalTiles>();
        private LocalTiles localTiles;

        private bool LocalTile(PlanetFactory f,Vector3 center,int attached,bool away)
        {
            if(attached!=0 || away || f==null || !AutomationActor.IsCompanion || planet!=GameMain.localPlanet)
                return LandingGround.BeltFits(f,center,attached);
            if(!LandingGround.ClearCapsuleTile(f,center)) return false;
            if(localTiles==null) localTiles=localMaps.GetOrCreateValue(f);
            return localTiles.Clear(f,center);
        }

        private bool TestBeltCell(Vector3 center, int connectedEntity)
        {
            bool away=AutomationActor.Away;
            if (!LocalTile(planet.factory, center, connectedEntity,away)) return false;
            const int mask = (1 << (int)Layer.BuildingCollider) | (1 << (int)Layer.Vein) | (1 << (int)Layer.Prebuild);
            if (away) return !ConstructionClearance.CheckSphere(center,0.48f,mask,QueryTriggerInteraction.Collide,connectedEntity);
            if (!ConstructionClearance.CheckSphere(center, 0.48f, mask, QueryTriggerInteraction.Collide)) return true;
            if (connectedEntity == 0) return false;
            // A mine's port can lie inside its own collider. Only the directly attached
            // tile may overlap that mine. Other buildings, veins and pending works still block it.
            foreach (var hit in Physics.OverlapSphere(center, 0.48f, mask, QueryTriggerInteraction.Collide))
            {
                ColliderData data;
                if (!planet.physics.GetColliderData(hit, out data) || data.objType != EObjectType.Entity || data.objId != connectedEntity)
                    return false;
            }
            return true;
        }

        private bool FreeForFacility(Vector3 position, Quaternion rotation, PrefabDesc desc, List<BuildPreview> occupied)
        {
            float radius=Clearance(desc);
            foreach(var part in occupied)
            {
                float span=radius+Clearance(part.desc);
                if((part.lpos-position).magnitude<span || part.desc.isInserter && (part.lpos2-position).magnitude<span)
                    return false;
            }
            if (!ClearMiner(planet.factory,desc,position) || !MuzzleClearance.Fits(planet.factory,desc,position,rotation) ||
                !LandingGround.FacilityFits(planet.factory,desc,position,rotation)) return false;
            var collider = desc.buildCollider;
            int obstacles = (1 << (int)Layer.BuildingCollider) | (1 << (int)Layer.BuildPreview) | SurfaceGround.Plants;
            if (!desc.oilMiner && !desc.isVeinCollector) obstacles |= 1 << (int)Layer.Vein;
            return !ConstructionClearance.CheckBox(position + rotation * collider.pos, collider.ext, rotation * collider.q,
                obstacles, QueryTriggerInteraction.Collide);
        }

        private bool Dry(Vector3 world)
        {
            if (AutomationActor.Away) { Vector3 ground; return SurfaceGround.TryDry(planet,world,out ground); }
            Vector3 direction = world.normalized;
            RaycastHit hit;
            return Physics.Raycast(direction * (planet.realRadius + 15f), -direction, out hit, 30f,
                LayoutPlanner.SurfaceLayers, QueryTriggerInteraction.Collide) && hit.collider.gameObject.layer != (int)Layer.Water;
        }

        private static float Clearance(PrefabDesc desc)
        {
            if (desc.isBelt || desc.isInserter)
                return 0.45f;
            Vector3 ext = desc.buildCollider.ext;
            return Mathf.Sqrt(ext.x * ext.x + ext.z * ext.z);
        }

    }
}
