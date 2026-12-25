using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEngine;

namespace DspLayoutPlanner
{
    internal sealed partial class LayoutPlanner
    {
        private const int PracticalBlueprintLimit = 1800;
        internal const int ConstructionObjectLimit = 320;
        private const int ConstructionRowWidth = 36;
        private const double Epsilon = 0.0001;
        internal const int SurfaceLayers = (1 << (int)Layer.Terrain) | (1 << (int)Layer.Water) | (1 << (int)Layer.Platform);

        private readonly ItemProto[] machines;
        private readonly ItemProto[] belts;
        private readonly ItemProto[] sorters;
        private readonly int buildingLimit;
        private readonly GameHistoryData history;
        private readonly bool oneOutlet;
        internal bool FiniteInputs { get; set; }
        internal bool MixedInputs { get; set; }
        internal int StudyMachineLimit { get; set; }
        private HashSet<int> stockedSorters;

        internal void CheckStudySorters(Func<int, bool> inStock)
        {
            stockedSorters = new HashSet<int>(sorters.Select(item => item.ID).Where(inStock));
        }
        internal double SimulatedRate { get; private set; }
        internal bool UsePatterns = true;
        internal bool UseFactoryPatterns = true;
        private readonly Func<PlanetData, Vector3, bool> dry;
        private readonly Dictionary<Vector3, Site> sites = new Dictionary<Vector3, Site>();
        private ObstacleRows obstacles;
        private readonly Dictionary<Tuple<int, int, int, int, int, int, Tuple<int, int, bool, int>>, double> flows =
            new Dictionary<Tuple<int, int, int, int, int, int, Tuple<int, int, bool, int>>, double>();

        internal LayoutPlanner(GameHistoryData history, int machineId = 0, bool oneOutlet = false, Func<PlanetData, Vector3, bool> dry = null)
        {
            this.history = history;
            this.oneOutlet = oneOutlet;
            this.dry = dry ?? ((planet, point) => { Vector3 ground; return SurfaceGround.TryDry(planet, point, out ground); });
            ItemProto[] available = LDB.items.dataArray.Where(item => item != null && item.prefabDesc != null &&
                history.ItemUnlocked(item.ID)).ToArray();
            machines = available.Where(item => (item.prefabDesc.isAssembler || item.prefabDesc.isLab) &&
                (machineId == 0 || item.ID == machineId)).ToArray();
            belts = available.Where(item => item.prefabDesc.isBelt && item.prefabDesc.beltSpeed > 0)
                .OrderBy(item => item.prefabDesc.beltSpeed).ToArray();
            sorters = available.Where(item => item.prefabDesc.isInserter && item.prefabDesc.inserterSTT > 0)
                .OrderBy(item => item.prefabDesc.inserterGrade).ToArray();
            buildingLimit = Math.Min(history.blueprintLimit, PracticalBlueprintLimit);
        }

        internal RecipeProto[] GetRecipes(GameHistoryData history)
        {
            return LDB.recipes.dataArray.Where(recipe => recipe != null && history.RecipeUnlocked(recipe.ID) &&
                HasMaterialStreams(recipe) && machines.Any(machine => Supports(machine, recipe)))
                .OrderBy(recipe => recipe.name, StringComparer.CurrentCulture).ToArray();
        }

        internal BlueprintData Create(RecipeProto recipe, int productId, double target, PlanetData planet,
            Vector3 pickedPoint, out string summary, bool ordinaryConstruction = false, int quarterTurns = 0)
        {
            selected = null;
            int limit = ordinaryConstruction ? ConstructionObjectLimit : buildingLimit;
            int maxWidth = ordinaryConstruction ? ConstructionRowWidth : 96;
            int maxHeight = ordinaryConstruction ? 24 : 72;
            if (limit == 0)
                throw new InvalidOperationException("청사진 기술을 먼저 연구하세요.");
            if (belts.Length == 0 || sorters.Length == 0)
                throw new InvalidOperationException("컨베이어 벨트와 분류기를 먼저 해금하세요.");

            int productIndex = Array.IndexOf(recipe.Results, productId);
            if (productIndex < 0 || double.IsNaN(target) || double.IsInfinity(target) || target <= 0)
                throw new ArgumentException("생산품과 분당 목표량을 확인하세요.");

            if (obstacles == null || !obstacles.Matches(planet))
            {
                obstacles = new ObstacleRows(planet);
                sites.Clear();
            }
            Site site;
            if (!sites.TryGetValue(pickedPoint, out site))
                sites.Add(pickedPoint, site = new Site(planet, pickedPoint, dry, obstacles));
            bool swapped = (quarterTurns & 1) != 0;
            Func<Candidate, int> penalty = option => swapped ? site.Penalty(option.Height, option.Width) : site.Penalty(option.Width, option.Height);
            var candidates = new List<Candidate>();
            foreach (ItemProto machine in machines.Where(item => Supports(item, recipe)))
            {
                double cycles = CyclesPerMinute(machine, recipe);
                double needed = Math.Ceiling(target / (cycles * recipe.ResultCounts[productIndex]) - Epsilon);
                double requiredDuty = Math.Min(1.0, target / (cycles * recipe.ResultCounts[productIndex]));
                if (needed > limit)
                    continue;

                var streams = recipe.Items.Select((id, i) => new Stream(id, recipe.ItemCounts[i] * cycles, true))
                    .Concat(recipe.Results.Select((id, i) => new Stream(id, recipe.ResultCounts[i] * cycles, false)))
                    .OrderByDescending(stream => stream.PerMinute).ToArray();
                if(MixedInputs)
                    streams=new[]{new Stream(recipe.Items[0],recipe.ItemCounts.Sum()*cycles,true),
                        new Stream(productId,recipe.ResultCounts[productIndex]*cycles,false)};

                foreach (int yaw in new[] { 0, 90 })
                {
                    Shape shape = new Shape(machine.prefabDesc, yaw);
                    bool useEnd = streams.Length > shape.Negative.Length + shape.Positive.Length;
                    if (useEnd && shape.West == null) continue;
                    int through = streams.Length - (useEnd ? 1 : 0);
                    int firstSplit = Math.Max(0, through - shape.Positive.Length);
                    int lastSplit = Math.Min(through, shape.Negative.Length);
                    for (int split = firstSplit; split <= lastSplit; split++)
                    {
                        int levels = Math.Min(Math.Max(1, (int)needed), LabStack.HeightLimit(machine.prefabDesc, history));
                        if (ordinaryConstruction && levels > 1)
                            levels = Math.Min(levels, 1 + (int)(Math.Max(0, AutomationActor.Current.mecha.buildArea - 3) / machine.prefabDesc.lapJoint.y));
                        for (int floors = 1; floors <= levels; floors++)
                        foreach (Lane[] lanes in AssignLanes(shape, streams, split, useEnd, floors, requiredDuty))
                        {
                            double duty = lanes.Min(l => l.SupportedRate / (l.Stream.PerMinute * floors));
                            if (floors > 1 && duty < 1 - Epsilon) continue;
                            double output = cycles * recipe.ResultCounts[productIndex] * duty;
                            if (output <= 0 || target / output > limit + Epsilon) continue;
                            int machineCount = Math.Max(1, (int)Math.Ceiling(target / output - Epsilon));
                            if (StudyMachineLimit > 0 && machineCount > StudyMachineLimit) continue;
                            foreach (var lane in lanes) lane.DesignRate = lane.Stream.PerMinute * duty;
                            int bases = (machineCount + floors - 1) / floors;
                            int beltLimit = (int)Math.Floor(BeltPerMinute(belts[belts.Length - 1]) / lanes.Max(l => l.DesignRate) + Epsilon);
                            int perRow = Math.Min((maxWidth - 2) / shape.Pitch, beltLimit >= machineCount ? bases : beltLimit / floors);
                            if (useEnd) perRow = Math.Min(perRow, 1);
                            int minY = Math.Min(-shape.South + 1, lanes.Min(lane => lane.Y));
                            int maxY = Math.Max(shape.North - 1, lanes.Max(lane => lane.Y));
                            for (int columns = oneOutlet ? bases : 1; columns <= perRow; columns++)
                            {
                                var candidate = new Candidate(machine, shape, lanes, machineCount, columns, floors,
                                    minY, maxY, output * machineCount, FiniteInputs);
                                if (candidate.Count <= limit && candidate.Height <= maxHeight) candidates.Add(candidate);
                            }
                        }
                    }
                }
            }

            var ranked = candidates.OrderBy(plan => plan.Count).ThenBy(plan => plan.Width * plan.Height)
                .ThenBy(plan => ordinaryConstruction ? MissingParts(plan) : 0).ThenBy(plan => plan.Overhead);
            if (candidates.Count == 0)
            {
                const string reason = "해금된 설비의 벨트·분류기 용량과 부지 크기로 이 목표량을 처리할 수 없습니다.";
                if (ordinaryConstruction) throw new ProductionSiteUnavailable(reason);
                throw new InvalidOperationException(reason);
            }
            double simulated = 0;
            Candidate best;
            if (ordinaryConstruction)
            {
                best = null;
                foreach (Candidate candidate in ranked.OrderBy(penalty))
                {
                    simulated = MeasuredRate(candidate, recipe, productId, 0);
                    if (simulated + 0.5 * candidate.RowCount + Epsilon >= target)
                    {
                        best = candidate;
                        break;
                    }
                }
            }
            else
                best = ranked.OrderBy(penalty).ThenBy(plan => plan.Count)
                    .ThenBy(plan => plan.Width * plan.Height).ThenBy(plan => plan.Overhead).FirstOrDefault();
            if (best == null)
            {
                summary = "";
                return null;
            }

            bool learn = ordinaryConstruction && UsePatterns && AutomationActor.IsCompanion && !FiniteInputs;
            if (learn && UseFactoryPatterns)
                simulated = ApplyLanePattern(best, recipe, productId, simulated);
            summary = string.Format(CultureInfo.CurrentCulture, "{0} {1:0.##}/분 · {2} ×{3} · {4}×{5}칸",
                ItemName(productId), best.Production, best.Machine.name, best.MachineCount, best.Width, best.Height);
            SimulatedRate = simulated;
            if (best.Floors > 1)
                summary += string.Format(" · 연구실 {0}동, 최대 {1}층", best.BaseCount, best.Floors);
            if (ordinaryConstruction)
                summary += string.Format(CultureInfo.CurrentCulture, "\n흐름 모형 {0:0.##}/분 (원료·전력 충분 시)", simulated);
            if (best.RowCount > 1)
                summary += " · 독립 공급 " + best.RowCount + "줄";
            if (!ordinaryConstruction && penalty(best) > 0)
                summary += "\n이 위치가 막히면 미리보기에서 위치나 방향을 조정하세요.";
            int tail = learn ? LearnedPatterns.Tail(best.Machine.ID) : -1;
            if (ordinaryConstruction && oneOutlet)
            {
                selected = best;
                selectedSite = site;
                selectedTail = tail;
            }
            return MakeBlueprint(best, recipe, productId, summary, site, tail);
        }

        internal static string ItemName(int id)
        {
            ItemProto item = LDB.items.Select(id);
            return item != null ? item.name : id.ToString(CultureInfo.InvariantCulture);
        }

        internal static bool Supports(ItemProto machine, RecipeProto recipe)
        {
            PrefabDesc desc = machine.prefabDesc;
            return desc.slotPoses != null && desc.slotPoses.Length > 0 && (desc.isLab
                ? recipe.Type == ERecipeType.Research && desc.labAssembleSpeed > 0
                : desc.assemblerRecipeType == recipe.Type && desc.assemblerSpeed > 0);
        }

        internal static bool HasMaterialStreams(RecipeProto recipe)
        {
            return recipe.TimeSpend > 0 && recipe.Items != null && recipe.Results != null &&
                recipe.ItemCounts != null && recipe.ResultCounts != null && recipe.Items.Length > 0 &&
                recipe.Results.Length > 0 && recipe.ItemCounts.Length == recipe.Items.Length &&
                recipe.ResultCounts.Length == recipe.Results.Length && recipe.Items.Length + recipe.Results.Length <= 7 &&
                recipe.ItemCounts.All(count => count > 0) && recipe.ResultCounts.All(count => count > 0);
        }

        internal static double CyclesPerMinute(ItemProto machine, RecipeProto recipe)
        {
            PrefabDesc desc = machine.prefabDesc;
            int speed = desc.isLab ? desc.labAssembleSpeed : desc.assemblerSpeed;
            return 3600.0 * speed / (10000.0 * recipe.TimeSpend);
        }

        internal static int BeltPerMinute(ItemProto belt)
        {
            return belt.prefabDesc.beltSpeed * 360;
        }

        internal static int MinimumPitch(ItemProto machine)
        {
            return Math.Min(new Shape(machine.prefabDesc, 0).Pitch, new Shape(machine.prefabDesc, 90).Pitch);
        }

        internal static int RowMachineLimit(int pitch, int streams, int floors = 1)
        {
            if (streams == 7) return floors;
            return floors * Math.Min((ConstructionRowWidth - 2) / pitch,
                (ConstructionObjectLimit - 2 * streams) / (floors + streams * (pitch + 1)));
        }

        private IEnumerable<Lane[]> AssignLanes(Shape shape, Stream[] streams, int negativeCount, bool useEnd, int floors, double requiredDuty)
        {
            for (int parallel = 0; parallel <= 1; parallel++)
            {
                var slots = new List<Lane>();
                for (int i = 0; i < negativeCount; i++)
                    slots.Add(new Lane(shape.Negative[i], -shape.South - i, i + 1));
                for (int i = 0; i < streams.Length - negativeCount - (useEnd ? 1 : 0); i++)
                    slots.Add(new Lane(shape.Positive[i], shape.North + i, i + 1));
                if (useEnd)
                    slots.Add(new Lane(shape.West, Mathf.RoundToInt(shape.West.Y), 1, -shape.WestTile));
                if (slots.Any(l => l.Reach > 3)) continue;
                var lanes = slots.OrderBy(lane => lane.Reach).ToArray();
                var used = new HashSet<int>(slots.Select(l => l.Ports[0].Index));
                for (int i = 0; i < lanes.Length; i++)
                {
                    Lane lane = lanes[i];
                    lane.Stream = streams[i];
                    double demand = lane.Stream.PerMinute * floors;
                    lane.Sorter = MixedInputs ? sorters[0] : sorters.FirstOrDefault(s => SorterPerMinute(s, lane.Reach) + Epsilon >= demand)
                        ?? sorters.OrderBy(s => s.prefabDesc.inserterSTT).First();
                    // Only substitute an available arm if one machine can still cover the entire order rate.
                    if (!MixedInputs && stockedSorters != null && floors == 1 && requiredDuty < 1 &&
                        !stockedSorters.Contains(lane.Sorter.ID))
                    {
                        ItemProto stocked = sorters.LastOrDefault(item => stockedSorters.Contains(item.ID) &&
                            SorterPerMinute(item, lane.Reach) + Epsilon >= demand * requiredDuty);
                        if (stocked != null) lane.Sorter = stocked;
                    }
                    double arm = SorterPerMinute(lane.Sorter, lane.Reach);
                    if (!MixedInputs && parallel == 1 && !lane.AtEnd && arm + Epsilon < demand)
                    {
                        foreach (var port in lane.Y < 0 ? shape.Negative : shape.Positive)
                        {
                            if (Math.Abs(port.Y - lane.Ports[0].Y) > 0.05f || !used.Add(port.Index)) continue;
                            lane.Ports.Add(port);
                            if (lane.Ports.Count * arm + Epsilon >= demand) break;
                        }
                    }
                    lane.SupportedRate = Math.Min(demand, Math.Min(BeltPerMinute(belts[belts.Length - 1]), arm * lane.Ports.Count));
                }
                if (parallel == 0 || lanes.Any(l => l.Ports.Count > 1)) yield return lanes;
            }
        }

        internal static double SorterPerMinute(ItemProto sorter, int reach)
        {
            // Budget one item per cycle. Piling and spray bonuses are not needed for the advertised rate.
            return 18000000.0 / sorter.prefabDesc.inserterSTT / reach;
        }

        private int MissingParts(Candidate plan)
        {
            var bill = new Dictionary<int, int> { { plan.Machine.ID, plan.MachineCount } };
            foreach (Lane lane in plan.Lanes)
            {
                AddCount(bill, lane.Sorter.ID, plan.BaseCount * lane.Ports.Count);
                for (int row = 0; row < plan.RowCount; row++)
                    AddCount(bill, ChooseBelt(lane, plan.MachinesInRow(row)).ID, plan.BeltsInRow(lane, plan.BasesInRow(row)));
            }
            return bill.Sum(part => Math.Max(0, part.Value - AutomationActor.Current.package.GetItemCount(part.Key)));
        }

        private static void AddCount(Dictionary<int, int> quantities, int id, int count)
        {
            int previous;
            quantities.TryGetValue(id, out previous);
            quantities[id] = previous + count;
        }

        private ItemProto ChooseBelt(Lane lane, int machines)
        {
            return belts.First(belt => BeltPerMinute(belt) + Epsilon >= lane.DesignRate * machines);
        }

        private double MeasuredRate(Candidate plan, RecipeProto recipe, int productId, int exchange)
        {
            var key = Tuple.Create(recipe.ID, productId, plan.Machine.ID, plan.Shape.Yaw, plan.MachineCount,
                plan.Columns, Tuple.Create(plan.Floors, plan.Lanes.Count(lane => lane.Y < 0),
                    plan.Lanes.Any(lane => lane.Ports.Count > 1), exchange));
            double measured;
            if (!flows.TryGetValue(key, out measured))
                flows.Add(key, measured = Simulate(plan, recipe, productId));
            return measured;
        }

        // Reuse the winning footprint and its actual sorters. Only exchange
        // streams if the new pickup is no farther down its belt, both arms
        // can keep up and the independently measured output is at least equal.
        private double ApplyLanePattern(Candidate plan, RecipeProto recipe, int productId, double baseline)
        {
            int preference = LearnedPatterns.Factory.Separation(recipe.ID);
            var lanes = plan.Lanes;
            if (preference == 0 || lanes.Length < 3 || lanes.Any(l => l.AtEnd) ||
                SeparateSides(lanes) == (preference > 0)) return baseline;
            for (int i = 0; i < lanes.Length; i++)
            for (int j = 0; j < lanes.Length; j++)
            {
                var input = lanes[i];
                var output = lanes[j];
                if (!input.Stream.Input || output.Stream.Input || (input.Y < 0) == (output.Y < 0) ||
                    plan.LastPickup(output, 1) > plan.LastPickup(input, 1) ||
                    !input.CanCarry(output, plan.Floors) || !output.CanCarry(input, plan.Floors)) continue;
                input.SwapStreams(output);
                if (SeparateSides(lanes) == (preference > 0))
                {
                    double measured = MeasuredRate(plan, recipe, productId, 1 + i * lanes.Length + j);
                    if (measured + Epsilon >= baseline)
                    {
                        plan.Exchange = 1 + i * lanes.Length + j;
                        return measured;
                    }
                }
                input.SwapStreams(output);
            }
            return baseline;
        }

        private static bool SeparateSides(Lane[] lanes)
        {
            int inputs = 0, outputs = 0;
            foreach (var lane in lanes)
            {
                int side = lane.Y < 0 ? 1 : 2;
                if (lane.Stream.Input) inputs |= side;
                else outputs |= side;
            }
            return (inputs & outputs) == 0;
        }

        private double Simulate(Candidate plan, RecipeProto recipe, int productId)
        {
            double cycles = CyclesPerMinute(plan.Machine, recipe);
            int output = Array.FindIndex(plan.Lanes, lane => !lane.Stream.Input && lane.Stream.ItemId == productId);
            double total = 0;
            if (plan.RowCount > 1)
                total += (plan.RowCount - 1) * SimulateRow(plan, 0, cycles, output);
            total += SimulateRow(plan, plan.RowCount - 1, cycles, output);
            return total;
        }

        private double SimulateRow(Candidate plan, int row, double cycles, int output)
        {
            int count = plan.BasesInRow(row), machines = plan.MachinesInRow(row);
            var channels = plan.Lanes.Select(lane => new ProductionSimulation.Channel
            {
                Input = lane.Stream.Input,
                PerCycle = (int)Math.Round(lane.Stream.PerMinute / cycles),
                SorterPerMinute = lane.Ports.Count * SorterPerMinute(lane.Sorter, lane.Reach),
                BeltPerMinute = BeltPerMinute(ChooseBelt(lane, machines))
            }).ToArray();
            return ProductionSimulation.Measure(count, cycles * plan.Floors, channels, output,
                cycles * (machines - (count - 1) * plan.Floors));
        }

        private BlueprintData MakeBlueprint(Candidate plan, RecipeProto recipe, int productId, string summary, Site site, int tail)
        {
            var parts = new List<BlueprintBuilding>(plan.Count);
            for (int row = 0; row < plan.RowCount; row++)
            {
                int count = plan.BasesInRow(row);
                int centerY = row * plan.RowPitch - plan.MinY;
                int machines = plan.MachinesInRow(row);
                AddRow(parts, plan, recipe, count, machines, machines, centerY, tail, true);
            }
            return CompleteBlueprint(parts, plan, productId, summary, site, plan.Width, plan.Height);
        }

        private void AddRow(List<BlueprintBuilding> parts, Candidate plan, RecipeProto recipe, int count,
            int machines, int beltMachines, int centerY, int tail, bool terminal)
        {
            foreach (Lane lane in plan.Lanes)
            {
                ItemProto belt = ChooseBelt(lane, beltMachines);
                int width = terminal ? plan.BeltsInRow(lane, count) : plan.Shape.Pitch * count + 2;
                // Keep the selected machine row, feed head and every sorter tile.
                // The last cells downstream of all pickups carry no further demand.
                if (terminal && tail >= 1 && lane.Stream.Input && !lane.AtEnd && lane.Ports.Count > 0)
                {
                    int last = plan.LastPickup(lane, count);
                    if (last >= 1 && last + tail + 1 < width) width = last + tail + 1;
                }
                lane.Belt = lane.AtEnd ? AddBelt(parts, belt, width, centerY + lane.Y - 1, lane.Stream,
                    plan.Shape.Pitch / 2 + 1 + lane.EndX) : AddBelt(parts, belt, width, centerY + lane.Y, lane.Stream);
            }

            for (int column = 0; column < count; column++)
            {
                int centerX = plan.Shape.Pitch * column + plan.Shape.Pitch / 2 + 1;
                BlueprintBuilding machine = Add(parts, plan.Machine, centerX, centerY, plan.Shape.Yaw);
                machine.recipeId = recipe.ID;
                machine.parameters = plan.Machine.prefabDesc.isLab ? LabStack.MatrixParameters(false) : new[] { 0 };
                foreach (Lane lane in plan.Lanes)
                    foreach (Port port in lane.Ports) AddSorter(parts, machine, lane, port, centerX, centerY);
                int levels = Math.Min(plan.Floors, machines - column * plan.Floors);
                for (int level = 1; level < levels; level++)
                {
                    BlueprintBuilding upper = Add(parts, plan.Machine, centerX, centerY, plan.Shape.Yaw);
                    upper.recipeId = recipe.ID;
                    upper.parameters = LabStack.MatrixParameters(machine.parameters[1] == 1);
                    // Blueprint height is measured in 4/3 metre units.
                    upper.localOffset_z = upper.localOffset_z2 = level * plan.Machine.prefabDesc.lapJoint.y * 0.75f;
                    upper.inputObj = machine;
                    upper.inputFromSlot = LabStack.TopSlot;
                    upper.inputToSlot = LabStack.BottomSlot;
                    machine = upper;
                }
            }
        }

        private static BlueprintData CompleteBlueprint(List<BlueprintBuilding> parts, Candidate plan, int productId,
            string summary, Site site, int width, int height)
        {
            var blueprint = new BlueprintData();
            blueprint.ResetAsEmpty();
            blueprint.icon0 = productId;
            blueprint.shortDesc = ItemName(productId) + " " + plan.Production.ToString("0.##", CultureInfo.CurrentCulture) + "/분";
            blueprint.desc = summary + "\n표시된 투입 벨트에 재료를 연결하고 전력을 공급하세요.";
            blueprint.areas[0].areaSegments = site.LongitudeSegments;
            blueprint.areas[0].width = blueprint.dragBoxSize_x = width;
            blueprint.areas[0].height = blueprint.dragBoxSize_y = height;
            blueprint.cursorOffset_x = width / 2;
            blueprint.cursorOffset_y = height / 2;
            blueprint.buildings = parts.ToArray();
            return blueprint;
        }

        private static BlueprintBuilding[] AddBelt(List<BlueprintBuilding> parts, ItemProto belt, int width, int y, Stream stream,
            int column = -1)
        {
            var path = new BlueprintBuilding[width];
            for (int x = width - 1; x >= 0; x--)
            {
                BlueprintBuilding segment = column < 0 ? Add(parts, belt, x, y, 90) : Add(parts, belt, column, y + x, 0);
                segment.inputToSlot = 1;
                if (x + 1 < width)
                {
                    segment.outputObj = path[x + 1];
                    segment.outputToSlot = 1;
                }
                if (x == (stream.Input ? 0 : width - 1))
                    segment.parameters = new[] { stream.ItemId, 0 };
                path[x] = segment;
            }
            return path;
        }

        private static void AddSorter(List<BlueprintBuilding> parts, BlueprintBuilding machine, Lane lane, Port port, int x, int y)
        {
            int beltX = x + Mathf.RoundToInt(port.X);
            BlueprintBuilding belt = lane.AtEnd ? lane.Belt[1] : lane.Belt[beltX];
            bool input = lane.Stream.Input;
            float portX = x + port.X;
            float portY = y + port.Y;
            float heading = lane.AtEnd ? (input ? 90 : 270) : ((lane.Y > 0) == input ? 180 : 0);
            float beltSideX = lane.AtEnd ? belt.localOffset_x : portX;
            float beltSideY = lane.AtEnd ? portY : belt.localOffset_y;
            // Finite feeds stop at the last pickup. A port rounded up to that
            // tile can point upstream of the final stationary cargo. Aim the
            // belt end of this arm at the tile centre so the final unit clears.
            if (input && belt.outputObj == null)
            {
                beltSideX = belt.localOffset_x;
                beltSideY = belt.localOffset_y;
                heading = Mathf.Atan2(portX - beltSideX, portY - beltSideY) * Mathf.Rad2Deg;
                if (heading < 0) heading += 360;
            }
            BlueprintBuilding sorter = Add(parts, lane.Sorter, input ? beltSideX : portX, input ? beltSideY : portY, heading);
            sorter.localOffset_x2 = input ? portX : beltSideX;
            sorter.localOffset_y2 = input ? portY : beltSideY;
            sorter.inputObj = input ? belt : machine;
            sorter.outputObj = input ? machine : belt;
            sorter.inputFromSlot = input ? -1 : port.Index;
            sorter.outputToSlot = input ? port.Index : -1;
            sorter.inputToSlot = 1;
            int beltOffset = Mathf.RoundToInt((lane.AtEnd ? beltSideY - belt.localOffset_y : beltSideX - beltX) * 10f);
            sorter.inputOffset = input ? beltOffset : 0;
            sorter.outputOffset = input ? 0 : beltOffset;
            sorter.filterId = lane.Stream.ItemId;
            sorter.parameters = new[] { lane.Reach };
        }

        private static BlueprintBuilding Add(List<BlueprintBuilding> parts, ItemProto item, float x, float y, float yaw)
        {
            var part = new BlueprintBuilding
            {
                index = parts.Count,
                itemId = (short)item.ID,
                modelIndex = (short)item.prefabDesc.modelIndex,
                localOffset_x = x,
                localOffset_x2 = x,
                localOffset_y = y,
                localOffset_y2 = y,
                yaw = yaw,
                yaw2 = yaw,
                parameters = Array.Empty<int>()
            };
            parts.Add(part);
            return part;
        }

        private sealed class Shape
        {
            internal readonly int Yaw, Pitch, North, South;
            internal readonly Port[] Negative, Positive;
            internal readonly Port West;
            internal readonly int WestTile;

            internal Shape(PrefabDesc desc, int yaw)
            {
                Yaw = yaw;
                Quaternion rotation = Quaternion.Euler(0, yaw, 0);
                var ports = new List<Port>();
                for (int i = 0; i < desc.slotPoses.Length; i++)
                {
                    Pose pose = desc.slotPoses[i];
                    Vector3 direction = rotation * (pose.rotation * Vector3.forward);
                    Vector3 position = rotation * pose.position * 0.8f;
                    if (Math.Abs(direction.z) > 0.8f && direction.z * position.z > 0)
                        ports.Add(new Port(i, position.x, position.z));
                    if (direction.x < -0.8f && position.x < 0 && (West == null || Math.Abs(position.z) < Math.Abs(West.Y)))
                        West = new Port(i, position.x, position.z);
                }

                Negative = Side(ports, false);
                Positive = Side(ports, true);
                float width = yaw == 0 ? desc.blueprintBoxSize.x : desc.blueprintBoxSize.y;
                float depth = yaw == 0 ? desc.blueprintBoxSize.y : desc.blueprintBoxSize.x;
                int span = ports.Count == 0 ? 1 : ports.Max(port => Math.Abs(Mathf.RoundToInt(port.X))) * 2 + 1;
                Pitch = Math.Max(3, Math.Max(span, Mathf.CeilToInt(width - 0.01f)));
                if (West != null) WestTile = Math.Max(Mathf.CeilToInt(width / 2f), Mathf.FloorToInt(-West.X) + 1);
                int edge = Math.Max(2, Mathf.CeilToInt(depth / 2f));
                int northEdge = edge, southEdge = edge;
                var collider = desc.buildCollider;
                float offset = (rotation * collider.pos).z;
                if (Math.Abs(offset) > 0.01f && collider.ext.sqrMagnitude > 0)
                {
                    Quaternion axes = rotation * collider.q;
                    float extent = Math.Abs((axes * Vector3.right).z) * collider.ext.x +
                        Math.Abs((axes * Vector3.up).z) * collider.ext.y + Math.Abs((axes * Vector3.forward).z) * collider.ext.z;
                    // Socket coordinates use 0.8 blueprint tiles per metre. Leave half a belt
                    // outside each actual collider face, including offset chemical plants.
                    northEdge = Math.Max(2, Mathf.CeilToInt((extent + offset) * 0.8f + 0.5f));
                    southEdge = Math.Max(2, Mathf.CeilToInt((extent - offset) * 0.8f + 0.5f));
                }
                North = Positive.Length == 0 ? northEdge : Math.Max(northEdge, Mathf.FloorToInt(Positive.Max(port => port.Y)) + 1);
                South = Negative.Length == 0 ? southEdge : Math.Max(southEdge, Mathf.FloorToInt(Negative.Max(port => -port.Y)) + 1);
            }

            private static Port[] Side(IEnumerable<Port> ports, bool positive)
            {
                return ports.Where(port => (port.Y > 0) == positive).OrderBy(port => Math.Abs(port.X))
                    .GroupBy(port => Mathf.RoundToInt(port.X)).Select(group => group.First()).Take(3).ToArray();
            }
        }

        private sealed class Port
        {
            internal readonly int Index;
            internal readonly float X, Y;

            internal Port(int index, float x, float y)
            {
                Index = index;
                X = x;
                Y = y;
            }
        }

        private sealed class Stream
        {
            internal readonly int ItemId;
            internal readonly double PerMinute;
            internal readonly bool Input;

            internal Stream(int itemId, double perMinute, bool input)
            {
                ItemId = itemId;
                PerMinute = perMinute;
                Input = input;
            }
        }

        private sealed class Lane
        {
            internal readonly List<Port> Ports = new List<Port>();
            internal double SupportedRate, DesignRate;
            internal readonly int Y, Reach;
            internal readonly int EndX;
            internal bool AtEnd { get { return EndX != 0; } }
            internal Stream Stream;
            internal ItemProto Sorter;
            internal BlueprintBuilding[] Belt;

            internal bool CanCarry(Lane other, int floors)
            {
                return Ports.Count * SorterPerMinute(Sorter, Reach) + Epsilon >= other.DesignRate * floors;
            }

            internal void SwapStreams(Lane other)
            {
                Stream stream = Stream;
                Stream = other.Stream;
                other.Stream = stream;
                double rate = DesignRate;
                DesignRate = other.DesignRate;
                other.DesignRate = rate;
            }

            internal Lane(Port port, int y, int reach, int endX = 0)
            {
                Ports.Add(port);
                Y = y;
                EndX = endX;
                float distance = AtEnd ? Math.Abs(port.X - endX) : Math.Abs(port.Y - y);
                Reach = Math.Max(reach, Mathf.RoundToInt(distance + 0.3f));
            }
        }

        private sealed class Candidate
        {
            internal readonly ItemProto Machine;
            internal readonly Shape Shape;
            internal readonly Lane[] Lanes;
            internal readonly int MachineCount, BaseCount, Floors, Columns, RowCount, RowPitch, MinY, Width, Height, Count, Overhead;
            internal readonly double Production;
            internal int Exchange;
            private readonly bool finiteInputs;
            internal Candidate(ItemProto machine, Shape shape, Lane[] lanes, int machineCount, int columns, int floors,
                int minY, int maxY, double production, bool finiteInputs)
            {
                this.finiteInputs = finiteInputs;
                Machine = machine;
                Shape = shape;
                Lanes = lanes;
                MachineCount = machineCount;
                Floors = floors;
                BaseCount = (machineCount + floors - 1) / floors;
                Columns = columns;
                RowCount = (BaseCount + columns - 1) / columns;
                RowPitch = maxY - minY + 2;
                MinY = minY;
                Width = shape.Pitch * columns + 2;
                Height = RowPitch * RowCount - 1;
                int fullRows = BaseCount / columns, remainder = BaseCount % columns;
                Count = machineCount + lanes.Sum(lane => lane.Ports.Count * BaseCount +
                    fullRows * BeltsInRow(lane, columns) + (remainder == 0 ? 0 : BeltsInRow(lane, remainder)));
                Overhead = lanes.Sum(lane => lane.Ports.Count * (lane.Sorter.prefabDesc.inserterGrade * 3 + lane.Reach));
                Production = production;
            }

            internal int BasesInRow(int row) { return Math.Min(Columns, BaseCount - row * Columns); }
            internal int MachinesInRow(int row) { return Math.Min(Columns * Floors, MachineCount - row * Columns * Floors); }

            internal int BeltsInRow(Lane lane, int count)
            {
                if (!finiteInputs || !lane.Stream.Input) return lane.AtEnd ? 3 : Shape.Pitch * count + 2;
                // A paid batch may already have passed the sorter sockets when the
                // construction drones install the arms. Stop at its last pickup tile.
                if (lane.AtEnd) return 2;
                return Math.Max(2, LastPickup(lane, count) + 1);
            }

            internal int LastPickup(Lane lane, int count)
            {
                int center = Shape.Pitch * (count - 1) + Shape.Pitch / 2 + 1;
                return center + lane.Ports.Max(port => Mathf.RoundToInt(port.X));
            }
        }

        // A site search can quote hundreds of positions and rotations on one
        // planet. Convert each obstacle to angular coordinates once per search.
        // The bands only narrow the score calculation. Live clearance and
        // construction checks still run against the actual factory.
        private sealed class ObstacleRows
        {
            private readonly PlanetFactory factory;
            private readonly int cursor, count, prebuildCursor, prebuildCount, segment;
            private readonly Dictionary<int,List<Vector2>> rows = new Dictionary<int,List<Vector2>>();

            internal ObstacleRows(PlanetData planet)
            {
                factory = planet.factory;
                segment = planet.aux.activeGrid.segment;
                cursor = factory.entityCursor;
                count = factory.entityCount;
                prebuildCursor = factory.prebuildCursor;
                prebuildCount = factory.prebuildCount;
                for (int i = 1; i < cursor; i++)
                    if (factory.entityPool[i].id == i) Add(factory.entityPool[i].pos);
                for (int i = 1; i < prebuildCursor; i++)
                    if (factory.prebuildPool[i].id == i) Add(factory.prebuildPool[i].pos);
            }

            internal bool Matches(PlanetData planet)
            {
                return factory == planet.factory && segment == planet.aux.activeGrid.segment &&
                    cursor == factory.entityCursor && count == factory.entityCount &&
                    prebuildCursor == factory.prebuildCursor && prebuildCount == factory.prebuildCount;
            }

            private static int Band(float latitude) { return Mathf.FloorToInt(latitude * 32f); }

            private void Add(Vector3 position)
            {
                var direction = position.normalized;
                float latitude = BlueprintUtils.GetLatitudeRad(direction);
                int band = Band(latitude);
                List<Vector2> cells;
                if (!rows.TryGetValue(band, out cells)) rows.Add(band, cells = new List<Vector2>());
                cells.Add(new Vector2(BlueprintUtils.GetLongitudeRad(direction), latitude));
            }

            internal void Collect(float latitude, float longitude, float latStep, float lonStep, List<Vector2> occupied)
            {
                // Pad the range before applying the original inclusive limits.
                int end = Band(latitude + 39 * latStep);
                for (int band = Band(latitude - 39 * latStep); band <= end; band++)
                {
                    List<Vector2> cells;
                    if (!rows.TryGetValue(band, out cells)) continue;
                    foreach (var position in cells)
                    {
                        float y = (position.y - latitude) / latStep;
                        if (Math.Abs(y) > 38) continue;
                        float angle = position.x - longitude;
                        float x = (Mathf.Repeat(angle + Mathf.PI, 2 * Mathf.PI) - Mathf.PI) / lonStep;
                        if (Math.Abs(x) <= 50) occupied.Add(new Vector2(x, y));
                    }
                }
            }
        }

        private sealed class Site
        {
            private readonly PlanetData planet;
            private readonly Func<PlanetData, Vector3, bool> dry;
            private readonly int segment;
            private readonly float longitude, latitude, lonStep, latStep;
            private readonly List<Vector2> occupied = new List<Vector2>();
            private readonly Dictionary<int, int> penalties = new Dictionary<int, int>();
            internal readonly int LongitudeSegments;

            internal Site(PlanetData planet, Vector3 point, Func<PlanetData, Vector3, bool> dry, ObstacleRows obstacles)
            {
                this.planet = planet;
                this.dry = dry;
                segment = planet.aux.activeGrid.segment;
                Vector3 direction = point.normalized;
                longitude = BlueprintUtils.GetSnappedLongitudeRad(direction, segment);
                latitude = BlueprintUtils.GetSnappedLatitudeRad(direction, segment);
                LongitudeSegments = BlueprintUtils.GetLongitudeSegmentCount(direction, segment);
                lonStep = BlueprintUtils.GetLongitudeRadPerGrid(direction, segment);
                latStep = BlueprintUtils.GetLatitudeRadPerGrid(segment);

                obstacles.Collect(latitude, longitude, latStep, lonStep, occupied);
            }

            internal int Penalty(int width, int height)
            {
                int key = width * 100 + height;
                int score;
                if (penalties.TryGetValue(key, out score))
                    return score;

                int minX = -((width - 1) / 2), minY = -((height - 1) / 2);
                int maxX = minX + width - 1, maxY = minY + height - 1;
                float south = latitude + minY * latStep, north = latitude + maxY * latStep;
                if (south <= -Mathf.PI / 2 || north >= Mathf.PI / 2 ||
                    BlueprintUtils.GetAreaCount(south, north, segment) > 1)
                    score += 60;

                score += occupied.Count(cell => cell.x >= minX - 1 && cell.x <= maxX + 1 &&
                    cell.y >= minY - 1 && cell.y <= maxY + 1) * 8;
                for (int y = 0; y < 3; y++)
                {
                    for (int x = 0; x < 3; x++)
                    {
                        float lng = longitude + Mathf.Lerp(minX, maxX, x * 0.5f) * lonStep;
                        float lat = Mathf.Lerp(south, north, y * 0.5f);
                        Vector3 direction = BlueprintUtils.GetDir(lng, lat);
                        if (!dry(planet, direction))
                            score += 12;
                    }
                }

                penalties[key] = score;
                return score;
            }
        }
    }
}
