using System;

namespace DspLayoutPlanner
{
    internal static class FuelBudget
    {
        // PlayerMove_Walk charges for the requested stride, then caps velocity.
        internal static float PaidSpeed(float speed,float paid)
        {
            return paid<.99f ? Math.Min(speed,2f) : speed;
        }

        // Allow a full crossing of a starter planet (about 53 MJ on
        // foot) plus work on either side. A charged core is not fuel.
        internal static bool RoadReserve(double stored,double charge,double work)
        {
            return work>0 && (stored<work || stored-charge<work/3);
        }

        // Stored heat does not help an empty battery: the reactor's power is
        // the limit, and coal gives the least of it.
        internal static bool Hungry(double charge,double capacity,double bonus)
        {
            return capacity>0 && charge<capacity*.25 && bonus<.3;
        }

        // Seconds of way that the additional power of a better load is worth.
        // A stack of graphite adds 225 MJ to what coal would give meanwhile.
        internal static double BetterFuelWay(double joules,double bonus,double now)
        {
            return bonus-now<.3 ? 0 : Math.Min(30,30*Math.Max(0,joules)*(bonus-now)/(1+bonus)/225e6);
        }

        internal static int RoadLoad(int room,int stock,int keep)
        {
            return Math.Max(0,Math.Min(room,stock-Math.Max(0,keep)));
        }

        internal static double RoadScore(double bonus,double joules,double seconds)
        {
            // Prefer charging power for a useful load, not a distant remnant.
            return Math.Max(0,1+bonus)*Math.Min(800e6,Math.Max(0,joules))/(120+Math.Max(0,seconds));
        }

        // Price one minute at the job and a walk back to the nearest
        // stocked source. A planned flight must also pay takeoff and landing.
        internal static double LegReserve(double meters,double back,double speed,double walkWatts,double flight,double workWatts)
        {
            double perMeter=Math.Max(0,walkWatts)*Math.Max(1,speed/6)/Math.Max(.1,speed);
            return Math.Max(Math.Max(0,meters)*perMeter,flight)+Math.Max(0,back)*perMeter+
                60*Math.Max(1e6,workWatts);
        }

        internal static bool FuelFirst(double stored,double need,double distance,double back,bool forging)
        {
            if(distance>80 || stored>=need) return false;
            return forging ? distance<=40 : back>=distance+32;
        }

        // A small remainder is worth taking in reach. For a separate
        // trip require a useful load and compare travel with the coal stop.
        internal static bool PreferGraphite(double seconds,double coalSeconds,double joules)
        {
            return joules>0 && (seconds<=0 || joules>=100e6 && seconds<=coalSeconds*1.25+2);
        }

        internal static int CoalWait(int units,double rate,double watts,double heat,double travel)
        {
            if(units<=0 || heat<=0 || travel<=0) return 0;
            double net=rate-60*Math.Max(0,watts)/heat;
            if(net<=0 || 60*units/net>2*travel) return 0;
            return (int)Math.Min(36000,Math.Floor(120*travel));
        }

        internal static int CoalRoom(int room,int stack,bool graphite)
        {
            return graphite ? Math.Max(0,room-stack) : room;
        }

        // Incidental bag contents can belong to another job. Send the
        // bench for a full parcel, or release a real pickup after a short
        // review window. At the source there is no extra outbound trip.
        internal static bool StoneParcel(int available,int due,bool released)
        {
            return available>0 && (available>=due || released);
        }

        internal static int PumpWait(int missing,int period,int speed)
        {
            // One bounded service window, using the native pump period.
            if(missing<=0 || speed<=0 || period<=0) return 0;
            return (int)Math.Min(2400L,120L+((long)missing*period+speed-1)/speed);
        }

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
