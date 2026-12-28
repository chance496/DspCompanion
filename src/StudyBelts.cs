using System;
using System.Collections.Generic;
using UnityEngine;

namespace DspLayoutPlanner
{
    internal sealed class StudySurplus
    {
        internal Vector3 Position;
        internal int Available;
        private PlanetFactory factory;
        private int output,recipe,link,belt,item,producer;
        private int tail;
        internal int PickupEntity { get { return tail>0 ? tail : producer; } }
        internal string PickupKind { get { return tail>0 ? "belt" : "machine"; } }
        private CargoPath reservedPath;

        // The chests whose belt already ends at this inlet with this item.
        internal static HashSet<int> LinkedBoxes(PlanetFactory f,int target,int item)
        {
            var found=new HashSet<int>();
            if(f==null || f.factorySystem==null || f.factorySystem.inserterPool==null || target<=0) return found;
            var arms=f.factorySystem.inserterPool;
            int count=Math.Min(f.factorySystem.inserterCursor,arms.Length);
            var paths=new HashSet<int>();
            for(int i=1;i<count;i++)
            {
                if(arms[i].id!=i || arms[i].insertTarget!=target || arms[i].filter!=item && arms[i].filter!=0) continue;
                int path=PathId(f,arms[i].pickTarget);
                if(path>0) paths.Add(path);
            }
            if(paths.Count==0) return found;
            for(int i=1;i<count;i++)
            {
                int box=arms[i].pickTarget;
                if(arms[i].id!=i || box<=0 || box>=f.entityCursor || f.entityPool[box].id!=box || f.entityPool[box].storageId<=0 ||
                    arms[i].filter!=item && arms[i].filter!=0) continue;
                int path=PathId(f,arms[i].insertTarget);
                if(path>0 && paths.Contains(path)) found.Add(box);
            }
            return found;
        }

        internal static int PathId(PlanetFactory f,int entity)
        {
            if(entity<=0 || entity>=f.entityCursor) return 0;
            var e=f.entityPool[entity];
            var traffic=f.cargoTraffic;
            if(e.id!=entity || e.beltId<=0 || e.beltId>=traffic.beltCursor) return 0;
            var b=traffic.beltPool[e.beltId];
            return b.id==e.beltId && b.entityId==entity ? b.segPathId : 0;
        }

        // A finite last lot can outlive its assembler. Only salvage an open,
        // dedicated output which no consumer, junction or pending extension owns.
        private static int Stranded(PlanetFactory f,int arm,int start,int item,out int end,out CargoPath path)
        {
            end=0; path=null;
            int id=PathId(f,start);
            var traffic=f.cargoTraffic;
            if(id<=0 || id>=traffic.pathCursor || traffic.pathPool==null) return 0;
            var p=traffic.GetCargoPath(id);
            if(p==null || p.outputPath!=null || p.closed || p.pathLength<10 || p.GetItemIdAtRear()!=item) return 0;
            int belt=f.entityPool[start].beltId;
            for(int steps=0;steps<256;steps++)
            {
                if(belt<1 || belt>=traffic.beltCursor) return 0;
                var b=traffic.beltPool[belt];
                if(b.id!=belt || b.leftInputId!=0 || b.rightInputId!=0 || PathId(f,b.entityId)!=id) return 0;
                if(b.outputId==0)
                {
                    bool output; int next,port;
                    f.ReadObjectConn(b.entityId,0,out output,out next,out port);
                    if(next!=0) return 0;
                    end=b.entityId;
                    break;
                }
                belt=b.outputId;
            }
            if(end<=0) return 0;
            var sys=f.factorySystem;
            for(int i=1;i<sys.inserterCursor;i++)
            {
                var a=sys.inserterPool[i];
                if(i!=arm && a.id==i && (PathId(f,a.pickTarget)==id || PathId(f,a.insertTarget)==id)) return 0;
            }
            int total=0;
            for(int at=p.pathLength-1;at>=0 && at>=p.pathLength-160;at--)
            {
                Cargo cr; int obj,offset;
                if(!p.GetCargoAtIndex(at,out cr,out obj,out offset) || offset!=CargoPath.kCargoLeftMargin) continue;
                if(cr.item!=item) return 0;
                total+=cr.stack;
            }
            path=p;
            return total;
        }

        // A stopped, full output with its own loaded sorter is usable stock.
        // Always leave the sorter's cargo in place to keep its line fed.
        private static int Stock(PlanetFactory f,int k,int item,out int tail,out CargoPath path)
        {
            tail=0; path=null;
            var sys=f.factorySystem;
            if(k<=0 || k>=sys.inserterCursor) return 0;
            var a=sys.inserterPool[k];
            if(a.id!=k || a.entityId<=0 || a.entityId>=f.entityCursor || f.entityPool[a.entityId].id!=a.entityId ||
                f.entityPool[a.entityId].inserterId!=k || a.filter!=item || a.itemCount>0 && a.itemId!=item ||
                a.bidirectional || a.pickTarget<=0 || a.pickTarget>=f.entityCursor ||
                a.insertTarget<=0 || a.insertTarget>=f.entityCursor) return 0;
            var e=f.entityPool[a.pickTarget];
            var b=f.entityPool[a.insertTarget];
            if(e.id!=a.pickTarget || e.beltId!=0 || b.id!=a.insertTarget || b.beltId<=0 || b.beltId>=f.cargoTraffic.beltCursor ||
                f.cargoTraffic.beltPool[b.beltId].entityId!=b.id ||
                e.assemblerId<=0 || e.assemblerId>=sys.assemblerCursor) return 0;
            var m=sys.assemblerPool[e.assemblerId];
            if(m.id!=e.assemblerId || m.entityId!=e.id || m.replicating || m.recipeId<=0 ||
                m.recipeExecuteData==null || m.recipeExecuteData.products==null ||
                m.recipeExecuteData.products.Length!=1 || m.recipeExecuteData.products[0]!=item ||
                m.produced==null || m.produced.Length!=1) return 0;
            if(MatrixBuffers.Reserved(f,e.id)) return 0;
            if(a.itemCount>0 && m.produced[0]>=2) return m.produced[0];
            return Stranded(f,k,b.id,item,out tail,out path);
        }

        internal static StudySurplus Find(PlanetFactory f,int item,Vector3 from)
        {
            StudySurplus best=null;
            float nearest=float.PositiveInfinity;
            for(int k=1;k<f.factorySystem.inserterCursor;k++)
            {
                if(f.factorySystem.inserterPool[k].filter!=item) continue;
                int tail; CargoPath path;
                int amount=Stock(f,k,item,out tail,out path);
                if(amount<=0) continue;
                var a=f.factorySystem.inserterPool[k];
                var e=f.entityPool[a.pickTarget];
                var point=tail>0 ? f.entityPool[tail].pos : e.pos;
                float distance=(point-from).sqrMagnitude;
                if(distance>=nearest) continue;
                nearest=distance;
                best=new StudySurplus {factory=f,Position=point,producer=e.id,link=a.entityId,output=k,tail=tail,reservedPath=path,
                    belt=a.insertTarget,item=item,Available=amount,recipe=f.factorySystem.assemblerPool[e.assemblerId].recipeId};
            }
            return best;
        }

        internal int Collect(Player worker,int due)
        {
            if(worker!=AutomationActor.Current || !AutomationActor.IsCompanion || worker.factory!=factory ||
                (worker.position-Position).sqrMagnitude>64 || due<=0) return 0;
            int currentTail; CargoPath path;
            int stock=Stock(factory,output,item,out currentTail,out path);
            if(stock<=0 || currentTail!=tail || reservedPath!=path) return 0;
            var a=factory.factorySystem.inserterPool[output];
            if(a.entityId!=link || a.pickTarget!=producer || a.insertTarget!=belt) return 0;
            var e=factory.entityPool[producer];
            if(factory.factorySystem.assemblerPool[e.assemblerId].recipeId!=recipe ||
                ((tail>0 ? factory.entityPool[tail].pos : e.pos)-Position).sqrMagnitude>0.01f) return 0;
            if(tail>0)
            {
                int count=worker.package.GetItemCount(item);
                if(ReactorFuel.Room(worker.package,LDB.items.Select(item))<=0) return 0;
                var outlet=new SurfaceOutlet(tail,item,factory.entityPool[tail].protoId,Position,0,new int[0],true) {LastLot=true};
                outlet.Pickup(worker,factory,Math.Min(stock,Math.Min(Available,due)));
                return worker.package.GetItemCount(item)-count;
            }
            return SurfaceOutlet.PickFinished(worker,factory,e,item,LDB.items.Select(item),Math.Min(stock,Math.Min(Available,due)));
        }
    }

    internal sealed partial class AutoBuilder
    {
        private ResearchSupply.CollectedInputs studyInputs;
        private long returnUntil,returnRetry;
        private int returnLab;

        private void RecordStudyCollection(int item,int amount)
        {
            if(!researchOnly || !AutomationActor.IsCompanion || activeResearch==null ||
                history.currentTech!=activeResearch.ID || !activeResearch.IsLabTech || item>=6001 || amount<=0) return;
            if(studyInputs==null) studyInputs=new ResearchSupply.CollectedInputs();
            studyInputs.Add(activeResearch.ID,item,amount);
        }

        private bool ResearchLaneReserved(SurfaceOutlet outlet,long tick)
        {
            if(returnUntil<=tick || returnLab<=0 || !researchOnly || activeResearch==null ||
                history.currentTech!=activeResearch.ID) return false;
            var sys=factory.factorySystem;
            if(returnLab>=sys.labCursor || outlet.EntityId<=0 || outlet.EntityId>=factory.entityCursor) return false;
            var target=sys.labPool[returnLab];
            int belt=factory.entityPool[outlet.EntityId].beltId;
            if(belt<=0 || target.id!=returnLab || target.researchMode) return false;
            var track=factory.cargoTraffic.beltPool[belt];
            if(track.id!=belt || track.entityId!=outlet.EntityId) return false;
            var lane=StudyLane(factory,target.entityId,outlet.ItemId);
            return lane!=null && lane.Path==factory.cargoTraffic.GetCargoPath(track.segPathId);
        }

        internal sealed class Inlet
        {
            internal CargoPath Path;
            internal int Item,Index,Arm,Belt;
            internal Vector3 Position;
        }

        // A paid lot occasionally ends with both ingredients already collected
        // for a craft. Return only the unspent receipts to the existing filtered
        // belts. The game's sorters, power grid and production lab do the work.
        private static Inlet StudyLane(PlanetFactory f,int machine,int item)
        {
            if(machine<=0 || machine>=f.entityCursor || f.entityPool[machine].id!=machine) return null;
            var slots=LDB.items.Select(f.entityPool[machine].protoId).prefabDesc.slotPoses;
            var system=f.factorySystem;
            for(int i=0;slots!=null && i<slots.Length;i++)
            {
                bool output; int other,slot;
                f.ReadObjectConn(machine,i,out output,out other,out slot);
                if(other<=0 || other>=f.entityCursor || f.entityPool[other].id!=other) continue;
                int link=f.entityPool[other].inserterId;
                if(link<=0 || link>=system.inserterCursor) continue;
                var arm=system.inserterPool[link];
                if(arm.id!=link || arm.entityId!=other || arm.insertTarget!=machine || arm.bidirectional ||
                    arm.filter!=item || arm.pickTarget<=0 || arm.pickTarget>=f.entityCursor || arm.itemCount>0 ||
                    FactorySurvey.NetworkFraction(f.powerSystem,arm.pcId,other)<0.95) continue;
                var entity=f.entityPool[arm.pickTarget];
                if(entity.id!=arm.pickTarget || entity.beltId<=0 || entity.beltId>=f.cargoTraffic.beltCursor) continue;
                var belt=f.cargoTraffic.beltPool[entity.beltId];
                if(belt.id!=entity.beltId || belt.entityId!=entity.id || belt.segPathId<=0) continue;
                var path=f.cargoTraffic.GetCargoPath(belt.segPathId);
                int index=belt.segIndex+belt.segPivotOffset+arm.pickOffset;
                if(path==null || index<0 || index>=path.pathLength) continue;
                return new Inlet{Item=item,Position=entity.pos,Path=path,Index=index,Arm=other,Belt=entity.id};
            }
            return null;
        }

        // An empty filtered input may still have a real sorter. Recheck its
        // exact paid endpoint on arrival and leave insertion to the live belt.
        internal static Inlet EmptyStudyInlet(PlanetFactory f,int machine,int item)
        {
            var lane=StudyLane(f,machine,item);
            if(lane==null || FactoryStock.Generation(f,lane.Arm)<=0 || FactoryStock.Generation(f,lane.Belt)<=0 ||
                lane.Path.buffer==null || lane.Path.pathLength>lane.Path.buffer.Length) return null;
            if(!MatrixBuffers.DryThroughPickup(lane.Path,lane.Index)) return null;
            return lane;
        }

        internal static bool DeliverToInlet(Player worker,CompanionSupport.Request target,Inlet paid)
        {
            var f=worker.factory;
            if(f==null || !AutomationActor.IsCompanion || worker!=AutomationActor.Current || paid==null ||
                target.Generation<=0 || !target.StillNeeded(f) ||
                (worker.position-paid.Position).sqrMagnitude>64) return false;
            var current=EmptyStudyInlet(f,target.Entity,target.Item);
            if(current==null || current.Path!=paid.Path || current.Index!=paid.Index ||
                current.Belt!=paid.Belt || current.Arm!=paid.Arm || current.Item!=paid.Item) return false;
            int inc;
            if(worker.package.TakeItem(paid.Item,1,out inc)!=1) return false;
            bool sent=false;
            try { sent=inc>=0 && inc<=byte.MaxValue && current.Path.TryInsertItem(current.Index,current.Item,1,(byte)inc); }
            finally { if(!sent) worker.TryAddItemToPackage(paid.Item,1,inc,true,target.Entity); }
            return sent;
        }

        private bool ReturnStudyBatch(FabricationPlan.Work order,long tick)
        {
            if(studyInputs==null || tick<returnRetry || !activeResearch.IsLabTech ||
                Array.IndexOf(activeResearch.Items,order.Item)<0) return false;
            var sys=factory.factorySystem;
            for(int i=1;i<sys.labCursor;i++)
            {
                var unit=sys.labPool[i];
                if(unit.id!=i || unit.researchMode || unit.recipeId!=order.Recipe.Id ||
                    unit.served==null || unit.produced==null || unit.produced.Length!=1 || unit.produced[0]!=0 ||
                    unit.recipeExecuteData==null || unit.recipeExecuteData.requires==null ||
                    FactorySurvey.NetworkFraction(factory.powerSystem,unit.pcId,unit.entityId)<0.95) continue;
                var r=unit.recipeExecuteData;
                if(r.products==null || r.products.Length!=1 || r.products[0]!=order.Item ||
                    r.requireCounts==null || r.requireCounts.Length!=r.requires.Length || unit.served.Length<r.requires.Length) continue;
                if(unit.replicating)
                {
                    if(returnLab==i && returnUntil>tick)
                    {
                        nextTick=researchFeedUntil=tick+30;
                        Status=summary+"\n회수한 연구 원료 입고 확인 · 생산 연구소 가동 중";
                        return true;
                    }
                    continue;
                }
                var lanes=new List<Inlet>();
                for(int j=0;j<r.requires.Length;j++)
                {
                    int required=r.requireCounts[j],item=r.requires[j];
                    if(required<=unit.served[j]) continue;
                    if(required-unit.served[j]!=1 ||
                        studyInputs.Returnable(activeResearch.ID,item,player.package.GetItemCount(item),required,unit.served[j])!=1)
                    { lanes.Clear(); break; }
                    var feed=StudyLane(factory,unit.entityId,item);
                    if(feed==null || lanes.Exists(q=>q.Path==feed.Path)) { lanes.Clear(); break; }
                    lanes.Add(feed);
                }
                if(lanes.Count==0) continue;
                var pos=factory.entityPool[unit.entityId].pos;
                if(returnLab!=i || returnUntil==0) { returnLab=i; returnUntil=tick+3600; }
                if(returnUntil<tick) { returnRetry=tick+3600; returnUntil=0; return false; }
                if(lanes.Exists(p=>(player.position-p.Position).sqrMagnitude>64))
                {
                    SurfaceWalkMap.Path route;
                    if(!PollCargoPath(pos,2f,tick,out route)) return true;
                    if(route==null) continue;
                    walk=new SurfaceWalk(player,route,pos,2f,4f);
                    Status=summary+"\n생산 연구소의 기존 공급선으로 마지막 연구 원료 운반 중";
                    return true;
                }
                int delivered=0;
                foreach(var feed in lanes)
                {
                    int inc;
                    if(player.package.TakeItem(feed.Item,1,out inc)!=1) break;
                    bool success=false;
                    try { success=inc>=0 && inc<=byte.MaxValue && feed.Path.TryInsertItem(feed.Index,feed.Item,1,(byte)inc); }
                    finally { if(!success) player.TryAddItemToPackage(feed.Item,1,inc,true,unit.entityId); }
                    if(!success) break;
                    studyInputs.Spent(feed.Item,1);
                    delivered++;
                }
                if(delivered==0) continue;
                Debug.Log("DSP study lane: tech="+activeResearch.ID+" lab="+unit.entityId+" product="+order.Item+
                    " inputs="+delivered+" tick="+tick);
                returnUntil=tick+Math.Max(600,unit.speed>0 ? r.timeSpend/unit.speed+120 : 600);
                nextTick=researchFeedUntil=tick+30;
                Status=summary+"\n기존 연구소 공급선에 회수분 "+delivered+"개 반환 · 분류기 입고 확인 중";
                return true;
            }
            return false;
        }
    }
}
