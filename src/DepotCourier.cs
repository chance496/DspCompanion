using System;
using System.Linq;
using UnityEngine;

namespace DspLayoutPlanner
{
    internal static class DepotCourier
    {
        internal const int Distributor=2107, Bot=5003;
        internal const int Technology=1608;

        // InternalTick pays 100 kJ plus 10 kJ per metre each way, and 300 J per
        // tick at rest. Leave 25% headroom. UI charge steps are 300 kW (5 kJ/t).
        internal static long ChargingLimit(double perMinute,double distance,int payload)
        {
            double flight=100000+20000*Math.Max(0,distance);
            double work=300+1.25*flight*Math.Max(0,perMinute)/(3600*Math.Max(1,payload));
            return 5000L*(long)Math.Max(3,Math.Min(30,Math.Ceiling(work/5000)));
        }

        internal static void ConfigureNew(PlanetFactory f,int entity,BuildPreview part,long limit)
        {
            if(limit<15000 || limit>150000 || limit%5000!=0 || entity<=0 || entity>=f.entityCursor) return;
            var e=f.entityPool[entity];
            if(e.id!=entity || e.protoId!=Distributor || e.powerConId<=0 || e.powerConId>=f.powerSystem.consumerCursor ||
                (e.pos-part.lpos).sqrMagnitude>0.01f || e.dispenserId<=0 || e.dispenserId>=f.transport.dispenserCursor) return;
            var d=f.transport.dispenserPool[e.dispenserId];
            var c=f.powerSystem.consumerPool[e.powerConId];
            if(d==null || d.id!=e.dispenserId || d.entityId!=entity || d.filter!=0 ||
                c.id!=e.powerConId || c.entityId!=entity || c.workEnergyPerTick!=part.desc.workEnergyPerTick) return;
            f.powerSystem.consumerPool[e.powerConId].workEnergyPerTick=limit;
            d.SetPCState(f.powerSystem.consumerPool);
        }

        internal static int RequiredBots(double perMinute,double distance,double speed,int payload)
        {
            if(!(perMinute>0) || !(distance>=0) || !(speed>0) || payload<1) return 0;
            double roundTrip=2*distance/speed+2;
            return (int)Math.Min(int.MaxValue,Math.Ceiling(roundTrip*perMinute/(60*payload)));
        }

        // BuildTool_Addon seats a dispenser on the storage collider, above slot 13.
        internal static BuildPreview Mount(PlanetFactory f,int box)
        {
            if(box<=0 || box>=f.entityCursor || f.factoryStorage==null) return null;
            var e=f.entityPool[box];
            if(e.id!=box || e.battleBaseId!=0 || e.storageId<=0 || e.storageId>=f.factoryStorage.storageCursor) return null;
            var s=f.factoryStorage.storagePool[e.storageId];
            if(s==null || s.entityId!=box || s.id!=e.storageId || s.topStorage!=s ||
                s.bottomStorage!=null && s.bottomStorage!=s) return null;
            bool output; int other,slot;
            f.ReadObjectConn(box,13,out output,out other,out slot);
            if(other!=0) return null;
            var support=LDB.items.Select(e.protoId);
            var item=LDB.items.Select(Distributor);
            if(support==null || item==null || item.prefabDesc==null || !item.prefabDesc.isDispenser ||
                support.prefabDesc==null || !support.prefabDesc.isStorage ||
                support.prefabDesc.colliders==null || support.prefabDesc.colliders.Length==0) return null;
            var roof=support.prefabDesc.colliders[0];
            float height=roof.pos.y+roof.ext.y;
            if(height<=0 || e.pos.sqrMagnitude<1) return null;
            var pos=(e.pos.magnitude+height)*e.pos.normalized;
            return new BuildPreview {item=item,desc=item.prefabDesc,lpos=pos,lpos2=pos,lrot=e.rot,lrot2=e.rot,
                inputObjId=box,inputFromSlot=13,inputToSlot=0};
        }

        internal static bool SupportAvailable(PlanetFactory f,BuildPreview part)
        {
            var roof=Mount(f,part.inputObjId);
            return roof!=null && part.inputFromSlot==13 && part.inputToSlot==0 &&
                part.item==roof.item && (roof.lpos-part.lpos).sqrMagnitude<0.0001f &&
                Math.Abs(Quaternion.Dot(roof.lrot,part.lrot))>0.99999f;
        }

        internal static bool WithinRange(Vector3 from,Vector3 to,float degrees)
        {
            return from.sqrMagnitude>1 && to.sqrMagnitude>1 && degrees>0 &&
                Vector3.Dot(from.normalized,to.normalized)>=Math.Cos(Math.Min(180,degrees)*Math.PI/180)-0.000001;
        }

        private static DispenserComponent Empty(PlanetFactory f,int entity)
        {
            var transport=f.transport;
            if(entity<=0 || entity>=f.entityCursor || transport==null) return null;
            var e=f.entityPool[entity];
            if(e.id!=entity || e.protoId!=Distributor || e.dispenserId<=0 || e.dispenserId>=transport.dispenserCursor) return null;
            var d=transport.dispenserPool[e.dispenserId];
            if(d==null || d.id!=e.dispenserId || d.entityId!=entity || d.filter!=0 ||
                d.storageId<=0 || d.storageId>=f.factoryStorage.storageCursor ||
                d.storage==null || d.storage!=f.factoryStorage.storagePool[d.storageId] ||
                d.playerMode!=EPlayerDeliveryMode.Both || d.storageMode!=EStorageDeliveryMode.None ||
                d.idleCourierCount!=0 ||
                d.workCourierCount!=0 || d.holdupItemCount!=0 || d.courierAutoReplenish) return null;
            bool output; int storage,slot;
            f.ReadObjectConn(entity,0,out output,out storage,out slot);
            if(output || slot!=13 || storage<=0 || storage>=f.entityCursor || d.storage.entityId!=storage ||
                f.entityPool[storage].id!=storage || f.entityPool[storage].battleBaseId!=0 || f.entityPool[storage].storageId!=d.storageId) return null;
            return d;
        }

        // Supply remains passive. The worker brings the paid fleet to the receiving box.
        // The game owns pairing, charge, loading and every subsequent flight.
        internal static bool Activate(Player worker,PlanetFactory f,int sender,int receiver,int item,int count)
        {
            if(sender==receiver || sender<=0 || sender>=f.entityCursor || receiver<=0 || receiver>=f.entityCursor ||
                count<1 || count>LDB.items.Select(Distributor).prefabDesc.dispenserMaxCourierCount ||
                item<=0 || worker.package.GetItemCount(Bot)<count ||
                !WithinRange(f.entityPool[sender].pos,f.entityPool[receiver].pos,GameMain.history.dispenserDeliveryMaxAngle)) return false;
            var a=Empty(f,sender);
            var b=Empty(f,receiver);
            if(a==null || b==null || b.workCourierDatas==null || b.workCourierDatas.Length<count ||
                a.storage==b.storage || !Dedicated(a.storage,item) || !Dedicated(b.storage,item)) return false;
            var t=f.transport;
            for(int i=1;i<t.dispenserCursor;i++)
            {
                var other=t.dispenserPool[i];
                if(other!=null && other.id==i && other.filter==item && other.storageMode!=EStorageDeliveryMode.None)
                    return false;
            }
            t.SetDispenserPlayerDeliveryMode(a.id,EPlayerDeliveryMode.None);
            t.SetDispenserPlayerDeliveryMode(b.id,EPlayerDeliveryMode.None);
            t.SetDispenserFilter(a.id,item);
            t.SetDispenserFilter(b.id,item);
            t.SetDispenserStorageDeliveryMode(a.id,EStorageDeliveryMode.Supply);
            t.SetDispenserStorageDeliveryMode(b.id,EStorageDeliveryMode.Demand);
            int inc;
            b.idleCourierCount=worker.package.TakeItem(Bot,count,out inc);
            return b.idleCourierCount==count;
        }

        private static bool Dedicated(StorageComponent store,int item)
        {
            return store.bans==0 && store.previous==0 && store.next==0 &&
                !store.grids.Any(g=>g.count>0 && g.itemId!=item || g.filter!=0 && g.filter!=item);
        }
    }
}
