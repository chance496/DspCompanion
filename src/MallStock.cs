using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Cell = DspLayoutPlanner.BeltRouting.Cell;

namespace DspLayoutPlanner
{
    internal static partial class MallStock
    {
        internal const int DepotBeltLimit = 16;
        internal static Box[] In(PlanetFactory factory)
        {
            if(factory==null || factory.factoryStorage==null) return new Box[0];
            var boxes=FactoryStock.Boxes(factory);
            return PlayerStock.FromPlayer==PlayerStock.Policy.None ?
                boxes.Where(b=>FactoryStock.Generation(factory,b.Entity)>0).ToArray() : boxes;
        }

        internal static IEnumerable<Box> Reserves(PlanetFactory factory)
        {
            return In(factory).Where(box => box.Exports == 0);
        }

        // An exporting depot can fund a trip, never a permanent feed rate.
        // PickupCount already deducts the measured low-water mark and a
        // minute of export. Take re-surveys the actual arm after the walk.
        internal static bool StudySource(PlanetFactory f,Box box)
        {
            if(box.Exports>0) return !box.UnfilteredExport && box.PickupCount(f)>=12;
            return box.PickupCount(f)>0 && !box.FeedsAnotherLine(f);
        }

        internal static IEnumerable<Box> StudySources(PlanetFactory f,int item)
        {
            return In(f).Concat(PlayerStock.Shelves(f)).Where(b=>b.Item==item && !SurfaceWalk.UnreachableDepot(f,b.Entity) && StudySource(f,b));
        }

        internal static IEnumerable<Box> Supplied(PlanetFactory factory)
        {
            return In(factory).Where(b => FactoryStock.BoxRate(factory, b.Entity) > 0);
        }

        internal static long Count(PlanetFactory factory, int item)
        {
            return Count(factory,item,null);
        }

        internal static long Count(PlanetFactory factory,int item,Func<int,bool> exclude)
        {
            return CountReserves(factory,item,exclude,FactoryStock.CountBoxes(factory,item,false));
        }

        internal static long CountReserves(PlanetFactory factory,int item,Func<int,bool> exclude,IEnumerable<Box> boxes)
        {
            long count=0;
            foreach(var b in boxes)
            {
                if(exclude!=null && exclude(b.Entity) || AutoBuilder.LogisticsBench.Reserved(factory,b.Entity)) continue;
                var stock=b.Find(factory);
                if(stock!=null) count+=FactoryStock.Generation(factory,b.Entity)>0 &&
                    PlayerStock.Allowed(factory,b.Entity,item) ? stock.GetItemCount(item) : b.PickupCount(factory);
            }
            return count+PlayerStock.ShelfCount(factory,item);
        }

        internal static long CollectableCount(PlanetFactory factory, int item)
        {
            return CollectableOutside(factory, item, 0);
        }

        internal static long CollectableOutside(PlanetFactory factory, int item, int excludeEntity)
        {
            return In(factory).Where(b => b.Item == item && b.Entity != excludeEntity &&
                !SurfaceWalk.UnreachableDepot(factory,b.Entity)).Sum(b =>
            {
                int count = b.PickupCount(factory);
                if(count>0 && RemoteProject.BuyingKit!=null &&
                    AutoBuilder.PickupParked(factory,AutomationActor.Current,b.Entity,GameMain.gameTick)) return 0L;
                return b.Exports == 0 || count >= 12 ? (long)count : 0;
            }) + PlayerStock.ShelfCount(factory,item,excludeEntity);
        }

        internal static IEnumerable<Box> OwnedReserves(PlanetFactory factory,int item)
        {
            return Reserves(factory).Where(b=>b.Item==item && FactoryStock.Generation(factory,b.Entity)>0 &&
                !SurfaceWalk.UnreachableDepot(factory,b.Entity) && b.Find(factory)!=null && !b.FeedsAnotherLine(factory));
        }

        internal static int CoalAllowance(int held,int ordinary,double draw,bool fueled)
        {
            if (!fueled || held<=2000 || !(draw>0) || draw>=held) return ordinary;
            return Math.Max(ordinary,Math.Min(150,held-Math.Max(2000,(int)Math.Ceiling(draw))));
        }

        // A continuously packed pump can supply a paid acid inlet. Keep
        // two minutes of measured exports and at least two thirds of the
        // tank. Never use the extension on an unverified or partial box.
        internal static int WaterLot(int held,int capacity,int stack,int ordinary,double draw)
        {
            if (stack<=0 || held<=0 || held!=capacity || ordinary<stack || !(draw>0) ||
                double.IsInfinity(draw) || draw>=held/2.0) return ordinary;
            int spare=Math.Min(held/3,held-(int)Math.Ceiling(2*draw));
            return Math.Max(ordinary,Math.Min(160,spare));
        }

        internal static int AcidWater(PlanetFactory f,Box box)
        {
            int ordinary=box.PickupCount(f);
            if (box.Item!=1000 || box.Exports!=1 || box.UnfilteredExport || ordinary<12 ||
                FactoryStock.Generation(f,box.Entity)<=0 || FactoryStock.BoxRate(f,box.Entity)<=0 ||
                RemoteIndustry.Current==null || !RemoteIndustry.Current.Scaling) return ordinary;
            int held,capacity;
            int stack=LDB.items.Select(1000).StackSize;
            if (!box.ProductCapacity(box.Find(f),stack,out held,out capacity)) return ordinary;
            return WaterLot(held,capacity,stack,ordinary,box.ReservedExport);
        }

        internal static int TakeAcidWater(Player actor,Box quoted,int requested)
        {
            var f=actor.factory;
            if (actor!=AutomationActor.Current || f==null || quoted.Item!=1000 || requested<=0 ||
                FactoryStock.Generation(f,quoted.Entity)<=0) return 0;
            var store=quoted.Find(f);
            if (store==null || (f.entityPool[quoted.Entity].pos-actor.position).sqrMagnitude>64f) return 0;
            // Re-read the actual export and its reserved draw after the walk.
            FactoryStock.BeforePickup(f,"TakeAcidWater");
            var live=In(f).FirstOrDefault(b=>b.Item==1000 && b.Entity==quoted.Entity && b.Find(f)==store);
            if (live==null || !StudySource(f,live) || live.Exports!=1) return 0;
            int moved=Transfer(store,actor.package,1000,Math.Min(requested,AcidWater(f,live)));
            FactoryStock.Collected(f,store,1000,moved);
            return moved;
        }

        internal static int StudyPickup(PlanetFactory f,Box box)
        {
            int ordinary=box.PickupCount(f);
            if (box.Item!=ThermalFuelBudget.Coal || box.Exports<=0 || ordinary<12 || ordinary>=150 ||
                box.UnfilteredExport || FactoryStock.BoxRate(f,box.Entity)<=0 || FactoryStock.Generation(f,box.Entity)<=0)
                return ordinary;
            var stock=box.Find(f);
            if (stock==null) return 0;
            var grid=f.powerSystem;
            bool fueled=false;
            for (int i=1;i<grid.genCursor;i++)
            {
                var g=grid.genPool[i];
                if (g.id!=i || g.entityId<=0 || g.entityId>=f.entityCursor ||
                    f.entityPool[g.entityId].protoId!=ThermalFuelBudget.Plant) continue;
                if (g.fuelEnergy<=0 && g.fuelCount<=0) return ordinary;
                fueled|=FactoryStock.FuelRate(f,i,box.Item)>0;
            }
            return CoalAllowance(stock.GetItemCount(box.Item),ordinary,box.ReservedExport,fueled);
        }

        internal static int TakeStudyCoal(Player actor,Box box,int requested)
        {
            var f=actor.factory;
            if (box.Item!=ThermalFuelBudget.Coal || actor!=AutomationActor.Current || !AutomationActor.IsCompanion) return 0;
            FactoryStock.BeforePickup(f,"TakeStudyCoal");
            var live=In(f).FirstOrDefault(b=>b.Entity==box.Entity && b.Storage==box.Storage && b.Item==box.Item);
            if (live==null || live.Find(f)==null || (f.entityPool[box.Entity].pos-actor.position).sqrMagnitude>64f) return 0;
            var store=live.Find(f);
            int moved=Transfer(store,actor.package,box.Item,Math.Min(requested,StudyPickup(f,live)));
            FactoryStock.Collected(f,store,box.Item,moved);
            return moved;
        }

        internal static int Take(Player player, Box box, int requested)
        {
            var factory = player.factory;
            if (box.Shelf) return PlayerStock.TakeShelf(player,box,requested);
            var stock = box.Find(factory);
            if (stock == null || (factory.entityPool[box.Entity].pos - player.position).sqrMagnitude > 64f) return 0;
            requested = Math.Min(requested, LivePickupCount(factory, box));
            int taken = Transfer(stock, player.package, box.Item, requested);
            FactoryStock.Collected(factory, stock, box.Item, taken);
            return taken;
        }

        // Fuel may be drawn down to the fuel floor of a line's chest, below the limit of other pickups.
        internal static int TakeFuel(Player player, Box box, int requested)
        {
            var factory = player.factory;
            if (box.Shelf) return PlayerStock.TakeShelf(player,box,requested);
            var stock = box.Find(factory);
            if (stock == null || (factory.entityPool[box.Entity].pos - player.position).sqrMagnitude > 64f) return 0;
            requested = Math.Min(requested, LiveFuelCount(factory, box));
            int taken = Transfer(stock, player.package, box.Item, requested);
            FactoryStock.Collected(factory, stock, box.Item, taken);
            return taken;
        }

        internal static int LivePickupCount(PlanetFactory factory, Box box)
        {
            if (factory==null || factory.factoryStorage==null || box==null) return 0;
            if (box.Shelf || !box.FeedsAnotherLine(factory)) return box.PickupCount(factory);
            FactoryStock.BeforePickup(factory,"LivePickupCount");
            var live = In(factory).FirstOrDefault(b => b.Entity == box.Entity && b.Storage == box.Storage && b.Item == box.Item);
            return live == null ? 0 : box.Lent ? live.LineSpare(factory) : live.PickupCount(factory);
        }

        internal static int LiveFuelCount(PlanetFactory factory, Box box)
        {
            if (factory==null || factory.factoryStorage==null || box==null) return 0;
            if (box.Shelf || !box.FeedsAnotherLine(factory)) return box.FuelCount(factory);
            // Apply the graphite allowance to the same live export rules as an ordinary pickup.
            FactoryStock.BeforePickup(factory,"LiveFuelCount");
            var live=In(factory).FirstOrDefault(b=>b.Entity==box.Entity && b.Storage==box.Storage && b.Item==box.Item);
            return live==null ? 0 : live.FuelCount(factory);
        }

        // Chests of the companion's own cube lines that hold more than their line needs soon.
        internal static Box[] LineBoxes(PlanetFactory factory)
        {
            return In(factory).Where(b=>!b.Shelf && Box.LineGood(b.Item) && MatrixBuffers.Reserved(factory,b.Entity) &&
                b.LineSpare(factory)>=12).Select(b=>b.Lend()).ToArray();
        }

        internal static int Transfer(StorageComponent from, StorageComponent to, int item, int requested)
        {
            if(from==null || to==null || requested<=0) return 0;
            var worker=AutomationActor.Current;
            var f=worker==null ? null : worker.factory;
            bool take=IsDepot(f,from),put=IsDepot(f,to);
            if(take && PlayerStock.Battlefield(f,from.entityId) || put && PlayerStock.Battlefield(f,to.entityId)) return 0;
            if(take) requested=Math.Min(requested,PlayerStock.Free(f,from.entityId,item,from.GetItemCount(item),from));
            int count = Math.Min(requested, from.GetItemCount(item)), inc, remainder;
            if (count <= 0) return 0;
            from.TakeTailItems(ref item, ref count, out inc, false);
            int accepted = to.AddItemStacked(item, count, inc, out remainder);
            if (accepted < count)
            {
                int unused;
                if (from.AddItemStacked(item, count - accepted, remainder, out unused) != count - accepted)
                    throw new InvalidOperationException("보관함으로 남은 물품을 되돌리지 못했습니다.");
            }
            if(take) PlayerStock.Took(f,from.entityId,item,accepted);
            if(put && accepted>0 && FactoryStock.Foreign(f,to.entityId))
                CompanionNews.Tell("put.box",item,accepted);
            return accepted;
        }

        private static bool IsDepot(PlanetFactory f,StorageComponent store)
        {
            return f!=null && f.factoryStorage!=null && f.factoryStorage.storagePool!=null && store.entityId>0 && store.id>0 &&
                store.id<f.factoryStorage.storageCursor && f.factoryStorage.storagePool[store.id]==store;
        }

        internal static bool NeedsDepot(PlanetFactory factory, int item)
        {
            var proto = LDB.items.Select(item);
            return proto != null && !proto.IsFluid && proto.StackSize > 0 && GameMain.history.ItemUnlocked(2101) &&
                GameMain.history.ItemUnlocked(2011) && !Supplied(factory).Any(b => b.Item == item && b.Exports == 0);
        }

        // Reserve construction is optional. A player may have connected an
        // unfiltered arm, stacked the box, or stopped the line temporarily.
        // None of those cases grants us the right to withdraw its inventory.
        internal static bool ReservePresent(PlanetFactory f,SurfaceOutlet outlet)
        {
            return CheckReserve(f,outlet,false);
        }

        internal static bool HasStorageArm(PlanetFactory f, SurfaceOutlet outlet)
        {
            return CheckReserve(f,outlet,true);
        }

        private static bool CheckReserve(PlanetFactory f, SurfaceOutlet outlet, bool connectionOnly)
        {
            if (outlet==null || f==null || outlet.EntityId<=0 || outlet.EntityId>=f.entityCursor) return false;
            var entity=f.entityPool[outlet.EntityId];
            var traffic=f.cargoTraffic;
            if (entity.id!=outlet.EntityId || entity.beltId<=0 || entity.beltId>=traffic.beltCursor) return false;
            var belt=traffic.beltPool[entity.beltId];
            if (belt.id!=entity.beltId || belt.entityId!=entity.id || (entity.pos-outlet.Position).sqrMagnitude>0.05f) return false;
            var system=f.factorySystem;
            for(int i=1;i<system.inserterCursor;i++)
            {
                var arm=system.inserterPool[i];
                if (arm.id!=i || arm.entityId<=0 || arm.entityId>=f.entityCursor || f.entityPool[arm.entityId].inserterId!=i ||
                    arm.filter>0 && arm.filter!=outlet.ItemId || arm.insertTarget<=0 || arm.insertTarget>=f.entityCursor ||
                    arm.pickTarget<=0 || arm.pickTarget>=f.entityCursor) continue;
                var target=f.entityPool[arm.insertTarget];
                var source=f.entityPool[arm.pickTarget];
                if (target.id!=arm.insertTarget || target.storageId<=0 || source.id!=arm.pickTarget ||
                    source.beltId<=0 || source.beltId>=traffic.beltCursor) continue;
                var input=traffic.beltPool[source.beltId];
                if (input.id==source.beltId && input.entityId==source.id &&
                    (input.id==belt.id || belt.segPathId>0 && input.segPathId==belt.segPathId)) return true;
            }
            if (connectionOnly) return false;
            // Only suppress an optional duplicate near the outlet. Empty,
            // unassigned crates and mixed inventories give no material signal.
            var stores=f.factoryStorage;
            for(int i=1;stores!=null && i<stores.storageCursor;i++)
            {
                var box=stores.storagePool[i];
                if (box==null || box.id!=i || box.entityId<=0 || box.entityId>=f.entityCursor) continue;
                var pos=f.entityPool[box.entityId];
                if (pos.id!=box.entityId || pos.storageId!=i || (pos.pos-entity.pos).sqrMagnitude>100f) continue;
                bool assigned=false, mixed=false;
                foreach(var slot in box.grids)
                {
                    if (slot.count>0 && slot.itemId!=outlet.ItemId || slot.filter>0 && slot.filter!=outlet.ItemId)
                    { mixed=true; break; }
                    if (slot.count>0 || slot.filter==outlet.ItemId) assigned=true;
                }
                if (assigned && !mixed) return true;
            }
            return false;
        }

        internal static double InletLimit(PlanetFactory factory, Box box)
        {
            var entity = factory.entityPool[box.Entity];
            var item = LDB.items.Select(entity.protoId);
            var shape = new BuildPreview { desc = item.prefabDesc, lpos = entity.pos, lrot = entity.rot };
            var grid = new BeltSurfaceGrid(factory.planet, entity.pos);
            int span = ResearchPort.Sockets(grid, entity.pos, entity.rot, item.prefabDesc.slotPoses, i => box.FreePort(factory, i))
                .Where(p => SurfaceSupply.OutsideFacility(grid.World(p.Tile), shape)).Select(p => p.Span).DefaultIfEmpty(0).Min();
            if (span == 0) return 0;
            return LDB.items.dataArray.Where(p => p != null && p.prefabDesc != null && p.prefabDesc.isInserter &&
                GameMain.history.ItemUnlocked(p.ID)).Select(p => LayoutPlanner.SorterPerMinute(p, span)).DefaultIfEmpty().Max();
        }

        // The owning job keeps this cursor until the first successful quote.
        internal sealed class Search : IAutomaticConstruction
        {
            private IEnumerator<AutoBuilder> steps;
            private readonly int limit;
            private AutoBuilder result;
            internal Search(IEnumerable<AutoBuilder> choices,int limit=64)
            {
                steps=choices.GetEnumerator();
                this.limit=limit;
            }

            public string Status { get { return "건설 부지와 연결 경로 조사 중"; } }
            public bool Complete { get { return steps==null; } }
            public void Tick()
            {
                if(steps==null) return;
                var actor=AutomationActor.Current;
                if(actor!=null && MuzzleClearance.WaitForGround(actor.factory)) return;
                long allowance=SearchBudget.Ticks(2);
                if(allowance<=0) return;
                long start=System.Diagnostics.Stopwatch.GetTimestamp();
                try
                {
                    for(int i=0;i<limit;i++)
                    {
                        bool more=steps.MoveNext();
                        if(more) result=steps.Current;
                        if(!more || result!=null) { Close(); return; }
                        if(System.Diagnostics.Stopwatch.GetTimestamp()-start>=allowance) return;
                    }
                }
                catch { Dispose(); throw; }
            }
            internal AutoBuilder Take()
            {
                var job=result;
                result=null;
                return job;
            }
            private void Close()
            {
                var cursor=steps;
                steps=null;
                if(cursor!=null) cursor.Dispose();
            }
            public void Dispose()
            {
                try { Close(); }
                finally { if(result!=null) Take().Dispose(); }
            }
        }

        internal static AutoBuilder ConnectDepot(Player player, int item, SurfaceOutlet[] outputs, SurfaceOutlet[] supplies, double rate = 0,
            HashSet<int> excludedBoxes = null)
        {
            return ConnectionCandidates(player,item,outputs,supplies,rate,excludedBoxes).FirstOrDefault(job=>job!=null);
        }
        internal static Search SearchDepot(Player player, int item, SurfaceOutlet[] outputs, SurfaceOutlet[] supplies, double rate = 0,
            HashSet<int> excludedBoxes = null)
        {
            return new Search(ConnectionCandidates(player,item,outputs,supplies,rate,excludedBoxes));
        }

        internal static IEnumerable<AutoBuilder> ConnectionCandidates(Player player, int item, SurfaceOutlet[] outputs,
            SurfaceOutlet[] supplies, double rate, HashSet<int> excludedBoxes)
        {
            return SurveyConnections(player,item,outputs,supplies,rate,excludedBoxes,null);
        }

        internal static IEnumerable<AutoBuilder> SurveyConnections(Player player,int item,SurfaceOutlet[] outputs,
            SurfaceOutlet[] supplies,double rate,HashSet<int> excludedBoxes,Action<Vector3,BuildPreview[]> watch)
        {
            var existing = Reserves(player.factory).FirstOrDefault(b => b.Item == item &&
                (excludedBoxes == null || !excludedBoxes.Contains(b.Entity)));
            if (existing != null)
                foreach (var job in SurveyBoxes(player,item,outputs,supplies,rate,watch,existing))
                {
                    yield return job;
                    if (job != null) yield break;
                }
            foreach (var job in SurveyBoxes(player,item,outputs,supplies,rate,watch))
            {
                yield return job;
                if (job != null) yield break;
            }
            throw new ProductionSiteUnavailable(LayoutPlanner.ItemName(item) + " 출력에서 보관함 입고 분류기까지 연결할 부지 또는 처리량이 부족합니다.");
        }

        internal static AutoBuilder PlanBox(Player player, int item, SurfaceOutlet[] known, SurfaceOutlet[] supplies = null, double minimumRate = 0,
            Box destination = null, bool carriedOnly = false)
        {
            return BoxCandidates(player,item,known,supplies,minimumRate,destination,carriedOnly)
                .FirstOrDefault(candidate => candidate != null);
        }

        // A null result is one unsuccessful attempt, not the end of the search.
        // Production chains can suspend this iterator between independent quotes.
        internal static IEnumerable<AutoBuilder> BoxCandidates(Player player, int item, SurfaceOutlet[] known,
            SurfaceOutlet[] supplies, double minimumRate, Box destination = null, bool carriedOnly = false)
        {
            return QuoteBoxes(player,item,known,supplies,minimumRate,destination,carriedOnly);
        }

        internal static IEnumerable<AutoBuilder> QuoteBoxes(Player player, int item, SurfaceOutlet[] known,
            SurfaceOutlet[] supplies, double minimumRate, Box destination = null, bool carriedOnly = false,
            Action<PowerOffer> fuelQuote=null, int targetGrid=0)
        {
            return SurveyBoxes(player,item,known,supplies,minimumRate,null,destination,carriedOnly,fuelQuote,targetGrid);
        }

        internal static IEnumerable<AutoBuilder> SurveyBoxes(Player player,int item,SurfaceOutlet[] known,
            SurfaceOutlet[] supplies,double minimumRate,Action<Vector3,BuildPreview[]> watch,Box destination=null,
            bool carriedOnly=false,Action<PowerOffer> fuelQuote=null,int targetGrid=0)
        {
            var planet = player.planetData;
            var store = LDB.items.Select(2101);
            if (store == null || !GameMain.history.ItemUnlocked(store.ID)) yield break;
            bool reserveOnly=AutomationActor.IsCompanion && minimumRate<=0;
            if (destination != null)
            {
                if (reserveOnly && destination.Supplied) yield break;
                var supply = new SurfaceSupply(planet, GameMain.history, supplies ?? known);
                foreach (var outlet in known.Where(o => o.ItemId == item && o.SelfFed && o.PerMinute > 0 &&
                    FactoryStock.PickupLoad(planet.factory, o.EntityId) == 0 &&
                    (!reserveOnly || !ReservePresent(planet.factory,o)))
                    .OrderBy(o => (o.Position - planet.factory.entityPool[destination.Entity].pos).sqrMagnitude))
                {
                    if(watch!=null) watch(outlet.Position,new[]{new BuildPreview {
                        lpos=planet.factory.entityPool[destination.Entity].pos }});
                    var link = supply.PlanBoxInlet(destination, outlet, minimumRate, supplies ?? known);
                    if (link != null)
                    {
                        if (!carriedOnly || link.CarriedConstructionBill()) { yield return link; yield break; }
                        link.Dispose();
                    }
                    yield return null;
                }
                yield break;
            }
            if (carriedOnly && player.package.GetItemCount(store.ID) == 0) yield break;
            var sorters = LDB.items.dataArray.Where(p => p != null && p.prefabDesc != null && p.prefabDesc.isInserter &&
                GameMain.history.ItemUnlocked(p.ID) && (!carriedOnly || player.package.GetItemCount(p.ID) > 0)).OrderBy(p => p.Grade).ToArray();
            if (sorters.Length == 0) yield break;
            if (reserveOnly) sorters=ReserveArms(player,sorters);
            float reach = player.mecha.buildArea - 2;
            var power = new SurfacePower(planet, GameMain.history);
            power.BeginPlacementSurvey();
            var candidates = known.Where(o => o.ItemId == item && o.SelfFed && o.PerMinute > 0 &&
                FactoryStock.PickupLoad(planet.factory, o.EntityId) == 0 &&
                (!reserveOnly || !ReservePresent(planet.factory,o))).OrderBy(o => (o.Position - player.position).sqrMagnitude).ToArray();
            Vector3 nearby;
            SurfaceWalkMap.Path escape;
            if (candidates.Length == 0 || !SurfaceGround.TryWorkOrigin(planet, player.position, candidates[0].Position, out nearby, out escape)) yield break;
            var map = SurfaceGround.Map(planet, nearby);
            map.BeginWorkSurvey();
            var boxFootprints = new Dictionary<Tuple<Vector3, Quaternion>, bool>();
            bool fuelDepot=AutomationActor.IsCompanion && ThermalFuelBudget.ThermalFuels.Contains(item);
            Func<AutoBuilder> fallback=null;
            int mostPads=-1, fuelChecks=0;
            Func<IEnumerable<BuildPreview>,bool> funded = parts => !carriedOnly ||
                parts.GroupBy(p=>p.item.ID).All(g=>g.Count() <= player.package.GetItemCount(g.Key));
            StationComponent receiver = null;
            var freight = planet.factory.transport != null && planet.factory.transport.stationCursor > 1
                ? FactoryStock.Freight(planet.factory) : null;
            Func<BuildPreview[], SurfaceOutlet, AutoBuilder> commission = (layout, outlet) =>
            {
                if(watch!=null) watch(outlet.Position,layout);
                if (!funded(layout)) return null;
                if (AutomationActor.IsCompanion && layout.Any(p => !SorterPlacement.CanPickAtEnd(p))) return null;
                var box = layout.Single(p => p.desc.isStorage);
                var footprint = Tuple.Create(box.lpos, box.lrot);
                bool fits;
                if (!boxFootprints.TryGetValue(footprint, out fits))
                    boxFootprints.Add(footprint, fits = SurfaceGround.FacilityFits(planet, box.desc, box.lpos, box.lrot));
                if (!fits || !LandingGround.Fits(planet.factory, layout)) return null;
                Func<Vector3, bool> inRange = pt => layout.All(b => (b.lpos - pt).sqrMagnitude <= reach * reach &&
                    (b.lpos2 - pt).sqrMagnitude <= reach * reach) && SurfaceSupply.OutsideFacility(pt, box, 0.8f);
                Vector3 stand; float walked;
                if (!map.TryApproach(box.lpos, 5f, out stand, out walked, inRange))
                {
                    if (inRange(nearby)) stand = nearby;
                    else
                    {
                        var path = map.FindWorkArea(box.lpos, reach, inRange);
                        if (path == null) return null;
                        stand = path.Points[path.Points.Length - 1];
                    }
                }
                long watts; int cost;
                double minimumPower = 1, stockRate = outlet.PerMinute, service, armRate;
                if (reserveOnly) stockRate=Math.Min(stockRate,layout.Where(a=>a.desc.isInserter && a.output==box)
                    .Sum(a=>LayoutPlanner.SorterPerMinute(a.item,a.parameters[0])));
                BuildPreview[] gridParts;
                if (power.ServesImportBox(receiver, layout, minimumRate, out service, out armRate) ||
                    power.ServesExistingDepot(layout,minimumRate,out service,out armRate))
                {
                    gridParts = new BuildPreview[0];
                    stockRate = Math.Min(stockRate, armRate);
                    minimumPower = Math.Max(0.1, minimumRate * service / armRate);
                }
                else gridParts = power.Plan(layout, box.lpos, stand, reach, out watts, out cost);
                if (gridParts == null || !funded(gridParts.Concat(layout))) return null;
                var proposal = gridParts.Concat(layout).ToArray();
                if(watch!=null) watch(outlet.Position,proposal);
                if (gridParts.Length > 0 && !LandingGround.Fits(planet.factory, proposal)) return null;
                Func<AutoBuilder> quote=()=>{
                    var job = new AutoBuilder(proposal, stand, LayoutPlanner.ItemName(item) +
                        " 전용 보관함 · 목표 " + Target(item) + "개", supplies ?? known, minimumPower, beltSource: outlet, stockBox: box, stockItem: item, stockRate: stockRate);
                    if (reserveOnly) job.OptionalReserve=outlet;
                    job.LeaveOverlap(escape);
                    return job;
                };
                if (fuelQuote!=null)
                {
                    if (SurfacePower.HasFuelPad(planet,box,proposal) && power.CoveredGrid(layout)==targetGrid &&
                        power.CanStartFuelLine(layout) && SurfacePower.JoinsOnly(planet.factory,gridParts,targetGrid))
                        fuelQuote(new PowerOffer(PhaseADecisions.Step.Fuel,proposal,stand,quote));
                    return null;
                }
                if(!fuelDepot) return quote();
                int pads=SurfacePower.FuelPads(planet,box,proposal,3);
                if(pads>mostPads) { mostPads=pads; fallback=quote; }
                return pads>=3 || ++fuelChecks>=12 ? fallback() : null;
            };
            foreach (var outlet in candidates)
            {
                receiver = freight == null ? null : freight.ReceiverForBelt(outlet.EntityId, item);
                Vector3 forward;
                if (!outlet.TryGetOpenDirection(planet.factory, out forward)) continue;
                var grid = new BeltSurfaceGrid(planet, outlet.Position, forward, true);
                Cell start; int heading;
                if (!grid.TryPort(outlet.Position, forward, out start, out heading)) continue;
                var terrain = new Dictionary<Cell, bool>();
                Func<Cell, bool> clear = cell =>
                {
                    bool open;
                    if (terrain.TryGetValue(cell, out open)) return open;
                    Vector3 tile = grid.World(cell);
                    open = SurfaceGround.CarriesBelt(planet, tile) &&
                        LandingGround.BeltFits(planet.factory, tile + tile.normalized * 0.4f, 0) &&
                        !ConstructionClearance.CheckSphere(tile + tile.normalized * 0.45f, 0.4f, (1 << (int)Layer.BuildingCollider) |
                            (1 << (int)Layer.Vein) | (1 << (int)Layer.Prebuild), QueryTriggerInteraction.Collide);
                    terrain[cell] = open;
                    return open;
                };
                // Try to preserve the measured output first. A slower collector can still stock an untimed depot.
                var targets = reserveOnly || minimumRate > 0 || outlet.PerMinute <= 0 ? new[] { minimumRate } : new[] { outlet.PerMinute, 0.0 };
                // An isolated vessel charger can consume the entire local generation budget.
                // Carry the cargo across the gap to power, without joining the two networks.
                var coverage = power.OverloadedAt(outlet.Position) ? power.DepotCoverage(outlet.Position, 2 * reach + 2,
                    sorters.Min(p => Math.Max(p.prefabDesc.workEnergyPerTick, p.prefabDesc.idleEnergyPerTick))) : null;
                if (coverage != null)
                {
                    var routes = PoweredDepotBelts(grid, grid.Cell(outlet.Position), start, heading, clear,
                        cell => coverage(grid.World(cell)));
                    foreach (var route in routes)
                    {
                        var belts = SurfaceSupply.MakeBelt(LDB.items.Select(outlet.BeltItem), null, route, grid);
                        belts[0].inputObjId = outlet.EntityId;
                        var direction = belts[belts.Length - 1].lpos - belts[belts.Length - 2].lpos;
                        foreach (var layout in DepotLayouts(planet, belts, direction, store, sorters, item, minimumRate, outlet.PerMinute))
                        {
                            if(watch!=null) watch(outlet.Position,layout);
                            var job = power.ExistingGridServes(layout) ? commission(layout, outlet) : null;
                            yield return job;
                            if (job != null) yield break;
                        }
                        if(watch!=null) watch(outlet.Position,belts);
                        yield return null;
                    }
                }
                foreach (double required in targets)
                foreach (var route in DepotBelts(grid, grid.Cell(outlet.Position), start, heading, clear))
                {
                    var belts = SurfaceSupply.MakeBelt(LDB.items.Select(outlet.BeltItem), null, route, grid);
                    Vector3 forwardAtTail = belts[belts.Length - 1].lpos - belts[belts.Length - 2].lpos;
                    belts[0].inputObjId = outlet.EntityId;
                    foreach (var layout in DepotLayouts(planet, belts, forwardAtTail, store, sorters, item, required, outlet.PerMinute))
                    {
                        var job = commission(layout, outlet);
                        yield return job;
                        if (job != null) yield break;
                    }
                    if(watch!=null) watch(outlet.Position,belts);
                    yield return null;
                }
            }
            // A building, water or a vein immediately beyond the last tile can block
            // a belt extension while leaving a working storage socket beside that tile.
            foreach (var outlet in candidates)
            {
                receiver = freight == null ? null : freight.ReceiverForBelt(outlet.EntityId, item);
                Vector3 forward;
                if (!outlet.TryGetOpenDirection(planet.factory, out forward)) continue;
                var belt = LDB.items.Select(outlet.BeltItem);
                var terminal = new BuildPreview { item = belt, desc = belt.prefabDesc, lpos = outlet.Position, lpos2 = outlet.Position };
                foreach (var proposed in DepotLayouts(planet, new[] { terminal }, forward, store, sorters, item, minimumRate, outlet.PerMinute))
                {
                    var layout = proposed.Where(part => part != terminal).ToArray();
                    foreach (var sorter in layout.Where(part => part.input == terminal))
                    {
                        sorter.input = null;
                        sorter.inputObjId = outlet.EntityId;
                    }
                    var job = commission(layout, outlet);
                    yield return job;
                    if (job != null) yield break;
                }
            }
            if(fallback!=null) yield return fallback();
        }

        internal static BuildPreview[] PlanProductDepot(PlanetData planet, BuildPreview[] production, int item,
            double rate, ItemProto store, ItemProto[] sorters)
        {
            return PlanProductDepot(planet,production,item,rate,store,sorters,null);
        }

        internal static BuildPreview[] PlanProductDepot(PlanetData planet,BuildPreview[] production,int item,
            double rate,ItemProto store,ItemProto[] sorters,Func<BuildPreview,bool> downstream)
        {
            if (store == null || sorters == null || sorters.Length == 0 || !(rate > 0)) return null;
            var tails = production.Where(p => p.desc.isBelt && p.output == null && p.outputObjId == 0 &&
                p.paramCount > 0 && p.parameters != null && p.parameters.Length != 0 && p.parameters[0] == item).Take(2).ToArray();
            // One warehouse quote must carry the entire specified flow. A split output
            // needs as many inlet connections as there are independent machines' lanes.
            if (tails.Length != 1 || rate > LayoutPlanner.BeltPerMinute(tails[0].item) + 0.0001) return null;
            var tail = tails[0];
            var lane = new List<BuildPreview> { tail };
            for (int i = 0; i < 4; i++)
            {
                var previous = production.FirstOrDefault(p => p.desc.isBelt && p.output == lane[0]);
                if (previous == null || lane.Contains(previous)) break;
                lane.Insert(0, previous);
            }
            if (lane.Count < 2) return null;
            Vector3 forward = (tail.lpos - lane[lane.Count - 2].lpos).normalized;
            var occupied = production.Select(p => new DepotFootprint(p)).ToArray();
            var grid = new BeltSurfaceGrid(planet, tail.lpos, forward, true);
            Cell start;
            int heading;
            var routes = Enumerable.Empty<Cell[]>();
            if (grid.TryPort(tail.lpos, forward, out start, out heading))
            {
                var terrain = new Dictionary<Cell, bool>();
                Func<Cell, bool> clear = cell =>
                {
                    bool usable;
                    if (terrain.TryGetValue(cell, out usable)) return usable;
                    Vector3 tile = grid.World(cell);
                    var area = new DepotFootprint(tile);
                    usable = !occupied.Any(area.Overlaps) && SurfaceGround.CarriesBelt(planet, tile) &&
                        LandingGround.BeltFits(planet.factory, tile + tile.normalized * 0.4f, 0) &&
                        !ConstructionClearance.CheckSphere(tile + tile.normalized * 0.45f, 0.4f, DepotObstacles, QueryTriggerInteraction.Collide);
                    return terrain[cell] = usable;
                };
                if (grid.Neighbors(grid.Cell(tail.lpos), start) && clear(start)) routes = new[] { new[] { start } };
                routes = routes.Concat(DepotBelts(grid, grid.Cell(tail.lpos), start, heading, clear).Take(12));
            }
            // Try the existing output lane first. Full planetary routing belongs to the
            // separate depot builder. Here each site quote only tests short outlet spurs.
            var tested = new Dictionary<Tuple<Vector3, Quaternion>, bool>();
            bool fuel=AutomationActor.IsCompanion && ThermalFuelBudget.ThermalFuels.Contains(item) &&
                GameMain.history.ItemUnlocked(ThermalFuelBudget.Plant);
            BuildPreview[] fallback=null;
            var pads=new HashSet<Tuple<Vector3,Quaternion>>();
            foreach (var route in new[] { new Cell[0] }.Concat(routes))
            {
                var spur = SurfaceSupply.MakeBelt(tail.item, null, route, grid);
                var pickup = lane.Concat(spur).ToArray();
                int last = pickup.Length - 1;
                Vector3 headingAtBox = (pickup[last].lpos - pickup[last - 1].lpos).normalized;
                int first = last - 1;
                while (first > 0 && Vector3.Dot(headingAtBox, (pickup[first].lpos - pickup[first - 1].lpos).normalized) > 0.9f) first--;
                pickup = pickup.Skip(first).ToArray();
                foreach (var proposed in DepotLayouts(planet, pickup, headingAtBox, store, sorters, item, rate, rate))
                {
                    var box = proposed[pickup.Length];
                    var key = Tuple.Create(box.lpos, box.lrot);
                    bool fits;
                    if (!tested.TryGetValue(key, out fits))
                    {
                        var shape = new DepotFootprint(box);
                        Vector3 ground;
                        fits = !occupied.Any(shape.Overlaps) && SurfaceGround.TryDry(planet, box.lpos, out ground) &&
                            SurfaceGround.FacilityFits(planet, box.desc, box.lpos, box.lrot) &&
                            !ConstructionClearance.CheckBox(shape.Center, box.desc.buildCollider.ext, box.lrot * box.desc.buildCollider.q,
                                1 << (int)Layer.Prebuild, QueryTriggerInteraction.Collide);
                        tested.Add(key, fits);
                    }
                    if (!fits || spur.Any(p => !SurfaceSupply.OutsideFacility(p.lpos, box, 0.4f))) continue;
                    var arms = proposed.Skip(pickup.Length + 1).ToArray();
                    if (downstream!=null && !arms.All(a=>downstream(a.input))) continue;
                    if (AutomationActor.IsCompanion && arms.Any(a => !SorterPlacement.CanPickAtEnd(a))) continue;
                    if (RemoteIndustry.Current!=null && RemoteIndustry.Current.GreenReceipt>0 &&
                        arms.Any(a=>!SorterRepair.StorageTap(a))) continue;
                    if (!DepotArmsFit(planet, arms, occupied, spur)) continue;
                    var option=spur.Concat(new[] { box }).Concat(arms).ToArray();
                    if(!fuel) return ConnectTail(tail,option);
                    if(fallback==null) fallback=option;
                    if(!pads.Add(key)) continue;
                    if(SurfacePower.HasFuelPad(planet,box,production.Concat(spur).Concat(arms).ToArray()))
                        return ConnectTail(tail,option);
                    if(pads.Count>=3) return ConnectTail(tail,fallback);
                }
            }
            return fallback==null ? null : ConnectTail(tail,fallback);
        }

        private static BuildPreview[] ConnectTail(BuildPreview tail,BuildPreview[] option)
        {
            if(option[0].desc.isBelt)
            {
                tail.output = option[0];
                tail.outputFromSlot = 0;
                tail.outputToSlot = 1;
                var terminal = option.TakeWhile(part=>part.desc.isBelt).Last();
                terminal.parameters = tail.parameters;
                terminal.paramCount = tail.paramCount;
                tail.parameters = new int[0];
                tail.paramCount = 0;
            }
            return option;
        }

        private const int DepotObstacles = (1 << (int)Layer.BuildingCollider) | (1 << (int)Layer.Vein) | (1 << (int)Layer.Prebuild);

        private static bool DepotArmsFit(PlanetData planet, BuildPreview[] arms, DepotFootprint[] occupied, BuildPreview[] spur)
        {
            var accepted = new List<DepotFootprint>();
            foreach (var arm in arms)
            {
                var shape = new DepotFootprint(arm);
                Vector3 ground;
                if (occupied.Any(p => p.Part != arm.input && shape.Overlaps(p)) ||
                    spur.Any(p => p != arm.input && shape.Overlaps(new DepotFootprint(p))) || accepted.Any(shape.Overlaps) ||
                    !SurfaceGround.TryDry(planet, arm.lpos2, out ground) ||
                    ConstructionClearance.CheckCapsule(arm.lpos + arm.lpos.normalized * 0.45f, arm.lpos2 + arm.lpos2.normalized * 0.45f,
                        0.16f, DepotObstacles, QueryTriggerInteraction.Collide)) return false;
                accepted.Add(shape);
            }
            return true;
        }

        // Ground-plane separating axes keep the quoted warehouse and sorter corridors
        // outside oriented machine footprints, including the unbuilt inlet and outlet lanes.
        private struct DepotFootprint
        {
            internal readonly BuildPreview Part;
            internal readonly Vector3 Center;
            private readonly Vector3 right, forward;
            private readonly float width, depth, radius;

            internal DepotFootprint(Vector3 tile)
            {
                Part = null; Center = tile;
                var rotation = Maths.SphericalRotation(tile, 0);
                right = rotation * Vector3.right; forward = rotation * Vector3.forward;
                width = depth = 0.38f; radius = 0.55f;
            }

            internal DepotFootprint(BuildPreview part)
            {
                Part = part;
                if (part.desc.isBelt)
                {
                    this = new DepotFootprint(part.lpos);
                    Part = part;
                    return;
                }
                Quaternion rotation;
                if (part.desc.isInserter)
                {
                    var length = part.lpos2 - part.lpos;
                    Center = (part.lpos + part.lpos2) * 0.5f;
                    var along = Vector3.ProjectOnPlane(length, Center.normalized);
                    rotation = along.sqrMagnitude > 0.0001f ? Quaternion.LookRotation(along, Center.normalized) : part.lrot;
                    width = 0.16f; depth = length.magnitude * 0.5f;
                }
                else
                {
                    var collider = part.desc.buildCollider;
                    Center = part.lpos + part.lrot * collider.pos;
                    rotation = part.lrot * collider.q;
                    width = collider.ext.x + 0.08f; depth = collider.ext.z + 0.08f;
                }
                right = rotation * Vector3.right; forward = rotation * Vector3.forward;
                radius = Mathf.Sqrt(width * width + depth * depth);
            }

            private float Project(Vector3 axis)
            {
                return width * Math.Abs(Vector3.Dot(right, axis)) + depth * Math.Abs(Vector3.Dot(forward, axis));
            }

            private bool Separated(DepotFootprint other, Vector3 axis, Vector3 delta)
            {
                return Math.Abs(Vector3.Dot(delta, axis)) >= Project(axis) + other.Project(axis);
            }

            internal bool Overlaps(DepotFootprint other)
            {
                Vector3 delta = other.Center - Center;
                float reach = radius + other.radius;
                Vector3 flat = Vector3.ProjectOnPlane(delta, Center.normalized);
                return flat.sqrMagnitude < reach * reach && !Separated(other, right, delta) &&
                    !Separated(other, forward, delta) && !Separated(other, other.right, delta) && !Separated(other, other.forward, delta);
            }
        }

        internal static IEnumerable<Cell[]> DepotBelts(BeltSurfaceGrid grid, Cell source, Cell start, int heading, Func<Cell, bool> clear)
        {
            var turns = new[] { 0, 1, 3 };
            if (grid.Neighbors(source, start) && clear(start))
                foreach (int turn in turns)
                {
                    var shortPath = new List<Cell> { start };
                    for (int i = 1; i <= 2; i++)
                    {
                        var last = shortPath[shortPath.Count - 1];
                        var tile = BeltSurfaceGrid.Step(last, (heading + turn) % 4);
                        if (!grid.Contains(tile) || !grid.Neighbors(last, tile) || !clear(tile)) break;
                        shortPath.Add(tile);
                        yield return shortPath.ToArray();
                    }
                }
            // A nearby box may be on the other side of a building or a vein. Search in
            // increasing belt cost, preserving the approach direction to each possible inlet.
            var queue = new Queue<KeyValuePair<Cell[], int>>();
            var reached = new HashSet<Cell>[4];
            for (int i = 0; i < 4; i++) reached[i] = new HashSet<Cell>();
            foreach (int turn in turns)
            {
                int direction = (heading + turn) % 4;
                Cell first = turn == 0 ? start : BeltSurfaceGrid.Step(source, direction);
                if (!grid.Contains(first) || !grid.Neighbors(source, first) || !clear(first)) continue;
                reached[direction].Add(first);
                queue.Enqueue(new KeyValuePair<Cell[], int>(new[] { first }, direction));
            }
            int examined = 0;
            while (queue.Count != 0 && examined++ < 384)
            {
                var step = queue.Dequeue();
                Cell[] path = step.Key;
                if (path.Length >= 2) yield return path;
                if (path.Length >= DepotBeltLimit) continue;
                var last = path[path.Length - 1];
                foreach (int turn in turns)
                {
                    int direction = (step.Value + turn) % 4;
                    Cell tile = BeltSurfaceGrid.Step(last, direction);
                    if (tile.Equals(source) || reached[direction].Contains(tile) || !grid.Contains(tile) ||
                        !grid.Neighbors(last, tile) || Array.IndexOf(path, tile) >= 0 || !clear(tile)) continue;
                    reached[direction].Add(tile);
                    var next = new Cell[path.Length + 1];
                    Array.Copy(path, next, path.Length);
                    next[path.Length] = tile;
                    queue.Enqueue(new KeyValuePair<Cell[], int>(next, direction));
                }
            }
        }

        private static IEnumerable<Cell[]> PoweredDepotBelts(BeltSurfaceGrid grid, Cell source, Cell start, int heading,
            Func<Cell, bool> clear, Func<Cell, bool> powered)
        {
            // Ordinary regional feeds use up to 64 belt segments. Search in installed-belt
            // cost order and quote a warehouse only where an existing grid can drive its arm.
            const int limit = 64;
            var queue = new Queue<Cell>();
            var parents = new Dictionary<Cell, Cell> { { source, source } };
            var turns = new[] { 0, 1, 3 };
            foreach (int turn in turns)
            {
                var cell = turn == 0 ? start : BeltSurfaceGrid.Step(source, (heading + turn) % 4);
                if (parents.ContainsKey(cell) || !grid.Contains(cell) || !grid.Neighbors(source, cell) || !clear(cell)) continue;
                parents.Add(cell, source);
                queue.Enqueue(cell);
            }
            for (int length = 1; length <= limit && queue.Count > 0; length++)
                for (int left = queue.Count; left > 0; left--)
                {
                    var cell = queue.Dequeue();
                    if (length >= 2 && powered(cell))
                    {
                        var route = new Cell[length];
                        var back = cell;
                        for (int i = length - 1; i >= 0; i--) { route[i] = back; back = parents[back]; }
                        yield return route;
                    }
                    if (length == limit) continue;
                    var before = parents[cell];
                    int forward = BeltRouting.Heading(cell.X - before.X, cell.Y - before.Y);
                    foreach (int turn in turns)
                    {
                        var next = BeltSurfaceGrid.Step(cell, (forward + turn) % 4);
                        if (parents.ContainsKey(next) || !grid.Contains(next) || !grid.Neighbors(cell, next) || !clear(next)) continue;
                        parents.Add(next, cell);
                        queue.Enqueue(next);
                    }
                }
        }

        // Optional buffers make no downstream rate promise. Price a single
        // arm that can ship now before opening another equipment factory.
        internal static ItemProto[] ReserveArms(Player player,ItemProto[] sorters)
        {
            if (sorters.Length<=1) return sorters;
            var carried=sorters.Where(s=>player.package.GetItemCount(s.ID)>0).ToArray();
            if (carried.Length>0) return carried;
            var stored=sorters.Where(s=>CollectableCount(player.factory,s.ID)>0).ToArray();
            return stored.Length>0 ? stored : new[]{sorters.OrderBy(s=>s.Grade).First()};
        }

        internal static IEnumerable<BuildPreview[]> DepotLayouts(PlanetData planet, BuildPreview[] belts, Vector3 forward,
            ItemProto store, ItemProto[] sorters, int item, double minimumRate, double sourceRate)
        {
            if (minimumRate<=0 && AutomationActor.IsCompanion) sorters=ReserveArms(AutomationActor.Current,sorters);
            Vector3 tile = belts[belts.Length - 1].lpos;
            var right = Vector3.Cross(tile.normalized, forward).normalized;
            foreach (Vector3 side in new[] { right, -right })
                for (int yaw = 0; yaw < 360; yaw += 90)
                    for (int slot = 0; slot < store.prefabDesc.slotPoses.Length; slot++)
                        foreach (float gap in new[] { 1.4f, 2.5f, 3f })
                        {
                            LaunchFeedPort port;
                            if (!LaunchFeedPort.TryPlace(planet, tile, side, store.prefabDesc.slotPoses[slot], yaw, gap, out port)) continue;
                            var box = new BuildPreview { item = store, desc = store.prefabDesc, lpos = port.Center, lpos2 = port.Center,
                                lrot = port.Rotation, lrot2 = port.Rotation, parameters = new int[0] };
                            if (belts.Any(b => !SurfaceSupply.OutsideFacility(b.lpos, box))) continue;
                            double goal = minimumRate > 0 ? minimumRate : sourceRate, capacity = 0;
                            var arms = new List<BuildPreview>();
                            var occupied = new HashSet<int>();
                            for (int i = belts.Length - 1; i >= 0; i--)
                            {
                                var belt = belts[i];
                                for (int socket = 0; socket < store.prefabDesc.slotPoses.Length; socket++)
                                {
                                    if (i == belts.Length - 1 && socket != slot || occupied.Contains(socket)) continue;
                                    Pose pose = store.prefabDesc.slotPoses[socket];
                                    Vector3 end = box.lpos + box.lrot * pose.position;
                                    Vector3 delta = end - belt.lpos;
                                    Vector3 direction = Vector3.ProjectOnPlane(delta, belt.lpos.normalized).normalized;
                                    float distance = delta.magnitude;
                                    if (distance < 0.93f || distance > 3.15f ||
                                        Vector3.Dot(direction, box.lrot * pose.forward) > -0.94f ||
                                        Math.Abs(Vector3.Dot(direction, forward.normalized)) > 0.34f) continue;
                                    int span = Math.Max(1, Mathf.RoundToInt(distance + 0.3f));
                                    var sorter = sorters.FirstOrDefault(p => LayoutPlanner.SorterPerMinute(p, span) + capacity + 0.0001 >= goal)
                                        ?? sorters.OrderBy(p => p.prefabDesc.inserterSTT).First();
                                    var rotation = Quaternion.LookRotation(direction, belt.lpos.normalized);
                                    arms.Add(new BuildPreview { item = sorter, desc = sorter.prefabDesc, lpos = belt.lpos, lpos2 = end,
                                        lrot = rotation, lrot2 = rotation, input = belt, output = box, inputFromSlot = -1, inputToSlot = 1,
                                        outputToSlot = socket, filterId = item, parameters = new[] { span }, paramCount = 1 });
                                    occupied.Add(socket);
                                    capacity += LayoutPlanner.SorterPerMinute(sorter, span);
                                    break;
                                }
                                if (capacity + 0.0001 >= goal || minimumRate<=0 && AutomationActor.IsCompanion && arms.Count>0) break;
                            }
                            if (arms.Count > 0 && capacity + 0.0001 >= minimumRate)
                                yield return belts.Concat(new[] { box }).Concat(arms).ToArray();
                        }
        }

        internal static long Target(int item)
        {
            var box = LDB.items.Select(2101).prefabDesc;
            return (long)box.storageCol * box.storageRow * LDB.items.Select(item).StackSize;
        }
    }
}
