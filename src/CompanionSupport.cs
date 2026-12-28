using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace DspLayoutPlanner
{
    // Owned by one companion. Never changes the user's queue, recipes or occupied ports.
    internal sealed class CompanionSupport
    {
        internal PhaseAState Phase;
        internal bool TargetFeed(Player player,FactorySurvey.InputTrace trace)
        {
            return PaidFeed(player,trace.Request,trace.Root,trace.Color);
        }

        internal bool PaidFeed(Player player,Request target,int root,int color)
        {
            if(player==null || player.factory==null || target==null) return false;
            var f=player.factory;
            if (!Enabled || Phase==null || !Phase.Local(f) || !CanInterrupt || !CanPrioritizeDelivery ||
                !target.Matches(f) || FactoryStock.Generation(f,target.Entity)==0 ||
                Cooling(target.Key,GameMain.gameTick) || Cooling((long)target.Entity<<32,GameMain.gameTick) ||
                InterruptForFeed==null || PlayerStock.SharedHome(f) && !TurnAvailable(GameMain.gameTick,false)) return false;
            target.Generation=FactoryStock.Generation(f,target.Entity);
            target.Root=root;
            target.Color=color;
            target.Topic=Phase.Topic; target.Level=Phase.Level;
            AutoBuilder proposal=null;
            try
            {
                proposal=Plan(player,target);
                if (proposal==null || !InterruptForFeed(proposal) || !Phase.Claim())
                {
                    if (proposal!=null) proposal.Dispose();
                    receivingArm=null;
                    return false;
                }
            }
            catch (ProductionSiteUnavailable) { receivingArm=null; return false; }
            active=target;
            build=proposal;
            build.Phase=Phase;
            build.SupportRequest=target;
            retry[target.Key]=GameMain.gameTick+3600;
            Status=build.Status;
            Event="feed-accepted"; EventItem=target.Item;
            BeginErrand(target,GameMain.gameTick,Event);
            return true;
        }

        internal bool Enabled;
        internal string Status;
        internal string Note;
        internal string Event;
        internal int EventItem;
        // One transfer across the native bag and production lab.
        // A carried stack may predate this trip, so pickup and delivery are separate.
        internal sealed class MatrixTransfer
        {
            internal string Source="bag";
            internal int Origin, Collected, Destination, Delivered;
            internal int BagBefore, BagAfter, LabBefore, LabAfter;
        }
        internal MatrixTransfer MatrixReceipt;
        internal Func<AutoBuilder,bool> InterruptForFeed;
        internal Func<long,bool> FinishingStudy;
        internal bool CanInterrupt;
        private long sampleAt, planAt;
        private const int TenMinutes=36000, Hour=216000;
        private long errandStart=-1, quoteStart=-1, lastErrand=-1, drySince;

        private static PlanetaryFreight.BlockWorks Rows()
        {
            var industry=RemoteIndustry.Current;
            return industry==null ? null : industry.LocalRoutes.Blocks;
        }

        private bool TurnAvailable(long tick,bool personal)
        {
            var rows=Rows();
            if(rows!=null && (rows.Running || rows.Walking)) return false;
            // Before there are rows, the companion's own research feeds still need to bootstrap.
            return lastErrand<0 || tick<lastErrand || tick-lastErrand>=TenMinutes ||
                (rows==null ? !personal : rows.LastCompletedRow>lastErrand);
        }

        private void BeginErrand(Request target,long tick,string kind)
        {
            errandStart=quoteStart=tick;
            var rows=Rows();
            var worker=AutomationActor.Current;
            UnityEngine.Debug.Log("DSP Layout Planner site search: support start tick="+tick+" kind="+kind+
                " entity="+target.Entity+" item="+target.Item+" shared="+(worker!=null && PlayerStock.SharedHome(worker.factory))+
                " previous="+lastErrand+
                " row="+(rows==null ? 0 : rows.LastCompletedRow)+(target==visit ? " observed="+(tick-drySince) : ""));
        }

        private void EndErrand(long tick,string result)
        {
            if(errandStart<0) return;
            lastErrand=tick;
            UnityEngine.Debug.Log("DSP Layout Planner site search: support end tick="+tick+" result="+result+
                " ticks="+(tick-errandStart));
            errandStart=quoteStart=-1;
        }

        private void DeferMachine(Request target,long tick,string cause)
        {
            retry[(long)target.Entity<<32]=tick+Hour;
            retry[target.Key]=tick+Hour;
            UnityEngine.Debug.Log("DSP Layout Planner site search: support deferred entity="+target.Entity+
                " item="+target.Item+" cause="+cause+" until="+(tick+Hour));
        }
        private const int SampleTicks = 300, MaterialSamples = 5;
        private long newInlet, firstDeliveryUntil;
        private int cursor = 1, labCursor = 1;
        private Request candidate, active;
        private PowerNetwork requestedGrid;
        // Keep the current builder (including any paid ghosts, walk and
        // recovery) under its original owner. The question follows that job.
        internal AutoBuilder ClaimGrid(PlanetFactory f,int grid)
        {
            HoldGrid(f.powerSystem.netPool[grid]);
            if(!WorkingGrid(f,grid)) return null;
            active.Network=grid;
            return build;
        }
        internal bool WorkingGrid(PlanetFactory f,int grid)
        {
            if(build==null || active==null || active.Item!=0) return false;
            var live=Companion.RequestNetwork(f,active.Entity,active.Position,false);
            return live!=null && live.id==grid;
        }
        internal void HoldGrid(PowerNetwork grid)
        {
            requestedGrid=grid;
            if(candidate!=null && candidate.Item==0 && candidate.Network==grid.id) Observe(null);
        }
        internal void ReleaseGrid() { requestedGrid=null; }
        internal bool FinishingGrid(AutoBuilder job) { return job==build; }
        internal void ContinueGrid(Player worker,long tick,int grid)
        {
            // AutoBuilder checks this same request before paying the next part.
            if(active.Network!=grid && WorkingGrid(worker.factory,grid)) active.Network=grid;
            Advance(worker,tick,false);
        }
        private int observations;
        private AutoBuilder build;
        private CourierRoute courier;
        private int blockedBelts;
        internal bool WantsCouriers { get { return Enabled && blockedBelts>=2; } }
        private BuildPreview receivingArm;
        private readonly List<Delivery> deliveries=new List<Delivery>();

        private sealed class Delivery
        {
            internal Request Target;
            internal int Entity,Carried,LastTime;
            internal long Until;
            internal bool Received;
        }

        // Construction is not delivery. Observe a real unload by the new arm
        // followed by a production step; do not stop other jobs while watching.
        private void VerifyDeliveries(PlanetFactory factory,long tick)
        {
            if (Phase!=null && Phase.Local(factory) && Phase.VerifyDeliveries(tick))
            { Event="feed-verified"; EventItem=Phase.Repaired; }
            for(int i=deliveries.Count-1;i>=0;i--)
            {
                var record=deliveries[i];
                var target=record.Target;
                var sys=factory.factorySystem;
                if(!target.Matches(factory) || record.Entity<=0 || record.Entity>=factory.entityCursor)
                {
                    deliveries.RemoveAt(i);
                    continue;
                }
                var link=factory.entityPool[record.Entity];
                var machine=sys.assemblerPool[factory.entityPool[target.Entity].assemblerId];
                bool connected=link.id==record.Entity && link.inserterId>0 && link.inserterId<sys.inserterCursor;
                if(connected)
                {
                    var arm=sys.inserterPool[link.inserterId];
                    connected=arm.entityId==record.Entity && arm.insertTarget==target.Entity && arm.filter==target.Item;
                    int carried=arm.itemId==target.Item ? arm.itemCount : 0;
                    if(connected && record.Carried>carried) record.Received=true;
                    record.Carried=carried;
                }
                bool resumed=record.Received && machine.time!=record.LastTime;
                record.LastTime=machine.time;
                if(!resumed && connected && tick<record.Until) continue;
                deliveries.RemoveAt(i);
                if(resumed) retry[target.Key]=tick+1800;
                else if(PlayerStock.SharedHome(factory)) DeferMachine(target,tick,"unconfirmed");
                else
                {
                    retry[target.Key]=tick+120;
                    UnityEngine.Debug.Log("DSP Layout Planner site search: support unconfirmed entity="+target.Entity+" retry=120");
                }
                Event=resumed ? "feed-resumed" : "feed-unconfirmed";
                EventItem=target.Item;
                Note=LayoutPlanner.ItemName(target.Item)+" 공급 · 설비 #"+target.Entity+
                    (resumed ? " 입고·생산 재개 확인" : " 미입고 · 공급 경로 재검토");
            }
        }
        private ProductionChain upstream;
        // An upstream quotation may take many stages. Only yield between
        // operations, and never leave an issued build or loaded relay behind.
        internal bool CanSupplyStudy
        {
            get { return recovery==null && (upstream!=null ?
                upstream.CanPauseForDelivery && !upstream.HasCommittedConstruction :
                build!=null && build.CanPauseForDelivery && !build.HasCommittedConstruction); }
        }
        internal bool CanPrioritizeDelivery { get { return visit==null && build==null && upstream==null && recovery==null; } }
        private readonly Dictionary<int,long> expandAfter = new Dictionary<int,long>();
        private ConstructionRecovery recovery;
        private readonly Dictionary<long, long> retry = new Dictionary<long, long>();

        internal sealed class Request
        {
            internal long Generation;
            internal int Sweep;
            internal int Root,Color,Topic,Level;
            internal int Entity, Recipe, Item, Network, Lab;
            internal Vector3 Position;
            internal double Demand;
            internal long Key { get { return Item == 0 ? -Network : ((long)Entity << 32) | (uint)Item; } }

            internal bool Matches(PlanetFactory f)
            {
                if (f==null || f.entityPool==null || f.factorySystem==null || Entity < 1 || Entity >= f.entityCursor || Entity>=f.entityPool.Length) return false;
                var e = f.entityPool[Entity];
                if (Generation>0 && FactoryStock.Generation(f,Entity)!=Generation) return false;
                if (e.id != Entity || (e.pos - Position).sqrMagnitude > 0.01f) return false;
                if (Item == 0)
                {
                    var power = f.powerSystem;
                    if (e.powerConId <= 0 || e.powerConId >= power.consumerCursor) return false;
                    var pc = power.consumerPool[e.powerConId];
                    return pc.id == e.powerConId && pc.entityId == Entity && pc.networkId == Network;
                }
                var sys = f.factorySystem;
                if (Lab > 0)
                {
                    if (e.labId != Lab || Lab >= sys.labCursor || sys.labPool == null || Lab >= sys.labPool.Length) return false;
                    var lab = sys.labPool[Lab];
                    return lab.id == Lab && lab.entityId == Entity && !lab.researchMode && lab.recipeId == Recipe &&
                        lab.recipeExecuteData != null && lab.recipeExecuteData.requires != null &&
                        Array.IndexOf(lab.recipeExecuteData.requires,Item) >= 0;
                }
                if (e.assemblerId <= 0 || e.assemblerId >= sys.assemblerCursor || sys.assemblerPool==null ||
                    e.assemblerId>=sys.assemblerPool.Length || RemoteIndustry.BenchMachine(f,Entity)) return false;
                var m = sys.assemblerPool[e.assemblerId];
                return m.id == e.assemblerId && m.entityId == Entity && m.recipeId == Recipe &&
                    m.recipeExecuteData != null && m.recipeExecuteData.requires != null &&
                    Array.IndexOf(m.recipeExecuteData.requires, Item) >= 0;
            }

            internal bool FreePort(PlanetFactory f, int slot)
            {
                if (!Matches(f) || Item == 0) return false;
                var sockets = LDB.items.Select(f.entityPool[Entity].protoId).prefabDesc.slotPoses;
                if (sockets == null || slot < 0 || slot >= sockets.Length) return false;
                bool output; int other, port;
                f.ReadObjectConn(Entity, slot, out output, out other, out port);
                return other == 0;
            }

            internal int DryMiner;
            internal long MineGeneration;
            // Segmented paths and mixed junctions may lose their original
            // source ID. In that case qualify a new inlet by the signed,
            // stopped consumer itself. Do not change anything on its old belt.
            internal int StoppedArm;
            internal long ArmGeneration;
            internal bool Stopped(PlanetFactory f)
            {
                if (StoppedArm<=0 || ArmGeneration<=0 || Generation<=0 || !Matches(f) ||
                    FactoryStock.Generation(f,StoppedArm)!=ArmGeneration)
                    return false;
                var sys=f.factorySystem;
                var machine=sys.assemblerPool[f.entityPool[Entity].assemblerId];
                if (machine.replicating || machine.served==null || machine.served.Length!=1 || machine.served[0]!=0 ||
                    machine.produced==null || machine.produced.Any(v=>v!=0) ||
                    FactorySurvey.NetworkFraction(f.powerSystem,machine.pcId,Entity)<.9) return false;
                bool found=false;
                for (int a=1;a<sys.inserterCursor;a++)
                {
                    var arm=sys.inserterPool[a];
                    if (arm.id!=a || arm.insertTarget!=Entity) continue;
                    if (arm.entityId!=StoppedArm || arm.bidirectional || arm.itemCount!=0 ||
                        arm.filter!=Item || StudySurplus.PathId(f,arm.pickTarget)<=0) return false;
                    found=true;
                }
                return found;
            }
            internal bool Exhausted(PlanetFactory f)
            {
                if (StoppedArm>0) return Stopped(f);
                if (DryMiner<=0 || MineGeneration<=0 || FactoryStock.Generation(f,DryMiner)!=MineGeneration ||
                    !Matches(f)) return false;
                var sys=f.factorySystem;
                int k=f.entityPool[DryMiner].minerId;
                if (k<=0 || k>=sys.minerCursor) return false;
                var mine=sys.minerPool[k];
                if (mine.id!=k || mine.entityId!=DryMiner || mine.type!=EMinerType.Vein ||
                    mine.veinCount>0 && (mine.veins==null || mine.veinCount>mine.veins.Length)) return false;
                for (int i=0;i<mine.veinCount;i++)
                {
                    int vein=mine.veins[i];
                    if (vein>0 && vein<f.veinCursor && f.veinPool[vein].id==vein && f.veinPool[vein].amount>0)
                        return false;
                }
                int path=StudySurplus.PathId(f,mine.insertTarget);
                if (path<=0) return false;
                bool found=false;
                for (int i=1;i<sys.inserterCursor;i++)
                {
                    var arm=sys.inserterPool[i];
                    if (arm.id!=i || arm.insertTarget!=Entity || arm.filter!=Item && arm.filter!=0) continue;
                    if (arm.bidirectional || StudySurplus.PathId(f,arm.pickTarget)!=path ||
                        FactoryStock.Generation(f,arm.entityId)<=0) return false;
                    found=true;
                }
                return found;
            }
            internal bool StillNeeded(PlanetFactory f)
            {
                if (!Matches(f)) return false;
                if (Item == 0) return LowPower(f.powerSystem, Network) || Network>0 && Network<f.powerSystem.netCursor &&
                    SurfacePower.SharedBudget(f.powerSystem.netPool[Network])>0;
                if (DryMiner>0 || StoppedArm>0) return Exhausted(f);
                if (Lab > 0) return MissingMatrix(f,f.factorySystem.labPool[Lab]) == Item;
                var m = f.factorySystem.assemblerPool[f.entityPool[Entity].assemblerId];
                if (Generation>0 && Topic>0)
                {
                    int slot=Array.IndexOf(m.recipeExecuteData.requires,Item);
                    return GameMain.history.currentTech==Topic && GameMain.history.TechState(Topic).curLevel==Level &&
                        m.served!=null && slot>=0 && slot<m.served.Length && m.served[slot]<m.recipeExecuteData.requireCounts[slot] &&
                        !m.replicating && !m.produced.Any(n=>n>0) && FactorySurvey.NetworkFraction(f.powerSystem,m.pcId,Entity)>=.95;
                }
                return Missing(f, m) == Item;
            }
        }

        private static bool LowPower(PowerSystem power, int id)
        {
            if (id <= 0 || id >= power.netCursor) return false;
            var net = power.netPool[id];
            return net != null && net.id == id && net.energyRequired > 0 &&
                net.energyCapacity < net.energyRequired && net.consumerRatio < 0.95;
        }

        internal static int Missing(PlanetFactory f, AssemblerComponent m)
        {
            return MissingInput(f,m,0.95);
        }

        // Creating an extra line on a weak grid is more expensive than refilling
        // an existing feeder. A prepaid batch can run at the native working limit.
        internal static int MissingInput(PlanetFactory f, AssemblerComponent m, double minimumPower, int wanted=0)
        {
            var data = m.recipeExecuteData;
            if (m.id <= 0 || m.recipeId <= 0 || m.replicating || m.speed <= 0 || data == null ||
                data.timeSpend <= 0 || m.time >= data.timeSpend || m.served == null || data.requires == null ||
                data.requireCounts == null || m.served.Length < data.requires.Length ||
                data.requires.Length != data.requireCounts.Length || m.produced == null ||
                m.entityId <= 0 || m.entityId >= f.entityCursor || f.entityPool[m.entityId].id != m.entityId ||
                f.entityPool[m.entityId].assemblerId != m.id || RemoteIndustry.BenchMachine(f,m.entityId)) return 0;
            for (int i = 0; i < m.produced.Length; i++) if (m.produced[i] > 0) return 0;
            if (FactorySurvey.NetworkFraction(f.powerSystem, m.pcId, m.entityId,minimumPower) <= 0) return 0;
            for (int i = 0; i < data.requires.Length; i++)
                if ((wanted==0 || data.requires[i]==wanted) && m.served[i] < data.requireCounts[i]) return data.requires[i];
            return 0;
        }

        internal static int MissingMatrix(PlanetFactory f, LabComponent lab, int wanted=0)
        {
            var data = lab.recipeExecuteData;
            if (lab.id<=0 || lab.researchMode || lab.recipeId<=0 || lab.replicating || lab.speed<=0 ||
                data==null || data.timeSpend<=0 || lab.time>=data.timeSpend || data.products==null ||
                data.products.Length!=1 || Array.IndexOf(LabComponent.matrixIds,data.products[0])<0 ||
                lab.served==null || data.requires==null || data.requireCounts==null ||
                lab.served.Length<data.requires.Length || data.requires.Length!=data.requireCounts.Length ||
                lab.produced==null || lab.produced.Length!=1 || lab.produced[0]!=0 ||
                lab.entityId<=0 || lab.entityId>=f.entityCursor || f.entityPool[lab.entityId].id!=lab.entityId ||
                f.entityPool[lab.entityId].labId!=lab.id) return 0;
            // Only a registered refill asks for a specific slot. A general
            // support survey still needs one unambiguous missing ingredient.
            int missing=0;
            for(int i=0;i<data.requires.Length;i++)
            {
                if (data.requireCounts[i]<=0 || data.requires[i]<=0) return 0;
                if (lab.served[i]>=data.requireCounts[i] || wanted!=0 && data.requires[i]!=wanted) continue;
                if (missing!=0) return 0;
                missing=data.requires[i];
            }
            // An owned r18 relay can serve a brownout. This credits no
            // additional production or power to the factory.
            double minimum=wanted==1120 && lab.recipeId==18 && RemoteIndustry.Current!=null &&
                RemoteIndustry.Current.Scaling && GameMain.history.TechUnlocked(1126) ? .1 : .95;
            return missing>0 && FactorySurvey.NetworkFraction(f.powerSystem,lab.pcId,lab.entityId)>=minimum ? missing : 0;
        }

        internal static Request MatrixRequest(PlanetFactory f, LabComponent lab, bool building)
        {
            int item=MissingMatrix(f,lab);
            if (item==0) return null;
            var data=lab.recipeExecuteData;
            var target=new Request { Entity=lab.entityId, Recipe=lab.recipeId, Lab=lab.id, Item=item,
                Position=f.entityPool[lab.entityId].pos,
                Demand=3600.0*lab.speed*data.requireCounts[Array.IndexOf(data.requires,item)]/data.timeSpend };
            return OperatingLine(f,target,building) ? target : null;
        }

        private Request Scan(PlanetFactory f, long tick)
        {
            if(f==null || f.entityPool==null || f.factorySystem==null || f.powerSystem==null ||
                f.powerSystem.netPool==null || f.powerSystem.consumerPool==null || GameMain.history==null) return null;
            var power = f.powerSystem;
            for (int id = 1; id < power.netCursor && id<power.netPool.Length; id++)
            {
                if (power.netPool[id]==requestedGrid || Cooling(-id,tick) || !LowPower(power,id) && SurfacePower.SharedBudget(power.netPool[id])==0) continue;
                if(power.netPool[id].consumers==null) continue;
                foreach (var n in power.netPool[id].consumers)
                {
                    if (n <= 0 || n >= power.consumerCursor) continue;
                    var pc = power.consumerPool[n];
                    if (pc.id != n || pc.entityId <= 0 || pc.entityId >= f.entityCursor || pc.requiredEnergy <= 0) continue;
                    var target = new Request { Entity = pc.entityId, Network = id, Position = f.entityPool[pc.entityId].pos };
                    if (target.Matches(f)) return target;
                }
            }
            return ScanMachines(f,tick,false);
        }

        private Request ScanMachines(PlanetFactory f,long tick,bool visitsOnly)
        {
            bool shared=Phase!=null && Phase.Local(f);
            var owner=PlayerStock.SharedHome(f) ? RemoteIndustry.Current : null;
            var rows=owner==null ? null : owner.LocalRoutes.Blocks;
            if (!visitsOnly && candidate != null && candidate.Item > 0 && candidate.Sweep==0 && !Cooling(candidate.Key,tick) &&
                !Cooling((long)candidate.Entity<<32,tick) && candidate.StillNeeded(f) &&
                (rows==null || !rows.RowPart(f,candidate.Entity)) &&
                (!shared || !FactoryStock.Foreign(f,candidate.Entity))) return candidate;
            Request other=shared && candidate!=null && candidate.Sweep>0 && !Cooling((long)candidate.Entity<<32,tick) &&
                candidate.StillNeeded(f) &&
                FactoryStock.Foreign(f,candidate.Entity) ? candidate : null;
            var system = f.factorySystem;
            int labs=system.labPool==null ? 0 : Math.Min(system.labCursor,system.labPool.Length)-1;
            Request reserve=null;
            var active=GameMain.history.currentTech>0 ? LDB.techs.Select(GameMain.history.currentTech) : null;
            for (int i=0;i<Math.Min(64,labs);i++)
            {
                if (labCursor>labs) labCursor=1;
                var lab=system.labPool[labCursor++];
                if (lab.id!=labCursor-1) continue;
                if(shared && lab.entityId>0 && FactoryStock.Foreign(f,lab.entityId))
                {
                    int missing=MissingMatrix(f,lab);
                    if(other==null && missing>0 && !Cooling((long)lab.entityId<<32,tick))
                        other=new Request {Entity=lab.entityId,Lab=lab.id,Recipe=lab.recipeId,Item=missing,
                            Position=f.entityPool[lab.entityId].pos};
                    continue;
                }
                if(visitsOnly) continue;
                var target=MatrixRequest(f,lab,true);
                if (target==null || Cooling(target.Key,tick) || Cooling((long)target.Entity<<32,tick)) continue;
                if(rows!=null && rows.RowPart(f,target.Entity))
                {
                    retry[target.Key]=tick+7200;
                    if(skippedRows.Add(target.Item))
                        UnityEngine.Debug.Log("DSP Layout Planner site search: support skipped item="+target.Item+" cause=row");
                    continue;
                }
                if (active!=null && active.Items!=null && Array.IndexOf(active.Items,lab.recipeExecuteData.products[0])>=0)
                    return target;
                if (reserve==null) reserve=target;
            }
            if (reserve!=null) return reserve;
            // Rotate through large factories without revisiting every machine each frame.
            int limit = system.assemblerPool==null ? 0 : Math.Min(256, Math.Min(system.assemblerCursor,system.assemblerPool.Length) - 1);
            for (int i = 0; i < limit; i++)
            {
                if (cursor >= system.assemblerCursor || cursor>=system.assemblerPool.Length) cursor = 1;
                var machine = system.assemblerPool[cursor++];
                if (machine.id != cursor - 1) continue;
                int item = Missing(f, machine);
                if (item <= 0) continue;
                var target = new Request { Entity = machine.entityId, Recipe = machine.recipeId,
                    Item = item, Position = f.entityPool[machine.entityId].pos };
                if(shared && FactoryStock.Foreign(f,target.Entity))
                {
                    if(other==null && !Cooling((long)target.Entity<<32,tick)) other=target;
                    continue;
                }
                if (visitsOnly || Cooling(target.Key, tick) || Cooling((long)target.Entity<<32,tick) || !OperatingLine(f, target)) continue;
                if(rows!=null && rows.RowPart(f,target.Entity))
                {
                    retry[target.Key]=tick+7200;
                    if(skippedRows.Add(target.Item))
                        UnityEngine.Debug.Log("DSP Layout Planner site search: support skipped item="+target.Item+" cause=row");
                    continue;
                }
                var data = machine.recipeExecuteData;
                target.Demand = 3600.0 * machine.speed * data.requireCounts[Array.IndexOf(data.requires,item)] / data.timeSpend;
                return target;
            }
            // Before accepting a player visit, finish one pass over
            // both pools in the usual bounded slices.
            if(other!=null) other.Sweep=Math.Max((labs+63)/64,(system.assemblerCursor+254)/256);
            return other;
        }

        private static bool OperatingLine(PlanetFactory f, Request target, bool building=true)
        {
            var e = f.entityPool[target.Entity];
            var slots = LDB.items.Select(e.protoId).prefabDesc.slotPoses;
            bool free = false, inlet = false, outlet = false;
            for (int i = 0; slots != null && i < slots.Length; i++)
            {
                bool output; int other, port;
                f.ReadObjectConn(e.id, i, out output, out other, out port);
                if (other == 0) { free = true; continue; }
                if (other < 0 || other >= f.entityCursor) continue;
                var link = f.entityPool[other];
                if (link.id != other || link.inserterId <= 0 || link.inserterId >= f.factorySystem.inserterCursor) continue;
                var arm = f.factorySystem.inserterPool[link.inserterId];
                if (arm.id != link.inserterId || arm.entityId != other) continue;
                if (arm.pickTarget == e.id) outlet = true;
                // A mis-filtered or absent arm for this ingredient is itself a
                // reason to add an inlet. Preserve the other existing arms.
                if (arm.insertTarget == e.id && (target.Lab==0 || arm.filter == 0 || arm.filter == target.Item)) inlet = true;
            }
            return inlet && outlet && (!building || free ||
                GameMain.history.ItemUnlocked(DepotCourier.Distributor) && CourierRoute.Receiver(f,target)>0);
        }

        private bool Cooling(long key, long tick)
        {
            long until;
            return retry.TryGetValue(key, out until) && tick < until;
        }

        internal bool CheckingInlet(PlanetFactory f, Request target, long tick, long since)
        {
            if (!Enabled || target.Lab <= 0) return false;
            // Give a just-built belt time to move its first cargo. A failed
            // quote releases the manual rescue immediately. With another job
            // in progress, allow one complete survey and one scheduling slot.
            if (target.Key == newInlet && tick < firstDeliveryUntil) return true;
            return !Cooling(target.Key,tick) && tick >= since && tick - since < (MaterialSamples + 1) * SampleTicks &&
                OperatingLine(f,target);
        }

        private bool SuppliesWaitingBatch(PlanetFactory f, int item)
        {
            if (item == 0) return true;
            if (candidate.Lab <= 0 || !candidate.Matches(f)) return false;
            var products = f.factorySystem.labPool[candidate.Lab].recipeExecuteData.products;
            return products != null && products.Length == 1 && products[0] == item;
        }

        internal bool Observe(Request next)
        {
            observations = next == null ? 0 : candidate != null && candidate.Key == next.Key &&
                candidate.Recipe == next.Recipe && candidate.Lab == next.Lab && (candidate.Sweep>0)==(next.Sweep>0) &&
                (next.Item == 0 || (next.Position - candidate.Position).sqrMagnitude < 0.01f)
                ? observations + 1 : 1;
            if(observations==1) drySince=GameMain.gameTick;
            candidate = next;
            return next != null && observations >= (next.Item == 0 ? 3 : Math.Max(MaterialSamples,next.Sweep));
        }

        private Request visit;
        private SurfaceWalk visitWalk;
        private MallStock.Box visitBox;
        private long visitUntil,watchAt;
        private readonly List<Delivery> helped=new List<Delivery>();
        internal bool Visiting { get { return visit!=null; } }

        internal void CheckVisits(PlanetFactory f,long tick)
        {
            // Bounded observation only. No quote, stock reservation or walk while the row owns the body.
            if(Enabled && tick>=watchAt && Phase!=null && f!=null && f.entityPool!=null &&
                f.factorySystem!=null && f.powerSystem!=null && GameMain.history!=null)
            {
                watchAt=tick+SampleTicks;
                var rows=Rows();
                if(rows!=null && (rows.Running || build!=null || upstream!=null) && Phase.Local(f) && PlayerStock.SharedHome(f) &&
                    (candidate==null || candidate.Sweep>0))
                    Observe(ScanMachines(f,tick,true));
            }
            for(int i=helped.Count-1;i>=0;i--)
            {
                var receipt=helped[i];
                var r=receipt.Target;
                if(tick>receipt.Until || !r.Matches(f) || !FactoryStock.Foreign(f,r.Entity) ||
                    f.entityPool[r.Entity].protoId!=receipt.Entity) { helped.RemoveAt(i); continue; }
                var sys=f.factorySystem;
                if(r.Lab>0 ? sys.labPool[r.Lab].replicating :
                    sys.assemblerPool[f.entityPool[r.Entity].assemblerId].replicating)
                {
                    retry[(long)r.Entity<<32]=receipt.Until;
                    CompanionNews.Tell("coop.fixed",r.Item,0,receipt.Entity);
                    helped.RemoveAt(i);
                }
            }
        }

        private static int Spare(Player worker,int item,bool pickup=false)
        {
            var industry=RemoteIndustry.Current;
            var blocks=industry==null ? null : industry.LocalRoutes.Blocks;
            long keep=FactoryStock.InstallationNeeds(worker.factory).Due(item);
            if(blocks!=null) keep=Math.Max(keep,blocks.Target(item));
            int carried=RemoteIndustry.Spendable(worker,item);
            long total=carried;
            var stores=worker.factory.factoryStorage;
            if((pickup || keep>0) && stores!=null && stores.storagePool!=null)
                total+=MallStock.CollectableCount(worker.factory,item);
            return (int)Math.Max(0L,Math.Min(pickup ? int.MaxValue : carried,total-keep));
        }

        private bool EndVisit()
        {
            if(visit!=null)
            {
                long tick=GameMain.gameTick;
                bool delivered=helped.Any(d=>d.Target==visit);
                // Only an observed production step shortens this to the normal ten minutes.
                if(Phase==null || !PlayerStock.SharedHome(Phase.Factory)) retry[(long)visit.Entity<<32]=tick+TenMinutes;
                else if(delivered) retry[(long)visit.Entity<<32]=tick+Hour;
                else DeferMachine(visit,tick,"visit");
                EndErrand(tick,delivered ? "delivered" : "visit-failed");
            }
            if(visitWalk!=null) visitWalk.Dispose();
            visitWalk=null; visit=null; visitBox=null;
            return false;
        }

        private bool HandDelivery(Player worker,long tick)
        {
            var f=worker.factory;
            try
            {
                if(!Enabled || Phase==null || f==null || !Phase.Local(f) || tick>visitUntil ||
                    !visit.StillNeeded(f) || !FactoryStock.Foreign(f,visit.Entity)) return EndVisit();
                int item=visit.Item;
                Status=LayoutPlanner.ItemName(item)+" 부족 · 설비에 직접 가져가는 중";
                if(SurfaceWalk.Pending(ref visitWalk,tick)) return true;
                // Even a fully sprayed parcel must fit the native byte for inc.
                int limit=Math.Min(Math.Min(25,LDB.items.Select(item).StackSize),AutoBuilder.ManualRoom(f,visit.Entity,item));
                if(limit<=0) return EndVisit();
                if(visitBox!=null)
                {
                    if(f.factoryStorage==null || f.factoryStorage.storagePool==null || visitBox.Find(f)==null) return EndVisit();
                    int allowed=Math.Min(limit,Spare(worker,item,true));
                    if(allowed<=0 || MallStock.Take(worker,visitBox,allowed)<=0) return EndVisit();
                    UnityEngine.Debug.Log("DSP Layout Planner site search: support pickup entity="+visit.Entity+
                        " box="+visitBox.Entity+" ticks="+(tick-errandStart));
                    visitBox=null;
                }
                int available=Spare(worker,item);
                if(available<=0) return EndVisit();
                if((worker.position-visit.Position).sqrMagnitude>64f)
                {
                    visitWalk=SurfaceWalk.BeginApproach(worker,visit.Position,5,8);
                    return true;
                }
                AutoBuilder.CargoReceipt cargo;
                int moved=AutoBuilder.PayMachine(worker,visit.Entity,item,available,limit,out cargo);
                if(moved>0 && cargo.Balanced)
                {
                    helped.Add(new Delivery {Target=visit,Entity=f.entityPool[visit.Entity].protoId,Until=tick+TenMinutes});
                    UnityEngine.Debug.Log("DSP Layout Planner site search: support delivered entity="+visit.Entity+
                        " item="+item+" count="+moved+" ticks="+(tick-errandStart));
                    FactoryStock.Changed(f);
                    Status=LayoutPlanner.ItemName(item)+" 전달 완료 · 가동 확인 중";
                }
                EndVisit();
                return moved>0;
            }
            catch(InvalidOperationException) { return EndVisit(); }
        }

        private readonly Queue<long> visits=new Queue<long>();
        // Only a parcel already in the bag that covers the entire next cycle
        // can justify skipping the gap between errands.
        private bool CanRestart(Player worker,long tick)
        {
            if(tick-drySince<=TenMinutes) return false;
            var f=worker.factory;
            var sys=f.factorySystem;
            var unit=f.entityPool[candidate.Entity];
            var data=candidate.Lab>0 ? sys.labPool[candidate.Lab].recipeExecuteData : sys.assemblerPool[unit.assemblerId].recipeExecuteData;
            var served=candidate.Lab>0 ? sys.labPool[candidate.Lab].served : sys.assemblerPool[unit.assemblerId].served;
            int needed=0;
            for(int i=0;i<data.requires.Length;i++)
            {
                int lack=data.requireCounts[i]-served[i];
                if(lack<=0) continue;
                if(data.requires[i]!=candidate.Item) return false;
                needed+=lack;
            }
            return needed>0 && needed<=Math.Min(25,LDB.items.Select(candidate.Item).StackSize) && Spare(worker,candidate.Item)>=needed;
        }
        private bool StartVisit(Player worker,long tick)
        {
            while(visits.Count>0 && (tick<visits.Peek() || tick-visits.Peek()>=Hour)) visits.Dequeue();
            if(visits.Count>=6)
            {
                retry[(long)candidate.Entity<<32]=visits.Peek()+Hour;
                Observe(null); Note=null;
                return false;
            }
            if(!candidate.StillNeeded(worker.factory) || !FactoryStock.Foreign(worker.factory,candidate.Entity) ||
                Cooling((long)candidate.Entity<<32,tick)) return false;
            var rows=Rows();
            if(rows!=null && (rows.Running || rows.Walking)) return false;
            bool urgent=PlayerStock.SharedHome(worker.factory) && !TurnAvailable(tick,true);
            if(urgent && !CanRestart(worker,tick)) return false;
            visit=candidate;
            Observe(null);
            Note=null;
            visitUntil=tick+7200;
            var f=worker.factory;
            if(Spare(worker,visit.Item)==0)
            {
                if(f.factoryStorage==null || f.factoryStorage.storagePool==null || Spare(worker,visit.Item,true)<=0) return EndVisit();
                visitBox=MallStock.StudySources(f,visit.Item).FirstOrDefault(b=>b.Find(f)!=null);
                if(visitBox==null || !GroundNews.Live(f,visitBox.Entity)) return EndVisit();
            }
            visits.Enqueue(tick);
            BeginErrand(visit,tick,urgent ? "urgent-visit" : "visit");
            if(visitBox!=null)
            {
                var p=f.entityPool[visitBox.Entity].pos;
                if((worker.position-p).sqrMagnitude>64f) visitWalk=SurfaceWalk.BeginApproach(worker,p,5,8);
            }
            return HandDelivery(worker,tick);
        }

        private readonly List<KeyValuePair<Vector3,long>> joins=new List<KeyValuePair<Vector3,long>>();
        private bool joining;
        private Vector3 joinAt;
        private AutoBuilder Plan(Player worker, Request target)
        {
            joining=false;
            var f = worker.factory;
            var planet = worker.planetData;
            var known = FactoryStock.In(f);
            var power = new SurfacePower(planet, GameMain.history) { Phase=Phase };
            float reach = worker.mecha.buildArea - 2;
            Vector3 stand;
            if (target.Item == 0)
            {
                if(PlayerStock.SharedHome(f))
                {
                    long now=GameMain.gameTick;
                    Vector3 centre;
                    var line=power.Join(target.Network,out centre);
                    float away;
                    if(line!=null)
                    {
                        // Poles that were taken away again stay away for an hour.
                        joins.RemoveAll(j=>now<j.Value || now-j.Value>=216000);
                        if(joins.Any(j=>(j.Key-centre).sqrMagnitude<900f))
                        {
                            UnityEngine.Debug.Log("DSP Layout Planner site search: grid join rests grid="+target.Network);
                            return null;
                        }
                        if(SurfaceGround.TryApproach(planet,worker.position,centre,6,out stand,out away))
                        {
                            joinAt=centre;
                            joining=true;
                            return new AutoBuilder(line,stand,"전력망 연결",known,1);
                        }
                    }
                    // A dozen turbines cannot carry a district of a grown factory.
                    var turbine=LDB.items.Select(2203);
                    long unit=turbine==null || turbine.prefabDesc==null ? 0 : (long)(planet.windStrength*(float)turbine.prefabDesc.genEnergyPerTick);
                    var net=f.powerSystem.netPool[target.Network];
                    if(PlayerStock.Grown(f) && net.energyRequired-net.energyCapacity>PlanetPowerSites.MaxAdditions*unit) return null;
                }
                var repair = SurfacePower.SharedBudget(f.powerSystem.netPool[target.Network])>0 ? null :
                    ThermalRetrofit.Reconnect(worker, known, target.Network);
                if (repair != null) return repair;
                float distance;
                if (!SurfaceGround.TryApproach(planet, worker.position, target.Position, 6, out stand, out distance)) return null;
                var additions = power.PlanRepair(target.Entity, stand, reach);
                if (additions == null || additions.Length == 0) return null;
                return new AutoBuilder(additions,stand,"전력망 " + target.Network + " 공급 확충",known,1);
            }
            if (!OperatingLine(f,target)) return null;
            var entity = f.entityPool[target.Entity];
            var proto = LDB.items.Select(entity.protoId);
            var footprint = new BuildPreview { item = proto, desc = proto.prefabDesc, lpos = entity.pos, lrot = entity.rot,
                lpos2 = entity.pos, lrot2 = entity.rot, parameters = new int[0] };
            var supply = new SurfaceSupply(planet,GameMain.history,known);
            supply.ScaleRepair=target.Generation>0 && RemoteIndustry.Current!=null &&
                RemoteIndustry.Current.ScalingSupply && FactoryStock.MatrixPart(f,target.Entity) &&
                DysonResearch.RepairInput(target.Recipe)==target.Item;
            BuildPreview[] poles = null;
            SurfaceOutlet source;
            long exportGeneration=0;
            Func<BuildPreview[],Vector3,bool> powered = (parts, point) => {
                exportGeneration=0;
                if (target.Generation>0)
                {
                    // ResearchBelt returns a null outlet for a storage export.
                    // Reject just this candidate if the paid source is unavailable.
                    var export=parts.FirstOrDefault(b=>b.desc.isInserter && b.inputObjId>0 &&
                        b.filterId==target.Item && b.output!=null && b.output.desc.isBelt);
                    if (export!=null)
                    {
                        exportGeneration=FactoryStock.Generation(f,export.inputObjId);
                        if (exportGeneration==0 || MatrixBuffers.Reserved(f,export.inputObjId) ||
                            FactoryStock.BoxRate(f,export.inputObjId)<=0) return false;
                    }
                    else if (parts.Any(b=>b.desc.isBelt && b.inputObjId>0 &&
                        FactoryStock.Generation(f,b.inputObjId)==0)) return false;
                }
                long load; int cost;
                poles = power.Plan(parts,entity.pos,point,reach,out load,out cost);
                return poles != null && power.MeetsMargin(new FactoryPowerSite{Production=parts},poles);
            };
            var partsToBuild = supply.ResearchBelt(footprint, entity.id, slot => target.FreePort(f,slot),
                target.Item, target.Demand, new List<BuildPreview>(), false, out stand, out source, powered, true);
            if (target.Generation>0 && partsToBuild!=null &&
                (source==null ? exportGeneration==0 : FactoryStock.Generation(f,source.EntityId)==0)) return null;
            if (partsToBuild == null)
                partsToBuild = supply.PlanOreInlet(footprint,target,reach,powered,out stand);
            if (partsToBuild == null) return null;
            receivingArm=partsToBuild.FirstOrDefault(p=>p.desc.isInserter && p.outputObjId==target.Entity &&
                p.filterId==target.Item);
            if(receivingArm==null) return null;
            if (supply.ScaleRepair)
                UnityEngine.Debug.Log("DSP Layout Planner site search: paid inlet bid tick="+GameMain.gameTick+
                    " destination="+target.Entity+" item="+target.Item+" sorter="+receivingArm.item.ID+
                    " span="+receivingArm.parameters[0]+" requested="+target.Demand);
            return new AutoBuilder(poles.Concat(partsToBuild).ToArray(),stand,
                LayoutPlanner.ItemName(target.Item) + " 추가 공급 → " + proto.name + " #" + entity.id,known,1,
                beltSource:source,stockItem:target.Item) { SupportExportGeneration=exportGeneration };
        }

        private long nextChemistry;
        private int acidPlants;
        private static int AcidPlants(FactorySystem system)
        {
            int count=0;
            for(int i=1;i<system.assemblerCursor;i++)
                if(system.assemblerPool[i].id==i && system.assemblerPool[i].recipeId==24) count++;
            return count;
        }

        private readonly HashSet<int> skippedRows=new HashSet<int>();
        private bool personSupplies;
        private long nextStationNote;
        private bool StartUpstream(Player player,long tick)
        {
            long next;
            if (active.Item <= 0 || expandAfter.TryGetValue(active.Item,out next) && tick < next ||
                !OperatingLine(player.factory,active) || !active.StillNeeded(player.factory)) return false;
            if(FinishingStudy!=null && FinishingStudy(tick)) return false;
            var site=player.factory;
            if(PlayerStock.IdleSource(site,active.Item) || PlayerStock.Active(site) &&
                (PlayerStock.Offered(site,active.Item) || PlayerStock.Delivered(site,active.Item)>0 ||
                PlayerStock.Stands(site,active.Item,0)))
            {
                personSupplies=true;
                retry[active.Key]=expandAfter[active.Item]=tick+7200;
                UnityEngine.Debug.Log("DSP Layout Planner site search: support skipped item="+active.Item+" cause=person");
                return false;
            }
            var item = LDB.items.Select(active.Item);
            var recipe = item == null ? null : item.maincraft;
            if (recipe == null || item.IsFluid || !GameMain.history.RecipeUnlocked(recipe.ID) ||
                !LayoutPlanner.HasMaterialStreams(recipe) || recipe.ID == active.Recipe) return false;
            // A whole chain for a line that only makes stock took up to fifty minutes from the first station.
            var industry=RemoteIndustry.Current;
            var made=LDB.recipes.Select(active.Recipe);
            if(industry!=null && industry.Scaling && industry.Campaign.Controller!=null &&
                industry.Campaign.Controller.StationFirst() && !FactoryStock.MatrixPart(site,active.Entity) &&
                !industry.Campaign.Controller.BenchLacks(active.Item) &&
                !(made!=null && made.Results!=null && made.Results.Any(industry.Campaign.Controller.BenchLacks)))
            {
                expandAfter[active.Item]=tick+7200;
                if(tick>=nextStationNote)
                {
                    nextStationNote=tick+18000;
                    UnityEngine.Debug.Log("DSP Layout Planner site search: support waits for station tick="+tick+
                        " item="+active.Item+" recipe="+active.Recipe+" entity="+active.Entity);
                }
                return false;
            }
            var supplies = FactoryStock.In(player.factory);
            if ((active.Item==1115 || active.Item==1117) && MatrixBuffers.PlasticReady(player)) return false;
            if (supplies.Any(o=>o.ItemId==active.Item && o.SelfFed &&
                    o.FreeRate(FactoryStock.PickupLoad(player.factory,o.EntityId))>0) ||
                MallStock.Supplied(player.factory).Any(b=>b.Item==active.Item && b.Exports==0)) return false;
            // Several different downstream shortages can select the same
            // three-inlet acid survey. Give registered buffers time to draw
            // from existing acid plants before retrying the entire tree.
            if (Phase!=null && Phase.Local(player.factory) &&
                (active.Item==1402 || active.Item==1124 || active.Item==1123) &&
                (tick<nextChemistry && AcidPlants(player.factory.factorySystem)==acidPlants ||
                 MatrixBuffers.AcidNeedsWater(player))) return false;
            // Build only if there is an unlocked, local, continuous production path.
            double rate = Math.Max(1, active.Demand);
            expandAfter[active.Item] = tick + 7200;
            for(int attempt=0;attempt<3;attempt++)
            {
                try
                {
                    upstream = new ProductionChain(Phase,recipe,active.Item,rate,supplies,
                        (long)Math.Ceiling(rate*10),new HashSet<int>{active.Item},true,true);
                    upstream.FeedDestination = active.Position;
                    Event = "upstream-start";
                    Status = "지원 · " + item.name + " 자동 생산망 확충 중";
                    Note = null;
                    return true;
                }
                catch (ProductionSiteUnavailable)
                {
                    if(rate<=1) break;
                    rate = Math.Max(1,rate*0.5);
                }
            }
            return false;
        }

        private bool AdvanceUpstream(Player worker,long tick)
        {
            try
            {
                if (Phase!=null && Phase.Local(worker.factory)) upstream.Phase=Phase;
                upstream.Tick();
                Status = "지원 · " + upstream.Status;
                if(!upstream.Complete) return true;
                FactoryStock.Add(worker.factory,upstream.GetOutputs());
                FactoryStock.Changed(worker.factory);
                Event="upstream-built";
                UnityEngine.Debug.Log("DSP Layout Planner site search: support upstream registered entity="+active.Entity+
                    " item="+active.Item+" ticks="+(tick-errandStart));
                if(Enabled && active.StillNeeded(worker.factory))
                {
                    build=Plan(worker,active);
                    if(build!=null)
                    {
                        build.SupportRequest=active;
                        quoteStart=tick;
                        UnityEngine.Debug.Log("DSP Layout Planner site search: support closing feed entity="+active.Entity+
                            " quoteStart="+quoteStart);
                    }
                    else Event="feed-no-route";
                }
            }
            catch(InvalidOperationException error)
            {
                var failed=error as ProductionSiteUnavailable;
                if (failed!=null && failed.FailedRecipe==24)
                {
                    acidPlants=AcidPlants(worker.factory.factorySystem);
                    if (acidPlants>0) nextChemistry=tick+216000;
                }
                recovery=ConstructionRecovery.RetireProject(GameMain.data,upstream.CurrentWork);
                Event="upstream-deferred";
                Status="지원 보류 · " + error.Message;
            }
            upstream.Dispose();
            upstream=null;
            expandAfter[active.Item]=tick+36000;
            retry[active.Key]=tick+3600;
            if(build==null)
            {
                if(Event!="upstream-built" && PlayerStock.SharedHome(worker.factory)) DeferMachine(active,tick,Event);
                if(recovery==null) EndErrand(tick,Event);
                active=null;
            }
            return true;
        }

        // An own supply line or belt is under way. The person's visits do not count.
        internal bool Expanding { get { return visit==null && (upstream!=null || build!=null); } }

        // Only stop before commitment. An issued part or a loaded courier
        // must finish through its original builder and recovery path.
        internal bool ExpireQuote(long tick)
        {
            if(quoteStart<0 || tick-quoteStart<1800 || courier!=null || !CanSupplyStudy || Rows()==null) return false;
            var worker=AutomationActor.Current;
            if(worker==null || !PlayerStock.SharedHome(worker.factory) || upstream!=null && !upstream.IsUnpaidSurvey) return false;
            if(build!=null) { build.Dispose(); build=null; }
            if(upstream!=null) { upstream.Dispose(); upstream=null; }
            if(active.Item>0) DeferMachine(active,tick,"quote-timeout");
            else retry[active.Key]=tick+Hour;
            active=null; receivingArm=null;
            EndErrand(tick,"quote-timeout");
            return true;
        }

        internal bool Advance(Player worker, long tick, bool free, int waitingItem = 0)
        {
            if(worker==null || worker.factory==null || worker.package==null) return EndVisit();
            if(visit!=null) return HandDelivery(worker,tick);
            if(deliveries.Count>0 || Phase!=null && Phase.Verifying) VerifyDeliveries(worker.factory,tick);
            if (upstream != null) return AdvanceUpstream(worker,tick);
            if (recovery != null)
            {
                recovery.Tick();
                Status = recovery.Status;
                if (recovery.Complete) { recovery.Dispose(); recovery = null; EndErrand(tick,"recovered"); }
                return true;
            }
            var f = worker.factory;
            if (build == null)
            {
                if (!Enabled) { Observe(null); Note = null; return false; }
                if (tick < sampleAt) return false;
                sampleAt = tick + SampleTicks;
                if (retry.Count > 64)
                    foreach (long key in retry.Where(p => p.Value <= tick).Select(p => p.Key).ToArray()) retry.Remove(key);
                bool ready=Observe(Scan(f,tick));
                if(candidate!=null && (candidate.Lab==0 || candidate.Sweep>MaterialSamples) && candidate.Item>0) sampleAt=tick+60;
                if (!ready) { Note = null; return false; }
                Note = (candidate.Item == 0 ? "전력 부족" : LayoutPlanner.ItemName(candidate.Item) + " 부족 · 설비 #" + candidate.Entity)
                    + " 감지 · 작업 전환 대기";
                bool starving=candidate.Lab==0 && candidate.Item>0;
                bool urgent=starving && CanInterrupt && InterruptForFeed!=null;
                if(!free && !urgent || tick<planAt || !starving && !SuppliesWaitingBatch(f,waitingItem)) return false;
                if(candidate.Sweep>0 || candidate.Item>0 && FactoryStock.Foreign(f,candidate.Entity))
                {
                    if(!free || waitingItem!=0 || Phase==null || !Phase.Local(f)) return false;
                    try { return StartVisit(worker,tick); }
                    catch(InvalidOperationException) { return EndVisit(); }
                }
                if(PlayerStock.SharedHome(f) && !TurnAvailable(tick,true)) return false;
                active = candidate;
                if (Phase!=null && Phase.Local(f) && active.Item>0)
                {
                    active.Generation=FactoryStock.Generation(f,active.Entity);
                    if (active.Generation==0 || Phase.Traced.Contains(active.Key))
                    { Observe(null); active=null; return false; }
                }
                EventItem = active.Item;
                Observe(null);
                planAt = tick + 600;
                retry[active.Key] = tick + 3600;
                try
                {
                    build = Plan(worker, active);
                    if(build!=null && !free && !InterruptForFeed(build))
                    {
                        build.Dispose();
                        build=null;
                        receivingArm=null;
                        retry[active.Key]=tick+300;
                        Note=LayoutPlanner.ItemName(active.Item)+" 공급선 · 착공한 설비와 겹쳐 경로 재검토";
                        return false;
                    }
                    if(build==null && active.Item>0 && !LDB.items.Select(active.Item).IsFluid)
                    {
                        if(blockedBelts<2) blockedBelts++;
                        if(free)
                        {
                            courier=CourierRoute.Plan(worker,active);
                            if(courier!=null) build=courier.Next(null);
                        }
                    }
                    personSupplies=false;
                    if (build == null && free && StartUpstream(worker,tick))
                    { BeginErrand(active,tick,Event); return true; }
                    if(personSupplies) { if(PlayerStock.SharedHome(f)) DeferMachine(active,tick,"person"); return false; }
                }
                catch (InvalidOperationException) { build = null; courier=null; }
                if (build == null)
                {
                    if(starving && active.Item>0 && !LDB.items.Select(active.Item).IsFluid)
                        if (Phase!=null && Phase.Local(f)) Phase.Shortage(-active.Entity,active.Item,1);
                        else FactoryStock.InstallationNeeds(f).Record(active.Item,1);
                    Event = active.Item == 0 ? "power-no-site" : "feed-no-route";
                    if(active.Item>0 && free)
                    {
                        if(PlayerStock.SharedHome(f)) DeferMachine(active,tick,Event);
                        else UnityEngine.Debug.Log("DSP Layout Planner site search: support feed-no-route entity="+active.Entity+
                            " retry="+(retry[active.Key]-tick));
                    }
                    if (active.Item==0 && Phase!=null && SurfacePower.SharedBudget(f.powerSystem.netPool[active.Network])==0)
                        Phase.RequestPower(active.Entity,active.Network);
                    Note = "안전하게 연결할 공급원이나 건설 부지가 없어 다음 점검 때 다시 시도합니다.";
                    return false;
                }
                if(active.Item==0) SurfacePower.SharedBudget(f.powerSystem.netPool[active.Network],true);
                if(courier==null) build.SupportRequest = active;
                Event = courier!=null ? "courier-start" : active.Item == 0 ? "power-start" : "feed-start";
                BeginErrand(active,tick,Event);
                Note = null;
            }
            try
            {
                if (Phase!=null && Phase.Local(f)) build.Phase=Phase;
                build.Tick();
                Status = "지원 · " + build.Status;
                if (!build.Complete) return true;
                if(courier!=null)
                {
                    var job=courier.Next(build);
                    if(job!=null)
                    {
                        build.Dispose();
                        build=job;
                        Status="지원 · "+LayoutPlanner.ItemName(active.Item)+" 배송망 연결 중";
                        return true;
                    }
                    if(!courier.Connected) throw new ProductionSiteUnavailable("배송망을 다시 확인합니다.");
                }
                Event = active.Item == 0 ? "power-built" : "feed-built";
                if(active.Item==0 && joining)
                {
                    joins.Add(new KeyValuePair<Vector3,long>(joinAt,tick));
                    CompanionNews.Tell("coop.link");
                }
                if (active.Lab > 0)
                {
                    newInlet = active.Key;
                    firstDeliveryUntil = tick + 1800;
                }
                else if(active.Item>0 && (receivingArm!=null || courier!=null) && active.Matches(f))
                {
                    int id=courier!=null ? courier.DeliveryArm : build.GetBuiltEntity(receivingArm);
                    var unit=f.factorySystem.assemblerPool[f.entityPool[active.Entity].assemblerId];
                    if (Phase!=null && Phase.Local(f))
                    {
                        Phase.Release(-active.Entity,active.Item);
                        if (active.Generation>0) Phase.BeginVerification(active,id);
                    }
                    deliveries.Add(new Delivery{Target=active,Entity=id,LastTime=unit.time,Until=tick+(courier!=null ? 14400 : 4800)});
                    Event="feed-connected";
                    Note=LayoutPlanner.ItemName(active.Item)+" 공급 · 설비 #"+active.Entity+" 입고 확인 중";
                }
                if(courier!=null)
                {
                    Event="courier-connected";
                    Note=LayoutPlanner.ItemName(active.Item)+" 물류 봇 "+courier.Count+"대 연결 · #"+active.Entity+" 입고 확인 중";
                }
                retry[active.Key] = tick + (active.Item == 0 ? 3600 : 36000);
                FactoryStock.Changed(f);
            }
            catch (InvalidOperationException error)
            {
                recovery = ConstructionRecovery.RetireProject(GameMain.data, build.ConstructionWork);
                // Ten minutes instead of the hour after poles that were built.
                if(active.Item==0 && joining) joins.Add(new KeyValuePair<Vector3,long>(joinAt,tick-180000));
                Event = active.Item == 0 ? "power-deferred" : "feed-deferred";
                UnityEngine.Debug.Log("DSP Layout Planner site search: support refused kind="+Event+" reason="+error.Message);
                Status = "지원 보류 · " + error.Message;
                retry[active.Key] = tick + 7200;
                if(active.Item>0 && PlayerStock.SharedHome(f)) DeferMachine(active,tick,Event);
            }
            if(recovery==null) EndErrand(tick,Event);
            build.Dispose();
            build = null;
            courier=null;
            active = null;
            receivingArm=null;
            planAt = tick + 120;
            return true;
        }

        internal void Reset()
        {
            Phase=null;
            courier=null;
            blockedBelts=0;
            if (upstream != null) upstream.Dispose();
            upstream = null;
            expandAfter.Clear();
            receivingArm=null;
            EndVisit(); helped.Clear();
            deliveries.Clear();
            CanInterrupt=false;
            InterruptForFeed=null;
            FinishingStudy=null;
            if (build != null) build.Dispose();
            if (recovery != null) recovery.Dispose();
            build = null; recovery = null; active = null; Note = null;
            Observe(null);
            sampleAt = planAt = newInlet = firstDeliveryUntil = drySince = watchAt = 0;
            lastErrand=errandStart=quoteStart=-1;
            cursor = labCursor = 1;
            retry.Clear();
        }
    }
}
