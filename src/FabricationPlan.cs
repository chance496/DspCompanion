using System;
using System.Collections.Generic;
using System.Linq;

namespace DspLayoutPlanner
{
    internal sealed class FabricationPlan
    {
        internal sealed class Recipe
        {
            internal int Id, Output, Duration;
            internal bool Handcraft;
            internal int[] Inputs, Counts;
        }

        internal sealed class Work
        {
            internal int Item, Units, Batches;
            internal Recipe Recipe;
        }

        private sealed class State
        {
            internal readonly Dictionary<int, long> Stock;
            internal readonly List<Work> Steps;
            internal long External, Time;
            internal int FactoryJobs;

            internal State()
            {
                Stock = new Dictionary<int, long>();
                Steps = new List<Work>();
            }

            internal State(State other)
            {
                Stock = new Dictionary<int, long>(other.Stock);
                Steps = new List<Work>(other.Steps);
                External = other.External;
                Time = other.Time;
                FactoryJobs = other.FactoryJobs;
            }
        }

        private readonly Func<int, int> inventory;
        private readonly Func<int, Recipe[]> choices;
        private readonly Func<int, bool> existingSupply;
        private readonly Func<int, bool> includeFactoryInputs;

        internal FabricationPlan(Func<int, int> inventory, Func<int, Recipe[]> choices, Func<int, bool> existingSupply,
            bool includeFactoryInputs = false)
            : this(inventory, choices, existingSupply, item => includeFactoryInputs) { }

        internal FabricationPlan(Func<int, int> inventory, Func<int, Recipe[]> choices, Func<int, bool> existingSupply,
            Func<int, bool> includeFactoryInputs)
        {
            this.inventory = inventory;
            this.choices = choices;
            this.existingSupply = existingSupply;
            this.includeFactoryInputs = includeFactoryInputs;
        }

        internal Work[] Build(IEnumerable<KeyValuePair<int, int>> requirements)
        {
            var state = new State();
            var missing = new List<KeyValuePair<int, int>>();
            // Reserve every final deliverable before letting any recipe consume components.
            foreach (KeyValuePair<int, int> requirement in requirements.OrderByDescending(entry => entry.Value).ThenBy(entry => entry.Key))
            {
                if (requirement.Value <= 0)
                    continue;
                int units = Consume(requirement.Key, requirement.Value, state);
                if (units > 0)
                    missing.Add(new KeyValuePair<int, int>(requirement.Key, units));
            }
            foreach (KeyValuePair<int, int> requirement in missing)
                state = Expand(requirement.Key, requirement.Value, state, new HashSet<int>());
            // The same external material may occur under several branches of a construction bill.
            // Group those withdrawals after recipe selection, preserving the first point of use.
            var pickups = new Dictionary<int, Work>();
            var ordered = new List<Work>();
            foreach (var step in state.Steps)
            {
                Work first;
                if (step.Recipe == null && pickups.TryGetValue(step.Item, out first))
                {
                    first.Units = checked(first.Units + step.Units);
                    continue;
                }
                if (step.Recipe == null) pickups.Add(step.Item, step);
                ordered.Add(step);
            }
            return ordered.ToArray();
        }

        // The collector can reorder pickups by proximity. Budget the combined raw
        // load, not just the compact product or the next visit. Preserve already
        // held deliverables and leave the actual order untouched between trips.
        internal Work[] Trip(Dictionary<int,int> bill,Work[] all,Func<Work[],bool> fits)
        {
            if (fits(all)) return all;
            var held = bill.ToDictionary(p=>p.Key,p=>Math.Min(p.Value,Math.Max(0,inventory(p.Key))));
            int high = bill.Max(p=>p.Value-held[p.Key]);
            int low = 0;
            Work[] best = all;
            while (low+1<high)
            {
                int cap = low + (high-low)/2;
                var part = Build(bill.ToDictionary(p=>p.Key,p=>held[p.Key]+Math.Min(cap,p.Value-held[p.Key])));
                if (fits(part)) { low=cap; best=part; }
                else
                {
                    high=cap;
                    // Keep the smallest legal recipe if even that load needs
                    // temporary storage. Never go back to collecting the full lot.
                    if (cap==1) best=part;
                }
            }
            return best;
        }

        private State Expand(int item, int units, State state, HashSet<int> path)
        {
            units = Consume(item, units, state);
            if (units == 0)
                return state;
            if (existingSupply(item) || path.Count >= 24 || !path.Add(item))
                return External(item, units, state);

            State best = null;
            foreach (Recipe recipe in choices(item).Where(recipe => recipe.Output > 0 && !recipe.Inputs.Any(path.Contains)))
            {
                int batches = 1 + (units - 1) / recipe.Output;
                var option = new State(state);
                if (!recipe.Handcraft) option.FactoryJobs++;
                bool quoteInputs = recipe.Handcraft || includeFactoryInputs(item);
                if (quoteInputs)
                    for (int index = 0; index < recipe.Inputs.Length; index++)
                        option = Expand(recipe.Inputs[index], checked(batches * recipe.Counts[index]), option, path);

                // Factory recipes run through their own physical input planner. Credit only the
                // requested stream; incidental outputs stay in the factory until observed.
                int produced = checked(batches * recipe.Output);
                if (quoteInputs)
                    option.Stock[item] += produced - units;
                option.Time += (long)recipe.Duration * batches;
                option.Steps.Add(new Work { Item = item, Units = units, Batches = batches, Recipe = recipe });
                if (best == null || Better(option, best))
                    best = option;
            }
            path.Remove(item);
            return best ?? External(item, units, state);
        }

        private static bool Better(State candidate, State current)
        {
            if (candidate.FactoryJobs != current.FactoryJobs)
                return candidate.FactoryJobs < current.FactoryJobs;
            if (candidate.External != current.External)
                return candidate.External < current.External;
            return candidate.Time < current.Time;
        }

        private static State External(int item, int units, State state)
        {
            state.External += units;
            state.Steps.Add(new Work { Item = item, Units = units });
            return state;
        }

        private int Consume(int item, int count, State state)
        {
            long available;
            if (!state.Stock.TryGetValue(item, out available))
                available = Math.Max(0, inventory(item));
            long used = Math.Min(available, count);
            state.Stock[item] = available - used;
            return count - (int)used;
        }
    }
}
