using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace DspLayoutPlanner
{
    internal static class FactorySiteMap
    {
        internal struct Anchor
        {
            internal int Item, ProducerRecipe;
            internal Vector3 Position;
        }

        private static readonly int[] none=new int[0];
        // Necessary condition for a single-stand conveyor run. The sorter,
        // machine and storage offsets get the same allowance as FindBoxFeed.
        // Keep distant routes and extractors out of this local bound.
        internal static int[] OutsideReach(int[] required,Anchor[] ports,Vector3 stand,float reach)
        {
            float limit=(reach+6.001f)*(reach+6.001f);
            List<int> missing=null;
            foreach(int input in required)
            {
                bool present=false;
                foreach(var feed in ports)
                    if(feed.Item==input && (feed.Position-stand).sqrMagnitude<=limit) { present=true; break; }
                if(present) continue;
                if(missing==null) missing=new List<int>();
                missing.Add(input);
            }
            return missing==null?none:missing.ToArray();
        }

        internal sealed class Candidate
        {
            internal Vector3 Position;
            internal bool Fallback;
            internal bool OuterSurvey;
            internal bool GlobalSurvey;
            internal bool LearnedJunction;
            internal int NearbyInputs;
            internal float FeedDistance, Walk;
        }

        internal sealed class FeedAccess
        {
            private readonly int[] required;
            private readonly Anchor[] ports;
            private readonly float reach;
            internal int[] NearestMiss;
            internal FeedAccess(int[] required,Anchor[] ports,float reach)
            {
                this.required=required;
                this.ports=ports;
                this.reach=reach;
            }
            internal bool Allows(Vector3 stand)
            {
                var missing=OutsideReach(required,ports,stand,reach);
                if(missing.Length==0) return true;
                if(NearestMiss==null || missing.Length<NearestMiss.Length) NearestMiss=missing;
                return false;
            }
        }

        // The coarse search can straddle an entire usable strip of land. Only
        // refine near misses, before going on to distant / global candidates.
        // These scores order trials. They never authorize a building.
        internal sealed class LocalSurvey
        {
            private sealed class Miss
            {
                internal Candidate Site;
                internal Vector3 Offset;
                internal int Stage;
            }

            private readonly List<Miss> misses = new List<Miss>();
            private readonly Func<bool> needed;
            private readonly Func<Vector3,bool> open;
            private int widthNeeded, heightNeeded;

            internal void Footprint(int width,int height)
            {
                if(width<=0 || height<=0) return;
                // A failed trial may have several legal shapes. Price the
                // smallest footprint and leave orientation to SiteTrials.
                if(widthNeeded>0 && widthNeeded*heightNeeded<=width*height) return;
                widthNeeded=width;
                heightNeeded=height;
            }

            // A rectangle is a search hint, never clearance to construct.
            // A real belt, machine, output box, power and access path must all
            // still pass the ordinary game geometry and commissioning tests.
            private IEnumerable<Vector3> OpenStrips(PlanetData planet,Vector3 origin,Vector3 east,
                Vector3 north,Func<Vector3,bool> clear)
            {
                const int radius=15, side=2*radius+1;
                if(widthNeeded<=0 || widthNeeded>side || heightNeeded>side) yield break;
                var plots=new FreePlots(side,side);
                Func<int,int,Vector3> point=(x,y)=>planet.aux.Snap(origin+east*(x-radius)+north*(y-radius),true);
                if (RouteOptions.Counting) ++RouteOptions.Patches;
                IEnumerable<FreePlots.Rect> strips;
                if (RouteOptions.Active && RouteOptions.Skyline)
                {
                    var masks=new uint[side];
                    for (int y=0;y<side;y++)
                        for (int x=0;x<side;x++)
                            if (clear(point(x,y))) masks[y]|=1u<<x;
                    FreePlots.Rect rectangle;
                    if (PhaseCPolicy.Uniform(masks,side,out rectangle))
                    {
                        if (RouteOptions.Counting) ++RouteOptions.Uniform;
                        strips=new[]{rectangle};
                    }
                    else
                    {
                        for (int y=0;y<side;y++) plots.ScanRow(y,side,x=>(masks[y]&(1u<<x))!=0);
                        strips=plots.Fits(widthNeeded,heightNeeded);
                    }
                }
                else
                {
                    for(int y=0;y<side;y++) plots.ScanRow(y,side,x=>clear(point(x,y)));
                    strips=plots.Fits(widthNeeded,heightNeeded);
                }
                var options=new List<Tuple<Vector3,int,int>>();
                foreach(var strip in strips)
                {
                    int cx=strip.x+strip.width/2, cy=strip.y+strip.height/2;
                    int room=strip.width*strip.height-widthNeeded*heightNeeded;
                    foreach(bool rotate in new[]{false,true})
                    {
                        int w=rotate ? heightNeeded : widthNeeded;
                        int h=rotate ? widthNeeded : heightNeeded;
                        if(strip.width<w || strip.height<h) continue;
                        // Keep space at the ends for connection to inputs and
                        // storage. Include the nearest legal centre on large plots.
                        int x=Math.Max(strip.x+w/2,Math.Min(radius,strip.x+strip.width-(w+1)/2));
                        int y=Math.Max(strip.y+h/2,Math.Min(radius,strip.y+strip.height-(h+1)/2));
                        int padding=Math.Min(strip.width-w,strip.height-h);
                        options.Add(Tuple.Create(point(cx,cy),Math.Min(4,padding),room));
                        if(x!=cx || y!=cy) options.Add(Tuple.Create(point(x,y),0,room));
                    }
                }
                foreach(var choice in options.Where(p=>(p.Item1-origin).sqrMagnitude>0.25f)
                    .OrderByDescending(p=>p.Item2).ThenBy(p=>(p.Item1-origin).sqrMagnitude)
                    .ThenBy(p=>p.Item3).Select(p=>p.Item1).Distinct().Take(2)) yield return choice;
            }

            internal LocalSurvey(Func<bool> needed, Func<Vector3,bool> open)
            {
                this.needed=needed;
                this.open=open;
            }

            internal void Remember(Candidate site, Vector3 blocked, int stage)
            {
                if (site.Fallback || !needed()) return;
                var last=misses.Count==0 ? null : misses[misses.Count-1];
                if (last==null || last.Site!=site)
                {
                    last=new Miss {Site=site};
                    misses.Add(last);
                }
                if (stage<=last.Stage) return;
                last.Stage=stage;
                last.Offset=blocked-site.Position;
            }

            // A summed area table scores the surrounding 5x5 and 3x3 cells
            // with one terrain probe per grid cell. The obstructed part can
            // be several tiles from the centre of a long production line.
            internal IEnumerable<Vector3> Alternatives(PlanetData planet)
            {
                const int range=4, radius=range+2, width=2*radius+1;
                var tried=new List<Vector3>();
                var cache=new Dictionary<Vector3,bool>();
                Func<Vector3,bool> clear=p=>{
                    bool value;
                    if (!cache.TryGetValue(p,out value)) cache.Add(p,value=open(p));
                    return value;
                };
                float grid=planet.realRadius*BlueprintUtils.GetLatitudeRadPerGrid(planet.aux.activeGrid.segment);
                foreach (var miss in misses.OrderByDescending(m=>m.Stage).ThenByDescending(m=>m.Site.NearbyInputs)
                    .ThenBy(m=>m.Site.FeedDistance).ThenBy(m=>m.Site.Walk))
                {
                    if (!needed() || tried.Count>=8) yield break;
                    var origin=miss.Site.Position;
                    if (tried.Any(p=>(p-origin).sqrMagnitude<25f)) continue;
                    tried.Add(origin);
                    var rot=Maths.SphericalRotation(origin,0);
                    var east=rot.Right()*grid;
                    var north=rot.Forward()*grid;
                    if(widthNeeded>0 && tried.Count<=4)
                    {
                        foreach(var pose in OpenStrips(planet,origin,east,north,clear))
                        {
                            if(!needed()) yield break;
                            yield return pose;
                        }
                        // The rectangle covers the machines. The caller still has
                        // to connect its ports, power and a reachable work site.
                        if(!needed()) yield break;
                    }
                    var points=new Vector3[width,width];
                    var sum=new int[width+1,width+1];
                    for(int x=0;x<width;x++)
                    for(int y=0;y<width;y++)
                    {
                        var p=planet.aux.Snap(origin+east*(x-radius)+north*(y-radius),true);
                        points[x,y]=p;
                        sum[x+1,y+1]=sum[x,y+1]+sum[x+1,y]-sum[x,y]+(clear(p) ? 1 : 0);
                    }
                    var ranked=new List<KeyValuePair<Vector3,int>>();
                    for(int x=2;x<width-2;x++)
                    for(int y=2;y<width-2;y++)
                    {
                        var p=points[x,y];
                        if (!clear(p) || (p-origin).sqrMagnitude<0.25f) continue;
                        int wide=sum[x+3,y+3]-sum[x-2,y+3]-sum[x+3,y-2]+sum[x-2,y-2];
                        int core=sum[x+2,y+2]-sum[x-1,y+2]-sum[x+2,y-1]+sum[x-1,y-1];
                        int bonus=clear(planet.aux.Snap(p+miss.Offset,true)) ? 12 : 0;
                        ranked.Add(new KeyValuePair<Vector3,int>(p,wide+core*2+bonus));
                    }
                    Vector3 first=Vector3.zero;
                    foreach(var pair in ranked.OrderByDescending(k=>k.Value).ThenBy(k=>(k.Key-origin).sqrMagnitude))
                    {
                        if(!needed()) yield break;
                        if((first-pair.Key).sqrMagnitude<9f) continue;
                        yield return pair.Key;
                        if(first.sqrMagnitude>0) break;
                        first=pair.Key;
                    }
                }
            }
        }

        internal static IEnumerable<Candidate> Candidates(PlanetData planet, Vector3 origin, float reach, Anchor[] sources,
            int[] inletItems = null, LocalSurvey local = null, Func<Anchor,Anchor,double> junction = null)
        {
            return WithPreferredCenters(planet,origin,reach,sources,inletItems,local,junction,null);
        }

        internal static IEnumerable<Candidate> WithPreferredCenters(PlanetData planet, Vector3 origin, float reach,
            Anchor[] sources, int[] inletItems, LocalSurvey local, Func<Anchor,Anchor,double> junction,
            IEnumerable<Vector3> preferredCenters)
        {
            float radius = planet.realRadius;
            var groups = sources.ToLookup(source => source.Item);
            var seen = new HashSet<Vector3>();
            Func<Vector3, Candidate> measure = point =>
            {
                Vector3 center = planet.aux.Snap(point, true);
                if (!seen.Add(center)) return null;
                var site = new Candidate { Position = center, Walk = SurfaceWalkMap.ArcLength(radius, origin, center) };
                foreach (var group in groups)
                {
                    float nearest = group.Min(source => Vector3.Distance(source.Position, center));
                    if (nearest <= reach) site.NearbyInputs++;
                    site.FeedDistance += nearest;
                }
                return site;
            };
            if (preferredCenters != null)
                foreach (var point in preferredCenters)
                {
                    var preferred = measure(point);
                    if (preferred != null) yield return preferred;
                }
            var primary = new List<Candidate>();
            foreach (float distance in new[] { 10f, 18f, 27f, 38f, 50f, 65f })
                foreach (Vector3 point in Ring(origin, distance, 8))
                {
                    var site = measure(point);
                    if (site != null) primary.Add(site);
                }

            // A site next to an actual input can save an entire mine or a recurring delivery.
            // Keep the other input-side alternatives for the exhaustive fallback below.
            var inputSites = new List<Candidate>();
            var junctionsToTry = new List<Vector3>();
            foreach (var source in sources)
                foreach (float distance in new[] { 10f, Math.Min(26f, reach * 0.45f) })
                    foreach (Vector3 point in Ring(source.Position, distance, 4))
                    {
                        var site = measure(point);
                        if (site != null) inputSites.Add(site);
                    }
            // A two-input assembler can fit between separate depots even when a site alongside
            // either depot leaves the other inlet outside construction range.
            for (int i = 0; i < sources.Length; i++)
                for (int j = i + 1; j < sources.Length; j++)
                {
                    if (sources[i].Item == sources[j].Item) continue;
                    Vector3 left = sources[i].Position, right = sources[j].Position;
                    float gap = Vector3.Distance(left, right);
                    if (gap < 12f || gap > 2 * reach) continue;
                    Vector3 middle = (left + right).normalized * radius;
                    if (junction != null && sources[i].ProducerRecipe > 0 && sources[j].ProducerRecipe > 0)
                    {
                        double t = junction(sources[i],sources[j]);
                        if (t >= 0 && t <= 1)
                            junctionsToTry.Add((left + (right - left) * (float)t).normalized * radius);
                    }
                    Vector3 side = Vector3.Cross(middle.normalized, (right - left).normalized);
                    foreach (float offset in new[] { 0f, 6f, -6f })
                    {
                        var site = measure(middle + side * offset);
                        if (site != null) inputSites.Add(site);
                    }
                }
            var ranked = Rank(inputSites).ToArray();
            primary.AddRange(ranked.Take(24));
            foreach (var site in Rank(primary)) yield return site;
            if (local!=null)
                foreach (var point in local.Alternatives(planet))
                {
                    var site=measure(point);
                    if (site==null) continue;
                    site.Fallback=true;
                    yield return site;
                }
            foreach (var site in ranked.Skip(24))
            {
                site.Fallback = true;
                yield return site;
            }

            // Survey the space inside a group of supplying depots. A global grid sample
            // can land on a building while a complete junction fits a few tiles away.
            if (inletItems != null && inletItems.Length > 1 && inletItems.All(groups.Contains))
            {
                var junctions = new HashSet<Vector3>();
                var close = new List<Candidate>();
                foreach (var anchor in sources.Where(a => inletItems.Contains(a.Item)))
                {
                    var depots = inletItems.Select(item => groups[item].OrderBy(a => (a.Position - anchor.Position).sqrMagnitude).First().Position).ToArray();
                    Vector3 center = planet.aux.Snap(depots.Aggregate(Vector3.zero, (sum, p) => sum + p).normalized * radius, true);
                    if (!junctions.Add(center) || depots.Any(p => (p - center).sqrMagnitude > reach * reach)) continue;
                    foreach (var offset in new[] { 0f, 4f, 8f, 13f })
                        foreach (var point in Ring(center, offset, offset == 0 ? 1 : 8))
                        {
                            var site = measure(point);
                            if (site != null) close.Add(site);
                        }
                }
                foreach (var site in Rank(close))
                {
                    site.Fallback = true;
                    yield return site;
                }
            }

            // When a direct connection still hasn't fitted, try the observed
            // split of the two belt lengths. Retain the original sites above
            // and let the normal reach, route, power and cost checks decide.
            if (junctionsToTry.Count > 0)
            {
                var extra = new List<Candidate>();
                foreach (var center in junctionsToTry.Distinct().OrderBy(p => (p-origin).sqrMagnitude).Take(2))
                    foreach (float offset in new[] { 0f, 5f, 10f })
                        foreach (var point in Ring(center, offset, offset == 0 ? 1 : 8))
                        {
                            var site = measure(point);
                            if (site != null) extra.Add(site);
                        }
                foreach (var site in Rank(extra))
                {
                    site.Fallback = true;
                    site.LearnedJunction = true;
                    yield return site;
                }
            }

            // Equal spacings along the meridian and each parallel cover distant empty land and coasts.
            float spacing = Mathf.Clamp(reach * 0.45f, 18, 32);
            float nearbyDistance = 2 * reach + 4f;
            int bands = Mathf.CeilToInt(Mathf.PI * radius / spacing);
            var global = new List<Candidate>();
            for (int band = 0; band < bands; band++)
            {
                double latitude = Math.PI * ((band + 0.5) / bands - 0.5);
                double parallel = Math.Cos(latitude);
                int columns = Math.Max(1, (int)Math.Ceiling(2 * Math.PI * radius * parallel / spacing));
                for (int column = 0; column < columns; column++)
                {
                    double longitude = 2 * Math.PI * (column + (band % 2) * 0.5) / columns;
                    var point = new Vector3((float)(parallel * Math.Cos(longitude)), (float)Math.Sin(latitude),
                        (float)(parallel * Math.Sin(longitude))) * radius;
                    var site = measure(point);
                    if (site == null) continue;
                    site.Fallback = true;
                    site.GlobalSurvey = true;
                    site.OuterSurvey = inletItems != null && sources.Length > 0 && site.NearbyInputs == 0 &&
                        sources.All(source => (source.Position - site.Position).sqrMagnitude > nearbyDistance * nearbyDistance);
                    global.Add(site);
                }
            }
            foreach (var site in Rank(global).OrderBy(site => site.OuterSurvey)) yield return site;
        }

        // The six input stores of a white matrix lab can fit between ordinary
        // survey points. Only use this denser pass if the main survey failed.
        internal static IEnumerable<Candidate> Infill(PlanetData planet, Vector3 origin)
        {
            var seen = new HashSet<Vector3>();
            foreach (float distance in new[] { 15f, 23f, 32f, 44f, 56f, 72f })
                foreach (var point in Ring(origin, distance, 24))
                {
                    var center = planet.aux.Snap(point, true);
                    if (seen.Add(center)) yield return new Candidate { Position = center, Fallback = true,
                        GlobalSurvey = true, Walk = SurfaceWalkMap.ArcLength(planet.realRadius, origin, center) };
                }
        }

        internal static IEnumerable<Tuple<Candidate, int>> WithFeedRoutes(IEnumerable<Candidate> sites,
            List<Tuple<Candidate, int, int>> missingFeeds, bool localStock)
        {
            return ExtendedFeedRoutes(sites,missingFeeds,localStock,12);
        }

        internal static IEnumerable<Tuple<Candidate, int>> ExtendedFeedRoutes(IEnumerable<Candidate> sites,
            List<Tuple<Candidate, int, int>> missingFeeds, bool localStock,int lastPass)
        {
            // Infill and the main search can snap to the same tile. Preserve
            // each extended orientation independently of the local attempt.
            var local = new HashSet<Vector3>();
            var tried = new HashSet<Tuple<Vector3, int>>();
            Func<int,IEnumerable<Tuple<Candidate, int>>> pending = count => missingFeeds.OrderBy(o => o.Item3)
                .ThenBy(o => o.Item1.FeedDistance).ThenBy(o => o.Item1.Walk)
                .Where(o => tried.Add(Tuple.Create(o.Item1.Position, o.Item2)))
                .Take(count).Select(o => Tuple.Create(o.Item1, o.Item2));
            bool reachedGlobalSurvey = false, reachedOuterSurvey = false;
            foreach (var site in sites)
            {
                // The consumer records an orientation here only after its actual short belts failed.
                // Prefer an extended link to a nearby supply before expanding
                // the survey across the planet. Keep both later retries.
                if (site.GlobalSurvey && !reachedGlobalSurvey)
                {
                    reachedGlobalSurvey = true;
                    foreach (var route in pending(12)) yield return route;
                    // Reserve inventory can wait for a better source. A mandatory
                    // order has a different conflict key and keeps the full survey.
                    if (localStock) yield break;
                }
                // Try extending those belts before surveying the far side of the planet.
                if (site.OuterSurvey && !reachedOuterSurvey)
                {
                    reachedOuterSurvey = true;
                    foreach (var route in pending(12)) yield return route;
                }
                if (local.Add(site.Position)) yield return Tuple.Create(site, -1);
            }
            foreach (var route in pending(lastPass)) yield return route;
        }

        private static IOrderedEnumerable<Candidate> Rank(IEnumerable<Candidate> sites)
        {
            return sites.OrderByDescending(site => site.NearbyInputs).ThenBy(site => site.FeedDistance).ThenBy(site => site.Walk);
        }

        internal static bool SwitchInlet(int connected,int beyondReach)
        {
            return connected==0 && beyondReach>0;
        }

        internal static IEnumerable<Vector3> AlternateCenters(float radius,float reach,Anchor[] ports,int[] failed)
        {
            // Rank pairs by the number of distinct materials within reach,
            // so a third reagent can break a tie between two oil depots.
            var required=ports.Select(p=>p.Item).Distinct().ToArray();
            var centers=from a in ports where failed.Contains(a.Item)
                from b in ports where b.Item!=a.Item && (a.Position-b.Position).sqrMagnitude<=4*reach*reach
                let center=(a.Position+b.Position).normalized*radius
                orderby OutsideReach(required,ports,center,reach).Length,(a.Position-b.Position).sqrMagnitude
                select center;
            return centers.Distinct().Take(4);
        }

        // Interleave one pass around alternate live inlet pairs as soon
        // as the walk survey reports a reach miss. Normal deduplication,
        // approach, routing, clearance and grid checks still apply.
        internal static IEnumerable<Candidate> AlternateInlets(IEnumerable<Candidate> original,
            PlanetData planet,Vector3 origin,float reach,Anchor[] ports,Func<int[]> missing)
        {
            bool retried=false;
            foreach (var site in original)
            {
                yield return site;
                if (retried) continue;
                var failed=missing();
                if (failed==null || failed.Length==0) continue;
                retried=true;
                foreach(var center in AlternateCenters(planet.realRadius,reach,ports,failed))
                    foreach(var point in Ring(center,8f,6))
                    {
                        var at=planet.aux.Snap(point,true);
                        yield return new Candidate { Position=at,Walk=SurfaceWalkMap.ArcLength(planet.realRadius,origin,at),
                            FeedDistance=ports.GroupBy(p=>p.Item).Sum(g=>g.Min(p=>(p.Position-at).magnitude)) };
                    }
            }
        }

        internal static IEnumerable<Vector3> Ring(Vector3 center, float distance, int count)
        {
            Vector3 normal = center.normalized;
            Vector3 east = Vector3.Cross(Vector3.up, normal).normalized;
            if (east.sqrMagnitude < 0.1f) east = Vector3.Cross(Vector3.forward, normal).normalized;
            Vector3 north = Vector3.Cross(normal, east).normalized;
            for (int i = 0; i < count; i++)
            {
                float angle = 2 * Mathf.PI * i / count;
                yield return center + distance * (east * Mathf.Cos(angle) + north * Mathf.Sin(angle));
            }
        }
    }
}
