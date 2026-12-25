using System;
using System.Linq;
using System.Reflection;
using UnityEngine;

namespace DspLayoutPlanner
{
    // Mirror the data part of a click/path/inserter submission. The preview
    // tools query the foreground camera and colliders and must stay local.
    internal static class UnloadedConstruction
    {
        private static bool Active(Player worker,PlanetFactory factory)
        {
            return worker!=null && worker.mecha!=null && worker.package!=null && AutomationActor.Away &&
                worker==AutomationActor.Current && worker.isAlive &&
                worker.factory==factory && factory!=null && factory.gameData==GameMain.data &&
                RemoteTerrain.Idle(factory.planet) && worker.planetId==factory.planet.id;
        }

        internal static void FreeSlot(PlanetFactory factory,int entity,int slot,bool arm)
        {
            if (entity==0) return;
            if (factory==null || entity<0 || factory.entityPool==null || entity>=factory.entityPool.Length ||
                factory.entityConnPool==null || entity>=factory.entityConnPool.Length/16)
                throw new ProductionSiteUnavailable("원격 연결 대상이 변경됐습니다.");
            // -1 means a sorter taps the belt surface. It does not claim
            // the belt's incoming or outgoing conveyor socket.
            if (arm && slot==-1 && entity>0 && entity<factory.entityCursor && factory.entityPool[entity].id==entity)
            {
                int belt=factory.entityPool[entity].beltId;
                if(belt>0 && factory.cargoTraffic!=null && factory.cargoTraffic.beltPool!=null &&
                    belt<factory.cargoTraffic.beltCursor && belt<factory.cargoTraffic.beltPool.Length &&
                    factory.cargoTraffic.beltPool[belt].id==belt &&
                    factory.cargoTraffic.beltPool[belt].entityId==entity) return;
            }
            if (entity<0 || entity>=factory.entityCursor || factory.entityPool[entity].id!=entity || slot<0 || slot>=16)
                throw new ProductionSiteUnavailable("원격 연결 대상이 변경됐습니다.");
            int linked, remote; bool output;
            factory.ReadObjectConn(entity,slot,out output,out linked,out remote);
            if (linked!=0) throw new ProductionSiteUnavailable("원격 연결 포트가 이미 사용 중입니다.");
        }

        private static int[] Targets(PlanetFactory factory,BuildPreview part)
        {
            var veins=part.parameters;
            int count=part.paramCount;
            if (veins==null || count<=0 || count>veins.Length)
                throw new RejectedMineSite(part,"배정할 광맥이 없습니다.");
            var live=MiningPlacement.LiveTargets(factory,veins,count,veins,count);
            if (live==null || live.Length==0 ||
                live.Any(v=>factory.veinPool[v].minerCount>=4) ||
                part.desc.veinMiner && live.Any(v=>!MinerComponent.IsTargetVeinInRange(
                    factory.veinPool[v].pos,new Pose(part.lpos,part.lrot),part.desc)) ||
                part.desc.oilMiner && (live.Length!=1 || factory.veinPool[live[0]].type!=EVeinType.Oil ||
                    factory.veinPool[live[0]].minerCount!=0 || (factory.veinPool[live[0]].pos-part.lpos).sqrMagnitude>2.25f*2.25f))
                throw new RejectedMineSite(part,"채굴기 범위 안의 광맥이 변경됐습니다.");
            return live;
        }

        internal static PrebuildData Request(PlanetFactory factory,BuildPreview p)
        {
            if (factory==null || factory.gameData!=null || p==null || p.desc==null || p.item==null)
                SorterPlacement.RequireItem(factory,p);
            if (p.desc.isInserter && (p.paramCount!=1 || p.parameters==null || p.parameters.Length<1))
                throw new RejectedSorterSite(p,"분류기의 설치 거리를 확인할 수 없습니다.");
            bool mine=p.desc.veinMiner || p.desc.oilMiner;
            var ghost=new PrebuildData { protoId=(short)p.item.ID, modelIndex=(short)p.item.ModelIndex,
                pos=p.lpos, rot=p.lrot, pos2=p.lpos2, rot2=p.lrot2, tilt=p.tilt,
                pickOffset=(short)p.inputOffset, insertOffset=(short)p.outputOffset, recipeId=p.recipeId,
                filterId=mine ? factory.veinPool[p.parameters[0]].productId : p.filterId };
            if (!mine && p.paramCount>0)
            {
                ghost.InitParametersArray(p.paramCount);
                Array.Copy(p.parameters,ghost.parameters,p.paramCount);
            }
            return ghost;
        }

        // Match the exact native copy, including when a recycled slot was
        // published before an exception prevented the ID from returning.
        internal static int Published(PlanetFactory f,PrebuildData request)
        {
            int found=0;
            if (request.parameters==null || f.prebuildPool==null) return 0;
            for (int id=1;id<f.prebuildCursor && id<f.prebuildPool.Length;id++)
                if (f.prebuildPool[id].id==id && ReferenceEquals(f.prebuildPool[id].parameters,request.parameters))
                {
                    if (found!=0) return 0;
                    found=id;
                }
            return found;
        }

        private static readonly FieldInfo recycle=typeof(PlanetFactory).GetField("prebuildRecycle",BindingFlags.Instance|BindingFlags.NonPublic);
        private static readonly FieldInfo capacity=typeof(PlanetFactory).GetField("prebuildCapacity",BindingFlags.Instance|BindingFlags.NonPublic);

        internal static void RequireAllocator(PlanetFactory f)
        {
            ConstructionClearance.RequirePools(f);
            // Native prebuildCount is cursor - recycleCursor - 1.
            int n=f.prebuildCursor-1-f.prebuildCount;
            if (f.prebuildCursor>0 && f.entityCursor>0 && n>=0 && n<f.prebuildCursor &&
                f.prebuildConnPool!=null && f.prebuildConnPool.Length/16>=f.prebuildPool.Length &&
                capacity!=null && (int)capacity.GetValue(f)==f.prebuildPool.Length)
            {
                var free=recycle==null ? null : (int[])recycle.GetValue(f);
                if (n==0)
                {
                    // At capacity the native allocator grows before writing.
                    if ((free==null || free.Length>=f.prebuildPool.Length) &&
                        (f.prebuildCursor==f.prebuildPool.Length || f.prebuildPool[f.prebuildCursor].id==0)) return;
                }
                else if (free!=null && free.Length>=f.prebuildPool.Length && n<=free.Length &&
                    free[n-1]>0 && free[n-1]<f.prebuildCursor &&
                    f.prebuildPool[free[n-1]].id==0) return;
            }
            throw new ProductionSiteUnavailable("건설 예약의 빈 슬롯을 확인할 수 없습니다.");
        }

        // At payment the top must be vacant. At completion it must lead to
        // this paid ghost, while the completed component chain still ends here.
        internal static bool StackAllowed(PlanetFactory f,BuildPreview p,int count,int ghost=0)
        {
            var proto=LDB.items.Select(p.item.ID);
            var d=proto==null ? null : proto.prefabDesc;
            if (d==null) return false;
            if (!(d.isLab || d.isStorage || p.desc.isLab || p.desc.isStorage)) return true;
            var h=GameMain.history;
            if (d!=p.desc || p.item.prefabDesc!=d || d.modelIndex!=proto.ModelIndex || h==null || count!=1 ||
                p.output!=null || p.outputObjId!=0 || f.planet==null || f.planet.type==EPlanetType.Gas) return false;
            float r=f.planet.realRadius;
            if (d.isLab && !LabStack.ValidParameters(p)) return false;
            int id=p.inputObjId;
            bool sends;
            int slot,up,below;
            if (ghost!=0)
            {
                if (ghost>=0 || ghost==int.MinValue || -ghost>=f.prebuildCursor ||
                    f.prebuildPool==null || -ghost>=f.prebuildPool.Length ||
                    f.prebuildConnPool==null || -ghost>=f.prebuildConnPool.Length/16) return false;
                var g=f.prebuildPool[-ghost];
                if (g.id!=-ghost || g.protoId!=proto.ID || g.modelIndex!=proto.ModelIndex ||
                    !g.pos.Equals(p.lpos) || !g.rot.Equals(p.lrot) || g.recipeId!=p.recipeId ||
                    g.pickOffset!=0 || f.prebuildConnPool[-ghost*16+LabStack.TopSlot]!=0) return false;
                if (d.isLab)
                {
                    if (g.paramCount!=p.paramCount || g.paramCount>0 &&
                        (g.parameters==null || g.parameters.Length<g.paramCount)) return false;
                    for (int i=0;i<g.paramCount;i++)
                        if (g.parameters[i]!=p.parameters[i]) return false;
                }
                f.ReadObjectConn(ghost,LabStack.BottomSlot,out sends,out id,out slot);
                if (id!=0 && (sends || slot!=LabStack.TopSlot) ||
                    id!=p.inputObjId && (p.inputObjId!=0 || p.input==null)) return false;
            }
            if (!(p.lpos.magnitude<=r+h.buildMaxHeight+.5f)) return false;
            if (id==0)
                return p.input==null && p.inputFromSlot!=LabStack.TopSlot && p.inputToSlot!=LabStack.BottomSlot &&
                    Math.Abs(p.lpos.magnitude-(r+.2f))<=.05f;
            if (f.entityPool==null || !d.multiLevel || !(d.lapJoint.y>0) || p.inputFromSlot!=LabStack.TopSlot ||
                p.inputToSlot!=LabStack.BottomSlot || p.inputOffset!=0 || f.entityConnPool==null ||
                p.input!=null && !SorterPlacement.Bound(f,id,p.input)) return false;

            int cap=d.isLab ? Math.Min(h.labLevel,GameHistoryData.MAX_LAB_LEVEL)
                            : Math.Min(h.storageLevel,GameHistoryData.MAX_STORAGE_LEVEL);
            int child=ghost, nextComponent=0, floors=1, previous=0, firstTech=0;
            Vector3 target=p.lpos;
            while (id!=0)
            {
                if (++floors>cap || id<1 || id>=f.entityCursor || id>=f.entityPool.Length || id>=f.entityConnPool.Length/16) return false;
                var e=f.entityPool[id];
                if (e.id!=id || e.protoId!=proto.ID || e.modelIndex!=proto.ModelIndex ||
                    !((e.pos+e.rot*d.lapJoint-target).sqrMagnitude<=.0001f)) return false;
                f.ReadObjectConn(id,LabStack.TopSlot,out sends,out up,out slot);
                if (up!=child || child!=0 && (!sends || slot!=LabStack.BottomSlot)) return false;
                if (d.isLab)
                {
                    var sys=f.factorySystem;
                    if (sys==null || sys.labPool==null || e.labId<=0 ||
                        e.labId>=sys.labCursor || e.labId>=sys.labPool.Length) return false;
                    var lab=sys.labPool[e.labId];
                    if (lab.id!=e.labId || lab.entityId!=id || lab.nextLabId!=nextComponent ||
                        !LabStack.SameMode(lab,p)) return false;
                    if (floors==2) firstTech=lab.techId;
                    else if (lab.researchMode && lab.techId!=firstTech) return false;
                    nextComponent=e.labId;
                }
                else
                {
                    var sys=f.factoryStorage;
                    if (sys==null || sys.storagePool==null || e.storageId<=0 ||
                        e.storageId>=sys.storageCursor || e.storageId>=sys.storagePool.Length) return false;
                    var box=sys.storagePool[e.storageId];
                    if (box==null || box.id!=e.storageId || box.entityId!=id ||
                        box.next!=nextComponent || nextComponent!=0 && previous!=e.storageId) return false;
                    previous=box.previous;
                    nextComponent=e.storageId;
                }
                f.ReadObjectConn(id,LabStack.BottomSlot,out sends,out below,out slot);
                if (below!=0 && (sends || slot!=LabStack.TopSlot)) return false;
                child=id;
                target=e.pos;
                id=below;
            }
            return previous==0 && Math.Abs(target.magnitude-(r+.2f))<=.05f;
        }

        internal static void Submit(Player worker,PlanetFactory factory,BuildPreview[] parts)
        {
            Dispatch(worker,factory,parts,null);
        }

        internal static void Dispatch(Player worker,PlanetFactory factory,BuildPreview[] parts,Action debited)
        {
            if (!Active(worker,factory)) throw new ProductionSiteUnavailable("원격 작업 행성이 전환 중입니다.");
            RequireAllocator(factory);
            SorterPlacement.RequireSingleArm(parts);
            foreach (var part in parts) SorterPlacement.RequireItem(factory,part);
            var bills=new PrebuildData[parts.Length];
            var sites=RemoteMineSite.unsettled.GetOrCreateValue(factory);
            var keys=new Tuple<int,Vector3>[parts.Length];
            for(int i=0;i<parts.Length;i++)
            {
                var p=parts[i];
                bool mine=p.desc.veinMiner || p.desc.oilMiner;
                if (p.objId!=0 || p.coverObjId!=0 || p.willRemoveCover || p.willReconstructCover || p.addonObjId!=0 ||
                    p.coverbp!=null || (p.lpos-worker.position).magnitude>worker.mecha.buildArea ||
                    p.desc.isInserter && (p.lpos2-worker.position).magnitude>worker.mecha.buildArea)
                    throw new ProductionSiteUnavailable("원격 공사 범위와 기존 설비를 다시 확인합니다.");
                keys[i]=Tuple.Create(p.item.ID,p.lpos);
                if (sites.Contains(keys[i])) throw new ProductionSiteUnavailable("원격 건설 결제 내역을 먼저 확인합니다.");
                if (!StackAllowed(factory,p,parts.Length))
                    throw new ProductionSiteUnavailable("건물의 지지대, 연결 또는 수직 건설 한도를 확인합니다.");
                if (p.desc.isDispenser)
                {
                    if (!DepotCourier.SupportAvailable(factory,p)) throw new ProductionSiteUnavailable("배송기 받침 창고가 변경됐습니다.");
                }
                else if (LabStack.IsUpper(p))
                {
                    if (!LabStack.SupportAvailable(factory,p)) throw new ProductionSiteUnavailable("연구소의 아래층을 확인합니다.");
                }
                else if (p.desc.minerType!=EMinerType.Water && !p.desc.isInserter && !p.desc.isBelt && !RemoteMineSite.Dry(factory,p))
                    throw new ProductionSiteUnavailable("원격 건물의 지지대나 지형이 변경됐습니다.");
                if (parts.Length==1 && p.desc.isInserter)
                {
                    if (!SorterPlacement.Fresh(p) || !SorterPlacement.Free(factory,p,null) ||
                        SorterPlacement.MayBeBuried(factory,p) ||
                        // Mirror ArmOrder.Linked for component-only worlds without a selector grid.
                        (factory.planet.aux!=null || factory.entityPool[p.inputObjId].modelIndex!=0 ||
                            factory.entityPool[p.outputObjId].modelIndex!=0) && !SorterPlacement.Matches(factory,p))
                        throw new RejectedSorterSite(p,"원격 분류기의 연결 슬롯이 변경됐습니다.");
                    if (worker.package.GetItemCount(p.item.ID)<1)
                        throw new ProductionSiteUnavailable("원격 공사 자재가 부족합니다.");
                }
                else
                {
                    FreeSlot(factory,p.inputObjId,p.inputFromSlot,p.desc.isInserter);
                    FreeSlot(factory,p.outputObjId,p.outputToSlot,p.desc.isInserter);
                }
                if (mine)
                {
                    p.parameters=Targets(factory,p);
                    p.paramCount=p.parameters.Length;
                }
                bills[i]=Request(factory,p);
            }
            bool confirmed=CompanionConstruction.Submit(factory,parts,delegate {
                for (int i=0;i<parts.Length;i++)
                {
                    int inc;
                    var p=parts[i];
                    RequireAllocator(factory);
                    if (!sites.Add(keys[i])) throw new ProductionSiteUnavailable("원격 건설 결제 내역을 먼저 확인합니다.");
                    if (worker.package.TakeItem(p.item.ID,1,out inc)!=1)
                    {
                        sites.Remove(keys[i]);
                        throw new ProductionSiteUnavailable("원격 공사 자재가 부족합니다.");
                    }
                    if (debited!=null) debited();
                    try
                    {
                        p.objId=-factory.AddPrebuildDataWithComponents(bills[i]);
                    }
                    catch (Exception error)
                    {
                        // Native insertion can throw after publishing the ghost
                        // but before returning its ID. Never refund on ambiguity.
                        // The request owns a private parameters array. Match
                        // that exact allocation even if the slot was recycled.
                        if (p.desc.isInserter && bills[i].parameters!=null)
                        {
                            p.objId=-Published(factory,bills[i]);
                            if (p.objId<0) ConstructionClearance.Changed(factory,p.objId);
                        }
                        p.condition=EBuildCondition.Failure;
                        throw new InvalidOperationException("원격 공사 결제 결과를 확인할 수 없어 자동 건설을 정지했습니다.",error);
                    }
                    if (p.objId>=0)
                    {
                        int extra;
                        if (worker.package.AddItemStacked(p.item.ID,1,inc,out extra)==1) sites.Remove(keys[i]);
                        throw new ProductionSiteUnavailable("원격 건설 예약을 만들 수 없습니다.");
                    }
                    if (p.desc.isInserter) CompanionConstruction.CheckAllocation(factory,p,bills[i]);
                    ConstructionClearance.Changed(factory,p.objId);
                }
                foreach (var p in parts)
                {
                    int input=p.inputObjId!=0 ? p.inputObjId : p.input==null ? 0 : p.input.objId;
                    int output=p.outputObjId!=0 ? p.outputObjId : p.output==null ? 0 : p.output.objId;
                    if (input!=0) factory.WriteObjectConn(p.objId,p.inputToSlot,false,input,p.inputFromSlot);
                    if (output!=0) factory.WriteObjectConn(p.objId,p.outputFromSlot,true,output,p.outputToSlot);
                }
            });
            if (!confirmed)
                throw new InvalidOperationException("원격 분류기 결제 또는 연결을 확인할 수 없어 자동 건설을 정지했습니다.");
            foreach (var key in keys) sites.Remove(key);
        }

        internal static void Finish(Player worker,PlanetFactory factory,int id,BuildPreview part)
        {
            if (!Active(worker,factory) || !ConstructionClearance.PoolsValid(factory) || id<=0 || id>=factory.prebuildCursor || factory.prebuildPool==null ||
                id>=factory.prebuildPool.Length || !SorterPlacement.ValidItem(factory,part)) return;
            var g=factory.prebuildPool[id];
            if (g.id!=id || g.protoId!=part.item.ID || (g.pos-part.lpos).sqrMagnitude>0.01f ||
                g.itemRequired!=0 || g.builderLaunched || g.isDestroyed || g.ruinId!=0 || g.modelId!=0 || g.colliderId!=0 ||
                !StackAllowed(factory,part,1,-id) || part.desc.isInserter && !SorterPlacement.CanFinish(factory,-id,part))
                throw new ProductionSiteUnavailable("원격 건물의 예약과 결제 내역이 다릅니다.");
            bool mine=part.desc.veinMiner || part.desc.oilMiner;
            var veins=mine ? Targets(factory,part) : null;
            if (mine) factory.prebuildPool[id].paramCount=0;
            try { factory.BuildFinally(worker,id,false,false); }
            finally
            {
                if (mine && factory.prebuildPool[id].id==id) factory.prebuildPool[id].paramCount=g.paramCount;
                ConstructionClearance.Changed(factory,-id);
            }
            for (int i=factory.entityCursor-1;i>0;i--)
            {
                var e=factory.entityPool[i];
                if (e.id!=i || e.protoId!=g.protoId || (e.pos-g.pos).sqrMagnitude>0.01f) continue;
                if (mine) RemoteMineSite.BindVeins(factory,i,veins);
                if(e.beltId>0)
                {
                    var belt=factory.cargoTraffic.beltPool[e.beltId];
                    Orient(factory,e.beltId);
                    Orient(factory,belt.mainInputId);
                    Orient(factory,belt.outputId);
                }
                ConstructionClearance.Changed(factory,i);
                return;
            }
            throw new ProductionSiteUnavailable("원격 건설 예약의 실제 완공을 확인하지 못했습니다.");
        }

        private static void Orient(PlanetFactory factory,int beltId)
        {
            var t=factory.cargoTraffic;
            if(beltId<=0 || beltId>=t.beltCursor)return;
            var b=t.beltPool[beltId];
            if(b.id!=beltId || b.entityId<=0 || b.entityId>=factory.entityCursor ||
                factory.entityPool[b.entityId].beltId!=beltId || b.segPathId<=0 || b.segPathId>=t.pathCursor)return;
            var orientation=BeltHeading.FromPath(t.pathPool[b.segPathId],b);
            if(factory.entityPool[b.entityId].rot.Equals(orientation))return;
            factory.entityPool[b.entityId].rot=orientation;
            ConstructionClearance.Changed(factory,b.entityId);
        }
    }
}
