using System;
using System.Collections.Generic;
using System.Linq;

namespace DspLayoutPlanner
{
    // A simulated, reusable mining rig. Only the local worker runs a controller.
    // No remote build previews, camera changes, player travel or free ore.
    internal sealed class CompanionOre : IAutomaticConstruction
    {
        private const int Miner = 2301, Thruster = 1405;
        internal static bool Enabled { get; set; }
        private static CompanionOre pending;
        internal static void ForgetPending() { pending=null; }
        private readonly Player worker = AutomationActor.Current;
        private readonly GameData game = GameMain.data;
        private readonly PlanetData home = GameMain.localPlanet;
        private readonly int item, requested;
        private readonly EVeinType type;
        private PlanetData target;
        private AutoBuilder preparation;
        private long scanDeadline;
        private RemoteTerrain surveyTerrain;
        private double progress, ticks, joulesPerTick, airTicks;
        private int amount;
        private bool cancelled, failed;
        private int fuelStops;
        private double lastFuelCheck;
        public string Status { get; private set; }
        public bool Complete { get; private set; }

        internal static bool Supported(int id)
        {
            return (id == 1003 || id == 1004) && AutomationActor.IsCompanion &&
                (Enabled || RemoteIndustry.Current != null);
        }

        internal static int ShipmentLimit(int id)
        {
            return 6 * LDB.items.Select(id).StackSize;
        }

        internal static int CourierLimit(int id)
        {
            // The processors of the first station take a little more than twelve stacks of silicon ore.
            // The rest of sixteen pieces cost a second journey to another planet.
            return 2*ShipmentLimit(id)+(id==1003 ? LDB.items.Select(id).StackSize : 0);
        }

        internal static TechProto PropulsionResearch()
        {
            var part = LDB.items.Select(Thruster);
            return part == null || part.maincraft == null ? null : part.maincraft.preTech;
        }

        internal CompanionOre(int id, int count, long outstanding)
        {
            if (!Enabled || RemoteIndustry.Current != null || !Supported(id) || home == null || worker.factory != home.factory || count < 1 ||
                !OreExpedition.CanImport(home.factory,id)) throw new LocalSupplyNeeded(id);
            item = id;
            type = id == 1004 ? EVeinType.Titanium : EVeinType.Silicium;
            requested = (int)Math.Min(ShipmentLimit(id), Math.Max(count, outstanding));
            Status = LayoutPlanner.ItemName(item) + " 무인 채굴 원정 준비";
        }

        private bool Ready()
        {
            return worker.package.GetItemCount(Miner) > 0 && worker.package.GetItemCount(Thruster) > 0 &&
                worker.mecha.thrusterLevel >= 2 && game.history.universeObserveLevel >= 2;
        }

        private bool Prepare()
        {
            var history = game.history;
            TechProto needed = OreExpedition.NeededResearch(history,worker.mecha).FirstOrDefault();
            foreach (int id in new[] { Miner, Thruster })
            {
                if (needed != null || history.ItemUnlocked(id)) continue;
                var recipe = LDB.items.Select(id).maincraft;
                if (recipe == null || recipe.preTech == null || history.TechUnlocked(recipe.preTech.ID))
                    throw new LocalSupplyNeeded(item);
                needed = recipe.preTech;
            }
            if (needed != null)
            {
                // Do not remove or reorder the player's current technology.
                if (history.techQueueLength != 0)
                {
                    throw new LocalSupplyNeeded("광석 원정에 " + needed.name + " 연구 필요 · 현재 연구 대기열 유지");
                }
                preparation = new AutoBuilder(needed, FactoryStock.In(home.factory));
                return false;
            }
            if (worker.mecha.thrusterLevel < 2 || history.universeObserveLevel < 2)
                throw new LocalSupplyNeeded(item);
            if (!Ready())
            {
                var kit = new Dictionary<int,int> { { Miner,1 }, { Thruster,1 } };
                // This one reusable rig is a construction bill. If there are
                // no spare machines to build its supplier, finish the kit
                // from paid parts instead of restarting the whole expedition.
                preparation = new AutoBuilder(kit,"무인 채굴기와 추진기 준비", FactoryStock.In(home.factory))
                    { ExpeditionEquipment=true };
                return false;
            }
            return true;
        }

        private bool Survey()
        {
            var worlds = home.star.planets.Where(p => p != home && p.type != EPlanetType.Gas).ToArray();
            if (scanDeadline == 0)
            {
                scanDeadline = GameMain.gameTick + 5400;
                foreach (var planet in worlds)
                    if (!planet.scanning && !planet.scanned && planet.runtimeVeinGroups == null) planet.RunScanThread();
            }
            if (worlds.Any(p => p.scanning) && GameMain.gameTick < scanDeadline)
            {
                Status = "항성계 광맥 조사 중";
                return false;
            }
            foreach (var planet in worlds.OrderBy(p => (p.uPosition-home.uPosition).magnitude))
            {
                if (planet.scanning || planet.loading || planet.factoryLoading || planet.factoryLoaded ||
                    planet.physics != null || planet.runtimeVeinGroups == null) continue;
                lock (planet.veinGroupsLock)
                    if (!planet.runtimeVeinGroups.Any(g => g.type == type && g.amount > 1)) continue;
                if(EnemyGround.Active && planet.factory==null)
                {
                    if(GameMain.gameTick>=scanDeadline+5400) continue;
                    target=planet;
                    pending=this;
                    Status="원격 광맥 안전 확인 중";
                    return false;
                }
                if (planet.factory != null && BestVein(planet.factory) == 0) continue;
                target = planet;
                return true;
            }
            throw new LocalSupplyNeeded(item);
        }

        private void Dispatch()
        {
            var mecha = worker.mecha;
            // The spare miner is still in the bag. Only manual mining is available.
            var vein=LDB.veins.Select((int)type);
            double speed = mecha.maxSailSpeed * 0.75;
            double power=mecha.miningPower*mecha.reactorPowerConsRatio*(double)(1f/60);
            if (vein==null || vein.MiningItem!=item || vein.MiningTime<=0 || mecha.miningSpeed<=0 ||
                speed<=0 || mecha.thrustPowerPerAcc<=0 || power<=0)
                throw new LocalSupplyNeeded(item);
            // Leave working room for the receiving line and the next construction bill.
            amount = Math.Min(requested, Math.Min(RemoteProcurement.CargoRoom(worker,item,2),
                ReactorFuel.Room(worker.package,LDB.items.Select(item))));
            if (amount <= 0) throw new LocalSupplyNeeded("무인 채굴 화물을 받을 동료 가방 공간 부족");
            double distance = (home.uPosition-target.uPosition).magnitude + home.realRadius + target.realRadius;
            double mining = Math.Ceiling(3600*ExpeditionSimulation.MiningMinutes(vein.MiningTime,amount,mecha.miningSpeed));
            double leg = ExpeditionSimulation.SolidLegOverhead(mecha.thrustPowerPerAcc,mecha.walkPower,mecha.reactorPowerConsRatio);
            speed = ExpeditionSimulation.ThriftyCruise(distance,speed,InterplanetaryFlight.Acceleration,2,mining/60,
                2*leg+mining*power,12*mecha.thrustPowerPerAcc*mecha.reactorPowerConsRatio,
                mecha.coreEnergy,ReactorFuel.Income(mecha));
            if(!(speed>0)) throw new LocalSupplyNeeded(item);
            double transit = 120 * (ExpeditionSimulation.TransitSeconds(distance,speed,InterplanetaryFlight.Acceleration)+
                ExpeditionSimulation.AtmosphereSeconds(mecha.walkSpeed));
            double energy = 2 * leg + 12 * speed * mecha.thrustPowerPerAcc * mecha.reactorPowerConsRatio +
                mining * power;
            airTicks=Math.Ceiling(transit);
            ticks = Math.Ceiling(transit + mining);
            joulesPerTick = energy / ticks;
            if (!(joulesPerTick > 0) || double.IsInfinity(joulesPerTick)) throw new LocalSupplyNeeded(item);
        }

        public void Tick()
        {
            if (cancelled || Complete || GameMain.isPaused) return;
            if(worker!=null && FlightReturn.ForPilot(worker).AdvanceReturn(worker)) return;
            if (!Enabled || failed || game != GameMain.data || worker != AutomationActor.Current ||
                home != game.localPlanet || worker.planetData != home || !worker.isAlive)
                throw new LocalSupplyNeeded(item);
            if(EnemyGround.Active && pending==this && ticks==0)
            {
                if(GameMain.gameTick<scanDeadline+5400) return;
                pending=null;
            }
            if (preparation != null)
            {
                preparation.Tick();
                Status = "무인 채굴 원정 준비 · " + preparation.Status;
                if (preparation.Complete) { preparation.Dispose(); preparation = null; }
                return;
            }
            if (ticks == 0)
            {
                if(EnemyGround.Active && CompanionConstruction.Recent(home.factory)) throw new LocalSupplyNeeded(item);
                if (!Prepare() || !Survey()) return;
                Dispatch();
                if (RefuelTrip(true)) { ticks=0; return; }
            }
            if (progress < ticks)
            {
                if (progress>0 && GameMain.gameTick%300==0) ReactorFuel.LoadForTravel(worker);
                double fraction = Math.Min(1,ticks-progress);
                progress += fraction * EnergyLedger.Pay(worker.mecha,fraction * joulesPerTick,5);
                // During the mining interval the worker is at most one leg away.
            FlightReturn.ForPilot(worker).TrackFlight(this,
                Math.Min(airTicks*.5,FlightReturn.Remaining(progress,ticks)),joulesPerTick);
            if (GameMain.gameTick % 60 == 0 || progress == 1)
                    Status = target.displayName + " · " + LayoutPlanner.ItemName(item) + " ×" + amount +
                        " 무인 채굴 왕복 " + (int)(100 * progress / ticks) + "%";
                if (progress < ticks) return;
            }
            pending = this;
        }

        private bool RefuelTrip(bool beforeDeparture)
        {
            if (fuelStops>=3) return false;
            var mecha=worker.mecha;
            double work=ReactorFuel.WorkTarget(mecha);
            double need=(ticks-progress)*joulesPerTick;
            // Budget one core for construction after a long return. The
            // equipment build can burn fuel between its last stop and takeoff.
            // Only the departure quote changes, never flight energy use.
            if (beforeDeparture && ticks>=15L*3600) need+=mecha.coreEnergyCap;
            double stored=ReactorFuel.StoredEnergy(mecha);
            bool required=FuelBudget.TripRefill(need,stored,work,beforeDeparture,fuelStops,lastFuelCheck);
            if (!required && (!beforeDeparture || fuelStops!=0) ||
                !ReactorFuel.Types().Any(p=>ReactorFuel.Routine(p.ID) && ReactorFuel.Room(mecha.reactorStorage,p)>0)) return false;
            var stop=new AutoBuilder(new Dictionary<int,int>{{Miner,1},{Thruster,1}},
                "무인 원정 연료 보급",FactoryStock.In(home.factory)) {
                    ExpeditionEquipment=true, PlannedRoundTripTicks=beforeDeparture ? (long)ticks : 0
                };
            if (required) stop.StartFuelStop(need+work/3);
            else if (!stop.PlanDepartureTopOff(need+work/3))
            {
                stop.Dispose();
                return false;
            }
            preparation=stop;
            lastFuelCheck=stored;
            fuelStops++;
            return true;
        }

        // Registration allocates native factory data and Unity graphics buffers.
        // Run this only between simulation ticks on the Unity main thread.
        internal static void Receive(Player body)
        {
            SettleOre(body,false);
        }

        // LateUpdate follows the statistics pass. The next PrepareTick clears both
        // registers, so a late hand delivery must go straight to the native total.
        private static void CreditOre(FactoryProductionStat stat,int item,int added,bool statisticsClosed)
        {
            if(statisticsClosed) stat.AddProductionToTotalArray(item,added);
            else stat.productRegister[item]+=added;
        }

        internal static void SettleOre(Player body,bool statisticsClosed)
        {
            RemoteIndustry.Process(body);
            var trip = pending;
            if (trip == null) return;
            pending = null;
            if(EnemyGround.Active && (body==null || trip.game==null || trip.game.mainPlayer==null)) return;
            if (trip.cancelled || trip.Complete || trip.failed || !Enabled || trip.worker != body ||
                trip.game != GameMain.data || trip.game.localPlanet != trip.home || body.planetData != trip.home ||
                trip.game.mainPlayer == body || trip.game.mainPlayer.planetData != trip.home || !body.isAlive ||
                !trip.game.mainPlayer.isAlive || trip.game.mainPlayer.sailing) return;
            if(EnemyGround.Active && trip.ticks==0)
            {
                var p=trip.target;
                if(p==null || !RemoteTerrain.Idle(p) || p.factory!=null || p.star!=trip.home.star ||
                    trip.game.galaxy.PlanetById(p.id)!=p) return;
                var game=trip.game;
                var stats=game.statistics.production.factoryStatPool;
                if(stats==null || game.factoryCount>=game.factories.Length || game.factoryCount>=stats.Length ||
                    game.factories[game.factoryCount]!=null) { trip.failed=true; return; }
                trip.failed=true;
                if(trip.surveyTerrain==null) trip.surveyTerrain=new RemoteTerrain();
                if(!trip.surveyTerrain.Prepare(p,false)) { trip.failed=false; return; }
                var opened=trip.surveyTerrain.OpenFactory(game,p);
                trip.surveyTerrain.Dispose();
                trip.surveyTerrain=null;
                if(opened==null || opened!=p.factory || opened.planet!=p || opened.gameData!=game ||
                    opened.index<0 || opened.index>=game.factoryCount || opened.index>=stats.Length || stats[opened.index]==null) return;
                trip.failed=false;
                EnemyGround.Note(trip.home.factory,"ore","survey opened target="+p.id);
                return;
            }
            // A failed settlement must never be retried with the same payment.
            trip.failed = true;
            if (!trip.Ready()) return;
            using (new AutomationActor(body))
            {
                int loaded = trip.DeliverCore(statisticsClosed);
                if (loaded <= 0) return;
                trip.Complete = true;
                trip.Status = LayoutPlanner.ItemName(trip.item) + " ×" + loaded + " 무인 채굴 입고";
            }
        }

        private int BestVein(PlanetFactory factory)
        {
            if(EnemyGround.Active && (factory==null || factory.veinPool==null || factory.veinGroups==null ||
                factory.planet==null || factory.veinCursor>factory.veinPool.Length)) return 0;
            int best = 0, largest = 1;
            for (int i=1; i<factory.veinCursor; i++)
            {
                var vein = factory.veinPool[i];
                if (vein.id != i || vein.type != type || vein.productId != item || vein.amount <= largest ||
                    vein.minerCount > 0 || vein.groupIndex <= 0 || vein.groupIndex >= factory.veinGroups.Length ||
                    vein.pos.magnitude < factory.planet.realRadius - 2) continue;
                var group = factory.veinGroups[vein.groupIndex];
                if (group.type != type || group.amount < vein.amount) continue;
                if(EnemyGround.Active && (EnemyGround.Near(factory,vein.pos,0) || CompanionConstruction.Unsafe(factory,vein.pos)))
                {
                    EnemyGround.Note(factory,"ore","refused vein="+i);
                    continue;
                }
                best = i;
                largest = vein.amount;
            }
            return best;
        }

        private int Deliver()
        {
            return DeliverCore(false);
        }

        private int DeliverCore(bool statisticsClosed)
        {
            int room = ReactorFuel.Room(worker.package,LDB.items.Select(item));
            if (target == null || target == home || target.star != home.star || target.loading || target.factoryLoaded ||
                target.factoryLoading || target.scanning || target.physics != null ||
                game.galaxy.PlanetById(target.id) != target || worker.factory != home.factory ||
                room <= 0) return 0;
            var stats = game.statistics.production.factoryStatPool;
            if (target.factory == null && (game.factoryCount >= game.factories.Length ||
                game.factoryCount >= stats.Length || game.factories[game.factoryCount] != null)) return 0;
            var factory = game.GetOrCreateFactory(target);
            if (factory == null || factory.planet != target || factory.gameData != game || factory.index < 0 ||
                factory.index >= game.factoryCount || game.factories[factory.index] != factory ||
                factory.index >= stats.Length || stats[factory.index] == null) return 0;
            var register = stats[factory.index].productRegister;
            if (register == null || register.Length <= item || factory.veinPool==null ||
                factory.veinGroups==null || factory.veinAnimPool==null || factory.veinCursor>factory.veinPool.Length) return 0;
            lock (factory.veinPool)
            {
                int id = BestVein(factory);
                if (id == 0 || id>=factory.veinAnimPool.Length) return 0;
                var vein = factory.veinPool[id];
                // Keep the last unit. Exhaustion removes visuals and components that
                // may not be loaded. Debit only what fits at the actual return tick.
                double cost = game.gameDesc.isInfiniteResource ? 0 : 1;
                if (double.IsNaN(cost) || double.IsInfinity(cost) || cost < 0) return 0;
                int count = Math.Min(amount,room);
                if (cost > 0) count = (int)Math.Min(count, Math.Floor((vein.amount-1)/cost));
                if (count <= 0) return 0;
                int unused;
                int added = worker.package.AddItemStacked(item,count,0,out unused);
                if (added <= 0) return 0;
                int debit = (int)Math.Ceiling(cost * added);
                factory.veinPool[id].amount -= debit;
                System.Threading.Interlocked.Add(ref factory.veinGroups[vein.groupIndex].amount,-debit);
                CreditOre(stats[factory.index],item,added,statisticsClosed);
                factory.AddMiningFlagUnsafe(vein.type);
                factory.AddVeinMiningFlagUnsafe(vein.type);
                factory.veinAnimPool[id].time=vein.amount-debit>=20000 ? 0f : 1f-(vein.amount-debit)*.00005f;
                game.history.AddFeatureValue(2200000+item,added);
                UnityEngine.Debug.Log("DSP Layout Planner site search: manual expedition item="+item+" added="+added+
                    " debit="+debit+" ticks="+ticks+" joules="+(long)(ticks*joulesPerTick));
                return added;
            }
        }

        public void Dispose()
        {
            if(worker!=null && progress>0 && progress<ticks) FlightReturn.ForPilot(worker).DropJob(this);
            cancelled = true;
            if (pending == this) pending = null;
            if(EnemyGround.Active && surveyTerrain!=null) { surveyTerrain.Dispose(); surveyTerrain=null; }
            if (preparation != null) preparation.Dispose();
        }
    }
}
