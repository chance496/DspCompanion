using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace DspLayoutPlanner
{
    // Two local import stations may compete for the last foreign load.
    // Rebalance only within a connected production order. A donor may have
    // an unused duplicate outlet if another of its belts feeds the blocked machine.
    internal sealed class StationRelay : IDisposable
    {
        private readonly HashSet<int> products = new HashSet<int>();
        private long nextCheck;
        private int item, source, target, carried;
        private StationComponent from, to;
        private StorageComponent buffer;
        private SurfaceWalk path;
        internal int Delivered {get; private set;}
        internal bool Busy {get {return to!=null;}}
        internal string Status {get;private set;}

        internal StationRelay(params int[] goals)
        {
            foreach(int goal in goals)
            {
                products.Add(goal);
                var p=LDB.items.Select(goal);
                if(p!=null && p.maincraft!=null) products.UnionWith(p.maincraft.Items);
            }
        }

        private static bool Live(PlanetFactory f,StationComponent s,int slot,int item)
        {
            return s!=null && s.id>0 && s.id<f.transport.stationCursor && f.transport.stationPool[s.id]==s &&
                s.entityId>0 && s.entityId<f.entityCursor && f.entityPool[s.entityId].id==s.entityId &&
                f.entityPool[s.entityId].stationId==s.id && s.planetId==f.planet.id && !s.isCollector &&
                s.storage!=null && slot>=0 && slot<s.storage.Length && s.storage[slot].itemId==item &&
                s.storage[slot].localLogic==ELogisticStorage.None && s.storage[slot].keepMode==0 &&
                FreightNetwork.StandingDemand(s,item);
        }

        // Follow the actual station port rather than assuming a nearby
        // assembler used the closest of two belts carrying the same item.
        private static bool Follow(PlanetFactory f,int belt,HashSet<int> tiles,bool requireOpenEnd)
        {
            var traffic=f.cargoTraffic;
            for(;belt!=0;belt=traffic.beltPool[belt].outputId)
            {
                if(belt<=0 || belt>=traffic.beltCursor || traffic.beltPool[belt].id!=belt) return false;
                var part=traffic.beltPool[belt];
                if(part.entityId<=0 || part.entityId>=f.entityCursor ||
                    f.entityPool[part.entityId].beltId!=belt || !tiles.Add(part.entityId)) return false;
                if(requireOpenEnd && part.outputId==0)
                {
                    bool output; int other,remote;
                    f.ReadObjectConn(part.entityId,0,out output,out other,out remote);
                    if(other!=0) return false;
                }
            }
            return true;
        }

        private static HashSet<int> Outlet(PlanetFactory f,StationComponent hub,int slot,bool requireOpenEnd)
        {
            var tiles=new HashSet<int>();
            if(hub.slots==null) return null;
            foreach(var port in hub.slots.Where(p=>p.dir==IODir.Output && p.storageIdx==slot+1))
                if(!Follow(f,port.beltId,tiles,requireOpenEnd)) return null;
            return tiles.Count==0?null:tiles;
        }

        // A processor line can have a buffer between its receiver and the
        // assembler. Follow one dedicated warehouse, preserving the same
        // direction, product and consumer checks as a direct station belt.
        private static StorageComponent Buffer(PlanetFactory f,int id,HashSet<int> tiles,
            out HashSet<int> onward)
        {
            onward=null;
            var sys=f.factorySystem;
            int store=0;
            for(int i=1;i<sys.inserterCursor;i++)
            {
                var a=sys.inserterPool[i];
                if(a.id!=i || !tiles.Contains(a.pickTarget) || a.insertTarget<=0 || a.insertTarget>=f.entityCursor ||
                    f.entityPool[a.insertTarget].storageId<=0) continue;
                if(store!=0 || a.filter!=id || a.bidirectional) return null;
                store=a.insertTarget;
            }
            if(store==0) return null;
            var box=MallStock.In(f).FirstOrDefault(b=>b.Entity==store && b.Item==id && b.Locker==null &&
                b.Supplied && !b.UnfilteredExport && b.Exports==1);
            var chest=box==null ? null : box.Find(f);
            if(chest==null || chest.grids.Any(g=>g.count>0 && g.itemId!=id)) return null;
            var belt=new HashSet<int>();
            for(int i=1;i<sys.inserterCursor;i++)
            {
                var a=sys.inserterPool[i];
                if(a.id!=i) continue;
                if(a.insertTarget==store && (!tiles.Contains(a.pickTarget) || a.filter!=id || a.bidirectional)) return null;
                if(a.pickTarget!=store) continue;
                if(a.filter!=id || a.bidirectional || a.insertTarget<=0 || a.insertTarget>=f.entityCursor ||
                    f.entityPool[a.insertTarget].beltId<=0 || belt.Count!=0 ||
                    !Follow(f,f.entityPool[a.insertTarget].beltId,belt,true)) return null;
            }
            if(belt.Count==0 || belt.Overlaps(tiles)) return null;
            onward=belt;
            return chest;
        }

        private bool Connected(PlanetFactory f,StationComponent hub,int slot,bool needs)
        {
            StorageComponent unused;
            return TracePort(f,hub,slot,needs,out unused);
        }

        private bool TracePort(PlanetFactory f,StationComponent hub,int slot,bool needs,out StorageComponent chest)
        {
            chest=null;
            int id=hub.storage[slot].itemId;
            var sys=f.factorySystem;
            var tiles=Outlet(f,hub,slot,!needs);
            if(tiles==null) return false;
            HashSet<int> onward;
            chest=Buffer(f,id,tiles,out onward);
            if(chest!=null) tiles.UnionWith(onward);
            bool found=false, usedBuffer=false;
            for(int i=1;i<sys.inserterCursor;i++)
            {
                var arm=sys.inserterPool[i];
                if(arm.id!=i || !tiles.Contains(arm.pickTarget)) continue;
                if(arm.filter!=id && arm.filter!=0) return false;
                if(arm.insertTarget<=0 || arm.insertTarget>=f.entityCursor || arm.bidirectional) return false;
                if(chest!=null && arm.insertTarget==chest.entityId) continue;
                if(chest!=null && onward.Contains(arm.pickTarget)) usedBuffer=true;
                int machine=f.entityPool[arm.insertTarget].assemblerId;
                if(machine<=0 || machine>=sys.assemblerCursor) return false;
                var m=sys.assemblerPool[machine];
                if(m.id!=machine || m.entityId!=arm.insertTarget || m.recipeExecuteData==null ||
                    m.recipeExecuteData.products==null || !m.recipeExecuteData.products.Any(products.Contains)) return false;
                int missing=CompanionSupport.Missing(f,m);
                if(needs && missing==id) return true;
                if(!needs && (missing==id || missing==0)) return false;
                found=true;
            }
            if(chest!=null && !usedBuffer) return false;
            if(needs || found) return !needs && found;
            // The duplicate belt is a stub. An unconnected warehouse elsewhere
            // on the planet is not a source. Prove that another output already
            // serves an assembler with this exact shortage.
            for(int k=0;k<hub.storage.Length;k++)
            {
                if(k==slot || hub.storage[k].itemId<=0) continue;
                var other=Outlet(f,hub,k,false);
                if(other==null) continue;
                for(int i=1;i<sys.inserterCursor;i++)
                {
                    var arm=sys.inserterPool[i];
                    if(arm.id!=i || arm.bidirectional || !other.Contains(arm.pickTarget) ||
                        arm.insertTarget<=0 || arm.insertTarget>=f.entityCursor ||
                        arm.filter!=0 && arm.filter!=hub.storage[k].itemId) continue;
                    int machine=f.entityPool[arm.insertTarget].assemblerId;
                    if(machine<=0 || machine>=sys.assemblerCursor) continue;
                    var m=sys.assemblerPool[machine];
                    if(m.id==machine && m.entityId==arm.insertTarget && CompanionSupport.Missing(f,m)==id &&
                        m.recipeExecuteData.products!=null && m.recipeExecuteData.products.Any(products.Contains) &&
                        Array.IndexOf(m.recipeExecuteData.requires,hub.storage[k].itemId)>=0) return true;
                }
            }
            return false;
        }

        private static int Room(StationStore s)
        {
            return Math.Max(0,s.max-s.count-Math.Max(0,s.localOrder)-Math.Max(0,s.remoteOrder));
        }

        private static int Spare(StationStore s)
        {
            int reserve=Math.Max(12,LDB.items.Select(s.itemId).StackSize/2);
            return Math.Max(0,s.count+Math.Min(0,s.localOrder)+Math.Min(0,s.remoteOrder)-reserve);
        }

        private static int Spare(StorageComponent box,int product)
        {
            return box==null ? 0 : Math.Max(0,box.GetItemCount(product)-Math.Max(12,LDB.items.Select(product).StackSize/2));
        }

        internal static int CarriedRings(int product,int stock,int ordered,int held,int room)
        {
            return product==1205 && stock==0 && ordered==0 && room>0 && held>0 ? Math.Min(room,held) : 0;
        }

        private bool fromBag;
        private bool Select(Player worker)
        {
            var f=worker.factory;
            var net=f.transport;
            if(net==null || net.stationCursor<=1) return false;
            for(int i=1;i<net.stationCursor;i++)
            {
                var dest=net.stationPool[i];
                if(dest==null || dest.id!=i || dest.storage==null) continue;
                for(int k=0;k<dest.storage.Length;k++)
                {
                    var order=dest.storage[k];
                    if(order.itemId<=0 || order.count!=0 || order.remoteOrder!=0 || order.localOrder!=0 ||
                        !Live(f,dest,k,order.itemId) || Room(order)==0) continue;
                    // Construction may already have collected a batch from the
                    // launch line. Return it through its own standing demand
                    // belt, with the same walk and live consumer check as a relay.
                    int give=CarriedRings(order.itemId,order.count,order.remoteOrder,
                        worker.package.GetItemCount(order.itemId),Room(order));
                    if(give>0 && products.Contains(1802) && RemoteIndustry.Current!=null &&
                        RemoteIndustry.Current.Owns(f.planet,dest) && !StationFeed.HasActive(dest,order.itemId) &&
                        Connected(f,dest,k,true))
                    {
                        item=order.itemId; target=k; to=dest; carried=give; fromBag=true;
                        return true;
                    }
                    for(int j=1;j<net.stationCursor;j++)
                    {
                        var donor=net.stationPool[j];
                        if(i==j || donor==null || donor.id!=j || donor.storage==null) continue;
                        int n=Array.FindIndex(donor.storage,s=>s.itemId==order.itemId);
                        StorageComponent chest;
                        if(n<0 || !Live(f,donor,n,order.itemId) ||
                            ReactorFuel.Room(worker.package,LDB.items.Select(order.itemId))<=0 ||
                            !Connected(f,dest,k,true) || !TracePort(f,donor,n,false,out chest)) continue;
                        buffer=Spare(donor.storage[n])>0 ? null : chest;
                        if(Spare(donor.storage[n])<=0 && Spare(buffer,order.itemId)<=0) continue;
                        item=order.itemId;
                        source=n; target=k; from=donor; to=dest; carried=0;
                        return true;
                    }
                }
            }
            return false;
        }

        internal bool Tick(Player worker,long tick)
        {
            if(!AutomationActor.IsCompanion || worker!=AutomationActor.Current || worker.factory==null) return false;
            if(!Busy)
            {
                if(tick<nextCheck) return false;
                nextCheck=tick+900;
                if(!Select(worker)) return false;
            }
            var f=worker.factory;
            try
            {
                if(!Live(f,to,target,item) || carried==0 && !Live(f,from,source,item)) return End();
                if(SurfaceWalk.Pending(ref path,tick)) return true;
                bool collect=carried==0;
                int entity=collect ? (buffer!=null?buffer.entityId:from.entityId) : to.entityId;
                if(entity<=0 || entity>=f.entityCursor || f.entityPool[entity].id!=entity) return End();
                var pos=f.entityPool[entity].pos;
                Status=LayoutPlanner.ItemName(item)+(collect?" · 여유 입고분 수거":" · 부족한 라인의 물류역으로 "+carried+"개 운반");
                if((worker.position-pos).sqrMagnitude>64)
                {
                    var route=SurfaceWalk.PickupPath(worker,SurfaceGround.Survey(f.planet,worker.position),pos,6f);
                    if(route==null) return End();
                    path=new SurfaceWalk(worker,route,pos,6f,8f);
                    return true;
                }
                int count,inc,unused;
                if(collect)
                {
                    StorageComponent live;
                    if(to.storage[target].count>0 || to.storage[target].remoteOrder!=0 || to.storage[target].localOrder!=0 ||
                       !TracePort(f,from,source,false,out live) || buffer!=null && live!=buffer ||
                       !Connected(f,to,target,true)) return End();
                    int spare=buffer==null ? Spare(from.storage[source]) : Spare(buffer,item);
                    count=Math.Min(spare,Math.Min(Room(to.storage[target]),
                        Math.Min(ReactorFuel.Room(worker.package,LDB.items.Select(item)),GameMain.history.logisticShipCarries)));
                    if(count<=0) return End();
                    int picked=item;
                    if(buffer==null) from.TakeItem(ref picked,ref count,out inc);
                    else count=buffer.TakeItem(item,count,out inc);
                    if(count<=0) return End();
                    carried=worker.package.AddItemStacked(picked,count,inc,out unused);
                    if(carried<count)
                    {
                        if(buffer==null) from.AddItem(picked,count-carried,unused);
                        else { int unusedInc; buffer.AddItemStacked(picked,count-carried,unused,out unusedInc); }
                    }
                    if(buffer!=null && carried>0) FactoryStock.Collected(f,buffer,item,carried);
                    if(carried<=0 || picked!=item) return End();
                    return true;
                }
                if(fromBag && (RemoteIndustry.Current==null || !RemoteIndustry.Current.Owns(f.planet,to) ||
                    StationFeed.HasActive(to,item) || to.storage[target].count!=0 ||
                    to.storage[target].remoteOrder!=0 || to.storage[target].localOrder!=0)) return End();
                if(!Connected(f,to,target,true)) return End();
                count=Math.Min(carried,Room(to.storage[target]));
                if(count<=0) return End();
                int cargo=item;
                worker.package.TakeTailItems(ref cargo,ref count,out inc,false);
                if(count<=0) return End();
                int accepted=to.AddItem(cargo,count,inc);
                if(accepted<count)
                    worker.package.AddItemStacked(cargo,count-accepted,inc-inc*accepted/count,out unused);
                if(fromBag && accepted>0) Debug.Log("DSP Layout Planner site search: returned launch stock tick="+
                    tick+" gid="+to.gid+" item="+item+" accepted="+accepted);
                Delivered+=accepted;
                FactoryStock.Changed(f);
                return End();
            }
            catch(SurfaceRouteUnavailable) { return End(); }
        }

        private bool End()
        {
            Dispose();
            return false;
        }

        public void Dispose()
        {
            if(path!=null) path.Dispose();
            path=null;
            from=to=null;
            buffer=null;
            fromBag=false;
            carried=0;
        }
    }
}
