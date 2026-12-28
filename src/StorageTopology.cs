using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;

namespace DspLayoutPlanner
{
    internal static class PlayerStock
    {
        internal enum Policy { All, Surplus, None }
        internal static Policy FromPlayer=Policy.Surplus;
        // Set by the plugin: the limit the person gave a slot before a temporary rationing.
        internal static System.Func<PlanetFactory,StationComponent,StationStore,int> SlotLimit;

        private sealed class Projects
        {
            internal long Tick=-1;
            internal int Count;
            internal readonly Dictionary<int,long> Held=new Dictionary<int,long>(),Logged=new Dictionary<int,long>();
            internal readonly Dictionary<int,int> Need=new Dictionary<int,int>();
        }
        private static readonly ConditionalWeakTable<PlanetFactory,Projects> projects=new ConditionalWeakTable<PlanetFactory,Projects>();

        internal static bool Battlefield(PlanetFactory f,int entity)
        {
            if(f==null || f.entityPool==null || entity<=0 || entity>=f.entityPool.Length) return true;
            if(f.entityPool[entity].battleBaseId==0) return false;
            if(EnemyGround.Active) EnemyGround.Note(f,"storage","excluded entity="+entity);
            return true;
        }
        internal static bool Allowed(PlanetFactory f,int entity,int item)
        {
            if(f==null || f.entityPool==null || entity<=0 || entity>=f.entityCursor || entity>=f.entityPool.Length ||
                f.entityPool[entity].id!=entity || f.factorySystem==null || Battlefield(f,entity)) return false;
            return !FactoryStock.Foreign(f,entity) || FromPlayer!=Policy.None && Unneeded(f,item);
        }
        private static bool Unneeded(PlanetFactory f,int item)
        {
            return BlueprintFree(f,item)>0;
        }
        private static int BlueprintFree(PlanetFactory f,int item)
        {
            if(f==null || f.prebuildCount<=0 || f.prebuildPool==null) return int.MaxValue;
            var p=projects.GetOrCreateValue(f);
            if(p.Tick!=GameMain.gameTick || p.Count!=f.prebuildCount)
            {
                p.Need.Clear(); p.Held.Clear();
                for(int i=1;i<f.prebuildCursor && i<f.prebuildPool.Length;i++)
                {
                    var g=f.prebuildPool[i];
                    if(g.id!=i || g.itemRequired<=0 || CompanionConstruction.Owned(f,i)) continue;
                    int n;
                    p.Need.TryGetValue(g.protoId,out n);
                    p.Need[g.protoId]=n+g.itemRequired;
                }
                p.Tick=GameMain.gameTick; p.Count=f.prebuildCount;
            }
            int need;
            if(!p.Need.TryGetValue(item,out need)) return int.MaxValue;
            var human=f.gameData==null ? null : f.gameData.mainPlayer;
            int missing=need-(human==null || human.package==null ? 0 : human.package.GetItemCount(item));
            if(missing<=0) return int.MaxValue;
            long held,last;
            if(!p.Held.TryGetValue(item,out held))
            {
                // Raw counts only. ShelfPickup calls Free and would recurse.
                foreach(var b in ItemShelves(f,item))
                {
                    if(b.Item!=item || !FactoryStock.Foreign(f,b.Entity) || SurfaceWalk.UnreachableDepot(f,b.Entity)) continue;
                    var h=Tower(f,b);
                    if(h!=null)
                    {
                        var slot=h.storage[b.Slot];
                        if(slot.localLogic==ELogisticStorage.Supply || slot.remoteLogic==ELogisticStorage.Supply ||
                            LDB.items.Select(item)!=null && LDB.items.Select(item).CanBuild)
                            held+=RemoteOreStation.Unreserved(slot);
                    }
                    else if(b.Dock==0)
                    {
                        var store=b.Find(f);
                        if(store!=null) held+=store.GetItemCount(item);
                    }
                }
                p.Held[item]=held;
            }
            if(!p.Logged.TryGetValue(item,out last) || p.Tick<last || p.Tick-last>=36000)
            {
                p.Logged[item]=p.Tick;
                UnityEngine.Debug.Log("DSP Layout Planner site search: blueprint holds item="+item+" missing="+missing+" shelves="+held);
            }
            return (int)Math.Min(int.MaxValue,Math.Max(0,held-missing));
        }

        // Only inspect alternatives on a tiny starter factory. Do not recurse
        // through the stock survey while it is constructing its own box list.
        private static bool Starter(PlanetFactory f,int entity,int item)
        {
            if(f.entityCount>=20 || f.entityCursor>128) return false;
            var sys=f.factorySystem;
            for(int i=1;i<f.entityCursor;i++)
            {
                var e=f.entityPool[i];
                if(i==entity || e.id!=i) continue;
                if(e.storageId>0 && f.factoryStorage!=null && e.storageId<f.factoryStorage.storageCursor)
                {
                    var s=f.factoryStorage.storagePool[e.storageId];
                    if(s!=null && s.GetItemCount(item)>0) return false;
                }
                if(e.minerId>0 && sys!=null && e.minerId<sys.minerCursor &&
                    sys.minerPool[e.minerId].productId==item && sys.minerPool[e.minerId].productCount>0) return false;
                if(e.assemblerId>0 && sys!=null && e.assemblerId<sys.assemblerCursor)
                {
                    var a=sys.assemblerPool[e.assemblerId];
                    if(a.produced!=null && a.produced.Length==1 && a.produced[0]>0 && a.recipeExecuteData!=null &&
                        a.recipeExecuteData.products!=null && a.recipeExecuteData.products.Length==1 && a.recipeExecuteData.products[0]==item) return false;
                }
                if(e.beltId>0 && f.cargoTraffic!=null && e.beltId<f.cargoTraffic.beltCursor)
                {
                    var belt=f.cargoTraffic.beltPool[e.beltId];
                    if(belt.outputId!=0) continue;
                    var path=f.cargoTraffic.GetCargoPath(belt.segPathId);
                    if(path!=null && path.GetItemIdAtRear()==item) return false;
                }
            }
            return true;
        }

        private sealed class Peak
        {
            private int product;
            private readonly LinkedList<KeyValuePair<long,int>> window=new LinkedList<KeyValuePair<long,int>>();
            internal int Observe(int item,int held,long now)
            {
                if(product!=item || window.Last!=null && window.Last.Value.Key>now) window.Clear();
                product=item;
                while(window.First!=null && window.First.Value.Key<=now-108000) window.RemoveFirst();
                while(window.Last!=null && window.Last.Value.Value<=held) window.RemoveLast();
                window.AddLast(new KeyValuePair<long,int>(now,held));
                return window.First.Value.Value;
            }
            internal static int Spare(int held,int peak,int stack,int capacity,bool early)
            {
                if(early || stack==0) return (int)(held*(early ? 3L : 2L)/(early ? 4 : 3));
                if(held<stack || capacity<=0) return 0;
                return Math.Max(0,held-Math.Min((capacity+1)/2,Math.Max(stack,(peak+1)/2)));
            }
        }
        // One box can hold many kinds. Each kind has its own peak.
        private static readonly ConditionalWeakTable<StorageComponent,Dictionary<int,Peak>> peaks=
            new ConditionalWeakTable<StorageComponent,Dictionary<int,Peak>>();
        private static Peak PeakOf(StorageComponent store,int item)
        {
            var kinds=peaks.GetOrCreateValue(store);
            Peak p;
            if(!kinds.TryGetValue(item,out p)) kinds[item]=p=new Peak();
            return p;
        }
        // Slots this item fills now or could fill. Other goods share the box.
        private static int Room(StorageComponent store,int item,int stack)
        {
            int room=0;
            if(store.grids==null) return 0;
            for(int i=0;i<Math.Min(store.grids.Length,store.size-store.bans);i++)
            {
                var g=store.grids[i];
                if(g.filter!=0 && g.filter!=item || g.count>0 && g.itemId!=item) continue;
                room+=g.filter==item && g.stackSize>0 ? g.stackSize : stack;
            }
            return room;
        }

        internal static int Free(PlanetFactory f,int entity,int item,int held,StorageComponent store=null)
        {
            if(held<=0 || !Allowed(f,entity,item)) return 0;
            if(!FactoryStock.Foreign(f,entity)) return held;
            int limit=BlueprintFree(f,item);
            if(FromPlayer==Policy.All) return Math.Min(held,limit);
            bool early=Starter(f,entity,item);
            int peak=store==null ? 0 : PeakOf(store,item).Observe(item,held,GameMain.gameTick);
            if(store==null || early)
            {
                int spare=Peak.Spare(held,peak,0,0,early);
                var made=f.entityPool[entity].stationId<=0 ? null : LDB.items.Select(item);
                if(made!=null && made.CanBuild && made.StackSize>0)
                    spare=Math.Min(spare,Math.Max(0,held-Math.Min(made.StackSize,10)));
                return Math.Min(limit,spare);
            }
            var proto=LDB.items.Select(item);
            if(proto==null || proto.StackSize<=0) return 0;
            // A shelf of finished buildings is there to be used. Ten stay for the owner.
            int capacity=Room(store,item,proto.StackSize);
            if(capacity<=0) return 0;
            return Math.Min(limit,Peak.Spare(held,peak,proto.CanBuild ? Math.Min(proto.StackSize,10) : proto.StackSize,capacity,false));
        }

        // Everything a person keeps on this planet, however it got there: a
        // machine beside the box, goods put in by hand, a distributor on the
        // lid, a stack of boxes, a supply slot of a tower. The strict list of
        // MallStock stays the only one that belts and arms may attach to.
        private sealed class Shelf
        {
            internal long Tick=-600;
            internal int Boxes,Towers;
            internal MallStock.Box[] Goods=new MallStock.Box[0];
            internal ILookup<int,MallStock.Box> ByItem;
        }
        private static readonly ConditionalWeakTable<PlanetFactory,Shelf> shelves=new ConditionalWeakTable<PlanetFactory,Shelf>();
        internal static MallStock.Box[] Shelves(PlanetFactory f)
        {
            if(FromPlayer==Policy.None || !AutomationActor.IsCompanion || f==null || f.planet==null || f.entityPool==null ||
                f.factoryStorage==null || f.factoryStorage.storagePool==null) return new MallStock.Box[0];
            var s=shelves.GetOrCreateValue(f);
            long now=GameMain.gameTick;
            int towers=f.transport==null || f.transport.stationPool==null ? 0 : f.transport.stationCursor;
            if(now>=s.Tick && now-s.Tick<60 && s.Boxes==f.factoryStorage.storageCursor && s.Towers==towers) return s.Goods;
            s.Tick=now; s.Boxes=f.factoryStorage.storageCursor; s.Towers=towers;
            var strict=new HashSet<int>(MallStock.In(f).Where(b=>b.Locker==null).Select(b=>b.Entity));
            var list=new List<MallStock.Box>();
            var kinds=new HashSet<int>();
            for(int i=1;i<s.Boxes && i<f.factoryStorage.storagePool.Length;i++)
            {
                var store=f.factoryStorage.storagePool[i];
                if(store==null || store.id!=i || store.grids==null || store.entityId<=0 || store.entityId>=f.entityCursor) continue;
                var e=f.entityPool[store.entityId];
                // The upper boxes of a tall stack are out of reach.
                if(e.id!=store.entityId || e.storageId!=i || Battlefield(f,e.id) || strict.Contains(e.id) || !FactoryStock.Foreign(f,e.id) ||
                    e.pos.magnitude>f.planet.realRadius+6) continue;
                kinds.Clear();
                foreach(var g in store.grids)
                    if(g.count>0 && g.itemId>0 && kinds.Add(g.itemId))
                        list.Add(new MallStock.Box { Entity=e.id,Storage=i,Item=g.itemId,Shelf=true });
            }
            for(int i=1;i<towers && i<f.transport.stationPool.Length;i++)
            {
                var h=f.transport.stationPool[i];
                if(h==null || h.id!=i || h.isCollector || h.isVeinCollector || h.storage==null || h.entityId<=0 ||
                    h.entityId>=f.entityCursor || f.entityPool[h.entityId].id!=h.entityId ||
                    f.entityPool[h.entityId].stationId!=i || !FactoryStock.Foreign(f,h.entityId)) continue;
                for(int k=0;k<h.storage.Length;k++)
                {
                    var slot=h.storage[k];
                    if(slot.itemId<=0 || slot.count<=0) continue;
                    bool offered=slot.localLogic==ELogisticStorage.Supply || slot.remoteLogic==ELogisticStorage.Supply;
                    if(!offered)
                    {
                        // A slot that asks for material feeds the machines
                        // behind it. One that asks for finished buildings is
                        // where the person gathers them.
                        var made=LDB.items.Select(slot.itemId);
                        offered=made!=null && made.CanBuild;
                    }
                    if(offered) list.Add(new MallStock.Box { Entity=h.entityId,Dock=i,Slot=k,Item=slot.itemId,Shelf=true });
                }
            }
            s.ByItem=null;
            return s.Goods=list.ToArray();
        }
        // Index only the existing shelf snapshot. Counts and permissions stay live.
        private static IEnumerable<MallStock.Box> ItemShelves(PlanetFactory f,int item)
        {
            var goods=Shelves(f);
            if(goods.Length==0) return goods;
            var shelf=shelves.GetOrCreateValue(f);
            if(shelf.ByItem==null) shelf.ByItem=goods.ToLookup(b=>b.Item);
            return shelf.ByItem[item];
        }
        private static StationComponent Tower(PlanetFactory f,MallStock.Box b)
        {
            if(b.Dock<=0 || f.transport==null || f.transport.stationPool==null || b.Dock>=f.transport.stationCursor ||
                b.Dock>=f.transport.stationPool.Length || b.Slot<0) return null;
            var h=f.transport.stationPool[b.Dock];
            return h!=null && h.id==b.Dock && h.entityId==b.Entity && h.storage!=null && b.Slot<h.storage.Length &&
                h.storage[b.Slot].itemId==b.Item ? h : null;
        }
        internal static long LocalSupply(PlanetFactory f,int item)
        {
            long held=0;
            foreach(var b in ItemShelves(f,item))
            {
                if(b.Item!=item || b.Dock<=0 || !FactoryStock.Foreign(f,b.Entity) || !Allowed(f,b.Entity,item)) continue;
                var h=Tower(f,b);
                if(h!=null && h.storage[b.Slot].localLogic==ELogisticStorage.Supply)
                    held+=RemoteOreStation.Unreserved(h.storage[b.Slot]);
            }
            return held;
        }
        internal static int ShelfPickup(PlanetFactory f,MallStock.Box b)
        {
            if(b.Dock>0)
            {
                var h=Tower(f,b);
                return h==null ? 0 : Free(f,b.Entity,b.Item,RemoteOreStation.Unreserved(h.storage[b.Slot]));
            }
            var store=b.Find(f);
            return store==null ? 0 : Free(f,b.Entity,b.Item,store.GetItemCount(b.Item),store);
        }
        internal static long ShelfCount(PlanetFactory f,int item,int except=0)
        {
            long n=0;
            foreach(var b in ItemShelves(f,item))
                if(b.Item==item && b.Entity!=except && !SurfaceWalk.UnreachableDepot(f,b.Entity)) n+=ShelfPickup(f,b);
            return n>0 ? Math.Min(n,BlueprintFree(f,item)) : 0;
        }
        internal static int TakeShelf(Player actor,MallStock.Box b,int requested)
        {
            var f=actor.factory;
            requested=Math.Min(requested,ShelfPickup(f,b));
            if(requested<=0) return 0;
            float away=(f.entityPool[b.Entity].pos-actor.position).sqrMagnitude;
            int taken;
            if(b.Dock>0)
            {
                // The same reach the worker has at its own towers.
                if(away>22f*22f) return 0;
                taken=RemoteOreStation.TakeAvailable(Tower(f,b),actor,b.Item,requested,b.Slot);
                if(taken>0) Took(f,b.Entity,b.Item,taken);
            }
            else
            {
                if(away>64f) return 0;
                taken=MallStock.Transfer(b.Find(f),actor.package,b.Item,requested);
            }
            if(taken>0) FactoryStock.Changed(f);
            return taken;
        }

        // One sweep takes several seconds. Keep the previous complete sample
        // visible while the next one is collected, even on very large planets.
        private sealed class Flow
        {
            internal long Drawn,Last;
            internal bool Offered;
            internal int Pickup;
            internal int Sources,Decision;
            internal long Notified=-1;
            internal double Rate;
            internal readonly Queue<KeyValuePair<long,long>> History=new Queue<KeyValuePair<long,long>>();
            // A full slot cannot grow. Offer what an hour of its stock gives
            // until it has fallen to half, then trust the measured growth.
            internal long Stocked;
            internal void Sample(long tick,long held,int sources,bool usable,long full,long half,double idle)
            {
                Stocked=full>0 ? Math.Max(full,Stocked>0 ? half : 0) : Stocked>0 ? half : 0;
                if(Sources!=sources || tick<Last || tick-Last>36000) History.Clear();
                Last=tick; Sources=sources; Offered=usable;
                History.Enqueue(new KeyValuePair<long,long>(tick,held+Drawn));
                while(tick-History.Peek().Key>36000) History.Dequeue();
                var first=History.Peek();
                long elapsed=tick-first.Key;
                // Count real pickups back into net accumulation. Keep a third
                // for the player, converting game ticks to minutes (3600).
                Rate=!usable || elapsed<300 ? 0 : Math.Max(0,held+Drawn-first.Value)*2400d/elapsed;
                // Machines that wait for room run again as soon as somebody
                // takes their goods. Count half: their own suppliers may lag.
                if(usable) Rate=Math.Max(Rate+idle/2,Stocked/60d);
                if(Rate==0) Decision=0;
            }
        }
        private sealed class Reading
        {
            internal long Stock,Full,Half;
            internal int Count,Pickup,Lot;
            internal bool Usable;
        }
        // Index arms during the existing census, only after a foreign tail
        // appears. A walk keeps its completed index across slice boundaries.
        private sealed class Routes
        {
            internal readonly Dictionary<int,List<int>> In=new Dictionary<int,List<int>>(),Out=new Dictionary<int,List<int>>();
            internal readonly HashSet<int> Towers=new HashSet<int>();
            private static void Add(Dictionary<int,List<int>> map,int path,int entity)
            {
                if(path==0 || entity<=0) return;
                List<int> list;
                if(!map.TryGetValue(path,out list)) map[path]=list=new List<int>();
                list.Add(entity);
            }
            internal void Read(PlanetFactory f,EntityData e)
            {
                var sys=f.factorySystem;
                var tr=f.cargoTraffic;
                if(e.inserterId>0 && sys.inserterPool!=null && e.inserterId<sys.inserterCursor)
                {
                    var a=sys.inserterPool[e.inserterId];
                    if(a.id!=e.inserterId || a.entityId!=e.id) return;
                    Add(In,Node(f,a.insertTarget),a.pickTarget);
                    Add(Out,Node(f,a.pickTarget),a.insertTarget);
                }
                if(e.minerId>0 && sys.minerPool!=null && e.minerId<sys.minerCursor)
                    Add(In,Node(f,sys.minerPool[e.minerId].insertTarget),e.id);
                if(e.splitterId>0 && tr.splitterPool!=null && e.splitterId<tr.splitterCursor)
                {
                    var s=tr.splitterPool[e.splitterId];
                    foreach(int b in new[]{s.output0,s.output1,s.output2,s.output3})
                        Add(In,PathId(tr,b),e.id);
                }
                if(e.stationId>0 && e.stationId<f.transport.stationCursor)
                {
                    var h=f.transport.stationPool[e.stationId];
                    if(h!=null && h.id==e.stationId && h.slots!=null)
                        foreach(var slot in h.slots)
                            if(slot.dir==IODir.Output) Towers.Add(PathId(tr,slot.beltId));
                }
            }
        }
        private static bool Live(PlanetFactory f,int id)
        {
            return f!=null && f.entityPool!=null && id>0 && id<f.entityCursor && id<f.entityPool.Length && f.entityPool[id].id==id;
        }
        private static int PathId(CargoTraffic tr,int b)
        {
            return tr!=null && tr.beltPool!=null && b>0 && b<tr.beltCursor && b<tr.beltPool.Length &&
                tr.beltPool[b].id==b ? tr.beltPool[b].segPathId : 0;
        }
        private static int Node(PlanetFactory f,int id)
        {
            if(!Live(f,id)) return 0;
            var e=f.entityPool[id];
            return e.storageId>0 ? -id : PathId(f.cargoTraffic,e.beltId);
        }
        private static CargoPath Lane(CargoTraffic tr,int id)
        {
            return id>0 && tr.pathPool!=null && id<tr.pathCursor && id<tr.pathPool.Length ? tr.GetCargoPath(id) : null;
        }
        private static int FullTail(PlanetFactory f,int entity,int belt)
        {
            var tr=f.cargoTraffic;
            var p=Lane(tr,PathId(tr,belt));
            if(p==null || p.closed || p.outputPath!=null || p.pathLength<=0 || p.buffer==null ||
                p.pathLength>p.buffer.Length || f.entityConnPool==null || entity>=f.entityConnPool.Length/16) return 0;
            var b=tr.beltPool[belt];
            if(b.outputId!=0 || b.entityId!=entity || b.segIndex+b.segLength!=p.pathLength) return 0;
            bool output; int other,slot;
            f.ReadObjectConn(entity,0,out output,out other,out slot);
            if(other!=0) return 0;
            int item=0,n=0,last=-1,cells=Math.Min(80,p.pathLength);
            for(int i=p.pathLength-cells;i<p.pathLength;i++)
            {
                Cargo c; int id,offset;
                if(!p.GetCargoAtIndex(i,out c,out id,out offset) || id==last) continue;
                if(item!=0 && c.item!=item) return 0;
                item=c.item; last=id; n++;
            }
            return n*10+9>=cells ? item : 0;
        }

        internal sealed class End
        {
            internal int Entity,Belt,Proto,Path,Item,Input,Sweep,Hits;
            internal UnityEngine.Vector3 Position;
            internal long Since,Checked;
            internal double Estimate,Capacity,Minimum;
            internal bool RodSurplus;
            internal int[] RodBuyers;
            internal BlockRecord RodWatch;
            internal int DryBuyer(PlanetFactory f)
            {
                if(RodBuyers!=null)
                    foreach(int id in RodBuyers)
                        if(SurfacePower.RanDry(f,id)) return id;
                return 0;
            }
            internal double Share { get { return RodSurplus ? Estimate : Estimate/2; } }
            internal long SearchTicks;
            internal int Recipe,Pick,CubeBox;
            internal long Family { get { return ((long)Recipe<<32)+(uint)Makers.Length; } }
            internal int[] Makers=new int[0];
            internal bool Pending;
            internal void Save(BlockRecord record)
            {
                record.I=new[]{Entity,Belt,Proto,Path,Item,Input};
                record.Point("pos",Position);
                record.Add("makers",Makers);
                record.D=new[]{Estimate};
                if(RodSurplus)
                {
                    record.Add("rodSurplus");
                    record.Add("rodBuyers",RodBuyers ?? new int[0]);
                }
                record.Add("capacity",Recipe).D=new[]{Capacity};
                if(Minimum>0 || SearchTicks>0)
                {
                    var search=record.Add("padSearch");
                    search.T=new[]{SearchTicks}; search.D=new[]{Minimum};
                }
                if(Pick>0) record.Add("pick",Pick,CubeBox);
                else if(CubeBox>0) record.Add("cubeBox",CubeBox);
            }
            internal static End Read(BlockRecord t)
            {
                if(t==null || t.I.Length<6 || t.D.Length<1 || t.Get("pos")==null ||
                    t.Get("pos").D.Length!=3 || t.Get("makers")==null || t.I[0]<=0 || t.I[1]<=0 ||
                    t.I[4]<=0 || !(t.D[0]>0 && t.D[0]<=360)) return null;
                var cap=t.Get("capacity");
                var search=t.Get("padSearch");
                var arm=t.Get("pick");
                var box=t.Get("cubeBox");
                var buyers=t.Get("rodBuyers");
                return new End {RodSurplus=t.I[4]==1802 && t.Get("rodSurplus")!=null,RodBuyers=buyers==null ? null : buyers.I,
                    Minimum=search!=null && search.D.Length>0 ? search.D[0] : 0,
                    SearchTicks=search!=null && search.T.Length>0 ? Math.Max(0,Math.Min(3000,search.T[0])) : 0,
                    Pick=arm!=null && arm.I.Length>=2 ? arm.I[0] : 0,
                    CubeBox=arm!=null && arm.I.Length>=2 ? arm.I[1] : box!=null && box.I.Length>0 ? box.I[0] : 0,
                    Recipe=cap!=null && cap.I.Length>0 ? cap.I[0] : 0,
                    Capacity=cap!=null && cap.D.Length>0 ? cap.D[0] : t.D[0],Entity=t.I[0],Belt=t.I[1],Proto=t.I[2],Path=t.I[3],Item=t.I[4],Input=t.I[5],
                    Position=t.Get("pos").Point(),Estimate=t.D[0],Makers=t.Get("makers").I};
            }
            internal End Stamp() { return (End)MemberwiseClone(); }
            internal bool Unextended(PlanetFactory f)
            {
                if(!Same(f) || f.cargoTraffic.beltPool[Belt].outputId!=0 || f.entityConnPool==null ||
                    Entity>=f.entityConnPool.Length/16) return false;
                bool sends; int peer,port;
                f.ReadObjectConn(Entity,0,out sends,out peer,out port);
                return peer==0;
            }
            internal IEnumerable<int> Picks(PlanetFactory f,int installed)
            {
                if(!Unextended(f)) yield break;
                var tr=f.cargoTraffic;
                var path=Lane(tr,PathId(tr,Belt));
                if(path==null || path.buffer==null || path.pathLength>path.buffer.Length) yield break;
                int k=Belt,last=0,empty=0;
                for(int n=0;n<12 && k>0 && PathId(tr,k)==path.id;n++)
                {
                    if(Lane(tr,path.id)!=path || path.buffer==null || path.pathLength>path.buffer.Length) yield break;
                    var b=tr.beltPool[k];
                    int id=b.entityId;
                    if(!Live(f,id) || !FactoryStock.Foreign(f,id) || id>=f.entityConnPool.Length/16 ||
                        b.outputId!=last || (b.backInputId>0 ? 1 : 0)+(b.leftInputId>0 ? 1 : 0)+
                        (b.rightInputId>0 ? 1 : 0)>1) yield break;
                    for(int port=4;port<12;port++)
                    {
                        bool output; int peer,slot;
                        f.ReadObjectConn(id,port,out output,out peer,out slot);
                        if(peer!=0 && peer!=installed) yield break;
                    }
                    if(installed==0)
                    {
                        for(int i=Math.Min(path.pathLength,b.segIndex+b.segLength)-1;i>=Math.Max(0,b.segIndex);i--)
                        {
                            Cargo c; int cargo,offset;
                            if(!path.GetCargoAtIndex(i,out c,out cargo,out offset))
                            { if(++empty>=10) yield break; continue; }
                            if(c.item!=Item) yield break;
                            empty=0;
                        }
                    }
                    yield return id;
                    last=k; k=b.mainInputId;
                }
            }
            internal bool FullBox(PlanetFactory f,int box)
            {
                if(Item<6001 || Item>6003 || !Live(f,box) || Battlefield(f,box) || !FactoryStock.Foreign(f,box) ||
                    f.factoryStorage==null || f.factoryStorage.storagePool==null || f.factorySystem==null) return false;
                int id=f.entityPool[box].storageId;
                if(id<=0 || id>=f.factoryStorage.storageCursor || id>=f.factoryStorage.storagePool.Length) return false;
                var s=f.factoryStorage.storagePool[id];
                int held,max;
                if(s==null || s.entityId!=box || !(new MallStock.Box{Item=Item}).ProductCapacity(s,
                    LDB.items.Select(Item).StackSize,out held,out max) || held<max) return false;
                foreach(int maker in Makers)
                {
                    if(!Live(f,maker)) return false;
                    int lab=f.entityPool[maker].labId;
                    if(lab<=0 || lab>=f.factorySystem.labCursor || f.factorySystem.labPool==null ||
                        f.factorySystem.labPool[lab].replicating || Machine(f,maker,Item,false)<=0) return false;
                }
                return true;
            }
            internal bool CanPick(PlanetFactory f,BuildPreview arm)
            {
                if(Pick<=0 || arm.inputObjId!=Pick || arm.filterId!=Item || !Open(f)) return false;
                if(Pick!=CubeBox) return arm.inputFromSlot==-1 && Picks(f,0).Contains(Pick);
                if(arm.inputFromSlot<0 || arm.inputFromSlot>=12 || !FullBox(f,Pick)) return false;
                return new MallStock.Box{Entity=Pick}.FreePort(f,arm.inputFromSlot);
            }
            internal bool Same(PlanetFactory f)
            {
                if(!Live(f,Entity) || !FactoryStock.Foreign(f,Entity)) return false;
                var e=f.entityPool[Entity];
                return e.protoId==Proto && e.beltId==Belt && (e.pos-Position).sqrMagnitude<.01f &&
                    PathId(f.cargoTraffic,Belt)>0 && f.cargoTraffic.beltPool[Belt].entityId==Entity &&
                    f.cargoTraffic.beltPool[Belt].mainInputId==Input;
            }
            internal bool Open(PlanetFactory f)
            {
                return Same(f) && FromPlayer!=Policy.None && GameMain.history!=null && Allowed(f,Entity,Item) &&
                    (Makers.Length==0 || Makers.Any(id=>Machine(f,id,Item,false)>0)) &&
                    PathId(f.cargoTraffic,Belt)==Path && FullTail(f,Entity,Belt)==Item &&
                    FactoryStock.PickupLoad(f,Entity)==0;
            }
            internal SurfaceOutlet Outlet()
            {
                return new SurfaceOutlet(Entity,Item,Proto,Position,Share,new int[0]) { SharedEnd=this };
            }
        }
        private static double Machine(PlanetFactory f,int id,int item,bool take)
        {
            if(!Live(f,id) || f.factorySystem==null || !FactoryStock.Foreign(f,id)) return 0;
            var e=f.entityPool[id];
            var sys=f.factorySystem;
            RecipeExecuteData d; int speed;
            if(e.assemblerId>0 && sys.assemblerPool!=null && e.assemblerId<sys.assemblerCursor)
            {
                var a=sys.assemblerPool[e.assemblerId];
                if(a.entityId!=id || a.recipeId<=0 || take && !a.replicating) return 0;
                d=a.recipeExecuteData; speed=a.speedOverride;
            }
            else if(e.labId>0 && sys.labPool!=null && e.labId<sys.labCursor)
            {
                var l=sys.labPool[e.labId];
                if(l.entityId!=id || l.recipeId<=0 || l.researchMode || take && !l.replicating) return 0;
                d=l.recipeExecuteData; speed=l.speedOverride;
            }
            else if(!take && e.minerId>0 && sys.minerPool!=null && e.minerId<sys.minerCursor)
            {
                var m=sys.minerPool[e.minerId];
                if(m.entityId!=id || m.productId!=item || m.period<=0) return 0;
                float scale=m.speed*GameMain.history.miningSpeedScale/10000f;
                if(m.type==EMinerType.Oil && m.veins!=null && m.veins.Length>0 && f.veinPool!=null &&
                    m.veins[0]>0 && m.veins[0]<f.veinCursor)
                    return ProductionSimulation.OilPerMinute(m.period,scale,f.veinPool[m.veins[0]].amount,VeinData.oilSpeedMultiplier,0,0);
                return ProductionSimulation.MiningPerMinute(m.period,scale,m.type==EMinerType.Water ? 1 : m.veinCount);
            }
            else return 0;
            if(d==null || d.timeSpend<=0) return 0;
            var ids=take ? d.requires : d.products;
            var counts=take ? d.requireCounts : d.productCounts;
            int k=ids==null ? -1 : Array.IndexOf(ids,item);
            return k<0 || counts==null || k>=counts.Length ? 0 : 3600d*speed*counts[k]/d.timeSpend;
        }
        private static IEnumerable<int> Trace(PlanetFactory f,Routes graph,End end)
        {
            var tr=f.cargoTraffic;
            var queue=new Queue<int>();
            var seen=new HashSet<int>();
            var makers=new HashSet<int>();
            var buyers=new HashSet<int>();
            double give=0,draw=0,burn=0;
            int plants=0;
            bool rods=end.Item==1802 && Grown(f);
            bool watch=end.RodWatch!=null;
            if(watch && (!rods || !end.Same(f))) yield break;
            var direct=rods ? new List<int>() : null;
            var ps=f.powerSystem;
            long heat=rods ? LDB.items.Select(1802).HeatValue : 0;
            long stock=0;
            int cubeBox=0;
            queue.Enqueue(watch ? PathId(tr,end.Belt) : end.Path);
            int hops=0;
            while(queue.Count>0)
            {
                yield return 1;
                int key=queue.Dequeue();
                if(key==0 || !seen.Add(key)) continue;
                if(++hops>300 || !watch && graph.Towers.Contains(key)) yield break;
                if(key>0)
                {
                    var p=Lane(tr,key);
                    if(p==null || p.buffer==null || p.pathLength>p.buffer.Length) yield break;
                    // Reject a mixed path even when the last eight are alike.
                    int length=p.pathLength;
                    for(int i=0;!watch && i<length;i++)
                    {
                        if(i%80==0)
                        {
                            yield return 1;
                            if(Lane(tr,key)!=p || p.pathLength!=length || p.buffer==null) yield break;
                        }
                        if(p.buffer[i]!=250) continue;
                        Cargo c; int id,offset;
                        if(p.GetCargoAtIndex(i,out c,out id,out offset) && c.item!=end.Item) yield break;
                    }
                    for(int i=0;p.inputPaths!=null && i<p.inputPaths.Count;i++)
                    {
                        queue.Enqueue(p.inputPaths[i]);
                        yield return 1;
                    }
                }
                else
                {
                    if(!Live(f,-key) || Battlefield(f,-key)) yield break;
                    int k=f.entityPool[-key].storageId;
                    if(k<=0 || k>=f.factoryStorage.storageCursor) yield break;
                    var s=f.factoryStorage.storagePool[k];
                    if(s==null || s.entityId!=-key || s.grids==null) yield break;
                    stock+=s.GetItemCount(end.Item);
                    if(cubeBox==0 && end.Item>=6001 && end.Item<=6003 && s.GetItemCount(end.Item)>0)
                        cubeBox=-key;
                    if(s.next>0 && s.next<f.factoryStorage.storageCursor)
                    {
                        var upper=f.factoryStorage.storagePool[s.next];
                        if(upper!=null) queue.Enqueue(-upper.entityId);
                    }
                }
                List<int> list;
                if(graph.Out.TryGetValue(key,out list))
                    foreach(int id in list)
                    {
                        yield return 1;
                        if(!Live(f,id) || !buyers.Add(id)) continue;
                        int gen=f.entityPool[id].powerGenId;
                        if(gen>0)
                        {
                            if(!rods || ps==null || ps.genPool==null || gen>=ps.genCursor ||
                                ps.genPool[gen].id!=gen || ps.genPool[gen].entityId!=id || heat<=0) yield break;
                            // Companion plants are booked separately in FusionBurn.
                            if(FactoryStock.Foreign(f,id))
                            {
                                if(key>0 && f.entityPool[id].protoId==2211) direct.Add(id);
                                burn+=ThermalFuelBudget.FullLoad(ps.genPool[gen].useFuelPerTick,heat);
                                plants++;
                            }
                            continue;
                        }
                        draw+=Machine(f,id,end.Item,true);
                    }
                if(!graph.In.TryGetValue(key,out list)) continue;
                foreach(int id in list)
                {
                    yield return 1;
                    if(!Live(f,id)) continue;
                    var e=f.entityPool[id];
                    if(e.stationId>0) { if(watch) continue; yield break; }
                    if(e.splitterId>0 && tr.splitterPool!=null && e.splitterId<tr.splitterCursor)
                    {
                        var s=tr.splitterPool[e.splitterId];
                        foreach(int b in new[]{s.input0,s.input1,s.input2,s.input3}) queue.Enqueue(PathId(tr,b));
                        if(Live(f,s.topId) && f.entityPool[s.topId].storageId>0) queue.Enqueue(-s.topId);
                    }
                    else if(e.beltId>0 || e.storageId>0) queue.Enqueue(Node(f,id));
                    else
                    {
                        int maker=id;
                        for(int floor=0;floor<20;floor++)
                        {
                            double rate=Machine(f,maker,end.Item,false);
                            if(rate<=0 || !makers.Add(maker)) break;
                            give+=rate;
                            int lab=f.entityPool[maker].labId;
                            if(lab<=0) break;
                            int next=f.factorySystem.labPool[lab].nextLabId;
                            if(next<=0 || next>=f.factorySystem.labCursor) break;
                            maker=f.factorySystem.labPool[next].entityId;
                        }
                    }
                }
            }
            if(rods)
            {
                end.RodBuyers=direct.ToArray();
                if(watch)
                {
                    end.RodWatch.I=end.RodBuyers;
                    yield break;
                }
                if(ps==null || ps.genPool==null || heat<=0) yield break;
                for(int i=1;i<ps.genCursor && i<ps.genPool.Length;i++)
                {
                    if(i%64==0) yield return 1;
                    var g=ps.genPool[i];
                    int id=g.entityId;
                    if(g.id!=i || !Live(f,id) || f.entityPool[id].protoId!=2211 || buyers.Contains(id) ||
                        !FactoryStock.Foreign(f,id)) continue;
                    plants++;
                    burn+=ThermalFuelBudget.FullLoad(g.useFuelPerTick,heat);
                }
                draw+=burn;
            }
            if(makers.Count==0 || !end.Same(f) || PathId(tr,end.Belt)!=end.Path || FullTail(f,end.Entity,end.Belt)!=end.Item ||
                !Allowed(f,end.Entity,end.Item) || FactoryStock.PickupLoad(f,end.Entity)>0) yield break;
            double limit=Math.Min(360,360d*tr.beltPool[end.Belt].speed);
            double free=Math.Max(0,Math.Min(limit,give-draw));
            if(rods && (!end.RodSurplus || Math.Abs(end.Capacity-free)>.01))
                UnityEngine.Debug.Log("DSP Layout Planner site search: rod belt surplus entity="+end.Entity+
                    " made="+give+" plants="+plants+" burn="+burn+" free="+free+" direct="+direct.Count);
            end.RodSurplus=rods;
            end.Capacity=free;
            var first=f.entityPool[makers.First()];
            end.Recipe=first.assemblerId>0 ? f.factorySystem.assemblerPool[first.assemblerId].recipeId :
                first.labId>0 ? f.factorySystem.labPool[first.labId].recipeId : -end.Item;
            if(end.Item>=6001 && end.Item<=6003) give=Math.Max(give,stock/60d);
            double estimate=Math.Min(limit,give-draw);
            if(estimate<=0) yield break;
            if(end.Makers.Length==0)
                UnityEngine.Debug.Log("DSP Layout Planner site search: end seen item="+end.Item+" entity="+end.Entity+
                    " perMinute="+Math.Round(estimate)+" machines="+makers.Count+" stock="+stock);
            end.Estimate=estimate; end.Makers=makers.ToArray();
            end.CubeBox=cubeBox>0 && end.FullBox(f,cubeBox) ? cubeBox : 0;
        }
        private sealed class Market
        {
            internal Routes Graph,Building;
            internal bool External,Found,Primed,Grown,MachineSeen,HadMachines;
            internal int Counted=-1;
            internal readonly Dictionary<long,double> Factors=new Dictionary<long,double>();
            internal readonly Dictionary<int,int> Sockets=new Dictionary<int,int>();
            internal readonly HashSet<int> Products=new HashSet<int>(),Making=new HashSet<int>();
            internal readonly Dictionary<int,End> Ends=new Dictionary<int,End>();
            internal readonly Dictionary<int,List<End>> Kinds=new Dictionary<int,List<End>>();
            internal readonly Queue<End> Work=new Queue<End>();
            internal readonly Dictionary<int,Pad> Pads=new Dictionary<int,Pad>();
            internal readonly Dictionary<int,long> Rest=new Dictionary<int,long>();
            internal readonly Dictionary<int,int> Misses=new Dictionary<int,int>();
            internal readonly Dictionary<int,long> NoEnd=new Dictionary<int,long>();
            internal readonly HashSet<int> Retried=new HashSet<int>();
            internal readonly Dictionary<int,Flow> Local=new Dictionary<int,Flow>();
            private IEnumerator<int> trace;
            internal bool Busy { get { return Graph!=null && (Work.Count!=0 || trace!=null); } }
            internal void Reset()
            {
                if(trace!=null) trace.Dispose();
                trace=null; current=null;
                foreach(var pad in Pads.Values) pad.Source.Pending=false;
                Ends.Clear(); Kinds.Clear(); Work.Clear(); Products.Clear(); Making.Clear();
                Graph=Building=null; Cursor=1; Sweeps=0; Primed=External=Found=false;
                Counted=-1; Grown=HadMachines=MachineSeen=false;
                Local.Clear(); Rates.Clear(); Batch.Clear(); Idle.Clear(); Last=-1;
                Boxes=null; Belts=null; Next=0;
            }
            private End current;
            internal void See(PlanetFactory f,EntityData e,long now)
            {
                long until;
                if(Pads.ContainsKey(e.id)) return;
                int since;
                if(Rest.TryGetValue(e.id,out until) && now<until)
                {
                    if(!Sockets.TryGetValue(e.id,out since) || since==GroundNews.Revision(f)) return;
                    if(!GroundNews.Touched(f,since,e.pos,20)) { Sockets[e.id]=GroundNews.Revision(f); return; }
                    Rest.Remove(e.id);
                }
                Sockets.Remove(e.id);
                int item=FullTail(f,e.id,e.beltId);
                if(item==0) return;
                End end;
                var belt=f.cargoTraffic.beltPool[e.beltId];
                if(!Ends.TryGetValue(e.id,out end) || !end.Same(f) || end.Item!=item || end.Path!=belt.segPathId ||
                    end.Sweep!=Sweeps-1)
                    Ends[e.id]=end=new End {Entity=e.id,Belt=e.beltId,Proto=e.protoId,Item=item,Path=belt.segPathId,
                        Position=e.pos,Since=now,Input=belt.mainInputId};
                end.Sweep=Sweeps; end.Hits++;
            }
            internal void Survey(long now)
            {
                if(Rest.Count>0)
                    foreach(int id in Rest.Where(p=>p.Value<=now).Select(p=>p.Key).ToArray()) Rest.Remove(id);
                External=Found; Found=false;
                HadMachines=MachineSeen; MachineSeen=false;
                if(Products.Count!=0 || Making.Count!=0)
                { Products.Clear(); Products.UnionWith(Making); Making.Clear(); }
                bool watching=Pads.Values.Any(p=>p.Source.RodWatch!=null && !p.Retire);
                if(Ends.Count>0 || Kinds.Count>0 || Graph!=null || watching)
                {
                    Kinds.Clear();
                    foreach(var p in Ends.ToArray())
                    {
                        var end=p.Value;
                        if(end.Sweep!=Sweeps) { Ends.Remove(p.Key); continue; }
                        if(end.Hits<3) continue;
                        List<End> list;
                        if(!Kinds.TryGetValue(end.Item,out list)) Kinds[end.Item]=list=new List<End>();
                        list.Add(end);
                        if(end.RodSurplus && !end.Pending && Building!=null && !Pads.ContainsKey(end.Entity))
                        { end.Pending=true; Work.Enqueue(end); }
                    }
                    Graph=Building;
                    Building=Ends.Count==0 && !watching ? null : new Routes();
                    // A connected tail is no longer idle. Refresh its direct buyers
                    // from the same sliced routes census, without repricing the tap.
                    if(watching && Graph!=null)
                        foreach(var pad in Pads.Values)
                            if(!pad.Retire && pad.Source.RodWatch!=null && !pad.Source.Pending)
                            { pad.Source.Pending=true; Work.Enqueue(pad.Source); }
                }
                if(Local.Count!=0) foreach(var p in Local.ToArray()) if(p.Value.Last!=now) Local.Remove(p.Key);
            }
            internal void Advance(PlanetFactory f,long now)
            {
                foreach(var pad in Pads.Values) pad.Sample(f,now);
                for(int i=0;i<48 && Graph!=null;i++)
                {
                    if(trace==null)
                    {
                        if(Work.Count==0) break;
                        current=Work.Dequeue();
                        if(current.RodWatch==null) current.Estimate=0;
                        trace=Trace(f,Graph,current).GetEnumerator();
                    }
                    if(trace.MoveNext()) continue;
                    trace.Dispose(); trace=null;
                    current.Pending=false; current.Checked=now;
                }
            }
            internal List<End> Ask(int item)
            {
                List<End> list;
                if(!Kinds.TryGetValue(item,out list)) return null;
                foreach(var end in list)
                    if(!end.Pending && (end.Checked==0 || GameMain.gameTick-end.Checked>=36000) && !Pads.ContainsKey(end.Entity))
                    { end.Pending=true; Work.Enqueue(end); }
                return list;
            }

            internal long Next,Start;
            internal int Cursor=1;
            internal long Last=-1;
            internal readonly Dictionary<int,Flow> Rates=new Dictionary<int,Flow>();
            internal readonly Dictionary<int,Reading> Batch=new Dictionary<int,Reading>();
            internal readonly Dictionary<int,double> Idle=new Dictionary<int,double>();
            internal int Sweeps;
            internal Dictionary<int,MallStock.Box> Boxes;
            internal Dictionary<int,SurfaceOutlet> Belts;
            internal void Add(int item,int held,bool usable,int pickup=0,int lot=0,int limit=0)
            {
                Reading sum;
                if(!Batch.TryGetValue(item,out sum)) Batch[item]=sum=new Reading();
                if(limit>0 && usable)
                {
                    if(held>=limit*.9) sum.Full+=held;
                    if(held>=limit*.5) sum.Half+=held;
                }
                sum.Stock+=held; sum.Usable|=usable; sum.Count++;
                if(lot>sum.Lot) { sum.Pickup=pickup; sum.Lot=lot; }
            }
            internal void Finish(long now)
            {
                foreach(var p in Batch)
                {
                    Flow v;
                    if(p.Key>100000)
                    {
                        int item=p.Key-100000;
                        if(!Local.TryGetValue(item,out v)) Local[item]=v=new Flow();
                        v.Sample(now,p.Value.Stock,p.Value.Count,p.Value.Usable,p.Value.Full,p.Value.Half,0);
                        continue;
                    }
                    if(!Rates.TryGetValue(p.Key,out v)) Rates[p.Key]=v=new Flow();
                    v.Pickup=p.Value.Pickup;
                    double idle;
                    Idle.TryGetValue(Math.Abs(p.Key),out idle);
                    v.Sample(now,p.Value.Stock,p.Value.Count,p.Value.Usable,p.Value.Full,p.Value.Half,p.Key<0 ? 0 : idle);
                }
                Survey(now);
                Idle.Clear();
                Sweeps++;
                if(Rates.Count+Local.Count!=Batch.Count)
                    foreach(int id in Rates.Keys.Where(i=>!Batch.ContainsKey(i)).ToArray()) Rates.Remove(id);
                Batch.Clear(); Boxes=null; Belts=null;
                Cursor=1; Next=Math.Max(now+6,Start+300);
            }
        }
        private static readonly ConditionalWeakTable<PlanetFactory,Market> markets=new ConditionalWeakTable<PlanetFactory,Market>();

        // Count positive slot increments so drone withdrawals do not cancel receipts.
        private sealed class Pad
        {
            internal End Source;
            internal StationComponent Station;
            internal BlockRecord Layout,Stamp;
            internal int Previous=-1,Received,Index,Windows,Low;
            internal double PreviousFlow;
            internal bool Retire,BlockedWindow,AwaitingRods;
            internal long Start,LastCheck,LastCargo;
            internal double Rate;
            internal void Sample(PlanetFactory f,long now)
            {
                if(Source.Pick>0 && !Source.Unextended(f)) { Retire=true; Lost("extended"); return; }
                if(Station==null || Station.storage==null || Station.slots==null || !Source.Same(f) ||
                    Station.id!=Stamp.I[6] || Station.entityId!=Stamp.I[7] || FactoryStock.Generation(f,Station.entityId)<=0)
                { Lost("removed"); return; }
                int slot=Array.FindIndex(Station.storage,s=>s.itemId==Source.Item && s.localLogic==ELogisticStorage.Supply);
                if(slot<0) { Lost("slot"); return; }
                if(Source.RodSurplus && Grown(f))
                {
                    if(Station.storage[slot].max==0) { Retire=true; Lost("closed"); return; }
                    int dry=Source.DryBuyer(f);
                    if(dry>0 && f.transport!=null && f.transport.GetStationComponent(Station.id)==Station)
                    {
                        // Zero stops belt intake. Drones can still draw the paid stock.
                        f.transport.SetStationStorage(Station.id,slot,1802,0,ELogisticStorage.Supply,ELogisticStorage.None,AutomationActor.Current);
                        Retire=true;
                        Lost("player fusion empty");
                        UnityEngine.Debug.Log("DSP Layout Planner site search: rod belt returned entity="+Source.Entity+
                            " cause=player fusion empty direct="+dry+" supply="+Station.storage[slot].count);
                        return;
                    }
                }
                var tr=f.cargoTraffic;
                var b=tr.beltPool[Source.Belt];
                if(Source.Pick>0)
                {
                    int id=Layout.I[Stamp.I[8]];
                    int k=Live(f,id) ? f.entityPool[id].inserterId : 0;
                    var sys=f.factorySystem;
                    if(k<=0 || sys==null || sys.inserterPool==null || k>=sys.inserterCursor ||
                        FactoryStock.Generation(f,id)<=0) { Lost("sorter"); return; }
                    var arm=sys.inserterPool[k];
                    if(arm.entityId!=id || arm.pickTarget!=Source.Pick || arm.filter!=Source.Item || arm.bidirectional ||
                        !Layout.I.Contains(arm.insertTarget)) { Lost("sorter changed"); return; }
                    if(now>=LastCheck && Source.Pick!=Source.CubeBox && !Source.Picks(f,id).Contains(Source.Pick))
                    { Retire=true; Lost("branch"); return; }
                }
                else if(b.outputId<=0 || PathId(tr,b.outputId)==0 || tr.beltPool[b.outputId].entityId!=Layout.I[Stamp.I[8]] ||
                    !ConstructionRecovery.BeltConnected(tr,b.id,b.outputId))
                { Lost("disconnected"); return; }
                // Check each paid segment in turn, including the port at the
                // far end. Repairs update the same layout's owner array.
                for(int n=0;n<4 && n<Layout.I.Length;n++)
                {
                    int id=Layout.I[Index];
                    Index=(Index+1)%Layout.I.Length;
                    if(!Live(f,id) || FactoryStock.Generation(f,id)<=0) { Lost("gap"); return; }
                    int k=f.entityPool[id].beltId;
                    if(k<=0) continue;
                    if(PathId(tr,k)<=0) { Lost("belt"); return; }
                    int next=tr.beltPool[k].outputId;
                    if(next==0 ? !Station.slots.Any(s=>s.beltId==k && s.dir==IODir.Input) :
                        PathId(tr,next)<=0 || !ConstructionRecovery.BeltConnected(tr,k,next) ||
                        !Layout.I.Contains(tr.beltPool[next].entityId))
                    { Lost("turned"); return; }
                }
                if(now>=LastCheck)
                {
                    LastCheck=now+60;
                    var path=Lane(tr,b.segPathId);
                    if(path==null || path.buffer==null || path.pathLength>path.buffer.Length) { Lost("path"); return; }
                    if(LastCargo==0) LastCargo=now;
                    for(int i=Math.Max(0,b.segIndex-80);i<Math.Min(path.pathLength,b.segIndex+b.segLength);i++)
                    {
                        Cargo c; int id,off;
                        if(path.buffer[i]!=250 || !path.GetCargoAtIndex(i,out c,out id,out off)) continue;
                        if(c.item!=Source.Item) { if(Source.Pick>0) Retire=true; Lost("item"); return; }
                        LastCargo=now;
                    }
                    if(!Source.Makers.Any(id=>Machine(f,id,Source.Item,false)>0))
                    { if(Source.Pick>0) Retire=true; Lost("recipe"); return; }
                }
                var store=Station.storage[slot];
                if(AwaitingRods && store.count>0)
                {
                    AwaitingRods=false;
                    Stamp.Add("arrived");
                    Stamp.D[1]=Rate=Source.Share;
                    UnityEngine.Debug.Log("DSP Layout Planner site search: rod belt arrived entity="+Source.Entity+
                        " stock="+store.count+" rate="+Rate);
                }
                if(Previous<0) { Start=now; BlockedWindow=false; }
                BlockedWindow|=store.max>0 && store.count>=store.max;
                if(Previous>=0) Received+=Math.Max(0,store.count-Previous);
                Previous=store.count;
                if(now-Start<3600) return;
                double flow=Math.Min(360,Received*3600d/(now-Start));
                Market market;
                if(BlockedWindow || flow==0 && now-LastCargo<3600)
                {
                    BlockedWindow=false; Received=0; Start=now;
                    return;
                }
                if(Source.Pick>0 && Source.Pick==Source.CubeBox && now-LastCargo>=3600)
                { Retire=true; Lost("box in use"); return; }
                if(markets.TryGetValue(f,out market))
                {
                    // Several short tails can share a single slot. Its growth
                    // must be credited only once, even across a reload.
                    if(flow>0 && market.Pads.Count>1)
                    {
                        double total=Source.Estimate;
                        foreach(var other in market.Pads.Values)
                            if(other!=this && other.Station==Station && other.Source.Item==Source.Item && other.Rate>0)
                                total+=other.Source.Estimate;
                        flow*=Source.Estimate/total;
                    }
                    if(++Windows>1 && flow<Source.Capacity*.65 && Source.Recipe!=0)
                    {
                        if(++Low==2)
                        {
                            double ratio=(flow+PreviousFlow)/2/Source.Capacity;
                            double prior;
                            if(market.Factors.TryGetValue(Source.Family,out prior)) ratio=Math.Min(prior,ratio);
                            market.Factors[Source.Family]=ratio;
                            UnityEngine.Debug.Log("DSP Layout Planner site search: end derated recipe="+Source.Recipe+
                                " machines="+Source.Makers.Length+" percent="+(int)(100*ratio));
                        }
                        PreviousFlow=flow;
                    }
                    else Low=0;
                }
                if(flow==0) Lost("empty");
                else
                {
                    if(Stamp.I[9]==0 || Math.Abs(Rate-flow)>Math.Max(5,Rate*.25))
                        UnityEngine.Debug.Log("DSP Layout Planner site search: end flow item="+Source.Item+" entity="+Source.Entity+" perMinute="+Math.Round(flow));
                    Stamp.I[9]=1;
                    Stamp.D[1]=Rate=Source.RodSurplus ? Math.Min(flow,Source.Capacity) : flow;
                }
                Received=0; Start=now;
            }
            private void Lost(string cause)
            {
                if(Rate>0 && (cause=="extended" || cause=="branch" || cause=="box in use"))
                    CompanionNews.Tell("coop.release",Source.Item);
                if(Rate>0) UnityEngine.Debug.Log("DSP Layout Planner site search: end lost item="+Source.Item+" entity="+Source.Entity+" cause="+cause);
                Stamp.D[1]=Rate=0; Previous=-1; Received=0;
            }
        }
        internal static void Track(PlanetFactory f,BlockRecord line,StationComponent station,End source)
        {
            if(f==null || station==null || line==null) return;
            var layout=line.Get("layout");
            if(layout==null || layout.I.Length==0) return;
            var t=line.Get("tail");
            if(source!=null)
            {
                int first=source.Pick>0 ? Array.FindIndex(layout.I,id=>Live(f,id) && f.entityPool[id].inserterId>0 &&
                    FactoryStock.Generation(f,id)>0) : Array.FindIndex(layout.I,id=>Live(f,id) && f.entityPool[id].beltId>0 &&
                    source.Same(f) && f.entityPool[id].beltId==f.cargoTraffic.beltPool[source.Belt].outputId);
                if(first<0) return;
                t=line.Add("tail");
                source.Save(t);
                t.I=t.I.Concat(new[]{station.id,station.entityId,first,0}).ToArray();
                t.D=new[]{source.Estimate,source.RodSurplus ? 0 : source.Share};
            }
            var end=source ?? End.Read(t);
            if(end==null || t.I.Length<10 || t.D.Length<2 || t.I[8]<0 || t.I[8]>=layout.I.Length ||
                !(t.D[1]>=0 && t.D[1]<=360) || t.I[6]!=station.id || t.I[7]!=station.entityId) return;
            bool awaiting=end.RodSurplus && t.Get("arrived")==null;
            if(end.RodSurplus)
            {
                end.RodWatch=t.Get("rodBuyers") ?? t.Add("rodBuyers");
                if(awaiting)
                {
                    t.D[1]=0;
                    if(end.RodWatch.T.Length==0) end.RodWatch.T=new[]{GameMain.gameTick};
                }
            }
            markets.GetOrCreateValue(f).Pads[end.Entity]=new Pad { Source=end,Station=station,Layout=layout,Stamp=t,Rate=t.D[1],AwaitingRods=awaiting };
            if(source==null) return;
            var market=markets.GetOrCreateValue(f);
            market.Misses.Remove(end.Item);
            market.NoEnd.Remove(end.Item);
            UnityEngine.Debug.Log("DSP Layout Planner site search: end pad item="+end.Item+" entity="+end.Entity+" station="+station.id);
            if(markets.GetOrCreateValue(f).Pads.Values.Count(p=>p.Station==station)==1)
                CompanionNews.Tell("coop.tail",end.Item,(int)end.Share,end.Entity);
        }
        internal static int Retiring(PlanetFactory f,BlockRecord line)
        {
            var t=line.Get("tail");
            Market m; Pad pad;
            return t!=null && t.I.Length>=10 && t.Get("pick")!=null && f!=null && markets.TryGetValue(f,out m) &&
                m.Pads.TryGetValue(t.I[0],out pad) && pad.Stamp==t && pad.Retire ? pad.Layout.I[t.I[8]] : 0;
        }
        internal static void Release(PlanetFactory f,BlockRecord line,bool removed)
        {
            var t=line.Get("tail");
            if(t==null || t.I.Length<5 || f==null) return;
            var m=markets.GetOrCreateValue(f);
            m.Pads.Remove(t.I[0]);
            long wait=removed && m.Retried.Add(t.I[0]) ? 7200 : 216000;
            m.Rest[t.I[0]]=GameMain.gameTick+wait;
            UnityEngine.Debug.Log("DSP Layout Planner site search: end lost item="+t.I[4]+" entity="+t.I[0]+" cause=released wait="+wait);
        }
        internal static void SaveEnds(PlanetFactory f,BlockRecord r)
        {
            Market m;
            if(f==null || !markets.TryGetValue(f,out m) || m.Rest.Count==0 && m.Retried.Count==0 && m.Factors.Count==0 &&
                m.Misses.Count==0 && m.NoEnd.Count==0 && !m.Grown) return;
            var ends=r.Add("ends",m.Retried.ToArray());
            ends.Times("rest",m.Rest);
            if(m.Misses.Count>0) ends.Counts("misses",m.Misses);
            if(m.NoEnd.Count>0) ends.Times("noEnd",m.NoEnd);
            ends.Add("sockets",m.Sockets.Keys.Where(m.Rest.ContainsKey).ToArray());
            if(m.Grown) ends.Add("grown");
            foreach(var p in m.Factors) ends.Add("factor",(int)(p.Key>>32),(int)p.Key).D=new[]{p.Value};
        }
        internal static void LoadEnds(PlanetFactory f,BlockRecord r)
        {
            var a=r.Get("ends");
            if(f==null || a==null) return;
            var m=markets.GetOrCreateValue(f);
            m.Retried.UnionWith(a.I);
            m.Grown=a.Get("grown")!=null;
            foreach(var p in a.All("factor"))
                if(p.I.Length>=2 && p.I[1]>0 && p.D.Length>0 && p.D[0]>=0 && p.D[0]<=1)
                    m.Factors[((long)p.I[0]<<32)+(uint)p.I[1]]=p.D[0];
            if(a.Get("rest")!=null) a.Get("rest").Restore(m.Rest);
            if(a.Get("misses")!=null) a.Get("misses").Restore(m.Misses);
            if(a.Get("noEnd")!=null) a.Get("noEnd").Restore(m.NoEnd);
            var sockets=a.Get("sockets");
            if(sockets!=null) foreach(int id in sockets.I) m.Sockets[id]=GroundNews.Revision(f);
        }
        internal static End RepairEnd(PlanetFactory f,BlockRecord layout,int entity)
        {
            Market m; Pad p;
            if(f==null || !markets.TryGetValue(f,out m) || !m.Pads.TryGetValue(entity,out p) || p.Layout!=layout ||
                !p.Source.Same(f)) return null;
            p.Source.Path=PathId(f.cargoTraffic,p.Source.Belt);
            return p.Source.Open(f) ? p.Source : null;
        }
        internal static End FindEnd(PlanetFactory f,int entity,int item)
        {
            Market m; End end; long until;
            return f!=null && FromPlayer!=Policy.None && markets.TryGetValue(f,out m) && m.Ends.TryGetValue(entity,out end) &&
                end.Item==item && end.Hits>=3 && end.Estimate>0 && !m.Pads.ContainsKey(entity) &&
                (!m.Rest.TryGetValue(entity,out until) || GameMain.gameTick>=until) && end.Open(f) ? end : null;
        }
        internal static void FailedRoute(PlanetFactory f,End end)
        {
            Market m;
            if(f==null || !markets.TryGetValue(f,out m)) return;
            long now=GameMain.gameTick;
            m.Rest[end.Entity]=now+36000;
            int misses;
            m.Misses.TryGetValue(end.Item,out misses);
            if(++misses<3) { m.Misses[end.Item]=misses; return; }
            m.Misses.Remove(end.Item);
            m.NoEnd[end.Item]=now+216000;
            UnityEngine.Debug.Log("DSP Layout Planner site search: no end usable item="+end.Item+" until="+m.NoEnd[end.Item]);
        }
        internal static void RestEnd(PlanetFactory f,int entity,long until)
        {
            Market m;
            if(f!=null && markets.TryGetValue(f,out m) && entity>0) m.Rest[entity]=until;
        }
        internal static void Blocked(PlanetFactory f,int entity)
        {
            Market m;
            if(f==null || !markets.TryGetValue(f,out m)) return;
            m.Sockets[entity]=GroundNews.Revision(f);
            m.Rest[entity]=GameMain.gameTick+216000;
        }
        private static readonly int[] Staples={1101,1102,1103,1104,1105,1106,1109,1114,1115,1201,1202,1203,1301,1303,6001,6002,6003};
        internal static bool IsStaple(int item) { return Array.IndexOf(Staples,item)>=0; }
        internal static bool SharedHome(PlanetFactory f)
        {
            Market m;
            return Active(f) || f!=null && markets.TryGetValue(f,out m) && (m.MachineSeen || m.HadMachines);
        }
        // Scheduling alone must not be the first request for staple belt ends.
        internal static bool SliceHome(PlanetFactory f)
        {
            Market m;
            return f!=null && markets.TryGetValue(f,out m) && m.Grown && Grown(f);
        }
        internal static bool Grown(PlanetFactory f)
        {
            Market m;
            if(f==null || FromPlayer==Policy.None || !markets.TryGetValue(f,out m)) return false;
            if(m.Grown && m.Sweeps<3) return true;
            if(!ActiveMarket(m)) { m.Grown=false; return false; }
            if(m.Counted!=m.Sweeps)
            {
                int count=0;
                foreach(int item in Staples)
                {
                    var options=m.Ask(item);
                    if(options!=null && options.Any(e=>e.Estimate>0) || Offered(f,item) || Delivered(f,item)>0) count++;
                }
                m.Counted=m.Sweeps;
                m.Grown=count>=(m.Grown ? 5 : 8);
            }
            return m.Grown;
        }
        internal static bool HasEnds(PlanetFactory f)
        {
            Market m;
            return f!=null && FromPlayer!=Policy.None && markets.TryGetValue(f,out m) && m.Kinds.Count>0;
        }
        internal static IEnumerable<End> Options(PlanetFactory f,int item)
        {
            foreach(var end in OptionSteps(f,item)) if(end!=null) yield return end;
        }
        // Charge the walk for rejected candidates too. Survey replaces each list
        // rather than editing a list already being read.
        internal static IEnumerable<End> OptionSteps(PlanetFactory f,int item)
        {
            Market m;
            if(f==null || FromPlayer==Policy.None || !markets.TryGetValue(f,out m)) yield break;
            long until;
            if(m.NoEnd.TryGetValue(item,out until) && GameMain.gameTick<until) yield break;
            var list=m.Ask(item);
            if(list==null) yield break;
            foreach(var end in list)
                if(end.Estimate>0 && (!end.RodSurplus || Grown(f) && end.DryBuyer(f)==0) &&
                    !m.Pads.Values.Any(p=>p.Source.Item==item && p.Source.Makers.Any(end.Makers.Contains)) &&
                    FindEnd(f,end.Entity,item)!=null)
                {
                    double scale;
                    if(!m.Factors.TryGetValue(end.Family,out scale)) yield return end;
                    else if(scale>0)
                    {
                        var adjusted=end.Stamp();
                        adjusted.Capacity*=scale;
                        adjusted.Estimate*=scale;
                        yield return adjusted;
                    }
                    else yield return null;
                }
                else yield return null;
        }
        internal static bool IdleSource(PlanetFactory f,int item)
        {
            if(!SharedHome(f) || FromPlayer==Policy.None) return false;
            Market m;
            if(!markets.TryGetValue(f,out m)) return false;
            var list=m.Ask(item);
            return m.Products.Contains(item) || list!=null && list.Any(e=>e.Pending || e.Estimate>0);
        }
        internal static bool PendingEnds(PlanetFactory f)
        {
            Market m;
            return HasEnds(f) && markets.TryGetValue(f,out m) && m.Busy;
        }
        internal static bool Offered(PlanetFactory f,int item)
        {
            Market m; Flow flow;
            return f!=null && FromPlayer!=Policy.None && markets.TryGetValue(f,out m) && ActiveMarket(m) &&
                m.Local.TryGetValue(item,out flow) && flow.Offered;
        }
        // One of these towers was full and still holds at least half.
        internal static bool Stocked(PlanetFactory f,int item)
        {
            Market m; Flow flow;
            return f!=null && FromPlayer!=Policy.None && markets.TryGetValue(f,out m) && ActiveMarket(m) &&
                m.Local.TryGetValue(item,out flow) && flow.Offered && flow.Stocked>0 && GameMain.gameTick-flow.Last<=36000;
        }
        internal static bool RodPending(PlanetFactory f)
        {
            Market m;
            return f!=null && markets.TryGetValue(f,out m) && m.Pads.Values.Any(p=>p.AwaitingRods && !p.Retire &&
                p.Source.RodWatch!=null && p.Source.RodWatch.T.Length>0 &&
                GameMain.gameTick-p.Source.RodWatch.T[0]<7200 && p.Station!=null && p.Station.storage!=null &&
                p.Station.storage.Any(s=>s.itemId==1802 && s.localLogic==ELogisticStorage.Supply && s.max>0));
        }
        // Local samples already include drone withdrawals. Keep a third of gains
        // for the player, but charge losses in full, even after a long stable run.
        internal static double Spare(PlanetFactory f,int item)
        {
            Market m; Flow flow;
            if(f==null || FromPlayer==Policy.None || !markets.TryGetValue(f,out m) || !ActiveMarket(m) ||
                !m.Local.TryGetValue(item,out flow) || !flow.Offered || flow.History.Count<2 ||
                GameMain.gameTick<flow.Last || GameMain.gameTick-flow.Last>36000 || !Unneeded(f,item))
                return double.NegativeInfinity;
            var first=flow.History.Peek();
            var last=first;
            // Limit the lookback to about three minutes so a recent drain is visible.
            foreach(var sample in flow.History)
            {
                if(flow.Last-sample.Key>=10800) first=sample;
                last=sample;
            }
            long span=last.Key-first.Key;
            if(span<3600) return double.NegativeInfinity;
            double change=(last.Value-first.Value)*3600d/span;
            return (change>0 ? change*2/3 : change)+last.Value/60d;
        }
        internal static double Delivered(PlanetFactory f,int item,double target=0)
        {
            Market m; Flow flow;
            if(f==null || FromPlayer==Policy.None || !markets.TryGetValue(f,out m) || m.Pads.Count==0 && m.Local.Count==0) return 0;
            double rate=m.Local.TryGetValue(item,out flow) && GameMain.gameTick-flow.Last<=36000 ? flow.Rate : 0;
            foreach(var p in m.Pads.Values) if(p.Source.Item==item) rate+=p.Rate;
            return rate>0 && Unneeded(f,item) ? rate : 0;
        }

        private static void Drone(PlanetFactory f,StationComponent h,bool own)
        {
            if(h.workDroneDatas==null) return;
            for(int k=0;k<h.workDroneCount && k<h.workDroneDatas.Length;k++)
            {
                var d=h.workDroneDatas[k];
                if(d.itemCount<=0 || (d.direction<0)!=own || d.endId<=0 || d.endId>=f.transport.stationCursor) continue;
                var other=f.transport.stationPool[d.endId];
                if(other==null || other.id!=d.endId || (!FactoryStock.Foreign(f,other.entityId))==own) continue;
                int source=own ? other.entityId : h.entityId;
                if(used.GetOrCreateValue(f).Add(source)) CompanionNews.Tell("coop.station",d.itemId,d.itemCount);
            }
        }

        // A machine of the person that is full of finished goods.
        private static void Waiting(AssemblerComponent[] pool,int id,Market m)
        {
            if(pool[id].id!=id || pool[id].recipeId<=0 || pool[id].produced==null) return;
            var data=pool[id].recipeExecuteData;
            if(data!=null && data.products!=null && (pool[id].replicating || pool[id].time>=data.timeSpend))
                foreach(int item in data.products) if(item==2203 || item==5001 || item==1405 || item==2103) m.Making.Add(item);
            if(pool[id].replicating) return;
            if(data==null || data.products==null || data.products.Length!=1 || data.timeSpend<=0 || pool[id].time<data.timeSpend) return;
            if(data.productCounts==null || data.productCounts.Length==0 || pool[id].produced.Length==0) return;
            int count=data.productCounts[0],held=pool[id].produced[0];
            bool full=pool[id].recipeType==ERecipeType.Smelt ? held+count>100 :
                held>count*(pool[id].recipeType==ERecipeType.Assemble ? 9 : 19);
            if(!full) return;
            m.Making.Add(data.products[0]);
            double sum;
            m.Idle.TryGetValue(data.products[0],out sum);
            m.Idle[data.products[0]]=sum+3600d*pool[id].speedOverride/data.timeSpend*count;
        }

        private sealed class Census { internal long From=-1; internal bool Grown; }
        private static readonly ConditionalWeakTable<PlanetFactory,Census> censuses=new ConditionalWeakTable<PlanetFactory,Census>();
        // In a grown factory the first order waits for three complete counts.
        // Right after loading a full tower would count as nothing.
        internal static bool Measured(PlanetFactory f)
        {
            if(f==null || FromPlayer==Policy.None || f.factorySystem==null || f.entityPool==null) return true;
            var c=censuses.GetOrCreateValue(f);
            long now=GameMain.gameTick;
            if(c.From<0 || now<c.From)
            {
                var pool=f.factorySystem.assemblerPool;
                int n=0;
                for(int i=1;i<f.factorySystem.assemblerCursor && n<10;i++)
                    if(pool[i].id==i && FactoryStock.Foreign(f,pool[i].entityId)) n++;
                c.From=now; c.Grown=n>=10;
            }
            if(!c.Grown || now-c.From>=7200) return true;
            Market m;
            if(!markets.TryGetValue(f,out m) || m.Sweeps<3) return false;
            if(m.Kinds.Count==0) return true;
            if(!m.Primed)
            {
                // These are offered to the first factory even before its
                // first forecast asks for a particular product.
                m.Primed=true;
                foreach(int item in Staples) m.Ask(item);
                foreach(int item in new[]{6001,6002,6003,1113,1115,1117,1118,1112,1114,1109,1105,1106,1003,1004,1205,1124,1802})
                    m.Ask(item);
            }
            return !m.Busy;
        }

        private static readonly ConditionalWeakTable<PlanetFactory,HashSet<int>> spared=new ConditionalWeakTable<PlanetFactory,HashSet<int>>();
        // The person's lines or shelves already give this. A recurring draw
        // needs a flow. For building kits a good lot within reach will do.
        internal static bool Stands(PlanetFactory f,int item,double perMinute,long lot=0)
        {
            if(f==null || FromPlayer==Policy.None || item<=0 || item>=6004 && item<=6006) return false;
            if(perMinute>0) return Rate(f,item,perMinute)+.01>=perMinute;
            if(lot<=0 && Active(f) && Rate(f,item)>=30) return true;
            if(item>=6001 && item<=6003 && !Active(f)) return false;
            var proto=LDB.items.Select(item);
            if(proto==null || ShelfCount(f,item)<Math.Max(lot,proto.CanBuild ? Math.Min(proto.StackSize,30) : 3L*proto.StackSize)) return false;
            if(spared.GetOrCreateValue(f).Add(item))
            {
                UnityEngine.Debug.Log("DSP Layout Planner site search: line not needed tick="+GameMain.gameTick+" item="+item+
                    " shelf="+ShelfCount(f,item));
                CompanionNews.Tell("skip.row",item);
            }
            return true;
        }

        internal static void Observe(PlanetFactory f,long now)
        {
            if(now%6!=0 || GameMain.history==null || f==null || f.entityPool==null || f.factorySystem==null || f.factoryStorage==null ||
                f.factoryStorage.storagePool==null || f.cargoTraffic==null || f.cargoTraffic.beltPool==null ||
                f.transport==null || f.transport.stationPool==null) return;
            if(FromPlayer==Policy.None)
            {
                Market old;
                if(markets.TryGetValue(f,out old) && old.Last>=0) old.Reset();
                return;
            }
            var m=markets.GetOrCreateValue(f);
            if(now<m.Last)
            {
                markets.Remove(f);
                m=markets.GetOrCreateValue(f);
            }
            if(m.Last==now) return;
            m.Last=now;
            if(m.Pads.Count!=0 || m.Graph!=null) m.Advance(f,now);
            if(now<m.Next) return;
            m.Next=now+6;
            if(m.Cursor==1) m.Start=now;
            int stop=Math.Min(Math.Min(f.entityCursor,f.entityPool.Length),m.Cursor+384),budget=12;
            while(m.Cursor<stop && budget>0)
            {
                int i=m.Cursor++;
                var e=f.entityPool[i];
                if(m.Building!=null && e.id==i) m.Building.Read(f,e);
                if(e.id!=i || e.stationId<=0 && e.storageId<=0 && e.beltId<=0 && e.assemblerId<=0) continue;
                if(e.assemblerId>0)
                {
                    if(e.assemblerId<f.factorySystem.assemblerCursor && FactoryStock.Foreign(f,i))
                    {
                        m.MachineSeen=true;
                        Waiting(f.factorySystem.assemblerPool,e.assemblerId,m);
                    }
                    continue;
                }
                if(e.stationId>0 && e.stationId<f.transport.stationCursor)
                {
                    var h=f.transport.stationPool[e.stationId];
                    if(h==null || h.id!=e.stationId || h.entityId!=i || h.storage==null || h.isCollector) continue;
                    bool own=!FactoryStock.Foreign(f,i);
                    Drone(f,h,own);
                    if(own) continue;
                    m.Found=true;
                    budget--;
                    foreach(var s in h.storage)
                    {
                        if(s.itemId<=0 || s.max<=0 || s.localLogic!=ELogisticStorage.Supply &&
                            s.remoteLogic!=ELogisticStorage.Supply) continue;
                        int n=RemoteOreStation.Unreserved(s);
                        bool spare=n>0 && Allowed(f,i,s.itemId);
                        // Judge remote supply against the player's target during temporary local rationing.
                        m.Add(s.itemId,n,spare,0,0,SlotLimit==null ? s.max : SlotLimit(f,h,s));
                        if(s.localLogic==ELogisticStorage.Supply) m.Add(100000+s.itemId,n,spare,0,0,s.max);
                        // Track actual imports separately from domestic production.
                        if(s.remoteLogic==ELogisticStorage.Demand) m.Add(-s.itemId,n,spare,0,0,s.max);
                    }
                }
                else if(e.storageId>0 && !Battlefield(f,i) && FactoryStock.Foreign(f,i))
                {
                    budget--;
                    m.Found=true;
                    if(m.Boxes==null) m.Boxes=MallStock.In(f).Where(box=>box.Locker==null)
                        .GroupBy(box=>box.Entity).ToDictionary(g=>g.Key,g=>g.First());
                    MallStock.Box b;
                    if(!m.Boxes.TryGetValue(i,out b)) continue;
                    var store=b.Find(f);
                    if(store!=null)
                    {
                        int spare=b.PickupCount(f);
                        m.Add(b.Item,store.GetItemCount(b.Item),spare>0,i,spare);
                    }
                }
                else if(e.beltId>0 && e.beltId<f.cargoTraffic.beltCursor &&
                    f.cargoTraffic.beltPool[e.beltId].outputId==0 && FactoryStock.Foreign(f,i))
                {
                    budget--;
                    m.See(f,e,now);
                    if(m.Belts==null) m.Belts=FactoryStock.In(f).Where(o=>o.SelfFed && !o.Finite)
                        .GroupBy(o=>o.EntityId).ToDictionary(g=>g.Key,g=>g.First());
                    SurfaceOutlet outlet;
                    if(!m.Belts.TryGetValue(i,out outlet) || !FactoryStock.Available(f,outlet)) continue;
                    int held=outlet.TailStock(f);
                    int spare=Free(f,i,outlet.ItemId,held);
                    m.Add(outlet.ItemId,held,spare>0,i,spare);
                }
            }
            if(m.Cursor>=Math.Min(f.entityCursor,f.entityPool.Length)) m.Finish(now);
        }

        internal static bool Active(PlanetFactory f)
        {
            Market m;
            return f!=null && FromPlayer!=Policy.None && markets.TryGetValue(f,out m) && ActiveMarket(m);
        }
        private static bool ActiveMarket(Market m)
        {
            return m.External || m.Rates.Count>0 || m.Kinds.Count>0 || m.Pads.Count>0;
        }
        internal static bool Makes(PlanetFactory f,int item)
        {
            Market m;
            return Active(f) && markets.TryGetValue(f,out m) && m.Products.Contains(item);
        }
        internal static int Pickup(PlanetFactory f,int item)
        {
            Market m;
            Flow v;
            return Active(f) && markets.TryGetValue(f,out m) && m.Rates.TryGetValue(item,out v) &&
                Allowed(f,v.Pickup,item) && FactoryStock.Foreign(f,v.Pickup) ? v.Pickup : 0;
        }
        internal static bool StartOre(PlanetFactory f,int item)
        {
            if(item!=1003 && item!=1004) return false;
            int target=item==1003 ? 420 : 300;
            // Two ore make one ingot. A person often ships or smelts only ingots.
            return Rate(f,item)>=target || Rate(f,item==1003 ? 1105 : 1106)>=target/2;
        }

        internal static double Rate(PlanetFactory f,int item,double target=0)
        {
            Market m;
            Flow flow;
            if(f==null || FromPlayer==Policy.None || !markets.TryGetValue(f,out m)) return 0;
            if(m.Kinds.Count==0 && m.Pads.Count==0 && !m.Rates.ContainsKey(item)) return 0;
            double ends=0;
            if(item>0 && m.Kinds.ContainsKey(item))
            {
                var seen=new HashSet<int>();
                foreach(var end in Options(f,item).OrderByDescending(e=>e.Estimate))
                    if(!end.Makers.Any(seen.Contains)) { seen.UnionWith(end.Makers); ends+=end.Share; }
            }
            foreach(var p in m.Pads.Values) if(p.Source.Item==item) ends+=p.Rate;
            if(!Unneeded(f,Math.Abs(item))) return 0;
            Flow local;
            if(ends>0 && m.Local.TryGetValue(item,out local) && GameMain.gameTick-local.Last<=36000) ends+=local.Rate;
            if(!m.Rates.TryGetValue(item,out flow) || GameMain.gameTick-flow.Last>36000 || flow.Rate<=0) return ends;
            double total=Math.Max(ends,flow.Rate);
            if(target>0)
            {
                int decision=total+.01>=target ? 1 : 2;
                if(flow.Decision!=decision && (flow.Notified<0 || GameMain.gameTick-flow.Notified>=300))
                {
                    CompanionNews.Tell(decision==1 ? "coop.skip" : "coop.extend",item,(int)Math.Ceiling(total));
                    flow.Decision=decision; flow.Notified=GameMain.gameTick;
                }
            }
            return total;
        }

        private static readonly ConditionalWeakTable<PlanetFactory,HashSet<int>> used=new ConditionalWeakTable<PlanetFactory,HashSet<int>>();
        // An unattended sorter or a belt extension cannot enforce a stock floor.
        internal static bool CanConnect(PlanetFactory f,int entity,int item)
        {
            return Allowed(f,entity,item) && (FromPlayer==Policy.All && f.entityPool[entity].storageId==0 ||
                !FactoryStock.Foreign(f,entity));
        }

        internal static void Took(PlanetFactory f,int entity,int item,int n)
        {
            if(n<=0 || f==null || !FactoryStock.Foreign(f,entity)) return;
            Projects project;
            if(projects.TryGetValue(f,out project)) project.Held.Remove(item);
            Market m;
            Flow flow;
            if(entity>0 && entity<f.entityCursor && (f.entityPool[entity].storageId>0 || f.entityPool[entity].beltId>0) &&
                markets.TryGetValue(f,out m) && m.Rates.TryGetValue(item,out flow)) flow.Drawn+=n;
            CompanionNews.Tell("take.player",item,n);
            Used(f,entity,item,n);
        }
        internal static void Used(PlanetFactory f,int entity,int item,int n)
        {
            // A completed row connection is independent of any earlier manual pickup.
            if(n==0 && FromPlayer==Policy.All && item>0 && Live(f,entity) && f.entityPool[entity].beltId>0 &&
                FactoryStock.Foreign(f,entity) && used.GetOrCreateValue(f).Add(-entity))
                CompanionNews.Tell("coop.end",item);
            if(n>0 && f!=null && entity>0 && FactoryStock.Foreign(f,entity) && used.GetOrCreateValue(f).Add(entity))
                CompanionNews.Tell("coop.use",item,n);
        }
    }

    internal static partial class MallStock
    {
        internal sealed class Receipts
        {
            private long start = -1;
            private int initial, previous, shortfalls, emptyWindows;
            internal int Item;
            internal long LastWithdrawal = -1;
            private double observed = double.PositiveInfinity;
            private int exportEntity, exportItem, lowStock, calmStock;
            private long exportStart, calmSince = -1;
            private long packedSince = -1;
            private int packedItem, packedCapacity;
            private double packedDraw;

            internal void CopyFrom(Receipts source)
            {
                start=source.start; initial=source.initial; previous=source.previous;
                shortfalls=source.shortfalls; emptyWindows=source.emptyWindows;
                Item=source.Item; LastWithdrawal=source.LastWithdrawal; observed=source.observed;
                exportEntity=source.exportEntity; exportItem=source.exportItem; lowStock=source.lowStock;
                calmStock=source.calmStock; calmSince=source.calmSince;
                exportStart=source.exportStart; packedSince=source.packedSince; packedItem=source.packedItem;
                packedCapacity=source.packedCapacity; packedDraw=source.packedDraw;
            }

            // A full or shared box needs its observation window across a
            // reload. Purchases still recheck the live count and capacity.
            internal void SaveSamples(BlockRecord r)
            {
                r.I=new[]{Item,initial,previous,shortfalls,emptyWindows,exportEntity,exportItem,lowStock,packedItem,packedCapacity,calmStock};
                r.T=new[]{start,LastWithdrawal,exportStart,packedSince,calmSince};
                r.D=new[]{observed,packedDraw};
            }
            internal void LoadSamples(BlockRecord r)
            {
                Item=r.I[0]; initial=r.I[1]; previous=r.I[2]; shortfalls=r.I[3]; emptyWindows=r.I[4];
                exportEntity=r.I[5]; exportItem=r.I[6]; lowStock=r.I[7]; packedItem=r.I[8]; packedCapacity=r.I[9];
                start=r.T[0]; LastWithdrawal=r.T[1]; exportStart=r.T[2]; packedSince=r.T[3];
                // Older records know nothing of a calm level.
                bool calm=r.I.Length>10 && r.T.Length>4;
                calmStock=calm ? r.I[10] : 0; calmSince=calm ? r.T[4] : -1;
                observed=r.D[0]; packedDraw=r.D[1];
            }
            internal int PackedReserve(int item, long tick, int held, int capacity, int stack, double draw)
            {
                if (held != capacity || capacity <= 0 || stack <= 0 || draw <= 0 || double.IsInfinity(draw) || double.IsNaN(draw))
                { packedSince = -1; return int.MaxValue; }
                if (packedSince < 0 || tick < packedSince || packedItem != item || packedCapacity != capacity || packedDraw != draw)
                { packedSince = tick; packedItem = item; packedCapacity = capacity; packedDraw = draw; }
                // An exporting warehouse can be full for the entire observation. In that
                // case there is no rising stock level to measure. Release one physical
                // stack only after saturation, retaining a minute of all exports combined.
                if (tick - packedSince < 1800) return int.MaxValue;
                return Math.Max(capacity - stack, (int)Math.Min(int.MaxValue, Math.Ceiling(draw)));
            }

            internal int ProtectedStock(int item, int arm, long tick, int held, double maximumDraw)
            {
                if (arm <= 0 || exportEntity != arm || exportItem != item || tick < exportStart)
                {
                    exportEntity = arm; exportItem = item; exportStart = tick; lowStock = held;
                    calmSince = tick; calmStock = held;
                }
                lowStock = Math.Min(lowStock, held);
                // Only the measured increase after the line started is available. Always
                // leave at least a minute of full-speed export in case the inlet pauses.
                if (arm <= 0 || tick - exportStart < 1800 || maximumDraw <= 0) return int.MaxValue;
                int minute = (int)Math.Min(int.MaxValue, Math.Ceiling(maximumDraw));
                int floor = Math.Max(lowStock, minute);
                if (calmSince < 0 || tick < calmSince || held < calmStock - minute) { calmSince = tick; calmStock = held; }
                // Measured from the highest level: a box that filled up and drains again is not calm.
                if (held > calmStock) calmStock = held;
                // A level that has not fallen for ten minutes would lie there for
                // ever while its owner crosses the planet for two ingots. Three
                // minutes of the line's draw stay. Fuel keeps its whole reserve,
                // a cold power plant costs more than a walk.
                if (tick - calmSince < 36000 || minute > 100000) return floor;
                var kind = LDB.items.Select(item);
                return kind == null || kind.HeatValue > 0 ? floor : Math.Min(floor, 3 * minute);
            }

            internal void Reset() { start = -1; }

            // A pickup can empty the box between two surveys. Compare against
            // the stock that would remain from the last sample after that pickup.
            internal void Collected(int item, int units)
            {
                if (item != Item || units <= 0) return;
                LastWithdrawal=GameMain.gameTick;
                calmStock = Math.Max(0, calmStock - units);
                if (start < 0) return;
                initial -= units;
                previous -= units;
            }

            internal double Rate(long tick, int count, double expected)
            {
                if(start>=0 && tick>=start && count<previous) LastWithdrawal=tick;
                if (start < 0 || tick < start || count < previous || observed == 0 && count > previous)
                {
                    start = tick; initial = count; shortfalls = emptyWindows = 0; observed = double.PositiveInfinity;
                }
                previous = count;
                long elapsed = tick - start;
                if (elapsed >= Math.Max(3600, Math.Ceiling(14400 / Math.Max(0.01, expected))))
                {
                    double upper = (count - initial + 1) * 3600.0 / elapsed;
                    shortfalls = upper + 0.0001 < expected ? shortfalls + 1 : 0;
                    emptyWindows = count == initial ? emptyWindows + 1 : 0;
                    observed = emptyWindows >= 2 ? 0 : shortfalls >= 2 ? upper : double.PositiveInfinity;
                    initial = count; start = tick;
                }
                return observed;
            }
        }

        internal sealed class Box
        {
            internal int Entity, Storage, Item, Exports;
            internal int LoadedInlet;
            internal int Dock,Slot;
            internal bool Shelf;
            internal double ReservedExport;
            internal double SpareExport(double inlet) { return Math.Max(0, inlet - ReservedExport); }
            internal static double MaximumDraw(double single, bool piling, int stacks)
            {
                // A piled cargo position can carry four items.
                return single * (piling ? 4.0 * Math.Max(1, stacks) : 1);
            }
            internal static double MaximumDraw(InserterComponent arm)
            {
                if (arm.stt <= 0 || arm.bidirectional) return double.PositiveInfinity;
                return MaximumDraw(18000000.0 / arm.stt, arm.canStack, Math.Max((int)arm.stackInput, (int)arm.stackOutput));
            }
            internal int Protected = int.MaxValue;

            internal static double FuelDraw(PlanetFactory factory, InserterComponent arm)
            {
                if (arm.bidirectional || arm.stt <= 0 || arm.filter <= 0 || arm.insertTarget <= 0 || arm.insertTarget >= factory.entityCursor) return 0;
                var target = factory.entityPool[arm.insertTarget];
                if (target.id != arm.insertTarget || target.powerGenId <= 0 || target.powerGenId >= factory.powerSystem.genCursor ||
                    !ThermalFuelBudget.Accepts(target.protoId, arm.filter)) return 0;
                var generator = factory.powerSystem.genPool[target.powerGenId];
                var fuel = LDB.items.Select(arm.filter);
                if (generator.id != target.powerGenId || generator.entityId != target.id || fuel == null || (fuel.FuelType & generator.fuelMask) == 0) return 0;
                return Math.Min(MaximumDraw(arm), ThermalFuelBudget.FullLoad(generator.useFuelPerTick, fuel.HeatValue));
            }
            internal bool Supplied, UnfilteredExport;
            internal Func<PlanetFactory,StorageComponent,bool> Locker;

            internal StorageComponent Find(PlanetFactory factory)
            {
                if(factory==null) return null;
                var system = factory.factoryStorage;
                if (system == null || system.storagePool==null || factory.entityPool==null || Entity <= 0 ||
                    Entity >= factory.entityCursor || factory.entityPool[Entity].id != Entity ||
                    PlayerStock.Battlefield(factory,Entity) || factory.entityPool[Entity].storageId != Storage || Storage <= 0 || Storage >= system.storageCursor) return null;
                var stock = system.storagePool[Storage];
                if(stock==null || Locker!=null && !Locker(factory,stock)) return null;
                // Goods are only carried away from a shelf. Its lid and its stack do not matter.
                if(Shelf) return stock.id==Storage && stock.entityId==Entity ? stock : null;
                // A player can mount a distributor between planning and pickup.
                // Its storage is already committed to a separate logistics system.
                bool output; int above,port;
                factory.ReadObjectConn(Entity,13,out output,out above,out port);
                if(above!=0) return null;
                return stock != null && stock.id == Storage && stock.entityId == Entity &&
                    stock.previous == 0 && stock.next == 0 ? stock : null;
            }

            internal bool StockpileRoom(PlanetFactory factory, int stack, out int count, out int capacity)
            {
                count = capacity = 0;
                return Exports == 0 && ProductCapacity(Find(factory), stack, out count, out capacity);
            }

            internal bool ProductCapacity(StorageComponent storage, int stack, out int count, out int capacity)
            {
                count = capacity = 0;
                if (storage == null || storage.grids==null || stack <= 0) return false;
                for (int i = 0; i < Math.Min(storage.grids.Length, storage.size - storage.bans); i++)
                {
                    var grid = storage.grids[i];
                    if (grid.filter != 0 && grid.filter != Item) continue;
                    if (grid.count > 0 && grid.itemId != Item) return false;
                    capacity += grid.filter == Item && grid.stackSize > 0 ? grid.stackSize : stack;
                    count += grid.count;
                }
                return capacity > 0;
            }

            internal bool Brimful(PlanetFactory factory,int percent)
            {
                if(factory==null || factory.factoryStorage==null || Shelf || Dock!=0 || Locker!=null || UnfilteredExport ||
                    FactoryStock.Generation(factory,Entity)<=0 || AutoBuilder.MotorReserved(factory,Entity)) return false;
                var proto=LDB.items.Select(Item);
                int held,room;
                return proto!=null && ProductCapacity(Find(factory),proto.StackSize,out held,out room) && held*100L>=room*(long)percent;
            }

            // What may be carried away by the bag may as well flow through a second belt.
            internal bool CanBranch(PlanetFactory factory)
            {
                return Exports==0 || Exports==1 && !UnfilteredExport &&
                    (SpareExport(FactoryStock.RefillRate(factory,Entity))>=30 || PickupCount(factory)>=600);
            }

            // A well filled chest of cubes can serve a second tower, and a third.
            internal bool Stocked(PlanetFactory factory,int least)
            {
                if(Item<6001 || Item>6006 || Exports>2 || !Brimful(factory,0)) return false;
                int held,room;
                return ProductCapacity(Find(factory),LDB.items.Select(Item).StackSize,out held,out room) && held>=least;
            }

            internal bool FreePort(PlanetFactory factory, int slot)
            {
                bool output; int other, otherSlot;
                factory.ReadObjectConn(Entity, slot, out output, out other, out otherSlot);
                return other == 0;
            }

            internal int PickupCount(PlanetFactory factory)
            {
                if(factory==null || factory.factoryStorage==null) return 0;
                if(Shelf) return PlayerStock.ShelfPickup(factory,this);
                // Final cubes still have to reach research. Intermediate
                // chests on the same paid line are never general inventory.
                if (Item==1802 && !FactoryStock.RodSource(factory,Entity,false)) return 0;
                if ((Item<6001 || Item>6006) && MatrixBuffers.Reserved(factory,Entity)) return Lent ? LineSpare(factory) : 0;
                var store = Find(factory);
                if (store == null) return 0;
                int count = store.GetItemCount(Item);
                return Math.Min(PlayerStock.Free(factory,Entity,Item,count,store),
                    Exports == 0 ? count : Math.Max(0, count - Protected));
            }

            // A cube line owns what lies in its chests. Coils pile up there by
            // the thousand all the same, while the builder beside it makes
            // magnets by hand. Whoever builds may ask for a lent copy of the
            // box. Half an hour of the line's own need always stays inside.
            internal bool Lent;
            internal const int LineKeep=600;
            internal Box Lend()
            {
                var copy=(Box)MemberwiseClone();
                copy.Lent=true;
                return copy;
            }
            internal static bool LineGood(int item)
            {
                return item==1101 || item==1102 || item==1104 || item==1108 || item==1110 ||
                    item==1201 || item==1202 || item==1301;
            }
            internal int LineSpare(PlanetFactory factory)
            {
                if(factory==null || factory.factoryStorage==null || Shelf || Dock!=0 || Locker!=null || UnfilteredExport || !LineGood(Item) ||
                    FactoryStock.Generation(factory,Entity)<=0 || AutoBuilder.MotorReserved(factory,Entity)) return 0;
                var store=Find(factory);
                if(store==null) return 0;
                int held=store.GetItemCount(Item);
                int keep=Math.Max(LineKeep*Math.Max(1,Exports),Protected==int.MaxValue ? 0 : Protected);
                return Math.Max(0,Math.Min(PlayerStock.Free(factory,Entity,Item,held,store),held-keep));
            }

            // A full chest of graphite may warm the companion even when a line draws from it. Half of the chest stays.
            internal const int FuelKeep=1500;
            internal int FuelCount(PlanetFactory factory)
            {
                int free=PickupCount(factory);
                if (Item!=1109 || factory==null || factory.factoryStorage==null || Shelf || Dock!=0 || Locker!=null || UnfilteredExport ||
                    FactoryStock.Generation(factory,Entity)<=0 || AutoBuilder.LogisticsBench.Reserved(factory,Entity)) return free;
                var store=Find(factory);
                if (store==null) return free;
                int held=store.GetItemCount(Item);
                return Math.Max(free,Math.Min(PlayerStock.Free(factory,Entity,Item,held,store),held-FuelKeep));
            }

            internal bool FeedsAnotherLine(PlanetFactory factory)
            {
                if (Shelf) return false;
                if (Exports != 0) return true;
                // Sorters can be connected during the interval between two factory surveys.
                for (int slot = 0; slot < 16; slot++)
                {
                    bool output; int other, otherSlot;
                    factory.ReadObjectConn(Entity, slot, out output, out other, out otherSlot);
                    if (other <= 0 || other >= factory.entityCursor || factory.entityPool[other].id != other) continue;
                    int id = factory.entityPool[other].inserterId;
                    if (id <= 0 || id >= factory.factorySystem.inserterCursor) continue;
                    var arm = factory.factorySystem.inserterPool[id];
                    if (arm.id == id && arm.entityId == other &&
                        (arm.pickTarget == Entity || arm.bidirectional && arm.insertTarget == Entity)) return true;
                }
                return false;
            }
        }

        // An inlet filter or an unambiguous upstream production belt identifies the replenished item.
        // An outlet can feed a consumer, but may only be allocated once.
        internal static Box[] Scan(PlanetFactory factory, Func<int, int> beltItem = null)
        {
            Box[] result=null;
            foreach(int step in ScanSteps(factory,beltItem,b=>result=b)) { }
            return result;
        }

        internal static IEnumerable<int> ScanSteps(PlanetFactory factory,Func<int,int> beltItem,Action<Box[]> finish)
        {
            var boxes = new Dictionary<int, Box>();
            var excluded = new HashSet<int>();
            var system = factory.factorySystem;
            for (int i = 1; i < system.inserterCursor; i++)
            {
                if ((i & 127)==0) yield return 0;
                var arm = system.inserterPool[i];
                if (arm.id != i || arm.entityId <= 0 || arm.entityId >= factory.entityCursor ||
                    factory.entityPool[arm.entityId].inserterId != i) continue;
                bool pick = arm.pickTarget > 0 && arm.pickTarget < factory.entityCursor && factory.entityPool[arm.pickTarget].id == arm.pickTarget;
                bool put = arm.insertTarget > 0 && arm.insertTarget < factory.entityCursor && factory.entityPool[arm.insertTarget].id == arm.insertTarget;
                if (put && factory.entityPool[arm.insertTarget].storageId > 0)
                {
                    if(pick && factory.entityPool[arm.pickTarget].assemblerId>0) FactoryStock.CheckCompact(factory,arm);
                    Record(boxes, excluded, factory.entityPool[arm.insertTarget], arm.filter == 0 && pick && beltItem != null ? beltItem(arm.pickTarget) : arm.filter, false,
                        !arm.bidirectional && pick && factory.entityPool[arm.pickTarget].beltId > 0);
                    if (pick && !arm.bidirectional && arm.itemCount > 0 && arm.itemId > 0 &&
                        arm.filter == arm.itemId && factory.entityPool[arm.pickTarget].beltId > 0)
                        boxes[arm.insertTarget].LoadedInlet = arm.pickTarget;
                }
                if (pick && factory.entityPool[arm.pickTarget].storageId > 0)
                {
                    double burn = put ? Box.FuelDraw(factory, arm) : 0;
                    int lab = put ? factory.entityPool[arm.insertTarget].labId : 0;
                    bool study = lab > 0 && system.labPool[lab].researchMode && Array.IndexOf(LabComponent.matrixIds, arm.filter) >= 0;
                    Record(boxes, excluded, factory.entityPool[arm.pickTarget], arm.filter, true,
                        !arm.bidirectional && put && (factory.entityPool[arm.insertTarget].beltId > 0 || burn > 0 || study),
                        burn > 0 ? burn : Box.MaximumDraw(arm));
                }
            }
            var result=new List<Box>();
            int checkedBoxes=0;
            foreach(var box in boxes.Values)
            {
                if ((++checkedBoxes & 63)==0) yield return 0;
                if (excluded.Contains(box.Entity) || !box.Supplied || box.Item <= 0) continue;
                var stock = box.Find(factory);
                if (stock != null && (!box.UnfilteredExport || stock.grids.All(g => g.count == 0 || g.itemId == box.Item)))
                    result.Add(box);
            }
            finish(result.ToArray());
        }

        private static void Record(Dictionary<int, Box> boxes, HashSet<int> excluded, EntityData entity, int filter, bool export, bool valid,
            double draw = 0)
        {
            Box box;
            if (!boxes.TryGetValue(entity.id, out box))
                boxes.Add(entity.id, box = new Box { Entity = entity.id, Storage = entity.storageId });
            if (!valid || !export && filter <= 0 || filter > 0 && box.Item > 0 && box.Item != filter) excluded.Add(entity.id);
            if (filter > 0) box.Item = filter;
            if (export && filter == 0) box.UnfilteredExport = true;
            if (export) { box.Exports++; box.ReservedExport += draw; }
            else box.Supplied = true;
        }
    }
}
