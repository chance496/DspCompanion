using System;
using System.Collections.Generic;
using UnityEngine;

namespace DspLayoutPlanner
{
    internal sealed class SurfaceStockRelay
    {
        internal readonly int EntityId, StorageItem, Item, Batch;
        internal readonly Vector3 Position;
        internal readonly double PerMinute;
        internal readonly SurfaceOutlet Upstream;
        internal readonly Dictionary<int, long> PackedBacklog;
        internal long LastDelivery;
        internal long? Remaining;
        // Only set on the paid inlets of an NPC study. These retain their exact
        // recipe bill after completion and may be re-armed together.
        internal long PerStudyLot;
        internal StationComponent Import;
        internal bool AcidWaterTrip, HydrogenReserve;
        internal StorageComponent ExportSource;
        internal ResearchSupply.BufferBill Bill;
        internal ResearchSupply.BufferBill Receipt;
        internal Func<bool> Intact;
        internal int LastObservedStock = -1;
        private int suspendedTopic;
        private long suspendedUnits;
        internal bool StudyWarehouse { get { return PerStudyLot > 0 && Upstream == null; } }

        internal void Release(int topic)
        {
            // A discarded quote must not reserve a belt. Keep only a receipt
            // on the physical supplier in case this same study reconnects it.
            suspendedTopic = topic;
            suspendedUnits = topic > 0 && Upstream != null && PerStudyLot > 0 ? Remaining.GetValueOrDefault() : 0;
            Remaining = 0;
        }

        internal bool Reconnect(PlanetFactory factory, int topic)
        {
            int count;
            if (topic <= 0 || suspendedTopic != topic || Remaining != 0 || suspendedUnits <= 0 ||
                !TryCount(factory,out count) || !FactoryStock.Available(factory,Upstream) ||
                !Upstream.CanRelay(factory,suspendedUnits,PerMinute,FactoryStock.PickupLoad(factory,Upstream.EntityId)))
                return false;
            LastObservedStock = count;
            Remaining = suspendedUnits;
            suspendedUnits = 0;
            return true;
        }

        internal SurfaceStockRelay(int entity, int storageItem, Vector3 position, int item, int batch, double rate, SurfaceOutlet upstream,
            Dictionary<int, long> packedBacklog)
        {
            EntityId = entity;
            StorageItem = storageItem;
            Position = position;
            Item = item;
            Batch = batch;
            PerMinute = rate;
            Upstream = upstream;
            PackedBacklog = packedBacklog;
        }

        internal bool TryCount(PlanetFactory factory, out int count)
        {
            count = 0;
            if (EntityId <= 0 || EntityId >= factory.entityCursor || Intact!=null && !Intact())
                return false;
            EntityData entity = factory.entityPool[EntityId];
            if (entity.id != EntityId || entity.storageId <= 0 || entity.protoId != StorageItem || (entity.pos - Position).sqrMagnitude >= 0.05f)
                return false;
            StorageComponent storage = factory.factoryStorage.storagePool[entity.storageId];
            if (storage == null || storage.id != entity.storageId)
                return false;
            count = storage.GetItemCount(Item);
            return true;
        }

        internal int NextDelivery(PlanetFactory factory, long tick)
        {
            int count;
            if (!TryCount(factory, out count))
                return 0;
            long? outstanding = Remaining;
            if (Upstream == null && PackedBacklog != null)
            {
                long remaining;
                PackedBacklog.TryGetValue(Item, out remaining);
                outstanding = remaining;
            }
            return ProductionSimulation.PendingRelayDelivery(Batch, count, outstanding, tick, LastDelivery);
        }

        // A newly built inlet needs only its startup batch. During the paid
        // study, carry the surplus already waiting at this same outlet too.
        // Do not wait for extra production or settle anything before receipt.
        internal int ReadyStudyCargo(Player worker, SurfaceOutlet source, int held, int buffered, int requested)
        {
            if (PerStudyLot <= 0 || Upstream != source || buffered <= requested || !Remaining.HasValue)
                return requested;
            int stock;
            var factory = worker.factory;
            if (!TryCount(factory, out stock)) return requested;
            var proto = LDB.items.Select(Item);
            var box = factory.factoryStorage.storagePool[factory.entityPool[EntityId].storageId];
            long room = Math.Min(Remaining.Value, ReactorFuel.Room(box, proto)) - held;
            room = Math.Min(room, Math.Min(StudyCargo.Parcel(proto), ReactorFuel.Room(worker.package, proto)));
            return room > requested ? (int)Math.Min(room, buffered) : requested;
        }
    }
}
