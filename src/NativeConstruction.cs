using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;

namespace DspLayoutPlanner
{
    internal sealed class RejectedPowerSite : ProductionSiteUnavailable
    {
        internal readonly BuildPreview Node;
        internal RejectedPowerSite(BuildPreview node,string message) : base(message) { Node=node; }
    }

    internal sealed class RejectedMineSite : ProductionSiteUnavailable
    {
        internal readonly BuildPreview Mine;
        internal RejectedMineSite(BuildPreview mine, string reason) : base(reason) { Mine = mine; }
    }

    internal sealed class RejectedSorterSite : ProductionSiteUnavailable
    {
        internal readonly BuildPreview Arm;
        internal RejectedSorterSite(BuildPreview arm,string reason) : base(reason) { Arm=arm; }
    }

    internal sealed class NativeConstruction : IDisposable
    {
        private static readonly MethodInfo SetController = typeof(BuildTool).GetProperty("controller").GetSetMethod(true);
        private static readonly MethodInfo SetPlayer = typeof(BuildTool).GetProperty("player").GetSetMethod(true);
        private static readonly MethodInfo SetBuild = typeof(BuildTool).GetProperty("actionBuild").GetSetMethod(true);
        private readonly ClickTool click = new ClickTool();
        private readonly PathTool path = new PathTool();
        private readonly InserterTool inserter = new InserterTool();
        private readonly Player player;
        private readonly PlanetFactory factory;

        private static void BindTool(BuildTool tool, Player actor)
        {
            // The native initializer defaults to the human. A companion's
            // disabled controller never receives the per-frame tool refresh.
            if (tool.player != actor) SetPlayer.Invoke(tool, new object[] { actor });
            if (!ReferenceEquals(tool.controller, actor.controller)) SetController.Invoke(tool, new object[] { actor.controller });
            if (tool.actionBuild != actor.controller.actionBuild) SetBuild.Invoke(tool, new object[] { actor.controller.actionBuild });
            tool.SetFactoryReferences();
        }

        // DoDismantleObject refreshes the action, then reads the item through
        // noneTool, which has a separate factory reference. Bind both before
        // pricing or removing anything, including after a change of planet.
        internal static PlayerAction_Build RecoveryTool(Player actor, PlanetFactory expected)
        {
            if (actor == null || actor != AutomationActor.Current || expected == null || actor.factory != expected ||
                ReferenceEquals(actor.controller,null)) return null;
            var action = actor.controller.actionBuild;
            if (action == null || action.player != actor || action.gameData == null || action.noneTool == null ||
                action.gameData.localPlanet != expected.planet || expected.planet == null ||
                !expected.planet.loaded || !expected.planet.factoryLoaded || expected.planet.physics == null) return null;
            var human = action.gameData.mainPlayer;
            if (human != null && human != actor && !ReferenceEquals(human.controller,null) &&
                human.controller.actionBuild != null && human.controller.actionBuild.noneTool == action.noneTool) return null;
            action.SetFactoryReferences();
            if (action.factory != expected) return null;
            BindTool(action.noneTool,actor);
            return action.noneTool.factory == expected ? action : null;
        }

        internal NativeConstruction(Player player)
        {
            this.player = player;
            factory = player.factory;
            if (AutomationActor.Away) return;
            try
            {
                foreach (BuildTool tool in new BuildTool[] { click, path, inserter })
                {
                    tool._Init(GameMain.data);
                    BindTool(tool,player);
                    if (tool.factory != factory || tool.active)
                        throw new InvalidOperationException("일반 건설 도구를 초기화할 수 없습니다.");
                }
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        // Geometry only. The regular click, path and inserter tools place all objects.
        internal static BuildPreview[] Translate(BlueprintData layout, PlanetData planet, Vector3 center, float yaw)
        {
            int segment = planet.aux.activeGrid.segment;
            Vector3 cursor = planet.aux.Snap(center, true);
            var dots = new[] { BlueprintUtils.RecalculateCursorPos(cursor, yaw, layout, 0, segment) };
            var boxes = new BPGratBox[8];
            var conditions = new IntVector4[8];
            BuildPreview[] previews = null;
            byte[] reforms = null;
            BlueprintUtils.GenerateAreaGratBoxByBPData(layout, boxes, conditions, dots, 1, yaw, segment);
            BlueprintUtils.InitBuildPreviewByBPData(layout, ref previews, 1);
            BlueprintUtils.RefreshBuildPreview(planet, layout, previews, ref reforms, false, dots, 1, conditions, yaw, false, segment);
            return previews;
        }

        private bool holdingCargo;

        // Like a player holding one stack on the cursor while placing a chest
        // from a nearby depot. No tick, save or drone may run between the two.
        internal void PlaceLocker(BuildPreview[] parts,MallStock.Box source,StorageComponent quoted)
        {
            const int chest=CompanionLocker.Chest;
            var bag=player.package;
            if(!AutomationActor.IsCompanion || player==GameMain.mainPlayer || player!=AutomationActor.Current ||
                player.factory!=factory || player.inhandItemId!=0 || parts.Length!=1 || parts[0].item.ID!=chest ||
                bag.GetItemCount(chest)!=0 || quoted==null || source.Find(factory)!=quoted ||
                source.Item!=chest || source.FeedsAnotherLine(factory) || (factory.entityPool[source.Entity].pos-player.position).sqrMagnitude>64)
                throw new ProductionSiteUnavailable("보관함 재고나 위치가 바뀌어 다시 확인합니다.");
            int slot=-1;
            bool collected=false;
            try
            {
                if(ReactorFuel.Room(bag,LDB.items.Select(chest))==0)
                {
                    for(int i=bag.size-bag.bans-1;i>=0;i--)
                    {
                        var g=bag.grids[i];
                        if(g.filter!=0 || g.itemId<=0 || g.count<=0 || g.count>LDB.items.Select(g.itemId).StackSize) continue;
                        slot=i;
                        player.SetHandItems(g.itemId,g.count,i);
                        holdingCargo=player.inhandItemId==g.itemId && player.inhandItemCount==g.count;
                        break;
                    }
                    if(!holdingCargo) throw new ProductionSiteUnavailable("보관함을 꺼낼 가방 칸을 찾는 중입니다.");
                }
                if(MallStock.Take(player,source,1)!=1)
                    throw new ProductionSiteUnavailable("준비한 보관함의 재고가 바뀌었습니다.");
                collected=true;
                Place(parts);
            }
            finally
            {
                holdingCargo=false;
                if(collected && bag.GetItemCount(chest)>0)
                {
                    if(MallStock.Transfer(bag,quoted,chest,1)!=1)
                        throw new InvalidOperationException("건설하지 않은 보관함을 원래 창고로 되돌리지 못했습니다.");
                    FactoryStock.Changed(factory);
                }
                if(slot>=0 && player.inhandItemCount>0)
                {
                    int count=player.inhandItemCount,item=player.inhandItemId,extra,inc;
                    if(bag.AddItem(item,count,slot,1,player.inhandItemInc,out extra)!=count)
                        throw new InvalidOperationException("동료가 손에 든 자재를 원래 칸에 되돌리지 못했습니다.");
                    player.UseHandItems(count,out inc);
                    player.SetHandItems(0,0,0);
                }
            }
        }

        internal void Place(BuildPreview[] parts)
        {
            if (parts==null || parts.Length==0 || player==null || player!=AutomationActor.Current ||
                factory==null || factory!=player.factory || ReferenceEquals(player.controller,null) ||
                player.controller.actionBuild==null || player.package==null || GameMain.data==null ||
                GameMain.history==null || GameMain.isPaused || player.controller.actionBuild.active ||
                player.inhandItemId!=0 && !holdingCargo)
                throw new InvalidOperationException("일반 건설을 시작할 수 없는 플레이어 상태입니다.");

            if (AutomationActor.IsCompanion) ConstructionClearance.RequirePools(factory);
            foreach (var part in parts) SorterPlacement.RequireItem(factory,part);
            foreach (IGrouping<int, BuildPreview> group in parts.GroupBy(part => part.item.ID))
                if (!GameMain.history.ItemUnlocked(group.Key) || player.package.GetItemCount(group.Key) < group.Count())
                    throw new InvalidOperationException(LayoutPlanner.ItemName(group.Key) + " 재고 또는 연구가 부족합니다.");

            if (parts.Any(p => p.desc.isLab && SurfaceGround.LabAt(factory,p.lpos,true)))
                throw new ProductionSiteUnavailable("같은 위치에 연구소나 건설 예정지가 있어 기존 설비의 공급 경로를 다시 확인합니다.");
            if (parts.Any(p => p.desc.isDispenser && (parts.Length!=1 || !DepotCourier.SupportAvailable(factory,p))))
                throw new ProductionSiteUnavailable("배송기를 설치할 창고 또는 상단 연결 상태가 바뀌었습니다.");
            var draft=parts[0];
            var start=draft.lrot;
            var end=draft.lrot2;
            bool restore=SorterPlacement.CanonicalizeFixedDraft(factory,parts);
            try { ConstructionClearance.Require(factory,parts); }
            catch
            {
                if (restore) { draft.lrot=start; draft.lrot2=end; }
                throw;
            }
            // Only singleton drafts can be canonicalized.
            SorterPlacement.RequireSingleArm(parts);
            if (AutomationActor.Away)
            {
                try { UnloadedConstruction.Dispatch(player,factory,parts,delegate { restore=false; }); }
                finally { if (restore) { draft.lrot=start; draft.lrot2=end; } }
                return;
            }
            BuildPreview first = parts[0];
            if (first.desc.isDispenser)
            {
                var addon=new AddonTool();
                Vector3 movement=player.controller.actionBuild.buildTargetPositionWanted;
                try
                {
                    addon._Init(GameMain.data);
                    BindTool(addon,player);
                    if (addon.factory!=factory || addon.active) throw new ProductionSiteUnavailable("배송기 건설 도구를 다시 확인합니다.");
                    addon.handItem=first.item;
                    addon.handPrefabDesc=first.desc;
                    addon.castObjectId=first.inputObjId;
                    addon.castObjectPos=factory.entityPool[first.inputObjId].pos;
                    addon.castGroundPosSnapped=first.lpos;
                    addon.cursorValid=true;
                    addon.Snapshot();
                    Submit(addon,parts,addon.CheckBuildConditions,addon.CreatePrebuilds);
                }
                finally
                {
                    player.controller.actionBuild.buildTargetPositionWanted=movement;
                    if (addon.player!=null) addon.Release();
                }
            }
            else if (first.desc.isBelt)
            {
                path.handItem = first.item;
                path.handPrefabDesc = first.desc;
                path.startObjectId = first.inputObjId;
                path.castObjectId = parts[parts.Length - 1].outputObjId;
                using (new PathCommand(path, player.controller))
                {
                    path.Snapshot();
                    Submit(path, parts, path.CheckBuildConditions, path.CreatePrebuilds);
                }
            }
            else if (first.desc.isInserter)
            {
                inserter.handItem = first.item;
                inserter.handPrefabDesc = first.desc;
                inserter.startObjectId = first.inputObjId;
                inserter.castObjectId = first.outputObjId;
                inserter.castObjectPos = first.lpos2;
                inserter.Snapshot();
                Submit(inserter, parts, inserter.CheckBuildConditions, inserter.CreatePrebuilds);
            }
            else
            {
                click.handItem = first.item;
                click.handPrefabDesc = first.desc;
                click.multiLevelCovering = LabStack.IsUpper(first);
                click.castObjectId = click.multiLevelCovering ? first.inputObjId : 0;
                if (click.multiLevelCovering && !LabStack.SupportAvailable(factory, first))
                    throw new ProductionSiteUnavailable("아래층 연구실이나 위쪽 연결 상태가 바뀌었습니다.");
                click.castGroundPosSnapped = first.lpos;
                click.cursorTarget = first.lpos;
                if (first.desc.oilMiner)
                    click.yaw = Vector3.SignedAngle(Maths.SphericalRotation(first.lpos, 0f).Forward(), first.lrot.Forward(), first.lpos.normalized);
                click.Snapshot();
                Vector3 movement = click.actionBuild.buildTargetPositionWanted;
                Vector3 cursor = player.controller.cmd.test;
                try
                {
                    if (first.desc.veinMiner)
                        player.controller.cmd.test = first.lpos;
                    Submit(click, parts, click.CheckBuildConditions, click.CreatePrebuilds);
                }
                finally
                {
                    // The click tool also sets a camera-driven movement wish when that user option is on.
                    click.actionBuild.buildTargetPositionWanted = movement;
                    player.controller.cmd.test = cursor;
                }
            }
        }

        private static void Submit(BuildTool tool, BuildPreview[] parts, Func<bool> check, Action place)
        {
            BuildModel model = tool.actionBuild.model;
            var tip = UIRoot.instance.uiGame.inserterBuildTip;
            int cursor = UICursor.cursorIndexApply, cursorState = model.cursorState, gridLength = tip.gridLen;
            string cursorText = model.cursorText, prompt = model.promptText;
            var extractor = parts[0];
            int[] plannedVeins = (extractor.desc.veinMiner || extractor.desc.oilMiner) ?
                (extractor.parameters ?? new int[0]).Take(extractor.paramCount).ToArray() : null;
            try
            {
                tool.buildPreviews.AddRange(parts);
                ConstructionClearance.Activate(tool.factory, parts);
                bool valid = check();
                BuildPreview invalid = parts.FirstOrDefault(part => part.condition != EBuildCondition.Ok ||
                    part.coverObjId != 0 || part.willRemoveCover || part.willReconstructCover ||
                    part.coverbp != null || part.addonObjId != 0);
                if (!valid || invalid != null)
                {
                    BuildPreview rejected = invalid ?? parts[0];
                    string reason = rejected.condition == EBuildCondition.Ok ? "기존 시설 또는 연결과 겹칩니다." : rejected.conditionText;
                    if (AutomationActor.IsCompanion && rejected.desc.isInserter && rejected.condition == EBuildCondition.Collide)
                        throw new RejectedSorterSite(rejected,LayoutPlanner.ItemName(rejected.filterId)+" 분류기 · "+reason);
                    if (AutomationActor.IsCompanion && rejected.desc.isPowerNode &&
                        (rejected.condition == EBuildCondition.PowerTooClose || rejected.condition == EBuildCondition.WindTooClose ||
                         rejected.condition == EBuildCondition.GeothermalTooClose || rejected.condition == EBuildCondition.Collide))
                    {
                        ConstructionClearance.RejectPower(tool.factory,rejected);
                        throw new RejectedPowerSite(rejected,rejected.item.name + " · " + reason);
                    }
                    if (rejected.desc.veinMiner && rejected.condition == EBuildCondition.Collide)
                    {
                        SurfaceSupply.RejectMine(tool.factory, rejected.lpos, rejected.lrot);
                        throw new RejectedMineSite(rejected, rejected.item.name + " · " + reason);
                    }
                    throw new ProductionSiteUnavailable(rejected.item.name + " 건설 중단. " + reason);
                }

                if (plannedVeins != null)
                {
                    var live = MiningPlacement.LiveTargets(tool.factory, plannedVeins, plannedVeins.Length,
                        extractor.parameters, extractor.paramCount);
                    if (!MiningPlacement.HasSockets(tool.factory,live))
                    {
                        SurfaceSupply.RejectMine(tool.factory, extractor.lpos, extractor.lrot);
                        throw new RejectedMineSite(extractor, "채굴기 건설 전 광맥이 고갈되었거나 채굴 범위가 바뀌어 부지를 다시 찾습니다.");
                    }
                    extractor.parameters = live;
                    extractor.paramCount = live.Length;
                }

                if (!CompanionConstruction.Submit(tool.factory, parts, place))
                    throw new InvalidOperationException("분류기 결제 또는 연결을 확인할 수 없어 자동 건설을 정지했습니다.");
                if (parts.Any(part => part.objId >= 0))
                    throw new InvalidOperationException("건설 예약 일부를 확인할 수 없습니다. 게임 화면에서 배치 상태를 확인하세요.");
            }
            finally
            {
                tool.buildPreviews.Clear();
                model.cursorState = cursorState;
                model.cursorText = cursorText;
                model.promptText = prompt;
                tip.gridLen = gridLength;
                UICursor.SetCursor((ECursor)cursor);
            }
        }

        public void Dispose()
        {
            if (click.player==null && path.player==null && inserter.player==null) return;
            click.Release();
            path.Release();
            inserter.Release();
        }

        private static StorageComponent SnapshotPackage(StorageComponent snapshot, Player owner)
        {
            if (snapshot == null)
                snapshot = new StorageComponent(owner.package.size);
            if (snapshot.size != owner.package.size)
                snapshot.SetSize(owner.package.size);
            Array.Copy(owner.package.grids, snapshot.grids, snapshot.size);
            return snapshot;
        }

        private sealed class AddonTool : BuildTool_Addon
        {
            internal void Snapshot() { tmpPackage = SnapshotPackage(tmpPackage, player); }
            internal void Release() { if (tmpPackage != null) tmpPackage.Free(); tmpPackage = null; _Free(); }
        }

        private sealed class ClickTool : BuildTool_Click
        {
            internal void Snapshot() { tmpPackage = SnapshotPackage(tmpPackage, player); }
            internal void Release() { if (tmpPackage != null) tmpPackage.Free(); tmpPackage = null; _Free(); }
        }

        private sealed class PathTool : BuildTool_Path
        {
            internal void Snapshot() { tmpPackage = SnapshotPackage(tmpPackage, player); }
            internal void Release() { if (tmpPackage != null) tmpPackage.Free(); tmpPackage = null; _Free(); }
        }

        private sealed class InserterTool : BuildTool_Inserter
        {
            internal void Snapshot() { tmpPackage = SnapshotPackage(tmpPackage, player); }
            internal void Release() { if (tmpPackage != null) tmpPackage.Free(); tmpPackage = null; _Free(); }
        }

        // The regular belt tool needs its second (path) stage. Keep that command on a
        // private inactive controller so the user's actual command queue stays independent.
        private sealed class PathCommand : IDisposable
        {
            private readonly PathTool tool;
            private readonly PlayerController realController;
            private readonly GameObject host;

            internal PathCommand(PathTool tool, PlayerController realController)
            {
                this.tool = tool;
                this.realController = realController;
                host = new GameObject("DSP Layout Planner path check") { hideFlags = HideFlags.HideAndDontSave };
                host.SetActive(false);
                try
                {
                    var controller = host.AddComponent<PlayerController>();
                    controller.enabled = false;
                    controller.cmd = new CommandState { stage = 1 };
                    SetController.Invoke(tool, new object[] { controller });
                }
                catch
                {
                    Dispose();
                    throw;
                }
            }

            public void Dispose()
            {
                try { SetController.Invoke(tool, new object[] { realController }); }
                finally { UnityEngine.Object.DestroyImmediate(host); }
            }
        }
    }
}
