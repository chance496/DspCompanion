using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace DspLayoutPlanner
{
    // Use the game's two storage modes, dispatch rules, range and electricity.
    // A new channel must have a dedicated inlet and an unallocated live surplus.
    internal sealed class CourierRoute
    {
        private readonly Player worker;
        private readonly PlanetFactory factory;
        private readonly CompanionSupport.Request target;
        private readonly int source,bots;
        private int directArm;
        private readonly StorageComponent sourceStore;
        private StorageComponent destinationStore;
        private int destination,sender,receiver;
        private BuildPreview newStore,sorter,roof;
        private int phase;
        private readonly Vector3 origin;
        internal int DeliveryArm { get; private set; }
        internal bool Connected { get; private set; }
        internal int Count { get { return bots; } }
        private const int Tower=DepotCourier.Distributor,Bot=DepotCourier.Bot;

        private CourierRoute(Player worker,CompanionSupport.Request target,int from,int to,int bots)
        {
            this.worker=worker; this.target=target; factory=worker.factory;
            source=from; destination=to; this.bots=bots;
            origin=factory.entityPool[from].pos;
            sourceStore=Storage(factory,from,target.Item);
            destinationStore=Storage(factory,to,target.Item);
        }

        private static StorageComponent Storage(PlanetFactory f,int entity,int item)
        {
            if(entity<=0 || entity>=f.entityCursor || f.factoryStorage==null) return null;
            var e=f.entityPool[entity];
            if(e.id!=entity || e.battleBaseId!=0 || e.storageId<=0 || e.storageId>=f.factoryStorage.storageCursor) return null;
            var s=f.factoryStorage.storagePool[e.storageId];
            if(s==null || s.id!=e.storageId || s.entityId!=entity || s.previous!=0 || s.next!=0 ||
                s.bans!=0 || s.grids.Any(g=>g.filter!=0 && g.filter!=item || g.count>0 && g.itemId!=item)) return null;
            return s;
        }

        private static int Outlet(PlanetFactory f,int box,CompanionSupport.Request target)
        {
            if(Storage(f,box,target.Item)==null) return 0;
            var r=LDB.recipes.Select(target.Recipe);
            int link=0;
            for(int i=0;i<12;i++)
            {
                bool output; int id,port;
                f.ReadObjectConn(box,i,out output,out id,out port);
                if(id==0) continue;
                if(link!=0 || id<0 || id>=f.entityCursor || f.entityPool[id].id!=id) return 0;
                int k=f.entityPool[id].inserterId;
                if(k<=0 || k>=f.factorySystem.inserterCursor) return 0;
                var a=f.factorySystem.inserterPool[k];
                if(a.id!=k || a.entityId!=id || a.bidirectional || a.pickTarget!=box || a.insertTarget!=target.Entity ||
                    a.itemCount>0 && a.itemId!=target.Item ||
                    a.filter!=target.Item && (a.filter!=0 || r==null || r.Items.Length!=1 || r.Items[0]!=target.Item)) return 0;
                link=id;
            }
            return link;
        }

        internal static int Receiver(PlanetFactory f,CompanionSupport.Request target)
        {
            if(!target.Matches(f) || target.Item<=0) return 0;
            var slots=LDB.items.Select(f.entityPool[target.Entity].protoId).prefabDesc.slotPoses;
            for(int i=0;slots!=null && i<slots.Length;i++)
            {
                bool output; int other,slot;
                f.ReadObjectConn(target.Entity,i,out output,out other,out slot);
                if(other<=0 || other>=f.entityCursor || f.entityPool[other].id!=other) continue;
                int k=f.entityPool[other].inserterId;
                if(k<=0 || k>=f.factorySystem.inserterCursor) continue;
                var arm=f.factorySystem.inserterPool[k];
                if(arm.insertTarget!=target.Entity || arm.pickTarget<=0 ||
                    Outlet(f,arm.pickTarget,target)!=other || DepotCourier.Mount(f,arm.pickTarget)==null) continue;
                return arm.pickTarget;
            }
            return 0;
        }

        private static bool ChannelFree(PlanetFactory f,int item)
        {
            var transport=f.transport;
            if(transport==null || transport.dispenserPool==null) return false;
            for(int i=1;i<transport.dispenserCursor;i++)
            {
                var other=transport.dispenserPool[i];
                if(other!=null && other.id==i && other.filter==item) return false;
            }
            return true;
        }

        // An assembler can feed a storage building directly. This link has no belt
        // endpoint and must not be advertised as unused belt capacity.
        private static double DirectRate(PlanetFactory f,int box,int item,out int inlet,bool active)
        {
            inlet=0;
            double rate=0;
            var system=f.factorySystem;
            for(int slot=0;slot<12;slot++)
            {
                bool output; int other,port;
                f.ReadObjectConn(box,slot,out output,out other,out port);
                if(other==0) continue;
                if(inlet!=0 || other<1 || other>=f.entityCursor || f.entityPool[other].id!=other) return 0;
                int k=f.entityPool[other].inserterId;
                if(k<=0 || k>=system.inserterCursor) return 0;
                var arm=system.inserterPool[k];
                if(arm.id!=k || arm.entityId!=other || arm.insertTarget!=box || arm.bidirectional ||
                    arm.filter!=0 && arm.filter!=item || arm.stt<=0 || arm.itemCount>0 && arm.itemId!=item ||
                    arm.pickTarget<1 || arm.pickTarget>=f.entityCursor) return 0;
                var e=f.entityPool[arm.pickTarget];
                if(e.id!=arm.pickTarget || e.assemblerId<=0 || e.assemblerId>=system.assemblerCursor) return 0;
                var m=system.assemblerPool[e.assemblerId];
                var data=m.recipeExecuteData;
                if(m.id!=e.assemblerId || m.entityId!=e.id || m.recipeId<=0 || m.speed<=0 || data==null ||
                    data.products==null || data.products.Length!=1 || data.products[0]!=item ||
                    data.productCounts==null || data.productCounts.Length!=1 || data.timeSpend<=0 ||
                    active && !m.replicating && (m.produced==null || m.produced.Length!=1 || m.produced[0]==0)) return 0;
                inlet=other;
                rate=Math.Min(18000000d/arm.stt * FactorySurvey.NetworkFraction(f.powerSystem,arm.pcId,other),
                    3600d*m.speed*data.productCounts[0]/data.timeSpend*FactorySurvey.NetworkFraction(f.powerSystem,m.pcId,e.id));
            }
            return rate;
        }

        private static IEnumerable<MallStock.Box> MachineStores(PlanetFactory f,int item,int minimum)
        {
            var storage=f.factoryStorage;
            if(storage==null) yield break;
            for(int k=1;k<storage.storageCursor;k++)
            {
                var store=storage.storagePool[k];
                if(store==null || store.id!=k || store.GetItemCount(item)<minimum ||
                    Storage(f,store.entityId,item)!=store) continue;
                int arm;
                if(DirectRate(f,store.entityId,item,out arm,true)<=0) continue;
                yield return new MallStock.Box{Entity=store.entityId,Storage=k,Item=item,Supplied=true};
            }
        }

        internal static CourierRoute Plan(Player player,CompanionSupport.Request target)
        {
            var f=player.factory; var h=GameMain.history;
            if(target.Item<=0 || target.Demand<=0 || player!=AutomationActor.Current || !AutomationActor.IsCompanion ||
                !h.ItemUnlocked(Tower) || !h.ItemUnlocked(Bot) || !h.ItemUnlocked(2101) ||
                h.dispenserDeliveryMaxAngle<=0 || h.logisticCourierCarries<1 || h.logisticCourierSpeedModified<=0 ||
                !target.StillNeeded(f) || !ChannelFree(f,target.Item)) return null;
            var proto=LDB.items.Select(target.Item);
            if(proto==null || proto.IsFluid || proto.StackSize<1) return null;
            int to=Receiver(f,target);
            var point=to==0 ? target.Position : f.entityPool[to].pos;
            foreach(var box in MallStock.Reserves(f).Concat(MachineStores(f,target.Item,h.logisticCourierCarries))
                .Where(b=>b.Supplied && b.Item==target.Item && b.Entity!=to &&
                b.PickupCount(f)>=h.logisticCourierCarries && !b.FeedsAnotherLine(f))
                .OrderBy(b=>(f.entityPool[b.Entity].pos-point).sqrMagnitude))
            {
                var from=f.entityPool[box.Entity].pos;
                if(!DepotCourier.WithinRange(from,point,h.dispenserDeliveryMaxAngle) ||
                    Storage(f,box.Entity,target.Item)==null || DepotCourier.Mount(f,box.Entity)==null) continue;
                double rate=FactoryStock.RefillRate(f,box.Entity);
                int direct=0;
                if(rate<=0) rate=DirectRate(f,box.Entity,target.Item,out direct,true);
                if(rate<=0) continue;
                int count=DepotCourier.RequiredBots(Math.Min(rate,target.Demand),
                    SurfaceGround.ArcLength(f.planet,from,point),h.logisticCourierSpeedModified,h.logisticCourierCarries);
                count=Math.Min(count,LDB.items.Select(Tower).prefabDesc.dispenserMaxCourierCount);
                if(count<1) continue;
                var job=new CourierRoute(player,target,box.Entity,to,count);
                job.directArm=direct;
                if(to==0 && !job.FindInlet()) continue;
                if(!job.Affordable()) return null;
                return job;
            }
            return null;
        }

        private bool FindInlet()
        {
            var e=factory.entityPool[target.Entity];
            var core=CompactWorkshop.Part(LDB.items.Select(e.protoId),e.pos,e.rot);
            var chest=LDB.items.Select(2101);
            var slots=core.desc.slotPoses;
            var ports=chest.prefabDesc.slotPoses;
            if(slots==null || ports==null) return false;
            var available=new[]{2011,2012,2013}.Where(GameMain.history.ItemUnlocked)
                .Select(id=>LDB.items.Select(id)).Where(item=>item!=null && item.prefabDesc.isInserter).ToArray();
            var world=factory.planet;
            int attempts=0;
            for(int i=0;i<slots.Length;i++)
            {
                if(!target.FreePort(factory,i)) continue;
                foreach(float gap in ResearchPort.FacilityGaps(world,e.pos,e.rot*slots[i].forward))
                for(int j=0;j<ports.Length;j++)
                {
                    ResearchPort link;
                    if(!ResearchPort.TryConnect(world,e.pos,e.rot,slots[i],ports[j],gap,out link) ||
                        !DepotCourier.WithinRange(origin,link.Storage,GameMain.history.dispenserDeliveryMaxAngle)) continue;
                    var arm=available.FirstOrDefault(a=>LayoutPlanner.SorterPerMinute(a,link.Span)>=target.Demand);
                    if(arm==null) continue;
                    if(++attempts>120) return false;
                    var box=CompactWorkshop.Part(chest,link.Storage,link.Facing);
                    var feed=CompactWorkshop.Link(arm,core,box,link,i,j,true,target.Item);
                    feed.output=null; feed.outputObjId=target.Entity;
                    if(!RemoteMineSite.Dry(factory,box) || !RemoteMineSite.Dry(factory,feed) ||
                        !LandingGround.Fits(factory,new[]{box,feed})) continue;
                    newStore=box;sorter=feed;
                    return true;
                }
            }
            return false;
        }

        private Dictionary<int,int> Bill()
        {
            var bill=new Dictionary<int,int>{{Tower,2},{Bot,bots}};
            if(newStore!=null) { bill.Add(2101,1); bill.Add(sorter.item.ID,1); }
            return bill;
        }

        // A repair must not start a second science/processor shortage of its own.
        private bool Affordable()
        {
            var needs=new Dictionary<int,long>();
            foreach(var pair in Bill())
            {
                long owed=pair.Value-worker.package.GetItemCount(pair.Key)-MallStock.CollectableCount(factory,pair.Key);
                if(owed<=0) continue;
                var recipe=LDB.items.Select(pair.Key).handcraft;
                if(recipe==null || !GameMain.history.RecipeUnlocked(recipe.ID)) return false;
                for(int i=0;i<recipe.Items.Length;i++)
                {
                    long prior; needs.TryGetValue(recipe.Items[i],out prior);
                    needs[recipe.Items[i]]=prior+recipe.ItemCounts[i]*owed;
                }
            }
            foreach(var need in needs)
                if(worker.package.GetItemCount(need.Key)+MallStock.CollectableCount(factory,need.Key)<need.Value) return false;
            return true;
        }

        private AutoBuilder Build(BuildPreview[] parts,Vector3 center,string label)
        {
            Vector3 point; float distance;
            if(!SurfaceGround.TryApproach(factory.planet,worker.position,center,4,out point,out distance))
                throw new ProductionSiteUnavailable("배송기 설치 위치에 접근할 수 없습니다.");
            long load; int cost;
            var supply=new SurfacePower(factory.planet,GameMain.history);
            long limit=0;
            double scale=1;
            if(parts.Length==1 && parts[0].desc.isDispenser && parts[0].desc.workEnergyPerTick>0)
            {
                double trip=SurfaceGround.ArcLength(factory.planet,origin,factory.entityPool[destination].pos);
                limit=DepotCourier.ChargingLimit(phase==4 ? target.Demand : 0,trip,GameMain.history.logisticCourierCarries);
                scale=(double)limit/parts[0].desc.workEnergyPerTick;
            }
            var power=supply.Plan(parts,center,point,worker.mecha.buildArea-2,out load,out cost,scale);
            if(power==null) throw new ProductionSiteUnavailable("배송기 공급망에 연결할 전력이 부족합니다.");
            return new AutoBuilder(power.Concat(parts).ToArray(),point,
                LayoutPlanner.ItemName(target.Item)+" · "+label,FactoryStock.In(factory),1){DispenserCharging=limit};
        }

        private void Check()
        {
            if(worker.factory!=factory || !target.Matches(factory) || !ChannelFree(factory,target.Item) ||
                sourceStore==null || sourceStore!=Storage(factory,source,target.Item) ||
                (factory.entityPool[source].pos-origin).sqrMagnitude>0.01f ||
                destination>0 && (destinationStore==null || destinationStore!=Storage(factory,destination,target.Item) ||
                    Outlet(factory,destination,target)==0 ||
                    !DepotCourier.WithinRange(origin,factory.entityPool[destination].pos,GameMain.history.dispenserDeliveryMaxAngle)))
                throw new ProductionSiteUnavailable("설비나 물류 설정 변경 · 배송 경로 재검토");
            var live=new MallStock.Box{Entity=source,Storage=sourceStore.id,Item=target.Item};
            int current;
            if(directArm>0 && (DirectRate(factory,source,target.Item,out current,false)<=0 || directArm!=current))
                throw new ProductionSiteUnavailable("출발 창고의 생산 설비 또는 분류기 변경 · 배송 경로 재검토");
            if(live.FeedsAnotherLine(factory)) throw new ProductionSiteUnavailable("출발 창고를 다른 공정이 사용 중입니다.");
        }

        internal AutoBuilder Next(AutoBuilder prior)
        {
            if(prior!=null)
            {
                if(!prior.Complete) throw new InvalidOperationException("배송기 공사 완료 전 중복 요청");
                if(phase==2 && newStore!=null)
                {
                    destination=prior.GetBuiltEntity(newStore);
                    destinationStore=Storage(factory,destination,target.Item);
                }
                if(phase==3) sender=prior.GetBuiltEntity(roof);
                if(phase==4) receiver=prior.GetBuiltEntity(roof);
            }
            Check();
            if(phase==0)
            {
                phase=1;
                var bill=Bill();
                if(bill.Any(p=>worker.package.GetItemCount(p.Key)<p.Value))
                    return new AutoBuilder(bill,LayoutPlanner.ItemName(target.Item)+" 배송 설비 준비",FactoryStock.In(factory));
            }
            if(phase==1)
            {
                phase=2;
                if(newStore!=null)
                {
                    if(!target.FreePort(factory,sorter.outputToSlot) || Receiver(factory,target)>0)
                        throw new ProductionSiteUnavailable("기존 투입구 변경 · 창고 연결 재검토");
                    var inlet=Build(new[]{newStore,sorter},newStore.lpos,"배송용 투입 창고 연결");
                    inlet.SupportRequest=target;
                    return inlet;
                }
            }
            if(phase==2 || phase==3)
            {
                int box=phase==2 ? source : destination;
                roof=DepotCourier.Mount(factory,box);
                if(roof==null) throw new ProductionSiteUnavailable("플레이어와 배송기 설치 위치가 겹칩니다.");
                phase++;
                return Build(new[]{roof},factory.entityPool[box].pos,phase==3 ? "발송 배송기 설치" : "수신 배송기 설치");
            }
            DeliveryArm=Outlet(factory,destination,target);
            if(DeliveryArm==0 || sender<1 || receiver<1 ||
                (worker.position-factory.entityPool[destination].pos).sqrMagnitude>64 ||
                !DepotCourier.Activate(worker,factory,sender,receiver,target.Item,bots))
                throw new ProductionSiteUnavailable("배송기 포트·품목·운반 범위 재확인");
            FactoryStock.Changed(factory);
            Connected=true;
            return null;
        }
    }
}
