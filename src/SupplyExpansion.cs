using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace DspLayoutPlanner
{
    internal sealed partial class SurfaceSupply
    {
        // A vein group is not a single belt. Measure the ore that one real
        // miner can cover at each distance before choosing the size of a row.
        internal IEnumerable<RestockPlan.Input> RestockInputs(int item, double yield, long units, Vector3 depot,
            bool spareExtractor)
        {
            double installed = OutletCapacity(item);
            if (installed > 0) yield return new RestockPlan.Input(installed * yield, 0);
            if (!spareExtractor) yield break;
            if (!HasOre(item) || miner == null)
            {
                double raw = RawCapacity(item,units);
                if (raw > 0) yield return new RestockPlan.Input(raw * yield, 0);
                yield break;
            }
            float radius = 2 * player.mecha.buildArea;
            var grid = new BeltSurfaceGrid(planet,depot,Vector3.zero,true,Math.Max(65,Mathf.CeilToInt(radius)));
            var sites = OreSites(grid,grid.Cell(depot),depot,item,1,units,new HashSet<int>(),depot,radius);
            double walk = Math.Max(0.1,player.mecha.walkSpeed);
            var module = player.mecha.constructionModule;
            double dispatch = Math.Max(1, module == null ? 0 : module.droneAliveCount) *
                Math.Max(1,GameMain.history.constructionDroneSpeed) * Math.Max(1,Math.Min(4,GameMain.history.constructionDroneMovement));
            foreach (var group in sites.GroupBy(s => s.Veins.Length))
            {
                double mined = ProductionSimulation.MiningPerMinute(miner.prefabDesc.minerPeriod,miningSpeed,group.Key);
                if (mined <= installed) continue;
                var site = group.OrderBy(s => s.Distance).FirstOrDefault(s =>
                    ConstructionClearance.FacilityFits(planet.factory,miner.prefabDesc,s.Position,s.Rotation));
                if (site == null) continue;
                // Allow a walk out and back, plus close drone trips along the
                // feed. The actual site and the bill are checked before payment.
                double distance = SurfaceGround.ArcLength(planet,depot,site.Position);
                double travel = 2 * distance / walk + site.Distance * 2 * ConstructionWorksite.BeltWorkRadius / dispatch;
                yield return new RestockPlan.Input(mined * yield,travel/60 + ConstructionBudget.PlacementMinutes(site.Distance));
            }
        }
    }

    internal sealed partial class AutoBuilder
    {
        // Recompute the shortage after each new inlet. A completed upgrade
        // never suppresses another job or another line for the same order.
        private AutoBuilder supplyExpansion;
        private long expansionStarted, receivedAfter;
        private int timedInlet, receivedParts;
        private readonly Dictionary<int,long> failedExpansion = new Dictionary<int,long>();

        // Lives only on the optional job. A replacement site, power repair or
        // last-minute pickup must respect the same reservation as its first quote.
        private ExpansionBudget expansionBudget;

        private sealed class ExpansionBudget
        {
            private readonly AutoBuilder parent;
            private readonly Dictionary<int, int> reserved;
            private readonly Dictionary<int, int> carried;
            private readonly int target;
            internal readonly BuildPreview[] ReservedLayout;
            private readonly long until;
            private Dictionary<int, int> approved, quoted, collection;
            private readonly HashSet<int> fundedCrafts=new HashSet<int>();
            private int refusedSpace,refusedKit;

            internal ExpansionBudget(AutoBuilder parent, Dictionary<int, int> requirements, int target, long until)
            {
                this.parent = parent;
                if(parent.StarterWorkshop && parent.steps!=null)
                    ReservedLayout=parent.steps.Skip(parent.nextStep).SelectMany(group=>group).ToArray();
                this.target = target;
                this.until = until;
                reserved = new Dictionary<int, int>(requirements);
                carried = reserved.ToDictionary(p => p.Key,
                    p => Math.Min(p.Value, parent.player.package.GetItemCount(p.Key)));
            }

            internal IEnumerable<int> ReservedItems { get { return reserved.Keys; } }

            internal bool FitsProposal(BuildPreview[] addition,Dictionary<int,int> bill)
            {
                // Apply the same two hard limits as the final acceptance check
                // while other orientations and inlet ports are still available.
                if(!parent.KeepsPlannedSpace(addition)) { refusedSpace++; return false; }
                int paid;
                double minutes;
                if(!parent.QuoteExpansion(bill,reserved,product,null,out paid,out minutes))
                {
                    refusedKit++;
                    return false;
                }
                return true;
            }

            internal int product;
            internal bool PaidCraft(int item) { return fundedCrafts.Contains(item); }
            internal string Rejections { get { return " space="+refusedSpace+" kit="+refusedKit; } }

            internal int WithReserve(int item, int count)
            {
                int keep;
                return carried.TryGetValue(item, out keep) ? checked(count + keep) : count;
            }

            internal int FuelToKeep(int item, int count)
            {
                int keep;
                return reserved.TryGetValue(item, out keep) ? checked(count + keep) : count;
            }

            internal Dictionary<int, int> CollectionBill(Dictionary<int, int> cost)
            {
                if (cost == null) return null;
                if (cost != quoted)
                {
                    collection = cost.ToDictionary(p => p.Key, p => WithReserve(p.Key, p.Value));
                    quoted = cost;
                }
                return collection;
            }

            internal bool CanContinue(AutoBuilder job, long tick)
            {
                // Once native construction has been paid for, do not abandon
                // it just because another line has filled the warehouse.
                if (job.HasCommittedConstruction) return true;
                var box = job.destination;
                int count, capacity;
                if (tick >= until || !box.StockpileRoom(parent.factory, LDB.items.Select(box.Item).StackSize,
                    out count, out capacity) || box.FeedsAnotherLine(parent.factory)) return false;
                int missing = Math.Min(target, capacity) - count;
                if (missing <= 0) return false;
                if (job.siteSearch != null) return true;
                var cost = job.stockBill ?? job.bill;
                // SetConstructionBill creates a new bill on every re-quote.
                // Do the path and footprint checks once per concrete plan.
                if (cost != null && cost == approved) return true;
                if (!parent.CanFundExpansion(job, reserved, missing, FactoryStock.RefillRate(parent.factory, box.Entity)))
                    return false;
                int paid;
                double minutes;
                fundedCrafts.Clear();
                if(!parent.QuoteExpansion(cost,reserved,product,fundedCrafts,out paid,out minutes)) return false;
                approved = cost;
                return true;
            }
        }

        private int PaymentRequired(int item, int count)
        {
            return expansionBudget == null ? count : expansionBudget.WithReserve(item, count);
        }

        private Dictionary<int, int> SupplyBill
        {
            get
            {
                var cost = stockBill ?? bill;
                return expansionBudget == null ? cost : expansionBudget.CollectionBill(cost);
            }
        }

        private static bool SavesWait(int missing, double current, double extra, double minutes)
        {
            return RestockPlan.Repays(missing,current,extra,minutes,0);
        }

        // Include all reachable stores and the output produced during the
        // walk. A full first stack does not settle a larger construction bill.
        private bool ExpandShortfall(FabricationPlan.Work[] work, Dictionary<int,int> requirements,
            SurfaceOutlet[] known, Func<int,BoxPickup[]> depots, Func<BoxPickup,bool> canReach, long tick)
        {
            if (!AutomationActor.IsCompanion || expansionBudget != null || built.Count > 0 || waiting.Count > 0 ||
                miningOnly || buildingFirstMine || onlyStudyDelivery || relayDestination != null) return false;
            foreach (var step in work.Where(s => s.Recipe == null).OrderByDescending(s => s.Units))
            {
                var stores = depots(step.Item);
                if (!stores.Any(c => c.Rate > 0) || stores.Any(c => c.Count >= step.Units && canReach(c))) continue;
                var available = stores.Where(canReach).ToArray();
                long missing = step.Units - available.Sum(c => (long)c.Count);
                if (missing <= 0) continue;
                foreach (var depot in available.Where(c => c.Rate > 0).OrderBy(c => c.WalkSeconds))
                {
                    if (missing <= depot.WalkSeconds * depot.Rate / 60) continue;
                    if (TryExpandWaitingSupply(depot.Box, (int)Math.Min(int.MaxValue,missing + depot.Count),
                        requirements, known, tick)) return true;
                }
            }
            return false;
        }

        private bool TryExpandWaitingSupply(MallStock.Box box, int units, Dictionary<int,int> reserved,
            SurfaceOutlet[] known, long tick)
        {
            if (!AutomationActor.IsCompanion || expansionBudget != null || supplyExpansion != null || box == null ||
                box.Exports != 0 || !box.Supplied || miningOnly || buildingFirstMine || ExpeditionEquipment ||
                relayDestination != null || onlyStudyDelivery || savedWork != null || built.Count != 0 || waiting.Count != 0 ||
                SupportRequest != null || !CanStartSurfaceOrder(player) || !history.ItemUnlocked(2001) || !history.ItemUnlocked(2011))
                return false;
            long after;
            if (failedExpansion.TryGetValue(box.Entity,out after) && tick < after) return false;
            var material = LDB.items.Select(box.Item);
            int count, capacity;
            if (material == null || !box.StockpileRoom(factory,material.StackSize,out count,out capacity)) return false;
            int target = Math.Min(units,capacity);
            int missing = target-count;
            double current=FactoryStock.RefillRate(factory,box.Entity);
            if (missing <= 0 || current <= 0 ||
                box.FeedsAnotherLine(factory) || FuelBudget.Critical(ReactorFuel.StoredEnergy(player.mecha),ReactorFuel.WorkTarget(player.mecha)))
                return false;
            failedExpansion[box.Entity] = tick + 300;
            double limit = MallStock.InletLimit(factory,box);
            if (limit <= 0 || !SavesWait(missing,current,limit,0)) return false;

            // No claim on a belt already feeding a storage arm, a delivery
            // shuttle or a planned input in the original construction job.
            var excluded = new HashSet<int>();
            if (steps != null)
                foreach (var part in steps.Skip(nextStep).SelectMany(g=>g))
                    if (part.inputObjId>0) excluded.Add(part.inputObjId);
            var available=known.Where(o=>o.SelfFed && !o.Finite && !excluded.Contains(o.EntityId)).ToArray();
            var supplies = new SurfaceSupply(planet,history,available,excludedBoxes:excluded);
            var pos = factory.entityPool[box.Entity].pos;
            AutoBuilder candidate=null;
            try
            {
                foreach (var outlet in FactoryStock.SpareOutputs(factory,box.Item)
                    .Where(o=>o.PerMinute>0 && !excluded.Contains(o.EntityId))
                    .OrderBy(o=>(o.Position-pos).sqrMagnitude).Take(3))
                {
                    if (MallStock.HasStorageArm(factory,outlet)) continue;
                    candidate=supplies.PlanBoxInlet(box,outlet,0,available);
                    if (candidate==null) continue;
                    if (CanFundExpansion(candidate,reserved,missing,current)) break;
                    candidate.Dispose();
                    candidate=null;
                }
                if (candidate == null)
                    candidate = material.maincraft != null
                        ? PlanAdditionalLine(box, material.maincraft, supplies, available, excluded, missing, current, limit, reserved)
                        : PlanAdditionalMine(box, supplies, available, missing, limit, reserved);
                if (candidate==null || candidate.startup.Count!=0) return false;
                long until = tick + (long)Math.Ceiling(3600d * missing / current);
                candidate.expansionBudget = new ExpansionBudget(this, reserved, target, until){product=box.Item};
            expansionStarted=tick;
                supplyExpansion=candidate;
                candidate=null;
                Status=summary+"\n"+material.name+" 공급 증설 검토 · 부족 "+missing+"개 · 입고 "+current.ToString("0.#")+"개/분";
                return true;
            }
            catch (ProductionSiteUnavailable) { return false; }
            finally { if (candidate!=null) candidate.Dispose(); }
        }

        private long SpareEquipment(int item, Dictionary<int,int> reserved)
        {
            int held;
            reserved.TryGetValue(item,out held);
            return player.package.GetItemCount(item)+MallStock.CollectableCount(factory,item)-held;
        }

        // Borrow only the material being expanded. All other kit reservations
        // remain hard constraints. A missing tool must be payable in one real
        // recipe from stock, never from the factory that is not built yet.
        private bool QuoteExpansion(Dictionary<int,int> bill,Dictionary<int,int> reserved,int item,
            HashSet<int> craft,out int paid,out double minutes)
        {
            paid=0;
            minutes=0;
            Dictionary<int,int> used=null;
            foreach(var part in bill)
            {
                long shortBy=part.Value-SpareEquipment(part.Key,reserved);
                if(shortBy<=0) continue;
                var make=LDB.items.Select(part.Key).maincraft;
                if(part.Key==item || make==null || !make.Handcraft || make.Results.Length!=1 ||
                    make.Results[0]!=part.Key || !history.RecipeUnlocked(make.ID) ||
                    Array.IndexOf(make.Items,item)<0 || player.mecha.replicateSpeed<=0) return false;
                int batches=checked((int)(1+(shortBy-1)/make.ResultCounts[0]));
                if(used==null) used=new Dictionary<int,int>();
                for(int k=0;k<make.Items.Length;k++)
                {
                    int id=make.Items[k],qty=checked(batches*make.ItemCounts[k]),prior,tools;
                    used.TryGetValue(id,out prior);
                    bill.TryGetValue(id,out tools);
                    long stock=id==item ? player.package.GetItemCount(id)+MallStock.CollectableCount(factory,id) :
                        SpareEquipment(id,reserved);
                    if(stock<prior+(long)qty+tools) return false;
                    used[id]=prior+qty;
                    if(id==item) paid=checked(paid+qty);
                }
                minutes+=batches*make.TimeSpend/(3600d*player.mecha.replicateSpeed);
                if(craft!=null) craft.Add(part.Key);
            }
            return true;
        }

        private int AffordableTools(int id,int material,Dictionary<int,int> reserved,int limit)
        {
            int count=(int)Math.Min(limit,Math.Max(0,SpareEquipment(id,reserved)));
            while(count<limit)
            {
                int paid; double minutes;
                if(!QuoteExpansion(new Dictionary<int,int>{{id,count+1}},reserved,material,null,out paid,out minutes)) break;
                ++count;
            }
            return count;
        }

        private AutoBuilder PlanAdditionalLine(MallStock.Box box, RecipeProto recipe, SurfaceSupply supply,
            SurfaceOutlet[] available, HashSet<int> excluded, int missing, double current, double limit, Dictionary<int,int> reserved)
        {
            if (!LayoutPlanner.HasMaterialStreams(recipe) || !history.RecipeUnlocked(recipe.ID)) return null;
            int output = Array.IndexOf(recipe.Results, box.Item);
            if (output < 0) return null;
            int units = recipe.ResultCounts[output];
            int streams = recipe.Items.Length + recipe.Results.Length;
            var machines = LDB.items.dataArray.Where(p => p != null && p.prefabDesc != null &&
                (p.prefabDesc.isAssembler || p.prefabDesc.isLab) && history.ItemUnlocked(p.ID) &&
                LayoutPlanner.Supports(p, recipe) && AffordableTools(p.ID,box.Item,reserved,1)>0).ToArray();
            if (machines.Length == 0) return null;
            var feeds = new List<RestockPlan.Input[]>();
            Vector3 depot = factory.entityPool[box.Entity].pos;
            for (int i = 0; i < recipe.Items.Length; i++)
            {
                int id = recipe.Items[i];
                var extractor = supply.ExtractorFor(id);
                double yield = (double)units / recipe.ItemCounts[i];
                var options = supply.RestockInputs(id,yield,(long)Math.Ceiling(missing/yield),depot,
                    extractor != null && SpareEquipment(extractor.ID,reserved) > 0).ToArray();
                if (options.Length == 0) return null;
                feeds.Add(options);
            }
            ItemProto selected = null;
            RestockPlan.Choice fastest = null;
            foreach (var machine in machines)
            {
                int pitch = LayoutPlanner.MinimumPitch(machine);
                int count = AffordableTools(machine.ID,box.Item,reserved,LayoutPlanner.RowMachineLimit(pitch,streams));
                var plan = new RestockPlan(LayoutPlanner.CyclesPerMinute(machine,recipe)*units,count,limit);
                foreach (var feed in feeds) plan.Require(feed);
                var choice = plan.Fastest(missing,current,n => 0.1 +
                    ConstructionBudget.PlacementMinutes(n + streams*((pitch+1)*n+2)));
                if (choice == null || fastest != null && choice.Finish >= fastest.Finish) continue;
                fastest = choice;
                selected = machine;
            }
            if (fastest == null) return null;
            return new AutoBuilder(recipe, box.Item, fastest.Rate, selected.ID, available, true, available, missing,
                new HashSet<int>{box.Item}, continuous:true, excludedBoxes:excluded, destination:box, reserveRate:current)
                { LocalStockSearch = true };
        }

        private AutoBuilder PlanAdditionalMine(MallStock.Box box, SurfaceSupply supply, SurfaceOutlet[] known, int missing,
            double limit, Dictionary<int,int> reserved)
        {
            if (!supply.HasOre(box.Item)) return null;
            var miner=UnlockedMiner();
            if (miner==null) return null;
            var mine=supply.PlanBootstrapMine(box.Item,missing,player.position);
            if (mine==null || mine.Tail==null || mine.PerMinute<=0 ||
                mine.ExistingMiner==0 && SpareEquipment(miner.ID,reserved)<=0) return null;
            mine.Tail.parameters=new[]{box.Item,0};
            mine.Tail.paramCount=2;
            var extraction=mine.Parts.Where(p=>p.desc.isBelt || p.desc.veinMiner).ToArray();
            float reach=player.mecha.buildArea-2f;
            double flow;
            var inlet=supply.ConnectPlannedOutput(box,extraction,Math.Min(mine.PerMinute,limit),mine.Stand,reach,out flow);
            if (inlet==null || flow<=0) return null;
            var production=extraction.Concat(inlet).ToArray();
            long watts; int cost;
            var power=new SurfacePower(planet,history).Plan(production,mine.Tail.lpos,mine.Stand,reach,out watts,out cost);
            if (power==null) return null;
            var all=power.Concat(production).ToArray();
            if (!ConstructionClearance.Fits(factory,all)) return null;
            return new AutoBuilder(all,mine.Stand,LayoutPlanner.ItemName(box.Item)+" 채굴 증설",known,1,
                existingMiner:mine.ExistingMiner,stockItem:box.Item,stockRate:flow,destination:box);
        }

        private bool CanFundExpansion(AutoBuilder candidate, Dictionary<int,int> original, int missing, double current)
        {
            var cost = candidate.stockBill ?? candidate.bill;
            int spent;
            double fabrication;
            if (cost == null || !QuoteExpansion(cost,original,candidate.destination.Item,null,out spent,out fabrication))
            {
                UnityEngine.Debug.Log("DSP Layout Planner site search: expansion bill changed");
                return false;
            }
            if(!LeavesRoomFor(candidate) || !ConstructionClearance.Fits(factory,candidate.steps.SelectMany(g=>g).ToArray()))
            {
                UnityEngine.Debug.Log("DSP Layout Planner site search: expansion blocked by reserved space");
                return false;
            }
            double rate=candidate.standalone ? candidate.stockRate : candidate.target;
            var path=SurfaceGround.FindPath(planet,candidate.standingPoint,factory.entityPool[candidate.destination.Entity].pos);
            // The depot can itself be an obstacle. Use distance to pickup reach
            // for the final few metres when no walk terminates at its centre.
            double back=path!=null ? path.Length : (candidate.standingPoint-factory.entityPool[candidate.destination.Entity].pos).magnitude;
            double minutes=candidate.SetupMinutes()+Math.Max(0,back-8)/(60*Math.Max(0.1f,player.mecha.walkSpeed));
            if(candidate.destination.Entity==timedInlet && candidate.steps!=null)
                minutes=RestockPlan.LeadMinutes(minutes,receivedParts,receivedAfter,candidate.steps.Sum(g=>g.Length));
            bool faster=RestockPlan.Repays(missing,current,rate,minutes+fabrication,spent);
            UnityEngine.Debug.Log("DSP Layout Planner site search: investment bill="+candidate.destination.Item+
                " invested="+spent+" outstanding="+missing+" base="+current+" added="+rate+
                " minutes="+(minutes+fabrication)+" faster="+faster);
            return faster;
        }

        private void AdvanceSupplyExpansion(long tick)
        {
            var job = supplyExpansion;
            bool supplied = false;
            try
            {
                if (job.expansionBudget.CanContinue(job, tick))
                {
                    job.Tick();
                    if (job.siteSearch != null) nextTick = tick + 1;
                    Status = summary + "\n" + job.Status + "\n" + LayoutPlanner.ItemName(job.destination.Item) + " 공급 증설 중";
                    if (!job.Complete) return;
                    supplied = job.built.Count != 0;
                }
            }
            catch (ProductionSiteUnavailable error)
            {
                var limited=error as LimitedBoxInlet;
                double retry=limited==null ? 0 : limited.Capacity;
                bool unbuilt=!job.HasCommittedConstruction && !job.standalone && job.recipe!=null;
                if(unbuilt && limited==null && job.machineId>0)
                {
                    int k=Array.IndexOf(job.recipe.Results,job.productId);
                    var machine=LDB.items.Select(job.machineId);
                    if(k>=0 && machine!=null) retry=RestockPlan.Narrower(job.target,
                        LayoutPlanner.CyclesPerMinute(machine,job.recipe)*job.recipe.ResultCounts[k]);
                }
                if(unbuilt && retry>=1 && retry+0.01<job.target)
                {
                    // Keep the original payback deadline and reservations, but
                    // change the footprint or socket rate before surveying again.
                    supplyExpansion=new AutoBuilder(job.recipe,job.productId,retry,job.machineId,job.sources,
                        true,job.inventorySources,job.plannedQuantity,job.fabricationPath,continuous:true,
                        excludedBoxes:job.excludedBoxes,destination:job.destination,reserveRate:job.reserveRate)
                        { LocalStockSearch=true,expansionBudget=job.expansionBudget };
                    job.Dispose();
                    Status=summary+"\n"+LayoutPlanner.ItemName(job.productId)+" 공급 증설 · "+
                        (limited==null ? "배치 축소" : "남은 투입구 용량 반영")+" · "+retry.ToString("0.##")+"개/분";
                    return;
                }
                UnityEngine.Debug.Log("DSP Layout Planner site search: supply rejected "+error.Message);
                if (job.HasCommittedConstruction && job.waiting.Count>0) throw;
            }
            FinishSupplyExpansion(tick, supplied);
        }

        private void FinishSupplyExpansion(long tick, bool supplied)
        {
            int item=supplyExpansion.destination.Item;
            int entity=supplyExpansion.destination.Entity;
            bool paid = supplied || supplyExpansion.HasCommittedConstruction;
            if(supplied && supplyExpansion.steps!=null && tick>expansionStarted)
            {
                timedInlet=entity;
                receivedParts=supplyExpansion.steps.Sum(g=>g.Length);
                receivedAfter=tick-expansionStarted;
            }
            supplyExpansion.Dispose();
            supplyExpansion=null;
            FactoryStock.Changed(factory);
            if (paid)
            {
                if(supplied && StarterWorkshop && item==Plate) reviewedPlates=false;
                failedExpansion.Remove(entity);
                boxWaitUntil.Remove(entity);
                RefreshBeforePlacement();
            }
            else failedExpansion[entity] = tick + 300;
            Status=summary+"\n"+LayoutPlanner.ItemName(item)+(supplied ? " 증설 완료 · 남은 소요량 재계산" : " 미착공 · 다른 조달 경로 검토");
        }
    }
}
