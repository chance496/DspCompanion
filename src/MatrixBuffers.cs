using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace DspLayoutPlanner
{
    // Retain the dedicated, paid input chests of a completed finite study
    // order. Reorder from physical stock only after the last delivery drains.
    internal static class MatrixBuffers
    {
        // A terminated lane can retain cargo beyond its last pickup forever.
        // Check every byte through the downstream arm. Leave the tail alone.
        internal static bool DryThroughPickup(CargoPath path,int last)
        {
            if (path==null || path.buffer==null || last<0 || last>=path.pathLength ||
                path.pathLength>path.buffer.Length || path.closed || path.outputPath!=null) return false;
            for (int j=0;j<=last;j++) if (path.buffer[j]!=0) return false;
            return true;
        }

        internal static long ReceiverStock(PlanetFactory factory,int item)
        {
            var industry=RemoteIndustry.Current;
            if(industry==null) return 0;
            int units;
            industry.StudyImport(factory.planet,item,out units);
            return units;
        }
        internal sealed class Input
        {
            internal Player Worker;
            internal int Color,Item,Recipe,Target;
            internal EntityData Box,Machine,Arm;
            internal StorageComponent Store;
            internal SurfaceOutlet Upstream;
            internal readonly ResearchSupply.BufferBill Bill=new ResearchSupply.BufferBill();
            internal long Next;
            private long shortSince;

            // A long flight for a few parts costs more building time than the
            // parts are worth. Let the source collect a useful parcel first,
            // for at most three minutes.
            internal bool WorthTrip(SurfaceOutlet belt,int ready,int due,int stack,long tick)
            {
                const float near=60f*60f;
                if(RemoteIndustry.Current==null || !RemoteIndustry.Current.Scaling || ready>=ResearchSupply.UsefulParcel(due,stack,
                        belt==null ? 0 : belt.MakerCount) ||
                    (Box.pos-Worker.position).sqrMagnitude<near && (belt==null || (belt.Position-Worker.position).sqrMagnitude<near) ||
                    shortSince>0 && tick-shortSince>=10800)
                {
                    shortSince=0;
                    return true;
                }
                if(shortSince==0) shortSince=tick;
                return false;
            }

            internal bool Intact()
            {
                var f=Worker.factory;
                if(f==null || !Same(f,Box) || !Same(f,Machine) || !Same(f,Arm) ||
                    Box.storageId<=0 || Box.storageId>=f.factoryStorage.storageCursor ||
                    f.factoryStorage.storagePool[Box.storageId]!=Store || Store.entityId!=Box.id ||
                    Store.grids.Any(g=>g.count>0 && g.itemId!=Item)) return false;
                var sys=f.factorySystem;
                if(Arm.inserterId<=0 || Arm.inserterId>=sys.inserterCursor) return false;
                var feed=sys.inserterPool[Arm.inserterId];
                if(feed.id!=Arm.inserterId || feed.entityId!=Arm.id || feed.pickTarget!=Box.id ||
                    feed.insertTarget!=Target || feed.filter!=0 && feed.filter!=Item) return false;
                if(Machine.labId>0 && Machine.labId<sys.labCursor)
                {
                    var lab=sys.labPool[Machine.labId];
                    return lab.entityId==Machine.id && !lab.researchMode && lab.recipeId==Recipe;
                }
                return Machine.assemblerId>0 && Machine.assemblerId<sys.assemblerCursor &&
                    sys.assemblerPool[Machine.assemblerId].entityId==Machine.id &&
                    sys.assemblerPool[Machine.assemblerId].recipeId==Recipe;
            }

            // A cleared input box alone is not a reason to order more. Follow
            // its actual sorter, conveyor and consumer before reopening credit.
            internal int DryStock() { return InspectStock(false); }

            internal int InspectStock(bool finishBroadband)
            {
                if(!Intact() || Store.GetItemCount(Item)!=0 ||
                    Store.bans!=0 || Store.grids.Any(g=>g.filter!=0 && g.filter!=Item)) return -1;
                var f=Worker.factory;
                var sys=f.factorySystem;
                // Inspect this paid slot independently. Two empty slots must
                // not each wait for the other to become ready first.
                int held;
                if(Machine.labId>0)
                {
                    var lab=sys.labPool[Machine.labId];
                    if(lab.id!=Machine.labId || CompanionSupport.MissingMatrix(f,lab,Item)!=Item) return -1;
                    held=lab.served[Array.IndexOf(lab.recipeExecuteData.requires,Item)];
                }
                else
                {
                    var unit=sys.assemblerPool[Machine.assemblerId];
                    if(unit.id!=Machine.assemblerId || CompanionSupport.MissingInput(f,unit,0.1,Item)!=Item) return -1;
                    held=unit.served[Array.IndexOf(unit.recipeExecuteData.requires,Item)];
                }
                var load=sys.inserterPool[Arm.inserterId];
                if(load.itemCount!=0 || load.bidirectional || FactorySurvey.NetworkFraction(f.powerSystem,load.pcId,Arm.id)<=0)
                    return -1;
                if(Target==Machine.id) return held;
                int pathId=StudySurplus.PathId(f,Target);
                if(pathId<=0 || pathId>=f.cargoTraffic.pathCursor) return -1;
                var path=f.cargoTraffic.GetCargoPath(pathId);
                if(path==null || path.outputPath!=null || path.closed) return -1;
                bool found=false;
                int lastPickup=-1;
                HashSet<int> siblings=null;
                for(int i=1;i<sys.inserterCursor;i++)
                {
                    var a=sys.inserterPool[i];
                    if(a.id!=i || i==Arm.inserterId) continue;
                    if(a.pickTarget==Box.id || StudySurplus.PathId(f,a.insertTarget)==pathId) return -1;
                    if(StudySurplus.PathId(f,a.pickTarget)!=pathId) continue;
                    if(a.itemCount!=0 || a.bidirectional || a.filter!=0 && a.filter!=Item ||
                        FactorySurvey.NetworkFraction(f.powerSystem,a.pcId,a.entityId)<=0) return -1;
                    var belt=f.cargoTraffic.beltPool[f.entityPool[a.pickTarget].beltId];
                    int at=belt.segIndex+belt.segPivotOffset+a.pickOffset;
                    if(at<0 || at>=path.pathLength) return -1;
                    lastPickup=Math.Max(lastPickup,at);
                    if(a.insertTarget==Machine.id) { found=true; continue; }
                    // A multi-floor matrix row can share the paid box and conveyor.
                    // Verify the other end of every arm and account for all retained inputs.
                    if(((Color<6003 || Color>6005) && (Color!=6002 || Recipe!=18 || Item!=1120)) || a.insertTarget<=0 || a.insertTarget>=f.entityCursor) return -1;
                    var other=f.entityPool[a.insertTarget];
                    if(other.id!=a.insertTarget || other.protoId!=Machine.protoId) return -1;
                    if(siblings==null) siblings=new HashSet<int>();
                    if(!siblings.Add(other.id)) continue;
                    if(Machine.labId>0)
                    {
                        if(other.labId<=0 || other.labId>=sys.labCursor) return -1;
                        var lab=sys.labPool[other.labId];
                        if(lab.id!=other.labId || lab.entityId!=other.id || lab.researchMode ||
                            lab.recipeId!=Recipe || CompanionSupport.MissingMatrix(f,lab,Item)!=Item) return -1;
                        held+=lab.served[Array.IndexOf(lab.recipeExecuteData.requires,Item)];
                    }
                    else
                    {
                        if(other.assemblerId<=0 || other.assemblerId>=sys.assemblerCursor) return -1;
                        var unit=sys.assemblerPool[other.assemblerId];
                        if(unit.id!=other.assemblerId || unit.entityId!=other.id || unit.recipeId!=Recipe) return -1;
                        if(CompanionSupport.MissingInput(f,unit,0.1,Item)!=Item)
                        {
                            // A second r36 can have a full sorter buffer of plastic
                            // but no crystal silicon. That plastic cannot move back
                            // into the first machine to finish the last broadband.
                            if(!finishBroadband || Recipe!=36 || Color!=6004 ||
                                FactoryStock.Generation(f,other.id)<=0 ||
                                CompanionSupport.MissingInput(f,unit,.95)==0) return -1;
                            var first=sys.assemblerPool[Machine.assemblerId];
                            var inputs=first.recipeExecuteData;
                            if(!ComplementaryBroadband(inputs.requires,inputs.requireCounts,
                                first.served,unit.served,Item)) return -1;
                            continue;
                        }
                        held+=unit.served[Array.IndexOf(unit.recipeExecuteData.requires,Item)];
                    }



                }
                if(!found || !DryThroughPickup(path,lastPickup)) return -1;
                return held;
            }

            internal bool StillDry() { return DryStock()>=0; }

            private static bool Same(PlanetFactory f,EntityData paid)
            {
                if(paid.id<1 || paid.id>=f.entityCursor) return false;
                var e=f.entityPool[paid.id];
                return e.id==paid.id && e.protoId==paid.protoId && (e.pos-paid.pos).sqrMagnitude<0.01f &&
                    e.storageId==paid.storageId && e.labId==paid.labId && e.assemblerId==paid.assemblerId &&
                    e.inserterId==paid.inserterId;
            }

            internal double PerCube,Rate;
        }

        private static readonly ConditionalWeakTable<PlanetFactory,List<Input>> inputs=
            new ConditionalWeakTable<PlanetFactory,List<Input>>();

        // Dedicated supplies can be waiting for their downstream arm even
        // when the machine has no output connection yet. Use the paid build
        // identity, or its live, registered input for a finite study lot.
        internal static bool Reserved(PlanetFactory factory,int entity)
        {
            if(FactoryStock.MatrixPart(factory,entity) || AutoBuilder.MotorReserved(factory,entity)) return true;
            List<Input> lines;
            return inputs.TryGetValue(factory,out lines) && lines.Any(i=>
                (i.Box.id==entity || i.Machine.id==entity) && i.Worker.factory==factory && i.Intact());
        }

        internal static bool Registered(Player worker,int entity,int recipe,int item)
        {
            List<Input> lines;
            return inputs.TryGetValue(worker.factory,out lines) && lines.Any(i=>i.Worker==worker &&
                i.Machine.id==entity && i.Item==item && i.Recipe==recipe && i.Intact());
        }

        internal static Input DiamondInlet(Player worker)
        {
            List<Input> lines;
            var f=worker.factory;
            if (!inputs.TryGetValue(f,out lines)) return null;
            return lines.FirstOrDefault(q=>q.Worker==worker && q.Recipe==27 && q.Color==6003 &&
                q.Item==1112 && q.Intact() && q.Machine.labId>0 && q.Store.GetItemCount(1112)<10 &&
                FactoryStock.Generation(f,q.Box.id)>0 && FactoryStock.Generation(f,q.Arm.id)>0 &&
                FactoryStock.MatrixPart(f,q.Machine.id) &&
                CompanionSupport.MissingMatrix(f,f.factorySystem.labPool[q.Machine.labId])==1112);
        }

        // A pre-ILS yellow smelter has no recurring import belt. Price the
        // next level from its own live ore box and measured units per cube.
        internal static bool DryOrganicOil(PlanetFactory f,AssemblerComponent m)
        {
            return m.recipeId==25 && DryOil(f,m);
        }

        internal static bool DryOil(PlanetFactory f,AssemblerComponent m)
        {
            if ((m.recipeId!=23 && m.recipeId!=24 && m.recipeId!=25) ||
                CompanionSupport.MissingInput(f,m,.95,1114)!=1114) return false;
            var data=m.recipeExecuteData;
            for(int i=0;i<data.requires.Length;i++)
                if(data.requires[i]!=1114 && m.served[i]<data.requireCounts[i]) return false;
            return true;
        }

        internal static bool NeedsInlet(PlanetFactory f,AssemblerComponent unit,int item)
        {
            if(item==1114) return DryOil(f,unit);
            if(item!=1115 || unit.recipeId!=36 || CompanionSupport.MissingInput(f,unit,.95,item)!=item)
                return false;
            var data=unit.recipeExecuteData;
            for(int i=0;i<data.requires.Length;i++)
                if(data.requires[i]!=item && unit.served[i]<data.requireCounts[i]) return false;
            return true;
        }

        // A shared r36 belt can deliver the last plastic to a different
        // assembler. Only repair the paid endpoint that can finish a cycle.
        internal static Input LastBroadband(Player worker,int topic,long tick)
        {
            var f=worker.factory;
            List<Input> lines;
            if(!inputs.TryGetValue(f,out lines)) return null;
            foreach(var line in lines)
            {
                if(line.Worker!=worker || line.Color!=6004 || line.Recipe!=36 || line.Item!=1115 ||
                    !line.Intact() || line.Machine.assemblerId<=0 || line.Store.GetItemCount(1115)!=0 ||
                    !line.Bill.Settled(topic) || line.Bill.Supplying(topic,tick) ||
                    line.Bill.Reserved(topic,1,line.PerCube,0)!=0 ||
                    f.factorySystem.inserterPool[line.Arm.inserterId].itemCount!=0 ||
                    !NeedsInlet(f,f.factorySystem.assemblerPool[line.Machine.assemblerId],1115)) continue;
                if(AutoBuilder.EmptyStudyInlet(f,line.Machine.id,1115)!=null) return line;
            }
            return null;
        }

        internal static Input StoppedOrganicLine(Player worker)
        {
            List<Input> lines;
            var f=worker.factory;
            if(!inputs.TryGetValue(f,out lines)) return null;
            foreach(var line in lines)
            {
                if(line.Worker!=worker || line.Recipe!=25 || line.Item!=1115 || line.Color!=6003 ||
                    !line.Intact() || line.Machine.assemblerId<=0) continue;
                if(DryOrganicOil(f,f.factorySystem.assemblerPool[line.Machine.assemblerId])) return line;
            }
            return null;
        }

        internal static Input StoppedChemicalLine(Player worker,int color)
        {
            var f=worker.factory;
            List<Input> lines;
            if(!inputs.TryGetValue(f,out lines)) return null;
            // Only repair a registered row. Do not interrupt a tank that
            // is already feeding its own box or a running sorter.
            return lines.FirstOrDefault(line=>line.Worker==worker && line.Color==color &&
                (line.Recipe==23 || line.Recipe==24) && line.Item!=1114 && line.Intact() &&
                line.Machine.assemblerId>0 && DryOil(f,f.factorySystem.assemblerPool[line.Machine.assemblerId]) &&
                AutoBuilder.EmptyStudyInlet(f,line.Machine.id,1114)!=null);
        }

        internal static bool DryTitanium(Player worker)
        {
            List<Input> lines;
            if(!inputs.TryGetValue(worker.factory,out lines)) return false;
            bool dry=false;
            foreach(var line in lines)
            {
                if(line.Worker!=worker || line.Color!=6003 || line.Item!=1004 || line.Recipe!=65 ||
                    line.Upstream!=null || !line.Intact()) continue;
                if(line.Store.GetItemCount(1004)>0) return false;
                dry|=line.StillDry();
            }
            return dry;
        }

        internal static int TitaniumShortfall(Player worker,long cubes)
        {
            List<Input> lines;
            if (cubes<=0 || !inputs.TryGetValue(worker.factory,out lines)) return 0;
            var row=lines.FirstOrDefault(l=>l.Worker==worker && l.Color==6003 && l.Item==1004 &&
                l.Recipe==65 && l.Upstream==null && l.PerCube>0 && l.Intact());
            if (row==null) return 0;
            long stock=row.Store.GetItemCount(1004)+Math.Max(0,worker.package.GetItemCount(1004)-RemoteProject.KitReserve(worker,1004))+
                MallStock.CollectableCount(worker.factory,1004);
            return (int)Math.Min(int.MaxValue,Math.Max(0,Math.Ceiling(cubes*row.PerCube)-stock));
        }

        internal static bool PaidLot(Player worker,int entity,int color)
        {
            List<Input> lines;
            return inputs.TryGetValue(worker.factory,out lines) && lines.Any(i=>i.Worker==worker &&
                i.Machine.id==entity && i.Color==color && i.Intact());
        }

        internal static bool SettledLot(Player worker,int entity,int color,int current)
        {
            List<Input> lines;
            if (worker==null || worker.factory==null || !inputs.TryGetValue(worker.factory,out lines)) return false;
            bool found=false;
            foreach (var line in lines)
            {
                if (line.Worker!=worker || line.Machine.id!=entity || line.Color!=color || !line.Intact()) continue;
                if (!line.Bill.Settled(current)) return false;
                found=true;
            }
            return found;
        }

        internal static void Remember(Input input)
        {
            if(input.PerCube<=0 || !input.Intact()) return;
            var lines=inputs.GetOrCreateValue(input.Worker.factory);
            lines.RemoveAll(other=>other.Box.id==input.Box.id);
            lines.Add(input);
        }

        // The reactor and the next material transfer draw on the same paid
        // stock. Only count the outstanding inputs of a still connected line.
        internal static int FuelReserve(Player worker,int item)
        {
            List<Input> lines;
            if(item==ThermalFuelBudget.Coal || !AutomationActor.IsCompanion || worker!=AutomationActor.Current ||
                worker.factory==null || !inputs.TryGetValue(worker.factory,out lines)) return 0;
            var history=GameMain.history;
            if(history==null || history.currentTech<=0) return 0;
            var tech=LDB.techs.Select(history.currentTech);
            if(tech==null || !tech.IsLabTech || tech.Items==null) return 0;
            long keep=0;
            foreach(var line in lines)
            {
                if(line.Worker!=worker || line.Item!=item) continue;
                int slot=Array.IndexOf(tech.Items,line.Color);
                if(slot<0 || !line.Intact()) continue;
                long hashes=DysonForecast.HashesRemaining(tech,history.TechState(tech.ID));
                long due=ResearchSupply.ItemsNeeded(hashes,tech.ItemPoints[slot],StudyCargo.HeldPoints(worker,line.Color));
                keep+=line.Bill.Reserved(tech.ID,due,line.PerCube,line.Store.GetItemCount(item));
            }
            return (int)Math.Min(int.MaxValue,keep);
        }

        internal static bool HasMatrixLab(Player worker,int color)
        {
            List<Input> lines;
            return worker.factory!=null && inputs.TryGetValue(worker.factory,out lines) &&
                lines.Any(s=>s.Worker==worker && s.Color==color && s.Machine.labId>0 && s.Intact());
        }

        internal static bool Supplying(Player worker,int tech,int color,long tick)
        {
            List<Input> lines;
            return worker.factory!=null && inputs.TryGetValue(worker.factory,out lines) &&
                lines.Any(s=>s.Worker==worker && s.Color==color && s.Bill.Supplying(tech,tick) && s.Intact());
        }

        // The normal repair pass can run before a belt pickup finishes. When
        // those inputs are now in hand, finish the paid lab order first.
        internal static AutoBuilder RouteToLab(Player worker,FabricationPlan.Work order,long tick,out bool running)
        {
            running=false;
            List<Input> lines;
            var f=worker.factory;
            if(!inputs.TryGetValue(f,out lines) || !AutoBuilder.CanStartSurfaceOrder(worker)) return null;
            foreach(var line in lines)
            {
                if(line.Worker!=worker || line.Color!=order.Item || line.Recipe!=order.Recipe.Id ||
                    line.Machine.labId<=0 || !line.Intact()) continue;
                var lab=f.factorySystem.labPool[line.Machine.labId];
                if(lab.replicating) { running=true; continue; }
                if(CompanionSupport.MissingMatrix(f,lab,line.Item)!=line.Item) continue;
                int stock=line.Store.GetItemCount(line.Item);
                if(stock>0) { running=true; continue; }
                if(tick<line.Next) continue;
                int count=Math.Min(worker.package.GetItemCount(line.Item),
                    (int)Math.Ceiling(order.Units*line.PerCube));
                count=Math.Min(count,ReactorFuel.Room(line.Store,LDB.items.Select(line.Item)));
                if(count<=0) continue;
                var relay=new SurfaceStockRelay(line.Box.id,line.Box.protoId,line.Box.pos,line.Item,
                    count,line.Rate,null,null) { Remaining=count,PerStudyLot=count,Intact=line.Intact,Bill=line.Bill };
                var job=AutoBuilder.PendingStockRelay(worker,f.planet,new[]{relay},tick);
                if(job==null) continue;
                line.Next=tick+600;
                return job;
            }
            return null;
        }

        internal static AutoBuilder Refill(Player worker,int color,long needed,long tick)
        {
            return PlanRefill(worker,color,needed,tick,false);
        }

        // Only inspect physically connected, powered consumers when two bills
        // compete for the same trip. Count one blocked cycle per dry stage.
        internal static int BlockedCycles(Input line)
        {
            if (line.Store.GetItemCount(line.Item)>0 || !line.StillDry()) return 0;
            return Downstream(line.Worker.factory,line.Machine.id,line.Item,new HashSet<int>());
        }

        private static int Downstream(PlanetFactory f,int entity,int item,HashSet<int> seen)
        {
            if (entity<=0 || entity>=f.entityCursor || !seen.Add(entity) || seen.Count>32) return 0;
            var e=f.entityPool[entity];
            var sys=f.factorySystem;
            if (e.id!=entity) return 0;
            if (e.labId>0 && e.labId<sys.labCursor)
                return CompanionSupport.MissingMatrix(f,sys.labPool[e.labId],item)==item ? 1 : 0;
            if (e.assemblerId<=0 || e.assemblerId>=sys.assemblerCursor) return 0;
            var unit=sys.assemblerPool[e.assemblerId];
            if (CompanionSupport.MissingInput(f,unit,.1,item)!=item || unit.recipeExecuteData.products==null ||
                unit.recipeExecuteData.products.Length!=1) return 0;
            int output=unit.recipeExecuteData.products[0], cycles=1;
            for (int i=1;i<sys.inserterCursor;i++)
            {
                var send=sys.inserterPool[i];
                if (send.id!=i || send.pickTarget!=entity || send.bidirectional || send.itemCount!=0 ||
                    send.filter!=0 && send.filter!=output) continue;
                int path=StudySurplus.PathId(f,send.insertTarget);
                if (path<=0) { cycles+=Downstream(f,send.insertTarget,output,seen); continue; }
                for (int j=1;j<sys.inserterCursor;j++)
                {
                    var take=sys.inserterPool[j];
                    if (take.id!=j || take.bidirectional || take.itemCount!=0 || take.filter!=0 && take.filter!=output ||
                        StudySurplus.PathId(f,take.pickTarget)!=path) continue;
                    cycles+=Downstream(f,take.insertTarget,output,seen);
                }
            }
            return cycles;
        }

        // An active finite yellow lot owns this output. A stocked r23 tail
        // can pay its next organic crystal cycle before another line is needed.
        internal static bool PlasticReady(Player worker)
        {
            List<Input> lines;
            var f=worker.factory;
            return inputs.TryGetValue(f,out lines) && lines.Any(l=>l.Worker==worker && l.Color==6003 &&
                l.Item==1115 && l.Recipe==25 && l.Upstream!=null && l.Upstream.ProducerRecipe==23 &&
                l.Intact() && FactoryStock.PickupLoad(f,l.Upstream.EntityId)==0 &&
                FactoryStock.Available(f,l.Upstream) && (l.Upstream.BufferedStudyOutput(f) ||
                    l.Upstream.FirstDischargeTicks(f)>0 || l.Store.GetItemCount(1115)>=2));
        }

        // Maintain a working reserve without filling thousands of boxes
        // while the same courier is needed for a different matrix.
        internal static long RedBufferDebt(long current,long forecast,long stock)
        {
            return Math.Max(0,Math.Max(current,Math.Min(forecast,Math.Max(0,current)+
                8L*ResearchSupply.DeliveryBatch))-Math.Max(0,stock));
        }

        // A Purple interval is followed by another Yellow bill. Fund at most
        // one full hydrogen trip per inspection, never beyond forecast debt.
        internal static long AdvanceRedDebt(long current,long forecast,long stock)
        {
            return Math.Max(current,Math.Min(160,Math.Min(forecast,3200)-Math.Max(0,stock)));
        }

        internal static bool HydrogenDispatch(int units,long red)
        {
            return units>=120 || units>=2 && red<320;
        }

        internal static int HydrogenLot(long debt,int stock,int bag,int room,long reserved)
        {
            if(debt<=0 || stock<0 || bag<0 || room<0 || reserved<0) return 0;
            long supply=bag+(long)Math.Min(stock,room)-reserved;
            return (int)Math.Max(0,Math.Min(2*Math.Min(160,debt),supply));
        }

        internal static long StressRedDebt(long due,long held)
        {
            return Math.Min(480,Math.Max(0,Math.Min(8000,due)-Math.Max(0,held)));
        }

        // A commissioned Red line can be starved by a full oil tank while a
        // separate hydrogen reserve is backed up. Follow only an owned, dry
        // export path to a live r18 lab and use the ordinary pickup and relay.
        internal static AutoBuilder RefillRedHydrogen(Player worker,long debt,long tick)
        {
            const int hydrogen=1120;
            var f=worker.factory;
            if (debt<=0 || f==null || worker!=AutomationActor.Current || !AutoBuilder.CanStartSurfaceOrder(worker))
                return null;
            var sys=f.factorySystem;
            var proto=LDB.items.Select(hydrogen);
            int carried=worker.package.GetItemCount(hydrogen);
            int spare=MallStock.OwnedReserves(f,hydrogen).Where(b=>MallStock.StudySource(f,b))
                .Select(b=>MallStock.LivePickupCount(f,b)).DefaultIfEmpty(0).Max();
            int imported=0;
            var industry=RemoteIndustry.Current;
            bool campaign=industry!=null && industry.Scaling && GameMain.history.TechUnlocked(1126);
            long reserved=FactoryStock.InstallationNeeds(f).Due(hydrogen);
            bool stress=campaign && GameMain.history.currentTech==DysonForecast.StressTech;
            var dock=campaign && (spare<160 || stress) && reserved==0 && GameMain.history.TechUnlocked(1606)
                ? industry.StudyImport(f.planet,hydrogen,out imported) : null;
            // A full oil co-product can stop both r18 belts for the
            // duration of a collector trip. Carry real uncommitted gas
            // from a separate owned tank when the reserve box is dry.
            bool drain=campaign && industry.Campaign!=null && industry.Campaign.Controller!=null &&
                industry.Campaign.Controller.ProtectCrystalLine(GameMain.history.currentTech) &&
                AutoBuilder.OwnedTanks(f,hydrogen).Any(k=>f.factoryStorage.tankPool[k].fluidCount*10L>=
                    f.factoryStorage.tankPool[k].fluidCapacity*9L);
            int fuel=campaign && GameMain.history.TechUnlocked(1141) && reserved==0 && carried==0 &&
                (drain || Math.Max(spare,imported)<120) ? AutoBuilder.HydrogenSpare(f) : 0;
            bool tank=fuel>=120 && (drain || fuel>Math.Max(spare,imported));
            if (tank) imported=0;
            if (tank) spare=fuel;
            if (imported<=spare) dock=null;
            int room=StudyCargo.ParcelRoom(worker,proto);
            int units=HydrogenLot(debt,Math.Max(spare,imported),carried,room,reserved);
            if (tank && debt>=120)
                units=(int)Math.Min(Math.Min(800L,2*Math.Max(debt,300)),Math.Min(fuel,room));
            if (stress && dock!=null)
                units=(int)Math.Min(2*Math.Min(480,debt),carried+(long)Math.Min(imported,room));
            if (units<2) return null;
            // Do not fly across the planet for each two hydrogen that a
            // co-product box gains while the labs have thousands of Red.
            if (campaign && GameMain.history.TechUnlocked(1704) && carried==0 && units<120 &&
                !HydrogenDispatch(units,MallStock.CollectableCount(f,6002))) return null;
            foreach(var box in MallStock.In(f).Where(b=>b.Item==hydrogen && b.Exports==1 && !b.UnfilteredExport &&
                !SurfaceWalk.UnreachableDepot(f,b.Entity) && FactoryStock.Generation(f,b.Entity)>0))
            {
                var store=box.Find(f);
                // Export boxes report nominal capacity even when the refinery
                // has stopped. Verify the empty conveyor and live consumer below.
                if(store==null || store.GetItemCount(hydrogen)!=0) continue;
                for(int i=1;i<sys.inserterCursor;i++)
                {
                    var send=sys.inserterPool[i];
                    if(send.id!=i || send.pickTarget!=box.Entity || send.bidirectional || send.itemCount!=0 ||
                        send.filter!=hydrogen || send.entityId<=0 || send.entityId>=f.entityCursor) continue;
                    int path=StudySurplus.PathId(f,send.insertTarget);
                    if(path<=0) continue;
                    for(int j=1;j<sys.inserterCursor;j++)
                    {
                        var take=sys.inserterPool[j];
                        if(take.id!=j || take.insertTarget<=0 || take.insertTarget>=f.entityCursor ||
                           StudySurplus.PathId(f,take.pickTarget)!=path) continue;
                        var lab=f.entityPool[take.insertTarget];
                        if(lab.id!=take.insertTarget || lab.labId<=0 || FactoryStock.Generation(f,lab.id)<=0) continue;
                        var inlet=new Input { Worker=worker,Color=6002,Item=hydrogen,Recipe=18,
                            Box=f.entityPool[box.Entity],Machine=lab,Arm=f.entityPool[send.entityId],
                            Target=send.insertTarget,Store=store };
                        int held=inlet.DryStock();
                        if(held<0) continue;
                        int count=(int)Math.Min(Math.Min(units,ReactorFuel.Room(store,proto)),
                            tank ? units-held : 2*Math.Min(debt,units)-held);
                        if(count<1) continue;
                        // Require dry, powered pickups at dispatch. A single
                        // refinery pulse in transit need not cancel the paid trip.
                        // Revalidate both sorters and the original path on arrival.
                        int armId=take.entityId,armIndex=j,pick=take.pickTarget;
                        long generation=FactoryStock.Generation(f,lab.id);
                        var conveyor=f.cargoTraffic.GetCargoPath(path);
                        var trip=new SurfaceStockRelay(box.Entity,inlet.Box.protoId,inlet.Box.pos,hydrogen,count,0,null,null)
                            { Remaining=count,PerStudyLot=count,Bill=inlet.Bill,Import=dock,HydrogenReserve=tank,Intact=()=>{
                        if (worker.factory!=f || !inlet.Intact() || store.GetItemCount(hydrogen)>=(campaign ? 40 : 1) ||
                            store.bans!=0 || store.grids.Any(g=>g.filter!=0 && g.filter!=hydrogen) ||
                            FactoryStock.Generation(f,lab.id)!=generation || armIndex>=sys.inserterCursor ||
                            StudySurplus.PathId(f,inlet.Target)!=path || StudySurplus.PathId(f,pick)!=path ||
                            f.cargoTraffic.GetCargoPath(path)!=conveyor) return false;
                        var output=sys.inserterPool[inlet.Arm.inserterId];
                        var input=sys.inserterPool[armIndex];
                        return output.filter==hydrogen && !output.bidirectional && input.id==armIndex &&
                            input.entityId==armId && input.pickTarget==pick && input.insertTarget==lab.id &&
                            !input.bidirectional && input.filter==hydrogen &&
                            FactorySurvey.NetworkFraction(f.powerSystem,input.pcId,armId)>0 &&
                            FactorySurvey.NetworkFraction(f.powerSystem,output.pcId,output.entityId)>0 &&
                            (campaign ? FactorySurvey.NetworkFraction(f.powerSystem,sys.labPool[lab.labId].pcId,lab.id)>0 :
                                CompanionSupport.MissingMatrix(f,sys.labPool[lab.labId],hydrogen)==hydrogen);
                    } };
                        return AutoBuilder.PendingStockRelay(worker,f.planet,new[]{trip},tick);
                    }
                }
            }
            return null;
        }

        // A full trip amortises the two walks. This is only a cargo ceiling.
        // Per-inlet balances, sibling claims and actual stock still apply.
        internal static int MatrixLoad(int color,int item,long cubes,double perCube,int stock,int cargo,int space,int ordinary)
        {
            if (color<6002 || color>6005 || cubes<=ResearchSupply.DeliveryBatch || !(perCube>0)) return ordinary;
            int lots=item==1003 || item==1004 ? 2 : 4;
            double target=Math.Ceiling(perCube*Math.Min(cubes,lots*ResearchSupply.DeliveryBatch));
            return Math.Max(ordinary,(int)Math.Min(target,(long)stock+Math.Max(0,Math.Min(cargo,space))));
        }

        // A Purple broadband row may have booked the output of a Yellow
        // plastic plant. That plant's graphite feeder is registered to Yellow.
        // Price only the plastic needed by the current broadband order.
        internal static double GraphitePerCube(int input,int output,double plastic)
        {
            return input>0 && output>0 && plastic>0 && plastic<=int.MaxValue ?
                plastic*input/output : 0;
        }

        private static AutoBuilder SharedPlastic(Player worker,List<Input> lines,int topic,long needed,long tick)
        {
            var f=worker.factory;
            foreach (var part in lines)
            {
                var belt=part.Upstream;
                Vector3 forward;
                if (part.Color!=6004 || part.Recipe!=36 || part.Item!=1115 || belt==null ||
                    belt.ItemId!=1115 || belt.ProducerRecipe!=23 || part.Machine.assemblerId<=0 ||
                    part.Store.GetItemCount(1115)>0 || !belt.TryGetOpenDirection(f,out forward) || belt.BufferedStudyOutput(f) ||
                    FactoryStock.PickupLoad(f,belt.EntityId)>0 ||
                    CompanionSupport.MissingInput(f,f.factorySystem.assemblerPool[part.Machine.assemblerId],.1,1115)!=1115)
                    continue;
                foreach (var feed in lines)
                {
                    if (feed.Color!=6003 || feed.Recipe!=23 || (feed.Item!=1109 && feed.Item!=1114) || feed.Next>tick ||
                        !belt.DischargesFrom(f,feed.Machine.id) || !feed.StillDry()) continue;
                    var data=f.factorySystem.assemblerPool[feed.Machine.assemblerId].recipeExecuteData;
                    int slot=Array.IndexOf(data.requires,feed.Item);
                    if (slot<0 || data.productCounts==null || data.productCounts.Length!=1) continue;
                    double per=GraphitePerCube(data.requireCounts[slot],data.productCounts[0],part.PerCube);
                    if (per<=0) continue;
                    var bill=feed.Bill;
                    long units=bill.Open(topic,needed,per,0);
                    if (units<=0) units=bill.Recheck(topic,tick,feed.DryStock());
                    if (units<=0) continue;
                    var proto=LDB.items.Select(feed.Item);
                    int held=worker.package.GetItemCount(feed.Item);
                    var source=held>0 ? null : MallStock.StudySources(f,feed.Item)
                        .Where(b=>b.Entity!=feed.Box.id).OrderByDescending(b=>b.PickupCount(f)).FirstOrDefault();
                    int cargo=source==null ? held : Math.Min(source.PickupCount(f),ReactorFuel.Room(worker.package,proto));
                    int count=(int)Math.Min(units,Math.Min(StudyCargo.Parcel(proto),Math.Min(cargo,ReactorFuel.Room(feed.Store,proto))));
                    if (count<=0) continue;
                    var relay=new SurfaceStockRelay(feed.Box.id,feed.Box.protoId,feed.Box.pos,feed.Item,
                        count,feed.Rate,null,null) { Remaining=count,PerStudyLot=count,Bill=bill,
                        Intact=()=>worker.factory==f && GameMain.history.currentTech==topic && part.Intact() &&
                            feed.Intact() && belt.DischargesFrom(f,feed.Machine.id) };
                    if (source!=null && source.Exports>0)
                    {
                        relay.ExportSource=source.Find(f);
                        if (relay.ExportSource==null) continue;
                    }
                    var job=AutoBuilder.PendingStockRelay(worker,f.planet,new[]{relay},tick);
                    if (job==null) continue;
                    feed.Next=tick+1800;
                    return job;
                }
            }
            return null;
        }

        internal static bool ComplementaryBroadband(int[] items,int[] costs,int[] first,int[] other,int item)
        {
            if(items==null || costs==null || first==null || other==null || items.Length!=3 ||
                costs.Length!=items.Length || first.Length<items.Length || other.Length<items.Length ||
                Array.IndexOf(items,item)<0) return false;
            bool blocked=false;
            for(int i=0;i<items.Length;i++)
            {
                if(costs[i]<=0 || first[i]<0 || other[i]<0) return false;
                if(items[i]==item)
                {
                    if(first[i]>=costs[i] || other[i]<2L*costs[i]) return false;
                }
                else
                {
                    if(first[i]<costs[i]) return false;
                    if(other[i]<costs[i]) blocked=true;
                }
            }
            return blocked;
        }

        internal static bool PurpleInput(int color,int recipe,int item)
        {
            return color==6004 && recipe==55 && (item==1303 || item==1402);
        }

        internal static bool PriorityInlet(int color,int recipe,int item)
        {
            // An idle r104 with D2 on hand still needs both particle
            // containers. Prioritize its dry input and the other half of
            // the quantum-chip bill before topping up an already full gas box.
            return color==6003 && recipe==27 && item==1112 ||
                color==6004 && recipe==24 && (item==1114 || item==1005) ||
                color==6005 && (recipe==104 && item==1206 || recipe==28 && item==1118 ||
                    recipe==30 && item==1000 || recipe==38 && (item==1119 || item==1126));
        }

        // A commissioned silicon line can be left with a full, open
        // discharge when its next workshop fails placement. Only a
        // verified idle inlet may request that physical surplus.
        internal static bool SiliconInlet(int color,int recipe,int item)
        {
            return color==6004 && item==1105 && (recipe==37 || recipe==53);
        }

        private static bool SpareSilicon(PlanetFactory f,SurfaceOutlet o)
        {
            if (o==null || o.ItemId!=1105 || o.ProducerRecipe!=59 || !o.SelfFed ||
                !FactoryStock.MatrixPart(f,o.EntityId) || !FactoryStock.Available(f,o) ||
                FactoryStock.PickupLoad(f,o.EntityId)>0) return false;
            int path=StudySurplus.PathId(f,o.EntityId);
            if (path<=0) return false;
            var sys=f.factorySystem;
            for (int i=1;i<sys.inserterCursor;i++)
            {
                var arm=sys.inserterPool[i];
                if (arm.id==i && (StudySurplus.PathId(f,arm.pickTarget)==path ||
                    arm.bidirectional && StudySurplus.PathId(f,arm.insertTarget)==path)) return false;
            }
            return true;
        }

        // Score one stopped floor by the cost of finishing its next cube.
        // Extra processors on a floor never replace a missing broadband.
        internal static int PurpleGap(int[] costs,int[] served)
        {
            if (costs==null || costs.Length!=2 || served==null || served.Length<2) return int.MaxValue;
            int gap=0;
            for (int i=0;i<2;i++)
            {
                if (costs[i]<=0 || served[i]<0) return int.MaxValue;
                gap+=Math.Max(0,costs[i]-served[i]);
            }
            return gap==0 ? int.MaxValue : gap;
        }

        internal static int PurpleFloor(PlanetFactory f)
        {
            var sys=f.factorySystem;
            int choice=0, best=int.MaxValue;
            for (int i=1;i<sys.labCursor;i++)
            {
                var u=sys.labPool[i];
                if (u.id!=i || u.recipeId!=55 || u.researchMode || u.replicating || u.recipeExecuteData==null ||
                    FactoryStock.Generation(f,u.entityId)<=0 || FactorySurvey.NetworkFraction(f.powerSystem,u.pcId,u.entityId)<=0)
                    continue;
                int gap=PurpleGap(u.recipeExecuteData.requireCounts,u.served);
                if (gap<best) { choice=i; best=gap; }
            }
            return choice;
        }

        internal static bool HoldFiniteRow(int color,bool recurring,bool includesAcid,bool dryAcid,int purpleFloor)
        {
            return !recurring && color==6004 && (purpleFloor>0 || includesAcid && dryAcid);
        }

        internal static bool DryAcidRow(Player worker)
        {
            List<Input> lines;
            return inputs.TryGetValue(worker.factory,out lines) && lines.Any(l=>l.Worker==worker &&
                l.Color==6004 && l.Recipe==24 && l.Item==1000 && l.Intact() && l.Store.GetItemCount(1000)==0 &&
                CompanionSupport.MissingInput(worker.factory,
                    worker.factory.factorySystem.assemblerPool[l.Machine.assemblerId],.1,1000)==1000);
        }

        internal static long RedRunway(long current,long forecast,long stock)
        {
            return Math.Max(current,Math.Min(160,Math.Min(forecast,4800)-Math.Max(0,stock)));
        }

        internal static bool AcidNeedsWater(Player worker)
        {
            List<Input> lines;
            if(worker==null || worker.factory==null || !inputs.TryGetValue(worker.factory,out lines) ||
                RemoteIndustry.Current==null || !RemoteIndustry.Current.Scaling) return false;
            return lines.Any(l=>l.Worker==worker && l.Color==6004 && l.Recipe==24 && l.Item==1000 &&
                l.StillDry()) && MallStock.StudySources(worker.factory,1000).Any(b=>b.Exports==1 &&
                MallStock.AcidWater(worker.factory,b)>0);
        }

        internal static AutoBuilder PlanRefill(Player worker,int color,long needed,long tick,bool stalled)
        {
            List<Input> lines;
            var f=worker.factory;
            if(needed<=0 || f==null || !AutomationActor.IsCompanion || worker!=AutomationActor.Current ||
                !inputs.TryGetValue(f,out lines) || !AutoBuilder.CanStartSurfaceOrder(worker)) return null;
            lines.RemoveAll(line=>line.Worker!=worker || !line.Intact());
            // Survey all bills before dispatching one worker. An early return
            // for the first trip must not leave a sibling's stale claim in
            // BalancedLoad, or prevent its second dry observation.
            int topic=GameMain.history.currentTech;
            bool acidWater=color==6004 && AcidNeedsWater(worker);
            int focus=color==6004 && GameMain.history.TechUnlocked(1312) ? PurpleFloor(f) : 0;
            if (color==6004 && !acidWater && RemoteIndustry.Current!=null && RemoteIndustry.Current.Scaling &&
                (stalled || topic==1141 || topic==1303))
            {
                var feeder=SharedPlastic(worker,lines,topic,needed,tick);
                if (feeder!=null) return feeder;
            }
            var due=lines.Where(s=>s.Color==color && s.Next<=tick).ToArray();
            bool yellow=color==6003 && (
                topic==1125 || topic==1126 || topic==1141 || topic==1303) && RemoteIndustry.Current!=null &&
                RemoteIndustry.Current.Scaling && RemoteIndustry.Current.Campaign.Controller!=null &&
                RemoteIndustry.Current.Campaign.CrystalBridge &&
                RemoteIndustry.Current.Campaign.Controller.CampaignStudy(topic);
            foreach(var line in due)
            {
                int stock=line.Store.GetItemCount(line.Item);
                if(line.Bill.Open(topic,needed,line.PerCube,stock)>0 || stock!=0) continue;
                int heldAtMachine=line.InspectStock(stalled && color==6004 && needed==1);
                long reopened=line.Bill.Recheck(topic,tick,heldAtMachine);
                if(reopened>0) Debug.Log("DSP study refill: machine="+line.Machine.id+" item="+line.Item+
                    " held="+heldAtMachine+" remaining="+reopened+" tick="+tick);
            }
            foreach(var line in due
                .Where(s=>focus==0 || s.Recipe!=55 || s.Machine.labId==focus)
                .OrderByDescending(s=>yellow && s.StillDry() && worker.package.GetItemCount(s.Item)>0)
                .ThenByDescending(s=>yellow && s.Recipe==27 && s.StillDry())
                .ThenByDescending(s=>focus>0 && s.Recipe==55 && s.StillDry())
                .ThenByDescending(s=>acidWater && s.Recipe==24 && s.Item==1000 && s.StillDry())
                .ThenByDescending(s=>GameMain.history.TechUnlocked(1312) &&
                    PriorityInlet(s.Color,s.Recipe,s.Item) && s.Store.GetItemCount(s.Item)==0 && s.StillDry())
                .ThenByDescending(s=>SiliconInlet(color,s.Recipe,s.Item) && s.StillDry())
                .ThenByDescending(s=>PurpleInput(s.Color,s.Recipe,s.Item) && s.Store.GetItemCount(s.Item)==0)
                .ThenByDescending(s=>due.Length>1 ? BlockedCycles(s) : 0)
                .ThenBy(s=>s.Store.GetItemCount(s.Item)/s.PerCube)
                .ThenByDescending(s=>worker.package.GetItemCount(s.Item)>0)
                .ThenBy(s=>(s.Box.pos-worker.position).sqrMagnitude))
            {
                int stock=line.Store.GetItemCount(line.Item);
                long open=line.Bill.Reserved(topic,needed,line.PerCube,stock);
                if(open<=0) continue;
                var proto=LDB.items.Select(line.Item);
                int held=Math.Max(0,worker.package.GetItemCount(line.Item)-RemoteProject.KitReserve(worker,line.Item));
                int high=ResearchSupply.ReplenishTo(needed,line.PerCube,stock,
                    held+ReactorFuel.Room(worker.package,proto),ReactorFuel.Room(line.Store,proto),
                    line.Bill.HasReceipt && line.Upstream==null ? proto.StackSize : 0);
                if (RemoteIndustry.Current!=null && RemoteIndustry.Current.Scaling &&
                    (GameMain.history.TechUnlocked(1605) || color==6003))
                    high=MatrixLoad(color,line.Item,needed,line.PerCube,stock,
                        held+ReactorFuel.Room(worker.package,proto),ReactorFuel.Room(line.Store,proto),high);
                if(stock>high/4 || stock>=high) continue;
                long units=held+MallStock.Reserves(f).Where(b=>b.Item==line.Item && b.Entity!=line.Box.id &&
                    !SurfaceWalk.UnreachableDepot(f,b.Entity) && !b.FeedsAnotherLine(f)).Sum(b=>(long)b.PickupCount(f));
                StationComponent source=null;
                SurfaceOutlet belt=null;
                if(units==0 && line.Upstream!=null && line.Upstream.ItemId==line.Item &&
                    FactoryStock.PickupLoad(f,line.Upstream.EntityId)==0 &&
                    FactoryStock.Available(f,line.Upstream) && line.Upstream.BufferedStudyOutput(f))
                {
                    belt=line.Upstream;
                    units=high-stock;
                }
                var industry=RemoteIndustry.Current;
                bool surplus=false;
                if (units==0 && stock==0 && industry!=null && industry.Scaling &&
                    GameMain.history.TechUnlocked(1312) && SiliconInlet(color,line.Recipe,line.Item) &&
                    line.StillDry())
                {
                    belt=FactoryStock.In(f).FirstOrDefault(o=>o!=line.Upstream && SpareSilicon(f,o) && o.HasCargo(f));
                    if (belt!=null) { surplus=true; units=Math.Min(proto.StackSize,high); }
                }
                if(industry!=null && units==held && units<high-stock)
                {
                    int available;
                    source=industry.StudyImport(f.planet,line.Item,out available);
                    units+=available;
                }
                // A connected warehouse can have a measured surplus even though
                // its export sorter is committed. Use only one physical stack
                // for an empty, powered, physically verified input.
                StorageComponent export=null;
                bool water=line.Item==1000 && (acidWater && line.Recipe==24 ||
                    color==6005 && line.Recipe==30 && stalled && line.StillDry());
                if(units<=0 && (stalled || water || GameMain.history.TechUnlocked(1312) &&
                    PriorityInlet(color,line.Recipe,line.Item)) && stock==0 && line.StillDry())
                {
                    var spare=MallStock.StudySources(f,line.Item).Where(b=>b.Entity!=line.Box.id && b.Exports>0)
                        .OrderBy(b=>(f.entityPool[b.Entity].pos-worker.position).sqrMagnitude).FirstOrDefault();
                    if(spare!=null)
                    {
                        export=spare.Find(f);
                        units=water ? MallStock.AcidWater(f,spare) : Math.Min(StudyCargo.Parcel(proto),spare.PickupCount(f));
                    }
                }
                if(units<=0) continue;
                if(belt==null && !(focus>0 && line.Recipe==55) && !water &&
                    lines.Any(s=>s!=line && s.Color==color && s.Item==line.Item))
                {
                    var group=lines.Where(s=>s.Color==color && s.Item==line.Item).ToArray();
                    var claims=Array.ConvertAll(group,s=>s.Bill.Claim(GameMain.history.currentTech,needed,
                        s.PerCube,s.Store.GetItemCount(s.Item)));
                    long share=ResearchSupply.BalancedLoad(needed,units,claims,Array.IndexOf(group,line));
                    // A single six-ore lot cannot fund two dry Yellow inlets equally.
                    // Commit it to one verified lane. The normal relay debits the bag
                    // and records a receipt before any other lane can claim it.
                    if(share==0 && stalled && color==6003 && line.Item==1004 && line.Recipe==65 &&
                        line.Upstream==null && stock==0 && held>=Math.Ceiling(line.PerCube) &&
                        open>=Math.Ceiling(line.PerCube) && line.StillDry() &&
                        Enumerable.Range(0,group.Length).All(i=>ResearchSupply.BalancedLoad(needed,units,claims,i)==0))
                        share=(long)Math.Ceiling(line.PerCube);
                    open=Math.Min(open,share);
                }
                int amount=(int)Math.Min(Math.Min(units,open),high-stock);
                if(amount<1) continue;
                if(!line.WorthTrip(belt,held>0 ? int.MaxValue : belt==null ? amount : belt.VisitCargo(f),
                    (int)Math.Min(open,high-stock),proto.StackSize,tick))
                {
                    line.Next=tick+300;
                    continue;
                }
                var relay=new SurfaceStockRelay(line.Box.id,line.Box.protoId,line.Box.pos,line.Item,
                    high,line.Rate,belt,null) { Remaining=amount,PerStudyLot=amount,Intact=line.Intact,Import=source,Bill=line.Bill };
                if (surplus)
                {
                    long generation=FactoryStock.Generation(f,belt.EntityId);
                    relay.Intact=()=>line.Intact() && GameMain.history.currentTech==topic && generation>0 &&
                        FactoryStock.Generation(f,belt.EntityId)==generation && SpareSilicon(f,belt);
                }
                if(export!=null)
                {
                    relay.AcidWaterTrip=water;
                    relay.ExportSource=export;
                    relay.Intact=line.StillDry;
                }
                var job=AutoBuilder.PendingStockRelay(worker,f.planet,new[]{relay},tick);
                if(job==null) continue;
                line.Next=tick+(belt==null ? 1800 : 300);
                return job;
            }
            return null;
        }
    }

    internal sealed partial class AutoBuilder
    {
        internal bool StudyReceiverInputs;

        private long nextPaidShare;
        private long startedLabHandoff;
        private bool DeliverBeforeCraft(FabricationPlan.Work order,long tick)
        {
            if(!researchOnly || activeResearch==null || history.currentTech!=activeResearch.ID ||
                order.Item<6001 || order.Item>6006 || refill!=null || !CanPauseForDelivery) return false;
            bool running;
            refill=MatrixBuffers.RouteToLab(player,order,tick,out running);
            if(refill!=null)
            {
                startedLabHandoff=tick;
                Status=summary+"\n"+LayoutPlanner.ItemName(order.Item)+" 생산 연구소로 확보한 재료 운반 중";
                return true;
            }
            if(!running) return ReturnStudyBatch(order,tick);
            if(startedLabHandoff==0) startedLabHandoff=tick;
            if(tick-startedLabHandoff>=1800) return false;
            nextTick=tick+30;
            researchFeedUntil=tick+30;
            Status=summary+"\n"+LayoutPlanner.ItemName(order.Item)+" 생산 연구소 가동 · 완성품 수거 준비";
            return true;
        }

        // Keep the final color loose while its matching colors are already
        // available. ManageTakeback clears all points, including remainders
        // and any cubes that did not fit. Only allow a lossless handoff.
        internal bool PreferStockedLab(long remaining,long tick)
        {
            if(!AutomationActor.IsCompanion || !researchOnly || activeResearch==null ||
                history.currentTech!=activeResearch.ID || !activeResearch.IsLabTech ||
                researchLab==null || researchLab.StorageEntity<=0 || tick<labRouteRetry ||
                !researchLab.ReadyFor(activeResearch.ID) || activeResearch.Items==null ||
                activeResearch.Items.Length<2 || researchLab.SharedWorkers()==0) return false;
            var colors=activeResearch.Items;
            var costs=activeResearch.ItemPoints;
            if(costs==null || costs.Length!=colors.Length || colors.Any(id=>id<6001 || id>6006)) return false;
            var paid=player.mecha.lab.itemPoints.items;
            // Native auto-supply only sees the mecha's account. Leave loose
            // stock alone while a working depot can pay for the whole level.
            // A stalled stack may still need the redistribution path below.
            if(remaining>0 && researchLab.Researching(activeResearch.ID) &&
                !paid.Values.Any(n=>n>0) && colors.Any(id=>player.package.GetItemCount(id)>0))
            {
                var depot=StudyDepotPoints();
                if(depot!=null && ResearchSupply.FundedHashes(costs,i=>depot[i])>=remaining) return true;
            }
            int shortfall=ResearchSupply.SingleShortage(remaining,costs,
                i=>StudyCargo.HeldPoints(player,colors[i])+researchLab.Points(colors[i]));
            if(shortfall<0) return false;
            if(ResearchSupply.HasPartialCube(paid.Values)) return false;
            if(paid.Count>0)
            {
                int slots=0;
                foreach(var entry in paid)
                {
                    if(entry.Value<=0) continue;
                    var proto=LDB.items.Select(entry.Key);
                    if(proto==null || proto.StackSize<=0) return false;
                    slots+=1+(entry.Value/3600-1)/proto.StackSize;
                }
                var bag=player.package;
                if(slots>0 && slots>bag.grids.Take(Math.Max(0,bag.size-bag.bans)).Count(s=>s.filter==0 && s.count==0))
                    return false;
            }
            int item=colors[shortfall];
            return researchLab.Points(item)<costs[shortfall]*300L &&
                player.mecha.lab.itemPoints.GetCount(item)<3600 &&
                (player.package.GetItemCount(item)>0 ||
                 MallStock.CollectableOutside(factory,item,researchLab.StorageEntity)>0);
        }

        // The native mecha may have reserved the entire topic before additional
        // labs start up. Redistribute only unspent full sets, at the shared depot.
        private bool RedistributePaidStudy(long tick,long remaining)
        {
            if(tick<nextPaidShare || !AutomationActor.IsCompanion || player!=AutomationActor.Current ||
                !CanPauseForDelivery || researchLab.StorageEntity<=0 || !researchLab.ReadyFor(activeResearch.ID) ||
                activeResearch.Items==null || activeResearch.Items.Length<2 || remaining<=0) return false;
            nextPaidShare=tick+300;
            int[] items=activeResearch.Items,costs=activeResearch.ItemPoints;
            if(items.Any(id=>id<6001 || id>6006) || costs==null || items.Length!=costs.Length || costs.Any(n=>n<=0)) return false;
            var paid=player.mecha.lab.itemPoints;
            long funded=ResearchSupply.FundedHashes(costs,i=>paid.GetCount(items[i]));
            bool finish=remaining<=36000;
            bool whole=items.Any(id=>paid.GetCount(id)>=3600 || finish && player.package.GetItemCount(id)>0);
            if(!whole && (remaining>36000 || funded>0)) return false;
            int workers=researchLab.SharedWorkers();
            if(workers<1) return false;
            var store=factory.factoryStorage.storagePool[factory.entityPool[researchLab.StorageEntity].storageId];
            if(store==null || store.entityId!=researchLab.StorageEntity) return false;
            if(ResearchSupply.KeepFundedLot(remaining,funded,items.Length,
                i=>MallStock.CollectableOutside(factory,items[i],store.entityId),
                i=>MallStock.In(factory).Any(box=>box.Item==items[i] && FactoryStock.BoxRate(factory,box.Entity)>0)))
                return false;
            var final=finish && (workers>1 || funded==0) ? FinalStudyDelivery.Plan(player,activeResearch,store,remaining) : null;
            var depot=researchLab.DepotPoints(activeResearch,store);
            if(finish && workers>1 && final==null && funded==0)
            {
                int slot;
                int load=ResearchSupply.LastColorPickup(remaining,costs,depot,
                    i=>StudyCargo.HeldPoints(player,items[i]),out slot);
                if(load>0 && MallStock.CollectableOutside(factory,items[slot],store.entityId)>=load &&
                    FetchStudyStock(tick,items[slot],player.package.GetItemCount(items[slot])+load,store.entityId,false))
                {
                    nextPaidShare=tick+1;
                    return true;
                }
            }
            if(final==null && !whole) return false;
            long room=remaining;
            var cargo=ResearchSupply.MatchPaid(remaining,costs,items.Select(id=>finish ?
                StudyCargo.HeldPoints(player,id) : (long)paid.GetCount(id)).ToArray(),depot);
            bool complement=cargo.Any(n=>n>0);
            long benefit=0;
            for(int i=0;i<items.Length;i++)
            {
                var proto=LDB.items.Select(items[i]);
                int space=Math.Min(proto.StackSize,ReactorFuel.Room(store,proto)/items.Length);
                room=Math.Min(room,3600L*space/costs[i]);
                int held=paid.GetCount(items[i]);
                long staged=depot[i];
                // On the last delivery the mecha can finish before the next
                // pickup. Only transfer colors backed by a complete bill.
                int window=finish ? 0 : Math.Max(0,16*workers-(int)(staged/3600));
                cargo[i]=Math.Min(space,Math.Max(cargo[i],Math.Min(window,ResearchSupply.StageColor(remaining,held,staged,workers,costs[i]))));
                benefit=Math.Max(benefit,3600L*cargo[i]/costs[i]);
            }
            long deposited=ResearchSupply.FundedHashes(costs,i=>depot[i]);
            long share=ResearchSupply.Redistribute(remaining,funded,deposited,workers,costs,room);
            if(final==null && share<=0 && (benefit==0 || !complement && benefit<600)) return false;
            history.autoManageLabItems=true;
            var target=researchLab.StoragePosition;
            if((player.position-target).sqrMagnitude>64)
            {
                if(final==null && !complement && Math.Max(share,benefit)<60*(target-player.position).magnitude/Math.Max(1,player.mecha.walkSpeed)*history.techSpeed)
                    return false;
                SurfaceWalkMap.Path path;
                if(!LabRoute(target,6f,tick,out path)) { nextPaidShare=tick+1; return true; }
                if(path==null) return false;
                walk=new SurfaceWalk(player,path,target,6f,8f);
                mixedLabWalk=walk;
                nextPaidShare=tick+1;
                Status=summary+"\n공유 연구소로 기체에 비축한 큐브 운반 중";
                return true;
            }
            if(final!=null)
            {
                int moved=final.Deliver(player,activeResearch);
                if(moved==0) return false;
                Status=summary+"\n마지막 연구분 · 멈춘 연구소 사이 큐브 "+moved+"개 재배분";
                return true;
            }
            int delivered=0;
            for(int i=0;i<items.Length;i++)
            {
                int color=items[i],units=Math.Max(cargo[i],checked((int)(share*costs[i]/3600)));
                int loose=units-paid.GetCount(color)/3600;
                if(finish && loose>0)
                {
                    int moved=MoveToStorage(store.entityId,color,loose);
                    delivered+=moved;
                    units-=moved;
                }
                if(units<=0 || paid.GetCount(color)<units*3600L) continue;
                int accepted=0,extra;
                paid.Alter(color,-checked(units*3600));
                try { accepted=store.AddItemStacked(color,units,0,out extra); }
                finally { if(accepted<units) paid.Alter(color,(units-accepted)*3600); }
                delivered+=accepted;
            }
            if(delivered==0) return false;
            FactoryStock.Changed(factory);
            Status=summary+"\n기체와 연구소 "+workers+"곳 병행 · 비축 큐브 "+delivered+"개 입고";
            return true;
        }

        private long StudyStock(int item)
        {
            return player.package.GetItemCount(item)+MallStock.CollectableCount(factory,item)+
                (StudyReceiverInputs && packedInputs.Contains(item) ? MatrixBuffers.ReceiverStock(factory,item) : 0);
        }

        private bool TakeStudyInput(Dictionary<int,int> bill,long tick)
        {
            var industry=RemoteIndustry.Current;
            if(!StudyReceiverInputs || industry==null) return false;
            foreach(int item in packedInputs)
            {
                int due,available;
                if(!bill.TryGetValue(item,out due)) continue;
                int missing=due-player.package.GetItemCount(item);
                if(missing<=0 || MallStock.CollectableCount(factory,item)>=missing) continue;
                var hub=industry.StudyImport(planet,item,out available);
                if(hub==null || available==0) continue;
                if(MakePickupRoom(item,bill,tick)) return true;
                if(ReactorFuel.Room(player.package,LDB.items.Select(item))<=0)
                    throw new ProductionSiteUnavailable("첫 연구분의 수입 자재를 담을 공간을 다시 확인합니다.");
                if(!ApproachStudyPort(hub,item)) return true;
                if(industry.PickupImport(planet,hub,item,Math.Min(missing,available))<=0)
                    throw new ProductionSiteUnavailable("기지의 연구용 잉여 재고가 바뀌었습니다.");
                return true;
            }
            return false;
        }

        private bool ApproachStudyPort(StationComponent hub,int item)
        {
            var entity=factory.entityPool[hub.entityId];
            Status=LayoutPlanner.ItemName(item)+" 수입 기지의 연구용 잉여 재고 수거 중";
            if((entity.pos-player.position).sqrMagnitude<=22*22) return true;
            var proto=LDB.items.Select(entity.protoId);
            walk=SurfaceWalk.BeginApproach(player,entity.pos,StationPlacement.ApproachDistance(proto.prefabDesc),22f);
            return false;
        }

        private bool FetchStudyImport()
        {
            var hub=relayDestination.Import;
            var industry=RemoteIndustry.Current;
            if(industry==null || !industry.Owns(planet,hub) || !relayDestination.Intact()) return false;
            int item=relayDestination.Item;
            if(!ApproachStudyPort(hub,item)) return true;
            int held=player.package.GetItemCount(item);
            int taken=industry.PickupImport(planet,hub,item,relayQuantity-held);
            if(held+taken<=0) return false;
            relayQuantity=Math.Min(relayQuantity,held+taken);
            return true;
        }

        internal void RememberMatrixInputs(int color,long lot,int topic,long demand)
        {
            if(lot<=0 || !Complete || recipe==null || !stockFeedersFilled || stockFeeders==null ||
                stockFeeders.Count==0 || player!=AutomationActor.Current) return;
            var parts=built.Values.Where(id=>id>0 && id<factory.entityCursor).Select(id=>factory.entityPool[id]).ToArray();
            var unit=parts.FirstOrDefault(e=>e.labId>0 || e.assemblerId>0);
            if(unit.id<=0) return;
            foreach(var feed in stockFeeders)
            {
                if(feed.Storage==null || feed.Delivered<1 ||
                    stockFeeders.Count(other=>other.Storage==feed.Storage)!=1) continue;
                int id=GetBuilt(feed.Storage);
                if(id<=0 || id>=factory.entityCursor) continue;
                var depot=factory.entityPool[id];
                if(depot.storageId<=0 || depot.storageId>=factory.factoryStorage.storageCursor) continue;
                var arm=parts.FirstOrDefault(e=>e.inserterId>0 &&
                    factory.factorySystem.inserterPool[e.inserterId].pickTarget==id);
                if(arm.id<=0) continue;
                var line=new MatrixBuffers.Input {Worker=player,Color=color,Item=feed.Item,
                    Box=depot,Machine=unit,Recipe=recipe.ID,Arm=arm,Store=factory.factoryStorage.storagePool[depot.storageId],
                    Upstream=feed.Upstream,
                    Target=factory.factorySystem.inserterPool[arm.inserterId].insertTarget,Rate=feed.PerMinute,
                    PerCube=(double)Math.Max(feed.Count,feed.PlannedInput)/lot, Next=GameMain.gameTick+300};
                // The first load may be inside a machine or already incorporated in
                // an intermediate by the time a refill is requested. Book it once
                // against the original order, before any cube deliveries reduce it.
                if(topic>0 && demand>0 && topic==GameMain.history.currentTech)
                {
                    line.Bill.Open(topic,demand,line.PerCube,0);
                    line.Bill.Deposit(feed.Delivered,GameMain.gameTick);
                    var links=StudyInlets ?? StudyTransfers;
                    if(links!=null)
                        foreach(var link in links.Where(r=>r.EntityId==id && r.Item==feed.Item))
                            link.Receipt=line.Bill;
                }
                MatrixBuffers.Remember(line);
            }
        }
    }

    internal sealed partial class DysonResearch
    {
        private long nextBufferCheck;
        private int bufferProduct;
        private AutoBuilder bufferTrip;

        internal static long RedDrawdown(long current,long forecast,long stock)
        {
            long due=Math.Max(current,forecast);
            // Keep two trips in reserve even if the next bill is three
            // colors. A falling warehouse is not an inlet receipt.
            return Math.Min(160,Math.Max(0,Math.Min(due,4800)-Math.Max(0,stock)));
        }

        private long nextRedDispatch;
        private bool DispatchRed(long tick)
        {
            if (tick<nextRedDispatch || !Scaling || !physicalLayerOnly ||
                !MixedCampaignStudy() || active==null || !WorkingStudy(active.ID) ||
                !active.IsLabTech ||
                player.factory!=home.factory || fetchingResearchStock || expedition!=null || launch!=null ||
                labBuilder!=null || labRecovery!=null || preparation!=null && preparation.Preparing ||
                Support!=null && !Support.CanPrioritizeDelivery || !expansion.CanPauseForDelivery ||
                chain!=null && (!chain.CanPauseForDelivery || chain.WaitingForStudyReceipt) ||
                research!=null && (!research.CanPauseForDelivery || research.CarryingLabCargo) ||
                !AutoBuilder.CanStartSurfaceOrder(player)) return false;
            nextRedDispatch=tick+600;
            long forecast;
            productionDemand.TryGetValue(6002,out forecast);
            long stock=ResearchStock(6002);
            long debt=RedDrawdown(active.Items.Contains(6002) ? MissingItems(active,6002) : 0,forecast,stock);
            bool stress=active.ID==DysonForecast.StressTech && active.Items.Contains(6002);
            // The two energy studies and collector research precede a
            // large Red bill. Refill a dry r18 inlet between paid trips
            // while the remaining forecast still covers another load.
            bool reserve=history.TechUnlocked(1143) && !history.TechUnlocked(1705) &&
                stock<4000 && forecast>=stock+300 && active.Items.Contains(6002);
            if (!reserve && !stress && active.Items.Contains(6002) && stock>=MissingItems(active,6002)+160) return false;
            if (stress && chain!=null && lineItem==6005 && chain.RecurringMatrix &&
                CommissioningGravity() && RemoteIndustry.Current.GreenReceipt<=0 &&
                stock>=MissingItems(active,6002)+160) return false;
            if (stress) debt=MatrixBuffers.StressRedDebt(Math.Max(MissingItems(active,6002),forecast),stock);
            if (debt<=0 || stock>=640 && !active.Items.Contains(6002) ||
                !reserve && !stress && history.TechUnlocked(1704) && stock>=3200 && (studyStalled || debt<160)) return false;
            bufferTrip=MatrixBuffers.RefillRedHydrogen(player,debt,tick);
            if (bufferTrip==null)
            {
                if (stock>=4400 || !expansion.OpenHydrogenReserve(player,KnownSources())) return false;
                if (chain==null || chain.LeavesRoomFor(expansion.Box)) { Status=expansion.Status; return true; }
                expansion.Box.Dispose();
                expansion.Box=null;
                return false;
            }
            bufferProduct=6002;
            nextRedDispatch=tick+1800;
            return AdvanceBufferTrip();
        }

        private long RedDeliveryNeed(long need)
        {
            long forecast;
            productionDemand.TryGetValue(6002,out forecast);
            return MatrixBuffers.RedRunway(Math.Max(0,need),forecast,ResearchStock(6002));
        }

        private bool TryRefillMatrixBuffers(long tick)
        {
            if (ProtectBatch && bufferTrip==null) return false;
            if(tick<nextBufferCheck || !AutomationActor.IsCompanion || active==null || !active.IsLabTech ||
                history.currentTech!=active.ID || active.Items==null || labBuilder!=null ||
                chain!=null && (!Scaling || !history.TechUnlocked(1605) || optionalMatrix==0 ||
                    chain.HasCommittedConstruction ||
                    active.Items.Contains(lineItem) && (chain.StudyTech!=0 || lineItem<6003 || lineItem>6005 ||
                        !MatrixBuffers.HasMatrixLab(player,lineItem)) ||
                    chain.WaitingForStudyReceipt || !chain.CanPauseForDelivery) ||
                expansion.Freight!=null || !expansion.CanPauseForDelivery || fetchingResearchStock ||
                research!=null && (!research.CanPauseForDelivery || research.CarryingLabCargo) ||
                !AutoBuilder.CanStartSurfaceOrder(player)) return false;
            nextBufferCheck=tick+300;
            var colors=ResearchSupply.DeliveryOrder(active.Items,active.ItemPoints,StoredMatrixPoints);
            if (Scaling && studyStalled && active.ID==DysonForecast.StressTech &&
                WorkingStudy(active.ID) &&
                MatrixBuffers.HasMatrixLab(player,6005))
                colors=colors.OrderByDescending(id=>id==6005).ToArray();
            foreach(int color in colors)
            {
                // A batch confirms output, not that each intermediate belt
                // has enough feed to finish it. Its own ledger prevents reorders.
                if(color<6001 || color>6006 || currentBatch!=null && color!=currentBatch.Item) continue;
                // An expansion can own the worker throughout the last yellow
                // batch. At a normal refill boundary we can make the paid trip
                // even when there is no independent lab runway left.
                // A recurring upgrade can coexist with a paid older row.
                // Serve it locally without interrupting the new order for a flight.
                if (color==6003 && Scaling && (chain==null || lineItem!=color) &&
                    PrepareYellowFreight(null)) return true;
                long need=MissingItems(active,color)-ResearchStock(color);
                if (color==6003 && active.ID==1414 && Scaling && WorkingStudy(active.ID) &&
                    !history.TechUnlocked(1605) && !fetchingResearchStock &&
                    (!studyStalled || history.TechState(active.ID).hashUploaded>0))
                    need+=NextYellowDemand();
                else if (color==6003) need+=ReceiverBatch();
                else if (color==6002 && Scaling && WorkingStudy(active.ID) &&
                    active.Items.Contains(6004) && history.TechUnlocked(1312)) need=RedDeliveryNeed(need);
                if(need<=0) continue;
                if(color==6003 && Scaling && WorkingStudy(active.ID) &&
                    TryOrganicOil(need,tick)) return true;
                bufferTrip=color==6002 && Scaling && history.TechUnlocked(1605) && WorkingStudy(active.ID)
                    ? MatrixBuffers.RefillRedHydrogen(player,need,tick) : null;
                if (bufferTrip==null) bufferTrip=MatrixBuffers.PlanRefill(player,color,need,tick,studyStalled);
                if (bufferTrip==null && color==6004 && need==1 && Scaling && studyStalled &&
                    WorkingStudy(active.ID) && matrixRun==null &&
                    TryInletDelivery(MatrixBuffers.LastBroadband(player,active.ID,tick),1,tick,1115)) return true;
                if (bufferTrip==null && (color==6003 || color==6004) && Scaling &&
                    WorkingStudy(active.ID) && studyStalled && history.TechUnlocked(1605) &&
                    TryOilDelivery(MatrixBuffers.StoppedChemicalLine(player,color),need,tick)) return true;
                if(bufferTrip==null) continue;
                bufferProduct=color;
                return AdvanceBufferTrip();
            }
            if (Scaling && WorkingStudy(active.ID) &&
                (!history.TechUnlocked(1605) || (phaseA.CrystalBridge || PaidTier(6003)>0) &&
                 (active.ID==1141 || active.ID==1303) && !history.TechUnlocked(1142)) &&
                !active.Items.Contains(6003) && currentBatch==null &&
                (!history.TechUnlocked(1605) || !studyStalled && PaidLaunchTicks(active)>=1200) && MatrixBuffers.HasMatrixLab(player,6003))
            {
                long need=OpeningYellowDebt();
                if (need<=0) return false;
                if (TryOrganicOil(need,tick)) return true;
                bufferTrip=MatrixBuffers.PlanRefill(player,6003,need,tick,false);
                if (bufferTrip!=null) { bufferProduct=6003; return AdvanceBufferTrip(); }
            }
            return false;
        }

        // Sum the two distinct unpaid bills before applying any inventory credit.
        // PlanRefill then applies the existing per-inlet receipt claims.
        private long OpeningYellowDebt()
        {
            long debt=0;
            foreach(int id in history.TechUnlocked(1605) ? new[]{1142} : new[]{1414,1605})
            {
                if(history.TechUnlocked(id)) continue;
                var study=LDB.techs.Select(id);
                int k=study==null || study.Items==null ? -1 : Array.IndexOf(study.Items,6003);
                if(k>=0) debt+=ResearchSupply.ItemsNeeded(DysonForecast.HashesRemaining(study,history.TechState(id)),
                    study.ItemPoints[k],0);
            }
            return Math.Max(0,debt-StoredMatrixPoints(6003)/3600);

        }

        private bool AdvanceBufferTrip()
        {
            try
            {
                bufferTrip.Tick();
                Status=LayoutPlanner.ItemName(bufferProduct)+" 기존 생산망 보충 · "+bufferTrip.Status;
                if(!bufferTrip.Complete) return true;
            }
            catch(ProductionSiteUnavailable error)
            {
                Status="다른 연구 보급 경로 확인 · "+error.Message;
            }
            bufferTrip.Dispose();
            bufferTrip=null;
            // Measure the worker's next construction window from delivery.
            // The outbound journey itself can take longer than the review.
            if (bufferProduct==6002 && Scaling && history.TechUnlocked(1704))
            {
                nextRedDispatch=GameMain.gameTick+3600;
                nextCoproductReview=GameMain.gameTick+1800;
            }
            nextBufferCheck=GameMain.gameTick+(chain!=null || Scaling && expansion.Job!=null &&
                history.TechUnlocked(1312) ? 1800 : 60);
            return true;
        }
    }
}
