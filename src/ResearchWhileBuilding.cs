using System;
using System.Linq;

namespace DspLayoutPlanner
{
    internal sealed partial class DysonResearch
    {
        private int automaticStudy, temporaryStudy;
        private long nextTemporarySurvey, nextTemporaryPickup;
        private SurfaceWalk matrixPickup;
        private MallStock.Box matrixBox;
        private bool enabledTemporarySupply;

        internal int SuggestedStudy()
        {
            if(technologies!=null)
                foreach(var t in technologies)
                    if(t!=null && !ResearchDone(t) && history.CanEnqueueTech(t.ID)) return t.ID;
            return 0;
        }
        internal bool AcceptStudy(int id)
        {
            if(history.techQueueLength!=0 || history.currentTech!=0 || !history.CanEnqueueTech(id)) return false;
            QueueAutomaticStudy(id);
            return history.TechInQueue(id);
        }
        internal bool HelpBoundary()
        {
            return (bench==null || !bench.FinishingKit) && currentBatch==null && !fetchingResearchStock && expedition==null && labBuilder==null &&
                (chain==null || chain.CanPauseForDelivery && !chain.HasCommittedConstruction) &&
                (research==null || research.CanPauseForDelivery && !research.HasCommittedConstruction && !research.CarryingLabCargo) &&
                (expansion.Job==null || expansion.CanYieldToStudy);
        }
        private void QueueAutomaticStudy(int id)
        {
            history.EnqueueTech(id);
            if (history.currentTech != id) return;
            automaticStudy = id;
            ConstructionRecovery.StudyQueue(game, id, 0);
        }

        private void RestoreStudyQueue()
        {
            automaticStudy = ConstructionRecovery.StudyQueue(game, out temporaryStudy);
            // Re-evaluate the real stock and restore the partially built plant from its
            // own receipts. The native history retains both technologies' uploaded hashes.
            EndTemporaryStudy();
        }

        private void EndTemporaryStudy()
        {
            if (matrixPickup != null) { matrixPickup.Dispose(); matrixPickup = null; }
            matrixBox = null;
            if (temporaryStudy == 0) return;
            if (!queueEdited && history.currentTech == temporaryStudy && history.techQueueLength == 2 &&
                history.techQueue[0] == temporaryStudy && history.techQueue[1] == automaticStudy)
            {
                // Only dismantle our original two-entry bridge.
                history.RemoveTechInQueue(0);
            }
            if (enabledTemporarySupply && !player.mecha.lab.itemPoints.items.Values.Any(points => points > 0))
                history.autoManageLabItems = false;
            enabledTemporarySupply = false;
            temporaryStudy = 0;
            if (history.currentTech != automaticStudy) automaticStudy = 0;
            ConstructionRecovery.StudyQueue(game, automaticStudy, 0);
            nextTemporarySurvey = GameMain.gameTick + 300;
        }

        private void PromoteStudy(int index)
        {
            Promote(history,index);
        }

        internal static bool PrioritizeMiningStudy(GameData game,TechProto required)
        {
            var h=game.history;
            if(h.currentTech==required.ID) return true;
            int temporary;
            int automatic=ConstructionRecovery.StudyQueue(game,out temporary);
            var industry=RemoteIndustry.Current;
            if(industry!=null && industry.Campaign!=null && industry.Campaign.Controller!=null &&
                industry.Campaign.Controller.queueEdited) return false;
            if(!AutomationActor.IsCompanion || temporary!=0 || automatic<=0 || h.currentTech!=automatic ||
                h.techQueueLength!=1 || h.techQueue[0]!=automatic) return false;
            if(!h.TechInQueue(required.ID))
            {
                if(h.techQueueLength>=h.techQueue.Length || !h.CanEnqueueTech(required.ID)) return false;
                h.EnqueueTech(required.ID);
            }
            int slot=Array.IndexOf(h.techQueue,required.ID,0,h.techQueueLength);
            if(slot>0) Promote(h,slot);
            return h.currentTech==required.ID;
        }

        private static void Promote(GameHistoryData history,int index)
        {
            // Native sorting expects the previous index of every slot, including empty ones.
            var slots = Enumerable.Range(0,history.techQueue.Length).ToList();
            slots.RemoveAt(index);
            slots.Insert(0,index);
            history.SortTechQueue(slots.ToArray());
        }

        private long StoredMatrixPoints(int item)
        {
            long points = player.mecha.lab.itemPoints.GetCount(item) +
                3600L * (player.package.GetItemCount(item) + Collectable(item));
            if (lab != null && lab.Working()) points += lab.Points(item);
            int color = Array.IndexOf(LabComponent.matrixIds, item);
            var system = player.factory.factorySystem;
            for (int i = 1; color >= 0 && i < system.labCursor; i++)
            {
                var unit = system.labPool[i];
                if (unit.id == i && unit.researchMode && unit.matrixServed != null &&
                    (lab == null || lab.Entity != unit.entityId) && FactorySurvey.NetworkFraction(player.factory.powerSystem, unit.pcId, unit.entityId) > 0)
                    points += unit.matrixServed[color];
            }
            return points;
        }

        private bool AdvanceTemporaryStudy()
        {
            bool building = chain != null || expansion.Job != null || research != null && research.PreparingResearchFactory;
            bool temporary = temporaryStudy > 0;
            if (!building || active == null || active.ID != automaticStudy || !active.IsLabTech ||
                active.Items == null || active.Items.Length < 2 || expansion.Freight != null ||
                (temporary ? history.currentTech != temporaryStudy || history.techQueueLength < 2 || history.techQueue[1] != automaticStudy
                    : history.currentTech != automaticStudy || history.techQueueLength != 1))
            {
                if (temporary) EndTemporaryStudy();
                return false;
            }
            long tick = GameMain.gameTick;
            if (tick >= nextTemporarySurvey)
            {
                nextTemporarySurvey = tick + (temporary ? 30 : 120);
                var available = active.Items.Select(StoredMatrixPoints).ToArray();
                bool cold = active.Items.Where((item, i) => available[i] < active.ItemPoints[i]).Any();
                if (!cold)
                {
                    if (temporary) EndTemporaryStudy();
                    return false;
                }
                if (!temporary)
                {
                    // An empty first-color factory can take many minutes. Only insert a new
                    // sphere prerequisite that already has real stock of its single color.
                    var candidate = technologies.Where(t => t.ID != active.ID && t.IsLabTech && !ResearchDone(t) &&
                        t.Items != null && t.Items.Length == 1 && !history.TechInQueue(t.ID) && history.CanEnqueueTech(t.ID) &&
                        t.PreTechs.Concat(t.PreTechsImplicit).All(history.TechUnlocked))
                        .Where(t => {
                            int i = Array.IndexOf(active.Items, t.Items[0]);
                            return i >= 0 && available[i] / t.ItemPoints[0] >= Math.Min(300L * Math.Max(1,history.techSpeed),
                                DysonForecast.HashesRemaining(t,history.TechState(t.ID)));
                        }).OrderBy(t => DysonForecast.HashesRemaining(t,history.TechState(t.ID))).FirstOrDefault();
                    if (candidate == null || !StudyCanStart(candidate)) return false;
                    history.EnqueueTech(candidate.ID);
                    if (history.techQueueLength != 2 || history.techQueue[1] != candidate.ID) return false;
                    PromoteStudy(1);
                    temporaryStudy = candidate.ID;
                    ConstructionRecovery.StudyQueue(game,automaticStudy,temporaryStudy);
                }
                else if (matrixPickup == null)
                {
                    var current = LDB.techs.Select(temporaryStudy);
                    int index = Array.IndexOf(active.Items,current.Items[0]);
                    if (index < 0 || available[index] < current.ItemPoints[0]) { EndTemporaryStudy(); return false; }
                    StudyCanStart(current);
                }
            }
            if (temporaryStudy == 0) return false;
            var study = LDB.techs.Select(temporaryStudy);
            if (matrixPickup != null)
            {
                try { if (matrixPickup.Advance(tick)) { Status = study.name + " 병행 연구용 매트릭스 수거 중"; return true; } }
                catch (SurfaceRouteUnavailable) { EndTemporaryStudy(); return false; }
                matrixPickup.Dispose(); matrixPickup = null;
                TakeTemporaryStock(study);
            }
            if (AutoBuilder.MechaCanStudy(player,study,1) && !history.autoManageLabItems)
            { enabledTemporarySupply = true; history.autoManageLabItems = true; }
            return false;
        }

        private bool StudyCanStart(TechProto study)
        {
            int item = study.Items[0];
            if (AutoBuilder.MechaCanStudy(player,study,1)) return true;
            bool labPaid = lab != null && lab.Working() && lab.Points(item) >= study.ItemPoints[0];
            if (GameMain.gameTick < nextTemporaryPickup || player.mecha.coreEnergy <= 0 || !AutoBuilder.CanStartSurfaceOrder(player) ||
                research != null && !research.CanPauseForDelivery || chain != null && !chain.CanPauseForDelivery ||
                !expansion.CanPauseForDelivery)
                return labPaid;
            nextTemporaryPickup = GameMain.gameTick + 300;
            var factory = player.factory;
            SurfaceWalkMap map = null;
            int room = ReactorFuel.Room(player.package,LDB.items.Select(item));
            foreach (var box in MallStock.In(factory).Where(b => b.Item == item && b.PickupCount(factory) >= (b.Exports == 0 ? 1 : 12) &&
                (lab == null || b.Entity != lab.StorageEntity)).OrderBy(b => (factory.entityPool[b.Entity].pos-player.position).sqrMagnitude))
            {
                var position = factory.entityPool[box.Entity].pos;
                int units = Math.Min(room,Math.Min(ResearchSupply.DeliveryBatch,box.PickupCount(factory)));
                if (units <= 0) continue;
                if ((position-player.position).sqrMagnitude <= 64)
                { matrixBox = box; return TakeTemporaryStock(study) > 0 || labPaid; }
                if (map == null) map = SurfaceGround.Map(player.planetData,player.position);
                var path = SurfaceWalk.PickupPath(player,map,position);
                if (path == null) continue;
                double paidTicks = Math.Min(DysonForecast.HashesRemaining(study,history.TechState(study.ID)), units*3600L/study.ItemPoints[0]) /
                    (double)Math.Max(1,history.techSpeed);
                if (paidTicks <= 120 * path.Length / Math.Max(0.1f,player.mecha.walkSpeed)) continue;
                matrixBox = box;
                matrixPickup = new SurfaceWalk(player,path,position,5f,8f);
                return true;
            }
            return labPaid;
        }

        private int TakeTemporaryStock(TechProto study)
        {
            var box = matrixBox; matrixBox = null;
            if (box == null || (player.factory.entityPool[box.Entity].pos-player.position).sqrMagnitude > 64) return 0;
            int item = study.Items[0];
            int units = (int)Math.Min(ResearchSupply.DeliveryBatch,ResearchSupply.ItemsNeeded(
                DysonForecast.HashesRemaining(study,history.TechState(study.ID)), study.ItemPoints[0], player.mecha.lab.itemPoints.GetCount(item)));
            return MallStock.Take(player,box,Math.Min(units,ReactorFuel.Room(player.package,LDB.items.Select(item))));
        }
    }
}
