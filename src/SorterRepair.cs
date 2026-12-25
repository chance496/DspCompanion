using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace DspLayoutPlanner
{
    // Preserve the two machines and the paid belt. Search free sockets
    // with the game's spherical distance and the real moving-arm volume.
    internal static class SorterRepair
    {
        // Before belts have path IDs the native selector cannot bind them.
        // Check both the socket and the local belt tangent, including interior
        // storage taps which CanPickAtEnd intentionally leaves unchecked.
        internal static bool InCone(Vector3 axis,Vector3 facing,Vector3 tangent)
        {
            return axis.sqrMagnitude>0 && facing.sqrMagnitude>0 && tangent.sqrMagnitude>0 &&
                Vector3.Angle(axis,facing)<11f &&
                Mathf.Abs(Mathf.Repeat(Vector3.Angle(axis,tangent)+45f,90f)-45f)<11f;
        }

        internal static bool StorageTap(BuildPreview arm)
        {
            if (!arm.desc.isInserter || arm.input==null || !arm.input.desc.isBelt ||
                arm.output==null || !arm.output.desc.isStorage) return true;
            var slots=arm.output.desc.slotPoses;
            if (slots==null || arm.outputToSlot<0 || arm.outputToSlot>=slots.Length) return false;
            var pose=slots[arm.outputToSlot];
            var axis=arm.input.lpos-(arm.output.lpos+arm.output.lrot*pose.position);
            var forward=arm.output.lrot*pose.forward;
            var tile=arm.input;
            if (!InCone(axis,forward,tile.lrot*Vector3.forward)) return false;
            return tile.output==null || !tile.output.desc.isBelt ||
                InCone(axis,forward,tile.output.lpos-tile.lpos);
        }

        internal static void BindBuiltPorts(BuildPreview arm, Dictionary<BuildPreview,int> built)
        {
            int id;
            if (arm.input != null && built.TryGetValue(arm.input,out id)) arm.inputObjId=id;
            if (arm.output != null && built.TryGetValue(arm.output,out id)) arm.outputObjId=id;
        }

        // Stage the entire repair before touching the order. A second obstructed
        // arm must not veto an otherwise valid socket on the first one.
        internal static bool Repair(PlanetFactory f, BuildPreview[] pending, BuildPreview rejected,
            Func<BuildPreview,BuildPreview,bool> accept)
        {
            var proposal=(BuildPreview[])pending.Clone();
            var checkedParts=pending.Where(p=>!p.desc.isInserter).ToList();
            bool changed=false;
            for (int i=0;i<pending.Length;i++)
            {
                var arm=pending[i];
                if (!arm.desc.isInserter) continue;
                checkedParts.Add(arm);
                var layout=checkedParts.ToArray();
                if (arm!=rejected && ConstructionClearance.Fits(f,layout)) continue;
                var replacement=Alternative(f,arm,proposal,candidate=>{
                    layout[layout.Length-1]=candidate;
                    return ConstructionClearance.Fits(f,layout) && (accept==null || accept(arm,candidate));
                });
                if (replacement==null) return false;
                checkedParts[checkedParts.Count-1]=proposal[i]=replacement;
                changed=true;
            }
            if (!changed || !ConstructionClearance.Fits(f,proposal)) return false;
            for (int i=0;i<pending.Length;i++)
                if (pending[i]!=proposal[i]) Redirect(pending[i],proposal[i]);
            return true;
        }

        internal static BuildPreview SecondInlet(PlanetFactory f, BuildPreview arm, Dictionary<BuildPreview,int> built)
        {
            int machine,tile;
            if (arm.output==null || arm.input==null || !arm.input.desc.isBelt ||
                !built.TryGetValue(arm.output,out machine) || !built.TryGetValue(arm.input,out tile)) return null;
            var probe=new BuildPreview { item=arm.item,desc=arm.desc,input=arm.input,output=arm.output,
                inputObjId=tile,outputObjId=machine,filterId=arm.filterId,outputToSlot=arm.outputToSlot,
                paramCount=1,parameters=new[]{1} };
            return Alternative(f,probe,new BuildPreview[0],p=>ConstructionClearance.Fits(f,new[]{p}));
        }

        private static BuildPreview Alternative(PlanetFactory f, BuildPreview arm, BuildPreview[] pending,
            Func<BuildPreview,bool> accept)
        {
            if (!AutomationActor.IsCompanion || arm==null || !arm.desc.isInserter || arm.objId!=0 ||
                arm.filterId<0 || arm.paramCount!=1 || arm.parameters==null || arm.parameters.Length==0 ||
                f.planet==null || f.planet.aux==null || f.planet.aux.mainGrid==null) return null;
            bool export=arm.output!=null && arm.output.desc.isBelt;
            var belt=export ? arm.output : arm.input;
            if (belt==null || !belt.desc.isBelt) return null;
            var building=export ? arm.input : arm.output;
            int id=export ? arm.inputObjId : arm.outputObjId;
            if (id<0 || id>=f.entityCursor || id>0 && f.entityPool[id].id!=id) return null;
            if (building==null && id==0) return null;
            ItemProto proto=building==null ? LDB.items.Select(f.entityPool[id].protoId) : building.item;
            if (proto==null || proto.prefabDesc==null || proto.prefabDesc.isBelt || proto.prefabDesc.slotPoses==null) return null;
            Vector3 center=building==null ? f.entityPool[id].pos : building.lpos;
            Quaternion facing=building==null ? f.entityPool[id].rot : building.lrot;
            int oldSlot=export ? arm.inputFromSlot : arm.outputToSlot;
            var poses=proto.prefabDesc.slotPoses;
            BuildPreview best=null;
            double cost=double.PositiveInfinity;
            for (int slot=0;slot<poses.Length;slot++)
            {
                if (slot==oldSlot) continue;
                if (id>0)
                {
                    int other,otherSlot; bool output;
                    f.ReadObjectConn(id,slot,out output,out other,out otherSlot);
                    if (other!=0) continue;
                }
                if (pending.Any(p=>p!=arm && p.desc.isInserter &&
                    (p.inputFromSlot==slot && (building!=null && p.input==building || id>0 && p.inputObjId==id) ||
                     p.outputToSlot==slot && (building!=null && p.output==building || id>0 && p.outputObjId==id)))) continue;
                var socket=center+facing*poses[slot].position;
                var direction=(belt.lpos-socket).normalized;
                float dot=Vector3.Dot(direction,facing*poses[slot].forward);
                int span;
                if (dot<0.7f || !BoxFeedPort.TryBeltSpan(f.planet,center,belt.lpos,socket,out span)) continue;
                double score=span + 1-dot;
                if (score>=cost) continue;
                var candidate=BoxFeedPort.Export(id,slot,socket,span,arm.item,arm.filterId,belt);
                if (export)
                {
                    candidate.input=building;
                    candidate.outputObjId=arm.outputObjId;
                }
                else
                {
                    candidate.input=belt; candidate.inputObjId=arm.inputObjId;
                    candidate.output=building; candidate.outputObjId=id;
                    candidate.inputFromSlot=-1; candidate.outputToSlot=slot;
                    candidate.lpos=belt.lpos; candidate.lpos2=socket;
                    candidate.lrot=candidate.lrot2=Quaternion.LookRotation(Vector3.ProjectOnPlane(-direction,socket.normalized),socket.normalized);
                }
                if (!accept(candidate)) continue;
                best=candidate;
                cost=score;
            }
            return best;
        }

        internal static void Redirect(BuildPreview arm, BuildPreview replacement)
        {
            // Retain object identity for the order, delivery and save ledger.
            arm.lpos=replacement.lpos; arm.lpos2=replacement.lpos2;
            arm.lrot=replacement.lrot; arm.lrot2=replacement.lrot2;
            arm.inputFromSlot=replacement.inputFromSlot; arm.outputToSlot=replacement.outputToSlot;
            arm.inputOffset=replacement.inputOffset; arm.outputOffset=replacement.outputOffset;
            arm.parameters=replacement.parameters; arm.paramCount=replacement.paramCount;
            arm.condition=EBuildCondition.Ok;
        }
    }

    internal sealed partial class AutoBuilder
    {
        private readonly HashSet<Tuple<BuildPreview,int,int>> refusedSockets=new HashSet<Tuple<BuildPreview,int,int>>();

        // A curved path can move the native pickup off the planned tile.
        // A different machine slot on that tile alone cannot repair it.
        // Only an unissued arm can move, and only on its own paid input lane.
        private readonly HashSet<Tuple<BuildPreview,int,int>> rejectedTaps=new HashSet<Tuple<BuildPreview,int,int>>();
        private readonly Dictionary<BuildPreview,int> armFailures=new Dictionary<BuildPreview,int>();
        internal static bool RetryArm(Dictionary<BuildPreview,int> failures,BuildPreview arm)
        {
            int attempts;
            failures.TryGetValue(arm,out attempts);
            failures[arm]=Math.Min(3,attempts+1);
            return failures[arm]<3;
        }

        // Cargo may already be stopped at the end of a finite lane. The native
        // five-point pickup window must still overlap that last stack.
        private bool ReachesLastStack(BuildPreview arm,int path)
        {
            var traffic=factory.cargoTraffic;
            var lane=traffic.GetCargoPath(path);
            var belt=traffic.beltPool[factory.entityPool[arm.inputObjId].beltId];
            int pick=belt.segIndex+belt.segPivotOffset+arm.inputOffset;
            return lane!=null && !lane.closed && lane.outputPath==null &&
                pick+2>=lane.pathLength-CargoPath.kCargoLength && pick-2<lane.pathLength;
        }

        private bool RequoteInputTap(BuildPreview arm,BuildPreview[] pending)
        {
            int tile,machine;
            bool launcher=standalone && arm.output!=null && arm.output.item!=null &&
                (arm.output.desc.isSilo || arm.output.desc.isEjector) &&
                LaunchFeed.LauncherCargo(arm.output.item.ID,arm.filterId);
            bool outlet=GravityRouting && Scoped && recipe!=null && arm.output!=null &&
                arm.output.desc.isStorage && arm.filterId==productId && recipe.Results.Contains(productId);
            if (savedWork==null || !savedWork.ByCompanion || savedWork.Retiring || savedWork.Invalidated ||
                arm.input==null || arm.output==null || !arm.input.desc.isBelt ||
                !launcher && !outlet && (!StudyCollider && (!GravityRouting || !Scoped) || recipe==null ||
                    arm.output.recipeId!=recipe.ID || !recipe.Items.Contains(arm.filterId)) ||
                !built.TryGetValue(arm.input,out tile) || !built.TryGetValue(arm.output,out machine) ||
                !SorterPlacement.Bound(factory,tile,arm.input) || !SorterPlacement.Bound(factory,machine,arm.output) ||
                !pending.Contains(arm)) return false;
            int path=StudySurplus.PathId(factory,tile);
            if (path<=0) return false;
            rejectedTaps.Add(Tuple.Create(arm,tile,arm.outputToSlot));
            var poses=arm.output.desc.slotPoses;
            double need=launcher || outlet ? LayoutPlanner.SorterPerMinute(arm.item,arm.parameters[0]) :
                ProductionChain.RecoveryFeed(target,recipe.ItemCounts[Array.IndexOf(recipe.Items,arm.filterId)],
                recipe.ResultCounts[Array.IndexOf(recipe.Results,productId)]);
            var tiles=built.Where(k=>k.Key.desc.isBelt && (k.Key.lpos-arm.input.lpos).sqrMagnitude<36 &&
                StudySurplus.PathId(factory,k.Value)==path).OrderBy(k=>(k.Key.lpos-arm.input.lpos).sqrMagnitude);
            foreach (var tap in tiles)
            {
                if (!SorterPlacement.Bound(factory,tap.Value,tap.Key)) continue;
                if ((launcher || outlet) && (pending.Any(a=>a!=arm && a.desc.isInserter && a.input==tap.Key) ||
                    built.Keys.Any(a=>a.desc.isInserter && a.input==tap.Key))) continue;
                for (int slot=0;slot<poses.Length;slot++)
                {
                    if (rejectedTaps.Contains(Tuple.Create(arm,tap.Value,slot))) continue;
                    var socket=arm.output.lpos+arm.output.lrot*poses[slot].position;
                    if ((socket-tap.Key.lpos).sqrMagnitude>36) continue;
                    var candidate=new BuildPreview { item=arm.item,desc=arm.desc,input=tap.Key,output=arm.output,
                        filterId=arm.filterId, inputObjId=tap.Value, outputObjId=machine,
                        inputFromSlot=-1,inputToSlot=1,outputFromSlot=0,outputToSlot=slot,
                        lpos=tap.Key.lpos,lpos2=socket,parameters=new[]{1},paramCount=1 };
                    try
                    {
                        SorterPlacement.Plan(factory,candidate);
                        if (StudyCollider && !ReachesLastStack(candidate,path)) continue;
                        if (!SorterPlacement.Matches(factory,candidate) ||
                            LayoutPlanner.SorterPerMinute(candidate.item,candidate.parameters[0])+.0001<need) continue;
                        RequireRemaining(pending.Select(p=>p==arm ? candidate : p).ToArray());
                    }
                    catch (RejectedSorterSite) { continue; }
                    arm.input=tap.Key;
                    arm.inputObjId=tap.Value;
                    arm.outputObjId=machine;
                    SorterRepair.Redirect(arm,candidate);
                    pendingClearance=pending;
                    routedGroup=null;
                    Debug.Log("DSP Layout Planner site search: input tap tick="+GameMain.gameTick+" filter="+arm.filterId+
                        " belt="+tile+"->"+tap.Value+" machine="+machine+" slot="+slot);
                    return true;
                }
            }
            return false;
        }

        internal static bool ColliderInputs(IEnumerable<int> filters)
        {
            var feeds=new HashSet<int>(filters);
            return feeds.Contains(1101) && feeds.Contains(1121) && feeds.Contains(1206);
        }

        private void CheckColliderInputs()
        {
            foreach (var pair in built.Where(k=>k.Key.recipeId==104 && k.Key.item.ID==2310))
            {
                var feeds=new List<int>();
                foreach (var inlet in built.Where(k=>k.Key.desc.isInserter && k.Key.output==pair.Key &&
                    k.Key.input!=null && k.Key.input.desc.isBelt))
                {
                    int id=factory.entityPool[inlet.Value].inserterId;
                    if (id<=0 || id>=factory.factorySystem.inserterCursor) continue;
                    var arm=factory.factorySystem.inserterPool[id];
                    if (arm.id==id && arm.entityId==inlet.Value && !arm.bidirectional &&
                        arm.filter==inlet.Key.filterId && arm.insertTarget==pair.Value &&
                        arm.pickTarget==GetBuilt(inlet.Key.input)) feeds.Add(arm.filter);
                }
                if (!ColliderInputs(feeds)) throw RetireEditedWave();
                Debug.Log("DSP Layout Planner site search: collider inputs tick="+GameMain.gameTick+
                    " machine="+pair.Value+" filters="+string.Join("/",feeds));
            }
        }

        private bool TryAdoptSorterSlot(BuildPreview arm,BuildPreview choice)
        {
            if (choice==null || choice.condition!=EBuildCondition.Ok ||
                arm.filterId<=0 || arm.inputObjId!=choice.inputObjId || arm.outputObjId!=choice.outputObjId ||
                arm.inputToSlot!=choice.inputToSlot || arm.outputFromSlot!=choice.outputFromSlot ||
                steps==null || nextStep>=steps.Length || steps[nextStep][0]!=arm || waiting.Count!=0 ||
                built.ContainsKey(arm) ||
                savedWork==null || !savedWork.ByCompanion || savedWork.Retiring || savedWork.Invalidated) return false;
            int index=Array.IndexOf(savedWork.Parts,arm);
            if (index<0 || savedWork.Issued[index] || savedWork.Owners[index]!=0 ||
                savedWork.AdoptedSlots!=null && savedWork.AdoptedSlots.Contains(index) ||
                !SorterPlacement.Bound(factory,arm.inputObjId,arm.input) ||
                !SorterPlacement.Bound(factory,arm.outputObjId,arm.output)) return false;

            bool inlet=arm.outputToSlot!=choice.outputToSlot;
            if (inlet==(arm.inputFromSlot!=choice.inputFromSlot)) return false;
            int machine=inlet ? arm.outputObjId : arm.inputObjId;
            int planned=inlet ? arm.outputToSlot : arm.inputFromSlot;
            int slot=inlet ? choice.outputToSlot : choice.inputFromSlot;
            var unit=inlet ? arm.output : arm.input;
            var e=factory.entityPool[machine];
            // Bound checked the component and recipe for a planned machine.
            // An existing support target has its own live identity and port check.
            int recipeId;
            if (unit!=null && unit.recipeId>0 && (unit.desc.isAssembler && e.assemblerId>0 ||
                unit.desc.isLab && e.labId>0)) recipeId=unit.recipeId;
            else if (unit==null && inlet && SupportRequest!=null && SupportRequest.Entity==machine &&
                SupportRequest.Item==arm.filterId && SupportRequest.FreePort(factory,slot)) recipeId=SupportRequest.Recipe;
            else return false;
            var process=LDB.recipes.Select(recipeId);
            if (process==null || !(inlet ? process.Items : process.Results).Contains(arm.filterId)) return false;

            // A non-null claim set also rejects broken links. Both prebuild and
            // finished connections occupy the machine's native connection pool.
            int span;
            if (!SorterPlacement.Free(factory,choice,new HashSet<int>()) ||
                savedWork.Parts.Any(p=>p!=arm && p.desc.isInserter &&
                    (p.inputFromSlot==slot && (unit!=null && p.input==unit || p.inputObjId==machine) ||
                     p.outputToSlot==slot && (unit!=null && p.output==unit || p.outputObjId==machine))) ||
                SorterPlacement.Geometry(factory,choice,out span)!=EBuildCondition.Ok) return false;
            choice.SetOneParameter(span);
            if (!SorterPlacement.Matches(factory,choice)) return false;

            // Track and the ledger share the step's preview. Keep the filter and
            // endpoint references, including any reverse edge on the machine.
            if (savedWork.AdoptedSlots==null) savedWork.AdoptedSlots=new HashSet<int>();
            savedWork.AdoptedSlots.Add(index);
            SorterRepair.Redirect(arm,choice);
            if (unit!=null && inlet && unit.input==arm) unit.inputToSlot=slot;
            if (unit!=null && !inlet && unit.output==arm) unit.outputFromSlot=slot;
            routedGroup=null;
            Debug.Log("DSP Layout Planner site search: sorter slot adopted tick="+GameMain.gameTick+
                " from="+arm.inputObjId+" to="+arm.outputObjId+" planned="+planned+" native="+slot);
            return true;
        }

        private bool TryRedirectSorter(BuildPreview arm)
        {
            if (!AutomationActor.IsCompanion || arm==null || arm.objId!=0 || steps==null ||
                built.ContainsKey(arm) || waiting.Count!=0 || nextStep>=steps.Length) return false;
            int index=savedWork==null ? -1 : Array.IndexOf(savedWork.Parts,arm);
            if (index>=0 && (savedWork.Issued[index] || savedWork.Owners[index]!=0)) return false;
            var pending=steps.Skip(nextStep).SelectMany(group=>group).ToArray();
            if ((StudyCollider || RemoteIndustry.Current!=null && RemoteIndustry.Current.GreenReceipt>0) &&
                !RetryArm(armFailures,arm)) return false;
            if (index>=0 && RequoteInputTap(arm,pending)) return true;
            foreach (var tower in pending.Where(p=>p.desc.isPowerNode && !p.desc.isPowerGen &&
                ConstructionClearance.SorterDistanceSquared(arm,p.lpos)<2))
                if (TryMoveUnpaidTower(tower)) return true;
            refusedSockets.Add(Tuple.Create(arm,arm.inputFromSlot,arm.outputToSlot));
            if (!pending.Contains(arm) || !SorterRepair.Repair(factory,pending,arm,(original,p)=>{
                int saved=savedWork==null ? -1 : Array.IndexOf(savedWork.Parts,original);
                return !built.ContainsKey(original) && (saved<0 || !savedWork.Issued[saved] && savedWork.Owners[saved]==0) &&
                    !refusedSockets.Contains(Tuple.Create(original,p.inputFromSlot,p.outputToSlot)) &&
                    (!IsBoxLink(p) || BoxLinkAvailable(p));
            })) return false;
            pendingClearance=pending;
            routedGroup=null;
            Status=summary+"\n"+LayoutPlanner.ItemName(arm.filterId)+" 분류기 경로 변경 · 기존 공장 연결 복구 중";
            return true;
        }
    }

    internal sealed partial class ConstructionRecovery
    {
        private bool TryRestoreSorterLayout()
        {
            if (!AutomationActor.IsCompanion || singleProject || !current.ByCompanion || current.PaidOnly ||
                current.StockItem<=0 || current.ChargeItem!=0 || current.Planet!=factory.planet.id) return false;
            var completed=new Dictionary<BuildPreview,int>();
            var pending=new List<BuildPreview>();
            for (int i=0;i<current.Parts.Length;i++)
            {
                var part=current.Parts[i];
                if (!current.Issued[i])
                {
                    if (current.Owners[i]!=0 || !part.desc.isInserter) return false;
                    pending.Add(part);
                }
                else if (current.Owners[i]<=0) return false;
                else completed.Add(part,current.Owners[i]);
            }
            if (pending.Count==0 || !Intact()) return false;
            foreach (var arm in pending) SorterRepair.BindBuiltPorts(arm,completed);
            if (!SorterRepair.Repair(factory,pending.ToArray(),null,null)) return false;
            current.Retiring=false;
            current.Resume=true;
            if (world!=null && world.Order!=null && world.Order.Terminal==current) world.Order.RepairTerminal=false;
            return true;
        }
    }
}
