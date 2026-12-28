using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace DspLayoutPlanner
{
    internal sealed class FuelDepot
    {
        internal MallStock.Box Box;
        internal ItemProto Fuel;
        internal int Units;
        internal double PerMinute, TravelSeconds;
        internal bool EmergencyLoaded, StockedOnly;
        internal SurfaceWalkMap.Path Path;

        internal static IEnumerable<MallStock.Box> Stores(PlanetFactory factory)
        {
            var known = MallStock.In(factory);
            var used = new HashSet<int>(known.Select(b => b.Entity));
            foreach (var box in known) if (box.Exports == 0 || box.FuelCount(factory) >= 12) yield return box;
            var sys = factory.factorySystem;
            // An unconnected player chest is also a depot when it contains only one kind of fuel.
            // Leave every box with an outbound sorter or a different material assigned to its own job.
            for (int i = 1; i < sys.inserterCursor; i++)
                if (sys.inserterPool[i].id == i)
                {
                    used.Add(sys.inserterPool[i].pickTarget);
                    if (sys.inserterPool[i].bidirectional) used.Add(sys.inserterPool[i].insertTarget);
                }
            var storage = factory.factoryStorage;
            for (int i = 1; storage != null && i < storage.storageCursor; i++)
            {
                var chest = storage.storagePool[i];
                if (chest == null || chest.id != i || used.Contains(chest.entityId)) continue;
                int item = 0;
                foreach (var grid in chest.grids)
                {
                    if (grid.count == 0) continue;
                    if (item != 0 && grid.itemId != item) { item = 0; break; }
                    item = grid.itemId;
                }
                if (item <= 0 || !ItemProto.kFuelAutoReplenishIds.Contains(item)) continue;
                var box = new MallStock.Box { Entity = chest.entityId, Storage = i, Item = item };
                if (box.Find(factory) == chest) yield return box;
            }
        }

        internal static FuelDepot Find(Player player, double energy, bool urgent, bool chamberOnly, Func<MallStock.Box, bool> available = null,
            Func<int,int> reserveItem = null, bool stockedOnly = false)
        {
            var factory = player.factory;
            var fuels = ReactorFuel.Types().ToDictionary(p => p.ID);
            FuelDepot best = null;
            bool fillChamber = chamberOnly && AutomationActor.IsCompanion;
            SurfaceWalkMap map = null;
            double bestCost = double.PositiveInfinity;
            double bestTravel=0,bestStock=0;
            foreach (var box in Stores(factory).Where(b => fuels.ContainsKey(b.Item)))
            {
                if (available != null && !available(box)) continue;
                var fuel = fuels[box.Item];
                var storage = box.Find(factory);
                if (storage == null) continue;
                int room = ReactorFuel.Room(chamberOnly ? player.mecha.reactorStorage : player.package, fuel);
                int needed = stockedOnly ? room : Math.Min(room, FuelBudget.Required(energy, fuel.HeatValue));
                int stock = Math.Max(0, box.FuelCount(factory) - (reserveItem == null ? 0 : reserveItem(box.Item)));
                if (stockedOnly && stock < needed) continue;
                // Several small, immediately reachable stocks can cover one stop.
                if (fillChamber && stock > 0 && (factory.entityPool[box.Entity].pos - player.position).sqrMagnitude <= 64)
                    needed = Math.Min(needed, stock);
                if(fillChamber && !stockedOnly && box.Item==1109 && stock*(double)fuel.HeatValue>=100e6)
                    needed=Math.Min(needed,stock);
                if (needed <= 0 || stock < needed && !urgent) continue;
                double rate = box.Exports == 0 ? FactoryStock.RefillRate(factory, box.Entity) : 0;
                if (stock < needed && rate <= 0)
                {
                    if (!fillChamber || !urgent || stock <= 0) continue;
                    needed = stock;
                }
                var pos = factory.entityPool[box.Entity].pos;
                SurfaceWalkMap.Path path = null;
                if ((pos - player.position).sqrMagnitude > 64)
                {
                    if (map == null) map = SurfaceGround.Survey(factory.planet, player.position);
                    path = SurfaceWalk.PickupPath(player, map, pos);
                    if (path == null) continue;
                }
                double travel = path == null ? 0 : fillChamber && path.FlightSeconds > 0 ? path.FlightSeconds :
                    path.Length / CompanionTransit.WalkSpeed(player);
                double wait = stock >= needed ? 0 : 60 * (needed - stock) / rate;
                double delivered = fillChamber ? Math.Min(room, Math.Max(needed, stock)) * (double)fuel.HeatValue :
                    Math.Min(energy, needed * (double)fuel.HeatValue);
                double deficit = Math.Min(delivered, Math.Max(0, player.mecha.coreEnergyCap - player.mecha.coreEnergy));
                double charging = deficit / Math.Max(1, player.mecha.reactorPowerGen * (1.0 + fuel.ReactorInc));
                // ReactorInc changes charging power, while heat determines how many units are consumed.
                double seconds = Math.Max(wait, travel) + Math.Max(travel, charging) + 1;
                double cost = seconds / delivered;
                double load=Math.Min(room,stock)*(double)fuel.HeatValue;
                if(fillChamber && best!=null && best.Fuel.ID==1109 && box.Item==1006 &&
                    FuelBudget.PreferGraphite(bestTravel,travel,bestStock)) continue;
                bool graphite=fillChamber && best!=null && best.Fuel.ID==1006 && box.Item==1109 &&
                    FuelBudget.PreferGraphite(travel,bestTravel,load);
                if (!graphite && (cost > bestCost || cost == bestCost && best != null && fuel.HeatValue <= best.Fuel.HeatValue)) continue;
                bestTravel=travel;
                bestStock=load;
                best = new FuelDepot { Box = box, Fuel = fuel, Units = needed, PerMinute = rate, Path = path, StockedOnly = stockedOnly };
                best.TravelSeconds=travel;
                bestCost = cost;
            }
            return best;
        }
    }
}
