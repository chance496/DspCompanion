using System;
using System.Collections.Generic;
using System.Linq;

namespace DspLayoutPlanner
{
    internal sealed class SupplyChainPlan
    {
        internal sealed class Recipe
        {
            internal int Id, MachineId, MaximumMachines;
            internal double CyclesPerMinute;
            internal bool Unlocked;
            internal int[] Inputs, InputCounts, Outputs, OutputCounts;
        }

        internal sealed class Order
        {
            internal Recipe Recipe;
            internal int Product, Machines;
            internal double PerMinute;
            internal long Quantity;
            internal Order[] Sources;
            internal int[] PackedInputs;
            internal bool Shared;
            internal readonly Dictionary<int, int> InstalledInputs = new Dictionary<int, int>();
        }

        internal struct Feed
        {
            internal int Entity;
            internal double PerMinute;
        }

        // Filter before visiting the dependency graph. An impossible alternative
        // must not contribute a dependency, cycle or shortage to a sibling.
        internal static bool ReachableIngredients(IEnumerable<int> inputs,Func<int,bool> renewable)
        {
            return inputs.All(i=>i<1011 || i>1016 || renewable(i));
        }
        private sealed class Candidate
        {
            internal Order Order;
            internal int DirectFeed;
            internal double Extraction;
            internal int Machines, Locked;
            internal readonly HashSet<int> ClaimedFeeds = new HashSet<int>();
            internal readonly Dictionary<int, long> Packed = new Dictionary<int, long>();
            internal readonly Dictionary<int, long> Unavailable = new Dictionary<int, long>();
        }

        private readonly ILookup<int, Recipe> recipes;
        private readonly Func<int, long, double> rawCapacity;
        private readonly Func<int, long, double> packedCapacity;
        private readonly Func<int, long> inventory;
        private readonly Func<int, long, double> procurement;
        private readonly bool allowInputLimited;
        private readonly Func<int, Feed[]> installedFeeds;
        private Dictionary<int, Dictionary<int,Func<long>>> diversions;

        // The failing edge belongs to one recipe. A sibling consuming the same
        // material can still keep its existing, independently routable feed.
        internal void RouteThroughDepot(int recipe,int input,Func<long> surplus)
        {
            if(diversions==null) diversions=new Dictionary<int,Dictionary<int,Func<long>>>();
            Dictionary<int,Func<long>> byInput;
            if(!diversions.TryGetValue(recipe,out byInput)) diversions[recipe]=byInput=new Dictionary<int,Func<long>>();
            byInput[input]=surplus;
        }
        internal readonly Dictionary<int, long> MissingQuantities = new Dictionary<int, long>();
        internal readonly Dictionary<int, long> PackedQuantities = new Dictionary<int, long>();

        internal SupplyChainPlan(IEnumerable<Recipe> recipes, Func<int, double> rawCapacity)
            : this(recipes, (item, units) => rawCapacity(item), false) { }

        internal SupplyChainPlan(IEnumerable<Recipe> recipes, Func<int, long, double> rawCapacity, bool allowInputLimited,
            Func<int, long, double> packedCapacity = null, Func<int, long> inventory = null, Func<int, long, double> procurement = null,
            Func<int, Feed[]> installedFeeds = null)
        {
            this.rawCapacity = rawCapacity;
            this.allowInputLimited = allowInputLimited;
            this.installedFeeds = installedFeeds;
            this.packedCapacity = packedCapacity ?? ((item, units) => 0);
            this.inventory = inventory ?? (item => 0);
            this.procurement = procurement ?? ((item, units) => double.PositiveInfinity);
            this.recipes = recipes.SelectMany(recipe => recipe.Outputs.Select(product => new { Product = product, Recipe = recipe }))
                .ToLookup(entry => entry.Product, entry => entry.Recipe);
        }

        internal Order[] Build(int product, int recipeId, double perMinute, out int[] missing, long quantity = 0,
            bool useStockedMachines = false)
        {
            if (perMinute <= 0 || double.IsNaN(perMinute) || double.IsInfinity(perMinute))
                throw new ArgumentOutOfRangeException("perMinute");
            MissingQuantities.Clear();
            PackedQuantities.Clear();
            Candidate result = Plan(product, perMinute, quantity, recipeId, new HashSet<int>(), new Dictionary<int, long>(),
                new HashSet<int>(), useStockedMachines);
            if (result == null)
            {
                missing = new int[0];
                return null;
            }
            foreach (KeyValuePair<int, long> entry in result.Unavailable)
                MissingQuantities.Add(entry.Key, entry.Value);
            foreach (KeyValuePair<int, long> entry in result.Packed)
            {
                PackedQuantities.Add(entry.Key, entry.Value);
                long shortage = Deficit(entry);
                if (shortage > 0)
                    AddDemand(MissingQuantities, entry.Key, shortage);
            }
            bool blocked = Blocked(result) > 0 || result.Order == null;
            missing = blocked ? MissingQuantities.Keys.OrderBy(item => item).ToArray() : new int[0];
            if (blocked)
                return null;
            var orders = new List<Order>();
            Postorder(result.Order, orders);
            return orders.ToArray();
        }

        private sealed class Draw
        {
            internal Order Parent;
            internal double Rate;
            internal long Units;
        }

        // A recurring quote has no carried inputs. Visit each material after
        // its consumers, debit real feeds once, then size one row for the sum
        // of the outstanding draws. Keep Build's independent-lot semantics.
        internal Order[] BuildPooled(int product, int recipe, double rate, out int[] missing, long quantity)
        {
            if (!allowInputLimited || !(rate > 0) || double.IsInfinity(rate))
                throw new ArgumentOutOfRangeException("rate");
            MissingQuantities.Clear();
            PackedQuantities.Clear();
            var order = new List<int>();
            var seen = new HashSet<int>();
            Action<int> visit = null;
            visit = id => {
                if (!seen.Add(id)) return;
                foreach (var r in recipes[id].Where(x => id != product || x.Id == recipe))
                    foreach (int input in r.Inputs) visit(input);
                order.Add(id);
            };
            visit(product);
            order.Reverse();
            var pending = new Dictionary<int,List<Draw>>();
            pending[product] = new List<Draw> { new Draw { Rate=rate, Units=quantity } };
            var claimed = new HashSet<int>();
            var rows = new List<Order>();
            var processed = new HashSet<int>();
            foreach (int id in order)
            {
                processed.Add(id);
                List<Draw> draws;
                if (!pending.TryGetValue(id,out draws)) continue;
                var rest = new List<Draw>();
                foreach (var draw in draws.OrderByDescending(d=>d.Rate))
                {
                    if (draw.Parent!=null)
                    {
                        var feed=installedFeeds==null ? new Feed() : installedFeeds(id)
                            .Where(f=>f.Entity>0 && !claimed.Contains(f.Entity) && f.PerMinute+.0001>=draw.Rate)
                            // The r28 draw is larger and is built later. Give
                            // it the most headroom on a shared gas fleet.
                            .OrderBy(f=>id==1120 || GravityStarter ? -f.PerMinute : f.PerMinute).ThenBy(f=>f.Entity).FirstOrDefault();
                        if (feed.Entity>0)
                        {
                            claimed.Add(feed.Entity);
                            draw.Parent.InstalledInputs.Add(id,feed.Entity);
                            continue;
                        }
                        if (rawCapacity(id,draw.Units)>=draw.Rate) continue;
                    }
                    rest.Add(draw);
                }
                if (rest.Count==0) continue;
                double load=rest.Sum(d=>d.Rate);
                long units=rest.Sum(d=>d.Units);
                // Never select a cyclic by-product or a row that cannot fit
                // its machine and belt limits. Plan prices alternative recipes.
                Candidate best=null;
                foreach (int option in recipes[id].Where(r=>r.Unlocked && (id!=product || r.Id==recipe)
                    && !r.Inputs.Any(processed.Contains)).Select(r=>r.Id).Distinct())
                {
                    // A co-product is usable through a verified outlet. Do
                    // not buy the same refinery again for its second product.
                    if (rows.Any(o=>o.Recipe.Id==option)) continue;
                    var quote=Plan(id,load,units,option,new HashSet<int>(),new Dictionary<int,long>(),claimed,false);
                    if (quote!=null && quote.Order!=null && (best==null || Compare(quote,best,null)<0)) best=quote;
                }
                if (best==null) { MissingQuantities[id]=units; continue; }
                var row=best.Order;
                row.Sources=new Order[0];
                row.InstalledInputs.Clear();
                row.Shared=rest.Count>1;
                rows.Add(row);
                foreach (var draw in rest)
                    if (draw.Parent!=null) draw.Parent.Sources=draw.Parent.Sources.Concat(new[]{row}).ToArray();
                var spec=row.Recipe;
                int output=spec.OutputCounts[Array.IndexOf(spec.Outputs,id)];
                for (int i=0;i<spec.Inputs.Length;i++)
                {
                    int part=spec.Inputs[i];
                    List<Draw> list;
                    if (!pending.TryGetValue(part,out list)) pending[part]=list=new List<Draw>();
                    list.Add(new Draw { Parent=row, Rate=load*spec.InputCounts[i]/output,
                        Units=ProductionSimulation.CoProductForOutput(units,output,spec.InputCounts[i]) });
                }
            }
            missing=MissingQuantities.Keys.OrderBy(i=>i).ToArray();
            if (missing.Length>0 || rows.Count==0) return null;
            rows.Reverse();
            return rows.ToArray();
        }

        // A pooled r65 may exceed every individual Ti port. Retry the
        // two real recipe branches with disjoint feed claims. Never add
        // the rates of disconnected belt ends to fund a single input.
        internal Order[] BuildGravity(int recipe,double rate,out int[] missing,long quantity)
        {
            var pooled=BuildPooled(6005,recipe,rate,out missing,quantity);
            if (pooled!=null || !missing.Contains(1004)) return pooled;
            var shortages=MissingQuantities.ToArray();
            int[] splitMissing;
            var split=Build(6005,recipe,rate,out splitMissing,quantity);
            if (split!=null)
            {
                missing=splitMissing;
                return split;
            }
            MissingQuantities.Clear();
            foreach (var p in shortages) MissingQuantities.Add(p.Key,p.Value);
            PackedQuantities.Clear();
            return null;
        }

        internal Order[] BuildFundedLot(int product, int recipe, double rate, long maximum, out int[] missing,
            bool exactInputs = false)
        {
            var result = Build(product, recipe, rate, out missing, maximum, exactInputs);
            if (result != null || maximum <= 1) return SizeStudyRows(result,exactInputs);
            // Quantities are rounded to whole recipe cycles by Plan, including coproducts.
            // Rebuild the winner so the reservations exposed to the builder match this lot.
            long low = 0, high = maximum;
            while (high - low > 1)
            {
                long count = low + (high - low) / 2;
                if (Build(product, recipe, rate, out missing, count, exactInputs) != null) low = count;
                else high = count;
            }
            return low == 0 ? null : SizeStudyRows(Build(product, recipe, rate, out missing, low, exactInputs),exactInputs);
        }

        internal static int StudyMachineLimit(long quantity, int output, double cyclesPerMinute, int inputs, bool exactInputs = false)
        {
            if (quantity <= 0 || inputs < 2) return int.MaxValue;
            // Parallel sorters can strand the last complementary ingredients in
            // different machines. A fully prepaid lot has no later inflow to
            // resolve that split. Continuous lines retain their normal parallelism.
            if (exactInputs) return 1;
            long cycles = 1 + (quantity - 1) / output;
            // AssemblerComponent.UpdateNeeds accepts at least two cycles of each input,
            // or three seconds of work plus one cycle for fast recipes. Two assemblers can
            // otherwise reserve opposite ingredients and never finish even the first cycle.
            double buffer = Math.Max(2, Math.Floor(cyclesPerMinute / 20) + 1);
            return (int)Math.Max(1, Math.Min(int.MaxValue, Math.Floor(cycles / buffer)));
        }

        // A short installation can start on one three-input line before a second
        // machine could repay its extra belt runs. This never sizes campaign demand.
        internal static int SizeInstallation(Order[] orders)
        {
            double scale = 1;
            int limiting = 0;
            foreach (var order in orders)
            {
                var recipe = order.Recipe;
                if (order.Quantity <= 0 || order.Machines < 2 || recipe.Inputs.Length < 3) continue;
                int output = recipe.OutputCounts[Array.IndexOf(recipe.Outputs, order.Product)];
                double one = recipe.CyclesPerMinute * output;
                if (one <= 0 || order.Quantity > one / 2 || one >= scale * order.PerMinute) continue;
                scale = one / order.PerMinute;
                limiting = order.Product;
            }
            ScaleRates(orders, scale);
            return limiting;
        }

        private Order[] SizeStudyRows(Order[] orders, bool exactInputs)
        {
            if (orders == null) return null;
            double scale = 1;
            foreach (var order in orders)
            {
                var recipe = order.Recipe;
                int output = recipe.OutputCounts[Array.IndexOf(recipe.Outputs, order.Product)];
                int machines = StudyMachineLimit(order.Quantity, output, recipe.CyclesPerMinute, recipe.Inputs.Length,exactInputs);
                // A prepaid lot can accept a lower rate to avoid a whole new equipment chain.
                long ready = exactInputs && recipe.MachineId > 0 ? inventory(recipe.MachineId) : 0;
                if (ready > 0) machines = (int)Math.Min(machines, ready);
                scale = Math.Min(scale, machines * recipe.CyclesPerMinute * output / order.PerMinute);
            }
            ScaleRates(orders, scale);
            return orders;
        }

        private static void ScaleRates(Order[] orders, double scale)
        {
            if (scale >= 1) return;
            foreach (var order in orders)
            {
                order.PerMinute *= scale;
                order.Machines = (int)RequiredMachines(order.Recipe, order.Product, order.PerMinute);
            }
        }

        // The first full Yellow order can pay the next Purple inlet up
        // front. Size r23 and its upstreams together, never just the box.
        internal bool GravityStarter;
        internal double PlasticDistrict;
        internal static double ChemistryRate(double yellow,double purple)
        {
            return 2*Math.Max(0,yellow)+Math.Max(0,purple);
        }

        private Candidate Plan(int product, double requested, long quantity, int fixedRecipe, HashSet<int> active,
            Dictionary<int, long> reserved, HashSet<int> claimed, bool useStockedMachines)
        {
            if (fixedRecipe==0 && product==1115 && requested>0 && PlasticDistrict>requested)
            {
                quantity=(long)Math.Ceiling(quantity*PlasticDistrict/requested);
                requested=PlasticDistrict;
            }
            if (fixedRecipe == 0 && installedFeeds != null)
            {
                // A box socket or open belt can be committed to one inlet. Leave the larger
                // independent line available for a sibling that needs more throughput.
                var feed = installedFeeds(product).Where(f => f.PerMinute + 0.0001 >= requested && !claimed.Contains(f.Entity))
                    .OrderBy(f => f.PerMinute).ThenBy(f => f.Entity).FirstOrDefault();
                if (feed.Entity > 0)
                {
                    var existing = new Candidate { DirectFeed = feed.Entity };
                    existing.ClaimedFeeds.Add(feed.Entity);
                    return existing;
                }
            }
            double raw = fixedRecipe == 0 ? rawCapacity(product, quantity) : 0;
            if (raw >= requested)
                return new Candidate { Extraction = requested / raw };
            if (!active.Add(product))
                return null;

            Candidate best = null;
            if (fixedRecipe == 0 && quantity > 0 && packedCapacity(product, quantity) >= requested)
            {
                best = new Candidate();
                best.Packed.Add(product, quantity);
                if (Deficit(new KeyValuePair<int, long>(product, quantity), reserved) == 0)
                {
                    active.Remove(product);
                    return best;
                }
            }
            IEnumerable<Recipe> options = recipes[product].Where(value => fixedRecipe == 0 || value.Id == fixedRecipe);
            if (allowInputLimited)
            {
                // Unused machine capacity does not change input demand. Compare equipment
                // versions here so all of them do not repeat the same dependency search.
                options = options.Where(recipe => RequiredMachines(recipe, product, requested) <= recipe.MaximumMachines)
                    .GroupBy(recipe => recipe.Id).Select(group => group.OrderByDescending(recipe => recipe.Unlocked)
                        .ThenByDescending(recipe => useStockedMachines && recipe.MachineId > 0 && inventory(recipe.MachineId) > 0)
                        .ThenBy(recipe => RequiredMachines(recipe, product, requested)).First());
            }
            foreach (Recipe recipe in options)
            {
                int result = Array.IndexOf(recipe.Outputs, product);
                double count = RequiredMachines(recipe, product, requested);
                if (count > recipe.MaximumMachines)
                    continue;

                int machines = Math.Max(1, (int)count);
                double production = allowInputLimited ? requested : recipe.OutputCounts[result] * recipe.CyclesPerMinute * machines;
                var candidate = new Candidate { Machines = machines, Locked = recipe.Unlocked ? 0 : 1 };
                var sources = new List<Order>();
                var packed = new List<int>();
                var staging = new Dictionary<int, long>(reserved);
                var allocated = new HashSet<int>(claimed);
                var directInputs = new Dictionary<int, int>();
                for (int i = 0; i < recipe.Inputs.Length; i++)
                {
                    double amount = production * recipe.InputCounts[i] / recipe.OutputCounts[result];
                    long units = ProductionSimulation.CoProductForOutput(quantity, recipe.OutputCounts[result], recipe.InputCounts[i]);
                    Candidate source;
                    int divertedInput=recipe.Inputs[i];
                    Dictionary<int,Func<long>> byInput;
                    Func<long> depotSurplus;
                    if(diversions!=null && diversions.TryGetValue(recipe.Id,out byInput) &&
                        byInput.TryGetValue(divertedInput,out depotSurplus))
                    {
                        long prior;
                        staging.TryGetValue(divertedInput,out prior);
                        if(units<=0 || depotSurplus()-prior<units || packedCapacity(divertedInput,units)<amount)
                        {
                            candidate=null;
                            break;
                        }
                        source=new Candidate();
                        source.Packed.Add(divertedInput,units);
                    }
                    else source=Plan(recipe.Inputs[i],amount,units,0,active,staging,allocated,useStockedMachines);
                    if (source == null)
                    {
                        candidate = null;
                        break;
                    }
                    if (source.Order != null)
                        sources.Add(source.Order);
                    else if (source.DirectFeed > 0)
                        directInputs[recipe.Inputs[i]] = source.DirectFeed;
                    else if (source.Packed.ContainsKey(recipe.Inputs[i]))
                        packed.Add(recipe.Inputs[i]);
                    Merge(candidate.Packed, source.Packed);
                    Merge(staging, source.Packed);
                    allocated.UnionWith(source.ClaimedFeeds);
                    candidate.ClaimedFeeds.UnionWith(source.ClaimedFeeds);
                    Merge(candidate.Unavailable, source.Unavailable);
                    candidate.Extraction += source.Extraction;
                    candidate.Machines += source.Machines;
                    candidate.Locked += source.Locked;
                }
                if (candidate == null)
                    continue;
                candidate.Order = new Order
                {
                    Recipe = recipe, Product = product, Machines = machines, PerMinute = production, Quantity = quantity,
                    Sources = sources.ToArray(), PackedInputs = packed.ToArray()
                };
                foreach (var input in directInputs) candidate.Order.InstalledInputs.Add(input.Key, input.Value);
                if (best == null || Compare(candidate, best, reserved) < 0)
                    best = candidate;
            }
            active.Remove(product);
            if (best == null && fixedRecipe == 0)
            {
                best = new Candidate();
                best.Unavailable.Add(product, quantity);
            }
            return best;
        }

        private static double RequiredMachines(Recipe recipe, int product, double requested)
        {
            double capacity = recipe.OutputCounts[Array.IndexOf(recipe.Outputs, product)] * recipe.CyclesPerMinute;
            return capacity <= 0 ? double.PositiveInfinity : Math.Ceiling(requested / capacity - 0.0000001);
        }

        private int Compare(Candidate a, Candidate b, Dictionary<int, long> reserved)
        {
            int comparison = Blocked(a, reserved).CompareTo(Blocked(b, reserved));
            if (comparison == 0)
                comparison = TransportTime(a, reserved).CompareTo(TransportTime(b, reserved));
            if (comparison == 0)
                comparison = a.Unavailable.Values.Sum().CompareTo(b.Unavailable.Values.Sum());
            if (comparison == 0)
                comparison = a.Extraction.CompareTo(b.Extraction);
            if (comparison == 0)
                comparison = a.Machines.CompareTo(b.Machines);
            if (comparison == 0)
                comparison = a.Locked.CompareTo(b.Locked);
            if (comparison == 0)
                comparison = (a.Order == null ? 0 : a.Order.Recipe.Id).CompareTo(b.Order == null ? 0 : b.Order.Recipe.Id);
            return comparison;
        }

        private int Blocked(Candidate candidate, Dictionary<int, long> reserved = null)
        {
            return candidate.Unavailable.Count + candidate.Packed.Count(entry =>
            {
                long shortage = Deficit(entry, reserved);
                return shortage > 0 && double.IsPositiveInfinity(procurement(entry.Key, shortage));
            });
        }

        private double TransportTime(Candidate candidate, Dictionary<int, long> reserved)
        {
            return candidate.Packed.Sum(entry =>
            {
                long shortage = Deficit(entry, reserved);
                if (shortage <= 0)
                    return 0;
                double cost = procurement(entry.Key, shortage);
                long prior = Deficit(new KeyValuePair<int, long>(entry.Key, 0), reserved);
                double reservedCost = prior > 0 ? procurement(entry.Key, prior) : 0;
                return double.IsInfinity(reservedCost) ? cost : Math.Max(0, cost - reservedCost);
            });
        }

        private long Deficit(KeyValuePair<int, long> entry, Dictionary<int, long> reserved = null)
        {
            long prior = 0;
            if (reserved != null)
                reserved.TryGetValue(entry.Key, out prior);
            return Math.Max(0, checked(entry.Value + prior) - Math.Max(0, inventory(entry.Key)));
        }

        private static void Merge(Dictionary<int, long> target, Dictionary<int, long> source)
        {
            foreach (KeyValuePair<int, long> entry in source)
                AddDemand(target, entry.Key, entry.Value);
        }

        private static void AddDemand(Dictionary<int, long> target, int item, long units)
        {
            long previous;
            target.TryGetValue(item, out previous);
            target[item] = checked(previous + units);
        }

        private static void Postorder(Order order, List<Order> orders)
        {
            if (order == null)
                return;
            foreach (Order source in order.Sources)
                Postorder(source, orders);
            orders.Add(order);
        }
    }
}
