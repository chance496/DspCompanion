using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace DspLayoutPlanner
{
    internal sealed class StationPlacement
    {
        internal BuildPreview[] Parts;
        internal Vector3 Stand;
        internal double MinimumPower;
        internal double ExtractionPerMinute;
        internal BuildPreview PassiveStation;
        internal int Poses,Exits,Spots,Routed;
        internal int[] Remove;
        internal string Failure
        {
            get { return Poses==0 ? "no miner pose" : Exits==0 ? "no route at miner" :
                Spots==0 ? "no tower spot" : Routed==0 ? "no route" : "no power or pole clearance"; }
        }

        internal static StationPlacement Find(Player player, ItemProto item,
            Func<BuildPreview, Vector3, float, SurfaceSupply.ExportExpansion> export = null, double requestedRate = 0)
        {
            StationPlacement result=null;
            foreach(int step in Survey(player,item,p=>result=p,false,export,requestedRate)) { }
            return result;
        }

        internal static IEnumerable<int> Survey(Player player, ItemProto item, Action<StationPlacement> select, bool sliced,
            Func<BuildPreview, Vector3, float, SurfaceSupply.ExportExpansion> export = null, double requestedRate = 0)
        {
            return Survey(player,item,select,sliced,export,requestedRate,null);
        }

        // A site with room for the first machine rows beats every nearer one.
        private const double NoRoom=40;
        internal static IEnumerable<int> Survey(Player player, ItemProto item, Action<StationPlacement> select, bool sliced,
            Func<BuildPreview, Vector3, float, SurfaceSupply.ExportExpansion> export, double requestedRate, Func<Vector3,BuildPreview[]> room)
        {
            return SurfaceSupply.SurveySites(StationSites(player,item,select,sliced,export,requestedRate,room));
        }

        private static IEnumerable<int> StationSites(Player player,ItemProto item,Action<StationPlacement> select,bool sliced,
            Func<BuildPreview,Vector3,float,SurfaceSupply.ExportExpansion> export,double requestedRate,Func<Vector3,BuildPreview[]> room)
        {
            PlanetData planet = player.planetData;
            Vector3 origin = player.position;
            Quaternion surface = Maths.SphericalRotation(origin, 0);
            float reach = player.mecha.buildArea - 2;
            var power = new SurfacePower(planet, GameMain.history);
            var industry=RemoteIndustry.Current;
            bool local=export==null && industry!=null && industry.ScalingSupply &&
                industry.LocalRoutes.Busy && industry.LocalRoutes.ConnectedStudy;
            var turbine = LDB.items.dataArray.FirstOrDefault(i => i != null && i.prefabDesc != null &&
                GameMain.history.ItemUnlocked(i.ID) && SurfacePower.IsWind(i));
            long windOutput = turbine == null ? 0 : new PowerGeneratorComponent {
                wind = true, genEnergyPerTick = turbine.prefabDesc.genEnergyPerTick
            }.EnergyCap_Wind(planet.windStrength);
            var walkMap = SurfaceGround.Map(planet, origin);
            if(sliced) walkMap.BeginWorkSurvey();
            StationPlacement best = null;
            double bestScore = double.PositiveInfinity;
            int clear = 0, reachable = 0, connected = 0, powered = 0;
            var ranges = new[] { 14f, 24f, 34f, 47f, 62f, 12f, 19f, 29f, 40f, 54f };
            var visited=new HashSet<Vector3>();
            int checkedPads=0;
            for (int ring = 0; ring < ranges.Length+(export==null ? 1 : 0); ring++)
            {
                bool global=ring==ranges.Length;
                if ((ring == 5 || global) && best != null && (room==null || bestScore<NoRoom)) break;
                int directions = global ? Math.Max(256,(int)(4*Math.PI*planet.realRadius*planet.realRadius/225)) :
                    ring < 5 ? 8 : 16;
                for (int direction = 0; direction < directions; direction++)
                {
                    float angle = (direction + (ring < 5 ? 0f : 0.5f)) * (Mathf.PI * 2 / directions);
                    Vector3 tangent = surface * new Vector3(Mathf.Sin(angle), 0, Mathf.Cos(angle));
                    Vector3 position = planet.aux.Snap(global ? SurfaceGround.DistantPad(surface,planet.realRadius,direction,directions) :
                        origin + tangent * ranges[ring], true);
                    if(!visited.Add(position)) continue;
                    if(AutomationActor.IsCompanion && EnemyGround.Skip(planet.factory,position,"station")) { if(sliced) yield return checkedPads; continue; }
                    checkedPads++;
                    if(sliced) yield return checkedPads;
                    Quaternion rotation = Maths.SphericalRotation(position, 0);
                    if (!Fits(planet, item.prefabDesc, position, rotation))
                        continue;
                    clear++;
                    var approach=new SurfaceWalkMap.Approach();
                    float aisle=ApproachDistance(item.prefabDesc);
                    foreach(int step in walkMap.AssessApproach(position,aisle,
                        point => (point - position).sqrMagnitude <= reach * reach,approach,sliced)) yield return checkedPads;
                    if(approach.Stand.sqrMagnitude==0 && export==null && AutomationActor.IsCompanion)
                    {
                        var hop=SurfaceGround.FlightPath(player,position,Math.Min(reach,aisle*1.5f),
                            point=>(point-position).sqrMagnitude>=aisle*aisle);
                        if(hop!=null)
                        {
                            approach.Stand=hop.Points[hop.Points.Length-1];
                            approach.Length=hop.Length;
                        }
                    }
                    if(approach.Stand.sqrMagnitude==0) continue;
                    Vector3 stand=approach.Stand;
                    float walking=approach.Length;
                    reachable++;
                    var facility = new BuildPreview
                    {
                        item = item, desc = item.prefabDesc, lpos = position, lpos2 = position, lrot = rotation, lrot2 = rotation,
                        condition = EBuildCondition.Ok, parameters = new int[0]
                    };
                    SurfaceSupply.ExportExpansion expansion = export == null ? null : export(facility, stand, reach);
                    if (export != null && expansion == null)
                        continue;
                    connected++;
                    BuildPreview[] machines = expansion == null ? new[] { facility } : new[] { facility }.Concat(expansion.Parts).ToArray();
                    var kept = room==null ? null : room(position);
                    foreach (double minimum in PowerFractions(machines, windOutput, expansion == null))
                    {
                        if (expansion == null && minimum * item.prefabDesc.workEnergyPerTick <
                            0.1 * (ImportStationPower.MinimumCharge(item.prefabDesc) + ImportStationPower.FeedArmLoad())) continue;
                        long work;
                        int cost;
                        // Supply stations with no vessels accept belt inputs and visiting ships
                        // with no charging power. Preserve power for the actual mining machines.
                        BuildPreview passive = expansion == null ? null : facility;
                        if (passive != null && minimum < 0.1) continue;
                        if(sliced) yield return checkedPads;
                        BuildPreview[] infrastructure = kept==null ? null :
                            power.PlanAround(machines, kept, position, stand, reach, minimum, minimum < 1);
                        bool roomy = infrastructure != null;
                        if (!roomy) infrastructure = power.Plan(machines, position, stand, reach, out work, out cost,
                            minimum, minimum < 1, passive);
                        if (infrastructure == null && passive != null)
                        {
                            passive = null;
                            infrastructure = power.Plan(machines, position, stand, reach, out work, out cost, minimum, minimum < 1);
                        }
                        if (infrastructure == null)
                            continue;
                        powered++;
                        BuildPreview[] parts = infrastructure.Concat(machines).ToArray();
                        if(EnemyGround.Active && AutomationActor.IsCompanion && CompanionConstruction.Unsafe(planet.factory,parts)) continue;
                        if (local && !WindRetirement.Fits(planet.factory,parts)) continue;
                        if (!SurfaceSupply.KeepsMiners(planet.factory,parts) || !LandingGround.Fits(planet.factory,parts)) continue;
                        if (expansion != null && parts.GroupBy(part => part.item.ID)
                            .Any(group => player.package.GetItemCount(group.Key) < group.Count()))
                            continue;
                        // Estimate relative real cost using both the sustainable charging speed and
                        // number of parts, then prefer the shorter available surface approach.
                        double rate = expansion == null ? 0 : expansion.PerMinute * minimum;
                        double useful = Math.Min(requestedRate, rate);
                        double previous = best == null ? -1 : Math.Min(requestedRate, best.ExtractionPerMinute);
                        double score = parts.Length + 1 / minimum + walking * 0.002;
                        if (room!=null && !roomy) score+=NoRoom;
                        if (useful > previous + 0.0001 || (Math.Abs(useful - previous) < 0.0001 && score < bestScore))
                        {
                            bestScore = score;
                            best = new StationPlacement
                            {
                                Parts = parts, Stand = stand, MinimumPower = minimum, ExtractionPerMinute = rate, PassiveStation = passive
                            };
                        }
                        break;
                    }
                    if (export == null && (bestScore < 2.2 || global && best!=null && (room==null || bestScore<NoRoom)))
                    {
                        select(best);
                        yield break;
                    }
                }
            }
            if (best == null)
                throw new ProductionSiteUnavailable(string.Format("항성 간 물류 기지 부지 부족 · 빈터 {0}, 접근 {1}, 벨트 연결 {2}, 전력 충족 {3}",
                    clear, reachable, connected, powered));
            select(best);
        }

        private static IEnumerable<double> PowerFractions(BuildPreview[] machines, long oneTurbine, bool importer)
        {
            foreach (double fraction in new[] { 1, 0.5, 0.25, 0.12 }) yield return fraction;
            if (oneTurbine <= 0) yield break;
            var consumers = machines.Where(part => part.desc.isPowerConsumer).Select(part => part.desc).ToArray();
            long work = consumers.Sum(desc => Math.Max(desc.workEnergyPerTick, desc.idleEnergyPerTick));
            long idle = consumers.Sum(desc => desc.idleEnergyPerTick);
            if (work <= idle) yield break;
            // The station's rated charging draw can greatly exceed its operating load.
            // Test sub-rated charging only if the native grid can cover idle operation as well.
            foreach (int count in (importer ? new[] { 12, 11, 10, 8, 4, 2, 1 } : new[] { 8, 4, 2, 1 }))
            {
                double fraction = (double)(oneTurbine * count - idle) / (work - idle);
                if (fraction > 0 && fraction < 0.12) yield return fraction;
            }
        }

        // A receiving station can stand on any clear grid. A supplier
        // needs its input belt to reach a specific paid production district.
        internal static IEnumerable<int> NearSources(Player actor, ItemProto tower, Vector3[] feeds,
            Action<StationPlacement> accept)
        {
            return NearSources(actor,tower,feeds,accept,null,null);
        }
        internal static IEnumerable<int> NearSources(Player actor, ItemProto tower, Vector3[] feeds,
            Action<StationPlacement> accept,List<Vector3> avoid,SurfacePower budget)
        {
            return NearSources(actor,tower,feeds,accept,avoid,budget,null);
        }
        internal sealed class MineSurvey
        {
            internal int Spacing,Clear,Power,Fit,Range;
            internal float Nearest=float.MaxValue;
            internal string Report()
            {
                return " distance="+(Nearest==float.MaxValue ? "-" : ((int)Nearest).ToString())+
                    " stationSpacingRejected="+Spacing+" clear="+Clear+" rangeRejected="+Range+
                    " powerRejected="+Power+" wholeRejected="+Fit;
            }
        }
        internal static IEnumerable<int> NearSources(Player actor, ItemProto tower, Vector3[] feeds,
            Action<StationPlacement> accept,List<Vector3> avoid,SurfacePower budget,MineSurvey mine)
        {
            return SourceSites(actor,tower,feeds,accept,avoid,budget,mine,false);
        }
        private static bool SourceLive(Player actor,PlanetData planet)
        {
            var f=planet.factory;
            return f!=null && actor.factory==f && f.planet==planet && planet.aux!=null && planet.aux.activeGrid!=null &&
                f.transport!=null && f.transport.stationPool!=null && f.powerSystem!=null &&
                GameMain.history!=null && ConstructionClearance.PoolsValid(f);
        }
        internal static IEnumerable<int> SourceSites(Player actor,ItemProto tower,Vector3[] feeds,
            Action<StationPlacement> accept,List<Vector3> avoid,SurfacePower budget,MineSurvey mine,bool more)
        {
            bool found=false;
            return SurfaceSupply.SurveySites(SourcePads(actor,tower,feeds,p=>{found=true; accept(p);},avoid,budget,mine,more),()=>!found);
        }

        private static IEnumerable<int> SourcePads(Player actor,ItemProto tower,Vector3[] feeds,
            Action<StationPlacement> accept,List<Vector3> avoid,SurfacePower budget,MineSurvey mine,bool more)
        {
            var planet=actor.planetData;
            bool slice=budget!=null && mine==null && PlayerStock.SliceHome(planet.factory);
            var power=slice ? budget : new SurfacePower(planet,GameMain.history);
            float reach=actor.mecha.buildArea-2;
            var points=new HashSet<Vector3>();
            foreach (var anchor in feeds)
            {
                var frame=Maths.SphericalRotation(anchor,0);
                int directions=mine==null ? 16 : 32;
                foreach (int radius in (mine==null ? new[]{16,28,44,60,78} : new[]{13,17,21,26,32,40,49,58}))
                for (int step=0;step<directions;step++)
                {
                    if(slice && step==0)
                    {
                        yield return 1;
                        if(!SourceLive(actor,planet)) yield break;
                    }
                    float a=step*Mathf.PI*2/directions;
                    points.Add(planet.aux.Snap(anchor+frame*new Vector3(Mathf.Cos(a)*radius,0,Mathf.Sin(a)*radius),true));
                }
            }
            int checkedSites=0;
            Func<Vector3,float> score=p=>more ? (p-feeds[0]).sqrMagnitude : feeds.Sum(f=>Math.Min(110f,(f-p).magnitude));
            IEnumerable<Vector3> ordered=points.OrderBy(score);
            if(slice)
            {
                var ranks=new SortedDictionary<float,List<Vector3>>();
                int n=0;
                foreach(var p in points)
                {
                    if(n++%32==0) yield return 1;
                    float key=score(p);
                    List<Vector3> tied;
                    if(!ranks.TryGetValue(key,out tied)) ranks.Add(key,tied=new List<Vector3>());
                    tied.Add(p);
                }
                ordered=ranks.Values.SelectMany(group=>group);
            }
            foreach (var pos in ordered)
            {
                if(AutomationActor.IsCompanion && EnemyGround.Skip(planet.factory,pos,"tap pad"))
                { if(slice) yield return checkedSites; continue; }
                yield return ++checkedSites;
                if(slice && !SourceLive(actor,planet)) yield break;
                if(avoid!=null && avoid.Any(p=>(pos-p).sqrMagnitude<36)) continue;
                var rotation=Maths.SphericalRotation(pos,0);
                var desc=tower.prefabDesc;
                if(mine!=null)
                {
                    var f=planet.factory;
                    if(f.transport.stationPool.Take(f.transport.stationCursor).Any(h=>h!=null && h.id>0 &&
                        (f.entityPool[h.entityId].pos-pos).sqrMagnitude<Separation(desc,h.isStellar)))
                    { mine.Spacing++; continue; }
                }
                if (!Fits(planet,desc,pos,rotation)) continue;
                var state=slice ? new SurfaceGround.SiteState(planet.factory) : default(SurfaceGround.SiteState);
                if(slice)
                {
                    yield return 1;
                    if(!SourceLive(actor,planet)) yield break;
                }
                Vector3 stand;
                if (!TryApproach(planet,actor.position,pos,desc,out stand)) continue;
                if(slice)
                {
                    yield return 1;
                    if(!SourceLive(actor,planet)) yield break;
                }
                if(mine!=null)
                {
                    mine.Clear++;
                    mine.Nearest=Math.Min(mine.Nearest,(pos-feeds[0]).magnitude);
                    // Stand between the deposit and tower so both ends
                    // are inside the actual construction drone radius.
                    if((stand-feeds[0]).magnitude>reach-9)
                    {
                        var mid=planet.aux.Snap((pos+feeds[0]).normalized*planet.realRadius,true);
                        Vector3 other; float walk;
                        if(SurfaceGround.TryApproach(planet,actor.position,mid,3,out other,out walk) &&
                            (other-pos).magnitude<reach-2 && (other-feeds[0]).magnitude<(stand-feeds[0]).magnitude)
                            stand=other;
                    }
                    if((stand-feeds[0]).magnitude>reach+5) { mine.Range++; continue; }
                }
                var pad=new BuildPreview {item=tower,desc=desc,lpos=pos,lpos2=pos,lrot=rotation,lrot2=rotation,
                    condition=EBuildCondition.Ok,parameters=new int[0]};
                // A passive supplier has neither drones nor ships. Quote
                // partial service during the initial native battery charge.
                double fraction=Math.Max(.01,(double)ImportStationPower.MinimumCharge(desc)*.11/desc.workEnergyPerTick);
                long load; int cost;
                var grid=budget==null ? power.Plan(new[]{pad},pos,stand,reach,out load,out cost,fraction,true)
                    : budget.BlockPoles(new[]{pad},pos,stand,reach,budget.BlockGrid(),out load);
                if(grid==null && budget!=null)
                {
                    if(slice)
                    {
                        yield return 1;
                        if(!SourceLive(actor,planet)) yield break;
                    }
                    grid=budget.Plan(new[]{pad},pos,stand,reach,out load,out cost,fraction);
                }
                if (grid==null) { if(mine!=null) mine.Power++; continue; }
                if(slice && !state.Matches(planet.factory) && !Fits(planet,desc,pos,rotation)) continue;
                var parts=grid.Concat(new[]{pad}).ToArray();
                if(EnemyGround.Active && AutomationActor.IsCompanion && CompanionConstruction.Unsafe(planet.factory,parts)) continue;
                if (RemoteIndustry.Current!=null && RemoteIndustry.Current.LocalRoutes.ConnectedStudy &&
                    !WindRetirement.Fits(planet.factory,parts)) continue;
                if (!SurfaceSupply.KeepsMiners(planet.factory,parts) || !LandingGround.Fits(planet.factory,parts)) { if(mine!=null) mine.Fit++; continue; }
                accept(new StationPlacement { Parts=parts, Stand=stand, MinimumPower=fraction });
                if(!more) yield break;
                yield return 0;
            }
            if(avoid==null) foreach (var step in Survey(actor,tower,accept,true)) yield return step;
        }

        // Interleave opposite directions before filling the gaps. Distant
        // rings remain available when the near shore is already built up.
        internal static IEnumerable<Vector3> OreSpots(Player actor,Vector3 center,ItemProto tower,
            List<Vector3> avoid,StationComponent dock)
        {
            return OreSpots(actor,center,tower,avoid,dock,null);
        }

        internal static IEnumerable<Vector3> OreSpots(Player actor,Vector3 center,ItemProto tower,
            List<Vector3> avoid,StationComponent dock,SiteRecovery recovery)
        {
            return OreSpots(actor,center,tower,avoid,dock,recovery,false);
        }

        internal static IEnumerable<Vector3> OreSpots(Player actor,Vector3 center,ItemProto tower,
            List<Vector3> avoid,StationComponent dock,SiteRecovery recovery,bool oil)
        {
            var planet=actor.planetData;
            var f=planet.factory;
            if(dock!=null)
            {
                yield return f.entityPool[dock.entityId].pos;
                yield break;
            }
            var frame=Maths.SphericalRotation(center,0);
            int checks=0;
            var rings=oil ? new[]{17,23,30,40,54,68,86} : new[]{23,30,17,40,54,68};
            for(int j=0;j<24*rings.Length;j++)
            {
                if(++checks%8==0) yield return Vector3.zero;
                int radius=rings[oil ? j%rings.Length : j/24];
                int i=oil ? j/rings.Length : j%24;
                float angle=i*7*Mathf.PI/12;
                var spot=planet.aux.Snap(center+frame*new Vector3(Mathf.Cos(angle)*radius,0,Mathf.Sin(angle)*radius),true);
                if(avoid.Any(a=>(a-spot).sqrMagnitude<36)) continue;
                var rot=Maths.SphericalRotation(spot,0);
                if(recovery==null ? Fits(planet,tower.prefabDesc,spot,rot) && SurfaceGround.SupportsFacility(planet,tower.prefabDesc,spot,rot) :
                    Spaced(planet,tower.prefabDesc,spot,rot) && recovery.Facility(tower.prefabDesc,spot,rot))
                    yield return spot;
            }
        }

        // BuildTool_Click: 29 m as soon as one of the two towers is interstellar,
        // 25 m around an advanced miner and 15 m between planetary towers.
        private static float Separation(PrefabDesc desc, bool stellar)
        {
            return desc.isStellarStation || stellar ? 841f : desc.isVeinCollector ? 625f : 225f;
        }

        internal static bool Fits(PlanetData planet, PrefabDesc desc, Vector3 position, Quaternion rotation)
        {
            if (planet==null || !MuzzleClearance.Fits(planet.factory,desc,position,rotation)) return false;
            if (!LandingGround.FacilityFits(planet.factory,desc,position,rotation)) return false;
            int mask = (1 << (int)Layer.BuildingCollider) | (1 << (int)Layer.BuildPreview) |
                (1 << (int)Layer.Vein) | SurfaceGround.Plants;
            ColliderData collider = desc.buildCollider;
            if (ConstructionClearance.CheckBox(position + rotation * collider.pos, collider.ext, rotation * collider.q, mask, QueryTriggerInteraction.Collide))
                return false;
            return Spaced(planet,desc,position,rotation);
        }

        internal static bool Spaced(PlanetData planet, PrefabDesc desc, Vector3 position, Quaternion rotation)
        {
            PlanetFactory factory = planet.factory;
            for (int id = 1; id < factory.transport.stationCursor; id++)
            {
                StationComponent station = factory.transport.stationPool[id];
                if (station != null && station.id == id &&
                    (factory.entityPool[station.entityId].pos - position).sqrMagnitude < Separation(desc,station.isStellar))
                    return false;
            }
            for (int id = 1; id < factory.prebuildCursor; id++)
            {
                PrebuildData pending = factory.prebuildPool[id];
                if (pending.id != id || (pending.pos - position).sqrMagnitude >= 841f)
                    continue;
                ItemProto proto = LDB.items.Select(pending.protoId);
                if (proto != null && proto.prefabDesc.isStation &&
                    (pending.pos - position).sqrMagnitude < Separation(desc,proto.prefabDesc.isStellarStation))
                    return false;
            }
            Vector3 ground;
            return desc.landPoints.All(point => SurfaceGround.TryDry(planet, position + rotation * new Vector3(point.x, 0, point.z), out ground) &&
                !SurfaceGround.Sunk(planet, desc, ground));
        }

        internal static bool TryApproach(PlanetData planet, Vector3 from, Vector3 facility, PrefabDesc desc, out Vector3 stand)
        {
            float walked;
            return SurfaceGround.TryApproach(planet, from, facility, ApproachDistance(desc), out stand, out walked);
        }

        internal static float ApproachDistance(PrefabDesc desc)
        {
            Vector3 width = desc.buildCollider.ext;
            return Mathf.Max(7, Mathf.Sqrt(width.x * width.x + width.z * width.z) + 2);
        }
    }
}
