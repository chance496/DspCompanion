using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace DspLayoutPlanner
{
    internal sealed class ExpeditionMineKit
    {
        private readonly ItemProto miner, belt, sorter, store, wind, relay;
        private readonly SurfacePower grid;
        private readonly PlanetData planet;
        private readonly Player player;

        internal ExpeditionMineKit(PlanetData planet, Player player)
        {
            this.planet = planet;
            this.player = player;
            var parts = LDB.items.dataArray.Where(p => p != null && p.prefabDesc != null && GameMain.history.ItemUnlocked(p.ID))
                .OrderBy(p => p.Grade).ThenBy(p => p.ID).ToArray();
            miner = parts.Where(SurfaceSupply.IsMiner).OrderByDescending(p => player.package.GetItemCount(p.ID) > 0).FirstOrDefault();
            belt = parts.Where(p => p.prefabDesc.isBelt).OrderByDescending(p => player.package.GetItemCount(p.ID) >= 2).FirstOrDefault();
            sorter = parts.FirstOrDefault(p => p.prefabDesc.isInserter);
            store = parts.FirstOrDefault(p => p.ID == 2101);
            wind = parts.FirstOrDefault(p => p.prefabDesc.isPowerNode && SurfacePower.IsWind(p));
            relay = parts.FirstOrDefault(p => p.prefabDesc.isPowerNode && !p.prefabDesc.isPowerGen &&
                !p.prefabDesc.isPowerCharger && p.prefabDesc.powerCoverRadius > 0);
            var f = planet.factory;
            if (miner != null && f != null && f.entityCursor > 1 && f.powerSystem != null && f.powerSystem.nodeCursor > 1)
                grid = new SurfacePower(planet, GameMain.history);
        }

        internal enum Source { None, BareMiner, Belt, Box }

        internal static Source Existing(PlanetData planet, int ore, int count, out Vector3 landing)
        {
            int quantity, outletBelt;
            return Existing(planet,ore,count,out landing,out quantity,out outletBelt);
        }

        internal static Source Existing(PlanetData planet, int ore, int count, out Vector3 landing, out int quantity, out int outletBelt)
        {
            landing = Vector3.zero;
            quantity = count;
            outletBelt = 0;
            var f = planet.factory;
            if (f == null || f.entityCursor <= 1 || f.factoryStorage == null || f.factorySystem == null ||
                f.powerSystem == null || GameMain.data.galacticTransport == null) return Source.None;
            var available = MallStock.Reserves(f).Where(b => b.Item == ore).OrderByDescending(b => b.PickupCount(f)).ToArray();
            var box = available.FirstOrDefault(b => b.PickupCount(f) >= count || FactoryStock.RefillRate(f,b.Entity) > 0);
            if (box != null)
            {
                landing = f.entityPool[box.Entity].pos.normalized;
                return Source.Box;
            }
            var line = FactoryStock.In(f).Where(o => o.ItemId == ore && o.SelfFed && !o.Finite && o.PerMinute > 0 &&
                FactoryStock.PickupLoad(f,o.EntityId) == 0).OrderByDescending(o => o.PerMinute).FirstOrDefault();
            if (line != null)
            {
                landing = line.Position.normalized;
                outletBelt = line.BeltItem;
                return Source.Belt;
            }
            for (int id = 1; id < f.factorySystem.minerCursor; id++)
            {
                var m = f.factorySystem.minerPool[id];
                if (m.id != id || m.type != EMinerType.Vein || m.insertTarget != 0 || m.entityId <= 0 ||
                    m.entityId >= f.entityCursor || f.entityPool[m.entityId].minerId != id || m.veins == null ||
                    FactorySurvey.NetworkFraction(f.powerSystem,m.pcId,m.entityId) <= 0) continue;
                if (f.veinPool == null || !m.veins.Take(m.veinCount).Any(v => v > 0 && v < f.veinCursor && f.veinPool[v].id == v &&
                    f.veinPool[v].productId == ore && f.veinPool[v].amount > 0)) continue;
                landing = f.entityPool[m.entityId].pos.normalized;
                return Source.BareMiner;
            }
            // A depleted deposit can still have a partial shipment in its dedicated warehouse.
            box = available.FirstOrDefault(b => b.PickupCount(f) > 0);
            if (box == null) return Source.None;
            quantity = Math.Min(count,box.PickupCount(f));
            landing = f.entityPool[box.Entity].pos.normalized;
            return Source.Box;
        }

        // The native miner outlet is exactly two belt tiles. Its receiving box needs one
        // powered sorter. The actual prebuilds, including their power connections, are
        // submitted and paid by the normal surface builder after landing.
        internal Dictionary<int,int> Bill(Vector3 direction, Source source, int outletBelt)
        {
            var bill = new Dictionary<int,int>();
            if (miner == null || source == Source.Box) return bill;
            if (source == Source.None || source == Source.BareMiner)
            {
                if (source == Source.None) bill[miner.ID] = 1;
                if (belt != null) bill[belt.ID] = 2;
            }
            bool depot = belt != null && store != null && sorter != null;
            if (depot)
            {
                int id = outletBelt > 0 ? outletBelt : belt.ID;
                int spur = source == Source.Belt ? 0 : 2;
                // A normal receiving spur uses two more tiles. Pack detour tiles from a
                // stocked home warehouse or bag; do not hold up a trip to fabricate its
                // hypothetical maximum. The local planner only submits affordable routes.
                int max = spur + MallStock.DepotBeltLimit;
                long ready = player.package.GetItemCount(id);
                if (ready < max && player.factory != null && player.factory.entityCursor > 1)
                    ready += MallStock.CollectableCount(player.factory,id);
                bill[id] = (int)Math.Min(max,Math.Max(spur + 2,ready));
                bill[sorter.ID] = 1;
                bill[store.ID] = 1;
            }
            long work = (source == Source.None ? miner.prefabDesc.workEnergyPerTick : 0L) + (depot ? sorter.prefabDesc.workEnergyPerTick : 0L);
            if (work == 0) return bill;
            Vector3 pos = direction.normalized * planet.realRadius;
            long available = grid == null ? 0 : grid.FirmSpareAt(pos, relay == null ? 0 : relay.prefabDesc.powerConnectDistance);
            long shortfall = Math.Max(0L, work - available);
            if (shortfall > 0)
            {
                long output = wind == null ? 0L : (long)(planet.windStrength * (float)wind.prefabDesc.genEnergyPerTick);
                if (output <= 0) return null;
                bill[wind.ID] = (int)Math.Ceiling((double)shortfall / output);
            }
            if (relay != null && (available > 0 || depot)) bill[relay.ID] = 1;
            return bill;
        }
    }
}
