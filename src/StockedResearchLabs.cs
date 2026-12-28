using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace DspLayoutPlanner
{
    internal sealed partial class ResearchLab
    {
        private long nextArmCount;
        private int sharedWorkers;
        // Furthest gate reached in the current technology, retained for offline timing probes.
        private int expansionTopic;
        internal int ExpansionGate { get; private set; }
        private void CapacityGate(int gate)
        {
            int code=GameMain.history.currentTech;
            if(code!=expansionTopic) { expansionTopic=code; ExpansionGate=0; }
            ExpansionGate=Math.Max(ExpansionGate,gate);
        }

        private sealed class StudyActivity
        {
            internal int Tech, Level, WarmLab;
            internal long Tick, Hashes, LastPulse = -1, WarmUntil;
        }

        private static readonly ConditionalWeakTable<PlanetFactory,StudyActivity> Activity =
            new ConditionalWeakTable<PlanetFactory,StudyActivity>();

        internal static void ObserveResearch(PlanetFactory factory, TechProto tech)
        {
            var history = GameMain.history;
            if (factory == null || tech == null || history.currentTech != tech.ID) return;
            var state = history.TechState(tech.ID);
            long tick = GameMain.gameTick;
            var sample = Activity.GetValue(factory, f => new StudyActivity());
            if (sample.Tech != tech.ID || sample.Level != state.curLevel || tick < sample.Tick || state.hashUploaded < sample.Hashes)
            {
                sample.Tech = tech.ID;
                sample.Level = state.curLevel;
                sample.Tick = tick;
                sample.Hashes = state.hashUploaded;
                sample.LastPulse = -1;
                sample.WarmLab = 0;
            }
            else if (tick > sample.Tick)
            {
                if (state.hashUploaded > sample.Hashes) sample.LastPulse=tick;
                sample.Hashes = state.hashUploaded;
                sample.Tick = tick;
            }
        }

        internal bool CanExpandResearch(TechProto tech)
        {
            if (tech==null || GameMain.history.currentTech!=tech.ID) return false;
            ObserveResearch(factory,tech);
            var sample=Activity.GetValue(factory,f=>new StudyActivity());
            double power=FactorySurvey.NetworkFraction(factory.powerSystem,factory.factorySystem.labPool[labId].pcId,Entity);
            // Whole hashes may land on distinct ticks on a partially served power grid.
            long interval=(long)Math.Ceiling(1.0/Math.Max(0.1,power))+1;
            return sample.LastPulse>=0 && GameMain.gameTick-sample.LastPulse<=interval && Researching(tech.ID) &&
                (StorageEntity == 0 || ResearchReaders(factory,StorageEntity,0,tech.ID) > 0) &&
                FindStarvedDepot(AutomationActor.Current,tech) == null && FindUnpoweredStandalone(AutomationActor.Current,tech) == null;
        }

        internal bool AwaitingFirstStudyPulse(Player player, TechProto tech)
        {
            if (tech==null || GameMain.history.currentTech!=tech.ID || !tech.IsLabTech || StorageEntity==0 ||
                !Working() || tech.Items==null || tech.Items.Length==0) return false;
            ObserveResearch(factory,tech);
            var sample=Activity.GetValue(factory,f=>new StudyActivity());
            if (sample.LastPulse>=0 && Researching(tech.ID)) return false;
            long tick=GameMain.gameTick;
            if (sample.WarmLab==Entity && tick>=sample.WarmUntil) return false;
            long window=Math.Min(DysonForecast.HashesRemaining(tech,GameMain.history.TechState(tech.ID)),
                ResearchSupply.FundedHashes(tech.ItemPoints,i=>Points(tech.Items[i])));
            if (window<=0) return false;
            if (sample.WarmLab==Entity) return true;
            var sorter=factory.factorySystem.inserterPool[sorterId];
            double service=FactorySurvey.NetworkFraction(factory.powerSystem,sorter.pcId,sorter.entityId);
            if (sorter.stt<=0 || service<0.1 || SharedWorkers()==0) return false;
            // Native UpdateNeedsResearch stops requesting a color at 36,000 points.
            // One unfiltered arm may deliver ten cubes of each earlier color first.
            double cycleTicks=sorter.stt/(5000.0*service);
            long wait=(long)Math.Ceiling((10*(tech.Items.Length-1)+2)*cycleTicks)+60;
            int workers=Math.Max(1,SharedWorkers());
            double possibleGain=window/(double)(Math.Max(1,GameMain.history.techSpeed)*workers*(workers+1));
            if (possibleGain<=wait || player.package.GetItemCount(factory.entityPool[Entity].protoId)<=0) return false;
            sample.WarmLab=Entity;
            sample.WarmUntil=tick+wait;
            return true;
        }

        // Score only payable local balances. A fraction below the price of
        // one hash cannot make a lab a better destination. Prefer the last
        // tier on ties, then remain at the same reader for the next pickup.
        internal static int LocalPriority(int[] colors,int[] prices,long[] local)
        {
            int present=0,highest=0;
            for (int i=0;i<colors.Length;i++)
            {
                if (prices[i]<=0 || local[i]<prices[i]) continue;
                present++;
                highest=Math.Max(highest,colors[i]-6000);
            }
            return 8*present+highest;
        }

        // Deliver directly to the powered floor. A chest with two unfiltered
        // sorters cannot promise either arm the complementary color.
        internal bool DirectStudy(int topic) { return directTopic>0 && directTopic==topic; }
        internal bool PreviousDelivery(int topic) { return directTopic>0 && directTopic!=topic; }
        private int directTopic;
        private long directGeneration;
        private static readonly ConditionalWeakTable<PlanetFactory,Dictionary<int,long>> missedFloors =
            new ConditionalWeakTable<PlanetFactory,Dictionary<int,long>>();
        private int approaches;
        private static bool Missed(PlanetFactory f,int id)
        {
            Dictionary<int,long> retry;
            long until;
            return missedFloors.TryGetValue(f,out retry) && retry.TryGetValue(id,out until) &&
                GameMain.gameTick<until;
        }

        // A tower can be in reach of its base but out of reach of every
        // walkable stand. Do not reissue the same walk indefinitely.
        internal static bool FloorReachable(float vertical2,int tries)
        {
            return vertical2<=64-16 && tries<2;
        }

        internal bool ApproachFloor(long tick)
        {
            if (FloorReachable(0,approaches++)) return true;
            missedFloors.GetOrCreateValue(factory)[Entity]=tick+18000;
            Received();
            return false;
        }

        internal bool AssignedReader(int topic)
        {
            return DirectStudy(topic) && directGeneration>0 && ReadyFor(topic) && (Buffered || !Missed(factory,Entity)) &&
                FactoryStock.Generation(factory,Entity)==directGeneration && (!Buffered || IntactBuffer());
        }

        internal static ResearchLab DirectReader(Player player,TechProto tech,long remaining,ResearchLab previous)
        {
            return ParallelReader(player,tech,remaining,previous,false);
        }

        // Prefer a paid research depot. One unfiltered box can serve several
        // stacks. A stack's upper floors are consumers, never delivery addresses.
        private long bufferGeneration, armGeneration;
        internal bool Buffered { get { return bufferGeneration>0; } }
        private bool IntactBuffer()
        {
            return Buffered && FactoryStock.Generation(factory,StorageEntity)==bufferGeneration &&
                FactoryStock.Generation(factory,factory.factorySystem.inserterPool[sorterId].entityId)==armGeneration;
        }

        internal static ResearchLab BufferedReader(Player player,TechProto tech,ResearchLab previous)
        {
            if (previous!=null && previous.Buffered && previous.AssignedReader(tech.ID) &&
                previous.SharedWorkers()>=3) return previous;
            var f=player.factory;
            var sys=f.factorySystem;
            ResearchLab best=null;
            int bestHeight=0;
            for (int i=1;i<sys.inserterCursor;i++)
            {
                var arm=sys.inserterPool[i];
                if (arm.id!=i || arm.pickTarget<=0 || arm.insertTarget<=0 || arm.filter!=0 || arm.bidirectional ||
                    f.entityPool[arm.pickTarget].storageId<=0 || f.entityPool[arm.insertTarget].labId<=0) continue;
                int id=f.entityPool[arm.insertTarget].labId;
                var unit=sys.labPool[id];
                if (unit.id!=id || !unit.researchMode || unit.techId!=tech.ID || unit.nextLabId<=0 ||
                    LabStack.BaseEntity(f,unit.entityId)!=unit.entityId) continue;
                var reader=new ResearchLab(f,id,arm) { directTopic=tech.ID,
                    directGeneration=FactoryStock.Generation(f,unit.entityId),
                    bufferGeneration=FactoryStock.Generation(f,arm.pickTarget),
                    armGeneration=FactoryStock.Generation(f,arm.entityId) };
                if (!reader.Buffered || reader.armGeneration==0 || !reader.AssignedReader(tech.ID) ||
                    reader.SharedWorkers()<3) continue;
                int height=LabStack.Members(sys,id).TakeWhile(u=>u.researchMode && u.techId==tech.ID &&
                    Powered(f.powerSystem,u.pcId) && FactoryStock.Generation(f,u.entityId)>0).Count();
                if (height>=2 && height>bestHeight) { best=reader; bestHeight=height; }
            }
            return best;
        }

        // Quote each color against its own unpaid balance. A belt-only
        // complement can be present in a tower but absent from the chest.
        internal static Dictionary<int,int> BufferBill(int[] colors,int[] prices,long remaining,int speed,
            long[] chest,long[] committed,Func<int,long> available,Func<int,long> room)
        {
            return TowerBill(colors,prices,remaining,speed,chest,committed,available,room,false);
        }
        internal bool DryTower(TechProto tech)
        {
            return !LabStack.Members(factory.factorySystem,labId).Any(u=>u.researchMode && u.techId==tech.ID && u.replicating);
        }
        // Red cubes alone do not continue a study which is short of yellow.
        // At least one floor must hold every color after this parcel.
        internal bool Completes(TechProto tech,StorageComponent store,Dictionary<int,int> cargo)
        {
            var system=factory.factorySystem;
            for(int i=1;i<system.inserterCursor;i++)
            {
                var arm=system.inserterPool[i];
                if(arm.id!=i || arm.pickTarget!=StorageEntity || arm.insertTarget<=0 || arm.insertTarget>=factory.entityCursor ||
                    arm.filter!=0 || arm.bidirectional) continue;
                int id=factory.entityPool[arm.insertTarget].labId;
                if(id<=0 || id>=system.labCursor) continue;
                foreach(var unit in LabStack.Members(system,id))
                {
                    if(unit.matrixServed==null || unit.techId!=tech.ID || !unit.researchMode) continue;
                    bool whole=true;
                    for(int j=0;whole && j<tech.Items.Length;j++)
                    {
                        int units, color=Array.IndexOf(LabComponent.matrixIds,tech.Items[j]);
                        cargo.TryGetValue(tech.Items[j],out units);
                        long points=3600L*(store.GetItemCount(tech.Items[j])+units);
                        if(color>=0 && color<unit.matrixServed.Length) points+=unit.matrixServed[color];
                        whole=points>=tech.ItemPoints[j];
                    }
                    if(whole) return true;
                }
            }
            return false;
        }
        internal static Dictionary<int,int> TowerBill(int[] colors,int[] prices,long remaining,int speed,
            long[] chest,long[] committed,Func<int,long> available,Func<int,long> room,bool dry)
        {
            if (remaining<=0 || speed<=0 || prices.Any(p=>p<=0)) return null;
            long funded=ResearchSupply.FundedHashes(prices,i=>chest[i]);
            if (funded>=Math.Min(remaining,4L*3600*speed)) return null;
            var bill=new Dictionary<int,int>();
            for (int i=0;i<colors.Length;i++)
            {
                long due=ResearchSupply.ItemsNeeded(remaining,prices[i],committed[i]);
                long stock=Math.Min(room(colors[i]),available(colors[i]));
                if (!dry && stock<=0 && committed[i]<prices[i]) return null;
                if (stock<due && committed[i]>=prices[i] && (!dry || chest[i]>=prices[i])) continue;
                int units=(int)Math.Min(due,stock);
                if (units>0) bill.Add(colors[i],units);
            }
            return bill.Count==0 ? null : bill;
        }

        // Blue can enter the base by its own belt, bypassing the chest.
        // Only price a short refill against a working inlet and a receipt
        // on this exact floor. Nothing on another floor funds this quote.
        private long[] ReaderBalances(TechProto tech,StorageComponent store)
        {
            var chest=tech.Items.Select(id=>3600L*store.GetItemCount(id)).ToArray();
            if(tech.ID!=1605 || !Buffered) return chest;
            int blue=Array.IndexOf(tech.Items,6001);
            var unit=factory.factorySystem.labPool[labId];
            if(blue<0 || unit.matrixServed==null || unit.matrixServed.Length==0 ||
                unit.matrixServed[0]<3600 || unit.techId!=tech.ID) return chest;
            double rate=FeedRate(6001);
            if(rate>0) chest[blue]+=unit.matrixServed[0]+3600L*(long)Math.Min(120,6*rate);
            return chest;
        }

        private Dictionary<int,int> BufferQuote(Player player,TechProto tech,long remaining)
        {
            if (!AssignedReader(tech.ID) || GameMain.history.currentTech!=tech.ID ||
                GameMain.history.techQueueLength!=1 || SharedWorkers()<3) return null;
            return SharedBill(player,tech,remaining);
        }

        private Dictionary<int,int> SharedBill(Player player,TechProto tech,long remaining)
        {
            var store=factory.factoryStorage.storagePool[factory.entityPool[StorageEntity].storageId];
            int count=tech.Items.Length;
            int speed=SharedWorkers()*Math.Max(1,GameMain.history.techSpeed);
            bool dry=DryTower(tech);
            var chest=dry ? tech.Items.Select(id=>3600L*store.GetItemCount(id)).ToArray() : ReaderBalances(tech,store);
            if (ResearchSupply.FundedHashes(tech.ItemPoints,k=>chest[k])>=Math.Min(remaining,14400L*speed)) return null;
            long packed=tech.Items.Sum(id=>(long)player.package.GetItemCount(id));
            var committed=dry ? MatchedPoints(tech,store) : DepotPoints(tech,store);
            var cargo=TowerBill(tech.Items,tech.ItemPoints,remaining,speed,chest,dry ? committed : InletCoverage(tech,remaining,committed),
                id=>{
                    int held=player.package.GetItemCount(id);
                    long share=(packed+ReactorFuel.Room(player.package,LDB.items.Select(id)))/count;
                    return Math.Max(held,Math.Min(held+(long)MallStock.CollectableOutside(factory,id,StorageEntity),share));
                },
                id=>ReactorFuel.Room(store,LDB.items.Select(id))/count,dry);
            return cargo!=null && dry && !Completes(tech,store,cargo) ? null : cargo;
        }

        internal static double HashGain(int[] price,long[] local,int[] cargo,long remaining,double ticks)
        {
            if (remaining<=0 || !(ticks>0) || double.IsInfinity(ticks) || price.Length==0 ||
                price.Length!=local.Length || price.Length!=cargo.Length || price.Any(p=>p<=0)) return 0;
            long before=remaining, after=remaining;
            for (int i=0;i<price.Length;i++)
            {
                if (cargo[i]<0 || local[i]<0) return 0;
                before=Math.Min(before,local[i]/price[i]);
                after=Math.Min(after,(local[i]+3600L*cargo[i])/price[i]);
            }
            return (after-before)/ticks;
        }

        private int marginalColor, secondColor, quoteLevel;
        private bool matched;
        private bool pinned;
        internal bool Pinned { get { return pinned; } }
        internal void Received() { pinned=false; marginalColor=secondColor=0; approaches=0; }

        // Price the chest separately from every floor. Do not distribute
        // other readers' internal points or assume that a shared sorter
        // will deliver to a particular floor.
        private double TripValue(Player player,TechProto tech,long remaining,Dictionary<int,int> bill)
        {
            if (bill==null || bill.Count==0) return 0;
            var at=player.position;
            double seconds=1;
            float speed=Math.Max(.1f,player.mecha.walkSpeed);
            var cargo=new int[tech.Items.Length];
            foreach (var part in bill)
            {
                int due=part.Value-player.package.GetItemCount(part.Key);
                if (due>0)
                {
                    var boxes=MallStock.In(factory).Where(b=>b.Item==part.Key && b.Entity!=StorageEntity &&
                        !SurfaceWalk.UnreachableDepot(factory,b.Entity) && FactoryStock.Generation(factory,b.Entity)>0)
                        .OrderBy(b=>(factory.entityPool[b.Entity].pos-player.position).sqrMagnitude);
                    foreach (var box in boxes)
                    {
                        int spare=box.PickupCount(factory);
                        if (spare<=0 || box.Exports>0 && spare<12) continue;
                        var target=factory.entityPool[box.Entity].pos;
                        if ((at-target).sqrMagnitude>64 && SurfaceWalk.RejectedPickup(player,target,5f)) continue;
                        seconds+=1+Math.Max(0,SurfaceGround.ArcLength(factory.planet,at,target)-8)/speed;
                        at=target;
                        due-=spare;
                        if (due<=0) break;
                    }
                    if (due>0) return 0;
                }
                cargo[Array.IndexOf(tech.Items,part.Key)]=part.Value;
            }
            var destination=StoragePosition;
            if (!Buffered)
            {
                int bottom=LabStack.BaseEntity(factory,Entity);
                if (bottom<=0) return 0;
                destination=factory.entityPool[bottom].pos;
            }
            if ((destination-at).sqrMagnitude>64 && SurfaceWalk.RejectedPickup(player,destination,6f)) return 0;
            seconds+=Math.Max(0,SurfaceGround.ArcLength(factory.planet,at,destination)-6)/speed;
            var balances=tech.Items.Select(Points).ToArray();
            if (Buffered)
            {
                var store=factory.factoryStorage.storagePool[factory.entityPool[StorageEntity].storageId];
                bool dry=DryTower(tech);
                balances=dry ? MatchedPoints(tech,store) : DepotPoints(tech,store);
                if(!dry && tech.ID==1605)
                {
                    var direct=ReaderBalances(tech,store);
                    for(int i=0;i<balances.Length;i++) balances[i]=Math.Max(balances[i],direct[i]);
                }
                // Only a ranking credit. Never spend these points in a lab.
                for (int i=0;i<balances.Length;i++)
                    if (cargo[i]==0 && balances[i]>=tech.ItemPoints[i]) balances[i]=remaining*tech.ItemPoints[i];
            }
            balances=InletCoverage(tech,remaining,balances);
            return HashGain(tech.ItemPoints,balances,cargo,remaining,60*seconds);
        }

        internal static ResearchLab FundedReader(Player player,TechProto tech,long remaining,
            ResearchLab previous,ResearchLab buffer)
        {
            var f=player.factory;
            int level=GameMain.history.TechState(tech.ID).curLevel;
            if (previous!=null && previous.pinned && previous.quoteLevel==level && previous.AssignedReader(tech.ID) &&
                previous.TripValue(player,tech,remaining,previous.MixedDelivery(player,tech,remaining))>0) return previous;
            if (previous!=null) previous.Received();
            var sys=f.factorySystem;
            double best=buffer==null ? 0 : buffer.TripValue(player,tech,remaining,buffer.BufferQuote(player,tech,remaining));
            if (best>0) { buffer.pinned=true; buffer.quoteLevel=level; return buffer; }
            ResearchLab winner=null;
            for (int i=1;i<sys.labCursor;i++)
            {
                var u=sys.labPool[i];
                if (u.id!=i || !u.researchMode || u.techId!=tech.ID || u.matrixServed==null ||
                    u.matrixIncServed==null || u.replicating || FactoryStock.Generation(f,u.entityId)<=0 ||
                    !Powered(f.powerSystem,u.pcId)) continue;
                int bottom=LabStack.BaseEntity(f,u.entityId);
                if (bottom<=0 || Missed(f,u.entityId) ||
                    !FloorReachable((f.entityPool[bottom].pos-f.entityPool[u.entityId].pos).sqrMagnitude,0) ||
                    !LabStack.Members(sys,f.entityPool[bottom].labId).Any(l=>l.id==i)) continue;
                var reader=new ResearchLab(f,i,default(InserterComponent)) { directTopic=tech.ID,
                    directGeneration=FactoryStock.Generation(f,u.entityId),quoteLevel=level };
                var local=tech.Items.Select(reader.Points).ToArray();
                var absent=Enumerable.Range(0,local.Length).Where(k=>local[k]<tech.ItemPoints[k]).ToArray();
                if (absent.Length!=1)
                {
                    var owner=RemoteIndustry.Current;
                    if (absent.Length!=2 || owner==null || !owner.Scaling || owner.Campaign==null ||
                        owner.Campaign.Controller==null || !owner.Campaign.Controller.CampaignStudy(tech.ID) ||
                        !(tech.Items.Contains(6003) && !GameMain.history.TechUnlocked(1142) ||
                          owner.Campaign.CrystalBridge && GameMain.history.TechUnlocked(1312))) continue;
                    reader.secondColor=tech.Items[absent[1]];
                }
                var scope=RemoteIndustry.Current;
                reader.matched=scope!=null && scope.Scaling && scope.Campaign!=null && scope.Campaign.Controller!=null &&
                    scope.Campaign.Controller.CampaignStudy(tech.ID) && tech.Items.Contains(6003) &&
                    !GameMain.history.TechUnlocked(1142);
                reader.marginalColor=tech.Items[absent[0]];
                double value=reader.TripValue(player,tech,remaining,reader.MixedDelivery(player,tech,remaining));
                if (value>best) { best=value; winner=reader; }
            }
            if (winner!=null) { winner.pinned=true; winner.quoteLevel=level; }
            return winner;
        }

        internal static bool JointDelivery(int colors,bool gas)
        {
            return colors>=3 || colors==2 && gas;
        }

        internal static ResearchLab ParallelReader(Player player,TechProto tech,long remaining,ResearchLab previous,
            bool parallel)
        {
            if (remaining<=0 || tech==null || !tech.IsLabTech || tech.Items==null || tech.Items.Length<2 ||
                tech.ItemPoints==null || tech.Items.Length!=tech.ItemPoints.Length ||
                tech.Items.Any(c=>c<6001 || c>6006) || tech.ItemPoints.Any(p=>p<=0)) return null;
            var f=player.factory;
            var sys=f.factorySystem;
            bool mixed=JointDelivery(tech.Items.Length,GameMain.history.TechUnlocked(1606)) && GameMain.history.TechUnlocked(1126) &&
                RemoteIndustry.Current!=null && RemoteIndustry.Current.Scaling;
            if (mixed && previous!=null && previous.AssignedReader(tech.ID) &&
                previous.MixedDelivery(player,tech,remaining)!=null) return previous;
            ResearchLab best=null;
            var seen=new bool[tech.Items.Length];
            int score=0;
            for(int i=1;i<sys.labCursor;i++)
            {
                var u=sys.labPool[i];
                if(u.id!=i || !u.researchMode || u.techId!=tech.ID || u.matrixServed==null ||
                    u.matrixIncServed==null || u.replicating ||
                    FactoryStock.Generation(f,u.entityId)<=0 || !Powered(f.powerSystem,u.pcId)) continue;
                int bottom=LabStack.BaseEntity(f,u.entityId);
                if (bottom<=0 || Missed(f,u.entityId) ||
                    (f.entityPool[bottom].pos-f.entityPool[u.entityId].pos).sqrMagnitude>64 ||
                    !LabStack.Members(sys,f.entityPool[bottom].labId).Any(l=>l.id==i)) continue;
                var lab=new ResearchLab(f,i,default(InserterComponent)) { directTopic=tech.ID, directGeneration=FactoryStock.Generation(f,u.entityId) };
                var local=tech.Items.Select(lab.Points).ToArray();
                for(int k=0;k<seen.Length;k++) seen[k]|=local[k]>=tech.ItemPoints[k];
                int rank=LocalPriority(tech.Items,tech.ItemPoints,local);
                if (ResearchSupply.FundedHashes(tech.ItemPoints,k=>local[k])>0)
                {
                    if (!parallel) return null;
                    continue;
                }
                // Empty floors still require a real MixedDelivery quote for
                // all colors. One already-paid floor must not block another.
                if (parallel || mixed) rank=Math.Max(1,rank);
                if (rank<=0) continue;
                if (previous!=null && previous.Entity==lab.Entity && previous.DirectStudy(tech.ID)) rank+=64;
                // A single blocked reader gets its missing complement first.
                // Leave the other carried colors available for its neighbors.
                if (!parallel && !mixed)
                {
                    var missing=Enumerable.Range(0,local.Length).Where(k=>local[k]<tech.ItemPoints[k]).ToArray();
                    if (missing.Length==1)
                    {
                        lab.marginalColor=tech.Items[missing[0]];
                        lab.quoteLevel=GameMain.history.TechState(tech.ID).curLevel;
                    }
                }
                if (rank<=score || lab.MixedDelivery(player,tech,remaining)==null) continue;
                best=lab;
                score=rank;
            }
            // Leave the opening depot running when every floor needs the
            // same color. Later tiers can bring the missing color straight
            // from a warehouse, even before it enters any reader.
            return mixed || seen.All(v=>v) || tech.Items.Any(id=>id>=6004) ? best : null;
        }

        internal static Dictionary<int,int> DirectBill(int[] colors,int[] price,long[] local,long remaining,
            Func<int,long> available)
        {
            var bill=new Dictionary<int,int>();
            for(int i=0;i<colors.Length;i++)
            {
                long room=Math.Max(0,(ResearchSupply.LabInputLimit-local[i])/3600);
                int units=(int)Math.Min(Math.Min(room,available(colors[i])),ResearchSupply.ItemsNeeded(remaining,price[i],local[i]));
                if (units<=0 && local[i]<price[i]) return null;
                if (units>0) bill.Add(colors[i],units);
            }
            return bill.Count==0 ? null : bill;
        }

        // Reuse the built input and output sorters. The top floor has to
        // inherit the actual base recipe and acceleration mode.
        internal static AutoBuilder RaiseMatrix(Player player,SurfaceOutlet[] known,int recipe,int cap)
        {
            var f=player.factory;
            var sys=f.factorySystem;
            var floors=Enumerable.Range(1,sys.labCursor-1).Select(i=>sys.labPool[i])
                .Where(l=>l.id>0 && (recipe==0 ? l.researchMode : !l.researchMode && l.recipeId==recipe) &&
                    FactoryStock.Generation(f,l.entityId)>0)
                .ToArray();
            if (floors.Length==0 || floors.Length>=cap) return null;
            foreach (var l in floors.Where(l=>l.nextLabId==0 && l.replicating && Powered(f.powerSystem,l.pcId)))
            {
                int root=LabStack.BaseEntity(f,l.entityId);
                if (root<=0 || FactoryStock.Generation(f,root)<=0) continue;
                var top=f.entityPool[l.entityId];
                var item=LDB.items.Select(top.protoId);
                var tower=LabStack.Members(sys,f.entityPool[root].labId).ToArray();
                if (tower.Length>=LabStack.HeightLimit(item.prefabDesc,GameMain.history) ||
                    tower.Any(x=>FactoryStock.Generation(f,x.entityId)<=0)) continue;
                var pos=top.pos+top.rot*item.prefabDesc.lapJoint;
                var unit=Preview(item,pos,top.rot,recipe==0 ? new[]{2,0} : LabStack.MatrixParameters(l.forceAccMode));
                unit.recipeId=recipe;
                unit.inputObjId=top.id;
                unit.inputFromSlot=LabStack.TopSlot;
                unit.inputToSlot=LabStack.BottomSlot;
                if (!SiteAvailable(f.planet,pos) || !LabStack.SupportAvailable(f,unit) ||
                    SurfaceGround.LabAt(f,pos,true)) continue;
                Vector3 stand; float distance;
                float reach=player.mecha.buildArea-2;
                if (!SurfaceGround.Survey(f.planet,player.position).TryApproach(f.entityPool[root].pos,8,out stand,out distance,
                    p=>(p-pos).sqrMagnitude<=reach*reach)) continue;
                var power=new SurfacePower(f.planet,GameMain.history,stockedStudy:true);
                long work; int cost;
                var grid=power.Plan(new[]{unit},f.entityPool[root].pos,stand,reach,out work,out cost);
                if (grid==null) continue;
                var parts=grid.Concat(new[]{unit}).ToArray();
                if (!LandingGround.Fits(f,parts)) continue;
                Debug.Log("DSP Layout Planner site search: study tick="+GameMain.gameTick+" raise="+recipe+
                    " base="+root+" floors="+tower.Length+" total="+floors.Length);
                return new AutoBuilder(parts,stand,"Matrix tower",known,1)
                    { StockedStudyPower=true, AsQuoted=true, MatrixProduction=recipe!=0 };
            }
            return null;
        }

        internal static ResearchLab FindStarvedDepot(Player player, TechProto tech)
        {
            return WaitingLabs(player,tech,true).FirstOrDefault();
        }

        internal static ResearchLab FindUnpoweredStandalone(Player player, TechProto tech)
        {
            return WaitingLabs(player,tech,false).FirstOrDefault();
        }

        internal static IEnumerable<ResearchLab> WaitingLabs(Player player, TechProto tech, bool powered,
            Func<ResearchLab,bool> useful = null)
        {
            if (player == null || tech == null || !tech.IsLabTech || GameMain.history.currentTech != tech.ID ||
                tech.Items == null || tech.Items.Length == 0) yield break;
            var factory = player.factory;
            var system = factory.factorySystem;
            var waiting = new List<ResearchLab>();
            var attached = new HashSet<int>();
            var filtered = new HashSet<int>();
            for (int i=1; i<system.inserterCursor; i++)
            {
                var arm = system.inserterPool[i];
                if (arm.id != i) continue;
                if (arm.pickTarget>0) attached.Add(arm.pickTarget);
                if (arm.insertTarget>0) attached.Add(arm.insertTarget);
                if (arm.insertTarget>0 && arm.pickTarget>0 && arm.filter>0 && !arm.bidirectional)
                    filtered.Add(arm.insertTarget);
                if (!powered || arm.filter != 0 || arm.bidirectional || arm.pickTarget <= 0 || arm.insertTarget <= 0 ||
                    factory.entityPool[arm.pickTarget].storageId <= 0) continue;
                int id = factory.entityPool[arm.insertTarget].labId;
                if (id <= 0) continue;
                var unit = system.labPool[id];
                if (unit.id != id || !unit.researchMode || unit.techId != tech.ID || unit.replicating || NativeColorReady(unit,tech)) continue;
                var candidate = new ResearchLab(factory,id,arm);
                if (candidate.Working() && candidate.SharedWorkers() > 0 &&
                    !waiting.Any(l=>l.Entity==candidate.Entity)) waiting.Add(candidate);
            }
            var upper = new HashSet<int>();
            for (int id=1;id<system.labCursor;id++)
                if (system.labPool[id].id==id && system.labPool[id].nextLabId>0) upper.Add(system.labPool[id].nextLabId);
            for (int id=1;id<system.labCursor;id++)
            {
                var lab = system.labPool[id];
                if (lab.id != id || !lab.researchMode || lab.replicating || lab.techId != 0 && lab.techId != tech.ID ||
                    upper.Contains(id) || powered && NativeColorReady(lab,tech) ||
                    Powered(factory.powerSystem,lab.pcId) != powered) continue;
                var candidate=new ResearchLab(factory,id,default(InserterComponent));
                if (attached.Contains(lab.entityId) && (!filtered.Contains(lab.entityId) ||
                    !tech.Items.Where((item,i)=>candidate.Points(item)<tech.ItemPoints[i]).Any(item=>!candidate.HasInputArm(item)))) continue;
                if (!waiting.Any(l=>l.Entity==lab.entityId)) waiting.Add(candidate);
            }
            SurfaceWalkMap routes = null;
            foreach (var lab in waiting.OrderBy(l => (l.StoragePosition - player.position).sqrMagnitude))
            {
                if (useful != null && !useful(lab)) continue;
                if ((lab.StoragePosition-player.position).sqrMagnitude > 64 &&
                    (!powered || lab.StorageEntity == 0 || SurfaceWalk.FasterPickupFlight(player,lab.StoragePosition) == null))
                {
                    if (routes == null) routes = SurfaceGround.Survey(factory.planet,player.position);
                    if (!routes.HasApproach(lab.StoragePosition,6)) continue;
                }
                yield return lab;
            }
        }

        private static bool NativeColorReady(LabComponent unit, TechProto tech)
        {
            if (unit.matrixServed == null) return false;
            for (int i=0;i<tech.Items.Length;i++)
            {
                int color=Array.IndexOf(LabComponent.matrixIds,tech.Items[i]);
                if (color<0 || color>=unit.matrixServed.Length || unit.matrixServed[color]<tech.ItemPoints[i]) return false;
            }
            return true;
        }

        internal bool HasInputArm(int item)
        {
            var system=factory.factorySystem;
            for (int i=1;i<system.inserterCursor;i++)
            {
                var arm=system.inserterPool[i];
                if (arm.id==i && arm.insertTarget==Entity && arm.pickTarget>0 && !arm.bidirectional &&
                    (arm.filter==item || arm.filter==0 && factory.entityPool[arm.pickTarget].storageId>0)) return true;
            }
            return FeedRate(item)>0;
        }

        internal static AutoBuilder PlanStarvedInput(Player player, TechProto tech, SurfaceOutlet[] sources,
            ResearchLab[] candidates, out ResearchLab target)
        {
            target = null;
            var factory = player.factory;
            var waiting = candidates.Where(l => l.StorageEntity == 0).ToArray();
            if (waiting.Length == 0) return null;
            var transfers = LDB.items.dataArray.Where(p => p != null && p.prefabDesc != null && p.prefabDesc.isInserter &&
                p.prefabDesc.inserterSTT > 0 && GameMain.history.ItemUnlocked(p.ID)).OrderBy(p => p.Grade).ThenBy(p => p.ID).ToArray();
            var budget = new ConstructionBudget(player,new SurfaceSupply(factory.planet,GameMain.history,sources));
            var map = SurfaceGround.Map(factory.planet,player.position);
            foreach (var source in MallStock.In(factory).Where(b => b.Exports > 0 && Array.IndexOf(tech.Items,b.Item) >= 0))
            {
                var box = factory.entityPool[source.Entity];
                var storage = factory.factoryStorage.storagePool[box.storageId];
                if (storage == null || storage.nextStorage != null || storage.previousStorage != null ||
                    storage.GetItemCount(source.Item) <= 0 || ResearchConsumers(factory,box.id,source.Item) == 0) continue;
                var outlets = LDB.items.Select(box.protoId).prefabDesc.slotPoses;
                double need = tech.ItemPoints[Array.IndexOf(tech.Items,source.Item)] * GameMain.history.techSpeed;
                foreach (var lab in waiting)
                {
                    var entity = factory.entityPool[lab.Entity];
                    var inlets = LDB.items.Select(entity.protoId).prefabDesc.slotPoses;
                    if ((entity.pos-box.pos).sqrMagnitude > 225 || outlets == null || inlets == null || lab.HasInputArm(source.Item)) continue;
                    for (int from=0;from<outlets.Length;from++)
                    {
                        bool output; int other, otherSlot;
                        factory.ReadObjectConn(box.id,from,out output,out other,out otherSlot);
                        if (other != 0) continue;
                        Vector3 start = box.pos + box.rot*outlets[from].position;
                        for (int to=0;to<inlets.Length;to++)
                        {
                            if (!lab.FreeInlet(entity.id,to)) continue;
                            Vector3 end = entity.pos + entity.rot*inlets[to].position;
                            Vector3 delta = end-start;
                            Vector3 direction = Vector3.ProjectOnPlane(delta,box.pos.normalized).normalized;
                            int span;
                            if (Vector3.Dot(direction,box.rot*outlets[from].forward) < 0.94f ||
                                Vector3.Dot(direction,entity.rot*inlets[to].forward) > -0.94f ||
                                !ResearchPort.TryFacilitySpan(factory.planet,box.pos,entity.pos,start,end,out span)) continue;
                            var sorter = transfers.FirstOrDefault(p=>LayoutPlanner.SorterPerMinute(p,span) >= need);
                            if (sorter == null) continue;
                            var arm = Preview(sorter,start,Quaternion.LookRotation(direction,box.pos.normalized),new[]{span});
                            arm.lpos2=end; arm.inputObjId=box.id; arm.inputFromSlot=from; arm.inputToSlot=1;
                            arm.outputObjId=entity.id; arm.outputToSlot=to; arm.filterId=source.Item;
                            Vector3 stand; float walk;
                            float reach=player.mecha.buildArea-2;
                            if (!map.TryApproach(start,6,out stand,out walk,p=>(p-start).sqrMagnitude<=reach*reach &&
                                (p-end).sqrMagnitude<=reach*reach)) continue;
                            var power = new SurfacePower(factory.planet,GameMain.history,stockedStudy:true);
                            long watts; int additions;
                            var grid=power.Plan(new[]{arm},start,stand,reach,out watts,out additions);
                            if (grid == null) continue;
                            var parts=grid.Concat(new[]{arm}).ToArray();
                            bool funded;
                            budget.Estimate(parts.GroupBy(p=>p.item.ID).ToDictionary(g=>g.Key,g=>g.Count()),out funded);
                            if (!funded) continue;
                            target=lab;
                            return new AutoBuilder(parts,stand,LayoutPlanner.ItemName(source.Item)+" 창고에서 기존 연구소로 분류기 연결",
                                sources,1,stockItem:source.Item,researchInlet:lab) { StockedStudyPower=true };
                        }
                    }
                }
            }
            return null;
        }

        internal void RefreshSharedWorkers() { nextArmCount = 0; }

        // All withdrawals from a shared research depot must serve native, unfiltered
        // research arms. A player can repurpose any sorter between planning passes.
        internal IEnumerable<long[]> ActiveAccounts(TechProto tech)
        {
            var sys=factory.factorySystem;
            for(int i=1;i<sys.labCursor;i++)
            {
                var unit=sys.labPool[i];
                if(unit.id!=i || !unit.researchMode || unit.techId!=tech.ID || unit.matrixServed==null ||
                    FactorySurvey.NetworkFraction(factory.powerSystem,unit.pcId,unit.entityId,0)<=0) continue;
                var credits=new long[tech.Items.Length];
                for(int k=0;k<credits.Length;k++)
                {
                    int color=Array.IndexOf(LabComponent.matrixIds,tech.Items[k]);
                    if(color>=0 && color<unit.matrixServed.Length) credits[k]=unit.matrixServed[color];
                }
                yield return credits;
            }
        }

        internal long[] DepotPoints(TechProto tech,StorageComponent store) { return CountPoints(tech,store,false); }

        // Cubes on different floors cannot pay for the same hash. With every
        // floor waiting for the color held by its neighbor, only complete
        // sets on one floor count as paid.
        internal long[] MatchedPoints(TechProto tech,StorageComponent store) { return CountPoints(tech,store,true); }

        private long[] CountPoints(TechProto tech,StorageComponent store,bool matched)
        {
            var system=factory.factorySystem;
            var sums=tech.Items.Select(id=>3600L*store.GetItemCount(id)).ToArray();
            var seen=new HashSet<int>();
            for(int i=1;i<system.inserterCursor;i++)
            {
                var arm=system.inserterPool[i];
                if(arm.id!=i || arm.pickTarget!=StorageEntity || arm.insertTarget<=0 || arm.insertTarget>=factory.entityCursor ||
                    arm.filter!=0 || arm.bidirectional) continue;
                int id=factory.entityPool[arm.insertTarget].labId;
                if(id<=0 || id>=system.labCursor || !system.labPool[id].researchMode || system.labPool[id].techId!=tech.ID) continue;
                int slot=Array.IndexOf(tech.Items,arm.itemId);
                if(slot>=0) sums[slot]+=3600L*arm.itemCount;
                foreach(var unit in LabStack.Members(system,id))
                {
                    if(!seen.Add(unit.id) || unit.matrixServed==null || unit.techId!=tech.ID || !unit.researchMode) continue;
                    var own=new long[tech.Items.Length];
                    for(int j=0;j<own.Length;j++)
                    {
                        int color=Array.IndexOf(LabComponent.matrixIds,tech.Items[j]);
                        if(color>=0 && color<unit.matrixServed.Length) own[j]=unit.matrixServed[color];
                    }
                    long sets=matched ? ResearchSupply.FundedHashes(tech.ItemPoints,k=>own[k]) : 0;
                    for(int j=0;j<own.Length;j++) sums[j]+=matched ? sets*tech.ItemPoints[j] : own[j];
                }
            }
            return sums;
        }

        internal int SharedWorkers()
        {
            if (StorageEntity == 0) return 0;
            if (GameMain.gameTick < nextArmCount) return sharedWorkers;
            nextArmCount = GameMain.gameTick + 60;
            var system = factory.factorySystem;
            var labs = new HashSet<int>();
            for (int i = 1; i < system.inserterCursor; i++)
            {
                var arm = system.inserterPool[i];
                if (arm.id != i || arm.pickTarget != StorageEntity) continue;
                int id = arm.insertTarget > 0 ? factory.entityPool[arm.insertTarget].labId : 0;
                if (id <= 0 || !system.labPool[id].researchMode || arm.filter != 0 || arm.bidirectional)
                    return sharedWorkers = 0;
                labs.Add(id);
            }
            return sharedWorkers = labs.Sum(id => LabStack.Members(system, id).Count());
        }

        internal long DeliveryWindow(Player player, TechProto tech, long remaining, int workers, int depot = -1)
        {
            long hashes = remaining;
            if (depot < 0) depot = StorageEntity;
            var box = depot == 0 ? null : factory.factoryStorage.storagePool[factory.entityPool[depot].storageId];
            for (int i = 0; i < tech.Items.Length; i++)
            {
                var item = LDB.items.Select(tech.Items[i]);
                int room = ReactorFuel.Room(player.package, item) / tech.Items.Length;
                long batch = Math.Min((long)item.StackSize * workers, room + player.package.GetItemCount(item.ID));
                long stored = box == null ? 0 : box.GetItemCount(item.ID);
                long space = box == null ? item.StackSize * (long)workers : ReactorFuel.Room(box, item) / tech.Items.Length;
                hashes = Math.Min(hashes, (stored + Math.Min(batch, space)) * 3600L / tech.ItemPoints[i]);
            }
            return hashes;
        }

        // Treat every eligible box as reachable for free. Even this optimistic
        // window must cover installation before asking for any walking routes.
        private long LabStock(Player player,TechProto tech,int item,StorageComponent stock)
        {
            long units=(stock==null ? 0 : stock.GetItemCount(item))+player.package.GetItemCount(item);
            if(AutomationActor.IsCompanion && player==AutomationActor.Current && stock!=null &&
                stock.entityId==StorageEntity && tech.Items.Length>1 && GameMain.history.currentTech==tech.ID)
            {
                // The companion can now bring complete prepaid cubes to this depot.
                // Keep the next one for onboard research and leave fractions intact.
                units+=Math.Max(0,player.mecha.lab.itemPoints.GetCount(item)/3600-1);
            }
            return units;
        }

        private double MaximumSaving(Player player, TechProto tech, long remaining, double workers, int depot, int arms)
        {
            var stock = depot == 0 ? null : factory.factoryStorage.storagePool[factory.entityPool[depot].storageId];
            long window = DeliveryWindow(player, tech, remaining, Math.Max(2, arms + 1), depot);
            if (window <= 0) return 0;
            long hashes = ResearchSupply.FundedHashes(tech.ItemPoints, i => {
                int item = tech.Items[i];
                long available = LabStock(player,tech,item,stock);
                if (available * 3600L < window * tech.ItemPoints[i])
                    available += MallStock.CollectableOutside(factory, item, depot);
                return available * 3600L;
            });
            return ResearchSupply.AdditionalLabMinutes(Math.Min(window, hashes), GameMain.history.techSpeed, workers, arms);
        }

        private double StockedSaving(Player player, TechProto tech, long remaining, double workers, Vector3 stand, int depot, int arms)
        {
            var stock = depot == 0 ? null : factory.factoryStorage.storagePool[factory.entityPool[depot].storageId];
            long window = DeliveryWindow(player, tech, remaining, Math.Max(2, arms + 1), depot);
            if (window <= 0) return 0;
            var boxes = MallStock.In(factory);
            var map = SurfaceGround.Survey(factory.planet, stand);
            var journeys = new List<Tuple<int,int,float>>[tech.Items.Length];
            long[] local = new long[tech.Items.Length];
            for (int i = 0; i < tech.Items.Length; i++)
            {
                int item = tech.Items[i], cost = tech.ItemPoints[i];
                local[i] = LabStock(player,tech,item,stock);
                long units = local[i];
                journeys[i] = new List<Tuple<int,int,float>>();
                foreach (var box in boxes.Where(b => b.Item == item && b.Entity != depot)
                    .OrderBy(b => (factory.entityPool[b.Entity].pos - stand).sqrMagnitude))
                {
                    if (units * 3600L >= window * cost) break;
                    int take = box.PickupCount(factory);
                    if (take <= 0 || box.Exports != 0 && take < 12) continue;
                    Vector3 position = factory.entityPool[box.Entity].pos, endpoint;
                    float distance = 0;
                    if ((position - stand).sqrMagnitude > 64 && !map.TryApproach(position, 6, out endpoint, out distance)) continue;
                    journeys[i].Add(Tuple.Create(box.Entity, take, distance));
                    units += take;
                }
                window = Math.Min(window, units * 3600L / cost);
                if (window == 0) return 0;
            }
            // Bill only stops used for the common, paid window. There is no credit for
            // future output, mecha item points, or points trapped inside another lab.
            var trips = new Dictionary<int,float>();
            for (int i = 0; i < tech.Items.Length; i++)
            {
                long needed = ResearchSupply.ItemsNeeded(window, tech.ItemPoints[i], local[i] * 3600);
                foreach (var stop in journeys[i])
                {
                    if (needed <= 0) break;
                    trips[stop.Item1] = stop.Item3;
                    needed -= stop.Item2;
                }
            }
            double minutes = ResearchSupply.AdditionalLabMinutes(window, GameMain.history.techSpeed, workers, arms);
            return minutes - trips.Values.Sum(d => 2.0 * d) / (60 * Math.Max(0.1f, player.mecha.walkSpeed));
        }

        // Follow every withdrawal from this warehouse. Its paid stock can go straight
        // to a second lab when its existing belt and all of its sorters feed only labs.
        private static int ResearchConsumers(PlanetFactory factory, int box, int filter)
        {
            return ResearchReaders(factory,box,filter,0);
        }

        private static int ResearchReaders(PlanetFactory factory, int box, int filter, int tech, int requiredLab = 0)
        {
            var sys = factory.factorySystem;
            if (sys == null || sys.inserterPool == null || sys.labPool == null || factory.entityPool == null ||
                factory.cargoTraffic == null || factory.cargoTraffic.beltPool == null) return 0;
            var labs = new HashSet<int>();
            var arms = sys.inserterPool.Take(sys.inserterCursor).Where(a => a.id > 0 && a.pickTarget > 0).ToLookup(a => a.pickTarget);
            var belts = factory.cargoTraffic.beltPool;
            foreach (var draw in arms[box])
            {
                if (draw.bidirectional || draw.filter != filter || draw.insertTarget <= 0) return 0;
                var target = factory.entityPool[draw.insertTarget];
                if (target.labId > 0 && sys.labPool[target.labId].researchMode) { labs.Add(target.labId); continue; }
                if (filter == 0 || target.beltId <= 0) return 0;
                var seen = new HashSet<int>(); bool used = false;
                for (int id = target.beltId; id != 0; id = belts[id].outputId)
                {
                    if (!seen.Add(id) || id >= factory.cargoTraffic.beltCursor || belts[id].id != id) return 0;
                    foreach (var pickup in arms[belts[id].entityId])
                    {
                        int lab = pickup.insertTarget > 0 ? factory.entityPool[pickup.insertTarget].labId : 0;
                        if (lab <= 0 || !sys.labPool[lab].researchMode || pickup.filter != filter || pickup.bidirectional) return 0;
                        labs.Add(lab); used = true;
                    }
                    bool output; int other, slot;
                    factory.ReadObjectConn(belts[id].entityId, 0, out output, out other, out slot);
                    if (output && other != 0 && (other < 0 || factory.entityPool[other].beltId == 0)) return 0;
                }
                if (!used) return 0;
            }
            if (requiredLab != 0 && !labs.Contains(requiredLab)) return 0;
            var readers = labs.SelectMany(id => LabStack.Members(sys, id)).ToArray();
            return tech == 0 || readers.All(unit => unit.techId == tech && unit.replicating &&
                Powered(factory.powerSystem,unit.pcId)) ? readers.Length : 0;
        }

        internal static bool CanShareStockPort(PlanetFactory factory, BuildPreview arm)
        {
            int id = arm.inputObjId;
            if (id <= 0 || id >= factory.entityCursor || factory.entityPool[id].id != id) return false;
            var entity = factory.entityPool[id];
            if (entity.storageId <= 0 || ResearchConsumers(factory,id,arm.filterId) <= 0) return false;
            var box = factory.factoryStorage.storagePool[entity.storageId];
            if (box == null || box.entityId != id || box.nextStorage != null || box.previousStorage != null) return false;
            var poses = LDB.items.Select(entity.protoId).prefabDesc.slotPoses;
            if (poses == null || arm.inputFromSlot < 0 || arm.inputFromSlot >= poses.Length ||
                (entity.pos + entity.rot * poses[arm.inputFromSlot].position - arm.lpos).sqrMagnitude > 0.05f) return false;
            bool output; int other, slot;
            factory.ReadObjectConn(id, arm.inputFromSlot, out output, out other, out slot);
            return other == 0;
        }

        internal AutoBuilder PlanFromStock(Player player, TechProto tech, SurfaceOutlet[] sources, long remaining,
            double workers, out BuildPreview planned)
        {
            planned = null;
            CapacityGate(1);
            if (!tech.IsLabTech || tech.Items == null || tech.Items.Length == 0 || tech.ItemPoints.Any(p => p <= 0) ||
                !CanExpandResearch(tech)) return null;
            CapacityGate(2);
            if (StorageEntity == 0)
            {
                if (tech.Items.Length == 1)
                foreach (var source in MallStock.In(factory).Where(b => b.Item == tech.Items[0] && b.Exports > 0)
                    .OrderBy(b => (factory.entityPool[b.Entity].pos - player.position).sqrMagnitude))
                {
                    int readers = ResearchConsumers(factory, source.Entity, source.Item);
                    if (readers == 0) continue;
                    if (ResearchReaders(factory,source.Entity,source.Item,tech.ID) == 0) return null;
                    var order = PlanAtDepot(player, tech, sources, remaining, workers, source.Entity, source.Item, readers, out planned);
                    if (order != null) return order;
                }
                // A pre-existing belt-only research lab keeps its paid input. A second lab
                // gets its own mixed chest, drawing only collectable warehouse surplus.
                if (MaximumSaving(player, tech, remaining, workers, 0, 0) <= ConstructionBudget.PlacementMinutes(3)) return null;
                return Choose(player, tech, sources, out planned, null,
                    stand => StockedSaving(player, tech, remaining, workers, stand, 0, 0));
            }
            int arms = SharedWorkers();
            if (arms == 0) return null;
            Walled = false;
            var grown = PlanAtDepot(player, tech, sources, remaining, workers, StorageEntity, 0, arms, out planned);
            return grown != null || !Walled || !AutomationActor.IsCompanion ? grown :
                PlanBeside(player, tech, sources, remaining, workers, out planned);
        }

        // One laboratory must never stay the only one. When its tower cannot
        // grow and its chest has no free side, another tower goes on.
        private long nextBeside;
        private AutoBuilder PlanBeside(Player player, TechProto tech, SurfaceOutlet[] sources, long remaining,
            double workers, out BuildPreview planned)
        {
            planned = null;
            if (GameMain.gameTick < nextBeside) return null;
            nextBeside = GameMain.gameTick + 1800;
            var system = factory.factorySystem;
            var chests = new HashSet<int> { StorageEntity };
            var towers = new HashSet<int> { labId };
            for (int i = 1; i < system.inserterCursor; i++)
            {
                var arm = system.inserterPool[i];
                if (arm.id != i || arm.filter != 0 || arm.bidirectional || arm.pickTarget <= 0 || arm.insertTarget <= 0 ||
                    factory.entityPool[arm.pickTarget].storageId <= 0) continue;
                int id = factory.entityPool[arm.insertTarget].labId;
                if (id <= 0 || !system.labPool[id].researchMode) continue;
                chests.Add(arm.pickTarget);
                if (!towers.Add(id) || FactoryStock.Foreign(factory, arm.pickTarget) || FactoryStock.Foreign(factory, arm.insertTarget)) continue;
                var other = new ResearchLab(factory, id, arm);
                int readers = other.Working() ? other.SharedWorkers() : 0;
                if (readers == 0) continue;
                var order = other.PlanAtDepot(player, tech, sources, remaining, workers, other.StorageEntity, 0, readers, out planned);
                if (order == null) continue;
                Debug.Log("DSP Layout Planner site search: study tower beside tick=" + GameMain.gameTick + " lab=" + Entity +
                    " goes on at=" + other.Entity);
                return order;
            }
            if (chests.Count > 3 || MaximumSaving(player, tech, remaining, workers, 0, 0) <= ConstructionBudget.PlacementMinutes(3)) return null;
            var first = Choose(player, tech, sources, out planned, null,
                stand => StockedSaving(player, tech, remaining, workers, stand, 0, 0));
            if (first != null)
                Debug.Log("DSP Layout Planner site search: study tower beside tick=" + GameMain.gameTick + " lab=" + Entity + " begins anew");
            return first;
        }

        private AutoBuilder PlanAtDepot(Player player, TechProto tech, SurfaceOutlet[] sources, long remaining,
            double workers, int depot, int filter, int arms, out BuildPreview planned)
        {
            planned = null;
            var planet = factory.planet;
            double gross;
            if (filter != 0)
            {
                // No mecha delivery is promised to a filtered output depot. The new arm
                // and the original research belt must share only the matrices already here.
                var storage = factory.factoryStorage.storagePool[factory.entityPool[depot].storageId];
                long hashes = Math.Min(remaining, storage.GetItemCount(filter) * 3600L / tech.ItemPoints[0]);
                gross = ResearchSupply.AdditionalLabMinutes(hashes, GameMain.history.techSpeed, workers, arms);
            }
            else gross = MaximumSaving(player, tech, remaining, workers, depot, arms);
            if (gross <= ConstructionBudget.PlacementMinutes(1)) return null;
            CapacityGate(3);
            var walk = SurfaceGround.Survey(planet, player.position);
            Vector3 depotStand;
            float toDepot;
            if (!walk.TryApproach(factory.entityPool[depot].pos, 6, out depotStand, out toDepot)) return null;
            if (filter == 0) gross = StockedSaving(player, tech, remaining, workers, depotStand, depot, arms);
            if (gross <= ConstructionBudget.PlacementMinutes(1)) return null;
            CapacityGate(4);
            if (StorageEntity == depot || filter > 0 && ResearchReaders(factory, depot, filter, tech.ID, labId) > 0)
            {
                var upper = PlanUpperFloor(player, tech, sources, gross, true, out planned);
                if (upper != null) return upper;
            }
            if (gross <= ConstructionBudget.PlacementMinutes(2)) return null;
            CapacityGate(5);
            var available = LDB.items.dataArray.Where(p => p != null && p.prefabDesc != null && GameMain.history.ItemUnlocked(p.ID))
                .OrderBy(p => p.Grade).ThenBy(p => p.ID).ToArray();
            var machine = available.FirstOrDefault(p => p.prefabDesc.isLab && p.prefabDesc.slotPoses != null);
            if (machine == null) return null;
            var sorters = available.Where(p => p.prefabDesc.isInserter && p.prefabDesc.inserterSTT > 0).ToArray();
            var box = factory.entityPool[depot];
            var outputs = LDB.items.Select(box.protoId).prefabDesc.slotPoses;
            if (outputs == null) return null;
            var inputs = machine.prefabDesc.slotPoses;
            var power = new SurfacePower(planet, GameMain.history, stockedStudy: true);
            var budget = new ConstructionBudget(player, new SurfaceSupply(planet, GameMain.history, sources));
            float reach = player.mecha.buildArea - 2;
            double rate = tech.ItemPoints.Sum(p => (double)p * GameMain.history.techSpeed);
            for (int outlet = 0; outlet < outputs.Length; outlet++)
            {
                bool output; int other, otherSlot;
                factory.ReadObjectConn(depot, outlet, out output, out other, out otherSlot);
                if (other != 0) continue;
                for (int inlet = 0; inlet < inputs.Length; inlet++)
                foreach (float gap in ResearchPort.FacilityGaps(planet,box.pos,box.rot * outputs[outlet].forward))
                {
                    ResearchPort port;
                    if (!ResearchPort.TryConnect(planet, box.pos, box.rot, outputs[outlet], inputs[inlet], gap, out port) ||
                        !SiteAvailable(planet,port.Storage) || !SurfaceGround.FacilityFits(planet, machine.prefabDesc, port.Storage, port.Facing)) continue;
                    var arm = sorters.FirstOrDefault(p => LayoutPlanner.SorterPerMinute(p, port.Span) >= rate);
                    if (arm == null) continue;
                    CapacityGate(6);
                    Vector3 stand; float distance;
                    if (!walk.TryApproach(port.Storage, 8, out stand, out distance, p => (p - port.Storage).sqrMagnitude > 16 &&
                        (p - box.pos).sqrMagnitude > 9 && (p - port.Storage).sqrMagnitude <= reach * reach &&
                        (p - port.End).sqrMagnitude <= reach * reach && (p - port.Start).sqrMagnitude <= reach * reach)) continue;
                    var unit = Preview(machine, port.Storage, port.Facing, new[] {2, 0});
                    var link = Preview(arm, port.End, Quaternion.LookRotation(-port.Direction, box.pos.normalized), new[] {port.Span});
                    link.lpos2 = port.Start;
                    link.inputObjId = depot; link.inputFromSlot = outlet; link.inputToSlot = 1; link.filterId = filter;
                    link.output = unit; link.outputToSlot = inlet;
                    var line = new[] {unit, link};
                    long demand; int additions;
                    var grid = power.Plan(line, unit.lpos, stand, reach, out demand, out additions);
                    CapacityGate(7);
                    if (grid == null) continue;
                    CapacityGate(8);
                    var parts = grid.Concat(line).ToArray();
                    bool covered;
                    double setup = budget.Estimate(parts.GroupBy(p => p.item.ID).ToDictionary(g => g.Key, g => g.Count()), out covered)
                        + (distance / Math.Max(0.1f, player.mecha.walkSpeed) + ConstructionWorksite.BatchSeconds(player, parts)) / 60;
                    if (!covered || setup >= gross) continue;
                    CapacityGate(9);
                    planned = unit;
                    return new AutoBuilder(parts, stand, string.Format("공유 창고에 연구소 {0}번째 연결 · 운반·설치 후 이번 연구 {1:N1}분 단축 예상",
                        arms + 1, gross - setup), sources, 1) { StockedStudyPower = true };
                }
            }
            return null;
        }
    }
}
