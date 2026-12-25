using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;

namespace DspLayoutPlanner
{
    // Unity keeps only a neighbourhood of the human and their cursor active.
    // Registered buildings and paid/unpaid prebuilds exist even outside it.
    internal static partial class ConstructionClearance
    {
        private const float BeltRadius = 0.28f;
        private const float BeltHeight = 0.4f;

        private struct Shape
        {
            internal Vector3 Center, Half, X, Y, Z;
            internal float Radius;
            internal bool Belt, Port, Power, Sorter;
            internal int Owner;
            internal BuildPreview Part;

            internal static Shape Tile(Vector3 center)
            {
                return new Shape { Center = center, Belt = true, Radius = BeltRadius };
            }

            internal static Shape Node(Vector3 center, PrefabDesc d)
            {
                float separation = d.geothermal ? PowerSimulation.GeothermalSpacing :
                    d.windForcedPower ? PowerSimulation.WindSpacing : PowerSimulation.NodeSpacing;
                return new Shape { Center=center, Power=true, Radius=separation*0.5f };
            }

            internal static Shape Box(ColliderData box, Vector3 position, Quaternion rotation)
            {
                Quaternion q = rotation * box.q;
                return new Shape {
                    Center = position + rotation * box.pos, Half = box.ext, Radius = box.ext.magnitude,
                    X = q * Vector3.right, Y = q * Vector3.up, Z = q * Vector3.forward
                };
            }

            internal float Projection(Vector3 axis)
            {
                return Mathf.Abs(Vector3.Dot(X, axis)) * Half.x + Mathf.Abs(Vector3.Dot(Y, axis)) * Half.y +
                    Mathf.Abs(Vector3.Dot(Z, axis)) * Half.z;
            }

            private bool Separated(ref Shape b, Vector3 d, Vector3 axis)
            {
                return axis.sqrMagnitude > 1e-10f && Mathf.Abs(Vector3.Dot(d, axis)) >= Projection(axis) + b.Projection(axis);
            }

            private bool HitsBelt(Vector3 d)
            {
                float x = Mathf.Max(0, Mathf.Abs(Vector3.Dot(d, X)) - Half.x);
                float y = Mathf.Max(0, Mathf.Abs(Vector3.Dot(d, Y)) - Half.y);
                float z = Mathf.Max(0, Mathf.Abs(Vector3.Dot(d, Z)) - Half.z);
                return x*x + y*y + z*z < BeltRadius * BeltRadius;
            }

            // Only a directly linked mine/tank/station port may receive its own
            // belt end. Never exempt another building or the rest of the path.
            internal bool AtPort(ref Shape building)
            {
                if (Part == null || !building.Port) return false;
                if (building.Owner > 0)
                    return Part.inputObjId == building.Owner || Part.outputObjId == building.Owner;
                return building.Part != null && (Part.input == building.Part || Part.output == building.Part);
            }

            internal bool Intersects(ref Shape b)
            {
                if (Power != b.Power) return false;
                var d = b.Center - Center;
                float range = Power && Radius != b.Radius ? PowerSimulation.NodeSpacing : Radius + b.Radius;
                if (d.sqrMagnitude >= range * range) return false;
                if (Power) return true;
                // A sorter may bridge intermediate belts and reach inside
                // its two ports. A tower halfway along it is not a port.
                if (Sorter && (b.Belt || AttachedTo(ref b)) || b.Sorter && (Belt || b.AttachedTo(ref this))) return false;
                if (Belt && b.Belt) return true;
                if (Belt) return b.HitsBelt(d) && !AtPort(ref b);
                if (b.Belt) return HitsBelt(d) && !b.AtPort(ref this);
                // All 15 separating axes of two oriented boxes, including the
                // different surface normals of objects on a curved planet.
                return !Separated(ref b,d,X) && !Separated(ref b,d,Y) && !Separated(ref b,d,Z) &&
                    !Separated(ref b,d,b.X) && !Separated(ref b,d,b.Y) && !Separated(ref b,d,b.Z) &&
                    !Separated(ref b,d,Vector3.Cross(X,b.X)) && !Separated(ref b,d,Vector3.Cross(X,b.Y)) &&
                    !Separated(ref b,d,Vector3.Cross(X,b.Z)) && !Separated(ref b,d,Vector3.Cross(Y,b.X)) &&
                    !Separated(ref b,d,Vector3.Cross(Y,b.Y)) && !Separated(ref b,d,Vector3.Cross(Y,b.Z)) &&
                    !Separated(ref b,d,Vector3.Cross(Z,b.X)) && !Separated(ref b,d,Vector3.Cross(Z,b.Y)) &&
                    !Separated(ref b,d,Vector3.Cross(Z,b.Z));
            }

            private bool AttachedTo(ref Shape other)
            {
                if (Part == null || other.Sorter) return false;
                if (other.Owner != 0) return Part.inputObjId == other.Owner || Part.outputObjId == other.Owner;
                return other.Part != null && (Part.input == other.Part || Part.output == other.Part);
            }
        }

        // A shape is indexed once per intersected cell. Neighbourhood queries
        // have no dependency on camera position, aim, draw distance or zoom.
        private sealed class Grid
        {
            // Store the oriented box once, even for tall structures spanning
            // several grid cells. Spreading a copy per cell caused GC spikes.
            private sealed class Entry { internal Shape Geometry; }
            private readonly Dictionary<int,List<Entry>> cells = new Dictionary<int,List<Entry>>();
            private HashSet<int> reclaimed;

            internal Grid Without(HashSet<int> removing)
            {
                var preview=(Grid)MemberwiseClone();
                preview.reclaimed=removing;
                return preview;
            }

            private static int Cell(float v) { return Mathf.FloorToInt(v * 0.125f); }

            internal bool Visit(ref Shape shape, bool add, int skip, bool remove = false, bool beltProbe = false,
                BeltSection section = null)
            {
                if(reclaimed!=null && (add || remove)) throw new InvalidOperationException("Read-only clearance view.");
                if(!add && cells.Count==0) return false;
                var p = shape.Center;
                // The remote box includes the smaller tile's entire broad phase.
                // Retain both exact tests, including sorter and port exceptions.
                var tile=beltProbe ? Shape.Tile(p) : default(Shape);
                // The combined conveyor probe is an axis-aligned cube enclosing
                // the belt. Its projections are exactly the three half-extents.
                float u = beltProbe ? shape.Half.x : shape.Belt || shape.Power ? shape.Radius : shape.Projection(Vector3.right);
                float v = beltProbe ? shape.Half.y : shape.Belt || shape.Power ? shape.Radius : shape.Projection(Vector3.up);
                float w = beltProbe ? shape.Half.z : shape.Belt || shape.Power ? shape.Radius : shape.Projection(Vector3.forward);
                int x0 = Cell(p.x-u), x1 = Cell(p.x+u), y0 = Cell(p.y-v), y1 = Cell(p.y+v);
                int z0 = Cell(p.z-w), z1 = Cell(p.z+w);
                Entry entry = add && !remove ? new Entry { Geometry=shape } : null;
                for (int z = z0; z <= z1; z++)
                for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                {
                    int key = ((x & 1023) << 20) | ((y & 1023) << 10) | (z & 1023);
                    List<Entry> list;
                    if (!cells.TryGetValue(key, out list))
                    {
                        if (!add || remove) continue;
                        cells.Add(key, list = new List<Entry>());
                    }
                    if (remove)
                    {
                        for (int i = list.Count - 1; i >= 0; i--)
                            if (list[i].Geometry.Owner == shape.Owner) list.RemoveAt(i);
                        if (list.Count == 0) cells.Remove(key);
                        continue;
                    }
                    if (add) { list.Add(entry); continue; }
                    for (int i = 0; i < list.Count; i++)
                    {
                        var other = list[i];
                        if (beltProbe)
                        {
                            if (other.Geometry.Power) continue;
                            float dx=other.Geometry.Center.x-p.x,dy=other.Geometry.Center.y-p.y,dz=other.Geometry.Center.z-p.z;
                            float bound=shape.Radius+other.Geometry.Radius;
                            if (dx*dx+dy*dy+dz*dz>=bound*bound) continue;
                        }
                        if(reclaimed!=null && reclaimed.Contains(other.Geometry.Owner)) continue;
                        if (skip != 0 && other.Geometry.Owner == skip) continue;
                        if (section!=null) { section.Inspect(ref shape, ref other.Geometry); continue; }
                        if (shape.Intersects(ref other.Geometry) || beltProbe && tile.Intersects(ref other.Geometry)) return true;
                    }
                }
                return false;
            }
        }

        private struct Occupant
        {
            internal int Item;
            internal Vector3 Position;
            internal Quaternion Rotation;
            internal BuildPreview Arm;

            internal bool Matches(int item, Vector3 position, Quaternion rotation)
            {
                return item == Item && (item == 0 || Position.Equals(position) && Rotation.Equals(rotation));
            }
        }

        private sealed class Pool
        {
            internal readonly Grid Index = new Grid();
            private WorkerColliders models;
            internal WorkerColliders Models
            {
                get
                {
                    if (models==null)
                    {
                        models=new WorkerColliders();
                        for(int i=1;i<cursor;i++)
                            if (previous[i].Item>0) models.Register(ghosts?-i:i,previous[i],false);
                    }
                    return models;
                }
            }
            private readonly HashSet<int> changes = new HashSet<int>();
            private readonly Queue<int> pending = new Queue<int>();
            private Occupant[] previous = new Occupant[0];
            private int cursor = 1, live;
            private readonly bool ghosts;

            internal Pool(bool ghosts) { this.ghosts = ghosts; }

            internal void Changed(int id)
            {
                if (id > 0 && id < cursor && changes.Add(id)) pending.Enqueue(id);
            }

            private void Update(PlanetFactory f, int id, int end)
            {
                int item = 0;
                var p = Vector3.zero;
                var q = Quaternion.identity;
                if (id < end)
                {
                    if (ghosts)
                    {
                        var ghost = f.prebuildPool[id];
                        if (ghost.id == id) { item = ghost.protoId; p = ghost.pos; q = ghost.rot; }
                    }
                    else
                    {
                        var e = f.entityPool[id];
                        if (e.id == id) { item = e.protoId; p = e.pos; q = e.rot; }
                    }
                }
                var before = previous[id];
                if (before.Matches(item, p, q) && (before.Arm == null ||
                    SameArm(f,ghosts,id,before.Arm))) return;
                int owner = ghosts ? -id : id;
                if (before.Item != 0)
                {
                    Register(owner, before, true);
                    live--;
                }
                previous[id] = new Occupant { Item=item, Position=p, Rotation=q };
                if (item != 0)
                {
                    previous[id].Arm = ExistingArm(f,ghosts,id,item,p,q);
                    Register(owner, previous[id], false);
                    live++;
                }
            }

            internal bool Refresh(PlanetFactory f, bool verify, long stop = 0)
            {
                int end = Math.Max(1, ghosts ? f.prebuildCursor : f.entityCursor);
                int count = ghosts ? f.prebuildCount : f.entityCount;
                if (end == cursor && count == live && pending.Count == 0 && (!verify || watching)) return true;
                if (end > previous.Length) Array.Resize(ref previous, Math.Max(end, previous.Length*2));
                int steps = 0;
                while (pending.Count > 0 || cursor != end)
                {
                    if (stop != 0 && steps > 0 && (steps & 31) == 0 &&
                        (steps >= 512 || System.Diagnostics.Stopwatch.GetTimestamp() >= stop)) return false;
                    int id;
                    if (pending.Count > 0) { id = pending.Dequeue(); changes.Remove(id); }
                    else if (cursor < end) id = cursor++;
                    else id = --cursor;
                    Update(f, id, end);
                    steps++;
                }
                // An unobserved pool edit (or a host running without Harmony)
                // must not permit a stale entry at the point of payment.
                if (live != count || verify && !watching)
                    for (int i = 1; i < end; i++) Update(f, i, end);
                return true;
            }

            private void Register(int owner, Occupant entry, bool remove)
            {
                if (models!=null) models.Register(owner,entry,remove);
                var proto = LDB.items.Select(entry.Item);
                if (proto != null && proto.prefabDesc != null)
                    Test(null, Index, owner, proto.prefabDesc, entry.Position, entry.Rotation, entry.Arm, remove);
            }
        }

        // Unity's active collider neighbourhood may not include a distant
        // survey. Bin vein ids, reading the live amount and position on use.
        // Never rescan all of a planet's veins for each belt pathfinding step.
        private sealed class Deposits
        {
            private readonly Dictionary<int,List<int>> cells = new Dictionary<int,List<int>>();
            private VeinData[] pool;
            private int end, count;
            internal bool Dirty;

            private static int Cell(float v) { return Mathf.FloorToInt(v * 0.0625f); }
            private static int Key(int x,int y,int z) { return ((x & 1023) << 20) | ((y & 1023) << 10) | (z & 1023); }

            private void Refresh(PlanetFactory f, int limit)
            {
                if (!Dirty && pool == f.veinPool && end == limit && count == f.veinCount) return;
                cells.Clear();
                pool = f.veinPool;
                end = limit;
                count = f.veinCount;
                for (int i=1; i<end; i++)
                {
                    if (pool[i].id != i) continue;
                    Vector3 p = pool[i].pos;
                    int key = Key(Cell(p.x),Cell(p.y),Cell(p.z));
                    List<int> ids;
                    if (!cells.TryGetValue(key,out ids)) cells.Add(key,ids=new List<int>());
                    ids.Add(i);
                }
                Dirty = false;
            }

            private static bool OnBelt(Vector3 center, ref VeinData vein)
            {
                if (vein.id <= 0 || vein.amount <= 0) return false;
                Vector3 offset = vein.pos-center;
                if (offset.sqrMagnitude > 10f) return false;
                float height = Vector3.Dot(offset,center.normalized);
                float range = (vein.type == EVeinType.Oil ? 1.5f : 1f) + BeltRadius;
                return Math.Abs(height) < 2f && offset.sqrMagnitude-height*height <= range*range;
            }

            internal bool Hits(PlanetFactory f, PrefabDesc desc, Vector3 p, Quaternion q, bool verify)
            {
                if (f.veinPool == null || f.veinCursor <= 1) return false;
                int limit = Math.Min(f.veinCursor,f.veinPool.Length);
                bool belt = desc == null || desc.isBelt;
                GroundFootprint shape = belt ? default(GroundFootprint) : new GroundFootprint(desc);
                // Recheck the raw pool for final placement of facilities,
                // even if another mod changed a position without notifying us.
                if (limit <= 32 || !belt && verify)
                {
                    if (!belt) return shape.Overlaps(p,q,f.veinPool,limit);
                    for (int i=1; i<limit; i++) if (OnBelt(p,ref f.veinPool[i])) return true;
                    return false;
                }
                Refresh(f,limit);
                float r = belt ? 3f : shape.Range;
                Vector3 across = belt ? Vector3.zero : q * Vector3.right;
                Vector3 along = belt ? Vector3.zero : q * Vector3.forward;
                int x1 = Cell(p.x+r), y1 = Cell(p.y+r), z1 = Cell(p.z+r);
                for (int z=Cell(p.z-r); z<=z1; z++)
                for (int y=Cell(p.y-r); y<=y1; y++)
                for (int x=Cell(p.x-r); x<=x1; x++)
                {
                    List<int> ids;
                    if (!cells.TryGetValue(Key(x,y,z),out ids)) continue;
                    for (int k=0; k<ids.Count; k++)
                    {
                        int i=ids[k];
                        if (pool[i].id == i && (belt ? OnBelt(p,ref pool[i]) :
                            shape.Overlaps(p,across,along,ref pool[i]))) return true;
                    }
                }
                return false;
            }
        }

        // Survey snapshots hold only this small token, not the entire collision
        // index. A new visit can have identical counts and revision zero.
        internal sealed class MapVersion
        {
            internal int Revision;
            internal volatile bool Retired;
        }

        private sealed class World
        {
            internal PlanetFactory Factory;
            internal readonly Deposits Ore = new Deposits();
            internal Landscape Land;
            internal readonly List<PowerRejection> Rejected = new List<PowerRejection>();
            internal int Reopened;
            internal readonly MapVersion Version=new MapVersion();
            internal readonly Pool Entities = new Pool(false), Prebuilds = new Pool(true);
            private Grid preview;
            internal Grid Built { get { return preview ?? Entities.Index; } }
            internal World Without(HashSet<int> removing)
            {
                var result=(World)MemberwiseClone();
                result.preview=Entities.Index.Without(removing);
                return result;
            }
            internal Grid Reserved { get { return Prebuilds.Index; } }
        }

        private struct PowerRejection
        {
            internal Vector3 Position;
            internal PrefabDesc Descriptor;
            internal long Until;
        }

        // A native refusal can occur after a survey (e.g. the player adds a
        // tower). Skip that exact snapped site on the next independent plan.
        internal static void RejectPower(PlanetFactory f, BuildPreview p)
        {
            if (!AutomationActor.IsCompanion || !p.desc.isPowerNode) return;
            var state = maps.GetOrCreateValue(f);
            if (state.Rejected.Count >= 16) state.Rejected.RemoveAt(0);
            state.Rejected.Add(new PowerRejection { Position=p.lpos, Descriptor=p.desc, Until=GameMain.gameTick+18000 });
            System.Threading.Interlocked.Increment(ref state.Version.Revision);
        }

        private static bool RejectedPower(World world, PrefabDesc d, Vector3 pos)
        {
            for (int i=world.Rejected.Count-1; i>=0; i--)
            {
                var entry=world.Rejected[i];
                if (GameMain.gameTick>=entry.Until) { world.Rejected.RemoveAt(i); continue; }
                if ((entry.Position-pos).sqrMagnitude<0.25f && entry.Descriptor==d) return true;
            }
            return false;
        }

        private static readonly ConditionalWeakTable<PlanetFactory, World> maps = new ConditionalWeakTable<PlanetFactory, World>();
        private static bool watching;

        internal static void Install(Harmony harmony)
        {
            harmony.PatchAll(typeof(EntityRemoved));
            harmony.PatchAll(typeof(EntityUpgraded));
            harmony.PatchAll(typeof(GhostChanged));
            harmony.PatchAll(typeof(DepositsChanged));
            harmony.PatchAll(typeof(TerrainChanged));
            watching = true;
        }

        [HarmonyPatch(typeof(PlanetFactory), "RemoveEntityWithComponents")]
        private static class EntityRemoved
        {
            private static void Postfix(PlanetFactory __instance, int id) { Changed(__instance, id); }
        }

        [HarmonyPatch(typeof(PlanetFactory), "UpgradeEntityWithComponents")]
        private static class EntityUpgraded
        {
            private static void Postfix(PlanetFactory __instance, int entityId) { Changed(__instance, entityId); }
        }

        [HarmonyPatch(typeof(PlanetFactory), "AddVeinData")]
        private static class DepositsChanged
        {
            private static void Postfix(PlanetFactory __instance)
            {
                World world;
                if (!maps.TryGetValue(__instance,out world)) return;
                world.Ore.Dirty = true;
                world.Land = null;
                System.Threading.Interlocked.Increment(ref world.Reopened);
                System.Threading.Interlocked.Increment(ref world.Version.Revision);
            }
        }

        // All foundation and restoration tools report the finished terrain
        // update here. Empty passes do not invalidate a site.
        [HarmonyPatch(typeof(PlanetData), "UpdateDirtyMeshes")]
        private static class TerrainChanged
        {
            private static void Postfix(PlanetData __instance, bool __result)
            {
                if (!__result || __instance.factory == null) return;
                World world;
                if (maps.TryGetValue(__instance.factory, out world))
                {
                    world.Ore.Dirty = true;
                    System.Threading.Interlocked.Increment(ref world.Reopened);
                    System.Threading.Interlocked.Increment(ref world.Version.Revision);
                }
            }
        }

        internal static int Reopened(PlanetFactory factory)
        {
            return maps.GetOrCreateValue(factory).Reopened;
        }

        internal static MapVersion Observe(PlanetFactory factory)
        {
            return maps.GetOrCreateValue(factory).Version;
        }

        [HarmonyPatch]
        private static class GhostChanged
        {
            private static IEnumerable<System.Reflection.MethodBase> TargetMethods()
            {
                yield return AccessTools.Method(typeof(PlanetFactory), "RemovePrebuildWithComponents");
                yield return AccessTools.Method(typeof(PlanetFactory), "UpgradePrebuildWithComponents");
            }
            private static void Postfix(PlanetFactory __instance, int id) { Changed(__instance, -id); }
        }

        // Coalesce all edits of a slot, including its removal and reuse in a
        // single frame. Do not allocate an index on planets the NPC never visits.
        internal static void Changed(PlanetFactory factory, int owner)
        {
            World world;
            if (owner == 0 || !maps.TryGetValue(factory, out world)) return;
            System.Threading.Interlocked.Increment(ref world.Version.Revision);
            if(owner>0 || owner<0 && -owner<factory.prebuildCursor && factory.prebuildPool[-owner].id==-owner)
                System.Threading.Interlocked.Increment(ref world.Reopened);
            lock (world)
            {
                if (owner > 0) world.Entities.Changed(owner);
                else world.Prebuilds.Changed(-owner);
            }
        }

        // The first survey after landing and large blueprint changes are
        // time-sliced. Never plan against a partially indexed planet.
        internal static bool Warm(PlanetFactory factory)
        {
            if (!PoolsValid(factory)) return false;
            var world = maps.GetOrCreateValue(factory);
            long stop = System.Diagnostics.Stopwatch.GetTimestamp() + System.Diagnostics.Stopwatch.Frequency / 2000;
            lock (world)
                return world.Entities.Refresh(factory,false,stop) && world.Prebuilds.Refresh(factory,false,stop);
        }

        internal static void Release(PlanetFactory factory)
        {
            World world;
            if (factory==null || !maps.TryGetValue(factory,out world)) return;
            world.Version.Retired=true;
            maps.Remove(factory);
        }

        // A component-only survey may omit an unused pool. Live factories
        // always reserve slot zero, even before the first object is placed.
        internal static bool PoolsValid(PlanetFactory f)
        {
            return f!=null &&
                (f.entityCursor>0 && f.entityPool!=null && f.entityCursor<=f.entityPool.Length ||
                 f.gameData==null && f.entityCursor==0) &&
                (f.prebuildCursor>0 && f.prebuildPool!=null && f.prebuildCursor<=f.prebuildPool.Length ||
                 f.prebuildCursor==0 && (f.gameData==null ||
                    f.prebuildPool==null && f.prebuildConnPool==null && f.constructionSystem==null));
        }

        internal static void RequirePools(PlanetFactory f)
        {
            if (!PoolsValid(f)) throw new ProductionSiteUnavailable("건물과 건설 예약 목록을 확인할 수 없습니다.");
        }

        private static World Get(PlanetFactory factory, bool verify)
        {
            RequirePools(factory);
            var world = maps.GetOrCreateValue(factory);
            lock (world)
            {
                world.Factory = factory;
                world.Entities.Refresh(factory, verify);
                world.Prebuilds.Refresh(factory, verify);
            }
            return world;
        }

        private static bool Test(World world, Grid planned, int owner, PrefabDesc d, Vector3 p, Quaternion q, BuildPreview part, bool remove = false, bool verify = false)
        {
            if (d.isInserter) return TestSorter(world,planned,owner,part,remove);
            // BuildTool_Click skips spacing only for the battery being placed.
            // Later nodes must still see every installed or reserved battery.
            if (d.isPowerNode && (world == null || !d.isAccumulator))
            {
                var node = Shape.Node(p,d);
                node.Owner = owner;
                if (world == null) planned.Visit(ref node,true,0,remove);
                else if (owner==0 && RejectedPower(world,d,p) || world.Built.Visit(ref node,false,owner) ||
                    world.Reserved.Visit(ref node,false,owner) || planned!=null && planned.Visit(ref node,false,0)) return true;
            }
            if (world != null && !d.isVeinCollector && world.Ore.Hits(world.Factory,d,
                d.isBelt ? p+p.normalized*BeltHeight : p,q,verify)) return true;
            var boxes = d.buildColliders;
            bool multi = !d.isBelt && boxes != null && boxes.Length > 0;
            int count = multi ? boxes.Length : 1;
            for (int i = 0; i < count; i++)
            {
                Shape shape;
                if (d.isBelt) shape = Shape.Tile(p + p.normalized * BeltHeight);
                else
                {
                    var box = multi ? boxes[i] : d.buildCollider;
                    if (box.ext.sqrMagnitude <= 0) continue;
                    shape = Shape.Box(box, p, q);
                    shape.Port = d.veinMiner || d.oilMiner || d.isStation || d.isTank || d.gammaRayReceiver || d.isPowerExchanger ||
                        d.minerType == EMinerType.Water;
                }
                shape.Owner = owner;
                shape.Part = part;
                if (world == null) planned.Visit(ref shape, true, 0, remove);
                else if (world.Built.Visit(ref shape, false, owner) || world.Reserved.Visit(ref shape, false, owner) ||
                    planned != null && planned.Visit(ref shape, false, 0)) return true;
            }
            return false;
        }

        internal static bool FacilityFits(PlanetFactory f, PrefabDesc desc, Vector3 pos, Quaternion rot)
        {
            return f == null || !AutomationActor.IsCompanion || !Test(Get(f, false), null, 0, desc, pos, rot, null);
        }

        internal static bool BeltFits(PlanetFactory f, Vector3 center, int attached)
        {
            if (f == null || !AutomationActor.IsCompanion) return true;
            var world = Get(f, false);
            var shape = Shape.Tile(center);
            return !world.Ore.Hits(f,null,center,Quaternion.identity,false) &&
                !world.Built.Visit(ref shape, false, attached) && !world.Reserved.Visit(ref shape, false, 0);
        }

        // The ray receiver and station have a recessed socket. Several belt
        // tiles can be inside their footprint. Allow only the short straight
        // run that starts at a real port and travels outwards from it.
        private static bool SocketRun(PrefabDesc desc, Vector3 center, Quaternion rotation, int slot, List<Vector3> tiles)
        {
            if (desc == null || !(desc.gammaRayReceiver || desc.isStation || desc.isPowerExchanger ||
                tiles.Count == 1 && (desc.isTank || desc.veinMiner || desc.oilMiner || desc.minerType == EMinerType.Water)) ||
                desc.portPoses == null || slot < 0 || slot >= desc.portPoses.Length) return false;
            Pose port = desc.portPoses[slot];
            Vector3 origin = center + rotation * port.position, forward = rotation * port.forward;
            for (int i = tiles.Count - 1; i >= 0; i--)
            {
                Vector3 step = tiles[i] - (i + 1 == tiles.Count ? origin : tiles[i + 1]);
                float distance = step.magnitude;
                if (distance < 0.44f || distance > 1.91f ||
                    Vector3.Dot(step, forward) < distance * (i + 1 == tiles.Count ? 0.69f : 0.9f)) return false;
                // A tangent line diverges slightly from the surface of the planet.
                var offset = Vector3.ProjectOnPlane(tiles[i] - origin, center.normalized);
                if (Vector3.Cross(offset, forward).sqrMagnitude > 1.25f * 1.25f) return false;
            }
            return true;
        }

        private static bool SocketInPlan(PlanetFactory f, BuildPreview[] layout, BuildPreview belt, bool output,
            BuildPreview link)
        {
            var tiles = new List<Vector3>(8);
            for (int depth = 0; depth < 8; depth++)
            {
                tiles.Add(belt.lpos);
                int slot = output ? belt.outputToSlot : belt.inputFromSlot;
                int id = output ? belt.outputObjId : belt.inputObjId;
                var next = output ? belt.output : belt.input;
                if (!output && next == null && id == 0)
                    foreach (var prior in layout)
                        if (prior.desc.isBelt && prior.output == belt) { next = prior; break; }
                if (next != null && next.desc.isBelt) { belt = next; continue; }
                if (next != null)
                {
                    if (!SocketRun(next.desc, next.lpos, next.lrot, slot, tiles)) return false;
                    if (id > 0 && !ConstructionRecovery.Matches(f, id, next)) return false;
                }
                else
                {
                    if (id <= 0 || id >= f.entityCursor || f.entityPool[id].id != id) return false;
                    var e = f.entityPool[id];
                    var item = LDB.items.Select(e.protoId);
                    if (item == null || !SocketRun(item.prefabDesc, e.pos, e.rot, slot, tiles)) return false;
                }
                if (output) { link.output = next; link.outputObjId = id; }
                else { link.input = next; link.inputObjId = id; }
                return true;
            }
            return false;
        }

        // Saved previews contain internal links instead of old object IDs.
        // Follow the actual reciprocal belt links before accepting a port on
        // completion. A new unconnected building never inherits the exception.
        private static int NativePort(PlanetFactory f, int owner, BuildPreview part, bool output)
        {
            if (f.prebuildConnPool == null || f.entityConnPool == null) return 0;
            int slot = output ? part.outputFromSlot : part.inputToSlot;
            var tiles = new List<Vector3>(8);
            for (int depth = 0; depth < 8; depth++)
            {
                if (slot < 0 || slot >= 16 || owner == 0) return 0;
                tiles.Add(owner < 0 ? f.prebuildPool[-owner].pos : f.entityPool[owner].pos);
                bool outgoing; int id, other;
                f.ReadObjectConn(owner, slot, out outgoing, out id, out other);
                if (outgoing != output || id == 0 || id == int.MinValue || id == owner ||
                    id >= f.entityCursor || -id >= f.prebuildCursor || other < 0 || other >= 16) return 0;
                if (id < 0 ? f.prebuildPool[-id].id != -id : f.entityPool[id].id != id) return 0;
                bool reverse; int back, backSlot;
                f.ReadObjectConn(id, other, out reverse, out back, out backSlot);
                if (reverse == output || back != owner || backSlot != slot) return 0;
                var item = LDB.items.Select(id < 0 ? f.prebuildPool[-id].protoId : f.entityPool[id].protoId);
                if (item == null || item.prefabDesc == null) return 0;
                if (!item.prefabDesc.isBelt)
                {
                    if (id < 0) return 0;
                    if (depth == 0)
                    {
                        var expected = output ? part.output : part.input;
                        if (expected != null && !ConstructionRecovery.Matches(f, id, expected)) return 0;
                        return id;
                    }
                    var e = f.entityPool[id];
                    return SocketRun(item.prefabDesc, e.pos, e.rot, other, tiles) ? id : 0;
                }
                owner = id;
                slot = output ? 0 : 1;
            }
            return 0;
        }

        internal static bool CanFinish(PlanetFactory f, int owner, BuildPreview part)
        {
            if (!PoolsValid(f) || owner>=0 || owner==int.MinValue || -owner>=f.prebuildCursor ||
                f.prebuildPool[-owner].id!=-owner || f.entityPool==null || !SorterPlacement.ValidItem(f,part)) return false;
            var ghost = f.prebuildPool[-owner];
            // Loaded models and detached ghosts share the same paid support chain.
            // Component-only recovery fixtures have no construction model or stack data.
            if (f.gameData!=null &&
                (ghost.modelIndex!=0 || part.item.ModelIndex!=0 || part.desc.multiLevel) &&
                !UnloadedConstruction.StackAllowed(f,part,1,owner)) return false;
            if (part.desc.isInserter && !SorterPlacement.CanFinish(f,owner,part)) return false;
            var world = Get(f, true);
            if (part.desc.isInserter)
            {
                var arm = ExistingArm(f,true,-owner,ghost.protoId,ghost.pos,ghost.rot);
                return arm != null && !TestSorter(world,null,owner,arm,false);
            }
            if (!Test(world, null, owner, part.desc, ghost.pos, ghost.rot, null, verify:true)) return true;
            if (!part.desc.isBelt) return false;
            var link = new BuildPreview {
                inputObjId = NativePort(f, owner, part, false), outputObjId = NativePort(f, owner, part, true) };
            return (link.inputObjId > 0 || link.outputObjId > 0) &&
                !Test(world, null, owner, part.desc, ghost.pos, ghost.rot, link, verify:true);
        }

        private static BuildPreview Conflict(PlanetFactory f, BuildPreview[] layout, bool verify,HashSet<int> removing=null)
        {
            var world = Get(f, verify);
            if (removing!=null) world=world.Without(removing);
            Grid proposed = layout.Length > 1 ? new Grid() : null;
            // Put facilities in the index first even if an import line is
            // quoted before the station that receives it.
            for (int pass = 0; pass < 2; pass++)
            foreach (var p in layout)
            {
                if (p.desc.isBelt != (pass == 1)) continue;
                if (p.desc.isInserter && !SorterPlacement.UsableVolume(p)) return p;
                if (p.desc.isInserter && (p.input != null || p.inputObjId != 0) &&
                    (p.output != null || p.outputObjId != 0))
                {
                    int span;
                    if (SorterPlacement.Geometry(f,p,out span) != EBuildCondition.Ok) return p;
                }
                if (Test(world, proposed, 0, p.desc, p.lpos, p.lrot, p, verify:verify))
                {
                    if (!p.desc.isBelt) return p;
                    var link = new BuildPreview();
                    bool linked = SocketInPlan(f, layout, p, false, link);
                    linked |= SocketInPlan(f, layout, p, true, link);
                    if (!linked || Test(world, proposed, 0, p.desc, p.lpos, p.lrot, link, verify:verify)) return p;
                }
                if (proposed != null) Test(null, proposed, 0, p.desc, p.lpos, p.lrot, p);
            }
            return SweepBelts(world,proposed,layout,null);
        }

        internal static bool Fits(PlanetFactory f, BuildPreview[] layout)
        {
            return !AutomationActor.IsCompanion || Conflict(f, layout, false) == null;
        }

        // An accepted generator only adds shapes. Keep the same spatial
        // grid for one power quote. Require still rechecks the final build.
        internal static Func<BuildPreview,bool> PowerExtension(PlanetFactory f,BuildPreview[] layout)
        {
            if(!AutomationActor.IsCompanion) return part=>true;
            if(layout.Length>0 && Conflict(f,layout,false)!=null) return part=>false;
            var world=Get(f,false);
            var planned=new Grid();
            foreach(var p in layout)
                Test(null,planned,0,p.desc,p.lpos,p.lrot,p);
            return part=>{
                if(part==null || part.desc==null || !part.desc.isPowerNode ||
                    Test(world,planned,0,part.desc,part.lpos,part.lrot,part)) return false;
                Test(null,planned,0,part.desc,part.lpos,part.lrot,part);
                return true;
            };
        }

        // Exclude only the exact paid objects in the proposed transaction.
        // Other structures, native ghosts, veins and proposed parts remain visible.
        internal static bool FitsAfterRecovery(PlanetFactory f,BuildPreview[] layout,HashSet<int> removing,bool verify)
        {
            return f!=null && AutomationActor.IsCompanion && removing!=null && removing.Count>0 &&
                Conflict(f,layout,verify,removing)==null;
        }

        internal static void Require(PlanetFactory f, BuildPreview[] layout)
        {
            if (!AutomationActor.IsCompanion) return;
            RequireCandidate(f,layout);
        }

        // A quote reserves slots only within this layout. Keep the caller's
        // graph and parameter arrays intact, including on resume and repair.
        internal static void RequireUnpaid(PlanetFactory f, BuildPreview[] layout, Dictionary<BuildPreview,int> built=null)
        {
            if (!AutomationActor.IsCompanion) return;
            RequirePools(f);
            if (layout==null || f==null) throw new ProductionSiteUnavailable("공사 계획을 확인할 수 없습니다.");
            var checkedLayout=layout;
            SorterPlacement.Quote quote=null;
            for (int i=0;i<layout.Length;i++)
            {
                var arm=layout[i];
                SorterPlacement.RequireItem(f,arm);
                if (!arm.desc.isInserter) continue;
                if (quote==null)
                {
                    quote=new SorterPlacement.Quote(f,layout,built);
                    checkedLayout=(BuildPreview[])layout.Clone();
                }
                try { checkedLayout[i]=quote.Reserve(arm); }
                catch (RejectedSorterSite error) { throw new RejectedSorterSite(arm,error.Message); }
            }
            try { RequireNoConflict(f,checkedLayout); }
            catch (RejectedSorterSite error)
            {
                int i=Array.IndexOf(checkedLayout,error.Arm);
                if (i<0 || layout[i]==error.Arm) throw;
                throw new RejectedSorterSite(layout[i],error.Message);
            }
        }

        internal static void RequireCandidate(PlanetFactory f, BuildPreview[] layout)
        {
            RequirePools(f);
            if (layout==null || f==null) throw new ProductionSiteUnavailable("공사 계획을 확인할 수 없습니다.");
            HashSet<int> claims=null;
            foreach (var arm in layout)
            {
                SorterPlacement.RequireItem(f,arm);
                if(!arm.desc.isInserter)continue;
                if(layout.Length>1 && claims==null)claims=new HashSet<int>();
                var slots=SorterPlacement.Slots(f,arm,claims);
                if(slots==SorterPlacement.SlotState.BrokenLink)
                    throw new RejectedSorterSite(arm,"분류기 슬롯의 양쪽 연결 기록이 맞지 않아 기존 연결을 보존하고 새 위치를 찾습니다.");
                if(slots==SorterPlacement.SlotState.Occupied)
                    throw new RejectedSorterSite(arm,"분류기 슬롯이 이미 사용 중이거나 다른 분류기에 예약되어 새 위치를 찾습니다.");
                if(slots!=SorterPlacement.SlotState.Free || !SorterPlacement.Matches(f,arm))
                    throw new RejectedSorterSite(arm,"분류기의 연결 대상, 슬롯, 위치 또는 벨트 오프셋이 실제 미리보기와 다릅니다.");
            }
            RequireNoConflict(f,layout);
        }

        private static void RequireNoConflict(PlanetFactory f, BuildPreview[] layout)
        {
            var p = Conflict(f, layout, true);
            if (p == null) return;
            string message = LayoutPlanner.ItemName(p.item.ID) + " · 기존 설비, 건설 예정지 또는 같은 설계의 다른 부품과 겹쳐 새 위치를 찾습니다.";
            if (p.desc.isInserter) throw new RejectedSorterSite(p,message);
            if (!p.desc.isBelt && !p.desc.isVeinCollector && new GroundFootprint(p.desc).Overlaps(p.lpos, p.lrot, f.veinPool, f.veinCursor))
                message = LayoutPlanner.ItemName(p.item.ID) + " · 본체나 지지대가 광맥에 걸려 새 위치를 찾습니다.";
            if (p.desc.veinMiner)
            {
                SurfaceSupply.RejectMine(f, p.lpos, p.lrot);
                throw new RejectedMineSite(p, message);
            }
            if (p.desc.isPowerNode) throw new RejectedPowerSite(p,message);
            throw new ProductionSiteUnavailable(message);
        }

        // The normal cursor update follows the main player. Make the actual
        // worksite visible to all three native tools without moving the cursor.
        internal static void Activate(PlanetFactory f, BuildPreview[] parts)
        {
            if (!AutomationActor.IsCompanion) return;
            var physics = f.planet.physics;
            if (physics == null || physics.nearColliderLogic == null)
                throw new ProductionSiteUnavailable("동료 작업장의 충돌 정보를 기다립니다.");
            Vector3 origin = parts[0].lpos;
            float span = 0;
            foreach (var part in parts)
            {
                span = Mathf.Max(span, (part.lpos - origin).magnitude);
                if (part.desc.isInserter) span = Mathf.Max(span, (part.lpos2 - origin).magnitude);
            }
            physics.nearColliderLogic.ActiveCollidersInArea(origin, span + 30f);
        }
    }
}
