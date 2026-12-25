using System;
using System.Collections.Generic;

namespace DspLayoutPlanner
{
    // A snapshot taken at a construction boundary. It deliberately includes starved
    // consumers: a shortage depresses the observed throughput of both sides.
    internal sealed class FactoryLoad
    {
        private readonly Dictionary<int,double> made=new Dictionary<int,double>();
        private readonly Dictionary<int,double> used=new Dictionary<int,double>();

        internal FactoryLoad(PlanetFactory factory)
        {
            var system=factory.factorySystem;
            for(int i=1;i<system.assemblerCursor;i++)
            {
                var a=system.assemblerPool[i];
                if(a.id==i && a.recipeId>0 && a.entityId>0 && a.entityId<factory.entityCursor)
                    Include(LDB.items.Select(factory.entityPool[a.entityId].protoId),LDB.recipes.Select(a.recipeId));
            }
            for(int i=1;i<system.labCursor;i++)
            {
                var lab=system.labPool[i];
                if(lab.id==i && !lab.researchMode && lab.recipeId>0 && lab.entityId>0 && lab.entityId<factory.entityCursor)
                    Include(LDB.items.Select(factory.entityPool[lab.entityId].protoId),LDB.recipes.Select(lab.recipeId));
            }
        }

        // The first two assemblers draw plates simultaneously. Their load
        // is already knowable while making the research kit for assembly.
        internal static double OpeningPlates(Player owner,double requested)
        {
            var load=new FactoryLoad(owner.factory);
            if(load.Production(1101)>0) return requested;
            var assembler=LDB.items.Select(2303);
            if(load.Production(1201)<=0) load.Include(assembler,LDB.items.Select(1201).maincraft);
            if(load.Production(2001)<=0) load.Include(assembler,LDB.items.Select(2001).maincraft);
            long stock=owner.package.GetItemCount(1101)+MallStock.CollectableCount(owner.factory,1101);
            return Math.Max(requested,load.Shortfall(1101,stock,2*LDB.items.Select(1101).StackSize));
        }

        internal void Include(ItemProto machine, RecipeProto recipe)
        {
            if(machine==null || recipe==null || !LayoutPlanner.HasMaterialStreams(recipe)) return;
            double cycles=LayoutPlanner.CyclesPerMinute(machine,recipe);
            if(cycles<=0 || double.IsInfinity(cycles)) return;
            for(int i=0;i<recipe.Items.Length;i++)
                used[recipe.Items[i]]=Demand(recipe.Items[i])+cycles*recipe.ItemCounts[i];
            for(int i=0;i<recipe.Results.Length;i++)
                made[recipe.Results[i]]=Production(recipe.Results[i])+cycles*recipe.ResultCounts[i];
        }

        internal double Production(int item) { double rate; return made.TryGetValue(item,out rate)?rate:0; }
        internal double Demand(int item) { double rate; return used.TryGetValue(item,out rate)?rate:0; }

        internal double Shortfall(int item, long stock, int reserve)
        {
            return RestockPlan.Shortfall(Production(item),Demand(item),stock,reserve);
        }
    }
}
