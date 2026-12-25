using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using UnityEngine;

namespace DspLayoutPlanner
{
    // Fixed sockets can be checked before their buildings exist. A belt
    // pickup is a point on a CargoPath, not the centre of a belt tile.
    internal static class SorterPlacement
    {
        // Both native routes debit the item but use the model for construction.
        // Check both sources of the descriptor before dispatch by isInserter.
        internal static bool ValidItem(PlanetFactory f,BuildPreview p)
        {
            if (f==null || p==null || p.item==null || p.desc==null || p.item.ID<=0) return false;
            var item=p.item;
            var catalog=f.gameData==null ? item : LDB.items.Select(item.ID);
            if (catalog==null || catalog.ID!=item.ID || catalog.ModelIndex!=item.ModelIndex) return false;
            if (!p.desc.isInserter && (item.prefabDesc==null || !item.prefabDesc.isInserter) &&
                (catalog.prefabDesc==null || !catalog.prefabDesc.isInserter)) return true;
            // An offline component-only request may carry just the item key
            // and a type flag. Resolve the complete definition from the catalog.
            bool keyOnly=f.planet!=null && f.planet.aux==null && !item.IsEntity &&
                item.prefabDesc==null && p.desc.modelIndex==0;
            var resolved=catalog.prefabDesc;
            if (!p.desc.isInserter || resolved==null || !resolved.isInserter ||
                !keyOnly && (item.prefabDesc!=p.desc || resolved!=p.desc) ||
                item.ModelIndex!=resolved.modelIndex || item.ModelIndex<0 || item.ModelIndex>short.MaxValue ||
                item.ID>short.MaxValue) return false;
            // Reduced catalogs can omit a separate model entry.
            if (item.ModelIndex==0) return f.gameData==null;
            var models=LDB.models;
            var model=models==null ? null : models.Select(item.ModelIndex);
            return model==null || model.ID==item.ModelIndex && (model.prefabDesc==null || model.prefabDesc==resolved);
        }

        internal static void RequireItem(PlanetFactory f,BuildPreview p)
        {
            if (!ValidItem(f,p)) throw new RejectedSorterSite(p,"건설 품목과 모델의 분류기 규격이 일치하지 않습니다.");
        }

        internal static bool MayBeBuried(PlanetFactory f,BuildPreview p)
        {
            if (f==null || f.planet==null || p==null) return true;
            float radius=f.planet.realRadius-0.1f;
            return (p.lpos+p.lrot*Vector3.up).sqrMagnitude<radius*radius &&
                (p.lpos2+p.lrot2*Vector3.up).sqrMagnitude<radius*radius;
        }

        private struct Socket
        {
            internal Vector3 Center;
            internal Pose Pose;
            internal bool Belt;
        }

        private static bool Resolve(PlanetFactory f, int id, BuildPreview planned, int slot, out Socket end)
        {
            end = new Socket();
            PrefabDesc desc;
            Quaternion rot;
            if (id > 0 && Endpoint(f,id,true))
            {
                if (f.entityConnPool==null || id>=f.entityConnPool.Length/16) return false;
                var e = f.entityPool[id];
                end.Center = e.pos;
                rot = e.rot;
                var model = LDB.models == null ? null : LDB.models.Select(e.modelIndex);
                var item = LDB.items.Select(e.protoId);
                desc = model != null && model.prefabDesc != null ? model.prefabDesc : item == null ? null : item.prefabDesc;
                if (desc != null && desc.multiLevel && !desc.multiLevelAllowPortsOrSlots)
                {
                    bool output;
                    int below, otherSlot;
                    f.ReadObjectConn(id, LabStack.BottomSlot, out output, out below, out otherSlot);
                    if (below != 0) return false;
                }
            }
            else if (id == 0 && planned != null)
            {
                end.Center = planned.lpos;
                rot = planned.lrot;
                desc = planned.desc;
                if (desc != null && desc.multiLevel && !desc.multiLevelAllowPortsOrSlots &&
                    planned.inputToSlot == LabStack.BottomSlot) return false;
            }
            else return false;
            if (desc == null || desc.isInserter) return false;
            end.Belt = desc.isBelt;
            if (end.Belt) return slot == -1;
            if (slot < 0 || desc.slotPoses == null || slot >= desc.slotPoses.Length) return false;
            var local = desc.slotPoses[slot];
            end.Pose = new Pose(end.Center + rot * local.position, rot * local.rotation);
            return true;
        }

        // Same height, distance and span limits as the native confirmation.
        internal static EBuildCondition Geometry(PlanetFactory f, BuildPreview p, out int span)
        {
            span = 0;
            Socket a, b;
            if (f==null || p==null || !Resolve(f,p.inputObjId,p.input,p.inputFromSlot,out a) ||
                !Resolve(f,p.outputObjId,p.output,p.outputToSlot,out b)) return EBuildCondition.NeedConn;
            if (!a.Belt && !b.Belt)
            {
                var axis = b.Pose.position - a.Pose.position;
                float bias = Mathf.Max(Mathf.Max(Vector3.Angle(axis,a.Pose.forward), Vector3.Angle(-axis,b.Pose.forward)),
                    180f - Vector3.Angle(a.Pose.forward,b.Pose.forward));
                if (!(bias < 14f)) return EBuildCondition.TooSkew;
            }
            var from = a.Belt ? p.lpos : a.Pose.position;
            var to = b.Belt ? p.lpos2 : b.Pose.position;
            if (!(from.sqrMagnitude >= 1 && to.sqrMagnitude >= 1 && (to-from).sqrMagnitude >= 1) ||
                f.planet == null || f.planet.aux == null || f.planet.aux.mainGrid == null) return EBuildCondition.Failure;
            Vector3 center = a.Belt == b.Belt ? (a.Center+b.Center)*.5f : a.Belt ? b.Center : a.Center;
            float width = f.planet.aux.mainGrid.CalcSegmentsAcross(center,from,to);
            float rise = (from.magnitude-to.magnitude)/.2f;
            bool pair = a.Belt && b.Belt, single = a.Belt != b.Belt;
            if (!((to-from).magnitude <= (pair ? 5f : single ? 5.5f : 7.5f) &&
                width <= (pair ? 3.2f : single ? 3.499f : 3.799f))) return EBuildCondition.TooFar;
            if (!(Mathf.Sqrt(width*width+rise*rise) >= (pair ? .8f : single ? .88f : 1.451f))) return EBuildCondition.TooClose;
            span = Mathf.RoundToInt(Mathf.Clamp(width - (!pair && !single ? .3f : 0), 1f, 3f));
            return EBuildCondition.Ok;
        }

        private static void Bind(Type type, object tool, string name, object value)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var field = type.GetField(name,flags) ?? type.GetField("<"+name+">k__BackingField",flags);
            if (field == null) throw new MissingFieldException(type.Name,name);
            field.SetValue(tool,value);
        }

        // Use the game's selector on a private command and preview list.
        // The private UI is inactive. No player controller, inventory, cursor,
        // live preview or factory connection is handed to a placement method.
        private static BuildTool_Inserter CreateSelector()
        {
            var t = new BuildTool_Inserter {
                posePairs=new List<BuildTool_Inserter.PosePair>(16),
                startSlots=new List<BuildTool_Inserter.SlotPoint>(16),
                endSlots=new List<BuildTool_Inserter.SlotPoint>(16) };
            var ctrl = (PlayerController)FormatterServices.GetUninitializedObject(typeof(PlayerController));
            ctrl.cmd = new CommandState { stage = 1, mode = 3 };
            var ui = (UIGame)FormatterServices.GetUninitializedObject(typeof(UIGame));
            ui.inserterBuildTip = (UIInserterBuildTip)FormatterServices.GetUninitializedObject(typeof(UIInserterBuildTip));
            Bind(typeof(BuildTool_Inserter), t, "uiGame", ui);
            Bind(typeof(BuildTool), t, "controller", ctrl);
            Bind(typeof(BuildTool), t, "gameData", new GameData());
            Bind(typeof(BuildTool), t, "actionBuild", new PlayerAction_Build {
                model = new BuildModel(), templatePreviews = new List<BuildPreview>() });
            Bind(typeof(BuildTool), t, "buildPreviews", new List<BuildPreview>(1));
            return t;
        }

        [ThreadStatic] private static BuildTool_Inserter selector;

        private static bool Live(PlanetFactory f, int id)
        {
            return Endpoint(f,id,false);
        }

        private static bool Endpoint(PlanetFactory f,int id,bool geometryOnly)
        {
            if (f==null || id<=0 || id>=f.entityCursor || f.entityPool==null || f.entityCursor>f.entityPool.Length ||
                f.entityPool[id].id!=id || f.entityPool[id].protoId<=0) return false;
            var e=f.entityPool[id];
            if (f.planet!=null && f.planet.aux!=null)
            {
                var item=LDB.items.Select(e.protoId);
                if (item==null || item.prefabDesc==null ||
                    (e.modelIndex==0 ? e.modelId!=0 : item.ModelIndex!=e.modelIndex) ||
                    item.prefabDesc.isBelt!=(e.beltId>0)) return false;
            }
            if (e.beltId==0) return true;
            var t=f.cargoTraffic;
            if (t==null || e.beltId<0 || e.beltId>=t.beltCursor || t.beltPool==null ||
                t.beltCursor>t.beltPool.Length) return false;
            var b=t.beltPool[e.beltId];
            if (b.entityId!=id || b.id!=e.beltId || b.segPathId<=0 || b.segPathId>=t.pathCursor ||
                t.pathPool==null || t.pathCursor>t.pathPool.Length) return false;
            var path=t.GetCargoPath(b.segPathId);
            if (path==null || path.id!=b.segPathId || path.belts==null || path.pathLength<1 ||
                path.pointPos==null || path.pointRot==null || path.pointPos.Length<path.pathLength ||
                path.pointRot.Length<path.pathLength) return false;
            // DeterminePreviews walks the whole list before ranking nearby taps.
            bool found=false;
            foreach (int index in path.belts)
            {
                if (index<=0 || index>=t.beltCursor) return false;
                var other=t.beltPool[index];
                int entity=other.entityId;
                if (other.id!=index || other.segPathId!=path.id || entity<=0 || entity>=f.entityCursor ||
                    f.entityPool[entity].id!=entity || f.entityPool[entity].beltId!=index ||
                    other.segIndex<0 || other.segLength<=0 || other.segIndex>path.pathLength-other.segLength ||
                    other.segPivotOffset<0 || other.segPivotOffset>=other.segLength) return false;
                if (index==b.id) found=true;
            }
            if (found) return path.pointPos[b.segIndex+b.segPivotOffset].sqrMagnitude>1;
            // A component-only recovery survey can have a cargo buffer with
            // no sampled geometry. Never use that buffer for selector or payment.
            return geometryOnly && f.gameData==null && e.modelIndex==0 && e.modelId==0 &&
                path.belts.Count==0 && b.segIndex>=0 && b.segLength>0 && b.segIndex<=path.pathLength-b.segLength &&
                b.segPivotOffset>=0 && b.segPivotOffset<b.segLength &&
                path.pointPos[b.segIndex+b.segPivotOffset].Equals(Vector3.zero);
        }

        private static bool Selectable(PlanetFactory f,int id)
        {
            if (!Live(f,id) || f.entityConnPool==null || id>=f.entityConnPool.Length/16) return false;
            var e=f.entityPool[id];
            if (e.beltId==0)
            {
                var item=LDB.items.Select(e.protoId);
                return item!=null && item.prefabDesc!=null && !item.prefabDesc.isInserter &&
                    item.prefabDesc.slotPoses!=null;
            }
            var t=f.cargoTraffic;
            return t.GetCargoPath(t.beltPool[e.beltId].segPathId).pathLength>=10;
        }

        internal static BuildPreview Select(PlanetFactory f, BuildPreview p)
        {
            if (!ValidItem(f,p) || !p.desc.isInserter || f.planet==null || f.planet.aux==null ||
                f.cargoTraffic==null || f.cargoTraffic.beltPool==null || !Selectable(f,p.inputObjId) || !Selectable(f,p.outputObjId) || !(p.lpos2.sqrMagnitude>=1)) return null;
            var t = selector ?? (selector = CreateSelector());
            t.planet=f.planet;
            t.factory=f;
            t.handItem=p.item;
            t.handPrefabDesc=p.desc;
            t.controller.cmd.refId=p.item.ID;
            t.startObjectId=p.inputObjId;
            t.castObjectId=p.outputObjId;
            t.startObjectPos=f.entityPool[p.inputObjId].pos;
            t.cursorTarget=t.castObjectPos=f.entityPool[p.outputObjId].pos;
            t.cursorValid=true;
            t.mouseRay=new Ray(p.lpos2+p.lpos2.normalized*25f,-p.lpos2.normalized);
            bool gui=VFInput.onGUI, ready=VFInput.readyToBuild;
            try
            {
                VFInput.onGUI=true;
                VFInput.readyToBuild=false;
                t.DeterminePreviews();
                return t.buildPreviews.Count==1 ? t.buildPreviews[0] : null;
            }
            finally
            {
                VFInput.readyToBuild=ready;
                VFInput.onGUI=gui;
                t.buildPreviews.Clear();
                t.factory=null;
                t.planet=null;
            }
        }

        private static bool SameSockets(BuildPreview p, BuildPreview v)
        {
            return v != null && v.condition == EBuildCondition.Ok &&
                p.inputObjId == v.inputObjId && p.outputObjId == v.outputObjId &&
                p.inputFromSlot == v.inputFromSlot && p.outputToSlot == v.outputToSlot &&
                p.inputToSlot == v.inputToSlot && p.outputFromSlot == v.outputFromSlot;
        }

        // Only a newly quoted arm can adopt a selected point on its own tile.
        // Never silently redirect a paid or submitted arm to a neighbour.
        internal static void Plan(PlanetFactory f, BuildPreview p)
        {
            var v = Select(f,p);
            int span;
            if (!SameSockets(p,v) || Geometry(f,v,out span) != EBuildCondition.Ok)
                throw new RejectedSorterSite(p, "분류기의 설치 각도, 연결 대상 또는 거리가 달라 위치를 다시 찾습니다.");
            p.lpos=v.lpos; p.lpos2=v.lpos2; p.lrot=v.lrot; p.lrot2=v.lrot2;
            p.inputOffset=v.inputOffset; p.outputOffset=v.outputOffset;
            p.SetOneParameter(span);
        }

        // Finite lanes stop at the last pickup. Reject a survey whose terminal
        // centre falls outside vanilla's 11 degree belt/socket cone. An upstream
        // alternative may be legal but miss cargo already stopped at the end.
        internal static bool CanPickAtEnd(BuildPreview p)
        {
            if (p==null || p.desc==null || p.input!=null && p.input.desc==null ||
                p.output!=null && p.output.desc==null) return false;
            if (!p.desc.isInserter || p.input==null || !p.input.desc.isBelt || p.input.output!=null ||
                p.input.outputObjId!=0 || p.output==null || p.output.desc.isBelt || p.inputObjId!=0 ||
                p.outputObjId!=0 || p.inputFromSlot!=-1 || p.inputOffset!=0) return true;
            var slots=p.output.desc.slotPoses;
            if (slots==null || p.outputToSlot<0 || p.outputToSlot>=slots.Length) return false;
            var socket=slots[p.outputToSlot];
            var axis=p.input.lpos-(p.output.lpos+p.output.lrot*socket.position);
            var facing=p.output.lrot*socket.forward;
            var along=p.input.lrot*Vector3.forward;
            return Vector3.Angle(axis,facing)<11f &&
                Mathf.Abs(Mathf.Repeat(Vector3.Angle(axis,along)+45f,90f)-45f)<11f;
        }

        internal static bool Fresh(BuildPreview p)
        {
            return p!=null && p.desc!=null && p.desc.isInserter && p.objId==0 && p.condition==EBuildCondition.Ok && p.coverObjId==0 && p.coverbp==null &&
                !p.willRemoveCover && !p.willReconstructCover && p.addonObjId==0 && p.addonbp==null &&
                p.inputToSlot==1 && p.outputFromSlot==0;
        }

        internal static void RequireSingleArm(BuildPreview[] parts)
        {
            if (parts==null || parts.Length==0) throw new ProductionSiteUnavailable("건설 계획이 없습니다.");
            if (parts.Length==1 || !AutomationActor.IsCompanion) return;
            foreach (var p in parts)
                if (p==null || p.desc==null || p.desc.isInserter)
                    throw new RejectedSorterSite(p,"분류기는 하나씩 연결 상태를 확인한 뒤 결제합니다.");
        }

        private static BuildPreview Scratch(BuildPreview p)
        {
            return new BuildPreview {item=p.item,desc=p.desc,input=p.input,output=p.output,
                inputObjId=p.inputObjId,outputObjId=p.outputObjId,inputFromSlot=p.inputFromSlot,
                inputToSlot=p.inputToSlot,outputFromSlot=p.outputFromSlot,outputToSlot=p.outputToSlot,
                lpos=p.lpos,lpos2=p.lpos2,lrot=p.lrot,lrot2=p.lrot2,inputOffset=p.inputOffset,
                outputOffset=p.outputOffset,filterId=p.filterId,recipeId=p.recipeId,tilt=p.tilt,
                paramCount=p.paramCount,parameters=p.parameters==null?null:(int[])p.parameters.Clone()};
        }

        internal static bool Bound(PlanetFactory f,int id,BuildPreview reference)
        {
            if (!Live(f,id)) return false;
            var e=f.entityPool[id];
            var system=f.factorySystem;
            if (e.inserterId!=0 || e.assemblerId<0 || e.labId<0 ||
                e.assemblerId>0 && (system==null || system.assemblerPool==null ||
                    e.assemblerId>=system.assemblerCursor || e.assemblerId>=system.assemblerPool.Length) ||
                e.labId>0 && (system==null || system.labPool==null ||
                    e.labId>=system.labCursor || e.labId>=system.labPool.Length)) return false;
            return reference==null || reference.item!=null && reference.desc!=null &&
                (reference.objId<=0 || reference.objId==id) && reference.item.ModelIndex==f.entityPool[id].modelIndex &&
                reference.desc.isBelt==(e.beltId>0) && ConstructionRecovery.Matches(f,id,reference);
        }

        internal static bool UsableVolume(BuildPreview arm)
        {
            var delta=arm.lpos2-arm.lpos;
            float length=delta.magnitude;
            if (!(length>=0.01f && length<=32f)) return false;
            var up=arm.lrot*Vector3.up+arm.lrot2*Vector3.up;
            return Vector3.Cross(up,delta/length).normalized.sqrMagnitude>=0.1f;
        }

        // The offset is provisional. A draft may point at the tile center or
        // anywhere on its own segment, never at an unrelated piece of path.
        private static bool NearTap(PlanetFactory f,int id,Vector3 center,Vector3 point)
        {
            // Translated blueprint taps can be offset along a proposed tile.
            // There is no path to sample until that belt has been built.
            if (id==0) return (point-center).sqrMagnitude<=4f && f.planet!=null && f.planet.aux!=null &&
                f.planet.aux.mainGrid!=null && f.planet.aux.mainGrid.CalcSegmentsAcross(center,center,point)<=1f;
            var t=f.cargoTraffic;
            var b=t.beltPool[f.entityPool[id].beltId];
            var path=t.GetCargoPath(b.segPathId);
            var pivot=path.pointPos[b.segIndex+b.segPivotOffset];
            if (!((pivot-center).sqrMagnitude<=1f)) return false;
            if ((point-center).sqrMagnitude<=0.04f) return true;
            var at=point+point.normalized*.15f;
            for (int i=b.segIndex;i<b.segIndex+b.segLength && i+1<path.pathLength;i++)
            {
                var v=path.pointPos[i+1]-path.pointPos[i];
                var d=at-path.pointPos[i];
                float u=v.sqrMagnitude>0 ? Mathf.Clamp01(Vector3.Dot(d,v)/v.sqrMagnitude) : 0f;
                if ((d-v*u).sqrMagnitude<=0.04f) return true;
            }
            return false;
        }

        private static bool DraftEnds(PlanetFactory f,BuildPreview p)
        {
            Socket a,b;
            if (!UsableVolume(p) || !Resolve(f,p.inputObjId,p.input,p.inputFromSlot,out a) ||
                !Resolve(f,p.outputObjId,p.output,p.outputToSlot,out b) ||
                a.Belt && !NearTap(f,p.inputObjId,a.Center,p.lpos) ||
                b.Belt && !NearTap(f,p.outputObjId,b.Center,p.lpos2)) return false;
            if (!a.Belt) { p.lpos=a.Pose.position; p.lrot=a.Pose.rotation; }
            if (!b.Belt) { p.lpos2=b.Pose.position; p.lrot2=b.Pose.rotation*Quaternion.Euler(0f,180f,0f); }
            return true;
        }

        internal sealed class Quote
        {
            private readonly PlanetFactory f;
            private readonly HashSet<BuildPreview> pending;
            private readonly Dictionary<BuildPreview,int> built;
            private readonly HashSet<int> live=new HashSet<int>();
            private readonly HashSet<Tuple<BuildPreview,int>> planned=new HashSet<Tuple<BuildPreview,int>>();

            internal Quote(PlanetFactory factory,BuildPreview[] layout,Dictionary<BuildPreview,int> completed)
            {
                f=factory;
                pending=new HashSet<BuildPreview>(layout);
                built=completed;
            }

            private bool Bind(ref int id,BuildPreview part)
            {
                if (id<0) return false;
                if (part==null) return Live(f,id);
                if (!ValidItem(f,part) || part.desc.isInserter) return false;
                int owner;
                if (built!=null && built.TryGetValue(part,out owner))
                {
                    if (pending.Contains(part) || id!=0 && id!=owner) return false;
                    id=owner;
                }
                else if (id==0) return part.objId==0 && pending.Contains(part);
                else if (pending.Contains(part) || built!=null) return false;
                return Bound(f,id,part);
            }

            private bool Claim(int id,BuildPreview part,int slot,RemovedArm recovery)
            {
                if (id!=0)
                {
                    if (recovery!=null && slot>=0) return live.Add(id*16+slot);
                    return Available(f,id,slot,live)==SlotState.Free;
                }
                if (!part.desc.isBelt)
                    return slot>=0 && slot<16 && planned.Add(Tuple.Create(part,slot));
                if (slot!=-1) return false;
                for (int tap=4;tap<12;tap++)
                    if (planned.Add(Tuple.Create(part,tap))) return true;
                return false;
            }

            internal BuildPreview Reserve(BuildPreview arm)
            {
                RequireItem(f,arm);
                var p=Scratch(arm);
                if (!Fresh(arm) || built!=null && built.ContainsKey(arm) ||
                    !Bind(ref p.inputObjId,p.input) || !Bind(ref p.outputObjId,p.output) ||
                    p.inputObjId==p.outputObjId && (p.inputObjId!=0 || p.input==p.output))
                    throw new RejectedSorterSite(arm,"분류기의 미결제 연결 대상이 변경됐습니다.");
                RemovedArm recovery=null;
                if (p.inputObjId>0 && p.outputObjId>0)
                {
                    if (!Free(f,p,null)) throw new RejectedSorterSite(arm,"분류기 연결 슬롯이 변경됐습니다.");
                    // A recovered host still consumes a separate free belt tap.
                    recovery=RemovedArm.Find(f,p);
                    Plan(f,p);
                }
                else if (!DraftEnds(f,p))
                    throw new RejectedSorterSite(arm,"분류기의 연결 위치 또는 설치 공간이 변경됐습니다.");
                int span;
                if (!UsableVolume(p) || Geometry(f,p,out span)!=EBuildCondition.Ok ||
                    !Claim(p.inputObjId,p.input,p.inputFromSlot,recovery) ||
                    !Claim(p.outputObjId,p.output,p.outputToSlot,recovery))
                    throw new RejectedSorterSite(arm,"분류기의 거리 또는 연결 슬롯을 다시 확인합니다.");
                return p;
            }
        }

        private static bool Exact(Quaternion a,Quaternion b)
        {
            return a.x==b.x && a.y==b.y && a.z==b.z && a.w==b.w;
        }

        // Two detached callers construct fixed links from their endpoint chord.
        // Only these original orientations can be translated to socket poses.
        internal static bool CanonicalizeFixedDraft(PlanetFactory f,BuildPreview[] parts)
        {
            if (parts==null || parts.Length!=1 || !ValidItem(f,parts[0]) || !parts[0].desc.isInserter || !AutomationActor.Away ||
                AutomationActor.Current.factory!=f || !RemoteTerrain.Idle(f.planet)) return false;
            var p=parts[0];
            if (!Fresh(p) || p.inputFromSlot<0 || p.outputToSlot<0 ||
                p.inputOffset!=0 || p.outputOffset!=0 || p.paramCount!=1 || p.parameters==null ||
                p.parameters.Length==0 || !Free(f,p,null)) return false;
            var delta=p.lpos2-p.lpos;
            if (!(delta.sqrMagnitude>=1) || !Exact(p.lrot,Quaternion.LookRotation(delta,p.lpos.normalized))) return false;
            if (p.input==null && p.output==null)
            {
                if (!Exact(p.lrot2,Quaternion.LookRotation(delta,p.lpos2.normalized))) return false;
            }
            else if (p.input==null || p.output==null || !Bound(f,p.inputObjId,p.input) ||
                !Bound(f,p.outputObjId,p.output) || !Exact(p.lrot2,Quaternion.LookRotation(-delta,p.lpos2.normalized)))
                return false;
            var chosen=Scratch(p);
            try { Plan(f,chosen); }
            catch (RejectedSorterSite) { return false; }
            if (!SameSockets(p,chosen) || !((p.lpos-chosen.lpos).sqrMagnitude<=1e-8f &&
                (p.lpos2-chosen.lpos2).sqrMagnitude<=1e-8f) || p.inputOffset!=chosen.inputOffset ||
                p.outputOffset!=chosen.outputOffset || p.parameters[0]!=chosen.parameters[0] ||
                SameRotation(p.lrot,chosen.lrot) && SameRotation(p.lrot2,chosen.lrot2)) return false;
            p.lrot=chosen.lrot;
            p.lrot2=chosen.lrot2;
            return true;
        }

        // WriteObjectConn may replace a fixed connection or leave a full
        // belt unlinked. Reserve the very slots it would take, without
        // writing to the factory or keeping a reservation between quotes.
        internal enum SlotState { Free, Changed, Occupied, BrokenLink }

        // WriteObjectConn clears both sides of the previous link. An absent
        // owner or a reused ID does not give permission to overwrite it.
        private static bool Paired(PlanetFactory f,int entity,int slot)
        {
            if (f==null || slot<0 || slot>=16 || entity<=0 || entity>=f.entityCursor ||
                f.entityPool==null || entity>=f.entityPool.Length || f.entityConnPool==null ||
                entity>=f.entityConnPool.Length/16) return false;
            bool output,reverse;
            int other,port,back,origin;
            f.ReadObjectConn(entity,slot,out output,out other,out port);
            if (other==0 || other==int.MinValue || other==entity || port<0 || port>=16) return false;
            if (other>0)
            {
                if (other>=f.entityCursor || f.entityPool==null || other>=f.entityPool.Length ||
                    f.entityPool[other].id!=other || other>=f.entityConnPool.Length/16) return false;
            }
            else if (-other>=f.prebuildCursor || f.prebuildPool==null || -other>=f.prebuildPool.Length ||
                f.prebuildPool[-other].id!=-other || f.prebuildConnPool==null || -other>=f.prebuildConnPool.Length/16) return false;
            f.ReadObjectConn(other,port,out reverse,out back,out origin);
            return reverse!=output && back==entity && origin==slot;
        }

        private static SlotState Available(PlanetFactory f,int entity,int slot,HashSet<int> claims)
        {
            if(!Live(f,entity) || f.entityConnPool==null)return SlotState.Changed;
            bool belt=f.entityPool[entity].beltId!=0;
            if(belt ? slot!=-1 : slot<0 || slot>=16)return SlotState.Changed;
            int first=belt?4:slot,limit=belt?12:slot+1;
            for(int i=first;i<limit;i++)
            {
                int key=entity*16+i;
                if (key<0 || key>=f.entityConnPool.Length) return SlotState.Changed;
                if (f.entityConnPool[key]==0 && (claims==null || claims.Add(key)))return SlotState.Free;
            }
            // Check reciprocity only on failure. A sorter may still use a
            // different, empty tap on the same belt without touching a link.
            for(int i=first;i<limit;i++)
                if(f.entityConnPool[entity*16+i]!=0 && !Paired(f,entity,i)) return SlotState.BrokenLink;
            return SlotState.Occupied;
        }

        internal static SlotState Slots(PlanetFactory f,BuildPreview arm,HashSet<int> claims)
        {
            if(arm==null || arm.inputObjId==arm.outputObjId)return SlotState.Changed;
            var input=Available(f,arm.inputObjId,arm.inputFromSlot,claims);
            var result=input==SlotState.Free ? Available(f,arm.outputObjId,arm.outputToSlot,claims) : input;
            if(result==SlotState.BrokenLink && claims==null && RemovedArm.Find(f,arm)!=null)
                return SlotState.Free;
            return result;
        }

        private static bool Connected(PlanetFactory f,int id,int slot,bool sends,int peer,int port)
        {
            int target,other;
            bool output;
            f.ReadObjectConn(id,slot,out output,out target,out other);
            return target==peer && other==port && output==sends;
        }

        // Freeze values before the native callback can change the preview or
        // its shared parameter array. Loaded ghosts may have display handles.
        internal sealed class ArmOrder
        {
            private readonly int item,model,filter,recipe,span,inputOffset,outputOffset;
            private readonly float tilt;
            private readonly Vector3 start,end;
            private readonly Quaternion from,to;
            private readonly int input,output,source,destination;
            private readonly int inputProto,outputProto,inputBelt,outputBelt;
            private readonly Vector3 inputPos,outputPos;
            private readonly int inputModel,outputModel;
            private readonly Quaternion inputRot,outputRot;
            private readonly BuildPreview selected;

            // The native copy keeps its own parameters array until removal.
            // Bind the observed endpoint models to that allocation, not its reusable ID.
            private static readonly ConditionalWeakTable<int[],Tuple<int,int>> paidModels =
                new ConditionalWeakTable<int[],Tuple<int,int>>();

            internal void RememberModels(PlanetFactory f,int ghost)
            {
                var key=f.prebuildPool[-ghost].parameters;
                paidModels.GetValue(key,delegate { return Tuple.Create(inputModel,outputModel); });
            }

            internal bool SameModels(PlanetFactory f,int ghost)
            {
                Tuple<int,int> models;
                var key=f.prebuildPool[-ghost].parameters;
                if (key!=null && paidModels.TryGetValue(key,out models))
                    return inputModel==models.Item1 && outputModel==models.Item2;
                // After a real reload no runtime witness remains. Require
                // catalog models on both live endpoints in that case.
                return f.gameData==null || f.planet==null || f.planet.aux==null ||
                    inputModel!=0 && outputModel!=0;
            }

            internal ArmOrder(PlanetFactory f,BuildPreview p)
            {
                if (f!=null && f.gameData!=null) RequireItem(f,p);
                if (p==null || p.item==null || p.paramCount!=1 || p.parameters==null || p.parameters.Length==0 ||
                    p.inputToSlot!=1 || p.outputFromSlot!=0 || p.inputObjId==p.outputObjId ||
                    !Bound(f,p.inputObjId,p.input) || !Bound(f,p.outputObjId,p.output))
                    throw new RejectedSorterSite(p,"분류기의 결제 대상을 확인할 수 없습니다.");
                item=p.item.ID; model=p.item.ModelIndex; filter=p.filterId; recipe=p.recipeId;
                span=p.parameters[0]; inputOffset=p.inputOffset; outputOffset=p.outputOffset; tilt=p.tilt;
                start=p.lpos; end=p.lpos2; from=p.lrot; to=p.lrot2;
                input=p.inputObjId; output=p.outputObjId; source=p.inputFromSlot; destination=p.outputToSlot;
                var a=f.entityPool[input]; var b=f.entityPool[output];
                inputProto=a.protoId; outputProto=b.protoId; inputBelt=a.beltId; outputBelt=b.beltId;
                inputPos=a.pos; outputPos=b.pos;
                inputModel=a.modelIndex; outputModel=b.modelIndex;
                inputRot=a.rot; outputRot=b.rot;
                selected=Scratch(p);
            }

            internal bool Paid(PlanetFactory f,int ghost)
            {
                if (ghost>=0 || ghost==int.MinValue || -ghost>=f.prebuildCursor ||
                    f.prebuildPool==null || -ghost>=f.prebuildPool.Length) return false;
                var g=f.prebuildPool[-ghost];
                return g.id==-ghost && MatchesRequest(g);
            }

            internal bool MatchesRequest(PrebuildData g)
            {
                return g.itemRequired==0 && !g.isDestroyed && g.ruinId==0 &&
                    g.protoId==item && g.modelIndex==model && g.tilt==tilt && g.pos.Equals(start) && g.pos2.Equals(end) &&
                    Exact(g.rot,from) && Exact(g.rot2,to) && g.pickOffset==inputOffset && g.insertOffset==outputOffset &&
                    g.filterId==filter && g.recipeId==recipe && g.paramCount==1 &&
                    g.parameters!=null && g.parameters.Length>0 && g.parameters[0]==span;
            }

            private static bool Pair(PlanetFactory f,int ghost,int port,int id,int socket,int proto,int belt,
                Vector3 pos,int model,Quaternion rotation)
            {
                if (!Live(f,id) || id>=f.entityConnPool.Length/16) return false;
                var e=f.entityPool[id];
                if (e.protoId!=proto || e.modelIndex!=model || e.beltId!=belt || !e.pos.Equals(pos) ||
                    belt==0 && !Exact(e.rot,rotation) && !SameRotation(e.rot,rotation)) return false;
                bool sends;
                int peer,slot;
                f.ReadObjectConn(ghost,port,out sends,out peer,out slot);
                return sends==(port==0) && peer==id &&
                    (belt>0 ? socket==-1 && slot>=4 && slot<12 : socket>=0 && socket<16 && slot==socket) &&
                    Connected(f,id,slot,!sends,ghost,port);
            }

            internal bool Linked(PlanetFactory f,int ghost)
            {
                if (!Paid(f,ghost) || f.prebuildConnPool==null || -ghost>=f.prebuildConnPool.Length/16 ||
                    f.entityConnPool==null) return false;
                for (int port=2;port<16;port++)
                    if (f.prebuildConnPool[-ghost*16+port]!=0) return false;
                // The path, not a belt's display rotation, determines the tap.
                return Pair(f,ghost,1,input,source,inputProto,inputBelt,inputPos,inputModel,inputRot) &&
                    Pair(f,ghost,0,output,destination,outputProto,outputBelt,outputPos,outputModel,outputRot) &&
                    (inputModel==0 && outputModel==0 && (f.planet==null || f.planet.aux==null) ||
                     Matches(f,selected));
            }
        }

        // A reloaded ledger stores internal endpoints as references. Verify
        // those references before reconstituting the two IDs on a copy.
        internal static bool CanFinish(PlanetFactory f,int ghost,BuildPreview part)
        {
            if (!ValidItem(f,part) || !part.desc.isInserter || !UsableVolume(part) ||
                part.condition!=EBuildCondition.Ok || part.objId!=0 && part.objId!=ghost ||
                part.inputToSlot!=1 || part.outputFromSlot!=0 || part.paramCount!=1 || part.parameters==null ||
                part.parameters.Length==0 || ghost>=0 || ghost==int.MinValue ||
                f.prebuildPool==null || f.prebuildCursor>f.prebuildPool.Length ||
                -ghost>=f.prebuildCursor || f.prebuildConnPool==null || -ghost>=f.prebuildConnPool.Length/16)
                return false;
            var p=Scratch(part);
            bool sends;
            int slot;
            if (p.inputObjId==0 && p.input!=null) f.ReadObjectConn(ghost,1,out sends,out p.inputObjId,out slot);
            if (p.outputObjId==0 && p.output!=null) f.ReadObjectConn(ghost,0,out sends,out p.outputObjId,out slot);
            if (p.inputObjId==p.outputObjId || !Bound(f,p.inputObjId,p.input) || !Bound(f,p.outputObjId,p.output)) return false;
            var order=new ArmOrder(f,p);
            return order.SameModels(f,ghost) && order.Linked(f,ghost);
        }

        // A removed sorter can leave a pair of reciprocal records. Only the
        // same fixed socket and belt may supersede that exact pair. A hidden
        // component, a prebuild or a reused ID is still someone else's claim.
        internal sealed class RemovedArm
        {
            private int old, belt, tap, armPort, building, socket;

            private static bool Vacant(PlanetFactory f,int id)
            {
                if(f==null || id<=0 || id>=f.entityCursor || f.entityPool==null || id>=f.entityPool.Length ||
                    f.entityConnPool==null || id>=f.entityConnPool.Length/16) return false;
                var e=f.entityPool[id];
                if(e.id!=0 || e.protoId!=0 || e.modelId!=0 || e.colliderId!=0 || e.inserterId!=0) return false;
                var system=f.factorySystem;
                if(system==null || system.inserterPool==null || system.inserterCursor<1 ||
                    system.inserterCursor>system.inserterPool.Length)return false;
                for(int i=1;i<system.inserterCursor;i++)
                    if(system.inserterPool[i].id==i && system.inserterPool[i].entityId==id)return false;
                for(int i=2;i<16;i++)if(f.entityConnPool[id*16+i]!=0)return false;
                return true;
            }

            internal static RemovedArm Find(PlanetFactory f,BuildPreview p)
            {
                if(f==null || p==null || p.desc==null || !p.desc.isInserter || p.objId!=0 ||
                    p.inputToSlot!=1 || p.outputFromSlot!=0 || f.entityConnPool==null) return null;
                bool pick=p.inputFromSlot==-1;
                int tile=pick?p.inputObjId:p.outputObjId, host=pick?p.outputObjId:p.inputObjId;
                int slot=pick?p.outputToSlot:p.inputFromSlot;
                if((pick?p.inputFromSlot:p.outputToSlot)!=-1 || slot<0 || slot>=16 ||
                    host<=0 || host>=f.entityCursor || host>=f.entityConnPool.Length/16 ||
                    f.entityConnPool[host*16+slot]==0 || !Live(f,host) || f.entityPool[host].beltId!=0 ||
                    !Live(f,tile) || f.entityPool[tile].beltId<=0 || tile*16+11>=f.entityConnPool.Length) return null;
                bool output;
                int id,port,target,point;
                f.ReadObjectConn(host,slot,out output,out id,out port);
                if(output==pick || port!=(pick?0:1) || !Vacant(f,id) || !Connected(f,id,port,pick,host,slot))return null;
                f.ReadObjectConn(id,1-port,out output,out target,out point);
                if(output==pick || target!=tile || point<4 || point>=12 ||
                    !Connected(f,tile,point,pick,id,1-port))return null;
                bool free=false;
                for(int i=4;i<12;i++){
                    if(f.entityConnPool[tile*16+i]==0)free=true;
                    else if(i!=point && !Paired(f,tile,i))return null;
                }
                if(!free)return null;
                return new RemovedArm{old=id,belt=tile,tap=point,armPort=1-port,building=host,socket=slot};
            }

            // WriteObjectConn has assigned the new tap and replaced the fixed
            // side. Release only the old tap after both new links exist.
            internal bool AfterPayment(PlanetFactory f,int ghost,ArmOrder order)
            {
                bool pick=armPort==1;
                if(!order.Linked(f,ghost) ||
                    !Vacant(f,old) || f.entityConnPool[old*16+1-armPort]!=0 ||
                    !Connected(f,building,socket,!pick,ghost,1-armPort) ||
                    !Connected(f,ghost,1-armPort,pick,building,socket) ||
                    !Connected(f,belt,tap,pick,old,armPort) || !Connected(f,old,armPort,!pick,belt,tap))return false;
                bool output;int peer,slot;
                f.ReadObjectConn(ghost,armPort,out output,out peer,out slot);
                if(peer!=belt || output==pick || slot<4 || slot>=12 || slot==tap ||
                    !Connected(f,belt,slot,pick,ghost,armPort)) return false;
                f.ClearObjectConn(belt,tap);
                return true;
            }
        }

        internal static bool Free(PlanetFactory f,BuildPreview arm,HashSet<int> claims)
        {
            return Slots(f,arm,claims)==SlotState.Free;
        }

        // q and -q represent the same pose. A raw dot threshold can reject
        // an identical pair after float rounding, or accept a scaled input.
        private static bool SameRotation(Quaternion a,Quaternion b)
        {
            if(!(Mathf.Abs(Quaternion.Dot(a,a)-1f)<.00001f && Mathf.Abs(Quaternion.Dot(b,b)-1f)<.00001f))
                return false;
            float sign=Quaternion.Dot(a,b)<0f?-1f:1f;
            float x=a.x-sign*b.x,y=a.y-sign*b.y,z=a.z-sign*b.z,w=a.w-sign*b.w;
            // Squared chord for a rotation difference just under 0.05 degrees.
            return x*x+y*y+z*z+w*w<=1.9e-7f;
        }

        internal static bool Matches(PlanetFactory f, BuildPreview p)
        {
            int span;
            if (!ValidItem(f,p) || !p.desc.isInserter || !UsableVolume(p) ||
                Geometry(f,p,out span) != EBuildCondition.Ok) return false;
            var v=Select(f,p);
            return SameSockets(p,v) && p.inputOffset == v.inputOffset && p.outputOffset == v.outputOffset &&
                (p.lpos-v.lpos).sqrMagnitude <= 1e-8f && (p.lpos2-v.lpos2).sqrMagnitude <= 1e-8f &&
                SameRotation(p.lrot,v.lrot) && SameRotation(p.lrot2,v.lrot2) &&
                p.paramCount==1 && p.parameters!=null && p.parameters.Length>0 && p.parameters[0]==span;
        }
    }
}
