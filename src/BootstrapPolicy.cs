using System;
using System.Collections.Generic;
using System.Linq;

namespace DspLayoutPlanner
{
    internal static class BootstrapPolicy
    {
        // Electromagnetism, basic logistics, automatic metallurgy and basic assembling.
        internal const int BasicAssembling = 1201;
        // The first thermal unlock pays for the grid needed by the mall.
        // An allocated lab slot alone doesn't mean Blue has started flowing.
        internal static bool OpeningBlue(GameHistoryData history)
        {
            return history.TechUnlocked(1002) && !history.TechUnlocked(1412) &&
                (history.currentTech==0 || history.currentTech==1412);
        }
        internal static readonly int[] Technologies = { 1001, 1601, 1401, BasicAssembling };
        internal const int Magnet = 1102, WindTurbine = 2203, ThermalPlant = 2204;
        internal static readonly int[] StarterProducts = { Magnet, WindTurbine, 1202, 1101, 1301, 1104, 1201, 2001, 2011,
            2302, 2303, 2301, ThermalPlant, 2201, 2901 };

        // The belt recipe commissions a gear assembler on its upstream line as well.
        internal static readonly int[] Workshop = { 2001, ThermalFuelBudget.Coal, WindTurbine, 2011, 1101, 1104, 1201, 1202, 1301, Magnet,
            2302, 2303, 2301, 2101, 2201, 2901 };

        internal static bool OpeningLine(int item)
        {
            switch(item)
            {
                case 1201: case 1202: case 1301: case 2001: case 2011: case 2201:
                case 2101: case WindTurbine: case 2302: case 2303: case 6001: case 2901:
                    return true;
                default: return false;
            }
        }

        // Keep the opening decisions with the home factory. Recheck live ownership on use.
        internal sealed class Opening
        {
            internal bool NeedBelts, WorkshopTried, Paired;
            internal int Iron, Copper;
            internal bool Spread, Redirect, Compact;
            internal long BeltUntil, NextWorkshop, NextBridge;
            internal readonly Dictionary<int,Retry> Failures=new Dictionary<int,Retry>();
            internal readonly Dictionary<int,long> Missing=new Dictionary<int,long>();
            private readonly HashSet<int> told=new HashSet<int>();

            // A compact opening finds its sites within minutes. Long belts
            // cost it more time than they save. They wait until a product
            // was missing for ten minutes and the cubes are late. From then
            // on the whole opening counts as scattered, so that the next
            // products do not wait for the same proof again.
            internal bool Late(PlanetFactory f,int item)
            {
                long since;
                if (!Missing.TryGetValue(item,out since)) { Missing[item]=GameMain.gameTick; return false; }
                if (GameMain.gameTick-since<36000 || !Behind(f)) return false;
                if (told.Add(item))
                    UnityEngine.Debug.Log("DSP Layout Planner site search: opening late item="+item+" missingSince="+since+
                        " blue="+CubesSpent().ToString("0")+" tick="+GameMain.gameTick);
                Spread=true;
                return true;
            }

            internal bool WaitForBelts()
            {
                if (BeltUntil==0)
                {
                    BeltUntil=GameMain.gameTick+54000;
                    UnityEngine.Debug.Log("DSP Layout Planner site search: opening workshop result=request until="+BeltUntil);
                }
                else if (NeedBelts && GameMain.gameTick>=BeltUntil)
                    UnityEngine.Debug.Log("DSP Layout Planner site search: opening workshop result=price-stock-and-forge tick="+GameMain.gameTick);
                NeedBelts=GameMain.gameTick<BeltUntil;
                return NeedBelts;
            }
        }

        internal sealed class Retry
        {
            internal int Signature, Belts, Delay;
            internal double Rate;
            internal long Until;
            internal ProductionSiteUnavailable Reason;
        }

        // Blue cubes an ordinary opening has spent by then, less about half.
        internal static bool Behind(PlanetFactory f)
        {
            double hours=Math.Min(8,GameMain.gameTick/216000.0);
            double due=500*Math.Max(0,hours-1)+1200*Math.Max(0,hours-2);
            return due>0 && CubesSpent()<due;
        }

        private static double CubesSpent()
        {
            var history=GameMain.history;
            if (history==null || LDB.techs==null) return double.MaxValue;
            double spent=0;
            foreach(var tech in LDB.techs.dataArray)
            {
                int i=tech==null || tech.Items==null ? -1 : Array.IndexOf(tech.Items,6001);
                if (i<0 || tech.ItemPoints==null || i>=tech.ItemPoints.Length) continue;
                var state=history.TechState(tech.ID);
                spent+=(state.unlocked ? tech.HashNeeded : state.hashUploaded)*(double)tech.ItemPoints[i]/3600;
            }
            return spent;
        }

        internal static bool Mining(PlanetFactory f)
        {
            var system=f.factorySystem;
            if (system==null || system.minerPool==null) return false;
            for(int i=1;i<system.minerCursor;i++) if (system.minerPool[i].id==i) return true;
            return false;
        }

        internal static bool Running(PlanetFactory f,int item)
        {
            return MallStock.Supplied(f).Any(b=>b.Item==item && !FactoryStock.Foreign(f,b.Entity)) ||
                FactoryStock.In(f).Any(o=>o.ItemId==item && o.SelfFed && !o.Finite && o.PerMinute>0 &&
                    !FactoryStock.Foreign(f,o.EntityId));
        }

        internal static bool Separate(PlanetFactory f,float reach,out UnityEngine.Vector3 iron,out UnityEngine.Vector3 copper)
        {
            var boxes=MallStock.Supplied(f).Where(b=>(b.Item==1101 || b.Item==1104) &&
                !FactoryStock.Foreign(f,b.Entity)).ToArray();
            var ends=FactoryStock.In(f).Where(o=>(o.ItemId==1101 || o.ItemId==1104) &&
                o.SelfFed && !o.Finite && o.PerMinute>0 && !FactoryStock.Foreign(f,o.EntityId)).ToArray();
            Func<int,UnityEngine.Vector3[]> places=item=>boxes.Where(b=>b.Item==item)
                .Select(b=>f.entityPool[b.Entity].pos).Concat(ends.Where(o=>o.ItemId==item).Select(o=>o.Position)).ToArray();
            var plates=places(1101);
            var sheets=places(1104);
            iron=plates.FirstOrDefault();
            copper=sheets.FirstOrDefault();
            float best=float.PositiveInfinity;
            foreach(var i in plates)
            foreach(var c in sheets)
            {
                float distance=(i-c).sqrMagnitude;
                if(distance>=best) continue;
                best=distance; iron=i; copper=c;
            }
            if (plates.Length==0 || sheets.Length==0) return false;
            if (best>4*reach*reach) return true;
            // Once an ordinary compact opening has joined its plates, a later
            // temporary loss of flow must not redirect its existing workshops.
            var hint=Start(f);
            if (hint.Paired && !hint.Spread) hint.Compact=true;
            return false;
        }

        internal static void SaveOpening(PlanetFactory f,BlockRecord root)
        {
            try
            {
                Opening s;
                if (f==null || !openings.TryGetValue(f,out s)) return;
                var r=root.Add("opening",s.Iron,s.Copper,s.Paired?1:0,s.Spread?1:0,s.Redirect?1:0,
                    s.NeedBelts?1:0,s.WorkshopTried?1:0,s.Compact?1:0);
                r.T=new[]{s.BeltUntil,s.NextWorkshop,s.NextBridge};
                foreach(var entry in s.Failures)
                {
                    var t=entry.Value;
                    var q=r.Add("retry",entry.Key,t.Signature,t.Belts,t.Delay);
                    q.T=new[]{t.Until};
                    q.D=new[]{t.Rate};
                }
            }
            catch(Exception ex) { BlockRecord.Drop("opening "+ex.Message); }
        }

        internal static void LoadOpening(PlanetFactory f,BlockRecord root)
        {
            try
            {
                if (f==null) return;
                openings.Remove(f);
                var r=root.Get("opening");
                if (r==null || r.I.Length<7 || r.T.Length<3) return;
                var s=Start(f);
                s.Iron=r.I[0]; s.Copper=r.I[1]; s.Paired=r.I[2]!=0;
                s.Spread=r.I[3]!=0; s.Redirect=r.I[4]!=0; s.NeedBelts=r.I[5]!=0; s.WorkshopTried=r.I[6]!=0;
                s.Compact=r.I.Length>7 && r.I[7]!=0;
                s.BeltUntil=Math.Min(r.T[0],GameMain.gameTick+54000);
                s.NextWorkshop=Math.Min(r.T[1],GameMain.gameTick+18000);
                s.NextBridge=Math.Min(r.T[2],GameMain.gameTick+72000);
                foreach(var q in r.All("retry"))
                    if (q.I.Length>=4 && q.T.Length>0 && q.D.Length>0 && q.I[3]>0 && q.I[3]<=72000)
                        s.Failures[q.I[0]]=new Retry {Signature=q.I[1],Belts=q.I[2],Delay=q.I[3],
                            Until=Math.Min(q.T[0],GameMain.gameTick+q.I[3]),Rate=q.D[0]};
            }
            catch(Exception ex) { BlockRecord.Drop("opening "+ex.Message); }
        }
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<PlanetFactory,Opening> openings =
            new System.Runtime.CompilerServices.ConditionalWeakTable<PlanetFactory,Opening>();
        internal static Opening Start(PlanetFactory f) { return openings.GetOrCreateValue(f); }

        internal static int Priority(int item, int[] fuels)
        {
            int index = Array.IndexOf(Workshop, item);
            int fuel = Array.IndexOf(fuels, item);
            if (fuel >= 0) return 4 + fuel;
            if (index >= 0) return index < 4 ? index : index + fuels.Length;
            return Workshop.Length + fuels.Length + (Array.IndexOf(StarterProducts, item) >= 0 ? 0 : 1);
        }

        internal static bool FactoryFirst(int item)
        {
            return item == Magnet || item == WindTurbine || item == ThermalPlant;
        }

        private static readonly int[] BasicSupplies = { 1101, 1104, Magnet, 1201, 1202, 1301, 2001, 2011 };
        internal static readonly int[] Equipment = { WindTurbine, 2101, 2201, 2302, 2303, 2301, 2901, ThermalPlant, 2020, 2107 };

        private static readonly int[] AdditionalKits = { 1203,1205,1206,2012,2013,2014,2106,2306,5003 };

        internal static IEnumerable<int> WorkshopForPhaseA()
        {
            return Workshop.Concat(Equipment).Concat(AdditionalKits).Concat(new[]{2307,2308,2309,1204}).Distinct();
        }

        internal static bool RecurringPart(int item)
        {
            return BasicSupply(item) || Array.IndexOf(Equipment,item)>=0 || Array.IndexOf(AdditionalKits,item)>=0;
        }

        internal static bool ReleaseKit(int item,long units,int inputs,int machines,int connected,
            bool noPoweredDepot=false)
        {
            return units>0 && units<=4 && !BasicSupply(item) && RecurringPart(item) &&
                (SingleMachineBlocked(inputs,machines,connected) ||
                    noPoweredDepot && inputs>=3 && machines==1 && connected>0);
        }

        internal static bool GridStudy(double coils,double circuits,double blue,long windFleet,long oneTurbine)
        {
            return coils>0 && circuits>0 && blue<=0 && oneTurbine>0 && windFleet>=8*oneTurbine;
        }

        // Construction can briefly need the very parts that it will produce.
        // Remember the actual shortfalls until a running workshop takes over.
        internal sealed class KitDemand
        {
            internal int Version { get; private set; }
            private readonly PhaseADecisions.Kits ledger = new PhaseADecisions.Kits();
            private readonly HashSet<int> filling = new HashSet<int>();
            internal long Due(int item) { return ledger.Due(item); }
            internal void SetBill(long order, int item, int remaining)
            {
                long before = ledger.Due(item);
                ledger.Bill(order,item,remaining);
                if (ledger.Due(item) != before) Version++;
            }

            internal long Order(int item, long free, long forecast, long timely, long room)
            {
                int low=0, high=0;
                switch (item)
                {
                    case 2001: low=120; high=300; break;
                    case 2011: low=40; high=100; break;
                    case 2302: low=4; high=12; break;
                    case 2303: low=3; high=8; break;
                    case 2301: low=1; high=3; break;
                    case 2101: low=2; high=6; break;
                    case 2203: low=3; high=8; break;
                    case 2201: low=4; high=12; break;
                    case 2204: low=1; high=3; break;
                    case 2901: low=2; high=6; break;
                }
                long need = ledger.Order(item,free,low,high,forecast,timely,filling.Contains(item),room);
                if (need == 0) filling.Remove(item); else filling.Add(item);
                return need;
            }

            private readonly Dictionary<int, int> requests = new Dictionary<int, int>();
            private readonly int[] belts = new int[8];
            private int line, samples;

            internal void CompletedLine(int count)
            {
                if (count <= 0) return;
                belts[line] = count;
                line = (line + 1) % belts.Length;
                samples = Math.Min(belts.Length, samples + 1);
            }

            internal long BeltDemand(int bill, int following,int supplierLines=0)
            {
                int typical = samples == 0 ? 0 : (belts.Sum() + samples - 1) / samples;
                // The supplier cannot replenish any of the belts used to build
                // its own input lines. Budget their longest recent paid layout.
                long reserve=following>0 && samples>0 ? (long)Math.Max(0,supplierLines)*belts.Max() : 0;
                return bill + (long)Math.Max(0, following) * Math.Max(bill, typical)+reserve;
            }

            internal void Record(int item, int units)
            {
                if (units <= 0 || !RecurringPart(item)) return;
                int prior;
                requests.TryGetValue(item, out prior);
                requests[item] = (int)Math.Min(int.MaxValue, (long)prior + units);
                Version++;
            }

            internal void Supplied(int item) { if(requests.Remove(item)) Version++; }

            internal int Units(int item)
            {
                int units;
                return requests.TryGetValue(item,out units) ? units : 0;
            }

            internal bool Repeated(int item, int units, int emergencyUnits)
            {
                int prior;
                return units > 0 && requests.TryGetValue(item, out prior) && (long)prior + units > emergencyUnits;
            }

            internal bool CommissionPlant(int built,int units,bool inputsPaid)
            {
                return built==0 && units>0 && units<=2 && inputsPaid && Units(ThermalPlant)==0;
            }

            internal IEnumerable<int> AfterBelts()
            {
                return requests.OrderByDescending(p => p.Value).ThenBy(p => SupplyPriority(p.Key)).Select(p => p.Key);
            }
        }

        internal static string ForgeException(bool unlocked, bool firstMine, bool ownKit, bool blocked)
        {
            if (firstMine) return "첫 채굴기 설치";
            if (!unlocked) return "자동화 설비 미해금";
            if (blocked) return "자동 공급 경로 조사 실패";
            return ownKit ? "생산 설비 착공 자재" : null;
        }

        internal static bool BasicSupply(int item)
        {
            return Array.IndexOf(BasicSupplies, item) >= 0;
        }

        // A workshop can bootstrap another machine once the input lines exist.
        // The missing spare machine is not a reason to forge every future order.
        internal static int SupplyPriority(int item)
        {
            int basic = Array.IndexOf(BasicSupplies, item);
            if (basic >= 0) return basic;
            int equipment = Array.IndexOf(Equipment, item);
            return equipment >= 0 ? BasicSupplies.Length + equipment : int.MaxValue;
        }

        // Halving throughput can shrink a row, but cannot remove another machine
        // when even the largest proposed row held just one. Still try minimum duty
        // once, since that can unlock a slower belt or a different source.
        internal static bool SingleMachineBlocked(int inputs,int machines,int connected,bool noPoweredDepot=false)
        {
            return machines==1 && (inputs>=3 && connected==0 || noPoweredDepot && connected>0);
        }

        internal static double SurveyRetry(double rate, bool urgent, int inputs, int machines, int connected,
            bool noPoweredDepot=false)
        {
            if (urgent || SingleMachineBlocked(inputs,machines,connected,noPoweredDepot)) return 1;
            return Math.Max(1, rate / 2);
        }

        internal static double SharedInputRate(double inputPerMinute, double readyIntermediate, double inputPerIntermediate,
            int directPerBatch, int intermediatePerBatch, int outputPerBatch)
        {
            double directLimit = inputPerMinute / directPerBatch;
            double sharedLimit = (inputPerMinute + readyIntermediate * inputPerIntermediate) /
                (directPerBatch + intermediatePerBatch * inputPerIntermediate);
            return outputPerBatch * Math.Min(directLimit, sharedLimit);
        }

        internal static long RefillDeadline(long tick, double rate)
        {
            // Allow one minute for belt transit plus two item intervals at the supported supply rate.
            return tick + 3600 + (long)Math.Ceiling(7200 / Math.Max(0.01, rate));
        }

        internal static int DepotPickup(int needed, int held, int stack, int stock, bool ingot, bool recurringMaterial)
        {
            if (stack <= 0 || !ingot && (!recurringMaterial || stock < 2L * stack)) return needed;
            return Math.Max(needed, Math.Min(stock, stack - held));
        }

        internal static double ExpansionRate(long quantity, double existingRate, double perMachine, double beltLimit,
            double setupMinutesPerMachine, int machineLimit)
        {
            return ExpansionRate(quantity, existingRate, perMachine, beltLimit, n => n * setupMinutesPerMachine, machineLimit, 0, 0);
        }

        internal static double ExpansionRate(long quantity, double existingRate, double perMachine, double beltLimit,
            Func<int, double> setupMinutes, int machineLimit, long milestoneUnits, double researchMinutes)
        {
            if (quantity <= 0 || perMachine <= 0 || beltLimit <= 0) return 0;
            milestoneUnits = Math.Min(quantity, Math.Max(0, milestoneUnits));
            double bestTime = existingRate > 0 ? quantity / existingRate : double.PositiveInfinity;
            double bestMilestone = researchMinutes > 0 ? Math.Max(researchMinutes, FillMinutes(milestoneUnits, existingRate, 0, 0)) : 0;
            double best = 0;
            for (int machines = 1; machines <= machineLimit; machines++)
            {
                double addition = Math.Min(beltLimit, machines * perMachine);
                double setup = setupMinutes(machines);
                if (double.IsInfinity(setup)) break;
                double milestone = researchMinutes > 0 ? Math.Max(researchMinutes,
                    Math.Max(setup, FillMinutes(milestoneUnits, existingRate, addition, setup))) : 0;
                double time = FillMinutes(quantity, existingRate, addition, setup);
                if (milestone < bestMilestone - 0.0001 || milestone <= bestMilestone + 0.0001 && time < bestTime - 0.0001)
                {
                    bestMilestone = milestone;
                    bestTime = time;
                    best = addition;
                }
                if (addition >= beltLimit) break;
            }
            return best;
        }

        internal static double FillMinutes(long remaining, double existing, double addition, double setup)
        {
            if (remaining <= 0) return 0;
            double passive = existing > 0 ? remaining / existing : double.PositiveInfinity;
            if (addition <= 0 || setup >= passive) return passive;
            return setup + (remaining - existing * setup) / (existing + addition);
        }

        internal static IEnumerable<T> Prioritize<T>(IEnumerable<T> route, Func<T, int> id)
        {
            return route.OrderBy(tech =>
            {
                int priority = Array.IndexOf(Technologies, id(tech));
                if (priority >= 0) return priority;
                if (id(tech) == 1002) return Technologies.Length;
                return id(tech) == 1412 ? Technologies.Length + 1 : Technologies.Length + 2;
            });
        }

        internal static bool UseFactory(int batches, int duration, double replicateSpeed, double cyclesPerMinute,
            long futureBatches, bool recurringEquipment)
        {
            if (batches <= 0 || duration <= 0 || replicateSpeed <= 0 || cyclesPerMinute <= 0)
                return false;
            double handTicks = Math.Max(batches, futureBatches) * duration / replicateSpeed;
            double projectedCycles = Math.Max(batches, futureBatches) / cyclesPerMinute;
            // The line keeps running while Icarus researches, gathers or builds the next line.
            // For recurring construction supplies recover setup within the next few minutes of use.
            return handTicks >= Math.Min(2700, 900 + projectedCycles * 600) ||
                recurringEquipment && handTicks >= 1200;
        }

        internal static bool ManualMining(bool miningUnlocked, bool buildingFirstMine)
        {
            return !miningUnlocked || buildingFirstMine;
        }
    }
}
