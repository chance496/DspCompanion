using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace DspLayoutPlanner
{

    // BuildTool_Click and BuildTool_Addon use the same muzzle envelope.
    // Signed ids in both grids are hints only, never receipts for a building.
    internal sealed class MuzzleClearance
    {
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<PlanetFactory,MuzzleClearance> maps=
            new System.Runtime.CompilerServices.ConditionalWeakTable<PlanetFactory,MuzzleClearance>();
        private readonly Dictionary<int,List<int>> high=new Dictionary<int,List<int>>(), guns=new Dictionary<int,List<int>>();
        private readonly Dictionary<int,int> cells=new Dictionary<int,int>();
        private readonly int[] edits=new int[512];
        private int revision,entity=1,ghost=1,left,live,pending;
        private long slice=-1;
        private float radius=10.65f;
        private Dictionary<PrefabDesc,float> heights;
        internal BuildPreview[] Reserved=new BuildPreview[0];
        internal int Refusals;

        internal static MuzzleClearance For(PlanetFactory f)
        {
            return maps.GetOrCreateValue(f);
        }

        private float Height(PrefabDesc d)
        {
            if(d.cullingHeight!=0) return d.cullingHeight;
            if(heights==null)
            {
                heights=new Dictionary<PrefabDesc,float>();
                var station=LDB.items.Select(2103);
                if(station!=null && station.prefabDesc!=null && station.prefabDesc.cullingHeight==0)
                {
                    var table=new Dictionary<int,float> {
                        {2311,16},{2103,28},{2104,40},{2312,60},{2201,6.5f},{2202,9.7f},{2212,77},
                        {2203,7.8f},{2204,5.5f},{2211,5.5f},{2208,60},{2303,5},{2304,5},{2305,5},
                        {2308,15.2f},{2309,7.3f},{2310,17.2f},{2901,5},{2306,6.4f},{2307,15.8f},
                        {2206,4.9f},{2209,11.1f},{2210,10.6f},{2213,8.5f},{2316,18.5f},{2105,40},
                        {2205,4.5f},{2302,4.3f},{2101,3.1f},{2102,4.5f},{2106,4.5f},{2301,4.3f},
                        {2313,2.7f},{2020,2.8f},{2207,4.9f},{2314,10.1f},{2317,7.3f},{2318,5},{2902,5} };
                    foreach(var pair in table)
                    {
                        var item=LDB.items.Select(pair.Key);
                        if(item!=null && item.prefabDesc!=null) heights[item.prefabDesc]=pair.Value;
                    }
                }
            }
            float value;
            return heights.TryGetValue(d,out value) ? value : 0;
        }

        private static float Gap(PrefabDesc d)
        {
            if(d.isEjector) return 10.65f;
            if(d.isVeinCollector) return 14.65f;
            var e=d.buildCollider.ext;
            return 7.25f+Mathf.Sqrt(e.x*e.x+e.z*e.z);
        }

        private static Vector3 Point(PrefabDesc d,Vector3 p,Quaternion q)
        {
            return d.isVeinCollector ? p-q*Vector3.forward*10f : p;
        }

        private static int Cell(int x,int y,int z) { return (x*1024+y)*1024+z; }
        private static int Bin(float n) { return Mathf.FloorToInt(n/12f); }

        private static void Add(Dictionary<int,List<int>> grid,int key,int id)
        {
            List<int> list;
            if(!grid.TryGetValue(key,out list)) grid.Add(key,list=new List<int>());
            list.Add(id);
        }

        private bool Read(PlanetFactory f,int id,out PrefabDesc d,out Vector3 p,bool indexing=false)
        {
            d=null; p=Vector3.zero;
            if((id>0 ? id>=f.entityCursor : -id>=f.prebuildCursor) || !GroundNews.Live(f,id)) return false;
            int type=id>0 ? f.entityPool[id].protoId : f.prebuildPool[-id].protoId;
            var item=LDB.items.Select(type);
            if(item==null || (d=item.prefabDesc)==null) return false;
            int model=id>0 ? f.entityPool[id].modelIndex : f.prebuildPool[-id].modelIndex;
            if(model>0 && model!=item.ModelIndex && LDB.models!=null)
            {
                var proto=LDB.models.Select(model);
                if(proto!=null && proto.prefabDesc!=null) d=proto.prefabDesc;
            }
            p=id>0 ? f.entityPool[id].pos : f.prebuildPool[-id].pos;
            // In-place upgrades may cross the height threshold without allocating a slot.
            if(!d.isEjector && p.magnitude-f.planet.realRadius+Height(d)<=4.9f &&
                !(indexing && !d.isBelt && !d.isInserter && item.Upgrades!=null && item.Upgrades.Length>0)) return false;
            if(d.isVeinCollector) p=Point(d,p,id>0 ? f.entityPool[id].rot : f.prebuildPool[-id].rot);
            return true;
        }

        private void Index(PlanetFactory f,int id)
        {
            int old;
            if(cells.TryGetValue(id,out old))
            {
                cells.Remove(id);
                if(high[old].Remove(id) && high[old].Count==0) high.Remove(old);
                List<int> list;
                if(guns.TryGetValue(old,out list) && list.Remove(id) && list.Count==0) guns.Remove(old);
            }
            PrefabDesc d; Vector3 p;
            if(!Read(f,id,out d,out p,true)) return;
            int key=Cell(Bin(p.x),Bin(p.y),Bin(p.z));
            cells[id]=key;
            Add(high,key,id);
            if(d.isEjector) Add(guns,key,id);
            radius=Math.Max(radius,Gap(d));
        }

        // One bounded initial slice per tick. Replay edits even during a long scan.
        internal bool Warm(PlanetFactory f)
        {
            if(f.planet==null) return false;
            // Without allocation hooks a recycled slot can change the live count
            // without growing its pool. Rescan just that pool, in the same slices.
            int current=GroundNews.Revision(f);
            if(current==0)
            {
                if(entity==f.entityCursor && live!=f.entityCount) entity=1;
                if(ghost==f.prebuildCursor && pending!=f.prebuildCount) ghost=1;
                live=f.entityCount; pending=f.prebuildCount;
            }
            else if(revision!=current)
            {
                int n=GroundNews.ReadSlots(f,ref revision,edits);
                if(n<0)
                {
                    high.Clear(); guns.Clear(); cells.Clear();
                    entity=ghost=1;
                }
                for(int i=0;i<n;i++) Index(f,edits[i]);
            }
            int end=Math.Max(1,f.entityCursor),plans=Math.Max(1,f.prebuildCursor);
            if(entity==end && ghost==plans) return true;
            if(slice!=GameMain.gameTick) { slice=GameMain.gameTick; left=1024; }
            while(entity>end && left>0) { Index(f,--entity); left--; }
            while(ghost>plans && left>0) { Index(f,-(--ghost)); left--; }
            while(entity<f.entityCursor && left>0) { Index(f,entity++); left--; }
            while(ghost<f.prebuildCursor && left>0) { Index(f,-ghost++); left--; }
            return entity==end && ghost==plans;
        }

        // A cold index refuses everything. Whoever quotes on another planet
        // waits until both indexes have read it.
        internal static bool Ready(PlanetFactory f)
        {
            if(f==null) return false;
            bool ready=For(f).Warm(f);
            return ConstructionClearance.Warm(f) && ready;
        }

        // Check at the cursor owner, before spending a candidate or a retry.
        // Several owners can run in one tick. Bound the shared cold interval
        // in game ticks, even if a search is polled repeatedly in one frame.
        private long coldStart=-1,coldAsked;
        internal static bool WaitForGround(PlanetFactory f)
        {
            if(f==null || f.planet==null) return false;
            var map=For(f);
            long now=GameMain.gameTick;
            if(ConstructionClearance.PoolsValid(f) && Ready(f))
            {
                if(map.coldStart>=0)
                    Debug.Log("DSP Layout Planner site search: ground ready planet="+f.planet.id+
                        " tick="+now+" after="+(now-map.coldStart));
                map.coldStart=-1;
                return false;
            }
            if(now<map.coldAsked || now-map.coldAsked>60) map.coldStart=-1;
            map.coldAsked=now;
            if(map.coldStart==-2) return false;
            if(map.coldStart<0 || now<map.coldStart) map.coldStart=now;
            if(now-map.coldStart<1800) return true;
            map.coldStart=-2;
            Debug.Log("DSP Layout Planner site search: ground timeout planet="+f.planet.id+" tick="+now);
            return false;
        }

        private bool World(PlanetFactory f,PrefabDesc d,Vector3 p,Quaternion q,HashSet<int> removing)
        {
            if(!d.isEjector && (guns.Count==0 && Reserved.Length==0 || d.isInserter ||
                p.magnitude-f.planet.realRadius+Height(d)<=4.9f)) return true;
            p=Point(d,p,q);
            float r=d.isEjector ? radius : Gap(d);
            if(!d.isEjector)
            {
                if(d.minerType==EMinerType.None)
                    foreach(var gun in Reserved) if((p-gun.lpos).sqrMagnitude<r*r) return false;
                if(guns.Count==0) return true;
            }
            var grid=d.isEjector ? high : guns;
            int endX=Bin(p.x+r),endY=Bin(p.y+r),endZ=Bin(p.z+r);
            for(int x=Bin(p.x-r);x<=endX;x++)
            for(int y=Bin(p.y-r);y<=endY;y++)
            for(int z=Bin(p.z-r);z<=endZ;z++)
            {
                List<int> list;
                if(!grid.TryGetValue(Cell(x,y,z),out list)) continue;
                foreach(int id in list)
                {
                    if(removing!=null && removing.Contains(id)) continue;
                    PrefabDesc other; Vector3 at;
                    if(!Read(f,id,out other,out at) || !d.isEjector && !other.isEjector) continue;
                    float gap=d.isEjector ? Gap(other) : r;
                    if((at-p).sqrMagnitude<gap*gap) return false;
                }
            }
            return true;
        }

        internal static bool Fits(PlanetFactory f,PrefabDesc d,Vector3 p,Quaternion q,HashSet<int> removing=null)
        {
            if(f==null || d==null) return false;
            var map=For(f);
            if(!map.Warm(f)) return false;
            if(map.World(f,d,p,q,removing)) return true;
            map.Refusals++;
            return false;
        }

        internal static bool Apart(PlanetFactory f,Vector3 gun,PrefabDesc d,Vector3 p,Quaternion q)
        {
            if(d.isEjector) return (p-gun).sqrMagnitude>=10.65f*10.65f;
            return For(f).Clear(f,gun,d,p,q);
        }

        private bool Clear(PlanetFactory f,Vector3 gun,PrefabDesc d,Vector3 p,Quaternion q)
        {
            if(!d.isEjector && p.magnitude-f.planet.realRadius+Height(d)<=4.9f) return true;
            float gap=Gap(d);
            return (gun-Point(d,p,q)).sqrMagnitude>=gap*gap;
        }

        internal static bool Layout(PlanetFactory f,BuildPreview[] parts,HashSet<int> removing=null)
        {
            if(f==null || parts==null) return false;
            var map=For(f);
            if(!map.Warm(f)) return false;
            foreach(var part in parts)
            {
                if(part.desc.isEjector)
                {
                    foreach(var other in parts)
                        if(part!=other && !map.Clear(f,part.lpos,other.desc,other.lpos,other.lrot))
                        { map.Refusals++; return false; }
                }
                else if(map.guns.Count==0 && map.Reserved.Length==0) continue;
                if(!map.World(f,part.desc,part.lpos,part.lrot,removing))
                { map.Refusals++; return false; }
            }
            return true;
        }

        internal static Func<BuildPreview,bool> PowerExtension(PlanetFactory f,BuildPreview[] layout)
        {
            var accept=LandingGround.PowerExtension(f,layout);
            var planned=layout.Where(p=>p.desc.isEjector).ToArray();
            return part=>{
                foreach(var gun in planned)
                    if(!Apart(f,gun.lpos,part.desc,part.lpos,part.lrot)) { For(f).Refusals++; return false; }
                return Fits(f,part.desc,part.lpos,part.lrot) && accept(part);
            };
        }
    }

    // A belt addon occupies the same cells as the two straight paths it
    // serves. Ordinary facility clearance would reject those cells. Keep
    // every other belt, sorter, building, vein and pending ghost in view.
    internal static partial class ConstructionClearance
    {
        // Only for a new row with no live sorter sockets. Keep one reservation
        // set across slices. Verify all cross-part collisions together, against
        // the live world, and report the original arm to the repair handler.
        internal static IEnumerable<int> RowReservations(PlanetFactory f,BuildPreview[] layout,Dictionary<BuildPreview,int> built)
        {
            RequirePools(f);
            var quote=new SorterPlacement.Quote(f,layout,built);
            var checkedLayout=(BuildPreview[])layout.Clone();
            int arms=0;
            for(int i=0;i<layout.Length;i++)
            {
                var part=layout[i];
                SorterPlacement.RequireItem(f,part);
                if(!part.desc.isInserter) continue;
                try { checkedLayout[i]=quote.Reserve(part); }
                catch(RejectedSorterSite error) { throw new RejectedSorterSite(part,error.Message); }
                if(++arms%8==0) yield return 1;
            }
            if(arms%8!=0) yield return 1;
            RequirePools(f);
            try { RequireNoConflict(f,checkedLayout); }
            catch(RejectedSorterSite error)
            {
                int i=Array.IndexOf(checkedLayout,error.Arm);
                if(i<0 || layout[i]==error.Arm) throw;
                throw new RejectedSorterSite(layout[i],error.Message);
            }
        }

        internal static bool SprayFits(PlanetFactory f,BuildPreview p,bool quoting,int ghost=0)
        {
            if(!PoolsValid(f) || !AutomationActor.IsCompanion || !SorterPlacement.ValidItem(f,p) ||
                p.item.ID!=2313 || !p.desc.isSpraycoster || p.desc.addonType!=EAddonType.Belt ||
                p.desc.addonAreaPoses.Length!=2 || p.input!=null || p.output!=null ||
                p.inputObjId!=0 || p.outputObjId!=0 || p.paramCount!=0 ||
                !SurfaceGround.SupportsFacility(f.planet,p.desc,p.lpos,p.lrot) || SprayRefused(f,p)) return false;
            if(ghost<0)
            {
                if(-ghost>=f.prebuildCursor) return false;
                var g=f.prebuildPool[-ghost];
                if(g.id!=-ghost || g.protoId!=p.item.ID || g.modelIndex!=p.item.ModelIndex ||
                    !g.pos.Equals(p.lpos) || !g.rot.Equals(p.lrot)) return false;
            }
            var ct=f.cargoTraffic;
            var through=new HashSet<int>();
            for(int k=0;k<(quoting ? 1 : 2);k++)
            {
                var pose=p.desc.addonAreaPoses[k];
                var mid=p.lpos+p.lrot*pose.position;
                var axis=p.lrot*pose.forward;
                int center=0;
                for(int i=1;i<ct.beltCursor;i++)
                {
                    var belt=ct.beltPool[i];
                    if(belt.id!=i || belt.entityId<=0 || belt.entityId>=f.entityCursor) continue;
                    var e=f.entityPool[belt.entityId];
                    if(e.id!=belt.entityId || e.beltId!=i || (e.pos-mid).sqrMagnitude>=.09f) continue;
                    if(center!=0) return false;
                    center=i;
                }
                if(center==0) return false;
                var b=ct.beltPool[center];
                int other,slot; bool sends;
                f.ReadObjectConn(b.entityId,13,out sends,out other,out slot);
                if(other!=0 || b.outputId<=0 || b.backInputId<=0 || b.leftInputId!=0 || b.rightInputId!=0) return false;
                through.Add(b.entityId);
                float side=0;
                foreach(int n in new[]{b.backInputId,b.outputId})
                {
                    if(n>=ct.beltCursor || ct.beltPool[n].id!=n) return false;
                    int id=ct.beltPool[n].entityId;
                    var e=f.entityPool[id];
                    var offset=e.pos-mid;
                    float along=Vector3.Dot(offset,axis);
                    if(e.id!=id || e.beltId!=n ||
                        !SpraySpan(f.entityPool[b.entityId].pos,e.pos,n==b.outputId,p.lrot*pose.rotation) ||
                        Mathf.Abs(along)<.95f || Mathf.Abs(along)>1.6f ||
                        (offset-axis*along).sqrMagnitude>=.09f || along*side>0) return false;
                    side=along;
                    through.Add(id);
                }
            }
            return !Test(Get(f,!quoting).Without(through),null,ghost,p.desc,p.lpos,p.lrot,p,verify:!quoting);
        }

        // BuildTool_Addon measures the slope from the actual belt tile,
        // and accepts either direction along the socket. Both limits are strict.
        private static bool SpraySpan(Vector3 center,Vector3 neighbor,bool output,Quaternion socket)
        {
            var line=output ? neighbor-center : center-neighbor;
            if(line.sqrMagnitude<.0001f || Mathf.Abs(center.magnitude-neighbor.magnitude)>=.6f) return false;
            float angle=Quaternion.Angle(Quaternion.LookRotation(line.normalized,center.normalized),socket);
            return angle<20.5f || angle>159.5f;
        }

        // BuildTool_Addon refuses a coater on a strongly curved grid, a
        // tilted one, and a tall one next to an ejector.
        private static bool SprayRefused(PlanetFactory f,BuildPreview p)
        {
            var skew=SpraycoaterComponent.GetReshapeData(p.lpos,p.lrot);
            if(Mathf.Abs(skew.x)>.265f || Mathf.Abs(skew.y)>.265f ||
                Mathf.Abs(Vector3.Dot(p.lrot*Vector3.forward,p.lpos.normalized))>.05f) return true;
            float height=p.lpos.magnitude-f.planet.realRadius;
            if(height>GameMain.history.buildMaxHeight+.5f) return true;
            var ext=p.desc.buildCollider.ext;
            float radius=Mathf.Sqrt(ext.x*ext.x+ext.z*ext.z);
            if(height<3f && f.planet.galaxy!=null && f.planet.id==f.planet.galaxy.birthPlanetId &&
                (p.lpos-f.planet.birthPoint).magnitude-radius<3.7f && GameMain.history.SpaceCapsuleExist()) return true;
            return !MuzzleClearance.Fits(f,p.desc,p.lpos,p.lrot);
        }

        // Native TryConnAddonBuilding writes two output links to socket
        // 13. Verify both the pose and the live cargo component on resume.
        internal static bool SprayLink(PlanetFactory f,BuildPreview p,int id,int slot,int other,int remote)
        {
            if(id<=0 || id>=f.entityCursor || other<=0 || other>=f.entityCursor || remote!=13 ||
                slot<0 || slot>1 || p.item.ID!=2313 || p.desc.addonAreaPoses.Length!=2) return false;
            var e=f.entityPool[id];
            var b=f.entityPool[other];
            var ct=f.cargoTraffic;
            if(e.id!=id || e.protoId!=2313 || e.spraycoaterId<=0 || e.spraycoaterId>=ct.spraycoaterCursor ||
                b.id!=other || b.beltId<=0 || b.beltId>=ct.beltCursor || ct.beltPool[b.beltId].id!=b.beltId ||
                ct.beltPool[b.beltId].entityId!=other) return false;
            var s=ct.spraycoaterPool[e.spraycoaterId];
            return s.id==e.spraycoaterId && s.entityId==id &&
                b.beltId==(slot==0 ? s.cargoBeltId : s.incBeltId) &&
                (b.pos-p.lpos-p.lrot*p.desc.addonAreaPoses[slot].position).sqrMagnitude<.09f;
        }

        internal static Func<Vector3,bool> SprayObstacles(BuildPreview[] tools)
        {
            var grid=new Grid();
            foreach(var p in tools) Test(null,grid,0,p.desc,p.lpos,p.lrot,p);
            return center=>{
                var tile=Shape.Tile(center);
                return !grid.Visit(ref tile,false,0);
            };
        }

        // Recheck after the kit trip, before issuing any of the rail.
        // Include the proposed tower, poles and neighbouring heads.
        internal static bool SprayKit(PlanetFactory f,BuildPreview[] layout,BuildPreview[] tools)
        {
            Get(f,true);
            var proposed=new Grid();
            foreach(var p in layout.Where(b=>!b.desc.isBelt))
                Test(null,proposed,0,p.desc,p.lpos,p.lrot,p);
            foreach(var p in tools)
            {
                if(!SprayFits(f,p,true)) return false;
                foreach(var box in p.desc.buildColliders)
                {
                    var shape=Shape.Box(box,p.lpos,p.lrot);
                    if(proposed.Visit(ref shape,false,0)) return false;
                }
                Test(null,proposed,0,p.desc,p.lpos,p.lrot,p);
            }
            return SprayRail(f,layout,tools);
        }

        // Only the three straight tiles through the upper socket are
        // exempt for that head. Sweep every other approach and ramp.
        internal static bool SprayRail(PlanetFactory f,BuildPreview[] layout,BuildPreview[] tools)
        {
            var path=layout.Where(p=>p.desc.isBelt).ToArray();
            foreach(var p in tools)
            {
                var pose=p.desc.addonAreaPoses[1];
                var mid=p.lpos+p.lrot*pose.position;
                var axis=p.lrot*pose.forward;
                int k=Array.FindIndex(path,b=>(b.lpos-mid).sqrMagnitude<.09f);
                if(k<1 || k+1>=path.Length) return false;
                float side=0;
                foreach(int j in new[]{k-1,k+1})
                {
                    if(!SpraySpan(path[k].lpos,path[j].lpos,j>k,p.lrot*pose.rotation)) return false;
                    var offset=path[j].lpos-mid;
                    float along=Vector3.Dot(offset,axis);
                    if(Mathf.Abs(along)<.95f || Mathf.Abs(along)>1.6f ||
                        (offset-axis*along).sqrMagnitude>=.09f || along*side>0) return false;
                    side=along;
                }
                var grid=new Grid();
                Test(null,grid,0,p.desc,p.lpos,p.lrot,p);
                var outside=path.Where((b,j)=>Math.Abs(j-k)>1).ToArray();
                foreach(var belt in outside)
                {
                    var tile=Shape.Tile(belt.lpos+belt.lpos.normalized*BeltHeight);
                    if(grid.Visit(ref tile,false,0)) return false;
                }
                if(SweepBelts(Get(f,false),grid,outside,null)!=null) return false;
            }
            return true;
        }

        internal static void PlaceSpray(Player actor,PlanetFactory f,BuildPreview[] group)
        {
            if(!AutomationActor.IsCompanion || actor!=AutomationActor.Current || group.Length!=1 ||
                !GameMain.history.ItemUnlocked(2313) || actor.package.GetItemCount(2313)<1 ||
                !SprayFits(f,group[0],false)) throw new ProductionSiteUnavailable("spray belt changed");
            // PlanetFactory.OnAddonBuilt resolves both belt sockets from
            // their positions. No cargo path is cut or manually relinked.
            PaySpray(actor,f,group);
        }
        private static void PaySpray(Player actor,PlanetFactory f,BuildPreview[] group)
        {
            if(AutomationActor.Away) UnloadedConstruction.Submit(actor,f,group);
            else SprayTool.Place(actor,f,group[0]);
        }
    }

    // The game's own belt addon tool on the companion's controller, in the
    // order of BuildTool_Addon._OnTick. No cursor, camera or preview model.
    internal sealed class SprayTool : BuildTool_Addon
    {
        private static readonly FieldInfo found=typeof(BuildTool_Addon).GetField("potentialBeltCursorArray",
            BindingFlags.Instance|BindingFlags.NonPublic);
        private static void Set(BuildTool tool,string name,object value)
        {
            typeof(BuildTool).GetProperty(name).GetSetMethod(true).Invoke(tool,new[]{value});
        }

        internal static void Place(Player actor,PlanetFactory f,BuildPreview p)
        {
            var action=ReferenceEquals(actor.controller,null) ? null : actor.controller.actionBuild;
            if(action==null || action.active || action.model==null || actor.inhandItemId!=0 || found==null ||
                actor.factory!=f || f.planet.physics==null || GameMain.isPaused)
                throw new ProductionSiteUnavailable("도포기를 놓을 준비를 다시 확인합니다.");
            var tool=new SprayTool();
            var model=action.model;
            Vector3 wish=action.buildTargetPositionWanted,at=p.lpos;
            var turn=p.lrot;
            int cursor=UICursor.cursorIndexApply,state=model.cursorState;
            string text=model.cursorText,prompt=model.promptText;
            try
            {
                tool._Init(GameMain.data);
                Set(tool,"player",actor); Set(tool,"controller",actor.controller); Set(tool,"actionBuild",action);
                tool.SetFactoryReferences();
                if(tool.factory!=f || tool.active) throw new ProductionSiteUnavailable("도포기 건설 도구를 다시 확인합니다.");
                tool.tmpPackage=new StorageComponent(actor.package.size);
                Array.Copy(actor.package.grids,tool.tmpPackage.grids,tool.tmpPackage.size);
                tool.handItem=p.item; tool.handPrefabDesc=p.desc;
                tool.castGroundPosSnapped=tool.cursorTarget=at;
                tool.cursorValid=true;
                tool.buildPreviews.Add(p);
                ConstructionClearance.Activate(f,new[]{p});
                // The tool turns the head along the belt or against it.
                for(int side=0;side<2;side++)
                {
                    p.lpos=p.lpos2=at; p.lrot=p.lrot2=turn; p.condition=EBuildCondition.Ok;
                    tool.yaw=180*side;
                    Forget(tool);
                    tool.FindPotentialBelt(0);
                    tool.SnapToBelt(0);
                    tool.SnapToBeltAutoAdjust(0);
                    if(Quaternion.Angle(p.lrot,turn)<90) break;
                }
                float shift=(p.lpos-at).magnitude,angle=Quaternion.Angle(p.lrot,turn);
                if(!(shift<.3f) || !(angle<10)) throw new ProductionSiteUnavailable(p.item.name+" 위치가 벨트와 맞지 않습니다.");
                // The row was measured for the planned pose. Within a hand's
                // breadth both are the same spot, so check and place that one.
                if(shift>.001f || angle>.1f)
                    Debug.Log("DSP Layout Planner site search: coater snap tick="+GameMain.gameTick+" shift="+shift+" angle="+angle);
                p.lpos=p.lpos2=at; p.lrot=p.lrot2=turn;
                Forget(tool);
                tool.FindPotentialBeltStrict(0);
                if(!tool.CheckBuildConditions() || p.condition!=EBuildCondition.Ok)
                    throw new ProductionSiteUnavailable(p.item.name+" 건설 중단. "+p.conditionText);
                if(!CompanionConstruction.Submit(f,new[]{p},tool.CreatePrebuilds) || p.objId>=0)
                    throw new InvalidOperationException("도포기 결제를 확인할 수 없어 자동 건설을 정지했습니다.");
            }
            finally
            {
                p.lpos=p.lpos2=at; p.lrot=p.lrot2=turn;
                action.buildTargetPositionWanted=wish;
                model.cursorState=state; model.cursorText=text; model.promptText=prompt;
                UICursor.SetCursor((ECursor)cursor);
                if(tool.player!=null)
                {
                    tool.buildPreviews.Clear();
                    if(tool.tmpPackage!=null) tool.tmpPackage.Free();
                    tool.tmpPackage=null;
                    tool._Free();
                }
            }
        }
        private static void Forget(SprayTool tool)
        {
            var counts=(int[])found.GetValue(tool);
            Array.Clear(counts,0,counts.Length);
        }
    }

    // After each click of a player the build tools collect all garbage. The
    // companion places a part every few ticks, and each collection stops the
    // whole game. Leave the call out for its own placements only.
    [HarmonyPatch]
    internal static class PlacementGarbage
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            foreach(var type in new[]{typeof(BuildTool_Click),typeof(BuildTool_Path),typeof(BuildTool_Inserter),typeof(BuildTool_Addon)})
            {
                var place=type.GetMethod("CreatePrebuilds",BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic,
                    null,Type.EmptyTypes,null);
                if(place!=null) yield return place;
            }
        }
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var collect=typeof(GC).GetMethod("Collect",Type.EmptyTypes);
            var own=typeof(PlacementGarbage).GetMethod("Collect",BindingFlags.Static|BindingFlags.NonPublic);
            foreach(var code in instructions)
            {
                if(code.opcode==OpCodes.Call && Equals(code.operand,collect)) code.operand=own;
                yield return code;
            }
        }
        private static void Collect()
        {
            if(!AutomationActor.IsCompanion) GC.Collect();
        }
    }

    internal sealed partial class LayoutPlanner
    {
        // Every path is expressed in native cells. Keep the head identity
        // until construction receipts bind each outlet to its filter.
        internal sealed partial class StationRow
        {
            internal readonly Dictionary<BuildPreview,int> Filters=new Dictionary<BuildPreview,int>();
            internal readonly Dictionary<BuildPreview,int> Belts=new Dictionary<BuildPreview,int>();
            internal readonly Dictionary<int,double> Inputs=new Dictionary<int,double>(), Products=new Dictionary<int,double>();
            internal readonly List<BuildPreview> Layout=new List<BuildPreview>();
            internal readonly BuildPreview Tower;
            private readonly BeltSurfaceGrid grid;
            private readonly PlanetData planet;
            private readonly GameHistoryData h=GameMain.history;
            private readonly int existing;
            private readonly Dictionary<BeltRouting.Cell,BuildPreview> tiles=new Dictionary<BeltRouting.Cell,BuildPreview>();
            private bool invalid,single;
            internal bool OneFace { get { return single; } }
            private readonly bool preview;
            internal string Diagnostic { get { return "invalid="+invalid+" collider="+string.Join(",",new[]{0,90}.Select(yaw=>{
                var s=new Shape(LDB.items.Select(2310).prefabDesc,yaw);
                return s.Negative.Length+"/"+s.Positive.Length;
            }))+" ports="+string.Join(",",Tower.desc.portPoses.Select(p=>{
                BeltRouting.Cell c; int heading;
                bool valid=grid.TryPort(Tower.lpos+Tower.lrot*p.position,Tower.lrot*p.forward,out c,out heading);
                return c.X+"/"+c.Y+"/"+valid;
            }))+" parts="+Layout.Count+" filters="+string.Join(",",Filters.Keys.Select(p=>p.inputFromSlot)); } }
            internal StationRow(PlanetData world,Vector3 pos,int facility,int entity,bool dryRun=false)
            {
                preview=dryRun;
                planet=world; existing=entity;
                grid=new BeltSurfaceGrid(world,pos);
                Tower=Unit(LDB.items.Select(facility),pos,entity>0 ? world.factory.entityPool[entity].rot : Maths.SphericalRotation(pos,0));
                if(entity==0) Layout.Add(Tower);
            }
            internal StationRow(PlanetData world,Vector3 pos,int facility,int entity,bool dryRun,bool crossBands)
                : this(world,pos,facility,entity,dryRun)
            {
                if(crossBands) grid=new BeltSurfaceGrid(world,pos,Vector3.zero,true);
            }
            private static BuildPreview Unit(ItemProto m,Vector3 pos,Quaternion q)
            {
                return new BuildPreview {item=m,desc=m.prefabDesc,lpos=pos,lpos2=pos,lrot=q,lrot2=q,
                    condition=EBuildCondition.Ok,parameters=new int[0]};
            }
            private int Socket(BeltRouting.Cell tile)
            {
                var ports=Tower.desc.portPoses;
                for(int i=0;i<ports.Length;i++)
                {
                    BeltRouting.Cell at; int dir;
                    if(grid.TryPort(Tower.lpos+Tower.lrot*ports[i].position,Tower.lrot*ports[i].forward,out at,out dir) &&
                        at.Equals(tile) && (existing==0 || SurfaceSupply.LocalInputFree(planet.factory,
                        planet.factory.transport.GetStationComponent(planet.factory.entityPool[existing].stationId),i))) return i;
                }
                invalid=true;
                return -1;
            }
            private void Lane(int id,double rate,bool feed,bool sink,params int[] corners)
            {
                int x=corners[0],y=corners[1];
                var line=new List<BeltRouting.Cell>{new BeltRouting.Cell(x,y)};
                for(int k=2;k<corners.Length;k+=2)
                    while(x!=corners[k] || y!=corners[k+1])
                    {
                        x+=Math.Sign(corners[k]-x); y+=Math.Sign(corners[k+1]-y);
                        line.Add(new BeltRouting.Cell(x,y));
                    }
                LaneCells(id,rate,feed,sink,line);
            }
            private void LaneCells(int id,double rate,bool feed,bool sink,List<BeltRouting.Cell> line)
            {
                var belt=new[]{2001,2002,2003}.Where(i=>preview || h.ItemUnlocked(i)).Select(i=>LDB.items.Select(i))
                    .FirstOrDefault(m=>BeltPerMinute(m)>=rate-.001);
                if(belt==null || line.Count<2 || line.Any(c=>tiles.ContainsKey(c) || !grid.Contains(c))) { invalid=true; return; }
                var parts=SurfaceSupply.MakeBelt(belt,null,line.ToArray(),grid);
                var last=parts.Last();
                last.lrot=last.lrot2=Quaternion.LookRotation(Vector3.ProjectOnPlane(last.lpos-parts[parts.Length-2].lpos,
                    last.lpos.normalized),last.lpos.normalized);
                if(feed)
                {
                    var first=parts[0]; first.inputFromSlot=Socket(line[0]);
                    if(existing==0) first.input=Tower; else first.inputObjId=existing;
                    Filters.Add(first,id);
                }
                if(sink)
                {
                    last.outputToSlot=Socket(line.Last());
                    if(existing==0) last.output=Tower; else last.outputObjId=existing;
                }
                for(int i=0;i<parts.Length;i++) { tiles[line[i]]=parts[i]; Belts.Add(parts[i],id); }
                Layout.AddRange(parts);
            }
            private void Arm(BuildPreview unit,Port port,int x,int y,int span,int id,double flow,bool input)
            {
                var socket=unit.lpos+unit.lrot*unit.desc.slotPoses[port.Index].position;
                BuildPreview belt;
                if(!tiles.TryGetValue(new BeltRouting.Cell(x+Mathf.RoundToInt(port.X),y),out belt) || Belts[belt]!=id)
                { invalid=true; return; }
                var sorter=new[]{2011,2012,2013}.Where(i=>preview || h.ItemUnlocked(i)).Select(i=>LDB.items.Select(i))
                    .FirstOrDefault(m=>SorterPerMinute(m,span)>=flow-.001);
                if(sorter==null) { invalid=true; return; }
                if(input)
                {
                    var q=Quaternion.LookRotation(Vector3.ProjectOnPlane(socket-belt.lpos,belt.lpos.normalized),belt.lpos.normalized);
                    var a=Unit(sorter,belt.lpos,q);
                    a.lpos2=socket; a.input=belt; a.inputFromSlot=-1; a.inputToSlot=1; a.output=unit;
                    a.outputToSlot=port.Index; a.filterId=id; a.parameters=new[]{span}; a.paramCount=1;
                    Layout.Add(a);
                }
                else
                {
                    var a=BoxFeedPort.Export(0,port.Index,socket,span,sorter,id,belt);
                    a.input=unit; Layout.Add(a);
                }
            }
            private sealed class Side
            {
                internal RecipeProto R;
                internal int Count,Stacks,Length;
                internal ItemProto M;
                internal Shape S;
                internal double Cycles;
                internal int[] In;
                internal int Result { get { return R.Results[0]; } }
                internal double Rate(int i) { return Cycles*R.ItemCounts[Array.IndexOf(R.Items,i)]; }
                internal double Output { get { return Cycles*R.ResultCounts[0]; } }
            }
            // A better assembler costs eight graphene and four processors.
            internal bool Basic;
            private Side Spec(int id,int count,int intermediate)
            {
                var r=LDB.recipes.Select(id);
                if(r==null || !preview && !h.RecipeUnlocked(id) || r.Results.Length!=1 && !((id==16 || id==58) && r.Results.Length==2)) return null;
                var m=new[]{2304,2303,2302,2309,2901,2310,2308}.Where(i=>(preview || h.ItemUnlocked(i)) &&
                        !(Basic && i==2304 && h.ItemUnlocked(2303)))
                    .Select(i=>LDB.items.Select(i)).FirstOrDefault(i=>Supports(i,r));
                if(m==null) return null;
                // Preserve the original long-side orientations. A half turn can
                // promote two almost coincident chemical slots into three
                // rounded columns on the short face.
                int sockets=id==104 ? 2 : id==40 ? 1 : 3;
                var s=new[]{0,90}.Select(a=>new Shape(m.prefabDesc,a))
                    .Where(t=>t.Negative.Length>=sockets && t.Positive.Length>=sockets)
                    .OrderBy(t=>m.ID==2310 ? -t.Pitch : t.Pitch).FirstOrDefault();
                if(s==null) return null;
                if(m.ID==2303) count=(count*4+2)/3;
                double cycles=CyclesPerMinute(m,r);
                int floors=m.prefabDesc.isLab ? Math.Min(count,LabStack.HeightLimit(m.prefabDesc,h)) : 1;
                int stacks=(count+floors-1)/floors;
                return new Side { R=r,M=m,S=s,Count=count,Stacks=stacks,Cycles=cycles,
                    In=r.Items.Where(i=>i!=intermediate).OrderByDescending(i=>r.ItemCounts[Array.IndexOf(r.Items,i)]).ToArray(),
                    Length=ApproachLength(r)+s.Pitch*(single ? stacks : (stacks+1)/2) };
            }
            private static void Sum(Dictionary<int,double> map,int id,double rate)
            {
                double prior; map.TryGetValue(id,out prior); map[id]=prior+rate;
            }
            internal bool Generate(int east,int eastCount,int west,int westCount,bool cascade,bool oneRow)
            {
                // Three inward arms need six cells of combined reach.
                // Opposed arms have at most nine across all three sockets.
                if(LDB.recipes.Select(east)==null || west>0 && LDB.recipes.Select(west)==null) return false;
                single=oneRow || LDB.recipes.Select(east).Items.Length==3 ||
                    west>0 && LDB.recipes.Select(west).Items.Length==3;
                var a=Spec(east,eastCount,0);
                if(a==null) return false;
                var b=west==0 ? null : Spec(west,westCount,cascade ? a.Result : 0);
                if(west!=0 && b==null || cascade && (b==null || !b.R.Items.Contains(a.Result) || b.In.Length>2)) return false;
                if(cascade && !single && b!=null && b.Stacks<2 && a.Stacks>1)
                {
                    single=true;
                    a=Spec(east,eastCount,0);
                    b=Spec(west,westCount,a.Result);
                }
                if(east==104) return Collider(a);
                Rows(a,1,null,cascade ? b : null);
                if(b!=null) Rows(b,-1,cascade ? a : null,null);
                if(invalid || Inputs.Keys.Union(Products.Keys).Count()>(Tower.item.ID==2104 ? 5 : 4)) return false;
                return SingleBand();
            }

            // The refinery has no west row. Buffer excess hydrogen there
            // while the first consumers are being researched and built.
            internal bool HydrogenTanks()
            {
                var tank=LDB.items.Select(2106);
                if(tank==null || !tank.prefabDesc.isTank || !h.ItemUnlocked(tank.ID)) return false;
                Lane(1120,Products[1120],true,false,-3,0,-5,0);
                if(invalid) return false;
                var supply=new SurfaceSupply(planet,h);
                var tail=Layout.Last();
                int count=0;
                for(;count<5;count++)
                {
                    var ext=supply.ExtendIntoTank(tail,tank,1120,Layout,Tower.lpos,60f);
                    if(ext==null) break;
                    Layout.AddRange(ext);
                    foreach(var belt in ext.Where(p=>p.desc.isBelt)) Belts.Add(belt,1120);
                    tail=ext.Last();
                }
                var lat=Layout.Select(p=>BlueprintUtils.GetLatitudeRad(p.lpos.normalized)).ToArray();
                return count>=2 && BlueprintUtils.GetAreaCount(lat.Min(),lat.Max(),planet.aux.activeGrid.segment)==1;
            }
            private bool Collider(Side q)
            {
                // With two sockets per face, put the third ingredient on
                // the outside of the product belt.
                int edge=1+q.S.North+q.S.South;
                for(int i=0;i<3;i++)
                {
                    int id=q.In[i];
                    Inputs[id]=q.Rate(id)*q.Count;
                    if(i<2) Lane(id,Inputs[id],true,false,3,1-i,q.Length,1-i);
                    else Lane(id,Inputs[id],true,false,0,3,0,edge+1,q.Length,edge+1);
                }
                Products[q.Result]=q.Output*q.Count;
                Lane(q.Result,Products[q.Result],false,true,q.Length,edge,1,edge,1,3);
                for(int j=0;j<q.Count;j++)
                {
                    int x=6+q.S.Pitch/2+j*q.S.Pitch;
                    var p=grid.World(new BeltRouting.Cell(x,1+q.S.South));
                    var unit=Unit(q.M,p,Maths.SphericalRotation(p,q.S.Yaw));
                    unit.recipeId=q.R.ID; unit.parameters=new[]{0}; unit.paramCount=1;
                    Layout.Add(unit);
                    for(int i=0;i<2;i++) Arm(unit,q.S.Negative[i],x,1-i,i+1,q.In[i],q.Rate(q.In[i]),true);
                    Arm(unit,q.S.Positive[0],x,edge,1,q.Result,q.Output,false);
                    Arm(unit,q.S.Positive[1],x,edge+1,2,q.In[2],q.Rate(q.In[2]),true);
                }
                return !invalid && SingleBand();
            }
            internal bool Burn(int count,bool oil)
            {
                return Generators(count,oil,2204,1);
            }
            internal bool Fusion(int count,bool wide)
            {
                return Generators(count,false,ThermalFuelBudget.FusionPlant,wide ? 1 : 0);
            }
            private bool Generators(int count,bool oil,int generator,int gap)
            {
                var m=LDB.items.Select(generator);
                if(!preview && !h.ItemUnlocked(m.ID)) return false;
                var s=new[]{0,90}.Select(a=>new Shape(m.prefabDesc,a))
                    .Where(t=>t.Negative.Length>0 && t.Positive.Length>0).OrderBy(t=>t.Pitch).FirstOrDefault();
                if(s==null) return false;
                // Generators may have no blueprint box. Space them by the
                // solid collider, or the row overlaps itself on every site.
                var solid=m.prefabDesc.buildCollider.ext;
                int pitch=Math.Max(s.Pitch,Mathf.CeilToInt(1.6f*(s.Yaw==0 ? solid.x : solid.z)));
                int width=(count+1)/2;
                for(int sign=1;sign>=-1;sign-=2)
                {
                    int fuel=generator==2211 ? 1802 : oil && sign<0 ? 1114 : 1120;
                    double rate=fuel==1802 ? ThermalFuelBudget.FullLoad(m.prefabDesc.useFuelPerTick,
                        LDB.items.Select(fuel).HeatValue) : fuel==1114 ? 37 : 18;
                    Sum(Inputs,fuel,rate*width);
                    Lane(fuel,rate*width,true,false,3,sign,7+width*(pitch+gap),sign);
                    for(int j=0;j<width && 2*j+(sign>0 ? 0 : 1)<count;j++)
                    {
                        int x=6+pitch/2+j*(pitch+gap);
                        int y=sign*(2+(sign>0 ? s.South : s.North));
                        var p=grid.World(new BeltRouting.Cell(x,y));
                        var unit=Unit(m,p,Maths.SphericalRotation(p,s.Yaw));
                        Layout.Add(unit);
                        var socket=(sign>0 ? s.Negative : s.Positive).OrderBy(t=>Math.Abs(t.X)).First();
                        Arm(unit,socket,x,sign,2,fuel,rate,true);
                    }
                }
                return !invalid && SingleBand();
            }

            // The fourth ingredient enters on the far side. Export to
            // a single-stack bin, leaving all four PLS slots for inputs.
            internal bool StationKits()
            {
                return EquipmentBin(93,2103);
            }
            internal bool EquipmentBin(int recipe,int product)
            {
                var q=Spec(recipe,1,0);
                if(q==null || q.In.Length!=4 || q.Result!=product) return false;
                int x=9,y=1+q.S.South,edge=y+q.S.North;
                var p=grid.World(new BeltRouting.Cell(x,y));
                var unit=Unit(q.M,p,Maths.SphericalRotation(p,q.S.Yaw));
                unit.recipeId=q.R.ID;
                unit.parameters=new[]{0}; unit.paramCount=1;
                Layout.Add(unit);
                for(int i=0;i<4;i++)
                {
                    int id=q.In[i];
                    Inputs[id]=q.Rate(id);
                    if(i<3)
                    {
                        Lane(id,q.Rate(id),true,false,3,1-i,x+3,1-i);
                        Arm(unit,q.S.Negative[i],x,1-i,i+1,id,q.Rate(id),true);
                    }
                    else
                    {
                        Lane(id,q.Rate(id),true,false,1,3,1,edge,x+3,edge);
                        Arm(unit,q.S.Positive[0],x,edge,1,id,q.Rate(id),true);
                    }
                }
                var bin=LDB.items.Select(2101);
                var shape=new Shape(bin.prefabDesc,0);
                if(shape.Negative.Length==0 || !preview && !h.ItemUnlocked(bin.ID)) return false;
                var site=grid.World(new BeltRouting.Cell(x+5,edge+1+shape.South));
                var box=Unit(bin,site,Maths.SphericalRotation(site,0));
                Layout.Add(box);
                Lane(product,q.Output,false,false,x-3,edge+1,x+7,edge+1);
                Arm(unit,q.S.Positive[1],x,edge+1,2,product,q.Output,false);
                Arm(box,shape.Negative.OrderBy(t=>Math.Abs(t.X)).First(),x+5,edge+1,1,product,q.Output,true);
                return !invalid && SingleBand();
            }
            internal bool Depot()
            {
                Inputs[5001]=12;
                Inputs[1204]=15;
                Inputs[1301]=40;
                Inputs[1202]=25;
                return true;
            }

            // A spare PLS slot can supply a neighbouring row without
            // moving its cargo or reserving another station footprint.
            internal bool SprayBranch(int port,Vector3 front,Vector3 back)
            {
                return SprayBranch(port,front,back,new BuildPreview[0]);
            }
            internal bool SprayBranch(int port,Vector3 front,Vector3 back,BuildPreview[] tools)
            {
                var clear=ConstructionClearance.SprayObstacles(tools);
                var f=planet.factory;
                if(port<0 || port>=Tower.desc.portPoses.Length) return false;
                var pose=Tower.desc.portPoses[port];
                BeltRouting.Cell at;
                int heading;
                if(!grid.TryPort(Tower.lpos+Tower.lrot*pose.position,Tower.lrot*pose.forward,out at,out heading))
                    return false;
                var goal=grid.Cell(front);
                var end=grid.Cell(back);
                if(goal.X!=end.X || goal.Y==end.Y || at.Distance(goal)>34 ||
                    (grid.World(goal)-front).sqrMagnitude>.01f || (grid.World(end)-back).sqrMagnitude>.01f) return false;
                int arrival=goal.Y>end.Y ? 3 : 1;
                var line=new List<BeltRouting.Cell>();
                var tail=new List<BeltRouting.Cell>();
                for(var c=goal;!c.Equals(end);)
                {
                    c=BeltSurfaceGrid.Step(c,arrival);
                    tail.Add(c);
                }
                for(int i=0;i<2+LearnedPatterns.RampSteps;i++)
                {
                    if(!grid.Contains(at) || tail.Contains(at)) return false;
                    var p=grid.World(at);
                    float rise=Math.Max(0,i-1)*4f/(3*LearnedPatterns.RampSteps);
                    if(!clear(p+p.normalized*(.4f+rise)) ||
                        !LandingGround.BeltFits(f,p+p.normalized*(.4f+rise),0)) return false;
                    line.Add(at);
                    at=BeltSurfaceGrid.Step(at,heading);
                }
                Func<BeltRouting.Cell,bool> open=c=>{
                    if(line.Contains(c) || tail.Contains(c) || !grid.Contains(c)) return false;
                    var p=grid.World(c);
                    var center=p+p.normalized*(.4f+4f/3);
                    return (c.Equals(goal) || clear(center)) && LandingGround.BeltFits(f,center,0);
                };
                if(!open(at) || !open(goal)) return false;
                var route=BeltRouting.Find(at,heading,goal,arrival,open,480,grid.Neighbors);
                if(route==null || route.Length<2) return false;
                line.AddRange(route); line.AddRange(tail);
                if(line.Count>50 || line.Distinct().Count()!=line.Count) return false;
                // At a tropic accept only the nearest legal meridian on
                // each ring. Keep the ramp and coater rail in their bands.
                for(int j=1;j<line.Count;j++)
                    if(!grid.Neighbors(line[j-1],line[j])) return false;
                var lat=line.Take(3+LearnedPatterns.RampSteps).Select(c=>BlueprintUtils.GetLatitudeRad(
                    grid.World(c).normalized)).ToArray();
                if(BlueprintUtils.GetAreaCount(lat.Min(),lat.Max(),planet.aux.activeGrid.segment)!=1) return false;
                var rail=line.Skip(line.Count-tail.Count-1).Select(c=>BlueprintUtils.GetLatitudeRad(
                    grid.World(c).normalized)).ToArray();
                if(BlueprintUtils.GetAreaCount(rail.Min(),rail.Max(),planet.aux.activeGrid.segment)!=1) return false;
                LaneCells(1143,10,true,false,line);
                return !invalid && RaiseSpray() && ConstructionClearance.SprayRail(f,Layout.ToArray(),tools);
            }
            internal bool SprayLine(int x,int direction,int end)
            {
                if(end<8) return false;
                Lane(1143,10,true,false,x,3*direction,x,end*direction);
                return !invalid && SingleBand() && RaiseSpray();
            }
            private bool RaiseSpray()
            {
                int index=0;
                foreach(var p in Layout.Where(b=>b.desc.isBelt))
                {
                    int rise=Math.Min(LearnedPatterns.RampSteps,Math.Max(0,index++-1));
                    p.lpos=p.lpos2=p.lpos+p.lpos.normalized*(rise*4f/(3*LearnedPatterns.RampSteps));
                }
                Inputs[1143]=10;
                return true;
            }
            internal bool Study()
            {
                var m=LDB.items.Select(2901);
                var s=new Shape(m.prefabDesc,0);
                if(s.Negative.Length<3 || s.Positive.Length<2) return false;
                int y=1+s.South,edge=y+s.North;
                for(int stack=0;stack<2;stack++)
                {
                int x=10+stack*(s.Pitch+1);
                var at=grid.World(new BeltRouting.Cell(x,y));
                var rot=Maths.SphericalRotation(at,0);
                var unit=Unit(m,at,rot);
                BuildPreview top=null;
                for(int i=0;i<LabStack.HeightLimit(m.prefabDesc,h);i++)
                {
                    var lab=i==0 ? unit : Unit(m,top.lpos+rot*m.prefabDesc.lapJoint,rot);
                    lab.parameters=new[]{2,0}; lab.paramCount=2;
                    if(top!=null)
                    {
                        lab.input=top;
                        lab.inputFromSlot=LabStack.TopSlot;
                        lab.inputToSlot=LabStack.BottomSlot;
                    }
                    Layout.Add(lab);
                    top=lab;
                }
                for(int i=0;i<5;i++)
                {
                    int id=6001+i;
                    Inputs[id]=90;
                    if(i<3)
                    {
                        if(stack==0) Lane(id,90,true,false,3,1-i,x+s.Pitch+4,1-i);
                        // Two span-two Mk.I arms cap red at 90/min even with a full tower.
                        Arm(unit,s.Negative[i],x,1-i,i+1,id,i==1 && h.ItemUnlocked(2012) ? 90 : 45,true);
                    }
                    else
                    {
                        int u=4-i,v=edge+i-3;
                        if(stack==0) Lane(id,90,true,false,u,3,u,v,x+s.Pitch+4,v);
                        Arm(unit,s.Positive[i-3],x,v,i-2,id,45,true);
                    }
                }
                }
                return !invalid && SingleBand();
            }

            private bool SingleBand()
            {
                var lat=tiles.Keys.Select(c=>BlueprintUtils.GetLatitudeRad(grid.World(c).normalized)).ToArray();
                return lat.Length>0 && BlueprintUtils.GetAreaCount(lat.Min(),lat.Max(),planet.aux.activeGrid.segment)==1;
            }
            // Keep two clear cells for a cross-feed before launch sorters.
            private static int ApproachLength(RecipeProto r) { return r.ID==81 || r.ID==83 ? 8 : 6; }
            private void Rows(Side q,int dir,Side upstream,Side downstream)
            {
                int n=q.In.Length;
                if(n==0 && upstream!=null) { FinishPrism(q,upstream); return; }
                if(n<1 || n>3) { invalid=true; return; }
                foreach(int id in q.In) Sum(Inputs,id,q.Rate(id)*q.Count);
                if(downstream==null) Sum(Products,q.Result,q.Output*q.Count);
                bool refine=q.R.Results.Length==2;
                int byproduct=refine ? q.R.Results[1] : 0;
                double coRate=refine ? q.Cycles*q.R.ResultCounts[1] : 0;
                if(refine) Sum(Products,byproduct,coRate*q.Count);
                int far=q.Length*dir;
                bool finishing=upstream!=null;
                if(finishing) Lane(q.Result,q.Output*q.Count,false,true,far,0,-3,0);
                else if(n>1)
                {
                    int middle=q.In[n==3 ? 0 : 1];
                    Lane(middle,q.Rate(middle)*q.Count,true,false,3*dir,0,far,0);
                }
                for(int sign=1;sign>=-1;sign-=2)
                {
                    int stacks=single ? (sign>0 ? q.Stacks : 0) : (q.Stacks+(sign>0 ? 1 : 0))/2;
                    if(stacks==0 && n<3 && !(finishing && n==2)) continue;
                    int outer=q.In[n==3 ? (sign>0 ? 1 : 2) : finishing && sign<0 && n==2 ? 1 : 0];
                    Lane(outer,q.Rate(outer)*(single || n==3 || finishing && n==2 ? q.Count : (q.Count+1)/2),true,false,3*dir,sign,far,sign);
                    int outside=sign*(1+q.S.North+q.S.South);
                    if(!finishing && stacks>0)
                    {
                        if(refine) Lane(byproduct,coRate*q.Count,false,true,far,outside+sign,0,outside+sign,0,3*sign);
                        if(downstream==null) Lane(q.Result,q.Output*q.Count,false,true,far,outside,dir,outside,dir,3*sign);
                        else
                        {
                            int target=sign*(1+downstream.S.North+downstream.S.South);
                            Lane(q.Result,q.Output*q.Count,false,false,far,outside,-2,outside,-2,target,-downstream.Length,target);
                        }
                    }
                }
                for(int k=0;k<q.Stacks;k++)
                {
                    int sign=single || k%2==0 ? 1 : -1;
                    int x=dir*(ApproachLength(q.R)+q.S.Pitch/2+(single ? k : k/2)*q.S.Pitch);
                    int y=sign*(1+(sign>0 ? q.S.South : q.S.North));
                    var p=grid.World(new BeltRouting.Cell(x,y));
                    var rotation=Maths.SphericalRotation(p,q.S.Yaw);
                    var unit=Unit(q.M,p,rotation);
                    int floors=(q.Count+q.Stacks-1-k)/q.Stacks;
                    BuildPreview top=null;
                    for(int j=0;j<floors;j++)
                    {
                        var m=j==0 ? unit : Unit(q.M,top.lpos+rotation*unit.desc.lapJoint,rotation);
                        m.recipeId=q.R.ID; m.parameters=unit.desc.isLab ? LabStack.MatrixParameters(false) : new[]{0};
                        m.paramCount=m.parameters.Length;
                        if(j>0) { m.input=top; m.inputFromSlot=LabStack.TopSlot; m.inputToSlot=LabStack.BottomSlot; }
                        Layout.Add(m); top=m;
                    }
                    var inner=sign>0 ? q.S.Negative : q.S.Positive;
                    // Opposite long arms must meet the same lane, never
                    // run through each other at a shared longitude.
                    if(n==3 || finishing && n==2) inner=inner.OrderBy(pose=>pose.X).ToArray();
                    var outer=sign>0 ? q.S.Positive : q.S.Negative;
                    int edge=sign*(1+q.S.North+q.S.South);
                    for(int j=0;j<n;j++)
                    {
                        int lane=finishing ? (n==1 ? sign : j==0 ? 1 : -1) :
                            n==3 ? (j==0 ? 0 : j==1 ? 1 : -1) : j==0 ? sign : 0;
                        Arm(unit,inner[j],x,lane,1+Math.Abs(sign-lane),q.In[j],floors*q.Rate(q.In[j]),true);
                    }
                    if(finishing)
                    {
                        Arm(unit,outer[0],x,edge,1,upstream.Result,floors*q.Rate(upstream.Result),true);
                        Arm(unit,inner[n],x,0,2,q.Result,floors*q.Output,false);
                    }
                    else Arm(unit,outer[0],x,edge,1,q.Result,floors*q.Output,false);
                    if(refine) Arm(unit,outer[1],x,edge+sign,2,byproduct,floors*coRate,false);
                }
            }
        }
        private Candidate selected;
        private Site selectedSite;
        private int selectedTail;

        internal sealed class Trial
        {
            internal int Turn;
            internal BlueprintData Blueprint;
            internal string Summary;
            internal bool Sections;
        }

        internal IEnumerable<Trial> SiteTrials(RecipeProto recipe, int productId, double rate, PlanetData planet,
            Vector3 center, int onlyTurn, bool retry)
        {
            for (int turn = 0; turn < 4; turn++)
            {
                if (onlyTurn >= 0 && turn != onlyTurn) continue;
                string summary;
                var original = Create(recipe, productId, rate, planet, center, out summary, true, turn);
                if (original == null) continue;
                yield return new Trial { Turn = turn, Blueprint = original, Summary = summary };
                foreach (var other in Alternatives(recipe, productId, retry))
                    yield return new Trial { Turn = turn, Blueprint = other,
                        Summary = summary.Replace(selected.Width + "×" + selected.Height + "칸",
                            other.dragBoxSize_x + "×" + other.dragBoxSize_y + "칸") + "\n" + other.desc.Split('\n')[0],
                        Sections = other.dragBoxSize_y > original.dragBoxSize_y };
            }
        }

        private BlueprintData BeforeLaneExchange(RecipeProto recipe, int productId, string summary)
        {
            if (selected == null || selected.Exchange == 0) return null;
            var lanes = selected.Lanes;
            int pair = selected.Exchange - 1;
            var left = lanes[pair / lanes.Length];
            var right = lanes[pair % lanes.Length];
            left.SwapStreams(right);
            try
            {
                if (MeasuredRate(selected,recipe,productId,0) + Epsilon < SimulatedRate) return null;
                var layout = MakeBlueprint(selected, recipe, productId, summary, selectedSite, selectedTail);
                return layout.buildings.Length <= ConstructionObjectLimit ? layout : null;
            }
            finally { left.SwapStreams(right); }
        }

        internal bool CanDivide
        {
            get { return selected != null && selected.RowCount == 1 && selected.BaseCount > 1 &&
                !selected.Lanes.Any(lane => lane.AtEnd); }
        }

        internal bool CanRearrange
        {
            get { return selected != null && selected.RowCount == 1 && selected.Lanes.Length > 1 &&
                !selected.Lanes.Any(lane => lane.AtEnd); }
        }

        internal IEnumerable<BlueprintData> Alternatives(RecipeProto recipe, int productId, bool retry)
        {
            // A recipe vote cannot see the positions of the stocked boxes
            // and output belts. Price both inlet orders before going farther.
            if (selected != null && selected.Exchange != 0)
            {
                var prior = BeforeLaneExchange(recipe, productId, ItemName(productId) + " · 벨트 입출구 재배치");
                if (prior != null) yield return prior;
            }
            if (!retry || !CanRearrange) yield break;
            var plan = selected;
            if (CanDivide)
            {
                int observed = UsePatterns && UseFactoryPatterns ? LearnedPatterns.Factory.SectionSize(recipe.ID) : 0;
                // A learned size is a starting point. Try each section size,
                // including the last short section, on either side of a gap.
                var widths = Enumerable.Range(1, plan.BaseCount - 1).OrderBy(n => n == observed ? 0 : 1)
                    .ThenBy(n => Math.Abs(2 * n - plan.BaseCount)).ThenByDescending(n => n).ToArray();
                foreach (int gap in new[] { 2, 5 })
                foreach (int width in widths)
                {
                    var connected = ConnectedLayout(recipe, productId, width, gap);
                    if (connected != null) yield return connected;
                }
                // Try a narrow entry and exit with wider sections in
                // between. Offset each turn to either side of the obstacle.
                foreach (var shifted in StaggeredRows(plan, widths[0]))
                {
                    var connected = BuildSections(recipe, productId, shifted);
                    if (connected != null) yield return connected;
                }
            }

            // A single machine can also recover from a blocked inlet. Keep
            // equipment, stack height and the measured steady-state capacity.
            var lanes = plan.Lanes;
            for (int i = 0; i < lanes.Length; i++)
            for (int j = i + 1; j < lanes.Length; j++)
            {
                var a = lanes[i];
                var b = lanes[j];
                if (plan.Exchange == 1 + i * lanes.Length + j || plan.Exchange == 1 + j * lanes.Length + i)
                    continue; // Already priced alongside the learned order.
                if ((!a.Stream.Input && !b.Stream.Input) ||
                    !a.CanCarry(b, plan.Floors) || !b.CanCarry(a, plan.Floors)) continue;
                BlueprintData option = null;
                a.SwapStreams(b);
                try
                {
                    int key = 1024 + plan.Exchange * 256 + i * lanes.Length + j;
                    if (MeasuredRate(plan, recipe, productId, key) + Epsilon >= SimulatedRate)
                    {
                        var changed = MakeBlueprint(plan, recipe, productId, ItemName(productId) +
                            " · 벨트 입출구 재배치", selectedSite, selectedTail);
                        if (changed.buildings.Length <= ConstructionObjectLimit) option = changed;
                    }
                }
                finally { a.SwapStreams(b); }
                if (option != null) yield return option;
            }
        }

        // The same item passes every section in order. All sections and their
        // turns must support the total rate of the commissioned line.
        internal BlueprintData ConnectedLayout(RecipeProto recipe, int productId, int columns, int gap)
        {
            var plan = selected;
            if (!CanDivide || columns < 1 || columns >= plan.BaseCount || gap < 2 || gap > 72) return null;
            var rows = new ConnectedRows(plan.BaseCount, plan.Shape.Pitch, plan.MinY,
                plan.MinY + plan.RowPitch - 2, plan.Lanes.Select(l => l.Y).ToArray(), columns, gap);
            return BuildSections(recipe, productId, rows);
        }

        private static IEnumerable<ConnectedRows> StaggeredRows(Candidate plan, int preferred)
        {
            int pitch = plan.Shape.Pitch;
            var lengths = new List<int> { 1 };
            int middle = plan.BaseCount - 2;
            while (middle > 0)
            {
                int width = Math.Min(middle, Math.Max(2,preferred));
                lengths.Add(width);
                middle -= width;
            }
            lengths.Add(1);
            foreach (int sign in new[] { -1, 1 })
            {
                var starts = new int[lengths.Count];
                var gaps = new int[lengths.Count-1];
                for (int i=1; i<starts.Length; i++)
                {
                    starts[i] = (i&1)==0 ? 0 : sign*pitch;
                    gaps[i-1] = (i&1)==1 ? 2 : 5;
                }
                yield return new ConnectedRows(lengths.ToArray(), pitch, plan.MinY, plan.MinY + plan.RowPitch - 2,
                    plan.Lanes.Select(l => l.Y).ToArray(), starts, gaps);
            }
        }

        private BlueprintData BuildSections(RecipeProto recipe, int productId, ConnectedRows rows)
        {
            var plan = selected;
            if (rows.Width > 96 || rows.Height > 72) return null;

            var parts = new List<BlueprintBuilding>(plan.Count);
            BlueprintBuilding[] previous = null;
            int remaining = plan.MachineCount;
            for (int i = 0; i < rows.Rows.Length; i++)
            {
                var row = rows.Rows[i];
                int start = parts.Count;
                int machines = Math.Min(row.Count * plan.Floors, remaining);
                AddRow(parts, plan, recipe, row.Count, machines, plan.MachineCount, 0, selectedTail,
                    i + 1 == rows.Rows.Length);
                remaining -= machines;
                for (int n = start; n < parts.Count; n++) PositionInRow(parts[n], row);
                if (i > 0)
                {
                    for (int j = 0; j < plan.Lanes.Length; j++)
                    {
                        var lane = plan.Lanes[j];
                        var next = lane.Belt[0];
                        var belt = ChooseBelt(lane, plan.MachineCount);
                        // Labels belong only to the external supply and product ports.
                        previous[j].parameters = next.parameters = Array.Empty<int>();
                        foreach (var cell in rows.Join(i - 1, lane.Y).Reverse())
                        {
                            float yaw = Mathf.Atan2(next.localOffset_x - cell.X, next.localOffset_y - cell.Y) * Mathf.Rad2Deg;
                            var tile = Add(parts, belt, cell.X, cell.Y, yaw < 0 ? yaw + 360 : yaw);
                            tile.inputToSlot = tile.outputToSlot = 1;
                            tile.outputObj = next;
                            next = tile;
                        }
                        previous[j].outputObj = next;
                        previous[j].outputToSlot = 1;
                    }
                }
                if (parts.Count > ConstructionObjectLimit) return null;
                previous = plan.Lanes.Select(lane => lane.Belt.Last()).ToArray();
            }
            string summary = ItemName(productId) + " · " + rows.Rows.Length + "구역 벨트 연결 · " +
                rows.Width + "×" + rows.Height + "칸";
            return CompleteBlueprint(parts, plan, productId, summary, selectedSite, rows.Width, rows.Height);
        }

        private static void PositionInRow(BlueprintBuilding part, ConnectedRows.Row row)
        {
            part.localOffset_x = row.X + row.Sign * part.localOffset_x;
            part.localOffset_y = row.Y + row.Sign * part.localOffset_y;
            part.localOffset_x2 = row.X + row.Sign * part.localOffset_x2;
            part.localOffset_y2 = row.Y + row.Sign * part.localOffset_y2;
            if (row.Sign < 0)
            {
                part.yaw = (part.yaw + 180) % 360;
                part.yaw2 = (part.yaw2 + 180) % 360;
            }
        }
    }
}
