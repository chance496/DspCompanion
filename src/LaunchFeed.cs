using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Cell = DspLayoutPlanner.BeltRouting.Cell;

namespace DspLayoutPlanner
{
    // Extend a verified ammunition outlet and place each launcher beside its own pickup tile.
    internal sealed class LaunchFeed
    {
        private readonly PlanetData planet;
        private readonly Player player;
        private readonly LaunchSite sky;
        private readonly SurfacePower power;
        private readonly ItemProto launcher;
        private readonly int ammo;
        private readonly long demand;
        private readonly double installedRate;
        private Dictionary<int,double> existingLaunchers = new Dictionary<int,double>();
        private HashSet<int> reservedSources = new HashSet<int>();
        private double absorption;
        internal int MaxMachines=int.MaxValue;
        internal bool Joint, CampaignPads;
        private int blockedTime, blockedRank, blockedFunding, blockedSite;
        private readonly List<Action> reversePads=new List<Action>();
        internal sealed class Failures
        {
            private readonly Dictionary<Tuple<int,int,int,Vector3,int,int>,long> until=
                new Dictionary<Tuple<int,int,int,Vector3,int,int>,long>();
            internal void Reject(Tuple<int,int,int,Vector3,int,int> key,long tick)
            {
                if (key==null) return;
                if (until.Count>=64) until.Remove(until.OrderBy(p=>p.Value).First().Key);
                until[key]=tick+1800;
            }
            internal bool Blocked(Tuple<int,int,int,Vector3,int,int> key,long tick)
            {
                long end;
                return key!=null && until.TryGetValue(key,out end) && tick>=end-1800 && tick<end;
            }
        }
        internal Failures FailedSites;

        internal static int GridAt(PlanetFactory f,Vector3 point)
        {
            var power=f.powerSystem;
            int grid=0;
            for (int i=1;i<power.nodeCursor;i++)
            {
                var n=power.nodePool[i];
                if (n.id!=i || n.networkId<=0 || n.networkId>=power.netCursor ||
                    n.entityId<=0 || n.entityId>=f.entityCursor || f.entityPool[n.entityId].id!=n.entityId ||
                    (f.entityPool[n.entityId].pos-point).sqrMagnitude>n.coverRadius*n.coverRadius) continue;
                if (grid!=0 && grid!=n.networkId) return 0;
                grid=n.networkId;
            }
            return grid;
        }
        internal bool ReadyKitsOnly { get; set; }
        internal Func<long> RemainingDemand { get; set; }
        private readonly Dictionary<int,long> readyKits = new Dictionary<int,long>();
        private readonly ItemProto[] sorters;
        private ConstructionBudget budget;
        private double bestTime = double.PositiveInfinity;
        private LaunchSite.Plan best, unverified;
        private int ports, pairs, near, powered, clear;
        internal bool NoPoweredSite { get { return near>0 && powered==0; } }
        internal bool NoPair { get { return ports>0 && pairs==0; } }
        private double unverifiedTime = double.PositiveInfinity;
        // Ordinary ground-facility placement blocks veins and built or planned facilities.
        // Vegetation is cleared by the native construction step.
        private const int Occupied = (1 << (int)Layer.BuildingCollider) | (1 << (int)Layer.BuildPreview) |
            (1 << (int)Layer.Prebuild) | (1 << (int)Layer.Vein);

        internal static bool GroundFits(PlanetData planet, PrefabDesc desc, Vector3 position, Quaternion rotation)
        {
            if (planet==null || !MuzzleClearance.Fits(planet.factory,desc,position,rotation)) return false;
            if (!LandingGround.FacilityFits(planet.factory,desc,position,rotation)) return false;
            var collider=desc.buildCollider;
            return !ConstructionClearance.CheckBox(position+rotation*collider.pos,collider.ext,rotation*collider.q,Occupied,QueryTriggerInteraction.Collide) &&
                SurfaceGround.SupportsFacility(planet,desc,position,rotation);
        }

        internal PowerSimulation.Margin MissingGeneration;
        internal LaunchFeed(Player player, LaunchSite sky, ItemProto launcher, int ammo, long demand, double installedRate = 0)
        {
            this.player = player;
            this.planet = player.planetData;
            this.sky = sky;
            this.launcher = launcher;
            this.ammo = ammo;
            this.demand = demand;
            this.installedRate = installedRate;
            if (installedRate > 0) bestTime = demand / installedRate;
            power = new SurfacePower(planet, GameMain.history);
            var industry=RemoteIndustry.Current;
            if (AutomationActor.IsCompanion && industry!=null && industry.Scaling && industry.Campaign!=null &&
                industry.Campaign.Local(planet.factory) && GameMain.history.TechUnlocked(1522))
                power.Phase=industry.Campaign;
            sorters = LDB.items.dataArray.Where(i => i != null && i.prefabDesc != null && i.prefabDesc.isInserter &&
                i.prefabDesc.inserterSTT > 0 && GameMain.history.ItemUnlocked(i.ID)).OrderBy(i => i.Grade).ToArray();
        }

        private sealed class Feed
        {
            internal SurfaceOutlet Outlet;
            internal MallStock.Box Box;
            internal ResearchPort.Endpoint Port;
            internal ItemProto Belt, ExportSorter;
            internal Vector3 Position;
            internal double Rate;
            internal double Shared, Inlet, Prior;
            internal int Stock;
            internal bool Dedicated;
        }

        internal void SetExisting(Dictionary<int,double> launchers, HashSet<int> reserved, double absorptionMinutes)
        {
            existingLaunchers = launchers;
            reservedSources = reserved;
            absorption = absorptionMinutes;
        }

        // Accept a shared warehouse only when every export is a separate one-way belt
        // serving known launchers. Mixed lanes, junctions, and external consumers retain
        // the ordinary warehouse reservation. All inventory on a proven circuit is one pool.
        internal static bool DedicatedExports(PlanetFactory factory, MallStock.Box box, int ammo, int launcher,
            Dictionary<int,double> existingLaunchers, ILookup<int,InserterComponent> pickups,
            ILookup<int,InserterComponent> deposits, out double shared)
        {
            shared = 0;
            if (box.Exports == 0) return true;
            var belts = factory.cargoTraffic;
            var targets = new HashSet<int>();
            var arms = pickups[box.Entity].ToArray();
            if (arms.Length != box.Exports) return false;
            foreach (var output in arms)
            {
                if (output.bidirectional || output.filter != 0 && output.filter != ammo ||
                    output.insertTarget <= 0 || output.insertTarget >= factory.entityCursor) return false;
                int previous = 0, belt = factory.entityPool[output.insertTarget].beltId;
                if (belt <= 0) return false;
                int before = targets.Count;
                for (int steps = 0; belt > 0; steps++)
                {
                    if (steps >= belts.beltCursor || belt >= belts.beltCursor) return false;
                    var segment = belts.beltPool[belt];
                    if (segment.id != belt || segment.entityId <= 0 || segment.entityId >= factory.entityCursor ||
                        factory.entityPool[segment.entityId].beltId != belt || segment.leftInputId>0 || segment.rightInputId>0 ||
                        segment.backInputId != previous || deposits[segment.entityId].Any(a => a.id != output.id)) return false;
                    foreach (var arm in pickups[segment.entityId])
                    {
                    if (arm.bidirectional || arm.filter != 0 && arm.filter != ammo || !existingLaunchers.ContainsKey(arm.insertTarget) ||
                        launcher>0 && factory.entityPool[arm.insertTarget].protoId != launcher) return false;
                        targets.Add(arm.insertTarget);
                    }
                    bool isOutput; int other, slot;
                    factory.ReadObjectConn(segment.entityId,0,out isOutput,out other,out slot);
                    if (isOutput && other != 0 && (other<0 || other>=factory.entityCursor || factory.entityPool[other].beltId<=0)) return false;
                    previous = belt;
                    belt = segment.outputId;
                }
                if (targets.Count == before) return false;
            }
            shared = targets.Sum(id => existingLaunchers[id]);
            return true;
        }

        // Once all structural points have arrived, frame production no longer
        // needs the whole sail buffer. Keep a stack and recheck every consumer
        // on pickup. Leave normal factory and mixed-lane reservations intact.
        internal static int SurplusSails(PlanetFactory f,MallStock.Box box,bool structureComplete)
        {
            const int sail=1501,component=1502;
            if(!structureComplete || box.Item!=sail || box.Exports==0 || box.UnfilteredExport) return 0;
            var store=box.Find(f);
            if(store==null) return 0;
            int spare=store.GetItemCount(sail)-LDB.items.Select(sail).StackSize;
            if(FactoryStock.Foreign(f,box.Entity)) spare=Math.Min(spare,box.PickupCount(f));
            if(spare<=0) return 0;
            var sys=f.factorySystem;
            if(sys==null || sys.assemblerPool==null || sys.inserterPool==null || f.entityPool==null) return 0;
            var frames=new Dictionary<int,double>();
            for(int i=1;i<sys.assemblerCursor;i++)
            {
                var a=sys.assemblerPool[i];
                if(a.id!=i || a.entityId<=0 || a.entityId>=f.entityCursor || f.entityPool[a.entityId].assemblerId!=i ||
                    a.recipeExecuteData==null || a.recipeExecuteData.products==null || a.recipeExecuteData.requires==null ||
                    a.recipeExecuteData.products.Length!=1 || a.recipeExecuteData.products[0]!=component ||
                    !a.recipeExecuteData.requires.Contains(sail)) continue;
                frames[a.entityId]=0;
            }
            if(frames.Count==0) return 0;
            var arms=sys.inserterPool.Take(sys.inserterCursor).Where(a=>a.id>0).ToArray();
            double unused;
            return DedicatedExports(f,box,sail,0,frames,arms.ToLookup(a=>a.pickTarget),
                arms.ToLookup(a=>a.insertTarget),out unused) ? spare : 0;
        }

        // A survey may expose the last belt of a working launcher row as an open outlet.
        // Follow physical connections to reserve that belt, its export chest and any other
        // discharge from the same ammunition machine before pricing another row.
        internal static HashSet<int> AllocatedFeeds(PlanetFactory factory, int type, int ammo)
        {
            var reserved = new HashSet<int>();
            var pending = new Queue<int>();
            var connections = new Dictionary<int,List<int>>();
            Action<int,int> link = (a,b) =>
            {
                List<int> neighbors;
                if (!connections.TryGetValue(a, out neighbors)) connections.Add(a, neighbors = new List<int>());
                neighbors.Add(b);
            };
            var system = factory.factorySystem;
            for (int i = 1; i < system.inserterCursor; i++)
            {
                var arm = system.inserterPool[i];
                if (arm.id != i || arm.pickTarget <= 0 || arm.pickTarget >= factory.entityCursor ||
                    arm.insertTarget <= 0 || arm.insertTarget >= factory.entityCursor || arm.filter != 0 && arm.filter != ammo) continue;
                var from = factory.entityPool[arm.pickTarget]; var to = factory.entityPool[arm.insertTarget];
                if (from.id != arm.pickTarget || to.id != arm.insertTarget) continue;
                if (to.protoId == type && (from.beltId > 0 || from.storageId > 0)) pending.Enqueue(from.id);
                bool container = from.storageId > 0 && to.beltId > 0 || from.beltId > 0 && to.storageId > 0;
                if (!container)
                {
                    if (from.assemblerId <= 0 || to.beltId <= 0) continue;
                    var recipe = LDB.recipes.Select(system.assemblerPool[from.assemblerId].recipeId);
                    if (recipe == null || !recipe.Results.Contains(ammo)) continue;
                }
                link(from.id,to.id); link(to.id,from.id);
            }
            var belts = factory.cargoTraffic;
            var transport = factory.transport;
            if (transport != null)
                for (int i = 1; i < transport.stationCursor; i++)
                {
                    var station = transport.stationPool[i];
                    if (station == null || station.id != i || station.slots == null || station.storage == null ||
                        station.entityId <= 0 || station.entityId >= factory.entityCursor ||
                        factory.entityPool[station.entityId].stationId != i) continue;
                    foreach (var slot in station.slots)
                    {
                        if (slot.dir != IODir.Output || slot.storageIdx <= 0 || slot.storageIdx > station.storage.Length ||
                            station.storage[slot.storageIdx - 1].itemId != ammo || slot.beltId <= 0 || slot.beltId >= belts.beltCursor ||
                            belts.beltPool[slot.beltId].id != slot.beltId) continue;
                        int beltEntity = belts.beltPool[slot.beltId].entityId;
                        if (beltEntity <= 0 || beltEntity >= factory.entityCursor || factory.entityPool[beltEntity].beltId != slot.beltId) continue;
                        link(beltEntity, station.entityId); link(station.entityId, beltEntity);
                    }
                }
            while (pending.Count > 0)
            {
                int id = pending.Dequeue();
                if (!reserved.Add(id)) continue;
                List<int> neighbors;
                if (connections.TryGetValue(id, out neighbors))
                    foreach (int entity in neighbors) pending.Enqueue(entity);
                int beltId = factory.entityPool[id].beltId;
                if (beltId <= 0 || beltId >= belts.beltCursor) continue;
                var belt = belts.beltPool[beltId];
                if (belt.id != beltId) continue;
                foreach (int neighbor in new[] { belt.outputId, belt.backInputId, belt.leftInputId, belt.rightInputId })
                    if (neighbor > 0 && neighbor < belts.beltCursor && belts.beltPool[neighbor].id == neighbor)
                    {
                        int next = belts.beltPool[neighbor].entityId;
                        if (next > 0 && next < factory.entityCursor && factory.entityPool[next].beltId == neighbor) pending.Enqueue(next);
                    }
            }
            return reserved;
        }

        internal LaunchSite.Plan Find(IEnumerable<SurfaceOutlet> outputs, IEnumerable<MallStock.Box> boxes, SurfaceOutlet[] budgetSources = null)
        {
            if (sorters.Length == 0 || launcher.prefabDesc.slotPoses == null) return null;
            var known = outputs.ToArray();
            var owner=RemoteIndustry.Current;
            var local=CampaignPads && owner!=null && owner.ScalingSupply ? owner.LocalRoutes : null;
            budget = new ConstructionBudget(player, new SurfaceSupply(planet, GameMain.history, budgetSources ?? known));
            foreach (var source in known.Where(o => o.ItemId == ammo && PlayerStock.CanConnect(planet.factory,o.EntityId,ammo) && o.PerMinute > 0 && !o.Finite && o.SelfFed &&
                FactoryStock.PickupLoad(planet.factory, o.EntityId) == 0 && FactoryStock.Available(planet.factory, o))
                .GroupBy(o => o.EntityId).Select(g => g.First())
                .OrderByDescending(o=>local!=null && local.LaunchOutput(planet.factory,o)).ThenByDescending(o => o.PerMinute)
                .ThenBy(o => (player.position - o.Position).sqrMagnitude))
            {
                Vector3 forward;
                if (!source.TryGetOpenDirection(planet.factory, out forward)) continue;
                var grid = new BeltSurfaceGrid(planet, source.Position, forward);
                Cell start;
                int heading;
                if (!grid.TryPort(source.Position, forward, out start, out heading)) continue;
                var feed = new Feed { Outlet = source, Position = source.Position, Rate = source.PerMinute, Belt = LDB.items.Select(source.BeltItem) };
                if (CampaignPads) reversePads.Add(()=>SearchPads(feed,grid,start,heading));
                if (!Joint && Finish(feed,0,0) <= absorption + 0.0001) continue;
                bool pad=local!=null && local.LaunchOutput(planet.factory,source);
                foreach (int turn in new[] { 0, 1, 3 })
                {
                    Search(feed, grid, start, (heading + turn) % 4);
                    if (turn==0 && pad && best!=null && best.Source==source && best.Launchers!=null)
                    {
                        Debug.Log("DSP Layout Planner site search: launch pad tick="+GameMain.gameTick+
                            " item="+ammo+" belt="+source.EntityId+" units="+best.Launchers.Length);
                        return best;
                    }
                }
                if (best == null || sky.Complement)
                    foreach (int turn in new[] { 0, 1, 3 })
                        SearchBends(feed,grid,start,(heading+turn)%4);
            }
            var belts = LDB.items.dataArray.Where(p => p != null && p.prefabDesc != null && p.prefabDesc.isBelt &&
                GameMain.history.ItemUnlocked(p.ID)).OrderBy(p => p.Grade).ToArray();
            if (belts.Length == 0) return best ?? unverified;
            var system = planet.factory.factorySystem;
            if (system == null || system.inserterPool == null) return best ?? unverified;
            var connected = system.inserterPool.Take(system.inserterCursor).Where(a => a.id > 0).ToArray();
            var pickups = connected.ToLookup(a => a.pickTarget);
            var deposits = connected.ToLookup(a => a.insertTarget);
            foreach (var box in boxes.GroupBy(b=>b.Entity).Select(g=>g.First()))
            {
                if(!PlayerStock.CanConnect(planet.factory,box.Entity,ammo)) continue;
                var entity = planet.factory.entityPool[box.Entity];
                var desc = LDB.items.Select(entity.protoId).prefabDesc;
                var grid = new BeltSurfaceGrid(planet, entity.pos);
                double shared;
                bool dedicated = DedicatedExports(planet.factory,box,ammo,launcher.ID,existingLaunchers,pickups,deposits,out shared);
                if (reservedSources.Contains(box.Entity) && (!dedicated || box.Exports==0)) continue;
                double inlet = FactoryStock.RefillRate(planet.factory, box.Entity);
                if (!dedicated) inlet=box.SpareExport(inlet);
                var store = box.Find(planet.factory);
                if (store==null) continue;
                int count = dedicated ? store.GetItemCount(ammo) : 0;
                double beltRate = LayoutPlanner.BeltPerMinute(belts[belts.Length-1]);
                double incoming = dedicated && count>0 ? beltRate : inlet;
                foreach (var port in ResearchPort.Sockets(grid, entity.pos, entity.rot, desc.slotPoses, i => box.FreePort(planet.factory, i)))
                {
                    double rate;
                    // The dedicated circuit is bounded by its launches and its single supply balance.
                    // Mixed-consumer circuits still reserve the new arm's maximum physical draw.
                    var arm = SelectExport(dedicated ? new MallStock.Box() : box, sorters, port.Span, incoming, beltRate, out rate);
                    if (arm == null || rate <= 0) continue;
                    var feed = new Feed { Box = box, Port = port, Position = entity.pos, Rate = rate,
                        Dedicated=dedicated, Stock=count, Inlet=inlet, Shared=shared, Prior=Math.Max(0,installedRate-shared),
                        ExportSorter = arm,
                        Belt = belts.First(b => LayoutPlanner.BeltPerMinute(b) + 0.0001 >= rate) };
                    if (!Joint && Finish(feed,0,0) <= absorption + 0.0001) continue;
                    if (Finish(feed,rate,0) >= bestTime && !sky.Complement) continue;
                    if (CampaignPads)
                    {
                        var outlet=port;
                        reversePads.Add(()=>SearchPads(feed,grid,outlet.Tile,outlet.Heading));
                    }
                    Search(feed, grid, port.Tile, port.Heading);
                    if (best==null || sky.Complement) SearchBends(feed,grid,port.Tile,port.Heading);
                }
            }
            if (CampaignPads && best==null)
                foreach (var seek in reversePads)
                {
                    seek();
                    if (best!=null) break;
                }
            if(Debug.unityLogger.logEnabled) Debug.Log("DSP Layout Planner site search: launch="+launcher.ID+
                " outlets="+known.Count(o=>o.ItemId==ammo)+" ports="+ports+" pairs="+pairs+
                " near="+near+" power="+powered+" clear="+clear+
                " rate="+(best!=null?best.Rate:unverified!=null?unverified.Rate:0)+
                " finish="+blockedTime+" rank="+blockedRank+" funding="+blockedFunding+" site="+blockedSite);
            return best ?? unverified;
        }

        // A finite consignment may have no direct route out of its workshop.
        // Quote the shortest independent conveyor with a paid pickup arm.
        // Its head will be filled from the worker's actual package.
        internal LaunchSite.Plan FindDrop(SurfaceOutlet[] known,int units)
        {
            if (!AutomationActor.IsCompanion || units<=0 || demand>units || sorters.Length==0 ||
                launcher.prefabDesc.slotPoses==null || installedRate>0 || Joint) return null;
            var belt=LDB.items.dataArray.Where(p=>p!=null && p.prefabDesc!=null && p.prefabDesc.isBelt &&
                GameMain.history.ItemUnlocked(p.ID)).OrderBy(p=>p.Grade).FirstOrDefault();
            if (belt==null) return null;
            MaxMachines=1;
            budget=new ConstructionBudget(player,new SurfaceSupply(planet,GameMain.history,known));
            var bearing=Maths.SphericalRotation(player.position,0);
            const int samples=1800;
            var feed=new Feed { Belt=belt, Rate=LayoutPlanner.BeltPerMinute(belt), Stock=units, Dedicated=true };
            for (int i=0;i<samples && best==null && unverified==null && near<80;i++)
            {
                var origin=SurfaceGround.DistantPad(bearing,planet.realRadius,i,samples);
                var grid=new BeltSurfaceGrid(planet,origin);
                var start=new Cell(0,0);
                feed.Position=grid.World(start);
                if (!SupplyRow.FreeTile(planet,feed.Position,new List<BuildPreview>())) continue;
                for (int h=0;h<4 && best==null && unverified==null;h++) Search(feed,grid,start,h);
            }
            Debug.Log("DSP Layout Planner site search: drop survey tick="+GameMain.gameTick+
                " type="+launcher.ID+" pairs="+pairs+" near="+near+" power="+powered+" clear="+clear);
            return best ?? unverified;
        }

        internal static ItemProto SelectExport(MallStock.Box box, ItemProto[] sorters, int span,
            double available, double beltRate, out double rate)
        {
            rate = 0;
            ItemProto selected = null;
            foreach (var arm in sorters)
            {
                if (!SurfaceSupply.CanShareBox(box, arm, span, available)) continue;
                double delivered = Math.Min(Math.Min(available, beltRate), LayoutPlanner.SorterPerMinute(arm, span));
                if (delivered <= rate) continue;
                selected = arm;
                rate = delivered;
            }
            return selected;
        }

        // Begin at the pad. The last two cells must present the correct
        // orthogonal pickup axis. A reverse search fixes the heading at BOTH
        // ends. Keep the whole directed row within SourceIntact's link limit.
        internal static Cell[] PadRoute(Cell tap,int direction,Cell start,int heading,
            Func<Cell,bool> open,Func<Cell,Cell,bool> adjacent)
        {
            if (tap.Distance(start)>31 || !open(tap) || !open(start)) return null;
            var reverse=BeltRouting.Find(tap,direction^2,start,heading^2,open,512,adjacent);
            if (reverse==null || reverse.Length<2 || reverse.Length>32 ||
                reverse.Distinct().Count()!=reverse.Length) return null;
            Array.Reverse(reverse);
            return reverse;
        }

        private void SearchPads(Feed source,BeltSurfaceGrid grid,Cell start,int heading)
        {
            if (MaxMachines<1 || source.Box==null && source.Outlet==null ||
                source.Box!=null && !source.Box.FreePort(planet.factory,source.Port.Slot)) return;
            float reach=player.mecha.buildArea-2;
            var empty=new List<BuildPreview>();
            if (!SupplyRow.FreeTile(planet,grid.World(start),empty)) return;
            int attempts=0;
            // Rotate a short radial survey around each live export. A pad on
            // the far side of a blockage need not lie on a one-bend corridor.
            foreach (int radius in new[]{6,10,15,20,24,28})
            for (int j=0;j<16;j++)
            {
                float angle=j*Mathf.PI/8;
                var tap=new Cell(start.X+Mathf.RoundToInt(radius*Mathf.Cos(angle)),
                    start.Y+Mathf.RoundToInt(radius*Mathf.Sin(angle)));
                if (!grid.Contains(tap) || tap.Distance(start)>31) continue;
                var end=grid.World(tap);
                if ((end-source.Position).magnitude>reach*1.7f || !SupplyRow.FreeTile(planet,end,empty)) continue;
                for (int h=0;h<4;h++)
                {
                    var axis=grid.World(BeltSurfaceGrid.Step(tap,h))-end;
                    var side=Vector3.Cross(end.normalized,axis).normalized;
                    foreach (int sign in new[]{1,-1})
                    {
                        BuildPreview unit,arm;
                        if (!SupplyRow.TryPair(planet,launcher,sorters[0],ammo,end,side*sign,
                            new List<Cell>{tap},grid,empty,out unit,out arm)) continue;
                        if (++attempts>12) return;
                        pairs++;
                        var window=sky.Evaluate(unit.lpos,launcher.prefabDesc,1);
                        if (window.Shots<=0) continue;
                        var machines=new List<BuildPreview>{unit};
                        var path=PadRoute(tap,h,start,heading,c=>grid.Contains(c) &&
                            (grid.World(c)-source.Position).sqrMagnitude<=2.89f*reach*reach &&
                            SupplyRow.FreeTile(planet,grid.World(c),machines),grid.Neighbors);
                        if (path==null) continue;
                        foreach (var sorter in sorters)
                        {
                            arm.item=sorter; arm.desc=sorter.prefabDesc;
                            double rate=Math.Min(LayoutPlanner.SorterPerMinute(sorter,arm.parameters[0]),
                                window.Shots*3600d/sky.WindowTicks);
                            Consider(source,grid,path.ToList(),machines,new List<BuildPreview>{arm},
                                new List<int>{path.Length-1},new List<int>{window.Orbit},rate,reach);
                            if (best!=null) return;
                        }
                    }
                }
            }
        }

        private void SearchBends(Feed feed,BeltSurfaceGrid grid,Cell start,int heading)
        {
            foreach (int distance in new[] {4,8,12,16,24})
                foreach (int bend in new[] {1,3}) Search(feed,grid,start,heading,distance,bend);
        }

        private void Search(Feed source, BeltSurfaceGrid grid, Cell cell, int heading, int bendAfter = 0, int bend = 0)
        {
            ports++;
            var cells = new List<Cell>();
            var machines = new List<BuildPreview>();
            var arms = new List<BuildPreview>();
            var taps = new List<int>();
            var orbits = new List<int>();
            double capacity = 0;
            float reach = player.mecha.buildArea - 2;
            bool drop=source.Box==null && source.Outlet==null;
            for (int i = 0; i < (drop ? 3 : 32) && grid.Contains(cell); i++, cell = BeltSurfaceGrid.Step(cell, heading))
            {
                if (bendAfter > 0 && i == bendAfter) heading = (heading + bend) % 4;
                Vector3 belt = grid.World(cell);
                if ((belt-source.Position).magnitude>1.7f*reach || !SupplyRow.FreeTile(planet,belt,machines)) break;
                cells.Add(cell);
                if (i == 0 && source.Box != null || drop && i<2) continue;
                Vector3 along = grid.World(BeltSurfaceGrid.Step(cell, heading)) - belt;
                Vector3 side = Vector3.Cross(belt.normalized, along).normalized;
                foreach (float sign in new[] { 1f, -1f })
                {
                    BuildPreview machine, arm;
                    if (!SupplyRow.TryPair(planet,launcher,sorters[0],ammo,belt, side * sign, cells, grid, machines, out machine, out arm)) continue;
                    pairs++;
                    LaunchSite.Plan window = sky.Evaluate(machine.lpos, launcher.prefabDesc, 1);
                    if (window.Shots <= 0) continue;
                    double rate = Math.Min(LayoutPlanner.SorterPerMinute(arm.item, arm.parameters[0]), window.Shots * 3600.0 / sky.WindowTicks);
                    machines.Add(machine);
                    arms.Add(arm);
                    taps.Add(i);
                    orbits.Add(window.Orbit);
                    capacity += rate;
                    Consider(source, grid, cells, machines, arms, taps, orbits, capacity, reach);
                    if (machines.Count>=MaxMachines) return;
                    if (!sky.Complement && best != null && best.Launchers[0] == machines[0] && best.Rate >= source.Rate) return;
                    // A single belt cell can have only one sorter per side. Each new arm gets a separate tile.
                    break;
                }
            }
        }

        // Count the launchers a chest that is still on paper can feed, one
        // row after the other, with the rest of its workshop in place.
        internal static int Rows(PlanetData planet,BuildPreview chest,BuildPreview[] workshop,int ammo,int wanted)
        {
            for (int n=0;n<wanted;n++)
            {
                var row=OpenExit(planet,chest,workshop,ammo);
                if (row==null) return n;
                workshop=workshop.Concat(row).ToArray();
            }
            return wanted;
        }

        // Try the corridors of Search. The live survey repeats every check
        // once the chest stands, including sky, power and price.
        private static BuildPreview[] OpenExit(PlanetData planet,BuildPreview chest,BuildPreview[] workshop,int ammo)
        {
            var history=GameMain.history;
            var items=LDB.items.dataArray.Where(p=>p!=null && p.prefabDesc!=null).ToArray();
            var unit=items.FirstOrDefault(p=>LauncherCargo(p.ID,ammo));
            var arms=items.Where(p=>p.prefabDesc.isInserter && history.ItemUnlocked(p.ID)).OrderBy(p=>p.Grade).ThenBy(p=>p.ID).ToArray();
            var lane=items.Where(p=>p.prefabDesc.isBelt && history.ItemUnlocked(p.ID)).OrderBy(p=>p.Grade).FirstOrDefault();
            if (unit==null || unit.prefabDesc.slotPoses==null || arms.Length==0 || lane==null || chest.desc.slotPoses==null) return new BuildPreview[0];
            var machines=workshop.Where(p=>!p.desc.isBelt && !p.desc.isInserter).ToList();
            var belts=workshop.Where(p=>p.desc.isBelt).Select(p=>p.lpos).ToArray();
            var grid=new BeltSurfaceGrid(planet,chest.lpos);
            int quotes=0;
            foreach (var port in ResearchPort.Sockets(grid,chest.lpos,chest.lrot,chest.desc.slotPoses,i=>!workshop.Any(p=>
                p.output==chest && p.outputToSlot==i || p.input==chest && p.inputFromSlot==i)))
            {
                var first=SurfaceSupply.MakeBelt(lane,null,new[]{port.Tile},grid);
                var export=BoxFeedPort.Export(0,port.Slot,port.Socket,port.Span,arms[arms.Length-1],ammo,first[0]);
                export.input=chest;
                if (!LandingGround.Fits(planet.factory,workshop.Concat(first).Concat(new[]{export}).ToArray())) continue;
                for (int way=0;way<11;way++)
                {
                    int after=way==0 ? 0 : new[]{4,8,12,16,24}[(way-1)/2], turn=way==0 ? 0 : way%2==1 ? 1 : 3;
                    int heading=port.Heading;
                    var cell=port.Tile;
                    var cells=new List<Cell>();
                    for (int i=0;i<32 && grid.Contains(cell);i++,cell=BeltSurfaceGrid.Step(cell,heading))
                    {
                        if (after>0 && i==after) heading=(heading+turn)%4;
                        Vector3 belt=grid.World(cell);
                        if (belts.Any(p=>(p-belt).sqrMagnitude<0.64f) || !SupplyRow.FreeTile(planet,belt,machines)) break;
                        cells.Add(cell);
                        if (i<Math.Max(1,after)) continue;
                        var side=Vector3.Cross(belt.normalized,grid.World(BeltSurfaceGrid.Step(cell,heading))-belt).normalized;
                        foreach (float sign in new[]{1f,-1f})
                        {
                            BuildPreview machine,arm;
                            if (!SupplyRow.TryPair(planet,unit,arms[0],ammo,belt,side*sign,cells,grid,machines,out machine,out arm)) continue;
                            if (++quotes>48) return null;
                            Vector3 center;
                            var row=SupplyRow.Layout(grid,cells,lane,ammo,new List<BuildPreview>{machine},new List<BuildPreview>{arm},
                                new List<int>{i},0,0,port,null,out center);
                            var exit=BoxFeedPort.Export(0,port.Slot,port.Socket,port.Span,arms[arms.Length-1],ammo,row.First(p=>p.desc.isBelt));
                            exit.input=chest;
                            var parts=row.Concat(new[]{exit}).ToArray();
                            if (LandingGround.Fits(planet.factory,workshop.Concat(parts).ToArray())) return parts;
                        }
                    }
                }
            }
            return null;
        }

        internal static bool LauncherCargo(int unit,int cargo)
        {
            return unit==2311 && cargo==1501 || unit==2312 && cargo==1503;
        }

        // A grid span alone does not establish that the selector can pick
        // this belt. Check both axes, including the final tile of a short row.
        internal static bool AlignedTap(float socketAngle,float beltAngle)
        {
            return socketAngle>=0 && socketAngle<11f && beltAngle>=0 && beltAngle<=180f &&
                Mathf.Abs(Mathf.Repeat(beltAngle+45f,90f)-45f)<11f;
        }

        private bool QuotedTap(BuildPreview arm)
        {
            int span;
            if (arm.input==null || !arm.input.desc.isBelt || arm.output==null ||
                !LauncherCargo(arm.output.item.ID,arm.filterId) ||
                SorterPlacement.Geometry(planet.factory,arm,out span)!=EBuildCondition.Ok ||
                !SorterPlacement.CanPickAtEnd(arm)) return false;
            var socket=arm.output.desc.slotPoses[arm.outputToSlot];
            var axis=arm.input.lpos-(arm.output.lpos+arm.output.lrot*socket.position);
            return AlignedTap(Vector3.Angle(axis,arm.output.lrot*socket.forward),
                Vector3.Angle(axis,arm.input.lrot*Vector3.forward));
        }

        private void Consider(Feed source, BeltSurfaceGrid grid, List<Cell> cells, List<BuildPreview> machines,
            List<BuildPreview> arms, List<int> taps, List<int> orbits, double capacity, float reach)
        {
            if (!sky.Complement && Finish(source,Math.Min(source.Rate, capacity),0) >= bestTime) return;
            Vector3 center, stand;
            var layout=SupplyRow.Layout(grid,cells,source.Belt,ammo,machines,arms,taps,
                source.Outlet==null?0:source.Outlet.EntityId,source.Box==null?0:source.Box.Entity,
                source.Port,source.ExportSorter,out center);
            if (AutomationActor.IsCompanion && layout.Any(a=>a.desc.isInserter && a.output!=null &&
                (a.output.desc.isSilo || a.output.desc.isEjector) && !QuotedTap(a))) return;
            float walked;
            if (!SurfaceGround.Map(planet, player.position).TryApproach(center, 5f, out stand, out walked, point =>
                machines.All(m => SurfaceSupply.OutsideFacility(point, m)) && layout.All(p =>
                    (p.lpos - point).sqrMagnitude <= reach * reach && (p.lpos2 - point).sqrMagnitude <= reach * reach))) return;
            long watts;
            int additions;
            near++;
            bool bank=AutomationActor.IsCompanion && launcher.prefabDesc.isSilo;
            // This isolated pad has no connection to the factory grid. Quote
            // real wind capacity and native cadence at partial utilization.
            bool drop=source.Box==null && source.Outlet==null;
            foreach (double fraction in drop ? new[] {0.12,0.08,0.05,0.03} :
                bank ? new[] {1.0,0.75,0.6,0.5,0.375,0.25,0.12} : new[] { 1.0, 0.5, 0.25, 0.12 })
            {
                int[] selected = orbits.ToArray();
                double rate = capacity;
                int[] coveredSamples=sky.Coverage==null ? null : (int[])sky.Coverage.Clone();
                int[] shots=coveredSamples==null ? null : new int[coveredSamples.Length];
                if (fraction < 1 || coveredSamples!=null)
                {
                    rate = 0;
                    for (int i = 0; i < machines.Count; i++)
                    {
                        var window = sky.EvaluateAgainst(machines[i].lpos,launcher.prefabDesc,fraction,coveredSamples);
                        selected[i] = window.Orbit;
                        if (window.Shots == 0) { rate = 0; break; }
                        double draw=Math.Min(LayoutPlanner.SorterPerMinute(arms[i].item, arms[i].parameters[0])*fraction,
                            window.Shots*3600.0/sky.WindowTicks);
                        if (shots!=null)
                        {
                            int grant=(int)Math.Floor(Math.Max(0,Math.Min(draw,source.Rate-rate))*sky.WindowTicks/3600);
                            LaunchSite.AddShots(coveredSamples,window.ShotsBySample,grant);
                            LaunchSite.AddShots(shots,window.ShotsBySample,grant);
                        }
                        rate+=draw;
                    }
                }
                if (source.Box != null)
                    rate = Math.Min(rate, LayoutPlanner.SorterPerMinute(source.ExportSorter, source.Port.Span) * fraction);
                double addition = Math.Min(source.Rate, rate);
                if (addition<=0 || !sky.Complement && Finish(source,addition,0) >= bestTime) continue;
                var infrastructure = power.Plan(layout, center, stand, reach, out watts, out additions, fraction, fraction < 1);
                var site=new FactoryPowerSite { Production=layout,Center=center,Stand=stand,Reach=reach };
                if (power.Phase!=null && !drop)
                {
                    site.Margins=new List<PowerSimulation.Margin>();
                    if (infrastructure!=null && !power.MeetsMargin(site,infrastructure)) infrastructure=null;
                }
                if(infrastructure==null && AutomationActor.IsCompanion && fraction>=0.25 && best==null)
                    infrastructure=power.PlanGridLoad(site,fraction);
                if (infrastructure==null && site.Margins!=null)
                    foreach (var debt in site.Margins.Where(m=>m.Fundable && m.Grids.Length==1))
                        if (MissingGeneration==null || debt.LiveGap<MissingGeneration.LiveGap) MissingGeneration=debt;
                if (infrastructure == null) continue;
                powered++;
                var all = infrastructure.Concat(layout).ToArray();
                if (!LandingGround.Fits(planet.factory,all)) continue;
                clear++;
                var bill = all.GroupBy(p => p.item.ID).ToDictionary(g => g.Key, g => g.Count());
                if (ReadyKitsOnly && bill.Any(entry => entry.Value>ReadyCount(entry.Key))) continue;
                bool covered;
                double setup = walked / (60 * Math.Max(0.1f, player.mecha.walkSpeed)) +
                    budget.Estimate(bill, out covered) + ConstructionWorksite.BatchSeconds(player, all) / 60;
                double finish = Finish(source,addition,setup);
                double baseline = Finish(source,0,0);
                if (Math.Max(absorption,finish)+0.0001>=Math.Max(absorption,baseline))
                { blockedTime++; continue; }
                if (Joint && (!covered || double.IsInfinity(setup))) { blockedFunding++; continue; }
                int gap=0;
                if (shots!=null)
                {
                    int left=(int)Math.Floor(addition*sky.WindowTicks/3600);
                    for (int i=0;i<shots.Length;i++) { shots[i]=Math.Min(left,shots[i]); left-=shots[i]; }
                    gap=PhaseCPolicy.GapShots(sky.Coverage,shots);
                }
                if (finish>bestTime || finish==bestTime && (best==null || gap<=best.GapShots) ||
                    !covered && (best!=null || finish>=unverifiedTime)) { blockedRank++; continue; }
                double active = double.IsInfinity(baseline) ? 0 : demand / baseline;
                double effective = finish>setup ? Math.Max(0,(demand-active*finish)/(finish-setup)) : 0;
                var plan = new LaunchSite.Plan { Source = source.Outlet, SourceBox = source.Box == null ? 0 : source.Box.Entity,
                    Layout = all, Launchers = machines.ToArray(), Orbits = selected,
                    Approach = stand, Walking = walked, Power = fraction, Rate = addition, SetupMinutes = setup,
                    ExistingRate=active, EffectiveAddition=effective, GapShots=gap, ShotsBySample=shots,
                    Dedicated=source.Dedicated, Opening=source.Stock, Inlet=source.Inlet, Prior=source.Prior,
                    Shared=source.Shared, Finish=finish };
                if (FailedSites!=null)
                {
                    var pos=machines[0].lpos;
                    plan.FeedKey=Tuple.Create(launcher.ID,plan.SourceId,source.Box==null ? 0 : source.Port.Slot,
                        pos,GridAt(planet.factory,pos),ConstructionClearance.Observe(planet.factory).Revision);
                    if (FailedSites.Blocked(plan.FeedKey,GameMain.gameTick)) { blockedSite++; continue; }
                }
                if (source.Dedicated && !drop)
                    plan.CheckAmmunition=box=>StillFunded(box,source,addition);
                // Unknown procurement time cannot beat a row whose complete construction bill
                // has a source. Keep it as an option when every row requires procurement.
                if (covered) { bestTime = finish; best = plan; }
                else { unverifiedTime = finish; unverified = plan; }
                if (drop) return;
            }
        }

        private double Finish(double addition, double setup)
        {
            return ResearchSupply.ProductionFinish(demand, installedRate, addition, setup);
        }

        private double Finish(Feed source,double addition,double setup)
        {
            return source.Dedicated ? LaunchSimulation.WarehouseFinish(demand,source.Prior,source.Shared,addition,setup,source.Stock,source.Inlet)
                : Finish(addition,setup);
        }

        private long ReadyCount(int item)
        {
            long count;
            if (!readyKits.TryGetValue(item,out count))
                readyKits[item]=count=player.package.GetItemCount(item)+MallStock.CollectableCount(planet.factory,item);
            return count;
        }

        // The capacity survey can drop to zero while an upstream station is
        // between shipments. Recheck the live directed path before using stock.
        internal static bool HasProductionPath(PlanetFactory f,int box,int ammo)
        {
            var sys=f.factorySystem;
            var arms=sys.inserterPool.Take(sys.inserterCursor).Where(a=>a.id>0).ToArray();
            return HasProductionPath(f,arms,box,ammo);
        }

        private static bool HasProductionPath(PlanetFactory f,InserterComponent[] active,int box,int ammo)
        {
            var ends=new HashSet<int>(active.Where(a=>a.insertTarget==box && !a.bidirectional &&
                (a.filter==ammo || a.filter==0)).Select(a=>a.pickTarget));
            if(ends.Count==0) return false;
            var traffic=f.cargoTraffic;
            var sys=f.factorySystem;
            var seen=new HashSet<int>();
            foreach(var arm in active)
            {
                if(arm.bidirectional || arm.filter!=ammo && arm.filter!=0 || arm.pickTarget<=0 ||
                    arm.pickTarget>=f.entityCursor || arm.insertTarget<=0 || arm.insertTarget>=f.entityCursor) continue;
                var machine=f.entityPool[arm.pickTarget];
                if(machine.id!=arm.pickTarget || machine.assemblerId<=0 || machine.assemblerId>=sys.assemblerCursor) continue;
                var assembler=sys.assemblerPool[machine.assemblerId];
                if(assembler.id!=machine.assemblerId || assembler.entityId!=machine.id || assembler.recipeId<=0) continue;
                var recipe=LDB.recipes.Select(assembler.recipeId);
                if(recipe==null || !recipe.Results.Contains(ammo)) continue;
                int id=f.entityPool[arm.insertTarget].beltId;
                while(id>0 && id<traffic.beltCursor && seen.Add(id))
                {
                    var belt=traffic.beltPool[id];
                    if(belt.id!=id || belt.entityId<=0 || belt.entityId>=f.entityCursor ||
                        f.entityPool[belt.entityId].beltId!=id) break;
                    if(ends.Contains(belt.entityId)) return true;
                    id=belt.outputId;
                }
            }
            return false;
        }

        private bool StillFunded(MallStock.Box box, Feed quoted, double addition)
        {
            var factory=planet.factory;
            if (box.Entity!=quoted.Box.Entity || box.Item!=ammo || !PlayerStock.CanConnect(factory,box.Entity,ammo)) return false;
            var store=box.Find(factory);
            if (store==null) return false;
            var system=factory.factorySystem;
            if (system==null || system.inserterPool==null) return false;
            var active=system.inserterPool.Take(system.inserterCursor).Where(a=>a.id>0).ToArray();
            double shared;
            if (!DedicatedExports(factory,box,ammo,launcher.ID,existingLaunchers,active.ToLookup(a=>a.pickTarget),active.ToLookup(a=>a.insertTarget),out shared))
            {
                if (Debug.unityLogger.logEnabled) Debug.Log("DSP Layout Planner site search: launch export changed #"+
                    box.Entity+" exports="+box.Exports+" existing="+existingLaunchers.Count);
                return false;
            }
            int stock=store.GetItemCount(ammo);
            double inlet=FactoryStock.RefillRate(factory,box.Entity);
            long remaining=RemainingDemand==null ? demand : Math.Min(demand, RemainingDemand());
            bool connected=FactoryStock.BoxRate(factory,box.Entity)>0 ||
                stock>0 && quoted.Inlet>0 && HasProductionPath(factory,active,box.Entity,ammo);
            bool paid=LaunchSimulation.ExportReady(remaining,stock,inlet,connected,shared+addition);
            if(!paid && Debug.unityLogger.logEnabled) Debug.Log("DSP Layout Planner site search: launch supply #"+
                box.Entity+" stock="+stock+" inlet="+inlet+" connected="+connected+" remaining="+remaining+" demand="+demand);
            return paid;
        }
    }
}

namespace DspLayoutPlanner
{
    internal sealed partial class PlanetaryFreight
    {
        internal sealed partial class BlockWorks
        {
            // Counts are Mk.II equivalents. Keep both faces balanced for the
            // two independent intermediate lanes of each cascade.
            private static readonly Block[] LaunchSchedule={
                new Block("Prism",57,12,11,4,true),
                new Block("Sail",68,4,70,6,true),
                new Block("Component",81,2,81,1),
                new Block("Rod",41,2,41,2),
                new Block("Rocket",83,1),
                new Block("Silos",2312,2),new Block("Ejectors",2311,9),
                new Block("Silos2",2312,2),new Block("Ejectors2",2311,9),
                new Block("Ejectors3",2311,9),new Block("Ejectors4",2311,9),
                new Block("PadLens",101,1),new Block("Silos3",2312,2)
            };
            // One ledger covers both study and launch. Batch small repeats
            // only after Scale has selected their product and checked its inputs.
            private static readonly Block[] LaunchCopies={
                new Block("LaunchFrame",80,2,80,2),
                new Block("LaunchTubes",33,3,33,3),
                // Second rows of the three links that have a single one.
                // Another opens them where the walk to the choke ends.
                new Block("Component2",81,2,81,1),
                new Block("Sail2",68,4,70,6,true),
                new Block("Rocket2",83,1),new Block("Component3",81,2,81,1)
            };
            private Block LaunchScale()
            {
                var order=Scale(false,totalNeed);
                if(order==null) return null;
                int item=order.Key=="Frame" ? 1125 : order.Key=="Nanotube" ? 1124 : 0;
                if(item==0) return order;
                var batch=LaunchCopies[item==1125 ? 0 : 1];
                if(installed.Contains(batch.Key) || !OrderAllowed(batch.Key)) return order;
                double gap=Required(totalNeed,item)-Supply(item);
                return gap>(item==1125 ? 20 : 120) ? batch : order;
            }
            // Between station jobs retain control of the launch order.
            // SyncLaunchBand and QueueBlockStudy continue outside the worker.
            internal bool LaunchWaiting { get { return LaunchWanted; } }
            private long PadReserve(string key)
            {
                // Budget a pair of pads together. WindField breaks each
                // order into reachable batches of at most sixty turbines.
                if(key=="Silos" && !installed.Contains("Ejectors") ||
                    key=="Silos2" && !installed.Contains("Ejectors2"))
                    return 9L*LDB.items.Select(2311).prefabDesc.workEnergyPerTick+
                        ImportStationPower.MinimumCharge(LDB.items.Select(Planetary).prefabDesc);
                return 0;
            }
            private bool LaunchPending
            {
                // Only a committed kit, walk or placement owns the worker.
                get { return Running && (LaunchCrew(name) || name=="SiloStock"); }
            }
            private static bool LaunchCrew(string key)
            {
                return LaunchSchedule.Any(b=>b.Key==key) || LaunchCopies.Any(b=>b.Key==key);
            }
            private int OpeningCrew(int full)
            {
                // Two drones can fetch the first loads. Filter records FullCrew
                // so the normal crew route fills the balance from paid stock.
                return (int)Math.Min(full,Math.Max(2L,Available(Drone)));
            }
            private bool LaunchBasic(string key,int count)
            {
                return (LaunchCrew(key) || key=="Frame" || key=="Ring") && ScarceAssemblers(count);
            }
            private bool ScarceAssemblers(int count)
            {
                int missing=(int)Math.Max(0,count-Available(2304));
                return missing>0 && (Available(1303)<4*missing+40 || Available(1123)<8*missing);
            }
            // The import bank is reserved for ships. With a finished tower
            // and crew the worker can open another row from ordinary stock.
            private bool LaunchStock()
            {
                return ImportReserveReady(4,1) || Available(Planetary)>0 && Available(Drone)>=2;
            }
            // Do not rescan an exhausted planet on every planner poll.
            // Only a successful site quote clears consecutive failed keys.
            private readonly HashSet<string> failedSurveys=new HashSet<string>();
            private long SiteRetry(string reason,long retry)
            {
                if(name==null) return retry;
                if(phase==null) failedSurveys.Add(name);
                if(reason!=null && (reason.StartsWith("wind sites",StringComparison.Ordinal) ||
                    reason.StartsWith("row sites",StringComparison.Ordinal)))
                    return Math.Max(retry,GameMain.gameTick+36000);
                return retry;
            }
            private int rocketStage=8;
            private long servedSince,stageTick,lastRodOutput;
            private bool finishingRockets;
            private readonly Rates rocketNeeds=new Rates();
            private readonly Queue<KeyValuePair<long,long>> rocketSamples=new Queue<KeyValuePair<long,long>>();

            private int RocketGoal()
            {
                return finishingRockets ? 0 : rocketStage;
            }
            private void SaveRocketStage(BlockRecord root)
            {
                if(rocketSamples.Count==0 && rocketStage==8 && !finishingRockets) return;
                var r=root.Add("rocketStage",rocketStage,finishingRockets ? 1 : 0);
                r.T=new[]{servedSince,stageTick,lastRodOutput};
                foreach(var p in rocketSamples) r.Add("output").T=new[]{p.Key,p.Value};
            }
            private void LoadRocketStage(BlockRecord r)
            {
                if(r==null || r.I.Length!=2 || r.T.Length!=3 || !new[]{8,12,15,20}.Contains(r.I[0])) return;
                long now=GameMain.gameTick,prior=-1;
                rocketStage=r.I[0]; finishingRockets=r.I[1]==1;
                servedSince=Math.Max(0,Math.Min(now,r.T[0]));
                stageTick=Math.Max(0,Math.Min(now,r.T[1]));
                lastRodOutput=Math.Max(0,Math.Min(now,r.T[2]));
                foreach(var a in r.All("output").Take(61))
                    if(a.T.Length==2 && a.T[0]>prior && a.T[0]<=now && now-a.T[0]<=216000 && a.T[1]>=0)
                    {
                        prior=a.T[0];
                        rocketSamples.Enqueue(new KeyValuePair<long,long>(prior,a.T[1]));
                    }
            }
            // Completed cycles include the extra products from spray. Only visit
            // paid hardware of the rocket rows, even on a planet with 40k buildings.
            private long RocketOutput()
            {
                long n=0;
                var sys=f.factorySystem;
                if(sys==null || sys.assemblerPool==null || f.entityPool==null) return -1;
                foreach(var p in flows)
                {
                    List<int> ids;
                    if(!p.Value.Out.Contains(1503) || !Standing(p.Key) || !hardware.TryGetValue(p.Key.id,out ids)) continue;
                    foreach(int id in ids)
                    {
                        if(id<=0 || id>=f.entityCursor || id>=f.entityPool.Length) continue;
                        int k=f.entityPool[id].assemblerId;
                        if(k<=0 || k>=sys.assemblerCursor || k>=sys.assemblerPool.Length || !Marked(id)) continue;
                        var a=sys.assemblerPool[k];
                        if(a.id==k && a.entityId==id && a.recipeId==83) n+=(long)a.cycleCount+a.extraCycleCount;
                    }
                }
                return n;
            }
            private void CheckRocketStage(long now)
            {
                long output=RocketOutput();
                if(output<0) return;
                if(rocketSamples.Count>0)
                {
                    var last=rocketSamples.Last();
                    if(now==last.Key) return;
                    if(now-last.Key!=3600 || output<last.Value) { rocketSamples.Clear(); servedSince=0; }
                }
                rocketSamples.Enqueue(new KeyValuePair<long,long>(now,output));
                if(rocketSamples.Count>61) rocketSamples.Dequeue();
                var first=rocketSamples.Peek();
                var recent=rocketSamples.ElementAt(Math.Max(0,rocketSamples.Count-11));
                double ten=(output-recent.Value)*3600d/Math.Max(3600,now-recent.Key);
                double hour=(output-first.Value)*3600d/Math.Max(3600,now-first.Key);
                long left=RocketsDue();
                int before=RocketGoal();
                if(left<=0 || now-recent.Key>=36000 && left<=90*ten) finishingRockets=true;
                else if(left<long.MaxValue/4 && (left>1800 || now-recent.Key>=36000 && left>150*ten)) finishingRockets=false;
                int staple=starved.Keys.FirstOrDefault(PlayerStock.IsStaple);
                int limit=0;
                long oldest=now-7200;
                foreach(var row in flows.Values)
                    if(row.Full==0 && row.Out.Any(i=>rocketNeeds.At(i)>0))
                        foreach(var e in row.Empty)
                            if(e.Value<=oldest) { oldest=e.Value; limit=e.Key; }
                if(limit==0)
                    foreach(var pair in launchInlets)
                        if(rocketNeeds.At(pair.Value)>0 && Standing(pair.Key) &&
                            pair.Key.storage.Any(s=>s.itemId==pair.Value && s.count==0 && s.localLogic==ELogisticStorage.None))
                        { limit=pair.Value; break; }
                bool hungryRow=limit!=0;
                if(!hungryRow && now%36000==0)
                    limit=rocketNeeds.Keys.Where(i=>rocketNeeds[i]>0 && Supply(i)+.01<rocketNeeds[i])
                        .OrderBy(i=>Supply(i)/rocketNeeds[i]).FirstOrDefault();
                bool shortPower=powerMain>0 && (margin<200000 || GridRatio(powerMain)<.99);
                double fuel=FuelMinutes();
                bool safe=powerMain>0 && !shortPower && staple==0 && fuel>=12 && !Ignition;
                bool served=safe && fuel>=25 && !hungryRow && ten>0 && installed.Contains("Rocket") && Supply(1503)>=rocketStage;
                if(!served) servedSince=0;
                else if(servedSince==0) servedSince=now;
                bool pace=now-recent.Key>=36000 && ten>=.85*rocketStage;
                bool steady=served && now-servedSince>=72000;
                bool raise=!finishingRockets && safe && rocketStage<20 && now-stageTick>=36000 && (pace || steady);
                string why=finishingRockets ? "finish" : shortPower || powerMain<=0 ? "power" :
                    staple!=0 ? "staple "+staple : !safe ? "fuel" : rocketStage==20 ? "maximum" :
                    now-stageTick<36000 ? "settling" : pace ? "output" :
                    steady ? "served" : hungryRow ? "dry" : fuel<25 ? "reserve" : "building";
                if(!finishingRockets && (shortPower || staple!=0) && now-stageTick>=7200)
                    rocketStage=rocketStage==20 ? 15 : rocketStage==15 ? 12 : 8;
                else if(raise)
                    rocketStage=rocketStage==8 ? 12 : rocketStage==12 ? 15 : 20;
                if(before!=RocketGoal())
                {
                    servedSince=0; stageTick=now;
                    Log("rocket stage "+before+" to "+RocketGoal()+" reason="+why+" left="+left);
                }
                if(now%36000==0) Log("rocket pace stage="+RocketGoal()+" rpm10="+ten.ToString("0.00")+
                    " rpm60="+hour.ToString("0.00")+" minutes="+(now-first.Key)/3600+" limit="+limit+
                    " reason="+(raise ? "settling" : why)+" left="+left+" fuelMin="+Math.Round(fuel)+" marginMW="+Math.Round(margin*.00006));
            }
            // Net PLS traffic including sixty free sails per minute.
            // Budget expands the actual recipes, including the private belts
            // inside each cascade, without ordering a PLS for that belt.
            private readonly Rates launchDuty=new Rates();
            private double launchOil,rocketDuty;
            // Plan the shared ingredients for a running bank, including the
            // second pair while its kit is collected. Budget credits spray.
            private double BankRate(double opening)
            {
                if(!LaunchWanted || !installed.Contains("Silos") || !installed.Contains("Rocket") ||
                    GameMain.history.dysonNodeLatitude<15 || RocketsDue()<=600) return opening;
                return Math.Max(opening,Math.Min(18,Supply(1503)));
            }
            private double RocketRods()
            {
                if(PlayerStock.Grown(f) && LaunchWanted) return RocketsDue()>0 ? 4*RocketGoal() : 0;
                // Cover the opening forecast even between two launch surveys.
                return LaunchWanted && RocketsDue()<=0 ? 0 : Math.Max(24,rocketDuty);
            }
            private bool RodRoom()
            {
                // Rods in a plant or a rocket buyer cannot feed another buyer.
                if(LaunchWanted && (PlayerStock.Grown(f) ? RocketGoal()>0 : installed.Contains("Silos")) &&
                    Supply(1802)<RocketRods()+FusionBurn())
                    return LocalSupply(1802)<400;
                return Stored(1802)<400 && Available(1802)<400;
            }
            private void LaunchRates()
            {
                if(!Purple) return;
                launchDuty.Clear();
                if(GameMain.history.dysonNodeLatitude<FullSpherePlan.RequiredLatitude)
                    for(int cube=6001;cube<=6005;cube++) Budget(launchDuty,cube,20,0);
                bool staged=PlayerStock.Grown(f) && LaunchWanted;
                if(staged)
                {
                    rocketNeeds.Clear();
                    Budget(rocketNeeds,1503,RocketGoal(),0);
                    if(fusionRows.Count>0) Budget(rocketNeeds,1802,FusionBurn(),0);
                }
                Budget(launchDuty,1503,staged ? RocketGoal() : BankRate(6),0);
                rocketDuty=launchDuty.At(1802);
                if(feeds.Contains(6005) && fusionRows.Count>0) Budget(launchDuty,1802,FusionBurn(),0);
                Budget(launchDuty,1501,60,0);
                // The mall's stand-alone prism recipe was catalogued
                // first. Within Prism its glass rides a private belt.
                if(installed.Contains("Prism") && launchDuty.ContainsKey(1110))
                {
                    var prism=LDB.recipes.Select(11);
                    launchDuty[1110]=Math.Max(0,launchDuty[1110]-
                        launchDuty.At(1111)*prism.ItemCounts[0]/prism.ResultCounts[0]);
                }
                // Size launch supply for direct oil use. Temporary cracking
                // before the collector fleet returns belongs to the shared plan.
                launchOil=launchDuty.At(1114);
                launchDuty.Accumulate(1120,recycled);
                launchDuty.Accumulate(1006,recycled);
                double oil=launchOil;
                double hydrogen=launchDuty.At(1120)-Gas;
                double crack=Math.Max(0,(2*hydrogen-oil)/3);
                launchDuty.Accumulate(1114,crack);
                launchDuty[1007]=Math.Max(0,oil+crack-recycled);
                launchDuty[1006]=Math.Max(0,launchDuty.At(1006)-2*crack);
                if(GameMain.gameTick%108000!=0) return;
                Log("launch buffers latitude="+GameMain.history.dysonNodeLatitude+" oil="+Math.Round(launchOil)+
                    " recycled="+Math.Round(recycled)+" acidOil="+Buffered(1116,1114)+
                    " plasticOil="+Buffered(1115,1114)+" casimirH="+Buffered(1126,1120)+
                    " deuteriumH="+Buffered(1121,1120)+" componentCPU="+Buffered(1502,1303)+
                    " quantumCPU="+Buffered(1305,1303)+" rocketQ="+Buffered(1503,1305)+
                    " greenQ="+Buffered(6005,1305)+" rooms="+(rooms==null ? -1 : rooms.Count)+
                    " rocketRods="+Math.Round(rocketDuty)+" absorbTicks="+GameMain.history.dysonNodeAbsorbInterval);
                Log("launch rate need/have/rows "+string.Join(" ",launchDuty.Keys.OrderBy(i=>i)
                    .Select(i=>i+"="+launchDuty[i].ToString("0.#")+"/"+Supply(i).ToString("0.#")+
                        "/"+flows.Values.Count(line=>line.Out.Contains(i)))));
            }
            // A refinery increases throughput only if crude is available.
            // Retain this check after pad activation as well rates decline.
            private Block LaunchOil(double target)
            {
                if(Supply(1114)+.01>=target) return null;
                choked=stopped=false;
                var reform=Reform(totalNeed,new HashSet<int>());
                if(reform!=null) return reform;
                double feed=made.At(1007)+recycled;
                if(feed+tappedRate.At(1114)<target && OrderAllowed("Ore1007"))
                    return new Block(1007){Key="Ore1007"};
                if(feed>made.At(1114)+30 && OrderAllowed("Refine") && !hungry.ContainsKey("Refine")
                    && feeds.Contains(1007) && GameMain.history.RecipeUnlocked(16))
                    return Schedule.First(b=>b.Key=="Refine");
                return null;
            }
            // The slowest link sets the pace of the rockets. Walk down from
            // the rocket through the inputs its rows wait for, until the rows
            // of an item neither wait nor fill up. Only that item needs
            // another row; one of any other item would stand still as well.
            private int chokeTurn;
            // The ledger counts pads by their rating. A row that has stood
            // for two minutes without ore, coal or crude knows better.
            private Block StandingRow()
            {
                long now=GameMain.gameTick,since;
                foreach(var g in flows.Where(p=>p.Value.Missing>=1000 && p.Value.Missing<=1007 && now-p.Value.Since>=7200 &&
                    f.transport.GetStationComponent(p.Key.id)==p.Key && !(p.Value.Key=="Crack" && OilClosed(p.Key)) &&
                    !(p.Value.Key=="Recycle" && GasClosed(p.Key))).GroupBy(p=>p.Value.Missing).OrderByDescending(g=>g.Count()))
                {
                    int id=g.Key;
                    if(id==1003 || id==1004 || !OrderAllowed("Ore"+id) || addedAt.TryGetValue(id,out since) && now-since<7200 ||
                        Covered(id) || owned.Any(h=>h!=null && h.storage!=null && h.id>0 && f.transport.GetStationComponent(h.id)==h &&
                            h.storage.Any(s=>s.itemId==id && s.localLogic==ELogisticStorage.Supply &&
                            RemoteOreStation.Unreserved(s)>=100))) continue;
                    Log("standing rows="+g.Count()+" raw="+id+" first="+g.First().Value.Key+" supply="+Math.Round(Supply(id))+
                        " draw="+Math.Round(used.At(id)));
                    return new Block(id){Key="Ore"+id};
                }
                return null;
            }
            private Block LaunchChoke()
            {
                if(!feeds.Contains(6005) || !LaunchWanted || !installed.Contains("Rocket")) return null;
                // Every third order belongs to the study and to the kits.
                if((++chokeTurn%3)==0) return null;
                choked=stopped=false;
                var pad=StandingRow();
                if(pad!=null) return pad;
                var reform=Reform(totalNeed,new HashSet<int>());
                if(reform!=null)
                {
                    Log("choke oil held="+Available(1120)+" crude="+Math.Round(made.At(1007))+" recycled="+Math.Round(recycled)+
                        " order="+reform.Key);
                    return reform;
                }
                var seen=new HashSet<int>();
                foreach(int goal in LaunchGoals())
                {
                    if(goal>6000 && GameMain.history.dysonNodeLatitude>=FullSpherePlan.RequiredLatitude) continue;
                    // Rockets in heaps wait for the next latitude. Behind
                    // the last one only the sails count.
                    if(goal==1503 && (RocketsDue()<=0 || Stored(1503)>=600)) continue;
                    if(goal>6000 && Stored(goal)>=CubesLeft(goal)) continue;
                    var order=Choke(goal,seen,goal.ToString());
                    if(order!=null) return order;
                }
                return null;
            }
            // Rated output without the time the rows stand still.
            private double Pace(int id)
            {
                double sum=0;
                foreach(var r in RowsOf(id))
                    sum+=r.Rated.At(id)*Math.Max(.05,1-(r.Hunger.Count==0 ? 0 : r.Hunger.Values.Max())-r.Idle.At(id));
                return Math.Max(.5,sum);
            }
            private double HoursFor(double left,int id) { return left<=0 ? 0 : left/Pace(id)/60; }
            // Sails, rockets and study end together at best. The line with
            // the longest way to go comes first. A study whose next level
            // comes later than the rockets fill the open latitude comes
            // before both: T69 lay still for two hours at 2,880 rockets.
            private long nextGoalNote;
            private int[] LaunchGoals()
            {
                long rockets=RocketsDue();
                if(rockets>=long.MaxValue/4) return new[]{1503,6005,1501};
                double study=0,level=0;
                int cube=6005;
                for(int id=6001;id<=6005;id++)
                {
                    double h=HoursFor(CubesLeft(id)-Stored(id),id);
                    if(h>study) { study=h; cube=id; }
                    level=Math.Max(level,HoursFor(CubesLeft(id,1)-Stored(id),id));
                }
                double fly=HoursFor(rockets,1503),open=HoursFor(openLeft,1503);
                double sails=HoursFor(sailsLeft+5*Math.Max(0,rockets)-3*Stored(1502),1501);
                bool gate=study>0 && (level>open || LatitudeTight);
                var order=new[]{ new KeyValuePair<int,double>(1503,fly),new KeyValuePair<int,double>(cube,gate ? 1e6 : study),
                    new KeyValuePair<int,double>(1501,sails) }.OrderByDescending(p=>p.Value).Select(p=>p.Key).ToArray();
                if(GameMain.gameTick>=nextGoalNote)
                {
                    nextGoalNote=GameMain.gameTick+54000;
                    Log("hours left rockets="+fly.ToString("0.0")+" sails="+sails.ToString("0.0")+" study="+study.ToString("0.0")+"@"+cube+
                        " level="+level.ToString("0.0")+" open="+open.ToString("0.0")+" order="+string.Join(",",order));
                }
                return order;
            }
            // A closed cracking row says nothing about the market.
            private Flow[] RowsOf(int id)
            {
                return flows.Where(p=>p.Value.Out.Contains(id) && f.transport.GetStationComponent(p.Key.id)==p.Key &&
                    !(p.Value.Key=="Crack" && OilClosed(p.Key)) && !(p.Value.Key=="Recycle" && GasClosed(p.Key))).Select(p=>p.Value).ToArray();
            }
            // Enough of it lies at the source. Its drones or the buyer's
            // own rows set the pace.
            private static bool Resting(Flow[] rows,int id)
            {
                return rows.Length>0 && rows.Average(r=>r.Idle.At(id))>=.5;
            }
            private Block Choke(int id,HashSet<int> seen,string path)
            {
                if(!seen.Add(id) || seen.Count>24) return null;
                var rows=RowsOf(id);
                var waits=rows.SelectMany(r=>r.Hunger).GroupBy(p=>p.Key)
                    .Select(g=>new { Item=g.Key,Share=g.Sum(p=>p.Value)/rows.Length })
                    .Where(x=>x.Share>=.3).OrderByDescending(x=>x.Share).Take(3).ToArray();
                // The first dry input may be one that only the imports or
                // the next flight can answer. Then try the second one.
                foreach(var wait in waits)
                {
                    var source=Choke(wait.Item,seen,path+">"+wait.Item);
                    if(source!=null) return source;
                }
                if((waits.Length>0 || Resting(rows,id)) && !(id==1802 && Uncarried("Rod",1121,960))) return null;
                var order=Another(id,0);
                if(order!=null) Log("choke "+path+" rows="+rows.Length+" order="+order.Key+
                    " have="+Math.Round(Supply(id))+" need="+Math.Round(Required(totalNeed,id)));
                return order;
            }
            // A full slot can mask a short producer. Check the combined draw
            // when quoting the named copies, including idle standing buyers.
            private bool CopyShort(string key,int item,double amount)
            {
                if(key!="Rocket2" && key!="Component2" && key!="Component3" || !LaunchWanted || RocketGoal()==0) return false;
                double draw=used.At(item);
                if(item==1501) draw=Math.Max(0,draw-20*Pads(2311));
                return Supply(item)+.01<draw+amount && !Enough(item,draw+amount);
            }
            private bool ThirdComponentDue()
            {
                if(!PlayerStock.Grown(f) || !LaunchWanted || !installed.Contains("Component2") || RocketGoal()==0) return false;
                // Two normal component rows cover 20/min. A second rocket row
                // may nevertheless require more at its full input rating.
                double need=2*RocketGoal();
                if(!installed.Contains("Rocket2") && Supply(1503)+.01<RocketGoal())
                    need=Math.Max(need,used.At(1502)+Buyers(LaunchCopies.First(b=>b.Key=="Rocket2")).At(1502));
                return Supply(1502)+.01<need;
            }
            private Block LaunchCopy(Block b)
            {
                if(b.Key=="Rocket" && PlayerStock.Grown(f) && Supply(1503)+.01>=RocketGoal()) return null;
                string key=b.Key=="Component" && ThirdComponentDue() ? "Component3" : b.Key+"2";
                return installed.Contains(key) ? null : LaunchCopies.FirstOrDefault(x=>x.Key==key);
            }
            private Block Another(int id,int depth)
            {
                // The two import planets scale by their own ledger.
                if(id==1003 || id==1004 || id==1105 || id==1106 || Covered(id)) return null;
                long since,now=GameMain.gameTick;
                // A new row needs a few minutes until its drones run and
                // its share of idle time tells something.
                if(addedAt.TryGetValue(id,out since) && now-since<18000) return null;
                choked=stopped=false;
                if(id==1007 || id==1114) return LaunchOil(1.3*Required(totalNeed,1114));
                if(id==1120) return GasIdle ? null : Upstream(totalNeed,id,new HashSet<int>());
                if(id<1007)
                {
                    string key="Ore"+id;
                    return OrderAllowed(key) ? new Block(id){Key=key} : null;
                }
                Block b;
                if(!suppliers.TryGetValue(id,out b)) return null;
                if(id==1802 && feeds.Contains(6005))
                {
                    if(!RodRoom() || !OrderAllowed("Rod") || !feeds.Contains(1121) ||
                        !GameMain.history.RecipeUnlocked(41) || hungry.ContainsKey("Rod") && !Uncarried("Rod",1121,960)) return null;
                    return Supply(id)<RocketRods()+FusionBurn() || DryFor(id,36000) && Available(1121)>=240 ? b : null;
                }
                bool twin=LaunchSchedule.Contains(b);
                if(twin)
                {
                    b=LaunchCopy(b);
                    if(b==null || !installed.Contains("Silos") || !installed.Contains("Ejectors")) return null;
                }
                if(id==1124 || id==1125)
                {
                    var batch=LaunchCopies[id==1124 ? 1 : 0];
                    if(!installed.Contains(batch.Key) && OrderAllowed(batch.Key)) b=batch;
                }
                if(!OrderAllowed(b.Key) || b.East<=0 || !GameMain.history.RecipeUnlocked(b.East) ||
                    b.West>0 && !GameMain.history.RecipeUnlocked(b.West) ||
                    !twin && Supply(id)>1.6*Required(totalNeed,id)) return null;
                // Another buyer of a scarce input only moves the gap. Open
                // the row of that input first.
                var inputs=LDB.recipes.Select(b.East).Items.AsEnumerable();
                if(b.West>0)
                {
                    int middle=LDB.recipes.Select(b.East).Results[0];
                    inputs=inputs.Concat(LDB.recipes.Select(b.West).Items.Where(i=>!b.Cascade || i!=middle));
                }
                if(inputs.Contains(1105) && DryFor(1105,7200) || inputs.Contains(1106) && DryFor(1106,7200)) return null;
                foreach(int i in inputs.Distinct())
                {
                    if(i==id || depth>=3 || !lowSince.TryGetValue(i,out since) || now-since<7200 || Resting(RowsOf(i),i)) continue;
                    var first=Another(i,depth+1);
                    if(first!=null) return first;
                }
                return b;
            }
            private long nextLaunchLot;
            // Forecast the whole quantum branch before waiting for any
            // individual buyer to run dry. Existing rows and sprays count.
            private readonly HashSet<string> quantumPaid=new HashSet<string>();
            private string quantumJob;
            private long gasSampleAt,gasSampleCount;
            private double spareGas;

            private Block QuantumOrder()
            {
                if(!feeds.Contains(6005) || !LaunchStock() || RocketsDue()<=0 || PlayerStock.Grown(f) && finishingRockets) return null;
                var history=GameMain.history;
                if(!history.RecipeUnlocked(83))
                {
                    var tech=LDB.recipes.Select(83).preTech;
                    if(tech==null || history.currentTech!=tech.ID || tech.ItemPoints==null || tech.ItemPoints.Length==0 ||
                        DysonForecast.HashesRemaining(tech,history.TechState(tech.ID))*tech.ItemPoints.Max()>3600L*30*20)
                        return null;
                }
                Catalogue();
                var need=new Rates();
                Forecast(need,true);
                int tier=2;
                if(installed.Contains("Silos") && installed.Contains("Ejectors"))
                {
                    // Net new landed stock, after local pickups. A full
                    // collector offshore is not spare hydrogen at home.
                    long now=GameMain.gameTick;
                    if(now-gasSampleAt>=18000)
                    {
                        long held=owned.Concat(parent.owner.Standing(f.planet,1120)).Distinct()
                            .Where(h=>imports.GasDock(h) && f.transport.GetStationComponent(h.id)==h)
                            .Sum(h=>(long)SlotCount(h,1120));
                        spareGas=gasSampleAt==0 ? 0 : (held-gasSampleCount)*3600d/(now-gasSampleAt);
                        gasSampleAt=now; gasSampleCount=held;
                    }
                    if((spareGas>=360 || !PlayerStock.Grown(f) && need.At(1305)>35 &&
                        Available(1120)>=1800 && DryFor(1305,7200)) && !DryInput(1303) && Available(1303)>=200) tier=3;
                }
                double target=tier==2 ? 35 : 52;
                Budget(need,1305,Math.Max(0,target-need.At(1305)),0);
                foreach(int item in new[]{1117,1118,1123,1119,1126,1305})
                {
                    Block b;
                    if(!suppliers.TryGetValue(item,out b) || !feeds.Contains(item) || Supply(item)+.01>=need.At(item) ||
                        !OrderAllowed(b.Key) || hungry.ContainsKey(b.Key)) continue;
                    bool core=item==1119 || item==1126 || item==1305;
                    int rows=flows.Values.Count(line=>line.Key==b.Key);
                    if(core ? rows>=tier : quantumPaid.Contains(b.Key)) continue;
                    if(!history.RecipeUnlocked(b.East) || b.West>0 && !history.RecipeUnlocked(b.West)) continue;
                    return b;
                }
                return null;
            }

            private Block FirstLaunch(List<Block> options)
            {
                if(!Purple || GameMain.gameTick<nextLaunchLot) return null;
                var order=options.FirstOrDefault(b=>PadRecipe(b.East) || b.Key=="PadLens") ??
                    options.FirstOrDefault(b=>LaunchSchedule.Contains(b));
                if(order!=null) nextLaunchLot=GameMain.gameTick+(feeds.Contains(6005) ? 7200 : 18000);
                return order;
            }
            // Component drones can collect a complete load of frames before
            // two silos' worth coexist in any slot. Carry smaller free lots
            // to the next kit in the companion's own inventory.
            private long nextSiloLot;
            private int siloItem,siloBatch;
            // In a grown home the rows downstream take every frame and chip the
            // moment it is made. The worker then stands beside the best maker.
            private readonly Dictionary<int,long> siloPause=new Dictionary<int,long>();
            private long siloGain,siloStop;
            // One owner per item. A second row can use free stock but cannot
            // claim these same pieces, even during its own kit quote.
            private sealed class HeldPart
            {
                internal string Row;
                internal int Count;
                internal long Until;
                internal int Reserve(string buyer,long now)
                {
                    return PartOwner(buyer)==PartOwner(Row) || now>=Until ? 0 : Count;
                }
            }
            private readonly Dictionary<int,HeldPart> heldParts=new Dictionary<int,HeldPart>();
            private string collectFor,quoteRow;
            private bool blockTurn;
            private int collectNeed;
            private long standAt,nextPart,nextPartNews;
            private readonly Queue<KeyValuePair<long,long>> stands=new Queue<KeyValuePair<long,long>>();

            private static string PartOwner(string key)
            {
                return key=="Landing" || key=="ImportShips" ? "MineFleet" : key;
            }
            private int HeldFor(string key,int item)
            {
                HeldPart p;
                return heldParts.TryGetValue(item,out p) && PartOwner(p.Row)==PartOwner(key) && GameMain.gameTick<p.Until ? p.Count : 0;
            }
            internal int PartReserve(int item)
            {
                HeldPart p;
                int cargo=blockTurn && phase=="relief" ? 0 : ReliefReserve(item);
                if(!heldParts.TryGetValue(item,out p)) return cargo;
                // Explicit planner quotes also run from PowerAnswer outside the builder's turn.
                string buyer=quoteRow ?? (blockTurn && !Repairing ? name : null);
                long now=GameMain.gameTick;
                int reserve=p.Reserve(buyer,now);
                if(quoteRow!=null && reserve==0 && now<p.Until && p.Count>0 &&
                    BalanceNote("kit quote/"+buyer+"/"+blockTurn,item+"/"+p.Until))
                    Log("kit quote row="+buyer+" heldFor="+p.Row+" item="+item+" count="+p.Count+" turn="+blockTurn);
                return reserve+cargo;
            }
            private void HoldPart(int n,long now)
            {
                KeepKitPart(collectFor,siloItem,HeldFor(collectFor,siloItem)+n,now);
            }
            private void KeepKitPart(string key,int item,int count,long now)
            {
                HeldPart p;
                if(heldParts.TryGetValue(item,out p) && p.Count>0 && p.Until>now)
                {
                    if(PartOwner(p.Row)==PartOwner(key)) p.Count=count;
                    return;
                }
                if(count<=0) return;
                var prior=heldParts.Values.FirstOrDefault(x=>x.Count>0 && x.Until>now && PartOwner(x.Row)==PartOwner(key));
                heldParts[item]=new HeldPart { Row=key, Count=count, Until=prior==null ? now+108000 : prior.Until };
            }
            private static bool ChainKit(string key)
            {
                return key!=null &&
                    (key=="Deuterium" || key=="Strange" || key=="Frame" || key=="Nanotube" || key=="QChip" || LaunchCrew(key));
            }
            // The fabrication plan combines all branches of this bill. A later
            // smaller quote must also shrink an earlier hold.
            private void CommitParts(FabricationPlan.Work[] work,bool waiting)
            {
                if(!ChainKit(name) || !PlayerStock.Grown(f) || !LaunchWanted) return;
                foreach(int id in new[]{1125,1107,1205,1123,1303})
                {
                    var part=work.FirstOrDefault(w=>w.Item==id && w.Recipe==null);
                    int limit=part==null ? 0 : part.Units;
                    int held=HeldFor(name,id);
                    int n=Math.Min(limit,waiting ? RemoteIndustry.Spendable(actor,id) : held);
                    if(n!=held) KeepKitPart(name,id,n,GameMain.gameTick);
                }
            }
            private void ReleaseParts(string key,string cause)
            {
                if(key==null || heldParts.Count==0) return;
                // A ship order must not free what is held for a mine. Used pieces are trimmed before.
                var ids=heldParts.Where(x=>x.Value.Row==key).Select(x=>x.Key).ToArray();
                if(ids.Length==0) return;
                foreach(int id in ids) heldParts.Remove(id);
                Log("kit hold end row="+key+" cause="+cause);
            }
            private void TrimHeldParts()
            {
                if(heldParts.Count==0) return;
                var bag=actor==null ? null : actor.package;
                int slots=bag==null || bag.grids==null ? 0 : Math.Min(bag.size,bag.grids.Length);
                foreach(var pair in heldParts.ToArray())
                {
                    var p=pair.Value;
                    long count=0;
                    for(int i=0;i<slots && count<p.Count;i++)
                        if(bag.grids[i].itemId==pair.Key && bag.grids[i].count>0) count+=bag.grids[i].count;
                    if(count>=p.Count) continue;
                    Log("kit hold trim row="+p.Row+" item="+pair.Key+" from="+p.Count+" bag="+count);
                    p.Count=(int)count;
                    if(count==0) heldParts.Remove(pair.Key);
                }
            }
            private void ExpireParts(long now)
            {
                if(heldParts.Count==0) return;
                bool grown=PlayerStock.Grown(f);
                while(heldParts.Count!=0)
                {
                    HeldPart expired=null;
                    foreach(var p in heldParts.Values) if(!grown || now>=p.Until) { expired=p; break; }
                    if(expired==null) break;
                    ReleaseParts(expired.Row,grown ? "timeout" : "home");
                }
            }
            // Charge each finished visit until its last tick leaves the hour.
            private static long StandRoom(Queue<KeyValuePair<long,long>> stands,long now)
            {
                while(stands.Count>0 && now-stands.Peek().Key>=216000) stands.Dequeue();
                long room=72000;
                foreach(var visit in stands) room-=visit.Value;
                return Math.Max(0,Math.Min(18000,room));
            }
            private void SaveParts(BlockRecord root)
            {
                long now=GameMain.gameTick;
                if(heldParts.Count==0 && stands.Count==0 && nextPartNews<=now && collectFor==null && siloPause.Count==0) return;
                var r=root.Add("collection");
                r.T=new[]{nextPartNews};
                foreach(var pair in heldParts)
                {
                    var p=pair.Value;
                    var a=r.Add("part",pair.Key,p.Count);
                    a.S=new[]{p.Row}; a.T=new[]{p.Until};
                }
                foreach(var v in stands)
                    if(now-v.Key<216000) r.Add("stand").T=new[]{v.Key,v.Value};
                if(standAt>0) r.Add("stand").T=new[]{now,Math.Min(now,siloStop)-standAt};
                r.Times("pause",siloPause);
                if(collectFor!=null && loadBuyer==null) r.Add("interrupted",siloItem).T=new[]{now+36000};
            }
            private void LoadParts(BlockRecord r)
            {
                if(r==null) return;
                long now=GameMain.gameTick;
                if(r.T.Length>0) nextPartNews=Math.Min(now+216000,r.T[0]);
                foreach(var a in r.All("part"))
                    if(a.I.Length==2 && a.I[0]>0 && a.I[1]>0 && a.S.Length==1 && !string.IsNullOrEmpty(a.S[0]) &&
                        a.T.Length==1 && a.T[0]>now && a.T[0]-now<=108000)
                        heldParts[a.I[0]]=new HeldPart { Row=a.S[0],Count=a.I[1],Until=a.T[0] };
                foreach(var a in r.All("stand"))
                    if(a.T.Length==2 && now>=a.T[0] && now-a.T[0]<216000 && a.T[1]>0 && a.T[1]<=18000)
                        stands.Enqueue(new KeyValuePair<long,long>(a.T[0],a.T[1]));
                foreach(var a in r.Children)
                    if(a.Key=="pause" || a.Key=="interrupted")
                        for(int i=0;i<a.I.Length && i<a.T.Length;i++)
                            if(a.T[i]>now) siloPause[a.I[i]]=Math.Min(now+36000,a.T[i]);
            }

            private static int PartPriority(string key)
            {
                if(key=="Rod") return 2;
                if(LaunchCrew(key) || PartPad(key)) return 0;
                if(key=="Fusion") return 1;
                if(key=="Deuterium") return 3;
                if(key.StartsWith("Import",StringComparison.Ordinal)) return 4;
                if(key.StartsWith("Smelt",StringComparison.Ordinal)) return 5;
                return key=="Landing" ? 6 : 7;
            }
            private static bool PartPad(string key)
            {
                return key.StartsWith("Silos",StringComparison.Ordinal) || key.StartsWith("Ejectors",StringComparison.Ordinal);
            }
            private bool CollectionBusy()
            {
                var owner=parent.owner;
                return Walking || parent.Busy || owner.PendingRemote || owner.CollectorParked || imports.CollectionBlocked ||
                    owner.CollectionInterrupted!=null && owner.CollectionInterrupted() || watchOrder || actor.sailing ||
                    (collectFor==null || GameMain.gameTick%600==0) && ColdRelief() ||
                    actor.package==null || actor.package.grids==null;
            }
            // A new wait window is not evidence of a finished kit. Count even interrupted walks.
            private readonly Dictionary<string,int> fleetPartTries=new Dictionary<string,int>();
            private static bool FleetKit(string key)
            {
                return key=="Wish" || key=="GasFleet" || key=="MineFleet" || key=="ImportShips";
            }
            private int FleetPartTries(string key)
            {
                int tries;
                return fleetPartTries.TryGetValue(key,out tries) ? tries : 0;
            }
            private bool KitLot()
            {
                long now=GameMain.gameTick;
                if(now<nextPart || kitNeeds.Count==0 || postponed.Count==0 || CollectionBusy() || StandRoom(stands,now)==0) return false;
                nextPart=now+600;
                foreach(string key in kitNeeds.Keys.Where(postponed.ContainsKey).OrderBy(PartPriority)
                    .ThenBy(k=>postponed[k]).ThenBy(k=>k,StringComparer.Ordinal))
                {
                    long refused;
                    // A kit refused at its start gate never reaches Postpone. It gets a new period here.
                    if(FleetKit(key) && now-postponed[key]>=216000) { postponed[key]=now; fleetPartTries.Remove(key); }
                    if(now-postponed[key]>=72000 || FleetPartTries(key)>=2 || PausedJob(key) || LostRow(key) ||
                        refusedKit.TryGetValue(key,out refused) && now-refused<36000 ||
                        PartPad(key) && (!LaunchWanted || !parent.owner.Launch.AtHome(actor))) continue;
                    foreach(var part in kitNeeds[key])
                    {
                        int id=part.Key;
                        if((PartReserve(id)>0 && HeldFor(key,id)==0) || !NetworkPart(id)) continue;
                        // Cover the balance missing from the bag. Price the row's banks and its hold once.
                        int need;
                        StationComponent maker;
                        string prior=name;
                        name=key;
                        try
                        {
                            need=part.Value-RemoteIndustry.Spendable(actor,id);
                            if(need<=0 || key=="Wish" && (wish==null || WishRoom(id)<need)) continue;
                            maker=SiloMaker(id,need);
                            if(maker==null || ReactorFuel.Room(actor.package,LDB.items.Select(id))<need) continue;
                            // Never start a synchronous workshop scan from the order loop.
                            long stock=Array.IndexOf(WorkshopParts,id)>=0 ? Available(id) : KitStock(id);
                            // A drone may commit the entire supply between the quote and
                            // the builder's visit. Collect a contested lot while the kit waits.
                            if(stock>=part.Value && !(ChainKit(key) && LaunchWanted &&
                                (id==1125 || id==1107 || id==1205 || id==1123 || id==1303) &&
                                flows.Values.Count(x=>x.In.Contains(id))>=2 &&
                                maker.storage.Any(s=>s.itemId==id && RemoteOreStation.Unreserved(s)>=need)))
                            {
                                if(RowBanks(id) && BalanceNote("kit stock/"+key,id.ToString()))
                                    Log("kit stand skipped row="+key+" item="+id+" stock="+stock+" need="+part.Value);
                                continue;
                            }
                        }
                        finally { name=prior; }
                        if(FleetKit(key)) fleetPartTries[key]=FleetPartTries(key)+1;
                        return StartPart(key,id,need,maker,false);
                    }
                }
                return false;
            }
            // The game's drone cursor rotates across pairs, irrespective of
            // waiting time. Carry one free lot without changing anybody's orders.
            private StationComponent loadBuyer;
            private long nextRowLoad;
            private int EmptyBuyer(StationComponent h,int item)
            {
                if(!Standing(h) || !owned.Contains(h) || f.transport.GetStationComponent(h.id)!=h ||
                    removalStores.ContainsKey(h.entityId) || PrivateItem(h,item) || FactoryStock.Foreign(f,h.entityId) ||
                    !PlayerStock.Allowed(f,h.entityId,item)) return -1;
                int i=Array.FindIndex(h.storage,x=>x.itemId==item);
                if(i<0 || PrivateSlot(h,i)) return -1;
                var s=h.storage[i];
                return s.localLogic==ELogisticStorage.Demand && s.remoteLogic==ELogisticStorage.None &&
                    s.count==0 && s.localOrder==0 && s.remoteOrder==0 && s.max>0 ? i : -1;
            }
            private bool RowLoad()
            {
                long now=GameMain.gameTick,oldest=now-7200;
                if(now<nextRowLoad || !LaunchWanted || finishingRockets || CollectionBusy() || StandRoom(stands,now)==0) return false;
                nextRowLoad=now+1800;
                int item=0;
                StationComponent buyer=null;
                foreach(var p in flows)
                {
                    var line=p.Value;
                    Copies group;
                    if(line.Full!=0 || line.Empty.Count!=1 || !copies.TryGetValue(RowKind(line.Key),out group) ||
                        group.Count<2 || now<line.LoadRetry || line.Seen<now-7200) continue;
                    var e=line.Empty.First();
                    if(e.Value>oldest || e.Key<1100 || e.Key==1802 || e.Key==1120 || rocketNeeds.At(e.Key)<=0 ||
                        !line.Out.Any(i=>rocketNeeds.At(i)>0) || PartReserve(e.Key)>0 || EmptyBuyer(p.Key,e.Key)<0) continue;
                    int waiting;
                    if(group.Waiting.TryGetValue(e.Key,out waiting) && waiting>=group.Count) continue;
                    buyer=p.Key; item=e.Key; oldest=e.Value;
                }
                if(buyer==null) return false;
                flows[buyer].LoadRetry=now+18000;
                int load=Math.Min(GameMain.history.logisticDroneCarries,ReactorFuel.Room(actor.package,LDB.items.Select(item)));
                var source=load>0 ? SiloMaker(item,load) : null;
                if(source==null || source==buyer) return false;
                loadBuyer=buyer; nextRowLoad=now+7200;
                Log("row load item="+item+" from="+source.id+" to="+buyer.id+" dry="+(now-oldest));
                return StartPart("RowLoad",item,load,source,false);
            }
            private bool CarryRowLoad()
            {
                int slot=EmptyBuyer(loadBuyer,siloItem);
                if(slot<0) { End("row supplied"); return true; }
                if(dock!=loadBuyer)
                {
                    if(!Near(dock)) return true;
                    long now=GameMain.gameTick;
                    if(standAt==0) { standAt=siloGain=now; siloStop=now+Math.Min(1800,StandRoom(stands,now)); }
                    int n=RemoteOreStation.TakeAvailable(dock,actor,siloItem,siloBatch,MakerSlot(dock,siloItem));
                    if(n>0) { FactoryStock.Changed(f); siloBatch-=n; }
                    int minimum=LogisticsSimulation.LoadMinimum(GameMain.history.logisticDroneCarries,EqualLoad);
                    if(siloBatch==collectNeed || siloBatch>0 && collectNeed-siloBatch<minimum && now-standAt<600 && now+60<siloStop) return true;
                    stands.Enqueue(new KeyValuePair<long,long>(now,now-standAt));
                    standAt=0; dock=loadBuyer;
                }
                if(!Near(dock)) return true;
                int count=Math.Min(collectNeed-siloBatch,RemoteIndustry.Spendable(actor,siloItem));
                int inc,put=0;
                lock(dock.storage)
                {
                    if(EmptyBuyer(dock,siloItem)==slot && count>0)
                    {
                        int n=actor.package.TakeItem(siloItem,Math.Min(count,dock.storage[slot].max),out inc);
                        if(n>0)
                        {
                            put=dock.AddItem(siloItem,n,inc);
                            if(put<n) actor.package.AddItemStacked(siloItem,n-put,(int)((long)inc*(n-put)/n),out inc);
                        }
                    }
                }
                if(put>0) FactoryStock.Changed(f);
                Log("row delivered item="+siloItem+" count="+put+" id="+dock.id);
                End("row load");
                return true;
            }
            private bool StartPart(string key,int item,int need,StationComponent maker,bool silo)
            {
                if(key=="Wish") Log("wish collect item="+item+" need="+need);
                collectFor=key; collectNeed=need; dock=maker; siloItem=item; siloBatch=need;
                standAt=siloGain=siloStop=0;
                name=silo ? "SiloStock" : "KitStock"; phase="collect"; start=GameMain.gameTick;
                Log("kit part item="+item+" need="+need+" id="+maker.id+" row="+flows[maker].Key+" for="+key);
                return true;
            }
            private void FinishPart(long now)
            {
                long ticks=standAt==0 ? 0 : Math.Max(0,Math.Min(now,siloStop)-standAt);
                if(ticks>0) stands.Enqueue(new KeyValuePair<long,long>(now,ticks));
                if(loadBuyer!=null)
                {
                    Flow line;
                    if(collectNeed==siloBatch && flows.TryGetValue(loadBuyer,out line)) line.LoadRetry=now+36000;
                    loadBuyer=null;
                }
                else if(siloBatch>0) siloPause[siloItem]=now+36000;
                // Only stands without success count against a fleet kit.
                if(siloBatch==0) fleetPartTries.Remove(collectFor);
                if(name=="SiloStock") nextSiloLot=siloBatch>0 ? now+3600 : now;
                else if(PartPad(collectFor)) nextGunLot=siloBatch>0 ? now+3600 : now;
                if(collectFor=="Wish" && wish!=null && collectNeed>siloBatch)
                {
                    wish.Retry=now;
                    if(siloItem==wish.Item) ReserveWish();
                }
                Log("kit part done item="+siloItem+" got="+(collectNeed-siloBatch)+" left="+siloBatch+" ticks="+ticks);
                if(collectNeed>siloBatch && HeldFor(collectFor,siloItem)>0) Log("kit hold row="+collectFor+" items="+string.Join(",",
                    heldParts.Where(p=>PartOwner(p.Value.Row)==PartOwner(collectFor)).Select(p=>p.Key+"x"+p.Value.Count)));
                collectFor=null; standAt=siloGain=siloStop=0;
                next=now+1;
            }
            private int MakerSlot(StationComponent h,int item)
            {
                if(!Standing(h) || !owned.Contains(h) || h.id<=0 || h.id>=f.transport.stationCursor ||
                    h.id>=f.transport.stationPool.Length || f.transport.stationPool[h.id]!=h ||
                    removalStores.ContainsKey(h.entityId) || FactoryStock.Foreign(f,h.entityId) ||
                    !PlayerStock.Allowed(f,h.entityId,item) || PrivateItem(h,item)) return -1;
                for(int i=0;i<h.storage.Length;i++)
                    if(h.storage[i].itemId==item)
                        return !PrivateSlot(h,i) && h.storage[i].localLogic==ELogisticStorage.Supply ? i : -1;
                return -1;
            }
            private static double PartRate(double rated,double hunger,double idle)
            {
                return rated*Math.Max(0,1-hunger-idle);
            }
            private StationComponent SiloMaker(int item,int need)
            {
                long until;
                if(siloPause.TryGetValue(item,out until) && GameMain.gameTick<until) return null;
                StationComponent best=null;
                double seconds=double.MaxValue;
                foreach(var pair in flows)
                {
                    var line=pair.Value;
                    if(!line.Out.Contains(item)) continue;
                    var h=pair.Key;
                    int slot=MakerSlot(h,item);
                    if(slot<0) continue;
                    int ready=RemoteOreStation.Unreserved(h.storage[slot]);
                    // A full coproduct stops the machines. Only the stock counts then.
                    bool stopped=line.Seen<=0 || GameMain.gameTick-line.Seen>7200 || line.Full!=0 && line.Full!=item;
                    double rate=stopped ? 0 : Math.Max(line.Rated.At(item)*.1,
                        PartRate(line.Rated.At(item),line.Hunger.Count==0 ? 0 : line.Hunger.Values.Max(),line.Idle.At(item)));
                    if(ready<need && !(rate>0)) continue;
                    double cost=(ready>=need ? 0 : (need-ready)*60/rate)+
                        (f.entityPool[h.entityId].pos-actor.position).magnitude/Math.Max(.1f,actor.mecha.walkSpeed);
                    if(cost<seconds) { best=h; seconds=cost; }
                }
                return best;
            }
            // Launch pads stand idle until the first silo builds a node. In a grown
            // home its parts come before the needs of the other rows.
            private bool PlanSilos()
            {
                var launch=parent.owner.Launch;
                if(!Purple || !feeds.Contains(6005) || launch==null || !launch.Pinned || launch.Parked || !launch.AtHome(actor)) return false;
                foreach(var b in LaunchSchedule)
                {
                    if(b.East!=2312 || installed.Contains(b.Key) || b.Key=="Silos2" && !SecondPairDue() ||
                        b.Key=="Silos3" && !ThirdPairDue()) continue;
                    if(!OrderAllowed(b.Key)) return false;
                    if(!CanPlanPad(b))
                    {
                        string wait=SiloWait(b);
                        if(BalanceNote("silo wait",wait)) Log("silo waits key="+b.Key+" for="+wait);
                        return LensRow() || !PausedJob("SiloStock") && SiloLot();
                    }
                    if(OrderBlock(b,null)) return true;
                    Refused(b);
                    return false;
                }
                return false;
            }
            private string SiloWait(Block b)
            {
                if(!Fed(1503)) return "rockets";
                if(!ReadyTower(Planetary)) return "tower";
                if(Available(Drone)<2) return "drones";
                int missing=(int)Math.Max(0,LaunchCount(b)-Available(2312));
                var recipe=LDB.recipes.Select(82);
                for(int i=0;missing>0 && i<recipe.Items.Length;i++)
                    if(Available(recipe.Items[i])<missing*recipe.ItemCounts[i]) return recipe.Items[i]+"x"+missing*recipe.ItemCounts[i];
                return "order";
            }
            // Only the end of a complete walk asks for lenses, and two silos take forty.
            private bool LensRow()
            {
                if(!Fed(1503) || installed.Contains("PadLens") || Available(1209)>=40 || !OrderAllowed("PadLens")) return false;
                var row=LaunchSchedule.First(b=>b.Key=="PadLens");
                // A refusal here would rest the row, and the walk could not order its missing inputs.
                if(!Choose(row) || !RowReady(row)) return false;
                if(OrderBlock(row,null)) return true;
                Refused(row);
                return false;
            }
            // The sphere is laid out with the first nine ejectors. Rows downstream
            // take every processor of a grown home, so the worker collects what is short.
            private long nextGunLot;
            private bool GunsDue(string key)
            {
                if(key=="Ejectors") return true;
                if(!installed.Contains("Ejectors")) return false;
                // Guns that rest for want of sails or open cells need no company. A kit that was begun is finished.
                if(!heldParts.Values.Any(p=>p.Row==key && p.Count>0) && (Stored(1501)<1800 ||
                    parent.owner.Launch.SurveyDemand(GameMain.history.dysonNodeAbsorbInterval,GameMain.history.solarSailLife).OpenCP<=0)) return false;
                if(key=="Ejectors2") return SparePadRoom() || extraPlots>=8 || launchLand.ContainsKey(key);
                if(key=="Ejectors3") return ThirdPadDue();
                return installed.Contains("Ejectors3") && Pads(2311)<18 && ThirdPadDue();
            }
            private bool PlanGuns()
            {
                var launch=parent.owner.Launch;
                if(!Purple || !feeds.Contains(6005) || !feeds.Contains(1305) || !feeds.Contains(1501) ||
                    launch==null || !launch.Pinned || launch.Parked || !launch.AtHome(actor)) return false;
                var row=LaunchSchedule.FirstOrDefault(b=>b.East==2311 && !installed.Contains(b.Key) && GunsDue(b.Key));
                if(row==null || !OrderAllowed(row.Key)) return false;
                if(CanPlanPad(row))
                {
                    if(OrderBlock(row,null)) return true;
                    Refused(row);
                    return false;
                }
                return !PausedJob("KitStock") && QuoteParts(row.Key,()=>GunLot(row));
            }
            private int TowerParts(int item)
            {
                int parts=item==1103 || item==1106 || item==1303 ? 40 : item==1206 ? 20 : 0;
                return parts>0 && PlayerStock.Grown(f) && ImportAvailable(Planetary)<=0 ? parts : 0;
            }
            private bool GunLot(Block row)
            {
                long now=GameMain.gameTick;
                if(now<nextGunLot || CollectionBusy() || StandRoom(stands,now)==0 ||
                    !Fed(1501) || !GameMain.history.RecipeUnlocked(71)) return false;
                nextGunLot=now+3600;
                if(Available(Drone)<2)
                {
                    if(BalanceNote("gun wait","drones")) Log("guns wait key="+row.Key+" for=drones");
                    return false;
                }
                int missing=(int)Math.Max(0,LaunchCount(row)-Available(2311));
                if(missing==0 && TowerParts(1303)==0) return false;
                var recipe=LDB.recipes.Select(71);
                // The parts of a new tower come in the same order as those of the silos.
                // Two launch pads that hold them in opposite orders wait for each other.
                foreach(int item in new[]{1205,1201,1303,1103,1106,1206})
                {
                    int i=Array.IndexOf(recipe.Items,item);
                    int all=(i<0 ? 0 : missing*recipe.ItemCounts[i])+TowerParts(item);
                    if(all==0 || Available(item)+(item==1201 ? Available(1101) : 0)>=all) continue;
                    int need=all-RemoteIndustry.Spendable(actor,item);
                    var source=need<=0 || PartReserve(item)>0 || ReactorFuel.Room(actor.package,LDB.items.Select(item))<need ? null : SiloMaker(item,need);
                    if(BalanceNote("gun wait",item+"x"+all+(source==null ? "" : " id="+source.id)))
                        Log("guns wait key="+row.Key+" for="+item+"x"+all+" bag="+(all-need)+" held="+PartReserve(item)+
                            " id="+(source==null ? 0 : source.id));
                    // What cannot be had now makes the parts behind it useless.
                    return source!=null && StartPart(row.Key,item,need,source,false);
                }
                return false;
            }
            // Parts collected one by one stay in the bag until the pair is paid.
            internal int PartsDue(int item) { return Math.Max(PartReserve(item),SiloReserve(item)); }
            private int SiloReserve(int item)
            {
                if(!PlayerStock.Grown(f) || item!=1107 && item!=1125 && item!=1209 && item!=1305) return 0;
                if(!Purple || !feeds.Contains(1503) || !feeds.Contains(6005) || parent.owner.Launch==null ||
                    installed.Contains("Silos2") && !ThirdPairDue() || installed.Contains("Silos") && !SecondPairDue()) return 0;
                var recipe=LDB.recipes.Select(82);
                int i=Array.IndexOf(recipe.Items,item);
                return i<0 ? 0 : (int)Math.Max(0,2-Available(2312))*recipe.ItemCounts[i];
            }
            private bool SiloLot()
            {
                long now=GameMain.gameTick;
                var order=parent.owner.Launch;
                if(now<nextSiloLot || !feeds.Contains(6005) || !feeds.Contains(1503) ||
                    installed.Contains("Silos2") && !ThirdPairDue() || order==null || !order.Pinned || order.Parked ||
                    !order.AtHome(actor) || !GameMain.history.RecipeUnlocked(82)) return false;
                nextSiloLot=now+3600;
                int wanted=installed.Contains("Silos2") && !PlayerStock.Grown(f) && Pads(2312)==3 ? 1 : 2;
                int missing=(int)Math.Max(0,wanted-Available(2312));
                if(missing==0 && TowerParts(1303)==0 || installed.Contains("Silos") && !SecondPairDue()) return false;
                var recipe=LDB.recipes.Select(82);
                bool grown=PlayerStock.Grown(f);
                if(grown && (CollectionBusy() || StandRoom(stands,now)==0)) return false;
                string key=installed.Contains("Silos2") ? "Silos3" : installed.Contains("Silos") ? "Silos2" : "Silos";
                // Chips are the scarcest part. A grown home plans its collector
                // flights apart from this order. Another pad that holds one part of
                // a tower gets the rest of it first.
                bool claimed=false;
                foreach(int item in grown ? new[]{1305,1303,1125,1107,1103,1106,1206} : new[]{1125,1107,1305})
                {
                    int i=Array.IndexOf(recipe.Items,item),tower=TowerParts(item);
                    if(i<0 && (tower==0 || Available(item)+HeldFor(key,item)>=tower) || item==1107 && imports.FlightDue && !grown) continue;
                    if(claimed && tower>0) continue;
                    if(grown && PartReserve(item)>0 && HeldFor(key,item)==0) { claimed|=tower>0; continue; }
                    int need=(i<0 ? 0 : missing*recipe.ItemCounts[i])+tower-RemoteIndustry.Spendable(actor,item)-(grown ? HeldFor(key,item) : 0);
                    if(need<=0 || ReactorFuel.Room(actor.package,LDB.items.Select(item))<need) continue;
                    int lot=Math.Min(need,item==1107 ? 30 : 8);
                    var source=grown ? SiloMaker(item,need) : owned.Where(h=>f.transport.GetStationComponent(h.id)==h && !PrivateItem(h,item) &&
                        h.storage.Any(s=>s.itemId==item && s.localLogic==ELogisticStorage.Supply &&
                            RemoteOreStation.Unreserved(s)>=lot))
                        .OrderBy(h=>(f.entityPool[h.entityId].pos-actor.position).sqrMagnitude).FirstOrDefault();
                    if(source==null) continue;
                    if(grown) return StartPart(key,item,need,source,true);
                    dock=source; siloItem=item; siloBatch=need; siloGain=siloStop=0;
                    name="SiloStock"; start=now; phase="collect";
                    return true;
                }
                return false;
            }
            private bool StopPart(long now)
            {
                // Old saves contain the silo walk but no maker or hold validation.
                if(collectFor==null)
                {
                    if(phase!="collect" || !PlayerStock.Grown(f)) return false;
                    End("silo replan");
                    return true;
                }
                if(!PlayerStock.Grown(f) || CollectionBusy() || now-jobStamp>=36000 ||
                    standAt>0 && (now>=siloStop || now-siloGain>=5400) ||
                    PartPad(collectFor) && (!LaunchWanted || route==null && !parent.owner.Launch.AtHome(actor)) ||
                    loadBuyer!=null && EmptyBuyer(loadBuyer,siloItem)<0 ||
                    (loadBuyer==null || dock!=loadBuyer) && (MakerSlot(dock,siloItem)<0 || !flows.ContainsKey(dock) || !flows[dock].Out.Contains(siloItem)))
                {
                    End("pickup stopped");
                    return true;
                }
                return false;
            }
            private bool CollectSiloLot()
            {
                if(loadBuyer!=null) return CarryRowLoad();
                var order=parent.owner.Launch;
                if(collectFor==null && (order==null || order.Parked || !order.AtHome(actor) || !owned.Contains(dock) ||
                    dock==null || dock.storage==null || PrivateItem(dock,siloItem) ||
                    f.transport.GetStationComponent(dock.id)!=dock)) { End("unavailable"); return true; }
                if(!Near(dock)) return true;
                int slot=Array.FindIndex(dock.storage,s=>s.itemId==siloItem && s.localLogic==ELogisticStorage.Supply);
                int n=RemoteOreStation.TakeAvailable(dock,actor,siloItem,siloBatch,slot);
                if(n>0) FactoryStock.Changed(f);
                if(collectFor!=null)
                {
                    long now=GameMain.gameTick;
                    if(standAt==0) { standAt=siloGain=now; siloStop=now+StandRoom(stands,now); }
                    if(n>0)
                    {
                        siloGain=now; siloBatch-=n;
                        HoldPart(n,now);
                        if(now>=nextPartNews)
                        {
                            nextPartNews=now+216000;
                            CompanionNews.Tell("kit.collect",siloItem);
                        }
                    }
                    if(siloBatch>0) return true;
                    End("pickup "+siloItem+" left="+siloBatch);
                    return true;
                }
                End("pickup "+siloItem+"x"+n);
                return true;
            }
            // Survey once when the station labs open. These are only
            // planning exclusions. Nothing is installed or claimed in game.
            private sealed class LaunchPlot
            {
                internal Vector3 Center;
                internal BuildPreview[] Parts;
                internal float Extent;
                internal PlanetFactory Factory;
                internal static float Radius(BuildPreview part)
                {
                    if(part.desc.isBelt || part.desc.isInserter) return .65f;
                    var box=part.desc.buildCollider;
                    return Mathf.Sqrt(box.ext.x*box.ext.x+box.ext.z*box.ext.z)+
                        Mathf.Sqrt(box.pos.x*box.pos.x+box.pos.z*box.pos.z);
                }
                internal bool Blocks(BuildPreview part)
                {
                    var p=part.lpos;
                    float d=(p-Center).sqrMagnitude;
                    if(part.desc.isStation && d<(part.desc.isStellarStation ? 841 : 225)) return true;
                    // A proposed gun can reach past the ordinary footprint of
                    // a held silo or station. The inverse is also checked by Fits.
                    if(Factory!=null && d<=(Extent+25)*(Extent+25) &&
                        (part.desc.isEjector || MuzzleClearance.For(Factory).Reserved.Length!=0))
                        foreach(var held in Parts)
                            if(part.desc.isEjector && !MuzzleClearance.Apart(Factory,p,held.desc,held.lpos,held.lrot) ||
                                held.desc.isEjector && !MuzzleClearance.Apart(Factory,held.lpos,part.desc,p,part.lrot))
                            { MuzzleClearance.For(Factory).Refusals++; return true; }
                    float extra=Radius(part)+.6f;
                    if(d>(Extent+extra)*(Extent+extra)) return false;
                    foreach(var held in Parts)
                    {
                        float gap=Radius(held)+extra;
                        if((held.lpos-p).sqrMagnitude<gap*gap) return true;
                    }
                    return false;
                }
            }
            private readonly Dictionary<string,LaunchPlot> launchLand=new Dictionary<string,LaunchPlot>();
            private bool surveyedLaunch;
            // Plots are not serialized. A restored BlockWorks starts a new survey.
            private void PublishGuns()
            {
                MuzzleClearance.For(f).Reserved=launchLand.Values.SelectMany(p=>p.Parts).Where(p=>p.desc.isEjector).ToArray();
            }
            private void ReleasePlot(string key)
            {
                if(launchLand.Remove(key)) PublishGuns();
            }
            private bool PadReach(BuildPreview[] layout,Vector3 approach)
            {
                return AutoBuilder.WorksitesReachable(SurfaceGround.Survey(f.planet,actor.position),layout,approach,actor.mecha.buildArea-2);
            }
            private bool HitsPlot(string key,IEnumerable<BuildPreview> list)
            {
                if(losses.Count>0 && ClearedGround(key,list)) return true;
                if(launchLand.Count==0) return false;
                foreach(var pair in launchLand)
                    if(pair.Key!=key && list.Any(pair.Value.Blocks)) return true;
                return false;
            }
            private void YieldPlots(IEnumerable<BuildPreview> list)
            {
                foreach(var key in launchLand.Where(p=>list.Any(p.Value.Blocks)).Select(p=>p.Key).ToArray())
                {
                    ReleasePlot(key);
                    Log("launch plot "+key+" yields to "+name);
                }
                // The next survey looks for another place.
                surveyedLaunch=false;
            }
            private BuildPreview[] KeepLand(SurfacePower power,BuildPreview[] current)
            {
                power.StockedWind=Available(2203)>=80;
                power.KeepClear=f.veinPool.Take(f.veinCursor).Where(v=>v.id>0 && v.type==EVeinType.Oil &&
                    v.minerCount==0 && v.amount>0).Select(v=>v.pos).ToArray();
                power.RowRank=RankRooms();
                power.RowRooms=Rooms().Count;
                if(launchLand.Count==0) return current;
                return current.Concat(launchLand.Values.SelectMany(p=>p.Parts)).ToArray();
            }
            private IEnumerable<Vector3> RowSites(string key)
            {
                LaunchPlot p;
                if(launchLand.TryGetValue(key,out p)) yield return p.Center;
                // Edge to edge first. The free sampling only fills in.
                if(failures==0 && LaunchSchedule.All(b=>b.Key!=key))
                {
                    foreach(var step in RoomSteps()) yield return Vector3.zero;
                    foreach(var room in rooms) yield return room.At;
                }
                foreach(var candidate in Sites()) yield return candidate;
            }
            // The whole factory takes about this many towers. Pack the rows
            // that are still to come on the ground that is free today, the
            // nearest first. Nothing is built or claimed here: a turbine
            // merely looks for another spot, a row starts its search here.
            private const int RowGoal=230;
            private const float RoomEast=13.5f,RoomNorth=8f;
            private sealed class RowRoom
            {
                internal Vector3 At,East,North;
                internal bool Holds(Vector3 p,float extra)
                {
                    var d=p-At;
                    return Math.Abs(Vector3.Dot(d,North))<RoomNorth+extra && Math.Abs(Vector3.Dot(d,East))<RoomEast+extra;
                }
            }
            private List<RowRoom> rooms;
            private long roomsAt;
            private static long RoomCell(Vector3 p,float size,int x,int y,int z)
            {
                return ((Mathf.FloorToInt(p.x/size)+x+512)*1024L+Mathf.FloorToInt(p.y/size)+y+512)*1024L+
                    Mathf.FloorToInt(p.z/size)+z+512;
            }
            private static void Put<T>(Dictionary<long,List<T>> cells,long key,T value)
            {
                List<T> cell;
                if(!cells.TryGetValue(key,out cell)) cells[key]=cell=new List<T>();
                cell.Add(value);
            }
            private static bool Near<T>(Dictionary<long,List<T>> cells,Vector3 p,float size,Func<T,bool> test)
            {
                List<T> cell;
                for(int x=-1;x<=1;x++) for(int y=-1;y<=1;y++) for(int z=-1;z<=1;z++)
                    if(cells.TryGetValue(RoomCell(p,size,x,y,z),out cell))
                        for(int i=0;i<cell.Count;i++) if(test(cell[i])) return true;
                return false;
            }
            private List<RowRoom> Rooms()
            {
                foreach(var step in RoomSteps()) { }
                return rooms;
            }
            private IEnumerable<int> RoomSteps()
            {
                if(rooms!=null && GameMain.gameTick-roomsAt<600) yield break;
                bool sliced=windPlan is PlacementCursor;
                var found=new List<RowRoom>();
                if(plots==null || !HasReader)
                {
                    rooms=found; roomsAt=GameMain.gameTick;
                    yield break;
                }
                const float near=16f,wide=32f;
                var used=new Dictionary<long,List<Vector3>>();
                for(int i=1;i<f.entityCursor;i++)
                {
                    if(sliced && i%128==0) yield return 1;
                    if(f.entityPool[i].id==i) Put(used,RoomCell(f.entityPool[i].pos,near,0,0,0),f.entityPool[i].pos);
                }
                for(int i=1;i<f.prebuildCursor;i++)
                {
                    if(sliced && i%128==0) yield return 1;
                    if(f.prebuildPool[i].id==i) Put(used,RoomCell(f.prebuildPool[i].pos,near,0,0,0),f.prebuildPool[i].pos);
                }
                for(int i=1;i<f.veinCursor;i++)
                {
                    if(sliced && i%128==0) yield return 1;
                    if(f.veinPool[i].id==i && f.veinPool[i].amount>0) Put(used,RoomCell(f.veinPool[i].pos,near,0,0,0),f.veinPool[i].pos);
                }
                foreach(var part in launchLand.Values.SelectMany(l=>l.Parts)) Put(used,RoomCell(part.lpos,near,0,0,0),part.lpos);
                var ports=f.transport.stationPool.Take(f.transport.stationCursor).Where(s=>s!=null && s.id>0 && s.isStellar &&
                    s.entityId>0).Select(s=>f.entityPool[s.entityId].pos).ToArray();
                var centers=owned.Concat(new[]{hub}).Select(s=>f.entityPool[s.entityId].pos).ToArray();
                var taken=new Dictionary<long,List<RowRoom>>();
                int limit=Math.Max(30,RowGoal-owned.Count);
                IEnumerable<Vector3> ranked;
                if(sliced)
                {
                    var byDistance=new SortedDictionary<float,List<Vector3>>();
                    int count=0;
                    foreach(var point in plots)
                    {
                        if(count++%32==0) yield return 1;
                        float distance=centers.Sum(x=>(x-point).magnitude);
                        List<Vector3> tied;
                        if(!byDistance.TryGetValue(distance,out tied)) byDistance.Add(distance,tied=new List<Vector3>());
                        tied.Add(point);
                    }
                    ranked=byDistance.Values.SelectMany(list=>list);
                }
                else ranked=plots.OrderBy(p=>centers.Sum(x=>(x-p).magnitude));
                int examined=0;
                foreach(var p in ranked)
                {
                    if(found.Count>=limit) break;
                    if(sliced && examined++%16==0) yield return 1;
                    var rot=Maths.SphericalRotation(p,0);
                    var room=new RowRoom { At=p,East=rot*Vector3.right,North=rot*Vector3.forward };
                    if(ports.Any(s=>(s-p).sqrMagnitude<841f) || Near(used,p,near,x=>room.Holds(x,0)) ||
                        Near(taken,p,wide,x=>Math.Abs(Vector3.Dot(x.At-p,room.East))<2*RoomEast-1 &&
                            Math.Abs(Vector3.Dot(x.At-p,room.North))<2*RoomNorth-1)) continue;
                    found.Add(room);
                    Put(taken,RoomCell(p,wide,0,0,0),room);
                }
                rooms=found; roomsAt=GameMain.gameTick;
            }
            private Func<Vector3,int> RankRooms()
            {
                var list=Rooms();
                if(list.Count==0) return null;
                const float near=16f,wide=32f;
                var places=new Dictionary<long,List<int>>();
                for(int i=0;i<list.Count;i++) Put(places,RoomCell(list[i].At,wide,0,0,0),i);
                // Iron and copper decide the rate of the last twenty hours.
                // Keep the room around their untouched veins for a pad.
                var ore=new Dictionary<long,List<Vector3>>();
                for(int i=1;i<f.veinCursor;i++)
                {
                    var v=f.veinPool[i];
                    if(v.id==i && v.amount>0 && v.minerCount==0 && (v.productId==1001 || v.productId==1002))
                        Put(ore,RoomCell(v.pos,near,0,0,0),v.pos);
                }
                return pos=>{
                    if(Near(ore,pos,near,v=>(v-pos).sqrMagnitude<near*near)) return 0;
                    int best=int.MaxValue;
                    Near(places,pos,wide,i=>{ if(i<best && list[i].Holds(pos,1.6f)) best=i; return false; });
                    return best;
                };
            }
            private IEnumerator<int> landSurvey;
            private string surveyingKey;
            private long surveyStart;
            private long surveyLast;
            private bool HoldLaunchLand()
            {
                if(surveyedLaunch || !HasReader || parent.owner.Launch==null ||
                    parent.owner.Launch.Parked || !parent.owner.Launch.Pinned) return false;
                if(landSurvey==null)
                {
                    surveyStart=GameMain.gameTick;
                    landSurvey=SurveyLaunchLand().GetEnumerator();
                }
                // Visits can suspend the survey for minutes. Charge only ticks offered to it.
                else if(GameMain.gameTick>surveyLast+1) surveyStart+=GameMain.gameTick-surveyLast-1;
                surveyLast=GameMain.gameTick;
                string prior=name;
                int tries=failures;
                long allowance=SearchBudget.Ticks(3);
                if(allowance<=0) return true;
                long deadline=System.Diagnostics.Stopwatch.GetTimestamp()+ allowance;
                try
                {
                    name=surveyingKey;
                    failures=0;
                    if(surveyingKey!=null && surveyingKey.StartsWith("Ejectors") && !PadLive(f.planet))
                    {
                        landSurvey.Dispose(); landSurvey=null;
                        return false;
                    }
                    while(landSurvey.MoveNext())
                        if(System.Diagnostics.Stopwatch.GetTimestamp()>=deadline) return true;
                    landSurvey.Dispose();
                    landSurvey=null;
                    surveyedLaunch=true;
                    Log("launch plots "+string.Join(",",launchLand.Keys)+" ticks="+(GameMain.gameTick-surveyStart));
                    return false;
                }
                finally
                {
                    if(surveyingKey!=null && surveyingKey.StartsWith("Ejectors"))
                        TraceStep("survey.gunPad",deadline-allowance);
                    name=prior; failures=tries;
                }
            }
            private IEnumerable<int> SurveyLaunchLand()
            {
                var world=f.planet;
                foreach(var key in new[]{"Silos","Ejectors","Prism","Sail","Component","Rod","Rocket","PadLens","Ejectors2"})
                {
                    if(installed.Contains(key) || launchLand.ContainsKey(key) || key=="Prism" && Supply(1111)>=125) continue;
                    surveyingKey=name=key;
                    var b=LaunchSchedule.First(x=>x.Key==key);
                    int tried=0,checkedPads=0;
                    LaunchPlot ordinary=null;
                    foreach(var pos in Sites())
                    {
                        // The sky scorer and silo sampler can yield between
                        // patches even before a valid tower centre is found.
                        yield return 0;
                        if(pos==Vector3.zero) continue;
                        if(++tried>2500) break;
                        var r=new LayoutPlanner.StationRow(world,pos,Planetary,0,true) {Basic=!PadRecipe(b.East)};
                        if(!StationPlacement.Fits(world,r.Tower.desc,pos,r.Tower.lrot) ||
                            HitsPlot(key,r.Layout)) continue;
                        if(b.East==2311)
                        {
                            foreach(int step in r.GunPadSteps(b.Count,b.Count,false,null)) yield return step;
                            if(!r.PadReady) continue;
                        }
                        else if(!Generate(r,key,b.East,b.Count,b.West,b.More,b.Cascade,false)) continue;
                        var layout=r.Layout.ToArray();
                        if(!MuzzleClearance.Layout(f,layout) || HitsPlot(key,layout) || HitsWell(layout)) continue;
                        bool blocked=false;
                        foreach(var m in layout)
                        {
                            if(m.desc.isBelt || m.desc.isInserter) continue;
                            if(b.East==2311) yield return 1;
                            if(!SurfaceGround.FacilityFits(world,m.desc,m.lpos,m.lrot)) { blocked=true; break; }
                        }
                        if(blocked) continue;
                        if(b.East==2311) yield return 1;
                        if(!LandingGround.Fits(f,layout)) continue;
                        Vector3 approach;
                        if(!StationPlacement.TryApproach(world,actor.position,pos,r.Tower.desc,out approach)) continue;
                        if(b.East==2311 && !PadReach(layout,approach)) continue;
                        var pad=key=="Component" || key=="Rocket" ? SprayPlot(key,r,layout) : layout;
                        var guard=(pad ?? layout).Where(m=>!m.desc.isInserter).ToArray();
                        var plot=new LaunchPlot {Factory=f,Center=pos,Parts=guard,
                            Extent=guard.Max(m=>(m.lpos-pos).magnitude+LaunchPlot.Radius(m))};
                        if(pad!=null) { ordinary=plot; break; }
                        if(ordinary==null) ordinary=plot;
                        if(++checkedPads>=8) break;
                    }
                    if(ordinary!=null)
                    {
                        launchLand.Add(key,ordinary);
                        if(b.East==2311) PublishGuns();
                    }
                }
            }

            // Protect a minute of science at the actual consumers, not
            // uncommitted stock at the source. Rods draw deuterium from
            // hydrogen. Protect the strange-matter and casimir feeds too.
            private readonly List<KeyValuePair<StationComponent,int>> launchInlets=new List<KeyValuePair<StationComponent,int>>();
            private int inletItem;
            private long nextInletCheck;
            private int Buffered(int product,int ingredient)
            {
                int held=0;
                foreach(var h in owned)
                {
                    if(f.transport.GetStationComponent(h.id)!=h ||
                        !h.storage.Any(s=>s.itemId==product && s.localLogic==ELogisticStorage.Supply)) continue;
                    foreach(var s in h.storage)
                        if(s.itemId==ingredient && s.localLogic==ELogisticStorage.Demand) held+=s.count;
                }
                return held;
            }
            // Rockets nobody has made yet. A tower takes five thousand of
            // them, and each binds the graphene of ninety sails.
            private long rocketsAt=-1,rocketsLeft,sailsLeft,openLeft;
            // SurveyDemand already subtracts the sphere's orders and flying
            // sails. Add only magazines outside its own launcher receipts.
            private void PlayerLoads(LaunchContext order,ref long rockets,ref long sails)
            {
                if(order.Layer==null || order.Layer.dysonSphere==null || order.Layer.dysonSphere.starData==null ||
                    order.Layer.dysonSphere.starData.planets==null) return;
                var sphere=order.Layer.dysonSphere;
                var swarm=sphere.swarm;
                foreach(var body in sphere.starData.planets)
                {
                    var world=body==null ? null : body.factory;
                    var sys=world==null ? null : world.factorySystem;
                    if(sys==null || world.entityPool==null || world.powerSystem==null) continue;
                    for(int k=1;sys.siloPool!=null && k<sys.siloCursor;k++)
                    {
                        var u=sys.siloPool[k];
                        int id=u.entityId;
                        if(u.id!=k || u.bulletId!=1503 || u.bulletCount<=0 || id<=0 || id>=world.entityCursor ||
                            world.entityPool[id].id!=id || world.entityPool[id].siloId!=k ||
                            world==f && order.Receipts.ContainsKey(id) || FactoryStock.Generation(world,id)>0 ||
                            FactorySurvey.NetworkFraction(world.powerSystem,u.pcId,id)<=0) continue;
                        rockets+=u.bulletCount;
                    }
                    if(swarm==null || swarm.orbits==null) continue;
                    for(int k=1;sys.ejectorPool!=null && k<sys.ejectorCursor;k++)
                    {
                        var u=sys.ejectorPool[k];
                        int id=u.entityId;
                        if(u.id!=k || u.bulletId!=1501 || u.bulletCount<=0 || id<=0 || id>=world.entityCursor ||
                            world.entityPool[id].id!=id || world.entityPool[id].ejectorId!=k ||
                            world==f && order.Receipts.ContainsKey(id) || FactoryStock.Generation(world,id)>0 ||
                            u.orbitId<=0 || u.orbitId>=swarm.orbitCursor || u.orbitId>=swarm.orbits.Length ||
                            swarm.orbits[u.orbitId].id!=u.orbitId || !swarm.orbits[u.orbitId].enabled ||
                            FactorySurvey.NetworkFraction(world.powerSystem,u.pcId,id)<=0) continue;
                        sails+=u.bulletCount;
                    }
                }
            }
            // The next latitude is of no use while the open one lasts for hours. A drone that
            // carries twice as much feeds every row: without it the towers wait for each other.
            internal bool LoadsFirst
            {
                get { return feeds.Contains(6005) && LaunchWanted && GameMain.history.dysonNodeLatitude>=15 &&
                    RocketsDue()>0 && openLeft>=900 && !LatitudeTight; }
            }
            // 30 and 60 degrees open no additional nodes on the polar
            // design. Allow time for both levels, plus a quarter hour for
            // deliveries, before diverting the reader to larger drones.
            internal bool LatitudeTight
            {
                get
                {
                    float lat=GameMain.history.dysonNodeLatitude;
                    if(lat<15 || lat>=FullSpherePlan.RequiredLatitude || !installed.Contains("Silos") ||
                        !LaunchWanted || RocketsDue()<=0) return false;
                    long cubes=CubesLeft(6005,lat==15 || lat==45 ? 2 : 1);
                    return openLeft<=Math.Min(20,Supply(1503))*(15+cubes/45d);
                }
            }
            private long RocketsDue()
            {
                var order=parent.owner.Launch;
                if(order==null) return long.MaxValue/4;
                if(order.Parked) { rocketsAt=-1; return rocketsLeft=sailsLeft=openLeft=0; }
                if(rocketsAt<0 || GameMain.gameTick<rocketsAt || GameMain.gameTick-rocketsAt>=600)
                {
                    rocketsAt=GameMain.gameTick;
                    var need=order.SurveyDemand(GameMain.history.dysonNodeAbsorbInterval,GameMain.history.solarSailLife);
                    PlayerLoads(order,ref need.LoadedR,ref need.LoadedE);
                    // Before the first shell is laid out the order knows no size.
                    rocketsLeft=need.PlanSP<=0 && need.PlanCP<=0 && order.Layer==null ? long.MaxValue/4 :
                        need.PlanSP-need.LoadedR-Stored(1503);
                    sailsLeft=need.PlanCP-need.Free-need.LoadedE-Stored(1501);
                    openLeft=need.OpenSP-need.LoadedR-Stored(1503);
                }
                return rocketsLeft;
            }
            // Every point and cell that is left lies in stock, in the pads or
            // in orbit. A new row could only hold the worker when the last
            // cell closes, as a coater did for four minutes in T99.
            private bool ShellCovered()
            {
                if(!LaunchWanted || GameMain.history.dysonNodeLatitude<FullSpherePlan.RequiredLatitude ||
                    RocketsDue()>0 || sailsLeft>0) return false;
                // The pads still need current for what lies in them. With a
                // weak grid the worker goes on building.
                var grid=f.powerSystem;
                int net=hub==null || grid==null || hub.pcId<=0 || hub.pcId>=grid.consumerCursor ? 0 : grid.consumerPool[hub.pcId].networkId;
                return net>0 && net<grid.netCursor && grid.netPool[net]!=null && grid.netPool[net].consumerRatio>=.99;
            }
            // Two full loads lie at the colliders and strange matter holds
            // its own. The rods take nothing from the study then. The wide
            // gap between both limits saves walks to the slot.
            private bool spareD;
            private bool SpareDeuterium()
            {
                int study=Buffered(1127,1121);
                long gas=Available(1120);
                if(study>=150 && gas>=1000 && Available(1121)>=240) spareD=true;
                else if(study<60 || gas<400) spareD=false;
                return spareD;
            }
            // Eight cold plants take 120 MW from the very rows that make
            // their rods. The rockets wait until the plants hold a stock.
            private bool plantsFirst;
            private long holdUntil,holdAgain;
            private bool Ignition { get { return GameMain.gameTick<holdUntil; } }
            private void HoldIgnition(long rods,long tubes,long alloy,long rings)
            {
                long now=GameMain.gameTick;
                if(!Ignition)
                {
                    holdUntil=now+36000; holdAgain=holdUntil+36000;
                    Log("fusion reserve until="+holdUntil+" rows="+fusionRows.Count+" rods="+rods+
                        " tubes="+tubes+" alloy="+alloy+" rings="+rings);
                }
                // Only take control of existing, unedited demand slots. Leave
                // the rod makers fed until there is proof of ignition fuel.
                if(fusionRows.Count==0 && (tubes<64 || alloy<116 || rings<100))
                    foreach(var p in flows)
                    {
                        if(p.Value.Key!="Frame" && p.Value.Key!="LaunchFrame" && p.Value.Key!="Rod" ||
                            !Standing(p.Key) || !owned.Contains(p.Key)) continue;
                        foreach(var s in p.Key.storage)
                        {
                            if(s.localLogic!=ELogisticStorage.Demand || s.remoteLogic!=ELogisticStorage.None ||
                                !(s.itemId==1124 && tubes<64 || (p.Value.Key!="Rod" || rods>=32) &&
                                (s.itemId==1107 && alloy<116 || s.itemId==1205 && rings<100))) continue;
                            var pair=new KeyValuePair<StationComponent,int>(p.Key,s.itemId);
                            if(launchInlets.Contains(pair)) continue;
                            launchInlets.Add(pair); inletModes[pair]=(int)ELogisticStorage.Demand;
                        }
                    }
                nextInletCheck=0;
            }
            // Without a row to light, the reserve only starves the rockets.
            private void ReleaseRods(string cause)
            {
                if(holdUntil==0) return;
                holdUntil=0; holdAgain=GameMain.gameTick+36000; nextInletCheck=0;
                foreach(var pair in launchInlets)
                    if(pair.Value==1802 && !(PlayerStock.Grown(f) && LaunchWanted) || cause=="commissioned" && (pair.Value==1124 || pair.Value==1107 || pair.Value==1205))
                        inletLocks.Remove(pair);
                Log("fusion reserve released cause="+cause+" rods="+Available(1802)+" rows="+fusionRows.Count);
            }
            // What the rocket towers can still take in, and ten minutes of rockets.
            private long RocketAppetite()
            {
                double n=10*RocketRods();
                foreach(var pair in launchInlets)
                    if(pair.Value==1802 && Standing(pair.Key))
                        foreach(var s in pair.Key.storage)
                            if(s.itemId==1802) n+=Math.Max(0,s.max-s.count-Math.Max(0,s.localOrder));
                return (long)Math.Ceiling(n);
            }
            private bool RocketDrawing()
            {
                return launchInlets.Any(p=>p.Value==1802 && Standing(p.Key) &&
                    p.Key.storage.Any(s=>s.itemId==1802 && s.localLogic==ELogisticStorage.Demand));
            }
            // Use the last actual generator load, with a quarter-load floor for
            // quiet ticks. Shared rods count once. A stranded district wins even
            // if another tower is full.
            private double FuelMinutes()
            {
                if(fusionRows.Count==0) return 999;
                var ps=f==null ? null : f.powerSystem;
                if(ps==null || ps.genPool==null || f.entityPool==null || f.transport==null) return 0;
                double heat=LDB.items.Select(1802).HeatValue,held=0,burn=0;
                foreach(var h in fusionRows)
                {
                    List<int> ids;
                    if(!Standing(h) || !hardware.TryGetValue(h.id,out ids)) continue;
                    double local=SlotCount(h,1802),rate=0;
                    foreach(int id in ids)
                    {
                        if(id<=0 || id>=f.entityCursor || id>=f.entityPool.Length || f.entityPool[id].protoId!=2211 || !Marked(id)) continue;
                        int k=f.entityPool[id].powerGenId;
                        if(k<=0 || k>=ps.genCursor || k>=ps.genPool.Length) continue;
                        var g=ps.genPool[k];
                        if(g.id!=k || g.entityId!=id || g.genEnergyPerTick<=0) continue;
                        if(g.fuelEnergy<=0 && g.fuelCount<=0) return 0;
                        local+=(g.fuelId==1802 ? g.fuelCount : 0)+g.fuelEnergy/heat;
                        rate+=3600d*g.useFuelPerTick/heat*Math.Max(.25,(double)g.generateCurrentTick/g.genEnergyPerTick);
                    }
                    if(local<4*rate) return 0;
                    held+=local; burn+=rate;
                }
                return burn>0 ? (held+LocalSupply(1802))/burn : 0;
            }
            private bool RodEmergency()
            {
                return Ignition || fusionRows.Count>0 && FuelMinutes()<4;
            }
            private bool PlantsServed()
            {
                if(Ignition || name=="Fusion") return false;
                if(PlayerStock.Grown(f) && LaunchWanted)
                {
                    if(fusionRows.Count==0) return true;
                    double minutes=FuelMinutes();
                    plantsFirst=minutes<25 || !(lastRodOutput>0 && GameMain.gameTick-lastRodOutput<=7200 ||
                        LocalSupply(1802)>=300);
                    return !plantsFirst;
                }
                bool low=false,ready=true;
                foreach(var h in fusionRows)
                    if(h!=null && h.storage!=null && f.transport.GetStationComponent(h.id)==h)
                        foreach(var s in h.storage)
                            if(s.itemId==1802 && s.localLogic==ELogisticStorage.Demand)
                            {
                                low|=s.count*4<s.max;
                                ready&=s.count>=Math.Min(50,s.max);
                            }
                if(low && Available(1802)<50) plantsFirst=true;
                else if(ready && plantsFirst)
                {
                    plantsFirst=false;
                    Log("fusion stocked rows="+fusionRows.Count+" rods="+Available(1802));
                }
                return !plantsFirst;
            }
            // A walk to a slot costs more than the few pieces between two
            // limits. Remember which one was passed last.
            private readonly HashSet<string> latched=new HashSet<string>();
            private bool Latch(string key,bool on,bool off)
            {
                if(on) latched.Add(key); else if(off) latched.Remove(key);
                return latched.Contains(key);
            }
            private bool CanDraw(int item)
            {
                if(item==1802) return PlantsServed();
                if(item==1120)
                {
                    long gas=Available(1120);
                    return Latch("relief",false,gas<1000 || margin>=1000000L);
                }
                if(item==1124 || item==1107 || item==1205)
                    return !Ignition || fusionRows.Count>0;
                // The components in stock cover the rest of the rockets.
                if(item==1501)
                {
                    long due=2*RocketsDue()-Stored(1502);
                    return !Latch("parts",due<=0,due>=80);
                }
                if(item==1305 && RocketsDue()<=0) return false;
                if(GameMain.history.dysonNodeLatitude>=FullSpherePlan.RequiredLatitude) return true;
                if(!feeds.Contains(6005)) return false;
                // The plants burn rods for as long as they stand. In T69 a
                // heap of 600 rockets shut the colliders' lane, and forty
                // minutes later 360 MW were cold.
                if(item==1121 && WindSpent && Stored(6005)<CubesLeft(6005))
                {
                    int study=Buffered(1127,1121);
                    long d=Available(1121);
                    if(Latch("studyD",study<60 && d<240,study>=150 || d>=450)) return false;
                }
                if(item==1121 && (Ignition || WindSpent || fusionRows.Count>0 || SpareDeuterium())) return true;
                long cubes=Stored(6005);
                if(GameMain.history.dysonNodeLatitude<15)
                {
                    var topic=GameMain.history.TechState(1523);
                    if(topic.hashNeeded<=0 || topic.hashUploaded<topic.hashNeeded*.75)
                        return Latch("cubes",cubes>=300,cubes<150);
                }
                // The sphere needs more hours than the study from here on.
                else return !Latch("heap",Stored(1503)>=600,Stored(1503)<400);
                if(cubes>=60) return true;
                if(item==1305) return Buffered(6005,1305)>=15;
                return (Buffered(1127,1121)>=150 || Buffered(6005,1127)>=15) &&
                    (Buffered(1126,1120)>=180 || Buffered(1305,1126)>=30 || Buffered(6005,1305)>=15);
            }
            private ELogisticStorage InletMode(int id,bool buys)
            {
                if(!buys) return ELogisticStorage.Supply;
                if(feeds.Contains(6005) && id==1120 && (name=="Heat" || name=="Heat2") ||
                    (name=="Rocket" || name=="Rocket2") && (id==1305 || id==1802) || name=="Rod" && id==1121 ||
                    (name=="Component" || name=="Component2" || name=="Component3") && id==1501)
                {
                    if(!launchInlets.Any(p=>p.Key==dock && p.Value==id))
                        launchInlets.Add(new KeyValuePair<StationComponent,int>(dock,id));
                    var mode=CanDraw(id) ? ELogisticStorage.Demand : ELogisticStorage.None;
                    inletModes[new KeyValuePair<StationComponent,int>(dock,id)]=(int)mode;
                    return mode;
                }
                return ELogisticStorage.Demand;
            }
            // A negative mode relinquishes the slot for the life of this tower.
            private readonly Dictionary<KeyValuePair<StationComponent,int>,int> inletModes=
                new Dictionary<KeyValuePair<StationComponent,int>,int>();
            private int InletSetting(KeyValuePair<StationComponent,int> pair)
            {
                int mode;
                if(inletModes.TryGetValue(pair,out mode)) return mode;
                var h=pair.Key;
                int i=h==null || h.storage==null ? -1 : Array.FindIndex(h.storage,s=>s.itemId==pair.Value);
                return i<0 ? -1 : (int)h.storage[i].localLogic;
            }
            private bool MaySetInlet(KeyValuePair<StationComponent,int> pair,int slot)
            {
                int expected=InletSetting(pair);
                var h=pair.Key;
                if(slot<0 || PrivateSlot(h,slot) || expected<0 || h.storage[slot].remoteLogic!=ELogisticStorage.None ||
                    expected!=(int)h.storage[slot].localLogic)
                {
                    inletModes[pair]=-1;
                    return false;
                }
                inletModes[pair]=expected;
                return true;
            }
            private readonly Dictionary<KeyValuePair<StationComponent,int>,long> inletLocks=
                new Dictionary<KeyValuePair<StationComponent,int>,long>();
            private bool DrawInlet(StationComponent h,int item)
            {
                if(item==1802 && PlayerStock.Grown(f) && LaunchWanted &&
                    h.storage.Any(s=>s.itemId==1802 && s.localLogic==ELogisticStorage.Demand))
                    return !Ignition && FuelMinutes()>=12;
                Flow line;
                return CanDraw(item) || (item==1107 || item==1205) && flows.TryGetValue(h,out line) &&
                    line.Key=="Rod" && Available(1802)<32;
            }
            private bool ReviewInlets()
            {
                if(holdUntil>0 && !Ignition) ReleaseRods("expired");
                // The freeze after a standstill saves walks between the valves.
                // It must not keep a closed inlet of the launch rows shut.
                bool free=SwitchAllowed("Launch inlet"),paused=PausedJob("Launch inlet");
                if(!free && !LaunchWanted || !LaunchWanted && !feeds.Contains(6005) && holdAgain==0 ||
                    GameMain.gameTick<nextInletCheck || launchInlets.Count==0) return false;
                nextInletCheck=GameMain.gameTick+1800;
                IEnumerable<KeyValuePair<StationComponent,int>> review=launchInlets;
                if(PlayerStock.Grown(f) && LaunchWanted) review=review.OrderByDescending(p=>p.Value==1802);
                foreach(var pair in review)
                {
                    var h=pair.Key;
                    if(!LaunchWanted && (pair.Value==1305 || pair.Value==1501 || pair.Value==1121 && holdAgain==0)) continue;
                    if(h==null || h.storage==null || !owned.Contains(h) || f.transport.GetStationComponent(h.id)!=h) continue;
                    int slot=Array.FindIndex(h.storage,s=>s.itemId==pair.Value);
                    if(!MaySetInlet(pair,slot)) continue;
                    var logic=h.storage[slot].localLogic;
                    bool rods=pair.Value==1802 && PlayerStock.Grown(f) && LaunchWanted;
                    if(!free && !rods && (pair.Value==1120 || logic!=ELogisticStorage.None &&
                        (paused || pair.Value!=1802 || !Ignition))) continue;
                    if((logic==ELogisticStorage.Demand || logic==ELogisticStorage.None) &&
                        (logic==ELogisticStorage.Demand)!=DrawInlet(h,pair.Value))
                    {
                        long locked;
                        if((rods || feeds.Contains(6005)) && inletLocks.TryGetValue(pair,out locked) && GameMain.gameTick<locked)
                        {
                            if(rods)
                            {
                                // Old saves also carry the original 5/20 minute locks.
                                bool open=logic==ELogisticStorage.Demand;
                                long changed=locked-(open ? 18000 : 72000);
                                if(!(open && RodEmergency()) && (GameMain.gameTick-changed<7200 ||
                                    !open && h.storage[slot].count>0 && LocalSupply(1802)<300)) continue;
                            }
                            else if(!(pair.Value==1802 && (logic==ELogisticStorage.Demand ? ColdFusion() : Available(1802)>=300))) continue;
                        }
                        // A temporary kit hold only merits a special trip
                        // when the buyer is about to take another load.
                        if(Ignition && logic==ELogisticStorage.Demand &&
                            (pair.Value==1107 || pair.Value==1124 || pair.Value==1205) &&
                            h.storage[slot].count*2>=h.storage[slot].max)
                        {
                            float reach=Math.Min(22,actor.mecha.buildArea-2);
                            if((actor.position-f.entityPool[h.entityId].pos).sqrMagnitude>reach*reach) continue;
                        }
                        if(!free) Log("launch inlet during freeze item="+pair.Value+" station="+h.id+" was="+logic);
                        name="Launch inlet"; phase="inlet"; dock=h; inletItem=pair.Value; start=GameMain.gameTick;
                        return true;
                    }
                }
                return false;
            }
            private bool SetInlet()
            {
                int id=inletItem;
                if(!LaunchWanted && !feeds.Contains(6005) && holdAgain==0 || dock==null || dock.storage==null || !owned.Contains(dock) || !launchInlets.Any(p=>p.Key==dock && p.Value==id) ||
                    f.transport.GetStationComponent(dock.id)!=dock) { End("inlet closed"); return true; }
                if(!Near(dock)) return true;
                int slot=Array.FindIndex(dock.storage,s=>s.itemId==id);
                var pair=new KeyValuePair<StationComponent,int>(dock,id);
                if(MaySetInlet(pair,slot))
                {
                    var s=dock.storage[slot];
                    var before=s.localLogic;
                    var after=DrawInlet(dock,id) ? ELogisticStorage.Demand : ELogisticStorage.None;
                    if((before==ELogisticStorage.Demand || before==ELogisticStorage.None) &&
                        s.remoteLogic==ELogisticStorage.None && before!=after)
                    {
                        f.transport.SetStationStorage(dock.id,slot,id,ImportStationPower.SlotLimit(s.max),after,ELogisticStorage.None,actor);
                        inletModes[pair]=(int)after;
                        RememberSettings(dock);
                        FactoryStock.Changed(f);
                        if(id==1107 || id==1124 || id==1205 || id==1802) nextInletCheck=0;
                        if(id==1120 && after==ELogisticStorage.Demand)
                        {
                            marginAt=0;
                            if(dock==heater && !installed.Contains("Heat2")) cooldown["Heat2"]=GameMain.gameTick+7200;
                        }
                        long locked=0;
                        bool rods=id==1802 && PlayerStock.Grown(f) && LaunchWanted;
                        if(rods || feeds.Contains(6005))
                        {
                            inletLocks.TryGetValue(pair,out locked);
                            if(GameMain.gameTick<locked && rods)
                                Log("rod inlet early station="+dock.id+" mode="+after+" held="+s.count+" fuelMin="+Math.Round(FuelMinutes())+" lock="+locked);
                            else if(GameMain.gameTick<locked) Log("cold fusion emergency inlet="+dock.id+" rods="+s.count+" lock="+locked);
                            // An opened rod inlet may close again for the next reserve.
                            inletLocks[pair]=locked=GameMain.gameTick+(id==1802 && after==ELogisticStorage.Demand ? 18000 : 72000);
                        }
                        Log("launch demand "+id+" "+before+" to "+after+" station="+dock.id+" held="+s.count+" until="+holdUntil+" locked="+locked);
                    }
                }
                End("done");
                return true;
            }

            // Both pads and the tower of the row lie full. Only a third pad
            // throws more sails then.
            private bool ThirdPadDue()
            {
                if(!installed.Contains("Ejectors2") || Stored(1501)<3400) return false;
                SparePadRoom();
                return extraPlots>=30 && RocketsDue()<long.MaxValue/4 && sailsLeft>=12000;
            }
            private int Pads(int type)
            {
                var order=parent.owner.Launch;
                return order.Installed(type)+order.ColdPads.Count(x=>x.Type==type);
            }
            private int extraPlots;
            private long nextExtraSurvey;
            private bool extraRoom;
            private bool SparePadRoom()
            {
                if(GameMain.history.dysonNodeLatitude<15 || plots==null) return false;
                if(GameMain.gameTick>=nextExtraSurvey)
                {
                    if(MuzzleClearance.WaitForGround(f)) return extraRoom;
                    nextExtraSurvey=GameMain.gameTick+36000;
                    var power=QuotedGrid();
                    var desc=LDB.items.Select(Planetary).prefabDesc;
                    extraPlots=power.BlockReserve(power.BlockGrid())>=1200000L ?
                        plots.Where(p=>StationPlacement.Fits(f.planet,desc,p,Maths.SphericalRotation(p,0))).Take(200).Count() : 0;
                    extraRoom=extraPlots==200;
                }
                return extraRoom;
            }

            private long nextPadStock;
            private IEnumerable<Block> LaunchOrders()
            {
                if(!Purple) yield break;
                if(parent.owner.Launch==null || parent.owner.Launch.Parked) yield break;
                if(GameMain.gameTick>=nextPadStock && (!installed.Contains("Silos2") || !installed.Contains("Ejectors2")))
                {
                    nextPadStock=GameMain.gameTick+36000;
                    Log("pad stock "+string.Join(" ",new[]{1107,1125,1209,1305,1103,1201,1303,1205,2311,2312}
                        .Select(id=>id+"x"+Available(id))));
                }
                foreach(var b in LaunchSchedule)
                {
                    if(installed.Contains(b.Key)) continue;
                    if(b.East==2311 && !feeds.Contains(1305)) continue;
                    if(b.Key=="Prism" && feeds.Contains(1111))
                    {
                        // The mall may already export prisms. Credit it, then
                        // cover the shortfall from stone instead of its glass.
                        if(Supply(1111)<125 && feeds.Contains(1005) && OrderAllowed(b.Key) &&
                            GameMain.history.RecipeUnlocked(57) && GameMain.history.RecipeUnlocked(11)) yield return b;
                        continue;
                    }
                    if(b.Key=="Silos2" && !SecondPairDue() || b.Key=="Silos3" && !ThirdPairDue()) continue;
                    if(b.Key=="Ejectors2" && (!installed.Contains("Ejectors") || Stored(1501)<1800 ||
                        !SparePadRoom() && extraPlots<8 && !launchLand.ContainsKey(b.Key))) continue;
                    if(b.Key=="Ejectors3" && !ThirdPadDue()) continue;
                    if(b.Key=="Ejectors4" && (!installed.Contains("Ejectors3") || Pads(2311)>=18 || !ThirdPadDue())) continue;
                    if(b.Key=="PadLens" && (!feeds.Contains(6005) || installed.Contains("Silos2") || Available(2312)>=4 || Available(1209)>=80)) continue;
                    if(PadRecipe(b.East) ? CanPlanPad(b) : Choose(b)) yield return b;
                }
            }
            private static bool PadRecipe(int id) { return id==2311 || id==2312; }
            private bool CanPlanPad(Block b)
            {
                string prior=quoteRow;
                quoteRow=b.Key;
                try { return CheckPadStock(b); }
                finally { quoteRow=prior; }
            }
            private bool CheckPadStock(Block b)
            {
                int type=b.East;
                var order=parent.owner.Launch;
                long until;
                if(order==null || !order.Pinned || order.Parked || !order.AtHome(actor) || !GameMain.history.ItemUnlocked(type) ||
                    feeds.Contains(6005) && HeldRow(b.Key) || cooldown.TryGetValue(b.Key,out until) && GameMain.gameTick<until ||
                    !Fed(type==2312 ? 1503 : 1501) || !ReadyTower(Planetary) || Available(Drone)<2) return false;
                int missing=(int)Math.Max(0,LaunchCount(b)-Available(type));
                var recipe=LDB.recipes.Select(type==2312 ? 82 : 71);
                if(missing>0 && (!GameMain.history.RecipeUnlocked(recipe.ID) ||
                    // The replicator turns plates into gears on the way. A busy
                    // turbine row leaves none in the slots for hours.
                    recipe.Items.Where((id,i)=>Available(id)+(id==1201 ? Available(1101) : 0)<missing*recipe.ItemCounts[i]+TowerParts(id)).Any())) return false;
                return new[]{1103,1106,1206,1303}.All(id=>{ int n=TowerParts(id); return n==0 || Array.IndexOf(recipe.Items,id)>=0 && missing>0 || Available(id)>=n; });
            }

            // A tower and its two narrow outlet lanes do not require the
            // large dry rectangle used to preselect assembler sites. Survey
            // independent snapped centres, retaining all native placement
            // checks for the tower, every machine and the complete order.
            private IEnumerable<Vector3> SiloSites()
            {
                var world=f.planet;
                var rot=Maths.SphericalRotation(actor.position,failures*47);
                int samples=(int)(4*Math.PI*world.realRadius*world.realRadius/18);
                var desc=LDB.items.Select(Planetary).prefabDesc;
                var seen=new HashSet<Vector3>();
                for(int i=0;i<samples;i++)
                {
                    if((landSurvey!=null || windPlan is PlacementCursor) && i%32==0) yield return Vector3.zero;
                    var p=world.aux.Snap(SurfaceGround.DistantPad(rot,world.realRadius,i,samples),true);
                    Vector3 ground;
                    if(!seen.Add(p) || !SurfaceGround.TryDry(world,p,out ground) ||
                        bad.Any(x=>(x-p).sqrMagnitude<=64) ||
                        !StationPlacement.Fits(world,desc,p,Maths.SphericalRotation(p,0))) continue;
                    var g=new BeltSurfaceGrid(world,p);
                    if(g.Contains(new BeltRouting.Cell(0,-5)) && g.Contains(new BeltRouting.Cell(0,5))) yield return p;
                }
            }
            private int LaunchCount(Block b)
            {
                int tries;
                if(b.East==2312 && (attempts.TryGetValue(b.Key,out tries) && tries>0 ||
                    b.Key=="Silos3" && !PlayerStock.Grown(f) && Pads(2312)==3)) return 1;
                return b.Count;
            }
            // Two silos need more than twelve hours for the whole sphere.
            // Once rockets wait for them the second pair outranks every row,
            // however little ground is left for others.
            private bool ThirdPairDue()
            {
                // A site retry can legally commission only half of a pair.
                if(!PlayerStock.Grown(f))
                    return LaunchWanted && installed.Contains("Silos2") && !installed.Contains("Silos3") &&
                        Pads(2312)<4 && Stored(1503)>=120 && RocketsDue()>900;
                if(!LaunchWanted || !installed.Contains("Silos2") || installed.Contains("Silos3") ||
                    RocketGoal()<=10 || GameMain.history.dysonNodeLatitude<15 || RocketsDue()<=600) return false;
                int pads=Pads(2312);
                return pads*5<RocketGoal() && Stored(1503)>=60;
            }
            private bool SecondPairDue()
            {
                if(!installed.Contains("Silos") || finishingRockets && PlayerStock.Grown(f)) return false;
                if(!FirstPairFull()) return true;
                long stock=Stored(1503);
                return GameMain.history.dysonNodeLatitude>=15 && (stock>=60 || installed.Contains("Rocket2")) &&
                    RocketsDue()+stock>600;
            }
            private bool FirstPairFull()
            {
                var order=parent.owner.Launch;
                return order.Installed(2312)+order.ColdPads.Count(x=>x.Type==2312)>=2;
            }

            private IEnumerable<Vector3> SkySites(IEnumerable<Vector3> sites)
            {
                var order=parent.owner.Launch;
                if(order==null || order.Parked) yield break;
                var sphere=GameMain.data.dysonSpheres[f.planet.star.index] ?? GameMain.data.CreateDysonSphere(f.planet.star.index);
                order.Check(sphere);
                if(order.Parked || !DysonLaunch.PadOrbit(sphere)) yield break;
                long windowAt=System.Diagnostics.Stopwatch.GetTimestamp();
                var window=new LaunchWindow(f.planet,sphere,landSurvey==null ? GameMain.gameTick : surveyStart);
                TraceDetail("search.gunPad.window",windowAt);
                var desc=LDB.items.Select(2311).prefabDesc;
                var coverage=new int[window.WindowTicks/120];
                // Each launcher tests every orbit over the entire window. Keep
                // the receipt order and one prediction epoch across the yields.
                bool slice=landSurvey==null && windPlan is PlacementCursor && PlayerStock.SliceHome(f);
                var positions=order.Receipts.Values.Where(r=>r.Type==2311 && order.Valid(r.Entity,2311))
                    .Concat(order.ColdPads.Where(r=>r.Type==2311)).Select(x=>x.Position).ToArray();
                foreach(var position in positions)
                {
                    if(slice) yield return Vector3.zero;
                    var profile=window.Evaluate(position,desc,1,coverage,0);
                    LaunchSite.AddShots(coverage,profile.ShotsBySample,profile.Shots);
                }
                // The first pad may still be a reserved plot. Look for the
                // hours that it leaves open.
                LaunchPlot first;
                if(landSurvey!=null && !installed.Contains("Ejectors") && launchLand.TryGetValue("Ejectors",out first))
                    foreach(var part in first.Parts.Where(p=>p.desc.isEjector))
                    {
                        var profile=window.Evaluate(part.lpos,desc,1,coverage,0);
                        LaunchSite.AddShots(coverage,profile.ShotsBySample,profile.Shots);
                    }
                // Give nearby sites the score of their patch. Preserve the
                // grid-distance order inside a patch to limit relay costs.
                var nearby=sites.Take(2500).ToArray();
                var scores=new Dictionary<Vector3,double>();
                var patches=new List<Vector3>();
                foreach(var p in nearby)
                {
                    var patch=patches.FirstOrDefault(x=>(p-x).sqrMagnitude<32*32);
                    if(patch==Vector3.zero)
                    {
                        if(landSurvey!=null || windPlan is PlacementCursor) yield return Vector3.zero;
                        patch=p; patches.Add(p);
                        var result=window.Evaluate(p,desc,1,coverage,0);
                        scores[p]=result.Shots+result.GapShots*.75;
                    }
                    scores[p]=scores[patch];
                }
                foreach(var site in nearby.OrderByDescending(p=>scores[p])) yield return site;
            }
            private void RegisterPad()
            {
                if(row==null || row.LaunchTaps.Count==0) return;
                var order=parent.owner.Launch;
                if(order==null || order.Parked || !order.AtHome(actor))
                    throw new ProductionSiteUnavailable("launch order changed");
                order.Check(GameMain.data.dysonSpheres[f.planet.star.index]);
                if(order.Parked) throw new ProductionSiteUnavailable("launch suspended");
                foreach(var pair in row.LaunchTaps)
                {
                    var arm=pair.Key;
                    int id=job.GetBuiltEntity(arm.output);
                    int type=arm.output.item.ID;
                    int tap=job.GetBuiltEntity(arm), belt=job.GetBuiltEntity(arm.input), head=job.GetBuiltEntity(pair.Value);
                    if(id<=0 || tap<=0 || belt<=0 || head<=0)
                        throw new ProductionSiteUnavailable("missing pad receipt");
                    order.Commission(id,type,tap,belt,head);
                    order.ParkPad(id);
                }
                order.VerifyFeeds();
                if(order.Installed(2311)+order.ColdPads.Count(x=>x.Type==2311)>=9)
                    order.PrepareSky(GameMain.data.dysonSpheres[f.planet.star.index]);
                Log(name+" registered silos="+order.Installed(2312)+" ejectors="+order.Installed(2311)+" cold="+order.ColdPads.Count()+" droneMin="+dock.deliveryDrones);
            }
            private int LaunchLimit(int item,bool buys,int cap)
            {
                if(row!=null && row.LaunchTaps.Count>0) return (int)(10*row.Inputs[item]);
                // Every rod binds twenty hydrogen, every frame six graphene.
                // Ten minutes of them are a buffer, five thousand a loss.
                if(!buys && item==1503) return 5000;
                if(!buys && (item==1501 || item==1502 || item==1125 || item==1802))
                    return item==1501 ? 2000 : item==1125 ? 600 : 400;
                if(!buys && (item==1205 || item==1107 || item==1305)) return Math.Max(cap,240);
                if(buys && (name=="Component" && item==1125 || name=="Rocket" && item==1305 ||
                    name=="Sail" && item==1123 ||
                    name=="Rod" && (item==1107 || item==1205 || item==1121))) return 100;
                return cap;
            }
        }
    }

    internal sealed partial class LayoutPlanner
    {
        internal sealed partial class StationRow
        {
            internal readonly Dictionary<BuildPreview,BuildPreview> LaunchTaps=new Dictionary<BuildPreview,BuildPreview>();
            internal bool LaunchPad(int type,int count,bool flip)
            {
                if(type==2311) return GunPad(count,count,flip,null);
                bool silo=type==2312;
                int ammo=silo ? 1503 : 1501;
                double rate=count*(silo ? 5 : 20);
                Inputs.Add(ammo,rate);
                var unit=LDB.items.Select(type);
                var sorter=LDB.items.Select(2011);
                var machines=new List<BuildPreview>();
                int lanes=silo ? count : 1;
                for(int i=0;i<lanes;i++)
                {
                    int dir=(i==0 ? 1 : -1)*(flip ? -1 : 1);
                    int taps=count/lanes;
                    int start=silo ? (count==1 ? 11 : 13) : 7;
                    int end=start+(taps-1)*3+1;
                    Lane(ammo,rate/lanes,true,false,3*dir,0,end*dir,0);
                    if(invalid) return false;
                    var cells=Enumerable.Range(3,end-2).Select(x=>new Cell(x*dir,0)).ToList();
                    var head=tiles[cells[0]];
                    for(int k=0;k<taps;k++)
                    {
                        int x=(start+k*3)*dir;
                        var tile=tiles[new Cell(x,0)];
                        var side=(grid.World(new Cell(x,1))-tile.lpos).normalized;
                        if((k+i)%2!=0) side=-side;
                        BuildPreview machine,arm;
                        if(!SupplyRow.TryPair(planet,unit,sorter,ammo,tile.lpos,side,cells,grid,machines,out machine,out arm) &&
                            (!silo || !SupplyRow.TryPair(planet,unit,sorter,ammo,tile.lpos,-side,cells,grid,machines,out machine,out arm)))
                            return false;
                        arm.input=tile;
                        int span;
                        if(SorterPlacement.Geometry(planet.factory,arm,out span)!=EBuildCondition.Ok ||
                            SorterPerMinute(sorter,span)<rate/count) return false;
                        machines.Add(machine);
                        Layout.Add(machine); Layout.Add(arm);
                        LaunchTaps.Add(arm,head);
                    }
                }
                var lat=Layout.Select(p=>BlueprintUtils.GetLatitudeRad(p.lpos.normalized)).ToArray();
                return BlueprintUtils.GetAreaCount(lat.Min(),lat.Max(),planet.aux.activeGrid.segment)==1;
            }
            internal bool OpenPad(int count,int least)
            {
                return GunPad(count,least,false,null);
            }

            private static Cell PadTile(int lane,int n)
            {
                return lane<2 ? new Cell(lane==0 ? n : -n,0) : new Cell(0,lane==2 ? n : -n);
            }

            // Extend all usable rays one cell at a time. Stop paying for each
            // belt just past its last tap, and omit a ray with no customers.
            internal bool GunPad(int count,int least,bool flip,SiteRecovery recovery)
            {
                foreach(int step in GunPadSteps(count,least,flip,recovery)) { }
                return PadReady;
            }

            internal bool PadReady;
            internal IEnumerable<int> GunPadSteps(int count,int least,bool flip,SiteRecovery recovery)
            {
                PadReady=false;
                const int ammo=1501;
                var unit=LDB.items.Select(2311);
                var sorter=LDB.items.Select(2011);
                var units=new List<BuildPreview>();
                var found=new List<Tuple<int,int,BuildPreview,BuildPreview>>();
                var rays=new List<Cell>[4];
                var next=new int[4,2];
                if(invalid || count<1 || least<1) yield break;
                for(int i=0;i<4;i++)
                {
                    if(Socket(PadTile(i,3))>=0) rays[i]=new List<Cell>();
                    else invalid=false; // Only this optional outlet is unavailable.
                }
                yield return 1;
                int tested=0;
                // Even a lone straight outlet can carry five pairs at nine-cell pitch.
                for(int end=3;end<=48 && units.Count<count;end++)
                for(int j=0;j<4 && units.Count<count;j++)
                {
                    int lane=flip ? j^1 : j;
                    var cells=rays[lane];
                    if(cells==null) continue;
                    if(++tested>3) { tested=1; yield return 1; }
                    var cell=PadTile(lane,end);
                    if(!grid.Contains(cell)) { rays[lane]=null; continue; }
                    var point=grid.World(cell);
                    if(!LandingGround.BeltFits(planet.factory,point+point.normalized*.4f,0) &&
                        (recovery==null || !recovery.Fits(new[]{Unit(LDB.items.Select(2001),point,Maths.SphericalRotation(point,0))})))
                    { rays[lane]=null; continue; }
                    cells.Add(cell);
                    int tap=end-1;
                    if(tap<10 || tap<next[lane,0] && tap<next[lane,1]) continue;
                    yield return 1;
                    tested=0;
                    var at=grid.World(PadTile(lane,tap));
                    var side=Vector3.Cross(at.normalized,point-at).normalized;
                    for(int k=0;k<2 && units.Count<count;k++)
                    {
                        if(tap<next[lane,k]) continue;
                        BuildPreview machine,arm;
                        bool placed=SupplyRow.TryLanePair(planet,unit,sorter,ammo,at,k==0 ? side : -side,cells,grid,units,
                            Tower,recovery,out machine,out arm);
                        yield return 1;
                        if(!placed) continue;
                        units.Add(machine);
                        found.Add(Tuple.Create(lane,tap,machine,arm));
                        next[lane,k]=tap+7;
                    }
                }
                if(found.Count<least) yield break;
                Inputs.Add(ammo,20*found.Count);
                foreach(var lane in found.GroupBy(p=>p.Item1))
                {
                    var start=PadTile(lane.Key,3);
                    var end=PadTile(lane.Key,lane.Max(p=>p.Item2)+1);
                    yield return 1;
                    Lane(ammo,20*lane.Count(),true,false,start.X,start.Y,end.X,end.Y);
                    if(invalid) yield break;
                    var head=tiles[start];
                    foreach(var p in lane)
                    {
                        yield return 1;
                        var arm=p.Item4;
                        arm.input=tiles[PadTile(lane.Key,p.Item2)];
                        int span;
                        if(SorterPlacement.Geometry(planet.factory,arm,out span)!=EBuildCondition.Ok ||
                            SorterPerMinute(sorter,span)<20) yield break;
                        Layout.Add(p.Item3); Layout.Add(arm);
                        LaunchTaps.Add(arm,head);
                    }
                }
                yield return 1;
                var lat=new float[Layout.Count];
                for(int i=0;i<lat.Length;i++)
                {
                    if(i>0 && i%32==0) yield return 1;
                    lat[i]=BlueprintUtils.GetLatitudeRad(Layout[i].lpos.normalized);
                }
                yield return 1;
                PadReady=BlueprintUtils.GetAreaCount(lat.Min(),lat.Max(),planet.aux.activeGrid.segment)==1;
            }

            internal string PadShape()
            {
                var counts=new int[4];
                foreach(var head in LaunchTaps.Values)
                    for(int i=0;i<4;i++)
                    {
                        BuildPreview first;
                        if(tiles.TryGetValue(PadTile(i,3),out first) && first==head) counts[i]++;
                    }
                return "pad shape guns="+LaunchTaps.Count+" lanes="+string.Join("/",counts)+" cells="+Belts.Count+
                    " tower="+LaunchTaps.Keys.Min(a=>(a.output.lpos-Tower.lpos).magnitude).ToString("F2");
            }
            // All glass arrives on the two outside lanes from the smelters.
            // Return the prisms on the inner lanes, one per face.
            private void FinishPrism(Side q,Side upstream)
            {
                Sum(Products,q.Result,q.Output*q.Count);
                for(int k=0;k<q.Stacks;k++)
                {
                    int sign=single || k%2==0 ? 1 : -1;
                    if(k==0 || k==1 && !single)
                        Lane(q.Result,q.Output*(single ? q.Count : (q.Count+1)/2),false,true,-q.Length,sign,-3,sign);
                    int x=-(6+q.S.Pitch/2+(single ? k : k/2)*q.S.Pitch);
                    int y=sign*(1+(sign>0 ? q.S.South : q.S.North));
                    var pos=grid.World(new Cell(x,y));
                    var unit=Unit(q.M,pos,Maths.SphericalRotation(pos,q.S.Yaw));
                    unit.recipeId=q.R.ID; unit.parameters=new[]{0}; unit.paramCount=1;
                    Layout.Add(unit);
                    var inner=sign>0 ? q.S.Negative : q.S.Positive;
                    var outer=sign>0 ? q.S.Positive : q.S.Negative;
                    Arm(unit,outer[0],x,sign*(1+q.S.North+q.S.South),1,upstream.Result,q.Rate(upstream.Result),true);
                    Arm(unit,inner[0],x,sign,1,q.Result,q.Output,false);
                }
            }
        }
    }
}

namespace DspLayoutPlanner
{
    internal sealed partial class DysonResearch
    {
        private long nextShellCheck;
        private bool FinishStationShell(long tick)
        {
            if(growingLayer==null || launchOrder==null || launchOrder.Parked || preparation==null ||
                history.dysonNodeLatitude<FullSpherePlan.RequiredLatitude || tick<nextShellCheck) return false;
            nextShellCheck=tick+60;
            var p=FullSpherePlan.Read(growingLayer);
            Status=string.Format("Dyson SP {0}/{1} CP {2}/{3}",p.Built,p.Structure,p.Absorbed,p.Cells);
            if(p.OrderedRockets!=0 || p.OrderedSails!=0 ||
                !LaunchSimulation.ShellComplete(p.Structure,p.Built,p.Cells,p.Absorbed,growingLayer.energyGenCurrentTick))
                return false;
            var layer=DysonForecast.Register(launchOrder,true);
            if(layer==null || layer!=growingLayer || launchOrder.Parked) return false;
            preparation.Dispose();
            preparation=null;
            launch=new DysonLaunch(layer.dysonSphere,supplies,foreignOreDemand,layer,expansion).Attach(launchOrder,false);
            return true;
        }
    }
}
