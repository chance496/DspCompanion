using System;

namespace DspLayoutPlanner
{
    internal static class FuelBudget
    {
        internal static double ReserveTarget(double coreCapacity, double operationWatts)
        {
            return Math.Max(coreCapacity, Math.Max(0, operationWatts) * 60);
        }

        internal static bool NeedsSupply(double reserve, double target)
        {
            return target > 0 && reserve < target * (2.0 / 3.0);
        }

        internal static double TripTarget(double workReserve, long coalHeat, int coalStack)
        {
            return Math.Max(2 * workReserve, Math.Max(0, coalHeat) * (double)Math.Max(0, coalStack));
        }

        internal static bool Critical(double reserve, double workReserve)
        {
            return workReserve > 0 && reserve < workReserve / 4;
        }

        internal static int Required(double energy, long heat)
        {
            return heat <= 0 || energy <= 0 ? 0 : (int)Math.Min(int.MaxValue, Math.Ceiling(energy / heat));
        }

        internal static int CoalBatch(int reactorRoom, int bagRoom, int vein, int allowance)
        {
            // Move each batch out of the bag before mining the next. Leave
            // no partial order waiting on a full bag or an exhausted vein.
            return Math.Max(0, Math.Min(48, Math.Min(Math.Min(reactorRoom,bagRoom), Math.Min(vein,allowance))));
        }

        internal static bool ContinueStop(int initialRoom,int room,long elapsed)
        {
            if (elapsed<0 || room<=0 || initialRoom<=0) return false;
            // Use net progress, including fuel burned while waiting. Allow the
            // last quarter two extra minutes so one slow packet near the end
            // does not abandon a nearly full load. Idle sources expire sooner.
            long longest = (4L*room <= initialRoom ? 12L : 10L)*3600;
            return elapsed < 3*3600 || elapsed < longest && (initialRoom-room)*longest >= elapsed*initialRoom;
        }

        internal static bool TripRefill(double need,double stored,double work,bool beforeDeparture,int stops,double previous)
        {
            if (need<=0 || stored<0 || stops>=3 || stored>=need+work/3) return false;
            if (!beforeDeparture) return Critical(stored,work) && need>stored+work/2;
            // Retry a partial departure load once. A source that did not
            // improve the budget must not loop or hold a full load on site.
            return stops==0 || stops==1 && stored>previous && stored<need;
        }

        internal static int KitFuel(long tripTicks,double work,long heat,int stack,double rate,int room,bool minerSpent)
        {
            // Spare fuel is useful when the last miner was spent opening a coal line.
            // Bound collection by 30 seconds of production and a quarter stack.
            if(!minerSpent || tripTicks<15L*3600 || rate<=0 || room<=0 || heat<=0) return 0;
            return Math.Min(Math.Min(room,stack/4),Math.Min(Required(work/8,heat),(int)Math.Floor(rate/2)));
        }

        internal static bool ContinueTripStop(int initialRoom, int room, long elapsed, long tripTicks = 0)
        {
            if (ContinueStop(initialRoom,room,elapsed)) return true;
            // Only an already scheduled interplanetary trip can spend this
            // extra time. Count net surplus after other machines and the
            // worker's own reactor have taken their share.
            // Before departure, allow a productive stop to fill within one
            // round trip. Even a very distant planet can at most double the
            // usual budget. A dry or diverted source still expires earlier.
            const long usual = 15L*3600;
            long limit = Math.Max(usual, Math.Min(2*usual, tripTicks));
            return elapsed>=3*3600 && elapsed<limit && room>0 && room<initialRoom &&
                (initialRoom-room)*limit>=elapsed*initialRoom;
        }

        internal static int FuelUnits(double reserve, double target, long heatPerItem, int available, int protectedCount)
        {
            int surplus = Math.Max(0, available - Math.Max(0, protectedCount));
            if (heatPerItem <= 0 || reserve >= target)
                return 0;
            return (int)Math.Min(surplus, Math.Ceiling((target - reserve) / heatPerItem));
        }
    }
}
