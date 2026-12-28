using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

namespace DspLayoutPlanner
{
    // The order outlives both the partial and final launch controllers.
    internal sealed class LaunchContext
    {
        internal static bool EnableOverlap = true, EnableScale = true, EnableStretch = true;
        internal readonly bool Overlap=EnableOverlap, Scale=EnableScale, Stretch=EnableScale && EnableStretch;
        internal int Target(int type) { return !Scale ? 1 : type==2312 ? (Stretch ? 4 : 3) : (Stretch ? 18 : 15); }
        internal double Rate(int type) { return !Scale ? (type==2312 ? 4 : 10) :
            type==2312 ? (Stretch ? 15 : 12) : (Stretch ? 180 : 150); }

        internal GameData Game;
        internal PlanetData Home;
        internal StarData Star;
        private PlanetFactory factory;
        internal FullSpherePlan Plan;
        internal DysonSphereLayer Layer;
        internal long Revision;
        internal int LayerId;
        internal float Radius;
        private int starId, homeId, structure, cells, panels;
        private byte[] digest;
        internal string Conflict { get; private set; }
        internal bool Parked { get { return Conflict!=null; } }
        internal bool MayRequote { get { return Layer==null && Receipts.Count==0 && ForecastOnly; } }
        private object[] nodes,frames,shells;
        private bool redrewLayer,redrewParts,waiting;
        internal bool ReviewDue { get { return Parked && GameMain.gameTick>=nextReview; } }
        private long nextReview;
        private int expectedNodes,expectedFrames,expectedShells;
        internal bool WasPlaced { get { return Layer!=null || Receipts.Count!=0 || expectedNodes>0; } }

        internal void SaveBand(BlockRecord root)
        {
            var band=root.Add("band",expectedNodes,expectedFrames,expectedShells,redrewLayer ? 1 : 0,redrewParts ? 1 : 0);
            var adjusted=Receipts.Values.Where(x=>x.Adjusted).Select(x=>x.Entity).ToArray();
            if(adjusted.Length>0) band.Add("aim",adjusted);
        }
        internal void LoadBand(BlockRecord band)
        {
            if(band==null) return;
            if(band.I.Length!=5 || band.I.Any(n=>n<0 || n>100000)) { BlockRecord.Drop("band"); return; }
            expectedNodes=band.I[0]; expectedFrames=band.I[1]; expectedShells=band.I[2];
            redrewLayer=band.I[3]!=0; redrewParts=band.I[4]!=0;
            var aim=band.Get("aim");
            if(aim!=null) foreach(int id in aim.I)
            {
                Receipt x;
                if(Receipts.TryGetValue(id,out x) && x.Type==2311) x.Adjusted=true;
            }
        }
        internal void Renew()
        {
            waiting=redrewLayer=redrewParts=false;
            Conflict=null;
            nextReview=0;
        }

        internal void Suspend(int id)
        {
            if (Parked) return;
            string cue="launch.wait";
            Conflict="발사 대기 · 다이슨 레이어와 궤도를 다시 확인합니다.";
            if(WasPlaced && Game!=null && Star!=null && Game.dysonSpheres!=null && Star.index>=0 &&
                Star.index<Game.dysonSpheres.Length)
            {
                var sphere=Game.dysonSpheres[Star.index];
                var live=sphere==null ? null : sphere.GetLayer(LayerId);
                if(live==null || Layer!=null && live!=Layer || live.orbitRadius!=Radius ||
                    Layer==null && !FullSpherePlan.HasPlanMarker(live))
                {
                    cue="launch.missing";
                    Conflict="레이어가 사라졌습니다. 창에서 스피어 목표를 다시 주면 새로 그립니다.";
                }
                else if(!MembersIntact(live))
                {
                    cue="launch.missing";
                    Conflict="노드, 프레임 또는 패널이 빠졌습니다. 창에서 스피어 목표를 다시 주면 채웁니다.";
                }
            }
            if(!waiting)
            {
                var sky=Game!=null && Star!=null && Game.dysonSpheres!=null && Star.index>=0 &&
                    Star.index<Game.dysonSpheres.Length ? Game.dysonSpheres[Star.index] : null;
                if(!WasPlaced && sky!=null && Pinned && sky.layersSorted!=null && sky.CheckLayerRadius(Radius)==-1)
                    cue="launch.overlap";
                else if(!WasPlaced && (!Pinned || sky!=null && sky.layersIdBased!=null && sky.QueryLayerId()<=0))
                    cue="launch.orbit";
                CompanionNews.Tell(cue,0,id);
            }
            waiting=true;
            ++Revision;
        }

        // Keep actual registered members. A subset of the plan can still be
        // legal geometry after a deletion, but it is no longer our last band.
        private bool MembersIntact(DysonSphereLayer layer)
        {
            if (nodes==null) return expectedNodes<=layer.nodePool.Take(layer.nodeCursor).Count(n=>n!=null && n.id>0) &&
                expectedFrames<=layer.framePool.Take(layer.frameCursor).Count(n=>n!=null && n.id>0) &&
                expectedShells<=layer.shellPool.Take(layer.shellCursor).Count(n=>n!=null && n.id>0);
            for (int i=1;i<nodes.Length;i++) if (nodes[i]!=null && (i>=layer.nodeCursor ||
                layer.nodePool[i]!=nodes[i] || layer.nodePool[i].id!=i)) return false;
            for (int i=1;i<frames.Length;i++) if (frames[i]!=null && (i>=layer.frameCursor ||
                layer.framePool[i]!=frames[i] || layer.framePool[i].id!=i)) return false;
            for (int i=1;i<shells.Length;i++) if (shells[i]!=null && (i>=layer.shellCursor ||
                layer.shellPool[i]!=shells[i] || layer.shellPool[i].id!=i)) return false;
            return true;
        }

        internal void RememberBand()
        {
            if (Layer==null) return;
            nodes=new object[Layer.nodeCursor]; frames=new object[Layer.frameCursor]; shells=new object[Layer.shellCursor];
            for (int i=1;i<nodes.Length;i++) if (Layer.nodePool[i]!=null && Layer.nodePool[i].id==i) nodes[i]=Layer.nodePool[i];
            for (int i=1;i<frames.Length;i++) if (Layer.framePool[i]!=null && Layer.framePool[i].id==i) frames[i]=Layer.framePool[i];
            for (int i=1;i<shells.Length;i++) if (Layer.shellPool[i]!=null && Layer.shellPool[i].id==i) shells[i]=Layer.shellPool[i];
            expectedNodes=nodes.Count(n=>n!=null);
            expectedFrames=frames.Count(n=>n!=null);
            expectedShells=shells.Count(n=>n!=null);
        }

        internal bool Pinned { get { return digest!=null; } }
        // A procurement planner can quote an empty orbit without installing the
        // sphere job on the companion. Loaded pins and physical claims are durable.
        internal bool ForecastOnly;
        internal bool Persistent { get { return Pinned && (!ForecastOnly || Layer!=null || Receipts.Count!=0 || staged.Count!=0); } }
        private const int Limit=4096;

        internal sealed class Receipt
        {
            internal int Entity,Type,Model,Component,Arm,Belt,Ammo,Source,Orbit,PriorOrbit;
            internal bool PriorAuto, Released, Quarantined, Tracking, Adjusted;
            internal Vector3 Position;
        }
        internal readonly SortedDictionary<int,Receipt> Receipts=new SortedDictionary<int,Receipt>();
        // A forecast with active receipts must own a real layer. Keep paid
        // cold pads separate until the first legal node latitude is reached.
        private readonly SortedDictionary<int,Receipt> staged=new SortedDictionary<int,Receipt>();
        internal IEnumerable<Receipt> ColdPads { get { return staged.Values; } }
        private bool legacyReceipts;

        internal static PlanetData CanonicalPlanet(PlanetData view)
        {
            if (view==null || view.factory==null || view.factory.planet==null) return view;
            var planet=view.factory.planet;
            return view.id==planet.id && view.star==planet.star && view.factory==planet.factory ? planet : null;
        }

        private bool MatchesHome(GameData game,PlanetData planet)
        {
            return game!=null && game==Game && planet!=null && planet==Home && planet.id==homeId &&
                planet.star==Star && Star!=null && Star.id==starId && planet.factory==factory &&
                factory!=null && factory.planet==Home && factory.gameData==Game;
        }

        internal int SaveHome(GameData game,int planet,bool holdsBase)
        {
            if (planet==homeId) return homeId;
            // Only a live, independently verified base can override an expedition location.
            if (!holdsBase || game==null || game.galaxy==null ||
                !MatchesHome(game,game.galaxy.PlanetById(homeId)))
                throw new InvalidDataException("Invalid launch pin");
            return homeId;
        }

        internal void Bind(GameData game,PlanetData home)
        {
            home=CanonicalPlanet(home);
            if (game==null || GameMain.data!=game || home==null || home.id<=0 || home.star==null || home.star.id<=0 ||
                home.factory==null || home.factory.planet!=home || home.factory.gameData!=game ||
                game.galaxy!=null && game.galaxy.PlanetById(home.id)!=home ||
                Game!=null && !MatchesHome(game,home) ||
                Pinned && (homeId!=home.id || starId!=home.star.id))
                throw new InvalidOperationException("Sphere order home changed");
            Game=game; Home=home; Star=home.star; factory=home.factory;
            homeId=home.id; starId=Star.id;
            if(sky!=null && padOrbits==null) BindSky(game.dysonSpheres[Star.index]);
            if (Pinned) DysonForecast.RestorePin(this);
            legacyReceipts=false;
        }

        private byte[] Hash(FullSpherePlan p)
        {
            using (var buffer=new MemoryStream())
            using (var w=new BinaryWriter(buffer))
            using (var sha=System.Security.Cryptography.SHA256.Create())
            {
                w.Write(starId); w.Write(homeId); w.Write(LayerId); w.Write(Radius);
                w.Write(p.Structure); w.Write(p.Cells); w.Write(p.Positions.Length);
                foreach (var v in p.Positions) { w.Write(v.x); w.Write(v.y); w.Write(v.z); }
                w.Write(p.Edges.Length);
                foreach (var e in p.Edges) { w.Write(e.Key); w.Write(e.Value); }
                w.Write(p.Faces.Length);
                foreach (var f in p.Faces) { w.Write(f.Length); foreach (int i in f) w.Write(i); }
                return sha.ComputeHash(buffer.ToArray());
            }
        }
        internal void Pin(float radius,int id,FullSpherePlan plan,DysonSphereLayer layer)
        {
            if (plan==null || layer==null && Receipts.Count>0 || layer!=null && (layer.id!=id || layer.orbitRadius!=radius ||
                layer.dysonSphere.starData!=Star || !plan.Owns(layer)) || Layer!=null && Layer!=layer)
                throw new InvalidOperationException("Sphere ownership changed");
            if (!Pinned)
            {
                Radius=radius; LayerId=id; structure=plan.Structure; cells=plan.Cells;
                panels=plan.Faces.Length; digest=Hash(plan);
            }
            else
            {
                // Early v11 forecasts used slot 1 before native sphere creation.
                // Verify the old digest before migrating an unbuilt, unclaimed pin.
                bool migrate=legacyReceipts && LayerId==1 && id==2 && layer==null &&
                    Receipts.Count==0 && Game.dysonSpheres[Star.index]==null;
                if (Radius!=radius || LayerId!=id && !migrate)
                    throw new InvalidDataException("Sphere order no longer matches the original geometry");
                if (migrate) LayerId=id;
                // Another processor or runtime rounds the same coordinates
                // differently. The layer in the sky has already been compared
                // with this plan above, so the saved figures follow it.
                var current=Hash(plan);
                if (structure!=plan.Structure || cells!=plan.Cells || panels!=plan.Faces.Length || !digest.SequenceEqual(current))
                {
                    UnityEngine.Debug.Log("DSP Layout Planner site search: sphere pin renewed layer="+id+" placed="+(layer!=null)+
                        " structure="+structure+">"+plan.Structure+" cells="+cells+">"+plan.Cells);
                    structure=plan.Structure; cells=plan.Cells; panels=plan.Faces.Length;
                    digest=current;
                }
            }
            Plan=plan; Layer=layer;
            if (layer!=null && nodes==null && MembersIntact(layer)) RememberBand();
            if (layer!=null && staged.Count!=0)
            {
                foreach(var x in staged.Values) Receipts.Add(x.Entity,x);
                staged.Clear();
                VerifyFeeds();
                ++Revision;
            }
        }
        internal void Check(DysonSphere sphere)
        {
            if (!MatchesHome(GameMain.data,CanonicalPlanet(AutomationActor.Planet)) || AutomationActor.Star!=Star ||
                AutomationActor.IsCompanion && CanonicalPlanet(AutomationActor.Current.planetData)!=Home ||
                Game.dysonSpheres==null || Star.index<0 || Star.index>=Game.dysonSpheres.Length ||
                Game.dysonSpheres[Star.index]!=sphere || sphere!=null && sphere.starData!=Star ||
                Layer!=null && (sphere==null || sphere.GetLayer(LayerId)!=Layer || Layer.orbitRadius!=Radius ||
                    Plan==null || !MembersIntact(Layer) || !Plan.Owns(Layer)))
            { Suspend(LayerId); return; }
            if (padOrbits!=null && !padOrbits()) { Suspend(LayerId); return; }
            if (Layer==null && Pinned && sphere!=null && !WasPlaced &&
                (sphere.QueryLayerId()!=LayerId || sphere.CheckLayerRadius(Radius)!=0))
                DysonForecast.MovePin(this,sphere);
        }

        internal void Repin(float radius,int id,FullSpherePlan plan)
        {
            Layer=null; nodes=frames=shells=null;
            expectedNodes=expectedFrames=expectedShells=0;
            Plan=plan; Radius=radius; LayerId=id;
            structure=plan.Structure; cells=plan.Cells; panels=plan.Faces.Length;
            digest=Hash(plan);
            ++Revision;
            CompanionNews.Tell("launch.layer",0,id);
        }

        internal bool Reconsider()
        {
            long tick=GameMain.gameTick;
            if(!Parked || tick<nextReview && nextReview-tick<=600) return false;
            nextReview=tick+600;
            if(!AtHome(AutomationActor.Current) || Game.dysonSpheres==null ||
                Star.index<0 || Star.index>=Game.dysonSpheres.Length) return false;
            var sphere=Game.dysonSpheres[Star.index];
            if(sphere!=null && sphere.starData!=Star || sky!=null && (sphere==null || !SkyIntact(sphere.swarm))) return false;
            if(sky!=null) BindSky(sphere);
            int slot=LayerId;
            bool moved=false;
            try
            {
                if(WasPlaced)
                {
                    if(sphere==null || !Game.history.dysonSphereSystemUnlocked ||
                        !Game.history.dysonSphereLayerPanelUnlocked) return false;
                    int latitude=Mathf.RoundToInt(Game.history.dysonNodeLatitude);
                    var live=sphere.GetLayer(LayerId);
                    if(live==null || live.orbitRadius!=Radius || Layer!=null && live!=Layer ||
                        Layer==null && !FullSpherePlan.HasPlanMarker(live))
                    {
                        if(redrewLayer || !DysonForecast.Redraw(this,sphere,latitude)) return false;
                        redrewLayer=moved=true;
                    }
                    else
                    {
                        if(Plan==null) Plan=DysonForecast.PlanAt(Radius,LayerId);
                        if(!Plan.HasNodesAt(latitude)) return false;
                        if(!MembersIntact(live))
                        {
                            if(redrewParts || Layer!=live && !Plan.Owns(live)) return false;
                            Plan.PlaceLatitude(live,latitude);
                            redrewParts=true;
                        }
                        if(!Plan.Owns(live)) return false;
                        Layer=live;
                        RememberBand();
                    }
                }
                Conflict=null;
                DysonForecast.RestorePin(this);
                if(Parked) return false;
                waiting=false;
                ++Revision;
                if(!moved && slot==LayerId) CompanionNews.Tell("launch.layer",0,LayerId);
                return true;
            }
            catch(InvalidOperationException) { Suspend(LayerId); return false; }
        }
        internal bool AtHome(Player worker)
        {
            return AutomationActor.IsCompanion && worker!=null && MatchesHome(GameMain.data,CanonicalPlanet(worker.planetData)) &&
                GameMain.history==Game.history &&
                !GameMain.isPaused && AutomationActor.Current==worker && worker.isAlive && !worker.sailing &&
                !InterplanetaryFlight.LandingPending(worker) && worker.factory==factory &&
                AutomationActor.Planet==Home && AutomationActor.Star==Star && PhaseAState.HasController(worker,Game) &&
                !worker.controller.actionBuild.active && worker.inhandItemId==0;
        }

        private static bool Positive(float value) { return value>0 && !float.IsInfinity(value); }
        internal static LaunchContext Read(BinaryReader reader,int expectedHome)
        {
            int length=reader.ReadInt32();
            if (length<65 || length>1048576 || length>reader.BaseStream.Length-reader.BaseStream.Position)
                throw new InvalidDataException("Invalid launch block length");
            using (var r=new BinaryReader(new MemoryStream(reader.ReadBytes(length),false)))
            {
                byte format=r.ReadByte();
                if (format!=1 && format!=2 && format!=3 && format!=4 && format!=5) throw new InvalidDataException("Unknown launch block");
                var c=new LaunchContext { legacyReceipts=format==1, starId=r.ReadInt32(), homeId=r.ReadInt32(), LayerId=r.ReadInt32(),
                    Radius=r.ReadSingle(), structure=r.ReadInt32(), cells=r.ReadInt32(), panels=r.ReadInt32(),
                    digest=r.ReadBytes(32) };
                int count=r.ReadInt32(), last=0;
                if (c.starId<=0 || c.homeId<=0 || c.homeId!=expectedHome || c.LayerId<1 || c.LayerId>10 ||
                    !Positive(c.Radius) || c.structure<=0 || c.cells<=0 || c.panels<=0 || count<0 || count>Limit ||
                    (format==5 ? length<99+53*count : length!=65+53*count) || c.digest.All(b=>b==0)) throw new InvalidDataException("Invalid launch pin");
                int cold=format==5 ? r.ReadByte() : format==3 ? 1 : 0;
                if(cold>1 || cold==1 && count==0) throw new InvalidDataException("Invalid pad state");
                var components=new HashSet<long>();
                var claims=new HashSet<int>();
                for (int i=0;i<count;i++)
                {
                    var x=new Receipt {Entity=r.ReadInt32(),Type=r.ReadInt32(),Model=r.ReadInt32(),Component=r.ReadInt32(),
                        Arm=r.ReadInt32(),Belt=r.ReadInt32(),Ammo=r.ReadInt32(),Source=r.ReadInt32(),Orbit=r.ReadInt32(),
                        PriorOrbit=r.ReadInt32()};
                    byte flags=r.ReadByte();
                    x.PriorAuto=(flags&1)!=0;
                    x.Released=(flags&2)!=0;
                    x.Tracking=(flags&4)!=0;
                    x.Position=new Vector3(r.ReadSingle(),r.ReadSingle(),r.ReadSingle());
                    if (x.Entity<=last || x.Model<=0 || x.Component<=0 || flags>(format==1 ? 1 : format>=4 ? 7 : 3) ||
                        x.Tracking && (x.Type!=2311 || x.Orbit<=0 || x.Released || x.Arm==0) ||
                        x.Released && (x.Type!=2311 || x.Orbit!=x.PriorOrbit) || x.Arm<0 || x.Belt<0 ||
                        x.Source<0 || (x.Arm==0)!=(x.Belt==0) || x.Arm==0 && x.Source!=0 ||
                        x.Orbit<0 || x.Orbit>20 || x.PriorOrbit<0 || x.PriorOrbit>20 ||
                        (x.Type==2312 ? x.Ammo!=1503 || x.Orbit!=0 || x.PriorOrbit!=0 || x.PriorAuto :
                            x.Type!=2311 || x.Ammo!=1501) || !Positive(x.Position.sqrMagnitude) ||
                        !components.Add(((long)x.Type<<32)|(uint)x.Component) || !claims.Add(x.Entity) ||
                        x.Arm>0 && (!claims.Add(x.Arm) || !claims.Add(x.Belt)))
                        throw new InvalidDataException("Invalid launcher receipt");
                    if(cold==1)
                    {
                        if(x.Arm==0 || x.Orbit!=0 || x.Source==0 || x.Released)
                            throw new InvalidDataException("Invalid cold pad");
                        c.staged.Add(last=x.Entity,x);
                    }
                    else c.Receipts.Add(last=x.Entity,x);
                }
                if(format==5)
                {
                    c.ReadSky(r);
                    if(c.Receipts.Values.Any(x=>x.Orbit>c.sky.Length/4))
                        throw new InvalidDataException("Unknown pad orbit");
                }
                if (r.BaseStream.Position!=length) throw new InvalidDataException("Trailing launch bytes");
                return c;
            }
        }
        internal void Write(BinaryWriter writer)
        {
            var saved=staged.Count==0 ? Receipts : staged;
            if (!Pinned || saved.Count>Limit || staged.Count!=0 && Receipts.Count!=0) throw new InvalidDataException("Invalid launcher count");
            using (var b=new MemoryStream())
            using (var w=new BinaryWriter(b))
            {
                w.Write(65+53*saved.Count+(sky==null ? 0 : 2+8*sky.Length));
                w.Write((byte)(sky!=null ? 5 : staged.Count!=0 ? 3 : legacyReceipts && Home==null ? 1 : saved.Values.Any(x=>x.Tracking) ? 4 : 2)); w.Write(starId); w.Write(homeId);
                w.Write(LayerId); w.Write(Radius); w.Write(structure); w.Write(cells); w.Write(panels);
                w.Write(digest); w.Write(saved.Count);
                if(sky!=null) w.Write((byte)(staged.Count!=0 ? 1 : 0));
                foreach (var x in saved.Values)
                {
                    w.Write(x.Entity); w.Write(x.Type); w.Write(x.Model); w.Write(x.Component); w.Write(x.Arm);
                    w.Write(x.Belt); w.Write(x.Ammo); w.Write(x.Source); w.Write(x.Orbit); w.Write(x.PriorOrbit);
                    w.Write((byte)((x.PriorAuto ? 1 : 0) | (x.Released ? 2 : 0) | (x.Tracking ? 4 : 0)));
                    w.Write(x.Position.x); w.Write(x.Position.y); w.Write(x.Position.z);
                }
                if(sky!=null)
                {
                    w.Write((byte)(sky.Length/4));
                    foreach(double value in sky) w.Write(value);
                }
                b.Position=0;
                using (var check=new BinaryReader(b,System.Text.Encoding.UTF8,true)) Read(check,homeId);
                writer.Write(b.ToArray());
            }
        }

        internal void Forget(PlanetFactory f,int id)
        {
            if (Home==null || f!=Home.factory || id<=0) return;
            foreach(var x in staged.Values.Where(r=>r.Entity==id || r.Arm==id || r.Belt==id || r.Source==id).ToArray())
                staged.Remove(x.Entity);
            foreach (var x in Receipts.Values.Where(r=>r.Entity==id || r.Arm==id || r.Belt==id || r.Source==id).ToArray())
            {
                if (x.Entity==id) { Receipts.Remove(x.Entity); ++Revision; }
                else Quarantine(x);
            }
        }

        private void Quarantine(Receipt x)
        {
            if (x.Quarantined) return;
            x.Quarantined=true;
            ++Revision;
        }

        internal bool Valid(int id,int type)
        {
            Receipt x;
            if (!Receipts.TryGetValue(id,out x) || x.Type!=type || x.Quarantined) return false;
            var f=Home.factory;
            var sys=f.factorySystem;
            if (id<=0 || id>=f.entityCursor) return false;
            var e=f.entityPool[id];
            if (e.id!=id || e.protoId!=type || e.modelIndex!=x.Model || !e.pos.Equals(x.Position)) return false;
            int k=x.Component;
            if (type==2312)
            {
                if (e.siloId!=k || k>=sys.siloCursor) return false;
                var silo=sys.siloPool[k];
                if (silo.id!=k || silo.entityId!=id || silo.bulletId!=x.Ammo) return false;
            }
            else
            {
                if (e.ejectorId!=k || k>=sys.ejectorCursor) return false;
                var unit=sys.ejectorPool[k];
                if (unit.id!=k || unit.entityId!=id || unit.bulletId!=x.Ammo) return false;
                var sphere=Game==null || Star==null || Game.dysonSpheres==null || Star.index<0 ||
                    Star.index>=Game.dysonSpheres.Length ? null : Game.dysonSpheres[Star.index];
                var swarm=sphere==null ? null : sphere.swarm;
                int orbit=unit.orbitId;
                if(orbit!=0 && !Usable(swarm,orbit)) orbit=0;
                if(orbit>0 && sky!=null && orbit>sky.Length/4) SkyIntact(swarm);
                if(orbit!=x.Orbit || unit.autoOrbit!=(x.Tracking || x.Released && x.PriorAuto))
                {
                    x.Adjusted=orbit>0;
                    x.Orbit=x.PriorOrbit=orbit;
                    x.PriorAuto=unit.autoOrbit;
                    x.Tracking=false;
                    x.Released=true;
                    ++Revision;
                }
            }
            return ValidFeed(x);
        }
        private bool ValidFeed(Receipt x)
        {
            var f=Home.factory;
            var sys=f.factorySystem;
            int id=x.Entity;
            if (x.Arm==0) return true;
            if (x.Arm>=f.entityCursor || x.Belt>=f.entityCursor || x.Source>=f.entityCursor) return false;
            var arm=f.entityPool[x.Arm];
            var belt=f.entityPool[x.Belt];
            if (arm.id!=x.Arm || arm.inserterId<=0 || arm.inserterId>=sys.inserterCursor ||
                belt.id!=x.Belt || belt.beltId<=0 || belt.beltId>=f.cargoTraffic.beltCursor ||
                x.Source>0 && f.entityPool[x.Source].id!=x.Source) return false;
            var tap=sys.inserterPool[arm.inserterId];
            var segment=f.cargoTraffic.beltPool[belt.beltId];
            return segment.id==belt.beltId && segment.entityId==x.Belt && tap.id==arm.inserterId &&
                tap.entityId==x.Arm && !tap.bidirectional && tap.pickTarget==x.Belt && tap.insertTarget==id &&
                (tap.filter==0 || tap.filter==x.Ammo);
        }
        // Walk the paid row back to its actual outlet. Resolve a storage
        // export by its one-way filtered inserter, never by item ID alone.
        private bool SourceIntact(Receipt r)
        {
            if (r.Belt==0) return r.Source==0;
            var f=Home.factory;
            int belt=f.entityPool[r.Belt].beltId;
            var traffic=f.cargoTraffic;
            for (int n=0;n<=48 && belt>0 && belt<traffic.beltCursor;n++)
            {
                var segment=traffic.beltPool[belt];
                if (segment.id!=belt || segment.entityId<=0 || segment.entityId>=f.entityCursor ||
                    f.entityPool[segment.entityId].id!=segment.entityId || f.entityPool[segment.entityId].beltId!=belt)
                    return false;
                if (r.Source>0 && segment.entityId==r.Source) return true;
                if (segment.leftInputId!=0 || segment.rightInputId!=0) return false;
                if (segment.backInputId==0)
                {
                    if (r.Source<=0 || f.entityPool[r.Source].storageId<=0) return false;
                    var sys=f.factorySystem;
                    int found=0;
                    for (int i=1;i<sys.inserterCursor;i++)
                    {
                        var arm=sys.inserterPool[i];
                        if (arm.id!=i || arm.insertTarget!=segment.entityId) continue;
                        if (arm.bidirectional || arm.pickTarget!=r.Source || arm.filter!=0 && arm.filter!=r.Ammo)
                            return false;
                        ++found;
                    }
                    return found==1;
                }
                int before=segment.backInputId;
                if (before<1 || before>=traffic.beltCursor || traffic.beltPool[before].outputId!=belt) return false;
                belt=before;
            }
            return false;
        }
        internal void VerifyFeeds()
        {
            Reconcile();
            foreach (var x in Receipts.Values)
                if (!x.Quarantined && !SourceIntact(x)) Quarantine(x);
        }

        internal void Reconcile()
        {
            foreach (var x in Receipts.Values.Where(r=>!Valid(r.Entity,r.Type)).ToArray())
            {
                var f=Home.factory;
                var e=x.Entity>0 && x.Entity<f.entityCursor ? f.entityPool[x.Entity] : default(EntityData);
                if (e.id==x.Entity && e.protoId==x.Type && e.modelIndex==x.Model && e.pos.Equals(x.Position) &&
                    (x.Type==2312 ? e.siloId : e.ejectorId)==x.Component && (x.Quarantined || !ValidFeed(x)))
                { Quarantine(x); continue; }
                Receipts.Remove(x.Entity); ++Revision;
            }
        }
        internal void Commission(int id,int type,int arm,int belt,int source)
        {
            if (Receipts.ContainsKey(id) || staged.ContainsKey(id)) return;
            var f=Home.factory;
            var e=f.entityPool[id];
            var x=new Receipt {Entity=id, Type=type, Model=e.modelIndex, Position=e.pos, Arm=arm, Belt=belt,
                Source=source, Component=type==2312 ? e.siloId : e.ejectorId, Ammo=type==2312 ? 1503 : 1501};
            if (type==2311 && e.ejectorId>0 && e.ejectorId<f.factorySystem.ejectorCursor)
            {
                var unit=f.factorySystem.ejectorPool[e.ejectorId];
                x.PriorOrbit=x.Orbit=unit.orbitId;
                x.Released=x.PriorAuto=unit.autoOrbit;
            }
            if (x.Component<=0 || Receipts.Count>=Limit) throw new InvalidOperationException("Launcher unavailable");
            Receipts.Add(id,x);
            if (!Valid(id,type)) { Receipts.Remove(id); throw new InvalidOperationException("Unverified launcher"); }
            ++Revision;
        }
        internal static bool Usable(DysonSwarm swarm,int orbit)
        {
            return swarm!=null && swarm.orbits!=null && orbit>0 && orbit<=20 && orbit<swarm.orbitCursor &&
                orbit<swarm.orbits.Length && swarm.orbits[orbit].id==orbit && swarm.orbits[orbit].enabled;
        }
        private Func<bool> padOrbits;
        private double[] sky;
        private void ReadSky(BinaryReader r)
        {
            int count=r.ReadByte();
            if(count<1 || count>20 || r.BaseStream.Length-r.BaseStream.Position!=32*count)
                throw new InvalidDataException("Invalid orbit count");
            sky=new double[4*count];
            for(int k=0;k<sky.Length;k+=4)
            {
                double radius=sky[k]=r.ReadDouble(), x=sky[k+1]=r.ReadDouble(),
                    y=sky[k+2]=r.ReadDouble(), z=sky[k+3]=r.ReadDouble();
                if(!(radius>0 && radius<=float.MaxValue && Math.Abs(x*x+y*y+z*z-1)<.001))
                    throw new InvalidDataException("Invalid orbit geometry");
            }
        }
        private int enabledMask=-1;
        private bool SkyIntact(DysonSwarm swarm)
        {
            if(swarm==null || swarm.orbits==null || swarm.orbitCursor<2 || swarm.orbitCursor>21 ||
                swarm.orbits.Length<swarm.orbitCursor) return false;
            int size=4*(swarm.orbitCursor-1),mask=0;
            bool hadSky=sky!=null;
            bool changed=sky==null || sky.Length<size, usable=false;
            if(changed) Array.Resize(ref sky,size);
            for(int k=0;k<sky.Length;k+=4)
            {
                int i=k/4+1;
                bool present=i<swarm.orbitCursor && swarm.orbits[i].id==i;
                if(Usable(swarm,i)) { mask|=1<<(i-1); usable=true; }
                double radius=present ? swarm.orbits[i].radius : 1;
                double x=present ? swarm.orbits[i].up.x : 0, y=present ? swarm.orbits[i].up.y : 1,
                    z=present ? swarm.orbits[i].up.z : 0;
                if(sky[k]!=radius || sky[k+1]!=x || sky[k+2]!=y || sky[k+3]!=z) changed=true;
                sky[k]=radius; sky[k+1]=x; sky[k+2]=y; sky[k+3]=z;
            }
            changed|=enabledMask>=0 && mask!=enabledMask;
            enabledMask=mask;
            if(changed)
            {
                ++Revision;
                if(hadSky && usable) CompanionNews.Tell("launch.layer",0,LayerId);
            }
            return usable;
        }
        private void BindSky(DysonSphere sphere)
        {
            var swarm=sphere==null ? null : sphere.swarm;
            if(!SkyIntact(swarm)) { Suspend(LayerId); return; }
            padOrbits=()=>sphere.swarm==swarm && SkyIntact(swarm);
        }
        internal void PrepareSky(DysonSphere sphere)
        {
            Check(sphere);
            if(Parked || sphere==null || padOrbits!=null || !DysonLaunch.PadOrbit(sphere)) return;
            var swarm=sphere.swarm;
            if(swarm.orbitCursor!=2 || swarm.orbits[1].id!=1 || !swarm.orbits[1].enabled)
            { BindSky(sphere); return; }
            float radius=sphere.defOrbitRadius;
            sphere.QuerySwarmRadius(ref radius);
            for(int i=0;i<6 && sphere.CheckSwarmRadius(radius)==0;i++)
                if(swarm.NewOrbit(radius,Quaternion.Euler(90,60*i,0))<=0) break;
            int count=swarm.orbitCursor;
            if(count<=2) return;
            sky=new double[4*(count-1)];
            for(int i=1;i<count;i++)
            {
                int k=4*(i-1);
                var o=swarm.orbits[i];
                sky[k]=o.radius; sky[k+1]=o.up.x; sky[k+2]=o.up.y; sky[k+3]=o.up.z;
            }
            BindSky(sphere);
            PlanetaryFreight.BlockWorks.Log("automatic sky orbits="+(count-1));
        }
        internal void ParkPad(int id)
        {
            Receipt x;
            if(!Receipts.TryGetValue(id,out x)) return;
            if(x.Type==2311) Orbit(id,0,false);
            if(Layer!=null) return;
            Receipts.Remove(id);
            staged.Add(id,x);
        }
        internal void Recovered(PlanetFactory f,SavedWork job)
        {
            if (Home==null || f!=Home.factory || f.gameData!=Game || Layer==null || job.Planet!=Home.id ||
                !job.Parts.Any(p=>p.desc.isSilo || p.desc.isEjector) ||
                !job.Issued.All(i=>i) || job.Owners.Length!=job.Parts.Length ||
                !Enumerable.Range(0,job.Parts.Length).All(i=>job.Owners[i]>0 &&
                    ConstructionRecovery.Matches(f,job.Owners[i],job.Parts[i])) ||
                !ConstructionRecovery.RequiredConnections(f,job)) return;
            Check(Layer.dysonSphere);
            if (Parked) return;
            var input=job.Parts.FirstOrDefault(t=>t.input==null && t.inputObjId>0 &&
                (t.desc.isBelt || t.desc.isInserter && t.output!=null && t.output.desc.isBelt));
            for (int i=0;i<job.Parts.Length;i++)
            {
                var p=job.Parts[i];
                if (!p.desc.isSilo && !p.desc.isEjector) continue;
                int arm=Array.FindIndex(job.Parts,t=>t.desc.isInserter && t.output==p);
                if (arm<0) Commission(job.Owners[i],p.item.ID,0,0,0);
                else
                {
                    int belt=Array.IndexOf(job.Parts,job.Parts[arm].input);
                    int first=input==null ? Array.FindIndex(job.Parts,t=>t.desc.isBelt) : -1;
                    int head=input!=null ? input.inputObjId : first<0 ? 0 : job.Owners[first];
                    if (belt>=0 && job.Parts[belt].desc.isBelt && head>0)
                    {
                        Commission(job.Owners[i],p.item.ID,job.Owners[arm],job.Owners[belt],head);
                        Debug.Log("DSP Layout Planner site search: recovered launcher id="+job.Owners[i]+" head="+head);
                    }
                }
            }
        }
        internal void Orbit(int id,int orbit,bool release)
        {
            if (!Valid(id,2311)) return;
            var x=Receipts[id];
            var units=Home.factory.factorySystem.ejectorPool;
            if (release) orbit=x.PriorOrbit;
            var sphere=Game.dysonSpheres[Star.index];
            if(x.Adjusted && orbit>0 && sphere!=null)
            {
                if(Usable(sphere.swarm,x.PriorOrbit)) orbit=x.PriorOrbit;
                else x.Adjusted=false;
            }
            if (orbit>0 && (sphere==null || !Usable(sphere.swarm,orbit))) return;
            if (orbit>0 && sky!=null && orbit>sky.Length/4 && !SkyIntact(sphere.swarm)) return;
            x.Released=release || x.Adjusted && orbit>0;
            bool track=!release && orbit>0 && !x.Adjusted && x.Arm>0 && x.Source>0 &&
                Home.factory.entityPool[x.Source].beltId>0 && padOrbits!=null;
            if(track && x.Tracking) orbit=x.Orbit;
            x.Tracking=track;
            units[x.Component].autoOrbit=track || x.Released && x.PriorAuto;
            if (units[x.Component].orbitId!=orbit) units[x.Component].SetOrbit(orbit);
            x.Orbit=orbit;
        }
        internal long Loaded(int type)
        {
            int ammo=type==2312 ? 1503 : 1501;
            if (Receipts.Count==0) return 0;
            var sys=Home.factory.factorySystem;
            return PhaseCPolicy.Credit(Receipts.Values.Where(x=>x.Type==type && Valid(x.Entity,type))
                .Select(x=>new PhaseCPolicy.Load(Home.id,x.Entity,x.Ammo,x.Type,type==2312 ?
                    sys.siloPool[x.Component].bulletCount : sys.ejectorPool[x.Component].bulletCount,true)),
                Home.id,ammo,type);
        }
        internal struct Demand
        {
            internal long OpenSP,OpenCP,Flight,Free,PlanSP,PlanCP,LoadedR,LoadedE;
            internal int Longest,Nodes,Interval;
            internal bool Trusted;
        }
        private Demand cached;
        private long sampled=-1, revisionAtSample=-1;
        internal Demand ReadLaunchDemand()
        {
            if (Parked) return new Demand();
            long tick=GameMain.gameTick;
            int interval=GameMain.history.dysonNodeAbsorbInterval;
            if (tick==sampled && revisionAtSample==Revision && cached.Interval==interval) return cached;
            var value=SurveyDemand(interval,GameMain.history.solarSailLife);
            if (sampled>=0 && (tick<sampled || (value.OpenSP>0)!=(cached.OpenSP>0) ||
                (value.OpenCP>0)!=(cached.OpenCP>0) || interval!=cached.Interval ||
                (value.LoadedR>0)!=(cached.LoadedR>0) || (value.LoadedE>0)!=(cached.LoadedE>0))) ++Revision;
            sampled=tick; revisionAtSample=Revision;
            return cached=value;
        }

        internal Demand SurveyDemand(int interval,double life)
        {
            var value=new Demand { PlanSP=structure, PlanCP=cells, Interval=interval,
                LoadedR=Loaded(2312), LoadedE=Loaded(2311) };
            if (Layer!=null)
            {
                if(Layer.dysonSphere==null || Layer.dysonSphere.GetLayer(LayerId)!=Layer)
                { Suspend(LayerId); return value; }
                var p=FullSpherePlan.Read(Layer);
                value.PlanSP=LaunchSimulation.Uncommitted(structure-p.Built,p.OrderedRockets,0);
                value.PlanCP=LaunchSimulation.Uncommitted(cells-p.Absorbed,p.OrderedSails,0);
                value.OpenSP=LaunchSimulation.Uncommitted(p.Structure-p.Built,p.OrderedRockets,0);
                var sphere=Layer.dysonSphere;
                var swarm=sphere.swarm;
                if (swarm==null || interval<=0 || swarm.sailCount<0 || swarm.bulletPool==null || swarm.orbits==null ||
                    swarm.bulletCursor<1 || swarm.orbitCursor<1 || swarm.bulletCursor>swarm.bulletPool.Length ||
                    swarm.orbitCursor>swarm.orbits.Length) return value;
                long gross=swarm.sailCount, other=0, eligible=0, own=0;
                for (int i=1;i<swarm.bulletCursor;i++)
                {
                    var bullet=swarm.bulletPool[i];
                    int orbit=bullet.state;
                    if (bullet.id==i && orbit>0 && orbit<swarm.orbitCursor && swarm.orbits[orbit].id==orbit) ++gross;
                }
                bool disputed=false;
                foreach (var layer in sphere.layersIdBased)
                {
                    if (layer==null) continue;
                    for (int i=1;i<layer.nodeCursor;i++)
                    {
                        var n=layer.nodePool[i];
                        if (n==null || n.id!=i) continue;
                        if (layer!=Layer)
                        {
                            if(n.cpOrdered<0 || n.cpReqOrder!=0) disputed=true;
                            other+=n.cpOrdered;
                            continue;
                        }
                        if (n.cpOrdered<0 || n.cpReqOrder<0) return value;
                        own+=n.cpOrdered;
                        if (n.sp!=n.spMax || n.cpReqOrder==0) continue;
                        ++value.Nodes;
                        value.Longest=Math.Max(value.Longest,n.cpReqOrder);
                        eligible+=LaunchSimulation.SailHeadroom(n.cpReqOrder,n.cpOrdered,
                            life,interval)-n.cpOrdered;
                    }
                }
                if(disputed) { gross=own; other=0; }
                value.Trusted=own==p.OrderedSails && gross>=other+own && p.Cells-p.Absorbed>=own;
                if (value.Trusted)
                {
                    value.Free=Math.Min(p.Cells-p.Absorbed-own,gross-other-own);
                    value.Flight=own+value.Free;
                    value.OpenCP=PhaseCPolicy.OpenCells(p.Cells,p.Absorbed,own,eligible,gross,other);
                }
            }
            return value;
        }

        internal int Installed(int type)
        {
            return Receipts.Values.Count(x=>x.Type==type && Valid(x.Entity,type));
        }
    }

    internal sealed class DysonLaunch : IAutomaticConstruction, IInterplanetaryRun
    {
        private const int Silo = 2312;
        private const int Ejector = 2311;
        private const int Refill = 20;
        private readonly GameData game = GameMain.data;
        private readonly Player player = AutomationActor.Current;
        private readonly PlanetData planet = AutomationActor.Planet;
        private readonly PlanetFactory factory;
        private readonly FactoryExpansion mall;
        private long nextMall;
        private bool pairedFeedObserved;
        private int mallStage;
        private LaunchContext context;
        private long nextRecognition, lastPoll=-1, nextAdvance;
        private long pricedRevision=-1;
        internal Func<double,double,double,double,double> ResearchFinish;
        private bool partial;
        private readonly Dictionary<int,int> assigned=new Dictionary<int,int>();
        private readonly DysonSphere sphere;
        private readonly DysonSphereLayer targetLayer;
        private readonly List<SurfaceOutlet> supplies;
        private readonly Dictionary<int, long> foreignOreDemand;
        private readonly long plannedStructure, plannedCells;
        private bool scienceFrame;
        private long sciencePoints;
        private long StructureTarget { get { return scienceFrame ? sciencePoints : plannedStructure; } }
        private IAutomaticConstruction task;
        private IAutomaticConstruction expedition;
        private LaunchSite.Plan site;
        private LaunchSite pendingSite;
        private SurfaceWalk walk;
        private ConstructionRecovery salvage;
        private bool approachingLaunchSite;
        private Vector3? failedApproachSite;
        private long retryApproachAt;
        private long nextTick;
        private readonly LaunchWait rocketProgress = new LaunchWait(), sailProgress = new LaunchWait();
        private sealed class LaunchWait
        {
            private readonly LaunchSimulation.Progress clock=new LaunchSimulation.Progress();
            internal long Since=-1, Peak;
            private long received, moves, seen=-1;
            internal void Reset() { Since=-1; Peak=0; clock.Reset(); }
            internal long Observe(long tick,long delivered,long flight)
            {
                // A supply order or a flight keeps the launcher code away for a long time.
                if(Since>=0 && seen>=0 && tick-seen>600) { Since+=tick-seen; clock.Extend(tick-seen); }
                seen=tick;
                // Expiring sails and cancelled orders can oscillate without a new delivery.
                if(Since<0 || tick<Since || delivered!=received || delivered+flight>Peak)
                {
                    if(tick<Since) Reset();
                    if(delivered!=received || delivered+flight>Peak) moves++;
                    Since=tick;
                    received=delivered;
                    Peak=Math.Max(Peak,delivered+flight);
                }
                return moves;
            }
            internal bool Stalled(long tick,long demand,long grace)
            {
                if(demand<=0) Since=-1;
                return clock.Stalled(tick,demand,received,Peak-received,grace);
            }
        }
        private int launcherEntity, launcherItem, ammunition, selectedOrbit;
        private double supplyRate;
        private long supplyQuantity;
        private bool placingLauncher;
        private bool resumeAmmunition, continuousAmmunition;
        private readonly HashSet<int> attemptedImports = new HashSet<int>();
        private readonly HashSet<int> attemptedSupply = new HashSet<int>();
        private readonly LaunchFeed.Failures failedSites=new LaunchFeed.Failures();
        private PowerSimulation.Margin launcherDebt;
        private readonly HashSet<int> stalledLaunchers = new HashSet<int>();
        private readonly List<Bank> banks = new List<Bank>();
        private readonly StationRelay sharedInputs = new StationRelay(1503,1501);
        internal int RebalancedMaterials { get { return sharedInputs.Delivered; } }
        internal int ReleasedSails {get; private set;}
        private sealed class Standalone
        {
            internal int Entity, Orbit;
            internal Vector3 Position;
            internal LaunchSite.Plan Site;
        }
        private readonly Dictionary<int, Standalone> standalone = new Dictionary<int, Standalone>();
        private readonly Dictionary<int, SupplyPause> pausedSupply = new Dictionary<int, SupplyPause>();
        private long nextBankCheck, nextRelayCheck, nextExpansionSurvey;
        private int unpoweredType, unpoweredEntities, unpoweredNodes;
        private long retryPowerAt;
        private readonly LaunchSimulation.PortReview rocketPort=new LaunchSimulation.PortReview(),
            sailPort=new LaunchSimulation.PortReview();
        private string activity;

        private sealed class SupplyPause
        {
            internal string Reason;
            internal int Equipment, Ammo, Entities, Blueprints;
            internal long Batches, NextSurvey, LastLaunch, LastProgress, Parked;
            internal SurfaceGround.SiteState Site;
            internal long[] Capacity;
            internal Vector3 Position;
            internal bool Collectable;
        }

        private Bank inspectedBank;
        private ProductionChain inspection;

        private sealed class Bank
        {
            internal int Type;
            internal int[] Entities, Orbits;
            internal Vector3[] Positions;
            internal LaunchSite.Plan Design;
            internal readonly LaunchSimulation.FeedClock Feed = new LaunchSimulation.FeedClock();
            internal int[] PreviousOrbits;
            internal bool[] PreviousAuto;
        }

        public string Status
        {
            get
            {
                if (Complete || pausedSupply.Count == 0) return activity;
                return activity + "\n" + string.Join("\n", pausedSupply.Values.Select(p =>
                    LayoutPlanner.ItemName(p.Ammo) + " 증설 보류 · " + p.Reason +
                    (GameMain.gameTick - p.LastProgress >= 21600 ? " · 6분간 추가 발사 없음. 원료 입고·부지 확인 필요" : " · 기존 생산·발사 유지")));
            }
            private set { activity = value; }
        }
        public bool Complete { get; private set; }
        internal bool CanYieldForScience
        {
            get { return task == null && expedition == null && walk == null && salvage==null && !sharedInputs.Busy && !placingLauncher &&
                (mall == null || mall.Job == null); }
        }
        public bool Travelling { get { return mall != null && mall.Freight != null && mall.Freight.Travelling || expedition is IInterplanetaryRun && ((IInterplanetaryRun)expedition).Travelling; } }

        internal DysonLaunch(DysonSphere sphere, IEnumerable<SurfaceOutlet> inventorySources, Dictionary<int, long> foreignOreDemand = null,
            DysonSphereLayer targetLayer = null, FactoryExpansion mall = null)
            : this(sphere, inventorySources, foreignOreDemand, targetLayer, mall, false) { }

        private DysonLaunch(DysonSphere sphere, IEnumerable<SurfaceOutlet> inventorySources, Dictionary<int, long> foreignOreDemand,
            DysonSphereLayer targetLayer, FactoryExpansion mall, bool preparing)
        {
            this.sphere = sphere;
            this.mall = mall;
            this.targetLayer = targetLayer;
            factory = planet.factory;
            supplies = new List<SurfaceOutlet>(inventorySources);
            this.foreignOreDemand = foreignOreDemand ?? new Dictionary<int, long>();
            if (sphere == null || sphere.starData != planet.star || !preparing && (sphere.totalCellPoint <= 0 || sphere.totalStructurePoint <= 0))
                throw new InvalidOperationException("현재 항성에 먼저 닫힌 쉘을 설계해야 합니다.");
            if (!preparing && targetLayer != null && !FullSpherePlan.EnclosesStar(targetLayer))
                throw new InvalidOperationException("자동 완주에 필요한 전면 1겹 설계가 없습니다.");
            var planned = ReadProgress();
            plannedStructure = planned.Structure;
            plannedCells = planned.Cells;
            Status = "다이슨 스피어 설계의 남은 발사량 확인 중";
        }

        internal static DysonLaunch ForPartialLayer(DysonSphereLayer layer)
        {
            return new DysonLaunch(layer.dysonSphere, new SurfaceOutlet[0], null, layer, null, true);
        }

        internal DysonLaunch Attach(LaunchContext order,bool preparing)
        {
            if (order==null) return this;
            if (order.Layer!=targetLayer || !order.AtHome(player)) throw new InvalidOperationException("Wrong launch home");
            context=order; partial=preparing;
            order.Check(sphere);
            if (order.Parked) { Status=order.Conflict; return this; }
            RecognizePaidBanks();
            CheckBanks();
            return this;
        }
        private bool Controlled(int entity,int type)
        {
            return context==null ? factory!=null && FactoryStock.Generation(factory,entity)>0 : context.Valid(entity,type);
        }
        private LaunchSite Survey(int type)
        {
            var survey=new LaunchSite(planet,sphere,player);
            if (context==null) { survey.Owned=id=>Controlled(id,type); return survey; }
            survey.Owned=id=>context.Valid(id,type) && context.Receipts[id].Arm==0;
            if (type==Ejector && context.Scale)
                foreach (var x in context.Receipts.Values.Where(r=>r.Type==type && r.Arm!=0 && Controlled(r.Entity,type)))
                {
                    int orbit;
                    if (!assigned.TryGetValue(x.Entity,out orbit)) orbit=x.Orbit;
                    orbit=LiveOrbit(x.Entity,orbit);
                    double rate=Effective(x.Entity,type);
                    if (rate<=0 || orbit<=0) continue;
                    var unit=factory.factorySystem.ejectorPool[x.Component];
                    double fraction=FactorySurvey.NetworkFraction(factory.powerSystem,unit.pcId,x.Entity);
                    survey.Include(x.Position,LDB.items.Select(type).prefabDesc,fraction,orbit,rate);
                }
            return survey;
        }
        private void RecognizePaidBanks()
        {
            context.VerifyFeeds();
            ClearInvalidSelections();
            var seen=new HashSet<int>(banks.SelectMany(b=>b.Entities));
            // A commissioned row retains its physical claim while cold.
            // Reprice sight on the actual orbit before granting recurring capacity.
            LaunchWindow sky=null;
            foreach (var row in banks.Where(r=>r.Type==Ejector))
            {
                if (sky==null) sky=new LaunchWindow(planet,sphere,GameMain.gameTick);
                double rate=0;
                foreach (int id in row.Entities)
                {
                    int orbit;
                    if (!context.Valid(id,Ejector) || !assigned.TryGetValue(id,out orbit) || (orbit=LiveOrbit(id,orbit))<=0) continue;
                    var x=context.Receipts[id];
                    var unit=factory.factorySystem.ejectorPool[x.Component];
                    var fraction=FactorySurvey.NetworkFraction(factory.powerSystem,unit.pcId,id);
                    var sight=sky.Evaluate(x.Position,LDB.items.Select(Ejector).prefabDesc,fraction,null,orbit);
                    rate+=Math.Min(Effective(id,Ejector),sight.Shots*3600d/sky.WindowTicks);
                }
                if ((row.Design.Rate>0)!=(rate>0)) ++context.Revision;
                row.Design.Rate=rate;
            }
            foreach (int type in new[]{Silo,Ejector})
            {
                if (!GameMain.history.ItemUnlocked(type)) continue;
                var unknown=context.Receipts.Values.Where(x=>x.Type==type && !x.Quarantined && !seen.Contains(x.Entity) &&
                    !stalledLaunchers.Contains(x.Entity)).ToArray();
                if (unknown.Length==0) continue;
                var survey=Survey(type);
                var proto=LDB.items.Select(type);
                int ammo=type==Silo ? proto.prefabDesc.siloBulletId : proto.prefabDesc.ejectorBulletId;
                if (unknown.Any(x=>x.Arm!=0)) Discover(type,proto,survey,ammo);
                foreach (var x in unknown.Where(r=>r.Arm==0))
                {
                    var option=survey.Evaluate(x.Position,proto.prefabDesc,1);
                    if (option.Shots==0) continue;
                    if(type==Ejector) option.Orbit=PreferredOrbit(x.Entity,option.Orbit);
                    assigned[x.Entity]=option.Orbit;
                    standalone[type]=new Standalone {Entity=x.Entity,Orbit=option.Orbit,Position=x.Position,Site=option};
                }
            }
            nextRecognition=GameMain.gameTick+1800;
        }
        internal void BandChanged()
        {
            nextBankCheck=nextRecognition=nextExpansionSurvey=0;
        }
        internal void Park()
        {
            if (context==null || !context.AtHome(player)) return;
            foreach (var x in context.Receipts.Values)
                if (x.Type==Ejector) context.Orbit(x.Entity,0,false);
        }

        // A legal low-latitude frame can produce photons before the outer
        // research goal has a closed shell. Use the ordinary paid launcher.
        internal static DysonLaunch ForScience(DysonSphereLayer layer, IEnumerable<SurfaceOutlet> stock,
            Dictionary<int, long> foreignOreDemand)
        {
            var job = new DysonLaunch(layer.dysonSphere, stock, foreignOreDemand, layer, null, true) { scienceFrame = true };
            var progress = FullSpherePlan.Read(layer);
            long capacity = PhotonSupply.FrameBudget(job.planet.star, job.sphere);
            // A warehouse can have been placed since the last research quote.
            FactoryStock.Changed(job.factory);
            long paid = job.player.package.GetItemCount(1503) + MallStock.CollectableCount(job.factory, 1503) + job.FundedAmmoBatches(1503);
            if (paid > 0) capacity = Math.Min(capacity, paid);
            job.sciencePoints = Math.Min(progress.Structure, progress.Built + capacity);
            return job;
        }

        internal long AvailableSciencePower()
        {
            // A full loaded silo can keep firing while the receiver is built.
            long points = Math.Max(1, StructureTarget - Refill);
            return Math.Max(1,sphere.energyGenPerFrame) * points;
        }

        internal static Func<MallStock.Box,bool> SavedAmmunition(PlanetFactory factory, SavedWork saved)
        {
            if (!saved.Parts.Any(p=>p.desc.isSilo || p.desc.isEjector) || !saved.Issued.Any(p=>p)) return null;
            var exports=saved.Parts.Where(p=>p.desc.isInserter && p.input==null && p.inputObjId>0 && p.output!=null && p.output.desc.isBelt).ToArray();
            if (exports.Length!=1) return null;
            var export=exports[0];
            int ammo=export.filterId;
            int equipment=ammo==LDB.items.Select(Silo).prefabDesc.siloBulletId ? Silo : Ejector;
            if (equipment==Ejector && ammo!=LDB.items.Select(Ejector).prefabDesc.ejectorBulletId) return null;
            var lane=new HashSet<BuildPreview>();
            for (var p=export.output;p!=null && p.desc.isBelt && lane.Add(p);p=p.output) { }
            var arms=saved.Parts.Where(p=>p.desc.isInserter && lane.Contains(p.input)).ToArray();
            if (arms.Length==0 || arms.Any(p=>p.filterId!=ammo || p.output==null || p.output.item.ID!=equipment)) return null;
            var owner=RemoteIndustry.Current;
            var pin=owner==null ? null : owner.Launch;
            if (pin!=null && (!pin.Pinned || !saved.ByCompanion || pin.Home==null || pin.Home.factory!=factory ||
                saved.Planet!=pin.Home.id || saved.Parts.Where(p=>p.desc.isSilo || p.desc.isEjector)
                    .Any(p=>p.item.ID!=equipment))) return box=>false;
            return box=>{
                var stock=box.Find(factory);
                if (stock==null || box.Item!=ammo || box.Entity!=export.inputObjId || !PlayerStock.CanConnect(factory,box.Entity,ammo)) return false;
                var system=factory.factorySystem;
                if (system==null || system.inserterPool==null || factory.entityPool==null) return false;
                var live=system.inserterPool.Take(system.inserterCursor).Where(a=>a.id>0).ToArray();
                var physical=new Dictionary<int,double>();
                foreach(int id in DysonForecast.LaunchEntities(factory,equipment))
                    if(pin==null ? FactoryStock.Generation(factory,id)>0 : pin.Valid(id,equipment)) physical.Add(id,0);
                double shared;
                if (!LaunchFeed.DedicatedExports(factory,box,ammo,equipment,physical,live.ToLookup(a=>a.pickTarget),live.ToLookup(a=>a.insertTarget),out shared)) return false;
                var sphere=GameMain.data.dysonSpheres[factory.planet.star.index];
                if (sphere==null || sphere.layersIdBased==null) return false;
                if (pin!=null)
                {
                    if (pin.Layer==null || pin.Layer.dysonSphere!=sphere || !pin.AtHome(AutomationActor.Current)) return false;
                    pin.Check(sphere);
                    if (pin.Parked) return false;
                    var demand=pin.ReadLaunchDemand();
                    long due=equipment==Silo ? demand.OpenSP-demand.LoadedR : demand.OpenCP-demand.LoadedE;
                    return due>0 && (stock.GetItemCount(ammo)>=due || FactoryStock.RefillRate(factory,box.Entity)>0);
                }
                foreach (var layer in sphere.layersIdBased.Where(l=>l!=null && FullSpherePlan.HasPlanMarker(l)))
                {
                    if (DysonForecast.ExistingPlan(layer) == null) continue;
                    using (var job=ForPartialLayer(layer))
                    {
                        long remaining=job.OpenDemand(equipment);
                        if (remaining>0 && (stock.GetItemCount(ammo)>=remaining || FactoryStock.RefillRate(factory,box.Entity)>0)) return true;
                    }
                }
                return false;
            };
        }

        // The source of an isolated three-tile lane is its paid belt head.
        // Verify the entire path again at handoff. Never load a changed lane
        // or a live factory export that happens to use the same ammunition.
        private LaunchContext.Receipt parcel;
        private long parcelUntil;
        private int parcelLeft;

        internal static int ParcelSize(int type,long open,long loaded,long stock)
        {
            if (loaded<0 || stock<=0 || open<=loaded || type!=Silo && type!=Ejector) return 0;
            return (int)Math.Min(Math.Min(open-loaded,stock),type==Silo ? Refill : 10);
        }

        private bool DropLane(LaunchContext.Receipt paid,out CargoPath path,out int at)
        {
            path=null; at=-1;
            if (paid==null || paid.Source<=0 || paid.Arm<=0 || !context.Valid(paid.Entity,paid.Type) ||
                context.Receipts[paid.Entity]!=paid || paid.Source>=factory.entityCursor ||
                FactoryStock.Generation(factory,paid.Source)<=0 || FactoryStock.Generation(factory,paid.Arm)<=0)
                return false;
            var belts=factory.cargoTraffic;
            int current=factory.entityPool[paid.Source].beltId, previous=0;
            for (int i=0;i<3;i++)
            {
                if (current<=0 || current>=belts.beltCursor) return false;
                var b=belts.beltPool[current];
                if (b.id!=current || b.entityId<=0 || b.entityId>=factory.entityCursor ||
                    factory.entityPool[b.entityId].id!=b.entityId || factory.entityPool[b.entityId].beltId!=current ||
                    b.leftInputId!=0 || b.rightInputId!=0 || b.backInputId!=previous || b.segPathId<=0 ||
                    FactoryStock.Generation(factory,b.entityId)<=0) return false;
                if (i==0)
                {
                    if (b.entityId!=paid.Source) return false;
                    path=belts.GetCargoPath(b.segPathId);
                    at=b.segIndex+b.segPivotOffset;
                    if (path==null || at<0 || at>=path.pathLength) return false;
                }
                if (path!=belts.GetCargoPath(b.segPathId) || i==2 && (b.outputId!=0 || b.entityId!=paid.Belt)) return false;
                var sys=factory.factorySystem;
                for (int k=1;k<sys.inserterCursor;k++)
                {
                    var arm=sys.inserterPool[k];
                    if (arm.id==k && (arm.insertTarget==b.entityId || arm.pickTarget==b.entityId &&
                        (arm.entityId!=paid.Arm || arm.filter!=paid.Ammo))) return false;
                }
                previous=current;
                current=b.outputId;
            }
            return true;
        }

        private bool CollectParcel(LaunchContext.Receipt paid,int count)
        {
            CargoPath path;
            int at;
            if (count<=0 || !DropLane(paid,out path,out at)) return false;
            parcel=paid;
            parcelLeft=count;
            parcelUntil=GameMain.gameTick+36000;
            return true;
        }

        internal void CancelParcel()
        {
            if (parcel==null) return;
            if (walk!=null) { walk.Dispose(); walk=null; }
            parcel=null;
            parcelLeft=0;
        }

        private bool WalkParcel(Vector3 target)
        {
            var route=SurfaceWalk.PickupPath(player,SurfaceGround.Survey(planet,player.position),target,6);
            if (route==null) return false;
            walk=new SurfaceWalk(player,route,target,6,8);
            return true;
        }

        private bool MoveParcel()
        {
            if (parcel==null || GameMain.gameTick>=parcelUntil || !partial || context.Parked ||
                !AutomationActor.IsCompanion || player!=AutomationActor.Current || !context.AtHome(player)) return false;
            CargoPath path;
            int at;
            if (!DropLane(parcel,out path,out at)) return false;
            int type=parcel.Type, ammo=parcel.Ammo;
            parcelLeft=ParcelSize(type,OpenDemand(type),context.Loaded(type),parcelLeft);
            if (parcelLeft<=0) return false;
            if (SurfaceWalk.Pending(ref walk,GameMain.gameTick)) return true;
            if (player.package.GetItemCount(ammo)==0)
            {
                var box=MallStock.OwnedReserves(factory,ammo).OrderByDescending(b=>b.PickupCount(factory)).FirstOrDefault();
                if (box==null || box.PickupCount(factory)<=0) return false;
                var stop=factory.entityPool[box.Entity].pos;
                if ((stop-player.position).sqrMagnitude>64f) return WalkParcel(stop);
                int taken=MallStock.Take(player,box,parcelLeft);
                UnityEngine.Debug.Log("DSP Layout Planner site search: pad pickup tick="+GameMain.gameTick+
                    " product="+ammo+" units="+taken+" box="+box.Entity);
                if (taken<=0) return false;
            }
            var position=factory.entityPool[parcel.Source].pos;
            if ((position-player.position).sqrMagnitude>64f) return WalkParcel(position);
            int inc;
            if (player.package.TakeItem(ammo,1,out inc)!=1) return false;
            bool sent=false;
            try { sent=inc>=0 && inc<=byte.MaxValue && path.TryInsertItem(at,ammo,1,(byte)inc); }
            finally { if (!sent) player.TryAddItemToPackage(ammo,1,inc,true,parcel.Source); }
            if (sent)
            {
                --parcelLeft;
                UnityEngine.Debug.Log("DSP Layout Planner site search: pad delivery tick="+GameMain.gameTick+
                    " product="+ammo+" units=1 belt="+parcel.Source+" arm="+parcel.Arm+" launcher="+parcel.Entity);
            }
            return parcelLeft>0;
        }


        internal bool Preparing { get { return task!=null || parcel!=null; } }

        internal void MaintainPreparation()
        {
            if (context!=null)
            {
                long now=GameMain.gameTick;
                if (!context.AtHome(player)) return;
                if (now<lastPoll) { BandChanged(); nextAdvance=0; }
                lastPoll=now;
                if (now<nextBankCheck) return;
                nextBankCheck=now+6;
                if (sphere.GetLayer(targetLayer.id)!=targetLayer || game.dysonSpheres[planet.star.index]!=sphere)
                { context.Suspend(targetLayer.id); Status=context.Conflict; return; }
                if (now>=nextRecognition)
                {
                    context.Check(sphere);
                    if (context.Parked) { Status=context.Conflict; return; }
                    stalledLaunchers.Clear();
                    RecognizePaidBanks();
                }
                CheckBanks();
                return;
            }
            if (banks.Count > 0 && GameMain.gameTick >= nextBankCheck)
            {
                nextBankCheck = GameMain.gameTick + 6;
                CheckBanks();
            }
        }

        internal void AdvancePreparation()
        {
            if (context!=null)
            {
                if (!context.AtHome(player) || GameMain.gameTick<nextAdvance || !Preparing) return;
                nextAdvance=GameMain.gameTick+6;
                if (parcel!=null)
                {
                    Status=LayoutPlanner.ItemName(parcel.Ammo)+" · 발사대 탄약 벨트 운반 중";
                    try { if (!MoveParcel()) CancelParcel(); }
                    catch (SurfaceRouteUnavailable) { CancelParcel(); }
                    return;
                }
            }
            try { AdvanceTask("응력 연구와 병행해 발사대 공급선 건설"); }
            catch (SupplyShortage need)
            {
                // Stock may have been consumed while Icarus walked to its warehouse.
                Status = "발사대 공사에 필요한 " + LayoutPlanner.ItemName(need.Item) + " " + need.Needed + "개 확보 대기";
                // Let DysonResearch dispatch the missing supply and resume this paid task.
                if (context!=null && task is AutoBuilder && ((AutoBuilder)task).HasCommittedConstruction) throw;
                task.Dispose();
                task = null;
                placingLauncher = false;
            }
        }

        internal void EarlyCapacity(int type, out long demand, out double rate)
        {
            demand = OpenDemand(type);
            var rows = banks.Where(b => b.Type == type).ToArray();
            rate = rows.Sum(b => SustainedRate(b));
            if (context!=null)
            {
                // A cold launcher can still fire its finite magazine. This does
                // not grant it a recurring inlet or reduce firing time.
                if (rate<=0) demand=Math.Min(demand,context.Loaded(type));
                return;
            }
            if (rate == 0 && rows.Length != 0)
            {
                rate = rows.Sum(b => b.Design.Rate);
                demand = Math.Min(demand, rows.Sum(b => Loaded(b)));
            }
        }

        private FullSpherePlan.LayerProgress ReadProgress()
        {
            if (targetLayer != null) return FullSpherePlan.Read(targetLayer);
            // Manual launch orders cover all layers of the selected star.
            return new FullSpherePlan.LayerProgress {
                Structure = sphere.totalStructurePoint, Built = sphere.totalConstructedStructurePoint,
                Cells = sphere.totalCellPoint, Absorbed = sphere.totalConstructedCellPoint,
                OrderedRockets = sphere.rocketCount
            };
        }

        private long OpenDemand(int type)
        {
            if (context!=null)
            {
                var d=context.ReadLaunchDemand();
                return type==Silo ? d.OpenSP : SailPermits(d);
            }
            if (scienceFrame && type == Ejector) return 0;
            var progress = ReadProgress();
            // Research can extend this same layer in place at each stress
            // upgrade. Only a photon job has a smaller, fixed SP budget.
            if (type == Silo) return Math.Max(0, (scienceFrame ? sciencePoints : progress.Structure) -
                progress.Built - progress.OrderedRockets);
            long flight;
            long open = ReadSailDemand(out flight);
            return Math.Max(0, Math.Min(open, progress.Cells - progress.Absorbed) - flight);
        }

        internal bool EmptyOpenBank()
        {
            return banks.Any(b=>Loaded(b)==0 && OpenDemand(b.Type)>0);
        }

        private long Loaded(Bank bank)
        {
            long count=0;
            for (int i=0;i<bank.Entities.Length;i++)
            {
                int id=bank.Entities[i];
                if (id<=0 || id>=factory.entityCursor) continue;
                var entity=factory.entityPool[id];
                if (!Controlled(id,bank.Type)) continue;
                if (entity.id!=id || entity.protoId!=bank.Type || (bank.Positions[i]-entity.pos).sqrMagnitude>0.05f) continue;
                if (bank.Type==Silo && entity.siloId>0) count+=factory.factorySystem.siloPool[entity.siloId].bulletCount;
                if (bank.Type==Ejector && entity.ejectorId>0) count+=factory.factorySystem.ejectorPool[entity.ejectorId].bulletCount;
            }
            return count;
        }

        private double SustainedRate(Bank bank)
        {
            if (context!=null) return Math.Min(bank.Design.Rate,bank.Entities.Sum(id=>Effective(id,bank.Type)));
            return Math.Min(bank.Design.Rate, bank.Entities.Sum(id => FactoryStock.LauncherRate(factory, id)));
        }

        private double Effective(int id,int type)
        {
            if (!Controlled(id,type)) return 0;
            var x=context.Receipts[id];
            var sys=factory.factorySystem;
            int pc=type==Silo ? sys.siloPool[x.Component].pcId : sys.ejectorPool[x.Component].pcId;
            double power=FactorySurvey.NetworkFraction(factory.powerSystem,pc,id);
            if (x.Arm!=0)
            {
                var tap=sys.inserterPool[factory.entityPool[x.Arm].inserterId];
                power=Math.Min(power,FactorySurvey.NetworkFraction(factory.powerSystem,tap.pcId,x.Arm));
            }
            var desc=LDB.items.Select(type).prefabDesc;
            int cycle=type==Silo ? desc.siloChargeFrame+desc.siloColdFrame : desc.ejectorChargeFrame+desc.ejectorColdFrame;
            return Math.Min(Math.Max(0,FactoryStock.LauncherRate(factory,id)),3600*power/Math.Max(1,cycle));
        }
        internal double InstalledRate(int type)
        {
            return banks.Where(b=>b.Type==type).Sum(b=>SustainedRate(b));
        }

        internal bool TryPrepareLaunchers(SurfaceOutlet[] known, double window, Func<int, long, double, double, bool> shortensSchedule)
        {
            if (context!=null)
            {
                if (Preparing || !context.AtHome(player)) return false;
                RecognizePaidBanks();
                return window>0 && context.Overlap && ChooseGrowth(known,window,shortensSchedule);
            }
            foreach (int type in new[] { Silo, Ejector })
            {
                if (!GameMain.history.ItemUnlocked(type)) continue;
                long demand = OpenDemand(type);
                if (demand <= 0) continue;
                var proto = LDB.items.Select(type);
                ammunition = type == Silo ? proto.prefabDesc.siloBulletId : proto.prefabDesc.ejectorBulletId;
                int present = type == Silo ? factory.factorySystem.siloCount : factory.factorySystem.ejectorCount;
                if (present > banks.Where(b => b.Type == type).Sum(b => b.Entities.Length))
                {
                    if (type == Ejector && !TryEnsureOrbit()) continue;
                    TryUseExistingBank(type, proto, new LaunchSite(planet, sphere, player));
                }
                if (TryAddBank(type, demand, known, window, shortensSchedule)) return true;
            }
            return false;
        }

        // Use the normal powered layout quote for a paid home project.
        // An empty upstream lot can buy neither a bank nor firing credit.
        // Finite magazines only compete for their remaining physical shots.
        internal static long BandDemand(long open,long loaded,long stock,bool recurring)
        {
            long available=Math.Max(0,open-Math.Max(0,loaded));
            return recurring ? available : Math.Min(available,Math.Max(0,stock));
        }

        // The first paid ejector can test one finite magazine in orbit while
        // the silo is finishing the first node. This is an orbital stock limit,
        // never a cell receipt. Native absorption is still the sole CP credit.
        private bool trialOrbit;
        internal static long TrialMagazine(bool trusted,long open,long planned,long flying)
        {
            if (!trusted || planned<0 || flying<0) return 0;
            if (open>0) return open;
            return Math.Max(0,Math.Min(10L,planned)-flying);
        }

        private long SailPermits(LaunchContext.Demand d)
        {
            if (!trialOrbit || !partial || context==null || context.Parked || !context.Pinned ||
                context.Layer!=targetLayer || !DysonResearch.StressShift(GameMain.gameTick,GameMain.history.currentTech) ||
                GameMain.history.techQueueLength!=1 || context.Installed(Silo)<=0) return d.OpenCP;
            long allowed=TrialMagazine(d.Trusted,d.OpenCP,d.PlanCP,d.Flight);
            if (d.Trusted && (d.OpenCP>0 || allowed==0)) trialOrbit=false;
            return allowed;
        }

        internal bool CommissionBand(SurfaceOutlet[] known,FactoryExpansion district)
        {
            if (!partial || context==null || Preparing || !context.Overlap || !context.Scale ||
                !context.AtHome(player) || !AutoBuilder.CanStartSurfaceOrder(player) || context.Parked) return false;
            context.Check(sphere);
            if (context.Parked) return false;
            context.VerifyFeeds();
            RecognizePaidBanks();
            var demand=context.ReadLaunchDemand();
            foreach (int type in new[]{Silo,Ejector})
            {
                if (context.Installed(type)>=context.Target(type) || !GameMain.history.ItemUnlocked(type) ||
                    type==Ejector && !demand.Trusted) continue;
                int ammo=type==Silo ? 1503 : 1501;
                var boxes=MallStock.OwnedReserves(factory,ammo).Where(b=>b.Find(factory)!=null).ToArray();
                long stock=boxes.Select(b=>(long)b.Find(factory).GetItemCount(ammo)).DefaultIfEmpty().Max();
                bool flowing=boxes.Any(b=>FactoryStock.RefillRate(factory,b.Entity)>0) ||
                    known.Any(o=>o.ItemId==ammo && o.SelfFed && !o.Finite && o.PerMinute>0 && IsOpen(o));
                if (type==Ejector && demand.OpenCP<=0 && context.Installed(Ejector)>0) continue;
                if (type==Ejector && stock>0 && context.Installed(Silo)>0 && demand.Trusted &&
                    context.Installed(Ejector)==0 && demand.OpenCP==0) trialOrbit=true;
                long open=BandDemand(type==Silo ? demand.OpenSP : SailPermits(demand),context.Loaded(type),stock,flowing);
                int available=ParcelSize(type,OpenDemand(type),context.Loaded(type),stock+player.package.GetItemCount(ammo));
                // Leave recurring ammo on its paid belt. A pilot parcel
                // may still serve a registered pad with no live source.
                if (available>0 && !(flowing && RemoteIndustry.Current!=null && RemoteIndustry.Current.ScalingSupply))
                    foreach (var paid in context.Receipts.Values.Where(x=>x.Type==type && !x.Quarantined))
                        if (CollectParcel(paid,available)) return true;
                if (open<=0 || player.package.GetItemCount(type)+MallStock.CollectableCount(factory,type)<=0) continue;
                if (type==Ejector && !TryEnsureOrbit()) continue;
                launcherDebt=null;
                // A single paid pilot with no replenishment can use a
                // short paid drop belt. Keep reserve outlets available for
                // the continuous line. Prefer its full feed as soon as live.
                bool drop=available>0 && context.Installed(type)==0 &&
                    ConstructionRecovery.PendingLaunchers(factory,type)==0;
                bool pilot=drop && !flowing && RemoteIndustry.Current!=null && RemoteIndustry.Current.ScalingSupply;
                var pad=pilot ? null : QuoteBank(type,open,known,double.PositiveInfinity);
                if (pad==null && drop)
                {
                    var local=new LaunchFeed(player,Survey(type),LDB.items.Select(type),ammo,available)
                        { FailedSites=failedSites };
                    pad=local.FindDrop(known,available);
                }
                if (pilot && pad==null) pad=QuoteBank(type,open,known,double.PositiveInfinity);
                if (pad==null)
                {
                    bool funded=launcherDebt!=null &&
                        district.FundDenseGrid(player,known,launcherDebt.Draw,launcherDebt.Grids[0]);
                    UnityEngine.Debug.Log("DSP Layout Planner site search: launch survey tick="+GameMain.gameTick+
                        " type="+type+" units="+stock+" open="+open+" power="+(launcherDebt!=null)+" funded="+funded);
                    if (funded) return true;
                    continue;
                }
                if (!CommitBank(type,known,pad,double.PositiveInfinity)) continue;
                var job=task as AutoBuilder;
                if (job!=null) { job.Phase=district.Phase; job.CommissioningPower=true; }
                UnityEngine.Debug.Log("DSP Layout Planner site search: launch pad tick="+GameMain.gameTick+
                    " type="+type+" units="+pad.Launchers.Length+" open="+open+" rate="+pad.Rate);
                return true;
            }
            return false;
        }

        private bool TryAddBank(int type, long demand, SurfaceOutlet[] known, double window,
            Func<int, long, double, double, bool> shortensSchedule)
        {
            long remaining=context==null ? Math.Max(0,demand-banks.Where(b=>b.Type==type).Sum(b=>Loaded(b))) : demand;
            var candidate=QuoteBank(type,demand,known,window);
            return candidate!=null && shortensSchedule(type,remaining,candidate.ExistingRate+candidate.EffectiveAddition,
                candidate.SetupMinutes) && CommitBank(type,known,candidate,window);
        }

        private LaunchSite.Plan QuoteBank(int type,long demand,SurfaceOutlet[] known,double window)
        {
            var proto = LDB.items.Select(type);
            int ammo = type == Silo ? proto.prefabDesc.siloBulletId : proto.prefabDesc.ejectorBulletId;
            var rows = banks.Where(b => b.Type == type).ToArray();
            long remaining = context!=null ? demand : Math.Max(0, demand - rows.Sum(b => Loaded(b)));
            if (remaining == 0 || window <= 0) return null;
            var sources = known.Where(o => o.ItemId == ammo && PlayerStock.CanConnect(factory,o.EntityId,ammo) && o.SelfFed && !o.Finite && o.PerMinute > 0 &&
                FactoryStock.PickupLoad(factory, o.EntityId) == 0 && IsOpen(o)).ToArray();
            var boxes = MallStock.In(factory).Where(b => b.Item == ammo && PlayerStock.CanConnect(factory,b.Entity,ammo) && b.Find(factory) != null &&
                (FactoryStock.RefillRate(factory,b.Entity)>0 || b.Find(factory).GetItemCount(ammo)>0)).ToArray();
            if (sources.Length == 0 && boxes.Length == 0) return null;
            var reserved = LaunchFeed.AllocatedFeeds(factory, type, ammo);
            foreach (var bank in rows)
            {
                if (bank.Design.Source != null) reserved.Add(bank.Design.Source.EntityId);
                if (bank.Design.SourceBox > 0) reserved.Add(bank.Design.SourceBox);
            }
            sources = sources.Where(o => !reserved.Contains(o.EntityId)).ToArray();
            if (sources.Length == 0 && boxes.Length == 0) return null;
            if (type == Ejector && context==null && !TryEnsureOrbit()) return null;
            double installed = rows.Sum(b => SustainedRate(b));
            // A full geometry and power survey can reject hundreds of sites.
            // Retry an expansion on construction or on a bounded timer.
            bool growing=context==null && rows.Length>0 && double.IsInfinity(window);
            if (growing && unpoweredType==type && unpoweredEntities==factory.entityCount &&
                unpoweredNodes==factory.powerSystem.nodeCursor && GameMain.gameTick<retryPowerAt) return null;
            var survey = Survey(type);
            var feed = new LaunchFeed(player, survey, proto, ammo, remaining, installed) { FailedSites=failedSites };
            if (context!=null)
            {
                // A stocked first pad can wait for belt and arm procurement.
                // AutoBuilder must collect and pay the full survey bill.
                feed.Joint=!partial || !double.IsInfinity(window) || rows.Length>0;
                feed.CampaignPads=context.Scale && context.Stretch;
                feed.MaxMachines=Math.Max(0,context.Target(type)-context.Installed(type)-
                    ConstructionRecovery.PendingLaunchers(factory,type));
                if (partial && double.IsInfinity(window))
                    feed.MaxMachines=(int)Math.Min(feed.MaxMachines,player.package.GetItemCount(type)+MallStock.CollectableCount(factory,type));
                if (feed.MaxMachines==0) return null;
            }
            feed.ReadyKitsOnly=!double.IsInfinity(window);
            long atQuote=Committed(type)+rows.Sum(b=>Loaded(b));
            if (context!=null) feed.RemainingDemand=()=>Math.Max(0,OpenDemand(type)-context.Loaded(type));
            else feed.RemainingDemand=()=>Math.Max(0,remaining-Math.Max(0,Committed(type)+rows.Sum(b=>Loaded(b))-atQuote));
            var launchRates = new Dictionary<int,double>();
            foreach (var row in rows)
                foreach (int entity in row.Entities)
                    launchRates[entity] = context==null ? row.Design.Rate / row.Entities.Length : Effective(entity,type);
            int longest=0;
            if (type==Ejector && targetLayer!=null && (context!=null || double.IsInfinity(window)))
                for (int i=1;i<targetLayer.nodeCursor;i++)
                {
                    var node=targetLayer.nodePool[i];
                    if (node!=null && node.id==i && node.sp==node.spMax) longest=Math.Max(longest,node.cpReqOrder);
                }
            feed.SetExisting(launchRates,reserved,LaunchSimulation.AbsorptionMinutes(longest,GameMain.history.dysonNodeAbsorbInterval));
            var candidate=feed.Find(sources,boxes,known);
            if (growing && candidate==null && (feed.NoPoweredSite || feed.NoPair))
            {
                unpoweredType=type;
                unpoweredEntities=factory.entityCount;
                unpoweredNodes=factory.powerSystem.nodeCursor;
                retryPowerAt=GameMain.gameTick+(feed.NoPair ? 1800 : 108000);
            }
            if (candidate==null && feed.MissingGeneration!=null) launcherDebt=feed.MissingGeneration;
            if (candidate==null || candidate.SetupMinutes>=window ||
                candidate.Rate*(window-candidate.SetupMinutes)<1) return null;
            if (context!=null && !double.IsInfinity(window) && !survey.FiresBefore(candidate,proto.prefabDesc,
                window-candidate.SetupMinutes)) return null;
            return candidate;
        }

        private bool CommitBank(int type,SurfaceOutlet[] known,LaunchSite.Plan candidate,double window)
        {
            var proto=LDB.items.Select(type);
            int ammo=type==Silo ? proto.prefabDesc.siloBulletId : proto.prefabDesc.ejectorBulletId;
            if (context!=null)
            {
                if (!context.AtHome(player) || OpenDemand(type)<=0 || !AutoBuilder.CanStartSurfaceOrder(player) ||
                    candidate.Source!=null && !IsOpen(candidate.Source) || !LandingGround.Fits(factory,candidate.Layout))
                    return false;
                if (candidate.CheckAmmunition!=null && !MallStock.In(factory).Any(box=>
                    box.Entity==candidate.SourceBox && candidate.CheckAmmunition(box))) return false;
                LandingGround.RequireUnpaid(factory,candidate.Layout);
            }
            if (!double.IsInfinity(window) && candidate.Layout.GroupBy(p => p.item.ID).Any(group =>
                group.Count() > player.package.GetItemCount(group.Key) + MallStock.CollectableCount(factory, group.Key))) return false;
            launcherItem = type; ammunition = ammo; site = candidate;
            task = new AutoBuilder(site.Layout, site.Approach, proto.name + "·탄약 공급선 건설", known, site.Power, beltSource: site.Source) {
                CheckDedicatedExport = site.CheckAmmunition };
            placingLauncher = true;
            return true;
        }

        private long Committed(int type)
        {
            long flying;
            var progress = ReadProgress();
            if (type==Silo) return progress.Built+progress.OrderedRockets;
            ReadSailDemand(out flying);
            return progress.Absorbed+flying;
        }

        public void Tick()
        {
            if (context!=null)
            {
                if (context.Parked) { Status=context.Conflict; return; }
                if (partial) throw new InvalidOperationException("A growing layer cannot use a fixed launch target");
                if (context.AtHome(player))
                {
                    if (expedition!=null || mall!=null && mall.Freight!=null) Park();
                    else MaintainPreparation();
                }
                else if (expedition==null && (mall==null || mall.Freight==null)) return;
            }
            else if (banks.Count > 0 && !GameMain.isPaused && GameMain.data == game && GameMain.gameTick >= nextBankCheck)
            {
                nextBankCheck = GameMain.gameTick + 6;
                CheckBanks();
            }
            if (expedition != null)
            {
                try { expedition.Tick(); }
                catch(LocalSupplyNeeded error)
                {
                    if(!RemoteIndustry.TryDefer(ref expedition,planet)) throw;
                    Status="발사 계속 · 개척용 자재 보강 · "+error.Message;
                    return;
                }
                catch(SupplyShortage shortage)
                {
                    if(!RemoteIndustry.TryDefer(ref expedition,planet)) throw;
                    Status="발사 계속 · "+LayoutPlanner.ItemName(shortage.Item)+" 확보 후 개척 재개";
                    return;
                }
                catch (ProductionSiteUnavailable failure)
                {
                    if(RemoteIndustry.TryDefer(ref expedition,planet))
                    {
                        Status="기존 발사 유지 · 개척 부지 재검토 · "+failure.Message;
                        return;
                    }
                    if (AutomationActor.Planet != planet || player.sailing) throw;
                    if (!resumeAmmunition)
                    {
                        if (launcherEntity <= 0 || !(task is ProductionChain) || placingLauncher) throw;
                        expedition.Dispose();
                        expedition = null;
                        task.Dispose();
                        task = null;
                        PauseSupply(failure);
                        return;
                    }
                    expedition.Dispose();
                    expedition = null;
                    return;
                }
                Status = expedition.Status;
                if (expedition.Complete)
                {
                    SurfaceOutlet outlet = RemoteProcurement.Outlet(expedition);
                    if (outlet != null)
                        supplies.Add(outlet);
                    expedition.Dispose();
                    expedition = null;
                    var building = task as AutoBuilder;
                    if (building != null)
                        building.ResumeAfterExpedition(outlet);
                    var chain = task as ProductionChain;
                    if (chain != null)
                        chain.ResumeAfterExpedition(outlet);
                    if (mall != null) mall.Resume(outlet);
                }
                return;
            }
            try { long costAt=PlanCost.Start(); TickLaunch(); PlanCost.End("launch",costAt); }
            catch (SupplyShortage shortage)
            {
                var order=task as ProductionChain;
                if (order!=null && !order.HasCommittedConstruction && !placingLauncher &&
                    launcherEntity>0 && RedundantImport(shortage.Item))
                {
                    task.Dispose();
                    task=inspection=null;
                    inspectedBank=null;
                    PauseSupply(new ProductionSiteUnavailable("기존 중수소 공급망 재확인"));
                    return;
                }
                long phaseDemand;
                foreignOreDemand.TryGetValue(shortage.Item, out phaseDemand);
                expedition = RemoteProcurement.Start(shortage.Item, shortage.Needed, supplies.ToArray(), Math.Max(shortage.Outstanding, phaseDemand), shortage.Inlet,
                    shortage.BeltQuantity);
                Status = expedition.Status;
            }
        }

        private void TickLaunch()
        {
            if (Complete || GameMain.isPaused)
                return;
            if (mall != null && mall.Freight != null)
            {
                try
                {
                    { long costAt=PlanCost.Start(); mall.Freight.Tick(); PlanCost.End("launchFreight",costAt); }
                    Status = mall.Status;
                    if (mall.Freight.Complete) mall.Finish(supplies);
                }
                catch (ProductionSiteUnavailable cause) { mall.Failed(cause); Status = mall.Status; }
                return;
            }
            if (context!=null && (context.Parked || game.dysonSpheres[planet.star.index]!=sphere ||
                targetLayer!=null && sphere.GetLayer(targetLayer.id)!=targetLayer))
            { context.Suspend(context.LayerId); Status=context.Conflict; return; }
            if (GameMain.data != game || AutomationActor.Current != player || player.factory != factory || player.sailing ||
                player.controller.actionBuild.active || player.inhandItemId != 0 || game.dysonSpheres[planet.star.index] != sphere)
                throw new InvalidOperationException("플레이어 또는 항성의 상태가 바뀌어 스피어 발사를 정지했습니다.");
            long tick = GameMain.gameTick;
            if (tick < nextTick || MuzzleClearance.WaitForGround(factory)) return;
            nextTick = tick + 6;
            if (targetLayer != null && sphere.GetLayer(targetLayer.id) != targetLayer)
            {
                Status="완주 대상 레이어 변경 · 발사 보류";
                nextTick=tick+600;
                return;
            }
            var progress = ReadProgress();
            if (progress.Structure != plannedStructure || progress.Cells != plannedCells)
            {
                if (context!=null) { context.Suspend(context.LayerId); Status=context.Conflict; return; }
                Status="스피어 설계 변경 · 발사 보류";
                return;
            }

            long built = progress.Built;
            long cells = progress.Absorbed;
            long committed=built+progress.OrderedRockets;
            if (committed!=lastRocket)
            {
                rocketAt=lastRocket>0 && committed>lastRocket ? tick : -1;
                lastRocket=committed;
            }
            long energy = targetLayer == null ? sphere.energyGenCurrentTick_Layers : targetLayer.energyGenCurrentTick;
            if (scienceFrame && built >= StructureTarget && energy > 0 && CanYieldForScience)
            {
                Status = "백색 큐브 생산용 다이슨 발전 시작";
                Complete = true;
                return;
            }
            if (!scienceFrame && LaunchSimulation.ShellComplete(plannedStructure, built, plannedCells, cells, energy))
            {
                if (targetLayer != null && !FullSpherePlan.EnclosesStar(targetLayer))
                    throw new InvalidOperationException("패널 배치가 변경되어 항성 전체를 덮지 못했습니다.");
                Status = (targetLayer == null ? "선택한 설계 완성. " : "다이슨 스피어 전면 1겹 완성. ") +
                    string.Format("구조 {0:N0}/{0:N0} · 쉘 {1:N0}/{1:N0} · 발전 {2:N0} kW", plannedStructure, plannedCells, energy * 0.06);
                Complete = true;
                return;
            }
            if(pendingSite!=null)
            {
                if(!pendingSite.Current || OpenDemand(launcherItem)<=0)
                {
                    pendingSite=null;
                    Status="발사 부지 또는 남은 수량 변경 · 최신 설비 기준으로 재검토";
                }
                else ContinueLaunchSurvey();
                return;
            }
            if (resumeAmmunition)
            {
                resumeAmmunition = false;
                ResumeAmmunitionPlan(true);
                return;
            }

            string status = scienceFrame ? string.Format("광자 생산용 다이슨 구조 {0:N0}/{1:N0}", built, StructureTarget) :
                string.Format("스피어 구조 {0:N0}/{1:N0} · 쉘 {2:N0}/{3:N0}", built, plannedStructure, cells, plannedCells);
            if (mall != null && mall.Job != null)
            {
                try
                {
                    { long costAt=PlanCost.Start(); mall.Job.Tick(); PlanCost.End("launchJob",costAt); }
                    Status = status + "\n" + mall.Status;
                    if (mall.Job.Complete) mall.Finish(supplies);
                }
                catch (ProductionSiteUnavailable cause) { mall.Failed(cause); Status = mall.Status; }
                return;
            }
            if (task != null)
            {
                AdvanceTask(status);
                return;
            }
            if(salvage==null && RemoteIndustry.Current!=null && walk==null && !approachingLaunchSite &&
                !placingLauncher && !sharedInputs.Busy && AutoBuilder.CanStartSurfaceOrder(player))
                salvage=ConstructionRecovery.ResumeDeferred(game);
            if(salvage!=null)
            {
                salvage.Tick();
                Status=status+"\n"+salvage.Status;
                if(salvage.Complete){salvage.Dispose();salvage=null;}
                return;
            }
            if (walk==null && !approachingLaunchSite && !placingLauncher && sharedInputs.Tick(player,tick))
            {
                Status=status+"\n"+sharedInputs.Status;
                return;
            }
            bool travelling;
            try { travelling = SurfaceWalk.Pending(ref walk, tick); }
            catch (SurfaceRouteUnavailable error)
            {
                if (walk != null) walk.Dispose();
                walk = null;
                if(approachingLaunchSite)
                {
                    failedApproachSite=site.Layout[site.Layout.Length-1].lpos;
                    retryApproachAt=tick+3600;
                    approachingLaunchSite=false;
                }
                Status = error.Message + " · 현재 발사·흡수를 유지하며 운반 경로 재조사";
                nextTick = tick + 300;
                return;
            }
            if (travelling)
            {
                if (walk.RecoveryStatus != null) Status = status + "\n" + walk.RecoveryStatus;
                return;
            }
            if (player.currentOrder != null)
                throw new ForeignOrder("다른 이동 명령이 들어와 스피어 발사를 정지했습니다.");
            if(approachingLaunchSite)
            {
                approachingLaunchSite=false;
                var part=site.Layout[site.Layout.Length-1];
                if(OpenDemand(launcherItem)>0 && LaunchFeed.GroundFits(planet,part.desc,part.lpos,part.lrot))
                    StartStandaloneConstruction();
                return;
            }

            if (!placingLauncher && inspection==null && (mall==null || mall.Job==null) && ReviewFreight(tick)) return;
            if(!scienceFrame && RemoteIndustry.Current!=null && (RemoteIndustry.Current.HasMillRequest || GameMain.history.logisticShipWarpDrive) &&
                tick>=nextMillCheck && !placingLauncher && (mall==null || mall.Job==null))
            {
                nextMillCheck=tick+900;
                expedition=RemoteIndustry.Current.NextWarp(planet,foreignOreDemand) ??
                    RemoteIndustry.Current.NextMill(planet,supplies.ToArray());
                if(expedition!=null)
                {
                    Status=status+"\n"+(expedition is WarpSupply ? expedition.Status : "본거지 부지 부족 · 개척 행성에 발사 원료 공장 증설");
                    return;
                }
            }
            long rocketFlight = progress.OrderedRockets;
            // The fallback launcher path also reads open, even when all
            // science rockets have been dispatched and none has arrived yet.
            long sailFlight = 0;
            long open = scienceFrame ? 0 : ReadSailDemand(out sailFlight);
            long rocketNeed = LaunchSimulation.Uncommitted(StructureTarget - built, rocketFlight, 0);
            long sailNeed = LaunchSimulation.Uncommitted(Math.Min(open, plannedCells - cells), sailFlight, 0);
            long siloService, sailService;
            Bank siloBank = ServiceRow(Silo, rocketProgress.Observe(tick,built,rocketFlight), tick, out siloService);
            Bank sailBank = ServiceRow(Ejector, sailProgress.Observe(tick,cells,sailFlight), tick, out sailService);
            bool hasSilo = siloBank != null, hasEjector = sailBank != null;
            int loadedSilo = -1, loadedEjector = -1;
            var singleSilo = hasSilo ? null : GetStandalone(Silo, out loadedSilo);
            var singleEjector = hasEjector ? null : GetStandalone(Ejector, out loadedEjector);
            bool bothNeeded = rocketNeed > 0 && sailNeed > 0;
            long grace = Math.Max(90000L, (long)(Math.Abs(planet.rotationPeriod) * 180));
            bool siloStalled = rocketProgress.Stalled(tick, hasSilo || singleSilo != null ? rocketNeed : 0, grace);
            bool sailStalled = sailProgress.Stalled(tick, hasEjector || singleEjector != null ? sailNeed : 0, grace);
            bool rockets = LaunchSimulation.ServiceRockets(rocketNeed, sailNeed, hasSilo || singleSilo != null,
                hasEjector || singleEjector != null,
                Math.Max(siloService, StandaloneUrgency(Silo, loadedSilo)), Math.Max(sailService, StandaloneUrgency(Ejector, loadedEjector)));
            if (siloStalled != sailStalled && (siloStalled ? hasSilo || singleSilo != null : hasEjector || singleEjector != null)) rockets = siloStalled;
            bool waitRockets = rocketNeed > 0 && WaitingForSupply(Silo, tick);
            bool waitSails = sailNeed > 0 && WaitingForSupply(Ejector, tick);
            if (context!=null && context.Scale && (tick>=nextExpansionSurvey || pricedRevision!=context.Revision) &&
                !siloStalled && !sailStalled && (rocketNeed==0 || siloService<0) && (sailNeed==0 || sailService<0) &&
                !placingLauncher && inspection==null && AutoBuilder.CanStartSurfaceOrder(player))
            {
                nextExpansionSurvey=tick+1800;
                pricedRevision=context.Revision;
                launcherDebt=null;
                if (GrowLaunchCapacity(rocketNeed,sailNeed)) return;
                if (mall!=null)
                {
                    var known=supplies.Concat(FactoryStock.In(factory)).Where(IsOpen)
                        .GroupBy(o=>o.EntityId).Select(g=>g.First()).ToArray();
                    if (launcherDebt!=null && mall.FundDenseGrid(player,known,launcherDebt.Draw,launcherDebt.Grids[0])) return;
                    if (mall.NextLaunchKit(context,known,double.PositiveInfinity)) return;
                    mall.PriceLaunch(context,known,InstalledRate(Silo),InstalledRate(Ejector),true);
                    if (mall.NextLaunchLine(0,known,double.PositiveInfinity)) return;
                }
            }
            if (rockets ? waitRockets : waitSails)
            {
                if (rockets ? sailNeed > 0 && !waitSails : rocketNeed > 0 && !waitRockets) rockets = !rockets;
                else
                {
                    Status = status + "\n기설 발사대 가동 · 공급 창고 입고와 건설 가능 부지 재조사 중";
                    return;
                }
            }
            int requiredLauncher = rockets ? Silo : Ejector;
            long totalRemaining = rockets ? StructureTarget - built : plannedCells - cells;
            long remaining = rockets ? totalRemaining : Math.Min(totalRemaining, open);
            long flight = rockets ? rocketFlight : sailFlight;
            if (banks.Count > 0 && tick >= nextRelayCheck)
            {
                nextRelayCheck = tick + 120;
                task = AutoBuilder.PendingRelay(player, planet, banks.Select(b => b.Design.Source).Where(s => s != null), tick);
                if (task != null || expedition != null) return;
            }
            if (remaining <= 0 || LaunchSimulation.Uncommitted(remaining, flight, 0) == 0)
            {
                Status = status + "\n발사체 도착과 쉘 흡수 대기 중";
                return;
            }
            if (rockets ? siloStalled : sailStalled)
            {
                UnityEngine.Debug.Log("DSP Layout Planner site search: wait ended item="+(rockets ? 1503 : 1501)+
                    " for=launch ticks="+(tick-(rockets ? rocketProgress : sailProgress).Since)+" cause=no-launch-progress");
                Bank idle = rockets ? siloBank : sailBank;
                if (idle != null)
                {
                    stalledLaunchers.UnionWith(idle.Entities);
                    if (requiredLauncher == Ejector) ReleaseEjectors(idle);
                    banks.Remove(idle);
                }
                else
                {
                    var idleSingle = rockets ? singleSilo : singleEjector;
                    if (idleSingle != null) stalledLaunchers.Add(idleSingle.Entity);
                }
                attemptedSupply.Remove(requiredLauncher);
                standalone.Remove(requiredLauncher);
                launcherEntity = 0;
                (rockets ? rocketProgress : sailProgress).Reset();
                Status = status + "\n발사가 정체되어 전력·생산량·궤도와 부지를 다시 계산 중";
                return;
            }
            Bank activeBank = rockets ? siloBank : sailBank;
            if (activeBank != null)
            {
                if ((rockets ? siloService : sailService) >= 0)
                {
                    long service=LaunchSimulation.Uncommitted(remaining,flight,context==null ? 0 : context.Loaded(requiredLauncher));
                    if (service>0) ServiceBank(activeBank,requiredLauncher,service,tick,status);
                    return;
                }
                if (context==null && tick >= nextExpansionSurvey && (hasSilo || rocketNeed == 0) && (hasEjector || sailNeed == 0))
                {
                    nextExpansionSurvey = tick + 1800;
                    if (GrowLaunchCapacity(rocketNeed, sailNeed)) return;
                }
                // A running pair can also come from a belt or from
                // rediscovery, without a new box-backed RegisterRow.
                // Give the first sustained-rate survey a reserve cycle
                // before paying for speculative mall rows on its sites.
                if (!pairedFeedObserved && context==null && targetLayer!=null &&
                    AutomationActor.IsCompanion && !scienceFrame && hasSilo && hasEjector && sailNeed>0)
                {
                    pairedFeedObserved=true;
                    nextMall=Math.Max(nextMall,tick+108000);
                }
                if (mall != null && tick >= nextMall)
                {
                    nextMall = tick + 1800;
                    var sources = supplies.Concat(FactoryStock.In(factory)).Where(IsOpen)
                        .GroupBy(o => o.EntityId).Select(g => g.First()).ToArray();
                    if (mall.Next(mallStage, sources)) { Status = mall.Status; return; }
                    mallStage--;
                }
                var rows = banks.Where(b => b.Type == requiredLauncher);
                Status = status + "\n" + LayoutPlanner.ItemName(requiredLauncher) + " " + rows.Sum(b => b.Entities.Length) +
                    "대 · 벨트 자동 장전 · 예상 " + rows.Sum(b => b.Design.Rate).ToString("0.##") + "회/분";
                return;
            }
            if (requiredLauncher != launcherItem || launcherEntity == 0)
            {
                var activeSingle = rockets ? singleSilo : singleEjector;
                if (activeSingle == null)
                {
                    if (context!=null && (context.Installed(requiredLauncher)>0 ||
                        ConstructionRecovery.PendingLaunchers(factory,requiredLauncher)>0))
                    {
                        Status=status+" · 기존 발사대의 전력·탄약·시야 재확인";
                        return;
                    }
                    BeginLauncher(requiredLauncher, context==null ? totalRemaining : Math.Max(0,remaining-flight));
                    return;
                }
                launcherItem = requiredLauncher;
                launcherEntity = activeSingle.Entity;
                selectedOrbit = activeSingle.Orbit;
                site = activeSingle.Site;
                var desc = LDB.items.Select(requiredLauncher).prefabDesc;
                ammunition = rockets ? desc.siloBulletId : desc.ejectorBulletId;
            }

            int loaded = ReadLoaded();
            if (launcherEntity==0) return;
            long need = LaunchSimulation.Uncommitted(remaining, flight, loaded);
            long outstanding=LaunchSimulation.Uncommitted(totalRemaining,flight,0);
            if(AutomationActor.IsCompanion && !scienceFrame &&
                (rockets?rocketPort:sailPort).Begin(tick,factory.entityCount,outstanding,loaded,Refill))
            {
                var proto=LDB.items.Select(requiredLauncher);
                FactoryStock.Changed(factory);
                if(TryUseExistingBank(requiredLauncher,proto,new LaunchSite(planet,sphere,player)))
                {
                    Status=status+"\n기존 발사대의 자동 장전 연결 확인";
                    return;
                }
                var outlets=supplies.Concat(FactoryStock.In(factory)).Where(IsOpen)
                    .GroupBy(o=>o.EntityId).Select(g=>g.First()).ToArray();
                if(context==null && TryAddBank(requiredLauncher,outstanding-loaded,outlets,double.PositiveInfinity,
                    (type,count,rate,setup)=>rate>0 && setup*rate<count))
                {
                    Status=status+"\n기존 발사대 가동 중 · 자동 장전 공급선 재연결";
                    return;
                }
            }
            if (need == 0 || loaded >= Refill || bothNeeded && (rockets ? hasEjector || singleEjector!=null : hasSilo || singleSilo!=null) &&
                StandaloneUrgency(requiredLauncher, loaded) < 0)
            {
                Status = status + "\n" + LayoutPlanner.ItemName(ammunition) + " 발사 대기 · 장전 " + loaded + "개";
                return;
            }
            int batch = (int)Math.Min(need, Refill - loaded);
            if (player.package.GetItemCount(ammunition) == 0)
            {
                BeginSupply(ammunition, batch, Math.Max(need, LaunchSimulation.Uncommitted(totalRemaining, flight, loaded)));
                return;
            }
            Vector3 position = factory.entityPool[launcherEntity].pos;
            if ((player.position - position).sqrMagnitude > 9f * 9f)
            {
                walk = ApproachLauncher(position);
                Status = status + "\n발사기까지 탄약 운반 중";
                return;
            }
            int added = LoadFromInventory(batch);
            if (added > 0)
                (rockets ? rocketProgress : sailProgress).Reset();
            Status = status + "\n" + LayoutPlanner.ItemName(ammunition) + " 장전 " + added + "개";
        }

        private sealed class ActionQuote
        {
            internal int Index;
            internal LaunchSite.Plan Pad;
            internal double Setup,Rate;
            internal Dictionary<int,int> Bill;
        }

        private bool ChooseGrowth(SurfaceOutlet[] known,double window,Func<int,long,double,double,bool> accepts)
        {
            if (!context.AtHome(player) || task!=null || expedition!=null || pendingSite!=null ||
                inspection!=null || mall!=null && mall.Job!=null || !AutoBuilder.CanStartSurfaceOrder(player)) return false;
            context.Check(sphere);
            if (context.Parked) { Status=context.Conflict; return false; }
            context.VerifyFeeds();
            ClearInvalidSelections();
            var d=context.ReadLaunchDemand();
            long revision=context.Revision;
            int[] types={Silo,Ejector}, items={1503,1501};
            long[] open={d.OpenSP,d.OpenCP};
            long[] units={d.PlanSP,Math.Max(0,d.PlanCP-d.Free)};
            long[] loads={d.LoadedR,d.LoadedE};
            double[] rates={InstalledRate(Silo),InstalledRate(Ejector)};
            double[] supply=new double[2];
            var stock=new Dictionary<int,long>();
            var offers=new List<ActionQuote>();
            bool finite=!double.IsInfinity(window);
            for (int i=0;i<2;i++)
            {
                int type=types[i], item=items[i];
                if (units[i]<=0 || i==1 && !d.Trusted) continue;
                var available=known.Where(o=>o.ItemId==item && o.SelfFed && !o.Finite && PlayerStock.CanConnect(factory,o.EntityId,item))
                    .GroupBy(o=>o.EntityId).Select(g=>g.First()).ToArray();
                // A producer and its storage inlet can describe the same physical stream.
                double free=Math.Max(FactoryExpansion.Available(item,available,factory),
                    MallStock.In(factory).Where(b=>b.Item==item && PlayerStock.CanConnect(factory,b.Entity,item)).GroupBy(b=>b.Entity)
                    .Sum(g=>Math.Max(0,g.First().SpareExport(FactoryStock.RefillRate(factory,g.Key)))));
                supply[i]=rates[i]+free;
                if (pausedSupply.ContainsKey(type) || !GameMain.history.ItemUnlocked(type)) continue;
                if (open[i]>0 && context.Installed(type)<context.Target(type))
                {
                    if (type==Ejector && !Enumerable.Range(1,sphere.swarm.orbitCursor-1)
                        .Any(o=>sphere.swarm.orbits[o].id==o && sphere.swarm.orbits[o].enabled))
                    {
                        // Orbit creation is a separate authorized action, never a side effect of a quote.
                        if (free>0 && player.package.GetItemCount(type)>0)
                        { if (!TryEnsureOrbit()) continue; ++context.Revision; return true; }
                        continue;
                    }
                    var pad=QuoteBank(type,open[i],known,window);
                    if (pad!=null)
                    {
                        var bill=pad.Layout.GroupBy(p=>p.item.ID).ToDictionary(g=>g.Key,g=>g.Count());
                        foreach (int key in bill.Keys)
                            if (!stock.ContainsKey(key)) stock[key]=Math.Max(0,player.package.GetItemCount(key)+
                                MallStock.CollectableCount(factory,key)-FactoryStock.InstallationNeeds(factory).Due(key));
                        offers.Add(new ActionQuote {Index=i,Pad=pad,Setup=pad.SetupMinutes,Rate=pad.Rate,Bill=bill});
                    }
                }
                if (finite || !context.Scale || units[i]<=loads[i]+Refill || free>=context.Rate(type)) continue;
                var recipe=LDB.items.Select(item).maincraft;
                if (recipe==null || !GameMain.history.RecipeUnlocked(recipe.ID)) continue;
                double gap=context.Rate(type)-supply[i];
                double growth=FactoryExpansion.ContinuousRate(recipe,item,gap,double.MaxValue);
                double setup=FactoryExpansion.EstimateSetup(recipe,item,growth);
                if (growth>0 && !double.IsInfinity(setup))
                    offers.Add(new ActionQuote {Index=i,Setup=setup,Rate=growth});
            }
            double tail=LaunchSimulation.AbsorptionMinutes(d.Longest,d.Interval);
            // When all structure is ready, no additional node can open.
            // The bulk drain and the last individual node are separate floors.
            if (d.PlanSP==0 && d.Nodes>0 && d.Interval>0)
                tail=Math.Max(tail,d.PlanCP*d.Interval/(3600d*d.Nodes));
            var pair=offers.Where(q=>q.Pad!=null).Select(q=>q.Pad).ToArray();
            bool compatible=pair.Length<2 || pair[0].SourceId!=pair[1].SourceId &&
                LandingGround.Fits(factory,pair[0].Layout.Concat(pair[1].Layout).ToArray());
            // One quote per purpose and stream. A producer is a separate action.
            // It cannot lift the throughput of an unrelated dedicated inlet.
            Func<int[],double> score=order=>{
                double elapsed=0, benefit=0;
                var spent=new Dictionary<int,int>();
                var pads=new LaunchSite.Plan[2];
                double[] at=new double[2], lineAt=new double[2], extra=new double[2];
                foreach (int key in order)
                {
                    var q=offers[key];
                    int i=q.Index;
                    elapsed+=q.Setup;
                    if (elapsed>=window) return double.PositiveInfinity;
                    if (q.Pad==null) { lineAt[i]=elapsed; extra[i]=q.Rate; continue; }
                    var pad=pads[i]=q.Pad;
                    if (pads[1-i]!=null && !compatible)
                        return double.PositiveInfinity;
                    foreach (var cost in q.Bill)
                    {
                        int prior;
                        spent.TryGetValue(cost.Key,out prior);
                        int need=spent[cost.Key]=prior+cost.Value;
                        if ((finite || order.Length>1) && need>stock[cost.Key]) return double.PositiveInfinity;
                    }
                    at[i]=elapsed;
                    if (finite)
                    {
                        double before=Math.Min(open[i],rates[i]*window);
                        double after=Math.Min(open[i],rates[i]*window+(window-elapsed)*pad.EffectiveAddition);
                        if (after-before<1) return double.PositiveInfinity;
                        benefit+=after-before;
                    }
                }
                if (finite)
                {
                    if (ResearchFinish!=null)
                        return ResearchFinish(pads[0]==null ? rates[0] : pads[0].ExistingRate+pads[0].EffectiveAddition,at[0],
                            pads[1]==null ? rates[1] : pads[1].ExistingRate+pads[1].EffectiveAddition,at[1]);
                    return open[0]+open[1]-benefit;
                }
                double finish=Math.Max(elapsed,tail);
                for (int i=0;i<2;i++)
                {
                    if (units[i]==0) continue;
                    var pad=pads[i];
                    // The efficiency discount is a timing estimate only. It
                    // never increases open demand, dispatch permits or debits.
                    double draw=ResearchSupply.ProductionFinish(units[i]/(i==0 ? 1 : .90),rates[i],
                        pad==null ? 0 : pad.Rate,at[i]);
                    double make=ResearchSupply.ProductionFinish(units[i]-loads[i],supply[i],extra[i],lineAt[i]);
                    if (pad!=null && pad.Dedicated)
                        make=LaunchSimulation.WarehouseFinish(Math.Max(0,units[i]-loads[i]),pad.Prior,pad.Shared,
                            pad.Rate,at[i],pad.Opening,pad.Inlet);
                    finish=Math.Max(finish,Math.Max(draw,make));
                }
                return finish;
            };
            int[] choice=SphereSchedule.ChooseBundle(offers.Count,score);
            if (choice.Length==0 && !finite && double.IsInfinity(score(new int[0])))
            {
                // Missing a whole stream. Start one verified prerequisite, then re-quote.
                int first=offers.FindIndex(q=>rates[q.Index]<=0 && q.Pad!=null);
                if (first<0) first=offers.FindIndex(q=>q.Pad==null && supply[q.Index]<=0 && open[q.Index]>0);
                if (first>=0) choice=new[]{first};
            }
            if (choice.Length==0 || revision!=context.Revision || !context.AtHome(player)) return false;
            var next=offers[choice[0]];
            int k=next.Index;
            if (next.Pad==null) return StartGrowthLine(items[k],next.Rate,units[k]-loads[k],known);
            if (accepts!=null && !(choice.Length>1 && ResearchFinish!=null) && !accepts(types[k],open[k],next.Pad.ExistingRate+next.Pad.EffectiveAddition,next.Setup))
                return false;
            return CommitBank(types[k],known,next.Pad,window);
        }

        private bool StartGrowthLine(int item,double gap,long units,SurfaceOutlet[] known)
        {
            if (gap<=0 || units<=0 || task!=null || item!=1501 && item!=1503) return false;
            var recipe=LDB.items.Select(item).maincraft;
            if (recipe==null || !GameMain.history.RecipeUnlocked(recipe.ID) || !GameMain.history.ItemUnlocked(item))
                return false;
            try
            {
                var line=new ProductionChain(RemoteIndustry.Current==null ? null : RemoteIndustry.Current.Campaign,
                    recipe,item,gap,known,units,ProductionChain.Purpose.Launch);
                launcherItem=item==1503 ? Silo : Ejector;
                launcherEntity=0; ammunition=item; supplyRate=gap; supplyQuantity=units;
                continuousAmmunition=true; task=line;
                return true;
            }
            catch (ProductionSiteUnavailable) { return false; }
        }

        private long nextMillCheck, nextFreightCheck;

        internal static double LaunchMinutes(long rockets,long sails,double rocketRate,double sailRate)
        {
            return Math.Max(10,Math.Max(rockets/rocketRate,sails/sailRate));
        }

        private bool ReviewFreight(long tick)
        {
            var owner=RemoteIndustry.Current;
            if (scienceFrame || context==null || !context.Scale || owner==null || !owner.Scaling ||
                tick<nextFreightCheck || !context.AtHome(player) || !AutoBuilder.CanStartSurfaceOrder(player)) return false;
            nextFreightCheck=tick+1800;
            var d=context.ReadLaunchDemand();
            long rockets=Math.Max(0,d.PlanSP-d.LoadedR);
            long sails=d.Trusted ? Math.Max(0,d.PlanCP-d.Free-d.LoadedE) : 0;
            if (rockets+sails==0) return false;
            double minutes=LaunchMinutes(rockets,sails,context.Rate(Silo),context.Rate(Ejector));
            var known=supplies.Concat(FactoryStock.In(factory)).Where(IsOpen)
                .GroupBy(o=>o.EntityId).Select(g=>g.First()).ToArray();
            var products=new Dictionary<int,long>();
            var raw=new Dictionary<int,long>();
            var stock=new Dictionary<int,long>();
            var path=new HashSet<int>();
            Action<int,long> price=null;
            price=(id,units)=>{
                if (units<=0 || !path.Add(id)) return;
                long held;
                if (!stock.TryGetValue(id,out held))
                    held=player.package.GetItemCount(id)+MallStock.OwnedReserves(factory,id)
                        .Sum(b=>(long)MallStock.LivePickupCount(factory,b));
                stock[id]=Math.Max(0,held-units);
                units=Math.Max(0,units-held);
                if (units>0)
                {
                    long previous;
                    products.TryGetValue(id,out previous);
                    products[id]=previous+units;
                    bool ore=id==1003 || id==1004;
                    bool gas=id==1120 || id==1121 || id==1011;
                    if (ore && OreExpedition.CanImport(factory,id) || gas && planet.star.planets.Any(p=>
                        p.type==EPlanetType.Gas && p.gasItems!=null && p.gasItems.Contains(id)))
                        raw[id]=products[id];
                    var proto=LDB.items.Select(id);
                    // Price the standard branch unless an alternate has a reserved route.
                    var recipe=id==1124 ? LDB.recipes.Select(33) : id==1123 ? LDB.recipes.Select(31) :
                        proto==null ? null : proto.maincraft;
                    int k=recipe==null || !LayoutPlanner.HasMaterialStreams(recipe) ? -1 : Array.IndexOf(recipe.Results,id);
                    if (!ore && id!=1120 && id!=1011 && k>=0 && GameMain.history.RecipeUnlocked(recipe.ID))
                        for (int i=0;i<recipe.Items.Length;i++)
                            price(recipe.Items[i],ProductionSimulation.CoProductForOutput(units,recipe.ResultCounts[k],recipe.ItemCounts[i]));
                }
                path.Remove(id);
            };
            price(1503,rockets);
            price(1501,sails);
            if (mall!=null) price(1802,(long)Math.Ceiling(mall.FusionBurn*minutes));
            expedition=owner.LaunchRoute(planet,raw,products,known,minutes);
            if (expedition==null) return false;
            Status="발사 원료 수송망 보강 · "+expedition.Status;
            return true;
        }
        private bool GrowLaunchCapacity(long rockets, long sails)
        {
            if (context!=null)
            {
                var outlets=supplies.Concat(FactoryStock.In(factory)).Where(IsOpen).GroupBy(o=>o.EntityId)
                    .Select(g=>g.First()).ToArray();
                return ChooseGrowth(outlets,double.PositiveInfinity,null);
            }
            if (sails > 0 && targetLayer != null)
            {
                var progress = FullSpherePlan.Read(targetLayer);
                long flying;
                ReadSailDemand(out flying);
                sails = Math.Max(0,progress.Cells-progress.Absorbed-flying);
            }
            var known = supplies.Concat(FactoryStock.In(factory)).Where(IsOpen).GroupBy(o => o.EntityId).Select(g => g.First()).ToArray();
            double[] capacity = new double[2], minutes = new double[2];
            int[] types = { Silo, Ejector };
            long[] open = { rockets, sails };
            for (int i = 0; i < types.Length; i++)
            {
                var rows = banks.Where(b => b.Type == types[i]).ToArray();
                long work = Math.Max(0, open[i] - rows.Sum(b => Loaded(b)));
                capacity[i] = rows.Sum(b => SustainedRate(b));
                minutes[i] = work == 0 ? 0 : capacity[i] > 0 ? work / capacity[i] : double.PositiveInfinity;
            }
            foreach (int i in new[] { 0, 1 }.OrderByDescending(k => minutes[k]))
            {
                if (open[i] <= 0 || minutes[i] < minutes[1-i]) continue;
                if (TryAddBank(types[i], open[i], known, double.PositiveInfinity, (type, need, total, setup) =>
                {
                    return LaunchSimulation.ShortensLaunch(need, capacity[i], total - capacity[i], setup, minutes[1-i]);
                })) return true;
            }
            return false;
        }

        // A frame assembler draws sails and feeds the rocket line. Start
        // with one such machine unless an installed feed already does better.
        // Preserve the complete layer's quantities for procurement.
        private double FirstRocketRate(RecipeProto rocket, SurfaceOutlet[] known)
        {
            const int component = 1502;
            int input = Array.IndexOf(rocket.Items, component), result = Array.IndexOf(rocket.Results, ammunition);
            var recipe = LDB.items.Select(component).maincraft;
            int output = recipe == null ? -1 : Array.IndexOf(recipe.Results, component);
            if (input < 0 || result < 0 || output < 0) return supplyRate;
            double one = LDB.items.dataArray.Where(p => p != null && p.prefabDesc != null && p.prefabDesc.isAssembler &&
                GameMain.history.ItemUnlocked(p.ID) && LayoutPlanner.Supports(p, recipe))
                .Select(p => LayoutPlanner.CyclesPerMinute(p, recipe) * recipe.ResultCounts[output]).DefaultIfEmpty(0).Max();
            double installed = new SurfaceSupply(planet, GameMain.history, known).OutletCapacity(component);
            double rate = Math.Max(one, installed) * rocket.ResultCounts[result] / rocket.ItemCounts[input];
            return rate > 0 ? Math.Min(supplyRate, Math.Max(1, rate)) : supplyRate;
        }

        private void BeginLauncher(int item, long remaining)
        {
            ItemProto proto = LDB.items.Select(item);
            if (proto == null || !GameMain.history.ItemUnlocked(item))
                throw new InvalidOperationException(LayoutPlanner.ItemName(item) + " 연구가 필요합니다.");
            if (item == Ejector && !TryEnsureOrbit()) return;
            launcherItem = item;
            launcherEntity = 0;
            ammunition = item == Silo ? proto.prefabDesc.siloBulletId : proto.prefabDesc.ejectorBulletId;
            (item == Silo ? rocketProgress : sailProgress).Reset();
            var known = supplies.Concat(FactoryStock.In(factory)).Where(IsOpen).GroupBy(o => o.EntityId).Select(g => g.First()).ToArray();
            var survey = Survey(item);
            if (TryUseExistingBank(item, proto, survey)) return;
            var reserved = LaunchFeed.AllocatedFeeds(factory, item, ammunition);
            var outlets = known.Where(o => !reserved.Contains(o.EntityId)).ToArray();
            var boxes = MallStock.In(factory).Where(b => b.Item == ammunition && PlayerStock.CanConnect(factory,b.Entity,ammunition) && !reserved.Contains(b.Entity) && b.Find(factory) != null &&
                (b.SpareExport(FactoryStock.RefillRate(factory, b.Entity)) > 0 ||
                b.Exports==0 && b.Find(factory).GetItemCount(ammunition)>=remaining)).ToArray();
            bool sustained = outlets.Any(o => o.ItemId == ammunition && PlayerStock.CanConnect(factory,o.EntityId,ammunition) && o.PerMinute > 0 && !o.Finite && o.SelfFed &&
                FactoryStock.PickupLoad(factory, o.EntityId) == 0) || boxes.Length > 0;
            if (remaining > Refill && !sustained && !attemptedSupply.Contains(item) &&
                !HasProtectedBatch(ammunition,Math.Min((long)Refill,OpenDemand(item))))
            {
                var recipe = LDB.items.Select(ammunition).maincraft;
                supplyRate = Math.Max(1, FactoryExpansion.Rate(recipe, ammunition, remaining, 0));
                if (item == Silo && AutomationActor.IsCompanion && !scienceFrame)
                    supplyRate = FirstRocketRate(recipe, known);
                if (item == Ejector && MallStock.In(factory).Any(b => b.Item == ammunition && b.Exports > 0 &&
                    FactoryStock.RefillRate(factory, b.Entity) > 0))
                {
                    // Frame production already owns this sail output. Size the independent
                    // starter feed for the first ejector; later banks quote their own draw.
                    int cycle = proto.prefabDesc.ejectorChargeFrame + proto.prefabDesc.ejectorColdFrame;
                    if (cycle > 0) supplyRate = Math.Min(supplyRate, 3600.0 / cycle);
                }
                supplyQuantity = remaining;
                try { PlanAmmunition(recipe); }
                catch (ProductionSiteUnavailable) { }
                attemptedSupply.Add(item);
                // A new import owns the worker until its outlet is known.
                // ResumeAmmunitionPlan would otherwise replace a second job
                // created for a site that was surveyed before the shipment.
                if (task != null || expedition != null) return;
            }
            site=null;
            if (sustained && remaining>Refill)
            {
                var first=new LaunchFeed(player,survey,proto,ammunition,remaining) { FailedSites=failedSites };
                if (context!=null) first.MaxMachines=Math.Max(0,context.Target(item)-context.Installed(item)-
                    ConstructionRecovery.PendingLaunchers(factory,item));
                if (first.MaxMachines>0) site=first.Find(outlets,boxes,known);
            }
            // A protected batch can start a few launches but cannot supply the
            // shell indefinitely. Give the frame line its own guaranteed inlet.
            if(site==null && item==Ejector && AutomationActor.IsCompanion && !scienceFrame &&
                !attemptedSupply.Contains(item) &&
                remaining>3L*LDB.items.Select(ammunition).StackSize &&
                MallStock.In(factory).Any(b=>b.Item==ammunition && b.Exports>0 &&
                    FactoryStock.RefillRate(factory,b.Entity)>0))
            {
                var recipe=LDB.items.Select(ammunition).maincraft;
                int cycle=proto.prefabDesc.ejectorChargeFrame+proto.prefabDesc.ejectorColdFrame;
                supplyRate=Math.Max(1,Math.Min(FactoryExpansion.Rate(recipe,ammunition,remaining,0),3600d/Math.Max(1,cycle)));
                supplyQuantity=remaining;
                attemptedSupply.Add(item);
                try { PlanAmmunition(recipe); }
                catch(ProductionSiteUnavailable) { }
                if(expedition!=null) return;
                if(task!=null)
                {
                    Status="다이슨 스피어 부품용 돛을 보존하고 발사용 태양 돛 전용 생산선 건설";
                    return;
                }
            }
            if (site != null)
            {
                task = new AutoBuilder(site.Layout, site.Approach, proto.name + "·탄약 벨트·분류기 건설", known, site.Power, beltSource: site.Source) {
                    CheckDedicatedExport = site.CheckAmmunition };
                placingLauncher = true;
                return;
            }
            // A supply tower can be between shipments when a powered layout
            // has to move. Keep a real producer's dedicated depot in play.
            // Quote only the stock already paid for, never the entire layer
            // against an inlet whose measured rate has dropped to zero.
            if (AutomationActor.IsCompanion && !scienceFrame && remaining>3L*LDB.items.Select(ammunition).StackSize &&
                TryStockedFeed(item,proto,remaining,known,survey)) return;
            survey.AvoidSite=GameMain.gameTick<retryApproachAt?failedApproachSite:null;
            pendingSite=survey;
            ContinueLaunchSurvey();
        }

        private bool TryStockedFeed(int item,ItemProto proto,long remaining,SurfaceOutlet[] known,LaunchSite survey)
        {
            FactoryStock.Changed(factory);
            bool waiting=false;
            foreach(var box in MallStock.In(factory).Where(b=>b.Item==ammunition && b.Exports==0 && PlayerStock.CanConnect(factory,b.Entity,ammunition)))
            {
                var store=box.Find(factory);
                if (store==null || !LaunchFeed.HasProductionPath(factory,box.Entity,ammunition)) continue;
                waiting=true;
                int stock=store.GetItemCount(ammunition);
                if (stock<Refill) continue;
                var feed=new LaunchFeed(player,survey,proto,ammunition,Math.Min(remaining,stock)) { FailedSites=failedSites };
                if (context!=null) feed.MaxMachines=Math.Max(0,context.Target(item)-context.Installed(item)-
                    ConstructionRecovery.PendingLaunchers(factory,item));
                if (feed.MaxMachines<=0) continue;
                var row=feed.Find(new SurfaceOutlet[0],new[]{box},known);
                if (row!=null && CommitBank(item,known,row,double.PositiveInfinity)) return true;
            }
            if (!waiting) return false;
            nextTick=GameMain.gameTick+1800;
            Status=proto.name+" · 전용 탄약 공급선과 전력 재확인";
            return true;
        }

        private void ContinueLaunchSurvey()
        {
            var proto=LDB.items.Select(launcherItem);
            try { site = pendingSite.Find(proto, stalledLaunchers); }
            catch (ProductionSiteUnavailable e)
            {
                pendingSite=null;
                Status = e.Message + " · 가동 중인 공장 유지, 30초 뒤 전력·부지 재조사";
                nextTick = GameMain.gameTick + 1800;
                return;
            }
            if(site==null)
            {
                Status=proto.name+" 발사·전력 확보 부지 탐색 중 · "+pendingSite.Inspected+"곳";
                nextTick=GameMain.gameTick+1;
                return;
            }
            pendingSite=null;
            selectedOrbit = site.Orbit;
            if (site.EntityId > 0)
                BindLauncher(site.EntityId);
            else if(site.AccessPath!=null && site.AccessPath.Length>0)
            {
                walk=new SurfaceWalk(player,site.AccessPath);
                approachingLaunchSite=true;
                Status="발사대 작업 위치로 "+(site.AccessPath.FlightAltitude>0?"비행":"우회 이동");
            }
            else
                StartStandaloneConstruction();
        }

        private void StartStandaloneConstruction()
        {
            task=new AutoBuilder(site.Layout,site.Approach,LDB.items.Select(launcherItem).name+" 자동 건설",supplies.ToArray(),site.Power) {
                RecheckUnpaidLayout=true };
            placingLauncher=true;
        }

        private SurfaceWalk ApproachLauncher(Vector3 position)
        {
            const float interaction=9f;
            var map=SurfaceGround.Map(planet,player.position);
            var path=SurfaceWalk.RetraceApproach(player,position,interaction) ?? map.FindInteraction(position,7,interaction) ??
                SurfaceGround.FlightPath(player,position,interaction,p=>(p-position).sqrMagnitude<=interaction*interaction);
            return path==null ? SurfaceWalk.BeginApproach(player,position,7,interaction) : new SurfaceWalk(player,path,position,7,interaction);
        }

        private bool CollectFrameSurplus(long outstanding)
        {
            const int sail=1501;
            if(!AutomationActor.IsCompanion || scienceFrame || targetLayer==null || plannedStructure<=0 ||
                outstanding<=0 || ReadProgress().Built!=plannedStructure) return false;
            var proto=LDB.items.Select(sail);
            int room=ReactorFuel.Room(player.package,proto);
            if(room<=0) return false;
            foreach(var box in MallStock.In(factory).Where(b=>b.Item==sail && b.Exports>0 && b.Find(factory)!=null)
                .OrderBy(b=>(factory.entityPool[b.Entity].pos-player.position).sqrMagnitude))
            {
                int spare=LaunchFeed.SurplusSails(factory,box,true);
                if(spare<=0) continue;
                var stop=factory.entityPool[box.Entity].pos;
                if((stop-player.position).sqrMagnitude>64)
                {
                    var route=SurfaceWalk.PickupPath(player,SurfaceGround.Survey(planet,player.position),stop,6);
                    if(route==null) continue;
                    walk=new SurfaceWalk(player,route,stop,6,8);
                    Status="구조물 완공 · 전용 창고의 남은 태양 돛 수거 중";
                    return true;
                }
                int count=(int)Math.Min(outstanding,Math.Min(proto.StackSize,Math.Min(room,spare)));
                var store=box.Find(factory);
                int taken=MallStock.Transfer(store,player.package,sail,count);
                if(taken==0) continue;
                FactoryStock.Collected(factory,store,sail,taken);
                ReleasedSails+=taken;
                Status="구조물 완공 · 태양 돛 "+taken+"개를 쉘 발사용으로 운반";
                return true;
            }
            return false;
        }

        // An empty launcher between two physical shots is not evidence
        // that a stocked receiver needs an additional import expedition.
        private long lastRocket,rocketAt=-1;
        internal static bool InCadence(long tick,long last)
        {
            return last>=0 && tick>=last && tick-last<7200;
        }
        private void BeginSupply(int item, int batch, long outstanding)
        {
            if(item==1501 && CollectFrameSurplus(outstanding)) return;
            SurfaceOutlet[] known = supplies.Concat(FactoryStock.In(factory)).Where(source => source.ItemId == item && IsOpen(source))
                .GroupBy(source => source.EntityId).Select(group => group.First()).ToArray();
            if (known.Length > 0 || HasProtectedBatch(item,batch) || MallStock.In(factory).Where(b => b.Item == item && b.Exports == 0).Any(b =>
                PlayerStock.CanConnect(factory,b.Entity,item) && FactoryStock.BoxRate(factory,b.Entity)>0 || b.PickupCount(factory)>=batch))
            {
                task = new AutoBuilder(item, batch, known);
                return;
            }
            SupplyPause paused;
            if (pausedSupply.TryGetValue(launcherItem, out paused))
            {
                paused.Collectable = false;
                return;
            }
            ItemProto proto = LDB.items.Select(item);
            RecipeProto recipe = proto == null ? null : proto.maincraft;
            if (recipe == null)
                throw new InvalidOperationException(LayoutPlanner.ItemName(item) + " 생산 레시피를 찾지 못했습니다.");
            // Supply at least the launcher cadence on paper when the local map supports it.
            PrefabDesc launcher = LDB.items.Select(launcherItem).prefabDesc;
            int charge = launcherItem == Silo ? launcher.siloChargeFrame : launcher.ejectorChargeFrame;
            int cool = launcherItem == Silo ? launcher.siloColdFrame : launcher.ejectorColdFrame;
            double desired = (charge + cool > 0 ? 3600.0 / (charge + cool) : 1) * site.Power;
            supplyRate = Math.Max(1, desired);
            supplyQuantity = outstanding;
            ResumeAmmunitionPlan(true);
        }

        private void ResumeAmmunitionPlan(bool recurring)
        {
            try { PlanAmmunition(LDB.items.Select(ammunition).maincraft, recurring); }
            catch (ProductionSiteUnavailable failure)
            {
                if (supplyRate > 1) throw;
                if (launcherEntity <= 0)
                {
                    // A failed first supply project can already have built
                    // the ingredient lines. Re-enter BeginLauncher, which can
                    // place the launcher and service it from their receipts.
                    if (!AutomationActor.IsCompanion || !attemptedSupply.Contains(launcherItem)) throw;
                    Status = failure.Message;
                    return;
                }
                PauseSupply(failure);
            }
        }

        private bool HasProtectedBatch(int item,long quantity)
        {
            if (quantity <= 0) return false;
            if (player.package.GetItemCount(item) >= quantity) return true;
            // The collection job rechecks the live reserve at pickup. A paid batch can
            // start the first launcher while the main consumer keeps its protection.
            long threshold = Math.Max(12L,quantity);
            return ReactorFuel.Room(player.package,LDB.items.Select(item)) >= quantity &&
                MallStock.In(factory).Any(b => b.Item == item && b.Exports > 0 && b.PickupCount(factory) >= threshold);
        }

        private void PlanAmmunition(RecipeProto recipe, bool allowRecurring = true)
        {
            // The first photon receiver can run on a partial frame. Use a real
            // assembler and the paid parts on hand before quoting an entire
            // planet-wide production chain for thousands of later launches.
            if (scienceFrame && launcherItem == Silo)
            {
                long paid = Math.Min(supplyQuantity,FundedAmmoBatches(ammunition));
                if (paid > 0)
                {
                    try
                    {
                        long batch = Math.Min(ResearchSupply.DeliveryBatch, paid);
                        for (int i=0;i<recipe.Items.Length;i++)
                        {
                            int item=recipe.Items[i];
                            int room=RemoteProcurement.CargoRoom(player,item,recipe.Items.Length+1);
                            batch=Math.Min(batch,(room+(long)player.package.GetItemCount(item))/recipe.ItemCounts[i]);
                        }
                        if (batch <= 0) throw new ProductionSiteUnavailable("첫 로켓 생산분의 자재를 운반할 가방 공간 부족");
                        // Keep each relay the same size so the last shipment is
                        // paid for in full. Avoid a tiny lot for prime totals.
                        for (long candidate=batch; candidate>=Math.Max(1,batch/2); candidate--)
                            if (paid%candidate==0) { batch=candidate; break; }
                        var lot = ProductionChain.FundedStudyLot(recipe, ammunition,
                            Math.Min(supplyRate, Math.Max(1, FactoryExpansion.Rate(recipe, ammunition, paid, 0))),
                            supplies.ToArray(), batch);
                        if (lot.UsesStockedInput())
                        {
                            lot.StudyTech = DysonForecast.MissionTech;
                            lot.StudyDemand = paid;
                            // A lot discovered after the first launcher was
                            // commissioned still replaces the speculative bill.
                            sciencePoints = Math.Min(sciencePoints,Committed(Silo) +
                                (launcherEntity > 0 ? ReadLoaded() : 0) + paid);
                            task = lot;
                            continuousAmmunition = false;
                            return;
                        }
                        lot.Dispose();
                    }
                    catch (ProductionSiteUnavailable) { }
                }
            }
            bool recurring = allowRecurring && supplyQuantity > Refill;
            MissingFactoryFeed import = null;
            for (;;)
            {
                try
                {
                    task = recurring && context!=null && context.Scale && RemoteIndustry.Current!=null ?
                        new ProductionChain(RemoteIndustry.Current.Campaign,recipe,ammunition,supplyRate,supplies.ToArray(),
                            supplyQuantity,ProductionChain.Purpose.Launch) :
                        new ProductionChain(recipe, ammunition, supplyRate, supplies.ToArray(), supplyQuantity,
                        unlockedOnly: recurring, continuous: recurring, stockFinalProduct: recurring);
                    continuousAmmunition = recurring;
                    return;
                }
                catch (MissingFactoryFeed need)
                {
                    // A missing feed at the full-shell rate can already be on a slower local
                    // belt. Try the smaller paid chains before committing a station or flight.
                    import = need;
                    if (supplyRate > 1) supplyRate = Math.Max(1, supplyRate / 2);
                    else if (StartAmmunitionImport(need)) return;
                    else recurring = false;
                }
                catch (InvalidOperationException error)
                {
                    if (!(error is ProductionSiteUnavailable || error is SupplyShortage)) throw;
                    if (supplyRate > 1) supplyRate = Math.Max(1, supplyRate / 2);
                    else if (recurring && import != null && StartAmmunitionImport(import)) return;
                    else if (recurring) recurring = false;
                    else throw;
                }
            }
        }

        private bool RedundantImport(int material)
        {
            return material==1121 && AutomationActor.IsCompanion && lastRocket>0 &&
                factory.transport!=null && (InCadence(GameMain.gameTick,rocketAt) ||
                    OreExpedition.NeededResearch(game.history,player.mecha).Length>0) &&
                factory.transport.stationPool.Take(factory.transport.stationCursor).Any(h=>h!=null && h.id>0 &&
                    h.storage!=null && FactoryStock.Generation(factory,h.entityId)>0 && FreightNetwork.StandingDemand(h,material) &&
                    FreightNetwork.HasOutlet(h,material) && h.storage.Any(x=>x.itemId==material &&
                        (x.count>0 || x.remoteOrder>0)));
        }

        private bool StartAmmunitionImport(MissingFactoryFeed need)
        {
            // Keep a working receiver when the alternative would first
            // have to open an unrelated mining research chain.
            if (RedundantImport(need.Material)) return false;
            if (!attemptedImports.Add(need.Material)) return false;
            try { expedition = StationSupply.Recurring(need, supplies.ToArray()); }
            catch (ProductionSiteUnavailable) { return false; }
            resumeAmmunition = true;
            Status = expedition.Status;
            return true;
        }

        private void EnsureOrbit() { TryEnsureOrbit(); }

        private bool TryEnsureOrbit()
        {
            if (PadOrbit(sphere)) return true;
            Status="사용 가능한 태양 돛 궤도 대기 · 사출 보류";
            nextTick=GameMain.gameTick+600;
            return false;
        }

        // PadOrbit checks existence. Choose among actual firing windows at
        // assignment, when we know which ejector must be able to reach it.
        private int LiveOrbit(int entity,int selected)
        {
            var swarm=sphere.swarm;
            if(selected<=0 || LaunchContext.Usable(swarm,selected)) return selected;
            if(swarm==null || swarm.orbits==null || !Controlled(entity,Ejector)) return 0;
            var window=new LaunchWindow(planet,sphere,GameMain.gameTick);
            int best=0,shots=-1;
            for(int i=1;i<swarm.orbitCursor && i<swarm.orbits.Length;i++)
            {
                if(!LaunchContext.Usable(swarm,i)) continue;
                int n=window.Evaluate(factory.entityPool[entity].pos,LDB.items.Select(Ejector).prefabDesc,1,null,i).Shots;
                if(n>shots) { best=i; shots=n; }
            }
            if(best==0) return 0;
            if(context!=null) assigned[entity]=best;
            Standalone pad;
            if(standalone.TryGetValue(Ejector,out pad) && pad.Entity==entity) pad.Orbit=best;
            UnityEngine.Debug.Log("DSP Layout Planner site search: orbit replaced entity="+entity+" old="+selected+" new="+best);
            return best;
        }

        private int PreferredOrbit(int entity,int selected)
        {
            if(selected<=0 || sphere.swarm.orbitCursor<=2 || !Controlled(entity,Ejector)) return selected;
            var occupied=new HashSet<int>();
            foreach(var body in sphere.starData.planets)
            {
                var f=body==null ? null : body.factory;
                var sys=f==null ? null : f.factorySystem;
                if(sys==null || sys.ejectorPool==null) continue;
                for(int k=1;k<sys.ejectorCursor;k++)
                {
                    var unit=sys.ejectorPool[k];
                    if(unit.id==k && unit.orbitId>0 && FactoryStock.Foreign(f,unit.entityId))
                        occupied.Add(unit.orbitId);
                }
            }
            if(!occupied.Contains(selected)) return selected;
            var sky=new LaunchWindow(planet,sphere,GameMain.gameTick);
            int best=selected,shots=0;
            for(int i=1;i<sphere.swarm.orbitCursor;i++)
            {
                if(occupied.Contains(i) || !LaunchContext.Usable(sphere.swarm,i)) continue;
                int n=sky.Evaluate(factory.entityPool[entity].pos,LDB.items.Select(Ejector).prefabDesc,1,null,i).Shots;
                if(n>shots) { best=i; shots=n; }
            }
            return best;
        }

        internal static bool PadOrbit(DysonSphere sphere)
        {
            if(sphere==null || sphere.swarm==null || sphere.swarm.orbits==null) return false;
            DysonSwarm swarm = sphere.swarm;
            for (int id = 1; id < swarm.orbitCursor; id++)
                if (swarm.orbits[id].id == id && swarm.orbits[id].enabled)
                    return true;
            float radius = sphere.defOrbitRadius;
            sphere.QuerySwarmRadius(ref radius);
            return sphere.CheckSwarmRadius(radius)==0 && swarm.NewOrbit(radius,Quaternion.identity)>0;
        }

        private void AdvanceTask(string status)
        {
            // A delayed ship can restart the original belt during the site
            // survey. Keep paid builds and resume service of the other row.
            if (inspection!=null && inspection==task && inspection.IsUnpaidSurvey && banks.Contains(inspectedBank))
            {
                int type=inspectedBank.Type;
                long launched=banks.Count(b=>b.Type==type)>1 ? 0 : Committed(type);
                long loaded=Loaded(inspectedBank);
                if (inspectedBank.Feed.Resumed(launched,loaded))
                {
                    inspectedBank.Feed.Observe(GameMain.gameTick,launched,loaded,inspectedBank.Design.Rate);
                    task.Dispose();
                    task=null;
                    inspection=null;
                    inspectedBank=null;
                    Status=status+"\n기존 발사대의 탄약 공급 재개 확인";
                    return;
                }
            }
            else { inspection=null; inspectedBank=null; }
            try { task.Tick(); }
            catch (ProductionSiteUnavailable failure)
            {
                if (context!=null && (task is AutoBuilder && ((AutoBuilder)task).HasCommittedConstruction ||
                    task is ProductionChain && ((ProductionChain)task).HasCommittedConstruction)) throw;
                var import = failure as MissingFactoryFeed;
                if (task is ProductionChain && import != null && supplyRate <= 1 && StartAmmunitionImport(import))
                {
                    task.Dispose();
                    task = null;
                    return;
                }
                if (placingLauncher && site.Launchers == null && task is AutoBuilder &&
                    !((AutoBuilder)task).HasCommittedConstruction && !LandingGround.Fits(factory,site.Layout))
                {
                    failedApproachSite=site.Layout[site.Layout.Length-1].lpos;
                    retryApproachAt=GameMain.gameTick+3600;
                    task.Dispose();
                    task=null;
                    placingLauncher=false;
                    Status=status+"\n자재 준비 중 발사 부지 변경 · 기존 설비 보존 후 새 위치 조사";
                    return;
                }
                if (placingLauncher && site.Launchers != null)
                {
                    if(UnityEngine.Debug.unityLogger.logEnabled)
                        UnityEngine.Debug.Log("DSP Layout Planner site search: launch replan="+launcherItem+" reason="+failure.Message);
                    Status = status + "\n발사대 공급선 재조사 · " + failure.Message;
                    failedSites.Reject(site.FeedKey,GameMain.gameTick);
                    nextExpansionSurvey=0;
                    placingLauncher = false;
                    task.Dispose();
                    task = null;
                    return;
                }
                if (task is ProductionChain && continuousAmmunition && supplyRate <= 1)
                {
                    task.Dispose();
                    task = null;
                    ResumeAmmunitionPlan(false);
                    return;
                }
                if (task is ProductionChain && supplyRate <= 1 && launcherEntity == 0 && attemptedSupply.Contains(launcherItem))
                {
                    task.Dispose();
                    task = null;
                    return;
                }
                if (task is ProductionChain && supplyRate <= 1 && launcherEntity > 0)
                {
                    task.Dispose();
                    task = null;
                    PauseSupply(failure);
                    Status = status;
                    return;
                }
                if (!(task is ProductionChain) || supplyRate <= 1)
                    throw;
                task.Dispose();
                task = null;
                supplyRate = Math.Max(1, supplyRate / 2);
                ResumeAmmunitionPlan(true);
                Status = status + "\n부지·공급 제약을 반영해 발사체 라인을 " + supplyRate.ToString("0.##") + "개/분으로 다시 계산했습니다.";
                return;
            }
            Status = status + "\n" + task.Status;
            if (!task.Complete)
                return;
            var chain = task as ProductionChain;
            if (chain != null)
                supplies.AddRange(chain.GetOutputs());
            if (placingLauncher)
            {
                var builder = (AutoBuilder)task;
                if (site.Launchers == null)
                {
                    int built=builder.GetFacility(launcherItem);
                    if (context!=null) context.Commission(built,launcherItem,0,0,0);
                    BindLauncher(built);
                }
                else
                {
                    foreach (var part in site.Layout.Where(p => p.desc.isInserter && p.filterId == ammunition))
                    {
                        int id = builder.GetBuiltEntity(part);
                        int inserterId = factory.entityPool[id].inserterId;
                        if (inserterId <= 0) throw new InvalidOperationException("발사대 분류기 건설을 확인할 수 없습니다.");
                        var arm = factory.factorySystem.inserterPool[inserterId];
                        int pickup = part.input == null ? part.inputObjId : builder.GetBuiltEntity(part.input);
                        if (pickup <= 0 || arm.id != inserterId || arm.pickTarget != pickup ||
                            arm.insertTarget != builder.GetBuiltEntity(part.output) || arm.filter != 0 && arm.filter != ammunition)
                            throw new InvalidOperationException("발사대 분류기의 실제 탄약 벨트와 투입구가 설계와 다릅니다.");
                    }
                    bool drop=context!=null && partial && site.Source==null && site.SourceBox==0 &&
                        site.Dedicated && site.Opening>0 && site.Launchers.Length==1;
                    if (context!=null)
                        foreach (var machine in site.Launchers)
                        {
                            var arm=site.Layout.Single(p=>p.desc.isInserter && p.output==machine);
                            int head=drop ? builder.GetBuiltEntity(site.Layout.First(p=>p.desc.isBelt)) :
                                site.Source==null ? site.SourceBox : site.Source.EntityId;
                            int id=builder.GetBuiltEntity(machine);
                            context.Commission(id,launcherItem,builder.GetBuiltEntity(arm),builder.GetBuiltEntity(arm.input),head);
                            if (drop)
                            {
                                // A magazine buys shots, never a recurring feed.
                                site.Rate=0;
                                FactoryStock.Changed(factory);
                                bool ready=CollectParcel(context.Receipts[id],ParcelSize(launcherItem,
                                    OpenDemand(launcherItem),context.Loaded(launcherItem),site.Opening));
                                UnityEngine.Debug.Log("DSP Layout Planner site search: paid pad tick="+GameMain.gameTick+
                                    " type="+launcherItem+" entity="+id+" belt="+head+" ready="+ready);
                            }
                        }
                    PlayerStock.Used(factory,site.Source==null ? site.SourceBox : site.Source.EntityId,ammunition,0);
                    RegisterRow(launcherItem, site.Launchers.Select(builder.GetBuiltEntity).ToArray(), site.Orbits, site);
                    FactoryStock.Changed(factory);
                    CheckBanks();
                }
                placingLauncher = false;
                (launcherItem == Silo ? rocketProgress : sailProgress).Reset();
            }
            // A new ammunition line needs time for its first delivery.
            else if (chain != null) (launcherItem == Silo ? rocketProgress : sailProgress).Reset();
            task.Dispose();
            task = null;
        }

        private long[] SupplyCapacity()
        {
            var grid=factory.powerSystem;
            var result=new long[grid.netCursor];
            for (int i=1;i<result.Length;i++)
            {
                var network=grid.netPool[i];
                if (network!=null && network.id==i) result[i]=network.energyCapacity;
            }
            return result;
        }

        internal static bool RetrySupply(long tick,long parked,bool sameSite,long[] previous,long[] capacity)
        {
            // Poll the route revision and individual grids at the ordinary
            // survey boundary. Requote once a minute even for changes invisible
            // to the map (e.g. a restored sorter filter or a freed belt).
            if (!sameSite || tick-parked>=3600 || previous.Length!=capacity.Length) return true;
            if (tick-parked<600) return false;
            for (int i=1;i<capacity.Length;i++)
                if (capacity[i]>previous[i]) return true;
            return false;
        }

        private void PauseSupply(ProductionSiteUnavailable failure)
        {
            var p = new SupplyPause {
                Equipment = launcherItem, Ammo = ammunition, Reason = failure.Message,
                Entities = factory.entityCount, Blueprints = factory.prebuildCount,
                Position = player.position, LastLaunch = Committed(launcherItem), LastProgress = GameMain.gameTick,
                Parked=GameMain.gameTick, Site=new SurfaceGround.SiteState(factory), Capacity=SupplyCapacity(),
                NextSurvey = GameMain.gameTick + 300
            };
            p.Batches = FundedAmmoBatches(p.Ammo);
            pausedSupply[p.Equipment] = p;
        }

        private long FundedAmmoBatches(int ammo)
        {
            var recipe = LDB.items.Select(ammo).maincraft;
            var boxes = MallStock.In(factory);
            long batches = long.MaxValue;
            for (int i = 0; i < recipe.Items.Length; i++)
            {
                int item = recipe.Items[i];
                long stock = player.package.GetItemCount(item) + boxes.Where(b => b.Item == item).Sum(b => (long)b.PickupCount(factory));
                for (int s = 1; s < factory.transport.stationCursor; s++)
                {
                    var station = factory.transport.stationPool[s];
                    if (station != null && station.id == s && station.storage != null && FactoryStock.Generation(factory,station.entityId)>0)
                        foreach (var slot in station.storage)
                            if (slot.itemId == item && slot.remoteLogic == ELogisticStorage.Demand)
                                stock += Math.Max(0, slot.count + Math.Min(0, slot.remoteOrder));
                }
                batches = Math.Min(batches, stock / recipe.ItemCounts[i]);
            }
            return batches;
        }

        private bool WaitingForSupply(int type, long tick)
        {
            SupplyPause p;
            if (!pausedSupply.TryGetValue(type, out p)) return false;
            if (tick < p.NextSurvey) return !p.Collectable;
            p.NextSurvey = tick + 300;
            long launched = Committed(type);
            if (p.LastLaunch != launched) { p.LastLaunch = launched; p.LastProgress = tick; }
            bool changed = factory.entityCount != p.Entities || factory.prebuildCount != p.Blueprints;
            Vector3 stand;
            if (changed || (player.position - p.Position).sqrMagnitude > player.mecha.buildArea * player.mecha.buildArea &&
                    SurfaceGround.TryStand(planet, player.position, out stand) ||
                FundedAmmoBatches(p.Ammo) >= p.Batches + 1 ||
                RetrySupply(tick,p.Parked,p.Site.Matches(factory),p.Capacity,SupplyCapacity()))
            {
                pausedSupply.Remove(type);
                return false;
            }
            p.Collectable = player.package.GetItemCount(p.Ammo) > 0 || MallStock.In(factory).Any(b => b.Item == p.Ammo &&
                b.PickupCount(factory) >= (b.Exports == 0 ? 1 : Refill)) ||
                FactoryStock.In(factory).Any(o => o.ItemId == p.Ammo && IsOpen(o) && o.HasCargo(factory));
            return !p.Collectable;
        }

        private long ReadSailDemand(out long flight)
        {
            if (context!=null)
            {
                var d=context.ReadLaunchDemand();
                flight=d.Flight;
                return d.OpenCP+flight;
            }
            long cells = 0;
            var swarm = sphere.swarm;
            flight = swarm.sailCount;
            // A converted bullet remains allocated for its visual fade after AddSolarSail.
            for (int i = 1; i < swarm.bulletCursor; i++)
            {
                var bullet = swarm.bulletPool[i];
                int orbit = bullet.state;
                if (bullet.id == i && orbit > 0 && orbit < swarm.orbitCursor && swarm.orbits[orbit].id == orbit) flight++;
            }
            foreach (var layer in sphere.layersIdBased)
            {
                if (layer == null) continue;
                for (int i = 1; i < layer.nodeCursor; i++)
                {
                    var node = layer.nodePool[i];
                    if (node == null || node.id != i) continue;
                    if (targetLayer != null && targetLayer != layer) flight -= node.cpOrdered;
                    else if (node.sp == node.spMax)
                        cells += LaunchSimulation.SailHeadroom(node.cpReqOrder, node.cpOrdered,
                            GameMain.history.solarSailLife, GameMain.history.dysonNodeAbsorbInterval);
                }
            }
            flight = Math.Max(0, flight);
            return cells;
        }

        private void CheckBanks()
        {
            if (context!=null)
            {
                context.Reconcile();
                ClearInvalidSelections();
                var d=context.ReadLaunchDemand();
                long permits=SailPermits(d);
                var desc=LDB.items.Select(Ejector).prefabDesc;
                if (desc.ejectorChargeFrame+desc.ejectorColdFrame<=6) permits=0;
                var sys=factory.factorySystem;
                foreach (var x in context.Receipts.Values.Where(r=>r.Type==Ejector && !r.Quarantined)
                    .OrderByDescending(r=>sys.ejectorPool[r.Component].bulletCount>0)
                    .ThenByDescending(r=>sys.ejectorPool[r.Component].time).ThenBy(r=>r.Entity))
                {
                    int orbit;
                    var unit=sys.ejectorPool[x.Component];
                    if (permits>0 && assigned.TryGetValue(x.Entity,out orbit) && orbit>0 &&
                        (orbit=LiveOrbit(x.Entity,orbit))>0 &&
                        (unit.bulletCount>0 || Effective(x.Entity,Ejector)>0) &&
                        FactorySurvey.NetworkFraction(factory.powerSystem,unit.pcId,x.Entity)>0)
                    { context.Orbit(x.Entity,orbit,false); --permits; }
                    else context.Orbit(x.Entity,0,false);
                }
            }
            // All rows see the same swarm in this six-tick poll. Recount it
            // once, and only allocate a replacement row if a launcher is gone.
            bool checkedSails = false, active = false;
            for (int row = banks.Count - 1; row >= 0; row--)
            {
                var bank = banks[row];
                int type = bank.Type;
                if (context==null && type == Ejector && !checkedSails)
                {
                    long flying;
                    active = ReadSailDemand(out flying) > flying;
                    checkedSails = true;
                }
                List<int> keep = null;
                for (int i = 0; i < bank.Entities.Length; i++)
                {
                    int id = bank.Entities[i];
                    EntityData entity = id > 0 && id < factory.entityCursor ? factory.entityPool[id] : default(EntityData);
                    if (!Controlled(id,type) || entity.id != id || entity.protoId != type || (entity.pos - bank.Positions[i]).sqrMagnitude > 0.05f)
                    {
                        if (keep == null) keep = Enumerable.Range(0, i).ToList();
                        continue;
                    }
                    if (keep != null) keep.Add(i);
                    if (context!=null || type != Ejector || entity.ejectorId <= 0) continue;
                    int orbit = active ? LiveOrbit(id,bank.Orbits[i]) : 0;
                    if(orbit>0) bank.Orbits[i]=orbit;
                    EjectorComponent[] ejectors = factory.factorySystem.ejectorPool;
                    ejectors[entity.ejectorId].autoOrbit = false;
                    if (ejectors[entity.ejectorId].orbitId != orbit) ejectors[entity.ejectorId].SetOrbit(orbit);
                }
                if (keep == null) continue;
                if (keep.Count == 0)
                {
                    banks.RemoveAt(row);
                    if (launcherItem == type) launcherEntity = 0;
                }
                else KeepLaunchers(bank, keep);
            }
        }

        private static void KeepLaunchers(Bank bank, List<int> keep)
        {
            bank.Design.Rate *= (double)keep.Count / bank.Entities.Length;
            bank.Entities = keep.Select(i => bank.Entities[i]).ToArray();
            bank.Positions = keep.Select(i => bank.Positions[i]).ToArray();
            bank.Orbits = keep.Select(i => bank.Orbits[i]).ToArray();
            if (bank.PreviousOrbits != null)
            {
                bank.PreviousOrbits = keep.Select(i => bank.PreviousOrbits[i]).ToArray();
                bank.PreviousAuto = keep.Select(i => bank.PreviousAuto[i]).ToArray();
            }
        }

        private void RegisterRow(int type, int[] entities, int[] orbits, LaunchSite.Plan design)
        {
            if(context==null && entities.Any(id=>!Controlled(id,type))) return;
            if(type==Ejector)
                for(int i=0;i<entities.Length;i++) orbits[i]=PreferredOrbit(entities[i],orbits[i]);
            if (context!=null)
            {
                if (entities.Any(id=>!Controlled(id,type))) throw new InvalidOperationException("Unowned launcher");
                for (int i=0;i<entities.Length;i++) assigned[entities[i]]=orbits[i];
                ++context.Revision;
            }
            var row = new Bank { Type = type, Entities = entities, Positions = entities.Select(id => factory.entityPool[id].pos).ToArray(),
                Orbits = orbits, Design = design };
            if (type == Ejector)
            {
                var ejectors = factory.factorySystem.ejectorPool;
                row.PreviousOrbits = entities.Select(id => ejectors[factory.entityPool[id].ejectorId].orbitId).ToArray();
                row.PreviousAuto = entities.Select(id => ejectors[factory.entityPool[id].ejectorId].autoOrbit).ToArray();
            }
            // Allow a newly tapped sail depot to refill before a speculative
            // factory project ties up the builder. Pad bids, freight, repairs
            // and ammunition service continue throughout this grace period.
            if (type==Ejector && context==null && targetLayer!=null && design.SourceBox>0 &&
                AutomationActor.IsCompanion && !scienceFrame && banks.Any(b=>b.Type==Silo))
                nextMall=Math.Max(nextMall,GameMain.gameTick+108000);
            banks.Add(row);
        }

        private bool TryUseExistingBank(int type, ItemProto proto, LaunchSite survey)
        {
            return Discover(type,proto,survey,ammunition);
        }

        private bool Discover(int type,ItemProto proto,LaunchSite survey,int ammunition)
        {
            var owned = new HashSet<int>(banks.Where(b => b.Type == type).SelectMany(b => b.Entities));
            bool added = false;
            var grid = new SurfacePower(planet, GameMain.history);
            var system = factory.factorySystem;
            for (int i = 1; i < system.inserterCursor; i++)
            {
                var arm = system.inserterPool[i];
                if (arm.id != i || arm.bidirectional || arm.pickTarget <= 0 || arm.pickTarget >= factory.entityCursor ||
                    arm.insertTarget <= 0 || arm.insertTarget >= factory.entityCursor || owned.Contains(arm.insertTarget) || stalledLaunchers.Contains(arm.insertTarget) ||
                    arm.filter != 0 && arm.filter != ammunition) continue;
                EntityData target = factory.entityPool[arm.insertTarget], source = factory.entityPool[arm.pickTarget];
                if (target.id != arm.insertTarget || target.protoId != type || source.id != arm.pickTarget || source.beltId <= 0) continue;
                if (!Controlled(target.id,type) || context!=null && context.Receipts[target.id].Arm!=arm.entityId) continue;
                if (type == Silo && target.siloId <= 0 || type == Ejector && target.ejectorId <= 0) continue;
                int loaded = type == Silo ? system.siloPool[target.siloId].bulletCount : system.ejectorPool[target.ejectorId].bulletCount;
                var path = factory.cargoTraffic.GetCargoPath(factory.cargoTraffic.beltPool[source.beltId].segPathId);
                // A verified receipt identifies the exact paid arm and belt even when dry.
                bool dry = loaded == 0 && !(arm.itemId == ammunition && arm.itemCount > 0) &&
                    (path == null || path.GetItemIdAtRear() != ammunition) && FactoryStock.LauncherRate(factory, target.id) <= 0;
                if (dry && context==null) continue;
                double power = Math.Min(grid.AvailableFraction(target.id, false), grid.AvailableFraction(arm.entityId, false));
                var window = survey.Evaluate(target.pos, proto.prefabDesc, power);
                if (window.Shots <= 0) continue;
                if(dry) UnityEngine.Debug.Log("DSP Layout Planner site search: dry paid launcher item="+ammunition+" entity="+target.id);
                RegisterRow(type, new[] { target.id }, new[] { window.Orbit },
                    new LaunchSite.Plan { Power = power, Rate = window.Shots * 3600.0 / survey.WindowTicks });
                owned.Add(target.id);
                added = true;
            }
            if (added) CheckBanks();
            return added;
        }

        private Bank ServiceRow(int type, long committed, long tick, out long overdue)
        {
            overdue = -1;
            Bank selected = null;
            bool multiple = banks.Count(b => b.Type == type) > 1;
            foreach (var row in banks)
            {
                if (row.Type != type) continue;
                long age = EmptySince(row, multiple ? 0 : committed, tick);
                if (selected == null || age > overdue) { selected = row; overdue = age; }
            }
            return selected;
        }

        private long EmptySince(Bank bank, long committed, long tick)
        {
            long loaded=Loaded(bank);
            // Repricing a dry ejector can give zero rate. Bound the service
            // inspection to ten minutes without changing production credit.
            long overdue=bank.Feed.Observe(tick,committed,loaded,context==null ? bank.Design.Rate : Math.Max(.3,bank.Design.Rate));
            // On an independent belt bank, an empty magazine can simply
            // mean the last round just launched. A second, bounded delivery
            // window is cheaper than ordering a new raw-to-rocket factory.
            // Keep monitoring the actual arm. No charge or round is credited.
            if (context==null && !scienceFrame && overdue>=0 && loaded==0 &&
                bank.Entities.Length>0 && (committed>0 || bank.Type==Ejector) &&
                (WaitForBank(overdue,bank.Design.Rate) || bank.Type==Silo && overdue<36000 && RocketWorks())) return -1;
            return overdue;
        }

        // A standing rocket line can miss one part for a few minutes, as
        // when the sails go to an empty depot first. A second line from
        // raw ore takes hours and the builder is not free for any ejector.
        private bool RocketWorks()
        {
            var sys=factory.factorySystem;
            for (int i=1;i<sys.assemblerCursor;i++)
            {
                var a=sys.assemblerPool[i];
                if (a.id!=i || a.recipeId<=0 || FactoryStock.Generation(factory,a.entityId)<=0) continue;
                var recipe=LDB.recipes.Select(a.recipeId);
                if (recipe!=null && recipe.Results.Contains(1503) &&
                    FactorySurvey.NetworkFraction(factory.powerSystem,a.pcId,a.entityId)>0) return true;
            }
            return false;
        }

        internal static bool WaitForBank(long overdue,double rate)
        {
            if (overdue<0 || !(rate>0) || double.IsInfinity(rate)) return false;
            return overdue<Math.Min(10800,Math.Max(3600,Math.Ceiling(21600/rate)));
        }

        private void ServiceBank(Bank bank, int type, long remaining, long tick, string status)
        {
            launcherItem = type;
            launcherEntity = bank.Entities.OrderBy(id => (factory.entityPool[id].pos - player.position).sqrMagnitude).First();
            site = bank.Design;
            PrefabDesc desc = LDB.items.Select(type).prefabDesc;
            ammunition = type == Silo ? desc.siloBulletId : desc.ejectorBulletId;
            int batch = (int)Math.Min(Refill, remaining);
            if (player.package.GetItemCount(ammunition) <= 0)
            {
                BeginSupply(ammunition, batch, remaining);
                inspection=task as ProductionChain;
                inspectedBank=inspection==null ? null : bank;
                Status = status + "\n빈 발사기 벨트의 탄약 공급 복구 중";
                return;
            }
            Vector3 position = factory.entityPool[launcherEntity].pos;
            if ((player.position - position).sqrMagnitude > 81)
                walk = ApproachLauncher(position);
            else if (LoadFromInventory(batch) > 0) bank.Feed.Refilled(tick);
            Status = status + "\n발사기 공급 복구를 위한 탄약 운반 중";
        }

        private void BindLauncher(int entity)
        {
            launcherEntity = entity;
            ReadLoaded();
            if (launcherEntity==0) return;
            if (launcherItem == Ejector)
            {
                selectedOrbit=LiveOrbit(entity,selectedOrbit);
                if (selectedOrbit <= 0)
                { ClearLauncher(entity); return; }
                selectedOrbit=PreferredOrbit(entity,selectedOrbit);
                if (context==null) factory.factorySystem.ejectorPool[factory.entityPool[entity].ejectorId].SetOrbit(selectedOrbit);
                else { assigned[entity]=selectedOrbit; CheckBanks(); }
            }
            standalone[launcherItem] = new Standalone { Entity = entity, Position = factory.entityPool[entity].pos, Orbit = selectedOrbit, Site = site };
        }

        private Standalone GetStandalone(int type, out int loaded)
        {
            loaded = -1;
            Standalone row;
            if (!standalone.TryGetValue(type, out row)) return null;
            if (Controlled(row.Entity,type) && !stalledLaunchers.Contains(row.Entity) && row.Entity > 0 && row.Entity < factory.entityCursor)
            {
                var e = factory.entityPool[row.Entity];
                if (e.id == row.Entity && e.protoId == type && (e.pos-row.Position).sqrMagnitude < 0.04f)
                {
                    var system = factory.factorySystem;
                    if (type == Silo && e.siloId > 0 && e.siloId < system.siloCursor &&
                        system.siloPool[e.siloId].entityId == row.Entity)
                        loaded = system.siloPool[e.siloId].bulletCount;
                    if (type == Ejector && e.ejectorId > 0 && e.ejectorId < system.ejectorCursor &&
                        system.ejectorPool[e.ejectorId].entityId == row.Entity)
                        loaded = system.ejectorPool[e.ejectorId].bulletCount;
                    if (loaded >= 0) return row;
                }
            }
            ClearLauncher(row.Entity);
            return null;
        }

        private static long StandaloneUrgency(int equipment, int loaded)
        {
            if (loaded < 0 || loaded >= Refill / 2) return -1;
            var p = LDB.items.Select(equipment).prefabDesc;
            int cycle = equipment == Silo ? p.siloChargeFrame+p.siloColdFrame : p.ejectorChargeFrame+p.ejectorColdFrame;
            return (long)(Refill / 2 - loaded) * Math.Max(1, cycle);
        }

        private void ClearInvalidSelections()
        {
            if (launcherEntity>0 && !Controlled(launcherEntity,launcherItem)) ClearLauncher(launcherEntity);
            foreach (var row in standalone.Where(p=>!Controlled(p.Value.Entity,p.Key)).ToArray())
                ClearLauncher(row.Value.Entity);
            foreach (var id in assigned.Keys.Where(k=>!context.Receipts.ContainsKey(k) ||
                context.Receipts[k].Quarantined).ToArray()) ClearLauncher(id);
        }

        private void ClearLauncher(int id)
        {
            assigned.Remove(id);
            foreach (var row in standalone.Where(p=>p.Value.Entity==id).ToArray()) standalone.Remove(row.Key);
            for (int i=banks.Count-1;i>=0;--i)
            {
                var row=banks[i];
                if (!row.Entities.Contains(id)) continue;
                var keep=Enumerable.Range(0,row.Entities.Length).Where(k=>row.Entities[k]!=id).ToList();
                if (keep.Count==0) banks.RemoveAt(i);
                else KeepLaunchers(row,keep);
                if (inspectedBank==row) { inspectedBank=null; if (inspection!=null) inspection.Dispose(); inspection=null; }
            }
            if (launcherEntity==id)
            {
                launcherEntity=selectedOrbit=0;
                if (!placingLauncher) site=null;
                if (walk!=null) { walk.Dispose(); walk=null; }
            }
            nextRecognition=nextExpansionSurvey=0;
            Status="발사대 또는 공급 벨트 변경 · 다른 가동 설비 확인";
        }

        private int ReadLoaded()
        {
            int id=launcherEntity;
            if (id>0 && id<factory.entityCursor && Controlled(id,launcherItem))
            {
                var e=factory.entityPool[id];
                var sys=factory.factorySystem;
                if (e.id==id && e.protoId==launcherItem)
                {
                    if (launcherItem==Silo && e.siloId>0 && e.siloId<sys.siloCursor &&
                        sys.siloPool[e.siloId].id==e.siloId && sys.siloPool[e.siloId].entityId==id)
                        return sys.siloPool[e.siloId].bulletCount;
                    if (launcherItem==Ejector && e.ejectorId>0 && e.ejectorId<sys.ejectorCursor &&
                        sys.ejectorPool[e.ejectorId].id==e.ejectorId && sys.ejectorPool[e.ejectorId].entityId==id)
                        return sys.ejectorPool[e.ejectorId].bulletCount;
                }
            }
            if (context!=null) context.Reconcile();
            ClearLauncher(id);
            return 0;
        }

        private int LoadFromInventory(int limit)
        {
            int amount = Math.Min(limit, Refill - ReadLoaded());
            if (amount <= 0 || launcherEntity==0)
                return 0;
            int item = ammunition, inc;
            player.package.TakeTailItems(ref item, ref amount, out inc);
            if (amount == 0)
                return 0;
            // Use the same native insertion used by belts and sorters. Restore any rejected
            // cargo from the inventory withdrawal, including proliferation points.
            byte remainder = (byte)inc;
            int inserted = 0;
            try
            {
                inserted = factory.InsertInto(launcherEntity, 0, item, (byte)amount, (byte)inc, out remainder);
                return inserted;
            }
            finally
            {
                if (inserted < amount)
                    player.TryAddItemToPackage(item, amount - inserted, remainder, true, launcherEntity);
            }
        }

        private bool IsOpen(SurfaceOutlet source)
        {
            return FactoryStock.Available(factory, source);
        }

        private void ReleaseEjectors(Bank sails)
        {
            for (int i = 0; i < sails.Entities.Length; i++)
            {
                if (context!=null)
                {
                    if (context.AtHome(player)) context.Orbit(sails.Entities[i],0,true);
                    continue;
                }
                int id = sails.Entities[i];
                if (!Controlled(id,Ejector) || id <= 0 || id >= factory.entityCursor) continue;
                EntityData entity = factory.entityPool[id];
                if (entity.id == id && entity.protoId == Ejector && entity.ejectorId > 0 &&
                    (entity.pos - sails.Positions[i]).sqrMagnitude <= 0.05f)
                {
                    var ejectors = factory.factorySystem.ejectorPool;
                    int prior=sails.PreviousOrbits==null ? 0 : sails.PreviousOrbits[i];
                    ejectors[entity.ejectorId].SetOrbit(LaunchContext.Usable(sphere.swarm,prior) ? prior : 0);
                    if (sails.PreviousAuto != null) ejectors[entity.ejectorId].autoOrbit = sails.PreviousAuto[i];
                }
            }
        }

        public void Dispose()
        {
            sharedInputs.Dispose();
            if(salvage!=null) salvage.Dispose();
            if (GameMain.data == game)
                foreach (var row in banks.Where(b => b.Type == Ejector)) ReleaseEjectors(row);
            if (context!=null && context.AtHome(player))
                foreach (var x in context.Receipts.Values.Where(r=>r.Type==Ejector))
                    context.Orbit(x.Entity,0,true);
            if (walk != null)
                walk.Dispose();
            if (task != null)
                task.Dispose();
            if (expedition != null)
                expedition.Dispose();
        }
    }
}
