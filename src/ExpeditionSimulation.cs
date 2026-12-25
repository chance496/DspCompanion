using System;

namespace DspLayoutPlanner
{
    internal static class ExpeditionSimulation
    {
        internal static bool NeedsBulkFreight(long required, long carryingCapacity)
        {
            return carryingCapacity > 0 && required > carryingCapacity && required - carryingCapacity > carryingCapacity;
        }

        internal static double MiningMinutes(int framesPerItem, long count, double nativeSpeed)
        {
            if (count <= 0)
                return 0;
            int progress = (int)(Math.Max(0, nativeSpeed) * 10000 + 0.49);
            return progress > 0 ? (double)framesPerItem * count * 10000 / (progress * 3600.0) : double.PositiveInfinity;
        }

        internal static double ApproachSpeed(double altitude, double cruise, double deceleration)
        {
            const double landing = 22;
            return Math.Min(cruise, Math.Sqrt(landing * landing + 2 * deceleration * Math.Max(0, altitude - 32)));
        }

        internal static double CruiseFromEnergy(double energy, double reserve, double energyPerDelta, double limit)
        {
            if (energy <= reserve || energyPerDelta <= 0)
                return 0;
            // An outbound and a return leg each require acceleration and braking.
            return Math.Min(limit, (energy - reserve) / (4 * energyPerDelta));
        }

        // The native solid-world probes at 24 kJ/(m/s) and 500 kW walking
        // recorded 129.8–165.4 MJ in Fly across both legs on the home seed.
        // The 86 MJ Fly and 800 m/s steering allowances are per leg. Orbit,
        // gravity and landing geometry vary; a separate core reserve stays aboard.
        internal static double SolidLegOverhead(double thrustCost, double walkingWatts, double consumption)
        {
            double fly = 86000000 * Math.Max(thrustCost / 24000, walkingWatts / 500000);
            return consumption * (fly + 800 * 3 * thrustCost);
        }

        internal static double SolidCruise(double energy, double work, double leg, double perDelta,
            double takeoff, double groundReserve, double limit)
        {
            if (perDelta <= 0) return 0;
            // On the second launch the native lift controller requires 85% core
            // charge. At home retain usable power for the next terrestrial job.
            double relaunch = (energy - leg - work - takeoff) / (2 * perDelta);
            double returned = (energy - 2 * leg - work - groundReserve) / (4 * perDelta);
            return Math.Max(0, Math.Min(limit, Math.Min(relaunch, returned)));
        }

        internal static double SolidTripEnergy(double speed, double work, double leg, double perDelta,
            double takeoff, double groundReserve)
        {
            double outbound = leg + 2 * perDelta * speed;
            return outbound + work + Math.Max(takeoff, outbound + groundReserve);
        }

        internal static double TransitSeconds(double distance, double cruise, double acceleration)
        {
            if (distance < 0 || cruise <= 0 || acceleration <= 0)
                return double.PositiveInfinity;
            if (distance <= cruise * cruise / acceleration)
                return 2 * Math.Sqrt(distance / acceleration);
            return distance / cruise + cruise / acceleration;
        }

        internal static double InterceptSeconds(Func<double, double> distanceAt, double cruise, double acceleration)
        {
            double lower = 0;
            double upper = TransitSeconds(distanceAt(0), cruise, acceleration);
            for (int i = 0; i < 10 && TransitSeconds(distanceAt(upper), cruise, acceleration) > upper; i++)
            {
                lower = upper;
                upper *= 1.5;
            }
            for (int i = 0; i < 12; i++)
            {
                double middle = (lower + upper) * 0.5;
                if (TransitSeconds(distanceAt(middle), cruise, acceleration) <= middle)
                    upper = middle;
                else
                    lower = middle;
            }
            return upper;
        }

        internal static double ThrustStep(double required, double gameLimit, double acceleration)
        {
            return Math.Min(required, Math.Min(gameLimit, acceleration / 60));
        }

        internal static bool Obstructs(double forward, double length, double distanceSquared, double radius)
        {
            double onSegment = Math.Max(0, Math.Min(length, forward));
            return distanceSquared + onSegment * (onSegment - 2 * forward) < radius * radius;
        }

        internal static int RequiredItems(int inventory, int stillNeeded)
        {
            return checked(Math.Max(0, inventory) + Math.Max(0, stillNeeded));
        }

        internal static bool BoundedSupply(long requested, long stock, long storage)
        {
            return requested > 0 && requested <= stock && requested <= storage;
        }

        internal static int DepotBatch(long required, long storage, long carrying, int inputPerCycle)
        {
            long batch = Math.Min(required, Math.Min(storage, Math.Min(carrying, int.MaxValue)));
            return inputPerCycle > 0 && batch >= inputPerCycle ? (int)batch : 0;
        }

        internal static int ProcurementBatch(int immediate, long outstanding, int held, int room)
        {
            if (room <= 0)
                return immediate;
            return (int)Math.Min(room, Math.Max(immediate, outstanding - Math.Max(held, 0)));
        }
    }
}
