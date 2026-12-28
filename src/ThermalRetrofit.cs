using System;
using System.Linq;
using UnityEngine;

namespace DspLayoutPlanner
{
    internal sealed class ThermalRetrofit : IAutomaticConstruction
    {
        private const int Graphite = ThermalFuelBudget.Graphite, Coal = ThermalFuelBudget.Coal;
        private readonly Player player;
        private readonly PlanetFactory factory;
        private readonly int entity;
        private readonly Vector3 position;
        private AutoBuilder builder;
        private SurfaceWalk walk;
        private long deadline;
        private int previousStock = -1;
        private bool primed, delivered;

        public bool Complete { get; private set; }
        public string Status { get; private set; }
        internal bool CanPauseForDelivery { get { return walk == null && (builder == null || builder.CanPauseForDelivery); } }

        private ThermalRetrofit(Player player, int entity, AutoBuilder builder)
        {
            this.player = player; factory = player.factory; this.entity = entity;
            position = factory.entityPool[entity].pos;
            this.builder = builder;
            Status = "기존 화력발전소에 흑연 공급 연결";
        }

        internal static ThermalRetrofit Plan(Player player, SurfaceOutlet[] known)
        {
            var f = player.factory;
            var plant = LDB.items.Select(ThermalFuelBudget.Plant);
            var fuel = LDB.items.Select(Graphite);
            if (plant == null || fuel == null || !GameMain.history.ItemUnlocked(fuel.ID) || !AutoBuilder.CanStartSurfaceOrder(player)) return null;
            double burn = ThermalFuelBudget.FullLoad(plant.prefabDesc.useFuelPerTick, fuel.HeatValue);
            if (f.powerSystem == null || f.powerSystem.genPool == null || f.entityPool == null ||
                f.factorySystem == null || f.factorySystem.inserterPool == null) return null;
            var burning = f.powerSystem.genPool.Take(f.powerSystem.genCursor).Where(g => g.id > 0 &&
                g.entityId > 0 && f.entityPool[g.entityId].protoId == plant.ID && f.entityPool[g.entityId].powerGenId == g.id &&
                (g.fuelCount > 0 && g.fuelId == Coal || g.fuelCount == 0 && g.curFuelId == Coal))
                .OrderBy(g => (f.entityPool[g.entityId].pos - player.position).sqrMagnitude);
            SurfaceSupply supply = null;
            foreach (var gen in burning)
            {
                var site = f.entityPool[gen.entityId];
                if (FactoryStock.Foreign(f,site.id)) continue;
                if (FactoryStock.FuelRate(f, gen.id, Graphite) + 0.000001 >= burn &&
                    f.factorySystem.inserterPool.Take(f.factorySystem.inserterCursor).Any(a => a.id>0 &&
                    !a.bidirectional && a.filter==Graphite && a.insertTarget==site.id && OwnIntake(f,a.pickTarget)))
                    return new ThermalRetrofit(player, site.id, null);
                if (HasIntake(f, site.id, Graphite) || !Spare(f, Graphite, burn, false)) continue;
                if (supply == null) supply = new SurfaceSupply(f.planet, GameMain.history, known);
                var link = Link(player, known, supply, site, plant, fuel, burn, false);
                if (link != null) return new ThermalRetrofit(player, site.id, link);
            }
            return null;
        }

        // Reconnect a stopped plant before buying more generators. Never change an existing
        // arm, its filter, or the contents of either fuel buffer.
        internal static AutoBuilder Reconnect(Player player, SurfaceOutlet[] known, int network)
        {
            var f = player.factory;
            if (f.powerSystem == null || f.powerSystem.netPool == null || f.powerSystem.genPool == null ||
                f.factorySystem == null || f.factorySystem.inserterPool == null ||
                network <= 0 || network >= f.powerSystem.netCursor ||
                !AutoBuilder.CanStartSurfaceOrder(player)) return null;
            var grid = f.powerSystem.netPool[network];
            if (grid == null || grid.id != network || grid.generators == null || grid.energyCapacity <= 0) return null;
            SurfaceSupply supply = null;
            int attempts = 0;
            foreach (int id in grid.generators)
            {
                if (id <= 0 || id >= f.powerSystem.genCursor) continue;
                var gen = f.powerSystem.genPool[id];
                if (gen.id != id || gen.networkId != network || gen.fuelEnergy > 0 || gen.fuelCount > 0 ||
                    gen.entityId <= 0 || gen.entityId >= f.entityCursor) continue;
                var site = f.entityPool[gen.entityId];
                if (site.id != gen.entityId || FactoryStock.Foreign(f,site.id) || site.powerGenId != id || ThermalFuelBudget.FuelFor(site.protoId) == 0)
                    continue;
                if (site.protoId==2204 && HasIntake(f,site.id,1114)) continue;
                var plant = LDB.items.Select(site.protoId);
                foreach (int item in ThermalFuelBudget.Fuels(site.protoId))
                {
                    if (!GameMain.history.ItemUnlocked(item)) continue;
                    var fuel = LDB.items.Select(item);
                    if (fuel == null || (gen.fuelMask & fuel.FuelType) == 0) continue;
                    double burn = ThermalFuelBudget.FullLoad(gen.useFuelPerTick, fuel.HeatValue);
                    if (burn <= 0 || HasIntake(f, site.id, item) || !Spare(f, item, burn, true)) continue;
                    if (supply == null) supply = new SurfaceSupply(f.planet, GameMain.history, known);
                    var job = Link(player, known, supply, site, plant, fuel, burn, true);
                    if (job != null) return job;
                    if (++attempts >= 3) return null;
                }
            }
            return null;
        }

        private static bool OwnIntake(PlanetFactory f,int id)
        {
            if(id<=0 || id>=f.entityCursor || f.entityPool==null || id>=f.entityPool.Length) return false;
            var source=f.entityPool[id];
            return source.id==id && source.battleBaseId==0 && (source.storageId>0 || source.beltId>0) &&
                !FactoryStock.Foreign(f,id);
        }

        private static bool HasIntake(PlanetFactory f, int entity, int item)
        {
            var system = f.factorySystem;
            return system != null && system.inserterPool != null && system.inserterPool.Take(system.inserterCursor)
                .Any(a => a.id > 0 && a.insertTarget == entity && (a.filter == item || a.filter == 0));
        }

        private static bool Spare(PlanetFactory f, int item, double burn, bool ready)
        {
            return MallStock.In(f).Any(b => b.Item == item && b.Find(f) != null &&
                b.Find(f).GetItemCount(item) >= Math.Ceiling(burn) &&
                b.SpareExport(FactoryStock.RefillRate(f, b.Entity)) + 0.000001 >= burn) ||
                FactoryStock.SpareOutputs(f, item).Any(o => o.PerMinute + 0.000001 >= burn && (!ready || o.HasCargo(f)));
        }

        private static AutoBuilder Link(Player player, SurfaceOutlet[] known, SurfaceSupply supply,
            EntityData site, ItemProto plant, ItemProto fuel, double burn, bool restore)
        {
            var f = player.factory;
            var target = new BuildPreview { item = plant, desc = plant.prefabDesc, lpos = site.pos, lpos2 = site.pos,
                lrot = site.rot, lrot2 = site.rot };
            Vector3 stand; SurfaceOutlet outlet;
            var parts = supply.ResearchBelt(target, site.id, slot => Free(f, site.id, slot), fuel.ID, burn,
                new System.Collections.Generic.List<BuildPreview>(), true, out stand, out outlet,
                (route,point) => route.All(p => p.inputObjId<=0 || OwnIntake(f,p.inputObjId)));
            if (parts == null) return null;
            long watts; int cost;
            var power = new SurfacePower(f.planet, GameMain.history);
            var grid = restore && power.CanStartFuelLine(parts) ? new BuildPreview[0] :
                power.Plan(parts, site.pos, stand, player.mecha.buildArea - 2, out watts, out cost);
            if (grid == null || grid.Any(p => p.desc.isPowerGen)) return null;
            var layout = grid.Concat(parts).ToArray();
            if (layout.GroupBy(p => p.item.ID).Any(g =>
                player.package.GetItemCount(g.Key) + MallStock.CollectableCount(f, g.Key) < g.Count())) return null;
            if (!restore && !SavesFuel(f, plant, fuel, layout, burn)) return null;
            string label = restore ? plant.name + " #" + site.id + " 연료 부족 · " + fuel.name + " 상시 공급선 복구" :
                "흑연 여유 생산분을 기존 화력발전소로 연결";
            var job = new AutoBuilder(layout, stand, label, known, restore ? 0.1 : 1, beltSource: outlet);
            if (restore) { job.ColdGenerator = site; job.ColdFuel = fuel.ID; }
            return job;
        }

        private static bool SavesFuel(PlanetFactory factory, ItemProto plant, ItemProto graphite, BuildPreview[] link, double burnRate)
        {
            var recipe = graphite.maincraft;
            if (recipe == null || recipe.Items.Length != 1 || recipe.Items[0] != Coal || recipe.Results.Length != 1 ||
                recipe.Results[0] != Graphite || recipe.ResultCounts[0] <= 0 || burnRate <= 0) return false;
            var system = factory.factorySystem;
            if (system == null || system.assemblerPool == null || system.inserterPool == null) return false;
            double processing = 0;
            foreach (var machine in system.assemblerPool.Take(system.assemblerCursor))
            {
                if (machine.id <= 0 || machine.recipeId != recipe.ID || machine.speed <= 0) continue;
                var armLoads = system.inserterPool.Take(system.inserterCursor).Where(a => a.id > 0 &&
                    (a.pickTarget == machine.entityId || a.insertTarget == machine.entityId));
                double work = factory.powerSystem.consumerPool[machine.pcId].workEnergyPerTick +
                    armLoads.Sum(a => (double)factory.powerSystem.consumerPool[a.pcId].workEnergyPerTick);
                processing = Math.Max(processing, work * recipe.TimeSpend * 10000 / (machine.speed * (double)recipe.ResultCounts[0]));
            }
            // Charge the additional loaders at their full operating draw. For an already
            // imported surplus the local grid pays the loaders but no local smelting cost.
            processing += link.Sum(p => (double)p.desc.workEnergyPerTick) * 3600 / burnRate;
            var desc = plant.prefabDesc;
            return ThermalFuelBudget.RefiningGain(LDB.items.Select(Coal).HeatValue, graphite.HeatValue,
                (double)recipe.ItemCounts[0] / recipe.ResultCounts[0], desc.genEnergyPerTick, desc.useFuelPerTick, processing) > 0;
        }

        internal static bool Free(PlanetFactory f, int entity, int slot)
        {
            bool output; int other, otherSlot;
            f.ReadObjectConn(entity, slot, out output, out other, out otherSlot);
            return other == 0;
        }

        internal static bool Prime(PlanetFactory f, Player player, int entity)
        {
            if (player.factory != f || entity <= 0 || entity >= f.entityCursor || f.entityPool == null ||
                f.powerSystem == null || f.powerSystem.genPool == null || f.factorySystem == null ||
                f.factorySystem.inserterPool == null) return false;
            var target = f.entityPool[entity];
            if (target.id != entity || FactoryStock.Foreign(f,entity) || target.protoId != ThermalFuelBudget.Plant || target.powerGenId <= 0 ||
                (target.pos - player.position).sqrMagnitude > 64) return false;
            var gen = f.powerSystem.genPool[target.powerGenId];
            if (gen.id != target.powerGenId || gen.entityId != entity) return false;
            if (gen.fuelId == Graphite && gen.fuelCount > 0) return true;
            var fuel = LDB.items.Select(Graphite);
            var coal = LDB.items.Select(Coal);
            if (gen.fuelCount > 0 && gen.fuelId != Coal || ReactorFuel.Room(player.package, coal) < gen.fuelCount ||
                FactoryStock.FuelRate(f, gen.id, Graphite) + 0.000001 < ThermalFuelBudget.FullLoad(gen.useFuelPerTick, fuel.HeatValue)) return false;
            foreach (var arm in f.factorySystem.inserterPool.Take(f.factorySystem.inserterCursor))
            {
                if (arm.id <= 0 || arm.bidirectional || arm.filter != Graphite || arm.insertTarget != entity ||
                    arm.pickTarget <= 0 || arm.pickTarget >= f.entityCursor) continue;
                var source = f.entityPool[arm.pickTarget];
                if (!OwnIntake(f,arm.pickTarget) || (source.pos - player.position).sqrMagnitude > 64) continue;
                int count = 0, inc = 0;
                if (source.storageId > 0)
                {
                    var box = f.factoryStorage.storagePool[source.storageId];
                    if (box != null && box.entityId == source.id) count = box.TakeItem(Graphite, 2, out inc);
                }
                else if (source.beltId > 0)
                {
                    // One item starts burning before the graphite arm can restock, which
                    // gives the existing coal sorter an empty buffer to claim. Accumulate
                    // one native generator buffer from its own incoming belt first.
                    if (player.package.GetItemCount(Graphite) < 10 && ReactorFuel.Room(player.package, fuel) >= 4)
                    {
                        byte stack, extra; int rest;
                        if (f.PickFrom(source.id, arm.pickOffset, Graphite, null, out stack, out extra) == Graphite)
                            player.package.AddItemStacked(Graphite, stack, extra, out rest);
                    }
                    if (player.package.GetItemCount(Graphite) >= 10) count = player.package.TakeItem(Graphite, 10, out inc);
                }
                if (count <= 0) continue;
                // The game's fuel button replaces only the unburned buffer.
                // curFuelId and fuelEnergy retain the coal which is already burning.
                if (gen.fuelCount > 0)
                {
                    int rest;
                    player.package.AddItemStacked(Coal, gen.fuelCount, gen.fuelInc, out rest);
                }
                f.powerSystem.genPool[gen.id].SetNewFuel(Graphite, checked((short)count), checked((short)inc));
                FactoryStock.Changed(f);
                return true;
            }
            return false;
        }

        public void Tick()
        {
            if (Complete || GameMain.isPaused) return;
            if (player.factory != factory || factory.entityPool[entity].id != entity || !factory.entityPool[entity].pos.Equals(position))
                throw new ProductionSiteUnavailable("연료를 바꿀 화력발전소의 위치가 바뀌었습니다.");
            if (builder != null)
            {
                builder.Tick(); Status = builder.Status;
                if (!builder.Complete) return;
                builder.Dispose(); builder = null; FactoryStock.Changed(factory);
            }
            if (walk != null)
            {
                if (walk.Advance(GameMain.gameTick)) return;
                walk.Dispose(); walk = null;
            }
            if ((player.position - position).sqrMagnitude > 64)
            {
                walk = SurfaceWalk.BeginApproach(player, position, 5f, 7f);
                Status = "연료 전환을 위해 화력발전소로 이동 중";
                return;
            }
            var gen = factory.powerSystem.genPool[factory.entityPool[entity].powerGenId];
            if (primed && gen.fuelId == Graphite && previousStock >= 0 && gen.fuelCount > previousStock) delivered = true;
            if (!primed && Prime(factory, player, entity))
            {
                primed = true;
                gen = factory.powerSystem.genPool[gen.id];
            }
            previousStock = gen.fuelId == Graphite ? gen.fuelCount : 0;
            if (primed && delivered && gen.curFuelId == Graphite)
            { Complete = true; Status = "화력발전소 흑연 연소·분류기 재입고 확인"; return; }
            if (deadline == 0) deadline = GameMain.gameTick + 3600;
            if (GameMain.gameTick >= deadline) { Complete = true; Status = "흑연 연소와 재입고를 다음 순회에서 확인"; }
            else Status = primed ? "화력발전소의 흑연 연소와 자동 재입고 확인 중" : "석탄 예비분을 회수하기 전 흑연 1회 장전분 확보 중";
        }

        public void Dispose()
        {
            if (builder != null) builder.Dispose();
            if (walk != null) walk.Dispose();
        }
    }
}
