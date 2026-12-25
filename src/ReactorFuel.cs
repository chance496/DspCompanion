using System;
using System.Linq;

namespace DspLayoutPlanner
{
    internal static class ReactorFuel
    {
        private static ItemProtoSet catalog;
        private static ItemProto[] types, launchFuels;

        internal static Func<bool> HasRocketOrder;
        internal static Func<Player,int,int> ProductionClaim;
        private static bool ReserveRocketRods
        {
            get { return HasRocketOrder!=null && HasRocketOrder() && GameMain.history.ItemUnlocked(1503); }
        }

        internal static ItemProto[] Types()
        {
            var current = LDB.items;
            if (!ReferenceEquals(catalog, current) || types==null)
            {
                catalog = current;
                types = ItemProto.kFuelAutoReplenishIds.Select(id => LDB.items.Select(id)).Where(p => p != null && p.HeatValue > 0)
                    .OrderByDescending(p => StandardFuel(p.ID)).ThenByDescending(p => p.HeatValue).ThenBy(p => p.ID).ToArray();
                launchFuels=types.Where(p=>p.ID!=1802).ToArray();
            }
            return ReserveRocketRods ? launchFuels : types;
        }

        internal static bool Routine(int id)
        {
            return StandardFuel(id) && !(id==1802 && ReserveRocketRods);
        }

        private static bool StandardFuel(int id)
        {
            return id == ThermalFuelBudget.Coal || id == 1109 || id >= 1801 && id <= 1804 ||
                id == 1030 || id == 1031 || id == 5206;
        }

        internal static int PickupCount(Player worker, ItemProto fuel, int minimum, int available)
        {
            if (available <= 0) return 0;
            if (fuel.ID==1802 && worker==AutomationActor.Current && ReserveRocketRods) return 0;
            bool companion = AutomationActor.IsCompanion && worker == AutomationActor.Current;
            // A sibling job cannot see a prepaid chemical shipment. Preserve
            // its crude and refined oil as well as the two crystal inputs,
            // even when the reactor runs down between pickup and delivery.
            if (companion && (fuel.ID == 1007 || fuel.ID == 1114 || fuel.ID == 1117 || fuel.ID == 1112)) return 0;
            int requested = companion && Routine(fuel.ID)
                ? Room(worker.mecha.reactorStorage, fuel) : minimum;
            return Math.Min(requested, available);
        }

        internal static void LoadForTravel(Player player)
        {
            var mecha = player.mecha;
            double reserve = StoredEnergy(mecha), work = WorkTarget(mecha);
            double target = TripTarget(work);
            if (reserve >= target) return;
            bool companion = AutomationActor.IsCompanion && player == AutomationActor.Current;
            foreach (var fuel in Types())
            {
                // Keep production inputs in the backpack while the reactor has travel fuel.
                // At an emergency reserve, other native fuels can still power a return.
                bool routine = Routine(fuel.ID);
                if (!routine && !FuelBudget.Critical(reserve, work)) return;
                int held = player.package.GetItemCount(fuel.ID);
                if(companion && held>0 && ProductionClaim!=null) held-=ProductionClaim(player,fuel.ID);
                int count = PickupCount(player, fuel, FuelBudget.Required((routine ? target : work / 2) - reserve, fuel.HeatValue), held);
                if (count <= 0) continue;
                int moved = Transfer(player.package, mecha.reactorStorage, fuel.ID, count,
                    (remaining, inc) => player.TryAddItemToPackage(fuel.ID, remaining, inc, true, 0, false));
                reserve += (double)moved * fuel.HeatValue;
                if (!companion && reserve >= target) return;
            }
        }

        internal static double WorkTarget(Mecha mecha)
        {
            double peak = Math.Max(Math.Max(mecha.walkPower, mecha.miningPower), Math.Max(mecha.replicatePower, mecha.researchPower));
            return FuelBudget.ReserveTarget(mecha.coreEnergyCap, peak * mecha.reactorPowerConsRatio);
        }

        internal static double TripTarget(double work)
        {
            var coal = LDB.items.Select(ThermalFuelBudget.Coal);
            return FuelBudget.TripTarget(work, coal.HeatValue, coal.StackSize);
        }

        internal static double StoredEnergy(Mecha mecha)
        {
            double reserve = Math.Max(0, mecha.coreEnergy) + Math.Max(0, mecha.reactorEnergy);
            foreach (var slot in mecha.reactorStorage.grids)
            {
                if (slot.itemId <= 0 || slot.count <= 0) continue;
                ItemProto item = LDB.items.Select(slot.itemId);
                if (item != null) reserve += (double)slot.count * Math.Max(0, item.HeatValue);
            }
            return reserve;
        }

        internal static int[] WorkshopFuels(GameHistoryData history)
        {
            // Graphite followed by the fuel rods, using the installed recipes and their energy values.
            return Types().Where(p => (p.ID == 1109 || p.ID >= 1801 && p.ID <= 1804) && p.maincraft != null &&
                history.RecipeUnlocked(p.maincraft.ID)).Select(p => p.ID).ToArray();
        }

        internal static int Room(StorageComponent storage, ItemProto fuel)
        {
            return storage.grids.Take(Math.Max(0, storage.size - storage.bans)).Where(g =>
                (g.itemId == fuel.ID || g.count == 0) && (g.filter == 0 || g.filter == fuel.ID))
                .Sum(g => Math.Max(0, (g.stackSize > 0 && g.filter != 0 ? g.stackSize : fuel.StackSize) - g.count));
        }

        internal static int LoadMine(Player worker, PlanetFactory factory, int mineId, int item, int maximum)
        {
            return DrawMine(worker,factory,mineId,item,maximum,false);
        }

        internal static int SaveCoal(Player worker, PlanetFactory factory, int mineId, int maximum)
        {
            return DrawMine(worker,factory,mineId,ThermalFuelBudget.Coal,maximum,true);
        }

        private static int DrawMine(Player worker, PlanetFactory factory, int mineId, int item, int maximum, bool toBag)
        {
            if (factory == null || worker == null || factory.gameData == null || worker == factory.gameData.mainPlayer || factory != worker.factory ||
                mineId <= 0 || mineId >= factory.factorySystem.minerCursor || !Routine(item) || maximum <= 0) return 0;
            var miners = factory.factorySystem.minerPool;
            var mine = miners[mineId];
            if (mine.id != mineId || mine.type != EMinerType.Vein || mine.insertTarget != 0 || mine.productId != item ||
                mine.productCount <= 0 || mine.entityId <= 0 || mine.entityId >= factory.entityCursor) return 0;
            var entity = factory.entityPool[mine.entityId];
            if (entity.id != mine.entityId || entity.minerId != mineId || (entity.pos - worker.position).sqrMagnitude > 64f) return 0;
            var chamber = toBag ? worker.package : worker.mecha.reactorStorage;
            int count = Math.Min(Math.Min(maximum, mine.productCount), Room(chamber,LDB.items.Select(item)));
            if (count <= 0) return 0;
            int unused;
            int loaded = chamber.AddItemStacked(item, count, 0, out unused);
            miners[mineId].productCount -= loaded;
            if (miners[mineId].productCount == 0) miners[mineId].productId = 0;
            return loaded;
        }

        internal static int LoadDepot(StorageComponent box, StorageComponent chamber, ItemProto fuel, int units)
        {
            int available = Math.Min(units, Room(chamber, fuel));
            return available <= 0 ? 0 : Transfer(box, chamber, fuel.ID, available, (count, inc) =>
            {
                int left;
                if (box.AddItemStacked(fuel.ID, count, inc, out left) != count)
                    throw new InvalidOperationException("연료 보관함에 남은 연료를 되돌릴 공간이 없습니다.");
            });
        }

        // A few pieces of coal left in the fourth slot can strand a whole
        // stack of graphite at this stop. Keep the coal (including its spray)
        // in the worker's own bag, without occupying the last cargo slots.
        internal static int ExchangeableFuel(Player worker, StorageComponent depot, ItemProto fuel)
        {
            int slot = ExchangeableSlot(worker, depot, fuel);
            return slot < 0 ? 0 : worker.mecha.reactorStorage.grids[slot].count;
        }

        private static int ExchangeableSlot(Player worker, StorageComponent depot, ItemProto fuel)
        {
            if (!AutomationActor.IsCompanion || worker != AutomationActor.Current) return -1;
            var chamber = worker.mecha.reactorStorage;
            var bag = worker.package;
            bool coalLot=depot==bag && fuel.ID==ThermalFuelBudget.Coal;
            if (bag==null || !coalLot && (fuel.ID!=1109 || depot==bag)) return -1;
            var displaced = LDB.items.Select(coalLot ? 1109 : ThermalFuelBudget.Coal);
            if (displaced==null || fuel.HeatValue<=0 || displaced.HeatValue<=0) return -1;
            // Select one partial slot. A separate, full stack is already paid
            // for and must retain its spray even if it precedes this slot.
            int slot = -1, count = Math.Min(displaced.StackSize, fuel.StackSize);
            for (int i = 0; i < chamber.size - chamber.bans; i++)
            {
                var grid = chamber.grids[i];
                if (grid.itemId != displaced.ID || grid.filter != 0 || grid.count <= 0 || grid.count >= count) continue;
                if ((double)grid.count*displaced.HeatValue*(grid.inc>0 ? 1.25 : 1)>=
                    (double)fuel.StackSize*fuel.HeatValue) continue;
                slot = i;
                count = grid.count;
            }
            if (slot < 0 || Room(bag,displaced) < count) return -1;
            var usable = bag.grids.Take(Math.Max(0,bag.size-bag.bans));
            if (usable.Count(g=>g.count==0 && g.filter==0) <= 2 &&
                usable.Where(g=>g.count>0 && g.itemId==displaced.ID && (g.filter==0 || g.filter==displaced.ID))
                .Sum(g=>Math.Max(0,(g.filter>0 && g.stackSize>0 ? g.stackSize : displaced.StackSize)-g.count)) < count) return -1;
            return slot;
        }

        internal static int FillMixedChamber(Player worker, StorageComponent depot, ItemProto fuel, int available)
        {
            if (available < fuel.StackSize || depot.GetItemCount(fuel.ID) < fuel.StackSize) return 0;
            int slot = ExchangeableSlot(worker,depot,fuel);
            if (slot < 0) return 0;
            var chamber = worker.mecha.reactorStorage;
            if (Room(chamber,fuel) != 0) return 0;
            int item = chamber.grids[slot].itemId, count = chamber.grids[slot].count, inc, remainder;
            chamber.TakeItemFromGrid(slot, ref item, ref count, out inc);
            if (count <= 0) return 0;
            int left = count - worker.package.AddItemStacked(item, count, inc, out remainder);
            if (left > 0)
            {
                int overflow;
                if (chamber.AddItem(item,left,slot,1,remainder,out overflow) != left)
                    throw new InvalidOperationException("동료 연료칸에 남은 연료를 되돌릴 공간이 없습니다.");
                return 0;
            }
            return LoadDepot(depot,chamber,fuel,fuel.StackSize);
        }

        internal static int Transfer(StorageComponent package, StorageComponent chamber, int item, int count, Action<int, int> returnOverflow)
        {
            int inc, remainderInc;
            int removed = package.TakeItem(item, count, out inc);
            if (removed <= 0)
                return 0;
            int loaded = chamber.AddItemStacked(item, removed, inc, out remainderInc);
            if (loaded < removed)
                returnOverflow(removed - loaded, remainderInc);
            return loaded;
        }
    }
}
