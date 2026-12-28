using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace DspLayoutPlanner
{
    internal sealed partial class AutoBuilder
    {
        internal PlanetaryFreight.BlockWorks BlockKit;
        private const int EmergencyCraftLimit = 4;
        private bool BulkExpedition
        {
            get { return ExpeditionEquipment && RemoteIndustry.Current!=null && bill!=null &&
                (bill.ContainsKey(2104) || bill.ContainsKey(5002) || bill.ContainsKey(ItemProto.stationCollectorId)); }
        }

        // Sum sibling branches after FabricationPlan has charged physical
        // inventory once. The graphene chain buys its own acid upstream.
        private FabricationPlan.Work[] KitLots(FabricationPlan.Work[] plan)
        {
            if(!BulkExpedition) return plan;
            var lots=new List<FabricationPlan.Work>();
            foreach(var step in plan)
            {
                var r=step.Recipe;
                if(r==null || r.Id!=24 && r.Id!=31)
                { lots.Add(step);continue; }
                var first=lots.FirstOrDefault(x=>x.Recipe!=null && x.Recipe.Id==r.Id && x.Item==step.Item);
                if(first==null) lots.Add(step);
                else
                {
                    first.Units=checked(first.Units+step.Units);
                    first.Batches=1+(first.Units-1)/r.Output;
                }
            }
            return lots.ToArray();
        }
        internal bool FiniteStudy;

        // Price the remaining level once, including shared ingredients. Quoted
        // stock never pays a recipe. PrepareSupplies rechecks each real pickup.
        internal static bool FiniteMechaBill(Dictionary<int,int> bill,Func<int,int> held,
            Func<int,int> free,Func<int,FabricationPlan.Recipe[]> recipes)
        {
            if (bill.Count==0 || bill.Values.Sum(x=>(long)x)>300) return false;
            var work=new FabricationPlan(held,recipes,id=>free(id)>0).Build(bill);
            // If a shelf holds only part of the order, require a paid path for
            // the remainder as well. Never count the same shelf twice.
            if (work.Any(w=>w.Recipe==null && w.Units>free(w.Item)))
            {
                work=new FabricationPlan(id=>held(id)+free(id),recipes,id=>false).Build(bill);
                if (work.Any(w=>w.Recipe==null)) return false;
            }
            return work.All(w=>w.Recipe!=null ? w.Recipe.Handcraft : w.Units<=free(w.Item)) &&
                work.Sum(w=>w.Recipe==null ? 0L : (long)w.Recipe.Duration*w.Batches)<=24000;
        }

        // Ore that waits inside the companion's own miners. A line that runs straight into its
        // smelters leaves nothing in any box.
        private static long MinedOre(PlanetFactory f,int ore)
        {
            var sys=f.factorySystem;
            if (ore<1001 || ore>1006 || sys==null || sys.minerPool==null) return 0;
            long sum=0;
            for (int id=1;id<sys.minerCursor;id++)
            {
                var m=sys.minerPool[id];
                if (m.id!=id || m.type!=EMinerType.Vein || m.productId!=ore || m.entityId<=0 || m.entityId>=f.entityCursor) continue;
                int units=Math.Min(SpareOre(m),PlayerStock.Free(f,m.entityId,ore,m.productCount));
                if (units>=12) sum+=units;
            }
            return sum;
        }

        internal static bool QuoteMecha(TechProto tech,Player actor,GameHistoryData h)
        {
            if (!AutomationActor.IsCompanion || tech==null || tech.IsLabTech || tech.Items==null ||
                !h.TechUnlocked(BootstrapPolicy.BasicAssembling) || !h.TechUnlocked(1111)) return false;
            long left=DysonForecast.HashesRemaining(tech,h.TechState(tech.ID));
            if (left<=0 || left>36000) return false;
            var bill=new Dictionary<int,int>();
            for (int i=0;i<tech.Items.Length;i++)
            {
                int item=tech.Items[i];
                long units=ResearchSupply.ItemsNeeded(left,tech.ItemPoints[i],actor.mecha.lab.itemPoints.GetCount(item));
                if (units>300) return false;
                bill[item]=(int)units;
            }
            var f=actor.factory;
            var stock=new Dictionary<int,int>();
            return FiniteMechaBill(bill,actor.package.GetItemCount,id=>{
                int available;
                if (!stock.TryGetValue(id,out available))
                    stock[id]=available=(int)Math.Min(300,MallStock.StudySources(f,id).Sum(b=>(long)MallStock.StudyPickup(f,b))+MinedOre(f,id));
                return available;
            },id=>FabricationRecipes(h,id,false).ToArray());
        }

        // Pay the actual installation (including the stock-fed version of
        // the same bill) in normal four-craft increments. A large footprint
        // should not trigger recursive suppliers before T1412 or while
        // commissioning the fuel feed needed to power those suppliers.
        private bool OpeningKit(Dictionary<int,int> requirements)
        {
            return bill!=null && !researchOnly && expansionBudget==null && relayDestination==null &&
                (requirements==bill || requirements==stockBill || built.Count>0) &&
                Scoped && (CommissioningPower || BootstrapPolicy.OpeningBlue(history) ||
                    EarlyMatrixConstruction && history.TechUnlocked(1111) && !history.TechUnlocked(2901) ||
                    OpeningYellow && !history.TechUnlocked(1605) ||
                    MatrixProduction && history.TechUnlocked(1605) && RemoteIndustry.Current!=null &&
                    RemoteIndustry.Current.Scaling && (requirements==bill || requirements==stockBill));
        }

        // A pair of stations can cost more unprocessed ore than fits in
        // one trip. Consume paid ingredients in dependency order before
        // requesting more. Never spend the mining or shipping kit itself.
        private bool chemistryDeferred,chemicalDepotTried;
        private int colliderRetries;
        private bool RecoverKitChemistry(ProductionSiteUnavailable error)
        {
            if (GravityRouting && ExpeditionEquipment && bill!=null && bill.ContainsKey(2310) &&
                fabrication!=null && !fabrication.HasCommittedConstruction && fabrication.CanPauseForDelivery &&
                optionalFabricationItem==0 && fabrication.TargetRecipe!=null &&
                new[]{24,31,33,66}.Contains(fabrication.TargetRecipe.ID) && colliderRetries<3)
            {
                colliderRetries++;
                UnityEngine.Debug.Log("DSP Layout Planner site search: collider retry tick="+GameMain.gameTick+
                    " part="+fabrication.TargetRecipe.ID+" reason="+error.Message);
                CloseFabrication();
                FactoryStock.Changed(factory);
                nextTick=GameMain.gameTick+120;
                return true;
            }
            if (!ExpeditionEquipment || RemoteIndustry.Current==null || !RemoteIndustry.Current.Scaling ||
                optionalFabricationItem!=0 || fabrication==null || fabrication.HasCommittedConstruction ||
                !fabrication.CanPauseForDelivery || (error.FailedRecipe!=24 && error.FailedRecipe!=31) ||
                error.UnroutedInputs==null || error.UnroutedInputs.Length==0) return false;
            var process=fabrication.TargetRecipe;
            if (process==null || (process.ID!=24 && process.ID!=31)) return false;
            if (!chemicalDepotTried)
            {
                chemicalDepotTried=true;
                var known=FactoryStock.In(factory);
                foreach (int input in error.UnroutedInputs)
                {
                    var lot=ProductionChain.DepotStudyLot(process,process.Results[0],1,known,
                        fabrication.LotSize,error.FailedRecipe,input);
                    if (lot==null) continue;
                    CloseFabrication();
                    fabrication=lot;
                    Status=summary+"\n"+LayoutPlanner.ItemName(input)+" 확보 재고로 화학 설비 공급";
                    return true;
                }
            }
            if (chemistryDeferred) return false;
            chemistryDeferred=true;
            CloseFabrication();
            return true;
        }

        private FabricationPlan.Work ReadyExpeditionStep(FabricationPlan.Work[] work, Dictionary<int,int> required)
        {
            // An empty bin must not block an unrelated paid craft on this
            // same bill. The normal forge path still charges the full recipe.
            if ((!ExpeditionEquipment && parkedItem==0) || RemoteIndustry.Current==null) return work[0];
            // Commission the chemical plants while the worker can still
            // forge the station's electronics. Use the actual kit bill.
            bool kit=ExpeditionEquipment && !chemistryDeferred && RemoteIndustry.Current.Scaling &&
                (required.ContainsKey(2104) || GravityRouting && required.ContainsKey(2310));
            if (kit)
            {
                var chemical=work.FirstOrDefault(x=>x.Recipe!=null && !x.Recipe.Handcraft &&
                    (x.Recipe.Id==24 || x.Recipe.Id==31) && x.Units>0);
                if (chemical!=null) return chemical;
            }
            // A small branch can be a fraction of a larger shared bill.
            // Buy an outstanding input before starting that fragment.
            var head=work[0];
            bool split=BulkExpedition && head.Recipe!=null && head.Recipe.Handcraft && head.Batches<=2 &&
                work.Skip(1).Any(w=>w.Recipe!=null && w.Recipe.Id==head.Recipe.Id);
            if (head.Recipe!=null && !split) return head;
            var ready=work.Skip(split ? 0 : 1).Reverse();
            if (kit) ready=ready.OrderByDescending(x=>x.Item==1206 || x.Item==1303);
            foreach (var entry in ready)
            {
                var recipe=entry.Recipe;
                if (recipe==null || !recipe.Handcraft || recipe.Output<=0 || recipe.Inputs.Length==0) continue;
                int total=BulkExpedition || BlockKit!=null ? work.Where(w=>w.Recipe!=null && w.Recipe.Id==recipe.Id).Sum(w=>w.Batches) : entry.Batches;
                int batches=Math.Min(BlockKit!=null ? 80 : BulkExpedition ? 40 : EmergencyCraftLimit,total);
                for(int k=0;k<recipe.Inputs.Length && batches>0;k++)
                {
                    int item=recipe.Inputs[k],reserve;
                    required.TryGetValue(item,out reserve);
                    batches=Math.Min(batches,(RemoteIndustry.Spendable(player,item)-reserve)/recipe.Counts[k]);
                }
                if (BulkExpedition && batches<=2 && total>batches) continue;
                if (batches<=0 || ReactorFuel.Room(player.package,LDB.items.Select(entry.Item))<batches*recipe.Output) continue;
                return new FabricationPlan.Work{Item=entry.Item,Recipe=recipe,Units=batches*recipe.Output,Batches=batches};
            }
            return split ? work.FirstOrDefault(w=>w.Recipe==null) ?? head : head;
        }
        // An extra lab is worth building only at the price of its quote,
        // which forges the parts by hand. One order that promised to save
        // 40 seconds founded five parts factories and took 110 minutes.
        internal bool AsQuoted;
        internal int FollowingStudyOrders;
        internal int CompletedBasicBelts { get { return Complete ? built.Keys.Count(p => p.item.ID == Conveyor) : 0; } }

        // Starting a belt factory after spending the last belt forces the
        // workshop to forge its own installation kit. Use the current site's
        // real bill to estimate the remaining sites before committing it.
        private bool PrepareBeltSupply(Dictionary<int,int> requirements)
        {
            int following = FollowingStudyOrders;
            FollowingStudyOrders = 0;
            int bill;
            if (following < 2 || !AutomationActor.IsCompanion || fabricationPath != null ||
                expansionBudget != null || nextStep != 0 || built.Count > 0 || savedWork != null ||
                !requirements.TryGetValue(Conveyor, out bill) || bill <= 0 ||
                !history.ItemUnlocked(Conveyor) || !history.ItemUnlocked(2011) || !history.ItemUnlocked(2101) ||
                !history.ItemUnlocked(2303) || !history.ItemUnlocked(2302)) return false;
            int held = player.package.GetItemCount(Conveyor);
            if (held < 2L * bill ||
                SpareEquipment(2303, requirements) < 2 || SpareEquipment(2011, requirements) < 6) return false;
            var known = inventorySources.Concat(FactoryStock.In(factory))
                .Where(o => FactoryStock.Available(factory,o)).GroupBy(o => o.EntityId).Select(g => g.First()).ToArray();
            var supplied=new HashSet<int>(known.Where(o=>o.SelfFed && !o.Finite && o.PerMinute>0).Select(o=>o.ItemId));
            supplied.UnionWith(MallStock.Supplied(factory).Select(b=>b.Item));
            if(supplied.Contains(Conveyor)) return false;
            // Count one supplier per missing building type, including the refinery,
            // extractor and tank needed together when the first oil line opens.
            int suppliers=requirements.Keys.Count(id=>{
                var kit=LDB.items.Select(id);
                return kit!=null && kit.IsEntity && kit.prefabDesc!=null && kit.maincraft!=null &&
                    !kit.prefabDesc.isBelt && !kit.prefabDesc.isInserter && !supplied.Contains(id) &&
                    SpareEquipment(id,requirements)<0;
            });
            var beltRecipe=LDB.items.Select(Conveyor).maincraft;
            if(beltRecipe==null) return false;
            int startup=1+beltRecipe.Items.Distinct().Count(item=>!supplied.Contains(item));
            long projected=FactoryStock.InstallationNeeds(factory).BeltDemand(bill,following+suppliers,startup);
            if (Scoped) projected=Math.Max(projected,FactoryStock.InstallationNeeds(factory).Due(Conveyor));
            if(held>=projected) return false;
            long shortage = projected - held - MallStock.CollectableCount(factory,Conveyor);
            if (shortage <= 0) return false;
            var recipe = ReadFabricationRecipes(Conveyor).FirstOrDefault();
            if (recipe == null || recipe.Output <= 0) return false;
            int units = (int)Math.Min(shortage, LDB.items.Select(Conveyor).StackSize);
            var future = new FabricationPlan.Work { Item = Conveyor, Recipe = recipe,
                Units = units, Batches = 1 + (units - 1) / recipe.Output };
            if (!TryStartFactoryStock(new[] { future }, known, requirements)) return false;
            Status = summary + "\n남은 공정 " + following + "곳 · 벨트 부족 예상, 생산 라인 먼저 건설";
            return true;
        }

        // The normal supplier pass is allowed to skip optional work while a
        // kit is reserved. Skipping a quote does not authorize routine forging.
        internal bool CommissioningPower;

        private string PlanBeforeForge(FabricationPlan.Work next, SurfaceOutlet[] known)
        {
            if(CommissioningPower && next.Item==ThermalFuelBudget.Plant)
                return "첫 발전 단지 착공 · 발전소 자동화 예약";
            var make = LDB.recipes.Select(next.Recipe.Id);
            bool unlocked = history.ItemUnlocked(2001) && history.ItemUnlocked(2011) &&
                LDB.items.dataArray.Any(item => item != null && item.prefabDesc != null &&
                    (item.prefabDesc.isAssembler || item.prefabDesc.isLab) && history.ItemUnlocked(item.ID) &&
                    LayoutPlanner.Supports(item, make));
            bool committed = AsQuoted || newLocker!=null && next.Item==CompanionLocker.Chest ||
                fabricationPath != null || next.Item == productId || next.Item == stockItem ||
                ExpeditionEquipment || savedWork != null || built.Count > 0 || OptionalReserve != null ||
                HoldsStudyInputs() || StudyFloorPart(next.Item,next.Units,next.Batches);
            bool reserved = steps != null && steps.Length > 0 &&
                (PrioritizeStudyShipment || BootstrapPolicy.BasicSupply(productId) || BootstrapPolicy.BasicSupply(stockItem));
            // Several sites can each need just two turbines. Once the belt
            // line is running, count the kit already forged on this planet
            // before treating another small order as a startup exception.
            bool repeated = reserved && !committed && history.ItemUnlocked(2101) &&
                FactoryStock.InstallationNeeds(factory).Repeated(next.Item, next.Units, EmergencyCraftLimit * next.Recipe.Output) &&
                (known.Any(o => o.ItemId == Conveyor && o.SelfFed && o.PerMinute > 0) ||
                 MallStock.Supplied(factory).Any(box => box.Item == Conveyor));
            bool bulkPart = reserved && !committed && (next.Batches > EmergencyCraftLimit || repeated) &&
                (make.Type == ERecipeType.Smelt || make.Type == ERecipeType.Assemble);
            string reason = BootstrapPolicy.ForgeException(unlocked, buildingFirstMine, committed || reserved && !bulkPart,
                deferredFactoryStock.Contains(next.Item));
            if (reason != null) return reason;

            // One final small, self-fed line even for a one-unit order.
            // A child owns its kit: it cannot recursively order itself.
            double initial=next.Item==1101 && researchOnly ? FactoryLoad.OpeningPlates(player,1) : 1;
            double allowed;
            if(factoryRateLimits.TryGetValue(next.Item,out allowed)) initial=Math.Min(initial,allowed);
            try
            {
                var proposal = new ProductionChain(Phase, make, next.Item, initial, known, next.Units, new HashSet<int> { next.Item },
                    true, true, stockFinalProduct: history.ItemUnlocked(2101) && !LDB.items.Select(next.Item).IsFluid)
                { LocalStockSearch = PrioritizeStudyShipment };
                if (bulkPart && !proposal.FitsInstallationOrder(repeated))
                {
                    // The parent already reserved a kit. Do not recursively
                    // commission another kit to repay a small shortfall.
                    proposal.Dispose();
                    deferredFactoryStock.Add(next.Item);
                    return BootstrapPolicy.ForgeException(true, false, true, true);
                }
                proposal.PrepareInstallation(next.Units);
                fabrication = proposal;
                optionalFabricationItem = next.Item;
                optionalFabricationRate = proposal.PlannedRate;
                Status = summary + "\n" + LayoutPlanner.ItemName(next.Item) + " 소규모 자동 생산 준비 중";
                return null;
            }
            catch (ProductionSiteUnavailable error)
            {
                DeferFactoryStock(next.Item, initial, error);
                if(initial>1) return null;
                return BootstrapPolicy.ForgeException(true, false, false, true);
            }
        }

        private bool HasWorkshopAssembler()
        {
            var system = factory.factorySystem;
            for (int i = 1; i < system.assemblerCursor; i++)
            {
                var machine = system.assemblerPool[i];
                if (machine.id == i && machine.recipeId > 0 && machine.recipeExecuteData != null &&
                    machine.recipeExecuteData.products != null && machine.recipeExecuteData.products.Any(id => Array.IndexOf(BootstrapPolicy.Workshop, id) >= 0))
                {
                    var recipe = LDB.recipes.Select(machine.recipeId);
                    if (recipe != null && recipe.Type == ERecipeType.Assemble) return true;
                }
            }
            return false;
        }

        // A stack extension commits one lab to a specific lower floor. The
        // placement estimate only budgets for that floor. Preserve the normal
        // inventory pickup and component lines, then finish the reserved kit.
        // The upper-floor estimate prices one lab and its power. Follow its
        // paid bill for small components. Recording the actual craft still
        // lets the expansion planner provision recurring demand afterwards.
        private BuildPreview StudyFloor()
        {
            if (!AutomationActor.IsCompanion || steps==null) return null;
            foreach(var batch in steps)
                foreach(var part in batch)
                    if ((part.item.ID==2901 || part.item.ID==2902) && LabStack.IsUpper(part) &&
                        part.parameters!=null && part.paramCount>0 && part.parameters[0]==2) return part;
            return null;
        }

        private bool StudyFloorPart(int item,long count,long batches)
        {
            if (batches>EmergencyCraftLimit) return false;
            var floor=StudyFloor();
            if (floor==null) return false;
            if (floor.item.ID==item) return count==1;
            var bill=floor.item.maincraft;
            int i=bill==null ? -1 : Array.IndexOf(bill.Items,item);
            return i>=0 && count<=bill.ItemCounts[i];
        }

        private bool TryStartFactoryStock(FabricationPlan.Work[] work, SurfaceOutlet[] known, Dictionary<int,int> requirements)
        {
            if (AsQuoted || newLocker!=null || buildingFirstMine || miningOnly || relayDestination != null && relayDestination.Upstream != null) return false;
            // A permanent supplier would itself need the import terminal
            // being commissioned. Reserve its bill and run finite batches.
            if (ExpeditionEquipment && RemoteIndustry.Current!=null) return false;
            // A child line already owns the upstream supply plan. Its unpaid construction
            // bill may need the same belts, sorters or machines that it is about to produce.
            bool automate = AutomationActor.IsCompanion;
            if (automate && fabricationPath != null) return false;
            // A cube producer occupies a lab slot before there is a research
            // lab. Keep both opening kits on the reserved shipment path.
            // PlanBeforeForge still evaluates bulk and repeated equipment.
            bool firstBlueKit = automate && this.steps != null && this.steps.Length > 0 &&
                (OpeningResearchLab || EarlyMatrixConstruction && factory.factorySystem.labCursor <= 1);
            bool starterOnly=false;
            if (automate)
            {
                int unlocked=(history.ItemUnlocked(2302)?1:0) | (history.ItemUnlocked(2303)?2:0) |
                    (history.ItemUnlocked(2001)?4:0) | (history.ItemUnlocked(2011)?8:0);
                if (productionUnlocks>=0 && productionUnlocks!=unlocked)
                {
                    deferredFactoryStock.Clear();
                    factoryRateLimits.Clear();
                }
                productionUnlocks=unlocked;
            }
            if (automate && (ExpeditionEquipment || this.steps != null && this.steps.Length > 0))
            {
                // The current construction job takes precedence if we cannot even
                // start another production cell. Reserve what this job has already
                // collected, or planning its supplier will consume its own kit.
                if (SpareEquipment(2001, requirements) < 4 || SpareEquipment(2011, requirements) < 2 ||
                    SpareEquipment(2302, requirements) < 1 && SpareEquipment(2303, requirements) < 1)
                {
                    // A missing spare machine must not turn a large order
                    // into handcrafts. Build one upstream component line.
                    // Its child can handcraft only its own installation kit.
                    if (ExpeditionEquipment || HoldsStudyInputs() || savedWork!=null || built.Count>0 ||
                        OptionalReserve!=null || !history.ItemUnlocked(2001) || !history.ItemUnlocked(2011) ||
                        !history.ItemUnlocked(2302) || !history.ItemUnlocked(2303) ||
                        BootstrapPolicy.BasicSupply(productId) || BootstrapPolicy.BasicSupply(stockItem)) return false;
                    starterOnly=true;
                }
            }
            if (automate && SupportRequest!=null) starterOnly=true;
            if (!automate && stockItem != 0) return false;
            // Finish the small research and construction bills that unlock and install the first workshop.
            // Its ingredient lines are already in the production plan. Recursing here delays the first assembler.
            if (researchOnly && !BootstrapPolicy.Technologies.All(history.TechUnlocked) &&
                (!automate || !history.ItemUnlocked(2302) || !history.ItemUnlocked(2303)) ||
                fabricationPath != null && fabricationPath.Any(id => Array.IndexOf(BootstrapPolicy.Workshop, id) >= 0) &&
                !HasWorkshopAssembler()) return false;
            // The gear assembler comes online before the belt assembler. During that interval the
            // same unpaid belts and sorters are still needed to finish the first construction supply line.
            if (fabricationPath != null && fabricationPath.Contains(2001) &&
                !known.Any(o => o.ItemId == 2001 && o.SelfFed && o.PerMinute > 0) &&
                !MallStock.Supplied(factory).Any(b => b.Item == 2001))
                return false;
            ItemProto[] equipment = LDB.items.dataArray.Where(proto => proto != null && proto.prefabDesc != null &&
                history.ItemUnlocked(proto.ID)).ToArray();
            if (!equipment.Any(proto => proto.prefabDesc.isBelt) || !equipment.Any(proto => proto.prefabDesc.isInserter))
                return false;
            bool mallReady = history.ItemUnlocked(2101) && (known.Any(o => o.ItemId == 2001 && o.SelfFed && o.PerMinute > 0) ||
                MallStock.Supplied(factory).Any(b => b.Item == 2001));
            foreach (var group in work.GroupBy(step => step.Item)
                .OrderBy(steps => starterOnly ? BootstrapPolicy.SupplyPriority(steps.Key) :
                    automate && requirements.ContainsKey(steps.Key) ? -1 :
                    steps.Key == BootstrapPolicy.Magnet ? 0 : BootstrapPolicy.FactoryFirst(steps.Key) ? 1 : 2)
                .ThenByDescending(steps => steps.Sum(step => step.Recipe == null ? 0 : (long)step.Batches * step.Recipe.Duration)))
            {
                int itemId = group.Key;
                if(CommissioningPower && itemId==ThermalFuelBudget.Plant) continue;
                if (automate && StudyFloorPart(itemId,group.Sum(step=>(long)step.Units),group.Sum(step=>(long)step.Batches))) continue;
                if (firstBlueKit && Array.IndexOf(BootstrapPolicy.Equipment,itemId)>=0 &&
                    group.Sum(step=>(long)step.Batches)<=EmergencyCraftLimit) continue;
                if (starterOnly && BootstrapPolicy.SupplyPriority(itemId)==int.MaxValue) continue;
                if (starterOnly && PrioritizeStudyShipment && !BootstrapPolicy.BasicSupply(itemId)) continue;
                bool first = BootstrapPolicy.FactoryFirst(itemId);
                if (itemId == productId || itemId == stockItem || deferredFactoryStock.Contains(itemId) || group.All(step => step.Recipe == null) ||
                    fabricationPath != null && (!first || fabricationPath.Contains(itemId) ||
                    itemId != BootstrapPolicy.Magnet && fabricationPath.Contains(BootstrapPolicy.Magnet) &&
                    !known.Any(o => o.ItemId == BootstrapPolicy.Magnet && !o.Finite && o.PerMinute > 0)))
                    continue;
                ItemProto item = LDB.items.Select(itemId);
                if (item == null)
                    continue;
                PrefabDesc desc = item.prefabDesc;
                RecipeProto make = item.maincraft;
                if (make == null || !LayoutPlanner.HasMaterialStreams(make) || !history.RecipeUnlocked(make.ID))
                    continue;
                int output = Array.IndexOf(make.Results, item.ID);
                ItemProto machine = equipment.Where(proto => (proto.prefabDesc.isAssembler || proto.prefabDesc.isLab) && LayoutPlanner.Supports(proto, make))
                    .OrderBy(proto => proto.Grade).ThenBy(proto => proto.ID).FirstOrDefault();
                if (output < 0 || machine == null)
                    continue;
                int units = group.Sum(step => step.Units);
                int perCycle = make.ResultCounts[output];
                int batches = 1 + (units - 1) / perCycle;
                double cycles = LayoutPlanner.CyclesPerMinute(machine, make);
                long future = 0;
                if (campaignDemand != null)
                    campaignDemand.TryGetValue(itemId, out future);
                bool recurring = desc != null && (desc.isBelt || desc.isInserter || desc.isAssembler || desc.isLab ||
                    desc.isStation || desc.isPowerGen || SurfaceSupply.IsMiner(item));
                if (!automate && !first && !BootstrapPolicy.UseFactory(batches, make.TimeSpend, player.mecha.replicateSpeed, cycles, future / perCycle, recurring))
                    continue;
                double existing = FactoryExpansion.Available(itemId, known, factory);
                if (starterOnly && (existing>0 || known.Any(o=>o.ItemId==itemId && o.SelfFed && !o.Finite) ||
                    MallStock.Supplied(factory).Any(box=>box.Item==itemId))) continue;
                double rate = FactoryExpansion.Rate(make, itemId, Math.Max(units, future), existing);
                if (automate && rate < 1) rate = Math.Max(1, Math.Min(cycles * perCycle, units));
                bool permanent = (mallReady || automate && item.ID == Conveyor && history.ItemUnlocked(2101)) &&
                    !item.IsFluid && item.StackSize > 0;
                if ((recurring || permanent) && existing <= 0 && history.ItemUnlocked(2101))
                {
                    var supply = new SurfaceSupply(planet, history, known.Where(o => o.SelfFed && !o.Finite).ToArray());
                    rate = Math.Min(rate, Math.Max(1, supply.FirstWorkshopRate(make, itemId, rate)));
                }
                if(automate && itemId==1101 && existing<=0 && researchOnly)
                    rate=FactoryLoad.OpeningPlates(player,rate);
                if (rate < 1) continue;
                double retryRate;
                if (factoryRateLimits.TryGetValue(itemId, out retryRate))
                    rate = Math.Min(rate, retryRate);
                while (!deferredFactoryStock.Contains(itemId))
                {
                    try
                    {
                        var path = fabricationPath == null ? new HashSet<int>() : new HashSet<int>(fabricationPath);
                        path.Add(item.ID);
                        // A commissioned parts factory keeps supplying its own warehouse after
                        // the construction or research order which paid for it has finished.
                        long quantity = permanent ? Math.Max(units, MallStock.Target(item.ID)) : units;
                        bool scienceDepot = make.Type == ERecipeType.Research && MallStock.NeedsDepot(factory, item.ID);
                        fabrication = new ProductionChain(Phase, make, item.ID, rate, known, quantity, path, true, permanent || automate,
                            stockFinalProduct: permanent || scienceDepot) { LocalStockSearch = PrioritizeStudyShipment };
                        if (automate) fabrication.PrepareInstallation(units);
                        optionalFabricationItem = itemId;
                        optionalFabricationRate = fabrication.PlannedRate;
                        if (automate) Status=summary+"\n"+LayoutPlanner.ItemName(itemId)+" 자동 생산 라인 준비 중";
                        return true;
                    }
                    catch (ProductionSiteUnavailable error) { rate = DeferFactoryStock(itemId, rate, error); }
                }
            }
            return false;
        }

        private bool PrioritizeStudyShipment
        {
            get
            {
                // A laboratory can be requested directly by the research
                // controller, before a matrix chain has an inlet to reserve.
                // Funded study stages can still have in-flight belt inputs even if
                // no station or already packed ingredient identifies the shipment.
                return AutomationActor.IsCompanion && (OpeningResearchLab || EarlyMatrixConstruction || StudyTransfers!=null || ShipmentStudy > 0 || StudyFloor()!=null ||
                    researchOnly && activeResearch != null && activeResearch.IsLabTech || HoldsStudyInputs());
            }
        }

        private double DeferFactoryStock(int item, double rate, ProductionSiteUnavailable error)
        {
            // A finite study shipment may still have an unfinished inlet.
            // Give its optional kit supplier one minimum-rate attempt rather
            // than repeating a whole-planet survey for every halved rate.
            double reduced = BootstrapPolicy.SurveyRetry(rate, PrioritizeStudyShipment,
                error.SurveyInputs, error.SurveyMachines, error.SurveyConnections, error.NoPoweredDepot);
            if (rate <= 1 && AutomationActor.IsCompanion && fabricationPath == null && SupportRequest == null &&
                !buildingFirstMine && !miningOnly && !ExpeditionEquipment && steps != null && steps.Length == 0 && !researchOnly)
                throw new LocalSupplyNeeded(LayoutPlanner.ItemName(item) + " 자동화 대기 · " + error.Message + " · 30초 뒤 재시도");
            if (rate <= 1 && BootstrapPolicy.FactoryFirst(item) && !AutomationActor.IsCompanion)
                throw new ProductionSiteUnavailable(LayoutPlanner.ItemName(item) + " 자동 생산 설비를 세울 수 없습니다. " + error.Message);
            if (rate <= 1)
                deferredFactoryStock.Add(item);
            else
                factoryRateLimits[item] = reduced;
            Debug.Log("DSP Layout Planner factory stock " + LayoutPlanner.ItemName(item) + " at " + rate.ToString("0.##") +
                "/min: " + error.Message);
            return reduced;
        }

        private void CloseFabrication()
        {
            if (BlockKit==null && fabrication.Complete && optionalFabricationItem > 0 && !BulkExpedition &&
                (AutomationActor.IsCompanion || !BootstrapPolicy.FactoryFirst(optionalFabricationItem)))
                deferredFactoryStock.Add(optionalFabricationItem);
            fabrication.Dispose();
            fabrication = null;
            optionalFabricationItem = 0;
            RefreshBeforePlacement();
        }
    }
}
