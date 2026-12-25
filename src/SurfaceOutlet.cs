using System;
using System.Collections.Generic;
using UnityEngine;

namespace DspLayoutPlanner
{
    // An outlet is recorded only after a line's own inputs, power and native links are verified.
    internal sealed class SurfaceOutlet
    {
        internal readonly int EntityId, ItemId, BeltItem;
        internal readonly Vector3 Position;
        internal double PerMinute { get; private set; }
        internal readonly bool Finite, SelfFed;
        internal readonly bool SurveyedProduction;
        internal bool SharedMine;
        internal PlayerStock.End SharedEnd;
        // A finite last lot: no consumer, no running maker.
        internal bool LastLot;
        // Set only by a commissioned line with a known producing recipe.
        // Untyped stock and legacy outlets do not imply a recipe.
        internal int ProducerRecipe;
        // A dedicated finite order can also collect output still waiting in its own
        // assemblers. Keep the as-built arm and belt, never a global recipe lookup.
        internal sealed class Discharge
        {
            internal int Maker, Arm, Belt;
            internal Vector3 Position;
        }
        internal Discharge[] Producers;
        // Records ownership only. This does not authorize collecting
        // an assembler backlog from a non-local order.
        internal Discharge[] PlasticMakers;
        internal readonly SurfaceStockRelay[] Relays;
        internal readonly StationFeed Station;
        private readonly int[] tanks;

        internal SurfaceOutlet(int entityId, int itemId, int beltItem, Vector3 position, double perMinute, int[] tanks, bool finite = false,
            SurfaceStockRelay[] relays = null, StationFeed station = null, bool selfFed = true, bool surveyedProduction = false)
        {
            EntityId = entityId;
            ItemId = itemId;
            BeltItem = beltItem;
            Position = position;
            PerMinute = perMinute;
            this.tanks = tanks;
            Finite = finite;
            Relays = relays ?? new SurfaceStockRelay[0];
            Station = station;
            SelfFed = selfFed && !finite && station == null && Relays.Length == 0;
            SurveyedProduction = surveyedProduction && SelfFed;
        }

        internal void RefreshProduction(double rate) { if (SurveyedProduction) PerMinute = rate; }

        internal SurfaceOutlet AsFiniteSupply()
        {
            return new SurfaceOutlet(EntityId, ItemId, BeltItem, Position, LayoutPlanner.BeltPerMinute(LDB.items.Select(BeltItem)), tanks, true, Relays);
        }

        internal int CollectBacklog(Player worker,PlanetFactory f,int due)
        {
            return CollectFinished(worker,f,due,Producers);
        }

        internal int MakerCount { get { var makers=Producers ?? PlasticMakers; return makers==null ? 0 : makers.Length; } }

        // What one visit can take: the last eight metres of the belt and the
        // finished parts still inside its own makers.
        internal int TailStock(PlanetFactory f)
        {
            if(f==null || f.cargoTraffic==null || f.entityPool==null || EntityId<=0 || EntityId>=f.entityCursor ||
                f.entityPool[EntityId].id!=EntityId || f.entityPool[EntityId].beltId<=0 ||
                f.entityPool[EntityId].beltId>=f.cargoTraffic.beltCursor) return 0;
            int total=0;
            var path=f.cargoTraffic.GetCargoPath(f.cargoTraffic.beltPool[f.entityPool[EntityId].beltId].segPathId);
            if(path!=null)
            {
                var seen=new HashSet<int>();
                for(int i=Math.Max(0,path.pathLength-80);i<path.pathLength;i++)
                {
                    Cargo cargo; int id,offset;
                    if(path.GetCargoAtIndex(i,out cargo,out id,out offset) && cargo.item==ItemId && seen.Add(id))
                        total+=Math.Max(1,(int)cargo.stack);
                }
            }
            return total;
        }

        internal int VisitCargo(PlanetFactory f)
        {
            if(!PlayerStock.Allowed(f,EntityId,ItemId) || f.factorySystem==null || f.cargoTraffic==null ||
                f.entityPool[EntityId].beltId<=0) return 0;
            int total=PlayerStock.Free(f,EntityId,ItemId,TailStock(f));
            var makers=Producers ?? PlasticMakers;
            if(makers!=null)
                foreach(var p in makers)
                {
                    int producer,sorter;
                    if(p!=null && TryDischarge(f,p,out producer,out sorter))
                        total+=PlayerStock.Free(f,p.Maker,ItemId,f.factorySystem.assemblerPool[producer].produced[0]);
                }
            return total;
        }

        // A finite study may have retained a paid r23 discharge without a
        // local lot. Only its own documented tail may collect that backlog.
        internal int CollectStudyPlastic(Player worker,PlanetFactory f,int due)
        {
            return ItemId==1115 && ProducerRecipe==23 ? CollectRegistered(worker,f,due) : 0;
        }

        internal int CollectStudySilicon(Player worker,PlanetFactory f,int due)
        {
            return ItemId==1105 && ProducerRecipe==59 && SelfFed && FactoryStock.MatrixPart(f,EntityId)
                ? CollectRegistered(worker,f,due) : 0;
        }

        private int CollectRegistered(Player worker,PlanetFactory f,int due)
        {
            if (Producers!=null || PlasticMakers==null ||
                !AutomationActor.IsCompanion || worker!=AutomationActor.Current || worker.factory!=f ||
                FactoryStock.Generation(f,EntityId)<=0 || FactoryStock.PickupLoad(f,EntityId)>0 ||
                !FactoryStock.Available(f,this)) return 0;
            foreach (var p in PlasticMakers)
                if (p==null || FactoryStock.Generation(f,p.Maker)<=0 || FactoryStock.Generation(f,p.Arm)<=0 ||
                    FactoryStock.Generation(f,p.Belt)<=0) return 0;
            return CollectFinished(worker,f,due,PlasticMakers);
        }

        private int CollectFinished(Player worker,PlanetFactory f,int due,Discharge[] makers)
        {
            if(due<=0 || makers==null || !AutomationActor.IsCompanion || worker!=AutomationActor.Current ||
                f==null || worker.factory!=f || ProducerRecipe<=0 || (worker.position-Position).sqrMagnitude>64) return 0;
            var item=LDB.items.Select(ItemId);
            int total=0;
            foreach(var p in makers)
            {
                if(total>=due) break;
                int producer,sorter;
                if(!TryDischarge(f,p,out producer,out sorter)) continue;
                var maker=f.entityPool[p.Maker];
                if((maker.pos-worker.position).sqrMagnitude>worker.mecha.buildArea*worker.mecha.buildArea) continue;
                int quota=Math.Min(f.factorySystem.assemblerPool[producer].produced[0],due-total);
                if(quota<=0) continue;
                total+=PickFinished(worker,f,maker,ItemId,item,quota);
            }
            return total;
        }

        // Validate the current endpoints, including sorter direction and filter.
        // A player may have reused any of the three entity IDs since placement.
        private bool TryDischarge(PlanetFactory f,Discharge p,out int producer,out int sorter)
        {
            producer=sorter=0;
            if(p.Maker<=0 || p.Maker>=f.entityCursor || p.Arm<=0 || p.Arm>=f.entityCursor ||
                p.Belt<=0 || p.Belt>=f.entityCursor) return false;
            var maker=f.entityPool[p.Maker];
            var arm=f.entityPool[p.Arm];
            var belt=f.entityPool[p.Belt];
            var system=f.factorySystem;
            producer=maker.assemblerId;
            sorter=arm.inserterId;
            if(maker.id!=p.Maker || arm.id!=p.Arm || belt.id!=p.Belt ||
                (maker.pos-p.Position).sqrMagnitude>0.01f ||
                producer<=0 || producer>=system.assemblerCursor ||
                sorter<=0 || sorter>=system.inserterCursor ||
                belt.beltId<=0 || belt.beltId>=f.cargoTraffic.beltCursor) return false;
            var link=system.inserterPool[sorter];
            if(link.id!=sorter || link.entityId!=p.Arm || link.pickTarget!=maker.id || link.insertTarget!=belt.id ||
                link.bidirectional || link.filter!=0 && link.filter!=ItemId) return false;
            var machine=system.assemblerPool[producer];
            return machine.id==producer && machine.entityId==maker.id && machine.recipeId==ProducerRecipe &&
                machine.produced!=null && machine.produced.Length==1 && machine.recipeExecuteData!=null &&
                machine.recipeExecuteData.products!=null && machine.recipeExecuteData.products.Length==1 &&
                machine.recipeExecuteData.products[0]==ItemId && FeedsTail(f,belt.beltId);
        }

        // Ownership comes from the installed discharge arm and its
        // path to this exact output, even when a different study uses it.
        internal bool DischargesFrom(PlanetFactory f,int entity)
        {
            var makers=Producers ?? PlasticMakers;
            if (entity<=0 || makers==null || f==null || ProducerRecipe<=0) return false;
            int producer,sorter;
            foreach(var p in makers)
                if (p!=null && p.Maker==entity && TryDischarge(f,p,out producer,out sorter)) return true;
            return false;
        }

        internal bool BufferedStudyOutput(PlanetFactory f)
        {
            if(HasCargo(f)) return true;
            if(ItemId!=1115 || ProducerRecipe!=23 || Producers==null) return false;
            foreach(var discharge in Producers)
            {
                int maker,sorter;
                if(TryDischarge(f,discharge,out maker,out sorter) &&
                    f.factorySystem.assemblerPool[maker].produced[0]>0) return true;
            }
            return false;
        }

        internal long FirstDischargeTicks(PlanetFactory f)
        {
            if(Producers==null || ProducerRecipe<=0 || !AutomationActor.IsCompanion) return 0;
            foreach(var p in Producers)
            {
                int producer,sorter;
                if(!TryDischarge(f,p,out producer,out sorter)) continue;
                var m=f.factorySystem.assemblerPool[producer];
                var link=f.factorySystem.inserterPool[sorter];
                var traffic=f.cargoTraffic;
                var path=traffic.GetCargoPath(traffic.beltPool[f.entityPool[p.Belt].beltId].segPathId);
                if(path==null) continue;
                long transit=path.pathLength+300L;
                if(m.produced[0]>0 || link.itemCount>0 && link.itemId==ItemId) return transit;
                for(int i=0;i<path.pathLength;i++)
                {
                    Cargo cargo; int id,offset;
                    if(path.GetCargoAtIndex(i,out cargo,out id,out offset) && cargo.item==ItemId) return transit;
                }
                if(!m.replicating) continue;
                double speed=Math.Floor(m.speed*FactorySurvey.NetworkFraction(f.powerSystem,m.pcId,m.entityId));
                if(speed>0) return transit+(long)Math.Ceiling(Math.Max(0,m.recipeExecuteData.timeSpend-m.time)/speed);
            }
            return 0;
        }

        private bool FeedsTail(PlanetFactory f,int id)
        {
            var traffic=f.cargoTraffic;
            for(int hops=0;hops<64 && id>0 && id<traffic.beltCursor;hops++)
            {
                var belt=traffic.beltPool[id];
                if(belt.id!=id) return false;
                if(belt.entityId==EntityId)
                    return belt.outputId==0 && (f.entityPool[EntityId].pos-Position).sqrMagnitude<0.05f;
                id=belt.outputId;
            }
            return false;
        }

        internal static int PickFinished(Player worker,PlanetFactory f,EntityData maker,int product,ItemProto item,int quota)
        {
            int moved=0;
            if(f==null || f.factorySystem==null || maker.assemblerId<=0 || maker.assemblerId>=f.factorySystem.assemblerCursor) return 0;
            var output=f.factorySystem.assemblerPool[maker.assemblerId].produced;
            if(output==null || output.Length==0) return 0;
            quota=Math.Min(quota,PlayerStock.Free(f,maker.id,product,output[0]));
            // PlanetFactory.PickFrom yields one finished unit per assembler pickup.
            while(moved<quota && ReactorFuel.Room(worker.package,item)>0)
            {
                byte count,inc;
                if(f.PickFrom(maker.id,0,product,null,out count,out inc)!=product || count==0) break;
                int rest;
                int added=worker.package.AddItemStacked(product,count,inc,out rest);
                if(added<count) f.factorySystem.assemblerPool[maker.assemblerId].produced[0]+=count-added;
                if(added==0) break;
                moved+=added;
            }
            PlayerStock.Took(f,maker.id,product,moved);
            return moved;
        }

        internal bool PressuredTank(PlanetFactory factory)
        {
            if (ItemId!=1120 || tanks==null || tanks.Length==0) return false;
            var bank=factory.factoryStorage.tankPool;
            var owned=new HashSet<int>(AutoBuilder.OwnedTanks(factory,1120));
            foreach (int entity in tanks)
            {
                if (entity<=0 || entity>=factory.entityCursor || factory.entityPool[entity].id!=entity) return false;
                int id=factory.entityPool[entity].tankId;
                if (!owned.Contains(id) || bank[id].entityId!=entity ||
                    bank[id].fluidCount*10L<9L*bank[id].fluidCapacity) return false;
            }
            return true;
        }

        internal long Stored(PlanetFactory factory)
        {
            long count = 0;
            foreach (int entityId in tanks)
            {
                if (entityId <= 0 || entityId >= factory.entityCursor)
                    continue;
                EntityData entity = factory.entityPool[entityId];
                if (entity.id != entityId || entity.tankId <= 0)
                    continue;
                TankComponent tank = factory.factoryStorage.tankPool[entity.tankId];
                if (tank.id == entity.tankId && tank.entityId == entityId && tank.fluidId == ItemId && tank.outputSwitch)
                    count += tank.fluidCount;
            }
            return count;
        }

        // The factory survey has already subtracted physical sorter draws.
        // Courier reservations are separate. Keep construction and fuel lines
        // exclusive when already claimed, including a full mall's refill budget.
        internal double FreeRate(double courier)
        {
            if (courier<=0) return PerMinute;
            if (!SelfFed || Finite || ItemId<1001 || ItemId>=2000 || ItemId==ThermalFuelBudget.Coal) return 0;
            return Math.Max(0,PerMinute-courier);
        }

        internal bool CanRelay(PlanetFactory factory, long units, double rate, double already)
        {
            if (PerMinute + 0.0001 < rate + already) return false;
            // Tank inventory has no replenishment guarantee. Reserve the
            // outlet for a single, fully covered order and release it on receipt.
            return !Finite || units > 0 && already == 0 && Stored(factory) >= units;
        }

        internal bool TryGetOpenDirection(PlanetFactory factory, out Vector3 forward)
        {
            forward = Vector3.zero;
            if (!PlayerStock.Allowed(factory,EntityId,ItemId) || EntityId <= 0 || EntityId >= factory.entityCursor || (Station != null && (!Station.Valid() || Station.Remaining() == 0 && !HasCargo(factory))))
                return false;
            if(SharedEnd!=null && !SharedEnd.Open(factory)) return false;
            EntityData entity = factory.entityPool[EntityId];
            if (entity.id != EntityId || entity.beltId <= 0 || entity.beltId >= factory.cargoTraffic.beltCursor || entity.protoId != BeltItem ||
                (entity.pos - Position).sqrMagnitude >= 0.05f)
                return false;
            bool output;
            int next, nextSlot;
            factory.ReadObjectConn(EntityId, 0, out output, out next, out nextSlot);
            if (next != 0)
                return false;
            BeltComponent belt = factory.cargoTraffic.beltPool[entity.beltId];
            int sourceBelt = belt.mainInputId;
            if (belt.id != entity.beltId || belt.entityId != EntityId || belt.outputId != 0 || sourceBelt <= 0 || sourceBelt >= factory.cargoTraffic.beltCursor ||
                factory.cargoTraffic.beltPool[sourceBelt].id != sourceBelt)
                return false;
            int sourceEntity = factory.cargoTraffic.beltPool[sourceBelt].entityId;
            if (sourceEntity <= 0 || sourceEntity >= factory.entityCursor || factory.entityPool[sourceEntity].id != sourceEntity || factory.entityPool[sourceEntity].beltId != sourceBelt)
                return false;
            forward = Vector3.ProjectOnPlane(Position - factory.entityPool[sourceEntity].pos, Position.normalized).normalized;
            return forward.sqrMagnitude > 0.5f;
        }

        internal bool HasCargo(PlanetFactory factory)
        {
            if (!PlayerStock.Allowed(factory,EntityId,ItemId) || EntityId <= 0 || EntityId >= factory.entityCursor)
                return false;
            EntityData entity = factory.entityPool[EntityId];
            if (entity.id != EntityId || entity.beltId <= 0 || entity.protoId != BeltItem ||
                (entity.pos - Position).sqrMagnitude >= 0.05f)
                return false;
            BeltComponent belt = factory.cargoTraffic.beltPool[entity.beltId];
            if (belt.id != entity.beltId || belt.entityId != EntityId) return false;
            CargoPath path = factory.cargoTraffic.GetCargoPath(belt.segPathId);
            return path != null && path.GetItemIdAtRear() == ItemId;
        }

        // Only the reachable, uninterrupted end of the same cargo path belongs to this pickup.
        private IEnumerable<BeltComponent> ReachableTail(Player player, PlanetFactory factory)
        {
            if (player==null || !PlayerStock.Allowed(factory,EntityId,ItemId) || factory.cargoTraffic==null) yield break;
            var traffic = factory.cargoTraffic;
            int id = factory.entityPool[EntityId].beltId, path = 0;
            var visited = new HashSet<int>();
            while (id > 0 && id < traffic.beltCursor && visited.Add(id))
            {
                var belt = traffic.beltPool[id];
                if (belt.id != id || belt.entityId <= 0 || belt.entityId >= factory.entityCursor ||
                    path != 0 && belt.segPathId != path) yield break;
                var entity = factory.entityPool[belt.entityId];
                if (entity.id != belt.entityId || entity.beltId != id || (entity.pos - player.position).sqrMagnitude > 64f) yield break;
                if((FactoryStock.Generation(factory,EntityId)>0)!=(FactoryStock.Generation(factory,entity.id)>0)) yield break;
                yield return belt;
                path = belt.segPathId;
                if (belt.leftInputId != 0 || belt.rightInputId != 0) yield break;
                id = belt.backInputId;
            }
        }

        internal int Buffered(Player player, PlanetFactory factory, out int capacity, out long transitTicks)
        {
            int count = 0, length = 0;
            transitTicks = 0;
            foreach (var belt in ReachableTail(player, factory))
            {
                var path = factory.cargoTraffic.GetCargoPath(belt.segPathId);
                if (path == null) break;
                int end = Math.Min(path.pathLength, belt.segIndex + belt.segLength);
                for (int i = Math.Max(0, belt.segIndex); i < end; i++)
                {
                    Cargo cargo; int id, offset;
                    if (path.GetCargoAtIndex(i, out cargo, out id, out offset) && offset == CargoPath.kCargoLeftMargin && cargo.item == ItemId)
                        count += cargo.stack;
                }
                length += belt.segLength;
                transitTicks += (long)Math.Ceiling((double)belt.segLength / Math.Max(1, (int)belt.speed));
            }
            capacity = Math.Max(1, length / CargoPath.kCargoLength);
            return PlayerStock.Free(factory,EntityId,ItemId,count);
        }

        internal void Pickup(Player player, PlanetFactory factory, int requested)
        {
            PickupInto(player, factory, player.package, requested);
        }

        internal void PickupFuel(Player player, PlanetFactory factory, int requested)
        {
            if (!AutomationActor.IsCompanion || player != AutomationActor.Current || player.factory != factory ||
                !ReactorFuel.Routine(ItemId)) return;
            PickupInto(player, factory, player.mecha.reactorStorage, requested);
        }

        private void PickupInto(Player player, PlanetFactory factory, StorageComponent target, int requested)
        {
            if (requested <= 0 || !PlayerStock.Allowed(factory,EntityId,ItemId)) return;
            bool shared=FactoryStock.Foreign(factory,EntityId);
            int capacity,limit=int.MaxValue,received=0;
            long ticks;
            if(shared && !LastLot)
            {
                limit=Buffered(player,factory,out capacity,out ticks);
                if(limit<=0) return;
            }
            var proto = LDB.items.Select(ItemId);
            int room = ReactorFuel.Room(target, proto);
            if (room <= 0 && target != player.package) return;
            if (room <= 0) throw new InvalidOperationException("생산품을 수거할 인벤토리 공간이 부족합니다.");
            foreach (var belt in ReachableTail(player, factory))
            {
                var path = factory.cargoTraffic.GetCargoPath(belt.segPathId);
                if (path == null) break;
                int end = Math.Min(path.pathLength, belt.segIndex + belt.segLength);
                for (int i = end - 1; i >= Math.Max(0, belt.segIndex); i--)
                {
                    Cargo cargo; int id, offset;
                    if (!path.GetCargoAtIndex(i, out cargo, out id, out offset) || offset != CargoPath.kCargoLeftMargin ||
                        cargo.item != ItemId || cargo.stack > room || cargo.stack>limit-received) continue;
                    byte stack, inc;
                    if (path.TryPickItem(i, 1, ItemId, out stack, out inc) != ItemId) continue;
                    int left;
                    int moved = target.AddItemStacked(ItemId, stack, inc, out left);
                    if (moved < stack && !path.TryInsertItem(i, ItemId, (byte)(stack - moved), (byte)left))
                        throw new InvalidOperationException("벨트에 남은 화물을 되돌리지 못했습니다.");
                    room -= moved;
                    requested -= moved;
                    received += moved;
                    if (requested <= 0 || room == 0 || received>=limit) break;
                }
                if (requested <= 0 || room == 0 || received>=limit) break;
            }
            if(shared) PlayerStock.Took(factory,EntityId,ItemId,received);
        }
    }
}
