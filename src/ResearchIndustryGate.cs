using System;
using System.Collections.Generic;
using System.Linq;

namespace DspLayoutPlanner
{
    // Cost the same finite production order that a matrix constructor would receive.
    // Nothing is submitted to a factory, ordered from a station or enqueued for research.
    internal sealed class ResearchIndustryGate
    {
        internal sealed class Stage
        {
            internal int[] Research;
            internal double Minutes;
        }

        internal int Item;
        internal Stage[] Stages;
        internal int[] Research;

        internal double FirstDelivery(Dictionary<int,double> completedAt)
        {
            double available = 0;
            foreach (Stage stage in Stages)
            {
                foreach (int id in stage.Research)
                {
                    double release;
                    if (!completedAt.TryGetValue(id,out release)) return double.PositiveInfinity;
                    available = Math.Max(available,release);
                }
                available += stage.Minutes;
            }
            return available;
        }

        internal static TechProto[] ComponentResearch(Player player, TechProto study, SurfaceOutlet[] outlets)
        {
            if (study == null || study.IsLabTech || study.Items == null || study.Items.Length == 0)
                return new TechProto[0];
            var history=GameMain.history;
            var factory=player.factory;
            long hashes=DysonForecast.HashesRemaining(study,history.TechState(study.ID));
            var bill=new Dictionary<int,int>();
            for (int i=0;i<study.Items.Length;i++)
            {
                int item=study.Items[i];
                long count=ResearchSupply.ItemsNeeded(hashes,study.ItemPoints[i],player.mecha.lab.itemPoints.GetCount(item));
                if (count>0) bill[item]=(int)Math.Min(int.MaxValue,count);
            }
            Func<int,int> stock=item=>(int)Math.Min(int.MaxValue,(long)player.package.GetItemCount(item)+MallStock.CollectableCount(factory,item));
            if (bill.Count==0 || bill.All(entry=>stock(entry.Key)>=entry.Value)) return new TechProto[0];
            var supply=new SurfaceSupply(factory.planet,history,outlets);
            var options=new Dictionary<int,FabricationPlan.Recipe[]>();
            var fabrication=new FabricationPlan(stock,item=>{
                FabricationPlan.Recipe[] choices;
                if(options.TryGetValue(item,out choices)) return choices;
                choices=AutoBuilder.FabricationRecipes(history,item,true).ToArray();
                if(choices.Length==0)
                {
                    var proto=LDB.items.Select(item);
                    if(proto!=null && proto.recipes!=null)
                        choices=proto.recipes.Where(r=>LayoutPlanner.HasMaterialStreams(r) && r.preTech!=null && r.Results.Contains(item) &&
                            (r.Handcraft && r.Results.Length==1 || r==proto.maincraft)).Select(r=>new FabricationPlan.Recipe{
                                Id=r.ID,Output=r.ResultCounts[Array.IndexOf(r.Results,item)],Duration=r.TimeSpend,
                                Handcraft=r.Handcraft && r.Results.Length==1,Inputs=r.Items,Counts=r.ItemCounts}).ToArray();
                }
                return options[item]=choices;
            },item=>supply.HasOre(item) || supply.HasOil(item) || supply.HasWater(item) ||
                FactoryExpansion.Available(item,outlets,factory)>0 ||
                MallStock.Reserves(factory).Any(box=>box.Item==item && FactoryStock.BoxRate(factory,box.Entity)>0),true);
            return fabrication.Build(bill).Where(step=>step.Recipe!=null && !history.RecipeUnlocked(step.Recipe.Id))
                .Select(step=>LDB.recipes.Select(step.Recipe.Id).preTech)
                .Where(tech=>tech!=null && tech.ID!=study.ID && !history.TechUnlocked(tech.ID)).Distinct().ToArray();
        }
    }

    internal sealed partial class ProductionChain
    {
        internal ResearchIndustryGate DescribeStudyLot(Player player)
        {
            var history = GameMain.history;
            var stages = new List<ResearchIndustryGate.Stage>();
            var supply = new SurfaceSupply(factory.planet,history,inventorySources,includeLocked:true);
            var bill = new Dictionary<int,int>();
            var collected = new HashSet<int>();
            foreach (var order in plan)
            {
                var gates = new HashSet<int>();
                var recipe = LDB.recipes.Select(order.Recipe.Id);
                var machine = LDB.items.Select(order.Recipe.MachineId);
                if (!history.RecipeUnlocked(recipe.ID) && recipe.preTech != null) gates.Add(recipe.preTech.ID);
                var parts = new Dictionary<int,int>();
                ConstructionBudget.Add(parts,machine,order.Machines);
                int streams = recipe.Items.Length + recipe.Results.Length;
                ConstructionBudget.Add(parts,LDB.items.Select(2011),streams * order.Machines);
                ConstructionBudget.Add(parts,LDB.items.Select(2001),4 * streams * order.Machines);
                double transit = 0;
                foreach (int input in recipe.Items)
                {
                    if (order.Sources.Any(child => child.Product == input) || order.InstalledInputs.ContainsKey(input)) continue;
                    if (order.PackedInputs.Contains(input))
                    {
                        long allocated;
                        if (!collected.Add(input) || !packedBacklog.TryGetValue(input,out allocated)) continue;
                        long missing = allocated - player.package.GetItemCount(input) - MallStock.CollectableCount(factory,input);
                        if (missing <= 0) continue;
                        double travel = RemoteProcurement.EstimateMinutes(factory,input,missing);
                        if (double.IsInfinity(travel)) continue;
                        transit += travel;
                        if (OreExpedition.CanImport(factory,input) && StationSupply.SourcePlanet(factory.planet,input) == null)
                            foreach (var tech in OreExpedition.NeededResearch(history,player.mecha)) gates.Add(tech.ID);
                    }
                    else if (supply.OutletCapacity(input) <= 0)
                        ConstructionBudget.Add(parts,supply.ExtractorFor(input),1);
                }
                foreach (var part in parts)
                {
                    var item = LDB.items.Select(part.Key);
                    if (!history.ItemUnlocked(part.Key) && item.maincraft != null && item.maincraft.preTech != null)
                        gates.Add(item.maincraft.preTech.ID);
                    int prior;
                    bill.TryGetValue(part.Key,out prior);
                    bill[part.Key] = prior + part.Value;
                }
                // Each stage needs a native manufacturing cycle before it has a product to pass on.
                stages.Add(new ResearchIndustryGate.Stage { Research=gates.OrderBy(id=>id).ToArray(),
                    Minutes=transit + ConstructionBudget.PlacementMinutes(parts.Values.Sum()) + 1.0/order.Recipe.CyclesPerMinute });
            }
            bool covered;
            double kit = new ConstructionBudget(player,supply).Estimate(bill,out covered);
            if (covered && !double.IsInfinity(kit))
                stages[0].Minutes += Math.Max(0,kit-ConstructionBudget.PlacementMinutes(bill.Values.Sum()));
            return new ResearchIndustryGate {Item=product,Stages=stages.ToArray(),Research=stages.SelectMany(s=>s.Research).Distinct().ToArray()};
        }
    }

    internal sealed partial class DysonResearch
    {
        private ResearchIndustryGate industryGate;
        private long nextIndustryGateQuote;
        private readonly Dictionary<int,TechProto[]> componentStudyGates=new Dictionary<int,TechProto[]>();
        private long componentGateTick=-1;
        private SurfaceOutlet[] componentSources;

        private TechProto[] ComponentStudyGates(TechProto tech)
        {
            if (componentGateTick!=GameMain.gameTick)
            {
                componentStudyGates.Clear();
                componentSources=null;
                componentGateTick=GameMain.gameTick;
            }
            TechProto[] gates;
            if (!componentStudyGates.TryGetValue(tech.ID,out gates))
            {
                if (componentSources==null) componentSources=KnownSources();
                gates=ResearchIndustryGate.ComponentResearch(player,tech,componentSources);
                componentStudyGates.Add(tech.ID,gates);
            }
            return gates;
        }

        private void QuoteNextMatrix(SurfaceOutlet[] known)
        {
            long tick = GameMain.gameTick;
            if (tick < nextIndustryGateQuote && (industryGate == null || !industryGate.Research.Any(history.TechUnlocked))) return;
            industryGate = null;
            nextIndustryGateQuote = tick + 600;
            if (!BootstrapPolicy.Technologies.All(history.TechUnlocked)) return;
            // Price only the nearest cold tier. Beyond it, no physical operating condition
            // exists yet to justify enumerating several end-game production chains per candidate.
            foreach (int item in LabComponent.matrixIds)
            {
                if (item <= 0 || StoredMatrixPoints(item) >= 3600L * ResearchSupply.DeliveryBatch ||
                    MatrixSupply(item,known) > 0) continue;
                if (item == LabComponent.matrixIds[0]) return;
                var recipe = LDB.items.Select(item).maincraft;
                if (recipe == null) return;
                try
                {
                    using (var batch = new ProductionChain(recipe,item,1,known,ResearchSupply.DeliveryBatch))
                        industryGate = batch.DescribeStudyLot(player);
                    var pending = new Stack<int>(industryGate.Research);
                    var visited = new HashSet<int>();
                    while (pending.Count > 0)
                    {
                        int id = pending.Pop();
                        if (history.TechUnlocked(id) || !visited.Add(id)) continue;
                        var tech = LDB.techs.Select(id);
                        if (tech.Items.Contains(item)) { industryGate = null; break; }
                        foreach (int prior in tech.PreTechs.Concat(tech.PreTechsImplicit)) pending.Push(prior);
                    }
                }
                catch (ProductionSiteUnavailable) { }
                return;
            }
        }
    }
}
