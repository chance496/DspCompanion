using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using UnityEngine;

namespace DspLayoutPlanner
{
    // Keep a failed subproblem with the factory, across goals and planners.
    // Inspired by Graphplan's memoized failures and Kubernetes QueueingHint.
    // Recheck a repeated refusal progressively less often on unchanged ground.
    internal sealed class SiteConflict
    {
        private sealed class History
        {
            internal readonly Dictionary<string,List<SiteConflict>> Failed=new Dictionary<string,List<SiteConflict>>();
            internal readonly Queue<string> Order=new Queue<string>();
            internal long Tick;
            internal int Revision;
            internal SurfaceOutlet[] Stock;
        }
        private static readonly ConditionalWeakTable<PlanetFactory,History> history=
            new ConditionalWeakTable<PlanetFactory,History>();

        private readonly string key;
        private int wait;
        private long retry;
        private readonly int terrain,openings,veins,deposits;
        private readonly int[] inputs;
        private readonly int revision, entities, ghosts, generators, poles;
        private readonly Vector3 stand;
        private readonly int tools;
        private readonly float reach;
        private string upstream;
        internal readonly int MissingSource;
        private bool power, local;
        private long[] blockedGeneration;
        private ProductionSiteUnavailable reason;
        internal Vector3[] Coverage;
        internal sealed class Evidence
        {
            internal readonly SiteFailure Diagnostic;
            // Index only the quoted neighborhood. Avoid comparing every factory object
            // to every plug of a dispersed survey on each readmission check.
            private readonly Dictionary<Vector3,List<Vector3>> cells=new Dictionary<Vector3,List<Vector3>>();
            private static Vector3 Cell(Vector3 p)
            {
                return new Vector3((float)Math.Floor(p.x/12),(float)Math.Floor(p.y/12),(float)Math.Floor(p.z/12));
            }
            private bool Near(Vector3 pos)
            {
                List<Vector3> points;
                if (!cells.TryGetValue(Cell(pos),out points)) return false;
                foreach (var p in points) if ((pos-p).sqrMagnitude<144) return true;
                return false;
            }
            private readonly ulong baseline;
            private readonly int[] ids;
            private readonly List<int> grids=new List<int>();
            private readonly List<int> arms=new List<int>();
            private ulong previous,observed;
            private int nodes=-1,removed=-1;
            private long next;
            internal Evidence(PlanetFactory f, SiteFailure diagnostic, Vector3[] coverage)
            {
                Diagnostic=diagnostic;
                var actor=AutomationActor.Current;
                var points=coverage!=null && coverage.Length!=0 ? coverage.Distinct().ToArray() :
                    actor!=null ? new[]{actor.position} : new Vector3[0];
                foreach (var point in points)
                {
                    var center=Cell(point);
                    for (int x=-1; x<=1; ++x)
                    for (int y=-1; y<=1; ++y)
                    for (int z=-1; z<=1; ++z)
                    {
                        var cell=center+new Vector3(x,y,z);
                        List<Vector3> local;
                        if (!cells.TryGetValue(cell,out local)) cells[cell]=local=new List<Vector3>();
                        local.Add(point);
                    }
                }
                var missing=Diagnostic.Missing;
                ids=missing;
                if(Diagnostic.Product>0 && Array.IndexOf(missing,Diagnostic.Product)<0)
                {
                    ids=new int[missing.Length+1];
                    missing.CopyTo(ids,0);
                    ids[missing.Length]=Diagnostic.Product;
                }
                baseline=observed=Read(f);
            }
            internal bool Changed(PlanetFactory f)
            {
                long tick=GameMain.gameTick;
                if (tick<next && tick>=next-120) return false;
                next=tick+120;
                ulong signals=PowerSignals(f,Signals(f));
                if(signals!=previous) observed=Read(f);
                return observed!=baseline;
            }

            private static void Mix(ref ulong hash,long value)
            {
                unchecked { hash=(hash^(ulong)value)*1099511628211UL; }
            }

            private ulong Signals(PlanetFactory f)
            {
                ulong hash=14695981039346656037UL;
                Mix(ref hash,Tools());
                Mix(ref hash,GroundNews.Removals(f));
                Mix(ref hash,GroundNews.Terrain(f));
                Mix(ref hash,f.veinCount); Mix(ref hash,f.veinCursor);
                var actor=AutomationActor.Current;
                if(actor!=null)
                {
                    if(actor.mecha!=null) Mix(ref hash,actor.mecha.buildArea.GetHashCode());
                    if(Diagnostic.Reason==PhaseADecisions.Failure.NoAccess)
                    {
                        var p=actor.position;
                        Mix(ref hash,Mathf.RoundToInt(p.x*10));
                        Mix(ref hash,Mathf.RoundToInt(p.y*10));
                        Mix(ref hash,Mathf.RoundToInt(p.z*10));
                    }
                }
                var ps=f.powerSystem;
                var sys=f.factorySystem;
                // Stock surveys also walk the belt and component pools. Keep the
                // available local evidence while those systems are being loaded.
                bool survey=f.entityPool!=null && f.entityCursor<=f.entityPool.Length && sys!=null &&
                    sys.inserterPool!=null && f.cargoTraffic!=null && f.cargoTraffic.beltPool!=null &&
                    ps!=null && ps.netPool!=null && ps.nodePool!=null && GameMain.data!=null &&
                    GameMain.data.galacticTransport!=null && GameMain.history!=null;
                var boxes=survey ? MallStock.In(f) : null;
                var outlets=survey ? Sources(f) : null;
                foreach(int item in ids)
                {
                    Mix(ref hash,item);
                    if(actor!=null && actor.package!=null) Mix(ref hash,actor.package.GetItemCount(item));
                    if(!survey) continue;
                    foreach(var box in boxes)
                    {
                        if(box.Item!=item) continue;
                        Mix(ref hash,box.Entity); Mix(ref hash,box.Exports);
                        Mix(ref hash,box.PickupCount(f));
                        Mix(ref hash,RateBand(FactoryStock.BoxRate(f,box.Entity)));
                    }
                    foreach(var o in outlets)
                    {
                        if(o.ItemId!=item || !o.SelfFed) continue;
                        Mix(ref hash,o.EntityId); Mix(ref hash,RateBand(o.PerMinute));
                    }
                }
                if(sys!=null && sys.inserterPool!=null)
                    foreach(int id in arms)
                        if(id<sys.inserterPool.Length) Mix(ref hash,sys.inserterPool[id].filter);
                return hash;
            }

            private ulong Read(PlanetFactory f)
            {
                var ps=f.powerSystem;
                var sys=f.factorySystem;
                // Index nearby arms and power grids once. Ordinary additions
                // cannot clear an obstruction. Supply is sampled separately.
                int cursor=ps==null ? 0 : ps.nodeCursor;
                if(cursor!=nodes || removed!=GroundNews.Removals(f))
                {
                    nodes=cursor;
                    removed=GroundNews.Removals(f);
                    grids.Clear(); arms.Clear();
                    if(Diagnostic.Grid>0) grids.Add(Diagnostic.Grid);
                    int count=f.entityPool==null ? 0 : Math.Min(f.entityCursor,f.entityPool.Length);
                    for(int i=1;i<count;i++)
                    {
                        var e=f.entityPool[i];
                        if(e.id!=i || !Near(e.pos)) continue;
                        if(e.inserterId>0 && sys!=null) arms.Add(e.inserterId);
                        if(e.powerNodeId<=0 || Diagnostic.Grid!=0 || ps==null || ps.nodePool==null ||
                            e.powerNodeId>=ps.nodePool.Length) continue;
                        int grid=ps.nodePool[e.powerNodeId].networkId;
                        if(grid>0 && !grids.Contains(grid)) grids.Add(grid);
                    }
                    grids.Sort();
                }
                ulong hash=Signals(f);
                previous=PowerSignals(f,hash);
                if(ps!=null && ps.netPool!=null)
                    foreach(int id in grids)
                    {
                        if(id>=ps.netCursor || id>=ps.netPool.Length) continue;
                        var net=ps.netPool[id];
                        if(net==null || net.id!=id) continue;
                        Mix(ref hash,id);
                        if(net.consumers!=null && ps.consumerPool!=null) Mix(ref hash,SurfacePower.Design(f,net));
                        if(net.generators!=null && ps.genPool!=null && f.entityPool!=null) Mix(ref hash,SurfacePower.Firm(f,net));
                        if(net.nodes!=null)
                            foreach(var n in net.nodes) if(n!=null) Mix(ref hash,n.id);
                    }
                return hash;
            }

            private ulong PowerSignals(PlanetFactory f,ulong hash)
            {
                var ps=f.powerSystem;
                if(ps==null || ps.netPool==null) return hash;
                Mix(ref hash,ps.nodeCursor); Mix(ref hash,ps.genCursor);
                foreach(int id in grids)
                {
                    if(id>=ps.netCursor || id>=ps.netPool.Length) continue;
                    var net=ps.netPool[id];
                    if(net==null || net.id!=id) continue;
                    Mix(ref hash,net.energyCapacity);
                    if(net.consumers!=null) Mix(ref hash,net.consumers.Count);
                    if(net.nodes!=null) Mix(ref hash,net.nodes.Count);
                }
                return hash;
            }
        }


        // These unlocks change a layout's physical options. A new matrix colour
        // or the identity of the parent order does not.
        private static readonly int[] equipment={2001,2002,2003,2011,2012,2013,2014,2101,2102,2106,
            2201,2202,2203,2204,2205,2207,2301,2306,2307,2316,2107,5003,2211};
        private static int Tools()
        {
            if (GameMain.history==null) return 0;
            int mask=0;
            for(int i=0;i<equipment.Length;i++) if(GameMain.history.ItemUnlocked(equipment[i])) mask|=1<<i;
            return mask;
        }
        private readonly Dictionary<int,double> continuousDemand=new Dictionary<int,double>();

        private static int RateBand(double rate)
        {
            return rate>0 ? (int)Math.Round(Math.Log(rate)/Math.Log(1.07)) : int.MinValue;
        }

        private static SurfaceOutlet[] Sources(PlanetFactory f)
        {
            var saved=history.GetOrCreateValue(f);
            long now=GameMain.gameTick;
            if(saved.Stock==null || saved.Tick!=now || saved.Revision!=GroundNews.Revision(f))
            {
                saved.Stock=FactoryStock.In(f);
                saved.Tick=now;
                saved.Revision=GroundNews.Revision(f);
            }
            return saved.Stock;
        }

        private string Capacity(int item,double rate)
        {
            double requested;
            if(continuousDemand.TryGetValue(item,out requested) && requested>0 && rate>=requested) return "enough";
            return RateBand(rate).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        private string Options(PlanetFactory f,SurfaceOutlet[] known,int[] watched)
        {
            var result=new StringBuilder();
            foreach(var o in known.Where(o=>watched.Contains(o.ItemId) && o.SelfFed && o.PerMinute>0)
                .OrderBy(o=>o.EntityId))
                result.Append(o.EntityId).Append('/').Append(o.ItemId).Append('/').Append(Capacity(o.ItemId,o.PerMinute)).Append(',');
            result.Append('|');
            foreach(var b in MallStock.In(f).Where(b=>watched.Contains(b.Item)).OrderBy(b=>b.Entity))
                result.Append(b.Entity).Append('/').Append(b.Item).Append('/').Append(b.Exports).Append('/')
                    .Append(Capacity(b.Item,FactoryStock.BoxRate(f,b.Entity))).Append(',');
            return result.ToString();
        }

        internal SiteConflict(PlanetFactory f,RecipeProto recipe,int product,int machine,double rate,bool depot,
            int destination,bool nearOnly,FactorySiteMap.Anchor[] anchors,SurfaceSupply supply,long units,bool study,
            HashSet<int> packed)
        {
            inputs=recipe.Items.Distinct().Concat(new[]{product}).ToArray();
            revision=GroundNews.Removals(f);
            terrain=GroundNews.Terrain(f);
            openings=LegacyOpenings(f);
            veins=f.veinCursor; deposits=f.veinCount;
            entities=f.entityCount;
            ghosts=f.prebuildCount;
            generators=f.powerSystem.genCursor;
            poles=f.powerSystem.nodeCursor;
            stand=AutomationActor.Current.position;
            reach=AutomationActor.Current.mecha.buildArea;
            tools=Tools();
            local=nearOnly || units>0;
            var id=new StringBuilder();
            id.Append(recipe.ID).Append('/').Append(product).Append('/').Append(machine).Append('/')
                .Append(RateBand(rate))
                .Append('/').Append(depot).Append('/').Append(destination).Append('/').Append(nearOnly)
                .Append('/').Append(units).Append('/').Append(study);
            // Include locations (even for equal-id recycled buildings), slots and
            // deliverable rates. Preserve the choice of excluded siblings.
            foreach(var a in anchors.Distinct().OrderBy(a=>a.Item).ThenBy(a=>a.ProducerRecipe)
                .ThenBy(a=>a.Position.x).ThenBy(a=>a.Position.y).ThenBy(a=>a.Position.z))
                id.Append('|').Append(a.Item).Append('/').Append(a.ProducerRecipe).Append('@')
                    .Append(Mathf.RoundToInt(a.Position.x*50)).Append(',').Append(Mathf.RoundToInt(a.Position.y*50))
                    .Append(',').Append(Mathf.RoundToInt(a.Position.z*50));
            int yieldCount=recipe.ResultCounts[Array.IndexOf(recipe.Results,product)];
            // A continuously fed input cannot use a higher surplus at the same
            // socket. Keep finite shipments and new/moved sources distinguishable.
            if(units==0 && yieldCount>0)
                for(int i=0;i<recipe.Items.Length;i++)
                {
                    double demand;
                    continuousDemand.TryGetValue(recipe.Items[i],out demand);
                    continuousDemand[recipe.Items[i]]=demand+rate*recipe.ItemCounts[i]/yieldCount;
                }
            for(int i=0;i<recipe.Items.Length;i++)
            {
                int input=recipe.Items[i];
                long amount=units>0 ? ProductionSimulation.CoProductForOutput(units,yieldCount,recipe.ItemCounts[i]) : 0;
                double available=supply.OutletCapacity(input);
                id.Append(':').Append(input).Append('=').Append(Capacity(input,available));
                bool funded=amount>0 && supply.DescribeLot(input,amount,id);
                if(amount>0 && packed.Contains(input))
                    funded|=supply.DescribeShipment(input,amount,packed.Count,id);
                if(MissingSource==0 && !funded && available<=0 && !supply.HasOre(input) && !supply.FreeWell(input) &&
                    !supply.HasWater(input) && !supply.HasBeltSource(input)) MissingSource=input;
                foreach(var feed in supply.InstalledFeeds(input).OrderBy(s=>s.Entity))
                    id.Append('/').Append(feed.Entity).Append('@').Append(Capacity(input,feed.PerMinute));
            }
            key=id.ToString();
        }

        internal string Trace(PlanetFactory f)
        {
            return key.GetHashCode()+"/"+Options(f,FactoryStock.In(f),inputs).GetHashCode()+"/"+
                revision+"/"+(local ? "near" : "all")+"/"+tools;
        }

        // Older hosts only signal terrain through clearance. With the dedicated
        // hooks that broader counter would wake surveys on ordinary construction.
        private static int LegacyOpenings(PlanetFactory f)
        {
            return CampaignSave.GroundHooksInstalled ? 0 : ConstructionClearance.Reopened(f);
        }

        private bool Reopened(PlanetFactory f)
        {
            if(revision!=GroundNews.Removals(f) || terrain!=GroundNews.Terrain(f) || openings!=LegacyOpenings(f) ||
                veins!=f.veinCursor || deposits!=f.veinCount ||
                GroundNews.Revision(f)==0 && (entities>f.entityCount || ghosts>f.prebuildCount) ||
                reach<AutomationActor.Current.mecha.buildArea || tools!=Tools()) return true;
            if(local && (stand-AutomationActor.Current.position).sqrMagnitude>400f) return true;
            if(!power) return false;
            var system=f.powerSystem;
            if(generators!=system.genCursor || poles!=system.nodeCursor || system.netCursor!=blockedGeneration.Length)
                return true;
            // A player can restore a fuel line without changing the number of buildings.
            // Ignore sub-180 kW changes and losses. Reopening only grants another survey,
            // which must still prove a sustained fuel supply and a physical connection.
            for(int i=1;i<system.netCursor;i++)
            {
                var grid=system.netPool[i];
                if(grid!=null && grid.id==i && grid.energyCapacity-blockedGeneration[i]>=3000L) return true;
            }
            return false;
        }

        private long checkedAt=-1;
        private int checkedRevision;
        internal bool Due(PlanetFactory f)
        {
            long now=GameMain.gameTick;
            int news=GroundNews.Revision(f);
            if(now>=retry) return true;
            if(checkedRevision==news && checkedAt>=0 && now>=checkedAt && now-checkedAt<120 &&
                terrain==GroundNews.Terrain(f) && openings==LegacyOpenings(f) && veins==f.veinCursor && deposits==f.veinCount) return false;
            checkedAt=now; checkedRevision=news;
            return Changed(f,Sources(f));
        }

        internal bool Changed(PlanetFactory f,SurfaceOutlet[] known)
        {
            if(Reopened(f) || GameMain.gameTick>=retry) return true;
            string supplies=Options(f,known,inputs);
            return upstream!=supplies && Match(f,supplies)==null;
        }

        internal ProductionSiteUnavailable Previous(PlanetFactory f)
        {
            var last=Match(f,null);
            return last==null ? null : last.reason.Copy();
        }

        private SiteConflict Match(PlanetFactory f,string supplies)
        {
            History saved;
            List<SiteConflict> failures;
            // The expansion queue and the layout cache must invalidate the
            // same evidence. Otherwise every visit immediately requeues the
            // stale rejection without ever testing the changed feed.
            if(!history.TryGetValue(f,out saved) || !saved.Failed.TryGetValue(key,out failures)) return null;
            if(supplies==null) supplies=Options(f,FactoryStock.In(f),inputs);
            for(int n=failures.Count-1;n>=0;n--)
            {
                var last=failures[n];
                if(GameMain.gameTick<last.retry && last.upstream==supplies && !last.Reopened(f)) return last;
            }
            return null;
        }

        internal ProductionSiteUnavailable Remember(PlanetFactory f,ProductionSiteUnavailable failure,bool needsPower)
        {
            if(Reopened(f)) return failure;
            power=needsPower;
            if(needsPower)
            {
                var system=f.powerSystem;
                blockedGeneration=new long[system.netCursor];
                for(int i=1;i<blockedGeneration.Length;i++)
                {
                    var grid=system.netPool[i];
                    if(grid!=null && grid.id==i) blockedGeneration[i]=grid.energyCapacity;
                }
            }
            local|=failure is UnreachableWorksite;
            upstream=Options(f,FactoryStock.In(f),inputs);
            failure.Conflict=this;
            reason=failure.Copy();
            var saved=history.GetOrCreateValue(f);
            List<SiteConflict> failures;
            if(!saved.Failed.TryGetValue(key,out failures))
            {
                if(saved.Order.Count>=192) saved.Failed.Remove(saved.Order.Dequeue());
                saved.Order.Enqueue(key);
                saved.Failed.Add(key,failures=new List<SiteConflict>(1));
            }
            // A trip between depots or an alternating upstream load can
            // return to an already surveyed state. Keep those variants while
            // the site is intact. A new supply route still gets a fresh try.
            wait=1800;
            foreach(var old in failures)
                if(old.upstream==upstream && !old.Reopened(f) && (!local || (old.stand-stand).sqrMagnitude<=400f))
                    wait=Math.Min(36000,old.wait*2);
            retry=GameMain.gameTick+wait;
            if(wait>1800) Debug.Log("DSP Layout Planner site search: repeated refusal tick="+GameMain.gameTick+
                " key="+key.GetHashCode()+" wait="+wait+" retry="+retry);
            failures.RemoveAll(old=>old.revision!=revision || old.terrain!=terrain || old.openings!=openings || old.veins!=veins ||
                old.deposits!=deposits || old.tools!=tools || old.reach<reach ||
                old.upstream==upstream && (!local || !old.local || (old.stand-stand).sqrMagnitude<=400f));
            if(failures.Count>=8) failures.RemoveAt(0);
            failures.Add(this);
            return failure;
        }
    }
}
