using System;
using System.Collections.Generic;
using System.Linq;

namespace DspLayoutPlanner
{
    internal sealed partial class DysonResearch
    {
        private readonly ResearchSupply.FinishWindow finishWindow=new ResearchSupply.FinishWindow();

        // This decision only postpones starting an upstream construction project.
        // Existing construction, power and direct belt repairs keep running.
        private bool FinishingStudy(long tick)
        {
            if(active==null || !active.IsLabTech || active.Items==null ||
                active.ID!=history.currentTech || !studyStalled || player.factory!=home.factory) return false;
            int color=0;
            long need=0;
            foreach(int id in active.Items)
            {
                long count=MissingItems(active,id)-ResearchStock(id);
                if(count<=0) continue;
                if(color!=0 || count>2*ResearchSupply.DeliveryBatch) return false;
                color=id; need=count;
            }
            if(color==0) return false;
            var sys=player.factory.factorySystem;
            for(int i=1;i<sys.labCursor;i++)
            {
                var labUnit=sys.labPool[i];
                if(labUnit.id!=i || labUnit.researchMode || labUnit.replicating) continue;
                var target=CompanionSupport.MatrixRequest(player.factory,labUnit,false);
                if(target==null || labUnit.recipeExecuteData.products[0]!=color) continue;
                int amount=MatrixInputCount(labUnit,target.Item,need);
                if(amount<=0) continue;
                long ready=MallStock.StudySources(player.factory,target.Item)
                    .Sum(b=>(long)b.PickupCount(player.factory));
                if(ready==0)
                {
                    var finished=StudySurplus.Find(player.factory,target.Item,player.position);
                    if(finished!=null) ready=finished.Available;
                }
                if(finishWindow.PreferDelivery(active.ID,color,need,amount,ready,tick)) return true;
            }
            return false;
        }

        private sealed class DepotAttempt
        {
            internal long Units, Recheck;
            internal SiteConflict Conflict;
        }

        private readonly Dictionary<Tuple<int,int,int>,DepotAttempt> depotAttempts =
            new Dictionary<Tuple<int,int,int>,DepotAttempt>();

        // Only replace the blocked recipe/input pair. The rest of the tree keeps its
        // working exports. A depot reservation consumes nothing until the worker
        // reaches the source, and never counts as perpetual output.
        private bool TryStudyDepot(ProductionSiteUnavailable error)
        {
            if(!AutomationActor.IsCompanion || chain==null || chain.IsCarriedStudyLot ||
                chain.HasCommittedConstruction || !chain.CanPauseForDelivery || active==null ||
                !active.IsLabTech || active.ID!=history.currentTech || active.Items==null ||
                !active.Items.Contains(lineItem) || !history.ItemUnlocked(2101)) return false;
            // A belt line makes this colour already. A second one without a site has
            // to become smaller: a workshop filled by hand takes the very walks that
            // every other line is built with.
            if (lineItem<=6002 && lineRate>1 && !chain.IsCarriedStudyLot && MatrixSupply(lineItem,KnownSources())>=5)
            {
                UnityEngine.Debug.Log("DSP Layout Planner site search: no hand lot product="+lineItem+" rate="+lineRate.ToString("0.##")+
                    " belt="+MatrixSupply(lineItem,KnownSources()).ToString("0.#")+" tick="+GameMain.gameTick);
                return false;
            }
            if (chain.RecurringMatrix && error.Diagnostic!=null && error.Diagnostic.Connected>0) return false;
            if (chain.RecurringMatrix && lineItem==6005 && CommissioningGravity()) return false;
            var failure=error.UnroutedInputs!=null && error.UnroutedInputs.Length>0 ? error : chain.BlockedStudyInput;
            if(failure==null || failure.FailedRecipe==0) return false;
            long missing=MissingItems(active,lineItem)-ResearchStock(lineItem);
            if(missing<=0) return false;
            var known=KnownSources();
            long tick=GameMain.gameTick, maximum=Math.Min(missing,ResearchSupply.DeliveryBatch);
            foreach(int input in failure.UnroutedInputs)
            {
                long stock=MallStock.CollectableCount(player.factory,input);
                if(stock<=0) continue;
                var key=Tuple.Create(lineItem,failure.FailedRecipe,input);
                DepotAttempt prior;
                if(depotAttempts.TryGetValue(key,out prior) && tick<prior.Recheck &&
                    Math.Min(maximum*4,stock)<=prior.Units &&
                    (prior.Conflict==null || !prior.Conflict.Changed(player.factory,known))) continue;
                depotAttempts[key]=new DepotAttempt { Units=Math.Min(maximum*4,stock), Recheck=tick+3600,
                    Conflict=failure.Conflict };
                double rate=Math.Max(1,Math.Min(30,lineRate));
                var lot=ProductionChain.DepotStudyLot(chain.TargetRecipe,lineItem,rate,known,maximum,
                    failure.FailedRecipe,input);
                if(lot==null && rate>1) lot=ProductionChain.DepotStudyLot(chain.TargetRecipe,lineItem,1,known,
                    maximum,failure.FailedRecipe,input);
                if(lot==null) continue;
                if(lot.LotSize<Math.Min(4,maximum)) { lot.Dispose(); continue; }
                lot.StudyTech=active.ID;
                lot.StudyStartHashes=history.TechState(active.ID).hashUploaded;
                lot.StudyDemand=missing;
                chain.Dispose();
                chain=lot;
                lineRate=lot.PlannedRate;
                optionalMatrix=lineItem;
                siteReview.Clear();
                Status=LayoutPlanner.ItemName(input)+" 공급 경로 변경 · 별도 투입 창고로 "+
                    LayoutPlanner.ItemName(lineItem)+" "+lot.LotSize+"개 생산 준비";
                UnityEngine.Debug.Log("DSP Layout Planner site search: reroute study="+active.ID+
                    " product="+lineItem+" recipe="+failure.FailedRecipe+" input="+input+
                    " surplus="+stock+" lot="+lot.LotSize);
                return true;
            }
            return false;
        }
    }
}
