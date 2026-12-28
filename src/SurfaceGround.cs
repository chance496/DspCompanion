using UnityEngine;

namespace DspLayoutPlanner
{
    // Inclusive wall times on the campaign thread. Enable only in a profiling build.
    internal static class PlanCost
    {
        internal static readonly bool Enabled=false;
        private sealed class Sample
        {
            internal long Count,Max,Sum,PeakTick,Over;
        }
        private static readonly System.Collections.Generic.Dictionary<string,Sample> samples=
            new System.Collections.Generic.Dictionary<string,Sample>();
        private static long hour=-1;
        internal static long TileChecks,TileHits;
        internal static long Start()
        {
            return Enabled ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
        }
        internal static void End(string step,long start)
        {
            if(!Enabled || step==null) return;
            long elapsed=System.Diagnostics.Stopwatch.GetTimestamp()-start;
            Sample s;
            if(!samples.TryGetValue(step,out s)) samples.Add(step,s=new Sample());
            s.Count++;
            s.Sum+=elapsed;
            if(elapsed>System.Diagnostics.Stopwatch.Frequency/250) s.Over++;
            if(elapsed>s.Max) { s.Max=elapsed; s.PeakTick=GameMain.gameTick; }
        }
        internal static void Report()
        {
            long now=GameMain.gameTick/216000;
            if(hour==now) return;
            double ms=1000d/System.Diagnostics.Stopwatch.Frequency;
            if(hour>=0 && hour<now)
                foreach(var pair in samples)
                {
                    var s=pair.Value;
                    Debug.Log("DSP Layout Planner site search: cost step="+pair.Key+" n="+s.Count+
                        " max="+(s.Max*ms).ToString("F3",System.Globalization.CultureInfo.InvariantCulture)+
                        " sum="+(s.Sum*ms).ToString("F3",System.Globalization.CultureInfo.InvariantCulture)+
                        " hour="+hour+" peak="+s.PeakTick+" over4="+s.Over);
                }
            if(TileChecks>0) Debug.Log("DSP Layout Planner site search: cost tiles hour="+hour+" reused="+TileHits+" checks="+TileChecks);
            TileChecks=TileHits=0;
            samples.Clear();
            hour=now;
        }
    }

    internal static class SearchBudget
    {
        private static readonly System.Collections.Generic.Queue<float> frames=new System.Collections.Generic.Queue<float>();
        private static double seconds, remaining;
        private static long tick=-1;
        private static GameData game;
        internal static void ForgetGame()
        {
            game=null;
            frames.Clear();
            seconds=remaining=0;
            tick=-1;
        }

        internal static bool HasFrames { get { return game==GameMain.data && frames.Count!=0; } }
        internal static void Reset()
        {
            ForgetGame();
            game=GameMain.data;
        }

        internal static void Sample(float seconds)
        {
            if(game!=GameMain.data) Reset();
            if(!(seconds>0) || float.IsInfinity(seconds)) return;
            frames.Enqueue(seconds);
            SearchBudget.seconds+=seconds;
            while(SearchBudget.seconds-frames.Peek()>=.5) SearchBudget.seconds-=frames.Dequeue();
        }

        // Reserve the allowance up front, including when slices nest.
        internal static double Milliseconds(double wanted)
        {
            if(game!=GameMain.data) Reset();
            if(frames.Count==0) return wanted;
            if(tick!=GameMain.gameTick)
            {
                tick=GameMain.gameTick;
                wanted=System.Math.Max(1,wanted);
                float mean=(float)(seconds/frames.Count);
                remaining=mean<.014f ? 6 : mean<.018f ? 4 : 1.5;
            }
            double allowed=System.Math.Min(wanted,remaining);
            remaining-=allowed;
            return allowed;
        }

        internal static long Ticks(double wanted)
        {
            double ms=AutomationActor.IsCompanion ? Milliseconds(wanted) : wanted;
            return (long)(ms*System.Diagnostics.Stopwatch.Frequency/1000);
        }
    }

    internal static class GroundNews
    {
        internal sealed class Log
        {
            internal readonly Vector3[] Points=new Vector3[512];
            internal readonly int[] Ids=new int[512];
            internal int Revision, Removals, Terrain;
        }
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<PlanetFactory,Log> changes=
            new System.Runtime.CompilerServices.ConditionalWeakTable<PlanetFactory,Log>();

        // The weak table keeps one log for the lifetime of a factory. A site
        // already holds that factory, so read revisions without two table locks.
        internal static Log WatchGround(PlanetFactory f) { return changes.GetOrCreateValue(f); }

        internal static bool Live(PlanetFactory f,int id)
        {
            return id>0 ? f.entityPool!=null && id<f.entityPool.Length && f.entityPool[id].id==id :
                id<0 && f.prebuildPool!=null && -id<f.prebuildPool.Length && f.prebuildPool[-id].id==-id;
        }

        private static Vector3 Position(PlanetFactory f,int id)
        {
            if(id>0 && f.entityPool!=null && id<f.entityPool.Length) return f.entityPool[id].pos;
            if(id<0 && f.prebuildPool!=null && -id<f.prebuildPool.Length) return f.prebuildPool[-id].pos;
            return Vector3.zero;
        }

        internal static void Note(PlanetFactory f,int id,bool removed)
        {
            if(f==null || id==0) return;
            var log=changes.GetOrCreateValue(f);
            var point=Position(f,id);
            lock(log)
            {
                // The dismantle callback can see an already cleared pool slot.
                if(removed && point==Vector3.zero)
                    for(int n=0;n<512 && n<log.Revision;n++)
                    {
                        int i=(log.Revision-1-n)&511;
                        if(log.Ids[i]==id) { point=log.Points[i]; break; }
                    }
                int slot=log.Revision&511;
                log.Ids[slot]=id;
                log.Points[slot]=point;
                log.Revision++;
                if(removed) log.Removals++;
            }
        }

        internal static void Landscape(PlanetFactory f)
        {
            if(f!=null) System.Threading.Interlocked.Increment(ref changes.GetOrCreateValue(f).Terrain);
        }

        internal static int Terrain(PlanetFactory f)
        {
            Log log;
            return changes.TryGetValue(f,out log) ? log.Terrain : 0;
        }

        internal static int Revision(PlanetFactory f)
        {
            Log log;
            return changes.TryGetValue(f,out log) ? log.Revision : 0;
        }

        // Copy signed pool slots under the log lock. A missed window needs a fresh survey.
        internal static int ReadSlots(PlanetFactory f,ref int since,int[] slots)
        {
            Log log;
            if(!changes.TryGetValue(f,out log)) return 0;
            lock(log)
            {
                int count=log.Revision-since;
                if(count<0 || count>log.Ids.Length) { since=log.Revision; return -1; }
                for(int i=0;i<count;i++) slots[i]=log.Ids[since++ & 511];
                return count;
            }
        }

        internal static int Removals(PlanetFactory f)
        {
            Log log;
            return changes.TryGetValue(f,out log) ? log.Removals : 0;
        }

        internal static bool Touched(PlanetFactory f,int since,Vector3 center,float radius)
        {
            Log log;
            if(!changes.TryGetValue(f,out log)) return since!=0;
            lock(log)
            {
                if(since<0 || since>log.Revision || log.Revision-since>512) return true;
                for(int n=since;n<log.Revision;n++)
                {
                    var p=log.Points[n&511];
                    if(p==Vector3.zero || (p-center).sqrMagnitude<=radius*radius) return true;
                }
                return false;
            }
        }

        internal struct Bounds
        {
            private Vector3 min,max;
            private bool any;
            internal void Include(Vector3 p)
            {
                if(p==Vector3.zero) return;
                min=any ? Vector3.Min(min,p) : p;
                max=any ? Vector3.Max(max,p) : p;
                any=true;
            }
            internal void Include(PlanetFactory f,BuildPreview[] parts)
            {
                if(parts==null) return;
                foreach(var p in parts)
                {
                    Include(p.lpos); Include(p.lpos2);
                    Include(Position(f,p.inputObjId)); Include(Position(f,p.outputObjId));
                    if(p.input!=null) Include(p.input.lpos);
                    if(p.output!=null) Include(p.output.lpos);
                }
            }
            internal bool TouchedSince(PlanetFactory f,int since)
            {
                return Touched(f,since,(max+min)*.5f,(max-min).magnitude*.5f+5);
            }
        }
    }

    internal static class SurfaceGround
    {
        private const int ObstacleMask = (1 << (int)Layer.BuildingCollider) | (1 << (int)Layer.Vein);

        // The game's placement test covers buildings, reservations and veins,
        // never plants. BuildFinally clears them on a loaded planet. On an
        // unloaded one LocalizeEntities does the same at the next visit.
        // Until the hub is researched the companion still prefers level ground
        // without plants. The opening walks and hand loads were tuned there.
        internal static bool Level
        {
            get { return GameMain.history==null || GameMain.history.techStates==null || !GameMain.history.TechUnlocked(1605); }
        }
        internal static int Plants { get { return Level ? 1 << (int)Layer.Vegetable : 0; } }

        // Equal-area spherical Fibonacci lattice with the worker at its pole.
        // Larger indices visit more distant pads without sorting a whole planet.
        internal static Vector3 DistantPad(Quaternion surface,float radius,int index,int samples)
        {
            double h=1.0-(2*index+1.0)/samples;
            double radial=System.Math.Sqrt(1-h*h), angle=index*(System.Math.PI*(3-System.Math.Sqrt(5)));
            return surface*new Vector3((float)(radial*System.Math.Sin(angle)),(float)h,(float)(radial*System.Math.Cos(angle)))*radius;
        }

        internal static SurfaceWalkMap Map(PlanetData planet, Vector3 from)
        {
            return new SurfaceWalkMap(planet.realRadius, from, Probe(planet)) { DirectBody=CompanionTransit.On(planet) };
        }

        // Map probes depend on the physical factory, including edits in reused slots.
        internal sealed class Snapshot
        {
            internal readonly SurfaceWalkMap[] Maps=new SurfaceWalkMap[4];
            internal readonly Vector3[] Starts=new Vector3[4];
            internal int Count;
            internal PlanetData View;
            internal long Tick=-1;
            internal bool Dormant;
            internal SiteState State;
            private bool direct,level;
            private GroundNews.Bounds probes;

            internal SurfaceWalkMap Get(PlanetData planet,Vector3 start, bool sameSurvey = false)
            {
                long now=GameMain.gameTick;
                bool sleeping=AutomationActor.Away && planet.factory.planet.physics==null &&
                    !planet.factory.planet.factoryLoaded;
                if(planet!=View || now<Tick || sleeping!=Dormant ||
                    direct!=CompanionTransit.On(planet) || level!=Level || !State.Clear(planet.factory,probes))
                {
                    System.Array.Clear(Maps,0,Count);
                    Count=0;
                    probes=new GroundNews.Bounds();
                    View=planet;
                    Dormant=sleeping;
                    direct=CompanionTransit.On(planet); level=Level;
                    State=new SiteState(planet.factory);
                }
                Tick=now;
                int pos=0;
                while(pos<Count && !Starts[pos].Equals(start)) pos++;
                if(pos==0 && Count!=0) return Maps[0];
                SurfaceWalkMap selected;
                if(pos<Count) selected=Maps[pos];
                else
                {
                    probes.Include(start);
                    selected=new SurfaceWalkMap(planet.realRadius,start,(Vector3 point,out Vector3 ground)=>{
                        probes.Include(point);
                        return TryStand(planet,point,out ground);
                    }) { DirectBody=direct };
                    selected.BeginWorkSurvey();
                    if(Count==Maps.Length) pos--; else Count++;
                }
                for(int i=pos;i>0;i--) { Starts[i]=Starts[i-1]; Maps[i]=Maps[i-1]; }
                Starts[0]=start;
                return Maps[0]=selected;
            }
        }

        // Pool sizes catch additions. The revision also catches terrain edits,
        // upgrades and reused slots whose net building count did not change.
        internal struct SiteState
        {
            private readonly PlanetFactory factory;
            private readonly ConstructionClearance.MapVersion map;
            private readonly int entities, built, ghosts, pending, plants, vegetation, veins, deposits, revision;
            private readonly int news,terrain;
            private readonly GroundNews.Log changes;

            internal SiteState(PlanetFactory f)
            {
                factory = f;
                entities = f.entityCursor; built = f.entityCount;
                ghosts = f.prebuildCursor; pending = f.prebuildCount;
                plants = f.vegeCursor; vegetation = f.vegeCount;
                veins = f.veinCursor; deposits = f.veinCount;
                map = ConstructionClearance.Observe(f);
                revision = map.Revision;
                changes=GroundNews.WatchGround(f);
                news=changes.Revision; terrain=changes.Terrain;
            }

            internal bool Clear(PlanetFactory f,GroundNews.Bounds area)
            {
                if(f==null || f!=factory || map.Retired || terrain!=GroundNews.Terrain(f) ||
                    veins!=f.veinCursor || deposits!=f.veinCount) return false;
                if(news==GroundNews.Revision(f)) return Matches(f);
                return !area.TouchedSince(f,news);
            }

            internal bool Matches(PlanetFactory f)
            {
                return f != null && f == factory && entities == f.entityCursor && built == f.entityCount &&
                    ghosts == f.prebuildCursor && pending == f.prebuildCount &&
                    plants == f.vegeCursor && vegetation == f.vegeCount &&
                    veins == f.veinCursor && deposits == f.veinCount && !map.Retired && revision == map.Revision &&
                    news==changes.Revision && terrain==changes.Terrain;
            }
        }

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<PlanetFactory, Snapshot> surveys =
            new System.Runtime.CompilerServices.ConditionalWeakTable<PlanetFactory, Snapshot>();

        internal static void Invalidate(PlanetFactory factory)
        {
            if(factory!=null) surveys.Remove(factory);
        }

        internal static SurfaceWalkMap Survey(PlanetData planet, Vector3 from)
        {
            var f = planet.factory;
            if (f == null || !AutomationActor.IsCompanion) return Map(planet, from);
            return surveys.GetValue(f,key=>new Snapshot()).Get(planet,from);
        }

        internal static bool TryWorkOrigin(PlanetData planet, Vector3 from, Vector3 toward, out Vector3 origin, out SurfaceWalkMap.Path escape)
        {
            escape = null;
            if(CompanionTransit.On(planet)) return CompanionTransit.Project(planet,from,out origin);
            if (TryWalkPoint(planet, from, out origin)) return true;
            if (!TryDry(planet, from, out origin)) return false;
            escape = SurfaceWalkMap.ExitOverlap(planet.realRadius, from, toward, Probe(planet));
            if (escape == null) return false;
            origin = escape.Points[0];
            return true;
        }

        private static SurfaceWalkMap.GroundProbe Probe(PlanetData planet)
        {
            return (Vector3 position, out Vector3 ground) => TryStand(planet, position, out ground);
        }

        // The game's belt tool takes water for ground: BuildTool_Path has no condition about it and sets a belt on
        // the sea at the same height as on land. Only machines, poles and chests need something under their feet.
        internal static bool CarriesBelt(PlanetData planet, Vector3 position)
        {
            Vector3 ground;
            return AutomationActor.IsCompanion || TryDry(planet, position, out ground);
        }

        internal static bool TryDry(PlanetData planet, Vector3 position, out Vector3 ground)
        {
            Vector3 up = position.normalized;
            if (AutomationActor.Away)
            {
                ground=Vector3.zero;
                if (planet==null || planet.data==null || up.sqrMagnitude<0.5f) return false;
                float height=planet.data.QueryModifiedHeight(up);
                if (!(height>0) || planet.waterItemId!=0 && height<=planet.radius+planet.waterHeight) return false;
                ground=up*height;
                return true;
            }
            RaycastHit hit;
            if (Physics.Raycast(up * (planet.realRadius + 15f), -up, out hit, 30f, LayoutPlanner.SurfaceLayers,
                QueryTriggerInteraction.Collide) && hit.collider.gameObject.layer != (int)Layer.Water)
            {
                ground = hit.point;
                return true;
            }
            ground = Vector3.zero;
            return false;
        }

        // BuildTool_Click wants ground at every foot, at most 0.3 under the base
        // level. A dry hollow at the shore passes the test above and is refused.
        internal static bool Sunk(PlanetData planet, PrefabDesc desc, Vector3 ground)
        {
            return !AutomationActor.Away && ground.magnitude - planet.realRadius < -0.29f - desc.landOffset;
        }

        internal static bool SegmentOpen(PlanetData planet, Vector3 from, Vector3 to)
        {
            if(CompanionTransit.On(planet)) return from.sqrMagnitude>1 && to.sqrMagnitude>1;
            return SurfaceWalkMap.SegmentOpen(planet.realRadius, Probe(planet), from, to);
        }

        internal static bool FacilityFits(PlanetData planet, PrefabDesc desc, Vector3 position, Quaternion rotation)
        {
            if (planet==null || !MuzzleClearance.Fits(planet.factory,desc,position,rotation)) return false;
            if (!LandingGround.FacilityFits(planet.factory, desc, position, rotation)) return false;
            if (desc.isLab && LabAt(planet.factory, position, false)) return false;
            int obstacles = ObstacleMask | (1 << (int)Layer.BuildPreview) | Plants;
            ColliderData collider = desc.buildCollider;
            if (ConstructionClearance.CheckBox(position + rotation * collider.pos, collider.ext, rotation * collider.q, obstacles, QueryTriggerInteraction.Collide))
                return false;
            return SupportsFacility(planet, desc, position, rotation);
        }

        internal static bool LabAt(PlanetFactory factory, Vector3 position, bool includePrebuilds)
        {
            if (factory == null) return false;
            var system = factory.factorySystem;
            for (int i = 1; system != null && i < system.labCursor; i++)
            {
                var lab = system.labPool[i];
                if (lab.id == i && (factory.entityPool[lab.entityId].pos - position).sqrMagnitude < 0.04f) return true;
            }
            if (includePrebuilds)
                for (int i = 1; i < factory.prebuildCursor; i++)
                {
                    var ghost = factory.prebuildPool[i];
                    if (ghost.id != i || (ghost.pos - position).sqrMagnitude >= 0.04f) continue;
                    var proto = LDB.items.Select(ghost.protoId);
                    if (proto != null && proto.prefabDesc.isLab) return true;
                }
            return false;
        }

        internal static bool SupportsFacility(PlanetData planet, PrefabDesc desc, Vector3 position, Quaternion rotation)
        {
            if(AutomationActor.Away && planet==AutomationActor.Planet &&
                !RemoteMineSite.Supports(planet,desc,position,rotation)) return false;
            if(NaturalPower.MayFloat(planet,desc)) return true;
            if(desc.geothermal) return NaturalPower.Submerged(planet,desc,position,rotation);
            Vector3 ground;
            if (desc.landPoints != null)
                foreach (var point in desc.landPoints)
                    if (!TryDry(planet, position + rotation * new Vector3(point.x, 0, point.z), out ground) ||
                        Sunk(planet, desc, ground))
                        return false;
            return true;
        }

        internal static SurfaceWalkMap.Path FindPath(PlanetData planet, Vector3 from, Vector3 to)
        {
            return Map(planet, from).Find(to);
        }

        internal static bool TryApproach(PlanetData planet, Vector3 from, Vector3 facility, float distance, out Vector3 stand, out float walked)
        {
            return Map(planet, from).TryApproach(facility, distance, out stand, out walked);
        }

        internal static float ArcLength(PlanetData planet, Vector3 from, Vector3 to)
        {
            return SurfaceWalkMap.ArcLength(planet.realRadius, from, to);
        }

        internal static bool TryStand(PlanetData planet,Vector3 position,out Vector3 ground)
        {
            return CompanionTransit.On(planet) ? CompanionTransit.Project(planet,position,out ground) :
                TryWalkPoint(planet,position,out ground);
        }

        internal static bool TryWalkPoint(PlanetData planet, Vector3 position, out Vector3 ground)
        {
            const int solid = ObstacleMask | (1 << (int)Layer.Vegetable) | (1 << (int)Layer.Prebuild);
            return TryDry(planet, position, out ground) && !ConstructionClearance.CheckCapsule(ground + ground.normalized * 0.8f,
                ground + ground.normalized * 2.2f, 0.68f, solid, QueryTriggerInteraction.Ignore);
        }

        // The route samples terrain at a coarser interval than a walking tick.
        // Sample a bounded fan of velocities only on contact. Every accepted
        // step stays on walkable ground, within the stride and moving forward.
        internal static bool TrySlideStep(PlanetData planet,Vector3 from,Vector3 blocked,out Vector3 ground)
        {
            var up=from.normalized;
            var along=Vector3.ProjectOnPlane(blocked-from,up);
            ground=from;
            if(along.sqrMagnitude<0.000001f) return false;
            var side=Vector3.Cross(up,along);
            for(int i=0;i<3;i++)
            {
                float forward=i==0 ? 0.8660254f : i==1 ? 0.5f : 0.1736482f;
                float lateral=i==0 ? 0.5f : i==1 ? 0.8660254f : 0.9848078f;
                for(int sign=1;sign>=-1;sign-=2)
                {
                    var sample=from+along*forward+side*(sign*lateral);
                    if(TryWalkPoint(planet,sample,out ground) && Vector3.Dot(ground-from,along)>0 &&
                        (ground-from).sqrMagnitude<=(blocked-from).sqrMagnitude*1.001f+0.000001f) return true;
                }
            }
            return false;
        }

        internal static SurfaceWalkMap.Path FlightPath(Player player, Vector3 center, float range, System.Func<Vector3, bool> accepts)
        {
            var planet = player.planetData;
            var mecha = player.mecha;
            if (planet == null || planet.type == EPlanetType.Gas || !planet.factoryLoaded || mecha == null || mecha.thrusterLevel < 1 ||
                player.movementState != EMovementState.Walk || mecha.walkSpeed <= 0 || mecha.coreEnergy <= 0) return null;
            Vector3 from = player.position;
            var up = center.normalized;
            var tangent = Vector3.ProjectOnPlane(from - center, up).normalized;
            if (tangent.sqrMagnitude < 0.1f) tangent = Maths.SphericalRotation(center,0).Forward();
            int rings = range < 1 ? 0 : 3;
            for (int ring = 0; ring <= rings; ring++)
                for (int i = 0; i < (ring == 0 ? 1 : 12); i++)
                {
                    Vector3 spot = center + Quaternion.AngleAxis(i * 30, up) * tangent * (range * ring * 0.3f);
                    Vector3 ground;
                    if (!TryLandingPoint(planet,spot,out ground) || accepts != null && !accepts(ground)) continue;
                    float arc = ArcLength(planet,from,ground);
                    if (arc < 2 || (from.normalized + ground.normalized).sqrMagnitude < 0.0001f) continue;
                    for (float height = 15; height <= 35; height += 10)
                    {
                        float speed = mecha.walkSpeed * 2.5f;
                        bool npc = AutomationActor.IsCompanion && player == AutomationActor.Current;
                        double seconds = npc ? CompanionTransit.FlightSeconds(mecha,arc,height) : arc / speed + 2 * height / 8 + 4;
                        double acceleration = 3.5 * System.Math.Sqrt(planet.realRadius);
                        double reserve = npc ? CompanionTransit.FlightEnergy(mecha,planet,arc,height) :
                            (acceleration * seconds + 2 * speed) * mecha.thrustPowerPerAcc * mecha.reactorPowerConsRatio;
                        if (mecha.coreEnergy < reserve + mecha.jumpEnergy) break;
                        if (ClearFlight(planet,from,ground,arc,height))
                            return new SurfaceWalkMap.Path { Points = new[]{ground}, Length = arc + 2 * height,
                                FlightAltitude = height, FlightSeconds = seconds };
                    }
                }
            return null;
        }

        internal static SurfaceWalkMap.Path StudyEscapeFlight(Player worker, int sweep)
        {
            if (!AutomationActor.IsCompanion || worker == null || worker != AutomationActor.Current ||
                worker.mecha == null || worker.mecha.thrusterLevel < 1 || worker.mecha.coreEnergy <= 0 ||
                worker.planetData == null || worker.movementState != EMovementState.Walk) return null;
            var planet = worker.planetData;
            var from = worker.position;
            var up = from.normalized;
            // Sample a bounded sector per attempt. Require a clear landing
            // plus an actual way out so a second enclosed patch is rejected.
            for (int i=0; i<24; i++)
            {
                float angle = (i < 12 ? 26f : 52f) / planet.realRadius;
                float azimuth = (sweep % 24) * 77.5f + i * 30 + (i < 12 ? 0 : 15);
                var along = Maths.SphericalRotation(from, azimuth).Forward();
                var center = planet.realRadius * (up * Mathf.Cos(angle) + along * Mathf.Sin(angle));
                var path = FlightPath(worker, center, 0, point =>
                {
                    for (int direction = 0; direction < 4; direction++)
                    {
                        var end = point + Maths.SphericalRotation(point, azimuth + 90 * direction).Forward() * 12f;
                        if (SegmentOpen(planet, point, end)) return true;
                    }
                    return false;
                });
                if (path != null) return path;
            }
            return null;
        }

        internal static SurfaceWalkMap.Path LandingFromHover(Player player, Vector3 preferred)
        {
            var planet = player.planetData;
            var from = player.position;
            var up = from.normalized;
            float height = Mathf.Clamp(from.magnitude - planet.realRadius, 15, 35);
            for (int ring = 0; ring <= 17; ring++)
            {
                float radius = ring <= 8 ? ring * 3 : Mathf.Min(Mathf.PI * planet.realRadius, 24 + (ring - 8) * (ring - 8) * 8);
                float angle = radius / planet.realRadius;
                for (int bearing = 0; bearing < (ring == 0 ? 1 : 24); bearing++)
                {
                    Vector3 candidate = ring == 0 ? up : up * Mathf.Cos(angle) +
                        Maths.SphericalRotation(up, bearing * 15).Forward() * Mathf.Sin(angle);
                    Vector3 ground;
                    if (!TryLandingPoint(planet, candidate, out ground)) continue;
                    float arc = ArcLength(planet, from, ground);
                    if (ClearFlight(planet, from, ground, arc, height))
                        return new SurfaceWalkMap.Path { Points = new[] {ground}, Length = arc + 2 * height, FlightAltitude = height };
                }
            }
            Vector3 fallback;
            if (preferred.sqrMagnitude > 0.5f && TryLandingPoint(planet, preferred, out fallback))
            {
                float arc = ArcLength(planet, from, fallback);
                if (ClearFlight(planet, from, fallback, arc, height))
                    return new SurfaceWalkMap.Path { Points = new[] {fallback}, Length = arc + 2 * height, FlightAltitude = height };
            }
            return null;
        }

        private static bool TryLandingPoint(PlanetData planet, Vector3 point, out Vector3 ground)
        {
            if(CompanionTransit.On(planet)) return CompanionTransit.Project(planet,point,out ground);
            if (!TryWalkPoint(planet, point, out ground)) return false;
            // Fly hands control to Walk with residual drift. A single dry ray can
            // land the mecha on the wet side of a shoreline or inside a building.
            for (int i = 0; i < 8; i++)
            {
                Vector3 nearby;
                if (!TryWalkPoint(planet, ground + Maths.SphericalRotation(ground, i * 45).Forward() * 1.8f, out nearby))
                    return false;
            }
            return true;
        }

        private static bool ClearFlight(PlanetData planet, Vector3 from, Vector3 ground, float arc, float height)
        {
            if(CompanionTransit.On(planet)) return true;
            const int solid = ObstacleMask | (1 << (int)Layer.Vegetable) | (1 << (int)Layer.Prebuild);
            float radius = planet.realRadius + height;
            var previous = from.normalized * radius;
            if (ConstructionClearance.CheckCapsule(from + from.normalized * 2, previous, 0.8f, solid, QueryTriggerInteraction.Ignore) ||
                ConstructionClearance.CheckCapsule(ground + ground.normalized * 2, ground.normalized * radius, 0.8f, solid, QueryTriggerInteraction.Ignore))
                return false;
            int samples = System.Math.Max(1, Mathf.CeilToInt(arc / 4));
            for (int step = 1; step <= samples; step++)
            {
                var radial = Vector3.Slerp(from.normalized, ground.normalized, step / (float)samples).normalized;
                var next = radial * radius;
                if (planet.data.QueryHeight(radial) + 2 > radius ||
                    ConstructionClearance.CheckCapsule(previous,next,1.5f,solid,QueryTriggerInteraction.Ignore)) return false;
                previous = next;
            }
            return true;
        }
    }
}
