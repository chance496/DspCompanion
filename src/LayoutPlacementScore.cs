using System;

namespace DspLayoutPlanner
{
    internal struct LayoutPlacementScore : IComparable<LayoutPlacementScore>
    {
        internal readonly int MissingInputs, RecurringTransfers, Objects, PowerCost, DistantInputs, ConnectingBelts;
        internal readonly float Walk;
        internal readonly double SetupMinutes;

        internal LayoutPlacementScore(int missingInputs, int recurringTransfers, int objects, int powerCost, float walk,
            int distantInputs = 0, int connectingBelts = 0, double setupMinutes = 0)
        {
            MissingInputs = missingInputs;
            RecurringTransfers = recurringTransfers;
            Objects = objects;
            PowerCost = powerCost;
            Walk = walk;
            DistantInputs = distantInputs;
            ConnectingBelts = connectingBelts;
            SetupMinutes = setupMinutes;
        }

        // One upstream pickup adds one avoidable transfer, even when the lot
        // fits in a single trip. Keep ties for the setup and distance comparison.
        internal static bool MayAddRelay(int avoidable,int maximum)
        {
            return avoidable < maximum;
        }

        internal bool ImprovesSupply(int missing, int recurring)
        {
            return missing == 0 && (MissingInputs > 0 || recurring < RecurringTransfers);
        }

        // Spend a bounded part of the estimated setup time improving a feasible
        // one-off order. A relay gets extra attempts to find a direct conveyor.
        internal static bool CanSettle(bool continuous,long quantity,bool requireInputs,bool unlimitedRelay)
        {
            return !continuous && quantity>0 && requireInputs && !unlimitedRelay;
        }

        internal bool Settled(int connections,int unchangedSites,long unchangedTicks,bool boundedTransfers=false)
        {
            if(MissingInputs!=0 || !boundedTransfers && (DistantInputs!=0 || RecurringTransfers>1) ||
                (double.IsNaN(SetupMinutes) || double.IsInfinity(SetupMinutes)) || connections<1 || unchangedSites<4) return false;
            if(DistantInputs!=0 || RecurringTransfers>1)
                return unchangedSites>=16 && unchangedTicks>=Math.Min(1800,600*(1+RecurringTransfers+DistantInputs));
            int weight=1+RecurringTransfers;
            double budget=Math.Min(900,Math.Max(300,SetupMinutes*360));
            return unchangedTicks>=weight*budget ||
                connections>=2*weight && unchangedSites>=48*weight;
        }

        public int CompareTo(LayoutPlacementScore other)
        {
            int result = MissingInputs.CompareTo(other.MissingInputs);
            if (result == 0)
                result = RecurringTransfers.CompareTo(other.RecurringTransfers);
            if (result == 0)
                result = DistantInputs.CompareTo(other.DistantInputs);
            if (result == 0)
                result = SetupMinutes.CompareTo(other.SetupMinutes);
            if (result == 0)
                result = ((long)Objects + ConnectingBelts).CompareTo((long)other.Objects + other.ConnectingBelts);
            if (result == 0)
                result = PowerCost.CompareTo(other.PowerCost);
            return result != 0 ? result : Walk.CompareTo(other.Walk);
        }
    }
}
