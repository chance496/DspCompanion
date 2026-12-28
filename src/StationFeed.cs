using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using HarmonyLib;

namespace DspLayoutPlanner
{
    internal sealed class StationFeed
    {
        private sealed class Ports
        {
            internal volatile StationFeed[] Items = new StationFeed[0];
        }

        private static readonly ConditionalWeakTable<StationComponent, Ports> ByStation = new ConditionalWeakTable<StationComponent, Ports>();
        private static readonly ConditionalWeakTable<GameData, List<StationFeed>> ByGame = new ConditionalWeakTable<GameData, List<StationFeed>>();
        private readonly PlanetFactory factory;
        private readonly StationComponent station;
        private readonly int slot, port, stationGid, beltId, maximum;
        private long exported, nextUpdate;
        private readonly long requested;
        private volatile bool active = true;
        private int lastLimit;
        private ELogisticStorage lastDemand;
        private readonly StationStore quote;
        private readonly int entity, localId;
        private readonly StationStore[] storage;

        internal readonly int Item;

        internal StationFeed(PlanetFactory factory, StationComponent station, int slot, int port, int beltId, int item, long requested, int maximum)
        {
            this.factory = factory;
            this.station = station;
            this.slot = slot;
            this.port = port;
            this.beltId = beltId;
            this.maximum = maximum;
            this.requested = requested;
            stationGid = station.gid;
            entity=station.entityId; localId=station.id;
            storage=station.storage;
            quote=storage[slot];
            Item = item;
            lastLimit = station.storage[slot].max;
            lastDemand = station.storage[slot].remoteLogic;
        }

        internal void Register()
        {
            Ports ports = ByStation.GetValue(station, key => new Ports());
            ports.Items = ports.Items.Where(feed => feed.active).Concat(new[] { this }).ToArray();
            ByGame.GetValue(GameMain.data, key => new List<StationFeed>()).Add(this);
        }

        internal static bool HasActive(StationComponent station, int item)
        {
            Ports ports;
            return ByStation.TryGetValue(station, out ports) && ports.Items.Any(feed => feed.Item == item && feed.Valid());
        }

        internal static bool Live(PlanetFactory f,StationComponent hub,int id,int gid,int owner)
        {
            if (hub==null || f==null || f.planet==null || f.planet.factory!=f || hub.planetId!=f.planet.id ||
                hub.id!=id || id<=0 || hub.gid!=gid || gid<=0 || hub.entityId!=owner || owner<=0 ||
                owner>=f.entityCursor || f.entityPool==null || owner>=f.entityPool.Length ||
                f.entityPool[owner].id!=owner || f.entityPool[owner].stationId!=id || f.transport==null ||
                f.transport.stationPool==null || id>=f.transport.stationCursor || id>=f.transport.stationPool.Length ||
                f.transport.stationPool[id]!=hub || hub.storage==null || hub.slots==null) return false;
            var global=f.gameData==null ? null : f.gameData.galacticTransport;
            return global!=null && global.stationPool!=null && gid<global.stationCursor &&
                gid<global.stationPool.Length && global.stationPool[gid]==hub;
        }

        internal static bool OutputPort(PlanetFactory f,StationComponent hub,int port,int belt,int index)
        {
            var traffic=f.cargoTraffic;
            if (port<0 || port>=16 || port>=hub.slots.Length || hub.slots[port].beltId!=belt ||
                hub.slots[port].dir!=IODir.Output || hub.slots[port].storageIdx!=index ||
                traffic==null || traffic.beltPool==null || belt<=0 || belt>=traffic.beltCursor ||
                belt>=traffic.beltPool.Length || traffic.beltPool[belt].id!=belt) return false;
            int target=traffic.beltPool[belt].entityId;
            if (target<=0 || target>=f.entityCursor || target>=f.entityPool.Length || f.entityPool[target].id!=target ||
                f.entityPool[target].beltId!=belt || f.entityConnPool==null ||
                Math.Max(target,hub.entityId)>=f.entityConnPool.Length/16) return false;
            bool sends,reverse; int peer,slotAtBelt,back,original;
            f.ReadObjectConn(hub.entityId,port,out sends,out peer,out slotAtBelt);
            if (!sends || peer!=target || slotAtBelt!=1) return false;
            f.ReadObjectConn(target,slotAtBelt,out reverse,out back,out original);
            return !reverse && back==hub.entityId && original==port;
        }

        internal bool Valid()
        {
            return active && SameStore() && OutputPort(factory,station,port,beltId,slot+1);
        }

        internal long Remaining()
        {
            long moved = Interlocked.Read(ref exported);
            return Math.Max(0, requested - moved);
        }

        internal void ClearOutput(Player player)
        {
            if (!Valid()) { Deactivate(); return; }
            lock (storage)
            {
                if (Valid())
                {
                    station.slots[port].storageIdx=0;
                    if (lastDemand==ELogisticStorage.Demand)
                        factory.transport.SetStationStorage(localId,slot,Item,lastLimit,quote.localLogic,ELogisticStorage.None,player);
                }
            }
            Deactivate();
        }

        internal static void Update(GameData game, Player player, long tick)
        {
            List<StationFeed> feeds;
            if (game != null && player != null && ByGame.TryGetValue(game, out feeds))
                feeds.RemoveAll(feed => !feed.UpdateDemand(player, tick));
        }

        internal static void Stop(GameData game, Player player)
        {
            List<StationFeed> feeds;
            if (game == null || player == null || !ByGame.TryGetValue(game, out feeds))
                return;
            foreach (StationFeed feed in feeds)
                feed.Release(player);
            ByGame.Remove(game);
        }

        private void Release(Player player)
        {
            if (Valid() && lastDemand == ELogisticStorage.Demand)
                factory.transport.SetStationStorage(station.id, slot, Item, lastLimit, station.storage[slot].localLogic, ELogisticStorage.None, player);
            Deactivate();
        }

        private void Deactivate()
        {
            active = false;
            Ports ports;
            if (ByStation.TryGetValue(station, out ports))
                ports.Items = ports.Items.Where(feed => feed.active).ToArray();
        }

        private bool UpdateDemand(Player player, long tick)
        {
            if (!active || tick < nextUpdate)
                return active;
            nextUpdate = tick + 12;
            if (!Valid())
            {
                // A different port or demand belongs to the editor.
                Deactivate();
                return false;
            }
            StationStore stock = station.storage[slot];
            int minimum = LogisticsSimulation.LoadMinimum(GameMain.history.logisticShipCarries, station.deliveryShips);
            int limit = LogisticsSimulation.BeltFeedLimit(requested, Interlocked.Read(ref exported), stock.count, stock.remoteOrder, maximum, minimum);
            if (limit == 0 && stock.remoteOrder > 0 && lastDemand == ELogisticStorage.Demand)
                limit = (int)Math.Min(maximum, Math.Max(minimum, Remaining()));
            limit = ImportStationPower.SlotLimit(limit);
            ELogisticStorage demand = limit > 0 ? ELogisticStorage.Demand : ELogisticStorage.None;
            if (limit == 0)
                limit = lastLimit;
            if (limit != lastLimit || demand != lastDemand)
            {
                factory.transport.SetStationStorage(station.id, slot, Item, limit, stock.localLogic, demand, player);
                lastLimit = station.storage[slot].max;
                lastDemand = station.storage[slot].remoteLogic;
            }
            return true;
        }

        private bool SameStore()
        {
            return Live(factory,station,localId,stationGid,entity) && station.storage==storage &&
                slot>=0 && slot<storage.Length && storage[slot].itemId==Item && storage[slot].max==lastLimit &&
                storage[slot].remoteLogic==lastDemand && storage[slot].localLogic==quote.localLogic &&
                storage[slot].keepMode==quote.keepMode;
        }

        [HarmonyPatch(typeof(StationComponent), "UpdateOutputSlots")]
        internal static class OutputHook
        {
            private sealed class Observation
            {
                internal StationStore[] Stock;
                internal StationFeed[] Feeds;
                internal int[] Count;
            }

            [HarmonyPrefix]
            private static void Before(StationComponent __instance, out Observation __state)
            {
                __state = null;
                Ports ports;
                StationStore[] stock = __instance.storage;
                if (stock == null || !ByStation.TryGetValue(__instance, out ports))
                    return;
                StationFeed[] feeds = ports.Items;
                if (feeds.Length == 0)
                    return;
                var counts = new int[feeds.Length];
                var observation = new Observation { Stock = stock, Feeds = feeds, Count = counts };
                // The native output method uses the same reentrant monitor. Holding it across
                // the observation keeps concurrent ship arrivals out of the belt-withdrawal delta.
                Monitor.Enter(stock);
                try
                {
                    for (int i = 0; i < feeds.Length; i++)
                        counts[i] = feeds[i].slot < stock.Length && feeds[i].Valid() ? stock[feeds[i].slot].count : -1;
                    __state = observation;
                }
                catch(Exception ex)
                {
                    // Never pass an incomplete sample to the finalizer or block native output.
                    Monitor.Exit(stock);
                    Companion.HookFailure("station observation",ex);
                }
            }

            [HarmonyFinalizer]
            private static Exception After(StationComponent __instance, Observation __state, Exception __exception)
            {
                if (__state == null)
                    return __exception;
                try
                {
                    if (__instance.storage == __state.Stock)
                    {
                        for (int i = 0; i < __state.Feeds.Length; i++)
                        {
                            StationFeed feed = __state.Feeds[i];
                            int before = __state.Count[i];
                            if (before >= 0)
                                Interlocked.Add(ref feed.exported, Math.Max(0, before - __state.Stock[feed.slot].count));
                        }
                    }
                }
                finally { Monitor.Exit(__state.Stock); }
                return __exception;
            }
        }
    }
}
