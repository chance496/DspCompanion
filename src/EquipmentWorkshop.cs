using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace DspLayoutPlanner
{
    internal sealed partial class SurfaceSupply
    {
        internal IEnumerable<BuildPreview> BenchPumps(Vector3 anchor)
        {
            if (waterPump==null || !HasWater(1000)) yield break;
            var grid=new BeltSurfaceGrid(planet,anchor);
            foreach(var site in WaterSites(grid,anchor,40f,24).OrderBy(s=>s.Distance))
            {
                var p=Preview(waterPump,site.Position,site.Rotation);
                p.parameters=site.Veins;
                p.paramCount=0;
                yield return p;
            }
        }
    }
    internal sealed partial class AutoBuilder
    {
        // A finite r97 job belongs to the expedition preparation, not the
        // ordinary 40-unit reload loop. All three machine outputs meet at one
        // chest. Direct facility arms avoid an exposed belt and its tail.
        internal bool OpeningMotorKit;
        private bool benchInstallation;
        private bool motorBid;
        private MotorLot motors;
        private AutoBuilder motorBuild;
        private static readonly ConditionalWeakTable<PlanetFactory,MotorLot> motorOrders=
            new ConditionalWeakTable<PlanetFactory,MotorLot>();

        private sealed class MotorLot
        {
            internal BuildPreview Output;
            internal BuildPreview[] Inputs=new BuildPreview[3];
            internal SavedWork Paid;
            internal RemoteIndustry Industry;
            internal RemoteIndustry.ParkReceipt Receipt;
            internal bool WaitingForKit;
            internal long[] Stamp;
            internal int[] Bins;
            internal int Sink,Quantity,Previous;
            internal long Deadline,Poll;
            internal Player Owner;
            internal StorageComponent Store;
            internal bool Bound(PlanetFactory f)
            {
                if (Paid==null || Paid.Invalidated || Paid.Retiring || Paid.Owners.Length!=Stamp.Length ||
                    !Paid.ByCompanion || Owner.factory!=f || Store==null ||
                    f.factoryStorage.storagePool[f.entityPool[Sink].storageId]!=Store) return false;
                for (int i=0;i<Stamp.Length;i++)
                {
                    int id=Paid.Owners[i];
                    if (Stamp[i]<=0 || FactoryStock.Generation(f,id)!=Stamp[i]) return false;
                    var e=f.entityPool[id];
                    if (e.assemblerId>0 && f.factorySystem.assemblerPool[e.assemblerId].recipeId!=97) return false;
                    if (e.storageId<=0) continue;
                    for (int j=0;j<16;j++)
                    {
                        bool output; int other,slot;
                        f.ReadObjectConn(id,j,out output,out other,out slot);
                        if (other!=0 && Array.IndexOf(Paid.Owners,other)<0) return false;
                    }
                }
                return ConstructionRecovery.RequiredConnections(f,Paid);
            }
        }

        internal static bool RestoreMotors(Player actor,RemoteIndustry.ParkReceipt receipt)
        {
            var f=actor.factory;
            MotorLot existing;
            if (f==null || motorOrders.TryGetValue(f,out existing) || receipt.Lot<=0 ||
                !receipt.Check(f,false) || f.entityPool[receipt.Endpoint].storageId<=0) return false;
            var lot=new MotorLot { Paid=receipt.Paid,Stamp=receipt.Stamp,Owner=actor,Sink=receipt.Endpoint,
                Quantity=receipt.Lot,Previous=receipt.Collected,Industry=RemoteIndustry.Current,Receipt=receipt,
                Store=f.factoryStorage.storagePool[f.entityPool[receipt.Endpoint].storageId],WaitingForKit=true };
            if (!lot.Bound(f) || lot.Store.GetItemCount(1203)<lot.Previous ||
                lot.Store.GetItemCount(1203)>lot.Quantity) return false;
            motorOrders.Add(f,lot);
            return true;
        }

        internal static void UnbindMotorWait(Player actor,RemoteIndustry owner)
        {
            MotorLot lot;
            if (actor==null || actor.factory==null || !motorOrders.TryGetValue(actor.factory,out lot) ||
                lot.Owner!=actor || lot.Industry!=owner || !lot.WaitingForKit) return;
            motorOrders.Remove(actor.factory);
            owner.EndWait(lot.Receipt);
        }

        private void ReleaseMotors()
        {
            if (motors!=null && motors.Industry!=null) motors.Industry.EndWait(motors.Receipt);
            motors=null;
            motorOrders.Remove(factory);
            FactoryStock.Changed(factory);
        }

        internal static bool MotorReserved(PlanetFactory f,int id)
        {
            if (LogisticsBench.Reserved(f,id) || CellPart(f,id)) return true;
            MotorLot lot;
            return f!=null && id>0 && motorOrders.TryGetValue(f,out lot) && lot.Paid!=null &&
                Array.IndexOf(lot.Paid.Owners,id)>=0 && FactoryStock.Generation(f,id)>0;
        }

        internal static int MotorCycles(int quantity,int lane)
        {
            return quantity<=0 || lane<0 || lane>=3 ? 0 : quantity/3+(lane<quantity%3 ? 1 : 0);
        }

        private static bool MotorPorts(PlanetData world,BuildPreview core,BuildPreview bin,int[] filters,
            bool input,List<BuildPreview> layout)
        {
            var a=core.desc.slotPoses;
            var b=bin.desc.slotPoses;
            var direction=(bin.lpos-core.lpos).normalized;
            var used=new HashSet<int>();
            int found=0;
            for (int i=0;i<a.Length;i++)
            {
                if (Vector3.Dot(core.lrot*a[i].forward,direction)<.94f) continue;
                var from=core.lpos+core.lrot*a[i].position;
                foreach (int j in Enumerable.Range(0,b.Length)
                    .OrderBy(s=>(from-bin.lpos-bin.lrot*b[s].position).sqrMagnitude))
                {
                    if (used.Contains(j) || Vector3.Dot(bin.lrot*b[j].forward,direction)>-.94f) continue;
                    var link=new ResearchPort { Start=bin.lpos+bin.lrot*b[j].position,End=core.lpos+core.lrot*a[i].position };
                    if (Vector3.Dot((link.Start-link.End).normalized,direction)<.94f ||
                        !ResearchPort.TryFacilitySpan(world,core.lpos,bin.lpos,link.Start,link.End,out link.Span)) continue;
                    bool mixed=filters==null;
                    if(mixed && (link.Span>2 || Vector3.Dot((link.Start-link.End).normalized,direction)<.987f)) continue;
                    int item=mixed ? 0 : filters[found];
                    double demand=item==1101 ? 54 : 27;
                    var arm=LDB.items.Select(item==1101 || mixed && found==0 ? 2012 : 2011);
                    if (mixed) input=found==0;
                    if (LayoutPlanner.SorterPerMinute(arm,link.Span)<demand) continue;
                    layout.Add(CompactWorkshop.Link(arm,core,bin,link,i,j,input,item));
                    used.Add(j);
                    if (++found==(mixed ? 2 : filters.Length)) return true;
                    break;
                }
            }
            return false;
        }

        // Three smelters or three or four assemblers side by side, for whatever is needed next.
        // Whoever needs several of a building sets their recipe, loads the
        // parts and takes the pieces out, as a person does in the window of
        // the machine. No belt, arm or box is involved, so nothing is left
        // over and no other line can take the parts.
        private const int HandLimit=3;
        private const int WindowLoad=20;
        private const long ShortWork=480, LongWork=7200, HandMemory=36000;
        private const float Astray=160;

        private sealed class Workshops
        {
            internal readonly List<int[]> Sets=new List<int[]>();
            internal long Retry,Search,SmeltRetry,SmeltSearch;
            internal long BuildTicks=2500;
        }
        private sealed class CraftLot
        {
            internal int[] Machines;
            internal int Recipe,Item,Goal,Done;
            internal long Moved,Mark,NextForge;
            internal FabricationPlan.Work[] Other;
            internal Dictionary<int,int> Required;
        }
        private static readonly ConditionalWeakTable<PlanetFactory,Workshops> craftShops=
            new ConditionalWeakTable<PlanetFactory,Workshops>();
        private CraftLot craftLot;
        private FabricationPlan.Work benchBound;
        private Dictionary<int,int> benchBill;
        private MallStock.Search cellSearch;
        private int[] chosenBench;
        private long benchStarted;

        private bool Smelters(int[] set)
        {
            return factory.entityPool[set[0]].protoId==2302;
        }
        private bool AnotherBench(Workshops shops,float metres)
        {
            bool shared=PlayerStock.SharedHome(factory);
            return (!shared || chosenBench==null || Smelters(chosenBench)) && shops.Sets.Count(s=>!Smelters(s))<(shared ? 3 : 5) && metres>Astray;
        }
        private AutoBuilder cellBuild;
        private bool cellKit;
        private bool CellQuiet
        {
            get { return craftLot==null && cellSearch==null && (cellBuild==null || cellBuild.CanPauseForDelivery); }
        }

        internal static bool CellPart(PlanetFactory f,int id)
        {
            Workshops shops;
            if(f==null || id<=0 || !craftShops.TryGetValue(f,out shops)) return false;
            foreach(var set in shops.Sets) if(Array.IndexOf(set,id)>=0) return FactoryStock.Generation(f,id)>0;
            return false;
        }
        internal static void SaveCell(PlanetFactory f,BlockRecord root)
        {
            Workshops shops;
            if(f==null || root==null || !craftShops.TryGetValue(f,out shops)) return;
            foreach(var set in shops.Sets)
            {
                var ids=set.Where(id=>FactoryStock.Generation(f,id)>0).ToArray();
                if(ids.Length>0) root.Add("craft",ids);
            }
        }
        internal static void LoadCell(PlanetFactory f,BlockRecord root)
        {
            if(f==null) return;
            craftShops.Remove(f);
            var shops=craftShops.GetOrCreateValue(f);
            foreach(var row in root.All("craft"))
            {
                if(row.I==null) continue;
                var ids=row.I.Where(id=>Loose(f,id)).Distinct().Take(4).ToArray();
                foreach(var group in ids.GroupBy(id=>f.entityPool[id].protoId==2302))
                    shops.Sets.Add(group.Take(group.Key ? 3 : 4).ToArray());
            }
        }
        // An own assembler or smelter that no belt or arm touches.
        private static bool Loose(PlanetFactory f,int id)
        {
            if(FactoryStock.Generation(f,id)<=0) return false;
            var e=f.entityPool[id];
            if(e.assemblerId<=0 || e.protoId<2302 || e.protoId>2305 || f.entityConnPool==null || id>=f.entityConnPool.Length/16) return false;
            for(int j=0;j<16;j++) if(f.entityConnPool[16*id+j]!=0) return false;
            return true;
        }
        internal static bool HelpBench(PlanetFactory f)
        {
            return LogisticsBench.HelpMall(f)!=null || HelpCell(f);
        }
        internal static bool HelpCell(PlanetFactory f)
        {
            Workshops shops;
            return craftShops.TryGetValue(f,out shops) &&
                GameMain.gameTick>=shops.Retry && shops.Sets.Any(s=>s.Any(id=>Loose(f,id) && f.entityPool[id].protoId!=2302));
        }

        internal void HelpKit(int item,int missing)
        {
            StockOnly=ExpeditionEquipment=true;
            if(missing<2) { handKit=true; return; }
            var shops=Shops();
            if(GameMain.gameTick>=shops.Retry)
                chosenBench=shops.Sets.Where(s=>!Smelters(s)).OrderBy(s=>Detour(s,CellGoal())).FirstOrDefault();
            if(chosenBench!=null) BenchItem=item;
            else if(missing<=HandLimit) handKit=true;
            CellLog("help kit item="+item+" missing="+missing+" bench="+(chosenBench==null ? 0 : chosenBench[0]));
        }

        internal bool HelpOnGrid(BuildPreview part,int grid)
        {
            int id;
            var ps=factory==null ? null : factory.powerSystem;
            if(ps==null || ps.genPool==null || factory.entityPool==null || built==null || part==null ||
                !part.desc.isPowerGen || !built.TryGetValue(part,out id) || id<=0 || id>=factory.entityCursor ||
                id>=factory.entityPool.Length || factory.entityPool[id].id!=id || !HelpGeneratorStands(part,id)) return false;
            int gen=factory.entityPool[id].powerGenId;
            return gen>0 && gen<ps.genPool.Length && ps.genPool[gen].id==gen &&
                ps.genPool[gen].entityId==id && ps.genPool[gen].networkId==grid;
        }

        private bool HelpGeneratorStands(BuildPreview part,int id)
        {
            var e=factory.entityPool[id];
            return e.protoId==part.item.ID && (e.pos-part.lpos).sqrMagnitude<=.05f && !FactoryStock.Foreign(factory,id);
        }

        // The grid that the first standing generator of this order feeds.
        internal int HelpGridOf()
        {
            var ps=factory==null ? null : factory.powerSystem;
            if(ps==null || ps.genPool==null || factory.entityPool==null || built==null) return 0;
            foreach(var pair in built)
            {
                int id=pair.Value;
                if(!pair.Key.desc.isPowerGen || id<=0 || id>=factory.entityCursor || id>=factory.entityPool.Length ||
                    factory.entityPool[id].id!=id || !HelpGeneratorStands(pair.Key,id)) continue;
                int gen=factory.entityPool[id].powerGenId;
                if(gen>0 && gen<ps.genPool.Length && ps.genPool[gen].id==gen && ps.genPool[gen].entityId==id)
                    return ps.genPool[gen].networkId;
            }
            return 0;
        }

        internal int HelpGridCount(int grid)
        {
            return built==null ? 0 : HelpGenerators(built.Keys.Where(p=>HelpOnGrid(p,grid)).ToArray());
        }

        internal int HelpGenerators(BuildPreview[] parts)
        {
            if(factory==null || factory.entityPool==null || built==null || parts==null) return 0;
            int n=0,id;
            foreach(var part in parts)
                if(part.desc.isPowerGen && built.TryGetValue(part,out id) && id>0 &&
                    id<factory.entityCursor && id<factory.entityPool.Length && factory.entityPool[id].id==id &&
                    HelpGeneratorStands(part,id)) n++;
            return n;
        }

        internal bool HelpByHand(int remaining)
        {
            if(handKit || BenchItem==0 || remaining<=0 || remaining>HandLimit || HasCommittedConstruction ||
                craftLot!=null || cellBuild!=null || cellSearch!=null) return false;
            CellLog("help hand fallback item="+BenchItem+" remaining="+remaining);
            BenchItem=0; chosenBench=null; handKit=true;
            return true;
        }

        private Workshops Shops()
        {
            var shops=craftShops.GetOrCreateValue(factory);
            for(int i=shops.Sets.Count-1;i>=0;i--)
            {
                var set=shops.Sets[i];
                int kept=0;
                foreach(int id in set) if(Loose(factory,id)) kept++;
                if(kept==0) shops.Sets.RemoveAt(i);
                else if(kept<set.Length)
                {
                    shops.Sets[i]=set.Where(id=>Loose(factory,id)).ToArray();
                    if(chosenBench==set) chosenBench=shops.Sets[i];
                }
            }
            if(chosenBench!=null && !shops.Sets.Contains(chosenBench)) chosenBench=null;
            return shops;
        }
        // The machines of an interrupted job stand somewhere without a
        // recipe. Every machine of a line got one when it was built.
        private bool Adopt(Workshops shops)
        {
            return AdoptKind(shops,false);
        }
        private bool AdoptKind(Workshops shops,bool smelt)
        {
            var sys=factory.factorySystem;
            var idle=new List<int>();
            for(int k=1;k<sys.assemblerCursor;k++)
                if(sys.assemblerPool[k].id==k && sys.assemblerPool[k].recipeId==0 && Loose(factory,sys.assemblerPool[k].entityId) &&
                    (factory.entityPool[sys.assemblerPool[k].entityId].protoId==2302)==smelt &&
                    !MotorReserved(factory,sys.assemblerPool[k].entityId)) idle.Add(sys.assemblerPool[k].entityId);
            int[] best=null;
            foreach(int id in idle)
            {
                var near=idle.Where(o=>(factory.entityPool[o].pos-factory.entityPool[id].pos).sqrMagnitude<=144f).Take(smelt ? 3 : 4).ToArray();
                if(smelt && (near.Length<3 || !SmeltSpace(shops,CellCenter(near)))) continue;
                if(near.Length>=2 && (best==null || near.Length>best.Length)) best=near;
            }
            if(best==null) return false;
            shops.Sets.Add(best);
            chosenBench=best;
            CellLog("found machines="+string.Join(",",best));
            return true;
        }

        // What the hands made in the last ten minutes. Three, three and
        // three more are nine, not three small orders.
        private static readonly Dictionary<int,List<KeyValuePair<long,int>>> handMade=new Dictionary<int,List<KeyValuePair<long,int>>>();
        private static GameData handGame;
        internal static void ResetWorkshop()
        {
            surveying=null;
            handGame=null;
            handMade.Clear();
        }
        private static bool ByThePiece(int item)
        {
            var proto=LDB.items.Select(item);
            return proto!=null && (proto.CanBuild || item==5001 || item==5002 || item==5003);
        }
        private static int RecentlyMade(int item)
        {
            List<KeyValuePair<long,int>> list;
            if(handGame!=GameMain.data || !handMade.TryGetValue(item,out list)) return 0;
            long now=GameMain.gameTick;
            return list.Where(e=>e.Key<=now && now-e.Key<HandMemory).Sum(e=>e.Value);
        }
        private static void MadeByHand(int item,int units,long tick)
        {
            if(!AutomationActor.IsCompanion || !ByThePiece(item)) return;
            if(handGame!=GameMain.data) { handMade.Clear(); handGame=GameMain.data; }
            List<KeyValuePair<long,int>> list;
            if(!handMade.TryGetValue(item,out list)) handMade.Add(item,list=new List<KeyValuePair<long,int>>());
            list.RemoveAll(e=>e.Key>tick || tick-e.Key>=HandMemory);
            list.Add(new KeyValuePair<long,int>(tick,units));
        }

        private static bool CellRecipe(FabricationPlan.Recipe recipe)
        {
            if(recipe==null || !recipe.Handcraft) return false;
            var proto=LDB.recipes.Select(recipe.Id);
            return proto!=null && proto.Type==ERecipeType.Assemble && proto.Results.Length==1;
        }
        private static bool SmeltRecipe(FabricationPlan.Recipe recipe)
        {
            if(recipe==null || !recipe.Handcraft) return false;
            var proto=LDB.recipes.Select(recipe.Id);
            return proto!=null && proto.Type==ERecipeType.Smelt && proto.Results.Length==1;
        }
        private static void CellLog(string note)
        {
            Debug.Log("DSP Layout Planner site search: cell tick="+GameMain.gameTick+" "+note);
        }

        // Four machines are four machines, and so are three now and three a
        // little later. Arms, poles and belts take a second each, so they
        // count once they add up to eight seconds. Any other list goes there
        // only when the machines save more time than the way costs.
        private bool CellAllowed(int machine)
        {
            // The first research line comes first, and nearly by hand.
            if(!AutomationActor.IsCompanion || player!=AutomationActor.Current || player.factory!=factory || cellKit ||
                researchOnly || relayDestination!=null || factory.powerSystem==null || !history.ItemUnlocked(machine) ||
                !history.TechUnlocked(1412) && !history.TechUnlocked(1402)) return false;
            var owner=RemoteIndustry.Current;
            return owner==null || owner.Campaign==null || owner.Campaign.Factory==factory;
        }
        private bool CellOrder(FabricationPlan.Work[] work,long tick)
        {
            if(!CellAllowed(2303)) return false;
            long all=0;
            var pieces=new Dictionary<int,int>();
            bool several=false;
            foreach(var step in work)
            {
                if(!CellRecipe(step.Recipe)) continue;
                all+=(long)step.Batches*step.Recipe.Duration;
                if(!ByThePiece(step.Item)) continue;
                int n;
                pieces.TryGetValue(step.Item,out n);
                pieces[step.Item]=n+=step.Units;
                if((long)n*step.Recipe.Duration/Math.Max(1,step.Recipe.Output)<ShortWork) continue;
                if(n>HandLimit || n>1 && n+RecentlyMade(step.Item)>2*HandLimit+1) several=true;
            }
            bool pinned=chosenBench!=null && !Smelters(chosenBench) && PlayerStock.SharedHome(factory);
            if(all<ShortWork && !pinned) return false;
            var shops=Shops();
            if(tick<shops.Retry) return false;
            var sets=shops.Sets.Where(s=>!Smelters(s));
            if(pinned || several || sets.Any(s=>CellGain(s,work)>0)) return true;
            return all>=LongWork && tick>=shops.Search &&
                (!sets.Any() || AnotherBench(shops,sets.Min(s=>Detour(s,CellGoal()))));
        }
        private bool SmeltSpace(Workshops shops,Vector3 center)
        {
            return shops.Sets.Where(Smelters).All(s=>(CellCenter(s)-center).sqrMagnitude>=Astray*Astray);
        }
        private bool SmeltOrder(FabricationPlan.Work[] work,long tick,out bool build)
        {
            build=false;
            if(handKit || !CellAllowed(2302)) return false;
            var steps=work.Where(w=>SmeltRecipe(w.Recipe)).ToArray();
            if(steps.Length==0) return false;
            var shops=Shops();
            if(tick<shops.SmeltRetry) return false;
            var sets=shops.Sets.Where(Smelters).ToArray();
            bool shared=PlayerStock.SharedHome(factory);
            build=tick>=shops.SmeltSearch && HandSeconds(steps)>=90 && sets.Length<(shared ? 3 : 5) &&
                sets.All(s=>Detour(s,CellGoal())>Astray);
            return build || sets.Any(s=>steps.Any(w=>w.Batches>1 && CellGain(s,new[]{w})>0));
        }
        private bool UseSmelters(FabricationPlan.Work next,long tick,bool build)
        {
            var shops=Shops();
            var goal=CellGoal();
            if(build)
            {
                if(!AdoptKind(shops,true)) StartCell(2302,3,goal,shops.Sets.Any(Smelters));
                return true;
            }
            var set=shops.Sets.Where(Smelters).OrderByDescending(s=>CellGain(s,new[]{next})).FirstOrDefault();
            return set!=null && LoadBench(next,tick,set,Detour(set,goal));
        }
        // Ticks saved against the hands, the way there included.
        private double CellGain(int[] set,FabricationPlan.Work[] work)
        {
            var pool=factory.factorySystem.assemblerPool;
            int speed=Math.Max(1,set.Min(id=>pool[factory.entityPool[id].assemblerId].speed));
            double hand=0,bench=0;
            foreach(var step in work)
            {
                if(Smelters(set) ? !SmeltRecipe(step.Recipe) : !CellRecipe(step.Recipe)) continue;
                double one=step.Recipe.Duration;
                hand+=step.Batches*one;
                bench+=step.Batches==1 ? one : (step.Batches+set.Length-1)/set.Length*one*10000/speed+6;
            }
            return .8*hand/Math.Max(1,player.mecha.replicateSpeed)-bench-
                78*Detour(set,CellGoal())/Math.Max(1,player.mecha.walkSpeed);
        }

        // This step goes to the bench from wherever the worker stands. Its
        // parts must then come first everywhere, not only beside the bench.
        private bool BenchStep(FabricationPlan.Work step,FabricationPlan.Work[] work)
        {
            return !handKit && !cellKit && AutomationActor.IsCompanion &&
                step!=null && step.Batches>1 && CellRecipe(step.Recipe) && ByThePiece(step.Item) && history.ItemUnlocked(2303) &&
                (StockOnly ? BenchItem==step.Item : ExpeditionEquipment && work.Where(w=>w.Item==step.Item).Sum(w=>(long)w.Units)>HandLimit);
        }

        // One visit with everything instead of a walk for each part. Only
        // what lies in store counts. The rest comes in its usual turn.
        private int gatherItem,gatherHeld,gatherCalls;
        private long gatherPause;
        private FabricationPlan.Work GatherFirst(FabricationPlan.Work[] work,FabricationPlan.Work next,long tick,Func<int,bool> stocked)
        {
            if((!CellRecipe(next.Recipe) && !SmeltRecipe(next.Recipe)) || tick<gatherPause) return next;
            foreach(var part in work)
            {
                if(part.Recipe!=null || !stocked(part.Item)) continue;
                var proto=LDB.items.Select(part.Item);
                if(ReactorFuel.Room(player.package,proto)<Math.Min(part.Units,proto.StackSize)) continue;
                int held=player.package.GetItemCount(part.Item);
                if(gatherItem!=part.Item || gatherHeld!=held) { gatherItem=part.Item; gatherHeld=held; gatherCalls=0; }
                else if(++gatherCalls>600)
                {
                    // Somebody else took it, or no way leads there.
                    gatherPause=tick+7200; gatherCalls=0;
                    CellLog("no pickup item="+part.Item);
                    return next;
                }
                return part;
            }
            return next;
        }

        private Vector3 CellCenter(int[] set)
        {
            var sum=Vector3.zero;
            foreach(int id in set) sum+=factory.entityPool[id].pos;
            return sum/set.Length;
        }
        // Where the pieces go next.
        private Vector3 CellGoal()
        {
            return steps!=null && nextStep>=0 && nextStep<steps.Length && steps[nextStep]!=null && steps[nextStep].Length>0 ?
                steps[nextStep][0].lpos : player.position;
        }
        private float Detour(int[] set,Vector3 goal)
        {
            var center=CellCenter(set);
            return (center-player.position).magnitude+(center-goal).magnitude-(goal-player.position).magnitude;
        }
        // False with a walk under way, or without one if no way leads there.
        private bool ReachCell(int[] set,long tick)
        {
            var center=CellCenter(set);
            if((player.position-center).sqrMagnitude<=100f) return true;
            if(craftLot!=null && RemoteIndustry.Visiting(player) && set.All(VisitReach)) return true;
            int first=set[0];
            if(!PickupBlocked(first,tick))
                try
                {
                    walk=SurfaceWalk.BeginApproach(player,center,6,10);
                    walkingToBox=first;
                    Status=summary+"\n작업대로 이동 중";
                }
                catch(ProductionSiteUnavailable) { walk=null; }
            if(walk==null)
            {
                chosenBench=null;
                if(Smelters(set)) craftShops.GetOrCreateValue(factory).SmeltRetry=tick+36000;
                else craftShops.GetOrCreateValue(factory).Retry=tick+36000;
                CellLog("out of reach");
            }
            else CellLog("walk "+(int)(player.position-center).magnitude+" detour "+(int)Detour(set,CellGoal()));
            return false;
        }

        private bool VisitReach(int id)
        {
            if(player.mecha==null || factory.entityConnPool==null || id<=0 ||
                id>=factory.entityConnPool.Length/16 || !Loose(factory,id)) return false;
            float reach=Math.Min(20f,player.mecha.buildArea);
            return (factory.entityPool[id].pos-player.position).sqrMagnitude<=reach*reach;
        }

        // A visitor must be able to empty every machine before the scene
        // unloads. Allow space for all inputs, output (including extra cycles)
        // and one discharged accumulator, even if no input stack is freed.
        private bool VisitLotFits(int[] set,FabricationPlan.Work next,int rounds)
        {
            if(!set.All(VisitReach)) return false;
            int stack=LDB.items.Select(next.Item).StackSize;
            int slots=1+(2*rounds*next.Recipe.Output+stack-1)/stack;
            for(int i=0;i<next.Recipe.Inputs.Length;i++)
            {
                stack=LDB.items.Select(next.Recipe.Inputs[i]).StackSize;
                slots+=(rounds*next.Recipe.Counts[i]+stack-1)/stack;
            }
            return StudyCargo.FreeSlots(player.package)>=slots;
        }
        internal bool TakeLot()
        {
            bool ready=cellBuild==null || cellBuild.TakeLot();
            if(craftLot==null) return ready;
            if(factory==null || player==null || player.factory!=factory || player.package==null ||
                player.package.grids==null || factory.factorySystem==null || factory.factorySystem.assemblerPool==null) return false;
            int cleared=0;
            foreach(int id in craftLot.Machines)
            {
                if(craftLot.Other!=null && !Loose(factory,id)) { cleared++; continue; }
                if(!VisitReach(id)) continue;
                int k=factory.entityPool[id].assemblerId;
                var pool=factory.factorySystem.assemblerPool;
                if(k>=pool.Length || pool[k].entityId!=id || pool[k].recipeId!=craftLot.Recipe && pool[k].recipeId!=0) continue;
                if(ClearMachine(id)) cleared++;
            }
            CellLog("visit return item="+craftLot.Item+" cleared="+cleared+"/"+craftLot.Machines.Length);
            if(cleared==craftLot.Machines.Length) craftLot=null;
            return ready && craftLot==null;
        }

        // What the reset button of the window does: finished pieces, unused
        // parts and the parts of a started round go back into the bag.
        private bool ClearMachine(int id)
        {
            var pool=factory.factorySystem.assemblerPool;
            int k=factory.entityPool[id].assemblerId;
            if(pool[k].recipeId<=0) return true;
            if(RemoteIndustry.Visiting(player) && !VisitReach(id)) return false;
            var data=pool[k].recipeExecuteData;
            var back=new List<int[]>();
            for(int i=0;i<data.products.Length;i++) back.Add(new[]{data.products[i],pool[k].produced[i],0});
            for(int i=0;i<data.requires.Length;i++)
                back.Add(new[]{data.requires[i],pool[k].served[i]+(pool[k].time>0 ? data.requireCounts[i] : 0),
                    Math.Min(pool[k].incServed[i],10*pool[k].served[i])});
            if(back.Any(b=>b[1]>0 && ReactorFuel.Room(player.package,LDB.items.Select(b[0]))<b[1])) return false;
            if(back.Count(b=>b[1]>0)>1)
            {
                // Different refunds can compete for the same empty slot.
                var bag=player.package;
                var probe=new StorageComponent(bag.size) { bans=bag.bans,type=bag.type };
                try
                {
                    Array.Copy(bag.grids,probe.grids,bag.size);
                    int rest;
                    foreach(var b in back)
                        if(b[1]>0 && probe.AddItemStacked(b[0],b[1],Math.Max(0,b[2]),out rest)!=b[1]) return false;
                }
                finally { probe.Free(); }
            }
            foreach(var b in back)
            {
                int rest;
                if(b[1]>0 && player.package.AddItemStacked(b[0],b[1],Math.Max(0,b[2]),out rest)!=b[1])
                    throw new InvalidOperationException("작업대 내용물을 되돌려 받지 못했습니다.");
            }
            pool[k].SetRecipe(0,factory.entitySignPool);
            FactoryStock.Retool(factory,id,0);
            return true;
        }
        private void LoadMachine(int id,int recipe,int rounds)
        {
            var pool=factory.factorySystem.assemblerPool;
            int k=factory.entityPool[id].assemblerId;
            pool[k].SetRecipe(recipe,factory.entitySignPool);
            FactoryStock.Retool(factory,id,recipe);
            var data=pool[k].recipeExecuteData;
            for(int i=0;i<data.requires.Length;i++)
            {
                int item=data.requires[i],count=rounds*data.requireCounts[i],inc;
                player.package.TakeTailItems(ref item,ref count,out inc,false);
                if(count<=0) continue;
                pool[k].served[i]+=count;
                pool[k].incServed[i]+=inc;
            }
        }
        private ProductionSiteUnavailable CellFull()
        {
            if(!RemoteIndustry.Visiting(player)) craftLot=null;
            return new ProductionSiteUnavailable("작업대 완성품을 넣을 공간이 없어 다른 작업을 먼저 합니다.") { CargoFull=true,BenchFull=true };
        }

        // A lot that a save or another job cut short is still in there.
        private bool RecoverCell(long tick)
        {
            if(craftLot!=null) return false;
            var pool=factory.factorySystem.assemblerPool;
            var set=Shops().Sets.FirstOrDefault(s=>s.Any(id=>pool[factory.entityPool[id].assemblerId].recipeId>0));
            if(set==null) return false;
            if(!ReachCell(set,tick)) return walk!=null;
            foreach(int id in set) if(!ClearMachine(id)) throw CellFull();
            CellLog("cleared");
            return true;
        }

        private bool UseCell(FabricationPlan.Work next,long tick)
        {
            // A single piece is quicker by hand than in any machine.
            if(!CellRecipe(next.Recipe) || next.Batches==1) return false;
            var shops=Shops();
            if(tick<shops.Retry) return false;
            var goal=CellGoal();
            int[] set=null;
            float least=0;
            bool pinned=chosenBench!=null && !Smelters(chosenBench) && PlayerStock.SharedHome(factory);
            foreach(var s in shops.Sets.Where(x=>!Smelters(x)))
            {
                if(pinned && s!=chosenBench) continue;
                float d=Detour(s,goal);
                if(set==null || d<least) { set=s; least=d; }
            }
            if((set==null || AnotherBench(shops,least)) && tick>=shops.Search)
            {
                if(!Adopt(shops)) BeginCell(shops,goal);
                return true;
            }
            return set!=null && LoadBench(next,tick,set,least);
        }
        private bool LoadBench(FabricationPlan.Work next,long tick,int[] set,float least)
        {
            // Without room for the pieces the way to the bench would only
            // undo the way to the store, for hours.
            bool smelt=Smelters(set);
            if(smelt ? !SmeltRecipe(next.Recipe) : !CellRecipe(next.Recipe)) return false;
            int rounds=Math.Min(next.Batches,(smelt ? 50 : WindowLoad)*set.Length);
            for(int i=0;i<next.Recipe.Inputs.Length;i++)
                rounds=Math.Min(rounds,RemoteIndustry.Spendable(player,next.Recipe.Inputs[i])/next.Recipe.Counts[i]);
            if(rounds>0) rounds=FittingCrafts(player.package,next.Item,next.Recipe,rounds);
            if(rounds<=0 || smelt && CellGain(set,new[]{new FabricationPlan.Work{Recipe=next.Recipe,Batches=rounds}})<=0) return false;
            if(chosenBench==null) CellLog("reserved bench="+set[0]+" detour="+(int)least+" build="+craftShops.GetOrCreateValue(factory).BuildTicks);
            chosenBench=set;
            if(!ReachCell(set,tick)) return walk!=null;
            foreach(int id in set) if(!ClearMachine(id)) throw CellFull();
            if(RemoteIndustry.Visiting(player)) while(rounds>1 && !VisitLotFits(set,next,rounds)) rounds/=2;
            if(RemoteIndustry.Visiting(player) && !VisitLotFits(set,next,rounds))
            {
                CellLog("visit declined item="+next.Item+" free="+StudyCargo.FreeSlots(player.package));
                throw new ProductionSiteUnavailable("작업대 회수 거리 또는 가방 공간 부족") { NoBench=true };
            }
            if(smelt && RemoteIndustry.Visiting(player) &&
                CellGain(set,new[]{new FabricationPlan.Work{Recipe=next.Recipe,Batches=rounds}})<=0) return false;
            int left=rounds,n=set.Length;
            for(int i=0;i<n && left>0;i++)
            {
                int share=(left+n-i-1)/(n-i);
                LoadMachine(set[i],next.Recipe.Id,share);
                left-=share;
            }
            craftLot=new CraftLot{Machines=set,Recipe=next.Recipe.Id,Item=next.Item,Goal=rounds*next.Recipe.Output,Moved=tick};
            if(Scoped) Phase.Shortage(productId,next.Item,craftLot.Goal);
            else if(!StockOnly) FactoryStock.InstallationNeeds(factory).Record(next.Item,craftLot.Goal);
            Status=summary+(smelt ? "\n제련기에서 " : "\n작업대에서 ")+LayoutPlanner.ItemName(next.Item)+" 만드는 중 0/"+craftLot.Goal;
            CellLog("load item="+next.Item+" units="+craftLot.Goal+" machines="+Math.Min(n,rounds)+" of "+n+" kind="+factory.entityPool[set[0]].protoId);
            if(ByThePiece(next.Item) && craftLot.Goal>HandLimit) CompanionNews.Tell("bench.start",next.Item,craftLot.Goal);
            return true;
        }

        // True once nothing is left to wait for. The next quote then counts
        // what really is in the bag.
        private bool AdvanceLot(long tick)
        {
            var lot=craftLot;
            var set=lot.Machines.Where(id=>Loose(factory,id)).ToArray();
            if(set.Length==0) { craftLot=null; return true; }
            if(!ReachCell(set,tick))
            {
                if(walk!=null) return false;
                craftLot=null;
                return true;
            }
            var pool=factory.factorySystem.assemblerPool;
            bool busy=false,full=false;
            long mark=lot.Done;
            foreach(int id in set)
            {
                int k=factory.entityPool[id].assemblerId;
                if(pool[k].recipeId!=lot.Recipe) continue;
                var data=pool[k].recipeExecuteData;
                bool loaded=true;
                for(int i=0;i<data.requireCounts.Length;i++) if(pool[k].served[i]<data.requireCounts[i]) loaded=false;
                bool running=loaded || pool[k].replicating || pool[k].time>0;
                // An assembler stops at ten finished rounds. Do not let it.
                int ready=pool[k].produced[0];
                if(ready>0 && (!running || ready>=5*data.productCounts[0]))
                {
                    int got=SurfaceOutlet.PickFinished(player,factory,factory.entityPool[id],lot.Item,LDB.items.Select(lot.Item),ready);
                    lot.Done+=got;
                    if(got<ready) full=true;
                }
                busy|=running || pool[k].produced[0]>0;
                mark=mark*1000003+pool[k].time+7L*pool[k].produced[0]+13L*pool[k].served.Sum();
            }
            if(mark!=lot.Mark) { lot.Mark=mark; lot.Moved=tick; }
            string name=LayoutPlanner.ItemName(lot.Item);
            if(busy && tick-lot.Moved<=(full ? 600 : 3600))
            {
                if(lot.Other!=null && !full) ForgeBesideLot(lot,tick);
                Status=summary+(lot.Other!=null ? "\n제련기에서 " : "\n작업대에서 ")+name+" 만드는 중 "+Math.Min(lot.Done,lot.Goal)+"/"+lot.Goal;
                return false;
            }
            if(full && busy) throw CellFull();
            foreach(int id in set) if(!ClearMachine(id)) throw CellFull();
            craftLot=null;
            if(busy)
            {
                // No current for a minute. The hands can still do it.
                if(lot.Other!=null) craftShops.GetOrCreateValue(factory).SmeltRetry=tick+18000;
                else craftShops.GetOrCreateValue(factory).Retry=tick+18000;
                CellLog("stopped item="+lot.Item+" done="+lot.Done+"/"+lot.Goal);
                return true;
            }
            CellLog("done item="+lot.Item+" units="+lot.Done);
            if(lot.Done>0 && ByThePiece(lot.Item) && lot.Goal>HandLimit) CompanionNews.Tell("bench.done",lot.Item,lot.Done);
            return true;
        }

        // Keep a private, declining balance of the other branches of this quote.
        private void SmeltOverlap(FabricationPlan.Work[] work,Dictionary<int,int> required)
        {
            if(craftLot==null || !Smelters(craftLot.Machines)) return;
            var lot=craftLot;
            lot.Required=required;
            lot.Other=work.Where(w=>w.Item!=lot.Item && w.Item!=ItemProto.stationCollectorId &&
                w.Recipe!=null && w.Recipe.Handcraft && !w.Recipe.Inputs.Contains(lot.Item) &&
                (!ByThePiece(w.Item) || BenchItem!=w.Item && work.Where(p=>p.Item==w.Item).Sum(p=>(long)p.Units)<=HandLimit && !KitAlternative(w.Item)))
                .OrderBy(w=>SmeltRecipe(w.Recipe))
                .Select(w=>new FabricationPlan.Work{Item=w.Item,Recipe=w.Recipe,Batches=w.Batches}).ToArray();
        }
        private void ForgeBesideLot(CraftLot lot,long tick)
        {
            var forge=player.mecha.forge;
            if(tick<lot.NextForge || forge.tasks.Count!=0 || GameMain.isPaused || lot.Other.Length==0 || handKit) return;
            lot.NextForge=tick+60;
            // Preserve space for all returns, including a visitor's interrupted round.
            var recipe=LDB.recipes.Select(lot.Recipe);
            int slots=2+(2*lot.Goal+LDB.items.Select(lot.Item).StackSize-1)/LDB.items.Select(lot.Item).StackSize;
            for(int i=0;i<recipe.Items.Length;i++)
            {
                int stack=LDB.items.Select(recipe.Items[i]).StackSize;
                slots+=(lot.Goal/recipe.ResultCounts[0]*recipe.ItemCounts[i]+stack-1)/stack;
            }
            if(StudyCargo.FreeSlots(player.package)<slots) return;
            foreach(var step in lot.Other)
            {
                var r=step.Recipe;
                int n=Math.Min(step.Batches,EmergencyCraftLimit);
                for(int i=0;i<r.Inputs.Length && n>0;i++)
                {
                    int reserve;
                    lot.Required.TryGetValue(r.Inputs[i],out reserve);
                    n=Math.Min(n,(RemoteIndustry.Spendable(player,r.Inputs[i])-reserve)/r.Counts[i]);
                }
                if(n<=0 || n*r.Output>LDB.items.Select(step.Item).StackSize ||
                    FittingCrafts(player.package,step.Item,r,n)<n || forge.PredictTaskCount(r.Id,n)<n) continue;
                var task=forge.AddTask(r.Id,n);
                if(task==null) continue;
                craft=task;
                step.Batches-=n;
                deadline=tick+3600;
                MadeByHand(step.Item,n*r.Output,tick);
                if(Scoped) Phase.Shortage(productId,step.Item,n*r.Output);
                else if(!StockOnly) FactoryStock.InstallationNeeds(factory).Record(step.Item,n*r.Output);
                if(studyInputs!=null)
                    for(int i=0;i<r.Inputs.Length;i++) studyInputs.Spent(r.Inputs[i],n*r.Counts[i]);
                CellLog("overlap item="+step.Item+" batches="+n+" ticks="+(n*r.Duration)+" speed="+player.mecha.replicateSpeed);
                return;
            }
        }

        private int Spare(int item)
        {
            int need=0;
            if(bill!=null) bill.TryGetValue(item,out need);
            return (int)Math.Min(1000,RemoteIndustry.Spendable(player,item)+MallStock.CollectableCount(factory,item)+
                PlayerStock.ShelfCount(factory,item)-need);
        }
        private void BeginCell(Workshops shops,Vector3 goal)
        {
            int kind=2303,count=HandLimit;
            foreach(int id in new[]{2305,2304,2303})
                if(history.ItemUnlocked(id) && Spare(id)>=4) { kind=id; count=4; break; }
            StartCell(kind,count,goal,shops.Sets.Any(s=>!Smelters(s)));
        }
        private bool smeltSearch;
        private void StartCell(int kind,int count,Vector3 goal,bool another)
        {
            smeltSearch=kind==2302;
            benchStarted=GameMain.gameTick;
            cellSearch=new MallStock.Search(SurfaceSupply.SurveySites(CellSites(LDB.items.Select(kind),count,goal,another),()=>true));
            Status=summary+"\n작업대 놓을 자리 찾는 중";
        }
        private void AdvanceCell(long tick)
        {
            if(GameMain.isPaused || tick<nextTick) return;
            if(cellSearch!=null)
            {
                nextTick=tick+1;
                cellSearch.Tick();
                if(!cellSearch.Complete) return;
                cellBuild=cellSearch.Take();
                cellSearch.Dispose();
                cellSearch=null;
                if(cellBuild!=null) return;
                var none=craftShops.GetOrCreateValue(factory);
                if(smeltSearch) none.SmeltSearch=tick+108000;
                else none.Search=tick+108000;
                CellLog("no site");
                if(!smeltSearch && !Shops().Sets.Any(s=>!Smelters(s))) CompanionNews.Tell("bench.none");
                return;
            }
            if(Phase!=null && Scoped) cellBuild.Phase=Phase;
            try { cellBuild.Tick(); }
            catch(ProductionSiteUnavailable error)
            {
                if(cellBuild.HasCommittedConstruction) throw;
                cellBuild.Dispose(); cellBuild=null;
                if(smeltSearch) craftShops.GetOrCreateValue(factory).SmeltSearch=tick+36000;
                else craftShops.GetOrCreateValue(factory).Search=tick+36000;
                CellLog("not built: "+error.Message);
                return;
            }
            Status=summary+"\n작업대 설치 · "+cellBuild.Status;
            if(!cellBuild.Complete) return;
            var ids=(smeltSearch ? new[]{2302} : new[]{2303,2304,2305}).SelectMany(cellBuild.GetFacilities).Where(id=>Loose(factory,id)).ToArray();
            cellBuild.Dispose(); cellBuild=null;
            var built=craftShops.GetOrCreateValue(factory);
            if(ids.Length>0)
            {
                chosenBench=ids;
                built.Sets.Add(ids);
                if(tick>benchStarted) built.BuildTicks=tick-benchStarted;
                CellLog("reserved bench="+ids[0]+" build="+built.BuildTicks);
            }
            else if(smeltSearch) built.SmeltSearch=tick+36000;
            else built.Search=tick+36000;
            FactoryStock.Changed(factory);
            CellLog("built machines="+string.Join(",",ids));
        }

        private IEnumerable<AutoBuilder> CellSites(ItemProto machine,int count,Vector3 goal,bool another)
        {
            var power=new SurfacePower(planet,history){Phase=Phase};
            power.BeginPlacementSurvey();
            int main=power.BlockGrid();
            yield return null;
            if(main<=0) yield break;
            var ps=factory.powerSystem;
            var start=player.position;
            var pads=new List<Vector3>();
            foreach(var pos in Enumerable.Range(1,ps.nodeCursor-1).Where(i=>ps.nodePool[i].id==i && ps.nodePool[i].networkId==main)
                .Select(i=>factory.entityPool[ps.nodePool[i].entityId].pos).OrderBy(p=>Math.Min((p-start).sqrMagnitude,(p-goal).sqrMagnitude)))
            {
                // Another one is only worth it right here.
                if(another && Math.Min((pos-start).sqrMagnitude,(pos-goal).sqrMagnitude)>3600f) break;
                if(pads.All(p=>(p-pos).sqrMagnitude>=144f)) pads.Add(pos);
                if(pads.Count==40) break;
            }
            yield return null;
            var map=SurfaceGround.Map(planet,start);
            float reach=player.mecha.buildArea-2;
            int tries=0,clear=0,near=0;
            long asked=0,cold=0;
            var shops=Shops();
            var beside=machine.ID==2302 ? shops.Sets.Where(s=>!Smelters(s) && (!another ||
                Math.Min((CellCenter(s)-start).sqrMagnitude,(CellCenter(s)-goal).sqrMagnitude)<=3600f))
                .OrderBy(s=>Detour(s,goal)).FirstOrDefault() : null;
            bool paired=beside!=null;
            if(paired) pads.Insert(0,CellCenter(beside));
            foreach(var pad in pads)
            {
                var tiles=new BeltSurfaceGrid(planet,pad);
                for(int radius=6;radius<=27;radius+=3)
                for(int k=0;k<16;k++)
                {
                    yield return null;
                    // The clearance index refuses every place while it still reads new plans.
                    while(cold<1800 && !MuzzleClearance.Ready(factory))
                    {
                        if(asked!=GameMain.gameTick) { asked=GameMain.gameTick; cold++; }
                        yield return null;
                    }
                    int x=(int)Math.Round(radius*Math.Cos(k*Math.PI/8)),y=(int)Math.Round(radius*Math.Sin(k*Math.PI/8));
                    if(!tiles.Contains(new BeltRouting.Cell(x-6,y-6)) || !tiles.Contains(new BeltRouting.Cell(x+6,y+6))) continue;
                    tries++;
                    var parts=new List<BuildPreview>();
                    for(int i=0;i<count;i++)
                    {
                        var part=WorkshopBuilding(tiles,machine,null,x+(i%2==0 ? -2 : 2),y+(i<2 ? -2 : 2));
                        if(!SurfaceGround.FacilityFits(planet,part.desc,part.lpos,part.lrot)) break;
                        parts.Add(part);
                    }
                    if(parts.Count<count) continue;
                    var hardware=parts.ToArray();
                    if(!LandingGround.Fits(factory,hardware)) continue;
                    clear++;
                    var center=Vector3.zero;
                    foreach(var part in hardware) center+=part.lpos/count;
                    if(machine.ID==2302 && !SmeltSpace(shops,center)) continue;
                    Vector3 stand; float walked;
                    if(!map.TryApproach(center,8,out stand,out walked,p=>(!paired || beside.All(id=>Loose(factory,id) &&
                        (factory.entityPool[id].pos-p).sqrMagnitude<=reach*reach)) && hardware.All(h=>(h.lpos-p).sqrMagnitude<=reach*reach &&
                        SurfaceSupply.OutsideFacility(p,h,.8f)))) continue;
                    near++;
                    var poles=power.Link(main,hardware,center,stand,reach);
                    if(poles==null || poles.Length>HandLimit) continue;
                    var all=poles.Concat(hardware).ToArray();
                    if(!SurfaceSupply.KeepsMiners(factory,all) || poles.Length>0 && !LandingGround.Fits(factory,all)) continue;
                    CellLog("site machine="+machine.ID+"x"+count+" poles="+poles.Length+" tries="+tries+" walk="+(int)walked+
                        (machine.ID==2302 ? " assemblerM="+(beside==null ? -1 : (int)(CellCenter(beside)-center).magnitude)+" shared="+paired+
                        " speed="+machine.prefabDesc.assemblerSpeed+" kW="+machine.prefabDesc.workEnergyPerTick*60/1000 : ""));
                    // Its parts are few enough for the hands, and it runs on
                    // whatever the grid can spare.
                    yield return new AutoBuilder(all,stand,"작업대",FactoryStock.In(factory),.05)
                        {Phase=Phase,ExpeditionEquipment=true,RecheckUnpaidLayout=true,benchInstallation=true,
                         CommissioningPower=true,cellKit=true,AsQuoted=machine.ID==2302};
                    yield break;
                }
                paired=false;
            }
            CellLog("rejected pads="+pads.Count+" tries="+tries+" clear="+clear+" near="+near);
        }

        private static readonly ConditionalWeakTable<PlanetFactory,LogisticsBench> activeBenches=
            new ConditionalWeakTable<PlanetFactory,LogisticsBench>();

        internal int OnlyKitGap()
        {
            int missing=0;
            if(bill!=null && player!=null && player.package!=null)
                foreach(var p in bill)
                    if(p.Value>RemoteIndustry.Spendable(player,p.Key))
                    {
                        if(missing!=0) return 0;
                        missing=p.Key;
                    }
            return missing;
        }

        // A finite order remains attached to its research controller between
        // walks and flights. Only a completed, paid layout can accept a load.
        internal sealed class LogisticsBench : IDisposable
        {
            private sealed class Cell
            {
                internal string Name;
                internal int[] Recipes;
                internal int Attempts;
                internal long Retry,RefillAfter;
                internal bool Repeating;
                internal int SharedRaw;
                internal long BillUntil;
                internal bool Returned;
                internal Dictionary<int,int> Due;
                // A later charge reuses removed dictionary entries in reverse
                // order. Supply visits inputs in enumeration order, so an empty
                // bill can still determine the next route. Keep only the free
                // indices; no inventory is represented by these positions.
                private int slots;
                private readonly List<int> free=new List<int>();
                internal int[] Vacancies()
                {
                    slots=Math.Max(slots,Due.Count);
                    int n=slots-Due.Count;
                    if(free.Count>n) free.RemoveRange(n,free.Count-n);
                    return free.ToArray();
                }
                internal void Settle(int item)
                {
                    int index=Due.Keys.TakeWhile(i=>i!=item).Count();
                    foreach(int vacant in Vacancies().OrderBy(i=>i))
                        if(vacant<=index) index++;
                    if(Due.Remove(item)) free.Add(index);
                }
                internal void ResetOrder()
                {
                    free.Clear(); slots=Due.Count;
                }
                internal void LoadOrder(int[] vacant)
                {
                    ResetOrder();
                    if(vacant==null || vacant.Distinct().Count()!=vacant.Length ||
                        vacant.Any(i=>i<0 || i>=Due.Count+vacant.Length)) return;
                    var pairs=Due.ToArray();
                    Due.Clear(); slots=pairs.Length+vacant.Length;
                    int j=0;
                    for(int i=0;i<slots;i++)
                    {
                        if(vacant.Contains(i)) Due.Add(-i-1,0);
                        else { Due.Add(pairs[j].Key,pairs[j].Value); j++; }
                    }
                    foreach(int i in vacant) Due.Remove(-i-1);
                    free.AddRange(vacant);
                }
                internal BuildPreview Box;
                internal SavedWork Paid;
                internal long[] Stamp;
                internal StorageComponent Store;
                internal int Id;
                internal bool Valid(PlanetFactory f)
                {
                    if (f==null || f.factoryStorage==null || f.factorySystem==null || Paid==null || !Paid.ByCompanion ||
                        Paid.Invalidated || Paid.Retiring || Paid.Owners==null || Stamp==null ||
                        Id<=0 || Id>=f.entityCursor || Paid.Owners.Length!=Stamp.Length) return false;
                    for (int i=0;i<Stamp.Length;i++)
                    {
                        int e=Paid.Owners[i];
                        if (Stamp[i]<=0 || FactoryStock.Generation(f,e)!=Stamp[i]) return false;
                        if (e!=Id && f.entityPool[e].assemblerId==0) continue;
                        for(int j=0;j<16;j++)
                        {
                            bool output; int other,slot;
                            f.ReadObjectConn(e,j,out output,out other,out slot);
                            if(other==0 || Array.IndexOf(Paid.Owners,other)>=0) continue;
                            if(other<0 || other>=f.entityCursor || f.entityPool[other].id!=other) return false;
                            var linked=f.entityPool[other];
                            if(linked.inserterId>0 && linked.inserterId<f.factorySystem.inserterCursor)
                            {
                                var arm=f.factorySystem.inserterPool[linked.inserterId];
                                if(arm.id==linked.inserterId && arm.entityId==other && !arm.bidirectional &&
                                    arm.pickTarget==e && arm.insertTarget!=e) continue;
                            }
                            if(!output || linked.beltId<=0 || f.cargoTraffic==null ||
                                linked.beltId>=f.cargoTraffic.beltCursor || f.cargoTraffic.beltPool[linked.beltId].entityId!=other)
                                return false;
                        }
                    }
                    return Store!=null && Store.entityId==Id && Store.id>0 && Store.id<f.factoryStorage.storageCursor &&
                        f.entityPool[Id].storageId==Store.id && f.factoryStorage.storagePool[Store.id]==Store &&
                        ConstructionRecovery.RequiredConnections(f,Paid);
                }
            }

            private readonly Player player=AutomationActor.Current;
            private readonly PlanetData planet=AutomationActor.Planet;
            private readonly PlanetFactory factory=AutomationActor.Current.factory;
            private readonly GameHistoryData history=GameMain.history;
            private readonly List<Cell> cells=new List<Cell>();
            private Cell current;
            private AutoBuilder job;
            private SurfaceWalk walk;
            private RoadFuel roadFuel;
            internal int FuelClaim(int item)
            {
                int due=0;
                foreach(var c in cells) if(c.Due!=null) due+=Qty(c.Due,item);
                return due;
            }
            private long review,report,started;
            internal bool Finished;
            internal bool Waiting {get {return opening && !Finished;}}
            internal bool KitDelivered {get {return opening && delivered;}}
            private long waterWait;
            private long stoneReview;
            internal bool FinishingKit {get {return Waiting && kitBase!=null && kitBase.Count!=0;}}
            internal bool Busy {get {return FinishingKit || current!=null || job!=null || walk!=null || waterWait>GameMain.gameTick;}}
            internal string Status {get {return job==null ? "Logistics bench" : job.Status;}}
            // Nothing is left to produce: a short pickup and the hand forge end
            // the first station order. A paid row of something else can wait.
            internal bool ReadyToCollect
            {
                get
                {
                    if(!Waiting || Mall || order==null || current!=null || job!=null || !history.TechUnlocked(1605)) return false;
                    foreach(var part in order)
                    {
                        int id=part.Key,left=Remaining(id);
                        if(left>0 && !cells.Any(c=>c.Paid!=null && c.Store!=null && c.Store.GetItemCount(id)>=left)) return false;
                    }
                    return true;
                }
            }

            internal static bool Reserved(PlanetFactory f,int id)
            {
                LogisticsBench bench;
                return f!=null && id>0 && activeBenches.TryGetValue(f,out bench) &&
                    bench.cells.Any(c=>c.Paid!=null && Array.IndexOf(c.Paid.Owners,id)>=0) && FactoryStock.Generation(f,id)>0;
            }

            // The mall's wind recipe already runs from its own bin. A small
            // top-up must not replace the active station bill or borrow its walk.
            internal static LogisticsBench HelpMall(PlanetFactory f)
            {
                LogisticsBench b;
                return f!=null && activeBenches.TryGetValue(f,out b) && b.Mall && !b.Busy &&
                    b.player==AutomationActor.Current && b.wind!=null && b.wind.Valid(f) ? b : null;
            }
            internal int WindBin() { return wind.Id; }
            internal int SpareWind() { return OnShelf(wind,null,2203); }
            internal Dictionary<int,int> WindInputs(int missing,bool reserve)
            {
                var bill=new Dictionary<int,int>();
                var r=LDB.recipes.Select(wind.Recipes[0]);
                for(int i=0;i<r.Items.Length;i++)
                {
                    int item=r.Items[i],n=missing*r.ItemCounts[i]-In(wind,item);
                    // Wind's iron, gears and coils have no producing mall cell.
                    // Protect even the portion of a station bill not yet carried.
                    if(n>0) bill[item]=n+(reserve ? ReservedDue(wind,item) : 0);
                }
                return bill;
            }
            internal int WindTransfer(int missing,bool supply)
            {
                if(HelpMall(factory)!=this || (factory.entityPool[wind.Id].pos-player.position).sqrMagnitude>64) return 0;
                if(supply)
                    foreach(var p in WindInputs(Math.Max(0,missing-SpareWind()),false))
                    {
                        int n=Math.Min(ForCell(wind,p.Key),p.Value);
                        int moved=MallStock.Transfer(player.package,wind.Store,p.Key,n);
                        if(moved<=0) continue;
                        if(wind.Due.ContainsKey(p.Key))
                        {
                            wind.Due[p.Key]=Math.Max(0,wind.Due[p.Key]-moved);
                            if(wind.Due[p.Key]==0) wind.Settle(p.Key);
                        }
                        PaidInput(wind,p.Key,moved);
                        Log("help wind load "+p.Key+"x"+moved);
                    }
                int got=MallStock.Transfer(wind.Store,player.package,2203,Math.Min(missing,SpareWind()));
                if(got>0 && observedBins.ContainsKey(2203)) observedBins[2203]=In(wind,2203);
                if(supply || got>0) FactoryStock.Changed(factory);
                return got;
            }

            // Parts of the first station that lie in the bag after the study. A job that makes room there
            // may not put them away: the bench would have to make them a second time. What has not left its
            // cell yet is no reason to hold other pieces of the same kind.
            internal static Dictionary<int,int> KitParts(PlanetFactory f,Player actor)
            {
                var parts=new Dictionary<int,int>();
                LogisticsBench b;
                if(f==null || !activeBenches.TryGetValue(f,out b) || b.player!=actor || !b.Waiting || b.Mall ||
                    b.order==null || !b.history.TechUnlocked(1605) || b.kitBase!=null && b.kitBase.Count==0) return parts;
                foreach(var part in b.order)
                {
                    int n=part.Value-Math.Min(part.Value,In(b.Source(part.Key),part.Key)),prior=0;
                    if(n<=0) continue;
                    if(b.kitBase!=null) b.kitBase.TryGetValue(part.Key,out prior);
                    parts[part.Key]=n+prior;
                }
                foreach(int id in new[]{2103,2104,1406,5002}) parts[id]=int.MaxValue;
                return parts;
            }

            // A second controller may find the unfinished order from RestoreBench.
            internal static LogisticsBench OpeningBench(PlanetFactory f,Player actor)
            {
                LogisticsBench b;
                if(f==null || actor==null || actor!=AutomationActor.Current || !AutomationActor.IsCompanion || actor.factory!=f) return null;
                if(!activeBenches.TryGetValue(f,out b)) return new LogisticsBench();
                if(b.player==actor && b.history==GameMain.history && b.Waiting && !b.Mall && b.order!=null) return b;
                activeBenches.Remove(f);
                Log("stale entry dropped player="+(b.player==actor)+" history="+(b.history==GameMain.history)+
                    " finished="+b.Finished+" order="+(b.order!=null)+" opening="+b.opening+" mall="+b.Mall);
                return new LogisticsBench();
            }

            internal static bool WindOnShelf(PlanetFactory f)
            {
                LogisticsBench b;
                return f!=null && activeBenches.TryGetValue(f,out b) && b.Mall && b.wind!=null &&
                    b.wind.Valid(f) && In(b.wind,2203)>=80;
            }

            internal static void Note(string message) { Log(message); }

            private static void Log(string note)
            {
                Debug.Log("DSP Layout Planner site search: bench tick="+GameMain.gameTick+" "+note);
            }

            // The chest of iron ingots with gears, coils, copper and circuits closest to it.
            private Vector3 Larder()
            {
                var boxes=MallStock.In(factory).Where(b=>!b.Shelf && b.Entity>0 && b.Entity<factory.entityCursor &&
                    (b.Item==1101 || b.Item==1104 || b.Item==1201 || b.Item==1202 || b.Item==1301) && Spare(b,true)>0).ToArray();
                var best=player.position;
                float low=float.MaxValue;
                foreach(var box in boxes.Where(b=>b.Item==1101))
                {
                    var pos=factory.entityPool[box.Entity].pos;
                    float sum=0;
                    foreach(int item in new[]{1104,1201,1202,1301})
                        sum+=Math.Min(400,boxes.Where(b=>b.Item==item).Select(b=>(factory.entityPool[b.Entity].pos-pos).magnitude)
                            .DefaultIfEmpty(400f).Min());
                    if(chemistry!=null && chemistry.Valid(factory))
                        sum+=Math.Min(400,(factory.entityPool[chemistry.Id].pos-pos).magnitude)/2;
                    if(sum>=low) continue;
                    low=sum; best=pos;
                }
                return best;
            }

            private static int Machine(int recipe)
            {
                return recipe==24 || recipe==31 ? 2309 : recipe==65 || recipe==66 || recipe==59 || recipe==63 || recipe==57 || recipe==LDB.items.Select(1108).maincraft.ID ? 2302 : 2303;
            }

            // The first smelters of the network go around the first tower. A
            // cell takes that ground only if there is no other.
            private bool Site(Cell cell)
            {
                var taken=opening || blocks==null ? null : blocks.FirstRowGround();
                long costAt=PlanCost.Start();
                try { return SurfaceSupply.TrySites(()=>SearchSite(cell,taken) || taken!=null && SearchSite(cell,null)); }
                finally { PlanCost.End("benchSite",costAt); }
            }
            private bool SearchSite(Cell cell,Func<BuildPreview,bool> taken)
            {
                var owner=RemoteIndustry.Current;
                var power=new SurfacePower(planet,history){Phase=owner.Campaign};
                power.BeginPlacementSurvey();
                var map=SurfaceGround.Map(planet,player.position);
                float reach=player.mecha.buildArea-2;
                // The cells hand their parts to each other. A new one stands beside the others. The acid cell belongs to the
                // oil tanks and needs few trips. It must not draw the others away from the chests that feed them.
                var yard=cells.Where(x=>x!=cell && x!=chemistry && x.Valid(factory)).Select(x=>factory.entityPool[x.Id].pos).ToArray();
                var middle=yard.Length>0 ? player.position : Larder();
                if(yard.Length>0)
                {
                    middle=new Vector3(0,0,0);
                    foreach(var place in yard) middle+=place/yard.Length;
                }
                var centers=yard.Concat(MallStock.In(factory).Where(b=>b.Item==1101 || b.Item==1201 || b.Item==1202)
                    .Select(b=>factory.entityPool[b.Entity].pos).OrderBy(p=>(p-middle).sqrMagnitude)
                    .Concat(new[]{player.position}));
                if(cell==chemistry)
                    centers=Enumerable.Range(1,factory.factoryStorage.tankCursor-1)
                        .Select(i=>factory.factoryStorage.tankPool[i])
                        .Where(t=>t.id>0 && t.fluidId==1114 && FactoryStock.Generation(factory,t.entityId)>0)
                        .OrderByDescending(t=>t.fluidCount)
                        .Select(t=>factory.entityPool[t.entityId].pos).Concat(centers);
                int tries=0,ports=0,clear=0,approaches=0,powered=0;
                var ps=factory.powerSystem;
                var nodes=Enumerable.Range(1,ps.nodeCursor-1).Where(i=>ps.nodePool[i].id==i &&
                    ps.nodePool[i].networkId>0 && FactoryStock.Generation(factory,ps.nodePool[i].entityId)>0)
                    .Select(i=>factory.entityPool[ps.nodePool[i].entityId].pos)
                    .OrderBy(pos=>(pos-middle).sqrMagnitude);
                var pads=new List<Vector3>();
                foreach (var pos in centers.Concat(nodes))
                {
                    if (!pads.Any(p=>(pos-p).sqrMagnitude<144)) pads.Add(pos);
                    // Losing an essential site discards the whole bench.
                    // Keep the local search budget for optional mall cells.
                    if(!opening && cell!=wind && cell!=stations && pads.Count==36) break;
                }
                foreach (var anchor in pads)
                {
                    var grid=new BeltSurfaceGrid(planet,anchor);
                    foreach (int radius in new[]{7,10,13,16,19,22,25,28,31})
                    for (int k=0;k<8;k++)
                    {
                        int x=radius*Math.Sign((int)Math.Round(2*Math.Cos(k*Math.PI/4)));
                        int y=radius*Math.Sign((int)Math.Round(2*Math.Sin(k*Math.PI/4)));
                        if (!grid.Contains(new BeltRouting.Cell(x-12,y-12)) || !grid.Contains(new BeltRouting.Cell(x+12,y+12))) continue;
                        var sink=WorkshopBuilding(grid,LDB.items.Select(2101),null,x,y);
                        if (!SurfaceGround.FacilityFits(planet,sink.desc,sink.lpos,sink.lrot)) continue;
                        foreach (int offset in new[]{4,5,6})
                        {
                            tries++;
                            var pieces=new List<BuildPreview>{sink};
                            int lane=0;
                            foreach (var delta in new[]{Vector3.right,Vector3.left,Vector3.forward,Vector3.back})
                            {
                                int dx=(int)delta.x*offset,dy=(int)delta.z*offset;
                                int recipe=cell.Recipes[lane];
                                var core=WorkshopBuilding(grid,LDB.items.Select(Machine(recipe)),LDB.recipes.Select(recipe),x+dx,y+dy);
                                if (!SurfaceGround.FacilityFits(planet,core.desc,core.lpos,core.lrot)) continue;
                                var parts=new List<BuildPreview>{core};
                                if (!MotorPorts(planet,core,sink,null,true,parts)) continue;
                                pieces.AddRange(parts);
                                if (++lane==cell.Recipes.Length) break;
                            }
                            if (lane!=cell.Recipes.Length) continue;
                            ports++;
                            var hardware=pieces.OrderBy(p=>p.desc.isInserter).ToArray();
                            if (taken!=null && hardware.Any(taken)) continue;
                            if (!LandingGround.Fits(factory,hardware)) continue;
                            clear++;
                            Vector3 stand; float distance;
                            if (!map.TryApproach(sink.lpos,7,out stand,out distance,p=>
                                hardware.All(h=>(h.lpos-p).sqrMagnitude<=reach*reach && (h.lpos2-p).sqrMagnitude<=reach*reach &&
                                    (h.desc.isInserter || SurfaceSupply.OutsideFacility(p,h,.8f))))) continue;
                            approaches++;
                            long watts; int cost;
                            var supply=power.Plan(hardware,sink.lpos,stand,reach,out watts,out cost);
                            var site=new FactoryPowerSite{Production=hardware,Center=sink.lpos,Stand=stand,Reach=reach};
                            if (supply==null || !power.MeetsMargin(site,supply))
                            {
                                // Plan() can cover nominal load without the
                                // operating margin. Quote and pay the wind bank
                                // together with the worker's finite installation.
                                supply=power.PlanGridExpansion(site);
                                if (supply==null || !power.MeetsMargin(site,supply) || !owner.Campaign.CanBuild(supply)) continue;
                            }
                            powered++;
                            if (taken!=null && supply.Any(taken)) continue;
                            var all=supply.Concat(hardware).ToArray();
                            if (!SurfaceSupply.KeepsMiners(factory,all) || !LandingGround.Fits(factory,all)) continue;
                            Log("site "+cell.Name+" power="+supply.Length+" span="+string.Join(",",hardware.Where(p=>p.desc.isInserter).Select(p=>p.parameters[0]))+
                                " yard="+yard.Length+" metres="+(yard.Length==0 ? 0 : (int)yard.Min(p=>(p-sink.lpos).magnitude)));
                            cell.Box=sink;
                            job=new AutoBuilder(all,stand,"Bench "+cell.Name,FactoryStock.In(factory),1)
                                {Phase=owner.Campaign,ExpeditionEquipment=true,RecheckUnpaidLayout=true,benchInstallation=true};
                            return true;
                        }
                    }
                }
                Log("rejected "+cell.Name+" layouts="+tries+" ports="+ports+" clear="+clear+" approaches="+approaches+" powered="+powered);
                return false;
            }

            // With both facilities installed, ask the game's selector for
            // an alternative on the same paid endpoints. Only an unissued
            // arm may move. Normal clearance and payment still follow.
            private bool RetryArm(BuildPreview arm)
            {
                if(arm==null || job==null || job.savedWork==null || arm.objId!=0 ||
                    job.waiting.Count!=0 || job.built.ContainsKey(arm) || arm.input==null || arm.output==null ||
                    !arm.desc.isInserter || !job.savedWork.ByCompanion) return false;
                int index=Array.IndexOf(job.savedWork.Parts,arm);
                int from,to;
                if(index<0 || job.savedWork.Issued[index] || job.savedWork.Owners[index]!=0 ||
                    !job.built.TryGetValue(arm.input,out from) || !job.built.TryGetValue(arm.output,out to) ||
                    !SorterPlacement.Bound(factory,from,arm.input) || !SorterPlacement.Bound(factory,to,arm.output) ||
                    !AutoBuilder.RetryArm(job.armFailures,arm)) return false;
                Log("retry arm "+from+"/"+arm.inputFromSlot+">"+to+"/"+arm.outputToSlot);
                foreach(var pose in arm.output.desc.slotPoses)
                {
                    var at=arm.output.lpos+arm.output.lrot*pose.position;
                    var probe=new BuildPreview{item=arm.item,desc=arm.desc,inputObjId=from,outputObjId=to,
                        lpos=arm.lpos,lpos2=at,inputToSlot=1,outputFromSlot=0};
                    var v=SorterPlacement.Select(factory,probe);
                    int span;
                    if(v==null || v.condition!=EBuildCondition.Ok || v.inputObjId!=from || v.outputObjId!=to ||
                        v.inputFromSlot==arm.inputFromSlot && v.outputToSlot==arm.outputToSlot ||
                        SorterPlacement.Geometry(factory,v,out span)!=EBuildCondition.Ok) continue;
                    probe.inputFromSlot=v.inputFromSlot;probe.outputToSlot=v.outputToSlot;
                    probe.lpos=v.lpos;probe.lpos2=v.lpos2;probe.lrot=v.lrot;probe.lrot2=v.lrot2;
                    probe.inputOffset=v.inputOffset;probe.outputOffset=v.outputOffset;
                    probe.SetOneParameter(span);
                    if(!LandingGround.Fits(factory,new[]{probe})) continue;
                    SorterRepair.Redirect(arm,probe);
                    job.pendingClearance=new[]{arm};
                    job.routedGroup=null;
                    return true;
                }
                return false;
            }

            private void Bind(Cell c)
            {
                c.Paid=job.ConstructionWork;
                if (c.Paid==null || c.Paid.Owners==null || c.Paid.Owners.Length==0)
                    throw new ProductionSiteUnavailable("bench receipt");
                c.Id=job.GetBuiltEntity(c.Box);
                c.Store=factory.factoryStorage.storagePool[factory.entityPool[c.Id].storageId];
                c.Stamp=c.Paid.Owners.Select(e=>FactoryStock.Generation(factory,e)).ToArray();
                c.Attempts=0; c.Retry=0;
                Log("built "+c.Name+" box="+c.Id+" valid="+c.Valid(factory));
                if (!c.Valid(factory) || c.Store.grids.Any(g=>g.count>0))
                    throw new ProductionSiteUnavailable("bench ownership");
                if(RemoteIndustry.Current.ParkLine(factory,c.Paid,2104,2101,c.Id,0)==null)
                    throw new ProductionSiteUnavailable("bench receipt registration");
                FactoryStock.Changed(factory);
            }

            private bool Approach(Cell c)
            {
                if(!c.Valid(factory)) throw new ProductionSiteUnavailable("bench changed");
                if (InReach(c.Id)) return true;
                errandAt=0;
                var pos=factory.entityPool[c.Id].pos;
                // Every cell around can be opened from the middle of the yard.
                var yard=cells.Where(x=>x.Valid(factory) && (factory.entityPool[x.Id].pos-pos).sqrMagnitude<=1600)
                    .Select(x=>factory.entityPool[x.Id].pos).ToArray();
                var middle=new Vector3(0,0,0);
                foreach (var p in yard) middle+=p/yard.Length;
                if (yard.Length>2 && (middle-pos).sqrMagnitude<=484) walk=SurfaceWalk.BeginApproach(player,middle,4,8);
                else walk=SurfaceWalk.BeginApproach(player,pos,HandReach-6,HandReach);
                return false;
            }

            private const float HandReach=32;
            private bool InReach(int id)
            {
                return (factory.entityPool[id].pos-player.position).sqrMagnitude<=HandReach*HandReach &&
                    AutoBuilder.WithinSelectRange(player,id);
            }

            private void Deliver(Cell c)
            {
                if (!Approach(c)) return;
                int total=0;
                foreach(var part in c.Due.ToArray())
                {
                    int units=Math.Min(ForCell(c,part.Key),part.Value);
                    int moved=MallStock.Transfer(player.package,c.Store,part.Key,units);
                    total+=moved;
                    if(moved>0) Log("load "+c.Name+" "+part.Key+"x"+moved);
                    c.Due[part.Key]-=moved;
                    if(c.Due[part.Key]==0) c.Settle(part.Key);
                    if(Mall && moved>0) PaidInput(c,part.Key,moved);
                }
                if(opening && c==chips)
                {
                    // Silicon beyond the order is smelted here for the next one. In the bag it only took room.
                    var silicon=LDB.items.Select(1003);
                    int spare=Math.Min(ForCell(c,1003)-Qty(c.Due,1003),
                        ReactorFuel.Room(c.Store,silicon)-(c.Due.Count>0 ? 11 : 6)*silicon.StackSize);
                    int extra=spare<=0 ? 0 : MallStock.Transfer(player.package,c.Store,1003,spare);
                    if(extra>0) Log("load "+c.Name+" extra 1003x"+extra);
                    total+=extra;
                }
                // A refill for a full box would call the companion back at
                // once, for as long as the box stays full.
                if(total>0) mallFailures=0;
                if(total==0 && c.Repeating) ReturnBill(c,"full");
                FactoryStock.Changed(factory);
                current=null;
            }

            // A box behind two lines keeps the same two thirds of its room.
            // So does one whose inlet has stopped. No growth is measured for
            // either. The opening bench asks them only when no other box can
            // help. Coils beside the first motor line belong to no matrix.
            private int Spare(MallStock.Box b,bool shared=false)
            {
                return BenchParcel(b,shared,false);
            }
            private int BenchParcel(MallStock.Box b,bool shared,bool pickup)
            {
                if(b.Locker!=null || Reserved(factory,b.Entity) || !PlayerStock.Allowed(factory,b.Entity,b.Item)) return 0;
                if(FactoryStock.Foreign(factory,b.Entity)) return b.PickupCount(factory);
                int normal=b.PickupCount(factory);
                bool last=shared && !Mall && (b.Item==1202 || b.Item==1201 || b.Item==1301);
                if(normal>0 || (Mall || shared ? b.Exports<1 : b.Exports!=1) || b.UnfilteredExport || !b.Supplied) return normal;
                bool stopped=!last && (!FactoryStock.MatrixPart(factory,b.Entity) || FactoryStock.BoxRate(factory,b.Entity)<=0);
                // The first factory makes gears for one belt line. Its box is full
                // while the kit of the next station waits for a few hundred. Two
                // thirds stay in the box, so the line behind it loses nothing.
                bool part=Mall && (b.Item==1202 || b.Item==1201 || b.Item==1301) && !PlayerStock.Grown(factory);
                bool loan=Mall && b.Exports==1 && (stopped || b.Protected==int.MaxValue) &&
                    blocks!=null && (part || blocks.CanLend(b.Item));
                if(stopped && !loan) return normal;
                int held,capacity;
                if(!b.ProductCapacity(b.Find(factory),LDB.items.Select(b.Item).StackSize,out held,out capacity)) return 0;
                loan=loan && (part || held*10L>=capacity*9L);
                if(stopped && !loan) return normal;
                var sys=factory.factorySystem;
                int arms=0;
                for(int i=loan ? 0 : 1;i<(loan ? 16 : sys.inserterCursor);i++)
                {
                    int k=i;
                    if(loan)
                    {
                        // Only the box's own sockets, even in a large factory.
                        bool output; int other,slot;
                        factory.ReadObjectConn(b.Entity,i,out output,out other,out slot);
                        if(other<=0 || other>=factory.entityCursor || factory.entityPool[other].id!=other) continue;
                        k=factory.entityPool[other].inserterId;
                        if(k<=0 || k>=sys.inserterCursor) continue;
                    }
                    var a=sys.inserterPool[k];
                    if(a.id!=k || a.pickTarget!=b.Entity && a.insertTarget!=b.Entity) continue;
                    if(a.bidirectional || a.filter!=b.Item || !last && (FactoryStock.Generation(factory,a.entityId)<=0 ||
                        FactoryStock.Generation(factory,a.pickTarget)<=0 || FactoryStock.Generation(factory,a.insertTarget)<=0)) return 0;
                    if(a.pickTarget==b.Entity) arms++;
                }
                if(arms!=b.Exports) return 0;
                long reserved=FactoryStock.InstallationNeeds(factory).Due(b.Item);
                int floor=loan && b.Protected==int.MaxValue ? 0 : b.Protected;
                int spare=b.Item==1101 || b.Item==1104 || b.Item==1109 || b.Item==1005 ?
                    (int)Math.Max(0,held-Math.Max(floor,capacity*2/3)-reserved) :
                    ComponentParcel(b.Item,held,capacity,last && (b.Exports>1 || floor==int.MaxValue) ? 0 : floor,b.ReservedExport,reserved);
                if(pickup && spare>0 && loan)
                    Log("full box lends entity="+b.Entity+" item="+b.Item+" held="+held+" capacity="+capacity+" for=bench");
                return spare;
            }

            private bool Near(int id)
            {
                var pos=factory.entityPool[id].pos;
                if (InReach(id)) return true;
                errandAt=0;
                Log("approach "+id+" distance="+(int)(pos-player.position).magnitude);
                walk=SurfaceWalk.BeginApproach(player,pos,HandReach-6,HandReach);
                return false;
            }

            // Until pickup all bag contents may belong to paused jobs. During
            // the final circuit only count increases over the starting stacks.
            private Dictionary<int,int> kitBase;
            private readonly HashSet<string> kitWaits=new HashSet<string>();
            private long kitMoved,kitMark,kitCheck,kitShort;

            private int Held(int item)
            {
                int free=RemoteIndustry.Spendable(player,item);
                if(item==1004 && free>0 && Waiting && !history.TechUnlocked(1605))
                {
                    var owner=RemoteIndustry.Current;
                    if(owner==null || !owner.Scaling || owner.Campaign.Controller==null) return 0;
                    free=Math.Max(0,free-owner.Campaign.Controller.BenchTitaniumFloor());
                }
                if(kitBase==null || !Waiting || !order.ContainsKey(item) &&
                    item!=2103 && item!=1406 && item!=2104 && item!=5002) return free;
                int prior;
                return kitBase.TryGetValue(item,out prior) ?
                    Math.Min(free,Math.Max(0,player.package.GetItemCount(item)-prior)) : 0;
            }

            internal void CheckKit(long tick)
            {
                if(kitBase==null || !Waiting || tick<kitCheck) return;
                kitCheck=tick+600;
                long mark=StockMark();
                if(mark!=kitMark) { kitMark=mark; kitMoved=tick; }
                if(tick-kitMoved<(FinishingKit ? 21600 : 432000)) return;
                ReleaseKit("nothing moves");
            }

            // Without a base the bench picks up part by part again, and every
            // other builder may use the worker in between.
            private void ReleaseKit(string reason)
            {
                Log("kit reserve released: "+reason);
                kitBase=null; kitShort=0;
            }

            private bool ShortForKit(long tick,string reason)
            {
                if(kitShort==0) kitShort=tick;
                if(tick-kitShort<36000) return WaitForKit(reason);
                ReleaseKit(reason);
                return false;
            }

            private bool WaitForKit(string reason)
            {
                if(kitWaits.Add(reason)) Log("collect waits for "+reason);
                return false;
            }

            private bool BeginKit(long tick)
            {
                if(!history.TechUnlocked(1605)) return WaitForKit("tech 1605");
                foreach(int id in new[]{93,21,95,96})
                    if(!history.RecipeUnlocked(id)) return WaitForKit("recipe "+id);
                // Each group is the terminal output of its own cell. Nothing
                // else in this order needs the space occupied by a finished group.
                foreach(var part in order)
                    if(In(Source(part.Key),part.Key)<part.Value) { kitShort=0; return WaitForKit("item "+part.Key); }

                // The worker stays with the bench until the ship is made.
                if(FuelBudget.Critical(ReactorFuel.StoredEnergy(player.mecha),ReactorFuel.WorkTarget(player.mecha)))
                    return ShortForKit(tick,"energy");

                // Share empty slots only once, leaving room for lab returns
                // and the first forge result. Later crafts release input slots.
                int slots=1,empty=StudyCargo.FreeSlots(player.package);
                foreach(var part in order)
                {
                    var proto=LDB.items.Select(part.Key);
                    int own=ReactorFuel.Room(player.package,proto)-empty*proto.StackSize;
                    slots+=(Math.Max(0,part.Value-own)+proto.StackSize-1)/proto.StackSize;
                    if(StudyCargo.ParcelRoom(player,proto)<own+slots*proto.StackSize)
                        return ShortForKit(tick,"bag room");
                }
                foreach(int id in order.Keys.Concat(new[]{2103,1406,2104,5002}))
                    kitBase[id]=player.package.GetItemCount(id);
                kitMoved=tick; kitShort=0;
                Log("kit reserve start");
                return true;
            }

            private int Room(int item)
            {
                var proto=LDB.items.Select(item);
                return Math.Max(0,StudyCargo.ParcelRoom(player,proto)-3*proto.StackSize);
            }

            private MallStock.Box Stocked(int item,int due,bool shared)
            {
                // What a trip brings per second counts, not the fullest chest of the home.
                int most=Math.Max(1,Math.Min(due,Room(item)));
                var yard=cells.Where(x=>x.Valid(factory)).Select(x=>factory.entityPool[x.Id].pos).ToArray();
                var best=MallStock.In(factory).Where(b=>b.Item==item && Spare(b,shared)>0)
                    .OrderByDescending(b=>!Mall || Spare(b,shared)>=Math.Min(due,Math.Min(60,InReach(b.Entity) ? 0 :
                        (factory.entityPool[b.Entity].pos-player.position).magnitude/3)))
                    .ThenByDescending(b=>Math.Min(Spare(b,shared),most)/TripSeconds(factory.entityPool[b.Entity].pos,yard))
                    .ThenBy(b=>(factory.entityPool[b.Entity].pos-player.position).sqrMagnitude).FirstOrDefault();
                if(best==null || !Mall) return best;
                // A few pieces are not worth the way. The chest gets two minutes to fill, then a small parcel is taken after all.
                float way=InReach(best.Entity) ? 0 : (factory.entityPool[best.Entity].pos-player.position).magnitude;
                long now=GameMain.gameTick,since;
                if(Spare(best,shared)>=Math.Min(due,Math.Min(60,way/3))) { thin.Remove(item); return best; }
                if(!thin.TryGetValue(item,out since) || now-since>18000) { thin[item]=now; return null; }
                if(now-since<7200) return null;
                thin.Remove(item);
                return best;
            }
            private readonly Dictionary<int,long> thin=new Dictionary<int,long>();

            // What the walk under way is for. Another job may take the turn on arrival, so the parcel is taken first.
            private int errandAt,errandItem,errandDue;
            private bool Errand(int at,int item,int due)
            {
                errandAt=at; errandItem=item; errandDue=due;
                return true;
            }
            internal static void CancelErrandAt(PlanetFactory f,int id)
            {
                LogisticsBench bench;
                if(id>0 && f!=null && activeBenches.TryGetValue(f,out bench) && bench.errandAt==id) bench.errandAt=0;
            }
            private void FinishErrand()
            {
                int at=errandAt,item=errandItem;
                errandAt=0;
                if(at<=0 || at>=factory.entityCursor || factory.entityPool[at].id!=at || !InReach(at)) return;
                // Another chest on the way may have filled a part of the bill.
                int still=errandDue;
                if(cells.Any(x=>Qty(x.Due,item)>0))
                    still=Math.Min(still,cells.Where(x=>x.Valid(factory)).Select(x=>Qty(x.Due,item)-ForCell(x,item))
                        .DefaultIfEmpty(0).Max()+(item==1114 ? 6 : 0));
                int due=Math.Min(still,Room(item)),n=0;
                if(due<=0) return;
                int tank=factory.entityPool[at].tankId;
                if(tank>0)
                {
                    if(item==1114) n=DrawSurplus(player,tank,1114,due);
                    if(n>0) Log("oil "+n+" on arrival");
                    return;
                }
                var box=MallStock.In(factory).FirstOrDefault(b=>b.Entity==at && b.Item==item);
                var store=box==null ? null : box.Find(factory);
                if(store==null) return;
                int take=Math.Min(due,BenchParcel(box,true,true));
                if(take>0) n=MallStock.Transfer(store,player.package,item,take);
                if(n<=0) return;
                FactoryStock.Collected(factory,store,item,n);
                Log("take "+item+"x"+n+" on arrival");
            }

            // Ten seconds at the chest, the way there and the way back to the nearest cell.
            private double TripSeconds(Vector3 chest,Vector3[] yard)
            {
                float back=yard.Length==0 ? 0 : yard.Min(p=>(p-chest).magnitude);
                return 10+(Math.Max(0,(chest-player.position).magnitude-HandReach)+Math.Max(0,back-HandReach))/8;
            }

            private bool Fetch(int item,int due)
            {
                bool stone=opening && !Mall && item==1005;
                bool shared=Mall || stone;
                var box=Stocked(item,due,shared);
                if(box==null && !shared) box=Stocked(item,due,shared=true);
                if(box==null) return false;
                if(stone && !FuelBudget.StoneParcel(Spare(box,shared),due,
                    GameMain.gameTick>=stoneReview || InReach(box.Entity)))
                    return false;
                if(!Near(box.Entity)) return Errand(box.Entity,item,due);
                int room=Room(item);
                int take=Math.Min(room,Math.Min(due,BenchParcel(box,shared,room>0 && due>0)));
                if(take<=0) return false;
                var store=box.Find(factory);
                int n=MallStock.Transfer(store,player.package,item,take);
                FactoryStock.Collected(factory,store,item,n);
                Log("take "+item+"x"+n);
                return n>0;
            }

            private Cell chemistry,drive,metal,chips,spares;
            private int acidRuns;
            private bool opening,delivered;
            private Dictionary<int,int> order;
            private int ore;
            private int oreLoad;
            private int trips;
            // The flight under way, to see whether it brought anything. Not saved: after a load it counts.
            private int flightItem,flightHeld,emptyFlights;
            private void SettleFlight()
            {
                if(flightItem==0) return;
                int got=player.package.GetItemCount(flightItem)-flightHeld;
                if(got<=0 && ++emptyFlights<=12 && trips>0) trips--;
                if(got<=0) Log("courier empty "+flightItem+" trips="+trips);
                flightItem=0;
            }
            private long postUnlock;
            private static readonly int[] supported={1103,1106,1107,1203,1204,1206,1303};

            private int Need(int item)
            {
                int n;
                return order.TryGetValue(item,out n) ? n : 0;
            }

            private Cell OrderCell(string name,int[] recipes,Dictionary<int,int> inputs)
            {
                var c=cells.FirstOrDefault(x=>x.Name==name);
                if(c==null)
                {
                    c=new Cell{Name=name,Recipes=recipes};
                    cells.Add(c);
                }
                c.Due=inputs.Where(p=>p.Value>0).ToDictionary(p=>p.Key,p=>p.Value);
                c.ResetOrder();
                return c;
            }

            internal bool Order(Dictionary<int,int> parts)
            {
                LogisticsBench registered;
                string reason=factory==null || player!=AutomationActor.Current || !AutomationActor.IsCompanion ||
                    player.factory!=factory ? "actor" :
                    activeBenches.TryGetValue(factory,out registered) || order!=null && !Finished ? "registered" :
                    parts==null || parts.Count==0 || parts.Any(p=>!supported.Contains(p.Key) || p.Value<=0 || p.Value>1000) ? "parts" :
                    cells.Any(c=>c.Paid!=null && !c.Valid(factory)) ? "cells" : null;
                if(reason!=null)
                {
                    if(order==null && GameMain.gameTick>=report)
                    {
                        report=GameMain.gameTick+36000;
                        Log("order refused reason="+reason);
                    }
                    return false;
                }
                order=new Dictionary<int,int>(parts);
                Bill();
                started=GameMain.gameTick;
                activeBenches.Add(factory,this);
                FactoryStock.Changed(factory);
                review=report=postUnlock=trips=0;
                Finished=delivered=opening=false;
                kitBase=null;
                Log("order "+string.Join(",",order.Select(p=>p.Key+"x"+p.Value)));
                return true;
            }

            private void Bill()
            {
                int alloy=(Need(1107)+3)/4*4;
                int titanium=Need(1106)+alloy,steel=Need(1103)+alloy;
                int containers=Need(1206),processors=Need(1303);
                int turbines=Need(1204)+2*containers;
                int motors=2*turbines;
                if(motors>0) motors+=24;
                int graphene=2*containers;
                acidRuns=(2*alloy+graphene/2+3)/4;
                if(acidRuns>0) acidRuns+=4;
                chemistry=OrderCell("chemistry",new[]{24,31},new Dictionary<int,int>{{1109,3*containers}});
                metal=OrderCell("metal",new[]{63,63,65,66},new Dictionary<int,int>{
                    {1101,3*(steel+(steel>0 ? 16 : 0))},{1004,2*(titanium+(titanium>0 ? 16 : 0))},{1116,2*alloy}});
                chips=OrderCell("chips",new[]{59,59,53,51},new Dictionary<int,int>{
                    {1003,8*processors+(processors>0 ? 16 : 0)},{1104,2*processors},{1301,2*processors}});
                drive=OrderCell("drive",new[]{97,97,98,99},new Dictionary<int,int>{
                    {1101,2*motors},{1201,motors},{1202,motors+2*turbines+(turbines>0 ? 24 : 0)},{1104,2*containers},{1123,graphene}});
                // Loose motors would be eaten by r98 in the mixed drive bin.
                // Only site this extra lane if a caller actually orders them.
                int loose=Need(1203);
                spares=OrderCell("spares",new[]{97},new Dictionary<int,int>{
                    {1101,2*loose},{1201,loose},{1202,loose}});
            }

            // Keep repair available even before pickup, e.g. if a bin lost
            // stock. Only order a shortage after every cell has come to rest.
            private string resting;
            private long restedAt;
            private bool Mend(long tick)
            {
                var missing=new Dictionary<int,int>();
                if(opening && history.TechUnlocked(1605) && acidRuns<=0 && cells.All(c=>c.Due.Count==0))
                    foreach(int id in order.Keys)
                    {
                        var c=id==1303 ? chips : id==1206 || id==1204 ? drive : id==1203 ? spares : metal;
                        int n=Remaining(id)-(c.Store==null ? 0 : c.Store.GetItemCount(id));
                        if(n>0) missing.Add(id,n);
                    }
                string now=missing.Count==0 ? null : string.Join(" ",cells.Where(c=>c.Store!=null).SelectMany(c=>c.Store.grids)
                    .Where(g=>g.count>0).Select(g=>g.itemId+"x"+g.count));
                if(now==null || now!=resting) { resting=now; restedAt=tick; return false; }
                if(tick-restedAt<3600) return false;
                resting=null;
                // Making the missing parts can need a flight. The worker is free for it.
                if(FinishingKit) ReleaseKit("mend");
                var kit=order;
                order=missing;
                Bill();
                order=kit;
                Log("mend "+string.Join(",",missing.Select(p=>p.Key+"x"+p.Value)));
                return true;
            }

            internal bool Done(out StorageComponent where)
            {
                where=delivered ? player.package : null;
                return delivered;
            }

            // A cell is searched within one tick. The clearance index refuses
            // every place while it still reads new buildings or plans.
            private long coldSince,coldAsked;
            private bool ColdGround()
            {
                long now=GameMain.gameTick;
                if(MuzzleClearance.Ready(factory))
                {
                    if(coldSince!=0) Log("ground index ready after="+(now-coldSince));
                    coldSince=0;
                    return false;
                }
                if(coldSince==0 || now-coldAsked>60) coldSince=now;
                coldAsked=now;
                if(now-coldSince<1800) return true;
                coldSince=0;
                Log("ground index still cold");
                return false;
            }
            // Losing an essential site discards the whole bench. Ground and
            // grid change while the other cells run, so look again first.
            private void RetrySite(Cell c,string what)
            {
                if(c.Attempts>=3) throw new ProductionSiteUnavailable(what);
                c.Retry=GameMain.gameTick+(c.Attempts==0 ? 3600 : c.Attempts==1 ? 14400 : 36000);
                c.Attempts++;
                Log("site retry "+what+" at="+c.Retry);
            }

            private bool Build(Cell c)
            {
                if(c.Paid!=null || c.Recipes.Any(id=>!history.RecipeUnlocked(id) ||
                    !history.ItemUnlocked(Machine(id)))) return false;
                if(c.Retry>GameMain.gameTick || !Mall && c.Attempts>=4) return false;
                if(ColdGround()) return true;
                current=c;
                var recipes=c.Recipes;
                bool found=Site(c);
                // Keep the entire bill. If the grid cannot host the full
                // cross, one machine can do both lanes' work in turn.
                if(!found && (c==chips || c==metal || c==drive) &&
                    c.Recipes.Length==4 && c.Recipes[0]==c.Recipes[1])
                {
                    c.Recipes=c.Recipes.Skip(1).ToArray();
                    found=Site(c);
                }
                if(!found)
                {
                    current=null;
                    c.Recipes=recipes;
                    if(!Mall) { RetrySite(c,"bench site "+c.Name); return false; }
                    // A new field may make the expansion fundable. Leave the
                    // other cells running while BlockWorks supplies power.
                    c.Retry=GameMain.gameTick+Pause(++c.Attempts);
                    Log("mall retry "+c.Name+" at="+c.Retry);
                    return false;
                }
                installationStock=Mall && c!=stations && c!=wind;
                return true;
            }

            private void CheckJob()
            {
                if(current!=null) Bind(current);
                else
                {
                    pumpId=job.GetBuiltEntity(pump);
                    pumpStamp=FactoryStock.Generation(factory,pumpId);
                    chemistry.Attempts=0; chemistry.Retry=0;
                    Log("built pump "+pumpId);
                }
                job.Dispose(); job=null;
                current=null; mallFailures=kitFailures=kitFull=0;
            }
            private BuildPreview pump;
            private int pumpId;
            private long pumpStamp;

            private bool SitePump()
            {
                var water=new SurfaceSupply(planet,history);
                var owner=RemoteIndustry.Current;
                var power=new SurfacePower(planet,history){Phase=owner.Campaign};
                power.BeginPlacementSurvey();
                var map=SurfaceGround.Map(planet,player.position);
                float reach=player.mecha.buildArea-2;
                var ps=factory.powerSystem;
                var pads=new List<Vector3>();
                foreach(var anchor in Enumerable.Range(1,ps.nodeCursor-1)
                    .Where(i=>ps.nodePool[i].id==i && ps.nodePool[i].networkId>0 &&
                        FactoryStock.Generation(factory,ps.nodePool[i].entityId)>0)
                    .Select(i=>factory.entityPool[ps.nodePool[i].entityId].pos)
                    .OrderBy(p=>(p-cells[0].Box.lpos).sqrMagnitude))
                {
                    if(pads.Any(p=>(p-anchor).sqrMagnitude<225)) continue;
                    pads.Add(anchor);
                    foreach(var p in water.BenchPumps(anchor))
                    {
                        Vector3 stand; float distance;
                        var layout=new[]{p};
                        if(!LandingGround.Fits(factory,layout) ||
                            !map.TryApproach(p.lpos,7,out stand,out distance,
                                q=>SurfaceSupply.OutsideFacility(q,p,.8f))) continue;
                        var site=new FactoryPowerSite{Production=layout,Center=p.lpos,Stand=stand,Reach=reach};
                        long watts; int cost;
                        var supply=power.Plan(layout,p.lpos,stand,reach,out watts,out cost);
                        if(supply==null || !power.MeetsMargin(site,supply))
                            supply=power.PlanGridExpansion(site);
                        if(supply==null || !power.MeetsMargin(site,supply) || !owner.Campaign.CanBuild(supply)) continue;
                        var all=supply.Concat(layout).ToArray();
                        if(!SurfaceSupply.KeepsMiners(factory,all) || !LandingGround.Fits(factory,all)) continue;
                        pump=p;
                        job=new AutoBuilder(all,stand,"Bench pump",FactoryStock.In(factory),1)
                            {Phase=owner.Campaign,ExpeditionEquipment=true,RecheckUnpaidLayout=true,benchInstallation=true};
                        Log("pump site power="+supply.Length);
                        return true;
                    }
                }
                return false;
            }

            // Load a few dozen complete r24 batches at a time. Keep space for
            // all three ingredients, graphite, products and sorter deliveries.
            private bool QuoteAcid()
            {
                if(acidRuns==0 || chemistry.Due.Keys.Any(k=>k!=1109)) return false;
                var box=chemistry.Store;
                int free=StudyCargo.FreeSlots(box)-(chemistry.Due.ContainsKey(1109) ? 4 : 0)-3;
                int runs=Math.Min(29,acidRuns);
                while(runs>0 && (runs*6+19)/20+(runs*4+19)/20+(runs*8+99)/100>free) runs--;
                if(runs<Math.Min(14,acidRuns)) return false;
                chemistry.Due[1005]=8*runs;
                stoneReview=GameMain.gameTick+7200;
                chemistry.Due[1114]=6*runs;
                chemistry.Due[1000]=4*runs;
                acidRuns-=runs;
                return true;
            }

            private bool Water(int due)
            {
                if(pumpStamp<=0 || FactoryStock.Generation(factory,pumpId)!=pumpStamp)
                    throw new ProductionSiteUnavailable("bench pump changed");
                int id=factory.entityPool[pumpId].minerId;
                var m=factory.factorySystem.minerPool[id];
                if(m.id!=id || m.entityId!=pumpId || m.type!=EMinerType.Water || m.insertTarget!=0)
                    throw new ProductionSiteUnavailable("bench water connection");
                if(!Near(pumpId)) return true;
                int n=TakeMinedProduct(player,factory,id,1000,Math.Min(due,PlayerStock.Free(factory,pumpId,1000,m.productCount)));
                if(Mall && n<due)
                {
                    // Product stops at 50. Finish the parcel here while the
                    // pump runs, without renewing the deadline on each drip.
                    long now=GameMain.gameTick;
                    if(waterWait==0 && n>0)
                    {
                        waterWait=now+FuelBudget.PumpWait(due-n,m.period,m.speed);
                        Log("water batch held="+Held(1000)+" left="+(due-n)+" until="+waterWait);
                    }
                    if(waterWait>now) { review=now+60; return true; }
                    waterWait=0;
                    heldOff[1000]=now+1200;
                    if(n>0) Log("water "+Held(1000));
                    return false;
                }
                if(n<due)
                {
                    if(waterWait==0 || n>0) waterWait=GameMain.gameTick+5400;
                    review=GameMain.gameTick+120;
                    if(GameMain.gameTick>=waterWait)
                    {
                        waterWait=0;
                        throw new ProductionSiteUnavailable("작업대 물 공급 대기 시간 초과");
                    }
                }
                else {waterWait=0;Log("water "+Held(1000));}
                return true;
            }

            // A new kit can take priority on arrival. Collect only the
            // outstanding parcel before asking the mall for another trip.
            private bool PumpArrival(long tick)
            {
                if(!Mall || chemistry==null || pumpId<=0 || pumpId>=factory.entityCursor ||
                    factory.entityPool[pumpId].id!=pumpId || !InReach(pumpId))
                    return false;
                if(waterWait>tick && tick<review) return true;
                int due=Math.Min(Room(1000),Qty(chemistry.Due,1000)-Held(1000));
                if(due<=0) { waterWait=0; return false; }
                return Water(due);
            }

            private bool Oil(int due)
            {
                var tanks=factory.factoryStorage.tankPool;
                // The same surplus policy as the matrix relay. Do not drain
                // a tank feeding a running line below its operating reserve.
                foreach(int id in OwnedTanks(factory,1114).OrderByDescending(i=>tanks[i].fluidCount))
                {
                    var t=tanks[id];
                    if(t.fluidCount-t.fluidCapacity*9/10<Math.Min(due,60)) continue;
                    if(!Near(t.entityId)) return Errand(t.entityId,1114,due);
                    int n=DrawSurplus(player,id,1114,due);
                    if(n>0) {Log("oil "+n);return true;}
                }
                // On a stacked bank take only from a full, owned upper tank.
                for(int i=1;i<factory.factoryStorage.tankCursor;i++)
                {
                    var t=tanks[i];
                    if(t.id!=i || t.fluidId!=1114 || t.fluidInc!=0 || !t.outputSwitch ||
                        t.lastTankId<=0 || t.nextTankId!=0 || t.fluidCount<t.fluidCapacity*9/10+due ||
                        t.belt0!=0 || t.belt1!=0 || t.belt2!=0 || t.belt3!=0 ||
                        FactoryStock.Generation(factory,t.entityId)<=0 ||
                        factory.entityPool[t.entityId].tankId!=i ||
                        FactoryStock.Generation(factory,tanks[t.lastTankId].entityId)<=0) continue;
                    if(!Near(t.entityId)) return true;
                    int inc;
                    int moved=player.package.AddItemStacked(1114,due,0,out inc);
                    tanks[i].fluidCount-=moved;
                    Log("oil bank "+moved);
                    return moved>0;
                }
                return Fetch(1114,due);
            }

            // The cells wait for this and the home has not got it. A line for it serves the first station,
            // unless another cell of the bench makes it: the raw materials of that cell are in the count then.
            internal bool Lacks(int item)
            {
                if(!Waiting || Mall || Source(item)!=null) return false;
                long due=cells.Where(c=>c.Due!=null).Sum(c=>(long)Qty(c.Due,item));
                return due>0 && due>player.package.GetItemCount(item)+MallStock.CollectableCount(factory,item);
            }

            internal int TitaniumDue()
            {
                return !Waiting || metal==null ? 0 : Qty(metal.Due,1004);
            }

            // Refill between trips. A partial charge starts the downstream
            // assembler and frees product slots for the next acid batch.
            private bool PrimeChemistry()
            {
                if(!opening || chemistry.Store==null || pumpId==0) return false;
                if(chemistry.Due.Count==0 && acidRuns>0 && In(chemistry,1000)<48) QuoteAcid();
                if(chemistry.Due.Count>0 && Load(chemistry)) return true;
                if(drive.Paid!=null && drive.Due.ContainsKey(1123) &&
                    In(chemistry,1123)>=Math.Min(120,drive.Due[1123]) && Load(drive)) return true;
                return metal.Paid!=null && metal.Due.Count==1 && metal.Due.ContainsKey(1116) &&
                    In(chemistry,1116)>=Math.Min(120,metal.Due[1116]) && Load(metal);
            }

            // Processors need no alloy. Their cell stands before the alloy study ends, so that silicon of an
            // earlier flight leaves the bag and only the metal cell is missing at the end of the study.
            private bool ChipsFirst()
            {
                return history.TechUnlocked(1604) && drive.Paid!=null && !drive.Due.ContainsKey(1201) &&
                    chemistry.Store!=null && pumpId>0;
            }

            // Ore goes into its box before another load is planned. In the bag it takes the room of the next
            // flight, and nothing is smelted from it.
            private bool UnloadOre(Cell c)
            {
                foreach(int id in new[]{1003,1004})
                {
                    int rest=Qty(c.Due,id);
                    int have=rest<=0 ? 0 : Math.Min(rest,ForCell(c,id));
                    if(have<=0 || have<Math.Min(rest,100) ||
                        ReactorFuel.Room(c.Store,LDB.items.Select(id))<Math.Min(have,50)) continue;
                    current=c;
                    Deliver(c);
                    return true;
                }
                return false;
            }

            private bool Load(Cell c)
            {
                if(c.Due.Count==0 || !history.TechUnlocked(1414) && (c==metal || opening && c==chips && !ChipsFirst())) return false;
                // Do not leave the planet across a succession of short
                // studies. During those deliveries, finish local chemistry
                // and drive work. A long funded row can hide a mining trip.
                if(opening && (c.Due.ContainsKey(1003) || c.Due.ContainsKey(1004)) &&
                    !history.TechUnlocked(3701) && !history.TechUnlocked(1604))
                {
                    if(history.currentTech==0) return false;
                    var topic=history.TechState(history.currentTech);
                    if(topic.hashNeeded-topic.hashUploaded<144000) return false;
                }
                if(opening && c.Due.ContainsKey(1004) && !history.TechUnlocked(1604) &&
                    history.currentTech!=0 && history.TechState(history.currentTech).hashUploaded<36000 &&
                    !MallStock.In(factory).Any(b=>b.Item==1114 && Spare(b)>=120)) return false;
                if(Build(c)) return true;
                if(c.Paid==null) return false;
                if(!c.Valid(factory)) throw new ProductionSiteUnavailable("bench changed "+c.Name);
                if(opening && UnloadOre(c)) return true;
                foreach(var p in c.Due.OrderBy(k=>k.Key==1114 ? 1 : 0))
                {
                    int q=Math.Min(p.Value-Held(p.Key),Room(p.Key));
                    if(q<=0) continue;
                    if(p.Key==1004 || p.Key==1003)
                    {
                        if(Held(p.Key)>0 && (Held(p.Key)>=p.Value || !opening)) continue;
                        if(trips>=(opening ? 9 : 5) || OreExpedition.NeededResearch(history,player.mecha).Length!=0 ||
                            !OreExpedition.CanImport(factory,p.Key)) continue;
                        long after;
                        var owner=RemoteIndustry.Current;
                        if(opening && !history.TechUnlocked(1414) && (owner==null || owner.Campaign.Controller==null ||
                            !owner.Campaign.Controller.BenchTravelTime())) continue;
                        if(opening && (heldOff.TryGetValue(p.Key,out after) && after>GameMain.gameTick ||
                            owner!=null && owner.Scaling && owner.Campaign.Controller!=null &&
                            owner.Campaign.Controller.BenchTripHeld(p.Key))) continue;
                        ore=p.Key;
                        oreLoad=Math.Min(Room(ore),Math.Min(CompanionOre.CourierLimit(ore),q+(!opening ? 0 : ore==1004 ? 600 : 320)));
                        return true;
                    }
                    if(p.Key==1116 || p.Key==1123)
                    {
                        if(opening && (c==drive || c.Due.Count==1) && Held(p.Key)==0 && In(chemistry,p.Key)>=120)
                            q=Math.Min(q,In(chemistry,p.Key));
                        if(chemistry.Store==null || chemistry.Store.GetItemCount(p.Key)<q || Held(p.Key)>0 && opening) continue;
                        if(!Approach(chemistry)) return true;
                        int n=MallStock.Transfer(chemistry.Store,player.package,p.Key,q);
                        if(opening && n>0 && (c==drive || c.Due.Count==1)) current=c;
                        Log("move "+p.Key+"x"+n);
                        return true;
                    }
                    if(p.Key==1000)
                    {
                        if(pumpId==0) continue;
                        return Water(q);
                    }
                    if(p.Key==1114)
                    {
                        // Refined oil can also be consumed as fuel on the walk.
                        // The bin still takes only the outstanding recipe bill.
                        if(!Oil(Math.Min(q+6,Room(1114)))) continue;
                        if(walk==null && Held(1114)>0) current=c;
                        return true;
                    }
                    if(Fetch(p.Key,q))
                    {
                        if(opening && p.Key==1005 && walk==null)
                        {
                            stoneReview=GameMain.gameTick+7200;
                            if(Held(1005)<p.Value) current=c;
                        }
                        return true;
                    }
                }
                // Do not shuttle the builder's handful of stone back to
                // chemistry. A real pickup above may still finish in parts.
                if(!c.Due.Any(p=>opening && p.Key==1005 ?
                    FuelBudget.StoneParcel(Held(p.Key),p.Value,Room(p.Key)<=0 || GameMain.gameTick>=stoneReview) : Held(p.Key)>0)) return false;
                if(opening && c.Due.ContainsKey(1005) && Held(1005)>0) stoneReview=GameMain.gameTick+7200;
                current=c;
                Deliver(c);
                return true;
            }

            internal IAutomaticConstruction Trip()
            {
                if(ore==0) return null;
                int id=ore;
                ore=0;
                trips++;
                if(!opening && StationSupply.CanGet(planet,id))
                    return new StationSupply(id,oreLoad,FactoryStock.In(factory));
                // An immediate refusal is not a journey. Let the other cells
                // unload before quoting the same ore again. Time in flight
                // already counts towards this interval.
                if(opening)
                {
                    heldOff[id]=GameMain.gameTick+3600;
                    flightItem=id;
                    flightHeld=player.package.GetItemCount(id);
                }
                Log("courier "+id+"x"+oreLoad+" retry="+(GameMain.gameTick+3600)+" trips="+trips);
                return new RemoteProject(id,oreLoad,oreLoad,FactoryStock.In(factory),Vector3.zero,0,true);
            }

            private bool Forge(int id,int goal)
            {
                var recipe=LDB.recipes.Select(id);
                int item=recipe.Results[0];
                int count=goal-Held(item);
                if(count<=0 || !history.RecipeUnlocked(id) || !recipe.Handcraft || recipe.ResultCounts[0]!=1 ||
                    StudyCargo.ParcelRoom(player,LDB.items.Select(item))<count || player.mecha.forge.tasks.Count!=0)
                    return false;
                for(int j=0;j<recipe.Items.Length;j++)
                    if(ForCell(null,recipe.Items[j])<count*recipe.ItemCounts[j]) return false;
                var forge=player.mecha.forge;
                if(forge.PredictTaskCount(id,count)<count || forge.AddTask(id,count)==null) return false;
                Log("forge r"+id+" "+item+"x"+count);
                return true;
            }

            // No opening kit was ever made here. The mall may open all the same.
            internal void Skip()
            {
                if(kitBase!=null && Waiting) Dispose();
                opening=Finished=true;
                Log("skipped");
            }

            // Three stations take 120 alloy, every ship of the kit twenty more.
            private int KitShips { get { return Math.Max(1,(Need(1107)-120)/20); } }
            // The forge runs independently of surface walks and stock checks.
            internal void FinishKit()
            {
                if(!Waiting || kitBase!=null || player!=AutomationActor.Current || !AutomationActor.IsCompanion ||
                    player.factory!=factory || !history.TechUnlocked(1605) || player.mecha.forge.tasks.Count!=0) return;
                if(Held(2104)>=3 && Held(5002)>=KitShips)
                {
                    Log("complete ILS="+Held(2104)+" ship="+Held(5002));
                    delivered=true;
                    Dispose();
                    return;
                }
                if(!Forge(93,3-Held(2104)) && !Forge(21,2*KitShips-2*Held(5002)) && !Forge(95,3)) Forge(96,KitShips);
            }

            private int Remaining(int item)
            {
                int n=Need(item)-Held(item);
                if(!opening) return n;
                int stations=Held(2103)+Held(2104);
                if(item==1103 || item==1106) n-=40*stations;
                if(item==1303) n-=40*stations+10*Held(5002);
                if(item==1206) n-=20*(stations+Held(2104));
                if(item==1107) n-=40*Held(2104)+5*Held(1406)+20*Held(5002);
                if(item==1204) n-=5*Held(1406)+10*Held(5002);
                return n;
            }

            private bool Collect(Cell c,int[] items)
            {
                if(!items.Any(id=>Remaining(id)>0)) return false;
                if(c.Paid==null || items.Any(id=>Remaining(id)>c.Store.GetItemCount(id))) return false;
                if(!Approach(c)) return true;
                int moved=0;
                foreach(int id in items)
                {
                    int due=Math.Min(Remaining(id),StudyCargo.ParcelRoom(player,LDB.items.Select(id)));
                    if(due<=0) continue;
                    int n=MallStock.Transfer(c.Store,player.package,id,due);
                    Log("collect "+id+"x"+n);
                    moved+=n;
                }
                FactoryStock.Changed(factory);
                return moved>0;
            }

            // A standing order lives on the same paid layouts as the hub kit.
            // BlockWorks calls here before choosing a footprint, and before
            // the first tick of each kit buyer. Never move an active builder.
            // A bench may have paid for a whole wind field before installing
            // its machines. Site recovery can refund that field later. Never
            // reclaim a missing power part or rebuild an intact production cell.
            private void SaveWorkshop(Cell c,BlockRecord row)
            {
                var old=c.Paid;
                if(old==null || !old.ByCompanion || old.Retiring || old.PaidOnly ||
                    c.Stamp==null || old.Owners.Length!=c.Stamp.Length) return;
                var keep=new List<int>();
                for(int i=0;i<c.Stamp.Length;i++)
                {
                    int id=old.Owners[i], item=old.Parts[i].item.ID;
                    if(item==2201 || item==2203) continue;
                    if(!old.Issued[i] || id<=0 || c.Stamp[i]<=0 || FactoryStock.Generation(factory,id)!=c.Stamp[i] ||
                        !ConstructionRecovery.Matches(factory,id,old.Parts[i])) return;
                    keep.Add(i);
                }
                if(keep.Count==old.Parts.Length || !keep.Any(i=>old.Owners[i]==c.Id)) return;
                var plan=BlockPlan(factory,keep.Select(i=>old.Parts[i]).ToArray(),old.Stand,old.Name);
                plan.Owners=keep.Select(i=>old.Owners[i]).ToArray();
                plan.Issued=keep.Select(i=>old.Issued[i]).ToArray();
                var core=new Cell { Paid=plan,Id=c.Id,Store=c.Store,Stamp=keep.Select(i=>c.Stamp[i]).ToArray() };
                if(!core.Valid(factory)) return;
                var proof=FactoryStock.Proof(factory,plan.Owners);
                if(proof.Length!=32) return;
                var bytes=ConstructionLedger.Write(new[]{plan});
                ConstructionLedger.Read(bytes);
                row.Add("workshop").Bytes=bytes;
                row.Bytes=proof;
            }

            internal void SaveBench(BlockRecord r)
            {
                r.I=new[]{Finished ? 1 : 0,opening ? 1 : 0,delivered ? 1 : 0,acidRuns,ore,oreLoad,trips,pumpId,
                    Mall ? 1 : 0,passed ? 1 : 0,retired ? 1 : 0,lot,fleetPaid ? 1 : 0,
                    buyer!=null && blocks!=null && buyer==blocks.Buyer ? 1 : buyer!=null || pendingHandoff ? 2 : 0};
                r.T=new[]{review,report,started,waterWait,postUnlock,stop,check,prep,retryMall,mallFailures};
                r.S=new[]{current==null ? "" : current.Name};
                if(order!=null) r.Counts("order",order);
                if(Waiting && kitBase!=null)
                {
                    r.Counts("kitBase",kitBase);
                    r.Get("kitBase").T=new[]{kitMoved,kitMark};
                }
                r.Times("hold",heldOff);
                if(sharedBins.Count>0) r.Add("sharedBins",sharedBins.ToArray());
                r.Add("restock",installationStock ? 1 : 0,readerLot ? 1 : 0,fleetLots);
                if(earlyForging || earlyHold!=0)
                    r.Add("earlyWork",earlyForging ? 1 : 0).T=new[]{earlyHold,earlyMoved,earlyPulse};
                if(partsUntil!=0 || lotRefills.Count>0)
                {
                    var state=r.Add("tower");
                    state.T=new[]{partsUntil,towerCycles};
                    foreach(var p in lotRefills)
                    {
                        var refill=state.Add("refill",p.Key,p.Value.Tries);
                        refill.T=new[]{p.Value.After};
                        refill.Add("inputs",p.Value.Inputs);
                    }
                }
                if(reserveUntil!=0) r.Add("lotReserve",reserveLeft).T=new[]{reserveUntil};
                foreach(var p in promised) { var note=r.Add("promise"); note.S=new[]{p.Key}; note.T=new[]{p.Value}; }
                foreach(var c in cells)
                {
                    var row=r.Add("cell",c.Id,c.Attempts,c.Repeating ? 1 : 0);
                    row.T=new[]{c.Retry,c.RefillAfter};
                    row.S=new[]{c.Name};
                    row.Add("recipes",c.Recipes);
                    row.Counts("due",c.Due);
                    row.Add("vacant",c.Vacancies());
                    if(Mall) row.Add("bill",c.SharedRaw,c.Returned ? 1 : 0).T=new[]{c.BillUntil};
                    if(c.Paid!=null && c.Valid(factory)) row.Bytes=FactoryStock.Proof(factory,c.Paid.Owners);
                    else if(c.Id>0) SaveWorkshop(c,row);
                }
                if(job!=null)
                {
                    var parts=job.SaveBlockJob(r.Add("job"));
                    r.Add("target",Array.IndexOf(parts,current==null ? pump : current.Box));
                }
            }
            internal void RestoreBench(BlockRecord r,PlanetaryFreight.BlockWorks owner)
            {
                Finished=r.I[0]!=0; opening=r.I[1]!=0; delivered=r.I[2]!=0; acidRuns=r.I[3];
                ore=r.I[4]; oreLoad=r.I[5]; trips=r.I[6]; pumpId=r.I[7];
                pumpStamp=FactoryStock.Generation(factory,pumpId);
                if(pumpStamp<=0) pumpId=0;
                Mall=r.I[8]!=0; passed=r.I[9]!=0; retired=r.I[10]!=0; lot=r.I[11]; fleetPaid=r.I[12]!=0;
                if(r.T.Length>=10) { retryMall=r.T[8]; mallFailures=(int)Math.Min(12,Math.Max(0,r.T[9])); }
                if(!Mall && retired && Finished) { retired=false; opening=true; }
                blocks=owner; buyer=r.I[13]==1 && owner!=null ? owner.Buyer : null;
                // The kit buyer is usually disposed by the time placement
                // finishes. Its transition to idle starts the next mall lot.
                pendingHandoff=r.I[13]==2;
                review=r.T[0]; report=r.T[1]; started=r.T[2]; waterWait=r.T[3]; postUnlock=r.T[4];
                stop=r.T[5]; check=r.T[6]; prep=r.T[7];
                var work=r.Get("earlyWork");
                if(work!=null && work.I.Length>0 && work.T.Length>=3 && owner!=null)
                {
                    earlyForging=work.I[0]!=0;
                    if(buyer!=null && !passed && work.T[0]>0)
                    {
                        earlyHold=work.T[0]; earlyMoved=work.T[1]; earlyPulse=work.T[2]; earlyProbe=earlyMoved;
                    }
                }
                var reserve=r.Get("lotReserve");
                if(reserve!=null && reserve.I.Length>0 && reserve.T.Length>0)
                { reserveLeft=reserve.I[0]; reserveUntil=reserve.T[0]; }
                var state=r.Get("tower");
                if(state!=null && state.T.Length>=2)
                {
                    if(buyer!=null && !passed) partsUntil=state.T[0];
                    towerCycles=state.T[1];
                    foreach(var refill in state.All("refill"))
                        if(refill.I.Length>=2 && refill.T.Length>0 && refill.Get("inputs")!=null)
                            lotRefills[refill.I[0]]=new LotRefill { Tries=refill.I[1],After=refill.T[0],Inputs=refill.Get("inputs").I };
                }
                if(r.Get("order")!=null) { order=new Dictionary<int,int>(); r.Get("order").Restore(order); }
                // An older record may hold parts in the bag already: they can only
                // have been picked up once the first station is known.
                var saved=r.Get("kitBase");
                if(Waiting && order!=null && !PlayerStock.Grown(factory) &&
                    (saved!=null && saved.T.Length>=2 || !history.TechUnlocked(1604)))
                {
                    kitBase=new Dictionary<int,int>();
                    kitMoved=GameMain.gameTick;
                    if(saved!=null && saved.T.Length>=2)
                    {
                        saved.Restore(kitBase);
                        kitMoved=saved.T[0]; kitMark=saved.T[1];
                    }
                }
                r.Get("hold").Restore(heldOff);
                var shared=r.Get("sharedBins");
                if(shared!=null && shared.I!=null) sharedBins.UnionWith(shared.I);
                var extra=r.Get("restock");
                if(extra!=null)
                {
                    installationStock=extra.I[0]!=0; readerLot=extra.I[1]!=0; fleetLots=extra.I[2];
                    foreach(var p in r.All("promise")) if(!promised.ContainsKey(p.S[0])) promised.Add(p.S[0],p.T[0]);
                }
                var dropped=new List<Cell>();
                foreach(var row in r.All("cell"))
                {
                    var c=new Cell{Name=row.S[0],Id=row.I[0],Recipes=row.Get("recipes").I,Due=new Dictionary<int,int>()};
                    if(row.I.Length>1)
                    {
                        c.Attempts=row.I[1]; c.Repeating=row.I[2]!=0;
                        c.Retry=row.T[0]; c.RefillAfter=row.T[1];
                    }
                    row.Get("due").Restore(c.Due);
                    if(row.Get("vacant")!=null) c.LoadOrder(row.Get("vacant").I);
                    var bill=row.Get("bill");
                    if(bill!=null && bill.I.Length>=2 && bill.T.Length>0)
                    {
                        c.SharedRaw=Math.Max(0,bill.I[0]); c.Returned=bill.I[1]!=0;
                        c.BillUntil=bill.T[0];
                    }
                    cells.Add(c);
                    switch(c.Name)
                    {
                        case "chemistry": chemistry=c; break;
                        case "metal": metal=c; break;
                        case "chips": chips=c; break;
                        case "drive": drive=c; break;
                        case "spares": spares=c; break;
                        case "stations": stations=c; break;
                        case "wind": wind=c; break;
                        case "glass": glass=c; break;
                        case "refinery": refinery=c; break;
                        case "tools": tools=c; break;
                        case "ships": ships=c; break;
                        case "fittings": fittings=c; break;
                    }
                    if(c.Name==r.S[0]) current=c;
                    if(c.Id==0) continue;
                    c.Paid=RemoteIndustry.Current.BenchWork(c.Id);
                    var core=row.Get("workshop");
                    bool useCore=core!=null && (c.Paid==null || row.Bytes.Length!=32 ||
                        !FactoryStock.ValidProof(factory,c.Paid.Owners,row.Bytes));
                    if(useCore)
                    {
                        try { c.Paid=ConstructionLedger.Read(core.Bytes).Single(); }
                        catch(Exception) { c.Paid=null; }
                    }
                    if(c.Paid!=null && c.Paid.Planet==factory.planet.id && Array.IndexOf(c.Paid.Owners,c.Id)>=0 &&
                        row.Bytes.Length==32 && FactoryStock.ValidProof(factory,c.Paid.Owners,row.Bytes))
                    {
                        c.Store=factory.factoryStorage.storagePool[factory.entityPool[c.Id].storageId];
                        c.Stamp=c.Paid.Owners.Select(id=>FactoryStock.Generation(factory,id)).ToArray();
                        c.Box=c.Paid.Parts[Array.IndexOf(c.Paid.Owners,c.Id)];
                        if(c.Valid(factory) && (!useCore || RemoteIndustry.Current.BindBenchCore(factory,c.Paid,c.Id))) continue;
                    }
                    BlockRecord.Drop("bench "+c.Name);
                    c.Paid=null; c.Store=null; c.Id=0;
                    dropped.Add(c);
                }
                if(Waiting && !Mall && order!=null && chemistry!=null && metal!=null && drive!=null && chips!=null)
                    foreach(var c in dropped) if(!Rebill(c)) { Dispose(); return; }
                // M24 malls have no restock workstations. Register only empty
                // recipes here. The normal restock planner issues future bills.
                if(Mall && extra==null && glass==null)
                {
                    glass=OrderCell("glass",new[]{57,57,10,22},new Dictionary<int,int>());
                    refinery=OrderCell("refinery",new[]{LDB.items.Select(1108).maincraft.ID,LDB.items.Select(1111).maincraft.ID,
                        LDB.items.Select(1401).maincraft.ID,15},new Dictionary<int,int>());
                    tools=OrderCell("tools",new[]{45,46,56,LDB.items.Select(2301).maincraft.ID},new Dictionary<int,int>());
                    ships=OrderCell("ships",new[]{21,96},new Dictionary<int,int>());
                    fittings=OrderCell("fittings",new[]{8,97,88},new Dictionary<int,int>());
                }
                // The old stone quote has a fixed house share. Only the
                // unpaid excess can still belong to another kit. Old iron
                // totals also include later lots, so never infer their split.
                if(Mall && glass!=null && refinery!=null && !r.All("cell").Any(x=>x.Get("bill")!=null))
                {
                    if(!glass.Repeating) glass.SharedRaw=Math.Max(0,Qty(glass.Due,1005)-Stone(glass,26*4+14*8+20));
                    if(!refinery.Repeating) refinery.SharedRaw=Math.Max(0,Qty(refinery.Due,1005)-Stone(refinery,12*10+48));
                }
                if(r.Get("job")!=null) try
                {
                    BuildPreview[] pieces;
                    job=LoadBlockJob(factory,r.Get("job"),out pieces);
                    job.Phase=RemoteIndustry.Current.Campaign;
                    job.ExpeditionEquipment=job.RecheckUnpaidLayout=job.benchInstallation=true;
                    var target=pieces[r.Get("target").I[0]];
                    if(current!=null) current.Box=target; else pump=target;
                }
                catch(Exception ex)
                {
                    if(job!=null) job.Dispose();
                    job=null; current=null; installationStock=false;
                    BlockRecord.Drop("bench job "+ex.Message);
                }
                if(!Finished && order!=null)
                {
                    activeBenches.Remove(factory); activeBenches.Add(factory,this);
                    Log("restore order opening="+opening+" cells="+cells.Count(c=>c.Paid!=null)+" dropped="+dropped.Count);
                    FactoryStock.Changed(factory);
                }
            }

            internal bool Mall {get; private set;}
            private Cell stations,wind,glass,refinery,tools,ships,fittings;
            private PlanetaryFreight.BlockWorks blocks;
            private AutoBuilder buyer;
            private bool passed,retired,installationStock;
            private bool pendingHandoff;
            private long stop,check,prep,retryMall;
            private int mallFailures;
            private static long Pause(int failures)
            {
                return Math.Min(216000L,3600L<<Math.Min(6,Math.Max(0,failures-1)));
            }
            private void RetryMall(string reason)
            {
                retryMall=GameMain.gameTick+Pause(++mallFailures);
                Log("mall retry at="+retryMall+" "+reason);
                if(walk!=null) walk.Dispose();
                if(job!=null) job.Dispose();
                walk=null; job=null; current=null; waterWait=0;
                roadFuel=default(RoadFuel);
                installationStock=false; passed=false; check=0; pendingHandoff=true;
                if(partsUntil!=0) { partsUntil=0; passed=true; }
                foreach(var c in cells)
                    if(c.Paid!=null && !c.Valid(factory)) { c.Paid=null; c.Store=null; c.Id=0; }
                if(pumpId>0 && FactoryStock.Generation(factory,pumpId)!=pumpStamp) pumpId=0;
                FactoryStock.Changed(factory);
            }
            private int lot;
            private readonly Dictionary<int,int> observedBins=new Dictionary<int,int>();
            private readonly HashSet<int> sharedBins=new HashSet<int>();
            private readonly Dictionary<int,long> heldOff=new Dictionary<int,long>();

            private static int Qty(Dictionary<int,int> items,int item)
            {
                int n;
                return items!=null && items.TryGetValue(item,out n) ? n : 0;
            }

            private void Charge(Cell c,int recipe,int units)
            {
                if(units<=0) return;
                var r=LDB.recipes.Select(recipe);
                int times=(units+r.ResultCounts[0]-1)/r.ResultCounts[0];
                for(int i=0;i<r.Items.Length;i++)
                {
                    int item=r.Items[i];
                    if(c.Recipes.Any(id=>LDB.recipes.Select(id).Results[0]==item)) continue;
                    c.Due[item]=Qty(c.Due,item)+times*r.ItemCounts[i];
                }
            }

            private void Credit(Cell c,int item,int have)
            {
                if(c==null) return;
                int due=Qty(c.Due,item),n=Math.Min(due,have);
                if(n<=0) return;
                c.Due[item]=due-n;
                if(due==n) c.Settle(item);
                Log("mall credit "+c.Name+" "+item+"x"+n);
            }

            private void StationBill(int towers,int drones)
            {
                reserveUntil=0;
                foreach(var p in lotRefills) if(p.Value.Tries>=3) { p.Value.Tries=0; p.Value.After=0; }
                Charge(stations,93,towers);
                Charge(stations,94,drones);
                Charge(stations,stations.Recipes[1],drones*2);
                Log("mall lot "+(++lot)+" stations="+towers+" drones="+drones);
            }

            // Seed 20261212 ran out of time or ground for the hub kit. Every
            // later tower then cost a private acid plant and 23 minutes. The
            // cells that stand are paid, so the network can work with them.
            private bool OpenMall(PlanetaryFreight.BlockWorks owner)
            {
                bool failed=!delivered;
                if(!Finished || !opening || retired || !history.ItemUnlocked(5001)) return false;
                foreach(var c in cells.Where(c=>c.Paid!=null && !c.Valid(factory)))
                { c.Paid=null; c.Store=null; c.Id=0; }
                if(!Order(new Dictionary<int,int>{{1103,320},{1106,200},
                    {1206,100},{1204,60},{1303,320},{1107,120}})) { RetryMall("mall unavailable"); return false; }
                retired=true;
                Mall=true;
                blocks=owner;
                // The boxes of the first order serve again. What it left in them need not be fetched once more.
                if(!failed)
                {
                    Credit(chips,1003,In(chips,1003)+2*In(chips,1105)+4*In(chips,1302));
                    Credit(metal,1004,In(metal,1004)+2*In(metal,1106));
                }
                int thruster=LDB.items.Select(1405).maincraft.ID;
                stations=OrderCell("stations",new[]{93,thruster,94},new Dictionary<int,int>());
                int rotor=LDB.items.Select(2203).maincraft.ID;
                wind=OrderCell("wind",new[]{rotor,rotor},new Dictionary<int,int>());
                int brick=LDB.items.Select(1108).maincraft.ID;
                int prism=LDB.items.Select(1111).maincraft.ID;
                int exciter=LDB.items.Select(1401).maincraft.ID;
                int miner=LDB.items.Select(2301).maincraft.ID;
                glass=OrderCell("glass",new[]{57,57,10,22},new Dictionary<int,int>());
                refinery=OrderCell("refinery",new[]{brick,prism,exciter,15},new Dictionary<int,int>());
                tools=OrderCell("tools",new[]{45,46,56,miner},new Dictionary<int,int>());
                ships=OrderCell("ships",new[]{21,96},new Dictionary<int,int>());
                fittings=OrderCell("fittings",new[]{8,97,88},new Dictionary<int,int>());
                Charge(fittings,8,90);
                Charge(fittings,97,20);
                Charge(fittings,88,40);
                foreach(var id in new[]{93,thruster,94,7,8,85,45,46,56,22,15,10,57,brick,prism,exciter,miner,84,88})
                {
                    var r=LDB.recipes.Select(id);
                    Log("mall recipe "+id+" "+string.Join(",",r.Items.Zip(r.ItemCounts,(a,b)=>a+"x"+b))+" => "+r.Results[0]+"x"+r.ResultCounts[0]);
                }
                // Four local chains. Keep the two stone consumers in separate
                // bins. Glass and bricks cross over in the companion's bag.
                Charge(glass,10,26);
                Charge(glass,22,14);
                Charge(refinery,15,12);
                Charge(refinery,exciter,72);
                Charge(refinery,prism,144);
                Charge(tools,45,32);
                Charge(tools,46,12);
                Charge(tools,56,12);
                Charge(tools,miner,12);
                Charge(glass,57,26*4+14*8+Qty(refinery.Due,1110)+20);
                Charge(refinery,brick,12*10+Qty(glass.Due,1108)+Qty(tools.Due,1108)+48);
                glass.SharedRaw=Stone(glass,Qty(refinery.Due,1110));
                refinery.SharedRaw=Stone(refinery,Qty(glass.Due,1108)+Qty(tools.Due,1108));
                StationBill(5,30);
                Charge(wind,wind.Recipes[0],120);
                if(failed) CreditCells();
                prep=GameMain.gameTick+21600;
                return true;
            }

            // What the first order left in the bins counts towards the new one.
            private void CreditCells()
            {
                int graphene=Math.Min(200,In(drive,1123));
                acidRuns-=graphene/8;
                if(chemistry.Due.ContainsKey(1109)) chemistry.Due[1109]=Math.Max(0,chemistry.Due[1109]-graphene*3/2);
                foreach(var c in cells)
                {
                    c.Due=c.Due.ToDictionary(p=>p.Key,p=>p.Value-Math.Min(p.Value,In(c,p.Key)))
                        .Where(p=>p.Value>0).ToDictionary(p=>p.Key,p=>p.Value);
                    c.ResetOrder();
                }
                Log("mall from a stalled bench "+string.Join(" ",cells.Where(c=>c.Store!=null).Select(c=>c.Name)));
            }

            private static int FirstDue(Cell c,int item)
            {
                return c.Repeating ? 0 : Qty(c.Due,item);
            }

            private static int Stone(Cell supplier,int units)
            {
                if(units<=0 || supplier.Recipes==null || supplier.Recipes.Length==0) return 0;
                var r=LDB.recipes.Select(supplier.Recipes[0]);
                if(r==null || r.Items==null || r.ItemCounts==null || r.ItemCounts.Length!=r.Items.Length ||
                    r.ResultCounts==null || r.ResultCounts.Length==0 || r.ResultCounts[0]<=0) return 0;
                int k=Array.IndexOf(r.Items,1005);
                return k<0 ? 0 : (units+r.ResultCounts[0]-1)/r.ResultCounts[0]*r.ItemCounts[k];
            }

            // SharedRaw is a slice of Due, never a second order. Pay that
            // slice first so a later refill cannot inherit an old claim.
            private void TrimBill(Cell c,int item,int keep)
            {
                int n=Math.Min(Qty(c.Due,item),Math.Max(0,c.SharedRaw-keep));
                c.SharedRaw=Math.Min(c.SharedRaw,keep);
                if(n==0) return;
                c.Due[item]-=n;
                if(c.Due[item]==0) c.Settle(item);
                Log("mall bill returned "+c.Name+" "+item+"x"+n+" reason=kit");
            }

            private void TrimKits()
            {
                if(glass.SharedRaw>0) TrimBill(glass,1005,Stone(glass,FirstDue(refinery,1110)));
                if(refinery.SharedRaw>0) TrimBill(refinery,1005,Stone(refinery,FirstDue(glass,1108)+FirstDue(tools,1108)));
                if(metal.SharedRaw>0) TrimBill(metal,1101,3*(FirstDue(glass,1103)+FirstDue(refinery,1103)));
            }

            // The first bills wait up to an hour for steel, which comes with the
            // third lot. A restock is priced anew after a while.
            private long Idle(Cell c) { return c==wind || c.Repeating || c.Returned ? 36000 : 432000; }

            private void PaidInput(Cell c,int item,int moved)
            {
                if(c.SharedRaw>0 && item==(c==metal ? 1101 : 1005))
                    c.SharedRaw=Math.Max(0,c.SharedRaw-moved);
                if(c.BillUntil>0) c.BillUntil=c.Due.Count==0 ? 0 : GameMain.gameTick+Idle(c);
                if(c==stations) CheckReserve(GameMain.gameTick,false);
                if(!c.Repeating && (c==glass || c==refinery || c==tools) && (item==1103 || item==1110 || item==1108))
                    TrimKits();
            }

            private void ReturnBill(Cell c,string reason)
            {
                Log("mall bill returned "+c.Name+" reason="+reason+" due="+
                    string.Join(",",c.Due.Select(p=>p.Key+"x"+p.Value))+" shared="+c.SharedRaw);
                c.Due.Clear(); c.ResetOrder();
                if(c.SharedRaw>0) Add(c,1005,c.SharedRaw);
                c.Returned=true; c.BillUntil=0;
                if(c==wind) c.RefillAfter=GameMain.gameTick+36000;
                if(!c.Repeating && c!=wind) TrimKits();
            }

            private void ReviewBill(Cell c,long now,bool ready,bool replaced)
            {
                if(c.Due.Count==0) return;
                if(c.Returned)
                {
                    if(c.BillUntil==0) c.BillUntil=now+36000;
                    else if(now>=c.BillUntil) TrimBill(c,1005,0);
                    return;
                }
                if(c.Repeating)
                {
                    if(now>=c.RefillAfter && now>=c.BillUntil) { ReturnBill(c,"restock expired"); c.RefillAfter=now+43200; }
                    return;
                }
                if(replaced) { ReturnBill(c,"replaced"); return; }
                if(c.BillUntil==0)
                {
                    if(ready && (c.Attempts>0 || c.Store==null && c.Recipes.Any(id=>!history.RecipeUnlocked(id))))
                        c.BillUntil=now+Idle(c);
                }
                else if(now>=c.BillUntil) ReturnBill(c,"idle");
            }

            private void ReviewBills(HashSet<int> feeds,long now)
            {
                TrimKits();
                ReviewBill(wind,now,true,feeds.Contains(2203) ||
                    wind.Due.Count>0 && (sharedBins.Contains(2203) || In(wind,2203)+Held(2203)>=65) && OwnNeed(2203)==0);
                bool ready=feeds.Contains(1303);
                ReviewBill(glass,now,ready,feeds.Contains(2309) && feeds.Contains(2901));
                ReviewBill(refinery,now,ready,feeds.Contains(2308));
                ReviewBill(tools,now,ready && feeds.Contains(1103),false);
                if(fittings.Repeating) ReviewBill(fittings,now,false,false);
            }

            private bool BaseCells()
            {
                if(Build(metal) || Build(drive) || Build(chips) || Build(chemistry)) return true;
                long after;
                if(pumpId!=0 || chemistry.Store==null || chemistry.Box==null ||
                    heldOff.TryGetValue(2306,out after) && after>GameMain.gameTick) return false;
                if(ColdGround()) return true;
                heldOff[2306]=GameMain.gameTick+36000;
                return SurfaceSupply.TrySites(SitePump);
            }

            // The largest bill of the opening. Blue spends coils as fast as
            // a small factory winds them.
            internal int CoilsMissing()
            {
                int due;
                if(drive==null || !drive.Due.TryGetValue(1202,out due)) return 0;
                long stock=Held(1202)+MallStock.In(factory).Where(b=>b.Item==1202).Sum(b=>(long)Math.Max(0,Spare(b,true)));
                return (int)Math.Max(0,due-stock);
            }

            private static int In(Cell c,int item)
            {
                return c==null || c.Store==null ? 0 : c.Store.GetItemCount(item);
            }

            private Cell Source(int item)
            {
                switch(item)
                {
                    case 1103: case 1106: case 1107: return metal;
                    case 1116: case 1123: return chemistry;
                    case 1303: return chips;
                    case 1204: case 1206: return drive;
                    case 2103: case 5001: return stations;
                    case 2203: return wind;
                    case 2201: case 2012: return fittings;
                    case 1110: case 2901: case 2309: return glass;
                    case 1108: case 2308: return refinery;
                    case 2301: case 2302: case 2303: case 2304: return tools;
                    case 5002: return ships;
                    default: return null;
                }
            }

            private bool Pick(Cell c,int item,int qty,string purpose)
            {
                return PickFor(c,null,item,qty,purpose);
            }

            private bool PickFor(Cell c,Cell to,int item,int qty,string purpose)
            {
                int n=Math.Min(qty,Math.Min(OnShelf(c,to,item),StudyCargo.ParcelRoom(player,LDB.items.Select(item))));
                if(n<=0) return false;
                if(!Approach(c)) return true;
                int moved=MallStock.Transfer(c.Store,player.package,item,n);
                if(moved==0) return false;
                if(observedBins.ContainsKey(item)) observedBins[item]=In(c,item);
                FactoryStock.Changed(factory);
                Log("mall pickup "+purpose+" "+item+"x"+moved+" held="+Held(item));
                if(c==tools && c.Repeating && blocks.BuyingKit)
                {
                    // Mk.I is also an input for Mk.II. Leave it in the cell.
                    foreach(int id in new[]{2301,2302,2304})
                    {
                        if(id==item) continue;
                        int extra=Math.Min(blocks.Target(id)-Held(id),blocks.SpareRoom(id));
                        if(extra<=0 || In(c,id)==0) continue;
                        int collected=MallStock.Transfer(c.Store,player.package,id,Math.Min(extra,In(c,id)));
                        if(collected>0 && observedBins.ContainsKey(id)) observedBins[id]=In(c,id);
                        if(collected>0) Log("mall extra "+purpose+" "+id+"x"+collected);
                    }
                }
                return true;
            }

            private bool DockLoad(int item,int count,int minimum)
            {
                long after;
                if(count<=0 || heldOff.TryGetValue(item,out after) && after>GameMain.gameTick) return false;
                var dock=blocks.BenchStock(item,Math.Min(count,minimum));
                if(dock==null) return false;
                int slot=Array.FindIndex(dock.storage,s=>s.itemId==item);
                if(slot<0 || RemoteOreStation.Unreserved(dock.storage[slot])<Math.Min(count,minimum)) return false;
                var e=factory.entityPool[dock.entityId];
                float reach=Math.Min(22,player.mecha.buildArea-2);
                if((player.position-e.pos).sqrMagnitude>reach*reach)
                {
                    walk=SurfaceWalk.BeginApproach(player,e.pos,StationPlacement.ApproachDistance(LDB.items.Select(e.protoId).prefabDesc),reach);
                    return true;
                }
                int moved=blocks.TakeKit(dock,item,count,slot);
                heldOff[item]=GameMain.gameTick+(moved>0 ? 1200 : 3600);
                if(moved<=0) return false;
                Log("mall station "+item+"x"+moved);
                FactoryStock.Changed(factory);
                return true;
            }

            // Prefer finished imports once the block's smelters are running.
            // Convert the unpaid ore balance only when the ingots are in hand.
            private bool Ingot(Cell c,int ore,int ingot,int due)
            {
                int missing=Math.Max(0,due-Held(ore))/2;
                if(missing==0)
                {
                    // A partial delivery can leave one ore on an ingot-only
                    // route. Pay a whole ingot, after trying the original ore.
                    if(due!=1 || Held(ore)>0 || c.Due.ContainsKey(ingot)) return false;
                    if(DockLoad(ore,1,1)) return true;
                    if(Held(ingot)==0) return DockLoad(ingot,Math.Min(1,Room(ingot)),1);
                    Log("mall bill returned "+c.Name+" "+ore+"x1 for "+ingot+"x1");
                    missing=1;
                }
                int n=Math.Min(missing,Held(ingot));
                if(n==0) return DockLoad(ingot,Math.Min(missing,Room(ingot)),60);
                c.Due[ore]-=Math.Min(due,n*2);
                if(c.Due[ore]==0) c.Settle(ore);
                c.Due[ingot]=Qty(c.Due,ingot)+n;
                current=c;
                return true;
            }

            private bool ReturnedPart(Cell from,Cell to,int item,int count)
            {
                if(from==null || !from.Returned || from==to || from.Due.ContainsKey(item) || from.Store==null ||
                    from.Store.grids==null || In(from,item)==0 || !from.Valid(factory) || FactoryStock.Foreign(factory,from.Id)) return false;
                if(item==1005 && (from==glass && FirstDue(refinery,1110)>0 ||
                    from==refinery && FirstDue(glass,1108)+FirstDue(tools,1108)>0)) return false;
                return PickFor(from,to,item,count,"returned "+from.Name);
            }

            private bool Reuse(Cell to,int item,int count)
            {
                return ReturnedPart(wind,to,item,count) || ReturnedPart(glass,to,item,count) ||
                    ReturnedPart(refinery,to,item,count) || ReturnedPart(tools,to,item,count) ||
                    ReturnedPart(fittings,to,item,count);
            }

            private bool Supply(Cell c)
            {
                if(c.Due.Count==0 || c.Store==null) return false;
                if(c.Repeating) return Refill(c);
                if(!c.Valid(factory)) throw new ProductionSiteUnavailable("mall changed "+c.Name);
                if(c.BillUntil==0 && (c==wind || c==glass || c==refinery || c==tools))
                    c.BillUntil=GameMain.gameTick+Idle(c);
                bool stocked=c==drive && !blocks.HasReader && In(drive,1123)>=40;
                foreach(var p in c.Due.OrderBy(x=>x.Key==1114 || stocked && x.Key==1123 ? 1 : 0))
                {
                    int item=p.Key;
                    int q=Math.Min(p.Value-ForCell(c,item),Room(item));
                    if(q<=0) continue;
                    int lack=finishing ? TowerLack(item) : 0;
                    if(finishing && lack<=0) continue;
                    if(Reuse(c,item,q))
                    {
                        if(walk==null) current=c;
                        return true;
                    }
                    if(item==1003 || item==1004)
                    {
                        if(Ingot(c,item,item==1003 ? 1105 : 1106,p.Value) || DockLoad(item,q,200)) return true;
                        continue;
                    }
                    var from=Source(item);
                    if(from!=null)
                    {
                        // Two short bins can each be below the normal parcel
                        // size after the last stone has gone to the machines.
                        bool tail=(item==1108 || item==1110) && c.BillUntil>0 &&
                            GameMain.gameTick>=c.BillUntil-Idle(c)+3600 && !from.Due.ContainsKey(1005);
                        // The first PLS costs 40 processors. Waiting for 60 strands
                        // a complete payment in the chip box on a slow import.
                        bool firstTower=c==stations && item==1303 && !blocks.HasReader && In(stations,2103)==0 &&
                            (lot==1 || In(stations,1303)<40);
                        if(from!=c && OnShelf(from,c,item)>=Math.Min(q,finishing ? lack : tail ? 1 : item==1123 || firstTower ? 40 : item==1206 || c==glass || c==refinery || c==ships ? 20 : 60) &&
                            PickFor(from,c,item,q,c.Name))
                        {
                            if(walk==null && Held(item)>0)
                            {
                                if(c==stations && from==metal)
                                {
                                    int other=item==1103 ? 1106 : 1103;
                                    int extra=Math.Min(Qty(c.Due,other)-Held(other),Room(other));
                                    if(extra>0 && In(from,other)>=Math.Min(60,extra)) Pick(from,other,extra,c.Name);
                                }
                                if(firstTower && Held(item)<60) Log("first tower processors="+Held(item));
                                current=c;
                            }
                            return true;
                        }
                        if(c==ships && item==1107) q=Math.Min(q,(int)Math.Max(0,blocks.Stored(item)-80));
                        if(DockLoad(item,q,c==ships ? 80 : 40)) return true;
                        if(q>0 && from!=c && (tail || !Makes(from,item)) && Fetch(item,q)) return true;
                        continue;
                    }
                    if(item==1000)
                    {
                        long resume;
                        if(pumpId==0)
                        {
                            if(DockLoad(item,q,80)) return true;
                            continue;
                        }
                        if((!heldOff.TryGetValue(item,out resume) || GameMain.gameTick>=resume) && Water(q)) return true;
                        continue;
                    }
                    if(item==1114)
                    {
                        if(!Oil(Math.Min(q+6,Room(item)))) continue;
                        if(walk==null && Held(item)>0) current=c;
                        return true;
                    }
                    if(Fetch(item,q) || DockLoad(item,q,80)) return true;
                }
                if(!c.Due.Any(p=>ForCell(c,p.Key)>0 && ReactorFuel.Room(c.Store,LDB.items.Select(p.Key))>0)) return false;
                current=c;
                Deliver(c);
                return true;
            }

            // Without graphene in the network the next tower costs a private
            // acid and a private graphene plant, if there is room for them.
            private bool TowerWanted(HashSet<int> feeds)
            {
                return buyer!=null && !feeds.Contains(1123) && Qty(buyer.bill,2103)>Held(2103)+In(stations,2103);
            }

            // The worker debits Pick immediately. Any further drop in a
            // finished bin is outside demand, not a new production order.
            private void WatchBins()
            {
                foreach(int item in new[]{2103,5001,2203,5002,2301,2302,2304,2308,2309,2201})
                {
                    int held=In(Source(item),item),prior;
                    if(observedBins.TryGetValue(item,out prior) && held<prior) sharedBins.Add(item);
                    observedBins[item]=held;
                }
            }
            private int OwnNeed(int item)
            {
                int orderSize=buyer==null ? 0 : Qty(buyer.bill,item);
                return Math.Max(0,Math.Max(orderSize,blocks.Target(item))-Held(item)-In(Source(item),item));
            }

            // One floor across the bag and the producing box. Reserve only
            // after a repair, never for an early ship or an ordinary quote.
            private long reserveUntil;
            private int reserveLeft;
            private int ReservedDue(Cell to,int item)
            {
                if(reserveUntil<=0 || reserveUntil<=GameMain.gameTick || to==stations || to==metal || to==chips ||
                    to==drive || to==chemistry || stations.Due.Count==0) return 0;
                return Qty(stations.Due,item)+Math.Max(0,Qty(metal.Due,item)-(item==1101 ? metal.SharedRaw : 0))+Qty(chips.Due,item)+
                    Qty(drive.Due,item)+Qty(chemistry.Due,item);
            }

            private int ForCell(Cell to,int item)
            {
                int floor=ReservedDue(to,item);
                if(floor>0)
                {
                    var from=Source(item);
                    if(from!=null && from.Store!=null && from.Valid(factory) && !FactoryStock.Foreign(factory,from.Id))
                        floor=Math.Max(0,floor-In(from,item));
                }
                return Math.Max(0,Held(item)-floor);
            }

            private int OnShelf(Cell from,Cell to,int item)
            {
                int floor=reserveUntil>0 && from==Source(item) ? ReservedDue(to,item) : 0;
                return Math.Max(0,In(from,item)-(floor==0 ? 0 : Math.Max(0,floor-Held(item))));
            }

            private void CheckReserve(long now,bool network)
            {
                if(reserveUntil<=0) return;
                int left=stations.Due.Values.Sum();
                if(network || left==0 || now>=reserveUntil)
                {
                    Log("mall reserve end lot="+lot+" reason="+(network ? "network" : left==0 ? "paid" : "idle"));
                    reserveUntil=-1;
                }
                else if(left<reserveLeft)
                {
                    // Lending a tower to the hand forge adds the parts back.
                    // Returning the same parts does not count as progress.
                    reserveLeft=left;
                    reserveUntil=now+36000;
                    foreach(var p in lotRefills) if(p.Value.Tries>=3) { p.Value.Tries=0; p.Value.After=0; }
                }
            }

            private sealed class LotRefill
            {
                internal int Tries;
                internal long After;
                internal int[] Inputs;
            }
            private readonly Dictionary<int,LotRefill> lotRefills=new Dictionary<int,LotRefill>();
            private long towerCycles,lotCheck,lotRest;
            private string lotStock;

            // Only the few machines on this cell's paid receipt. A sorter
            // may have loaded one ingredient long before the others arrive.
            private IEnumerable<AssemblerComponent> LotMachines(Cell c,int recipe)
            {
                if(c.Paid==null) yield break;
                var system=factory.factorySystem;
                foreach(int id in c.Paid.Owners)
                {
                    int k=factory.entityPool[id].assemblerId;
                    if(k<=0 || k>=system.assemblerCursor) continue;
                    var a=system.assemblerPool[k];
                    if(a.id==k && a.entityId==id && (recipe==0 || a.recipeId==recipe)) yield return a;
                }
            }

            // One balance per item across all branches, including both uses
            // of coils. Keep the entire graphene transfer for pricing upstream.
            private void LotInputs(Cell c,int item,int units,Dictionary<int,int> left,Dictionary<int,int> missing)
            {
                if(units<=0) return;
                int stock;
                if(!left.TryGetValue(item,out stock))
                    stock=In(c,item)+(c==drive && item==1123 ? 0 : Qty(c.Due,item));
                left[item]=Math.Max(0,stock-units);
                units-=stock;
                if(units<=0) return;
                var r=c.Recipes.Select(id=>LDB.recipes.Select(id)).FirstOrDefault(x=>x.Results[0]==item);
                if(r==null)
                {
                    missing[item]=Qty(missing,item)+units;
                    return;
                }
                var machines=LotMachines(c,r.ID).ToArray();
                units-=machines.Sum(a=>a.produced[0]+(a.replicating ? r.ResultCounts[0] : 0));
                if(units<=0) return;
                int runs=(units+r.ResultCounts[0]-1)/r.ResultCounts[0];
                left[item]=runs*r.ResultCounts[0]-units;
                if(item==1116) runs-=acidRuns;
                for(int i=0;i<r.Items.Length && runs>0;i++)
                    LotInputs(c,r.Items[i],runs*r.ItemCounts[i]-machines.Sum(a=>a.served[i]),left,missing);
            }

            private bool RefillPending(Cell c,int input,HashSet<int> feeds)
            {
                if(input==1116 || input==1109) c=chemistry;
                if(input==1116 && (acidRuns>0 || chemistry.Due.Keys.Any(i=>i!=1109))) return true;
                // A stopped machine with a complete load still owes a batch.
                foreach(var a in LotMachines(c,0))
                {
                    var r=LDB.recipes.Select(a.recipeId);
                    if(r==null || a.served==null || !r.Items.Contains(input) && r.Results[0]!=input) continue;
                    if(a.replicating || Enumerable.Range(0,r.Items.Length).All(i=>
                        In(c,r.Items[i])+a.served[i]>=r.ItemCounts[i])) return true;
                }
                // A local transfer is not a raw order. Its source may itself
                // need repair if the graphene was taken before collection.
                if(input==1123 && !feeds.Contains(input)) return false;
                return c.Due.ContainsKey(input);
            }

            private static bool Makes(Cell c,int item)
            {
                foreach(int id in c.Recipes)
                {
                    var r=LDB.recipes.Select(id);
                    if(r!=null && r.Results.Length>0 && r.Results[0]==item) return true;
                }
                return false;
            }

            private void RefillProduct(Cell c,int item,int units,HashSet<int> feeds,long now)
            {
                // A missing recipe is an import, not a request for this
                // same cell to supply itself.
                if(Makes(c,item)) RefillFor(c,item,units,feeds,now,item);
            }
            private void RefillFor(Cell c,int item,int units,HashSet<int> feeds,long now,int order)
            {
                LotRefill prior;
                if(lotRefills.TryGetValue(order,out prior) && prior.Tries>=3 && reserveUntil<=0 && now>=prior.After+72000) prior.Tries=0;
                if(lotRefills.TryGetValue(order,out prior) &&
                    (prior.Tries>=3 || now<prior.After || prior.Inputs.Any(k=>RefillPending(c,k,feeds)))) return;
                var raw=new Dictionary<int,int>();
                LotInputs(c,item,units,new Dictionary<int,int>(),raw);
                var chemicals=new Dictionary<int,int>();
                int runs=0;
                if(raw.ContainsKey(1123))
                {
                    int graphene=raw[1123];
                    int transfer=graphene-Qty(c.Due,1123);
                    if(transfer>0) raw[1123]=transfer; else raw.Remove(1123);
                    if(!feeds.Contains(1123))
                    {
                        LotInputs(chemistry,1123,graphene-Held(1123),new Dictionary<int,int>(),chemicals);
                        // QuoteAcid issues complete runs. Credit both queued
                        // runs and the ingredients of a partly delivered quote.
                        var acid=chemistry.Recipes.Select(id=>LDB.recipes.Select(id)).First(r=>r.Results[0]==1116);
                        for(int i=0;i<acid.Items.Length;i++)
                        {
                            int n=acid.ItemCounts[i];
                            runs=Math.Max(runs,(Qty(chemicals,acid.Items[i])+n-1)/n);
                            chemicals.Remove(acid.Items[i]);
                        }
                        if(runs>0) chemicals[1116]=runs*acid.ResultCounts[0];
                    }
                }
                int acidDue;
                if(c==metal && raw.TryGetValue(1116,out acidDue) && !feeds.Contains(1116))
                    runs=Math.Max(0,(acidDue-In(chemistry,1116)-Held(1116)-4*acidRuns+3)/4);
                if(raw.Count==0 && chemicals.Count==0) return;
                if(prior==null) lotRefills[order]=prior=new LotRefill();
                if(++prior.Tries>=3)
                {
                    if(order!=item || !stations.Due.ContainsKey(item)) prior.Tries=0;
                    else Log("mall reserve refill limit lot="+lot+" item="+item);
                    prior.After=now+36000;
                    if(order==5002) Log("early ships refill pause until="+prior.After);
                }
                prior.Inputs=raw.Keys.Concat(chemicals.Keys).ToArray();
                foreach(var p in raw) Add(c,p.Key,p.Value);
                Add(chemistry,1109,Qty(chemicals,1109));
                acidRuns+=runs;
                if(raw.Count>0) Log("mall lot refill "+c.Name+" "+string.Join(",",raw.Select(p=>p.Key+"x"+p.Value))+" for "+item+"x"+units);
                if(chemicals.Count>0) Log("mall lot refill chemistry "+string.Join(",",chemicals.Select(p=>p.Key+"x"+p.Value))+" for "+item+"x"+units);
                if(order==item && stations.Due.ContainsKey(item) && reserveUntil==0)
                {
                    reserveLeft=stations.Due.Values.Sum();
                    reserveUntil=now+36000;
                    Log("mall reserve lot="+lot+" steel="+Qty(stations.Due,1103)+" until="+reserveUntil);
                }
                lotStock=null;
            }

            private void RefillLot(HashSet<int> feeds,long now)
            {
                if(now<lotCheck) return;
                lotCheck=now+300;
                var chain=new[]{stations,metal,chips,drive,chemistry};
                if(feeds.Contains(2103) || stations==null || stations.Due.Count==0 ||
                    chain.Any(c=>c==null || c.Paid!=null && !c.Valid(factory)))
                { lotStock=null; return; }
                long cycles=LotMachines(stations,stations.Recipes[0]).Sum(a=>(long)a.cycleCount+a.extraCycleCount);
                if(cycles!=towerCycles)
                {
                    if(reserveUntil>now && cycles>towerCycles) reserveUntil=now+36000;
                    towerCycles=cycles;
                    foreach(var p in lotRefills) if(p.Key!=5002) { p.Value.Tries=0; p.Value.After=0; }
                }
                string stock=acidRuns+"/"+string.Join("/",chain.Select(c=>
                    string.Join(",",c.Due.Select(p=>p.Key+"x"+p.Value))+";"+
                    (c.Store==null ? "" : string.Join(",",c.Store.grids.Where(g=>g.count>0).Select(g=>g.itemId+"x"+g.count)))+";"+
                    string.Join(",",LotMachines(c,0).Select(a=>a.cycleCount+"x"+a.time))));
                if(stock!=lotStock) { lotStock=stock; lotRest=now; return; }
                if(now-lotRest<1800) return;
                foreach(var p in stations.Due)
                {
                    var c=Source(p.Key);
                    int units=p.Value-Held(p.Key);
                    if(c!=null && c!=stations && units>0 && !feeds.Contains(p.Key))
                        RefillProduct(c,p.Key,units,feeds,now);
                }
            }

            private void WindBill()
            {
                if(!wind.Returned)
                {
                    Charge(wind,wind.Recipes[0],sharedBins.Contains(2203) ? Math.Min(120,OwnNeed(2203)) : 120);
                    return;
                }
                // After abandonment only accept a real, already funded order.
                int n=Math.Min(120,OwnNeed(2203));
                if(n==0 || wind.Store==null || !wind.Valid(factory)) return;
                var r=LDB.recipes.Select(wind.Recipes[0]);
                for(int i=0;i<r.Items.Length;i++)
                {
                    int need=n*r.ItemCounts[i]-In(wind,r.Items[i]);
                    if(need>ForCell(wind,r.Items[i]) && GameMain.gameTick<wind.RefillAfter ||
                        need>ReactorFuel.Room(wind.Store,LDB.items.Select(r.Items[i]))) return;
                }
                for(int i=0;i<r.Items.Length;i++) Add(wind,r.Items[i],n*r.ItemCounts[i]-In(wind,r.Items[i]));
                if(wind.Due.Count>0) { wind.Returned=false; wind.BillUntil=GameMain.gameTick+36000; }
            }

            // A full row of graphene may have no site. Reuse the paid box
            // plant and the original bill, one tower's worth at a time.
            private bool OneTower(HashSet<int> feeds)
            {
                if(buyer==null || Qty(buyer.bill,2103)<=Held(2103) || feeds.Contains(2103) ||
                    In(stations,2103)>0 || sharedBins.Contains(2103)) return false;
                if(In(drive,1206)+In(stations,1206)+Held(1206)>=20) return Supply(stations);
                if(feeds.Contains(1206) || feeds.Contains(1123)) return false;
                if(Held(1123)>=40 && Forge(99,20)) return true;
                if(In(chemistry,1123)>=40 && Held(1123)<40 &&
                    PickFor(chemistry,drive,1123,40-Held(1123),"one tower")) return true;
                if(Build(chemistry) || BaseCells() || Build(stations)) return true;
                if(chemistry.Store==null || !drive.Due.ContainsKey(1123)) return false;
                if(Held(1123)>=40 || In(drive,1123)>=40) return Supply(drive);
                if(acidRuns>0) QuoteAcid();
                return Supply(chemistry);
            }
            // Everything for one more tower lies on the shelves and only a
            // walk is missing. Nothing else in the workshop is worth more.
            private bool TowerSet()
            {
                if(stations.Store==null || stations.Due.Count==0 || blocks.HasReader || In(stations,2103)+Held(2103)>0) return false;
                bool walks=false;
                var r=LDB.recipes.Select(93);
                for(int i=0;i<r.Items.Length;i++)
                {
                    int id=r.Items[i], need=r.ItemCounts[i], here=In(stations,id);
                    var from=Source(id);
                    int shelf=from==null || from==stations || from.Store==null || !from.Valid(factory) ? 0 : In(from,id);
                    if(here+Held(id)+shelf<need) return false;
                    if(here<need) walks=true;
                }
                return walks;
            }
            // What the station cell still misses for one tower, the bag included.
            private int TowerLack(int item)
            {
                var r=LDB.recipes.Select(93);
                int i=Array.IndexOf(r.Items,item);
                return i<0 ? 0 : r.ItemCounts[i]-In(stations,item)-Held(item);
            }
            private bool finishing;
            private long towerNote;
            private bool FinishTower()
            {
                if(!TowerSet()) return false;
                bool walks;
                finishing=true;
                try { walks=Supply(stations); }
                finally { finishing=false; }
                if(!walks) return false;
                if(GameMain.gameTick>=towerNote)
                {
                    towerNote=GameMain.gameTick+3600;
                    Log("tower set first processors="+(In(chips,1303)+Held(1303)+In(stations,1303))+" containers="+
                        (In(drive,1206)+Held(1206)+In(stations,1206)));
                }
                return true;
            }
            private bool MakeLots(HashSet<int> feeds,bool build)
            {
                if(!build && blocks.SmallTowerLot && OneTower(feeds)) return true;
                if(FinishTower()) return true;
                if(build && (Build(wind) || BaseCells())) return true;
                if(wind.Due.Count==0 && (wind.Returned || In(wind,2203)+In(wind,1101)/6+Held(2203)<65) && !feeds.Contains(2203))
                    WindBill();
                if(reserveUntil<=GameMain.gameTick && Supply(wind)) return true;
                if(build && Build(stations)) return true;
                if(feeds.Contains(1303) && build && (Build(glass) || Build(refinery))) return true;
                if(feeds.Contains(2103)) return Equipment(feeds,build);
                bool shared=sharedBins.Contains(2103) || sharedBins.Contains(5001);
                // Once Chips can pay the processor balance, start the next
                // acid and drive bill while the last towers are assembling.
                // Iron and copper for the drones come from the next box.
                var scarce=stations.Due.Where(p=>p.Key!=1101 && p.Key!=1104).ToArray();
                bool overlap=lot==1 && !shared && !blocks.HasReader && feeds.Contains(1303) &&
                    scarce.Length==1 && scarce[0].Key==1303;
                if(overlap && !build && buyer!=null && Qty(buyer.bill,2103)>Held(2103) && Supply(stations)) return true;
                // Eight missing steel once held the next five towers for half
                // an hour. The bill is additive, so a remnant may follow later.
                bool tail=lot>0 && !shared && !blocks.HasReader && stations.Due.Count>0 && scarce.Sum(p=>p.Value)<=60;
                if((stations.Due.Count==0 || overlap || tail) && (shared ? OwnNeed(2103)>0 || !feeds.Contains(5001) && OwnNeed(5001)>0 :
                    In(stations,2103)<3 && (lot<3 || lot<8 && !build && TowerWanted(feeds))))
                {
                    int towers=shared ? Math.Min(5,OwnNeed(2103)) : 5;
                    int drones=feeds.Contains(5001) ? 0 : shared
                        ? Math.Min(48,OwnNeed(5001)) : 48;
                    if(overlap) Log("overlap lot 2 processors due="+stations.Due[1303]);
                    else if(tail) Log("remnant of lot "+lot+" due="+string.Join(",",stations.Due.Select(p=>p.Key+"x"+p.Value).ToArray()));
                    StationBill(towers,drones);
                    // The last lot covers fifteen towers. Reserve the remaining
                    // steel queue for plants and refineries before the pad taps.
                    if(lot==3)
                    {
                        metal.SharedRaw=3*(FirstDue(glass,1103)+FirstDue(refinery,1103));
                        Add(metal,1101,metal.SharedRaw);
                    }
                    // A steel row may stand for an hour without iron.
                    if(!feeds.Contains(1103) || !blocks.HasReader && !shared &&
                        blocks.Stored(1103)+In(metal,1103)+In(stations,1103)<40*towers) Add(metal,1101,3*(40*towers+4*drones));
                    if(!feeds.Contains(1106)) Add(metal,1004,80*towers);
                    if(!feeds.Contains(1303))
                    {
                        int n=40*towers+2*drones;
                        Add(chips,1003,8*n); Add(chips,1104,2*n); Add(chips,1301,2*n);
                    }
                    if(!feeds.Contains(1206) && towers>0)
                    {
                        int n=20*towers;
                        Add(drive,1101,8*n); Add(drive,1201,4*n); Add(drive,1202,8*n);
                        Add(drive,1104,2*n); Add(drive,1123,2*n);
                        if(!feeds.Contains(1123))
                        {
                            Add(chemistry,1109,3*n);
                            acidRuns+=(n+3)/4;
                        }
                    }
                }
                // The first tower waits for its containers and these for the
                // graphene, which has the longest way through the workshop.
                if(lot==1 && !feeds.Contains(1123) && drive.Due.ContainsKey(1123) &&
                    In(drive,1206)+In(stations,1206)+Held(1206)<20)
                {
                    if(acidRuns>0 && chemistry.Store!=null) QuoteAcid();
                    if(In(chemistry,1123)>=40 && Supply(drive) || Supply(chemistry)) return true;
                }
                // Don't postpone the next tower for the alloy portion of the
                // chemistry bill or for an entire second shipment of silicon.
                if(!build && buyer!=null && Qty(buyer.bill,2103)>Held(2103))
                {
                    if((In(drive,1206)+In(stations,1206)+Held(1206)>=20 ||
                        !stations.Due.ContainsKey(1206)) && Supply(stations)) return true;
                    if(!blocks.HasReader && In(drive,1123)>=40 && In(drive,1206)+In(stations,1206)+Held(1206)<20 &&
                        Supply(drive)) return true;
                    if(In(chemistry,1123)>=40 && drive.Due.ContainsKey(1123) && Supply(drive)) return true;
                }
                if(lot>1 && drive.Due.ContainsKey(1123) && !feeds.Contains(1123))
                {
                    if(acidRuns>0 && chemistry.Store!=null) QuoteAcid();
                    if(Supply(chemistry)) return true;
                }
                if(Supply(metal) || Supply(chips)) return true;
                if(Supply(drive)) return true;
                if(acidRuns>0 && chemistry.Store!=null) QuoteAcid();
                if(Supply(chemistry) || Supply(stations)) return true;
                return Equipment(feeds,build);
            }

            // The network owns the next tower order. Use the unusable tail
            // of the local tower bill to bridge a small alloy shortage on
            // the first stellar reader without constructing another plant.
            private bool readerLot;
            private bool ReaderAlloy()
            {
                const int lotSize=12;
                if(!readerLot)
                {
                    if(metal.Due.Count!=0 || In(metal,1106)<lotSize ||
                        In(chemistry,1116)<2*lotSize || In(stations,1103)<lotSize) return false;
                    Add(metal,1103,lotSize);
                    Add(metal,1116,2*lotSize);
                    readerLot=true;
                }
                int steel=Qty(metal.Due,1103)-Held(1103);
                int acid=Qty(metal.Due,1116)-Held(1116);
                if(steel>0 && Pick(stations,1103,steel,"reader")) return true;
                if(acid>0 && Pick(chemistry,1116,acid,"reader")) return true;
                if(steel>0 || acid>0 || metal.Due.Count==0) return false;
                current=metal;
                Deliver(metal);
                return true;
            }

            private int fleetLots;
            // Reuse the paid cells only after the first Green. Quote the
            // finished recipes against actual recent bills. Never place
            // another row or start a private chain for a refill.
            private int Reorder(int id,int limit)
            {
                int target=Math.Min(limit,blocks.Target(id));
                int have=Held(id)+In(Source(id),id);
                if(sharedBins.Contains(id)) return Math.Min(limit,OwnNeed(id));
                return target>0 && have<=target/4 ? target-have : 0;
            }

            private bool Funded(int item,int count)
            {
                int need=count-ForCell(null,item);
                return need<=0 || blocks.SpareRoom(item)>=need &&
                    (blocks.RefillSource(item,need)!=null ||
                     MallStock.In(factory).Any(b=>b.Item==item && b.Exports==0 && Spare(b)>=2*need));
            }

            private void RepeatLot(Cell c)
            {
                if(c==null || c.Store==null || c.Due.Count!=0 || c.RefillAfter>GameMain.gameTick) return;
                c.RefillAfter=GameMain.gameTick+10800;
                if(c==fittings)
                {
                    int towers=Reorder(2201,60);
                    if(towers>=10 || sharedBins.Contains(2201)) Charge(c,8,towers);
                }
                if(c==tools)
                {
                    int mk2=Reorder(2304,10);
                    // Mk.II must not hold up miners or basic assemblers
                    // when chips are scarce. No charge has been made yet.
                    while(mk2>0 && (!Funded(1303,4*mk2) || !Funded(1123,8*mk2))) mk2/=2;
                    int basic=Reorder(2303,20);
                    int miners=Reorder(2301,16);
                    int furnaces=Reorder(2302,12);
                    if(mk2+basic+miners+furnaces>=6 || mk2>0 && sharedBins.Contains(2304) ||
                        miners>0 && sharedBins.Contains(2301) || furnaces>0 && sharedBins.Contains(2302))
                    {
                        Charge(c,45,mk2+basic);
                        Charge(c,46,mk2);
                        Charge(c,tools.Recipes[3],miners);
                        Charge(c,56,furnaces);
                    }
                }
                if(c==glass || c==refinery)
                {
                    int id=c==glass ? 2309 : 2308;
                    int n=Reorder(id,10);
                    if((n>=4 || n>0 && sharedBins.Contains(id)) && MallStock.Count(factory,id)==0)
                    {
                        // Glass, exciters and bricks are now network outputs.
                        var r=LDB.recipes.Select(id==2309 ? 22 : 15);
                        for(int i=0;i<r.Items.Length;i++) Add(c,r.Items[i],n*r.ItemCounts[i]);
                    }
                }
                if(c.Due.Count==0) return;
                if(c.Returned)
                    foreach(var p in c.Due.ToArray())
                    {
                        int need=p.Value-In(c,p.Key);
                        if(need<=0) c.Settle(p.Key);
                        else c.Due[p.Key]=need;
                    }
                if(c.Due.Count==0) return;
                if(!c.Due.All(p=>Funded(p.Key,p.Value)) || c.Returned && c.Repeating &&
                    !c.Due.All(p=>ReactorFuel.Room(c.Store,LDB.items.Select(p.Key))>=p.Value))
                {
                    c.Due.Clear(); c.ResetOrder();
                    return;
                }
                c.Repeating=true; c.Returned=false;
                c.BillUntil=c.RefillAfter=GameMain.gameTick+43200;
                Log("restock "+c.Name+" "+string.Join(",",c.Due.Select(p=>p.Key+"x"+p.Value)));
            }

            private bool Refill(Cell c)
            {
                if(buyer!=null || !c.Valid(factory)) return false;
                // A new job can spend the parts in transit. Reprice the
                // unpaid remainder before walking back for the same input.
                if(!c.Due.All(p=>Funded(p.Key,p.Value)))
                {
                    if(GameMain.gameTick>=c.RefillAfter) ReturnBill(c,"unfunded");
                    return false;
                }
                foreach(var p in c.Due)
                {
                    int need=p.Value-ForCell(c,p.Key);
                    if(need<=0) continue;
                    if(blocks.SpareRoom(p.Key)<need) return false;
                    var dock=blocks.RefillSource(p.Key,need);
                    if(dock==null)
                    {
                        if(MallStock.In(factory).Any(b=>b.Item==p.Key && b.Exports==0 && Spare(b)>=2*need))
                            return Fetch(p.Key,need);
                        return false;
                    }
                    var e=factory.entityPool[dock.entityId];
                    float reach=Math.Min(22,player.mecha.buildArea-2);
                    if((player.position-e.pos).sqrMagnitude>reach*reach)
                    {
                        walk=SurfaceWalk.BeginApproach(player,e.pos,StationPlacement.ApproachDistance(LDB.items.Select(e.protoId).prefabDesc),reach);
                        return true;
                    }
                    int slot=Array.FindIndex(dock.storage,s=>s.itemId==p.Key);
                    int moved=RemoteOreStation.TakeAvailable(dock,player,p.Key,need,slot);
                    if(moved>0) Log("restock pickup "+p.Key+"x"+moved);
                    return moved>0;
                }
                current=c;
                Deliver(c);
                return true;
            }

            private bool Equipment(HashSet<int> feeds,bool build)
            {
                if(!feeds.Contains(1303)) return false;
                if(build && blocks.HasReader && feeds.Contains(6005))
                {
                    RepeatLot(fittings);
                    RepeatLot(tools);
                    RepeatLot(glass);
                    RepeatLot(refinery);
                }
                if(Supply(glass) || Supply(refinery)) return true;
                if(!feeds.Contains(1103)) return false;
                if((build && Build(tools)) || Supply(tools)) return true;
                if(!feeds.Contains(5001) || !feeds.Contains(1107)) return false;
                if((build && Build(fittings)) || Supply(fittings)) return true;
                if(build && feeds.Contains(2103) && !blocks.HasReader && ReaderAlloy()) return true;
                // Leave the first alloy loads for the hub fleet and the reader.
                if(!blocks.HasReader && blocks.Stored(1107)<320) return false;
                if(build && Build(ships)) return true;
                if(ships.Due.Count==0 && Held(5002)+In(ships,5002)<14 && (fleetLots<4 || sharedBins.Contains(5002) && OwnNeed(5002)>0))
                {
                    int need=sharedBins.Contains(5002) ? Math.Min(20,Math.Max(OwnNeed(5002),
                        10-blocks.StaffedShips-Held(5002)-In(ships,5002))) : 20;
                    if(need>0) { fleetLots++; Charge(ships,21,2*need); Charge(ships,96,need); }
                }
                if(Supply(ships)) return true;
                return build && Held(5002)<20 && In(ships,5002)>=5 &&
                    Pick(ships,5002,20-Held(5002),"fleet reserve");
            }

            private static void Add(Cell c,int item,int units)
            {
                if(units>0) c.Due[item]=Qty(c.Due,item)+units;
            }

            // The block scheduler counts physical ships already carried.
            // Only make a prepaid lot. Its own fleet logic installs them.
            private bool fleetPaid;
            private long earlyCheck,earlyHold,earlyMoved,earlyPulse,earlyProbe;
            private bool earlyForging;
            private void CheckEarlyForge()
            {
                if(!earlyForging || player==null || player.package==null || player.package.grids==null || player.mecha==null ||
                    player.mecha.forge==null || player.mecha.forge.tasks==null || player.mecha.forge.tasks.Count>0) return;
                earlyForging=false;
                if(player.package.GetItemCount(5002)==0) { Log("early ships forge ended empty"); return; }
                blocks.EarlyShipsMade++;
                blocks.EarlyShipsWaiting++;
                Log("early ships held made="+blocks.EarlyShipsMade);
            }
            private bool EarlyStalled(long now)
            {
                if(earlyHold==0) return false;
                if(now>=earlyProbe || now-earlyMoved>=12000 || JobWatch.Sample!=null)
                {
                    long pulse=0;
                    foreach(var c in cells)
                        if((c==chips || c==drive || c==metal || c==chemistry) &&
                            c.Store!=null && c.Store.grids!=null)
                            foreach(var g in c.Store.grids) pulse=unchecked(pulse*31+(long)g.itemId*g.count);
                    if(earlyProbe==0 || earlyPulse!=pulse) { earlyMoved=now; earlyPulse=pulse; }
                    earlyProbe=now+120;
                    if(JobWatch.Sample!=null) JobWatch.Sample.Add(pulse);
                }
                return now-earlyMoved>=12000;
            }
            private bool StopEarlyShips(long now,int missing)
            {
                blocks.EarlyShipUntil=0;
                blocks.EarlyShipAt=now+36000;
                Log("early ships given up retry="+blocks.EarlyShipAt+" idle="+(earlyHold==0 ? 0 : now-earlyMoved)+
                    (missing==0 ? "" : " unavailable="+missing));
                return false;
            }
            private bool EarlyRefill(Cell c,int item,int units,HashSet<int> feeds,long now)
            {
                if(units<=0) return true;
                if(c==null || c.Store==null || !c.Valid(factory)) return false;
                if(c==metal && Qty(stations.Due,1103)>0 && c.Due.ContainsKey(1103)) return false;
                if(c.Due.Count!=0) return true;
                // A new alloy charge can consume steel still owed to the tower.
                if(c!=metal || Qty(stations.Due,1103)<=Held(1103) && Qty(stations.Due,1107)<=Held(1107))
                    RefillFor(c,item,units,feeds,now,item==1303 ? 5002 : item);
                if(c.Due.Count!=0) return true;
                // Parts in a sorter's hand are neither in the box nor in a machine.
                // A batch that still runs is no reason to give up.
                LotRefill prior;
                if(lotRefills.TryGetValue(item==1303 ? 5002 : item,out prior) && prior.Inputs!=null &&
                    prior.Inputs.Any(k=>RefillPending(c,k,feeds))) return true;
                // A fully supplied batch in the machines needs no new bill.
                var missing=new Dictionary<int,int>();
                LotInputs(c,item,units,new Dictionary<int,int>(),missing);
                return missing.Count==0;
            }
            // Reserve one forge payment at a time. Leave the station bill and fleetPaid intact.
            private bool EarlyShips(HashSet<int> feeds,long now)
            {
                int have=blocks.StaffedShips;
                if(have>=3 || feeds.Contains(1303) || fleetPaid || blocks.EarlyShipsMade>=2 && blocks.EarlyShipsWaiting==0)
                {
                    blocks.EarlyShipUntil=0;
                    return false;
                }
                if(PlayerStock.Grown(factory) || !history.ItemUnlocked(5002)) return false;
                if(blocks.EarlyShipUntil!=0 && (now>=blocks.EarlyShipUntil || EarlyStalled(now)))
                    return StopEarlyShips(now,0);
                if(blocks.EarlyShipsMade>=2 || Held(5002)>0) return false;
                if(blocks.EarlyShipUntil==0)
                {
                    earlyCheck=0;
                    blocks.EarlyShipUntil=now+72000;
                    Log("early ships need="+Math.Min(3-have,2-blocks.EarlyShipsMade)+" have="+have+
                        " processors="+(Held(1303)+In(chips,1303))+" alloy="+(Held(1107)+In(metal,1107))+
                        " turbines="+(Held(1204)+In(drive,1204)));
                }
                if(player.mecha.forge.tasks.Count>0) return true;
                if(now<earlyCheck) return false;
                int boost=Math.Max(0,2-Held(1406));
                int processors=10-ForCell(null,1303),turbines=5*boost-ForCell(null,1204);
                int alloy=10+5*boost-Math.Max(0,Held(1107)-Qty(stations.Due,1107));
                if(processors>0 && (Pick(chips,1303,processors,"early fleet") || DockLoad(1303,processors,10))) return true;
                if(alloy>0 && (Pick(metal,1107,alloy,"early fleet") || DockLoad(1107,alloy,20))) return true;
                if(turbines>0 && (Pick(drive,1204,turbines,"early fleet") || DockLoad(1204,turbines,10))) return true;
                if(processors<=0 && alloy<=0 && turbines<=0 && boost>0 && Forge(21,2)) return true;
                if(processors<=0 && alloy<=0 && boost==0 && Forge(96,1))
                {
                    earlyForging=true;
                    return true;
                }
                if(!EarlyRefill(chips,1303,processors,feeds,now)) return StopEarlyShips(now,1303);
                if(!EarlyRefill(metal,1107,alloy,feeds,now)) return StopEarlyShips(now,1107);
                if(!EarlyRefill(drive,1204,turbines,feeds,now)) return StopEarlyShips(now,1204);
                // A small ingot shipment can finish a ship before Supply
                // would collect sixty for the next tower.
                if(processors>0)
                {
                    int ingots=Math.Min(4*processors,(Qty(chips.Due,1003)-Held(1003))/2);
                    if(ingots>0 && (Held(1105)>0 ? Ingot(chips,1003,1105,2*ingots+Held(1003)) :
                        DockLoad(1105,Math.Min(ingots,Room(1105)),4))) return true;
                }
                if(processors>0 && Supply(chips) || turbines>0 && Supply(drive) || alloy>0 && Supply(metal)) return true;
                if(alloy>0 && chemistry.Store!=null)
                {
                    if(acidRuns>0) QuoteAcid();
                    if(Supply(chemistry)) return true;
                }
                if(earlyCheck==0) Log("early ships waits processors="+processors+" alloy="+alloy+" turbines="+turbines);
                earlyCheck=now+120;
                return false;
            }
            private bool Ships(HashSet<int> feeds)
            {
                if(fleetPaid || !feeds.Contains(1303) || feeds.Contains(1107)) return false;
                if(player.mecha.forge.tasks.Count>0) return true;
                int have=Held(5002),need=7-blocks.StaffedShips-have;
                if(need<=0) {fleetPaid=true;Log("mall fleet ready "+have);return false;}
                // A ship costs 120 ore and brings 80 a minute, so the fleet
                // comes before the stations its ore will pay for.
                int processors=10*need-ForCell(null,1303);
                if(processors>0)
                {
                    if(Pick(chips,1303,processors,"fleet")) return true;
                    if(DockLoad(1303,Math.Min(processors,Room(1303)),10)) return true;
                }
                // Don't divert a partial payment into the next tower. A pair
                // can start bringing silicon before all six ships are ready.
                int count=Math.Min(Math.Min(need,HandLimit),ForCell(null,1303)/10);
                if(count<Math.Min(2,need)) return false;
                int boost=Math.Max(0,2*count-Held(1406));
                int alloy=10*count+5*boost-ForCell(null,1107),turbine=5*boost-ForCell(null,1204);
                if(In(metal,1107)<alloy || In(drive,1204)<turbine) return false;
                if(alloy>0 && Pick(metal,1107,alloy,"fleet")) return true;
                if(turbine>0 && Pick(drive,1204,turbine,"fleet")) return true;
                return boost>0 ? Forge(21,2*count) : Forge(96,have+count);
            }

            private bool StockKit(AutoBuilder request,string name)
            {
                foreach(var p in request.bill)
                {
                    int missing=p.Value-Held(p.Key);
                    var bin=Source(p.Key);
                    if(missing>0 && bin!=null && blocks!=null && blocks.BuyingKit &&
                        (bin==tools || bin==glass || bin==refinery || bin==fittings))
                        missing=Math.Max(missing,Math.Min(blocks.SpareRoom(p.Key),blocks.Target(p.Key)-Held(p.Key)));
                    if(missing>0 && (Pick(bin,p.Key,missing,name) || Reuse(null,p.Key,missing))) return true;
                    if(p.Key==2104 && missing>0 && blocks!=null && blocks.LandingKit &&
                        Pick(stations,2103,missing-Held(2103),name)) return true;
                    if(p.Key==2104 && missing>0 && readerLot && Pick(metal,1107,40*missing-Held(1107),name)) return true;
                    if(p.Key==2304 && missing>0 && Held(2303)<missing &&
                        Pick(tools,2303,missing-Held(2303),name)) return true;
                }
                return false;
            }

            // Without steel no tower leaves the workshop. In seed 91877561
            // eight rows in turn waited nine minutes for one before they
            // forged it. Watch the bins that lead to towers and turbines.
            private long lastPulse,pulseAt;
            private bool Stalled(long now)
            {
                long pulse=0;
                foreach(var c in new[]{stations,metal,chips,drive,chemistry,wind})
                    if(c!=null && c.Store!=null)
                        foreach(var g in c.Store.grids) pulse=pulse*31+(long)g.itemId*g.count;
                if(pulse!=lastPulse) { lastPulse=pulse; pulseAt=now; }
                return now-pulseAt>=3600;
            }
            private readonly Dictionary<string,long> promised=new Dictionary<string,long>();
            private bool PendingEquipment(AutoBuilder request,string name,long now,HashSet<int> feeds)
            {
                long deadline;
                if(name==null || promised.TryGetValue(name,out deadline) && now>=deadline) return false;
                foreach(var p in request.bill)
                {
                    int missing=p.Value-Held(p.Key);
                    if(missing<=0) continue;
                    // When a tools site lacks power the fallback forge buys
                    // eight graphene per Mk.II assembler. Let the network
                    // replenish it before opening a second chemical line.
                    if(p.Key==2304 && feeds.Contains(1123) && blocks.WaitForMall(1123,8*missing) ||
                        p.Key==2104 && feeds.Contains(1107) && blocks.WaitForMall(1107,40*missing))
                    {
                        if(!promised.ContainsKey(name)) promised[name]=now+10800;
                        return true;
                    }
                    var c=Source(p.Key);
                    if(c==null || c.Store==null || c.Repeating || c.Returned || !c.Valid(factory) ||
                        !(p.Key==2308 || p.Key==2309 || p.Key==2901 && missing>=3 ||
                        p.Key==2304 && missing>=2 || p.Key==2302 && missing>=5)) continue;
                    if(c.Due.Count==0 && In(c,1301)==0 && In(c,1303)==0) continue;
                    if(!blocks.WaitForMall(p.Key,p.Value)) continue;
                    if(!promised.ContainsKey(name)) promised[name]=now+10800;
                    return true;
                }
                return false;
            }

            // A delivery can cross the buyer deadline. Give an already paid
            // assembler the same short handoff window as a parts pickup.
            private bool TowerFinishing(AutoBuilder request,string name,long now)
            {
                if(blocks.HasReader || stations==null || Qty(request.bill,2103)<=Held(2103) ||
                    now>=stop+3600 || !stations.Valid(factory) || In(stations,2103)>0 ||
                    sharedBins.Contains(2103) || sharedBins.Contains(5001)) return false;
                var recipe=LDB.recipes.Select(93);
                foreach(var a in LotMachines(stations,93))
                {
                    if(a.replicating || a.produced[0]>0) return WaitForTower(name,now);
                    int gap=0;
                    for(int i=0;i<recipe.Items.Length;i++)
                    {
                        int item=recipe.Items[i],shortBy=recipe.ItemCounts[i]-a.served[i]-In(stations,item);
                        if(shortBy<=0) continue;
                        if(item!=1303 || shortBy>8) { gap=-1; break; }
                        gap=shortBy;
                    }
                    if(gap<0) continue;
                    if(gap==0) return WaitForTower(name,now);
                    // The drone sorter shares this box. Rescue a nearly paid
                    // tower before stripping its other parts for a hand kit.
                    int due=Qty(stations.Due,1303);
                    if(due<gap || chips==null || !chips.Valid(factory) ||
                        OnShelf(chips,stations,1303)<gap || !PickFor(chips,stations,1303,due,"tower balance")) continue;
                    if(walk==null) current=stations;
                    return true;
                }
                return false;
            }

            private bool WaitForTower(string name,long now)
            {
                if(check<=stop) Log("tower finishing "+name+" until="+(stop+3600));
                check=now+60;
                return true;
            }

            private long partsUntil;
            private bool TowerParts(AutoBuilder request,string name,HashSet<int> feeds,long now)
            {
                if(partsUntil!=0 && now>=partsUntil || feeds.Contains(2103) || Qty(request.bill,2103)<=Held(2103) ||
                    sharedBins.Contains(2103) || sharedBins.Contains(5001) || stations==null ||
                    stations.Due.Count==0 || !stations.Valid(factory) || FactoryStock.Foreign(factory,stations.Id) ||
                    In(stations,2103)>0 || In(stations,1206)+Held(1206)<20 ||
                    StudyCargo.ParcelRoom(player,LDB.items.Select(1206))<20-Held(1206)) return false;

                // Valid allows outside consumers. Leave a tapped box alone
                // even before WatchBins has seen its first withdrawal.
                for(int j=0;j<16;j++)
                {
                    bool output; int other,slot;
                    factory.ReadObjectConn(stations.Id,j,out output,out other,out slot);
                    if(other>0 && FactoryStock.Foreign(factory,other)) return false;
                }
                var tower=LDB.recipes.Select(stations.Recipes[0]);
                var machines=LotMachines(stations,tower.ID).ToArray();
                if(machines.Any(a=>a.replicating || a.produced[0]>0) ||
                    Enumerable.Range(0,tower.Items.Length).All(i=>
                        In(stations,tower.Items[i])+machines.Sum(a=>a.served[i])>=tower.ItemCounts[i])) return false;

                var parts=new List<string>();
                foreach(int item in new[]{1206,1103,1106,1303})
                {
                    int need=(item==1206 ? 20 : 40)-Held(item);
                    int before=In(stations,item);
                    if(need<=0 || before<=0) continue;
                    if(partsUntil==0) partsUntil=now+1800;
                    Pick(stations,item,need,name);
                    if(walk!=null) return true;
                    int moved=before-In(stations,item);
                    if(moved>0)
                    {
                        Add(stations,item,moved);
                        parts.Add(item+"x"+moved);
                    }
                    if(item==1206 && moved<need) break;
                }
                if(parts.Count>0) Log("mall parts "+name+" "+string.Join(",",parts));
                return false;
            }

            internal bool Service(PlanetaryFreight.BlockWorks owner,HashSet<int> feeds,AutoBuilder request,string name)
            {
                if(owner!=null && blocks==owner) CheckEarlyForge();
                if(owner==null || GameMain.gameTick<retryMall || !Mall && (retired || !Finished || !opening) || request!=null && buyer==request && passed ||
                    player!=AutomationActor.Current || !AutomationActor.IsCompanion || player.factory!=factory ||
                    GameMain.isPaused || !AutoBuilder.CanStartSurfaceOrder(player)) return false;
                try
                {
                    if(!Mall && !OpenMall(owner) || blocks!=owner) return false;
                    long now=GameMain.gameTick;
                    if(Busy) return true;
                    if(reserveUntil>0 && (now>=reserveUntil || feeds.Contains(2103))) CheckReserve(now,feeds.Contains(2103));
                    if(request!=buyer || pendingHandoff)
                    {
                        pendingHandoff=false;
                        if(request==null)
                        {
                            prep=now+10800;
                            // Restocks could not be carried while the kit had the bench.
                            foreach(var waiting in cells)
                                if(waiting.Repeating && waiting.BillUntil>0) waiting.BillUntil=Math.Max(waiting.BillUntil,now+10800);
                        }
                        buyer=request; passed=false; check=0; earlyHold=0;
                        partsUntil=0;
                        // A station made outside the workshop costs 12 to 21 minutes and
                        // a chemistry of its own. While the bins move the bench is faster.
                        bool tower=request!=null && request.bill.ContainsKey(2103);
                        stop=now+(name=="Pad1104" || name=="Import" || tower && !feeds.Contains(2103) && !blocks.HasReader ? 54000 :
                            lot>1 && tower ? 31500 : 23400);
                    }
                    if(reserveUntil<=now && now>=blocks.EarlyShipAt && partsUntil==0 &&
                        (blocks.EarlyShipUntil!=0 || blocks.StaffedShips<3 && !feeds.Contains(1303)) && (request==null ||
                        Qty(request.bill,2103)>Held(2103)+In(stations,2103) ||
                        Qty(request.bill,5001)>Held(5001)+In(stations,5001)))
                    {
                        bool worked=EarlyShips(feeds,now);
                        bool active=now<blocks.EarlyShipUntil && !PlayerStock.Grown(factory);
                        // Leave idle time to the planner without opening a new tower lot.
                        if(request==null && active) return worked;
                        if(worked || active && blocks.EarlyShipsMade<2 && Held(5002)==0)
                        {
                            if(earlyHold==0)
                            {
                                earlyHold=now; earlyProbe=0;
                                EarlyStalled(now);
                                Log("early ships kit hold "+name);
                            }
                            return true;
                        }
                    }
                    if(earlyHold!=0)
                    {
                        stop+=now-earlyHold;
                        Log("early ships kit released "+name+" held="+(now-earlyHold)+" stop="+stop);
                        earlyHold=check=0;
                    }
                    if(roadFuel.Visit(player,request,this,now,ref walk,true)) return true;
                    if(request==null && Ships(feeds)) return true;
                    if(now<check) return request!=null;
                    WatchBins();
                    ReviewBills(feeds,now);
                    RefillLot(feeds,now);
                    if(now>=report)
                    {
                        Log("mall stock "+string.Join(" ",cells.Where(c=>c.Store!=null).Select(c=>c.Name+"="+
                            string.Join(",",c.Store.grids.Where(g=>g.count>0).GroupBy(g=>g.itemId).Select(g=>g.Key+"x"+g.Sum(t=>t.count)))))+
                            " free="+StudyCargo.FreeSlots(player.package)+" due="+string.Join(",",stations.Due.Select(p=>p.Key+"x"+p.Value)));
                        report=now+7200;
                    }
                    if(request!=null)
                    {
                        if(partsUntil==0 && (StockKit(request,name) || PendingEquipment(request,name,now,feeds))) return true;
                        if(partsUntil>now && In(stations,2103)>0 && Pick(stations,2103,Qty(request.bill,2103)-Held(2103),name)) return true;
                        if(partsUntil==0 && now<stop && request.bill.Any(p=>p.Value>Held(p.Key) && (p.Key==2103 || p.Key==5001 || p.Key==2203) &&
                            !feeds.Contains(p.Key) && p.Value>Held(p.Key)+MallStock.Count(factory,p.Key)))
                        {
                            if(MakeLots(feeds,false)) { pulseAt=now; return true; }
                            if(!Stalled(now)) { check=now+180; return true; }
                        }
                        if(partsUntil==0 && TowerFinishing(request,name,now))
                        {
                            stop=Math.Min(stop,now);
                            return true;
                        }
                        if(TowerParts(request,name,feeds,now)) return true;
                        partsUntil=0;
                        Log("mall handoff "+name+" "+string.Join(",",request.bill.Where(p=>Source(p.Key)!=null || p.Key==5002)
                            .Select(p=>p.Key+"x"+Held(p.Key)+"/"+p.Value)));
                        passed=true;
                        prep=now+9000;
                        return false;
                    }
                    if(now<=prep || wind.Store==null || stations.Store==null)
                    {
                        if(MakeLots(feeds,true)) return true;
                    }
                    prep=now+9000;
                    check=now+300;
                    return false;
                }
                catch(InvalidOperationException e)
                {
                    if(!(e is ProductionSiteUnavailable || e is SupplyShortage || e is LocalSupplyNeeded)) throw;
                    RetryMall(e.Message);
                    return false;
                }
            }

            // Ninety minutes after T1605 are enough for a bench that rests. One
            // that still takes or makes parts goes on. Asked only past that hour.
            private string motion;
            private long movedAt,motionAt;
            private bool Moving(long tick)
            {
                if(tick>=motionAt)
                {
                    string now=string.Join(" ",cells.Where(c=>c.Store!=null).SelectMany(c=>c.Store.grids).Where(g=>g.count>0)
                        .Select(g=>g.itemId+"x"+g.count))+"/"+acidRuns+"/"+cells.Sum(c=>c.Due.Values.Sum());
                    // Nobody looked for a while: the worker was out for ore.
                    if(now!=motion || tick>motionAt+6000) { motion=now; movedAt=tick; }
                    motionAt=tick+600;
                }
                return tick-movedAt<36000;
            }

            private bool Advance(long tick)
            {
                if(earlyHold!=0 && blocks!=null && job==null && (tick>=blocks.EarlyShipUntil || EarlyStalled(tick)))
                {
                    if(walk!=null) walk.Dispose();
                    walk=null; current=null;
                    if(roadFuel.Destination!=0) roadFuel.EndFuelLeg(tick);
                    return false;
                }
                if(Mall && waterWait!=0 && walk==null && job==null)
                {
                    roadFuel.Visit(player,buyer,this,tick,ref walk,false);
                    if(PumpArrival(tick)) return true;
                }
                if(job==null && roadFuel.Visit(player,buyer,this,tick,ref walk,
                    walk==null && !Mall && order!=null && tick>=review && waterWait==0 && player.mecha.forge.tasks.Count==0)) return true;
                if(walk!=null && roadFuel.Destination==0 && partsUntil!=0 && tick>=partsUntil) { walk.Dispose(); walk=null; }
                if(walk!=null)
                {
                    if(SurfaceWalk.Pending(ref walk,tick)) return true;
                    if(roadFuel.Destination!=0)
                    {
                        roadFuel.EndFuelLeg(tick);
                        roadFuel.Visit(player,buyer,this,tick,ref walk,false);
                    }
                    review=0;
                    if(Mall && current==null && job==null && PumpArrival(tick)) return true;
                    if(Mall && current==null && job==null) FinishErrand();
                }
                if(job!=null)
                {
                    if(installationStock)
                    {
                        if(StockKit(job,"installation")) return true;
                        installationStock=false;
                    }
                    job.Tick();
                    if(!job.Complete) return true;
                    CheckJob();
                    return true;
                }
                if(current!=null) {Deliver(current);return true;}
                if(Mall) {waterWait=0; return false;}
                if(tick<review || player.mecha.forge.tasks.Count!=0) return FinishingKit || waterWait>tick;
                review=0;
                SettleFlight();
                if(order==null)
                {
                    if(!history.ItemUnlocked(2012) || !history.RecipeUnlocked(31)) return false;
                    if(!Order(new Dictionary<int,int>{{1103,120},{1106,120},{1107,180},{1206,120},{1204,30},{1303,150}})) return false;
                    opening=true;
                    if(!PlayerStock.Grown(factory)) { kitBase=new Dictionary<int,int>(); kitMoved=tick; }
                    foreach(int id in new[]{24,31,51,53,59,63,65,66,97,98,99,93,95,21,96})
                    {
                        var r=LDB.recipes.Select(id);
                        Log("recipe "+id+" "+string.Join(",",r.Items.Zip(r.ItemCounts,(a,b)=>a+"x"+b))+" => "+r.Results[0]+"x"+r.ResultCounts[0]);
                    }
                }
                if(tick>=report)
                {
                    Log("stock "+string.Join(" ",cells.Where(c=>c.Store!=null).Select(c=>c.Name+"="+
                        string.Join(",",c.Store.grids.Where(g=>g.count>0).GroupBy(g=>g.itemId).Select(g=>g.Key+"x"+g.Sum(t=>t.count)))))+
                        " free="+StudyCargo.FreeSlots(player.package)+" topic="+history.currentTech);
                    report=tick+7200;
                }
                if(history.TechUnlocked(1605) && postUnlock==0) postUnlock=tick;
                long since=postUnlock==0 ? 0 : tick-postUnlock;
                bool late=since>(opening ? 324000 : 360000) || tick-started>864000;
                if(late && (!opening || since>648000 || !Moving(tick)))
                {
                    kitFailures=int.MaxValue-1;
                    throw new ProductionSiteUnavailable("bench stalled");
                }
                if(opening && history.TechUnlocked(1605) && Held(2104)>=3 && Held(5002)>=KitShips ||
                    !opening && order.All(p=>Held(p.Key)>=p.Value))
                {
                    Log(opening ? "complete ILS="+Held(2104)+" ship="+Held(5002) : "complete parts in companion bag");
                    delivered=true;
                    Dispose();
                    return true;
                }
                if(opening && (kitBase==null || FinishingKit) && history.TechUnlocked(1604))
                {
                    if(Forge(93,3-Held(2104)) || Forge(21,2*KitShips-2*Held(5002))) return true;
                    if(history.TechUnlocked(1605) && (Forge(95,3) || Forge(96,KitShips))) return true;
                }
                if(PrimeChemistry()) return true;
                if(chemistry.Store!=null && pumpId>0 && chemistry.Due.Count==0 && acidRuns<90)
                {
                    // With the acid bill paid and both trips still due,
                    // smelt silicon and make processors during the Ti trip.
                    if(drive.Due.ContainsKey(1201) && Load(drive) ||
                        opening && acidRuns==0 && history.TechUnlocked(1604) &&
                        chips.Due.ContainsKey(1003) && Qty(metal.Due,1004)>Held(1004) && Load(chips) ||
                        metal.Due.ContainsKey(1004) && Load(metal) ||
                        // While the last study still needs deliveries, use
                        // the next home stop to charge chemistry before the
                        // silicon flight. The empty plant cannot run abroad.
                        chips.Due.ContainsKey(1003) && (!opening || acidRuns==0 ||
                            history.currentTech!=1605) && Load(chips)) return true;
                }
                if(acidRuns>0 || pumpId==0 && chemistry.Due.ContainsKey(1000))
                {
                    if(Build(chemistry)) return true;
                    if(chemistry.Store!=null)
                    {
                        if(pumpId!=0) QuoteAcid();
                        else if(chemistry.Retry<=tick)
                        {
                            if(ColdGround() || SurfaceSupply.TrySites(SitePump)) return true;
                            RetrySite(chemistry,"bench pump site");
                        }
                    }
                }
                if(Load(chemistry) || Load(metal) || Load(chips) || Load(drive) || Load(spares)) return true;
                if(!opening || history.TechUnlocked(1604))
                {
                    if((kitBase==null || FinishingKit || BeginKit(tick)) &&
                        (Collect(chips,new[]{1303}) || Collect(metal,new[]{1103,1106,1107}) ||
                         Collect(drive,new[]{1206,1204}) || Collect(spares,new[]{1203}))) return true;
                    if(Mend(tick)) return true;
                }
                review=tick+120;
                return FinishingKit;
            }

            internal bool Step()
            {
                try {return Advance(GameMain.gameTick);}
                catch(InvalidOperationException e)
                {
                    if(!(e is ProductionSiteUnavailable || e is SupplyShortage || e is LocalSupplyNeeded)) throw;
                    if(roadFuel.Destination!=0 && walk!=null && e is ProductionSiteUnavailable)
                    {
                        Log("fuel route unavailable box="+roadFuel.Destination);
                        walk.Dispose(); walk=null;
                        roadFuel.EndFuelLeg(GameMain.gameTick);
                        return false;
                    }
                    var rejected=e as RejectedSorterSite;
                    if(rejected!=null && RetryArm(rejected.Arm)) return true;
                    if(Mall) { RetryMall(e.Message); return false; }
                    var site=e as ProductionSiteUnavailable;
                    if(Resume(e.Message,site!=null && site.CargoFull)) return false;
                    Log("failure "+e.Message);
                    Dispose();
                    return false;
                }
            }

            // Ended for good the mall would be missing until the next load.
            internal void GiveUp()
            {
                if(Mall) RetryMall("no progress");
                else if(!Resume("no progress",false)) Dispose();
            }

            // A full bag, a part the person took away and ground without power
            // pass. The opening bench used to end at the first of them, and the
            // three stations then took hours by hand. Keep what stands, look
            // again after a pause, and give up after eight failures in a row.
            private int kitFailures,kitFull,kitLost;
            private bool Resume(string reason,bool full)
            {
                if(!opening || Finished || Mall || order==null || (full ? ++kitFull>40 : ++kitFailures>8)) return false;
                if(walk!=null) walk.Dispose();
                if(job!=null) job.Dispose();
                walk=null; job=null; current=null; waterWait=0; ore=0;
                if(FinishingKit) ReleaseKit("retry");
                foreach(var c in cells.Where(c=>c.Paid!=null && !c.Valid(factory)).ToArray())
                    if(!Rebill(c)) return false;
                if(pumpId>0 && FactoryStock.Generation(factory,pumpId)!=pumpStamp) pumpId=0;
                review=GameMain.gameTick+Math.Min(36000L,full ? 1800L<<Math.Min(5,kitFull-1) : 3600L*kitFailures);
                FactoryStock.Changed(factory);
                Log("retry at="+review+" "+reason);
                return true;
            }
            // A lost cell is ordered again: what it still owed and what went
            // with its box. The fourth one is the person's wish to have none.
            private bool Rebill(Cell lost)
            {
                if(++kitLost>3) return false;
                Log("bench lost "+lost.Name+" box="+lost.Id);
                lost.Paid=null; lost.Store=null; lost.Stamp=null; lost.Box=null; lost.Id=0;
                lost.Attempts=0; lost.Retry=0;
                if(lost==chemistry)
                {
                    int acid=Qty(metal.Due,1116),sheets=Qty(drive.Due,1123);
                    acidRuns=acid+sheets==0 ? 0 : (acid+(sheets+1)/2+3)/4+4;
                    lost.Due=new Dictionary<int,int>();
                    Add(lost,1109,(sheets*3+1)/2);
                    lost.ResetOrder();
                    return true;
                }
                var kit=order;
                int runs=acidRuns,acid0=Qty(lost.Due,1116),sheets0=Qty(lost.Due,1123);
                var kept=cells.Where(c=>c!=lost).Select(c=>new KeyValuePair<Cell,Dictionary<int,int>>(c,c.Due)).ToArray();
                var again=new Dictionary<int,int>();
                foreach(int id in kit.Keys)
                    if(Maker(id)==lost && Remaining(id)>0) again.Add(id,Remaining(id));
                order=again;
                Bill();
                order=kit;
                // Chemistry still has on its list, or in its box, what the lost
                // corner was waiting for. Only what went with the box is new.
                int acid1=Math.Max(0,Qty(lost.Due,1116)-acid0),sheets1=Math.Max(0,Qty(lost.Due,1123)-sheets0);
                foreach(var k in kept)
                {
                    k.Key.Due=k.Value;
                    if(k.Key==chemistry) Add(k.Key,1109,(sheets1*3+1)/2);
                    k.Key.ResetOrder();
                }
                acidRuns=runs+(acid1+(sheets1+1)/2+3)/4;
                return true;
            }
            private Cell Maker(int item)
            {
                return item==1303 ? chips : item==1206 || item==1204 ? drive : item==1203 ? spares : metal;
            }
            internal long StockMark()
            {
                long mark=0;
                foreach(var c in cells)
                    if(c.Store!=null && c.Store.grids!=null)
                        foreach(var g in c.Store.grids) mark=unchecked(mark*31+(long)g.itemId*g.count);
                return mark;
            }
            public void Dispose()
            {
                if(job!=null) job.Dispose();
                if(walk!=null) walk.Dispose();
                job=null; walk=null;
                roadFuel=default(RoadFuel);
                waterWait=0;
                Mall=false; current=null;
                if(FinishingKit) Log("kit reserve end");
                LogisticsBench registered;
                if(!Finished && factory!=null && activeBenches.TryGetValue(factory,out registered) && registered==this)
                    activeBenches.Remove(factory);
                FactoryStock.Changed(factory);
                Finished=true;
            }
        }

        private bool MotorSite(MotorLot lot,SurfaceOutlet[] known)
        {
            var owner=RemoteIndustry.Current;
            var power=new SurfacePower(planet,history){Phase=owner.Campaign};
            power.BeginPlacementSurvey();
            var map=SurfaceGround.Map(planet,player.position);
            float reach=player.mecha.buildArea-2;
            var centers=new[]{player.position}.Concat(MallStock.In(factory).Where(b=>b.Item==1101 || b.Item==1201 || b.Item==1202)
                .Select(b=>factory.entityPool[b.Entity].pos)).OrderBy(p=>(p-player.position).sqrMagnitude);
            int tries=0,ports=0,clear=0,approaches=0,pairs=0,linked=0,powered=0;
            var ps=factory.powerSystem;
            var nodes=Enumerable.Range(1,ps.nodeCursor-1).Where(i=>ps.nodePool[i].id==i &&
                ps.nodePool[i].networkId>0 && FactoryStock.Generation(factory,ps.nodePool[i].entityId)>0)
                .Select(i=>factory.entityPool[ps.nodePool[i].entityId].pos)
                .OrderBy(pos=>(pos-player.position).sqrMagnitude);
            var pads=new List<Vector3>();
            foreach (var pos in centers.Concat(nodes))
            {
                if (!pads.Any(p=>(pos-p).sqrMagnitude<144)) pads.Add(pos);
                if (pads.Count==36) break;
            }
            foreach (var anchor in pads)
            {
                var grid=new BeltSurfaceGrid(planet,anchor);
                foreach (int radius in new[]{7,10,13,16,19,22,25,28,31})
                for (int k=0;k<8;k++)
                {
                    int x=radius*Math.Sign((int)Math.Round(2*Math.Cos(k*Math.PI/4)));
                    int y=radius*Math.Sign((int)Math.Round(2*Math.Sin(k*Math.PI/4)));
                    if (!grid.Contains(new BeltRouting.Cell(x-12,y-12)) || !grid.Contains(new BeltRouting.Cell(x+12,y+12))) continue;
                    var sink=WorkshopBuilding(grid,LDB.items.Select(2101),null,x,y);
                    if (!SurfaceGround.FacilityFits(planet,sink.desc,sink.lpos,sink.lrot)) continue;
                    foreach (int offset in new[]{4,5})
                    {
                        tries++;
                        var pieces=new List<BuildPreview>{sink};
                        int lane=0;
                        foreach (var delta in new[]{Vector3.right,Vector3.left,Vector3.forward,Vector3.back})
                        {
                            int dx=(int)delta.x*offset,dy=(int)delta.z*offset;
                            var core=WorkshopBuilding(grid,LDB.items.Select(2303),LDB.recipes.Select(97),x+dx,y+dy);
                            var source=WorkshopBuilding(grid,LDB.items.Select(2101),null,x+2*dx,y+2*dy);
                            if (!SurfaceGround.FacilityFits(planet,core.desc,core.lpos,core.lrot) ||
                                !SurfaceGround.FacilityFits(planet,source.desc,source.lpos,source.lrot)) continue;
                            var parts=new List<BuildPreview>{core,source};
                            pairs++;
                            if (!MotorPorts(planet,core,source,new[]{1101,1201,1202},true,parts)) continue;
                            linked++;
                            if (!MotorPorts(planet,core,sink,new[]{1203},false,parts)) continue;
                            pieces.AddRange(parts);
                            lot.Inputs[lane++]=source;
                            if (lane==3) break;
                        }
                        if (lane!=3) continue;
                        ports++;
                        var hardware=pieces.OrderBy(p=>p.desc.isInserter).ToArray();
                        if (!LandingGround.Fits(factory,hardware)) continue;
                        clear++;
                        Vector3 stand; float distance;
                        if (!map.TryApproach(sink.lpos,7,out stand,out distance,p=>
                            hardware.All(h=>(h.lpos-p).sqrMagnitude<=reach*reach && (h.lpos2-p).sqrMagnitude<=reach*reach &&
                                (h.desc.isInserter || SurfaceSupply.OutsideFacility(p,h,.8f))))) continue;
                        approaches++;
                        long watts; int cost;
                        var supply=power.Plan(hardware,sink.lpos,stand,reach,out watts,out cost);
                        var site=new FactoryPowerSite{Production=hardware,Center=sink.lpos,Stand=stand,Reach=reach};
                        if (supply==null || !power.MeetsMargin(site,supply))
                        {
                            // Plan() can cover nominal load without the
                            // operating margin. Quote and pay the wind bank
                            // together with the worker's finite installation.
                            supply=power.PlanGridExpansion(site);
                            if (supply==null || !power.MeetsMargin(site,supply) || !owner.Campaign.CanBuild(supply)) continue;
                        }
                        powered++;
                        var all=supply.Concat(hardware).ToArray();
                        if (!SurfaceSupply.KeepsMiners(factory,all) || !LandingGround.Fits(factory,all)) continue;
                        Debug.Log("DSP Layout Planner site search: motor site tick="+GameMain.gameTick+" parts="+
                            all.Length+" power="+supply.Length+" approaches="+approaches);
                        lot.Output=sink;
                        motorBuild=new AutoBuilder(all,stand,"Motor workshop",known,1)
                            {Phase=owner.Campaign,ExpeditionEquipment=true,RecheckUnpaidLayout=true};
                        return true;
                    }
                }
            }
            Debug.Log("DSP Layout Planner site search: motor rejected tick="+GameMain.gameTick+" layouts="+tries+
                " pairs="+pairs+" linked="+linked+" ports="+ports+" clear="+clear+" approaches="+approaches+" powered="+powered);
            return false;
        }

        private bool MotorAuthority()
        {
            var industry=RemoteIndustry.Current;
            return OpeningMotorKit && industry!=null && industry.Scaling && industry.Campaign!=null &&
                industry.Campaign.Local(factory) && industry.Campaign.Controller!=null &&
                industry.Campaign.Controller.WorkshopStudy() && player==AutomationActor.Current &&
                player.factory==factory && !history.TechUnlocked(1312) && !industry.HasDock(planet);
        }

        private bool BidMotors(FabricationPlan.Work[] work,SurfaceOutlet[] known,long tick)
        {
            if (!OpeningMotorKit || motorBid || !MotorAuthority() || history.currentTech==0 || !history.RecipeUnlocked(97) ||
                !history.ItemUnlocked(2012) || !history.ItemUnlocked(2101) ||
                !LayoutPlanner.Supports(LDB.items.Select(2303),LDB.recipes.Select(97)) ||
                player.mecha.forge.tasks.Count!=0 || !CanStartSurfaceOrder(player)) return false;
            int due=work.Where(w=>w.Item==1203 && w.Recipe!=null && w.Recipe.Id==97).Sum(w=>w.Batches);
            if (due<50 || known.Any(o=>o.ItemId==1203 && o.SelfFed && !o.Finite && o.PerMinute>0)) return false;
            MotorLot existing;
            if (motorOrders.TryGetValue(factory,out existing)) return false;
            if(MuzzleClearance.WaitForGround(factory)) { nextTick=tick+1; return true; }
            motorBid=true;
            int count=Math.Min(500,due);
            var load=new Dictionary<int,int>();
            for (;count>=120;count-=10)
            {
                load[1101]=2*count;load[1201]=load[1202]=count;
                if (StudyCargo.Fits(player,load) && StudyCargo.FreeSlots(player.package)>=9+
                    load.Sum(p=>(Math.Max(0,p.Value-player.package.GetItemCount(p.Key))+LDB.items.Select(p.Key).StackSize-1)/
                        LDB.items.Select(p.Key).StackSize)) break;
            }
            Debug.Log("DSP Layout Planner site search: motor bid tick="+tick+" missing="+due+" quantity="+count+
                " free="+StudyCargo.FreeSlots(player.package)+" speed="+player.mecha.replicateSpeed);
            if (count<120 || count*120.0/player.mecha.replicateSpeed<MotorCycles(count,0)*160+3600) return false;
            var lot=new MotorLot {Owner=player,Quantity=count};
            if (!SurfaceSupply.TrySites(()=>MotorSite(lot,known))) return false;
            foreach (var p in load) motorBuild.bill[p.Key]=p.Value;
            motors=lot;
            motorOrders.Add(factory,lot);
            return true;
        }

        private void AdvanceMotorBuild(long tick)
        {
            try { motorBuild.Tick(); }
            catch (ProductionSiteUnavailable)
            {
                if (motorBuild.HasCommittedConstruction) throw;
                motorBuild.Dispose(); motorBuild=null; motors=null;
                motorOrders.Remove(factory);
                return;
            }
            Status=summary+" / "+motorBuild.Status;
            if (!motorBuild.Complete) return;
            var lot=motors;
            lot.Paid=motorBuild.ConstructionWork;
            if (lot.Paid==null || lot.Paid.Owners==null || lot.Paid.Owners.Length==0)
            {
                motorBuild.Dispose(); motorBuild=null; motors=null;
                motorOrders.Remove(factory);
                return;
            }
            lot.Bins=lot.Inputs.Select(motorBuild.GetBuiltEntity).ToArray();
            lot.Sink=motorBuild.GetBuiltEntity(lot.Output);
            lot.Store=factory.factoryStorage.storagePool[factory.entityPool[lot.Sink].storageId];
            lot.Stamp=lot.Paid.Owners.Select(e=>FactoryStock.Generation(factory,e)).ToArray();
            motorBuild.Dispose(); motorBuild=null;
            bool valid=MotorAuthority() && lot.Bound(factory) && lot.Store.grids.All(g=>g.count==0) &&
                lot.Bins.All(e=>(factory.entityPool[e].pos-player.position).magnitude<=player.mecha.buildArea &&
                    factory.factoryStorage.storagePool[factory.entityPool[e].storageId].grids.All(g=>g.count==0)) &&
                lot.Paid.Owners.All(e=>factory.entityPool[e].powerConId<=0 ||
                    FactorySurvey.NetworkFraction(factory.powerSystem,factory.entityPool[e].powerConId,e)>.95);
            var recipe=LDB.recipes.Select(97);
            for (int i=0;i<3;i++)
                valid &= RemoteIndustry.Spendable(player,recipe.Items[i])>=recipe.ItemCounts[i]*lot.Quantity;
            for (int lane=0;valid && lane<3;lane++)
            for (int part=0;valid && part<3;part++)
            {
                int q=MotorCycles(lot.Quantity,lane)*recipe.ItemCounts[part];
                int id=recipe.Items[part];
                valid=MoveToStorage(lot.Bins[lane],id,q)==q;
            }
            FactoryStock.Changed(factory);
            Debug.Log("DSP Layout Planner site search: motor load tick="+tick+" sink="+lot.Sink+
                " quantity="+lot.Quantity+" detached="+valid);
            if (!valid) { motors=null; motorOrders.Remove(factory); return; }
            lot.Industry=RemoteIndustry.Current;
            lot.Receipt=lot.Industry.ParkLine(factory,lot.Paid,2104,1203,lot.Sink,lot.Quantity);
            lot.Deadline=BootstrapPolicy.RefillDeadline(tick,22.5);
            lot.Poll=tick+60;
        }

        // Never credit pending output to the bag. While the three rows run,
        // only independent, repriced chemistry and electronics may advance.
        private bool WaitForMotors(long tick,ref FabricationPlan.Work[] work)
        {
            MotorLot resumed;
            if (motors==null && OpeningMotorKit && motorOrders.TryGetValue(factory,out resumed) &&
                resumed.WaitingForKit && resumed.Owner==player)
            {
                motors=resumed;
                motorBid=true;
                motors.WaitingForKit=false;
                motors.Deadline=BootstrapPolicy.RefillDeadline(tick,22.5);
            }
            var lot=motors;
            if (lot==null) return false;
            if (tick>=lot.Poll)
            {
                lot.Poll=tick+60;
                int held=lot.Store.GetItemCount(1203);
                bool intact=MotorAuthority() && lot.Bound(factory) && held>=lot.Previous && held<=lot.Quantity;
                if (held>lot.Previous) lot.Deadline=BootstrapPolicy.RefillDeadline(tick,22.5);
                lot.Previous=held;
                if (intact && lot.Receipt!=null) lot.Receipt.Collected=held;
                if (!intact || held<lot.Quantity && tick>=lot.Deadline)
                {
                    Debug.Log("DSP Layout Planner site search: motor hold tick="+tick+" held="+held+" intact="+intact);
                    ReleaseMotors();
                    return false;
                }
            }
            if (lot.Previous==lot.Quantity && StudyCargo.ParcelRoom(player,LDB.items.Select(1203))>=lot.Quantity)
            {
                var at=factory.entityPool[lot.Sink].pos;
                if ((at-player.position).sqrMagnitude>64)
                {
                    SurfaceWalkMap.Path path;
                    if (!PollCargoPath(at,5,tick,out path)) return true;
                    if (path!=null)
                    {
                        walk=new SurfaceWalk(player,path,at,5,8);
                        walkingToBox=lot.Sink;
                        return true;
                    }
                }
                else if (MotorAuthority() && lot.Bound(factory) && lot.Store.GetItemCount(1203)==lot.Quantity)
                {
                    int moved=MallStock.Transfer(lot.Store,player.package,1203,lot.Quantity);
                    FactoryStock.Collected(factory,lot.Store,1203,moved);
                    Debug.Log("DSP Layout Planner site search: motor pickup tick="+tick+" sink="+lot.Sink+" paid="+moved);
                }
                ReleaseMotors();
                return true;
            }
            work=work.Where(w=>w.Recipe!=null && (w.Recipe.Id==24 || w.Recipe.Id==31)).ToArray();
            if (work.Length>0) return false;
            if (lot.Previous==lot.Quantity)
            {
                ReleaseMotors();
                return false;
            }
            nextTick=lot.Poll;
            Status=summary+" \u00b7 \ubaa8\ud130 \uc0dd\uc0b0 "+lot.Previous+"/"+lot.Quantity;
            return true;
        }

        // A small, prepaid run can bootstrap a ship before a continuous
        // import belt exists. Chemical plants still plan their own sources.
        private bool PrepayEquipment(int item)
        {
            return item==1107 && ExpeditionEquipment && RemoteIndustry.Current!=null;
        }

        internal static bool HasReusableWorkshop(Player owner,int item)
        {
            Workshop stored;
            return workshops.GetOrCreateValue(owner.factory).TryGetValue(item,out stored) && stored.Reusable(owner);
        }

        // Charge only the starter gear we cannot collect. Keep its ingredients
        // separate from the shipment and from the parent construction bill.
        private bool ReserveWorkshopPart(int product,int units,Dictionary<int,int> reserved)
        {
            if(!history.ItemUnlocked(product)) return false;
            long missing=units-Math.Max(0L,SpareEquipment(product,reserved));
            if(missing<=0) return true;
            var starter=LDB.items.Select(product).maincraft;
            if(starter==null || !starter.Handcraft || starter.Results.Length!=1 ||
                starter.Results[0]!=product || starter.ResultCounts[0]<=0 || !history.RecipeUnlocked(starter.ID)) return false;
            int batches=checked((int)(1+(missing-1)/starter.ResultCounts[0]));
            for(int i=0;i<starter.Items.Length;i++)
            {
                int item=starter.Items[i],held,need=checked(batches*starter.ItemCounts[i]);
                long heldBack=Scoped && !reserved.ContainsKey(item) ? FactoryStock.InstallationNeeds(factory).Due(item) : 0;
                if(SpareEquipment(item,reserved)-heldBack<need) return false;
                reserved.TryGetValue(item,out held);
                reserved[item]=checked(held+need);
            }
            return true;
        }

        // A carried lot is useful for construction jobs with several inputs. Keep the
        // bootstrap assembler and high-volume components on their regular supply path.
        private static bool OffworldIngot(int product)
        {
            return product==1105 || product==1106;
        }

        private static bool MixedPart(int product)
        {
            return OffworldIngot(product) || product==1107 || product==1125 || product==1203 || product==1204 || product==1205 ||
                product==1206 || product==1302 || product==1303 || product==2013;
        }

        private static int WorkshopMachine(RecipeProto make)
        {
            if (make.Type==ERecipeType.Assemble) return 2303;
            if (make.Type==ERecipeType.Smelt && make.Results.Length==1 &&
                (make.Results[0]==1107 || OffworldIngot(make.Results[0]))) return 2302;
            return 0;
        }

        private static bool MixedEquipment(int product, int inputs)
        {
            if (inputs < 2 || product == 2303) return false;
            if (MixedPart(product)) return true;
            if (inputs < 3) return false;
            var item = LDB.items.Select(product);
            var desc = item == null ? null : item.prefabDesc;
            return desc != null && (desc.isAssembler || desc.isLab || desc.isStation ||
                desc.isPowerGen || SurfaceSupply.IsMiner(item) || SurfaceSupply.IsWaterPump(item) ||
                SurfaceSupply.IsOilExtractor(item));
        }

        // A collider and the science lot can both need the same ingot. The material
        // already promised to the lab chain is unavailable for new construction.
        private bool ReplenishPackedMetal(RecipeProto equipment,int batches,SurfaceOutlet[] known,
            Dictionary<int,int> requirements)
        {
            if(packedBacklog==null || !LocalStudyLot) return false;
            for(int i=0;i<equipment.Items.Length;i++)
            {
                int id=equipment.Items[i];
                long future;
                if(!OffworldIngot(id) || batches==0 && !packedInputs.Contains(id) || !packedBacklog.TryGetValue(id,out future) || future<=0 ||
                    deferredFactoryStock.Contains(id) || fabricationPath!=null && fabricationPath.Contains(id)) continue;
                int current;
                requirements.TryGetValue(id,out current);
                long stock=StudyStock(id);
                long shortfall=Math.Max(future,current)+(long)equipment.ItemCounts[i]*batches-stock;
                if(shortfall<=0) continue;
                var recipe=LDB.items.Select(id).maincraft;
                var melt=recipe==null ? null : ReadFabricationRecipes(id).FirstOrDefault(r=>r.Id==recipe.ID);
                if(melt==null || melt.Output<=0 || melt.Inputs.Length!=1) continue;
                int units=(int)Math.Min(ResearchSupply.DeliveryBatch,shortfall);
                var job=new FabricationPlan.Work { Item=id,Recipe=melt,Units=units,Batches=1+(units-1)/melt.Output };
                if(TryFundMixedEquipment(new[]{job},known,requirements)) return true;
            }
            return false;
        }

        // A packed exporter kit needs a few motors per step. Repeating a
        // full workshop round trip for each pair can immobilize the courier.
        // The ordinary forge still requires unlocked recipes, materials, room
        // and its per-order craft limit. Finished stock is collected first.
        private bool ExpeditionPart(FabricationPlan.Work step)
        {
            return ExpeditionEquipment && (step.Item==1203 || step.Item==1204 || step.Item==1205) &&
                step.Recipe!=null && step.Recipe.Handcraft && RemoteIndustry.Current!=null && history.TechUnlocked(1605);
        }

        private bool TryFundMixedEquipment(FabricationPlan.Work[] work, SurfaceOutlet[] known,
            Dictionary<int,int> requirements)
        {
            if(!AutomationActor.IsCompanion || buildingFirstMine || miningOnly ||
                expansionBudget!=null || relayDestination!=null || expeditionReserve>0 || !history.ItemUnlocked(2101) ||
               !history.ItemUnlocked(2011) || !history.ItemUnlocked(2001)) return false;
            foreach(var step in work)
            {
                // Accept small suborders only when every input and the starter kit can be paid for.
                // A continuous line still wins for recurring bulk orders.
                var job = step;
                if (ExpeditionPart(step) || benchInstallation && step.Recipe!=null && step.Recipe.Handcraft) continue;
                bool partOrder=MixedPart(job.Item);
                // Temporary ingot lots share the paid workshop machinery. Leave
                // uninterrupted production and the first planet's mines alone.
                bool smelt=OffworldIngot(job.Item);
                if(smelt && (!history.TechUnlocked(1605) ||
                   !(LocalStudyLot || ExpeditionEquipment || StudyTransfers!=null || fabricationPath!=null))) continue;
                if (fabricationPath!=null && ((!partOrder || job.Item!=1107 && !history.TechUnlocked(1605)) ||
                    fabricationPath.Contains(job.Item))) continue;
                if(CommissioningPower && job.Item==ThermalFuelBudget.Plant) continue;
                // A finite stream reserved for a research lot is not spare equipment stock.
                // Re-price that pickup using the paid components before expanding all its suppliers.
                if (job.Recipe == null && partOrder && history.TechUnlocked(1605) &&
                    (LocalStudyLot || ExpeditionEquipment || StudyTransfers != null) &&
                    !deferredFactoryStock.Contains(job.Item) && job.Item!=productId && job.Item!=stockItem)
                {
                    int stock = (int)Math.Min(job.Units, MallStock.CollectableCount(factory,job.Item));
                    if (stock >= job.Units || known.Any(o => o.ItemId == job.Item && FactoryStock.Available(factory,o) &&
                        FactoryStock.PickupLoad(factory,o.EntityId)==0 &&
                        (o.SelfFed && !o.Finite && o.PerMinute>0 || o.Stored(factory)>=job.Units))) continue;
                    if (stock > 0 && FetchStudyStock(GameMain.gameTick,job.Item,
                        player.package.GetItemCount(job.Item) + stock,0,false)) return true;
                    // A partial lot can be larger than the remaining bag space.
                    // Leave it to the ordinary parcel pickup before repricing.
                    if(stock>0 && RemoteProject.BuyingKit!=null) continue;
                    var main = LDB.items.Select(job.Item).maincraft;
                    var quote = main==null ? null : ReadFabricationRecipes(job.Item).FirstOrDefault(r=>r.Id==main.ID);
                    if(quote==null || quote.Output<=0) continue;
                    job = new FabricationPlan.Work { Item=job.Item, Units=job.Units-stock, Recipe=quote,
                        Batches=1+(job.Units-stock-1)/quote.Output };
                }
                if(job.Recipe==null || job.Recipe.Output<=0 || deferredFactoryStock.Contains(job.Item) ||
                    (!partOrder && !requirements.ContainsKey(job.Item)) ||
                    job.Item==productId || job.Item==stockItem ||
                    !(smelt && job.Recipe.Inputs.Length==1 || MixedEquipment(job.Item,job.Recipe.Inputs.Length)))
                    continue;
                if(KitAlternative(job.Item)) continue;
                var make=LDB.recipes.Select(job.Recipe.Id);
                int machine=WorkshopMachine(make);
                if(machine==0 || make.Results.Length!=1 || !history.RecipeUnlocked(make.ID))
                    continue;
                Workshop existing;
                bool reuse=workshops.GetOrCreateValue(factory).TryGetValue(job.Item,out existing) &&
                    existing.Recipe==make.ID && existing.Reusable(player);
                // A single reusable miner on an individual ore trip cannot pay
                // for a dedicated mixed line. A colony can reuse it for expansion.
                if(!reuse && ExpeditionEquipment && RemoteIndustry.Current==null && job.Batches==1 && make.Handcraft) continue;
                var held=new Dictionary<int,int>(requirements);
                if(!reuse && (!MallStock.NeedsDepot(factory,job.Item) ||
                    !LayoutPlanner.Supports(LDB.items.Select(machine),make) ||
                    !ReserveWorkshopPart(machine,1,held) || !ReserveWorkshopPart(2101,2,held))) continue;
                // The belt and depot pay for one batch. Rebuild the outstanding
                // bill after each real receipt, including any player contribution.
                int count=Math.Min(job.Batches,BulkExpedition ? 40 : Math.Max(1,ResearchSupply.DeliveryBatch/job.Recipe.Output));
                if (job.Item==1107 && ExpeditionEquipment && RemoteIndustry.Current!=null &&
                    RemoteIndustry.Current.ScalingSupply) count=Math.Min(count,5);
                if(!smelt && ReplenishPackedMetal(make,count,known,requirements)) return true;
                for(int i=0;i<make.Items.Length;i++)
                    count=(int)Math.Min(count,SpareEquipment(make.Items[i],held)/make.ItemCounts[i]);
                if(count<1 || BulkExpedition && count<=2 && job.Batches>count) continue;
                var loads=new Dictionary<int,int>();
                for(int i=0;i<make.Items.Length;i++)
                {
                    int part=make.Items[i], reserved;
                    held.TryGetValue(part,out reserved);
                    loads[part]=checked(count*make.ItemCounts[i]+reserved);
                }
                if(!StudyCargo.CanCollectInputs(player,loads)) continue;
                var request=loads.FirstOrDefault(p=>p.Value>RemoteIndustry.Spendable(player,p.Key));
                if(request.Value>0)
                {
                    if(!FetchStudyStock(GameMain.gameTick,request.Key,request.Value,0,false)) continue;
                    Status=summary+"\n"+LayoutPlanner.ItemName(job.Item)+(smelt?" 제련용 ":" 스시벨트용 ")+
                        LayoutPlanner.ItemName(request.Key)+" 창고 수거 중";
                    return true;
                }
                var lot=new FabricationPlan.Work{Item=job.Item,Recipe=job.Recipe,Batches=count,
                    Units=checked(count*job.Recipe.Output)};
                if(TryReloadWorkshop(lot)) return true;
                if(reuse) continue;
                try
                {
                    var path=fabricationPath==null ? new HashSet<int>() : new HashSet<int>(fabricationPath);
                    path.Add(job.Item);
                    fabrication=ProductionChain.EquipmentBatch(make,job.Item,known,lot.Units,path);
                    if(RemoteProject.BuyingKit!=null) RemoteProject.BuyingKit.OrderedPart(job.Item);
                    optionalFabricationItem=job.Item;
                    optionalFabricationRate=1;
                    Status=summary+"\n"+LayoutPlanner.ItemName(job.Item)+(smelt?" 입고된 광석으로 자동 제련 준비":" 보유 자재로 스시벨트 생산 준비");
                    return true;
                }
                catch(ProductionSiteUnavailable) { deferredFactoryStock.Add(job.Item); }
            }
            return false;
        }

        private static bool KitAlternative(int product)
        {
            var buyer=RemoteProject.BuyingKit;
            return buyer!=null && (buyer.ChangeRoute(product) ||
                OffworldIngot(product) && buyer.ChangeRoute(product==1105 ? 1003 : 1004));
        }

        private sealed class Workshop
        {
            internal Player Owner;
            internal int Recipe, Product;
            internal double Rate;
            internal StorageComponent Output;
            internal Dictionary<int,StorageComponent> Inputs;
            internal EntityData[] Parts;

            internal bool Reusable(Player actor)
            {
                return OwnedLine(actor) && (RemoteProject.BuyingKit==null ||
                    !SurfaceWalk.UnreachableDepot(actor.factory,Output.entityId) &&
                    !PickupParked(actor.factory,actor,Output.entityId,GameMain.gameTick));
            }

            internal bool OwnedLine(Player actor)
            {
                return Intact(actor) && Parts.All(p=>FactoryStock.Generation(actor.factory,p.id)>0);
            }

            internal bool Intact(Player actor)
            {
                if (actor==null || actor!=Owner || actor.factory==null || actor.factory.factoryStorage==null ||
                    actor.factory.factoryStorage.storagePool==null) return false;
                var f=actor.factory;
                if(f.entityPool==null || f.factorySystem==null || f.factorySystem.assemblerPool==null) return false;
                foreach (var part in Parts)
                {
                    if (part.id<=0 || part.id>=f.entityCursor) return false;
                    var live=f.entityPool[part.id];
                    if (live.id!=part.id || live.protoId!=part.protoId || (live.pos-part.pos).sqrMagnitude>0.05f ||
                        live.storageId!=part.storageId || live.assemblerId!=part.assemblerId ||
                        live.beltId!=part.beltId || live.inserterId!=part.inserterId) return false;
                    if (live.assemblerId>0 && f.factorySystem.assemblerPool[live.assemblerId].recipeId!=Recipe) return false;
                }
                return Inputs.Values.Concat(new[]{Output}).All(b=>b!=null && b.id>0 && b.id<f.factoryStorage.storageCursor &&
                    f.factoryStorage.storagePool[b.id]==b && b.entityId>0 && f.entityPool[b.entityId].storageId==b.id);
            }
        }

        private sealed class WorkshopOrder
        {
            internal Workshop Line;
            internal bool Bypass,Approached;
            internal long NextPickup;
            internal Dictionary<int,int> Remaining;
            internal int Goal;
            internal List<SurfaceSupply.StockFeeder> Mix;
        }

        // Weighted fair ordering keeps every prefix close to the recipe
        // ratio. A single waiting unit in a paid chest prevents one material
        // from filling the input track ahead of all other ingredients.
        private long mixDeadline;

        // A study delivery can interrupt the long mixed bill for a collider.
        // Only that job may resume an expired parcel on a verified empty chest.
        internal static bool MixedOrderExpired(long deadline,long now,bool gravity,bool waiting)
        {
            return deadline!=0 && now>=deadline && (!gravity || waiting);
        }
        private bool FeedMixedOrder(List<SurfaceSupply.StockFeeder> loads, StorageComponent existing=null)
        {
            var next=loads.Where(s=>s.Outstanding>0)
                .OrderBy(s=>(s.Delivered+0.5)/s.Count).FirstOrDefault();
            if(next==null) { mixDeadline=0; return true; }
            int entity=existing==null ? GetBuilt(next.Storage) : existing.entityId;
            var box=existing ?? factory.factoryStorage.storagePool[factory.entityPool[entity].storageId];
            var position=factory.entityPool[entity].pos;
            float reach=player.mecha.buildArea;
            if((position-player.position).sqrMagnitude>reach*reach)
            {
                walk=SurfaceWalk.BeginApproach(player,position,Math.Min(4f,reach/2),Math.Min(8f,reach));
                return false;
            }
            long now=GameMain.gameTick;
            bool waitingUnit=box.grids.Any(s=>s.count>0);
            if(MixedOrderExpired(mixDeadline,now,Scoped && history.currentTech==DysonForecast.StressTech,waitingUnit))
                throw new ProductionSiteUnavailable("스시벨트의 투입 분류기와 전력을 다시 확인합니다.");
            if(waitingUnit)
            {
                if(mixDeadline==0) mixDeadline=now+1800;
                return false;
            }
            if (next.Item==1116 && RemoteIndustry.Spendable(player,next.Item)==0 &&
                AutomationActor.IsCompanion && player==AutomationActor.Current && RemoteIndustry.Current!=null &&
                RemoteIndustry.Current.ScalingSupply && RemoteIndustry.Current.Campaign.Local(factory))
            {
                // Reprice the unpaid remainder, never discard a partially fed
                // workshop or reset its weighted delivery cursor.
                int remaining=loads.Where(s=>s.Item==1116).Sum(s=>s.Outstanding);
                if (FetchStudyStock(now,1116,remaining,0,false) || KitStock(now,1116,remaining))
                {
                    mixDeadline=0;
                    return false;
                }
                if (existing==null && stockFeeders==loads)
                {
                    SetConstructionBill(new BuildPreview[0]);
                    suppliesReady=false;
                    pickupProgress.Reset();
                    mixDeadline=0;
                    Status=summary+" · 황산 추가 입고 "+remaining;
                    return false;
                }
            }
            if(RemoteIndustry.Spendable(player,next.Item)==0 || MoveToStorage(entity,next.Item,1)!=1)
                throw new ProductionSiteUnavailable(LayoutPlanner.ItemName(next.Item)+" 스시벨트 보충 재료를 확인합니다.");
            next.Delivered++;
            if(existing==null) ReducePackedBacklog(next.Item,1);
            mixDeadline=now+1800;
            Status=summary+"\n스시벨트 정량 투입 · "+LayoutPlanner.ItemName(next.Item)+" "+next.Delivered+"/"+next.Count;
            return false;
        }

        private static readonly ConditionalWeakTable<PlanetFactory,Dictionary<int,Workshop>> workshops=
            new ConditionalWeakTable<PlanetFactory,Dictionary<int,Workshop>>();
        internal bool EquipmentReceipt;
        private bool commissioningEquipment;
        private long nextInletCheck;

        // A filter can change after the first product has already left the line.
        // Check the live endpoints before spending a second arm on the same port.
        // The filter is the player's. An intact, already-paid mixed workshop
        // may keep it and use the normal alternate-inlet or jam recovery path.
        // Never extend this exception to moved arms, edits of the recipe,
        // outputs or connection changes. VerifyLinks still checks both slots.
        private bool PaidMixedArm(int id, BuildPreview p)
        {
            if (id<=0 || id>=factory.entityCursor || factory.entityPool[id].id!=id ||
                factory.entityPool[id].protoId!=p.item.ID || !EquipmentReceipt ||
                !AutomationActor.IsCompanion || recipe==null || stockFeeders==null || stockFeeders.Count<2 || p.filterId!=0 || !p.desc.isInserter ||
                p.input==null || p.output==null || stockFeeders[0].Storage==null ||
                stockFeeders.Any(load=>load.Storage!=stockFeeders[0].Storage) ||
                !(p.input==stockFeeders[0].Storage && p.output.desc.isBelt ||
                  p.input.desc.isBelt && p.output.recipeId==recipe.ID)) return false;
            int from,to;
            if (!built.TryGetValue(p.input,out from) || !built.TryGetValue(p.output,out to)) return false;
            var entity=factory.entityPool[id];
            int index=entity.inserterId;
            var system=factory.factorySystem;
            if (index<=0 || system==null || index>=system.inserterCursor ||
                (entity.pos-p.lpos).sqrMagnitude>=.04f || UnityEngine.Quaternion.Angle(entity.rot,p.lrot)>=3f) return false;
            var arm=system.inserterPool[index];
            return arm.id==index && arm.entityId==id && arm.pickTarget==from && arm.insertTarget==to &&
                !arm.bidirectional && arm.filter>0;
        }

        private bool ExtendWorkshopInlet()
        {
            if (!AutomationActor.IsCompanion || recipe==null || !EquipmentReceipt ||
                stockFeeders==null || stockFeeders.Count<2 || GameMain.gameTick<nextInletCheck) return false;
            nextInletCheck=GameMain.gameTick+60;
            foreach (var pair in built)
            {
                var part=pair.Key;
                if (!part.desc.isInserter || part.output==null || part.output.recipeId!=recipe.ID ||
                    part.input==null || !part.input.desc.isBelt) continue;
                if(pair.Value<=0 || pair.Value>=factory.entityCursor || factory.entityPool[pair.Value].id!=pair.Value) continue;
                int id=factory.entityPool[pair.Value].inserterId;
                if (id<=0 || id>=factory.factorySystem.inserterCursor) continue;
                var arm=factory.factorySystem.inserterPool[id];
                int tile,machine;
                if (arm.id!=id || arm.entityId!=pair.Value || arm.filter==0 || arm.filter==part.filterId ||
                    !built.TryGetValue(part.input,out tile) || !built.TryGetValue(part.output,out machine) ||
                    arm.pickTarget!=tile || arm.insertTarget!=machine || arm.bidirectional ||
                    player.package.GetItemCount(part.item.ID)<1) continue;
                if (!SorterPlacement.Bound(factory,tile,part.input) || !SorterPlacement.Bound(factory,machine,part.output) ||
                    built.Any(kv=>kv.Value!=pair.Value && kv.Key.desc.isInserter &&
                        (WorkingInlet(factory,kv.Value,tile,machine,part.filterId) ||
                         SuccessorInlet(part,kv.Key,kv.Value,tile,machine)))) continue;
                var alternate=SorterRepair.SecondInlet(factory,part,built);
                var bypass=alternate!=null ? new[]{alternate} : ExtendMixedTail(part,tile,machine);
                if (bypass==null) continue;
                pendingClearance=bypass;
                steps=steps.Concat(Schedule(pendingClearance)).ToArray();
                SetConstructionBill(pendingClearance);
                suppliesReady=false;
                mixDeadline=equipmentDeadline=0;
                firstReceipt=null;
                Status=summary+"\n"+LayoutPlanner.ItemName(stockItem)+" 투입 필터 변경 감지 · 새 분류기로 우회 연결";
                return true;
            }
            return false;
        }

        private bool SuccessorInlet(BuildPreview original,BuildPreview inlet,int owner,int tile,int machine)
        {
            int next;
            var belt=inlet.input;
            return belt!=null && belt.desc!=null && belt.desc.isBelt && belt.input==original.input &&
                inlet.output==original.output && built.TryGetValue(belt,out next) && next!=tile &&
                SorterPlacement.Bound(factory,next,belt) && WorkshopLink(tile,next) &&
                WorkingInlet(factory,owner,next,machine,original.filterId);
        }

        // Both the connection table and the cargo path must still carry this feed.
        private bool WorkshopLink(int from,int to)
        {
            var traffic=factory.cargoTraffic;
            int source=factory.entityPool[from].beltId, target=factory.entityPool[to].beltId;
            var b=traffic.beltPool[target];
            if (b.mainInputId!=source || !ConstructionRecovery.BeltConnected(traffic,source,target) ||
                (b.leftInputId!=0?1:0)+(b.rightInputId!=0?1:0)+(b.backInputId!=0?1:0)!=1 ||
                factory.entityConnPool==null || Math.Max(from,to)>=factory.entityConnPool.Length/16) return false;
            bool sends; int other,slot;
            factory.ReadObjectConn(from,0,out sends,out other,out slot);
            if (!sends || other!=to || slot<1 || slot>3) return false;
            factory.ReadObjectConn(to,slot,out sends,out other,out slot);
            return !sends && other==from && slot==0;
        }

        // The old pickup may already be holding cargo. Extend downstream by one
        // paid tile without redirecting any part of the commissioned line.
        private BuildPreview[] ExtendMixedTail(BuildPreview part,int tile,int machine)
        {
            var tail=part.input;
            if (part.filterId!=0 || stockFeeders[0].Storage==null ||
                stockFeeders.Any(feed=>feed.Storage!=stockFeeders[0].Storage) ||
                !GameMain.history.ItemUnlocked(tail.item.ID) || !GameMain.history.ItemUnlocked(part.item.ID) ||
                player.package.GetItemCount(tail.item.ID)<1 || tail.output!=null || tail.outputObjId!=0) return null;
            var prior=built.Where(kv=>kv.Key.desc.isBelt && kv.Key.output==tail).Take(2).ToArray();
            if (prior.Length!=1 || !SorterPlacement.Bound(factory,prior[0].Value,prior[0].Key) ||
                !WorkshopLink(prior[0].Value,tile) || factory.entityConnPool[tile*16]!=0 ||
                machine>=factory.entityConnPool.Length/16) return null;
            var traffic=factory.cargoTraffic;
            var b=traffic.beltPool[factory.entityPool[tile].beltId];
            var path=traffic.GetCargoPath(b.segPathId);
            if (b.outputId!=0 || path.closed || path.outputPath!=null || b.segIndex+b.segLength!=path.pathLength)
                return null;
            var world=factory.planet;
            var grid=new BeltSurfaceGrid(world,tail.lpos,tail.lpos-prior[0].Key.lpos);
            var cell=new BeltRouting.Cell(1,0);
            Vector3 ground;
            if (!grid.Contains(cell) || !SurfaceGround.TryDry(world,grid.World(cell),out ground)) return null;
            var extension=SurfaceSupply.MakeBelt(tail.item,null,new[]{cell},grid)[0];
            extension.input=tail;
            extension.inputFromSlot=0;
            extension.inputToSlot=1;
            var host=factory.entityPool[machine];
            var sockets=part.output.desc.slotPoses;
            for (int slot=0;sockets!=null && slot<sockets.Length && slot<16;slot++)
            {
                if (factory.entityConnPool[machine*16+slot]!=0) continue;
                var end=host.pos+host.rot*sockets[slot].position;
                int span;
                if (!BoxFeedPort.TryBeltSpan(world,host.pos,extension.lpos,end,out span)) continue;
                var rotation=Quaternion.LookRotation(end-extension.lpos,extension.lpos.normalized);
                var arm=new BuildPreview {item=part.item,desc=part.desc,filterId=0,
                    input=extension,inputFromSlot=-1,inputToSlot=1,output=part.output,outputFromSlot=0,outputToSlot=slot,
                    lpos=extension.lpos,lpos2=end,lrot=rotation,lrot2=rotation,condition=EBuildCondition.Ok};
                arm.SetOneParameter(span);
                if (!SorterPlacement.CanPickAtEnd(arm)) continue;
                arm.outputObjId=machine;
                var proposal=new[]{extension,arm};
                if (SurfaceSupply.KeepsMiners(factory,proposal) && LandingGround.Fits(factory,proposal)) return proposal;
            }
            return null;
        }

        private static bool WorkingInlet(PlanetFactory f,int entity,int tile,int machine,int filter)
        {
            if(entity<=0 || entity>=f.entityCursor || f.entityPool[entity].id!=entity) return false;
            int id=f.entityPool[entity].inserterId;
            if(id<=0 || id>=f.factorySystem.inserterCursor) return false;
            var arm=f.factorySystem.inserterPool[id];
            return arm.id==id && arm.entityId==entity && !arm.bidirectional &&
                arm.pickTarget==tile && arm.insertTarget==machine && (arm.filter==0 || arm.filter==filter);
        }

        // All construction is paid and the last drone has returned. A blocked
        // feeder must not cancel the enclosing order or submit a second copy.
        internal bool PreserveBlockedWorkshop(int product)
        {
            if(!commissioningEquipment || !EquipmentReceipt || !AutomationActor.IsCompanion ||
                recipe==null || !recipe.Handcraft || stockItem!=product || stockFeeders==null ||
                waiting.Count!=0 || savedWork!=null && !savedWork.ByCompanion) return false;
            workshops.GetOrCreateValue(factory).Remove(product);
            if(savedWork!=null && (Scoped || Phase==null && AtHome(factory))) FactoryStock.RecordOwned(factory,savedWork,MatrixProduction);
            if(RemoteIndustry.Current!=null && savedWork!=null)
                RemoteIndustry.Current.Workshops.Record(factory,savedWork);
            ConstructionRecovery.Finished(game,savedWork);
            FactoryStock.Changed(factory);
            return true;
        }
        private WorkshopOrder workshopOrder,firstReceipt;
        private int lastEquipmentReceipt;
        private long equipmentDeadline;

        // Checking just the first unit permits the next bill to take back
        // bars from a still-running inlet, stranding the final recipe cycle.
        private bool AwaitEquipment(StorageComponent box,int product,long goal,double rate,long tick)
        {
            int count=box.GetItemCount(product);
            if (count>=goal) return true;
            if (equipmentDeadline==0 || count>lastEquipmentReceipt)
                equipmentDeadline=BootstrapPolicy.RefillDeadline(tick,rate);
            lastEquipmentReceipt=count;
            if (tick>=equipmentDeadline)
            {
                workshops.GetOrCreateValue(factory).Remove(product);
                throw new ProductionSiteUnavailable(LayoutPlanner.ItemName(product)+" 주문분 입고가 멈춰 공급망을 다시 확인합니다.");
            }
            Status=summary+"\n"+LayoutPlanner.ItemName(product)+" 주문분 입고 "+count+"/"+goal;
            return false;
        }

        private bool ConfirmEquipmentReceipt(StorageComponent box,long tick)
        {
            if(firstReceipt==null)
            {
                bool stocked=stockFeeders!=null && stockFeeders.Count==recipe.Items.Length &&
                    recipe.Items.All(item=>stockFeeders.Count(f=>f.Item==item && f.Upstream==null && !f.Refill)==1);
                var line=new Workshop {
                    Owner=player, Product=stockItem, Recipe=recipe.ID, Rate=stockRate, Output=box,
                    Parts=built.Values.Select(id=>factory.entityPool[id]).ToArray(),
                    Inputs=!stocked ? new Dictionary<int,StorageComponent>() : stockFeeders.ToDictionary(f=>f.Item,
                        f=>factory.factoryStorage.storagePool[factory.entityPool[GetBuilt(f.Storage)].storageId])
                };
                firstReceipt=new WorkshopOrder { Line=line,Goal=checked((int)plannedQuantity) };
            }
            if(!FinishReceipt(firstReceipt,tick)) return false;
            if(!firstReceipt.Bypass && firstReceipt.Line.Inputs.Count>0)
                workshops.GetOrCreateValue(factory)[stockItem]=firstReceipt.Line;
            return true;
        }

        private bool TryReloadWorkshop(FabricationPlan.Work next)
        {
            Workshop line;
            if (KitAlternative(next.Item) || !workshops.GetOrCreateValue(factory).TryGetValue(next.Item,out line) || line.Recipe!=next.Recipe.Id ||
                !line.Reusable(player) || (RemoteProject.BuyingKit!=null || !OffworldIngot(next.Item)) &&
                line.Output.GetItemCount(next.Item)!=0 ||
                ReactorFuel.Room(line.Output,LDB.items.Select(next.Item))<next.Batches*next.Recipe.Output) return false;
            var loads=new Dictionary<int,int>();
            for (int k=0;k<next.Recipe.Inputs.Length;k++)
            {
                int item=next.Recipe.Inputs[k], count=checked(next.Batches*next.Recipe.Counts[k]);
                StorageComponent box;
                if (!line.Inputs.TryGetValue(item,out box) || box.GetItemCount(item)!=0 ||
                    RemoteIndustry.Spendable(player,item)<count || ReactorFuel.Room(box,LDB.items.Select(item))<count) return false;
                loads.Add(item,count);
            }
            if(RemoteProject.BuyingKit!=null) RemoteProject.BuyingKit.OrderedPart(next.Item);
            workshopOrder=new WorkshopOrder { Line=line, Remaining=loads, Goal=checked(line.Output.GetItemCount(next.Item)+next.Batches*next.Recipe.Output) };
            if(loads.Count>1 && line.Inputs.Values.Distinct().Count()==1)
                workshopOrder.Mix=next.Recipe.Inputs.Select(id=>new SurfaceSupply.StockFeeder{Item=id,Count=loads[id]}).ToList();
            equipmentDeadline=lastEquipmentReceipt=0;
            return true;
        }

        // Reloaded lots are optional. Retire the broken route, keep the paid
        // equipment and inventory, then quote the outstanding bill again.
        private void RunWorkshop(long tick)
        {
            var line=workshopOrder.Line;
            try { AdvanceWorkshop(tick); }
            catch(ProductionSiteUnavailable failure)
            {
                if(!AutomationActor.IsCompanion) throw;
                workshops.GetOrCreateValue(factory).Remove(line.Product);
                deferredFactoryStock.Add(line.Product);
                workshopOrder=null;
                mixDeadline=equipmentDeadline=lastEquipmentReceipt=0;
                FactoryStock.Changed(factory);
                Status=summary+"\n"+failure.Message+" · 기존 설비 보존, 다른 공급 경로로 우회";
            }
        }

        // Only withdraw finished products from this order's own intact machines.
        // A changed sorter stays untouched. Both endpoints must be in reach.
        private bool RescueOutput(WorkshopOrder receipt,int remaining,long tick)
        {
            if(remaining<=0 || !AutomationActor.IsCompanion) return false;
            var line=receipt.Line;
            if(!line.Intact(player)) return false;
            var item=LDB.items.Select(line.Product);
            var target=factory.entityPool[line.Output.entityId].pos;
            float reach=player.mecha.buildArea;
            foreach(var part in line.Parts)
            {
                if(part.assemblerId<=0) continue;
                var machine=factory.factorySystem.assemblerPool[part.assemblerId];
                if(machine.entityId!=part.id || machine.produced==null || machine.produced.Length!=1 ||
                    machine.produced[0]<=0 || machine.recipeExecuteData.products[0]!=line.Product) continue;
                if((player.position-part.pos).sqrMagnitude>reach*reach ||
                   (player.position-target).sqrMagnitude>reach*reach)
                {
                    var mid=(target+part.pos)*0.5f;
                    float spare=reach-(target-mid).magnitude;
                    if(spare<3 || receipt.Approached) return false;
                    walk=SurfaceWalk.BeginApproach(player,mid,Math.Min(2f,spare/2),Math.Min(6f,spare));
                    receipt.Bypass=receipt.Approached=true;
                    equipmentDeadline=tick+3600;
                    return true;
                }
                int quota=Math.Min(remaining,Math.Min(machine.produced[0],ReactorFuel.Room(line.Output,item)));
                int moved=0;
                while(moved<quota && ReactorFuel.Room(player.package,item)>=4)
                {
                    int added=SurfaceOutlet.PickFinished(player,factory,part,line.Product,item,quota-moved);
                    if(added==0) break;
                    int paid=MoveToStorage(line.Output.entityId,line.Product,added);
                    moved+=paid;
                    if(paid!=added) break;
                }
                if(moved==0) continue;
                receipt.Bypass=true;
                equipmentDeadline=BootstrapPolicy.RefillDeadline(tick,line.Rate);
                FactoryStock.Changed(factory);
                Status=summary+"\n"+LayoutPlanner.ItemName(line.Product)+" 출고 정체 · 완성품 "+moved+"개 창고로 우회 운반";
                return true;
            }
            return false;
        }

        private void AdvanceWorkshop(long tick)
        {
            var line=workshopOrder.Line;
            if (!line.OwnedLine(player)) throw new ProductionSiteUnavailable("이전에 지은 설비의 연결이 바뀌었습니다.");
            var load=workshopOrder.Remaining.FirstOrDefault(p=>p.Value>0);
            if(workshopOrder.Mix!=null)
            {
                if(!FeedMixedOrder(workshopOrder.Mix,line.Inputs.Values.First())) return;
            }
            else if (load.Value>0)
            {
                var box=line.Inputs[load.Key];
                var pos=factory.entityPool[box.entityId].pos;
                float reach=player.mecha.buildArea;
                if ((player.position-pos).sqrMagnitude>reach*reach)
                    walk=SurfaceWalk.BeginApproach(player,pos,Math.Min(4f,reach/2),Math.Min(8f,reach));
                else
                {
                    int paid=MoveToStorage(box.entityId,load.Key,load.Value);
                    if (paid<=0) throw new ProductionSiteUnavailable("기존 설비의 투입 창고를 확인합니다.");
                    workshopOrder.Remaining[load.Key]-=paid;
                }
                Status=summary+"\n기존 "+LayoutPlanner.ItemName(line.Product)+" 공장에 "+LayoutPlanner.ItemName(load.Key)+" 공급 중";
                return;
            }
            if(!FinishReceipt(workshopOrder,tick)) return;
            FactoryStock.Changed(factory);
            workshopOrder=null;
        }

        // Both paths enter FinishReceipt only after the last inlet payment.
        // Goal includes the opening balance. Replace that box's count in an
        // ore quote, never add it again or make future units transferable.
        internal int PaidKitOutput(int item,out int exclude)
        {
            exclude=0;
            var order=workshopOrder ?? firstReceipt;
            if(disposed || Complete || order==null || order.Line.Product!=item ||
                GameMain.gameTick>=equipmentDeadline || !order.Line.Intact(player)) return 0;
            exclude=order.Line.Output.entityId;
            return order.Goal;
        }

        private bool FinishReceipt(WorkshopOrder receipt,long tick)
        {
            var line=receipt.Line;
            if(RemoteProject.BuyingKit!=null) RemoteProject.BuyingKit.Receiving=this;
            if(equipmentDeadline!=0 && line.Output!=null && line.Intact(player))
            {
                int taken=lastEquipmentReceipt-line.Output.GetItemCount(line.Product);
                if(taken>0)
                {
                    // This lot has already produced the removed units. Finish
                    // the paid run, then let the buyer reprice its actual bag.
                    receipt.Goal=Math.Max(0,receipt.Goal-taken);
                    FactoryStock.Collected(factory,line.Output,line.Product,taken);
                    equipmentDeadline=BootstrapPolicy.RefillDeadline(tick,line.Rate);
                }
            }
            if((receipt.Bypass && tick>=receipt.NextPickup || equipmentDeadline!=0 && tick>=equipmentDeadline) &&
                line.Output.GetItemCount(line.Product)<receipt.Goal)
            {
                receipt.NextPickup=tick+30;
                if(RescueOutput(receipt,receipt.Goal-line.Output.GetItemCount(line.Product),tick)) return false;
            }
            if(!AwaitEquipment(line.Output,line.Product,receipt.Goal,line.Rate,tick)) return false;
            if(RemoteProject.BuyingKit!=null) RemoteProject.BuyingKit.Receiving=null;
            if(receipt.Bypass) workshops.GetOrCreateValue(factory).Remove(line.Product);
            return true;
        }
    }
}
