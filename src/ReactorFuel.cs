using System;
using System.Linq;

namespace DspLayoutPlanner
{
    // Native changes are cleared by GenerateEnergy every tick. Supplement
    // them with actual payments that bypass MarkEnergyChange. Bench is an
    // overlapping subtotal, stored is the closing balance, all in MJ.
    internal static class EnergyLedger
    {
        private static readonly WeakReference owner=new WeakReference(null);
        private static long last;
        private static double reactor,core,walk,fly,drone,craft,mine,bench,other,previous;
        internal static float Pay(Mecha m,double joules,int kind)
        {
            float paid=m.UseEnergy(joules);
            if(ReferenceEquals(m,owner.Target))
            {
                if(kind==8) drone+=joules*paid;
                else if(kind==5) mine+=joules*paid;
                else fly+=joules*paid;
            }
            return paid;
        }

        internal static void Record(Mecha m,long tick,bool workshop)
        {
            if(m==null || m.energyChanges==null || m.energyChanges.Length<8 || m.reactorStorage==null) return;
            if(!ReferenceEquals(owner.Target,m) || tick<last)
            {
                owner.Target=m;
                last=tick-1;
                reactor=core=walk=fly=drone=craft=mine=bench=other=previous=0;
            }
            if(tick==last) return;
            last=tick;
            var a=m.energyChanges;
            core+=a[0];
            reactor+=a[1];
            walk-=a[3];
            fly-=a[4];
            mine-=a[5];
            craft-=a[6];
            other-=a[7];
            double total=walk+fly+drone+craft+mine+other;
            if(workshop) bench+=total-previous;
            previous=total;
            if(tick<=0 || tick%36000!=0) return;
            UnityEngine.Debug.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                "DSP Layout Planner site search: energy tick={0} reactor={1:F1} core={2:F1} walk={3:F1} fly={4:F1} drone={5:F1} craft={6:F1} mine={7:F1} bench={8:F1} other={9:F1} stored={10:F1} charge={11:F1}",
                tick,reactor/1e6,core/1e6,walk/1e6,fly/1e6,drone/1e6,craft/1e6,mine/1e6,bench/1e6,other/1e6,
                ReactorFuel.StoredEnergy(m)/1e6,m.coreEnergy/1e6));
            reactor=core=walk=fly=drone=craft=mine=bench=other=previous=0;
        }
    }

    internal static class ReactorFuel
    {
        private static ItemProtoSet catalog;
        private static ItemProto[] types, launchFuels;

        internal static Func<bool> HasRocketOrder;
        internal static Func<Player,int,int> ProductionClaim;
        private static bool ReserveRocketRods
        {
            get { return RemoteIndustry.Visiting(AutomationActor.Current) ||
                HasRocketOrder!=null && HasRocketOrder() && GameMain.history.ItemUnlocked(1503); }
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

        // GenerateEnergy takes from the tail. Move whole unfiltered grids
        // (including their spray and stack limit), never the burning item.
        internal static void BurnFirst(StorageComponent chamber)
        {
            if(chamber==null || chamber.grids==null || chamber.bans!=0) return;
            int tail=-1,best=-1;
            float bonus=float.MinValue;
            for(int i=chamber.size-1;i>=0;i--)
            {
                var grid=chamber.grids[i];
                if(grid.count<=0) continue;
                if(grid.filter!=0) return;
                var fuel=LDB.items.Select(grid.itemId);
                if(fuel==null) return;
                if(tail<0) tail=i;
                if(fuel.ReactorInc>bonus) { best=i; bonus=fuel.ReactorInc; }
            }
            if(best<0 || best==tail) return;
            var top=chamber.grids[best];
            chamber.grids[best]=chamber.grids[tail];
            chamber.grids[tail]=top;
            chamber.ResetOptimizationFlags();
            chamber.NotifyStorageChange();
        }

        // The best fuel aboard, as far as power is concerned.
        internal static double Bonus(Mecha mecha)
        {
            double best=-1;
            if(mecha.reactorEnergy>0 && mecha.reactorItemId>0)
            {
                var now=LDB.items.Select(mecha.reactorItemId);
                if(now!=null) best=now.ReactorInc;
            }
            foreach(var slot in mecha.reactorStorage.grids)
            {
                if(slot.itemId<=0 || slot.count<12) continue;
                var fuel=LDB.items.Select(slot.itemId);
                if(fuel!=null) best=Math.Max(best,fuel.ReactorInc);
            }
            return best;
        }

        internal static bool Routine(int id)
        {
            return StandardFuel(id) && !(id==1802 && ReserveRocketRods);
        }

        // The worker burns about seven deuteron rods an hour, less than two
        // rockets take. Coal cannot carry the work in a grown factory.
        internal const int RodRation=20;

        internal static int Held(Mecha mecha,int item)
        {
            int n=0;
            foreach(var slot in mecha.reactorStorage.grids)
                if(slot.itemId==item && slot.count>0) n+=slot.count;
            return n;
        }

        // What the worker may take for itself out of an own station. The plants
        // keep their reserve, and graphite comes only from a well filled slot.
        internal static int DockShare(StationStore s,int held)
        {
            int free=RemoteOreStation.Unreserved(s);
            if(s.itemId==1802)
                return Math.Max(0,Math.Min(RodRation-held,free-(s.localLogic==ELogisticStorage.Demand ? 60 : RodRation)));
            return s.itemId==1109 && free*2>=s.max ? Math.Max(0,free-Math.Max(300,s.max/2)) : 0;
        }

        // The first rods belong to the new plants.
        internal static long DockRods(PlanetFactory f)
        {
            long n=0;
            var net=f.transport;
            for(int i=1;net!=null && net.stationPool!=null && i<net.stationCursor;i++)
            {
                var s=net.stationPool[i];
                if(s==null || s.id!=i || s.storage==null || s.isCollector || s.isVeinCollector || s.entityId<=0 ||
                    s.entityId>=f.entityCursor || f.entityPool[s.entityId].stationId!=i || FactoryStock.Generation(f,s.entityId)<=0) continue;
                foreach(var slot in s.storage) if(slot.itemId==1802) n+=RemoteOreStation.Unreserved(slot);
            }
            return n;
        }

        // From the station through the bag into the chamber, as by hand.
        internal static int LoadDock(PlanetFactory f,StationComponent hub,int slot,Player worker,int units)
        {
            if((worker.position-f.entityPool[hub.entityId].pos).sqrMagnitude>64f) return 0;
            var fuel=LDB.items.Select(hub.storage[slot].itemId);
            units=Math.Min(units,Room(worker.mecha.reactorStorage,fuel));
            int taken=RemoteOreStation.TakeAvailable(hub,worker,fuel.ID,units,slot);
            if(taken<=0) return 0;
            int moved=LoadDepot(worker.package,worker.mecha.reactorStorage,fuel,taken);
            FactoryStock.Changed(f);
            return moved;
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
                if(companion && held>0)
                {
                    var routes=RemoteIndustry.Current==null ? null : RemoteIndustry.Current.LocalRoutes;
                    int parcel=routes==null || routes.Blocks==null || routes.PendingRecord!=null ? 0 : routes.Blocks.ReliefReserve(fuel.ID);
                    held-=Math.Max(RemoteIndustry.Parked(player,fuel.ID),
                        parcel+(ProductionClaim==null ? 0 : ProductionClaim(player,fuel.ID)));
                }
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

        // What core and reactor add per second with the fuel that burns now,
        // or with the next one in the chamber.
        internal static double Income(Mecha mecha)
        {
            int fuel = mecha.reactorEnergy > 0 ? mecha.reactorItemId : 0, inc = mecha.reactorItemInc;
            if (fuel <= 0 && mecha.reactorStorage != null)
                for (int i = mecha.reactorStorage.size - 1; i >= 0; i--)
                    if (mecha.reactorStorage.grids[i].count > 0 && mecha.reactorStorage.grids[i].itemId > 0)
                    {
                        fuel = mecha.reactorStorage.grids[i].itemId;
                        inc = mecha.reactorStorage.grids[i].inc / mecha.reactorStorage.grids[i].count;
                        break;
                    }
            if (fuel <= 0 && mecha.reactorEnergy <= 0) return Math.Max(0, mecha.corePowerGen);
            var item = fuel > 0 ? LDB.items.Select(fuel) : null;
            // An empty reactor adds nothing, whatever it could do.
            double gain = 0;
            if (item != null)
            {
                gain = 1 + item.ReactorInc;
                if (inc > 0) gain *= 1 + (item.Productive ? Cargo.incTableMilli : Cargo.accTableMilli)[Math.Min(10, inc)];
            }
            return Math.Max(0, mecha.corePowerGen) + Math.Max(0, mecha.reactorPowerGen) * gain;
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
            int room=storage.grids.Take(Math.Max(0, storage.size - storage.bans)).Where(g =>
                (g.itemId == fuel.ID || g.count == 0) && (g.filter == 0 || g.filter == fuel.ID))
                .Sum(g => Math.Max(0, (g.stackSize > 0 && g.filter != 0 ? g.stackSize : fuel.StackSize) - g.count));
            // Only the companion chamber. Keep physical room unchanged
            // for bags, machine stores, player fuel and non-coal pickups.
            if(fuel.ID!=ThermalFuelBudget.Coal || !AutomationActor.IsCompanion) return room;
            var actor=AutomationActor.Current;
            if(actor==null || actor.mecha==null || storage!=actor.mecha.reactorStorage) return room;
            // Without a piece aboard two stacks have to fit in.
            if(FactoryStock.SpareGraphite(actor.factory)>=600 && Held(actor.mecha,1109)==0)
                room=Math.Max(0,room-fuel.StackSize);
            return FuelBudget.CoalRoom(room,fuel.StackSize,FactoryStock.HasGraphiteDepot(actor.factory));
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
            count=Math.Min(count,PlayerStock.Free(factory,mine.entityId,item,mine.productCount));
            if(count<=0) return 0;
            int unused;
            int loaded = chamber.AddItemStacked(item, count, 0, out unused);
            miners[mineId].productCount -= loaded;
            if (miners[mineId].productCount == 0) miners[mineId].productId = 0;
            PlayerStock.Took(factory,mine.entityId,item,loaded);
            return loaded;
        }

        internal static int LoadDepot(StorageComponent box, StorageComponent chamber, ItemProto fuel, int units)
        {
            var actor=AutomationActor.Current;
            if(box==null || chamber==null || fuel==null || units<=0) return 0;
            if(box.entityId>0 && (actor==null || box!=actor.package))
            {
                var f=actor==null ? null : actor.factory;
                if(f==null || f.factoryStorage==null || f.factoryStorage.storagePool==null ||
                    box.id<=0 || box.id>=f.factoryStorage.storageCursor || box.id>=f.factoryStorage.storagePool.Length ||
                    f.factoryStorage.storagePool[box.id]!=box ||
                    f.entityPool==null || box.entityId>=f.entityCursor || box.entityId>=f.entityPool.Length || f.entityPool[box.entityId].id!=box.entityId ||
                    (actor.position-f.entityPool[box.entityId].pos).sqrMagnitude>64f) return 0;
                return MallStock.Transfer(box,chamber,fuel.ID,Math.Min(units,Room(chamber,fuel)));
            }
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
            if (coalLot && FactoryStock.HasGraphiteDepot(worker.factory)) return -1;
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
