using System;
using System.Collections.Generic;
using System.Linq;

namespace DspLayoutPlanner
{
    // A lane represents a single, unbranched belt, ordered from its head to its tail.
    internal sealed class FactoryThroughput
    {
        internal sealed class Lane
        {
            internal int Item;
            internal bool Unknown;
            internal readonly List<Port> Ports = new List<Port>();
            internal double Capacity = double.PositiveInfinity;
            internal double Remainder;
            internal bool VeinSource;
            internal int State;

            // A dedicated, closed branch eventually backs up at the last
            // machine. Its sustained draw is bounded by the input recipes,
            // even when the sorter could fill the belt much faster.
            internal double RecipeDraw(int item, double maximum)
            {
                if (Unknown || Item != item || maximum <= 0 || double.IsInfinity(maximum)) return maximum;
                double total=0;
                int sources=0;
                foreach (var port in Ports)
                {
                    if (!port.Take) { if (++sources>1) return maximum; continue; }
                    // A filtered generator consumes at most its full-load heat input.
                    // Keep unknown, shared or redirected destinations conservative.
                    if (port.Fuel && port.Filter==item && port.MaxDraw>0 && !double.IsInfinity(port.MaxDraw))
                    {
                        total+=port.MaxDraw;
                        continue;
                    }
                    var machine=port.Machine;
                    if (machine==null || port.Filter!=item || !(machine.MaxCycles>0) ||
                        double.IsInfinity(machine.MaxCycles)) return maximum;
                    int input=Array.IndexOf(machine.Inputs,item);
                    if (input<0 || Array.LastIndexOf(machine.Inputs,item)!=input) return maximum;
                    total+=machine.MaxCycles*machine.Counts[input];
                }
                return sources==1 && total>0 ? Math.Min(total,maximum) : maximum;
            }

            internal void Declare(int item)
            {
                if (item <= 0 || Item != 0 && Item != item) Unknown = true;
                else Item = item;
            }
        }

        internal sealed class Machine
        {
            internal int Product, Yield, Entity;
            internal int[] Inputs, Counts;
            internal double Cycles, MaxCycles;
            internal double CompetingDraw;
            internal readonly List<Port> Feeders;
            internal Lane Destination;
            internal bool Diverted;

            internal Machine(List<Port> feeders = null) { Feeders = feeders ?? new List<Port>(); }
        }

        internal sealed class Port
        {
            internal Lane Lane;
            internal Machine Machine;
            internal int Index, Filter, Picker;
            internal bool Take, Fuel;
            internal double Rate, Allocated, MaxDraw;
        }

        internal static void Deposit(Lane lane, int index, int item, double rate, Machine machine = null)
        {
            lane.Declare(item);
            if (machine != null)
            {
                if (machine.Destination != null && machine.Destination != lane) machine.Diverted = true;
                machine.Destination = lane;
            }
            lane.Ports.Add(new Port { Lane = lane, Machine = machine, Index = index, Rate = rate });
        }

        internal static Port Pickup(Lane lane, int index, int filter, double rate, Machine machine, double maxDraw = double.PositiveInfinity)
        {
            var port = new Port { Lane = lane, Machine = machine, Index = index, Filter = filter, Take = true, Rate = rate, MaxDraw = maxDraw };
            lane.Ports.Add(port);
            if (machine != null) machine.Feeders.Add(port);
            return port;
        }

        internal static Port FuelPickup(Lane lane, int index, int item, double rate, double maximum)
        {
            var port=Pickup(lane,index,item,rate,null,maximum);
            port.Fuel=true;
            return port;
        }

        internal static double Resolve(Lane lane, int depth = 0)
        {
            if (lane.Unknown || lane.Item <= 0 || depth > 96) return 0;
            if (lane.State == 2) return lane.Remainder;
            if (lane.State == 1) { lane.Unknown = true; return 0; }
            lane.State = 1;
            var undistributed = new Dictionary<Machine, double>();
            double flow = 0;
            foreach (var tile in lane.Ports.OrderBy(p => p.Index).GroupBy(p => p.Index))
            {
                // A sorter on the same tile as another picker or source has no guaranteed ordering.
                // Reserve its possible draw but do not promise that share to a downstream recipe.
                bool contested = tile.Count() > 1;
                foreach (var p in tile.Where(p => !p.Take))
                {
                    double inbound = p.Rate;
                    if (p.Machine != null)
                    {
                        double stock;
                        if (!undistributed.TryGetValue(p.Machine, out stock)) stock = Produced(p.Machine, depth);
                        inbound = Math.Min(inbound, stock);
                        undistributed[p.Machine] = stock - inbound;
                    }
                    flow = Math.Min(lane.Capacity, flow + inbound);
                }
                foreach (var p in tile.Where(p => p.Take && (p.Filter == 0 || p.Filter == lane.Item)))
                {
                    if (p.Rate <= 0) continue;
                    if (p.Machine == null)
                    {
                        // Reserve fuel at full load. Unmodelled consumers may draw everything.
                        p.Allocated = contested ? 0 : Math.Min(Math.Min(flow, p.Rate), p.MaxDraw);
                        flow -= Math.Min(flow, p.MaxDraw);
                        continue;
                    }
                    int input = Array.IndexOf(p.Machine.Inputs, lane.Item);
                    if (input < 0) continue;
                    p.Allocated = contested ? 0 : Math.Min(flow, p.Rate);
                    flow -= Math.Min(Math.Min(flow, p.MaxDraw), p.Machine.MaxCycles * p.Machine.Counts[input]);
                }
            }
            lane.State = 2;
            lane.Remainder = lane.Unknown ? 0 : flow;
            return lane.Remainder;
        }

        private static double Produced(Machine machine, int depth)
        {
            if (machine.Diverted) return 0;
            double cycles = machine.Cycles;
            for (int i = 0; i < machine.Inputs.Length && cycles > 0; i++)
            {
                double delivered = 0;
                foreach (var feeder in machine.Feeders)
                {
                    if (feeder.Lane.Item != machine.Inputs[i]) continue;
                    Resolve(feeder.Lane, depth + 1);
                    if (!feeder.Lane.Unknown && feeder.Lane.State == 2) delivered += feeder.Allocated;
                }
                cycles = Math.Min(cycles, delivered / machine.Counts[i]);
            }
            return Math.Max(0, cycles * machine.Yield - machine.CompetingDraw);
        }
    }
}
