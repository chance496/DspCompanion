using System;
using System.Linq;

namespace DspLayoutPlanner
{
    internal sealed partial class AutoBuilder
    {
        // A long trip can wait at an exporting box for measured surplus.
        // Never count its reserved inventory as a receipt.
        private sealed class FuelStop
        {
            internal ItemProto Fuel;
            internal SurfaceOutlet Belt;
            internal MallStock.Box Box;
            internal int Mine, Entity, OpeningRoom;
            internal bool Shared, Exchange, SaveCoal;
            internal int Buffered,Extra;
            internal long Started, LastReceipt, NextCheck, IdleLimit, LeaveBy;
        }

        // Passing a surveyed depot is a pickup, not a production wait.
        // Requote at the door, including the active kit and line reserves.
        internal struct RoadFuel
        {
            private long check, retry, dockCheck, dockRetry;
            internal int Destination;
            internal void EndFuelLeg(long tick)
            {
                Destination=0;
                check=dockCheck=tick;
                retry=tick+3600;
            }

            // The old coal boxes are not the only stores. Take rods, or graphite
            // on the way, from the own stations. A trip is made for rods alone:
            // one load lasts for hours.
            private bool FromStation(Player worker,long tick,ref SurfaceWalk leg,bool depart)
            {
                if(tick<dockCheck) return false;
                dockCheck=tick+30;
                var f=worker.factory;
                var m=worker.mecha;
                var net=f.transport;
                if(net==null || net.stationPool==null || net.stationCursor<=1 || m.reactorPowerGen<=0) return false;
                int rods=ReactorFuel.Held(m,1802);
                if(rods*2>=ReactorFuel.RodRation) { dockCheck=tick+600; return false; }
                bool go=depart && leg==null && rods<3 && tick>=dockRetry && m.coreEnergy<m.coreEnergyCap*.5 &&
                    CanStartSurfaceOrder(worker);
                int best=0,bestSlot=0;
                double least=double.MaxValue;
                long stock=ReactorFuel.DockRods(f);
                for(int i=1;i<net.stationCursor;i++)
                {
                    var s=net.stationPool[i];
                    if(s==null || s.id!=i || s.storage==null || s.isCollector || s.isVeinCollector || s.entityId<=0 ||
                        s.entityId>=f.entityCursor || f.entityPool[s.entityId].stationId!=i ||
                        FactoryStock.Generation(f,s.entityId)<=0) continue;
                    var pos=f.entityPool[s.entityId].pos;
                    bool here=(pos-worker.position).sqrMagnitude<=64f;
                    for(int k=0;k<s.storage.Length;k++)
                    {
                        int item=s.storage[k].itemId;
                        if(item==1802 && stock<120) continue;
                        if(item!=1802 && (item!=1109 || !here || rods>0) || !here && !go) continue;
                        int units=Math.Min(ReactorFuel.DockShare(s.storage[k],rods),
                            ReactorFuel.Room(m.reactorStorage,LDB.items.Select(item)));
                        if(units<(item==1802 ? 8 : 30)) continue;
                        double way=here ? item==1802 ? -1 : 0 : SurfaceGround.ArcLength(f.planet,worker.position,pos);
                        if(way>=least || !here && (PickupParked(f,worker,s.entityId,tick) ||
                            SurfaceWalk.UnreachableDepot(f,s.entityId))) continue;
                        least=way; best=i; bestSlot=k;
                    }
                }
                if(best==0) return false;
                var hub=net.stationPool[best];
                int fuel=hub.storage[bestSlot].itemId;
                if(least<=0)
                {
                    int moved=ReactorFuel.LoadDock(f,hub,bestSlot,worker,ReactorFuel.DockShare(hub.storage[bestSlot],rods));
                    dockCheck=tick+600;
                    if(moved>0)
                    {
                        ReactorFuel.BurnFirst(m.reactorStorage);
                        UnityEngine.Debug.Log("DSP Layout Planner site search: energy fuel tick="+tick+" station="+hub.entityId+
                            " fuel="+fuel+" units="+moved+" stock="+stock+" core="+(int)(m.coreEnergy/1e6));
                    }
                    return false;
                }
                dockRetry=tick+18000;
                leg=SurfaceWalk.BeginApproach(worker,f.entityPool[hub.entityId].pos,6,8);
                Destination=hub.entityId;
                UnityEngine.Debug.Log("DSP Layout Planner site search: energy trip tick="+tick+" station="+hub.entityId+
                    " fuel="+fuel+" metres="+(int)least+" stock="+stock+" core="+(int)(m.coreEnergy/1e6));
                return true;
            }

            internal bool Visit(Player worker,AutoBuilder owner,LogisticsBench bench,long tick,ref SurfaceWalk leg,bool depart)
            {
                return SelectFuel(worker,owner,bench,tick,ref leg,depart,null,false);
            }

            internal bool SelectFuel(Player worker,AutoBuilder owner,LogisticsBench bench,long tick,ref SurfaceWalk leg,
                bool depart,UnityEngine.Vector3? goal,bool forging)
            {
                if(worker==null || !AutomationActor.IsCompanion || worker!=AutomationActor.Current || worker.sailing || FlightReturn.Owed(worker) ||
                    worker.movementState!=EMovementState.Walk || worker.factory==null || worker.factory.factoryStorage==null ||
                    worker.factory.entityPool==null || worker.factory.planet==null ||
                    tick<check && (forging || !depart || tick<retry)) return false;
                var m=worker.mecha;
                if(m==null || m.reactorStorage==null || m.reactorStorage.grids==null || worker.package==null) return false;
                if(FromStation(worker,tick,ref leg,depart && !goal.HasValue && !forging)) return true;
                double stored=ReactorFuel.StoredEnergy(m),work=ReactorFuel.WorkTarget(m);
                bool trip=depart && leg==null && tick>=retry && FuelBudget.RoadReserve(stored,m.coreEnergy,work) &&
                    CanStartSurfaceOrder(worker);
                double bonus=trip ? 0 : ReactorFuel.Bonus(m);
                bool hungry=!trip && depart && leg==null && tick>=retry && !goal.HasValue && !forging &&
                    FuelBudget.Hungry(m.coreEnergy,m.coreEnergyCap,bonus) && CanStartSurfaceOrder(worker);
                if(hungry) trip=true;
                if(!trip && tick<check) return false;
                check=tick+30;
                if(trip && !goal.HasValue && !forging) retry=tick+1800;
                var f=worker.factory;
                MallStock.Box best=null;
                double score=0,bestTime=0,bestLoad=0,back=double.MaxValue;
                bool price=trip && goal.HasValue;
                int keep=0;
                foreach(var box in MallStock.In(f))
                {
                    if(box.Item!=1109 && box.Item!=1006 && box.Item!=1801 || box.Entity<=0 ||
                        box.Entity>=f.entityCursor || box.Entity>=f.entityPool.Length ||
                        f.entityPool[box.Entity].id!=box.Entity || box.Locker!=null) continue;
                    var pos=f.entityPool[box.Entity].pos;
                    bool here=(pos-worker.position).sqrMagnitude<=64f;
                    if(!here && (!trip || PickupParked(f,worker,box.Entity,tick)) || box.Item==1006 && stored>=2*work ||
                        box.Find(f)==null || LogisticsBench.Reserved(f,box.Entity) ||
                        !PlayerStock.Allowed(f,box.Entity,box.Item) || SurfaceWalk.UnreachableDepot(f,box.Entity)) continue;
                    var fuel=LDB.items.Select(box.Item);
                    if(fuel==null || fuel.HeatValue<=0 || !ReactorFuel.Routine(box.Item)) continue;
                    int room=ReactorFuel.Room(m.reactorStorage,fuel);
                    if(room<=0) continue;
                    int claim=ReactorFuel.ProductionClaim==null ? MatrixBuffers.FuelReserve(worker,box.Item) :
                        ReactorFuel.ProductionClaim(worker,box.Item);
                    if(bench!=null) claim=Math.Max(claim,bench.FuelClaim(box.Item));
                    int floor=Math.Max(owner==null ? 0 : owner.FuelToKeepInBox(box.Item),claim-worker.package.GetItemCount(box.Item));
                    int units=FuelBudget.RoadLoad(room,box.FuelCount(f),floor);
                    double load=units*(double)fuel.HeatValue;
                    if(units<=0 || !here && load<(price || forging || box.Item==1109 ? 100e6 : work/2) ||
                        here && !trip && load<30e6 && stored>work) continue;
                    if(price) back=Math.Min(back,SurfaceGround.ArcLength(f.planet,goal.Value,pos));
                    double meters=here ? 0 : SurfaceGround.ArcLength(f.planet,worker.position,pos);
                    if(!here && (price && meters>80 || forging && meters>40)) continue;
                    double seconds=meters/CompanionTransit.WalkSpeed(worker);
                    if(hungry && (here ? fuel.ReactorInc-bonus<.3 :
                        meters/Math.Max(.1,m.walkSpeed)>FuelBudget.BetterFuelWay(load,fuel.ReactorInc,bonus))) continue;
                    double value=FuelBudget.RoadScore(fuel.ReactorInc,load,seconds);
                    if(best!=null)
                    {
                        if(bestTime==0 && !here) continue;
                        if(bestTime==0 || !here)
                        {
                            if(best.Item==1109 && box.Item==1006 && FuelBudget.PreferGraphite(bestTime,seconds,bestLoad)) continue;
                            if(value<=score && !(best.Item==1006 && box.Item==1109 &&
                                FuelBudget.PreferGraphite(seconds,bestTime,load))) continue;
                        }
                    }
                    best=box; score=value; keep=floor; bestTime=seconds; bestLoad=load;
                }
                if(best==null) return false;
                var target=f.entityPool[best.Entity].pos;
                if((target-worker.position).sqrMagnitude>64f)
                {
                    if(price || forging)
                    {
                        double distance=SurfaceGround.ArcLength(f.planet,worker.position,target);
                        double need=120e6;
                        if(price)
                        {
                            double arc=SurfaceGround.ArcLength(f.planet,worker.position,goal.Value);
                            double flight=CompanionTransit.TravelSeconds(worker,arc)<arc/Math.Max(.1,m.walkSpeed) ?
                                CompanionTransit.FlightEnergy(m,f.planet,arc,15) : 0;
                            need=FuelBudget.LegReserve(arc,back,m.walkSpeed,m.walkPower*m.reactorPowerConsRatio,flight,
                                Math.Max(m.miningPower,m.replicatePower)*m.reactorPowerConsRatio);
                        }
                        if(!FuelBudget.FuelFirst(stored,need,distance,back,forging)) return false;
                    }
                    leg=SurfaceWalk.BeginApproach(worker,target,5,8);
                    Destination=best.Entity;
                    UnityEngine.Debug.Log("DSP Layout Planner site search: energy trip tick="+tick+" box="+best.Entity+
                        " fuel="+best.Item+" stored="+(int)(stored/1e6)+" core="+(int)(m.coreEnergy/1e6)+" bench="+(bench!=null)+
                        " leg="+price+" forge="+forging+(hungry ? " power=True" : ""));
                    return true;
                }
                var item=LDB.items.Select(best.Item);
                int n=FuelBudget.RoadLoad(ReactorFuel.Room(m.reactorStorage,item),MallStock.LiveFuelCount(f,best),keep);
                int moved=ReactorFuel.LoadDepot(best.Find(f),m.reactorStorage,item,n);
                if(moved>0)
                {
                    ReactorFuel.BurnFirst(m.reactorStorage);
                    if(moved>=12 || stored<work) UnityEngine.Debug.Log("DSP Layout Planner site search: energy fuel tick="+tick+" box="+best.Entity+
                        " fuel="+best.Item+" units="+moved+" stored="+(int)(stored/1e6)+" bench="+(bench!=null));
                }
                return false;
            }
        }

        private RoadFuel roadFuel;
        private FuelStop topOff;
        internal long PlannedRoundTripTicks;
        private int reservedTripCoal;

        private void LoadDepartureReserve()
        {
            if(reservedTripCoal<=0 || !ExpeditionEquipment || !AutomationActor.IsCompanion) return;
            const int coal=ThermalFuelBudget.Coal;
            int spare=Math.Max(0,player.package.GetItemCount(coal)-ReservedFuelItem(coal));
            ReactorFuel.LoadDepot(player.package,player.mecha.reactorStorage,LDB.items.Select(coal),
                Math.Min(spare,reservedTripCoal));
            reservedTripCoal=0;
        }

        // This expedition can already fly. Make at most one detour to a
        // reachable store with enough surplus now, never to a future delivery.
        internal bool PlanDepartureTopOff(double reserve)
        {
            if (!AutomationActor.IsCompanion || !ExpeditionEquipment || player != AutomationActor.Current) return false;
            fuelDepot = FuelDepot.Find(player, reserve, false, true, box =>
                ReactorFuel.Routine(box.Item) && !PickupBlocked(box.Entity, GameMain.gameTick),
                FuelToKeepInBox, stockedOnly: true);
            if (fuelDepot == null) return false;
            expeditionReserve = reserve;
            return true;
        }

        // An open belt end can be the input buffer of a line. A sorter may
        // also be connected while we are standing here, between two surveys.
        private bool UnclaimedBelt(SurfaceOutlet source)
        {
            if (FactoryStock.PickupLoad(factory,source.EntityId) > 0) return false;
            var traffic = factory.cargoTraffic;
            int path = traffic.beltPool[factory.entityPool[source.EntityId].beltId].segPathId;
            var system = factory.factorySystem;
            for (int i=1; i<system.inserterCursor; i++)
            {
                var arm = system.inserterPool[i];
                if (arm.id!=i || arm.filter>0 && arm.filter!=source.ItemId && !arm.bidirectional) continue;
                if (PullsFromPath(arm.pickTarget,path) || arm.bidirectional && PullsFromPath(arm.insertTarget,path))
                    return false;
            }
            return true;
        }

        private bool PullsFromPath(int entity, int path)
        {
            if (entity<=0 || entity>=factory.entityCursor || factory.entityPool[entity].id!=entity) return false;
            int id=factory.entityPool[entity].beltId;
            var traffic=factory.cargoTraffic;
            return id>0 && id<traffic.beltCursor && traffic.beltPool[id].id==id &&
                traffic.beltPool[id].entityId==entity && traffic.beltPool[id].segPathId==path;
        }

        // Quote the next stack before booking an optional surface stop.
        // Once booked, keep accepting real deliveries until the deadline.
        private void AfterDepotPickup(long tick,FuelDepot depot)
        {
            int limit=0;
            if(expeditionReserve<=0 && depot.Fuel.ID==ThermalFuelBudget.Coal && AutomationActor.IsCompanion)
            {
                int room=ReactorFuel.Room(player.mecha.reactorStorage,depot.Fuel);
                limit=FuelBudget.CoalWait(Math.Min(room,depot.Fuel.StackSize),depot.PerMinute,
                    player.mecha.reactorPowerGen,depot.Fuel.HeatValue,depot.TravelSeconds);
                if(limit<=0) return;
            }
            StayForFuel(tick,depot.Fuel,depot.PerMinute,depot.Box.Entity,box:depot.Box);
            if(limit>0 && topOff!=null) topOff.LeaveBy=tick+limit;
        }

        private void StayForFuel(long tick, ItemProto fuel, double rate, int entity,
            SurfaceOutlet belt = null, MallStock.Box box = null, int mine = 0)
        {
            if (!AutomationActor.IsCompanion || player != AutomationActor.Current || !ReactorFuel.Routine(fuel.ID) ||
                !gatheringFuel ||
                entity <= 0 || entity >= factory.entityCursor || factory.entityPool[entity].id != entity ||
                (factory.entityPool[entity].pos - player.position).sqrMagnitude > 64f) return;
            bool shared = box!=null && box.Exports!=0;
            if (shared)
            {
                if (expeditionReserve<=0 || box.Exports!=1 || box.Protected==int.MaxValue) return;
                rate=FactoryStock.BoxRate(factory,entity);
            }
            if (rate<=0) return;
            if (belt != null && (belt.Finite || belt.Station != null || belt.Relays.Length != 0 ||
                !FactoryStock.Available(factory,belt) || !UnclaimedBelt(belt))) return;
            if (box == null && FuelToKeepInBox(fuel.ID) > 0) return;
            bool exchange = expeditionReserve>0 && box!=null && ReactorFuel.ExchangeableFuel(player,box.Find(factory),fuel)>0;
            bool save=expeditionReserve>0 && fuel.ID==ThermalFuelBudget.Coal &&
                ReactorFuel.Room(player.package,fuel)>=fuel.StackSize &&
                ReactorFuel.ExchangeableFuel(player,player.package,fuel)>0;
            int extra=0;
            if(!exchange && !save && !shared && fuel.ID==ThermalFuelBudget.Coal && expeditionReserve>0 &&
                ExpeditionEquipment && bill!=null && bill.ContainsKey(2301))
                extra=FuelBudget.KitFuel(PlannedRoundTripTicks,FuelTarget(player.mecha),fuel.HeatValue,
                    fuel.StackSize,rate,ReactorFuel.Room(player.package,fuel),player.package.GetItemCount(2301)==0);
            int opening=ReactorFuel.Room(player.mecha.reactorStorage,fuel)+(exchange || save ? fuel.StackSize:extra);
            if (opening<=0) return;
            topOff = new FuelStop { Fuel=fuel, Belt=belt, Box=box, Mine=mine, Entity=entity,
                Shared=shared, Exchange=exchange, SaveCoal=save, Extra=extra, OpeningRoom=opening,
                Started=tick, LastReceipt=tick, NextCheck=tick+(shared?120:12),
                IdleLimit=(long)Math.Max(shared?600:300,Math.Min(1200,90+Math.Ceiling(7200/rate))) };
        }

        private int RemainingFuelRoom(FuelStop stop)
        {
            int room=ReactorFuel.Room(player.mecha.reactorStorage,stop.Fuel)+Math.Max(0,stop.Extra-stop.Buffered);
            if (stop.Exchange && ReactorFuel.ExchangeableFuel(player,stop.Box.Find(factory),stop.Fuel)>0 ||
                stop.SaveCoal && ReactorFuel.ExchangeableFuel(player,player.package,stop.Fuel)>0)
                room+=Math.Max(0,stop.Fuel.StackSize-stop.Buffered);
            return room;
        }

        private bool ContinueFuelStop(long tick)
        {
            var stop = topOff;
            if (stop == null) return false;
            if(stop.LeaveBy>0 && tick>=stop.LeaveBy)
            {
                topOff=null;
                gatheringFuel=false;
                nextFuelSurvey=tick+300;
                return false;
            }
            if (tick < stop.NextCheck && tick >= stop.Started) return true;
            int entity = stop.Entity, item = stop.Fuel.ID;
            if (AutomationActor.IsCompanion && player == AutomationActor.Current &&
                (expeditionReserve>0 && (stop.Box!=null || stop.SaveCoal) ?
                    FuelBudget.ContinueTripStop(stop.OpeningRoom,RemainingFuelRoom(stop),tick-stop.Started,PlannedRoundTripTicks) :
                    FuelBudget.ContinueStop(stop.OpeningRoom,RemainingFuelRoom(stop),tick-stop.Started)) &&
                tick-stop.LastReceipt <= stop.IdleLimit &&
                entity > 0 && entity < factory.entityCursor && factory.entityPool[entity].id == entity &&
                (factory.entityPool[entity].pos-player.position).sqrMagnitude <= 64f &&
                ReceiveAtStop(stop,tick))
            {
                int room = RemainingFuelRoom(stop);
                if (room > 0)
                {
                    stop.NextCheck=tick+(stop.Shared?120:12);
                    Status=summary+"\n"+LayoutPlanner.ItemName(item)+" 연료 일괄 장전 중 · 더 담을 수 있는 수량 "+room+"개";
                    return true;
                }
            }
            topOff=null;
            return false;
        }

        private bool ReceiveAtStop(FuelStop stop,long tick)
        {
            int item=stop.Fuel.ID;
            var chamber=player.mecha.reactorStorage;
            int before=chamber.GetItemCount(item);
            if (stop.Belt!=null)
            {
                if (FuelToKeepInBox(item)>0 || !FactoryStock.Available(factory,stop.Belt) ||
                    !UnclaimedBelt(stop.Belt)) return false;
                stop.Belt.PickupFuel(player,factory,ReactorFuel.Room(chamber,stop.Fuel));
            }
            else if (stop.Box!=null)
            {
                var store=stop.Box.Find(factory);
                if (store==null) return false;
                int spare;
                if (stop.Shared)
                {
                    // Re-read both the export and its protected floor before
                    // every draw. Never wait on a changed or unpowered line.
                    FactoryStock.Changed(factory);
                    var live=MallStock.In(factory).FirstOrDefault(b=>b.Entity==stop.Entity &&
                        b.Storage==stop.Box.Storage && b.Item==item && b.Exports==1);
                    if (live==null || live.Protected==int.MaxValue || FactoryStock.BoxRate(factory,stop.Entity)<=0) return false;
                    spare=live.PickupCount(factory);
                }
                else
                {
                    if (stop.Box.FeedsAnotherLine(factory)) return false;
                    spare=stop.Box.PickupCount(factory);
                }
                spare=Math.Max(0,spare-FuelToKeepInBox(item));
                spare-=ReactorFuel.LoadDepot(store,chamber,stop.Fuel,FuelPickup(stop.Fuel,0,spare));
                if (stop.Exchange && ReactorFuel.Room(chamber,stop.Fuel)==0)
                {
                    if (spare>stop.Buffered) stop.LastReceipt=tick;
                    stop.Buffered=spare;
                    if (spare>=stop.Fuel.StackSize) ReactorFuel.FillMixedChamber(player,store,stop.Fuel,spare);
                }
                else if (!stop.Exchange && chamber.GetItemCount(item)>before && spare>=stop.Fuel.StackSize)
                    ReactorFuel.FillMixedChamber(player,store,stop.Fuel,spare);
            }
            else
            {
                var system=factory.factorySystem;
                if (FuelToKeepInBox(item)>0 || stop.Mine<=0 || stop.Mine>=system.minerCursor) return false;
                var mine=system.minerPool[stop.Mine];
                if (mine.id!=stop.Mine || mine.entityId!=stop.Entity || mine.insertTarget!=0 ||
                    mine.productCount>0 && mine.productId!=item) return false;
                ReactorFuel.LoadMine(player,factory,stop.Mine,item,ReactorFuel.Room(chamber,stop.Fuel));
            }
            if((stop.SaveCoal || stop.Extra>0) && ReactorFuel.Room(chamber,stop.Fuel)==0)
            {
                // Buffer the replacement in the companion bag. A source outage,
                // cancellation or reroute leaves the previous fuel in the reactor.
                var bag=player.package;
                int held=bag.GetItemCount(item), reserved=ReservedFuelItem(item);
                int target=stop.Extra>0 ? stop.Extra : stop.Fuel.StackSize;
                int need=Math.Min(ReactorFuel.Room(bag,stop.Fuel),
                    Math.Max(0,target-Math.Max(0,held-reserved)));
                if(need>0)
                {
                    if(stop.Belt!=null) stop.Belt.Pickup(player,factory,need);
                    else if(stop.Box!=null)
                        MallStock.TakeFuel(player,stop.Box,Math.Min(need,Math.Max(0,
                            MallStock.LiveFuelCount(factory,stop.Box)-FuelToKeepInBox(item))));
                    else ReactorFuel.SaveCoal(player,factory,stop.Mine,need);
                }
                int collected=bag.GetItemCount(item);
                if(collected>held)
                {
                    stop.LastReceipt=tick;
                    if(stop.Belt!=null) FactoryStock.Collected(factory,stop.Entity);
                }
                stop.Buffered=Math.Max(0,collected-reserved);
                if(stop.Extra>0) reservedTripCoal=Math.Min(stop.Buffered,stop.Extra);
                else if(stop.Buffered>=stop.Fuel.StackSize)
                {
                    ReactorFuel.FillMixedChamber(player,bag,stop.Fuel,stop.Buffered);
                    stop.SaveCoal=false;
                }
            }
            if (chamber.GetItemCount(item)>before)
            {
                stop.LastReceipt=tick;
                if (stop.Belt!=null) FactoryStock.Collected(factory,stop.Entity);
            }
            return true;
        }
    }
}
