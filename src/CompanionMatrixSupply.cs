using System;
using System.Linq;
using UnityEngine;
using System.Collections.Generic;
using P = DspLayoutPlanner.PhaseADecisions;

namespace DspLayoutPlanner
{
    internal sealed partial class PhaseAState
    {
        private sealed class Refill
        {
            internal CompanionSupport.Request Target;
            internal long LinkGeneration,RootGeneration,LastTick,Until;
            internal bool Replicating;
            internal int Arm,Slot,Served,Carried,Timer,RootTimer,RootOutput,Receipts,Use,Output;
            internal P.Verification Proof;
        }
        // Tie downstream quotes to the controller which owns this campaign.
        internal DysonResearch Controller;
        internal bool CrystalBridge;
        private Refill verification;
        internal bool Verifying { get { return verification!=null; } }
        internal int Repaired,RepairedColor;
        internal void BeginVerification(CompanionSupport.Request target,int arm)
        {
            if (!Local(Factory) || target.Topic!=Topic || target.Level!=Level || !target.Matches(Factory) ||
                FactoryStock.Generation(Factory,target.Root)==0 || FactoryStock.Generation(Factory,arm)==0) return;
            var sys=Factory.factorySystem;
            var m=sys.assemblerPool[Factory.entityPool[target.Entity].assemblerId];
            var lab=sys.labPool[Factory.entityPool[target.Root].labId];
            var data=m.recipeExecuteData;
            int slot=Array.IndexOf(data.requires,target.Item);
            if (slot<0 || lab.researchMode || lab.recipeExecuteData==null || lab.recipeExecuteData.products.Length!=1 ||
                lab.recipeExecuteData.products[0]!=target.Color) return;
            verification=new Refill { Target=target,Slot=slot,Timer=m.time,RootTimer=lab.time,
                Replicating=m.replicating,Until=GameMain.gameTick+36000,
                RootOutput=lab.produced[0],Served=m.served[slot],Arm=arm,LinkGeneration=FactoryStock.Generation(Factory,arm),
                RootGeneration=FactoryStock.Generation(Factory,target.Root),
                Proof=new P.Verification(Hashes,data.requireCounts[slot],lab.recipeExecuteData.productCounts[0]) };
        }
        internal bool VerifyDeliveries(long tick)
        {
            var v=verification;
            if (v==null || v.LastTick==tick) return false;
            var t=v.Target;
            if (tick>=v.Until || Topic!=t.Topic || Level!=t.Level || !t.Matches(Factory) ||
                FactoryStock.Generation(Factory,v.Arm)!=v.LinkGeneration ||
                FactoryStock.Generation(Factory,t.Root)!=v.RootGeneration)
            { verification=null; return false; }
            var sys=Factory.factorySystem;
            var m=sys.assemblerPool[Factory.entityPool[t.Entity].assemblerId];
            var arm=sys.inserterPool[Factory.entityPool[v.Arm].inserterId];
            var lab=sys.labPool[Factory.entityPool[t.Root].labId];
            if (arm.insertTarget!=t.Entity || arm.filter!=t.Item || lab.researchMode ||
                lab.recipeExecuteData==null || lab.recipeExecuteData.products.Length!=1 ||
                lab.recipeExecuteData.products[0]!=t.Color || m.recipeExecuteData==null ||
                m.recipeExecuteData.requires.Length<=v.Slot || m.recipeExecuteData.requires[v.Slot]!=t.Item)
            { verification=null; return false; }
            int served=m.served[v.Slot], units=m.recipeExecuteData.requireCounts[v.Slot];
            int carried=arm.itemId==t.Item ? arm.itemCount : 0;
            int used=m.replicating && (m.time<v.Timer || !v.Replicating || v.Timer==0 && m.time>0) &&
                v.Served+v.Carried>=units && served<=v.Served+v.Carried-units ? units : 0;
            int accepted=Math.Min(Math.Min(v.Carried-carried,served+used-v.Served),Math.Max(0,units-v.Served));
            if (accepted>0)
            {
                v.Proof.Receipt(tick,accepted);
                v.Receipts+=accepted;
            }
            if (used>0 && v.Receipts>=(v.Use+1)*units) ++v.Use;
            v.Replicating=m.replicating;
            if (v.Use>0 && lab.time<v.RootTimer && lab.produced[0]>v.RootOutput)
                v.Output+=Math.Min(lab.produced[0]-v.RootOutput,lab.recipeExecuteData.productCounts[0]);
            v.LastTick=tick; v.Timer=m.time; v.Served=served; v.Carried=carried;
            v.RootOutput=lab.produced[0]; v.RootTimer=lab.time;
            if (!v.Proof.Restored(v.Use,v.Output,Hashes)) return false;
            Repaired=t.Item; RepairedColor=t.Color; BlockedInput=0;
            verification=null;
            return true;
        }

        private sealed class Minute
        {
            internal long Start,Receipts,Cycles,Use,Room,Dry,Power,Requested,Hashes;
        }
        private sealed class Flow
        {
            internal int Entity,Recipe,Color,Time,Produced,Served;
            internal bool Started,Replicating;
            internal long Tick,Hash,Generation,Made;
            internal readonly Queue<Minute> History=new Queue<Minute>();
            internal Minute Current;
            internal void Observe(long now,long hashes,LabComponent lab,double power)
            {
                Made=Tick+1==now && Replicating && lab.time<Time && (lab.replicating || Produced<lab.produced[0])
                    ? lab.recipeExecuteData.productCounts[0] : 0;
                int served=0;
                foreach (int count in lab.served) served+=count;
                long dt=now-Tick;
                // A trip of the companion leaves some seconds out. They are
                // not counted, and what was measured before them stays.
                if (Tick==0 || dt<=0 || dt>3600 || hashes<Hash)
                { History.Clear(); Current=null; Started=false; }
                else if (Started && dt==1)
                {
                    if (Current==null) Current=new Minute { Start=Tick };
                    var m=Current;
                    // A completed recipe can leave the lab through a sorter in this same tick.
                    m.Cycles+=Made;
                    m.Receipts+=Math.Max(0,served-Served);
                    m.Use+=Math.Max(0,Served-served);
                    m.Hashes+=hashes-Hash;
                    m.Requested+=dt;
                    if (power>=.95) m.Power+=dt;
                    if (lab.produced[0]==0) m.Room+=dt;
                    if (!lab.replicating && lab.produced[0]==0 && power>=.95) m.Dry+=dt;
                    if (m.Requested>=3600)
                    {
                        if (History.Count==10) History.Dequeue();
                        History.Enqueue(m);
                        Current=null;
                    }
                }
                if (lab.replicating || served>0) Started=true;
                Replicating=lab.replicating;
                Tick=now; Time=lab.time; Produced=lab.produced[0]; Served=served; Hash=hashes;
            }
            internal bool Repair,Retired;
            internal void Review(Player worker,int topic)
            {
                var recent=History.Reverse().Take(2).ToArray();
                Repair=recent.Length==2 && recent.All(m=>m.Power<m.Requested*.95 ||
                    m.Dry>m.Requested*.2 || m.Room<m.Requested*.2 && m.Cycles==0);
                Retired=Repair && recent.All(m=>m.Cycles==0) && MatrixBuffers.SettledLot(worker,Entity,Color,topic);
            }
            internal double Rate(int minutes)
            {
                var window=History.Reverse().Take(minutes).ToArray();
                return window.Length==0 ? 0 : window.Sum(m=>m.Cycles)*3600.0/window.Sum(m=>m.Requested);
            }
        }
        private readonly Dictionary<int,Flow> flows=new Dictionary<int,Flow>();
        private readonly List<int> retiredFlows=new List<int>();
        private long nextFlowSurvey;
        internal readonly HashSet<int> Unpaid=new HashSet<int>();
        internal readonly HashSet<long> Traced=new HashSet<long>();
        private void ResetTrace()
        {
            verification=null; BlockedInput=Repaired=RepairedColor=0;
            if (continuous.Count==0) flows.Clear();
            else foreach (var flow in flows.Values) { flow.Current=null; flow.History.Clear(); }
            Unpaid.Clear(); Traced.Clear(); nextFlowSurvey=0;
        }
        private void ObserveFlows(long tick)
        {
            var sys=Factory.factorySystem;
            if (Unpaid.Count==0 && continuous.Count==0 || sys.labPool==null) return;
            // Discover paid labs once a second. Sample just those identities on intervening ticks.
            if (tick>=nextFlowSurvey)
            {
                nextFlowSurvey=tick+60;
                for (int i=1;i<sys.labCursor;i++)
                {
                    var lab=sys.labPool[i];
                    var data=lab.recipeExecuteData;
                    if (lab.id!=i || lab.researchMode || data==null || data.products==null || data.products.Length!=1 ||
                        !Watching(data.products[0]) || flows.ContainsKey(i)) continue;
                    long gen=FactoryStock.Generation(Factory,lab.entityId);
                    if (gen>0) flows[i]=new Flow { Entity=lab.entityId,Recipe=lab.recipeId,Color=data.products[0],Generation=gen };
                }
            }
            retiredFlows.Clear();
            foreach (var pair in flows)
            {
                int i=pair.Key;
                var flow=pair.Value;
                if (i>=sys.labCursor) { retiredFlows.Add(i); continue; }
                var lab=sys.labPool[i];
                if (!Watching(flow.Color) || lab.id!=i || lab.entityId!=flow.Entity || lab.recipeId!=flow.Recipe ||
                    lab.researchMode || lab.served==null || lab.produced==null || lab.produced.Length!=1 ||
                    lab.recipeExecuteData==null || FactoryStock.Generation(Factory,flow.Entity)!=flow.Generation)
                { retiredFlows.Add(i); continue; }
                flow.Observe(tick,Hashes,lab,FactorySurvey.NetworkFraction(Factory.powerSystem,lab.pcId,lab.entityId));
                if (flow.History.Count<2) flow.Repair=flow.Retired=false;
                else if (flow.Current==null || flow.Repair && tick%60==0) flow.Review(actor,Topic);
            }
            foreach (int id in retiredFlows) flows.Remove(id);
            if (continuous.Count>0) SampleColors(tick,sys);
        }
        // One set of counters per order. Production belongs to a paid floor,
        // arrivals to the receiving floors, and hashes to the tech only once.
        internal sealed class ColorMinute
        {
            internal long Made, Received, PaidPoints, Hashes, Requested, NoPower, Saturated;
        }
        internal sealed class ContinuousColor
        {
            internal double Target;
            internal long Tick, Topology, LastServed, LastHashes, Generation, FirstOutput;
            internal int Tech,Level,Refills;
            internal bool Consumed,Blocked;
            internal readonly Queue<ColorMinute> Recent=new Queue<ColorMinute>();
            internal ColorMinute Minute=new ColorMinute();
            internal double Measured(int minutes,Func<ColorMinute,long> read)
            {
                int count=Math.Min(minutes,Recent.Count);
                return count==0 ? 0 : Recent.Reverse().Take(count).Sum(read)/(double)count;
            }
            internal bool Cold
            {
                get
                {
                    if (Recent.Count<2) return false;
                    var two=Recent.Reverse().Take(2).ToArray();
                    return ResearchSupply.Cold(Target,two[0].Made,two[1].Made,two.Sum(m=>m.Requested),
                        two.Any(m=>m.Saturated>=m.Requested*.8));
                }
            }
            internal void Restart()
            {
                Recent.Clear(); Minute=new ColorMinute(); Refills=0; Consumed=false;
            }
        }
        private readonly Dictionary<int,ContinuousColor> continuous=new Dictionary<int,ContinuousColor>();
        internal bool TrackingRates { get { return continuous.Count!=0; } }
        private bool Watching(int item) { return Unpaid.Contains(item) || continuous.ContainsKey(item); }
        internal void ResetRates() { continuous.Clear(); }
        internal double RedShortfall()
        {
            ContinuousColor row;
            if(!continuous.TryGetValue(6002,out row) || row.Recent.Count<2 || row.Blocked || FlowBlocked(6002) ||
                row.Recent.Reverse().Take(2).Any(m=>m.Saturated>=m.Requested*.8 || m.NoPower>0)) return 0;
            double made=Math.Min(row.Measured(1,m=>m.Made),row.Measured(2,m=>m.Made));
            double target=GameMain.history.TechUnlocked(1605) ? (made>=24 ? 40 : 30) : 60;
            return made>0 ? Math.Max(0,target-made) : 0;
        }
        internal ContinuousColor WatchRate(int item,double target)
        {
            ContinuousColor row;
            if (!continuous.TryGetValue(item,out row)) continuous[item]=row=new ContinuousColor();
            if (row.Target!=target) { row.Restart(); row.Target=target; }
            return row;
        }
        internal void Receipt(int product)
        {
            ContinuousColor row;
            if (continuous.TryGetValue(product,out row))
            {
                row.FirstOutput=GameMain.gameTick;
                row.Restart(); row.Generation++;
            }
            nextFlowSurvey=0;
            FactoryStock.Changed(Factory);
        }
        internal void EndRate(int item) { continuous.Remove(item); }

        private void SampleColors(long tick,FactorySystem sys)
        {
            var tech=Topic>0 ? LDB.techs.Select(Topic) : null;
            foreach (var pair in continuous)
            {
                var row=pair.Value;
                int item=pair.Key, index=Array.IndexOf(LabComponent.matrixIds,item);
                long made=0,identity=17,served=0;
                bool working=false, room=false;
                foreach (var flow in flows.Values)
                {
                    if (flow.Color!=item) continue;
                    made+=flow.Made;
                    identity=unchecked(identity*31+flow.Generation);
                    var lab=sys.labPool[Factory.entityPool[flow.Entity].labId];
                    working|=FactorySurvey.NetworkFraction(Factory.powerSystem,lab.pcId,flow.Entity)>.95;
                    room|=lab.produced[0]==0;
                }
                for (int i=1;i<sys.labCursor;i++)
                {
                    var lab=sys.labPool[i];
                    if (lab.id!=i || !lab.researchMode || lab.matrixServed==null || index<0 ||
                        index>=lab.matrixServed.Length || lab.entityId<=0 || lab.entityId>=Factory.entityCursor ||
                        Factory.entityPool[lab.entityId].labId!=i) continue;
                    served+=lab.matrixServed[index];
                    identity=unchecked(identity*31+lab.entityId);
                }
                bool step=row.Tick+1==tick;
                bool intact=row.Tick>0 && tick>row.Tick && tick-row.Tick<=3600 && identity==row.Topology;
                bool same=row.Tech==Topic && row.Level==Level && Hashes>=row.LastHashes;
                if (!intact || !same || !working && !row.Blocked)
                {
                    if (row.Tick>0 && row.Topology!=identity) row.Generation++;
                    if (intact && same && !working) row.Blocked=true;
                    row.Restart();
                }
                if (made>0 && row.FirstOutput==0) row.FirstOutput=tick;
                if (step && intact && same && row.FirstOutput>0 && tick>row.FirstOutput)
                {
                    int k=tech!=null && tech.IsLabTech && tech.Items!=null ? Array.IndexOf(tech.Items,item) : -1;
                    long hashes=k<0 ? 0 : Hashes-row.LastHashes;
                    long points=k<0 ? 0 : hashes*tech.ItemPoints[k];
                    var m=row.Minute;
                    m.Made+=made; m.Hashes+=hashes; m.PaidPoints+=points;
                    long receipt=Math.Max(0,(served-row.LastServed+points)/3600);
                    m.Received+=receipt;
                    if (receipt>0 && row.Refills<int.MaxValue) row.Refills++;
                    if (points>0 && served<row.LastServed) row.Consumed=true;
                    if (!room) m.Saturated++;
                    if (!working) m.NoPower++;
                    if (working && row.Blocked)
                    {
                        row.Generation++; row.Blocked=false; row.Restart();
                    }
                    else if (++m.Requested==3600)
                    {
                        if (row.Recent.Count==10) row.Recent.Dequeue();
                        row.Recent.Enqueue(m); row.Minute=new ColorMinute();
                        UnityEngine.Debug.Log("DSP research item="+item+" target="+row.Target+" cold="+row.Cold+
                            " made/arrived/paid "+string.Join(" ",new[]{1,5,10}.Where(n=>row.Recent.Count>=n)
                                .Select(n=>n+"m="+row.Measured(n,z=>z.Made)+"/"+row.Measured(n,z=>z.Received)+"/"+
                                row.Measured(n,z=>z.PaidPoints)/3600d).ToArray()));
                    }
                }
                row.Tick=tick; row.Topology=identity; row.Tech=Topic; row.Level=Level;
                row.LastHashes=Hashes; row.LastServed=served;
            }
        }

        internal bool FlowBlocked(int item)
        {
            bool repair=false;
            foreach (var floor in flows.Values)
            {
                if (floor.Color!=item || floor.Retired || floor.History.Count<2) continue;
                if (!floor.Repair && floor.Rate(2)>0) return false;
                repair|=floor.Repair;
            }
            return repair;
        }
        internal double Sustained(int item,double nominal,out bool blocked)
        {
            blocked=FlowBlocked(item);
            var rows=flows.Values.Where(r=>r.Color==item && r.History.Count>=2).ToArray();
            if (rows.Length==0) return nominal;
            double measured=rows.Where(r=>!r.Repair && !r.Retired).Sum(r=>Math.Min(r.Rate(1),r.Rate(2)));
            if (!rows.Any(r=>r.Repair || r.Retired) && measured>=nominal*.8) return nominal;
            return Math.Min(nominal,measured);
        }

        internal bool TryRepair(FactorySurvey.InputTrace trace,string alternative,long eta=-1)
        {
            var g=trace.Gap;
            string key=trace.Color+"/"+g.Recipe+"/"+g.Entity+"/"+g.Slot+"/"+g.Item+"/"+trace.Request.Network+"/"+trace.Signature;
            var watch=Watch(key,0,eta);
            Traced.Add(trace.Request.Key);
            if (BlockedInput==0) BlockedInput=g.Item;
            return watch.Stage==P.Stage.Replan && watch.Attempts.Count<8 && watch.Attempts.Add(alternative);
        }
    }

    // Rescue a commissioned production lab before making the same cubes by
    // hand. This is a real pickup and delivery, independent of the optional
    // support setting that can add new belts to other operating lines.
    internal sealed partial class DysonResearch
    {
        private long nextTierSurvey,nextTierDelivery,nextSiliconSplit;
        private readonly Dictionary<int,long> lastTierFailure=new Dictionary<int,long>();
        private long nextFleetReview,nextImportPort;
        internal static bool NeedsImportPort(double load,double source,double assigned,int ships,int ports,bool consuming)
        {
            // Protect the first factory. A full slot without any dispatch
            // does not justify a second tower, even at ten registered ships.
            return consuming && ports>0 && ports<4 && ships>=10*ports && assigned>0 &&
                Math.Min(load,source)>assigned+60;
        }

        internal static bool SaturatedReceiver(double target,double source,double assigned,int ships,int ports,bool working)
        {
            return ports==1 && ships==10 && working && assigned>=0 && Math.Min(target,source)>assigned+30;
        }

        internal static double ScaleOre(int item,double goal,bool gravity)
        {
            return gravity && goal>0 ? Math.Max(goal,item==1003 ? 900 : item==1004 ? 600 : 0) : goal;
        }

        // A belt-fed lab has no refill-box entry. Only accept an actual
        // terminal receipt followed by a live, owned, powered machine.
        private readonly Dictionary<int,double> commissionedTiers=new Dictionary<int,double>();
        // Count actual r102 cycle wraps on paid floors. This is a rate
        // observation only, never inventory, funding or a second receipt.
        private sealed class GreenFloor
        {
            internal int Id, Entity, Time;
            internal long Generation;
            internal bool Running;
        }
        private readonly List<GreenFloor> greenFloors=new List<GreenFloor>();
        private readonly Queue<long> greenCycles=new Queue<long>();
        private long greenCheck,greenStart;
        private double greenOpening,observedGreen;

        internal static double MeteredGreen(int floors,int units,long elapsed,double opening)
        {
            if (elapsed<36000 || floors<1 || units<1 || !(opening>0)) return opening;
            return Math.Max(opening,Math.Min(5d*floors,5d*Math.Floor(units/50d)));
        }

        private void MeterGreen(long tick)
        {
            double paid;
            if (!commissionedTiers.TryGetValue(6005,out paid) || tick==greenCheck ||
                home.factory==null || home.factory.factorySystem==null) return;
            var f=home.factory;
            var sys=f.factorySystem;
            if (greenCheck+1!=tick || greenOpening<=0)
            {
                greenFloors.Clear();
                greenCycles.Clear();
                greenStart=tick;
                greenOpening=paid;
                for(int i=1;i<sys.labCursor;i++)
                {
                    var lab=sys.labPool[i];
                    if (lab.id!=i || lab.researchMode || lab.recipeId!=102 ||
                        !FactoryStock.MatrixPart(f,lab.entityId)) continue;
                    long generation=FactoryStock.Generation(f,lab.entityId);
                    if (generation>0) greenFloors.Add(new GreenFloor { Id=i, Entity=lab.entityId, Generation=generation });
                }
            }
            greenCheck=tick;
            foreach (var floor in greenFloors)
            {
                if (floor.Id>=sys.labCursor) { greenOpening=0; return; }
                var lab=sys.labPool[floor.Id];
                if (lab.id!=floor.Id || lab.entityId!=floor.Entity || lab.researchMode || lab.recipeId!=102 ||
                    FactoryStock.Generation(f,floor.Entity)!=floor.Generation ||
                    !FactoryStock.MatrixPart(f,lab.entityId))
                { greenOpening=0; return; }
                if (floor.Running && lab.time<floor.Time && lab.recipeExecuteData!=null &&
                    FactorySurvey.NetworkFraction(f.powerSystem,lab.pcId,lab.entityId)>.95)
                    greenCycles.Enqueue(tick);
                floor.Time=lab.time;
                floor.Running=lab.replicating;
            }
            while (greenCycles.Count>0 && tick-greenCycles.Peek()>=36000) greenCycles.Dequeue();
            if ((tick-greenStart)%60!=0) return;
            double rate=MeteredGreen(greenFloors.Count,greenCycles.Count*2,tick-greenStart,greenOpening);
            if (tick-greenStart<36000) return;
            double actual=greenCycles.Count*.2;
            if (Math.Abs(actual-observedGreen)<.001) return;
            observedGreen=actual;
            if (rate<=paid || (tick-greenStart)%3600!=0) return;
            // An opening burst is evidence for sizing, not a permanent upstream receipt.
            // Keep the rated order distinct from the delivered ten-minute rate.
            Debug.Log("DSP Layout Planner site search: measured Green tick="+tick+" floors="+greenFloors.Count+
                " cubes="+2*greenCycles.Count+" window=36000 prior="+paid+" rate="+rate);
        }

        private bool CommissionedTier(int color)
        {
            if (!commissionedTiers.ContainsKey(color) || player.factory!=home.factory) return false;
            var f=home.factory;
            var sys=f.factorySystem;
            for (int i=1;i<sys.labCursor;i++)
            {
                var lab=sys.labPool[i];
                if (lab.id==i && !lab.researchMode && lab.recipeExecuteData!=null &&
                    lab.recipeExecuteData.products!=null && lab.recipeExecuteData.products.Contains(color) &&
                    FactoryStock.MatrixPart(f,lab.entityId) &&
                    FactorySurvey.NetworkFraction(f.powerSystem,lab.pcId,lab.entityId)>0) return true;
            }
            return false;
        }

        internal static bool OccupiedOrePorts(bool open,bool consuming,int ships,int docks,
            double source,double assigned,double committed)
        {
            return !open && consuming && docks==1 && ships>=10 && committed>0 &&
                Math.Min(source,assigned)>=committed+120;
        }

        private bool CommissionImportPort(long tick,SurfaceOutlet[] known)
        {
            if (tick<nextImportPort || !history.TechUnlocked(1312)) return false;
            bool belted=CommissionedTier(6004);
            if (!belted && !MatrixBuffers.HasMatrixLab(player,6004)) return false;
            var owner=RemoteIndustry.Current;
            var freight=FactoryStock.Freight(home.factory);
            nextImportPort=tick+3600;
            foreach (int ore in new[]{1003,1004})
            {
                var ports=owner.Standing(home,ore).ToArray();
                double load=ScaleOre(ore,Math.Max(ore==1004 ? 300 : 600,owner.Rate(ore)),history.TechUnlocked(1705));
                double assigned=freight.Assigned(ore);
                bool consuming=ports.Any(h=>h.workShipCount>0 && h.storage.Any(s=>s.itemId==ore && s.count<s.max));
                int ships=ports.Sum(h=>h.idleShipCount+h.workShipCount);
                double source=freight.SourceRate(ore);
                double request=load-assigned;
                // A transient vessel shortage during the first Purple order
                // must not spend the Yellow and collector kits on an ILS.
                bool saturated=(CommissionedTier(6005) || firstGravityOrder>=0 && CommissionedTier(6003) && belted) &&
                    SaturatedReceiver(load,source,assigned,ships,ports.Length,
                    ports.Any(h=>h.workShipCount>0 && !StationFeed.HasActive(h,ore)));
                if (!saturated && !NeedsImportPort(load,source,assigned,ships,ports.Length,consuming))
                {
                    // The first Purple line claims both silicon feeds. Do not
                    // appropriate them or invent a third port on the old hub.
                    if (ore!=1003 || !belted || !CommissionedTier(6003)) continue;
                    double committed=20*commissionedTiers[6004];
                    if (committed>=load || !OccupiedOrePorts(
                        ports.Any(h=>StationSupply.SecondOrePort(h,ore)) ||
                        known.Any(o=>o.ItemId==ore && o.SelfFed && FactoryStock.Available(home.factory,o)),
                        consuming,ships,ports.Length,source,assigned,committed)) continue;
                    request=Math.Min(load,source)-committed;
                }
                expedition=owner.ExpandSciencePort(home,ore,request,known);
                if (expedition==null) continue;
                nextImportPort=tick+72000;
                Status=expedition.Status;
                return true;
            }
            return false;
        }

        // First reserve an ordinary station outlet, then let the freight
        // allocator price additional vessels against both paid ore ports.
        private bool CommissionOre(int material,SurfaceOutlet[] known,long tick)
        {
            var owner=RemoteIndustry.Current;
            if (!owner.OreDock(home,material)) return false;
            var dock=owner.Standing(home,material).OrderBy(h=>h.idleShipCount+h.workShipCount).FirstOrDefault();
            if (dock==null)
            {
                if (studyFreightTried.Contains(material) || !StationSupply.CanStartRecurring(home.factory,material)) return false;
                StartMatrixFreight(new MissingFactoryFeed(material,10L*(material==1004 ? 240 : 300)),known);
                return expedition!=null;
            }
            // A single installed feed can be claimed only once. r53
            // and r37 both require a live silicon smelter. Request the
            // second socket on this tower before pricing another complex.
            if (material==1003 && tick>=nextSiliconSplit && history.TechUnlocked(1312) &&
                !studyFreightTried.Contains(material) && StationSupply.SecondOrePort(dock,material) &&
                FactoryStock.Freight(home.factory).SourceRate(material)>=120 &&
                StationSupply.CanStartRecurring(home.factory,material))
            {
                nextSiliconSplit=tick+36000;
                StartMatrixFreight(new MissingFactoryFeed(material,600),known);
                return expedition!=null;
            }
            if (tick<nextFleetReview || dock.workShipDatas==null || material==1004 &&
                owner.OreDock(home,1003) && !owner.Standing(home,1003).Any()) return false;
            var freight=FactoryStock.Freight(home.factory);
            // A fleet order enlarges its own pinned slot. Alternate the
            // material when the other working slot has a smaller buffer.
            if (material==1004 && history.TechUnlocked(1312) && FreightNetwork.StandingDemand(dock,1003) &&
                FreightNetwork.HasOutlet(dock,1003) && !StationFeed.HasActive(dock,1003) &&
                dock.storage.First(s=>s.itemId==1003).max<dock.storage.First(s=>s.itemId==1004).max &&
                freight.Assigned(1003)<600 && freight.SourceRate(1003)>0) return false;
            int have=dock.workShipCount+dock.idleShipCount;
            int target=StationSupply.ScienceShips(have,dock.workShipDatas.Length,
                StationSupply.ScienceFleetNeed(freight,dock,history.TechUnlocked(1312)),
                history.TechUnlocked(1312));
            // The starter can use the next two ships. Reprice both
            // ore assignments after delivery before buying another pair.
            // The initial fleet may have been priced for nine ships. Revisit
            // the last berth after a paid color claims the silicon feeds.
            if (CommissionedTier(6004) && owner.Standing(home,material).Count()>1 &&
                freight.SourceRate(material)>0 &&
                freight.Assigned(material)<Math.Max(owner.Rate(material),material==1003 ? 600 : 300))
                target=StationSupply.ScienceShips(have,dock.workShipDatas.Length,10,true);
            else if (CommissionedTier(6004) && FreightNetwork.StandingDemand(dock,1003) &&
                FreightNetwork.StandingDemand(dock,1004) && freight.SourceRate(1003)>=240)
                target=Math.Max(target,Math.Min(10,dock.workShipDatas.Length));
            if (have==0 && freight.Supplier(material)!=null) target=1;
            if (target<=have || have>0 && freight.Assigned(material)>=Math.Max(owner.Rate(material),
                history.TechUnlocked(1312) ? (material==1004 ? 300 : 600) : (material==1004 ? 180 : 240))) return false;
            nextFleetReview=tick+(history.TechUnlocked(1312) && !CommissionedTier(6004) ? 1800 : 36000);
            expedition=owner.GrowScienceFleet(material,dock,target,known);
            if (expedition==null) return false;
            Status=expedition.Status;
            return true;
        }
        private long firstYellowUpgrade=-1;
        private readonly Dictionary<int,long> tierReview=new Dictionary<int,long>();

        // Budget additional floors separately from nominal outlet flow. In
        // particular, an idle finite row is not a sustained production line.
        internal static double TierAddition(int color,double perFloor,int installed,double measured,int profile)
        {
            if (color<6003 || color>6005 || !(perFloor>0) || double.IsInfinity(perFloor) || installed<0) return 0;
            int goal=profile==30 || measured<24 ? 30 : 40;
            int floors=(int)Math.Ceiling(goal/perFloor);
            return Math.Max(0,floors-installed)*perFloor;
        }

        internal static int NextTier(bool titanium,bool silicon,bool purple,bool green,int yellowLabs,int purpleLabs,int greenLabs)
        {
            if (!titanium) return 0;
            if (green && silicon && greenLabs==0) return 6005;
            if (purple && silicon && purpleLabs==0) return 6004;
            if (yellowLabs==0) return 6003;
            return 0;
        }

        // Keep a paid Yellow row running across the last short study
        // before Purple. T1312 itself only consumes Blue and Red.
        internal static bool HoldYellowUpgrade(int tech, int floors, bool silicon, long shortage)
        {
            return silicon && floors>0 && (tech==1312 ||
                tech==1133 && shortage<=ResearchSupply.DeliveryBatch);
        }

        internal static double SmallerRecurringBid(double floor,double rate)
        {
            if (!(floor>0) || !(rate>floor) || double.IsInfinity(rate)) return 0;
            return Math.Max(floor,Math.Floor(rate/(2*floor))*floor);
        }

        internal static IEnumerable<double> RecurringRates(int item,double goal,double floor)
        {
            if (!(goal>0) || !(floor>0) || double.IsInfinity(goal+floor)) yield break;
            for (double rate=goal;rate>0 && rate>=floor-.001;rate=Math.Floor((rate/floor+.001)/2)*floor)
            {
                yield return rate;
                // At 5/min per floor, halving three floors skips a feasible
                // two-floor order even when both r65 sockets have headroom.
                if (item==6005 && Math.Abs(rate-3*floor)<.001) yield return 2*floor;
            }
            // A 90/min paid sorter on the silicon reserve supports 5.625
            // Purple/min. Test the real partial load on a single lab before
            // falling back to a finite job. The solver must prove every input.
            if (item==6004 && floor>90d/16 && goal>=90d/16) yield return 90d/16;
        }

        // Reserve one shipload of room before committing the worker to
        // another remote mine. First-floor extraction is never deferred.
        internal static bool DeferMine(double source,double opening,int room,int payload)
        {
            return opening>0 && source+.01>=opening && payload>0 && room<payload;
        }

        private long nextOreBranch,lastOreGrowth;
        private bool oreBranchInFlight;
        private bool CommissionMines(long tick,SurfaceOutlet[] known)
        {
            // CommissionTier cannot enter while the worker is away. Start
            // the recovery interval on its return, not on departure.
            if (oreBranchInFlight)
            {
                oreBranchInFlight=false;
                nextOreBranch=tick+(StressShift(tick,history.currentTech) && PaidTier(6005)>0 ? 3600 : 36000);
            }
            if (tick<nextOreBranch || !history.TechUnlocked(1312)) return false;
            var owner=RemoteIndustry.Current;
            var freight=FactoryStock.Freight(home.factory);
            double rate=MatrixProfile==30 ? 30 : 40;
            Func<int,double> needed=item=>{
                long amount;
                return productionDemand.TryGetValue(item,out amount) && amount>0 ? Math.Min(rate,amount) : 0;
            };
            // Charge commissioned tiers and the study in progress. The
            // future Green bill should not launch a dozen expeditions
            // while the first Purple line still needs construction.
            double yellow=needed(6003);
            double purple=active.Items.Contains(6004) || MatrixBuffers.HasMatrixLab(player,6004) ||
                CommissionedTier(6004) ? needed(6004) : 0;
            double green=history.TechUnlocked(1705) ? needed(6005) : 0;
            if (purple==0 && green==0 && !history.TechUnlocked(1522))
            {
                double live;
                if (!verified.TryGetValue(6003,out live)) return false;
                yellow=Math.Min(yellow,live);
            }
            Func<int,double> demand=id=>SharedShift && owner.Workload!=null ?
                (id==1003 ? owner.Workload.Silicon : owner.Workload.Titanium) :
                ScaleOre(id,RemoteIndustry.OreLoad(id,yellow,purple,green,
                history.TechUnlocked(1522) && launchOrder!=null ? launchOrder.Rate(2312) : 0),green>0);
            nextOreBranch=tick+7200;
            foreach(int ore in new[]{1003,1004}.OrderByDescending(i=>owner.ScalingSupply &&
                owner.SitesFor(i).Any(c=>c.Station>0 && c.Mills.Count==0 && !c.SurveyedShaft && c.Shafts.Count<8))
                .ThenByDescending(i=>demand(i)/Math.Max(1,freight.SourceRate(i))))
            {
                double source=freight.SourceRate(ore);
                if (demand(ore)<=source+.01 || owner.ReserveCollectorTurn(home,ore)) continue;
                var inbound=owner.Standing(home,ore).SelectMany(h=>h.storage)
                    .Where(s=>s.itemId==ore && s.remoteLogic==ELogisticStorage.Demand).ToArray();
                bool nextPurple=ore==1003 && CommissionedTier(6004) &&
                    source<Math.Min(demand(ore),20*commissionedTiers[6004]+240);
                if (!nextPurple && inbound.Length>0 && !history.TechUnlocked(1705) &&
                    DeferMine(source,ore==1003 ? 120 : 6*7.5+2*6,
                        inbound.Max(s=>s.max-s.count),history.logisticShipCarries)) continue;
                expedition=owner.GrowOre(home,ore,demand(ore),known);
                if (expedition==null) continue;
                oreBranchInFlight=true;
                lastOreGrowth=tick;
                Debug.Log("DSP Layout Planner site search: growth mine tick="+tick+" item="+ore+
                    " source="+source+" target="+demand(ore));
                Status=expedition.Status;
                return true;
            }
            return false;
        }

        internal static int CampaignTier(bool green,double yellow,double purple,double gravity)
        {
            if (green && gravity<.01) return 6005;
            if (purple<.01) return 6004;
            if (yellow<.01) return 6003;
            if (green && gravity<29.99) return 6005;
            if (purple<23.99) return 6004;
            return yellow<29.99 ? 6003 : purple<29.99 ? 6004 : 0;
        }

        private double PaidTier(int id) { return CommissionedTier(id) ? commissionedTiers[id] : 0; }
        // On the early T1312 path both crystal studies are still ahead.
        // Their first recurring Yellow row can feed both before Purple starts.
        internal static bool OpeningYellowTurn(int study,double paid)
        {
            return (study==1125 || study==1126) && paid==0;
        }

        // A Green chain must reach its own terminal receipt. A pause for
        // research is not a free slot for another industrial expedition.
        internal static bool GasTurn(bool greenOrder,bool committed,long now,long review)
        {
            return !greenOrder && !committed && now>=review;
        }

        private long nextGasReview;
        private long firstGravityOrder=-1;
        private long nextCollector;
        internal static int GasWave(bool firstBid,bool receipt,bool launch)
        {
            return launch ? 14 : receipt ? 10 : firstBid ? 6 : 1;
        }
        private bool TryCampaignGas(long tick)
        {
            if (stagedCollector!=null || !GasTurn(chain!=null && lineItem==6005,chain!=null && chain.HasCommittedConstruction,tick,nextGasReview) ||
                !Scaling || !physicalLayerOnly || !history.TechUnlocked(1606) ||
                !history.TechUnlocked(1126) || active==null || !WorkingStudy(active.ID) ||
                expedition!=null || fetchingResearchStock ||
                expansion.Job!=null && (!expansion.CanYieldToStudy || FactoryStock.Freight(home.factory).Supplier(1120)!=null) ||
                currentBatch!=null || player.factory!=home.factory || launch!=null || labBuilder!=null || labRecovery!=null ||
                preparation!=null && preparation.Preparing || Support!=null && !Support.CanPrioritizeDelivery ||
                chain!=null && (!chain.CanPauseForDelivery || chain.HasCommittedConstruction || chain.WaitingForStudyReceipt) ||
                research!=null && (!research.CanPauseForDelivery || research.CarryingLabCargo || research.HasCommittedConstruction ||
                research.PreparingResearchFactory) || !AutoBuilder.CanStartSurfaceOrder(player)) return false;
            long units;
            nextGasReview=tick+3600;
            if (!productionDemand.TryGetValue(6005,out units) || units<=0) return false;
            // Keep the first collector and its native discharge ahead
            // of fleet growth. Give Green its own construction turn.
            if (RemoteIndustry.Current.Standing(home,1120).Any() &&
                (FactoryStock.Freight(home.factory).Supplier(1121)==null ||
                RemoteIndustry.Current.Standing(home,1121).Any()))
            {
                if (chain!=null || tick<nextCollector ||
                    RemoteIndustry.Current.GreenReceipt>0 && history.RecipeUnlocked(40) &&
                    FactoryStock.Freight(home.factory).SourceRate(1120)>=200 &&
                    (StressShift(tick,active.ID) ? ConvertingFirst(tick) :
                     conversionTail==null && conversionAttempts==0) || !RemoteIndustry.Current.GasExpansion(home)) return false;
            }
            expedition=RemoteIndustry.Current.CommissionGas(home,KnownSources(),units);
            if (expedition==null) return false;
            nextGasReview=tick+36000;
            if (RemoteIndustry.Current.GreenReceipt>0)
                Debug.Log("DSP Layout Planner site search: growth gas tick="+tick+
                    " installed="+RemoteGas.Installed(home)+" paid="+RemoteIndustry.Current.GreenReceipt);
            Status=expedition.Status;
            return true;
        }

        internal static bool AwaitConversion(int attempts,bool belt,long success,long now,long returnDue)
        {
            // A failed first grid survey is not a working D2 source.
            // Yield briefly for the paid return route, never for an
            // already connected tail or an indefinitely blocked socket.
            if (success>0 && success<=now) return false;
            return belt ? now>=returnDue && now-returnDue<36000 : attempts<2;
        }

        private bool ConvertingFirst(long tick)
        {
            return AwaitConversion(conversionAttempts,conversionTail!=null,
                expansion.ConversionConnected,tick,nextReturn);
        }

        private long nextGravitySocket;
        private readonly Dictionary<int,long> nextExpansionSocket=new Dictionary<int,long>();

        private bool OpenTierFeed(long tick,SurfaceOutlet[] live,int[] missing)
        {
            if (heldStation!=null || missing==null || missing.Length==0) return false;
            foreach (int material in new[]{1120,1004,1003,1121})
            {
                long wait;
                if (!missing.Contains(material) || nextExpansionSocket.TryGetValue(material,out wait) && tick<wait)
                    continue;
                nextExpansionSocket[material]=tick+36000;
                expedition=StationSupply.ExpandScience(material,material==1003 ? 360 : 180,live);
                if (expedition==null) continue;
                scalePorts.Remove(material);
                nextExpansionSocket[material]=tick+(StressShift(tick,history.currentTech) ? 36000 : 216000);
                Status=expedition.Status;
                return true;
            }
            return false;
        }
        private readonly HashSet<int> gravityOreDocks=new HashSet<int>();
        internal static bool GravityInlets(int material,double[] rates)
        {
            // Independent downstream consumers. Never count the same
            // sorter or belt as a second feed. r40 can use one H2 line.
            double[] bill=material==1004 ? new[]{30d,20d} : material==1003 ? new[]{40d} :
                material==1120 ? new[]{60d,50d} : new double[0];
            var available=rates.OrderByDescending(x=>x).ToArray();
            return available.Length>=bill.Length && bill.Select((n,i)=>available[i]+.0001>=n).All(ok=>ok);
        }

        internal static bool PooledInlet(int item,double[] rates)
        {
            return item==1004 ? rates.Any(v=>v+.0001>=50) : GravityInlets(item,rates);
        }

        private bool OpenGravitySocket(long tick,SurfaceOutlet[] live)
        {
            if (tick<nextGravitySocket) return false;
            var owner=RemoteIndustry.Current;
            var freight=FactoryStock.Freight(home.factory);
            var map=new SurfaceSupply(home,history,live);
            foreach (int material in new[]{1120,1004,1003})
            {
                var rates=map.InstalledFeeds(material).GroupBy(x=>x.Entity).Select(g=>g.Max(x=>x.PerMinute)).ToArray();
                if (PooledInlet(material,rates) || material==1120 && freight.Assigned(1121)>=25 &&
                    rates.Any(x=>x>=60) || freight.Supplier(material)==null) continue;
                // Give the consolidated Ti bank one new outlet if the
                // standing belts cannot pay for it. Check for idle Si
                // lines before buying a second one. Each receiver gets
                // at most one extra ore discharge per material.
                if (material==1003 && live.Any(o=>o.ItemId==material && o.SelfFed &&
                    freight.IdleDischarge(o.EntityId,material))) continue;
                var dock=owner.Standing(home,material).Where(h=>StationSupply.ExtraScienceSocket(h,material) &&
                    (material==1120 || !gravityOreDocks.Contains(2*h.gid+material-1003)))
                    .OrderBy(h=>h.slots.Count(v=>v.beltId>0)).FirstOrDefault();
                if (dock==null) continue;
                expedition=StationSupply.AddScienceSocket(dock,material,material==1004 ? 90 : 180,live);
                if (expedition==null) { nextGravitySocket=tick+3600; continue; }
                if (material!=1120) gravityOreDocks.Add(2*dock.gid+material-1003);
                nextGravitySocket=tick+900;
                Status=expedition.Status;
                return true;
            }
            return false;
        }

        internal static double StarterPurple(double assigned,double source,int outlets)
        {
            double rate=Math.Min(assigned,source);
            return outlets<2 ? 0 : rate>=240 ? 12 : rate>=120 ? 6 : 0;
        }

        internal static double StepGoal(int color,double paid,double goal)
        {
            double cap=color==6004 ? 12 : 15;
            if (color==6005 && paid>0 && paid<15) cap=Math.Max(5,15-paid);
            return Math.Min(cap,goal);
        }

        // D2 at the dock is inventory. Only a live, independent discharge
        // can sustain r104. Ten D2 buy one strange matter, hence two Green.
        internal static double DirectGravity(double rated,double goal)
        {
            if (!(rated>=5) || !(goal>=1) || double.IsInfinity(rated)) return 0;
            return Math.Floor(Math.Min(goal,rated/5)*10)/10;
        }

        // Separate commissioning turns so a long trip cannot immediately
        // reserve the next departure as the worker lands at home.
        private long nextConversion,nextReturn,nextOil;
        private SurfaceOutlet conversionTail;
        private long conversionGeneration,conversionReturn;
        private bool priceConversion;
        // Every independent r40 line must obtain a real hydrogen port.
        // Once attached, release the obsolete open-tail reference. A
        // full receiving slot does not justify a second running collider.
        internal static double ExtraConversion(double supply,double free,double demand,double natural,
            int stock,int capacity)
        {
            if (!(supply>0) || !(free>=20) || !(demand>natural) || natural<0 ||
                capacity<=0 || stock<0 || 10L*stock>=7L*capacity ||
                double.IsInfinity(supply+free+demand)) return 0;
            return Math.Min(120,Math.Floor(Math.Min(Math.Min(supply,free)/2,demand-natural)));
        }
        private int conversionAttempts;
        internal static double ConversionBid(double hydrogen,double directD,double green,double inlet)
        {
            if (!(hydrogen>=200) || !(inlet>=20) || !(green>0) || directD>=5*Math.Max(5,green) ||
                directD<0 || double.IsInfinity(hydrogen+inlet+green)) return 0;
            // Target 120/min at 240/min inlet. Size machines from the native recipe.
            // Never promise the nameplate rate on a smaller live port.
            return Math.Min(120,Math.Floor(Math.Min(hydrogen,inlet)/2));
        }

        private bool StartProcess(RecipeProto recipe,int product,double bid,SurfaceOutlet[] known)
        {
            if (recipe==null || !history.RecipeUnlocked(recipe.ID) || bid<=0 || chain!=null) return false;
            try
            {
                chain=new ProductionChain(Phase,recipe,product,bid,known,(long)Math.Ceiling(10*bid),
                    unlockedOnly:true,continuous:true);
                processBegin=GameMain.gameTick;
                lineItem=product;
                lineRate=bid;
                optionalMatrix=0;
                Status=chain.Status;
                Debug.Log("DSP Layout Planner site search: process order tick="+GameMain.gameTick+
                    " recipe="+recipe.ID+" rate="+bid);
                return true;
            }
            catch (ProductionSiteUnavailable error)
            {
                Debug.Log("DSP Layout Planner site search: process rejected tick="+GameMain.gameTick+
                    " recipe="+recipe.ID+" rate="+bid+" reason="+error.Message);
                return false;
            }
        }

        private bool ConvertGas(long tick,SurfaceOutlet[] known)
        {
            var f=home.factory;
            var owner=RemoteIndustry.Current;
            var receiver=owner.Standing(home,1121).FirstOrDefault(h=>FreightNetwork.HasOutlet(h,1121));
            if (receiver==null || !history.RecipeUnlocked(40)) return false;
            if (conversionTail!=null && expansion.ConversionConnected>conversionReturn)
            {
                conversionTail=null;
                conversionReturn=expansion.ConversionConnected;
                nextConversion=Math.Max(nextConversion,conversionReturn+36000);
                return false;
            }
            if (conversionTail!=null)
            {
                if (FactoryStock.Generation(f,conversionTail.EntityId)!=conversionGeneration) conversionTail=null;
                else
                {
                    Vector3 forward;
                    if (tick<nextReturn || !conversionTail.TryGetOpenDirection(f,out forward)) return false;
                    nextReturn=tick+36000;
                    var map=new SurfaceSupply(home,history,new[]{conversionTail});
                    var belt=map.ReturnDeuterium(conversionTail,receiver,known);
                    if (belt!=null && expansion.ConnectConversion(belt)) { Status=expansion.Status; return true; }
                    if (belt!=null) belt.Dispose();
                    Debug.Log("DSP Layout Planner site search: no conversion belt tick="+tick+
                        " source="+conversionTail.EntityId+" gid="+receiver.gid);
                    return false;
                }
            }
            if (tick<nextConversion) return false;
            nextConversion=tick+7200;
            // A successful return changes the discharge identity. A stocked
            // receiver does not need a second collider at the expense of r28.
            if (conversionGeneration>0 && receiver.storage.Any(s=>s.itemId==1121 &&
                s.max>0 && 10L*s.count>=7L*s.max)) return false;
            var freight=FactoryStock.Freight(f);
            var outlets=FactoryStock.In(f).Where(o=>o.ItemId==1120 && o.SelfFed &&
                (owner.Owns(home,freight.ReceiverForBelt(o.EntityId,1120)) ||
                !o.Finite && o.PressuredTank(f))).ToArray();
            double inlet=new SurfaceSupply(home,history,outlets).InstalledFeeds(1120)
                .Where(a=>outlets.Any(o=>o.EntityId==a.Entity))
                .Select(a=>a.PerMinute).DefaultIfEmpty().Max();
            double bid=ConversionBid(freight.SourceRate(1120),freight.SourceRate(1121),owner.GreenReceipt,inlet);
            if (SharedShift && owner.Workload!=null && expansion.ConversionConnected>0)
            {
                var slot=receiver.storage.First(s=>s.itemId==1121);
                bid=ExtraConversion(freight.Assigned(1120),inlet,owner.Workload.Deuterium,
                    freight.Assigned(1121),slot.count,slot.max);
                if (bid<=0 && inlet<20) scalePorts.Add(1120);
            }
            Debug.Log("DSP Layout Planner site search: conversion bid tick="+tick+" source="+
                freight.SourceRate(1120)+" inlet="+inlet+" rate="+bid);
            if (bid<=0)
            {
                if (!SharedShift && owner.GreenReceipt>0 && inlet<20 && conversionAttempts==0 &&
                    freight.Assigned(1120)>=200 && freight.Assigned(1121)<25 &&
                    StressShift(tick,history.currentTech) && OpenTierFeed(tick,known,new[]{1120}))
                {
                    nextConversion=tick+1800;
                    return true;
                }
                return false;
            }
            conversionAttempts++;
            nextConversion=tick+72000;
            if (!StartProcess(LDB.recipes.Select(40),1121,bid,known)) return false;
            chain.PreferredCenters=new[]{f.entityPool[receiver.entityId].pos};
            return true;
        }

        private void ProcessReceipt(ProductionChain order)
        {
            var outputs=order.GetOutputs();
            var outlet=outputs.FirstOrDefault(o=>o.SelfFed && o.ItemId==lineItem && !o.Finite);
            if (outlet==null) return;
            Debug.Log("DSP Layout Planner site search: process receipt tick="+GameMain.gameTick+
                " recipe="+order.TargetRecipe.ID+" rate="+order.PlannedRate+" source="+outlet.EntityId);
            if (lineItem==1114 && order.TargetRecipe.ID==16)
            {
                // Give the outlet a full growth turn to find a consumer.
                nextOil=GameMain.gameTick+216000;
                nextGrowth=nextTierSurvey=GameMain.gameTick;
                preferMine=true;
                return;
            }
            if (lineItem!=1121 || order.TargetRecipe.ID!=40) return;
            conversionTail=outlet;
            conversionGeneration=FactoryStock.Generation(home.factory,outlet.EntityId);
            nextTierSurvey=nextReturn=GameMain.gameTick;
        }

        private long nextGrowth;
        private bool growthInFlight,preferMine;

        internal static int PaidFleet(int live,int slots,double paid)
        {
            return paid>0 && live>0 ? Math.Max(live,Math.Min(10,slots)) : live;
        }

        internal static int GrowthColor(double yellow,double purple,double green)
        {
            if (green<14.99) return 6005;
            if (purple<23.99) return 6004;
            if (yellow<29.99) return 6003;
            return CampaignTier(true,yellow,purple,green);
        }

        private bool GrowReceivers(long tick,SurfaceOutlet[] known)
        {
            if (heldStation!=null) return false;
            var owner=RemoteIndustry.Current;
            var freight=FactoryStock.Freight(home.factory);
            foreach (var dock in new[]{1004,1003,1120}.SelectMany(i=>owner.Standing(home,i))
                .Distinct().Where(h=>h.workShipDatas!=null)
                // Protect the gas return shared by science and power.
                // Grow the real fuel port before bidding another ore fleet.
                .OrderByDescending(h=>SharedShift && history.dysonNodeLatitude>=15 &&
                    expansion.ConversionConnected>0 && FactoryStock.FusionCount(home.factory)>0 &&
                    h.workShipCount+h.idleShipCount<4 && FreightNetwork.StandingDemand(h,1120))
                .ThenByDescending(h=>SharedShift && FreightNetwork.StandingDemand(h,1003) &&
                    freight.SourceRate(1003)>freight.TransportRate(1003))
                .ThenBy(h=>h.workShipCount+h.idleShipCount))
            {
                int have=dock.workShipCount+dock.idleShipCount;
                // Let the operating gas dock fund its first turbine deliveries
                // before another fleet purchase. A dry dock still gets a ship.
                if (have>=4 && expansion.ConversionConnected>0 && tick>=expansion.ConversionConnected &&
                    tick-expansion.ConversionConnected<108000 && SharedShift &&
                    dock.storage.Any(s=>s.itemId==1120 && s.count>=200) &&
                    active!=null && ScaleDeficit(6005)>0) continue;
                int want=PaidFleet(have,dock.workShipDatas.Length,owner.GreenReceipt);
                // Leave the collector's paid floor intact. With an unencumbered
                // package, use one procurement trip for the initial fleet.
                if (SharedShift && (owner.CollectorParked || have<3)) want=Math.Min(want,have+3);
                if (want<=have) continue;
                foreach (int item in SharedShift && FreightNetwork.StandingDemand(dock,1120) ?
                    new[]{1120,1121,1004,1003} : new[]{1003,1004,1120,1121})
                {
                    if (!FreightNetwork.StandingDemand(dock,item) || !FreightNetwork.HasOutlet(dock,item) ||
                        freight.SourceRate(item)<=0 || StationFeed.HasActive(dock,item)) continue;
                    expedition=owner.GrowScienceFleet(item,dock,want,known);
                    if (expedition==null) continue;
                    Debug.Log("DSP Layout Planner site search: growth fleet tick="+tick+" gid="+dock.gid+
                        " item="+item+" have="+have+" target="+want);
                    Status=expedition.Status;
                    return true;
                }
            }
            return false;
        }

        private readonly HashSet<int> scalePorts=new HashSet<int>();
        private long nextScalePort;
        private bool inspectedConversion;
        private bool ConversionPort(long tick,SurfaceOutlet[] stock)
        {
            var owner=RemoteIndustry.Current;
            var map=new SurfaceSupply(home,history,stock) { ProcessRouting=true };
            foreach (int id in new[]{1121,1120})
            {
                // Opening a second hydrogen outlet splits the active
                // collider's inlet. Retain it through the paid r41 order.
                if (id==1120 && expansion.PendingFuel && map.ProcessFeeds(1121).Any(q=>q.PerMinute>=15)) continue;
                if (!owner.Standing(home,id).Any(h=>StationSupply.ExpansionSocket(h,id)) ||
                    map.ProcessFeeds(id).Any(p=>p.PerMinute>=(id==1121 ? 30 : 60))) continue;
                if (!OpenTierFeed(tick,stock,new[]{id})) continue;
                nextScalePort=tick+3600;
                return true;
            }
            return false;
        }
        private bool ScaleFreight(long tick,SurfaceOutlet[] stock)
        {
            var owner=RemoteIndustry.Current;
            var hubs=new[]{1003,1004,1120,1121}.SelectMany(id=>owner.Standing(home,id)).Distinct().ToArray();
            if (hubs.Length<=2 && hubs.Any(h=>h.workShipCount+h.idleShipCount<10) && GrowReceivers(tick,stock))
            {
                nextGrowth=tick+600;
                return true;
            }
            // Open a dedicated conversion outlet while the gas slot is
            // stocked. An unavailable discharge gets its own retry time.
            if (expansion.ConversionConnected>0 && hubs.Length>=2 && tick>=nextScalePort &&
                !FactoryStock.PowerSupplyReady(home.factory))
            {
                inspectedConversion=true;
                if (ConversionPort(tick,stock)) return true;
            }
            // An extra receiver cannot make ore that has no extractor.
            if (tick>=nextOreBranch && (preferMine || hubs.Length>=2 && lastOreGrowth+108000<=tick))
            {
                preferMine=false;
                if (CommissionMines(tick,stock)) return true;
            }
            // One saturated ore receiver may need another demand port
            // while a different hub is still buying gas vessels. Recheck
            // supply, capacity, free sockets and the real ILS bill in ExpandScience.
            if (tick>=nextScalePort && owner.ScalingSupply)
            {
                var network=FactoryStock.Freight(home.factory);
                foreach (int material in new[]{1003,1004})
                {
                    var docks=owner.Standing(home,material).ToArray();
                    if (docks.Length==0 || docks.Any(h=>h.idleShipCount+h.workShipCount<10 ||
                        StationFeed.HasActive(h,material)) ||
                        Math.Min(network.SourceRate(material),owner.Rate(material))<=
                        network.TransportRate(material)+.01) continue;
                    if (!OpenTierFeed(tick,stock,new[]{material})) continue;
                    nextScalePort=tick+7200;
                    return true;
                }
            }
            if (tick>=nextGrowth && GrowReceivers(tick,stock))
            {
                nextGrowth=tick+600;
                preferMine=true;
                return true;
            }
            if (tick>=nextScalePort)
            {
                nextScalePort=tick+3600;
                var freight=FactoryStock.Freight(home.factory);
                foreach (int i in new[]{1120,1003,1004,1121})
                    if (owner.Rate(i)>freight.TransportRate(i)+.01 &&
                        freight.SourceRate(i)>freight.TransportRate(i)+.01 &&
                        owner.Standing(home,i).All(h=>h.workShipCount+h.idleShipCount>=10))
                        scalePorts.Add(i);
                scalePorts.UnionWith(expansion.MissingFuelInputs);
                expansion.MissingFuelInputs.Clear();
                if (OpenTierFeed(tick,stock,scalePorts.ToArray()))
                {
                    nextScalePort=tick+7200;
                    return true;
                }
                if (CommissionImportPort(tick,stock)) return true;
            }
            return CommissionMines(tick,stock);
        }

        private bool GrowAfterReceipt(long tick,SurfaceOutlet[] known)
        {
            if (growthInFlight)
            {
                growthInFlight=false;
                nextGrowth=tick+18000;
                if (preferMine && tick>=nextOreBranch && CommissionMines(tick,known))
                {
                    preferMine=false;
                    growthInFlight=true;
                    return true;
                }
            }
            if (tick<nextGrowth) return false;
            nextGrowth=tick+3600;
            if (preferMine && CommissionMines(tick,known)) preferMine=false;
            else if (GrowReceivers(tick,known)) preferMine=true;
            else if (!preferMine && CommissionMines(tick,known)) preferMine=false;
            else return false;
            growthInFlight=true;
            return true;
        }
        internal static double[] ParallelRates(int item,double goal,double one)
        {
            if (!(goal>0) || !(one>0) || double.IsInfinity(goal+one)) return new double[0];
            double cap=item==6004 ? 18 : 15;
            double first=Math.Min(cap,Math.Ceiling(goal/one)*one);
            return new[]{first,item==6004 ? 12d : 15d,2*one,one}
                .Where(v=>v<=first+.0001 && v>=one).Distinct().OrderByDescending(v=>v).ToArray();
        }

        // A second stack has a separate construction bill. Existing lab
        // inventory can defer a job but never pays for a new recurring rate.
        private bool BasicParallel(long tick,SurfaceOutlet[] known)
        {
            if (!SharedShift || !FactoryStock.PowerSupplyReady(home.factory) ||
                new[]{1003,1004,1120}.SelectMany(id=>RemoteIndustry.Current.Standing(home,id)).Distinct().Count()<3)
                return false;
            foreach (int color in new[]{6002,6001}.OrderBy(PaidTier))
            {
                long retry,due;
                double actual;
                if (!active.Items.Contains(color) || !productionDemand.TryGetValue(color,out due) ||
                    due<ResearchSupply.DeliveryBatch || ScaleDeficit(color)<=0 ||
                    tierReview.TryGetValue(color,out retry) && tick<retry) continue;
                verified.TryGetValue(color,out actual);
                double gap=40-Math.Max(PaidTier(color),actual);
                var make=LDB.items.Select(color).maincraft;
                if (gap<1 || make==null || !history.RecipeUnlocked(make.ID)) continue;
                tierReview[color]=tick+36000;
                double add=Math.Min(20,gap);
                try
                {
                    chain=new ProductionChain(Phase,make,color,add,known,Math.Min(due,(long)Math.Ceiling(10*add)),
                        ProductionChain.Purpose.ParallelStudy);
                    lineRate=add;
                    lineItem=optionalMatrix=color;
                    heldStage=0;
                    Status=chain.Status;
                    Debug.Log("DSP Layout Planner site search: parallel study tick="+tick+" color="+color+" rate="+add);
                    return true;
                }
                catch (ProductionSiteUnavailable blocked)
                {
                    var missing=blocked as MissingFactoryFeed;
                    if (missing!=null) scalePorts.Add(missing.Material);
                }
            }
            return false;
        }

        // Commission the whole paid chemistry path while the first two
        // receivers are live. A finite lab is never an installed Y15 row.
        // The second and third ship can arrive after both crystal studies.
        // Every later color still spends Yellow, so the first recurring row
        // keeps its turn until it is paid.
        internal bool YellowDistrict(int study)
        {
            return CampaignStudy(study) && history.TechUnlocked(1605) && !history.TechUnlocked(1705) &&
                RemoteIndustry.Current!=null && RemoteIndustry.Current.OreDock(home,1004) &&
                RemoteIndustry.Current.OreDock(home,1003) && history.RecipeUnlocked(27) &&
                MatrixBuffers.HasMatrixLab(player,6003) && PaidTier(6003)<.01;
        }

        private string tierGate;
        private long tierGateSince, tierGateReport;
        // Say what kept the next colour waiting, once per cause.
        private void NoteTierGate(long tick,string cause)
        {
            if (cause==tierGate && tick<tierGateReport) return;
            Debug.Log("DSP Layout Planner site search: tier gate tick="+tick+" topic="+(active==null ? 0 : active.ID)+
                " cause="+cause+" previous="+(tierGate ?? "-")+" for="+(tierGate==null ? 0 : tick-tierGateSince));
            if (cause!=tierGate) tierGateSince=tick;
            tierGate=cause;
            tierGateReport=tick+36000;
        }

        private string TierBlock(long tick)
        {
            if (active==null || !active.IsLabTech ||
                !WorkingStudy(active.ID)) return "study";
            if (expansion.Job!=null) return "expansion "+expansion.WorkItem;
            if (labBuilder!=null) return "lab";
            if (currentBatch!=null) return "batch";
            if (chain!=null) return "chain";
            if (fetchingResearchStock) return "courier";
            if (expedition!=null) return "expedition";
            if (labRecovery!=null || launch!=null || preparation!=null && preparation.Preparing) return "launch";
            if (player.factory!=home.factory) return "away";
            if (research!=null && (!research.CanPauseForDelivery || research.CarryingLabCargo ||
                research.HasCommittedConstruction || research.PreparingResearchFactory))
                return !research.CanPauseForDelivery ? "research pause" : research.CarryingLabCargo ? "research cargo" :
                    research.HasCommittedConstruction ? "research building" : "research factory";
            if (!AutoBuilder.CanStartSurfaceOrder(player)) return "order";
            if (!history.ItemUnlocked(2901) || !history.ItemUnlocked(2101)) return "items";
            return RemoteIndustry.Current.OreDock(home,1004) ? null : "dock";
        }

        private bool CommissionTier(long tick)
        {
            if (localFreight!=null && localFreight.Blocks!=null) return false;
            if (!Scaling || !physicalLayerOnly || !history.TechUnlocked(1605) || tick<nextTierSurvey) return false;
            string block=TierBlock(tick);
            if (block!=null) { NoteTierGate(tick,block); return false; }
            nextTierSurvey=tick+900;
            var sys=player.factory.factorySystem;
            var floors=new int[3];
            for (int i=1;i<sys.labCursor;i++)
            {
                var unit=sys.labPool[i];
                if (unit.id!=i || unit.researchMode || unit.recipeId<=0 || unit.recipeExecuteData==null ||
                    unit.recipeExecuteData.products==null || unit.recipeExecuteData.products.Length!=1) continue;
                int k=unit.recipeExecuteData.products[0]-6003;
                if (k>=0 && k<floors.Length) floors[k]++;
            }
            bool silicon=RemoteIndustry.Current.OreDock(home,1003);
            var live=KnownSources();
            // Give the survey one normal interval to observe cargo on a
            // new outlet before assigning another construction order.
            if (!SharedShift && silicon && history.TechUnlocked(1312))
            {
                var receiver=RemoteIndustry.Current.Standing(home,1004).FirstOrDefault();
                if (receiver!=null && expansion.FundImportGrid(player,receiver,live))
                { NoteTierGate(tick,"import grid"); Status=expansion.Status; return true; }
            }
            bool district=silicon && YellowDistrict(active.ID);
            bool race=silicon && (history.TechUnlocked(1312) || district);
            bool growth=race && active.ID==DysonForecast.StressTech && PaidTier(6005)>0;
            // A new remote mine owns the only courier through the entire
            // round trip. At the end of the first band keep servicing an
            // actually productive chip route while the receivers are stocked.
            if (growth && !SharedShift && FinishGreenAtHome(tick)) return false;
            if (growth && !SharedShift && (ConvertGas(tick,live) || GrowAfterReceipt(tick,live))) return true;
            int first=race ? CampaignTier(history.TechUnlocked(1705),PaidTier(6003),PaidTier(6004),PaidTier(6005)) :
                NextTier(true,silicon,history.TechUnlocked(1312),history.TechUnlocked(1705),floors[0],floors[1],floors[2]);
            if (growth) first=SharedShift && floors[2]<6 ? 6005 :
                GrowthColor(PaidTier(6003),PaidTier(6004),Math.Min(observedGreen,PaidTier(6005)));
            if (district || race && OpeningYellowTurn(active.ID,PaidTier(6003))) first=6003;
            // Let the first affordable continuous line use working imports.
            // Later fleet and mine orders can overlap its production.
            bool starter=race && first!=0 && PaidTier(first)==0;
            // r53 and r37 need distinct live feeds. The solver still
            // has to prove each leg before accepting this opening bid.
            double purple=0;
            if (starter && first==6004)
            {
                var routes=FactoryStock.Freight(home.factory);
                int ports=new SurfaceSupply(home,history,live).InstalledFeeds(1003)
                    .Where(p=>p.PerMinute>0).Select(p=>p.Entity).Distinct().Count();
                purple=StarterPurple(routes.Assigned(1003),routes.SourceRate(1003),ports);
                if (purple==0 && CommissionOre(1003,live,tick)) return true;
            }
            if (starter && first==6004 && tick>=nextOreBranch &&
                FactoryStock.Freight(home.factory).SourceRate(1003)<120)
            {
                nextOreBranch=tick+72000;
                expedition=RemoteIndustry.Current.GrowOre(home,1003,240,live);
                if (expedition!=null) { oreBranchInFlight=true; Status=expedition.Status; return true; }
            }
            bool ready=starter && (first==6005 || first==6003 && FactoryStock.Freight(home.factory).Assigned(1004)>=90 ||
                first==6004 && purple>0);
            if (!SharedShift) NoteTierGate(tick,"survey first="+first+" ready="+ready+" district="+district+" race="+race+
                " silicon="+silicon+" paid="+PaidTier(6003).ToString("0.#")+"/"+PaidTier(6004).ToString("0.#")+"/"+PaidTier(6005).ToString("0.#")+
                " Ti="+FactoryStock.Freight(home.factory).Assigned(1004).ToString("0")+"/"+FactoryStock.Freight(home.factory).SourceRate(1004).ToString("0")+
                " Si="+FactoryStock.Freight(home.factory).Assigned(1003).ToString("0")+"/"+FactoryStock.Freight(home.factory).SourceRate(1003).ToString("0"));
            // Preserve the Yellow crystal line until the gravity recipe
            // unlocks. Removing it strands the active research readers.
            bool gravity=starter && first==6005 && RemoteIndustry.Current.Standing(home,1120).Any();
            // The collider bill includes frame material. A bid without
            // its technology loses the already installed chip prefix.
            if (gravity && !history.TechUnlocked(1521)) return false;
            if (!SharedShift && (gravity || race && first==6005 && PaidTier(6005)>0) && OpenGravitySocket(tick,live)) return true;
            // Price the paid shared receiver before substituting another
            // refinery district for an under-staffed hydrogen port.
            if (gravity && tick>=nextFleetReview && history.TechUnlocked(1606))
            {
                var owner=RemoteIndustry.Current;
                var freight=FactoryStock.Freight(home.factory);
                foreach (var dock in owner.Standing(home,1120).Where(h=>h.workShipDatas!=null &&
                    FreightNetwork.StandingDemand(h,1004) && FreightNetwork.StandingDemand(h,1121)))
                {
                    int have=dock.workShipCount+dock.idleShipCount;
                    int want=StationSupply.ScienceShips(have,dock.workShipDatas.Length,
                        Math.Min(5,StationSupply.ScienceFleetNeed(freight,dock,true)),true);
                    if (want<=have || freight.Assigned(1120)>=110 && freight.Assigned(1004)>=150) continue;
                    expedition=owner.GrowScienceFleet(1120,dock,want,live);
                    if (expedition==null) continue;
                    nextFleetReview=tick+36000;
                    Status=expedition.Status;
                    return true;
                }
            }
            bool upgrade=!ready && !growth;
            if (upgrade && (CommissionOre(1004,live,tick) || silicon && CommissionOre(1003,live,tick))) return true;
            // Build the first gravity lot on the working fleet. Additional
            // mines can serve that fleet without a second tower's kit.
            if (upgrade && silicon && (CommissionImportPort(tick,live) || CommissionMines(tick,live))) return true;
            var colors=growth ? new[]{6005,6004,6003} : new[]{6003,6004,6005};
            foreach (int item in colors.OrderByDescending(id=>id==first))
            {
                long when,demand;
                if (tierReview.TryGetValue(item,out when) && tick<when ||
                    item==6004 && (!silicon || !history.TechUnlocked(1312)) ||
                    item==6005 && (!silicon || !history.TechUnlocked(1705)) ||
                    !productionDemand.TryGetValue(item,out demand) || demand<ResearchSupply.DeliveryBatch) continue;
                var recipe=LDB.items.Select(item).maincraft;
                if (recipe==null || !history.RecipeUnlocked(recipe.ID)) continue;
                int index=Array.IndexOf(recipe.Results,item);
                if (index<0 || recipe.ResultCounts==null || index>=recipe.ResultCounts.Length) continue;
                double one=LayoutPlanner.CyclesPerMinute(LDB.items.Select(2901),recipe)*recipe.ResultCounts[index];
                double actual;
                verified.TryGetValue(item,out actual);
                int installed=race && !CommissionedTier(item) ? 0 : floors[item-6003];
                if (race && starter && item!=first) continue;
                if (race && item==6005 && !CommissionedTier(6005) && !gravity) continue;
                if (race && history.TechUnlocked(1705) && item!=6005 && PaidTier(6005)<.01) continue;
                if (CommissionedTier(item))
                {
                    // Old shuttle-fed floors cannot supply the recurring bid.
                    // Count paid throughput only for sizing, never as inventory.
                    int paid=(int)Math.Ceiling(commissionedTiers[item]/one-.0001);
                    installed=Math.Min(installed,paid);
                }
                if (SharedShift && item==6005) installed=floors[2];
                double goal=TierAddition(item,one,installed,actual,SharedShift ? 40 : race ? 30 : MatrixProfile);
                // One Mk.I silicon belt cannot carry a 30/min Purple bill.
                // Split across physical lines instead of halving 18 straight to six.
                if (growth && SharedShift) goal=Math.Min(goal,item==6004 ? 18 : 15);
                else if (race) goal=StepGoal(item,PaidTier(item),goal);
                if (race && starter && item==6004 && purple>0) goal=Math.Min(purple,goal);
                if (race && item==6003 && floors[0]>0 &&
                    (active.ID==1512 || active.ID==1606 || history.TechUnlocked(1606) &&
                     !RemoteIndustry.Current.Standing(home,1120).Any()) &&
                    (!active.Items.Contains(6003) || ResearchStock(6003)>=Math.Min(160,MissingItems(active,6003)) ||
                     MatrixBuffers.Supplying(player,active.ID,6003,tick))) continue;
                double previous;
                if ((!race || !CommissionedTier(item) && item!=6005) && matrixRateLimits.TryGetValue(item,out previous) && previous>0)
                    goal=Math.Min(goal,Math.Max(one,Math.Floor(previous/one)*one));
                if (goal<=0) continue;
                // Finish the short tail of T1132 from the paid opening row.
                // A new ore belt and crystal factory must not displace its
                // last delivery indefinitely.
                if (!district && item==6003 && first!=0 && HoldYellowUpgrade(active.ID,floors[0],silicon,
                    active.ID==1133 ? MissingItems(active,6003)-ResearchStock(6003) : 0)) continue;
                if (item==6003 && !silicon && active.ID==1132 && floors[0]>0 &&
                    MissingItems(active,6003)-ResearchStock(6003)<=ResearchSupply.DeliveryBatch)
                {
                    if (firstYellowUpgrade<0 || tick<firstYellowUpgrade) firstYellowUpgrade=tick;
                    if (tick-firstYellowUpgrade<36000) continue;
                }
                var known=live;
                tierReview[item]=tick+7200;
                if (item==6005 && firstGravityOrder<0) firstGravityOrder=tick;
                // Always quote a recurring belt chain first. Only a real
                // supplier can trigger the corresponding outlet order.
                // A sub-floor quote can top up a commissioned lab. The first
                // row needs a full cycle rate before reserving its ore ports.
                var offers=RecurringRates(item,goal,one);
                if (district && item==6003)
                {
                    // Reprice on measured assignments. Keep the old inlet alive
                    // until the new chain actually produces a terminal receipt.
                    if (!ready) continue;
                    offers=new[]{15d};
                }
                if (growth && SharedShift)
                    offers=ParallelRates(item,goal,one);
                else if (growth && item==6005 && StressShift(tick,active.ID))
                    offers=RecurringRates(item,Math.Min(15,Math.Ceiling(goal/one)*one),one);
                else if (growth && item==6005 && goal>2*one && goal<3*one)
                    offers=new[]{goal,2*one,one};
                double direct=0;
                if (gravity && item==6005)
                {
                    double d=new SurfaceSupply(home,history,live).InstalledFeeds(1121)
                        .Select(f=>f.PerMinute).DefaultIfEmpty().Max();
                    direct=DirectGravity(d,goal);
                    if (direct>0)
                    {
                        var h=new SurfaceSupply(home,history,live).InstalledFeeds(1120)
                            .GroupBy(feed=>feed.Entity).Select(g=>g.Max(feed=>feed.PerMinute)).ToArray();
                        // Put the installed D2 outlet to work before
                        // buying an additional collider for the first row.
                        // r28 still needs an independent hydrogen outlet.
                        bool lean=direct<one && !GravityInlets(1120,h) &&
                            h.Any(f=>f+.0001>=12*direct);
                        offers=lean ? new[]{direct}.Concat(offers).Distinct() :
                            offers.Concat(new[]{direct}).Distinct().OrderByDescending(r=>r);
                    }
                }
                foreach (double rate in offers)
                {
                    if (growth && rate<one-.001) continue;
                    if(rate<one-.001 && rate!=direct && floors[item-6003]==0) continue;
                    if (race && starter && item==6004 && (purple==0 || rate>purple+.001)) continue;
                    try
                    {
                        chain=new ProductionChain(Phase,recipe,item,rate,known,Math.Min(demand,(long)Math.Ceiling(10*rate)),
                            unlockedOnly:true,continuous:true,stockFinalProduct:true);
                        if (growth && SharedShift)
                            Debug.Log("DSP Layout Planner site search: parallel study tick="+tick+" color="+item+" rate="+rate);
                        if (district && item==6003)
                        {
                            Phase.CrystalBridge=true;
                            Debug.Log("DSP Layout Planner site search: yellow district tick="+tick+
                                " rate="+rate+" assigned="+FactoryStock.Freight(home.factory).Assigned(1004));
                        }
                        if (race && item==6004) Debug.Log("DSP Layout Planner site search: purple tick="+tick+
                            " rate="+rate+" assigned="+FactoryStock.Freight(home.factory).Assigned(1003));
                        lineRate=rate;
                        lineItem=optionalMatrix=item;
                        heldStage=0;
                        Status=LayoutPlanner.ItemName(item)+" 상시 생산망 착공 · "+rate+"개/분";
                        return true;
                    }
                    catch (MissingFactoryFeed need)
                    {
                        if (SharedShift) { scalePorts.Add(need.Material); continue; }
                        if (growth && OpenTierFeed(tick,known,new[]{need.Material})) return true;
                        if (need.Material!=1003 && need.Material!=1004 || studyFreightTried.Contains(need.Material)) continue;
                        StartMatrixFreight(need,known);
                        if (expedition!=null) { tierReview[item]=tick+1800; return true; }
                        break;
                    }
                    catch (ProductionSiteUnavailable error)
                    {
                        if (SharedShift && error.UnroutedInputs!=null)
                            scalePorts.UnionWith(error.UnroutedInputs.Where(x=>x==1003 || x==1004 || x==1120 || x==1121));
                        if (growth && !SharedShift && OpenTierFeed(tick,known,error.UnroutedInputs)) return true;
                        if (growth && item==6005 && tick>=nextOil && error.UnroutedInputs!=null &&
                            (!SharedShift || !error.UnroutedInputs.Any(id=>id==1003 || id==1004 || id==1120 || id==1121)) &&
                            error.UnroutedInputs.Contains(1114))
                        {
                            nextOil=tick+108000;
                            foreach (double oil in new[]{30d,15d,7.5})
                                if (StartProcess(LDB.recipes.Select(16),1114,oil,known)) return true;
                        }
                        long last;
                        if (!lastTierFailure.TryGetValue(item,out last) || tick-last>=3600)
                            Debug.Log("DSP Layout Planner site search: matrix bid tick="+tick+" color="+item+
                                " rate="+rate+" reason="+error.Message);
                        if (!lastTierFailure.TryGetValue(item,out last) || tick-last>=3600)
                        {
                            lastTierFailure[item]=tick;
                            var freight=FactoryStock.Freight(home.factory);
                            Status=LayoutPlanner.ItemName(item)+" 상시 공급 재검토 · "+error.Message+
                                " Ti="+freight.Assigned(1004).ToString("0.##")+" Si="+freight.Assigned(1003).ToString("0.##");
                        }
                    }
                }
                // A dock may have cargo but no connected outlet yet.
                // Buy one bounded lot, with its real ingredient routes,
                // instead of waiting for a study that consumes this tier.
            if (gravity && item==6005 &&
                    (CommissionOre(1004,live,tick) || CommissionOre(1003,live,tick) ||
                     CommissionImportPort(tick,live) || CommissionMines(tick,live))) return true;
            if (gravity && item==6005) continue;
                if (race && ready && first==item && item!=6005 &&
                    (CommissionOre(1004,live,tick) || CommissionOre(1003,live,tick) ||
                    CommissionImportPort(tick,live) || CommissionMines(tick,live))) return true;
                if (!silicon && item!=6003) continue;
                // Keep the first throughput upgrade behind both ore
                // routes and the first lab of each newly unlocked color.
                if (floors[item-6003]>0 && (!silicon || first!=0 ||
                    !active.Items.Contains(item) || MissingItems(active,item)<=ResearchStock(item) ||
                    MatrixBuffers.Supplying(player,active.ID,item,tick))) continue;
                // A dry existing lab gets the first funded delivery. A
                // second finite chain would compete for the same inputs.
                if (floors[item-6003]>0)
                {
                    if (TryRefillMatrixBuffers(tick) || TryFeedMatrixLine(tick)) return true;
                    continue;
                }
                // The first gravity run is a receipt probe. The r104
                // collider still needs a complete paid building and energy.
                long units=Math.Min(demand,item==6004 ? 2L*ResearchSupply.DeliveryBatch :
                    race && item==6005 ? 10L : ResearchSupply.DeliveryBatch);
                if (units<=0) continue;
                for (double rate=goal;rate>=one-.001;rate=Math.Floor((rate/one+.001)/2)*one)
                {
                    try
                    {
                        chain=new ProductionChain(Phase,recipe,item,rate,known,units,
                            unlockedOnly:true,continuous:false,stockFinalProduct:true);
                        chain.OptionalStock=true;
                        if (active.Items.Contains(item))
                        {
                            chain.StudyTech=active.ID;
                            chain.StudyDemand=Math.Max(0,MissingItems(active,item)-ResearchStock(item));
                            chain.StudyStartHashes=history.TechState(active.ID).hashUploaded;
                        }
                        tierReview[item]=tick+72000;
                        lineRate=rate;
                        lineItem=optionalMatrix=item;
                        heldStage=0;
                        Status=LayoutPlanner.ItemName(item)+" 첫 생산분 조달 · "+units;
                        return true;
                    }
                    catch (ProductionSiteUnavailable) { }
                }
            }
            return growth && BasicParallel(tick,live);
        }


        // Only spend spare construction time when the current technology
        // can finish from physical stock. Never enqueue a different study.
        private bool PrepareNextMatrix(SurfaceOutlet[] known)
        {
            long tick=GameMain.gameTick;
            if (!AutomationActor.IsCompanion || tick<nextTierSurvey || active==null || !active.IsLabTech ||
                active.Items==null || !WorkingStudy(active.ID) ||
                research==null || !research.CanPauseForDelivery ||
                research.CarryingLabCargo || !AutoBuilder.CanStartSurfaceOrder(player) || !history.ItemUnlocked(2101) ||
                !history.ItemUnlocked(2901) || !history.RecipeUnlocked(27) || player.factory!=home.factory) return false;
            nextTierSurvey=tick+900;
            if (active.Items.Any(item=>MissingItems(active,item)>ResearchStock(item)) &&
                !(Scaling && (!history.TechUnlocked(1605) && (Phase!=null || PaidLaunchTicks(active)>=1200) ||
                    history.TechUnlocked(1312) && !history.TechUnlocked(1141) && !expansion.KitDue() &&
                    StationSupply.HasOwnedHub(home) && PaidLaunchTicks(active)>=7200)))
            {
                if (!Scaling || returnBy<=tick || returnBy==long.MaxValue) return false;
                long horizon=returnBy-tick;
                var a=PaidWindow(active,horizon);
                if (!a.Powered.Any(p=>ResearchSupply.FundedHashes(a.Costs,i=>p[i])>=Math.Min(a.Left,horizon*a.Speed))) return false;
            }
            var sys=player.factory.factorySystem;
            foreach (int item in new[]{6003,6004,6005})
            {
                if (Phase!=null && !history.TechUnlocked(1605) && item!=6003) break;
                var recipe=LDB.items.Select(item).maincraft;
                if (recipe==null || !history.RecipeUnlocked(recipe.ID)) break;
                long buffer=Scaling ? 2L*ResearchSupply.DeliveryBatch : ResearchSupply.DeliveryBatch;
                if (Scaling && item==6003 && !history.TechUnlocked(1605))
                    buffer=OpeningYellowDebt()+StoredMatrixPoints(item)/3600;
                if (Scaling && item==6004 && history.TechUnlocked(1141)) buffer=200;
                if (Scaling && item==6005 && !history.TechUnlocked(1705)) continue;
                if (Array.IndexOf(active.Items,item)>=0 || StoredMatrixPoints(item)>=3600L*buffer ||
                    MatrixSupply(item,known)>0) continue;
                if (!technologies.Any(t=>t.Items!=null && Array.IndexOf(t.Items,item)>=0 && !ResearchDone(t))) break;
                // An idle commissioned lab needs an inlet, not a second copy. The lab
                // of an opening row that a restart left half-built will never run. A row
                // that this campaign gave up itself has an entry and is not repeated.
                bool commissioned=false, opening=item==6003 && Scaling && !history.TechUnlocked(1605) && !tierReview.ContainsKey(item);
                for (int i=1;i<sys.labCursor;i++)
                    if (sys.labPool[i].id==i && !sys.labPool[i].researchMode && sys.labPool[i].recipeId==recipe.ID &&
                        !(opening && ConstructionRecovery.Unfinished(player.factory,sys.labPool[i].entityId)))
                    { commissioned=true; break; }
                if (commissioned) continue;
                int ore=item==6003 ? 1004 : 1003;
                if (OreExpedition.CanImport(player.factory,ore) && player.package.GetItemCount(ore)==0 &&
                    MallStock.CollectableCount(player.factory,ore)==0 && !known.Any(o=>o.ItemId==ore && o.PerMinute>0) &&
                    (!CompanionOre.Supported(ore) || player.mecha.thrusterLevel<2 || history.universeObserveLevel<2 ||
                    OreExpedition.NeededResearch(history,player.mecha).Length>0)) return false;
                long demand;
                if (!productionDemand.TryGetValue(item,out demand) || demand<=0) return false;
                long first=Math.Min(demand,Scaling ? Math.Max(0,buffer-StoredMatrixPoints(item)/3600) : 2L*ResearchSupply.DeliveryBatch);
                if (first<=0) continue;
                double rate=Scaling ? (item==6003 && !history.TechUnlocked(1605) ? 15 : 30) : 5,limit;
                if (matrixRateLimits.TryGetValue(item,out limit)) rate=Math.Min(rate,limit);
                nextTierSurvey=tick+7200;
                try
                {
                    var next=MatrixOrder(recipe,item,first,rate,known,Scaling);
                    if (next==null) return false;
                    // The current study does not consume this color. Keep its
                    // hashes, laboratory deliveries and queue independent.
                    chain=next;
                    if (Phase!=null) { chain.Phase=Phase; chain.OptionalStock=item!=6003 || history.TechUnlocked(1605); }
                    lineItem=optionalMatrix=item;
                    heldStage=0;
                    MatrixStatus=LayoutPlanner.ItemName(item)+" 선행 생산 · 현재 연구 재고 확보, 다음 단계 공장 착공";
                    return true;
                }
                catch (ProductionSiteUnavailable) { return false; }
            }
            return false;
        }

        private int suspendedForStudy;
        private long nextUrgentStudy,reviewUrgentStudy;

        // A forecast expansion is resumable until its first payment. Let an
        // actual shortage use the same worker without discarding the survey,
        // even when a matched batch cannot be picked up from finished stock.
        private bool AdvanceUrgentStudy()
        {
            long tick=GameMain.gameTick;
            bool ahead=chain!=null && expansion.Job==null && active!=null && active.Items!=null &&
                optionalMatrix>0 && optionalMatrix==lineItem && Array.IndexOf(active.Items,lineItem)<0;
            if(!AutomationActor.IsCompanion || research==null || active==null || !active.IsLabTech ||
                !ahead && (expansion.Job==null || chain!=null) || research.Complete || labBuilder!=null || fetchingResearchStock)
            {
                suspendedForStudy=0;
                return false;
            }
            if(suspendedForStudy==0)
            {
                if (ahead && chain.RecurringMatrix) return false;
                if(!studyStalled || history.currentTech!=active.ID || tick<nextUrgentStudy ||
                    (ahead ? !chain.CanPauseForDelivery || chain.HasCommittedConstruction || chain.WaitingForStudyReceipt :
                        !expansion.CanYieldToStudy) || !research.CanPauseForDelivery || currentBatch!=null ||
                    !AutoBuilder.CanStartSurfaceOrder(player)) return false;
                nextUrgentStudy=tick+180;
                if(research.HasResearchRunway(300)) return false;
                double rate;
                int color=ReservePriority(active,KnownSources(),out rate);
                if(color==0 || !ahead && expansion.Supplies(color) || MissingItems(active,color)<=ResearchStock(color)) return false;
                if(MatrixBuffers.Supplying(player,active.ID,color,tick)) return false;
                suspendedForStudy=color;
                reviewUrgentStudy=tick+3600;
            }
            if((!studyStalled || tick>=reviewUrgentStudy || history.currentTech!=active.ID) &&
                research.CanPauseForDelivery && !research.HasCommittedConstruction && !research.CarryingLabCargo &&
                !research.PreparingResearchFactory && AutoBuilder.CanStartSurfaceOrder(player))
            {
                suspendedForStudy=0;
                nextUrgentStudy=tick+600;
                return false;
            }
            try
            {
                research.Tick();
                Status=LayoutPlanner.ItemName(suspendedForStudy)+" 연구 투입 재개 준비 · 보급 후 증설 계속\n"+research.Status;
                return true;
            }
            catch(ProductionSiteUnavailable error)
            {
                if(research.HasCommittedConstruction) throw;
                research.Dispose();
                research=new AutoBuilder(active,KnownSources(),productionDemand,lab);
                suspendedForStudy=0;
                nextUrgentStudy=tick+3600;
                Status="다른 공급선으로 연구 자재 준비 · "+error.Message+"\n"+(ahead?chain.Status:expansion.Status);
                return true;
            }
        }

        private sealed class MatrixRun : IDisposable
        {
            internal CompanionSupport.Request Target;
            internal int Tech, Product, Amount, RegisteredInput;
            internal bool Processors, Motor, Crystal, RefillMachine, SharedCoils, MatrixParcel, Bulk;
            internal MallStock.Box Restock;
            internal long DestinationGeneration;
            internal int Maker;
            internal MallStock.Box Source;
            internal StudySurplus Finished;
            internal MatrixBuffers.Input Diamond;
            internal SurfaceOutlet Oil;
            internal int OilTank;
            internal AutoBuilder.Inlet Inlet;
            internal long SourceGeneration;
            internal readonly CompanionSupport.MatrixTransfer Receipt=new CompanionSupport.MatrixTransfer();
            internal SurfaceWalk Walk;
            internal long Until,Since;
            public void Dispose()
            {
                if (Walk!=null) Walk.Dispose();
                Walk=null;
            }
        }

        private sealed class FeedRun : IDisposable
        {
            internal FactorySurvey.InputTrace Trace;
            internal int Topic,Level,Amount;
            internal long Until;
            internal MallStock.Box Source;
            internal SurfaceWalk Walk;
            public void Dispose() { if (Walk!=null) Walk.Dispose(); Walk=null; }
        }
        private AutoBuilder.RoadFuel studyFuel;
        private FeedRun feedRun;
        private long nextFeedSurvey, nextUnpaid;
        private void ObserveUnpaid(long tick)
        {
            if (Phase==null || tick<nextUnpaid && tick>=nextUnpaid-120) return;
            nextUnpaid=tick+120;
            Phase.Unpaid.Clear();
            if (active!=null && active.IsLabTech && active.Items!=null && history.currentTech==active.ID)
                foreach (int color in active.Items)
                    if (MissingItems(active,color)>ResearchStock(color)) Phase.Unpaid.Add(color);
            if (Phase.Unpaid.Count==0) { Phase.BlockedInput=0; Phase.Traced.Clear(); }
        }
        private bool feedQuarantined;
        // Empty until a native fixture proves port-zero item and proliferator parity for an exact pair.
        private static readonly HashSet<Tuple<int,int,int,int,int>> directPairs=new HashSet<Tuple<int,int,int,int,int>>();
        private static bool Parity(EntityData e,P.Gap g)
        { return directPairs.Contains(Tuple.Create((int)e.protoId,(int)e.modelIndex,g.Recipe,g.Slot,g.Item)); }
        private void CancelFeedRun()
        {
            if (feedRun!=null) feedRun.Dispose();
            feedRun=null;
        }
        private int FreeFeed(int item)
        {
            var proto=LDB.items.Select(item);
            if (proto==null || proto.IsFluid || proto.HeatValue>0 || item>=6001) return 0;
            return (int)Math.Max(0L,player.package.GetItemCount(item)-FactoryStock.InstallationNeeds(player.factory).Due(item)-
                MatrixBuffers.FuelReserve(player,item));
        }
        private bool TryTargetedFeed(long tick)
        {
            if (tick<nextFeedSurvey || active==null || !active.IsLabTech || active.Items==null ||
                active.ID!=history.currentTech || !AutoBuilder.CanStartSurfaceOrder(player) ||
                research!=null && research.CarryingLabCargo) return false;
            nextFeedSurvey=tick+120;
            var f=player.factory;
            var unpaid=ResearchSupply.DeliveryOrder(active.Items,active.ItemPoints,StoredMatrixPoints)
                .Where(Phase.Unpaid.Contains).ToArray();
            Phase.Traced.Clear();
            Phase.BlockedInput=0;
            if (unpaid.Length==0 || Phase.Verifying) return false;
            foreach (int color in unpaid)
            foreach (var trace in new FactorySurvey(f).TraceInputs(player,color))
            {
                var g=trace.Gap;
                var cycle=P.Cycle(trace.Nodes[g.Entity]);
                if (cycle.Any(x=>trace.Nodes[x.Entity].Producer[x.Slot]!=0)) continue;
                if (!Phase.TryRepair(trace,"belt")) continue;
                if (Support.TargetFeed(player,trace)) { Status=Support.Status; return true; }
                Support.Event="feed-parked"; Support.EventItem=g.Item;
                if (feedQuarantined || !Parity(f.entityPool[g.Entity],g) || LDB.items.Select(g.Item).IsFluid ||
                    !P.Funded(cycle,id=>FreeFeed(id)+(id==g.Item ? MallStock.OwnedReserves(f,id)
                        .Select(b=>MallStock.LivePickupCount(f,b)).DefaultIfEmpty().Max() : 0))) continue;
                if(g.Count>AutoBuilder.ManualRoom(f,g.Entity,g.Item)) continue;
                int pickup=Math.Max(0,g.Count-FreeFeed(g.Item));
                var box=pickup==0 ? null : MallStock.OwnedReserves(f,g.Item).FirstOrDefault(b=>MallStock.LivePickupCount(f,b)>=pickup);
                if (pickup>0 && (box==null || ReactorFuel.Room(player.package,LDB.items.Select(g.Item))<pickup) || !Phase.Claim()) continue;
                feedRun=new FeedRun { Trace=trace,Topic=active.ID,Level=Phase.Level,Until=tick+10800,Source=box,Amount=g.Count };
                return AdvanceFeedRun(tick);
            }
            return false;
        }
        private bool AdvanceFeedRun(long tick)
        {
            var run=feedRun; bool pending=false;
            try
            {
                if (Phase==null || tick>=run.Until || Support==null || !Support.Enabled || active==null ||
                    active.ID!=run.Topic || Phase.Topic!=run.Topic || Phase.Level!=run.Level) return false;
                if (run.Walk!=null && run.Walk.FuelFirst(tick,null,ref studyFuel))
                { run.Until++; pending=true; return true; }
                if (run.Walk!=null && SurfaceWalk.Pending(ref run.Walk,tick)) { pending=true; return true; }
                var f=player.factory;
                var target=run.Trace.Request;
                if (!AutoBuilder.CanStartSurfaceOrder(player) || !target.Matches(f) ||
                    MissingItems(active,run.Trace.Color)<=ResearchStock(run.Trace.Color)) return false;
                var live=new FactorySurvey(f).TraceInputs(player,run.Trace.Color).FirstOrDefault(t=>
                    t.Signature==run.Trace.Signature && t.Gap.Entity==target.Entity && t.Gap.Slot==run.Trace.Gap.Slot);
                if (live==null || !Parity(f.entityPool[target.Entity],live.Gap)) return false;
                var box=run.Source;
                var pos=box==null ? target.Position : f.entityPool[box.Entity].pos;
                if ((pos-player.position).sqrMagnitude>64)
                {
                    SurfaceWalkMap.Path path;
                    if (!SurfaceWalk.PollPickup(player,pos,5,out path)) { pending=true; return true; }
                    if (path==null) return false;
                    run.Walk=new SurfaceWalk(player,path,pos,5,8);
                    pending=true; return true;
                }
                int item=target.Item;
                if (box!=null)
                {
                    int take=Math.Max(0,Math.Min(run.Amount,live.Gap.Count)-FreeFeed(item));
                    if (FactoryStock.Generation(f,box.Entity)==0 || box.Find(f)==null || box.FeedsAnotherLine(f) ||
                        take>MallStock.LivePickupCount(f,box) || take>ReactorFuel.Room(player.package,LDB.items.Select(item)) ||
                        take>0 && MallStock.Take(player,box,take)!=take) return false;
                    run.Source=null; pending=true; return true;
                }
                if (!P.Funded(P.Cycle(live.Nodes[target.Entity]),FreeFeed)) return false;
                var unit=f.factorySystem.assemblerPool[f.entityPool[target.Entity].assemblerId];
                int slot=live.Gap.Slot, before=unit.served[slot];
                int units=P.Direct(live.Gap,FreeFeed(item),LDB.items.Select(item).StackSize,live.Gap.Count,
                    (pos-player.position).magnitude,true,FactoryStock.Generation(f,target.Entity)>0,
                    FactorySurvey.NetworkFraction(f.powerSystem,unit.pcId,target.Entity)>=.95);
                if (units<=0) return false;
                AutoBuilder.CargoReceipt receipt;
                int accepted=AutoBuilder.InsertCarriedCargoWithReceipt(player,target.Entity,item,units,out receipt);
                if (!receipt.Balanced || unit.served[slot]-before!=accepted)
                { feedQuarantined=true; Debug.LogWarning("DSP feed receipt mismatch #"+target.Entity); }
                Support.Event=accepted>0 && !feedQuarantined ? "feed-accepted" : "feed-rejected";
                Support.EventItem=item;
                return true;
            }
            finally { if (!pending) CancelFeedRun(); }
        }

        private MatrixRun matrixRun;
        private long matrixScanAt, matrixWaitSince, matrixWaitKey;
        private int nextMatrixLab=1;

        private long nextProcessorDelivery,lastProcessorReceipt,finishGreenSince;

        internal static bool LocalGreenWindow(long tick,long last,long began,long due,double latitude)
        {
            // One hour of one r102 lab at five per minute. Release the turn
            // after five minutes without a real delivery or an hour in total.
            return latitude<15 && due>0 && due<=300 && last>0 && tick>=last && tick-last<18000 &&
                (began==0 || tick>=began && tick-began<216000);
        }

        private bool FinishGreenAtHome(long tick)
        {
            if (lastProcessorReceipt<=0 || !LocalGreenWindow(tick,lastProcessorReceipt,finishGreenSince,
                MissingItems(active,6005)-ResearchStock(6005),history.dysonNodeLatitude)) return false;
            var owner=RemoteIndustry.Current;
            foreach (int item in new[]{1003,1004,1121})
                if (!owner.Standing(home,item).Any(h=>h.workShipCount+h.idleShipCount>=10 &&
                    h.storage.Any(b=>b.itemId==item && b.count>=Math.Min(b.max,history.logisticShipCarries))))
                    return false;
            if (finishGreenSince==0)
            {
                finishGreenSince=tick;
                Debug.Log("DSP Layout Planner site search: study delivery window tick="+tick+
                    " due="+(MissingItems(active,6005)-ResearchStock(6005)));
            }
            return true;
        }

        internal static int ProcessorLoad(long deficit,int served,int perCycle,int held,long reserved)
        {
            if (deficit<=0 || served<0 || perCycle<=0 || served>=perCycle || held<=reserved || reserved<0) return 0;
            // Two chips' worth at most. r102 yields two cubes per chip.
            long need=(deficit>2 ? 2L : 1L)*perCycle-served;
            return (int)Math.Min(need,held-reserved);
        }

        // As with paid kit pickups, leave the working sorter reserve on
        // the original line. Never take a Purple lab's in-flight ingredients.
        private static int SpareProcessors(PlanetFactory f,int maker)
        {
            if (!FactoryStock.MatrixPart(f,maker)) return 0;
            var sys=f.factorySystem;
            int id=f.entityPool[maker].assemblerId;
            if (id<=0 || id>=sys.assemblerCursor) return 0;
            var m=sys.assemblerPool[id];
            if (m.id!=id || m.entityId!=maker || m.recipeId!=51 || m.replicating ||
                m.produced==null || m.produced.Length!=1 || m.recipeExecuteData==null ||
                m.recipeExecuteData.products[0]!=1303) return 0;
            int reserve=0;
            for (int k=1;k<sys.inserterCursor;k++)
            {
                var arm=sys.inserterPool[k];
                if (arm.id!=k || arm.pickTarget!=maker && (!arm.bidirectional || arm.insertTarget!=maker)) continue;
                if (arm.bidirectional || arm.filter!=1303 || FactoryStock.Generation(f,arm.entityId)<=0) return 0;
                reserve+=Math.Max(1,(int)arm.stackInput);
            }
            return reserve==0 ? 0 : AutoBuilder.KitSurplus(1303,m.produced[0],m.recipeExecuteData.productCounts[0],
                reserve,true);
        }

        // A live chip inlet can share a processor belt with Purple. Keep
        // both consumers intact and walk a bounded lot only to a dry r52.
        private bool TryGreenProcessors(long tick)
        {
            if (tick<nextProcessorDelivery || !Scaling || !physicalLayerOnly || !AutomationActor.IsCompanion ||
                active==null || active.ID!=DysonForecast.StressTech ||
                !WorkingStudy(history.currentTech) ||
                PaidTier(6005)<=0 || player.factory!=home.factory || player!=AutomationActor.Current ||
                expedition!=null || expansion.Freight!=null || labBuilder!=null || labRecovery!=null ||
                fetchingResearchStock || preparation!=null && preparation.Preparing || launch!=null ||
                bufferTrip!=null || feedRun!=null || matrixRun!=null || !expansion.CanPauseForDelivery ||
                Support!=null && !Support.CanPrioritizeDelivery ||
                chain!=null && (!chain.CanPauseForDelivery || chain.WaitingForStudyReceipt) ||
                research!=null && (!research.CanPauseForDelivery || research.CarryingLabCargo) ||
                !AutoBuilder.CanStartSurfaceOrder(player) ||
                FuelBudget.Critical(ReactorFuel.StoredEnergy(player.mecha),ReactorFuel.WorkTarget(player.mecha))) return false;
            if (SharedShift && tick<nextRemoteRelay) return false;
            nextProcessorDelivery=tick+(SharedShift ? 36000 : 180);
            var f=player.factory;
            if (SharedShift && (TryPlasticBuffer(tick,f) || TryDiamondTrip(tick,f))) return true;
            // An empty filter branch blocks both Green and the first silo.
            // Service it before busy motor buffers take each available relay.
            if (SharedShift && (TryCrystalTrip(tick,f) || TryOilTrip(tick,f))) return true;
            if (TryMetalTrip(tick,f) || SharedShift && (TryMatrixParcel(tick,f,false) ||
                TryMatrixParcel(tick,f,true)) || TryMotorTrip(tick,f)) return true;
            var sys=f.factorySystem;
            for (int k=1;k<sys.assemblerCursor;k++)
            {
                var m=sys.assemblerPool[k];
                if (m.id!=k || m.recipeId!=52 || !FactoryStock.MatrixPart(f,m.entityId) ||
                    CompanionSupport.MissingInput(f,m,.95)!=1303 || !FilterReady(m)) continue;
                long deficit=MissingItems(active,6005)-ResearchStock(6005);
                if (deficit<=0) return false;
                int maker=0;
                long free=player.package.GetItemCount(1303)-FactoryStock.InstallationNeeds(f).Due(1303);
                if (free<=0)
                {
                    if (ReactorFuel.Room(player.package,LDB.items.Select(1303))<2) return false;
                    for(int j=1;j<sys.assemblerCursor;j++)
                    {
                        var item=sys.assemblerPool[j];
                        if (item.id!=j || item.recipeId!=51 || SpareProcessors(f,item.entityId)<4) continue;
                        maker=item.entityId;
                        break;
                    }
                    if (maker==0) return false;
                }
                var target=new CompanionSupport.Request { Entity=m.entityId, Position=f.entityPool[m.entityId].pos,
                    Generation=FactoryStock.Generation(f,m.entityId),Item=1303,Recipe=52,Topic=active.ID,
                    Level=history.TechState(active.ID).curLevel,Color=6005 };
                if (!target.StillNeeded(f)) continue;
                nextProcessorDelivery=tick+2700;
                matrixRun=new MatrixRun { Tech=active.ID,Product=6005,Target=target,Processors=true,Maker=maker,
                    SourceGeneration=maker==0 ? 0 : FactoryStock.Generation(f,maker),Until=tick+10800 };
                return AdvanceMatrixRun(tick);
            }
            return !SharedShift && TryCrystalTrip(tick,f);
        }

        private long nextCrystalTrip;
        internal static int IdleCrystals(int stored,bool running,int batch)
        {
            if (running || batch<=0 || stored<8) return 0;
            return (int)Math.Max(0,Math.Min(stored/2,stored-2L*batch));
        }

        private static int SpareCrystals(PlanetFactory f,int maker)
        {
            if (!FactoryStock.MatrixPart(f,maker)) return 0;
            int k=f.entityPool[maker].assemblerId;
            if (k<=0) return 0;
            var m=f.factorySystem.assemblerPool[k];
            if (m.recipeId!=25 || m.recipeExecuteData==null || m.produced==null ||
                m.produced.Length!=1 || m.recipeExecuteData.products[0]!=1117) return 0;
            return IdleCrystals(m.produced[0],m.replicating,m.recipeExecuteData.productCounts[0]);
        }

        // When filters run short, share only stopped organic-crystal output
        // with a dry, powered titanium-crystal assembler. Its own belt stays in use.
        private bool TryCrystalTrip(long tick,PlanetFactory f)
        {
            if (tick<nextCrystalTrip || !StressShift(tick,active.ID) || expansion.ConversionConnected<=0 ||
                MissingItems(active,6005)<=ResearchStock(6005) || feedQuarantined) return false;
            nextCrystalTrip=tick+600;
            var sys=f.factorySystem;
            int target=0,maker=0;
            bool shortFilters=false;
            for (int i=1;i<sys.assemblerCursor;i++)
            {
                var m=sys.assemblerPool[i];
                if (m.id!=i || !FactoryStock.MatrixPart(f,m.entityId)) continue;
                if (m.recipeId==52 && CompanionSupport.MissingInput(f,m,.95,1304)==1304) shortFilters=true;
                if (m.recipeId==25 && SpareCrystals(f,m.entityId)>=8) maker=m.entityId;
                if (m.recipeId==26 && CompanionSupport.MissingInput(f,m,.95)==1117 &&
                    m.served.Length==2 && m.served[1]>=m.recipeExecuteData.requireCounts[1]) target=m.entityId;
            }
            if (!shortFilters || target<=0) return false;
            if (player.package.GetItemCount(1117)>FactoryStock.InstallationNeeds(f).Due(1117)) maker=0;
            else if (maker<=0 || ReactorFuel.Room(player.package,LDB.items.Select(1117))<8) return false;
            var request=new CompanionSupport.Request { Entity=target,Position=f.entityPool[target].pos,
                Generation=FactoryStock.Generation(f,target),Item=1117,Recipe=26,Topic=active.ID,
                Level=history.TechState(active.ID).curLevel,Color=6005 };
            if (!request.StillNeeded(f)) return false;
            matrixRun=new MatrixRun { Crystal=true,Tech=active.ID,Product=6005,Target=request,Maker=maker,
                Until=tick+7200,SourceGeneration=maker==0 ? 0 : FactoryStock.Generation(f,maker) };
            nextCrystalTrip=tick+3600;
            return AdvanceMatrixRun(tick);
        }

        // r36 can be starved while a different paid plastic buffer is full.
        // Only uncommitted stock above the donor's own export floor can move.
        private long nextPlastic,nextCoil;
        private long nextDiamond,nextOilTrip,nextDrySurvey,nextPlasticBuffer,nextRemoteRelay;
        private int relayTurn;
        private readonly Dictionary<long,long> drySince=new Dictionary<long,long>();
        private readonly Dictionary<long,long> repairAfter=new Dictionary<long,long>();

        internal static int RepairInput(int recipe)
        {
            switch (recipe)
            {
                case 97: return 1101;
                case 6: return 1104;
                case 23: return 1114;
                case 25:
                case 36: return 1115;
                case 27: return 1112;
                default: return 0;
            }
        }
        internal static bool RepairDue(long since,long now,long retry)
        {
            return since>0 && now>=retry && now>=since && now-since>=1800;
        }
        // A funded reader can still have an empty input chain. After the
        // pilot, use the remaining campaign bill to keep those chains fed.
        // This affects only courier dispatch, never research payment.
        private long ScaleDeficit(int color)
        {
            long units=MissingItems(active,color);
            long forecast;
            if (SharedShift && history.dysonNodeLatitude>=15 && active!=null && WorkingStudy(active.ID) &&
                productionDemand.TryGetValue(color,out forecast))
                units=Math.Max(units,forecast);
            return units-ResearchStock(color);
        }

        private bool ServiceScaleRelay(long tick)
        {
            if (tick<nextRemoteRelay || !SharedShift || active==null || active.ID!=DysonForecast.StressTech ||
                !physicalLayerOnly || !StressShift(tick,active.ID) || player!=AutomationActor.Current ||
                !AutomationActor.IsCompanion || player.factory!=home.factory || !launchOrder.AtHome(player) ||
                !WorkingStudy(history.currentTech) ||
                fetchingResearchStock || bufferTrip!=null || feedRun!=null || matrixRun!=null || currentBatch!=null ||
                labBuilder!=null || labRecovery!=null || launch!=null || preparation!=null && preparation.Preparing ||
                Support!=null && !Support.CanPrioritizeDelivery || expansion.Job!=null || chain!=null ||
                research!=null && (!research.CanPauseForDelivery || research.CarryingLabCargo ||
                    research.HasCommittedConstruction || research.PreparingResearchFactory) ||
                !AutoBuilder.CanStartSurfaceOrder(player) ||
                FuelBudget.Critical(ReactorFuel.StoredEnergy(player.mecha),ReactorFuel.WorkTarget(player.mecha))) return false;
            nextRemoteRelay=tick+1800;
            var f=player.factory;
            bool taken=false;
            if (history.dysonNodeLatitude>=15)
            {
                for (int i=0;i<6 && !taken;i++)
                {
                    int turn=relayTurn;
                    relayTurn=(relayTurn+1)%6;
                    switch(turn)
                    {
                        case 0: taken=TryPlasticBuffer(tick,f) || TryCrystalTrip(tick,f); break;
                        case 1: taken=TryDiamondTrip(tick,f); break;
                        case 2: taken=TryOilTrip(tick,f); break;
                        case 3: taken=TryMotorTrip(tick,f); break;
                        case 4: taken=TryMatrixParcel(tick,f,false); break;
                        case 5: taken=TryMatrixParcel(tick,f,true); break;
                    }
                }
            }
            else taken=TryPlasticBuffer(tick,f) || TryCrystalTrip(tick,f) || TryDiamondTrip(tick,f) ||
                TryOilTrip(tick,f) || TryMotorTrip(tick,f) || TryMatrixParcel(tick,f,false) ||
                TryMatrixParcel(tick,f,true);
            if (!taken) return false;
            nextRemoteRelay=tick+(expedition!=null ? 108000 : studyStalled ? 36000 : 72000);
            return true;
        }

        // Confirm sustained starvation on the machine itself. A lab
        // serviced by a courier may have no continuous upstream path.
        private bool TryScaleInlet(long tick)
        {
            if (tick<nextDrySurvey || !SharedShift || !physicalLayerOnly || ProtectBatch || Phase.Verifying ||
                Support==null || !Support.Enabled || active==null || active.ID!=DysonForecast.StressTech ||
                expansion.Job!=null || chain!=null || expedition!=null || labBuilder!=null || fetchingResearchStock ||
                !Support.CanInterrupt || !Support.CanPrioritizeDelivery || !launchOrder.AtHome(player) ||
                !WorkingStudy(history.currentTech))
                return false;
            nextDrySurvey=tick+600;
            var f=player.factory;
            var sys=f.factorySystem;
            // Yellow's diamond destination is a production lab. It is
            // absent from the assembler pool, so survey the live base too.
            if (ScaleDeficit(6003)>0)
            {
                var line=MatrixBuffers.DiamondInlet(player);
                if (line!=null && FactoryStock.MatrixPart(f,line.Machine.id))
                {
                    var request=CompanionSupport.MatrixRequest(f,sys.labPool[line.Machine.labId],true);
                    if (request!=null && request.Item==1112 && Support.PaidFeed(player,request,0,6003))
                    { Status=Support.Status; return true; }
                }
            }
            for (int i=1;i<sys.assemblerCursor;i++)
            {
                var m=sys.assemblerPool[i];
                int input=RepairInput(m.recipeId);
                if (m.id!=i || input<=0 || !FactoryStock.MatrixPart(f,m.entityId)) continue;
                long generation=FactoryStock.Generation(f,m.entityId);
                int color=m.recipeId==23 || m.recipeId==36 ? 6004 : 6005;
                if ((!Phase.Unpaid.Contains(color) && ScaleDeficit(color)<=0) ||
                    CompanionSupport.MissingInput(f,m,.95,input)!=input)
                { drySince.Remove(generation); continue; }
                long since,after;
                if (!drySince.TryGetValue(generation,out since)) { drySince[generation]=tick; continue; }
                repairAfter.TryGetValue(generation,out after);
                if (!RepairDue(since,tick,after)) continue;
                repairAfter[generation]=tick+18000;
                var data=m.recipeExecuteData;
                int slot=Array.IndexOf(data.requires,input);
                var request=new CompanionSupport.Request { Entity=m.entityId,Position=f.entityPool[m.entityId].pos,
                    Recipe=m.recipeId,Item=input,Generation=generation,Topic=active.ID,Level=Phase.Level,
                    Demand=3600d*m.speed*data.requireCounts[slot]/data.timeSpend };
                if (!request.StillNeeded(f)) continue;
                // Underfilled feeders benefit even when the nearest free outlet
                // covers only part of the machine's peak demand.
                bool planned=Support.PaidFeed(player,request,0,color);
                if (!planned && request.Demand>15)
                {
                    request.Demand=Math.Max(15,request.Demand/2);
                    planned=Support.PaidFeed(player,request,0,color);
                }
                if (!planned) continue;
                repairAfter[generation]=tick+216000;
                Status=Support.Status;
                return true;
            }
            return false;
        }

        private bool TryDiamondTrip(long tick,PlanetFactory f)
        {
            if (tick<nextDiamond || feedQuarantined || ScaleDeficit(6003)<=0) return false;
            nextDiamond=tick+3600;
            var line=MatrixBuffers.DiamondInlet(player);
            if (line==null) return false;
            var source=MallStock.In(f).FirstOrDefault(b=>b.Item==1112 && b.Entity!=line.Box.id &&
                SpareMatrixBox(f,b)>=10);
            if (source==null || ReactorFuel.Room(player.package,LDB.items.Select(1112))<10) return false;
            var target=CompanionSupport.MatrixRequest(f,f.factorySystem.labPool[line.Machine.labId],false);
            if (target==null || target.Item!=1112) return false;
            target.Generation=FactoryStock.Generation(f,target.Entity);
            target.Topic=active.ID;
            target.Level=history.TechState(active.ID).curLevel;
            matrixRun=new MatrixRun { Product=6003,Tech=active.ID,Target=target,Diamond=line,Source=source,
                MatrixParcel=true,Amount=60,Until=tick+10800,SourceGeneration=FactoryStock.Generation(f,source.Entity),
                DestinationGeneration=FactoryStock.Generation(f,line.Box.id) };
            return AdvanceMatrixRun(tick);
        }

        private bool TryOilTrip(long tick,PlanetFactory f)
        {
            if (tick<nextOilTrip || feedQuarantined) return false;
            nextOilTrip=tick+3600;
            var sys=f.factorySystem;
            bool crystal=SharedShift && ScaleDeficit(6005)>0;
            bool plastic=ScaleDeficit(6004)>0;
            foreach (int recipe in new[]{25,23})
            for (int i=1;i<sys.assemblerCursor;i++)
            {
                var m=sys.assemblerPool[i];
                if (m.id!=i || m.recipeId!=recipe || !FactoryStock.MatrixPart(f,m.entityId) ||
                    (recipe==23 ? !plastic || !MatrixBuffers.DryOil(f,m) :
                    !crystal || CompanionSupport.MissingInput(f,m,.95,1114)!=1114)) continue;
                int color=recipe==23 ? 6004 : 6005;
                var target=new CompanionSupport.Request { Entity=m.entityId,Position=f.entityPool[m.entityId].pos,
                    Generation=FactoryStock.Generation(f,m.entityId),Item=1114,Recipe=recipe,Topic=active.ID,
                    Level=history.TechState(active.ID).curLevel,Color=color };
                // A previous courier can arrive after a live sorter filled the
                // machine. Deliver that paid surplus before drawing another lot.
                int carry=FactoryExpansion.FreeForMatrix(40,player.package.GetItemCount(1114),
                    (int)Math.Min(int.MaxValue,FactoryStock.InstallationNeeds(f).Due(1114)));
                if (carry>=2)
                {
                    matrixRun=new MatrixRun { Product=color,Tech=active.ID,Target=target,
                        Amount=carry,RefillMachine=true,Until=tick+10800 };
                    return AdvanceMatrixRun(tick);
                }
                int room=StudyCargo.CampaignRoom(player,LDB.items.Select(1114));
                if (room<2) return false;
                var bank=AutoBuilder.OwnedTanks(f,1114).Select(k=>f.factoryStorage.tankPool[k])
                    .Where(t=>AutoBuilder.TankParcel(1114,t.fluidCount,t.fluidCapacity,t.fluidInc,room,40)>0)
                    .OrderBy(t=>(f.entityPool[t.entityId].pos-player.position).sqrMagnitude).FirstOrDefault();
                if (bank.id>0)
                {
                    matrixRun=new MatrixRun { Product=color,Tech=active.ID,Target=target,OilTank=bank.entityId,
                        Amount=40,RefillMachine=true,Until=tick+10800,SourceGeneration=FactoryStock.Generation(f,bank.entityId) };
                    return AdvanceMatrixRun(tick);
                }
                var lane=FactoryStock.In(f).Where(o=>o.ItemId==1114 && FreeOil(f,o))
                    .OrderBy(o=>(o.Position-target.Position).sqrMagnitude).FirstOrDefault();
                if (lane==null || ReactorFuel.Room(player.package,LDB.items.Select(1114))<2) return false;
                matrixRun=new MatrixRun { Product=color,Tech=active.ID,Target=target,Oil=lane,Amount=40,
                    RefillMachine=true,Until=tick+10800,SourceGeneration=FactoryStock.Generation(f,lane.EntityId) };
                return AdvanceMatrixRun(tick);
            }
            return false;
        }

        private static bool FreeOil(PlanetFactory f,SurfaceOutlet outlet)
        {
            Vector3 forward;
            return outlet.ItemId==1114 && outlet.SelfFed && !outlet.Finite && outlet.HasCargo(f) &&
                FactoryStock.Generation(f,outlet.EntityId)>0 && FactoryStock.PickupLoad(f,outlet.EntityId)==0 &&
                outlet.TryGetOpenDirection(f,out forward);
        }
        // A stopped, full science buffer may supply another owned science
        // consumer. It never becomes public mall stock or recurring capacity.
        internal static int MatrixSpare(int item,int held,int capacity,int exports,long due)
        {
            if (item!=1115 && item!=1112 || exports!=0 || capacity<1 || held>capacity ||
                10L*held<9L*capacity || due<0 || due>=held) return 0;
            return (int)Math.Max(0,Math.Min(60L,held-capacity/2-due));
        }

        private static int SpareMatrixBox(PlanetFactory f,MallStock.Box box)
        {
            if (box!=null && box.Item==1202 && PaidCoilDepot(f,box))
                return (int)Math.Max(0L,MatrixCoils(f,box)-FactoryStock.InstallationNeeds(f).Due(1202));
            if (box!=null && box.Item==1112 && box.Exports==1 && MetalDepot(f,box))
            {
                int held,capacity;
                if (!box.ProductCapacity(box.Find(f),LDB.items.Select(1112).StackSize,out held,out capacity)) return 0;
                return (int)Math.Max(0,Math.Min(60L,ShareCoils(held,capacity,box.Protected,1)-
                    FactoryStock.InstallationNeeds(f).Due(1112)));
            }
            if (box==null || box.Item!=1115 && box.Item!=1112 || box.Exports!=0 ||
                box.UnfilteredExport || !FactoryStock.MatrixPart(f,box.Entity) ||
                box.FeedsAnotherLine(f) || SurfaceWalk.UnreachableDepot(f,box.Entity)) return 0;
            int amount,cap;
            var store=box.Find(f);
            if (store==null || !box.ProductCapacity(store,LDB.items.Select(box.Item).StackSize,out amount,out cap))
                return 0;
            var system=f.factorySystem;
            bool inlet=false;
            for (int i=1;i<system.inserterCursor;i++)
            {
                var arm=system.inserterPool[i];
                if (arm.id!=i || arm.insertTarget!=box.Entity && arm.pickTarget!=box.Entity) continue;
                if (arm.bidirectional || arm.pickTarget==box.Entity || arm.filter!=box.Item && arm.filter!=0 ||
                    FactoryStock.Generation(f,arm.entityId)<=0 || FactoryStock.Generation(f,arm.pickTarget)<=0)
                    return 0;
                inlet=true;
            }
            return inlet ? MatrixSpare(box.Item,amount,cap,box.Exports,FactoryStock.InstallationNeeds(f).Due(box.Item)) : 0;
        }

        // The r25 branch feeding r26 and the quantum-chip filters has
        // a real export box. Fill that box instead of walking one machine
        // charge at a time. Its existing sorter remains the only outlet.
        // A full r23 depot can back up while the r25 receiving box on
        // another line is empty. Ordinary mall plastic and reserved matrix
        // surplus have distinct pickup rules. Always reprice on arrival.
        internal static int PlasticLot(int stock,int capacity,long due,int room)
        {
            if (capacity<=0 || stock>capacity || stock<1 || 10L*stock<9L*capacity ||
                room<1 || due<0 || due>=stock) return 0;
            return (int)Math.Max(0,Math.Min(Math.Min(room,600),stock-capacity/2-due));
        }
        private int FreePlastic(PlanetFactory f,MallStock.Box box)
        {
            if (box==null || box.Item!=1115 || box.Exports!=0 || box.UnfilteredExport ||
                FactoryStock.Generation(f,box.Entity)<=0 || box.Locker!=null || box.FeedsAnotherLine(f) ||
                SurfaceWalk.UnreachableDepot(f,box.Entity)) return 0;
            int held,capacity;
            var proto=LDB.items.Select(1115);
            if (!box.ProductCapacity(box.Find(f),proto.StackSize,out held,out capacity)) return 0;
            int lot=PlasticLot(held,capacity,FactoryStock.InstallationNeeds(f).Due(1115),
                StudyCargo.CampaignRoom(player,proto));
            if (MatrixBuffers.Reserved(f,box.Entity))
                return Math.Min(lot,SpareMatrixBox(f,box));
            return Math.Min(lot,MallStock.LivePickupCount(f,box));
        }

        private bool TryPlasticBuffer(long tick,PlanetFactory f)
        {
            if (tick<nextPlasticBuffer || feedQuarantined || !SharedShift ||
                MissingItems(active,6005)<=ResearchStock(6005)) return false;
            nextPlasticBuffer=tick+3600;
            var boxes=MallStock.In(f).Where(b=>b.Item==1115 && b.Find(f)!=null).ToArray();
            var to=boxes.FirstOrDefault(b=>b.Exports==1 && b.Find(f).GetItemCount(1115)<40 && MetalDepot(f,b));
            if (to==null) return false;
            var from=boxes.FirstOrDefault(b=>b.Entity!=to.Entity && FreePlastic(f,b)>=20);
            if (from==null || StudyCargo.CampaignRoom(player,LDB.items.Select(1115))<20) return false;
            matrixRun=new MatrixRun { Product=6005,Tech=active.ID,Source=from,Restock=to,MatrixParcel=true,
                Amount=FreePlastic(f,from),Until=tick+18000,RegisteredInput=history.TechState(active.ID).curLevel,
                SourceGeneration=FactoryStock.Generation(f,from.Entity),DestinationGeneration=FactoryStock.Generation(f,to.Entity) };
            return AdvanceMatrixRun(tick);
        }

        // A depleted copper vein can strand Purple even with a funded
        // Green inlet. Service only a paid, dry r53 with silicon in hand.
        // Draw the same metered surplus as r6, leaving its sorter intact.
        private long nextMicroCopper;
        private long turbineServiceUntil;
        // A new station can tie up the courier for several motor batches.
        // Renew this short service interval only on a balanced delivery.
        // Always release it after the first conversion commissioning cycle.
        internal static long TurbineRelease(long now,long connected,int accepted,bool balanced)
        {
            if (!balanced || accepted<=0 || connected<=0 || now<connected || now-connected>=180000)
                return 0;
            return Math.Min(connected+180000,now+10800);
        }
        private bool TryMicroCopper(long tick)
        {
            return TryMicroCopper(tick,false);
        }

        private bool TryMicroCopper(long tick,bool spareTurn)
        {
            if (tick<nextMicroCopper || active==null || active.ID!=DysonForecast.StressTech ||
                !physicalLayerOnly || !Scaling || !WorkingStudy(active.ID) || PaidTier(6005)<=0 ||
                player.factory!=home.factory || !AutomationActor.IsCompanion || player!=AutomationActor.Current ||
                launch!=null || expedition!=null && !spareTurn || expansion.Freight!=null || currentBatch!=null ||
                bufferTrip!=null || feedRun!=null || matrixRun!=null || !expansion.CanPauseForDelivery ||
                fetchingResearchStock || labBuilder!=null || labRecovery!=null || preparation!=null && preparation.Preparing ||
                Support!=null && !Support.CanPrioritizeDelivery ||
                chain!=null && (!chain.CanPauseForDelivery || chain.WaitingForStudyReceipt) ||
                research!=null && (!research.CanPauseForDelivery || research.CarryingLabCargo) ||
                !AutoBuilder.CanStartSurfaceOrder(player) ||
                FuelBudget.Critical(ReactorFuel.StoredEnergy(player.mecha),ReactorFuel.WorkTarget(player.mecha))) return false;
            nextMicroCopper=tick+(spareTurn ? 1800 : tick<turbineServiceUntil ? 240 : 900);
            // A starved shared coil box blocks both the motors and the
            // turbines. Refill the paid belt source before resorting to
            // individual machine trips once the D2 return is connected.
            if (!feedQuarantined && SharedShift && expansion.ConversionConnected>0 &&
                history.dysonNodeLatitude<15 && TryMetalTrip(tick,player.factory,true)) return true;
            if (expansion.ConversionConnected>0 && SharedShift && StressShift(tick,active.ID) &&
                history.dysonNodeLatitude<15 && ScaleDeficit(6005)>0 && !feedQuarantined)
            {
                if (TryTurbineCoils(tick,player.factory) || TryMotorTrip(tick,player.factory)) return true;
            }
            return TryMachineParcel(tick,player.factory,true,true);
        }

        // r98 may stop on coils even while its shared depot is full.
        // Use one real delivery batch, leaving the existing belt attached.
        internal static bool NeedsTurbineCoils(int motors,int coils,int output)
        {
            return motors>=2 && coils>=0 && coils<2 && output==0;
        }
        internal static bool DriveCoils(int recipe,int[] stock,int output)
        {
            if (stock==null || output!=0) return false;
            return recipe==98 && stock.Length==2 && NeedsTurbineCoils(stock[0],stock[1],output) ||
                recipe==97 && stock.Length==3 && stock[0]>=2 && stock[1]>=1 && stock[2]==0;
        }

        private bool TryTurbineCoils(long tick,PlanetFactory f)
        {
            var sys=f.factorySystem;
            for (int i=1;i<sys.assemblerCursor;i++)
            {
                var m=sys.assemblerPool[i];
                if (m.id!=i || m.recipeId!=98 && (m.recipeId!=97 || history.dysonNodeLatitude>=15) ||
                    !FactoryStock.MatrixPart(f,m.entityId) ||
                    CompanionSupport.MissingInput(f,m,.95,1202)!=1202 ||
                    !DriveCoils(m.recipeId,m.served,m.produced[0])) continue;
                var target=new CompanionSupport.Request { Entity=m.entityId,Position=f.entityPool[m.entityId].pos,
                    Generation=FactoryStock.Generation(f,m.entityId),Item=1202,Recipe=m.recipeId,Topic=active.ID,
                    Level=history.TechState(active.ID).curLevel,Color=6005 };
                if (!target.StillNeeded(f)) continue;
                MallStock.Box box=null;
                bool shared=false;
                if (player.package.GetItemCount(1202)<=FactoryStock.InstallationNeeds(f).Due(1202))
                {
                    box=MallStock.StudySources(f,1202).Where(b=>FactoryStock.Generation(f,b.Entity)>0 &&
                        b.PickupCount(f)>=ResearchSupply.DeliveryBatch)
                        .OrderBy(b=>(f.entityPool[b.Entity].pos-player.position).sqrMagnitude+
                            (f.entityPool[b.Entity].pos-target.Position).sqrMagnitude).FirstOrDefault();
                    if (box==null && SharedShift && history.dysonNodeLatitude<15)
                    {
                        box=MallStock.In(f).FirstOrDefault(b=>b.Item==1202 &&
                            !SurfaceWalk.UnreachableDepot(f,b.Entity) &&
                            SpareMatrixBox(f,b)>=ResearchSupply.DeliveryBatch);
                        shared=box!=null;
                    }
                    if (box==null || StudyCargo.CampaignRoom(player,LDB.items.Select(1202))<ResearchSupply.DeliveryBatch)
                        return false;
                }
                matrixRun=new MatrixRun { RefillMachine=true,Tech=active.ID,Product=6005,Target=target,Source=box,
                    MatrixParcel=shared,Amount=2*LDB.items.Select(1202).StackSize,Until=tick+10800,
                    SourceGeneration=box==null ? 0 : FactoryStock.Generation(f,box.Entity) };
                return AdvanceMatrixRun(tick);
            }
            return false;
        }

        private bool TryMatrixParcel(long tick,PlanetFactory f,bool copper)
        {
            return TryMachineParcel(tick,f,copper,false);
        }

        private bool TryMachineParcel(long tick,PlanetFactory f,bool copper,bool micro)
        {
            int item=copper ? 1104 : 1115,recipe=micro ? 53 : copper ? 6 : 36,color=copper && !micro ? 6005 : 6004;
            if (!micro && tick<(copper ? nextCoil : nextPlastic) || feedQuarantined || !StressShift(tick,active.ID) ||
                ScaleDeficit(color)<=0) return false;
            if (micro) nextMicroCopper=tick+(tick<turbineServiceUntil ? 240 : 1800);
            else if (copper) nextCoil=tick+1800;
            else nextPlastic=tick+900;
            var sys=f.factorySystem;
            for (int k=1;k<sys.assemblerCursor;k++)
            {
                var m=sys.assemblerPool[k];
                if (m.id!=k || m.recipeId!=recipe || !FactoryStock.MatrixPart(f,m.entityId) ||
                    CompanionSupport.MissingInput(f,m,.95,item)!=item || micro && m.served[0]<2) continue;
                var request=new CompanionSupport.Request { Entity=m.entityId, Position=f.entityPool[m.entityId].pos,
                    Generation=FactoryStock.Generation(f,m.entityId),Item=item,Recipe=recipe,Topic=active.ID,
                    Level=history.TechState(active.ID).curLevel,Color=color };
                if (!request.StillNeeded(f)) continue;
                MallStock.Box box=null;
                bool share=false;
                if (player.package.GetItemCount(item)<=FactoryStock.InstallationNeeds(f).Due(item))
                {
                    box=MallStock.StudySources(f,item).Where(b=>FactoryStock.Generation(f,b.Entity)>0 &&
                        b.PickupCount(f)>=20).OrderByDescending(b=>b.PickupCount(f)).FirstOrDefault();
                    if (box==null && !copper)
                    {
                        box=MallStock.In(f).FirstOrDefault(b=>b.Item==item && SpareMatrixBox(f,b)>=10);
                        share=box!=null;
                    }
                    if (box==null || ReactorFuel.Room(player.package,LDB.items.Select(item))<10) return false;
                }
                matrixRun=new MatrixRun { RefillMachine=true,MatrixParcel=share,Tech=active.ID,
                    Product=color,Target=request,Source=box,Amount=60,Until=tick+7200,
                    SourceGeneration=box==null ? 0 : FactoryStock.Generation(f,box.Entity) };
                return AdvanceMatrixRun(tick);
            }
            return false;
        }

        private long nextMotorTrip;
        private int motorCursor;
        internal static int MotorIndex(int cursor,int offset,int count)
        {
            return count<=0 ? 0 : 1+(Math.Max(0,Math.Min(cursor,count-1))+offset)%count;
        }
        internal static int MotorParcel(int held,long committed,int due,int parts)
        {
            if (committed<0 || held<=committed || due<=0 || parts<1) return 0;
            return (int)Math.Min(Math.Min(held-committed,ResearchSupply.DeliveryBatch),8L*due);
        }

        // A motor assembler can consume over a stack before the next
        // worker visit. One ordinary stack is the hard upper bound.
        internal static int MotorTopUp(int held,long reserved,long debt,int stack)
        {
            if (reserved<0 || reserved>=held || debt<=0 || stack<=0) return 0;
            return (int)Math.Min(Math.Min(held-reserved,Math.Min(100,stack)),8*Math.Min(13L,debt));
        }

        private bool TryMotorTrip(long tick,PlanetFactory f)
        {
            if (tick<nextMotorTrip || !StressShift(tick,active.ID) || expansion.ConversionConnected<=0 ||
                ScaleDeficit(6005)<=0 || feedQuarantined) return false;
            nextMotorTrip=tick+300;
            if (SharedShift && tick-expansion.ConversionConnected<216000 &&
                TryTurbineCoils(tick,f)) return true;
            var sys=f.factorySystem;
            for (int step=0;step<sys.assemblerCursor-1;step++)
            {
                int i=MotorIndex(motorCursor,step,sys.assemblerCursor-1);
                var m=sys.assemblerPool[i];
                if (m.id!=i || m.recipeId!=97 || !FactoryStock.MatrixPart(f,m.entityId) ||
                    CompanionSupport.MissingInput(f,m,.95)!=1101 || m.served.Length!=3 ||
                    m.served[1]==0 || m.served[2]==0) continue;
                var request=new CompanionSupport.Request { Entity=m.entityId, Position=f.entityPool[m.entityId].pos,
                    Generation=FactoryStock.Generation(f,m.entityId),Item=1101,Recipe=97,Topic=active.ID,
                    Level=history.TechState(active.ID).curLevel,Color=6005 };
                if (!request.StillNeeded(f)) continue;
                int held=player.package.GetItemCount(1101);
                long claim=FactoryStock.InstallationNeeds(f).Due(1101);
                MallStock.Box source=null;
                if (held<=claim)
                {
                    source=MallStock.StudySources(f,1101).Where(b=>FactoryStock.Generation(f,b.Entity)>0 &&
                        b.PickupCount(f)>=ResearchSupply.DeliveryBatch)
                        .OrderBy(b=>(f.entityPool[b.Entity].pos-request.Position).sqrMagnitude+
                            (f.entityPool[b.Entity].pos-player.position).sqrMagnitude).FirstOrDefault();
                    if (source==null || ReactorFuel.Room(player.package,LDB.items.Select(1101))<40) return false;
                }
                matrixRun=new MatrixRun { Motor=true,Tech=active.ID,Product=6005,Target=request,Source=source,
                    Amount=3*LDB.items.Select(1101).StackSize,Until=tick+7200,
                    SourceGeneration=source==null ? 0 : FactoryStock.Generation(f,source.Entity) };
                motorCursor=i%(sys.assemblerCursor-1);
                nextMotorTrip=tick+1800;
                return AdvanceMatrixRun(tick);
            }
            return false;
        }

        private long nextMetalTrip;
        internal static int MetalParcel(int item,int stock,int capacity,int available,int room)
        {
            if (stock<0 || capacity<=stock || available<1 || room<1) return 0;
            int draw=item==1202 || item==1101 ? 120 : item==1104 ? 60 : 0;
            if (stock>=draw) return 0;
            return Math.Min(Math.Min(available,room),Math.Min(capacity-stock,8*draw-stock));
        }

        // A matrix intermediate is never general inventory. A full coil
        // buffer can share its measured surplus with another paid matrix
        // buffer, leaving its own export reserve and at least half a store.
        internal static int ShareCoils(int held,int capacity,int reserve,int outlets)
        {
            if (outlets!=1 || capacity<=0 || held<0 || held>capacity || reserve<=0 ||
                reserve>=held || held<capacity-capacity/10) return 0;
            return Math.Min(held-reserve,held-(capacity-capacity/2));
        }

        private static int MatrixCoils(PlanetFactory f,MallStock.Box box)
        {
            int held,cap;
            if (box.Item!=1202 && box.Item!=1104 && box.Item!=1101 || box.Exports!=1 || !MetalDepot(f,box) ||
                !box.ProductCapacity(box.Find(f),LDB.items.Select(box.Item).StackSize,out held,out cap)) return 0;
            int keep=box.Protected;
            if (box.Item==1202 && RemoteIndustry.Current!=null && PaidCoilDepot(f,box))
                keep=Math.Min(keep,RemoteIndustry.Current.LocalRoutes.CoilReserve(f,box,GameMain.gameTick));
            return ShareCoils(held,cap,keep,box.Exports);
        }

        internal static bool PaidCoilDepot(PlanetFactory f,MallStock.Box box)
        {
            return box!=null && box.Item==1202 && box.Exports==1 && box.Locker==null &&
                FactoryStock.Generation(f,box.Entity)>0 && MetalDepot(f,box);
        }
        private static bool MetalDepot(PlanetFactory f,MallStock.Box box)
        {
            if (box==null || box.Exports<1 || box.UnfilteredExport ||
                !(FactoryStock.MatrixPart(f,box.Entity) || (box.Item==1104 || box.Item==1101 || box.Item==1202) &&
                    RemoteIndustry.Current!=null && RemoteIndustry.Current.ScalingSupply &&
                    FactoryStock.Generation(f,box.Entity)>0 || box.Item==1112 && FactoryStock.Generation(f,box.Entity)>0 &&
                    FactoryStock.BoxRate(f,box.Entity)>0) || box.Find(f)==null) return false;
            var sys=f.factorySystem;
            int count=0;
            bool inlet=false;
            for (int i=1;i<sys.inserterCursor;i++)
            {
                var arm=sys.inserterPool[i];
                if (arm.id!=i || arm.pickTarget!=box.Entity && arm.insertTarget!=box.Entity) continue;
                int other=arm.pickTarget==box.Entity ? arm.insertTarget : arm.pickTarget;
                bool plasticIn=(box.Item==1115 || box.Item==1104 || box.Item==1101 || box.Item==1202) && arm.insertTarget==box.Entity && arm.filter==0 &&
                    RemoteIndustry.Current!=null && RemoteIndustry.Current.ScalingSupply &&
                    (FactoryStock.MatrixPart(f,box.Entity) && FactoryStock.MatrixPart(f,other) ||
                        (box.Item==1104 || box.Item==1101 || box.Item==1202) && other>0 && other<f.entityCursor &&
                        f.entityPool[other].assemblerId>0 && FactoryStock.Generation(f,other)>0 &&
                        sys.assemblerPool[f.entityPool[other].assemblerId].recipeId==(box.Item==1104 ? 3 : box.Item==1202 ? 6 : 1));
                if (arm.bidirectional || arm.filter!=box.Item && !plasticIn || FactoryStock.Generation(f,arm.entityId)<=0 ||
                    FactoryStock.Generation(f,other)<=0) return false;
                if (arm.pickTarget==box.Entity) count++;
                else inlet=true;
            }
            return inlet && count==box.Exports;
        }

        // The same two real sorters continue to feed motors and turbines.
        // An owned warehouse can lend a bounded parcel above its own export
        // reserve. This does not change its standing production estimate.
        private bool TryMetalTrip(long tick,PlanetFactory f)
        {
            return TryMetalTrip(tick,f,false);
        }

        private bool TryMetalTrip(long tick,PlanetFactory f,bool emergency)
        {
            if (tick<nextMetalTrip || !StressShift(tick,active.ID) ||
                MissingItems(active,6005)<=ResearchStock(6005)) return false;
            nextMetalTrip=tick+900;
            foreach(int item in emergency ? new[]{1202,1104} : new[]{1202,1101,1104})
            {
                var proto=LDB.items.Select(item);
                foreach(var to in MallStock.In(f).Where(b=>b.Item==item && b.Exports>=2))
                {
                    int stock,capacity;
                    if (!to.ProductCapacity(to.Find(f),proto.StackSize,out stock,out capacity) ||
                        stock>=120 || !MetalDepot(f,to)) continue;
                    var from=MallStock.StudySources(f,item).Where(b=>b.Entity!=to.Entity &&
                        FactoryStock.Generation(f,b.Entity)>0 && b.PickupCount(f)>=proto.StackSize)
                        .OrderByDescending(b=>b.PickupCount(f)).FirstOrDefault();
                    bool sharing=from==null && (item==1202 || SharedShift && (item==1104 || item==1101)) && launchOrder!=null &&
                        (!launchOrder.Parked || emergency && SharedShift && (item==1104 || item==1202)) &&
                        launchOrder.AtHome(player) && (SharedShift ||
                        launchOrder.Installed(2312)>0 && launchOrder.Installed(2311)>0);
                    if (sharing)
                        from=MallStock.In(f).FirstOrDefault(b=>b.Item==item && b.Entity!=to.Entity &&
                            !SurfaceWalk.UnreachableDepot(f,b.Entity) && MatrixCoils(f,b)>=proto.StackSize);
                    if (from==null) continue;
                    int units=MetalParcel(item,stock,capacity,sharing ? MatrixCoils(f,from) : MallStock.LivePickupCount(f,from),
                        ReactorFuel.Room(player.package,proto));
                    if (units<=0) continue;
                    matrixRun=new MatrixRun { Tech=active.ID, Product=6005, Source=from, Restock=to,
                        Amount=units, SharedCoils=sharing, SourceGeneration=FactoryStock.Generation(f,from.Entity),
                        DestinationGeneration=FactoryStock.Generation(f,to.Entity),Until=tick+10800,
                        RegisteredInput=history.TechState(active.ID).curLevel };
                    nextMetalTrip=tick+3600;
                    return AdvanceMatrixRun(tick);
                }
            }
            return false;
        }

        private bool CarryMetal(MatrixRun run,PlanetFactory f,long tick,out bool moving)
        {
            moving=false;
            if (!WorkingStudy(history.currentTech) ||
                active==null || active.ID!=run.Tech || !StressShift(tick,active.ID) ||
                history.TechState(active.ID).curLevel!=run.RegisteredInput || tick>run.Until ||
                !AutomationActor.IsCompanion || player!=AutomationActor.Current || f!=home.factory ||
                !AutoBuilder.CanStartSurfaceOrder(player)) return false;
            var to=run.Restock;
            var from=run.Source;
            if (run.MatrixParcel && (!SharedShift || feedQuarantined || to.Item!=1115 || to.Exports!=1 ||
                MissingItems(active,6005)<=ResearchStock(6005))) return false;
            if (run.DestinationGeneration<=0 || FactoryStock.Generation(f,to.Entity)!=run.DestinationGeneration ||
                !MetalDepot(f,to) || from!=null && (run.SourceGeneration<=0 || from.Item!=to.Item ||
                FactoryStock.Generation(f,from.Entity)!=run.SourceGeneration ||
                    (run.MatrixParcel ? FreePlastic(f,from)<=0 :
                     run.SharedCoils ? to.Item!=1202 && !SharedShift || to.Exports<2 || MatrixCoils(f,from)<=0 : !MallStock.StudySource(f,from))))
                return false;
            var pos=f.entityPool[(from??to).Entity].pos;
            if ((pos-player.position).sqrMagnitude>64)
            {
                SurfaceWalkMap.Path path;
                if (!SurfaceWalk.PollPickup(player,pos,5,out path)) { moving=true; return true; }
                if (path==null) return false;
                run.Walk=new SurfaceWalk(player,path,pos,5,8);
                moving=true;
                return true;
            }
            int stock,capacity;
            var store=to.Find(f);
            var proto=LDB.items.Select(to.Item);
            if (!to.ProductCapacity(store,proto.StackSize,out stock,out capacity)) return false;
            if (from!=null)
            {
                int room=StudyCargo.CampaignRoom(player,proto);
                int n=run.MatrixParcel ? Math.Min(Math.Min(run.Amount,capacity-stock),room) :
                    MetalParcel(to.Item,stock,capacity,run.Amount,room);
                if (n<=0) return false;
                if (run.SharedCoils || run.MatrixParcel)
                {
                    n=Math.Min(n,run.MatrixParcel ? FreePlastic(f,from) : MatrixCoils(f,from));
                    var donor=from.Find(f);
                    if (donor==null || n<=0) return false;
                    int before=donor.GetItemCount(to.Item), carried=player.package.GetItemCount(to.Item);
                    run.Amount=MallStock.Transfer(donor,player.package,to.Item,n);
                    FactoryStock.Collected(f,donor,to.Item,run.Amount);
                    if (to.Item==1202 && run.Amount>0 && RemoteIndustry.Current!=null)
                        RemoteIndustry.Current.LocalRoutes.TookCoils(from.Entity);
                    if (before-donor.GetItemCount(to.Item)!=run.Amount ||
                        player.package.GetItemCount(to.Item)-carried!=run.Amount)
                    { feedQuarantined=true; return false; }
                }
                else run.Amount=MallStock.Take(player,from,n);
                run.Source=null;
                moving=run.Amount>0;
                if (moving) Debug.Log("DSP Layout Planner site search: metal pickup tick="+tick+
                    " item="+to.Item+" from="+from.Entity+" units="+run.Amount);
                return moving;
            }
            int free=(int)Math.Max(0,player.package.GetItemCount(to.Item)-FactoryStock.InstallationNeeds(f).Due(to.Item));
            int count=Math.Min(free,Math.Min(run.Amount,capacity-stock));
            if (count<=0) return false;
            int start=player.package.GetItemCount(to.Item);
            int moved=MallStock.Transfer(player.package,store,to.Item,count);
            if (start-player.package.GetItemCount(to.Item)!=moved || store.GetItemCount(to.Item)-stock!=moved)
            { feedQuarantined=true; return false; }
            FactoryStock.Changed(f);
            Debug.Log("DSP Layout Planner site search: metal delivery tick="+tick+
                " item="+to.Item+" to="+to.Entity+" units="+moved);
            return moved>0;
        }

        private static bool FilterReady(AssemblerComponent m)
        {
            int filter=Array.IndexOf(m.recipeExecuteData.requires,1304);
            return filter>=0 && m.served[filter]>=m.recipeExecuteData.requireCounts[filter];
        }

        private bool TryFeedMatrixLine(long tick)
        {
            if (ProtectBatch || studyRoutes!=null || labBuilder!=null && labBuilder.BuildingStudyBelt && !labBuilder.StockParked) return false;
            if (KeepLinesFed(tick)) return true;
            if (studyRoutes!=null) return false;
            if (!AutomationActor.IsCompanion || tick<matrixScanAt || active==null || !active.IsLabTech ||
                active.Items==null || active.ID!=history.currentTech || home!=AutomationActor.Planet ||
                player.factory!=home.factory || fetchingResearchStock || labRecovery!=null || launch!=null ||
                expansion.Freight!=null || preparation!=null && preparation.Preparing) return false;
            matrixScanAt=tick+180;
            var f=player.factory;
            var sys=f.factorySystem;
            int labs=sys.labPool==null ? 0 : Math.Min(sys.labCursor,sys.labPool.Length)-1;
            int focus=Scaling && WorkingStudy(active.ID) && active.Items.Contains(6004)
                ? MatrixBuffers.PurpleFloor(f) : 0;
            if (focus>0 && !SharedShift) nextMatrixLab=focus;
            if (SharedShift && tick-matrixWaitSince>3600 && matrixWaitSince>0)
            {
                // A genuinely dry inlet cannot keep a second color off the reader forever.
                nextMatrixLab++;
                matrixWaitSince=tick;
            }
            int blueWaits=-1;
            for (int i=0;i<Math.Min(64,labs);i++)
            {
                if (nextMatrixLab>labs) nextMatrixLab=1;
                var unit=sys.labPool[nextMatrixLab++];
                if (unit.id!=nextMatrixLab-1 || unit.researchMode || unit.replicating) continue;
                if (focus>0 && unit.recipeId==55 && unit.id!=focus) continue;
                var target=CompanionSupport.MatrixRequest(f,unit,false);
                if (target==null) continue;
                int claim=expansion.BandClaim(target.Item);
                if (claim>0 && player.package.GetItemCount(target.Item)<=claim) continue;
                int product=unit.recipeExecuteData.products[0];
                if (Array.IndexOf(active.Items,product)<0 || !history.RecipeUnlocked(unit.recipeId)) continue;
                long deficit=MissingItems(active,product)-ResearchStock(product);
                if (deficit<=0) continue;
                if (product==6001)
                {
                    if (blueWaits<0) blueWaits=BlueCanWait() ? 1 : 0;
                    if (blueWaits==1) continue;
                }
                if (matrixWaitKey!=target.Key)
                {
                    matrixWaitKey=target.Key;
                    matrixWaitSince=tick;
                    nextMatrixLab=unit.id;
                    return false;
                }
                // Ignore a normal interval between sorter pulses. Observe while
                // building but only dispatch at a safe break in the current job.
                nextMatrixLab=unit.id;
                if (tick-matrixWaitSince<540 || Support!=null && Support.CheckingInlet(f,target,tick,matrixWaitSince) ||
                    !AutoBuilder.CanStartSurfaceOrder(player) ||
                    !expansion.CanPauseForDelivery || labBuilder!=null && !labBuilder.CanPauseForDelivery ||
                    chain!=null && (!chain.CanPauseForDelivery || chain.WaitingForStudyReceipt) ||
                    research!=null && (!research.CanPauseForDelivery || research.CarryingLabCargo) ||
                    FuelBudget.Critical(ReactorFuel.StoredEnergy(player.mecha),ReactorFuel.WorkTarget(player.mecha)))
                    return false;
                if (PlanRefill(f,FeedBox(f,target.Entity,target.Item),product,tick))
                {
                    matrixWaitKey=0;
                    return AdvanceMatrixRun(tick);
                }
                if (studyRoutes!=null) return false;
                int amount=MatrixInputCount(unit,target.Item,deficit);
                var source=player.package.GetItemCount(target.Item)>0 ? null :
                    MallStock.StudySources(f,target.Item)
                    .OrderByDescending(b=>Math.Min(amount,b.PickupCount(f))).ThenBy(b=>b.Exports)
                    .ThenBy(b=>(f.entityPool[b.Entity].pos-player.position).sqrMagnitude).FirstOrDefault();
                bool parcel=false;
                if (SharedShift && source==null && target.Item==1112 && product==6003 &&
                    player.package.GetItemCount(1112)==0 && FactoryStock.MatrixPart(f,target.Entity) &&
                    StressShift(tick,active.ID))
                {
                    source=MallStock.In(f).FirstOrDefault(b=>b.Item==1112 && SpareMatrixBox(f,b)>0);
                    parcel=source!=null;
                    if (parcel)
                    {
                        target.Generation=FactoryStock.Generation(f,target.Entity);
                        target.Level=history.TechState(active.ID).curLevel;
                        target.Topic=active.ID;
                    }
                }
                matrixWaitKey=0;
                nextMatrixLab=unit.id+1;
                // A long topic can stall on the same single missing ingredient
                // as its last batch. Quote only a stopped output after the normal
                // inlet survey and cap the physical pickup at this lab's bill.
                var finished=source==null && player.package.GetItemCount(target.Item)==0 &&
                    studyStalled && amount>0 ?
                    StudySurplus.Find(f,target.Item,player.position) : null;
                if (amount<1 || player.package.GetItemCount(target.Item)==0 && (source==null && finished==null ||
                    ReactorFuel.Room(player.package,LDB.items.Select(target.Item))<=0)) continue;
                if(source!=null || finished!=null)
                {
                    var data=unit.recipeExecuteData;
                    int slot=Array.IndexOf(data.requires,target.Item);
                    var from=source!=null ? f.entityPool[source.Entity].pos : finished.Position;
                    bool separate=(target.Position-from).sqrMagnitude>16f*16f;
                    amount=ResearchSupply.InputPickup(amount,deficit,data.requireCounts[slot],data.productCounts[0],
                        unit.served[slot],target.Demand,LDB.items.Select(target.Item).StackSize,separate);
                    if (amount>0 && separate && product<=6003 && source!=null && !parcel &&
                        data.requires.All(id=>id==target.Item || MatrixBuffers.FedLab(f,unit.entityId,id)))
                    {
                        long cycles=1+(deficit-1)/data.productCounts[0];
                        int room=ReactorFuel.Room(player.package,LDB.items.Select(target.Item));
                        amount=(int)Math.Min(Math.Min(room,source.PickupCount(f)),cycles*data.requireCounts[slot]-unit.served[slot]);
                    }
                }
                matrixRun=new MatrixRun { Tech=active.ID, Target=target, Product=product, Amount=amount,
                    Source=source, Finished=finished, MatrixParcel=parcel,
                    SourceGeneration=parcel ? FactoryStock.Generation(f,source.Entity) : 0, Until=tick+10800 };
                return AdvanceMatrixRun(tick);
            }
            matrixWaitKey=0;
            return false;
        }

        // Boxes that live on deliveries, with the cube they serve.
        private sealed class HandFed { internal long Generation; internal int Product; }
        private readonly Dictionary<int,HandFed> handFed=new Dictionary<int,HandFed>();
        private const int LowFeed=240;

        // The box a line of cubes draws this material from. The belt between
        // them can consist of several joined pieces.
        private static MallStock.Box FeedBox(PlanetFactory f,int machine,int item)
        {
            var sys=f.factorySystem;
            var traffic=f.cargoTraffic;
            if (traffic==null || traffic.pathPool==null) return null;
            var paths=new HashSet<int>();
            for (int i=1;i<sys.inserterCursor;i++)
            {
                var arm=sys.inserterPool[i];
                if (arm.id!=i || arm.insertTarget!=machine || arm.filter!=item && arm.filter!=0) continue;
                int path=StudySurplus.PathId(f,arm.pickTarget);
                if (path>0) paths.Add(path);
            }
            for (bool more=paths.Count>0;more && paths.Count<64;)
            {
                more=false;
                for (int i=1;i<traffic.pathCursor && i<traffic.pathPool.Length;i++)
                {
                    var path=traffic.pathPool[i];
                    if (path==null || path.id!=i || path.outputPath==null || paths.Contains(i) ||
                        !paths.Contains(path.outputPath.id)) continue;
                    paths.Add(i);
                    more=true;
                }
            }
            if (paths.Count==0) return null;
            var boxes=MallStock.In(f);
            MallStock.Box best=null;
            int least=int.MaxValue;
            for (int i=1;i<sys.inserterCursor;i++)
            {
                var arm=sys.inserterPool[i];
                if (arm.id!=i || arm.pickTarget<=0 || arm.pickTarget>=f.entityCursor || f.entityPool[arm.pickTarget].storageId<=0 ||
                    arm.filter!=item && arm.filter!=0 || !paths.Contains(StudySurplus.PathId(f,arm.insertTarget))) continue;
                var box=boxes.FirstOrDefault(b=>b.Entity==arm.pickTarget && b.Item==item);
                var store=box==null || FactoryStock.Generation(f,box.Entity)<=0 ? null : box.Find(f);
                if (store==null || store.GetItemCount(item)>=least) continue;
                best=box;
                least=store.GetItemCount(item);
            }
            return best;
        }

        // Three slots of the bag stay free for the work in hand.
        private int BulkRoom(ItemProto proto)
        {
            return Math.Min(10*proto.StackSize,ReactorFuel.Room(player.package,proto)-3*proto.StackSize);
        }

        private readonly Dictionary<int,int> askedChest=new Dictionary<int,int>();
        private bool PlanRefill(PlanetFactory f,MallStock.Box to,int product,long tick)
        {
            if (to==null || to.Exports<1 || to.UnfilteredExport || SurfaceWalk.UnreachableDepot(f,to.Entity)) return false;
            var proto=LDB.items.Select(to.Item);
            int stock,capacity;
            if (proto==null || proto.IsFluid || !to.ProductCapacity(to.Find(f),proto.StackSize,out stock,out capacity) ||
                stock>=LowFeed) return false;
            int room=Math.Min(BulkRoom(proto),capacity-stock);
            if (room<proto.StackSize) return false;
            var stocks=MallStock.StudySources(f,to.Item).Where(b=>b.Entity!=to.Entity && !handFed.ContainsKey(b.Entity) &&
                b.PickupCount(f)>=3*proto.StackSize).OrderByDescending(b=>Math.Min(room,b.PickupCount(f)-proto.StackSize))
                .ThenBy(b=>(f.entityPool[b.Entity].pos-player.position).sqrMagnitude).ToArray();
            var from=stocks.FirstOrDefault();
            if (from==null) return false;
            // Prefer a permanent second inlet over repeated bulk refills of a
            // production box. An exporting or shared source can only spare stock.
            if (Scaling && physicalLayerOnly && product>=6001 && product<=6003 && !StationSupply.HasOwnedHub(home) &&
                !from.Shelf && from.Dock==0 && from.CanBranch(f) && FactoryStock.Generation(f,from.Entity)>0 &&
                FactoryStock.Generation(f,to.Entity)>0 && !MatrixBuffers.Reserved(f,from.Entity))
            {
                var key=Tuple.Create(to.Entity,to.Item);
                long next;
                if (labBuilder==null && StudyLinkSpace() && (!nextLabInletSurvey.TryGetValue(key,out next) || tick>=next) &&
                    !MatrixBuffers.FedBox(f,to.Entity,to.Item,2))
                {
                    nextLabInletSurvey[key]=tick+36000;
                    studyRoutesAt=GameMain.gameTick;
                    // The last search began at this chest and found no way. Ask another one.
                    int asked;
                    var start=!askedChest.TryGetValue(to.Entity,out asked) || asked!=from.Entity ? from :
                        stocks.FirstOrDefault(b=>b.Entity!=asked && !b.Shelf && b.Dock==0 && b.CanBranch(f) &&
                            FactoryStock.Generation(f,b.Entity)>0 && !MatrixBuffers.Reserved(f,b.Entity)) ?? from;
                    if (start!=from) Debug.Log("DSP Layout Planner site search: other chest tick="+tick+" item="+to.Item+
                        " to="+to.Entity+" from="+start.Entity+" closed="+from.Entity);
                    askedChest[to.Entity]=start.Entity;
                    studyRoutes=SurveyStudyLink(key,new SurfaceSupply(home,history).StudyRoutes(null,to.Item,
                        KnownSources(),0,null,to,start));
                    studySweep=true;
                    return false;
                }
                if (stock>0) return false;
            }
            if (product==6001)
            {
                long blue=BlueInBoxes(f);
                if (blue>=2000 || BlueCanWait() && (blue>=400 || MatrixBuffers.FedBox(f,to.Entity,to.Item))) return false;
            }
            matrixRun=new MatrixRun { Tech=active==null ? 0 : active.ID, Product=product, Source=from, Restock=to, Bulk=true,
                Amount=Math.Min(room,from.PickupCount(f)-proto.StackSize),
                DestinationGeneration=FactoryStock.Generation(f,to.Entity), Until=tick+10800 };
            return true;
        }

        // Every box counts, also one a belt draws from: those feed the study towers.
        private static long BlueInBoxes(PlanetFactory f)
        {
            long n=0;
            foreach (var b in MallStock.In(f))
            {
                if (b.Item!=6001) continue;
                var stock=b.Find(f);
                if (stock!=null) n+=stock.GetItemCount(6001);
            }
            return n;
        }

        // From the first interstellar station on, blue cubes are made in surplus and a later color decides when a
        // study ends. While one is further behind, a line of blue cubes waits for its belt.
        private bool BlueCanWait()
        {
            if (!history.TechUnlocked(1605) || active==null || !active.IsLabTech || active.Items==null) return false;
            long need=MissingItems(active,6001);
            double mine=need<=0 ? double.MaxValue : ResearchStock(6001)/(double)need;
            foreach (int id in active.Items)
            {
                if (id==6001 || Array.IndexOf(LabComponent.matrixIds,id)<0) continue;
                long open=MissingItems(active,id);
                if (open<=0) continue;
                long stock=ResearchStock(id);
                if (stock<open && stock/(double)open<mine) return true;
            }
            return false;
        }

        // Every own box that a line of cubes draws from.
        private void NoteFeeds(PlanetFactory f,bool all)
        {
            var sys=f.factorySystem;
            int labs=sys.labPool==null ? 0 : Math.Min(sys.labCursor,sys.labPool.Length)-1,looks=32;
            for (int i=1;i<=labs && looks>0;i++)
            {
                var unit=sys.labPool[i];
                if (unit.id!=i || unit.researchMode || unit.recipeId<=0 || !all && unit.replicating || unit.served==null ||
                    FactoryStock.Generation(f,unit.entityId)<=0) continue;
                var data=unit.recipeExecuteData;
                if (data==null || data.requires==null || data.products==null || data.products.Length==0) continue;
                for (int k=0;k<data.requires.Length && k<unit.served.Length;k++)
                {
                    if (!all && unit.served[k]>=data.requireCounts[k]) continue;
                    looks--;
                    var box=FeedBox(f,unit.entityId,data.requires[k]);
                    if (box!=null) handFed[box.Entity]=new HandFed { Generation=FactoryStock.Generation(f,box.Entity), Product=data.products[0] };
                }
            }
        }

        private long nextFeedLook,nextBoxSurvey;
        // Cubes made now are spent by every later study. A line must not
        // stand still until the study in hand runs short of them.
        private bool KeepLinesFed(long tick)
        {
            if (tick<nextFeedLook || !AutomationActor.IsCompanion || matrixRun!=null || home!=AutomationActor.Planet ||
                player.factory!=home.factory || fetchingResearchStock || currentBatch!=null || labRecovery!=null || launch!=null ||
                expansion.Freight!=null || preparation!=null && preparation.Preparing ||
                !AutoBuilder.CanStartSurfaceOrder(player) || !expansion.CanPauseForDelivery ||
                labBuilder!=null && !labBuilder.CanPauseForDelivery ||
                chain!=null && (!chain.CanPauseForDelivery || chain.WaitingForStudyReceipt) ||
                research!=null && (!research.CanPauseForDelivery || research.CarryingLabCargo) ||
                FuelBudget.Critical(ReactorFuel.StoredEnergy(player.mecha),ReactorFuel.WorkTarget(player.mecha))) return false;
            nextFeedLook=tick+1800;
            var f=player.factory;
            NoteFeeds(f,tick>=nextBoxSurvey);
            if (tick>=nextBoxSurvey) nextBoxSurvey=tick+18000;
            foreach (var fed in handFed.ToArray())
            {
                var to=MallStock.In(f).FirstOrDefault(b=>b.Entity==fed.Key);
                if (to==null || to.Find(f)==null || FactoryStock.Generation(f,fed.Key)!=fed.Value.Generation)
                {
                    handFed.Remove(fed.Key);
                    continue;
                }
                if (PlanRefill(f,to,fed.Value.Product,tick)) return AdvanceMatrixRun(tick);
                if (studyRoutes!=null) return false;
            }
            return false;
        }

        private bool CarryBulk(MatrixRun run,PlanetFactory f,long tick,out bool moving)
        {
            moving=false;
            var to=run.Restock;
            var from=run.Source;
            if (tick>run.Until || !AutomationActor.IsCompanion || player!=AutomationActor.Current ||
                f!=home.factory || !AutoBuilder.CanStartSurfaceOrder(player) || run.DestinationGeneration<=0 ||
                FactoryStock.Generation(f,to.Entity)!=run.DestinationGeneration ||
                from!=null && !MallStock.StudySource(f,from)) return false;
            var proto=LDB.items.Select(to.Item);
            var goal=f.entityPool[(from??to).Entity];
            float away=(goal.pos-player.position).magnitude;
            bool tower=from!=null && from.Dock>0;
            if (away>(tower ? 22 : 8))
            {
                if (tower) run.Walk=SurfaceWalk.BeginApproach(player,goal.pos,
                    StationPlacement.ApproachDistance(LDB.items.Select(goal.protoId).prefabDesc),22);
                else
                {
                    SurfaceWalkMap.Path path;
                    if (!SurfaceWalk.PollPickup(player,goal.pos,5,out path)) { moving=true; return true; }
                    if (path==null) return false;
                    run.Walk=new SurfaceWalk(player,path,goal.pos,5,8);
                }
                moving=run.Walk!=null;
                Status=LayoutPlanner.ItemName(run.Product)+" 생산 재개 · "+proto.name+
                    (from==null ? " 생산 연구소로 운반 중" : " 재고 수거 중");
                return moving;
            }
            int stock,capacity;
            var store=to.Find(f);
            if (!to.ProductCapacity(store,proto.StackSize,out stock,out capacity)) return false;
            if (from!=null)
            {
                int units=Math.Min(Math.Min(run.Amount,capacity-stock),BulkRoom(proto));
                run.Amount=units<=0 ? 0 : MallStock.Take(player,from,units);
                run.Source=null;
                moving=run.Amount>0;
                Debug.Log("DSP Layout Planner site search: bulk refill pickup tick="+tick+" item="+to.Item+" from="+from.Entity+
                    " shelf="+from.Shelf+" units="+run.Amount);
                return moving;
            }
            int count=Math.Min((int)Math.Max(0,player.package.GetItemCount(to.Item)-FactoryStock.InstallationNeeds(f).Due(to.Item)),
                Math.Min(run.Amount,capacity-stock));
            int moved=count<=0 ? 0 : MallStock.Transfer(player.package,store,to.Item,count);
            Debug.Log("DSP Layout Planner site search: bulk refill delivery tick="+tick+" item="+to.Item+" to="+to.Entity+
                " before="+stock+" units="+moved);
            if (moved<=0) return false;
            FactoryStock.Changed(f);
            handFed[to.Entity]=new HandFed { Generation=run.DestinationGeneration, Product=run.Product };
            CompanionNews.Tell("stock.refill",to.Item,moved);
            return true;
        }

        private static int MatrixInputCount(LabComponent lab,int item,long deficit)
        {
            if (deficit<=0) return 0;
            var data=lab.recipeExecuteData;
            int input=Array.IndexOf(data.requires,item);
            if (input<0 || data.productCounts==null || data.productCounts.Length!=1 || data.productCounts[0]<=0) return 0;
            long cycles=1+(deficit-1)/data.productCounts[0];
            // A few sets in the lab imply a continuing supply only when
            // the corresponding material also has an incoming sorter.
            var worker=AutomationActor.Current;
            var f=worker==null ? null : worker.factory;
            for(int i=0;i<data.requires.Length;i++)
            {
                if (i==input) continue;
                long sets=lab.served[i]/data.requireCounts[i];
                if (sets<1 || f==null || !MatrixBuffers.FedLab(f,lab.entityId,data.requires[i]))
                    cycles=Math.Min(cycles,sets);
            }
            return (int)Math.Max(0,Math.Min(ResearchSupply.DeliveryBatch,cycles*data.requireCounts[input]-lab.served[input]));
        }

        internal static int FeedMatrix(Player worker,CompanionSupport.Request target,long deficit,int budget)
        {
            if (!AutomationActor.IsCompanion || worker!=AutomationActor.Current || target==null || target.Lab<=0 ||
                budget<=0 || worker.factory==null || !target.StillNeeded(worker.factory) ||
                (worker.position-target.Position).sqrMagnitude>64) return 0;
            var unit=worker.factory.factorySystem.labPool[target.Lab];
            if (CompanionSupport.MatrixRequest(worker.factory,unit,false)==null ||
                unit.needs==null || Array.IndexOf(unit.needs,target.Item)<0) return 0;
            int units=Math.Min(budget,MatrixInputCount(unit,target.Item,deficit));
            units=Math.Min(units,worker.package.GetItemCount(target.Item));
            return units<=0 ? 0 : AutoBuilder.InsertCarriedCargo(worker,target.Entity,target.Item,units);
        }

        // A continuous oil belt is not represented by a finite input box.
        // Only fund an idle paid plant with plastic and water already served.
        private bool TryOrganicOil(long need,long tick)
        {
            return TryOilDelivery(MatrixBuffers.StoppedOrganicLine(player),need,tick);
        }

        private bool TryOilDelivery(MatrixBuffers.Input line,long need,long tick)
        {
            return TryInletDelivery(line,need,tick,1114);
        }

        private bool TryInletDelivery(MatrixBuffers.Input line,long need,long tick,int item)
        {
            if(line==null || need<=0) return false;
            var f=player.factory;
            int machine=line.Machine.id;
            long generation=FactoryStock.Generation(f,machine);
            if(generation==0) return false;
            var lane=AutoBuilder.EmptyStudyInlet(f,machine,item);
            if(lane==null) return false;
            int count=(int)Math.Min(need,LDB.items.Select(item).StackSize);
            MallStock.Box source=null;
            if(player.package.GetItemCount(item)<=FactoryStock.InstallationNeeds(f).Due(item))
            {
                source=MallStock.OwnedReserves(f,item).Where(b=>MallStock.StudySource(f,b))
                    .OrderByDescending(b=>Math.Min(count,b.PickupCount(f))).FirstOrDefault();
                if(source==null || ReactorFuel.Room(player.package,LDB.items.Select(item))<=0) return false;
            }
            var target=new CompanionSupport.Request { Entity=machine, Position=line.Machine.pos, Generation=generation,
                Item=item, Recipe=line.Recipe, Topic=active.ID, Level=history.TechState(active.ID).curLevel, Color=line.Color };
            matrixRun=new MatrixRun { Tech=active.ID, Product=line.Color, Target=target, Source=source, Inlet=lane,
                RegisteredInput=line.Item,
                SourceGeneration=source==null ? 0 : FactoryStock.Generation(f,source.Entity), Amount=count, Until=tick+10800 };
            return AdvanceMatrixRun(tick);
        }

        internal int MatrixParcelReserve(Player worker,int item)
        {
            var run=matrixRun;
            if (worker!=player || run==null || run.Source!=null || run.Finished!=null ||
                GameMain.gameTick>run.Until) return 0;
            return (run.Restock!=null ? run.Restock.Item : run.Target!=null ? run.Target.Item : 0)==item ?
                Math.Max(0,run.Amount) : 0;
        }

        private bool AdvanceMatrixRun(long tick)
        {
            var run=matrixRun;
            var target=run.Target;
            var f=player.factory;
            bool moving=false;
            if (run.Since==0) run.Since=tick;
            try
            {
                if (run.Walk!=null && run.Walk.FuelFirst(tick,null,ref studyFuel))
                { run.Until++; moving=true; return true; }
                if (run.Walk!=null && SurfaceWalk.Pending(ref run.Walk,tick)) { moving=true; return true; }
                if (run.Bulk) return CarryBulk(run,f,tick,out moving);
                if (run.Restock!=null) return CarryMetal(run,f,tick,out moving);
                if (run.MatrixParcel && (feedQuarantined || !SharedShift || !StressShift(tick,run.Tech) ||
                    target==null || target.Generation<=0 || FactoryStock.Generation(f,target.Entity)!=target.Generation ||
                    history.TechState(run.Tech).curLevel!=target.Level || !FactoryStock.MatrixPart(f,target.Entity))) return false;
                if ((run.Processors || run.Motor || run.Crystal || run.RefillMachine || run.MatrixParcel) && (
                    !WorkingStudy(history.currentTech) || player!=AutomationActor.Current)) return false;
                if (active==null || active.ID!=run.Tech || history.currentTech!=run.Tech || tick>run.Until ||
                    !AutomationActor.IsCompanion || player.factory!=home.factory || !target.StillNeeded(f) ||
                    !AutoBuilder.CanStartSurfaceOrder(player)) return false;
                long deficit=run.Inlet!=null && !active.Items.Contains(run.Product) ?
                    OpeningYellowDebt() : MissingItems(active,run.Product)-ResearchStock(run.Product);
                if (run.Diamond!=null || run.RefillMachine) deficit=ScaleDeficit(run.Product);
                if (deficit<=0) return false;
                if(run.RefillMachine || run.Motor || run.Crystal || run.Processors || target.Lab>0)
                {
                    int room=AutoBuilder.ManualRoom(f,target.Entity,target.Item);
                    if(room<=0) return false;
                    run.Amount=Math.Min(run.Amount,room);
                }
                for(int step=0;step<2;step++)
                {
                    var box=run.Source;
                    if (box!=null && ((run.MatrixParcel ? SpareMatrixBox(f,box)<=0 || box.Item!=target.Item :
                        !MallStock.StudySource(f,box)) || (run.Motor || run.RefillMachine || run.MatrixParcel) &&
                        (run.SourceGeneration<=0 || FactoryStock.Generation(f,box.Entity)!=run.SourceGeneration)))
                        return false;
                    if(run.Inlet!=null && (!MatrixBuffers.Registered(player,target.Entity,target.Recipe,run.RegisteredInput) ||
                        !MatrixBuffers.NeedsInlet(f,f.factorySystem.assemblerPool[f.entityPool[target.Entity].assemblerId],target.Item) ||
                        box!=null && (run.SourceGeneration<=0 || FactoryStock.Generation(f,box.Entity)!=run.SourceGeneration ||
                            box.FeedsAnotherLine(f)))) return false;
                    if (run.Maker!=0 && (run.SourceGeneration<=0 || FactoryStock.Generation(f,run.Maker)!=run.SourceGeneration ||
                        (run.Crystal ? SpareCrystals(f,run.Maker) : SpareProcessors(f,run.Maker))<=0)) return false;
                    if (run.OilTank>0 && (run.SourceGeneration<=0 ||
                        FactoryStock.Generation(f,run.OilTank)!=run.SourceGeneration)) return false;
                    var pos=run.OilTank>0 ? f.entityPool[run.OilTank].pos :
                        run.Oil!=null ? run.Oil.Position : run.Maker!=0 ? f.entityPool[run.Maker].pos :
                        box!=null ? f.entityPool[box.Entity].pos : run.Finished!=null ? run.Finished.Position :
                        run.Diamond!=null ? run.Diamond.Box.pos :
                        run.Inlet!=null ? run.Inlet.Position : target.Position;
                    if ((pos-player.position).sqrMagnitude>64)
                    {
                        SurfaceWalkMap.Path path;
                        if(!SurfaceWalk.PollPickup(player,pos,5f,out path))
                        {
                            moving=true;
                            Status=LayoutPlanner.ItemName(target.Item)+" 연구 원료 보급 경로 조사 중";
                            return true;
                        }
                        if (path==null) return false;
                        run.Walk=new SurfaceWalk(player,path,pos,5,8);
                        moving=true;
                        Status=LayoutPlanner.ItemName(run.Product)+" 생산 재개 · "+LayoutPlanner.ItemName(target.Item)+
                            (run.Finished!=null ? " 막힌 출력에서 완제품 수거 중" : box==null ? " 생산 연구소로 운반 중" : " 재고 수거 중");
                        return true;
                    }
                    if (run.Processors)
                    {
                        var m=f.factorySystem.assemblerPool[f.entityPool[target.Entity].assemblerId];
                        if (!FilterReady(m) || !FactoryStock.MatrixPart(f,target.Entity)) return false;
                        if (run.Maker!=0)
                        {
                            int due=(int)Math.Min(deficit,SpareProcessors(f,run.Maker));
                            int paid=SurfaceOutlet.PickFinished(player,f,f.entityPool[run.Maker],1303,LDB.items.Select(1303),due);
                            if (paid<=0) return false;
                            Debug.Log("DSP Layout Planner site search: processor pickup tick="+tick+
                                " maker="+run.Maker+" units="+paid);
                            run.Maker=0;
                            continue;
                        }
                        int idx=Array.IndexOf(m.recipeExecuteData.requires,1303);
                        int load=ProcessorLoad(deficit,m.served[idx],m.recipeExecuteData.requireCounts[idx],
                            player.package.GetItemCount(1303),FactoryStock.InstallationNeeds(f).Due(1303));
                        if (load<=0) return false;
                        int put=AutoBuilder.InsertCarriedCargo(player,target.Entity,1303,load);
                        Debug.Log("DSP Layout Planner site search: processor delivery tick="+tick+
                            " target="+target.Entity+" units="+put);
                        if (put>0) lastProcessorReceipt=tick;
                    nextProcessorDelivery=tick+(finishGreenSince>0 && LocalGreenWindow(tick,lastProcessorReceipt,
                        finishGreenSince,deficit,history.dysonNodeLatitude) ? 600 : 1800);
                        return put>0;
                    }
                    if (box!=null)
                    {
                        int take=Math.Min(run.Amount,StudyCargo.CampaignRoom(player,LDB.items.Select(target.Item)));
                        int collected;
                        if (run.MatrixParcel)
                        {
                            int allowed=Math.Min(take,SpareMatrixBox(f,box));
                            var store=box.Find(f);
                            if (allowed<=0 || store==null) return false;
                            int was=store.GetItemCount(box.Item);
                            int carried=player.package.GetItemCount(box.Item);
                            collected=MallStock.Transfer(store,player.package,box.Item,allowed);
                            FactoryStock.Collected(f,store,box.Item,collected);
                            if (was-store.GetItemCount(box.Item)!=collected ||
                                player.package.GetItemCount(box.Item)-carried!=collected)
                            { feedQuarantined=true; return false; }
                            if (box.Item==1202 && collected>0 && RemoteIndustry.Current!=null)
                                RemoteIndustry.Current.LocalRoutes.TookCoils(box.Entity);
                            Debug.Log("DSP Layout Planner site search: matrix parcel tick="+tick+
                                " source="+box.Entity+" item="+box.Item+" units="+collected);
                        }
                        else collected=take>0 ? MallStock.Take(player,box,take) : 0;
                        if (collected<=0) return false;
                        run.Receipt.Source="store";
                        run.Receipt.Origin=box.Entity;
                        run.Receipt.Collected=collected;
                        run.Amount=collected;
                        run.Source=null;
                        continue;
                    }
                    if (run.Diamond!=null)
                    {
                        var line=run.Diamond;
                        if (!line.Intact() || line.Machine.id!=target.Entity || target.Item!=1112 ||
                            FactoryStock.Generation(f,line.Box.id)!=run.DestinationGeneration ||
                            FactoryStock.Generation(f,line.Arm.id)<=0 || line.Store.GetItemCount(1112)>=10) return false;
                        int before=player.package.GetItemCount(1112),stored=line.Store.GetItemCount(1112);
                        int sent=MallStock.Transfer(player.package,line.Store,1112,Math.Min(run.Amount,run.Receipt.Collected));
                        feedQuarantined=before-player.package.GetItemCount(1112)!=sent || line.Store.GetItemCount(1112)-stored!=sent;
                        Debug.Log("DSP Layout Planner site search: diamond delivery tick="+tick+" target="+target.Entity+
                            " units="+sent+" balanced="+!feedQuarantined);
                        FactoryStock.Changed(f);
                        return sent>0;
                    }
                    if (run.OilTank>0)
                    {
                        if (target.Item!=1114 || !SharedShift || !FactoryStock.MatrixPart(f,target.Entity) ||
                            target.Generation!=FactoryStock.Generation(f,target.Entity) ||
                            target.Level!=history.TechState(active.ID).curLevel) return false;
                        run.Amount=AutoBuilder.DrawSurplus(player,f.entityPool[run.OilTank].tankId,1114,run.Amount);
                        if (run.Amount<=0) return false;
                        run.OilTank=0;
                        continue;
                    }
                    if (run.Oil!=null)
                    {
                        if (!FreeOil(f,run.Oil) || FactoryStock.Generation(f,run.Oil.EntityId)!=run.SourceGeneration ||
                            ReactorFuel.Room(player.package,LDB.items.Select(1114))<=0) return false;
                        int held=player.package.GetItemCount(1114);
                        run.Oil.Pickup(player,f,run.Amount);
                        run.Amount=player.package.GetItemCount(1114)-held;
                        if (run.Amount<=0) return false;
                        run.Oil=null;
                        continue;
                    }
                    if (run.RefillMachine)
                    {
                        var m=f.factorySystem.assemblerPool[f.entityPool[target.Entity].assemblerId];
                        bool copper=target.Item==1104 && (target.Recipe==6 || target.Recipe==53 && run.Product==6004);
                        bool turbine=target.Item==1202 && run.Product==6005 &&
                            DriveCoils(target.Recipe,m.served,m.produced[0]);
                        bool oil=target.Item==1114 && (target.Recipe==23 || target.Recipe==25 && run.Product==6005);
                        int index=Array.IndexOf(m.recipeExecuteData.requires,target.Item);
                        if (feedQuarantined || !FactoryStock.MatrixPart(f,target.Entity) ||
                            !copper && !turbine && !oil && (target.Item!=1115 || target.Recipe!=36) || m.recipeId!=target.Recipe ||
                            m.served==null || index<0 || m.served.Length<=index ||
                            target.Level!=history.TechState(active.ID).curLevel) return false;
                        int old=m.served[index];
                        int available=FactoryExpansion.FreeForMatrix(Math.Min(run.Amount,40),player.package.GetItemCount(target.Item),
                            (int)Math.Min(int.MaxValue,FactoryStock.InstallationNeeds(f).Due(target.Item)));
                        if (available<=0) return false;
                        AutoBuilder.CargoReceipt payment;
                        int count=AutoBuilder.InsertCarriedCargoWithReceipt(player,target.Entity,target.Item,available,out payment);
                        if (!payment.Balanced || m.served[index]-old!=count) feedQuarantined=true;
                        if (turbine && count>0 && !feedQuarantined)
                            turbineServiceUntil=TurbineRelease(tick,expansion.ConversionConnected,count,payment.Balanced);
                        Debug.Log("DSP Layout Planner site search: "+(turbine ? (target.Recipe==97 ? "motor coil" : "turbine coil") : copper ? "copper" : oil ? "oil" : "plastic")+" delivery tick="+tick+
                            " target="+target.Entity+" units="+count+" balanced="+!feedQuarantined);
                        return count>0;
                    }
                    if (run.Motor || run.Crystal)
                    {
                        var machine=f.factorySystem.assemblerPool[f.entityPool[target.Entity].assemblerId];
                        if (feedQuarantined || !FactoryStock.MatrixPart(f,target.Entity) ||
                            machine.recipeId!=(run.Motor ? 97 : 26) || machine.served.Length!=(run.Motor ? 3 : 2) ||
                            machine.recipeExecuteData.requires[0]!=target.Item) return false;
                        int item=target.Item;
                        if (run.Crystal && run.Maker!=0)
                        {
                            int due=(int)Math.Min(deficit,SpareCrystals(f,run.Maker));
                            int paid=SurfaceOutlet.PickFinished(player,f,f.entityPool[run.Maker],item,LDB.items.Select(item),due);
                            if (paid<=0) return false;
                            Debug.Log("DSP Layout Planner site search: crystal pickup tick="+tick+
                                " maker="+run.Maker+" units="+paid);
                            run.Maker=0;
                            continue;
                        }
                        int held=player.package.GetItemCount(item);
                        long committed=FactoryStock.InstallationNeeds(f).Due(item);
                        int n=run.Motor ? MotorParcel(held,committed,(int)Math.Min(5L,deficit),
                            Math.Min(machine.served[1],machine.served[2])) :
                            (int)Math.Min(10L,Math.Min(deficit,held-committed));
                        if (n<=0) return false;
                        int before=machine.served[0];
                        AutoBuilder.CargoReceipt cargo;
                        int bound=ResearchSupply.DeliveryBatch;
                        if (n>0 && run.Motor && item==1101 && target.Recipe==97 && SharedShift &&
                            expansion.ConversionConnected>0 && history.dysonNodeLatitude<15)
                        {
                            bound=MotorTopUp(held,committed,deficit,LDB.items.Select(item).StackSize);
                            n=bound;
                        }
                        int moved=AutoBuilder.PayMachine(player,target.Entity,item,n,bound,out cargo);
                        if (!cargo.Balanced || machine.served[0]-before!=moved) feedQuarantined=true;
                        Debug.Log("DSP Layout Planner site search: "+(run.Motor ? "motor" : "crystal")+
                            " delivery tick="+tick+" target="+target.Entity+" units="+moved+" balanced="+!feedQuarantined);
                        if (run.Motor)
                        {
                            if (moved>0 && !feedQuarantined)
                                turbineServiceUntil=TurbineRelease(tick,expansion.ConversionConnected,moved,cargo.Balanced);
                            nextMotorTrip=tick+(tick<turbineServiceUntil ? 480 : 1800);
                        }
                        else nextCrystalTrip=tick+(SharedShift ? 18000 : 1800);
                        return moved>0;
                    }
                    if(run.Finished!=null)
                    {
                        int paid=run.Finished.Collect(player,run.Amount);
                        if(paid<=0) return false;
                    run.Receipt.Source=run.Finished.PickupKind;
                    run.Receipt.Origin=run.Finished.PickupEntity;
                    run.Receipt.Collected=paid;
                        Debug.Log("DSP study recovery: tech="+active.ID+" item="+target.Item+" collected="+paid+" tick="+tick);
                        run.Finished=null;
                        run.Amount=paid;
                        continue;
                    }
                    if(run.Inlet!=null)
                    {
                        if(player.package.GetItemCount(target.Item)<=FactoryStock.InstallationNeeds(f).Due(target.Item) ||
                            !AutoBuilder.DeliverToInlet(player,target,run.Inlet)) return false;
                        Status=LayoutPlanner.ItemName(run.Product)+" 생산 재개 · 기존 분류기 벨트에 "+
                            LayoutPlanner.ItemName(target.Item)+" 1개 보충";
                    nextBufferCheck=tick+60;
                    return true;
                    }
                var unit=f.factorySystem.labPool[target.Lab];
                int slot=Array.IndexOf(unit.recipeExecuteData.requires,target.Item);
                if(slot<0 || unit.served==null || slot>=unit.served.Length) return false;
                var receipt=run.Receipt;
                receipt.Destination=target.Entity;
                receipt.BagBefore=player.package.GetItemCount(target.Item);
                if (receipt.Collected>receipt.BagBefore)
                {
                    Debug.Log("DSP Layout Planner site search: parcel shrunk tick="+tick+" item="+target.Item+
                        " collected="+receipt.Collected+" carried="+receipt.BagBefore+" source="+receipt.Source);
                    receipt.Collected=receipt.BagBefore;
                    if (receipt.Collected==0) return false;
                }
                receipt.LabBefore=unit.served[slot];
                int budget=FactoryExpansion.FreeForMatrix(run.Amount,receipt.BagBefore,
                    expansion.BandClaim(target.Item));
                int delivered=FeedMatrix(player,target,deficit,budget);
                    if (delivered==0) return false;
                    Debug.Log("DSP Layout Planner site search: matrix rescue tick="+tick+" lab="+target.Entity+
                        " item="+target.Item+" units="+delivered);
                    if (Support!=null)
                    {
                    receipt.Delivered=delivered;
                    receipt.BagAfter=player.package.GetItemCount(target.Item);
                    receipt.LabAfter=unit.served[slot];
                    Support.MatrixReceipt=receipt;
                        Support.Event="matrix-rescue";
                        Support.EventItem=target.Item;
                    }
                    Status=LayoutPlanner.ItemName(run.Product)+" 생산 연구소에 "+LayoutPlanner.ItemName(target.Item)+" "+delivered+"개 보충";
                    nextDeliveryCheck=tick+60;
                    return true;
                }
                return false;
            }
            catch (ProductionSiteUnavailable) { return false; }
            finally
            {
                if (!moving)
                {
                    run.Dispose();
                    matrixRun=null;
                    matrixScanAt=tick+600;
                    // The site that was left gets its share of the time before the next walk.
                    if ((run.Product==6001 || run.Product==6002) && !run.Bulk && target!=null && target.Lab>0 && (HasSiteWork ||
                        labBuilder!=null || research!=null && research.HasCommittedConstruction))
                        matrixScanAt=Math.Max(matrixScanAt,tick+BuildingTurn(tick-run.Since));
                }
            }
        }
    }
}
