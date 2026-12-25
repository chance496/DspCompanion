using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using HarmonyLib;

namespace DspLayoutPlanner
{
    // The game has one human construction module. Keep companion reservations
    // out of its initial queue AND the periodic near-player search. Never set
    // builderLaunched just to claim a site: that bit is written into saves.
    internal static class CompanionConstruction
    {
        private sealed class Claim
        {
            internal SavedWork Job;
            internal int Index;
        }

        private sealed class Ledger
        {
            internal readonly Dictionary<long, Claim> Pending = new Dictionary<long, Claim>();
            internal readonly HashSet<int> Restored = new HashSet<int>();
        }

        private static readonly ConditionalWeakTable<GameData, Ledger> ledgers = new ConditionalWeakTable<GameData, Ledger>();
        [ThreadStatic] private static PlanetFactory submitting;
        [ThreadStatic] private static HashSet<int> allocations;
        [ThreadStatic] private static BuildPreview[] previews;
        [ThreadStatic] private static PlanetFactory searching;
        [ThreadStatic] private static HashSet<int> removals;
        [ThreadStatic] private static SorterPlacement.ArmOrder currentOrder;

        // Detached allocations expose their request array. Verify continuity
        // before touching even one connection on a returned (possibly reused) ID.
        internal static void CheckAllocation(PlanetFactory f,BuildPreview p,PrebuildData request)
        {
            int id=-p.objId;
            if (submitting!=f || currentOrder==null || removals.Contains(id) ||
                !currentOrder.Paid(f,p.objId) || request.parameters==null ||
                !ReferenceEquals(f.prebuildPool[id].parameters,request.parameters))
            {
                p.objId=0;
                throw new InvalidOperationException("원격 분류기의 예약 소유권이 변경됐습니다.");
            }
        }

        internal static void Install(Harmony harmony)
        {
            harmony.PatchAll(typeof(Allocation));
            harmony.PatchAll(typeof(Loss));
            harmony.PatchAll(typeof(UnderFire));
            harmony.PatchAll(typeof(ForPlans));
            harmony.PatchAll(typeof(NewTarget));
            harmony.PatchAll(typeof(Search));
            harmony.PatchAll(typeof(Candidate));
            harmony.PatchAll(typeof(Resume));
            harmony.PatchAll(typeof(PlacementGarbage));
        }

        // Native lab synchronization reads the physical pair, including
        // words outside a short declared prefix. Neither array is ours to fix.
        private static bool PhysicalMode(BuildPreview p,int[] words)
        {
            if (words==null || words.Length==0) return p.paramCount==0;
            if (p.recipeId==0) return words[0]==2;
            if (words[0]!=1) return false;
            int acceleration=p.paramCount>=2 ? p.parameters[1] : 0;
            return words.Length<2 ? acceleration==0 : words[1]==acceleration;
        }

        internal static bool LabAllowed(PlanetFactory f,BuildPreview p,int count,int owner)
        {
            try { return LiveLab(f,p,count,owner); }
            catch (NullReferenceException) { return false; }
            catch (IndexOutOfRangeException) { return false; }
        }

        // Without the game's resources there is no item table. Then a lab is
        // refused and everything else is judged by its own description.
        private static ItemProtoSet Items()
        {
            try { return LDB.items; }
            catch (System.Security.SecurityException) { return null; }
        }

        private static bool LiveLab(PlanetFactory f,BuildPreview p,int count,int owner)
        {
            if (f==null || p==null || p.item==null || p.desc==null || owner>0 || owner==int.MinValue)
                return false;
            var item=p.item;
            if (f.gameData==null && !p.desc.isLab && (item.prefabDesc==null || !item.prefabDesc.isLab) &&
                item.ID!=2901 && item.ID!=2902) return true;
            var catalog=Items();
            var proto=catalog==null ? null : catalog.Select(item.ID);
            bool lab=p.desc.isLab || item.prefabDesc!=null && item.prefabDesc.isLab ||
                proto!=null && proto.prefabDesc!=null && proto.prefabDesc.isLab;
            if (!lab) return item.ID!=2901 && item.ID!=2902;
            var h=GameMain.history;
            if (h==null || f.gameData==null || f.gameData.history!=h || f.planet==null ||
                proto==null || proto.ID!=item.ID || proto.ModelIndex!=item.ModelIndex ||
                proto.prefabDesc!=p.desc || item.prefabDesc!=p.desc || !p.desc.isLab ||
                count!=1 || !LabStack.ValidParameters(p) || !PhysicalMode(p,p.parameters)) return false;
            // Reader supports resolve their actual tech in StackAllowed.
            // Idle readers have no technology to load.
            if (p.recipeId!=0)
            {
                var recipes=LDB.recipes;
                var recipe=p.recipeId<1 || recipes==null ? null : recipes.Select(p.recipeId);
                if (recipe==null || recipe.ID!=p.recipeId || recipe.Type!=ERecipeType.Research ||
                    !h.RecipeUnlocked(p.recipeId)) return false;
            }
            if (owner<0)
            {
                if (!Owned(f,-owner)) return false;
                var ghost=f.prebuildPool[-owner];
                if (ghost.paramCount!=p.paramCount || !PhysicalMode(p,ghost.parameters)) return false;
            }
            // Also compare every declared word, support, reciprocal link,
            // pose and model against this exact paid or vacant top.
            return UnloadedConstruction.StackAllowed(f,p,count,owner);
        }

        // Registration in the game happens synchronously inside CreatePrebuilds,
        // before the construction ledger receives the allocated negative ID.
        internal static bool Submit(PlanetFactory f, BuildPreview[] parts, Action create)
        {
            if (!AutomationActor.IsCompanion) { create(); return true; }
            foreach (var part in parts)
                if (!LabAllowed(f,part,parts.Length,0))
                    throw new ProductionSiteUnavailable("연구소의 제조법, 가속 설정 또는 지지대가 변경됐습니다.");
            var arm=parts.Length==1 ? parts[0] : null;
            SorterPlacement.ArmOrder order=null;
            SorterPlacement.RemovedArm replaced=null;
            HashSet<int> removed=null;
            Action<int,int> observe=null;
            // Position-only registration has no paid arm. The direct smelter
            // supplies its real, fully selected preview through both link writes.
            if (arm!=null && arm.desc.isInserter && (arm.inputObjId!=0 || arm.outputObjId!=0 ||
                arm.input!=null || arm.output!=null || arm.paramCount!=0 || arm.inputToSlot!=0))
            {
                if (!SorterPlacement.Fresh(arm) || !SorterPlacement.Free(f,arm,null))
                    throw new RejectedSorterSite(arm,"결제 직전에 분류기 연결 슬롯이 변경됐습니다.");
                order=new SorterPlacement.ArmOrder(f,arm);
                replaced=SorterPlacement.RemovedArm.Find(f,arm);
                removed=new HashSet<int>();
                observe=delegate(int id,int change) { if (change==-1) removed.Add(id); };
            }
            var saved = submitting;
            var prior = allocations;
            var priorPreviews = previews;
            var priorRemovals=removals;
            var priorOrder=currentOrder;
            removals=removed;
            currentOrder=order;
            submitting = f;
            allocations = new HashSet<int>();
            previews = parts;
            bool confirmed=false;
            try
            {
                if (observe!=null) f.onPrebuildChange+=observe;
                create();
                confirmed=order==null || parts[0]==arm && !removed.Contains(-arm.objId) &&
                    (replaced==null ? order.Linked(f,arm.objId) : replaced.AfterPayment(f,arm.objId,order));
                if (confirmed && order!=null) order.RememberModels(f,arm.objId);
                return confirmed;
            }
            finally
            {
                if (observe!=null) f.onPrebuildChange-=observe;
                submitting=saved;
                allocations=prior;
                previews=priorPreviews;
                removals=priorRemovals;
                currentOrder=priorOrder;
                if (!confirmed && order!=null)
                {
                    // Keep a verifiable partial payment for Track. A canceled
                    // or recycled ID must never enter the ownership ledger.
                    if (removed!=null && removed.Contains(-arm.objId) || !order.Paid(f,arm.objId))
                        arm.objId=0;
                    arm.condition=EBuildCondition.Failure;
                }
            }
        }

        private static long Key(int planet, int id) { return ((long)planet << 32) | (uint)id; }

        internal static void Record(GameData game, SavedWork job, int i, bool restored)
        {
            if (!job.ByCompanion || !job.Issued[i] || job.Owners[i] >= 0) return;
            var ledger = ledgers.GetOrCreateValue(game);
            lock (ledger)
            {
                ledger.Pending[Key(job.Planet, -job.Owners[i])] = new Claim { Job = job, Index = i };
                if (restored) ledger.Restored.Add(job.Planet);
            }
        }

        internal static void Restore(GameData game, List<SavedWork> jobs)
        {
            ledgers.Remove(game);
            if (jobs == null) return;
            foreach (var job in jobs)
                for (int i = 0; i < job.Owners.Length; i++)
                    Record(game, job, i, true);
        }

        internal static void Forget(GameData game, int planet, int id)
        {
            Ledger ledger;
            if (id <= 0 || game == null || !ledgers.TryGetValue(game, out ledger)) return;
            lock (ledger) ledger.Pending.Remove(Key(planet, id));
        }

        internal static bool Owned(PlanetFactory f, int id)
        {
            if (f == null || id <= 0 || id >= f.prebuildCursor || f.prebuildPool==null ||
                id>=f.prebuildPool.Length || f.prebuildPool[id].id != id) return false;
            if (f.planet==null) return false;
            if (submitting == f && allocations!=null && (allocations.Contains(id) || allocations.Count==0 && Previewed(f,id)))
                return removals==null || !removals.Contains(id);
            Ledger ledger;
            if (f.gameData == null || !ledgers.TryGetValue(f.gameData, out ledger)) return false;
            lock (ledger)
            {
                Claim claim;
                if (!ledger.Pending.TryGetValue(Key(f.planet.id, id), out claim)) return false;
                var job = claim.Job;
                int i = claim.Index;
                return job.Owners[i] == -id && job.Issued[i] && ConstructionRecovery.Matches(f, -id, job.Parts[i]);
            }
        }

        // Nothing was allocated yet in this submission: compare the places.
        private static bool Previewed(PlanetFactory f,int id)
        {
            if(previews==null) return false;
            var ghost=f.prebuildPool[id];
            foreach(var p in previews)
                if(p.item.ID==ghost.protoId && (p.lpos-ghost.pos).sqrMagnitude<0.04f) return true;
            return false;
        }

        // The construction system sees the new target before onPrebuildChange
        // and before CreatePrebuilds writes the preview's negative object ID.
        [HarmonyPatch(typeof(PlanetFactory), "AddPrebuildData")]
        private static class Allocation
        {
            private static void Postfix(PlanetFactory __instance,int __result)
            {
                if (submitting==__instance && allocations!=null && __result>0) allocations.Add(__result);
            }
        }

        private sealed class Danger
        {
            internal long Until;
            internal int Item,Health;
            internal bool Paused;
        }
        private static readonly ConditionalWeakTable<PlanetFactory,Danger> danger=new ConditionalWeakTable<PlanetFactory,Danger>();

        // Before the removal handlers retire the paid receipt. Never let a
        // notification interrupt native destruction or depend on the voice UI.
        [HarmonyPatch(typeof(PlanetFactory),"BeforeKillObject")]
        private static class Loss
        {
            private static void Prefix(PlanetFactory __instance,int objId)
            {
                try
                {
                    var f=__instance;
                    if(f==null || f.gameData!=GameMain.data || objId<=0 || objId>=f.entityCursor ||
                        f.entityPool==null || objId>=f.entityPool.Length || f.entityPool[objId].id!=objId ||
                        FactoryStock.Foreign(f,objId)) return;
                    var d=danger.GetOrCreateValue(f);
                    d.Item=f.entityPool[objId].protoId;
                    d.Until=GameMain.gameTick+10800;
                }
                catch(Exception) { }
            }
        }

        internal static bool WaitAfterLoss(PlanetFactory f,long tick)
        {
            Danger d;
            if(f==null || !danger.TryGetValue(f,out d)) return false;
            bool wait=tick<d.Until && d.Until-tick<=10800;
            if(wait!=d.Paused)
            {
                d.Paused=wait;
                CompanionNews.Tell(wait ? (d.Item>0 ? "enemy.hit" : "enemy.attack") : "enemy.end",d.Item,1,f.planetId);
                UnityEngine.Debug.Log("DSP Layout Planner site search: fog wait="+wait+" tick="+tick+" planet="+f.planetId+" item="+d.Item);
                if(!wait) { d.Item=0; d.Until=0; }
            }
            return wait;
        }

        // Stop before MoveToOrder and drone dispatch, including recovery jobs.
        [HarmonyPatch(typeof(Companion),"TickWork")]
        private static class UnderFire
        {
            private static bool Prefix(Companion __instance,long tick)
            {
                var body=__instance.Body;
                if(body==null || body.mecha==null) return false;
                var f=body.factory;
                if(f==null || body.sailing) return body.isAlive;
                var d=danger.GetOrCreateValue(f);
                if(!body.isAlive || d.Health>body.mecha.hp) d.Until=tick+10800;
                d.Health=body.mecha.hp;
                return d.Until==0 || !WaitAfterLoss(f,tick);
            }
        }

        // The owner's paid target stays foreign even while our drone is in flight.
        // Only the native target filters consult this short-lived set.
        private static readonly ConditionalWeakTable<PlanetFactory,HashSet<int>> flights=
            new ConditionalWeakTable<PlanetFactory,HashSet<int>>();

        private static bool Flying(PlanetFactory f,int id)
        {
            HashSet<int> ids;
            if(f==null || !flights.TryGetValue(f,out ids)) return false;
            lock(ids) return ids.Contains(id);
        }

        internal static bool PlayerPlan(PlanetFactory f,int id)
        {
            if(f==null || f.prebuildPool==null || id<=0 || id>=f.prebuildCursor || id>=f.prebuildPool.Length ||
                f.prebuildConnPool==null || id>=f.prebuildConnPool.Length/16 || f.entityPool==null) return false;
            var g=f.prebuildPool[id];
            if(g.id!=id || g.isDestroyed || g.ruinId!=0 || g.itemRequired<0 || g.protoId<=0 || g.protoId==1131 ||
                !ItemProto.constructableIdHash.Contains(g.protoId) || Owned(f,id)) return false;
            var item=LDB.items.Select(g.protoId);
            var model=g.modelIndex>0 ? LDB.models.Select(g.modelIndex) : null;
            return item!=null && item.IsEntity && item.prefabDesc!=null && model!=null && model.prefabDesc!=null &&
                (g.paramCount<=0 || g.parameters!=null && g.parameters.Length>=g.paramCount);
        }

        internal sealed class Plan
        {
            internal int Id,Item,Due,Failures,LastLeft;
            internal string Failure;
            internal UnityEngine.Vector3 At;
            internal long Arrival;
            internal bool Removed,Stacked;

            internal bool Live(PlanetFactory f)
            {
                return !Removed && PlayerPlan(f,Id) && f.prebuildPool[Id].protoId==Item && f.prebuildPool[Id].pos.Equals(At);
            }

            private int End(PlanetFactory f,int slot)
            {
                bool output; int other,port;
                f.ReadObjectConn(-Id,slot,out output,out other,out port);
                if(other>0 && (f.entityPool==null || other>=f.entityCursor || other>=f.entityPool.Length ||
                    f.entityPool[other].id!=other)) return -1;
                return other;
            }

            internal bool Supported(PlanetFactory f)
            {
                var desc=LDB.items.Select(Item).prefabDesc;
                if(desc.isInserter) return End(f,0)>0 && End(f,1)>0;
                if(desc.isBelt) return true;
                int below=End(f,LabStack.BottomSlot);
                if(below!=0) Stacked=true;
                if(desc.isLab && (End(f,LabStack.TopSlot)>0 || below>0 && (f.entityPool[below].labId<=0 ||
                    LabStack.BaseEntity(f,below)<=0))) return false;
                return (!Stacked || below>0) &&
                    (desc.addonType!=EAddonType.Storage || End(f,0)>0);
            }

            internal bool Free(PlanetFactory f)
            {
                return Live(f) && !f.prebuildPool[Id].builderLaunched && f.prebuildPool[Id].builderModuleId==0;
            }

            private void PruneTarget(PlanetFactory f,ConstructionModuleComponent module)
            {
                if(module!=null && module.buildTargets!=null)
                    module.RemoveBuildTarget(f.prebuildPool,Id,f.gameData.history.constructionDroneMovement);
            }

            internal bool EnemyNear(PlanetFactory f)
            {
                return Due>0 && Live(f) && f.HasEnemyBuildingNear(-Id);
            }

            internal bool Claim(Player worker)
            {
                var f=worker.factory;
                if(!Free(f) || !Supported(f) || f.prebuildPool[Id].itemRequired!=Due || worker==f.gameData.mainPlayer ||
                    worker.package==f.gameData.mainPlayer.package) return false;
                var ids=flights.GetOrCreateValue(f);
                lock(ids) if(!ids.Add(Id)) return false;
                bool sent=false;
                try
                {
                    int count=f.prebuildPool[Id].itemRequired;
                    if(count==0)
                    {
                        // A queued secondary stop has no builderModuleId yet.
                        PruneTarget(f,f.gameData.mainPlayer.mecha.constructionModule);
                        var modules=f.constructionSystem.constructionModules;
                        if(modules!=null) for(int i=1;i<modules.cursor;i++)
                        {
                            var m=modules.buffer[i];
                            if(m!=null && m.id==i) PruneTarget(f,m);
                        }
                    }
                    else
                    {
                        if(EnemyNear(f)) return false;
                        int item=Item,inc,required=count;
                        if(worker.package.GetItemCount(item)<count) return false;
                        worker.package.TakeTailItems(ref item,ref count,out inc);
                        if(count!=required || item!=Item || !Free(f) || f.prebuildPool[Id].itemRequired!=count)
                        {
                            int unused;
                            if(count>0) worker.package.AddItemStacked(item,count,inc,out unused);
                            return false;
                        }
                        f.prebuildPool[Id].itemRequired-=count;
                        f.DeterminePrebuildWarning(Id);
                        f.NotifyPrebuildChange(Id,3);
                        if(!Free(f)) return false;
                        f.AlterPrebuildModelState(Id);
                        // AddBuildTargetToModules is deferred until release.
                    }
                    return sent=Free(f) && Flying(f,Id);
                }
                finally { if(!sent) Release(f,true); }
            }

            internal void Release(PlanetFactory f,bool restore)
            {
                HashSet<int> ids;
                if(f==null || !flights.TryGetValue(f,out ids)) return;
                lock(ids) if(!ids.Remove(Id)) return;
                if(restore && f.gameData==GameMain.data && f.gameData!=null && PlayerPlan(f,Id) &&
                    !f.prebuildPool[Id].builderLaunched && f.prebuildPool[Id].builderModuleId==0 &&
                    f.prebuildPool[Id].itemRequired==0 && f.constructionSystem!=null &&
                    f.gameData.localPlanet==f.planet && f.planet!=null && f.planet.factoryLoaded)
                    f.constructionSystem.AddBuildTargetToModules(Id,ref f.prebuildPool[Id].pos);
            }
        }

        // PlayerStock normally fences off items owed to the person's blueprints.
        // During this exact shelf withdrawal the goods are for those blueprints.
        // All other limits (surplus, orders, reach and live capacity) still apply.
        [ThreadStatic] private static MallStock.Box requested;
        [ThreadStatic] private static int requestedCount;
        [HarmonyPatch(typeof(PlayerStock),"BlueprintFree")]
        private static class ForPlans
        {
            private static bool Prefix(PlanetFactory f,int item,ref int __result)
            {
                if(requested==null || requested.Item!=item || !AutomationActor.IsCompanion ||
                    AutomationActor.Current.factory!=f) return true;
                __result=requestedCount;
                return false;
            }
        }

        internal static int Fetch(Player worker,MallStock.Box box,int count)
        {
            var before=requested;
            int prior=requestedCount;
            try
            {
                requested=box;
                requestedCount=Math.Max(1,count);
                return count==0 ? PlayerStock.ShelfPickup(worker.factory,box) : PlayerStock.TakeShelf(worker,box,count);
            }
            finally { requested=before; requestedCount=prior; }
        }

        [HarmonyPatch(typeof(ConstructionSystem), "AddBuildTargetToModules")]
        private static class NewTarget
        {
            private static bool Prefix(ConstructionSystem __instance, int objectId)
            {
                return !Owned(__instance.factory, objectId) && !Flying(__instance.factory,objectId);
            }
        }

        [HarmonyPatch(typeof(ConstructionModuleComponent), "SearchBuildTargets")]
        private static class Search
        {
            private static void Prefix(PlanetFactory factory, out PlanetFactory __state)
            {
                __state = searching;
                searching = factory;
            }
            private static void Finalizer(PlanetFactory __state) { searching = __state; }
        }

        [HarmonyPatch(typeof(ConstructionModuleComponent), "InsertTmpBuildTarget")]
        private static class Candidate
        {
            private static bool Prefix(int objectId) { return searching == null || !Owned(searching, objectId) && !Flying(searching,objectId); }
        }

        // Old saves may contain a queued target even before the first search.
        // Let already airborne drones return normally, and use the native queue
        // removal operation so grouped trips keep their human-owned targets.
        [HarmonyPatch(typeof(ConstructionSystem), "BeforeGameTick")]
        private static class Resume
        {
            private static void Prefix(ConstructionSystem __instance)
            {
                var f = __instance.factory;
                Ledger ledger;
                if (f == null || f.planet == null || f.gameData == null || !ledgers.TryGetValue(f.gameData, out ledger)) return;
                lock (ledger)
                    if (!ledger.Restored.Remove(f.planet.id)) return;
                var player = __instance.player;
                if (player != null && player.factory == f) Prune(f, player.mecha.constructionModule);
                var bases = __instance.constructionModules;
                if (bases != null)
                    for (int i = 1; i < bases.cursor; i++)
                    {
                        var module = bases.buffer[i];
                        if (module != null && module.id == i) Prune(f, module);
                    }
            }
        }

        internal static void Prune(PlanetFactory f, ConstructionModuleComponent module)
        {
            if (module == null || module.buildTargets == null) return;
            var ids = new HashSet<int>();
            foreach (var target in module.buildTargets)
                if (Owned(f, target.objectId) && !f.prebuildPool[target.objectId].builderLaunched)
                    ids.Add(target.objectId);
            foreach (int id in ids)
                module.RemoveBuildTarget(f.prebuildPool, id, f.gameData.history.constructionDroneMovement);
        }
    }
}
