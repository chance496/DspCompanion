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
            internal long Started, LastReceipt, NextCheck, IdleLimit;
        }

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
                        MallStock.Take(player,stop.Box,Math.Min(need,Math.Max(0,
                            MallStock.LivePickupCount(factory,stop.Box)-FuelToKeepInBox(item))));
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
