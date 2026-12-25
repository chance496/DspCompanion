using System;
using System.Collections.Generic;
using System.Linq;

namespace DspLayoutPlanner
{
    // Small aggregate model compiled with the companion. It never grants
    // materials, capacity, technology, or permission to build on a site.
    internal sealed class FactoryPatterns
    {
        internal sealed class Line
        {
            internal readonly int Recipe, Designs, Row, Separation;

            internal Line(int recipe, int designs, int row, int separated)
            {
                Recipe = recipe;
                Designs = designs;
                Row = row;
                Separation = separated * 5 >= designs * 3 ? 1 : separated * 5 <= designs * 2 ? -1 : 0;
            }
        }

        internal sealed class Link
        {
            internal readonly int From, To, Item, Designs, Direct, Tiles, ProducersPer100;

            internal Link(int from, int to, int item, int designs, int direct, int tiles, int producersPer100)
            {
                From = from;
                To = to;
                Item = item;
                Designs = designs;
                Direct = direct;
                Tiles = tiles;
                ProducersPer100 = producersPer100;
            }
        }

        private readonly Dictionary<int,Line> lines;
        private readonly ILookup<int,Link> inputs;

        internal FactoryPatterns(IEnumerable<Line> layouts, IEnumerable<Link> links)
        {
            lines = layouts.Where(l => l.Designs >= 10).ToDictionary(l => l.Recipe);
            inputs = links.Where(l => l.Designs >= 10).ToLookup(l => l.To);
        }

        internal int Separation(int recipe)
        {
            Line line;
            return lines.TryGetValue(recipe, out line) ? line.Separation : 0;
        }

        internal int SectionSize(int recipe)
        {
            Line line;
            return lines.TryGetValue(recipe, out line) ? line.Row : 0;
        }

        // Try the observed row between a failed target and its usual fallback.
        // One machine always uses its actual unlocked recipe speed.
        internal double RetryRate(int recipe, double failedRate, double one)
        {
            double half = Math.Max(1, failedRate / 2);
            Line line;
            if (one <= 0 || !lines.TryGetValue(recipe, out line)) return half;
            double suggested = line.Row * one;
            return suggested > half && suggested + 0.0001 < failedRate ? suggested : half;
        }

        private Link Input(int from, int to, int item)
        {
            return inputs[to].FirstOrDefault(l => l.From == from && l.Item == item);
        }

        // This fraction suggests a survey point along the two live feeds.
        // A direct sorter contributes zero belt tiles. If both were direct,
        // the ordinary midpoint survey already covers the symmetric case.
        internal double JunctionFraction(int to, int first, int leftItem, int second, int rightItem)
        {
            if (leftItem == rightItem || first <= 0 || second <= 0) return -1;
            var a = Input(first, to, leftItem);
            var b = Input(second, to, rightItem);
            if (a == null || b == null || a.Tiles + b.Tiles <= 0) return -1;
            return (double)a.Tiles / (a.Tiles + b.Tiles);
        }

        // Rank only shortages already found in the current research bill.
        // Count one vote per design, never one vote per repeated machine.
        internal double ShortagePriority(int from, int to, int item, double needed, double available)
        {
            if (needed <= 0 || available >= needed) return 0;
            var link = Input(from, to, item);
            Line consumer;
            if (link == null || !lines.TryGetValue(to, out consumer)) return 0;
            double share = Math.Min(1, (double)link.Designs / consumer.Designs);
            return share * (needed - Math.Max(0, available)) / needed;
        }
    }
}
