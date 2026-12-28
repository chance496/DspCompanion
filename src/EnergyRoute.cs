using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace DspLayoutPlanner
{
    internal sealed partial class RemoteIndustry
    {
        internal bool CanExchange
        {
            get { return sites.Count>0 && hubs.Count>0 && game.history.ItemUnlocked(EnergyRoute.Exchange) &&
                game.history.ItemUnlocked(EnergyRoute.Empty); }
        }

        internal IAutomaticConstruction NextEnergy(PlanetData home,SurfaceOutlet[] known)
        {
            if(Current!=this || !CanExchange || home==null || worker.factory!=home.factory ||
                !AutoBuilder.CanStartSurfaceOrder(worker) || worker.mecha.thrusterLevel<2 ||
                game.history.universeObserveLevel<2 || Deferred(EnergyRoute.Exchange)) return null;
            var ps=home.factory.powerSystem;
            var system=game.galacticTransport;
            foreach(int gid in hubs.Keys)
            {
                if(gid<=0 || gid>=system.stationCursor) continue;
                var sink=system.stationPool[gid];
                if(!Owns(home,sink) || sink.pcId<=0 || sink.pcId>=ps.consumerCursor) continue;
                int net=ps.consumerPool[sink.pcId].networkId;
                if(net<=0 || net>=ps.netCursor || !SurfacePower.NeedsImports(ps.netPool[net],GameMain.gameTick)) continue;
                var worlds=AllClaims.Where(s=>s.Station>0).Select(s=>game.galaxy.PlanetById(s.Planet))
                    .Where(p=>p!=null && p.star==home.star && p!=home && p.factory!=null).Distinct()
                    .OrderByDescending(p=>NaturalPower.Lava(p) && game.history.ItemUnlocked(NaturalPower.GeothermalPlant))
                    .ThenByDescending(p=>Math.Max(p.windStrength,p.luminosity*.3)/
                        Math.Max(1,(p.uPosition-home.uPosition).magnitude));
                foreach(var world in worlds)
                foreach(var port in AllClaims.Where(s=>s.Planet==world.id && s.Matches(world.factory,true)))
                {
                    var source=RemoteOreStation.Lookup(world.factory,port.Station);
                    var order=Schedule(EnergyRoute.Exchange,()=>EnergyRoute.ForStations(worker,sink,source,known));
                    if(order!=null) return order;
                }
            }
            return null;
        }

        internal bool OwnsColony(PlanetData p,StationComponent hub)
        {
            return p!=null && hub!=null && hub.planetId==p.id && hub.isStellar && !hub.isCollector &&
                AllClaims.Any(s=>s.Planet==p.id && s.Station==hub.entityId && (s.Gid==0 || s.Gid==hub.gid) && s.Matches(p.factory,true)) &&
                RemoteOreStation.Lookup(p.factory,hub.entityId)==hub;
        }
    }

    internal sealed class EnergyRoute : IAutomaticConstruction
    {
        internal const int Exchange=2209,Empty=2206,Full=2207;
        private readonly Player worker;
        private readonly RemoteIndustry owner;
        private readonly StationBranch home,source;
        private readonly int[] dest,origin;
        private readonly SurfaceOutlet[] stock;
        private readonly int batch;
        private RemoteProject remote;
        private AutoBuilder local;
        private Vector3 stand;
        private SurfaceWalk approach;
        private bool installed,disposed;
        public bool Complete {get;private set;}
        public string Status {get;private set;}

        private EnergyRoute(Player player,StationBranch sink,StationBranch charger,int[] a,int[] b,int count,SurfaceOutlet[] inventory)
        {
            worker=player;owner=RemoteIndustry.Current;home=sink;source=charger;dest=a;origin=b;batch=count;
            stock=inventory??new SurfaceOutlet[0];
            Status="행성 간 축전지 순환 · 충전·방전 벨트 부지 확인";
        }

        private static int[] Slots(StationComponent hub,int start)
        {
            if(hub==null || hub.storage==null || hub.slots==null || hub.storage.Length<start+2 ||
                hub.storage.Any(s=>s.itemId==Empty || s.itemId==Full)) return new int[0];
            return Enumerable.Range(start,hub.storage.Length-start).Reverse().Where(i=>StationBranch.Spare(hub,i)).Take(2).ToArray();
        }

        internal static EnergyRoute ForStations(Player player,StationComponent sink,StationComponent charger,SurfaceOutlet[] stock)
        {
            int[] a,b; int count;
            if (!Eligible(player,sink,charger,out a,out b,out count)) return null;
            var local=player.factory.planet;
            var world=GameMain.data.galaxy.PlanetById(charger.planetId);
            return new EnergyRoute(player,new StationBranch(local.factory,sink,Exchange,true),
                new StationBranch(world.factory,charger,Exchange,true,40000),a,b,count,stock);
        }

        internal static bool Eligible(Player player,StationComponent sink,StationComponent charger,out int[] a,out int[] b,out int count)
        {
            a=b=null; count=0;
            var owner=RemoteIndustry.Current;
            var history=GameMain.history;
            if(owner==null || player!=AutomationActor.Current || player.factory==null ||
                !history.ItemUnlocked(Exchange) || !history.ItemUnlocked(Empty) || !history.ItemUnlocked(2001) ||
                charger==null || sink==null || sink.idleShipCount+sink.workShipCount==0 ||
                sink.pcId<=0 || charger.pcId<=0) return false;
            var local=player.factory.planet;var world=GameMain.data.galaxy.PlanetById(charger.planetId);
            if(world==null || world==local || local.star!=world.star || !owner.Owns(local,sink) || !owner.OwnsColony(world,charger))
                return false;
            a=Slots(sink,0); b=Slots(charger,2);
            if(a.Length<2 || b.Length<2) return false;
            var energy=LDB.items.Select(Empty).prefabDesc.maxAcuEnergy;
            if(energy<=0) return false;
            var distance=(local.uPosition-world.uPosition).magnitude+local.realRadius+world.realRadius;
            if(sink.tripRangeShips<distance || sink.warperNecessary && sink.warpEnableDist<=distance &&
                !FreightNetwork.CanWarp(sink,distance,history)) return false;
            long flight=sink.CalcTripEnergyCost(distance,history.logisticShipSailSpeedModified,history.logisticShipWarpDrive);
            count=(int)Math.Max(4,Math.Ceiling(6d*flight/energy));
            // The game sends a ship only when more than the station's minimum load waits, or more
            // than the slot limit less one, which the window sets in hundreds. These accumulators
            // circulate and none is ever added, so a smaller batch would lie there for good.
            int load=LogisticsSimulation.LoadMinimum(history.logisticShipCarries,sink.deliveryShips);
            if(count<load) count=load;
            // The smallest load must still bring home more than its own flight costs.
            if(count>Math.Min(24,history.logisticShipCarries) || load*(double)energy<2d*flight) return false;
            return true;
        }

        private bool Reserved()
        {
            return RemoteIndustry.Current==owner && worker.factory==home.Factory && home.SameHub() && source.SameHub() &&
                owner.Owns(home.Factory.planet,home.Hub) && owner.OwnsColony(source.Factory.planet,source.Hub) &&
                dest.All(i=>StationBranch.Spare(home.Hub,i)) && origin.All(i=>StationBranch.Spare(source.Hub,i)) &&
                !home.Hub.storage.Concat(source.Hub.storage).Any(s=>s.itemId==Empty || s.itemId==Full);
        }

        private static int Exchanger(StationBranch plan,Func<BuildPreview,int> id)
        {
            var f=plan.Factory;
            int machine=id(plan.Machine);
            if(machine<=0 || machine>=f.entityCursor) return 0;
            var e=f.entityPool[machine];
            var ps=f.powerSystem;
            if(e.id!=machine || e.protoId!=Exchange || (e.pos-plan.Machine.lpos).sqrMagnitude>.01f ||
                e.powerExcId<=0 || e.powerExcId>=ps.excCursor) return 0;
            var x=ps.excPool[e.powerExcId];
            if(x.id!=e.powerExcId || x.entityId!=machine || x.networkId<=0 ||
                plan.Factory==AutomationActor.Current.factory && x.networkId!=ps.consumerPool[plan.Hub.pcId].networkId || x.targetState!=0 || x.fullCount!=0 || x.emptyCount!=0)
                return 0;
            foreach(var run in new[]{plan.Take,plan.Send})
            {
                bool take=run==plan.Take;
                int previous=take?plan.Hub.entityId:machine;
                int slot=run[0].inputFromSlot;
                if(plan.Hub.slots[take?plan.TakeSlot:plan.SendSlot].dir!=(take?IODir.Output:IODir.Input)) return 0;
                foreach(var part in run)
                {
                    bool output;int target,other;
                    f.ReadObjectConn(previous,slot,out output,out target,out other);
                    if(!output || target<=0 || target!=id(part) || f.entityPool[target].beltId<=0) return 0;
                    previous=target;slot=0;
                }
                bool send;int end,to;
                f.ReadObjectConn(previous,slot,out send,out end,out to);
                if(!send || end!=(take?machine:plan.Hub.entityId) || to!=run.Last().outputToSlot) return 0;
            }
            return e.powerExcId;
        }

        private void Enable(StationBranch plan,int[] slots,int exc,bool charge)
        {
            var f=plan.Factory;
            f.transport.SetStationStorage(plan.Hub.id,slots[0],charge?Empty:Full,ImportStationPower.SlotLimit(batch*2),ELogisticStorage.None,ELogisticStorage.Demand,worker);
            f.transport.SetStationStorage(plan.Hub.id,slots[1],charge?Full:Empty,ImportStationPower.SlotLimit(batch),ELogisticStorage.None,ELogisticStorage.Supply,worker);
            lock(plan.Hub.storage) plan.Hub.slots[plan.TakeSlot].storageIdx=slots[0]+1;
            f.powerSystem.excPool[exc].targetState=charge?1:-1;
            FactoryStock.Changed(f);
        }

        public void Tick()
        {
            if(disposed || Complete || GameMain.isPaused) return;
            if(!Reserved())
            {
                Debug.Log("DSP Layout Planner site search: exchange stale owner="+(owner==RemoteIndustry.Current)+
                    " local="+(worker.factory==home.Factory)+" hubs="+home.SameHub()+"/"+source.SameHub()+
                    " claims="+owner.Owns(home.Factory.planet,home.Hub)+"/"+owner.OwnsColony(source.Factory.planet,source.Hub)+
                    " net="+home.Factory.powerSystem.consumerPool[home.Hub.pcId].networkId+"/"+
                    source.Factory.powerSystem.consumerPool[source.Hub.pcId].networkId);
                throw new ProductionSiteUnavailable("축전지 순환에 예약한 물류 슬롯이 바뀌었습니다.");
            }
            if(remote==null)
            {
                if(!home.Survey()) return;
                Debug.Log("DSP Layout Planner site search: exchange home"+home.Diagnostic);
                float walked;
                if(!home.Ready() || !SurfaceGround.TryApproach(home.Factory.planet,worker.position,home.Machine.lpos,8,out stand,out walked))
                    throw new ProductionSiteUnavailable("방전 기지와 정거장 왕복 벨트의 부지를 다시 확인합니다.");
                var kit=home.Parts.GroupBy(p=>p.item.ID).ToDictionary(g=>g.Key,g=>g.Count());
                kit[Empty]=batch;
                remote=new RemoteProject(source,kit,()=>Reserved() && home.Ready(),stock);
            }
            if(!remote.Complete) { remote.Tick();Status=remote.Status;return; }
            if(local==null)
            {
                if(!home.Ready()) throw new ProductionSiteUnavailable("방전 기지의 배치가 변경됐습니다.");
                local=new AutoBuilder(home.Parts,stand,"본거지 방전 설비와 빈 축전지 반환 벨트 건설",stock,.1,stationBeltStart:home.Hub);
            }
            if(!local.Complete) {local.Tick();Status=local.Status;return;}
            if(!installed)
            {
                var pos=home.Factory.entityPool[home.Hub.entityId].pos;
                if(approach!=null)
                {
                    if(approach.Advance(GameMain.gameTick)) return;
                    approach.Dispose();approach=null;
                }
                if((pos-worker.position).sqrMagnitude>100)
                {
                    approach=SurfaceWalk.BeginApproach(worker,pos,8,10);
                    Status="빈 축전지 발송을 위해 성간 물류 기지로 이동 중";
                    return;
                }
                int discharger=Exchanger(home,local.GetBuiltEntity);
                int charger=Exchanger(source,b=>b.objId);
                if(discharger<=0 || charger<=0 || worker.package.GetItemCount(Empty)<batch)
                    throw new ProductionSiteUnavailable("축전지 순환 설비 또는 투입 재고가 바뀌었습니다. 방전 "+discharger+" 충전 "+charger);
                Enable(source,origin,charger,true);
                Enable(home,dest,discharger,false);
                int inc;
                int taken=worker.package.TakeItem(Empty,batch,out inc);
                int loaded=taken==batch ? home.Hub.AddItem(Empty,taken,inc):0;
                if(loaded!=batch)
                {
                    int spare; if(taken>loaded) worker.package.AddItemStacked(Empty,taken-loaded,inc*(taken-loaded)/taken,out spare);
                    throw new ProductionSiteUnavailable("빈 축전지 출발 물류 기지를 확인합니다.");
                }
                installed=true;
                Status="행성 간 축전지 순환 가동 · 빈 축전지 "+batch+"개 발송 준비";
                Complete=true;
            }
        }

        public void Dispose()
        {
            disposed=true;
            if(approach!=null) approach.Dispose();
            if(local!=null) local.Dispose();
            if(remote!=null) remote.Dispose();
            home.Dispose();source.Dispose();
        }
    }
}
