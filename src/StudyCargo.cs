using System;
using System.Collections.Generic;
using System.Linq;

namespace DspLayoutPlanner
{
    // Price one trip in hashes so a 10:10:1 study never requests equal
    // stacks. Point balances already paid into the mecha are not cargo.
    internal static class StudyCargo
    {
        private struct ItemLoad
        {
            internal int Cost, Stack, Dedicated;
            internal long Held;

            internal long Slots(long hashes)
            {
                return SharedSlots(ResearchSupply.ItemsNeeded(hashes, Cost, Held), Dedicated, Stack);
            }
        }

        internal static int FreeSlots(StorageComponent bag)
        {
            int free = 0;
            for (int slot = 0; slot < bag.size - bag.bans; slot++)
                if (bag.grids[slot].count == 0 && bag.grids[slot].filter == 0) free++;
            return free;
        }

        private static long SharedSlots(long units, int dedicated, int stack)
        {
            return units <= dedicated ? 0 : 1 + (units - dedicated - 1) / stack;
        }

        // Native ManageTakeback returns whole cubes when a topic ends,
        // including during a flight. A gas parcel cannot spend those slots.
        internal static int ReturnRoom(StorageComponent bag,ItemProto material,
            IEnumerable<KeyValuePair<int,int>> points,Func<int,ItemProto> select)
        {
            int room=ReactorFuel.Room(bag,material);
            if (points==null || room<=0) return room;
            int free=FreeSlots(bag);
            long reserve=0;
            foreach(var entry in points)
            {
                int cubes=entry.Value/3600;
                if (cubes<=0 || entry.Key==material.ID) continue;
                var cube=select(entry.Key);
                if (cube==null || cube.StackSize<=0) return 0;
                int own=Math.Max(0,ReactorFuel.Room(bag,cube)-free*cube.StackSize);
                reserve+=SharedSlots(cubes,own,cube.StackSize);
            }
            return (int)Math.Max(0L,room-reserve*material.StackSize);
        }

        // Fluids stack to twenty. One stack a trip kept the worker flying
        // between a chemical plant and its consumer. The bag, the inlet box
        // and the cargo already waiting still bound every pickup.
        internal static int Parcel(ItemProto material)
        {
            if (AutomationActor.IsCompanion && RemoteIndustry.Current!=null && RemoteIndustry.Current.Scaling &&
                GameMain.history.TechUnlocked(1124) && !GameMain.history.TechUnlocked(1605) &&
                (material.ID==1114 || material.ID==1000)) return 8*material.StackSize;
            return AutomationActor.IsCompanion && material.StackSize<=20 && GameMain.history.TechUnlocked(1605) ?
                4*material.StackSize : material.StackSize;
        }

        internal static int ParcelRoom(Player worker,ItemProto material)
        {
            var lab=worker.mecha.lab;
            if (lab==null || lab.itemPoints==null) return ReactorFuel.Room(worker.package,material);
            return ReturnRoom(worker.package,material,lab.itemPoints.items,id=>LDB.items.Select(id));
        }

        // All colors are returned by a single native takeback. A free
        // general slot can only cover one color. Count dedicated space
        // first, including partly filled stacks and filtered slots.
        internal static bool CanReturnStudy(StorageComponent bag,IEnumerable<KeyValuePair<int,int>> points,
            Func<int,ItemProto> select)
        {
            int free=FreeSlots(bag);
            long reserved=0;
            foreach (var entry in points)
            {
                if (entry.Value<=0) continue;
                if (entry.Value%3600!=0) return false;
                var cube=select(entry.Key);
                if (cube==null || cube.StackSize<=0) return false;
                int own=Math.Max(0,ReactorFuel.Room(bag,cube)-free*cube.StackSize);
                reserved+=SharedSlots(entry.Value/3600,own,cube.StackSize);
                if (reserved>free) return false;
            }
            return true;
        }

        internal static int CampaignRoom(Player worker,ItemProto item)
        {
            return AutomationActor.IsCompanion && worker==AutomationActor.Current &&
                RemoteIndustry.Current!=null && RemoteIndustry.Current.ScalingSupply ?
                ParcelRoom(worker,item) : ReactorFuel.Room(worker.package,item);
        }

        // A disconnected store can pay for a finite input only with
        // physical units. Points paid into a lab cannot be withdrawn.
        internal static bool CanCollectInputs(Player worker, Dictionary<int,int> bill)
        {
            return Fits(worker,bill,true);
        }

        // A powered building can need several workshops of its own. Loading
        // the first production lot before buying it can lock every free slot.
        internal static void ScheduleCommissioning(Player worker, Dictionary<int,int> kit,
            List<SurfaceSupply.StockFeeder> feeds)
        {
            if(!kit.Any(p=>worker.package.GetItemCount(p.Key)+MallStock.CollectableCount(worker.factory,p.Key)<p.Value))
                return;
            foreach(var feed in feeds)
            {
                if(feed.SplitDelivery || feed.Refill || feed.Upstream!=null || feed.Outstanding<=0) continue;
                int missing=feed.Outstanding-worker.package.GetItemCount(feed.Item);
                var item=LDB.items.Select(feed.Item);
                if(item!=null && missing>item.StackSize &&
                   MallStock.CollectableCount(worker.factory,feed.Item)>=missing)
                    feed.SplitDelivery=true;
            }
        }

        internal static bool Fits(Player worker,Dictionary<int,int> bill,bool checkDepot=false,bool allowReceiver=false)
        {
            int free = FreeSlots(worker.package);
            long remaining = free;
            foreach (var part in bill)
            {
                var proto = LDB.items.Select(part.Key);
                if (proto == null || proto.StackSize <= 0 || part.Value <= 0) return false;
                int units = part.Value - worker.package.GetItemCount(part.Key);
                if (units <= 0) continue;
                int room = ReactorFuel.Room(worker.package, proto);
                if (units > room || checkDepot && units > MallStock.CollectableCount(worker.factory, part.Key)+
                    (allowReceiver ? MatrixBuffers.ReceiverStock(worker.factory,part.Key) : 0)) return false;
                remaining -= SharedSlots(units, Math.Max(0, room - free * proto.StackSize), proto.StackSize);
                if (remaining < 0) return false;
            }
            return bill.Count > 0;
        }

        internal static bool FitsPickups(Player worker,FabricationPlan.Work[] steps)
        {
            int free=FreeSlots(worker.package);
            long remaining=free;
            foreach(var order in steps)
            {
                if (order.Recipe!=null || order.Units<=0) continue;
                var proto=LDB.items.Select(order.Item);
                if (proto==null || proto.StackSize<=0) return false;
                int room=ReactorFuel.Room(worker.package,proto);
                // FabricationPlan has already debited held inputs and merged
                // pickups. Only residual capacity in existing stacks is private.
                if (order.Units>room) return false;
                remaining-=SharedSlots(order.Units,Math.Max(0,room-free*proto.StackSize),proto.StackSize);
                if (remaining<0) return false;
            }
            return true;
        }

        internal static long HeldPoints(Player worker, int item)
        {
            return worker.mecha.lab.itemPoints.GetCount(item) + 3600L * worker.package.GetItemCount(item);
        }

        internal static long BatchLimit(TechProto tech, long remaining)
        {
            if (remaining <= 0 || tech == null || tech.Items == null || tech.Items.Length == 0 || tech.ItemPoints == null ||
                tech.ItemPoints.Length != tech.Items.Length || tech.ItemPoints.Any(cost => cost <= 0)) return 0;
            return Math.Min(remaining, ResearchSupply.DeliveryBatch * 3600L / tech.ItemPoints.Max());
        }

        // Interrupt a stalled surface lab only for a complete proportional batch.
        // A passing pickup may still use a smaller, fully funded amount.
        internal static long MatchedBatch(Player worker, TechProto tech, long remaining, Func<int, long> available)
        {
            long batch = BatchLimit(tech, remaining);
            if (batch == 0 || tech.Items.Any(id => Array.IndexOf(LabComponent.matrixIds, id) < 0)) return 0;
            return LoadableHashes(worker, tech, batch, available) == batch ? batch : 0;
        }

        internal static long LoadableHashes(Player worker, TechProto tech, long limit, Func<int, long> available)
        {
            return LoadableWindow(worker,tech,BatchLimit(tech,limit),available);
        }

        // With no operating reader besides the worker, a complete, funded order
        // can be collected in one circuit. Never fill the bag with just one color.
        internal static int FundedTrip(Player worker,TechProto tech,long remaining,int item,int request,Func<int,long> available,bool automatic)
        {
            if(remaining<=0 || tech==null || tech.Items==null || tech.Items.Length<2 ||
                tech.ItemPoints==null || tech.Items.Length!=tech.ItemPoints.Length ||
                tech.Items.Any(id=>Array.IndexOf(LabComponent.matrixIds,id)<0) ||
                tech.ItemPoints.Any(cost=>cost<=0)) return request;
            int i=Array.IndexOf(tech.Items,item);
            if(i<0) return request;
            long need=ResearchSupply.ItemsNeeded(remaining,tech.ItemPoints[i],HeldPoints(worker,item));
            if(need<=request || need>int.MaxValue) return request;
            if(automatic)
            {
                // MechaLab.AutoManage debits each color on a live worker tick.
                // Only credit the same slots on the NEXT stop, never for two
                // loads on this tick. All colors must still be backed by stock.
                for(int k=0;k<tech.Items.Length;k++)
                {
                    int id=tech.Items[k];
                    long units=ResearchSupply.ItemsNeeded(remaining,tech.ItemPoints[k],HeldPoints(worker,id));
                    if(units<=0) continue;
                    if(remaining>720000000L/tech.ItemPoints[k] || units>available(id) ||
                        units>ReactorFuel.Room(worker.package,LDB.items.Select(id))) return request;
                }
            }
            else if(LoadableWindow(worker,tech,remaining,available)<remaining) return request;
            return (int)need;
        }

        internal static int Pickup(Player worker,TechProto tech,MallStock.Box box,int request)
        {
            var f=worker.factory;
            if(!AutomationActor.IsCompanion || worker!=AutomationActor.Current || tech==null ||
                GameMain.history.currentTech!=tech.ID || f.factorySystem.labCursor>1 ||
                request<=0 || box.Exports!=0 || box.PickupCount(f)<=request) return request;
            return FundedTrip(worker,tech,DysonForecast.HashesRemaining(tech,GameMain.history.TechState(tech.ID)),
                box.Item,request,id=>MallStock.CollectableCount(f,id),
                worker.isAlive && GameMain.history.autoManageLabItems && worker.mecha.coreEnergy>0);
        }

        internal static long LoadableWindow(Player worker, TechProto tech, long limit, Func<int, long> available)
        {
            if (limit == 0) return 0;
            var bag = worker.package;
            int free = FreeSlots(bag);

            var colors = new ItemLoad[tech.Items.Length];
            long upper = limit;
            for (int i = 0; i < colors.Length; i++)
            {
                int item = tech.Items[i];
                var proto = LDB.items.Select(item);
                if (proto == null || proto.StackSize <= 0) return 0;
                int room = ReactorFuel.Room(bag, proto);
                long held = HeldPoints(worker, item);
                long units = room == 0 || held >= upper * tech.ItemPoints[i] ? 0 :
                    Math.Min(room, Math.Max(0L, available(item)));
                colors[i] = new ItemLoad { Cost = tech.ItemPoints[i], Stack = proto.StackSize, Held = held,
                    Dedicated = Math.Max(0, room - free * proto.StackSize) };
                upper = Math.Min(upper, (held + 3600L * units) / colors[i].Cost);
                if (upper <= 0) return 0;
            }

            // Filtered slots and partially filled stacks belong to one item.
            // Empty unfiltered slots have to cover the entire bill together.
            if (Fits(colors, free, upper)) return upper;
            long lower = 0;
            while (upper - lower > 1)
            {
                long middle = lower + (upper - lower) / 2;
                if (Fits(colors, free, middle)) lower = middle;
                else upper = middle;
            }
            return lower;
        }

        private static bool Fits(ItemLoad[] colors, int free, long hashes)
        {
            long remaining = free;
            foreach (var color in colors)
            {
                remaining -= color.Slots(hashes);
                if (remaining < 0) return false;
            }
            return true;
        }
    }
}
