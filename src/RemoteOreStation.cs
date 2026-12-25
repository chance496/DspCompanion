using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using UnityEngine;
using Cell = DspLayoutPlanner.BeltRouting.Cell;

namespace DspLayoutPlanner
{
    // The home ILS powers and dispatches the ship. As in SolidExportTrip,
    // the mine supplies a passive exporter through an ordinary input belt.
    internal sealed class RemoteOreStation
    {
        private const int Hub = StationSupply.StationItem, Belt = 2001, Limit = 64;
        // A station is paid before its belt is attached. Guard that interval
        // per miner, so retired and player-owned stores of the same ore can
        // continue shipping from the same planet without blocking a new site.
        private static readonly ConditionalWeakTable<PlanetFactory,Dictionary<int,Tuple<Vector3,StationComponent>>> orders=
            new ConditionalWeakTable<PlanetFactory,Dictionary<int,Tuple<Vector3,StationComponent>>>();
        private readonly PlanetFactory factory;
        private readonly int miner, item;
        private readonly Vector3 mineAt;
        private readonly BuildPreview station;
        private BuildPreview[] lane;
        private static readonly int[] NoTiles=new int[0];
        private int[] suffix=NoTiles;
        private int installed;
        internal int Entity { get; private set; }
        internal Vector3 Position { get { return station.lpos; } }
        internal Dictionary<int,int> Bill
        {
            get
            {
                var bill=new Dictionary<int,int>();
                if(Entity==0) bill[Hub]=1;
                if(installed<lane.Length) bill[Belt]=lane.Length-installed;
                return bill;
            }
        }

        private RemoteOreStation(PlanetFactory f,int product,int machine,int entity,Vector3 position,Quaternion rotation)
        {
            factory=f;
            miner=machine;
            mineAt=f.entityPool[machine].pos;
            item=product;
            Entity=entity;
            var proto=LDB.items.Select(Hub);
            station=new BuildPreview{item=proto,desc=proto.prefabDesc,lpos=position,lrot=rotation,lpos2=position,lrot2=rotation};
        }

        private static bool Ready(PlanetFactory remote,int item,int minerEntity)
        {
            var history=GameMain.history;
            if(history==null || !history.ItemUnlocked(Hub) || !history.ItemUnlocked(StationSupply.ShipItem) ||
                !history.ItemUnlocked(Belt) || remote==null || remote.transport==null ||
                AutomationActor.Planet==null || remote.planet==null || remote.planet.star!=AutomationActor.Planet.star) return false;
            var mine=RemoteMineSite.Existing(remote,item,minerEntity);
            return mine!=null && mine.Bill.Count==0;
        }

        // Before placing a mine for courier collection, leave room for the
        // two straight tiles that a later freight route must start with.
        internal static bool HasExit(PlanetFactory f, BuildPreview source, IEnumerable<BuildPreview> generators)
        {
            var socket=source.desc.portPoses[0];
            var grid=new BeltSurfaceGrid(f.planet,source.lpos,source.lrot.Forward(),true);
            Cell first; int heading;
            if(!grid.TryPort(source.lpos+source.lrot*socket.position,source.lrot*socket.forward,out first,out heading))
                return false;
            var next=BeltSurfaceGrid.Step(first,heading);
            if(!grid.Contains(next) || !grid.Neighbors(first,next))return false;
            var belt=SurfaceSupply.MakeBelt(LDB.items.Select(Belt),null,new[]{first,next},grid);
            belt[0].input=source;
            return belt.All(p=>RemoteMineSite.Dry(f,p)) &&
                ConstructionClearance.Fits(f,new[]{source}.Concat(generators).Concat(belt).ToArray());
        }

        private static bool Terrain(PlanetFactory f)
        {
            return f.planet.aux!=null && f.planet.data!=null && ConstructionClearance.Warm(f);
        }

        private static bool HasOrder(PlanetFactory f,int machine)
        {
            var source=f.entityPool[machine];
            if(f.factorySystem.minerPool[source.minerId].insertTarget!=0)return true;
            Tuple<Vector3,StationComponent> claim;
            if(!orders.GetOrCreateValue(f).TryGetValue(machine,out claim))return false;
            var s=claim.Item2;
            return (source.pos-claim.Item1).sqrMagnitude<0.01f && s.id>0 && s.id<f.transport.stationCursor &&
                f.transport.stationPool[s.id]==s;
        }

        // The caller supplies the companion's own persisted mine and station
        // IDs. A player's matching warehouse never establishes ownership.
        internal static RemoteOreStation Survey(PlanetFactory remote,int item,int minerEntity)
        {
            return SurveySteps(remote,item,minerEntity).FirstOrDefault(p=>p!=null);
        }

        internal sealed class SurveyJob : IDisposable
        {
            private IEnumerator<RemoteOreStation> candidates;
            private SurfaceGround.SiteState state;
            internal RemoteOreStation Result { get; private set; }
            internal bool Advance(PlanetFactory f,int ore,int machine)
            {
                if(candidates==null || !state.Matches(f))
                {
                    Dispose();
                    state=new SurfaceGround.SiteState(f);
                    candidates=SurveySteps(f,ore,machine).GetEnumerator();
                }
                long end=System.Diagnostics.Stopwatch.GetTimestamp()+System.Diagnostics.Stopwatch.Frequency/800;
                // A dock may have twelve sockets, each requiring a separate search.
                // Yield between paths and bound the work even on very fast machines.
                for(int i=0;i<32;i++)
                {
                    if(!candidates.MoveNext()) return true;
                    Result=candidates.Current;
                    if(Result!=null) return true;
                    if(System.Diagnostics.Stopwatch.GetTimestamp()>=end) break;
                }
                return false;
            }
            public void Dispose()
            {
                if(candidates!=null) candidates.Dispose();
                candidates=null;
                Result=null;
            }
        }

        internal static IEnumerable<RemoteOreStation> SurveySteps(PlanetFactory remote,int item,int minerEntity)
        {
            if(!Ready(remote,item,minerEntity) || !Terrain(remote) || HasOrder(remote,minerEntity)) yield break;
            var source=remote.entityPool[minerEntity];
            var planet=remote.planet;
            var grid=new BeltSurfaceGrid(planet,source.pos,source.rot.Forward(),true);
            var checkedSites=new HashSet<Cell>();
            var free=new Dictionary<Cell,bool>();
            // On a depleted patch the old station blocks a 29 m radius.
            // Fill gaps between the cheap first pass's rays only if needed.
            foreach(int step in new[]{3,1})
            for(int r=step==3 ? 9 : 8;r<=(step==3 ? 36 : 45);r+=step)
            for(int i=0;i<72/step;i++)
            {
                float a=5*step*(i%2==0 ? -i/2 : (i+1)/2)*Mathf.Deg2Rad;
                var cell=new Cell(Mathf.RoundToInt(r*Mathf.Cos(a)),Mathf.RoundToInt(r*Mathf.Sin(a)));
                if(!grid.Contains(cell) || !checkedSites.Add(cell))continue;
                var pos=planet.aux.Snap(grid.World(cell),true);
                var plan=new RemoteOreStation(remote,item,minerEntity,0,pos,Maths.SphericalRotation(pos,0));
                yield return null;
                if(!plan.FreeSite()) continue;
                foreach(bool connected in plan.RouteSteps(new List<int>(),grid,free))
                {
                    if(connected) { yield return plan; yield break; }
                    yield return null;
                }
            }
        }

        private bool FreeSite()
        {
            if(!RemoteMineSite.Dry(factory,station) || !ConstructionClearance.Fits(factory,new[]{station}))return false;
            // Keep charging demand off the remote mine's wind network.
            var power=factory.powerSystem;
            for(int i=1;i<power.nodeCursor;i++)
            {
                var n=power.nodePool[i];
                if(n.id==i && n.entityId>0 && (factory.entityPool[n.entityId].pos-Position).magnitude<n.coverRadius+0.15f)
                    return false;
            }
            for(int i=1;i<factory.transport.stationCursor;i++)
            {
                var s=factory.transport.stationPool[i];
                if(s!=null && s.id==i && (factory.entityPool[s.entityId].pos-Position).sqrMagnitude<841)return false;
            }
            for(int i=1;i<factory.prebuildCursor;i++)
            {
                var p=factory.prebuildPool[i];
                if(p.id==i && (p.pos-Position).sqrMagnitude<841 && LDB.items.Select(p.protoId).prefabDesc.isStation)return false;
            }
            return true;
        }

        private StationComponent Store()
        {
            var store=Lookup(factory,Entity);
            return store!=null && (factory.entityPool[Entity].pos-Position).sqrMagnitude<0.01f ? store : null;
        }

        internal static StationComponent Lookup(PlanetFactory factory,int entity)
        {
            if(entity<=0 || entity>=factory.entityCursor || factory.transport==null)return null;
            var e=factory.entityPool[entity];
            if(e.id!=entity || e.protoId!=Hub || e.stationId<=0 || e.stationId>=factory.transport.stationCursor)return null;
            var s=factory.transport.GetStationComponent(e.stationId);
            var network=factory.gameData.galacticTransport;
            if(network==null || s==null || s.id!=e.stationId || s.entityId!=entity || !s.isStellar || s.isCollector ||
                s.planetId!=factory.planet.id || s.gid<=0 || s.gid>=network.stationCursor ||
                network.stationPool[s.gid]!=s || s.storage==null || s.storage.Length==0 || s.slots==null)return null;
            return s;
        }

        // The worker paid for a round trip. Never touch reserved loads or
        // cargo at a station that no longer belongs to this mining line.
        internal static int LoadUnreserved(PlanetFactory f,RemoteIndustry.Claim site,Player worker,int item,int maximum)
        {
            if(maximum<=0 || worker!=AutomationActor.Current || !site.Matches(f,true) || !site.Matches(f,false) ||
                !Connected(f,item,site.Miner,site.Station)) return 0;
            var hub=Lookup(f,site.Station);
            return TakeAvailable(hub,worker,item,maximum,0);
        }

        internal static int Unreserved(StationStore store)
        {
            return (int)Math.Max(0L,(long)store.count+Math.Min(0,store.localOrder)+Math.Min(0,store.remoteOrder));
        }

        internal static int TakeAvailable(StationComponent hub,Player worker,int item,int maximum,int slot)
        {
            if(hub==null || hub.storage==null || slot<0 || slot>=hub.storage.Length || maximum<=0) return 0;
            lock(hub.storage)
            {
                var store=hub.storage[slot];
                if(store.itemId!=item) return 0;
                int count=Math.Min(maximum,Unreserved(store));
                if(count<=0) return 0;
                int picked=item, inc, unused;
                hub.TakeItem(ref picked,ref count,out inc);
                if(count<=0) return 0;
                if(picked!=item) { hub.AddItem(picked,count,inc); return 0; }
                int accepted=worker.package.AddItemStacked(item,count,inc,out unused);
                if(accepted<count) hub.AddItem(item,count-accepted,unused);
                return accepted;
            }
        }

        private static bool PortsMatch(PlanetFactory f,StationComponent hub)
        {
            if (hub.slots.Length>16 || f.entityConnPool==null || hub.entityId>=f.entityConnPool.Length/16) return false;
            for (int i=hub.slots.Length;i<16;i++)
                if (f.entityConnPool[hub.entityId*16+i]!=0) return false;
            for (int i=0;i<hub.slots.Length;i++)
            {
                var link=hub.slots[i];
                bool sends,reverse;
                int peer,port,back,slot;
                f.ReadObjectConn(hub.entityId,i,out sends,out peer,out port);
                if (peer==0 && link.beltId==0) continue;
                if (peer<=0 || peer>=f.entityCursor || peer>=f.entityConnPool.Length/16 ||
                    link.dir!=(sends ? IODir.Output : IODir.Input) || port!=(sends ? 1 : 0)) return false;
                var tile=f.entityPool[peer];
                if (tile.id!=peer || tile.beltId!=link.beltId || !LiveBelt(f.cargoTraffic,tile)) return false;
                f.ReadObjectConn(peer,port,out reverse,out back,out slot);
                if (reverse==sends || back!=hub.entityId || slot!=i) return false;
            }
            return true;
        }

        private static bool Dedicated(PlanetFactory f,StationComponent s,int item,int installing=-1)
        {
            if(s==null || !PortsMatch(f,s) || s.storage[0].itemId!=item || s.storage[0].max<=0 ||
                s.storage[0].localLogic!=ELogisticStorage.None || s.storage[0].remoteLogic==ELogisticStorage.Demand)return false;
            int extensions=RemoteIndustry.Current==null ? 0 : RemoteIndustry.Current.MillPorts(s,item);
            var line=extensions==0 ? null : RemoteIndustry.Current.AssemblyAt(s);
            for(int i=1;i<s.storage.Length;i++)
            {
                if(line!=null && (i==RemoteAssembly.Import || i==RemoteAssembly.Output)) continue;
                if(s.storage[i].itemId!=0 && (extensions==0 || i!=1 || RemoteSmelter.Ore(s.storage[i].itemId)!=item ||
                    s.storage[i].remoteLogic!=ELogisticStorage.Supply || s.storage[i].localLogic!=ELogisticStorage.None))return false;
            }
            int ports=0,outlets=extensions==0?0:RemoteIndustry.Current.MillPorts(s,item,true);
            for(int i=0;i<s.slots.Length;i++)
            {
                var link=s.slots[i];
                if(link.beltId==0) continue;
                if(line!=null && (i==line.Inlet && link.dir==IODir.Input || link.dir==IODir.Output &&
                   (i==line.SourcePort && link.storageIdx==2 || i==line.CopperPort && link.storageIdx==3))) continue;
                if((outlets&(1<<i))!=0 && link.dir==IODir.Output && link.storageIdx==1) continue;
                if(link.dir!=IODir.Input || i!=installing && (extensions&(1<<i))==0 && ++ports>1) return false;
            }
            return true;
        }

        // A ship can reserve the last unit while the mine is producing.
        // Read live components, even when the planet's terrain is unloaded.
        internal static bool Connected(PlanetFactory remote,int item,int minerEntity,int stationEntity)
        {
            return SupplyLane(remote,item,minerEntity,stationEntity,null,null,-1,null);
        }

        // Accept only the paid export's reciprocal station and conveyor links.
        internal static bool PaidExport(PlanetFactory f,StationComponent hub,int inlet,BuildPreview tail)
        {
            if (hub==null || Lookup(f,hub.entityId)!=hub || inlet<0 || inlet>=hub.slots.Length ||
                tail==null || tail.objId<=0 || tail.objId>=f.entityCursor || tail.outputObjId!=hub.entityId ||
                tail.outputFromSlot!=0 || tail.outputToSlot!=inlet || !PortsMatch(f,hub) ||
                tail.objId>=f.entityConnPool.Length/16) return false;
            var e=f.entityPool[tail.objId];
            var link=hub.slots[inlet];
            if (e.id!=tail.objId || !e.pos.Equals(tail.lpos) || !LiveBelt(f.cargoTraffic,e) ||
                link.dir!=IODir.Input || link.beltId!=e.beltId) return false;
            bool sends;
            int peer,port;
            // Only the rear input belongs to the export run. Sorter taps start at slot 4.
            var belt=f.cargoTraffic.beltPool[e.beltId];
            if (belt.leftInputId!=0 || belt.rightInputId!=0 ||
                f.entityConnPool[e.id*16+2]!=0 || f.entityConnPool[e.id*16+3]!=0) return false;
            f.ReadObjectConn(e.id,1,out sends,out peer,out port);
            // MakeBelt declares slot 1 for a run, with the preceding tile linked
            // by its output. A standalone terminal has no declared predecessor.
            if (peer==0) return belt.backInputId==0 && tail.inputToSlot!=1 && tail.inputObjId==0 && tail.input==null;
            if (sends || port!=0 || peer<0 || peer>=f.entityCursor || peer>=f.entityConnPool.Length/16) return false;
            if (tail.inputObjId!=0 && tail.inputObjId!=peer || tail.input!=null && tail.input.objId!=peer) return false;
            var prior=f.entityPool[peer];
            if (prior.id!=peer || !LiveBelt(f.cargoTraffic,prior) || belt.backInputId!=prior.beltId ||
                !ConstructionRecovery.BeltConnected(f.cargoTraffic,prior.beltId,e.beltId)) return false;
            f.ReadObjectConn(prior.id,0,out sends,out peer,out port);
            return sends && peer==e.id && port==1;
        }

        private static bool SupplyLane(PlanetFactory remote,int item,int minerEntity,int stationEntity,
            List<int> chain,StationComponent expected,int inlet,BuildPreview tail)
        {
            if(remote==null || remote.gameData!=GameMain.data || remote.factorySystem==null || remote.cargoTraffic==null ||
                minerEntity<=0 || minerEntity>=remote.entityCursor || !RemoteSmelter.BasicOre(item))return false;
            var e=remote.entityPool[minerEntity];
            var sys=remote.factorySystem;
            if(e.id!=minerEntity || e.protoId!=2301 || e.minerId<=0 || e.minerId>=sys.minerCursor)return false;
            var m=sys.minerPool[e.minerId];
            if(m.id!=e.minerId || m.entityId!=minerEntity || m.type!=EMinerType.Vein || m.insertTarget<=0 ||
                m.veins==null || m.veinCount<=0 || m.veinCount>m.veins.Length || m.productCount>0 && m.productId!=item)return false;
            bool live=false;
            for(int i=0;i<m.veinCount;i++)
            {
                int id=m.veins[i];
                if(id<=0 || id>=remote.veinCursor || remote.veinPool[id].id!=id || remote.veinPool[id].amount<=0)continue;
                if(remote.veinPool[id].productId!=item)return false;
                live=true;
            }
            var store=Lookup(remote,stationEntity);
            if (tail!=null || expected!=null || inlet!=-1)
                if (store!=expected || !PaidExport(remote,store,inlet,tail)) return false;
            bool complete;
            return live && Dedicated(remote,store,item,inlet) && store.storage[0].remoteLogic==ELogisticStorage.Supply &&
                Walk(remote,minerEntity,store,chain,out complete) && complete;
        }

        // Follow reciprocal native connections. A branch, another type of
        // belt or a changed station order invalidates this construction.
        internal static int[] InputLane(PlanetFactory factory,int item,int miner,int station,
            StationComponent expected=null,int inlet=-1,BuildPreview tail=null)
        {
            var result=new List<int>();
            return SupplyLane(factory,item,miner,station,result,expected,inlet,tail) ? result.ToArray() : NoTiles;
        }

        private List<int> Trace(out bool complete)
        {
            complete=false;
            if((factory.entityPool[miner].pos-mineAt).sqrMagnitude>0.01f)return null;
            var store=Entity>0 ? Store() : null;
            if(Entity>0 && !Dedicated(factory,store,item))return null;
            var chain=new List<int>();
            return Walk(factory,miner,store,chain,out complete) ? chain : null;
        }

        private static bool LiveBelt(CargoTraffic traffic,EntityData tile)
        {
            if(tile.protoId!=Belt || tile.beltId<=0 || tile.beltId>=traffic.beltCursor)return false;
            var b=traffic.beltPool[tile.beltId];
            return b.id==tile.beltId && b.entityId==tile.id && b.segPathId>0 && b.segPathId<traffic.pathCursor &&
                traffic.pathPool[b.segPathId]!=null;
        }

        private static bool Walk(PlanetFactory factory,int miner,StationComponent store,List<int> chain,out bool complete)
        {
            complete=false;
            var traffic=factory.cargoTraffic;
            var machine=factory.factorySystem.minerPool[factory.entityPool[miner].minerId];
            int from=miner;
            for(int depth=0;depth<=Limit;depth++)
            {
                bool output; int next,slot;
                factory.ReadObjectConn(from,0,out output,out next,out slot);
                if(next==0)
                {
                    return chain!=null && (depth==0 ? machine.insertTarget==0 :
                        traffic.beltPool[factory.entityPool[from].beltId].outputId==0);
                }
                if(!output || next<0 || next>=factory.entityCursor || factory.entityPool[next].id!=next || slot<0 || slot>=16)return false;
                bool reverse; int back,port;
                factory.ReadObjectConn(next,slot,out reverse,out back,out port);
                if(reverse || back!=from || port!=0)return false;
                if(store!=null && next==store.entityId)
                {
                    if(depth==0 || slot>=store.slots.Length || store.slots[slot].dir!=IODir.Input ||
                        store.slots[slot].beltId!=factory.entityPool[from].beltId)return false;
                    complete=true;
                    return true;
                }
                var tile=factory.entityPool[next];
                if(slot!=1 || !LiveBelt(traffic,tile))return false;
                if(depth==0 ? machine.insertTarget!=next :
                    !ConstructionRecovery.BeltConnected(traffic,factory.entityPool[from].beltId,tile.beltId))return false;
                for(int j=2;j<=3;j++)
                {
                    factory.ReadObjectConn(next,j,out reverse,out back,out port);
                    if(back!=0)return false;
                }
                if(chain!=null)chain.Add(next);
                from=next;
            }
            return false;
        }

        // If the station is still attached to a disconnected tail, follow
        // only its own unbranched belts back to an empty input. An occupied
        // socket or another machine is never overwritten during recovery.
        private int[] Tail()
        {
            var station=Store();
            if(!Dedicated(factory,station,item))return null;
            int extensions=RemoteIndustry.Current==null ? 0 : RemoteIndustry.Current.MillPorts(station,item);
            int slot=-1;
            for(int i=0;i<station.slots.Length;i++) if((extensions&(1<<i))==0 && station.slots[i].dir==IODir.Input &&
                station.slots[i].beltId!=0) {slot=i; break;}
            if(slot<0)return NoTiles;
            var route=new List<int>();
            var traffic=factory.cargoTraffic;
            int to=Entity;
            while(route.Count<=Limit)
            {
                bool output; int id,port;
                factory.ReadObjectConn(to,slot,out output,out id,out port);
                if(id==0)
                {
                    if(route.Count==0 || traffic.beltPool[factory.entityPool[to].beltId].mainInputId!=0)return null;
                    route.Reverse();
                    return route.ToArray();
                }
                if(output || port!=0 || id<=0 || id>=factory.entityCursor)return null;
                var tile=factory.entityPool[id];
                if(tile.id!=id || !LiveBelt(traffic,tile))return null;
                if(to==Entity ? station.slots[slot].beltId!=tile.beltId :
                    !ConstructionRecovery.BeltConnected(traffic,tile.beltId,factory.entityPool[to].beltId))return null;
                int target;
                factory.ReadObjectConn(id,0,out output,out target,out port);
                if(!output || target!=to || port!=slot)return null;
                for(int j=2;j<=3;j++)
                {
                    factory.ReadObjectConn(id,j,out output,out target,out port);
                    if(target!=0)return null;
                }
                route.Add(id);
                to=id;
                slot=1;
            }
            return null;
        }

        internal static RemoteOreStation Existing(PlanetFactory remote,int item,int minerEntity,int stationEntity)
        {
            if(!Ready(remote,item,minerEntity) || stationEntity<=0 || stationEntity>=remote.entityCursor)return null;
            var e=remote.entityPool[stationEntity];
            var plan=new RemoteOreStation(remote,item,minerEntity,stationEntity,e.pos,e.rot);
            bool complete;
            var chain=plan.Trace(out complete);
            if(chain==null)return null;
            if(complete)
            {
                plan.lane=new BuildPreview[0];
                return plan;
            }
            plan.suffix=plan.Tail();
            if(plan.suffix==null || !Terrain(remote) || !plan.Route(chain))return null;
            orders.GetOrCreateValue(remote)[minerEntity]=Tuple.Create(plan.mineAt,plan.Store());
            return plan;
        }

        private bool Route(List<int> prefix)
        {
            return RouteSteps(prefix,null,null).Any(connected=>connected);
        }

        private IEnumerable<bool> RouteSteps(List<int> prefix,BeltSurfaceGrid grid,Dictionary<Cell,bool> free)
        {
            var source=factory.entityPool[miner];
            if(grid==null)grid=new BeltSurfaceGrid(factory.planet,source.pos,source.rot.Forward(),true);
            var socket=LDB.items.Select(source.protoId).prefabDesc.portPoses[0];
            var belt=LDB.items.Select(Belt);
            Cell first; int heading;
            if(!grid.TryPort(source.pos+source.rot*socket.position,source.rot*socket.forward,out first,out heading))yield break;
            var paid=new HashSet<Cell>(prefix.Concat(suffix).Select(id=>grid.Cell(factory.entityPool[id].pos)));
            if(free==null)free=new Dictionary<Cell,bool>();
            Func<Cell,bool> available=c=>{
                if(!grid.Contains(c))return false;
                if(paid.Contains(c))return true;
                bool ok;
                if(free.TryGetValue(c,out ok))return ok;
                var p=grid.World(c);
                return free[c]=ConstructionClearance.BeltFits(factory,p+p.normalized*0.4f,c.Equals(first) ? miner : Entity) &&
                    RemoteMineSite.Dry(factory,new BuildPreview{lpos=p,desc=belt.prefabDesc});
            };
            if(!available(first))yield break;
            var ports=station.desc.portPoses;
            foreach(int slot in Enumerable.Range(0,ports.Length).OrderBy(k=>(Position+station.lrot*ports[k].position-source.pos).sqrMagnitude))
            {
                yield return false;
                if(Entity!=0 && RemoteIndustry.Current!=null && (RemoteIndustry.Current.MillPorts(Store(),item)&(1<<slot))!=0)continue;
                var pos=Position+station.lrot*ports[slot].position;
                Cell goal; int direction;
                if(!grid.TryPort(pos,station.lrot*ports[slot].forward,out goal,out direction) || !available(goal))continue;
                var entry=new HashSet<Cell>();
                for(var c=goal;grid.Contains(c) && !SurfaceSupply.OutsideFacility(grid.World(c),station,0.5f);c=BeltSurfaceGrid.Step(c,direction))
                    entry.Add(c);
                Cell[] path=null;
                foreach(var route in BeltRouting.FindSteps(first,heading,goal,direction^2,c=>
                    (entry.Contains(c) || SurfaceSupply.OutsideFacility(grid.World(c),station,0.5f)) && available(c),720,grid.Neighbors,16))
                {
                    if(route==null) yield return false;
                    else path=route;
                }
                if(path==null || path.Length<=prefix.Count+suffix.Length || path.Length>Limit ||
                    path.Distinct().Count()!=path.Length ||
                    prefix.Where((id,i)=>(factory.entityPool[id].pos-grid.World(path[i])).sqrMagnitude>0.01f).Any() ||
                    suffix.Where((id,i)=>(factory.entityPool[id].pos-grid.World(path[path.Length-suffix.Length+i])).sqrMagnitude>0.01f).Any())continue;
                var run=SurfaceSupply.MakeBelt(belt,Entity==0 ? station : null,path,grid);
                run[0].inputObjId=miner;
                var tail=run[run.Length-1];
                tail.outputObjId=Entity;
                tail.outputToSlot=slot;
                tail.lrot=tail.lrot2=Quaternion.LookRotation(Vector3.ProjectOnPlane(pos-tail.lpos,tail.lpos.normalized),tail.lpos.normalized);
                if(suffix.Length>0)
                {
                    // Keep the projected tail for ConstructionClearance's
                    // socket check. Pay for and link only the missing tiles.
                    if(Store().slots[slot].beltId!=factory.entityPool[suffix[suffix.Length-1]].beltId)continue;
                    Array.Resize(ref run,run.Length-suffix.Length);
                    run[run.Length-1].outputObjId=suffix[0];
                }
                installed=prefix.Count;
                lane=run;
                if(ConstructionClearance.Fits(factory,Remaining())) { yield return true; yield break; }
            }
        }

        private BuildPreview[] Remaining()
        {
            return Entity==0 ? new[]{station}.Concat(lane).ToArray() : lane.Skip(installed).ToArray();
        }

        internal bool Build(Player worker)
        {
            if(worker!=AutomationActor.Current || !Ready(factory,item,miner) || !worker.isAlive ||
                worker.factory!=AutomationActor.Planet.factory)return false;
            bool complete;
            var chain=Trace(out complete);
            if(chain==null)throw new ProductionSiteUnavailable("원격 수출 기지의 물류 설정이나 연결이 변경됐습니다.");
            if(complete)return true;
            if(!Terrain(factory))return false;
            var tailNow=Entity==0 ? NoTiles : Tail();
            if(tailNow==null || !tailNow.SequenceEqual(suffix))
                throw new ProductionSiteUnavailable("수출 기지 입구의 연결이 변경됐습니다.");
            if(chain.Count!=installed || installed>=lane.Length ||
                chain.Where((id,i)=>(factory.entityPool[id].pos-lane[i].lpos).sqrMagnitude>0.01f).Any() ||
                Entity==0 && (HasOrder(factory,miner) || !FreeSite()))
                throw new ProductionSiteUnavailable("원격 광산의 벨트 또는 기지 부지가 변경됐습니다.");
            if(Bill.Any(p=>worker.package.GetItemCount(p.Key)<p.Value))return false;
            var pending=Remaining();
            if(pending.Any(p=>!RemoteMineSite.Dry(factory,p)))throw new ProductionSiteUnavailable("원격 수출 부지 지형이 변경됐습니다.");
            ConstructionClearance.Require(factory,pending);
            var part=pending[0];
            var ghost=new PrebuildData{protoId=(short)part.item.ID,modelIndex=(short)part.item.ModelIndex,
                pos=part.lpos,rot=part.lrot,rot2=Quaternion.identity};
            if(Entity==0)
            {
                Entity=RemoteMineSite.Place(factory,worker,ghost);
                if(Entity==0)return false;
                var store=Store();
                if(store==null || store.storage.Any(s=>s.itemId!=0))throw new ProductionSiteUnavailable("원격 수출 기지의 등록 상태를 확인하지 못했습니다.");
                orders.GetOrCreateValue(factory)[miner]=Tuple.Create(mineAt,store);
                factory.transport.SetStationStorage(store.id,0,item,station.desc.stationMaxItemCount,
                    ELogisticStorage.None,ELogisticStorage.None,worker);
                var tail=lane[lane.Length-1];
                tail.output=null;
                tail.outputObjId=Entity;
                return false;
            }
            int previous=chain.Count==0 ? miner : chain.Last();
            int tile=RemoteMineSite.Place(factory,worker,ghost,id=>{
                factory.WriteObjectConn(id,1,false,previous,0);
                if(part.outputObjId>0)factory.WriteObjectConn(id,0,true,part.outputObjId,part.outputToSlot);
            });
            if(tile==0)return false;
            installed++;
            chain=Trace(out complete);
            if(chain==null || chain.Count!=installed+(complete ? suffix.Length : 0) || complete!=(installed==lane.Length))
                throw new ProductionSiteUnavailable("원격 광산에서 물류 기지로 가는 벨트가 연결되지 않았습니다.");
            if(complete)
            {
                orders.GetOrCreateValue(factory).Remove(miner);
                FactoryStock.Changed(factory);
                FactoryStock.Changed(worker.factory);
            }
            return complete;
        }

        internal bool Enable(Player worker)
        {
            if(worker!=AutomationActor.Current || !Ready(factory,item,miner) || !worker.isAlive ||
                worker.factory!=AutomationActor.Planet.factory)return false;
            bool complete;
            if(Trace(out complete)==null || !complete)return false;
            var store=Store();
            if(store.storage[0].remoteLogic==ELogisticStorage.Supply)return true;
            if(store.storage[0].count<=0)return false;
            factory.transport.SetStationStorage(store.id,0,item,store.storage[0].max,ELogisticStorage.None,ELogisticStorage.Supply,worker);
            FactoryStock.Changed(factory);
            FactoryStock.Changed(worker.factory);
            return store.storage[0].remoteLogic==ELogisticStorage.Supply;
        }
    }
}
