using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Linq;
using HarmonyLib;
using UnityEngine;

namespace DspLayoutPlanner
{
    // Half-open tick intervals. Keep the arithmetic independent of Unity.
    internal static class FogLimits
    {
        internal static bool Near(float squared,float margin)
        {
            float reach=40f+margin;
            return !(squared>reach*reach);
        }

        internal static long Renew(List<long> stops,long now)
        {
            long start=now-108000,used=0;
            while(stops.Count>0 && stops[1]<=start) stops.RemoveRange(0,2);
            for(int i=0;i<stops.Count;i+=2)
                used+=Math.Min(now,stops[i+1])-Math.Max(start,stops[i]);
            // Old stopped ticks leave the window during the new stop. They
            // can fund a continuous extension only if we reach them first.
            long available=21600-used;
            for(int i=0;i<stops.Count && available<10800 && stops[i]<=start+available;i+=2)
                available+=Math.Min(now,stops[i+1])-Math.Max(start,stops[i]);
            long end=now+Math.Min(10800,available);
            if(stops.Count>0 && stops[stops.Count-1]>=now) stops[stops.Count-1]=end;
            else if(end>now) { stops.Add(now); stops.Add(end); }
            return end;
        }

        // Slot zero is the rest deadline. Only the last 41 kills can affect a decision.
        internal static long[] Record(long[] old,long now,int parts)
        {
            var times=new List<long>{old.Length==0 ? 0 : old[0]};
            for(int i=Math.Max(1,old.Length-40);i<old.Length;i++)
                if(old[i]<=now && now-old[i]<216000) times.Add(old[i]);
            int losses=times.Count;
            times.Add(now);
            if(now>=times[0] && (losses>40 || losses*3>parts)) times[0]=now+108000;
            return times.ToArray();
        }
    }

    internal static class EnemyGround
    {
        internal static bool Active
        {
            get { var game=GameMain.data; return game!=null && game.gameDesc!=null && game.gameDesc.isCombatMode; }
        }

        private sealed class Field
        {
            internal long Tick=-1;
            internal Vector3 Center;
            internal float Clear;
            internal long Fresh=-1,RelayLog,SkipLog,RetireLog,ReadLog;
            internal bool Home;
            internal readonly List<Vector3> Relays=new List<Vector3>();
            internal int Enemies;
            internal readonly Dictionary<Vector3,float> Distances=new Dictionary<Vector3,float>();
            internal readonly List<Vector3> Sites=new List<Vector3>();
            internal long SiteLog,OreLog,FarLog,StoreLog,SurveyLog;
        }
        private static readonly ConditionalWeakTable<PlanetFactory,Field> fields=new ConditionalWeakTable<PlanetFactory,Field>();
        internal const string Refusal="공격 지역을 피해 건설 부지를 다시 확인합니다.";
        internal const string WalkHold="최근 공격 지역으로 가는 경로를 보류합니다.";
        internal const string TripHold="공격이 잦아든 뒤 출발합니다.";
        internal static bool FogReason(string reason)
        {
            return Active && (reason==Refusal || reason==WalkHold || reason==TripHold || reason=="fog site paused");
        }

        internal static bool Skip(PlanetFactory f,Vector3 pos,string kind)
        {
            if(!Active || !CompanionConstruction.Unsafe(f,pos)) return false;
            Note(f,"skip",kind);
            return true;
        }

        internal static bool SurveyEnemy(PlanetFactory f,Vector3 pos)
        {
            if(f==null || !Near(f,pos,0) || !(pos.sqrMagnitude>=1)) return false;
            Field field;
            if(!fields.TryGetValue(f,out field) || field.Tick!=GameMain.gameTick) return false;
            for(int i=0;i<field.Enemies;i++) if((field.Sites[i]-pos).sqrMagnitude<=1600) return true;
            foreach(var p in field.Relays) if((p-pos).sqrMagnitude<=110*110) return true;
            return false;
        }

        internal static void NoSite(PlanetFactory f)
        {
            var field=fields.GetOrCreateValue(f);
            if(GameMain.gameTick<field.SurveyLog) return;
            field.SurveyLog=GameMain.gameTick+10800;
            CompanionNews.Tell("fog.site",place:f.planetId);
            Debug.Log("DSP Layout Planner site search: fog site refused survey planet="+f.planetId);
        }

        internal static void Note(PlanetFactory f,string kind,string detail)
        {
            if(f==null || f.planet==null) return;
            var field=fields.GetOrCreateValue(f);
            long now=GameMain.gameTick,next=now+10800;
            if(kind=="ore") { if(now<field.OreLog) return; field.OreLog=next; }
            else if(kind=="skip") { if(now<field.SkipLog) return; field.SkipLog=now+1800; }
            else if(kind=="retire") { if(now<field.RetireLog) return; field.RetireLog=next; }
            else if(kind=="storage") { if(now<field.StoreLog) return; field.StoreLog=next; }
            else if(kind=="far")
            {
                if(now<field.FarLog) return;
                field.FarLog=next;
                CompanionNews.Tell("fog.far",place:f.planetId);
            }
            else { if(now<field.SiteLog) return; field.SiteLog=next; }
            Debug.Log("DSP Layout Planner site search: fog "+kind+" "+detail+" planet="+f.planetId);
        }

        // The native broad phase in HasEnemyBuildingNear uses 40 + twice the
        // model width. Apply it even to the unbuilt plots of the baked pattern.
        // Reuse one survey inside a tick, never across the payment boundary.
        private static bool Read(PlanetFactory f,Field field)
        {
            field.Tick=-1;
            field.Clear=0;
            var sites=field.Sites;
            sites.Clear();
            field.Home=f.planet==AutomationActor.Planet;
            field.Relays.Clear();
            field.Distances.Clear();
            var sector=GameMain.data.spaceSector;
            int star=f.planet.star==null ? -1 : f.planet.star.index;
            if(sector!=null && sector.dfHives!=null && star>=0 && star<sector.dfHives.Length)
            for(var hive=sector.dfHives[star];hive!=null;hive=hive.nextSibling)
            {
                var pool=hive.relays;
                if(pool==null || pool.buffer==null) continue;
                for(int i=1;i<pool.cursor && i<pool.buffer.Length;i++)
                {
                    var relay=pool.buffer[i];
                    if(relay==null || relay.id!=i || relay.targetAstroId!=f.planetId ||
                        relay.baseState!=1 && relay.direction<=0) continue;
                    if(!(relay.targetLPos.sqrMagnitude>0)) return false;
                    field.Relays.Add(relay.targetLPos.normalized*(f.planet.realRadius+.2f));
                }
            }
            var bases=f.enemySystem==null ? null : f.enemySystem.bases;
            if(bases==null || bases.buffer==null || bases.cursor<1 || bases.cursor>bases.buffer.Length ||
                f.enemyPool==null || f.enemyCursor<1 || f.enemyCursor>f.enemyPool.Length ||
                f.ruinPool==null || f.ruinCursor<1 || f.ruinCursor>f.ruinPool.Length) return false;
            for(int i=1;i<bases.cursor;i++)
            {
                var b=bases.buffer[i];
                if(b==null || b.id==0) continue;
                if(b.id!=i || b.enemyId<=0 || b.enemyId>=f.enemyCursor || f.enemyPool[b.enemyId].id!=b.enemyId ||
                    b.pbuilders==null || b.pbuilders.Length<2) return false;
                sites.Add((Vector3)f.enemyPool[b.enemyId].pos);
                for(int k=1;k<b.pbuilders.Length;k++) sites.Add((Vector3)b.pbuilders[k].pos);
            }
            for(int i=1;i<f.enemyCursor;i++)
            {
                var e=f.enemyPool[i];
                if(e.id==0) continue;
                if(e.id!=i) return false;
                if(e.unitId>0 && e.builderId==0 && e.dfGBaseId==0) continue;
                sites.Add((Vector3)e.pos);
            }
            field.Enemies=sites.Count;
            for(int i=1;i<f.ruinCursor;i++)
            {
                var r=f.ruinPool[i];
                if(r.id==0) continue;
                if(r.id!=i) return false;
                if(!field.Home || r.modelIndex==406) sites.Add((Vector3)r.pos);
            }
            foreach(var p in sites) if(!(p.sqrMagnitude>=1) || float.IsInfinity(p.sqrMagnitude)) return false;
            field.Tick=GameMain.gameTick;
            if(field.Tick>=field.ReadLog && (field.Relays.Count>0 || sites.Count>32))
            {
                field.ReadLog=field.Tick+108000;
                Debug.Log("DSP Layout Planner site search: fog survey planet="+f.planetId+" sites="+sites.Count+
                    " relays="+field.Relays.Count+" tick="+field.Tick);
            }
            return true;
        }

        internal static bool Near(PlanetFactory f,Vector3 at,float margin,bool fresh=false)
        {
            if(f==null || f.gameData!=GameMain.data || f.planet==null || f.planet.factory!=f ||
                !(at.sqrMagnitude>=1) || float.IsInfinity(at.sqrMagnitude) || !(margin>=0)) return true;
            try
            {
                var field=fields.GetOrCreateValue(f);
                long now=GameMain.gameTick;
                if((field.Tick!=now || field.Home!=(f.planet==AutomationActor.Planet) || fresh && field.Fresh!=now) &&
                    !Read(f,field)) return true;
                if(fresh) field.Fresh=now;
                if(field.Sites.Count==0 && field.Relays.Count==0) return false;
                // A whole group of nearby probes can share one proven clear sphere.
                float spare=field.Clear-margin;
                if(spare>0 && (field.Center-at).sqrMagnitude<spare*spare) return false;
                // Only compute a cell's exact clearance once. Near the boundary
                // retain the exact per-position checks below.
                bool clearCells=false;
                if(field.Sites.Count>32)
                {
                    var cell=new Vector3(Mathf.Round(at.x*.1f),Mathf.Round(at.y*.1f),Mathf.Round(at.z*.1f))*10f;
                    float limit;
                    if(!field.Distances.TryGetValue(cell,out limit))
                    {
                        float min=float.MaxValue;
                        foreach(var p in field.Sites) min=Math.Min(min,(cell-p).sqrMagnitude);
                        field.Distances[cell]=limit=Mathf.Sqrt(min)-40f;
                    }
                    if(limit+8.67f<=margin) return true;
                    if(limit-8.67f>margin) clearCells=true;
                }
                float closest=float.MaxValue;
                foreach(var relay in field.Relays)
                {
                    float distance=(relay-at).magnitude-70f;
                    if(!(distance>40f+margin))
                    {
                        if(now>=field.RelayLog)
                        {
                            field.RelayLog=now+10800;
                            Debug.Log("DSP Layout Planner site search: fog relay refused planet="+f.planetId+" radius="+(110f+margin));
                        }
                        return true;
                    }
                    closest=Math.Min(closest,distance*distance);
                }
                if(clearCells) return false;
                foreach(var p in field.Sites)
                {
                    float distance=(p-at).sqrMagnitude;
                    if(FogLimits.Near(distance,margin)) return true;
                    closest=Math.Min(closest,distance);
                }
                field.Center=at;
                field.Clear=Mathf.Sqrt(closest)-40.01f;
                return false;
            }
            catch(Exception) { return true; }
        }

        // Landing places and bases of the enemy on a planet, -1 when they cannot be read.
        internal static int Bases(PlanetFactory f)
        {
            Field field;
            if(!Active) return 0;
            if(f==null || f.planet==null) return -1;
            Near(f,new Vector3(0,f.planet.realRadius,0),0);
            return fields.TryGetValue(f,out field) && field.Tick==GameMain.gameTick ? field.Relays.Count : -1;
        }

        internal static bool Blocked(PlanetFactory f,BuildPreview p,bool fresh=false)
        {
            if(p==null || p.desc==null) return true;
            float width=p.desc.roughWidth*2;
            if(Near(f,p.lpos,width,fresh) || p.desc.isInserter && Near(f,p.lpos2,width)) return true;
            if(p.desc.veinMiner && p.paramCount>0)
            {
                if(p.parameters==null || p.paramCount>p.parameters.Length) return true;
                for(int k=0;k<p.paramCount;k++)
                {
                    int id=p.parameters[k];
                    if(f.veinPool==null || id<=0 || id>=f.veinCursor || id>=f.veinPool.Length ||
                        f.veinPool[id].id!=id || Near(f,f.veinPool[id].pos,0)) return true;
                }
            }
            return false;
        }

        internal static void Require(PlanetFactory f,BuildPreview[] parts)
        {
            bool remote=f==null || f.planet==null || f.planet!=AutomationActor.Planet;
            if(!remote && f.planet!=GameMain.localPlanet) Note(f,"skip","home away local rules");
            bool fresh=true;
            foreach(var p in parts)
            {
                if(p==null || p.item==null || p.desc==null) throw new ProductionSiteUnavailable("건물 규격을 확인할 수 없습니다.");
                if(CompanionConstruction.Unsafe(f,p) || remote && p.item.ID!=ItemProto.stationCollectorId && Blocked(f,p,fresh))
                {
                    Note(f,"site","refused before payment item="+p.item.ID);
                    throw new ProductionSiteUnavailable(Refusal);
                }
                if(p.item.ID!=ItemProto.stationCollectorId) fresh=false;
            }
        }
    }

    // One book per save. The native kill event supplies the exact prebuild slot,
    // including each floor of a stack. Never rediscover a claim by proximity.
    internal sealed class FogMending
    {
        internal const string Receipt="FogMend";
        private static readonly ConditionalWeakTable<GameData,FogMending> books=new ConditionalWeakTable<GameData,FogMending>();
        internal static FogMending For(GameData game) { return game==null ? new FogMending() : books.GetOrCreateValue(game); }

        internal sealed class Part
        {
            internal Vector3 Point;
            internal int Item,Model,Ghost,Tries,Pick,Insert,Use,Lot;
            internal long LostAt,After;
            internal bool Paid;
        }
        internal Dictionary<int,List<Part>> Planets;
        private long until,next,asked;
        private bool announced;
        private int mended;
        private Part target;
        internal bool Busy { get { return target!=null; } }
        private SurfaceWalk walk;
        private AutoBuilder stock;
        private Dictionary<int,int> kit;
        private int[] nearby=new int[32];
        // Shortages in a row of each good, and whether the last mixed kit failed for one of them.
        private readonly Dictionary<int,int> dry=new Dictionary<int,int>();
        private bool single;
        private long report,seen;

        private static void Log(string line) { Debug.Log("DSP Layout Planner site search: fog "+line); }

        private List<Part> Add(int planet,Part p)
        {
            if(Planets==null) Planets=new Dictionary<int,List<Part>>();
            List<Part> list;
            if(!Planets.TryGetValue(planet,out list)) Planets.Add(planet,list=new List<Part>());
            if(list.Count>=400) list.RemoveAt(0);
            list.Add(p);
            return list;
        }

        internal void Lost(PlanetFactory f,int id,int use,int lot)
        {
            var e=f.entityPool[id];
            var p=new Part { Point=e.pos,Item=e.protoId,Model=e.modelIndex,Ghost=-id,LostAt=GameMain.gameTick,Use=use,Lot=lot };
            if(e.inserterId>0)
            {
                var a=f.factorySystem.inserterPool[e.inserterId];
                p.Pick=a.pickOffset; p.Insert=a.insertOffset;
            }
            var list=Add(f.planetId,p);
            foreach(var prior in list) if(prior.Item==p.Item && prior.After>p.LostAt+10800) p.After=prior.After;
            Log("loss outside row id="+id+" item="+p.Item+" planet="+f.planetId+" entries="+list.Count);
        }

        internal static void BindGhost(PlanetFactory f,int g,int old)
        {
            try
            {
                FogMending book; List<Part> list;
                if(EnemyGround.Active) FactoryStock.TowerGhost(f,g,old);
                if(old<=0 || f==null || f.gameData==null || !books.TryGetValue(f.gameData,out book) ||
                    book.Planets==null || !book.Planets.TryGetValue(f.planetId,out list)) return;
                var p=list.FindLast(x=>x.Ghost==-old);
                if(p==null) return;
                p.Ghost=g;
                if(!Same(f,p)) list.Remove(p);
            }
            catch(Exception) { }
        }

        internal static void ForgetGhost(PlanetFactory f,int g)
        {
            FogMending book; List<Part> list;
            if(f.gameData==null || !books.TryGetValue(f.gameData,out book) || book.Planets==null ||
                !book.Planets.TryGetValue(f.planetId,out list)) return;
            list.RemoveAll(p=>p.Ghost==g);
            if(list.Count==0 && book.target==null)
            {
                book.Planets.Remove(f.planetId);
                if(book.Planets.Count==0) book.Planets=null;
                book.until=book.asked=0; book.announced=false; book.mended=0;
            }
        }

        internal void Save(BlockRecord root)
        {
            var r=root.Add("fogMends");
            r.T=new[]{next,until};
            foreach(var pair in Planets)
                foreach(var p in pair.Value)
                {
                    if(p.Ghost<=0) continue;
                    var a=r.Add("part",pair.Key,p.Item,p.Model,p.Ghost,p.Tries,p.Pick,p.Insert,p.Paid ? 1 : 0,p.Use,p.Lot);
                    a.D=new double[]{p.Point.x,p.Point.y,p.Point.z};
                    a.T=new[]{p.LostAt,p.After};
                }
        }

        internal void Load(BlockRecord root)
        {
            var r=root.Get("fogMends");
            if(r==null) return;
            root.Children.Remove(r);
            try
            {
                long now=GameMain.gameTick;
                if(r.T.Length==2)
                {
                    if(r.T[0]>now && r.T[0]-now<=1800) next=r.T[0];
                    if(r.T[1]>now && r.T[1]-now<=3600) until=r.T[1];
                }
                foreach(var a in r.All("part"))
                {
                    var i=a.I;
                    if(i.Length!=10 || a.D.Length!=3 || a.T.Length!=2 || i[0]<=0 || i[1]<=0 || i[2]<=0 ||
                        i[3]<=0 || i[4]<0 || i[4]>=6 || a.T[0]<0 || a.T[0]>now || !(a.Point().sqrMagnitude>=1)) continue;
                    Add(i[0],new Part { Point=a.Point(),Item=i[1],Model=i[2],Ghost=i[3],Tries=i[4],
                        Pick=i[5],Insert=i[6],Paid=i[7]==1,Use=i[8],Lot=i[9],LostAt=a.T[0],After=Math.Min(now+18000,a.T[1]) });
                }
            }
            catch(Exception ex) { BlockRecord.Drop("fog mends "+ex.Message); }
        }

        internal void Built(PlanetFactory f,int entity,int g,SavedWork receipt)
        {
            List<Part> list=null;
            var p=Planets!=null && Planets.TryGetValue(f.planetId,out list) ? list.Find(x=>x.Paid && x.Ghost==g) : null;
            // Recovery can still be holding the PaidOnly job after a reload.
            var standing=new SavedWork { ByCompanion=true,Planet=receipt.Planet,Parts=receipt.Parts,
                Owners=receipt.Owners,Issued=receipt.Issued };
            FactoryStock.RecordOwned(f,standing,p!=null && (p.Use&1)!=0);
            FactoryStock.Rejoined(f,entity);
            if(p==null) return;
            if((p.Use&2)!=0) FactoryStock.RecordProcess(f,receipt);
            if((p.Use&4)!=0) FactoryStock.PowerPath(f,receipt);
            if((p.Use&8)!=0) FactoryStock.NoteIgnition(f,receipt);
            if(p.Lot>0) FactoryStock.RememberLot(f,entity,p.Lot);
            list.Remove(p);
            if(FactoryStock.Generation(f,entity)<=0) { Log("mend dropped item="+p.Item+" reason=ownership"); return; }
            Log("mend built entity="+entity+" item="+p.Item+" ticks="+(GameMain.gameTick-p.LostAt)+" left="+list.Count);
            mended++;
            dry.Remove(p.Item);
            if(list.Count==0)
            {
                CompanionNews.Tell("fog.mended",p.Item,mended,f.planetId);
                announced=false; mended=0;
            }
        }

        private static bool Same(PlanetFactory f,Part p)
        {
            if(p.Ghost<=0 || p.Ghost>=f.prebuildCursor || !GroundNews.Live(f,-p.Ghost)) return false;
            var g=f.prebuildPool[p.Ghost];
            return g.protoId==p.Item && g.modelIndex==p.Model && (g.pos-p.Point).sqrMagnitude<.0001f &&
                (p.Paid ? !g.isDestroyed && g.itemRequired==0 && CompanionConstruction.MendClaim(f,p.Ghost) :
                    CompanionConstruction.Unpaid(f,p.Ghost));
        }

        private string why;
        private bool Refuse(string reason) { why=reason; return false; }

        // What stands around a ruin that cannot be rebuilt.
        private string Around(PlanetFactory f,Part p)
        {
            var text=new System.Text.StringBuilder();
            int n=f.hashSystemStatic.GetEntitiesInAreaNonAlloc(p.Point,5,ref nearby,f.entityPool);
            for(int i=0;i<n && i<nearby.Length && text.Length<150;i++)
            {
                if(nearby[i]<=0 || !GroundNews.Live(f,nearby[i])) continue;
                var e=f.entityPool[nearby[i]];
                text.Append(' ').Append(e.id).Append(':').Append(e.protoId).Append('@').Append((e.pos-p.Point).magnitude.ToString("0.0"))
                    .Append(FactoryStock.Generation(f,e.id)>0 ? "" : "*");
            }
            for(int i=1;i<f.prebuildCursor && text.Length<200;i++)
            {
                var g=f.prebuildPool[i];
                if(g.id!=i || i==p.Ghost || (g.pos-p.Point).sqrMagnitude>25) continue;
                text.Append(" -").Append(i).Append(':').Append(g.protoId).Append('@').Append((g.pos-p.Point).magnitude.ToString("0.0"))
                    .Append(g.isDestroyed ? "x" : "");
            }
            return text.ToString();
        }

        private bool Occupied(PlanetFactory f,Part p)
        {
            var item=LDB.items.Select(p.Item);
            var d=item==null ? null : item.prefabDesc;
            bool belt=d!=null && d.isBelt, arm=d!=null && d.isInserter, rider=d!=null && (d.isSpraycoster || d.isMonitor);
            int n=f.hashSystemStatic.GetEntitiesInAreaNonAlloc(p.Point,.3f,ref nearby,f.entityPool);
            for(int i=0;i<n && i<nearby.Length;i++)
            {
                if(nearby[i]<=0 || !GroundNews.Live(f,nearby[i])) continue;
                var e=f.entityPool[nearby[i]];
                // A belt, the foot of a sorter and a spray coater can share one point.
                if(belt!=(e.beltId>0) || arm!=(e.inserterId>0) || rider!=(e.spraycoaterId>0 || e.monitorId>0)) continue;
                if((e.pos-p.Point).sqrMagnitude>=.01f) continue;
                // Several sorters can stand on the same belt with one foot.
                if(arm && (f.factorySystem.inserterPosePool[e.inserterId].pos2-f.prebuildPool[p.Ghost].pos2).sqrMagnitude>=.01f) continue;
                return true;
            }
            return false;
        }

        private static int Rank(Part p)
        {
            if(p.Paid) return -1;
            var item=LDB.items.Select(p.Item);
            var d=item==null ? null : item.prefabDesc;
            if(d==null) return 5;
            if(d.isBelt) return 0;
            if(d.isPowerNode || d.isPowerGen || d.isPowerExchanger) return 1;
            // Both ends of a sorter have to stand before it can.
            if(d.isInserter) return 4;
            return d.isAssembler || d.isLab || d.isSilo || d.isEjector || d.minerType!=EMinerType.None ? 2 : 3;
        }

        private static bool Due(PlanetFactory f,Part p,long now)
        {
            return now-p.LostAt>=10800 && now>=p.After && !CompanionConstruction.Unsafe(f,p.Point) &&
                !CompanionConstruction.Unsafe(f,f.prebuildPool[p.Ghost].pos2);
        }

        private static Part Choose(PlanetFactory f,List<Part> list,Vector3 from,long now)
        {
            Part best=null;
            int rank=10;
            float distance=float.MaxValue;
            for(int i=list.Count-1;i>=0;i--)
            {
                var p=list[i];
                if(!Same(f,p)) { list.RemoveAt(i); continue; }
                if(!Due(f,p,now)) continue;
                int order=Rank(p);
                float d=(p.Point-from).sqrMagnitude;
                if(order>rank || order==rank && d>=distance) continue;
                best=p; rank=order; distance=d;
            }
            return best;
        }

        internal void Stop()
        {
            if(walk!=null) { Companion.Cleanup(walk.Dispose); walk=null; }
            if(stock!=null) { Companion.Cleanup(stock.Dispose); stock=null; }
            kit=null;
            target=null;
        }

        private void Retry(List<Part> list,long now,string reason,bool shortage)
        {
            var p=target;
            Stop();
            if(p==null) { next=now+1800; return; }
            if(!list.Contains(p)) return;
            if(shortage)
            {
                // Nothing is wrong with the place. The boxes fill up while the other work goes on.
                int n;
                dry.TryGetValue(p.Item,out n);
                dry[p.Item]=Math.Min(2,n+1);
                long wait=3600L<<Math.Min(2,n);
                foreach(var other in list) if(other.Item==p.Item && !other.Paid) other.After=now+wait;
                Log("mend waits item="+p.Item+" ticks="+wait+" reason="+reason);
                return;
            }
            p.After=now+(600L<<Math.Min(4,p.Tries));
            // A sorter waits for its machine, an upper floor for the lower one.
            if(reason=="blocked" && now-p.LostAt<432000 && list.Exists(x=>x!=p && !x.Paid && (x.Point-p.Point).sqrMagnitude<100 &&
                (why=="under" || why.StartsWith("floor",StringComparison.Ordinal) || Rank(x)<Rank(p))))
            { p.After=now+3600; return; }
            if(++p.Tries<6) return;
            list.Remove(p);
            Log("mend dropped item="+p.Item+" reason="+reason);
        }

        // Quote once for the parts in reach here or around the walk destination.
        // If only part of the bill arrived, keep using those parts.
        private void Gather(Player actor,PlanetFactory f,List<Part> list,long now,float reach)
        {
            kit=new Dictionary<int,int>();
            var center=(actor.position-target.Point).sqrMagnitude<=reach*reach ? actor.position : target.Point;
            foreach(var p in list)
            {
                if(p.Paid || single && p.Item!=target.Item || !Due(f,p,now) || (p.Point-center).sqrMagnitude>reach*reach ||
                    !GameMain.history.ItemUnlocked(p.Item)) continue;
                int count;
                kit.TryGetValue(p.Item,out count);
                // Three buildings of a kind at a time are made by hand, more would need the workbench.
                var item=LDB.items.Select(p.Item);
                kit[p.Item]=Math.Min(count+1,item.prefabDesc.isBelt || item.prefabDesc.isInserter ? item.StackSize : 3);
            }
            Log("mend stock items="+string.Join(",",kit.Select(x=>x.Key+"x"+x.Value).ToArray()));
            // Spare parts never start a factory of their own. What the boxes lack comes later.
            stock=new AutoBuilder(kit,"파손 설비 복구 자재",FactoryStock.In(f)) { StockOnly=true,ExpeditionEquipment=true };
            until=now+7200;
        }

        private void Short(Player actor,List<Part> list,long now,int missing,string reason)
        {
            // One good that is missing must not hold up those at hand: the next kits hold one kind each.
            if(kit.Count>1) single=true;
            try
            {
                if(!kit.ContainsKey(missing) || RemoteIndustry.Spendable(actor,missing)>0)
                    missing=kit.Keys.FirstOrDefault(item=>RemoteIndustry.Spendable(actor,item)<1);
            }
            catch(Exception) { missing=target.Item; }
            if(missing==0) { Stop(); return; }
            if(target.Item!=missing) target=list.Find(p=>p.Item==missing && !p.Paid && now>=p.After && now-p.LostAt>=10800);
            Retry(list,now,reason,true);
        }

        internal bool Turn(Player actor,long now,bool free)
        {
            var f=actor.factory;
            List<Part> list;
            // Another duty went first. Its time says nothing about this walk or parcel.
            if(target!=null && now-seen>60) { Stop(); until=0; }
            seen=now;
            if(now<next) return false;
            if(f==null || f.planet==null || actor.mecha==null || !Planets.TryGetValue(f.planetId,out list) ||
                !EnemyGround.Active ||
                !AutomationActor.IsCompanion || actor!=AutomationActor.Current || f.gameData==null ||
                f.gameData.mainPlayer==null || actor==f.gameData.mainPlayer || actor.package==null ||
                actor.package.grids==null || actor.package==f.gameData.mainPlayer.package ||
                f.hashSystemStatic==null || f.prebuildConnPool==null || f.prebuildPool==null ||
                f.entityPool==null || f.entityConnPool==null || CompanionConstruction.AttackRunning(f,now))
            {
                // Nothing stays half open while the work has to wait.
                if(target!=null) Stop();
                asked=0;
                return false;
            }
            if(now>=report)
            {
                report=now+36000;
                Log("mend open planet="+f.planetId+" parts="+string.Join(",",list.GroupBy(p=>p.Item).Select(g=>g.Key+"x"+g.Count()).ToArray())+
                    " due="+list.Count(p=>Same(f,p) && Due(f,p,now))+" zone="+list.Count(p=>CompanionConstruction.Unsafe(f,p.Point)));
            }
            if(target!=null && (!list.Contains(target) || !Same(f,target) || !Due(f,target,now))) Stop();
            if(list.Count==0)
            {
                Planets.Remove(f.planetId);
                if(Planets.Count==0) Planets=null;
                until=asked=0; announced=false; mended=0;
                return false;
            }
            if(until!=0 && now>=until)
            {
                if(kit!=null) Short(actor,list,now,0,"time");
                else if(target!=null) Retry(list,now,"timeout",false);
                until=0; next=now+1800;
                return false;
            }
            float reach=Math.Min(40,actor.mecha.buildArea-2);
            if(reach<=0 || actor.mecha.constructionModule==null) return false;
            try
            {
                if(target==null)
                {
                    if(!AutoBuilder.CanStartSurfaceOrder(actor) || actor.orders.orderCount!=0) return false;
                    var first=Choose(f,list,actor.position,now);
                    if(first==null) { asked=0; next=now+60; return false; }
                    // The same moments as for a visit to the player. A job that offers none for
                    // two minutes only has to stand still with an idle forge.
                    if(!free)
                    {
                        if(asked==0) asked=now;
                        if(now-asked<7200 || actor.mecha.forge.tasks.Count!=0) { next=now+15; return false; }
                    }
                    target=first; asked=0;
                    if(until==0) until=now+3600;
                    if(Occupied(f,target))
                    {
                        Log("mend taken item="+target.Item+" ghost="+target.Ghost+" near="+Around(f,target));
                        list.Remove(target); Stop(); return false;
                    }
                    if(!target.Paid)
                    {
                        if(!GameMain.history.ItemUnlocked(target.Item))
                        { Retry(list,now,"technology",true); return false; }
                        if(RemoteIndustry.Spendable(actor,target.Item)<1) Gather(actor,f,list,now,reach);
                    }
                }
                if(stock!=null)
                {
                    stock.Tick();
                    if(!stock.Complete) return true;
                    stock.Dispose(); stock=null; kit=null; single=false;
                    until=now+3600;
                    if(RemoteIndustry.Spendable(actor,target.Item)<1)
                    { Retry(list,now,"stock",true); return false; }
                    return true;
                }
                if(walk!=null)
                {
                    if(walk.Advance(now)) return true;
                    walk.Dispose(); walk=null;
                    if((actor.position-target.Point).sqrMagnitude>reach*reach)
                    { Retry(list,now,"reach",false); return false; }
                }
                if((actor.position-target.Point).sqrMagnitude>reach*reach)
                {
                    walk=SurfaceWalk.BeginApproach(actor,target.Point,Math.Min(5,reach/2),reach);
                    return true;
                }
                if(target.Paid)
                {
                    if(now%60==0 && actor.mecha.coreEnergy<actor.mecha.coreEnergyCap*.3) ReactorFuel.LoadForTravel(actor);
                    return true;
                }
                if(Occupied(f,target)) { list.Remove(target); Stop(); return false; }
                if(RemoteIndustry.Spendable(actor,target.Item)<1)
                { Retry(list,now,"stock",true); return false; }
                why="";
                if(!Pay(actor,f,target,list.Count))
                {
                    Log("mend blocked item="+target.Item+" ghost="+target.Ghost+" why="+why+" try="+target.Tries+" near="+Around(f,target));
                    // Neither says anything about the place.
                    if(why=="index" || why=="drones") { target.After=now+1800; Stop(); return false; }
                    Retry(list,now,"blocked",false); return true;
                }
                return true;
            }
            catch(Exception ex)
            {
                if(kit!=null)
                {
                    var supply=ex as SupplyShortage;
                    var local=ex as LocalSupplyNeeded;
                    Short(actor,list,now,supply!=null ? supply.Item : local!=null ? local.Item : 0,ex.Message.Split('\n')[0]);
                }
                else Retry(list,now,ex.GetType().Name,false);
                return false;
            }
        }

        // A sorter must have both live reciprocal ends. The native kill copies
        // the poses and filter but omits the offsets and may omit the span.
        private static bool End(PlanetFactory f,int ghost,int port,out int id,out int slot)
        {
            bool sends; int back,remote;
            f.ReadObjectConn(ghost,port,out sends,out id,out slot);
            if(id<=0 || !GroundNews.Live(f,id) || sends!=(port==0) || slot<0 || slot>=16) return false;
            f.ReadObjectConn(id,slot,out sends,out back,out remote);
            if(back!=ghost || remote!=port || sends!=(port!=0)) return false;
            if(f.entityPool[id].beltId>0)
            {
                if(slot<4 || slot>=12) return false;
                slot=-1;
            }
            return true;
        }

        // A destroyed sorter keeps its poses, its filter and its links. The offsets come from the receipt.
        internal static bool ReadArm(PlanetFactory f,int g,BuildPreview part,out string cause)
        {
            var ghost=f.prebuildPool[g];
            part.condition=EBuildCondition.Ok;
            part.lpos=ghost.pos; part.lpos2=ghost.pos2; part.lrot=ghost.rot; part.lrot2=ghost.rot2;
            part.tilt=ghost.tilt; part.filterId=ghost.filterId; part.recipeId=ghost.recipeId;
            part.inputToSlot=1; part.outputFromSlot=0;
            int span;
            cause="";
            if(!End(f,-g,1,out part.inputObjId,out part.inputFromSlot) ||
                !End(f,-g,0,out part.outputObjId,out part.outputToSlot) ||
                SorterPlacement.Geometry(f,part,out span)!=EBuildCondition.Ok)
            { cause="ends "+part.inputObjId+" "+part.outputObjId; return false; }
            for(int slot=2;slot<16;slot++) if(f.prebuildConnPool[g*16+slot]!=0) { cause="slot "+slot; return false; }
            part.parameters=new[]{span}; part.paramCount=1;
            if(SorterPlacement.Matches(f,part)) return true;
            cause="arm";
            return false;
        }

        // The game leaves these out when it turns a destroyed sorter into a ruin.
        internal static void FinishArm(PlanetFactory f,int g,BuildPreview part)
        {
            f.prebuildPool[g].pickOffset=(short)part.inputOffset;
            f.prebuildPool[g].insertOffset=(short)part.outputOffset;
            f.prebuildPool[g].paramCount=1;
            f.prebuildPool[g].parameters=new[]{part.parameters[0]};
        }

        private bool Pay(Player actor,PlanetFactory f,Part p,int count)
        {
            int g=p.Ghost;
            var module=actor.mecha.constructionModule;
            if(!module.droneEnabled || !module.droneConstructEnabled || module.droneAliveCount<=0) return Refuse("drones");
            if(!Same(f,p) || g>=f.prebuildConnPool.Length/16) return Refuse("ghost");
            if(CompanionConstruction.Owned(f,g)) return Refuse("owned");
            if(!MuzzleClearance.Ready(f)) return Refuse("index");
            if(f.HasDestroyedPrebuildUnder(-g)) return Refuse("under");
            if(f.HasEnemyBuildingNear(-g)) return Refuse("enemy");
            var a=f.prebuildPool[g];
            var item=LDB.items.Select(p.Item);
            if(a.builderLaunched || a.builderModuleId!=0 || item==null || item.ModelIndex!=p.Model || item.prefabDesc==null ||
                a.paramCount<0 || a.paramCount>0 && (a.parameters==null || a.parameters.Length<a.paramCount)) return Refuse("model");
            var part=new BuildPreview { item=item,desc=item.prefabDesc,lpos=a.pos,lpos2=a.pos2,lrot=a.rot,lrot2=a.rot2,
                recipeId=a.recipeId,filterId=a.filterId,tilt=a.tilt,parameters=a.parameters,paramCount=a.paramCount };
            if(CompanionConstruction.Unsafe(f,part) ||
                f.planet!=AutomationActor.Planet && EnemyGround.Blocked(f,part,true)) return Refuse("zone");
            if(part.desc.isInserter)
            {
                part.inputOffset=p.Pick; part.outputOffset=p.Insert;
                string cause;
                if(!ReadArm(f,g,part,out cause)) return Refuse(cause);
            }
            else
            {
                // NativePort follows a belt back through slot 1 and forward through slot 0.
                if(part.desc.isBelt) { part.inputToSlot=1; part.outputFromSlot=0; }
                if(part.desc.isLab || part.desc.isStorage)
                {
                    bool sends;
                    f.ReadObjectConn(-g,LabStack.BottomSlot,out sends,out part.inputObjId,out part.inputFromSlot);
                    if(part.inputObjId<0) return Refuse("floor "+part.inputObjId);
                    if(part.inputObjId>0) part.inputToSlot=LabStack.BottomSlot;
                }
                // LiveLab normally requires the receipt. Check the same mode,
                // support and clearance here before that receipt exists.
                if(part.desc.isLab && !CompanionConstruction.CheckLab(f,part,1,-g,true)) return Refuse("lab");
                if(part.desc.isLab ? !ConstructionClearance.RuinFits(f,-g,part) : !ConstructionRecovery.Eligible(f,-g,part))
                    return Refuse("clearance");
            }
            if(!CompanionConstruction.PayRuin(f,actor,g,part,actor.position,Receipt)) return Refuse("payment");
            p.Paid=true;
            if(part.desc.isInserter) FinishArm(f,g,part);
            Log("mend paid ghost="+g+" item="+p.Item+" left="+(count-1));
            f.DeterminePrebuildWarning(g);
            f.NotifyPrebuildChange(g,3);
            if(f.planet.factoryLoaded && GroundNews.Live(f,-g)) f.AlterPrebuildModelState(g);
            if(!announced) { announced=true; CompanionNews.Tell("fog.mend",p.Item,1,f.planetId); }
            return true;
        }
    }

    // What the obstacle index has to know about destroyed buildings.
    internal static partial class ConstructionClearance
    {
        // A sorter at a ruin and what its end there was filed with.
        private struct RuinArm
        {
            internal int Id,Former;
            internal bool Input;
            internal BuildPreview Arm;
        }

        // Recessed station sockets can contain several tiles. Exclude only the reciprocal native
        // run at each socket, including connected belt ruins, from this clearance test.
        private static bool TowerFits(PlanetFactory f,int owner,BuildPreview part)
        {
            var d=part.desc;
            if(!PoolsValid(f) || d.isPowerNode || d.portPoses==null || !SorterPlacement.ValidItem(f,part) ||
                !ConstructionRecovery.Matches(f,owner,part) || !UnloadedConstruction.StackAllowed(f,part,1,owner)) return false;
            var ghost=f.prebuildPool[-owner];
            var ports=new HashSet<int>();
            for(int slot=0;slot<Math.Min(16,d.portPoses.Length);slot++)
            {
                int from=owner,port=slot;
                var tiles=new List<Vector3>();
                for(int n=0;n<8;n++)
                {
                    int id,other,back,prior; bool sends,reverse;
                    f.ReadObjectConn(from,port,out sends,out id,out other);
                    if(id==0 || id==int.MinValue || other<0 || other>1 || !GroundNews.Live(f,id) ||
                        (id>0 ? id>=f.entityConnPool.Length/16 : -id>=f.prebuildConnPool.Length/16)) break;
                    var item=LDB.items.Select(id>0 ? f.entityPool[id].protoId : f.prebuildPool[-id].protoId);
                    if(item==null || item.prefabDesc==null || !item.prefabDesc.isBelt) break;
                    f.ReadObjectConn(id,other,out reverse,out back,out prior);
                    if(reverse==sends || back!=from || prior!=port) break;
                    tiles.Insert(0,id>0 ? f.entityPool[id].pos : f.prebuildPool[-id].pos);
                    if(n>0 && !SocketRun(d,ghost.pos,ghost.rot,slot,tiles)) break;
                    ports.Add(id); from=id; port=1-other;
                }
            }
            if(ports.Count==0) return false;
            var world=Get(f,true);
            if(world.Ore.Hits(f,d,ghost.pos,ghost.rot,true)) return false;
            var built=world.Built.Without(ports); var reserved=world.Reserved.Without(ports);
            foreach(var box in d.buildColliders!=null && d.buildColliders.Length>0 ? d.buildColliders : new[]{d.buildCollider})
            {
                if(box.ext.sqrMagnitude<=0) continue;
                var shape=Shape.Box(box,ghost.pos,ghost.rot);
                shape.Owner=owner;
                if(built.Visit(ref shape,false,owner) || reserved.Visit(ref shape,false,owner)) return false;
            }
            return true;
        }

        // The game hands the links of a destroyed machine on to its ruin. The index still holds
        // the former end of the sorters around it and takes them for strangers in the way.
        internal static bool RuinFits(PlanetFactory f,int owner,BuildPreview part)
        {
            if(CanFinish(f,owner,part)) return true;
            if(owner>=0 || part==null || part.desc==null || part.desc.isBelt || part.desc.isInserter || f==null ||
                f.prebuildConnPool==null || f.entityConnPool==null || -owner>=f.prebuildConnPool.Length/16) return false;
            if(EnemyGround.Active && part.desc.isStation && owner!=int.MinValue && GroundNews.Live(f,owner) &&
                (CompanionConstruction.Unpaid(f,-owner) || CompanionConstruction.MendClaim(f,-owner)))
                return TowerFits(f,owner,part);
            World world=null;
            var arms=new System.Collections.Generic.List<RuinArm>();
            for(int slot=0;slot<16;slot++)
            {
                bool sends; int arm,end;
                f.ReadObjectConn(owner,slot,out sends,out arm,out end);
                if(arm==0 || end<0 || end>1 || !GroundNews.Live(f,arm)) continue;
                int id=System.Math.Abs(arm);
                if(arm>0 && f.entityPool[id].inserterId<=0) continue;
                var link=ExistingArm(f,arm<0,id,arm>0 ? f.entityPool[id].protoId : f.prebuildPool[id].protoId,
                    arm>0 ? f.entityPool[id].pos : f.prebuildPool[id].pos,arm>0 ? f.entityPool[id].rot : f.prebuildPool[id].rot);
                if(link==null) continue;
                if(world==null) world=Get(f,true);
                int former=end==1 ? link.inputObjId : link.outputObjId;
                arms.Add(new RuinArm { Id=arm,Input=end==1,Former=former==owner ? 0 : former,Arm=link });
                File(world,arms[arms.Count-1],owner);
            }
            if(world==null) return false;
            // Only for this one test. A later building can get the number of the ruin.
            try { return CanFinish(f,owner,part); }
            finally { foreach(var arm in arms) File(world,arm,arm.Former); }
        }

        private static void File(World world,RuinArm entry,int end)
        {
            var arm=entry.Arm;
            lock(world)
            {
                var grid=entry.Id>0 ? world.Entities.Index : world.Prebuilds.Index;
                int from=arm.inputFromSlot,to=arm.outputToSlot;
                // The longest form of the sorter covers every cell it was filed in.
                arm.inputFromSlot=arm.outputToSlot=-1;
                TestSorter(null,grid,entry.Id,arm,true);
                arm.inputFromSlot=from; arm.outputToSlot=to;
                if(entry.Input) arm.inputObjId=end; else arm.outputObjId=end;
                TestSorter(null,grid,entry.Id,arm,false);
            }
        }
    }

    // The game has one human construction module. Keep companion reservations
    // out of its initial queue AND the periodic near-player search. Never set
    // builderLaunched just to claim a site: that bit is written into saves.
    internal static class CompanionConstruction
    {
        private sealed class Claim
        {
            internal SavedWork Job;
            internal int Index;
        }

        private sealed class Ledger
        {
            internal readonly Dictionary<long, Claim> Pending = new Dictionary<long, Claim>();
            internal readonly HashSet<int> Restored = new HashSet<int>();
        }

        private static readonly ConditionalWeakTable<GameData, Ledger> ledgers = new ConditionalWeakTable<GameData, Ledger>();
        [ThreadStatic] private static PlanetFactory submitting;
        [ThreadStatic] private static HashSet<int> allocations;
        [ThreadStatic] private static BuildPreview[] previews;
        [ThreadStatic] private static PlanetFactory searching;
        [ThreadStatic] private static HashSet<int> removals;
        [ThreadStatic] private static SorterPlacement.ArmOrder currentOrder;

        // Detached allocations expose their request array. Verify continuity
        // before touching even one connection on a returned (possibly reused) ID.
        internal static void CheckAllocation(PlanetFactory f,BuildPreview p,PrebuildData request)
        {
            int id=-p.objId;
            if (submitting!=f || currentOrder==null || removals.Contains(id) ||
                !currentOrder.Paid(f,p.objId) || request.parameters==null ||
                !ReferenceEquals(f.prebuildPool[id].parameters,request.parameters))
            {
                p.objId=0;
                throw new InvalidOperationException("원격 분류기의 예약 소유권이 변경됐습니다.");
            }
        }

        internal static void Install(Harmony harmony)
        {
            harmony.PatchAll(typeof(Allocation));
            harmony.PatchAll(typeof(Loss));
            harmony.PatchAll(typeof(UnderFire));
            harmony.PatchAll(typeof(ForPlans));
            harmony.PatchAll(typeof(NewTarget));
            harmony.PatchAll(typeof(Search));
            harmony.PatchAll(typeof(Candidate));
            harmony.PatchAll(typeof(Resume));
            harmony.PatchAll(typeof(PlacementGarbage));
        }

        // Native lab synchronization reads the physical pair, including
        // words outside a short declared prefix. Neither array is ours to fix.
        private static bool PhysicalMode(BuildPreview p,int[] words)
        {
            if (words==null || words.Length==0) return p.paramCount==0;
            if (p.recipeId==0) return words[0]==2;
            if (words[0]!=1) return false;
            int acceleration=p.paramCount>=2 ? p.parameters[1] : 0;
            return words.Length<2 ? acceleration==0 : words[1]==acceleration;
        }

        internal static bool LabAllowed(PlanetFactory f,BuildPreview p,int count,int owner)
        {
            try { return LiveLab(f,p,count,owner); }
            catch (NullReferenceException) { return false; }
            catch (IndexOutOfRangeException) { return false; }
        }

        // Without the game's resources there is no item table. Then a lab is
        // refused and everything else is judged by its own description.
        private static ItemProtoSet Items()
        {
            try { return LDB.items; }
            catch (System.Security.SecurityException) { return null; }
        }

        private static bool LiveLab(PlanetFactory f,BuildPreview p,int count,int owner)
        {
            return CheckLab(f,p,count,owner,false);
        }

        internal static bool CheckLab(PlanetFactory f,BuildPreview p,int count,int owner,bool beforePayment)
        {
            if (f==null || p==null || p.item==null || p.desc==null || owner>0 || owner==int.MinValue)
                return false;
            var item=p.item;
            if (f.gameData==null && !p.desc.isLab && (item.prefabDesc==null || !item.prefabDesc.isLab) &&
                item.ID!=2901 && item.ID!=2902) return true;
            var catalog=Items();
            var proto=catalog==null ? null : catalog.Select(item.ID);
            bool lab=p.desc.isLab || item.prefabDesc!=null && item.prefabDesc.isLab ||
                proto!=null && proto.prefabDesc!=null && proto.prefabDesc.isLab;
            if (!lab) return item.ID!=2901 && item.ID!=2902;
            var h=GameMain.history;
            if (h==null || f.gameData==null || f.gameData.history!=h || f.planet==null ||
                proto==null || proto.ID!=item.ID || proto.ModelIndex!=item.ModelIndex ||
                proto.prefabDesc!=p.desc || item.prefabDesc!=p.desc || !p.desc.isLab ||
                count!=1 || !LabStack.ValidParameters(p) || !PhysicalMode(p,p.parameters)) return false;
            // Reader supports resolve their actual tech in StackAllowed.
            // Idle readers have no technology to load.
            if (p.recipeId!=0)
            {
                var recipes=LDB.recipes;
                var recipe=p.recipeId<1 || recipes==null ? null : recipes.Select(p.recipeId);
                if (recipe==null || recipe.ID!=p.recipeId || recipe.Type!=ERecipeType.Research ||
                    !h.RecipeUnlocked(p.recipeId)) return false;
            }
            if (owner<0)
            {
                if (beforePayment ? !Unpaid(f,-owner) : !Owned(f,-owner)) return false;
                var ghost=f.prebuildPool[-owner];
                if (ghost.paramCount!=p.paramCount || !PhysicalMode(p,ghost.parameters)) return false;
            }
            // Also compare every declared word, support, reciprocal link,
            // pose and model against this exact paid or vacant top.
            return UnloadedConstruction.StackAllowed(f,p,count,owner);
        }

        // Registration in the game happens synchronously inside CreatePrebuilds,
        // before the construction ledger receives the allocated negative ID.
        internal static bool Submit(PlanetFactory f, BuildPreview[] parts, Action create)
        {
            if (!AutomationActor.IsCompanion) { create(); return true; }
            if(EnemyGround.Active) EnemyGround.Require(f,parts);
            foreach (var part in parts)
                if (!LabAllowed(f,part,parts.Length,0))
                    throw new ProductionSiteUnavailable("연구소의 제조법, 가속 설정 또는 지지대가 변경됐습니다.");
            var arm=parts.Length==1 ? parts[0] : null;
            SorterPlacement.ArmOrder order=null;
            SorterPlacement.RemovedArm replaced=null;
            HashSet<int> removed=null;
            Action<int,int> observe=null;
            // Position-only registration has no paid arm. The direct smelter
            // supplies its real, fully selected preview through both link writes.
            if (arm!=null && arm.desc.isInserter && (arm.inputObjId!=0 || arm.outputObjId!=0 ||
                arm.input!=null || arm.output!=null || arm.paramCount!=0 || arm.inputToSlot!=0))
            {
                if (!SorterPlacement.Fresh(arm) || !SorterPlacement.Free(f,arm,null))
                    throw new RejectedSorterSite(arm,"결제 직전에 분류기 연결 슬롯이 변경됐습니다.");
                order=new SorterPlacement.ArmOrder(f,arm);
                replaced=SorterPlacement.RemovedArm.Find(f,arm);
                removed=new HashSet<int>();
                observe=delegate(int id,int change) { if (change==-1) removed.Add(id); };
            }
            var saved = submitting;
            var prior = allocations;
            var priorPreviews = previews;
            var priorRemovals=removals;
            var priorOrder=currentOrder;
            removals=removed;
            currentOrder=order;
            submitting = f;
            allocations = new HashSet<int>();
            previews = parts;
            bool confirmed=false;
            try
            {
                if (observe!=null) f.onPrebuildChange+=observe;
                create();
                confirmed=order==null || parts[0]==arm && !removed.Contains(-arm.objId) &&
                    (replaced==null ? order.Linked(f,arm.objId) : replaced.AfterPayment(f,arm.objId,order));
                if (confirmed && order!=null) order.RememberModels(f,arm.objId);
                return confirmed;
            }
            finally
            {
                if (observe!=null) f.onPrebuildChange-=observe;
                submitting=saved;
                allocations=prior;
                previews=priorPreviews;
                removals=priorRemovals;
                currentOrder=priorOrder;
                if (!confirmed && order!=null)
                {
                    // Keep a verifiable partial payment for Track. A canceled
                    // or recycled ID must never enter the ownership ledger.
                    if (removed!=null && removed.Contains(-arm.objId) || !order.Paid(f,arm.objId))
                        arm.objId=0;
                    arm.condition=EBuildCondition.Failure;
                }
            }
        }

        private static long Key(int planet, int id) { return ((long)planet << 32) | (uint)id; }

        internal static void Record(GameData game, SavedWork job, int i, bool restored)
        {
            if (!job.ByCompanion || !job.Issued[i] || job.Owners[i] >= 0) return;
            var ledger = ledgers.GetOrCreateValue(game);
            lock (ledger)
            {
                ledger.Pending[Key(job.Planet, -job.Owners[i])] = new Claim { Job = job, Index = i };
                if (restored) ledger.Restored.Add(job.Planet);
            }
        }

        internal static void Restore(GameData game, List<SavedWork> jobs)
        {
            ledgers.Remove(game);
            if (jobs == null) return;
            foreach (var job in jobs)
                for (int i = 0; i < job.Owners.Length; i++)
                    Record(game, job, i, true);
        }

        internal static void Forget(GameData game, int planet, int id)
        {
            Ledger ledger;
            if (id <= 0 || game == null || !ledgers.TryGetValue(game, out ledger)) return;
            lock (ledger) ledger.Pending.Remove(Key(planet, id));
        }

        internal static bool Owned(PlanetFactory f, int id)
        {
            if (f == null || id <= 0 || id >= f.prebuildCursor || f.prebuildPool==null ||
                id>=f.prebuildPool.Length || f.prebuildPool[id].id != id) return false;
            if (f.planet==null) return false;
            if (submitting == f && allocations!=null && (allocations.Contains(id) || allocations.Count==0 && Previewed(f,id)))
                return removals==null || !removals.Contains(id);
            Ledger ledger;
            if (f.gameData == null || !ledgers.TryGetValue(f.gameData, out ledger)) return false;
            lock (ledger)
            {
                Claim claim;
                if (!ledger.Pending.TryGetValue(Key(f.planet.id, id), out claim)) return false;
                var job = claim.Job;
                int i = claim.Index;
                // A stale claim must never break a native drone search.
                if(job==null || i<0 || job.Owners==null || i>=job.Owners.Length || job.Issued==null ||
                    i>=job.Issued.Length || job.Parts==null || i>=job.Parts.Length || job.Parts[i]==null ||
                    job.Parts[i].item==null || job.Parts[i].desc==null) return false;
                return job.Owners[i] == -id && job.Issued[i] && ConstructionRecovery.Matches(f, -id, job.Parts[i]);
            }
        }

        internal static bool MendClaim(PlanetFactory f,int g)
        {
            if(f==null || f.gameData==null || !Owned(f,g)) return false;
            Ledger ledger;
            if(!ledgers.TryGetValue(f.gameData,out ledger)) return false;
            lock(ledger)
            {
                Claim claim;
                return ledger.Pending.TryGetValue(Key(f.planetId,g),out claim) && claim.Job.PaidOnly &&
                    claim.Job.Name==FogMending.Receipt;
            }
        }

        // A ruin, or the plan that the person's mecha makes of each ruin in its reach. That plan stays
        // unpaid when the person does not carry the part.
        internal static bool Unpaid(PlanetFactory f,int g)
        {
            return f.prebuildPool[g].itemRequired==1 && (f.prebuildPool[g].isDestroyed || !Owned(f,g));
        }

        internal static bool PayRuin(PlanetFactory f,Player actor,int g,BuildPreview part,Vector3 stand,string name)
        {
            int item=part.item.ID,inc;
            if(RemoteIndustry.Spendable(actor,item)<1) return false;
            f.ReconstructTargetFinally(g);
            if(!ConstructionRecovery.Matches(f,-g,part) || f.prebuildPool[g].isDestroyed ||
                f.prebuildPool[g].ruinId!=0 || f.prebuildPool[g].itemRequired!=1 ||
                f.prebuildPool[g].builderLaunched || f.prebuildPool[g].builderModuleId!=0) return false;
            if(RemoteIndustry.Spendable(actor,item)<1 || actor.package.TakeItem(item,1,out inc)!=1) return false;
            f.prebuildPool[g].itemRequired=0;
            part.objId=-g;
            var paid=new[]{part};
            var receipt=ConstructionRecovery.Track(f,null,new[]{paid},paid,stand,name,false,null,0,0);
            receipt.PaidOnly=true;
            return true;
        }

        internal static bool AttackRunning(PlanetFactory f,long tick)
        {
            Danger d;
            return danger.TryGetValue(f,out d) && tick<d.Until;
        }

        // Nothing was allocated yet in this submission: compare the places.
        private static bool Previewed(PlanetFactory f,int id)
        {
            if(previews==null) return false;
            var ghost=f.prebuildPool[id];
            foreach(var p in previews)
                if(p.item.ID==ghost.protoId && (p.lpos-ghost.pos).sqrMagnitude<0.04f) return true;
            return false;
        }

        // The construction system sees the new target before onPrebuildChange
        // and before CreatePrebuilds writes the preview's negative object ID.
        [HarmonyPatch(typeof(PlanetFactory), "AddPrebuildData")]
        private static class Allocation
        {
            private static void Postfix(PlanetFactory __instance,int __result)
            {
                if (submitting==__instance && allocations!=null && __result>0) allocations.Add(__result);
            }
        }

        private sealed class Danger
        {
            internal long Until,Seen;
            internal int Item,Health;
            internal bool Paused;
            internal long Last=-1,LastOwn=-1;
            internal bool EndPending;
            internal List<long> Stops;
            internal long ZoneStart=-1,QuietAfter;
            internal Dictionary<Vector3,KeyValuePair<Vector3,long>> Places;
            internal long PruneAt;
            internal bool ZoneLogged;
            internal BuildPreview[] Checked;

            internal void Hit(long now,Vector3 pos,bool own)
            {
                Last=now;
                EndPending=true;
                if(!own) return;
                if(ZoneStart<0 || now-ZoneStart>=108000) { ZoneStart=now; ZoneLogged=false; }
                if(now-ZoneStart<32400)
                {
                    if(Places==null) Places=new Dictionary<Vector3,KeyValuePair<Vector3,long>>();
                    Prune(now);
                    Checked=null;
                    var key=Cell(pos);
                    KeyValuePair<Vector3,long> prior;
                    bool merged=Places.TryGetValue(key,out prior) && now<prior.Value && !prior.Key.Equals(pos);
                    Places[key]=new KeyValuePair<Vector3,long>(merged ? Vector3.zero : pos,now+10800);
                }
                LastOwn=now;
                if(Stops==null) Stops=new List<long>();
                Until=FogLimits.Renew(Stops,now);
            }

            private static Vector3 Cell(Vector3 p)
            {
                return new Vector3(Mathf.Round(p.x*.1f),Mathf.Round(p.y*.1f),Mathf.Round(p.z*.1f))*10f;
            }

            internal void Prune(long now)
            {
                if(now<PruneAt) return;
                PruneAt=now+600;
                var expired=new List<Vector3>();
                foreach(var cell in Places) if(now>=cell.Value.Value) expired.Add(cell.Key);
                foreach(var cell in expired) Places.Remove(cell);
                if(Places.Count==0) Checked=null;
            }
        }
        private static readonly ConditionalWeakTable<PlanetFactory,Danger> danger=new ConditionalWeakTable<PlanetFactory,Danger>();

        internal static bool Recent(PlanetFactory f)
        {
            Danger d;
            long now=GameMain.gameTick;
            return f!=null && danger.TryGetValue(f,out d) && d.LastOwn>=0 && now-d.LastOwn<10800 && now<d.Until;
        }

        internal static bool Zone(PlanetFactory f)
        {
            Danger d;
            long now=GameMain.gameTick;
            if(f==null || !danger.TryGetValue(f,out d) || d.LastOwn<0 || now-d.LastOwn>=10800 || d.ZoneStart<0) return false;
            if(now-d.ZoneStart<32400) return true;
            if(!d.ZoneLogged)
            {
                d.ZoneLogged=true;
                Debug.Log("DSP Layout Planner site search: fog zone expired planet="+f.planetId+" tick="+now);
            }
            return false;
        }

        internal static bool Unsafe(PlanetFactory f,Vector3 pos)
        {
            Danger d;
            if(!Zone(f) || !danger.TryGetValue(f,out d) || d.Places==null) return false;
            long now=GameMain.gameTick;
            d.Prune(now);
            // Include the half diagonal of a 10 m cell, even at its corners.
            foreach(var loss in d.Places)
                if(now<loss.Value.Value && (loss.Value.Key==Vector3.zero ?
                    (loss.Key-pos).sqrMagnitude<=158.67f*158.67f : (loss.Value.Key-pos).sqrMagnitude<=150f*150f)) return true;
            return false;
        }

        internal static bool Unsafe(PlanetFactory f,BuildPreview p)
        {
            return p!=null && (Unsafe(f,p.lpos) || p.desc!=null && p.desc.isInserter && Unsafe(f,p.lpos2));
        }

        internal static bool Unsafe(PlanetFactory f,BuildPreview[] parts)
        {
            Danger d;
            if(parts==null || !Zone(f) || !danger.TryGetValue(f,out d) || d.Places==null || d.Places.Count==0 ||
                parts==d.Checked) return false;
            foreach(var p in parts) if(Unsafe(f,p)) return true;
            // The running row's layout is stable. Invalidate on every new hit.
            d.Checked=parts;
            return false;
        }

        // Recheck when the queued line actually reaches the speaker.
        internal static bool Quiet(PlanetFactory f)
        {
            Danger d;
            if(f==null || !danger.TryGetValue(f,out d) || d.Last>=0 && GameMain.gameTick-d.Last<=3600 ||
                f.enemySystem==null || f.enemySystem.bases==null || f.planet==null || f.planet.star==null) return false;
            var bases=f.enemySystem.bases;
            if(bases.buffer==null || bases.cursor>bases.buffer.Length) return false;
            for(int i=1;i<bases.cursor;i++)
            {
                var b=bases.buffer[i];
                if(b==null || b.id!=i) continue;
                if(b.forms==null || b.forms.Length<2 || b.forms[0]==null || b.forms[1]==null ||
                    b.hasAssaultingUnit || b.hasIncomingAssaultingUnit) return false;
            }
            var sector=f.sector;
            int star=f.planet.star.index;
            if(sector==null || sector.dfHives==null || star<0 || star>=sector.dfHives.Length) return false;
            for(var h=sector.dfHives[star];h!=null;h=h.nextSibling)
            {
                var units=h.units;
                if(units==null || units.buffer==null || units.cursor>units.buffer.Length) return false;
                for(int i=1;i<units.cursor;i++)
                {
                    var u=units.buffer[i];
                    if(u.id!=i || u.assaults.targetAstroId!=f.planetId) continue;
                    if(sector.enemyPool==null || u.enemyId<=0 || u.enemyId>=sector.enemyPool.Length ||
                        sector.enemyPool[u.enemyId].isAssaultingUnit) return false;
                }
            }
            return true;
        }

        internal static bool EndAttack(PlanetFactory f,bool assault)
        {
            var d=danger.GetOrCreateValue(f);
            if(assault) d.EndPending=true;
            else if(d.EndPending && GameMain.gameTick>=d.QuietAfter)
            {
                d.QuietAfter=GameMain.gameTick+300;
                if(!Quiet(f)) return false;
                d.EndPending=false;
                Debug.Log("DSP Layout Planner site search: fog end planet="+f.planetId+" last="+d.Last+" tick="+GameMain.gameTick);
                return true;
            }
            return false;
        }

        // Before the removal handlers retire the paid receipt. Never let a
        // notification interrupt native destruction or depend on the voice UI.
        [HarmonyPatch(typeof(PlanetFactory),"BeforeKillObject")]
        private static class Loss
        {
            // The record of the campaign retires the receipt on the same event.
            [HarmonyPriority(Priority.First)]
            private static void Prefix(PlanetFactory __instance,int objId)
            {
                try
                {
                    var f=__instance;
                    if(f==null || f.gameData!=GameMain.data || objId<=0 || objId>=f.entityCursor ||
                        f.entityPool==null || objId>=f.entityPool.Length || f.entityPool[objId].id!=objId) return;
                    if(EnemyGround.Active)
                    {
                        var alarm=danger.GetOrCreateValue(f);
                        bool own=!FactoryStock.Foreign(f,objId);
                        alarm.Hit(GameMain.gameTick,f.entityPool[objId].pos,own);
                        if(!own) { EnemyGround.Note(f,"skip","foreign loss ignored"); return; }
                        alarm.Item=f.entityPool[objId].protoId;
                        FactoryStock.EnemyLoss(f,objId);
                        return;
                    }
                    if(FactoryStock.Foreign(f,objId)) return;
                    var d=danger.GetOrCreateValue(f);
                    d.Item=f.entityPool[objId].protoId;
                    d.Until=GameMain.gameTick+10800;
                }
                catch(Exception) { }
            }
        }

        internal static bool WaitAfterLoss(PlanetFactory f,long tick)
        {
            Danger d;
            if(f==null || !danger.TryGetValue(f,out d) || EnemyGround.Active && f.planet==null) return false;
            bool wait=tick<d.Until && d.Until-tick<=10800;
            if(wait!=d.Paused)
            {
                d.Paused=wait;
                if(!EnemyGround.Active) CompanionNews.Tell(wait ? (d.Item>0 ? "enemy.hit" : "enemy.attack") : "enemy.end",d.Item,1,f.planetId);
                else if(!wait && d.LastOwn>=0 && tick-d.LastOwn<10800 && f.planet!=null)
                    Debug.Log("DSP Layout Planner site search: fog budget reached planet="+f.planetId+" tick="+tick);
                else if(wait && d.Item==0) CompanionNews.Tell("enemy.attack",place:f.planetId);
                UnityEngine.Debug.Log("DSP Layout Planner site search: fog wait="+wait+" tick="+tick+" planet="+f.planetId+" item="+d.Item);
                if(!wait) { d.Item=0; d.Until=0; }
            }
            return wait;
        }

        // Stop before MoveToOrder and drone dispatch, including recovery jobs.
        [HarmonyPatch(typeof(Companion),"TickWork")]
        private static class UnderFire
        {
            private static bool Prefix(Companion __instance,long tick)
            {
                var body=__instance.Body;
                if(body==null || body.mecha==null) return false;
                var f=body.factory;
                if(f==null || body.sailing) return body.isAlive;
                var d=danger.GetOrCreateValue(f);
                // Wounds from another planet are no attack on this one.
                if(tick-d.Seen>60) d.Health=body.mecha.hp;
                d.Seen=tick;
                if(EnemyGround.Active)
                {
                    if(d.Health>body.mecha.hp) d.Hit(tick,body.position,true);
                    if(!body.isAlive) { d.Health=body.mecha.hp; return false; }
                }
                else if(!body.isAlive || d.Health>body.mecha.hp) d.Until=tick+10800;
                d.Health=body.mecha.hp;
                return d.Until==0 || !WaitAfterLoss(f,tick);
            }
        }

        // The owner's paid target stays foreign even while our drone is in flight.
        // Only the native target filters consult this short-lived set.
        private static readonly ConditionalWeakTable<PlanetFactory,HashSet<int>> flights=
            new ConditionalWeakTable<PlanetFactory,HashSet<int>>();

        private static bool Flying(PlanetFactory f,int id)
        {
            HashSet<int> ids;
            if(f==null || !flights.TryGetValue(f,out ids)) return false;
            lock(ids) return ids.Contains(id);
        }

        internal static bool PlayerPlan(PlanetFactory f,int id)
        {
            if(f==null || f.prebuildPool==null || id<=0 || id>=f.prebuildCursor || id>=f.prebuildPool.Length ||
                f.prebuildConnPool==null || id>=f.prebuildConnPool.Length/16 || f.entityPool==null) return false;
            var g=f.prebuildPool[id];
            if(g.id!=id || g.isDestroyed || g.ruinId!=0 || g.itemRequired<0 || g.protoId<=0 || g.protoId==1131 ||
                !ItemProto.constructableIdHash.Contains(g.protoId) || Owned(f,id)) return false;
            var item=LDB.items.Select(g.protoId);
            var model=g.modelIndex>0 ? LDB.models.Select(g.modelIndex) : null;
            return item!=null && item.IsEntity && item.prefabDesc!=null && model!=null && model.prefabDesc!=null &&
                (g.paramCount<=0 || g.parameters!=null && g.parameters.Length>=g.paramCount);
        }

        internal sealed class Plan
        {
            internal int Id,Item,Due,Failures,LastLeft;
            internal string Failure;
            internal UnityEngine.Vector3 At;
            internal long Arrival;
            internal bool Removed,Stacked;

            internal bool Live(PlanetFactory f)
            {
                return !Removed && PlayerPlan(f,Id) && f.prebuildPool[Id].protoId==Item && f.prebuildPool[Id].pos.Equals(At);
            }

            private int End(PlanetFactory f,int slot)
            {
                bool output; int other,port;
                f.ReadObjectConn(-Id,slot,out output,out other,out port);
                if(other>0 && (f.entityPool==null || other>=f.entityCursor || other>=f.entityPool.Length ||
                    f.entityPool[other].id!=other)) return -1;
                return other;
            }

            internal bool Supported(PlanetFactory f)
            {
                var desc=LDB.items.Select(Item).prefabDesc;
                if(desc.isInserter) return End(f,0)>0 && End(f,1)>0;
                if(desc.isBelt) return true;
                int below=End(f,LabStack.BottomSlot);
                if(below!=0) Stacked=true;
                if(desc.isLab && (End(f,LabStack.TopSlot)>0 || below>0 && (f.entityPool[below].labId<=0 ||
                    LabStack.BaseEntity(f,below)<=0))) return false;
                return (!Stacked || below>0) &&
                    (desc.addonType!=EAddonType.Storage || End(f,0)>0);
            }

            internal bool Free(PlanetFactory f)
            {
                return Live(f) && !f.prebuildPool[Id].builderLaunched && f.prebuildPool[Id].builderModuleId==0;
            }

            private void PruneTarget(PlanetFactory f,ConstructionModuleComponent module)
            {
                if(module!=null && module.buildTargets!=null)
                    module.RemoveBuildTarget(f.prebuildPool,Id,f.gameData.history.constructionDroneMovement);
            }

            internal bool EnemyNear(PlanetFactory f)
            {
                return EnemyGround.Active && Unsafe(f,At) || Due>0 && Live(f) && f.HasEnemyBuildingNear(-Id);
            }

            internal bool Claim(Player worker)
            {
                var f=worker.factory;
                if(EnemyGround.Active && Unsafe(f,At)) return false;
                if(!Free(f) || !Supported(f) || f.prebuildPool[Id].itemRequired!=Due || worker==f.gameData.mainPlayer ||
                    worker.package==f.gameData.mainPlayer.package) return false;
                var ids=flights.GetOrCreateValue(f);
                lock(ids) if(!ids.Add(Id)) return false;
                bool sent=false;
                try
                {
                    int count=f.prebuildPool[Id].itemRequired;
                    if(count==0)
                    {
                        // A queued secondary stop has no builderModuleId yet.
                        PruneTarget(f,f.gameData.mainPlayer.mecha.constructionModule);
                        var modules=f.constructionSystem.constructionModules;
                        if(modules!=null) for(int i=1;i<modules.cursor;i++)
                        {
                            var m=modules.buffer[i];
                            if(m!=null && m.id==i) PruneTarget(f,m);
                        }
                    }
                    else
                    {
                        if(EnemyNear(f)) return false;
                        int item=Item,inc,required=count;
                        if(worker.package.GetItemCount(item)<count) return false;
                        worker.package.TakeTailItems(ref item,ref count,out inc);
                        if(count!=required || item!=Item || !Free(f) || f.prebuildPool[Id].itemRequired!=count)
                        {
                            int unused;
                            if(count>0) worker.package.AddItemStacked(item,count,inc,out unused);
                            return false;
                        }
                        f.prebuildPool[Id].itemRequired-=count;
                        f.DeterminePrebuildWarning(Id);
                        f.NotifyPrebuildChange(Id,3);
                        if(!Free(f)) return false;
                        f.AlterPrebuildModelState(Id);
                        // AddBuildTargetToModules is deferred until release.
                    }
                    return sent=Free(f) && Flying(f,Id);
                }
                finally { if(!sent) Release(f,true); }
            }

            internal void Release(PlanetFactory f,bool restore)
            {
                HashSet<int> ids;
                if(f==null || !flights.TryGetValue(f,out ids)) return;
                lock(ids) if(!ids.Remove(Id)) return;
                if(restore && f.gameData==GameMain.data && f.gameData!=null && PlayerPlan(f,Id) &&
                    !f.prebuildPool[Id].builderLaunched && f.prebuildPool[Id].builderModuleId==0 &&
                    f.prebuildPool[Id].itemRequired==0 && f.constructionSystem!=null &&
                    f.gameData.localPlanet==f.planet && f.planet!=null && f.planet.factoryLoaded)
                    f.constructionSystem.AddBuildTargetToModules(Id,ref f.prebuildPool[Id].pos);
            }
        }

        // PlayerStock normally fences off items owed to the person's blueprints.
        // During this exact shelf withdrawal the goods are for those blueprints.
        // All other limits (surplus, orders, reach and live capacity) still apply.
        [ThreadStatic] private static MallStock.Box requested;
        [ThreadStatic] private static int requestedCount;
        [HarmonyPatch(typeof(PlayerStock),"BlueprintFree")]
        private static class ForPlans
        {
            private static bool Prefix(PlanetFactory f,int item,ref int __result)
            {
                if(requested==null || requested.Item!=item || !AutomationActor.IsCompanion ||
                    AutomationActor.Current.factory!=f) return true;
                __result=requestedCount;
                return false;
            }
        }

        internal static int Fetch(Player worker,MallStock.Box box,int count)
        {
            var before=requested;
            int prior=requestedCount;
            try
            {
                requested=box;
                requestedCount=Math.Max(1,count);
                return count==0 ? PlayerStock.ShelfPickup(worker.factory,box) : PlayerStock.TakeShelf(worker,box,count);
            }
            finally { requested=before; requestedCount=prior; }
        }

        private static bool NativeTarget(PlanetFactory f,int id)
        {
            try { return !Owned(f,id) && !Flying(f,id); }
            catch(Exception ex) { Companion.HookFailure("drone target",ex); return true; }
        }

        [HarmonyPatch(typeof(ConstructionSystem), "AddBuildTargetToModules")]
        private static class NewTarget
        {
            private static bool Prefix(ConstructionSystem __instance, int objectId)
            {
                return NativeTarget(__instance.factory,objectId);
            }
        }

        [HarmonyPatch(typeof(ConstructionModuleComponent), "SearchBuildTargets")]
        private static class Search
        {
            private static void Prefix(PlanetFactory factory, out PlanetFactory __state)
            {
                __state = searching;
                searching = factory;
            }
            private static void Finalizer(PlanetFactory __state) { searching = __state; }
        }

        [HarmonyPatch(typeof(ConstructionModuleComponent), "InsertTmpBuildTarget")]
        private static class Candidate
        {
            private static bool Prefix(int objectId) { return searching == null || NativeTarget(searching,objectId); }
        }

        // Old saves may contain a queued target even before the first search.
        // Let already airborne drones return normally, and use the native queue
        // removal operation so grouped trips keep their human-owned targets.
        [HarmonyPatch(typeof(ConstructionSystem), "BeforeGameTick")]
        private static class Resume
        {
            private static void Prefix(ConstructionSystem __instance)
            {
                try { RestoreTargets(__instance); }
                catch(Exception ex) { Companion.HookFailure("drone restore",ex); }
            }

            private static void RestoreTargets(ConstructionSystem __instance)
            {
                var f = __instance.factory;
                Ledger ledger;
                if (f == null || f.planet == null || f.gameData == null || !ledgers.TryGetValue(f.gameData, out ledger)) return;
                lock (ledger)
                    if (!ledger.Restored.Remove(f.planet.id)) return;
                var player = __instance.player;
                if (player != null && player.factory == f) Prune(f, player.mecha.constructionModule);
                var bases = __instance.constructionModules;
                if (bases != null)
                    for (int i = 1; i < bases.cursor; i++)
                    {
                        var module = bases.buffer[i];
                        if (module != null && module.id == i) Prune(f, module);
                    }
            }
        }

        internal static void Prune(PlanetFactory f, ConstructionModuleComponent module)
        {
            // RemoveBuildTarget shifts a group before reinserting its neighbours.
            // InsertBuildTarget assumes 30 groups of four and divides by droneCount.
            if (module == null || module.buildTargets == null || module.buildTargets.Length!=120 ||
                module.droneCount<=0 || f==null || f.gameData==null || f.gameData.history==null) return;
            int movement=f.gameData.history.constructionDroneMovement;
            if(movement<1 || movement>4) return;
            var ids = new HashSet<int>();
            foreach (var target in module.buildTargets)
                if (Owned(f, target.objectId) && !f.prebuildPool[target.objectId].builderLaunched)
                    ids.Add(target.objectId);
            if(ids.Count==0) return;
            var before=(ConstructTarget[])module.buildTargets.Clone();
            int total=module.buildTargetTotalCount;
            try
            {
                foreach (int id in ids) module.RemoveBuildTarget(f.prebuildPool,id,movement);
            }
            catch(Exception ex)
            {
                Array.Copy(before,module.buildTargets,before.Length);
                module.buildTargetTotalCount=total;
                Companion.HookFailure("drone queue",ex);
            }
        }
    }
}
