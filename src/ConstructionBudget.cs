using System;
using System.Collections.Generic;
using System.Linq;

namespace DspLayoutPlanner
{
    internal sealed class ConstructionBudget
    {
        private readonly Player player;
        private readonly SurfaceSupply feed;
        private readonly FabricationPlan fabrication;
        private readonly Dictionary<int, double> rates = new Dictionary<int, double>();
        private readonly Dictionary<int, double> cycleRates = new Dictionary<int, double>();

        internal ConstructionBudget(Player player, SurfaceSupply feed)
        {
            this.player = player;
            this.feed = feed;
            var stock = new Dictionary<int, int>();
            var choices = new Dictionary<int, FabricationPlan.Recipe[]>();
            fabrication = new FabricationPlan(id =>
            {
                int held;
                if (!stock.TryGetValue(id, out held)) stock[id] = held = (int)Math.Min(int.MaxValue,
                    (long)player.package.GetItemCount(id) + MallStock.CollectableCount(player.factory, id));
                return held;
            }, id =>
            {
                FabricationPlan.Recipe[] options;
                if (!choices.TryGetValue(id, out options))
                    choices[id] = options = AutoBuilder.FabricationRecipes(GameMain.history, id, true).ToArray();
                return options;
            }, id => Refill(id) > 0 || feed.OutletCapacity(id) > 0, true);
        }

        private double Refill(int item)
        {
            double rate;
            if (!rates.TryGetValue(item, out rate))
                rates[item] = rate = MallStock.Reserves(player.factory).Where(b => b.Item == item)
                    .Sum(b => b.SpareExport(FactoryStock.RefillRate(player.factory, b.Entity)));
            return rate;
        }

        internal double Minutes(Dictionary<int, int> bill)
        {
            bool covered;
            return Estimate(bill, out covered);
        }

        internal double Estimate(Dictionary<int, int> bill, out bool covered)
        {
            double crafting,waiting;
            return Estimate(bill,out covered,out crafting,out waiting);
        }
        private double Estimate(Dictionary<int,int> bill,out bool covered,out double crafting,out double waiting)
        {
            covered=true;
            crafting=waiting=0;
            foreach (var step in fabrication.Build(bill))
            {
                if (step.Recipe != null)
                {
                    double cycles;
                    if (!cycleRates.TryGetValue(step.Recipe.Id, out cycles))
                    {
                        var recipe = LDB.recipes.Select(step.Recipe.Id);
                        cycles = step.Recipe.Handcraft ? 3600 * Math.Max(0.01, player.mecha.replicateSpeed) / recipe.TimeSpend :
                            LDB.items.dataArray.Where(p => p != null && p.prefabDesc != null && GameMain.history.ItemUnlocked(p.ID) &&
                                LayoutPlanner.Supports(p, recipe)).Select(p => LayoutPlanner.CyclesPerMinute(p, recipe)).DefaultIfEmpty(0).Max();
                        cycleRates.Add(step.Recipe.Id, cycles);
                    }
                    if (cycles <= 0) { covered = false; return double.PositiveInfinity; }
                    crafting += step.Batches / cycles;
                }
                else
                {
                    double supply = Refill(step.Item);
                    if (supply <= 0) supply = Math.Max(feed.OutletCapacity(step.Item), feed.RawCapacity(step.Item, step.Units));
                    if (supply > 0) waiting = Math.Max(waiting, step.Units / supply);
                    else covered = false;
                }
            }
            return Math.Max(waiting, crafting) + PlacementMinutes(bill.Values.Sum());
        }

        internal bool TryActorQuote(Dictionary<int,int> bill, BuildPreview[][] steps, UnityEngine.Vector3 stand,
            double pickupSeconds, out long ticks)
        {
            ticks=long.MaxValue;
            bool covered;
            double crafting,waiting,walk,drone;
            double estimate=Estimate(bill,out covered,out crafting,out waiting);
            if (!covered || !(estimate>=0) || double.IsInfinity(estimate) || player.mecha.constructionModule==null ||
                !ConstructionWorksite.TryRoute(player,steps,stand,out walk,out drone)) return false;
            // Price one physical pickup per source. Equipment can be collected while the last craft runs.
            foreach (var part in bill)
            {
                int need=part.Value-player.package.GetItemCount(part.Key);
                if (need<=0) continue;
                foreach (var box in MallStock.OwnedReserves(player.factory,part.Key))
                {
                    int take=Math.Min(need,MallStock.LivePickupCount(player.factory,box));
                    if (take<=0) continue;
                    var pos=player.factory.entityPool[box.Entity].pos;
                    if ((pos-player.position).sqrMagnitude>64)
                    {
                        UnityEngine.Vector3 point; float length;
                        if (!SurfaceGround.TryApproach(player.planetData,player.position,pos,5,out point,out length)) return false;
                        pickupSeconds+=2*length/player.mecha.walkSpeed;
                    }
                    need-=take;
                    if (need<=0) break;
                }
            }
            // Dependency waits precede crafts. No parallelism is assumed for an unproved recipe chain.
            ticks=PhaseADecisions.ActorTicks(steps.Sum(s=>s.Length),walk,drone,60*(crafting+waiting),pickupSeconds);
            return ticks!=long.MaxValue;
        }

        internal static double PlacementMinutes(int objects)
        {
            return objects * 6.0 / 3600;
        }

        internal static void Add(Dictionary<int, int> bill, ItemProto item, int count)
        {
            if (item == null || count <= 0) return;
            int current;
            bill.TryGetValue(item.ID, out current);
            bill[item.ID] = checked(current + count);
        }
    }
}
