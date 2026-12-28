using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace DspLayoutPlanner
{
    internal sealed class LaunchSite
    {
        private const double UsablePower = 0.12;
        private readonly PlanetData planet;
        private readonly PlanetFactory factory;
        private readonly Player player;
        private readonly SurfacePower power;
        private readonly LaunchWindow window;

        internal Func<int,bool> Owned;
        internal int[] Coverage;
        internal bool Complement { get { return Coverage!=null && Coverage.Any(n=>n==0); } }
        internal static void AddShots(int[] active,int[] shots,int limit)
        {
            if (shots==null) return;
            for (int i=0;i<active.Length && limit>0;i++)
            {
                int used=Math.Min(limit,shots[i]);
                active[i]+=used;
                limit-=used;
            }
        }
        internal void Include(Vector3 pos,PrefabDesc desc,double fraction,int orbit,double rate)
        {
            if (Coverage==null) Coverage=new int[WindowTicks/120];
            var r=window.Evaluate(pos,desc,fraction,Coverage,orbit);
            AddShots(Coverage,r.ShotsBySample,(int)Math.Floor(rate*WindowTicks/3600));
        }

        internal sealed class Plan
        {
            internal int EntityId, Orbit;
            internal Vector3 Approach;
            internal BuildPreview[] Layout;
            internal int Shots, GapShots;
            internal int[] ShotsBySample;
            internal double Finish;
            internal bool Dedicated;
            internal long Opening;
            internal double Shared,Prior,Inlet;
            internal int SourceId { get { return Source==null ? SourceBox : Source.EntityId; } }
            internal double Power;
            internal float Walking;
            internal SurfaceOutlet Source;
            internal int SourceBox;
            internal Tuple<int,int,int,Vector3,int,int> FeedKey;
            internal BuildPreview[] Launchers;
            internal int[] Orbits;
            internal double Rate, SetupMinutes;
            internal double ExistingRate, EffectiveAddition;
            internal Func<MallStock.Box,bool> CheckAmmunition;
            internal SurfaceWalkMap.Path AccessPath;
        }


        internal LaunchSite(PlanetData planet, DysonSphere sphere, Player player)
        {
            this.planet = planet;
            this.player = player;
            factory = planet.factory;
            power = new SurfacePower(planet, GameMain.history);
            window = new LaunchWindow(planet, sphere, GameMain.gameTick);
        }

        internal Vector3? AvoidSite;

        private IEnumerator<int> steps;
        private Plan selected;
        private SurfaceGround.SiteState snapshot;
        private Vector3 from;
        private int inspected;
        internal int Inspected { get { return inspected; } }
        internal bool Current
        {
            get { return steps==null || snapshot.Matches(factory) && (player.position-from).sqrMagnitude<1f; }
        }

        // Null means more survey work remains. Keep each slice independent of frame rate.
        internal Plan Find(ItemProto equipment, HashSet<int> stalled = null)
        {
            if(steps==null)
            {
                from=player.position;
                snapshot=new SurfaceGround.SiteState(factory);
                var walkMap=SurfaceGround.Map(planet,from);
                var installed=Existing(equipment,stalled,walkMap);
                if(installed!=null) return installed;
                steps=FindNew(equipment,walkMap,AvoidSite).GetEnumerator();
            }
            long allowance=SearchBudget.Ticks(2);
            if(allowance<=0) return null;
            long stop=System.Diagnostics.Stopwatch.GetTimestamp()+ allowance;
            int limit=24;
            while(steps.MoveNext())
                if(AutomationActor.IsCompanion && (--limit<=0 || System.Diagnostics.Stopwatch.GetTimestamp()>=stop))
                    return null;
            steps.Dispose();
            steps=null;
            return selected;
        }

        private Plan Existing(ItemProto equipment,HashSet<int> stalled,SurfaceWalkMap walkMap)
        {
            PrefabDesc desc = equipment.prefabDesc;
            if (desc.isEjector && !window.HasOrbit)
                throw new InvalidOperationException("태양 돛 발사가 가능한 활성 궤도가 없습니다.");
            var existing = new List<Plan>();

            foreach (int id in DysonForecast.LaunchEntities(factory,equipment.ID))
            {
                EntityData entity = factory.entityPool[id];
                if (Owned!=null && !Owned(id) || entity.id != id || entity.protoId != equipment.ID || stalled != null && stalled.Contains(id) ||
                    (entity.pos - player.position).sqrMagnitude > 82 * 82)
                    continue;
                double ratio = power.AvailableFraction(id, false);
                Vector3 stand;
                float walked;
                if (ratio < UsablePower || !walkMap.TryApproach(entity.pos, 7f, out stand, out walked))
                    continue;
                Plan option = Evaluate(entity.pos, desc, ratio);
                option.EntityId = id;
                option.Approach = stand;
                option.Walking = walked;
                if (option.Shots > 0)
                    existing.Add(option);
            }
            if (existing.Count > 0)
                return existing.OrderByDescending(option => option.Shots).ThenBy(option => option.Walking).First();

            return null;
        }

        private IEnumerable<int> FindNew(ItemProto item, SurfaceWalkMap walkMap, Vector3? avoid)
        {
            Vector3 origin = player.position;
            Quaternion bearing = Maths.SphericalRotation(origin, 0f);
            float reach = player.mecha.buildArea - 2f;
            var sites = new List<Tuple<BuildPreview, Vector3, Plan>>();
            var isolated = new List<BuildPreview>();
            int ground=0,reachable=0;
            foreach (float radius in new[] { 10f, 20f, 31f, 44f, 58f, 72f })
            {
                for (int i = 0; i < 8; i++)
                {
                    yield return ++inspected;
                    float radians = i * Mathf.PI / 4f;
                    Vector3 tangent = bearing * new Vector3(Mathf.Sin(radians), 0, Mathf.Cos(radians));
                    Vector3 position = planet.aux.Snap(origin + radius * tangent, true);
                    if(avoid.HasValue && (position-avoid.Value).sqrMagnitude<9) continue;
                    Quaternion rotation = Maths.SphericalRotation(position, 0);
                    if (!LaunchFeed.GroundFits(planet, item.prefabDesc, position, rotation))
                        continue;
                    ground++;
                    var preview=new BuildPreview { item=item,desc=item.prefabDesc,lpos=position,lpos2=position,
                        lrot=rotation,lrot2=rotation,condition=EBuildCondition.Ok,parameters=new int[0] };
                    Vector3 stand;
                    float walked;
                    if (!walkMap.TryApproach(position, 7f, out stand, out walked, point => (point - position).sqrMagnitude <= reach * reach))
                    { isolated.Add(preview); continue; }
                    reachable++;
                    Plan full = Evaluate(position, item.prefabDesc, 1);
                    full.Walking = walked;
                    if (full.Shots > 0)
                        sites.Add(Tuple.Create(preview, stand, full));
                }
            }

            if(sites.Count==0)
            {
                foreach(var preview in isolated.OrderBy(p=>(p.lpos-origin).sqrMagnitude))
                {
                    Plan full=Evaluate(preview.lpos,preview.desc,1);
                    if(full.Shots==0) continue;
                    var path=WorkRoute(preview,walkMap,reach);
                    if(path==null) continue;
                    reachable++;
                    full.AccessPath=path;
                    full.Walking=path.FlightSeconds>0 ? (float)path.FlightSeconds*player.mecha.walkSpeed : path.Length;
                    sites.Add(Tuple.Create(preview,path.Points[path.Points.Length-1],full));
                }
            }
            int valid=sites.Count, lineOfSight=0, paths=0;
            var ranked=sites.OrderByDescending(option=>option.Item3.Shots).ThenBy(option=>option.Item3.Walking);
            int budget=0;
            foreach(var option in ranked)
            {
                if(!Complement && selected!=null && (budget>=16 || option.Item3.Shots<selected.Shots)) break;
                if(++budget>16 && !AutomationActor.IsCompanion) break;
                foreach(int step in RatePad(option,reach)) yield return step;
            }
            if(selected!=null && !Complement) yield break;
            if(AutomationActor.IsCompanion)
            {
                // Use the same near-to-far grid as the import-station survey.
                int samples=Math.Max(256,(int)(4*Math.PI*planet.realRadius*planet.realRadius/225));
                var seen=new HashSet<Vector3>();
                for(int n=0;n<samples;n++)
                {
                    yield return 0;
                    var position=planet.aux.Snap(SurfaceGround.DistantPad(bearing,planet.realRadius,n,samples),true);
                    if((position-origin).sqrMagnitude<=72*72 || !seen.Add(position) ||
                        avoid.HasValue && (position-avoid.Value).sqrMagnitude<9) continue;
                    inspected++;
                    var rotation=Maths.SphericalRotation(position,0);
                    if(!LaunchFeed.GroundFits(planet,item.prefabDesc,position,rotation)) continue;
                    ground++;
                    var full=Evaluate(position,item.prefabDesc,1);
                    if(full.Shots<=0) continue;
                    lineOfSight++;
                    var preview=new BuildPreview { item=item,desc=item.prefabDesc,lpos=position,lpos2=position,
                        lrot=rotation,lrot2=rotation,condition=EBuildCondition.Ok,parameters=new int[0] };
                    var path=CompanionTransit.On(planet)
                        ? CompanionTransit.Approach(planet,origin,position,StationPlacement.ApproachDistance(item.prefabDesc),reach)
                        : SurfaceGround.FlightPath(player,position,reach,
                            point=>ConstructionWorksite.CanBuild(point,new[]{preview},reach));
                    if(path==null || path.Points.Length==0) continue;
                    paths++;
                    var stand=path.Points[path.Points.Length-1];
                    if(!ConstructionWorksite.CanBuild(stand,new[]{preview},reach)) continue;
                    reachable++; valid++;
                    full.AccessPath=path;
                    full.Walking=path.FlightSeconds>0 ? (float)path.FlightSeconds*player.mecha.walkSpeed : path.Length;
                    foreach(int step in RatePad(Tuple.Create(preview,stand,full),reach)) yield return step;
                    if(selected!=null && !Complement) yield break;
                }
            }
            if (selected!=null) yield break;
            throw new ProductionSiteUnavailable(item.name+" 후보 "+inspected+"곳 중 지상 "+ground+", 접근 "+reachable+
                ", 발사 가능 "+valid+", 전력 확보 0곳 · 외곽 발사 시야 "+lineOfSight+" 경로 "+paths);
        }

        private IEnumerable<int> RatePad(Tuple<BuildPreview,Vector3,Plan> site,float reach)
        {
            BuildPreview launcher = site.Item1;
            BuildPreview[] uses = { launcher };
            foreach (double ratio in new[] { 1, 0.5, 0.25, UsablePower })
            {
                yield return 0;
                Plan rated = ratio == 1 ? site.Item3 : Evaluate(launcher.lpos, launcher.desc, ratio);
                if (rated.Shots == 0 || (!Complement && selected != null && rated.Shots < selected.Shots))
                    continue;
                int cost;
                long energy;
                BuildPreview[] infrastructure = power.Plan(uses, launcher.lpos, site.Item2, reach, out energy, out cost,
                    ratio, ratio < 1);
                if (infrastructure == null)
                    continue;
                rated.Layout = infrastructure.Concat(uses).ToArray();
                if (!LandingGround.Fits(planet.factory,rated.Layout)) continue;
                rated.Approach = site.Item2;
                rated.Walking = site.Item3.Walking;
                rated.AccessPath=site.Item3.AccessPath;
                if (Complement)
                {
                    double minutes=rated.Walking/Math.Max(1,60*player.mecha.walkSpeed)+
                        ConstructionWorksite.BatchSeconds(player,rated.Layout)/60;
                    rated.Finish=minutes+WindowTicks/(3600.0*rated.Shots);
                    if (selected==null || rated.Finish<selected.Finish || rated.Finish==selected.Finish &&
                        (rated.GapShots>selected.GapShots || rated.GapShots==selected.GapShots && rated.Shots>selected.Shots))
                        selected=rated;
                    continue;
                }
                if (selected == null || rated.Shots > selected.Shots || rated.Layout.Length < selected.Layout.Length ||
                    rated.Layout.Length == selected.Layout.Length && rated.Walking < selected.Walking)
                    selected = rated;
                break;
            }
        }
        private SurfaceWalkMap.Path WorkRoute(BuildPreview part, SurfaceWalkMap map,float reach)
        {
            var uses=new[]{part};
            // Stand anywhere the game can actually submit the build, outside the
            // proposed collider. Seven metres is only the preferred loading distance.
            Func<Vector3,bool> accepts=p=>ConstructionWorksite.CanBuild(p,uses,reach);
            Vector3 actualGround;
            if(accepts(player.position) && SurfaceGround.TryStand(planet,player.position,out actualGround))
                return new SurfaceWalkMap.Path { Points=new[]{actualGround} };
            var path=map.FindWorkArea(part.lpos,reach,accepts);
            if(path!=null) return path;
            Vector3 origin;
            SurfaceWalkMap.Path escape;
            if(SurfaceGround.TryWorkOrigin(planet,player.position,part.lpos,out origin,out escape) && escape!=null)
            {
                if(accepts(origin)) return escape;
                path=SurfaceGround.Map(planet,origin).FindWorkArea(part.lpos,reach,accepts);
                if(path!=null) return new SurfaceWalkMap.Path { Points=escape.Points.Concat(path.Points).ToArray(),
                    Length=escape.Length+path.Length,ExitingOverlap=true };
            }
            var retrace=SurfaceWalk.RetraceApproach(player,part.lpos,reach);
            if(retrace!=null && accepts(retrace.Points[retrace.Points.Length-1])) return retrace;
            return SurfaceGround.FlightPath(player,part.lpos,reach,accepts);
        }

        internal static bool TryApproach(PlanetData planet, Vector3 from, Vector3 facility, out Vector3 stand)
        {
            float walked;
            return SurfaceGround.TryApproach(planet, from, facility, 7f, out stand, out walked);
        }

        internal bool FiresBefore(Plan row,PrefabDesc desc,double minutes)
        {
            if (!(minutes>0)) return false;
            if (!desc.isEjector)
                return LaunchSimulation.Simulate(new[]{true},(int)Math.Min(3600*minutes,WindowTicks),
                    desc.siloChargeFrame,desc.siloColdFrame,row.Power)>0;
            // Ignore any visibility before construction finishes. Only full
            // remaining observation samples are eligible for the first shot.
            int offset=(int)Math.Ceiling(row.SetupMinutes*30);
            int end=Math.Min(WindowTicks/120,(int)Math.Floor((row.SetupMinutes+minutes)*30));
            for (int i=0;i<row.Launchers.Length;i++)
                if (window.Fires(row.Launchers[i].lpos,desc,row.Power,row.Orbits[i],offset,end)) return true;
            return false;
        }

        internal int WindowTicks { get { return window.WindowTicks; } }

        internal Plan Evaluate(Vector3 position, PrefabDesc desc, double ratio)
        {
            return EvaluateAgainst(position,desc,ratio,Coverage);
        }
        internal Plan EvaluateAgainst(Vector3 position,PrefabDesc desc,double ratio,int[] coverage)
        {
            var result=window.Evaluate(position,desc,ratio,coverage,0);
            return new Plan { Power=ratio, Shots=result.Shots, Orbit=result.Orbit,
                GapShots=result.GapShots, ShotsBySample=result.ShotsBySample };
        }
    }
}
