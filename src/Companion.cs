using System;
using System.IO;
using System.IO.Compression;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;

namespace DspLayoutPlanner
{
    // A bounded tree of primitive values. No CLR types or live references from disk.
    // Named sections let a bad receipt be discarded without losing the next one.
    internal sealed class BlockRecord
    {
        internal string Key;
        internal int[] I=new int[0];
        internal long[] T=new long[0];
        internal double[] D=new double[0];
        internal string[] S=new string[0];
        internal byte[] Bytes=new byte[0];
        internal readonly List<BlockRecord> Children=new List<BlockRecord>();
        internal BlockRecord Add(string key,params int[] values)
        {
            var entry=new BlockRecord { Key=key,I=values };
            Children.Add(entry);
            return entry;
        }
        internal BlockRecord Get(string key) { return Children.FirstOrDefault(x=>x.Key==key); }
        internal IEnumerable<BlockRecord> All(string key) { return Children.Where(x=>x.Key==key); }
        internal void Rates(string key,Dictionary<int,double> map)
        {
            var r=Add(key,map.Keys.ToArray());
            r.D=map.Values.ToArray();
        }
        internal void Accumulate(Dictionary<int,double> map)
        {
            for(int i=0;i<I.Length;i++)
            {
                double value;
                map.TryGetValue(I[i],out value);
                map[I[i]]=value+D[i];
            }
        }
        internal void Times(string key,Dictionary<int,long> map)
        {
            Add(key,map.Keys.ToArray()).T=map.Values.ToArray();
        }
        internal void Restore(Dictionary<int,long> map)
        {
            for(int i=0;i<I.Length && i<T.Length;i++) if(!map.ContainsKey(I[i])) map.Add(I[i],T[i]);
        }
        internal void Counts(string key,Dictionary<int,int> map)
        {
            Add(key,map.SelectMany(x=>new[]{x.Key,x.Value}).ToArray());
        }
        internal void Restore(Dictionary<int,int> map)
        {
            for(int i=0;i+1<I.Length;i+=2) if(!map.ContainsKey(I[i])) map.Add(I[i],I[i+1]);
        }
        internal void Point(string key,Vector3 v) { Add(key).D=new double[]{v.x,v.y,v.z}; }
        internal Vector3 Point() { return new Vector3((float)D[0],(float)D[1],(float)D[2]); }

        internal BlockRecord Copy()
        {
            var copy=new BlockRecord {Key=Key,I=I,T=T,D=D,S=S,Bytes=Bytes};
            copy.Children.AddRange(Children);
            return copy;
        }
        internal void Section(string key,Action<BlockRecord> write)
        {
            var part=new BlockRecord();
            try { write(part); Children.AddRange(part.Children); }
            catch(Exception ex)
            {
                // The logging assembly may already be unavailable during teardown.
                try { CampaignSave.Warn(key,ex); } catch(Exception) { }
            }
        }
        private static bool warnedSize;
        private const int Limit=8388608;
        private void Write(BinaryWriter w,bool delta)
        {
            w.Write(Key);
            // Entity numbers in a construction wave are usually contiguous.
            // Delta-code before compression, preserving schedule and slot order.
            w.Write(I.Length);
            int prior=0;
            foreach(int x in I) { w.Write(unchecked(x-(delta ? prior : 0))); prior=x; }
            w.Write(T.Length); foreach(long x in T) w.Write(x);
            w.Write(D.Length); foreach(double x in D) w.Write(x);
            w.Write(S.Length); foreach(string x in S) w.Write(x ?? "");
            w.Write(Bytes.Length); w.Write(Bytes);
            w.Write(Children.Count);
            foreach(var child in Children) child.Write(w,delta);
        }
        private static int Count(BinaryReader r,int limit)
        {
            int n=r.ReadInt32();
            if(n<0 || n>limit || n>r.BaseStream.Length-r.BaseStream.Position) throw new InvalidDataException("block count");
            return n;
        }
        private static BlockRecord Read(BinaryReader r,int depth,bool delta)
        {
            if(depth>16) throw new InvalidDataException("block depth");
            var b=new BlockRecord { Key=r.ReadString() };
            if(depth==0) delta=b.Key=="blocks2";
            b.I=new int[Count(r,200000)];
            int prior=0;
            for(int i=0;i<b.I.Length;i++) prior=b.I[i]=unchecked((delta ? prior : 0)+r.ReadInt32());
            b.T=new long[Count(r,200000)]; for(int i=0;i<b.T.Length;i++) b.T[i]=r.ReadInt64();
            b.D=new double[Count(r,200000)]; for(int i=0;i<b.D.Length;i++) b.D[i]=r.ReadDouble();
            b.S=new string[Count(r,4096)]; for(int i=0;i<b.S.Length;i++) b.S[i]=r.ReadString();
            b.Bytes=r.ReadBytes(Count(r,Limit));
            int n=Count(r,16384);
            for(int i=0;i<n;i++) b.Children.Add(Read(r,depth+1,delta));
            return b;
        }
        private byte[] Raw()
        {
            using(var m=new MemoryStream())
            using(var w=new BinaryWriter(m)) { Write(w,Key=="blocks2"); return m.ToArray(); }
        }
        internal static byte[] Digest(byte[] bytes)
        {
            using(var hash=new System.Security.Cryptography.SHA256Managed()) return hash.ComputeHash(bytes);
        }
        // Keep the legacy payload independently readable after a bad block
        // checksum. It contains full parked plans, often larger than the rows.
        internal static byte[] PackInner(byte[] raw)
        {
            if(raw.Length>Limit) return null;
            using(var m=new MemoryStream())
            {
                using(var z=new DeflateStream(m,CompressionMode.Compress,true)) z.Write(raw,0,raw.Length);
                var packed=m.ToArray();
                if(!InflateInner(packed).SequenceEqual(raw)) throw new InvalidDataException("inner roundtrip");
                return packed;
            }
        }
        internal static byte[] InflateInner(byte[] packed)
        {
            using(var z=new DeflateStream(new MemoryStream(packed,false),CompressionMode.Decompress))
            using(var m=new MemoryStream())
            {
                var buffer=new byte[8192];
                int n;
                while((n=z.Read(buffer,0,buffer.Length))!=0)
                {
                    if(m.Length+n>Limit) throw new InvalidDataException("inner limit");
                    m.Write(buffer,0,n);
                }
                return m.ToArray();
            }
        }
        private static void WarnSize(int size)
        {
            Debug.LogWarning("DSP Layout Planner site search: block data above half limit bytes="+size);
        }
        internal byte[] Checked()
        {
            var raw=Raw();
            if(!warnedSize && raw.Length>Limit/2)
            {
                warnedSize=true;
                try { WarnSize(raw.Length); } catch(Exception) { }
            }
            if(raw.Length>Limit)
            {
                // Preserve the row and station records, even for older readers.
                // Only compress the optional repair geometry, on a private copy.
                var copy=Copy();
                var rows=Get("blocks");
                if(rows!=null)
                {
                    var small=rows.Copy();
                    copy.Children[Children.IndexOf(rows)]=small;
                    for(int i=0;i<rows.Children.Count;i++)
                    {
                        var line=rows.Children[i];
                        var layout=line.Key=="line" ? line.Get("layout") : null;
                        if(layout==null || layout.Bytes.Length==0) continue;
                        var zip=PackInner(layout.Bytes);
                        if(zip==null || zip.Length>=layout.Bytes.Length) continue;
                        var a=layout.Copy();
                        a.Add("geometry").Bytes=zip;
                        a.Bytes=new byte[0];
                        small.Children[i]=line.Copy();
                        small.Children[i].Children[line.Children.IndexOf(layout)]=a;
                    }
                    raw=copy.Raw();
                }
                if(raw.Length>Limit) throw new InvalidDataException("oversize block data");
            }
            using(var m=new MemoryStream())
            {
                using(var z=new DeflateStream(m,CompressionMode.Compress,true)) z.Write(raw,0,raw.Length);
                var packed=m.ToArray();
                if(!Unpack(packed).Raw().SequenceEqual(raw)) throw new InvalidDataException("block roundtrip");
                return packed;
            }
        }
        internal static BlockRecord Unpack(byte[] packed)
        {
            using(var z=new DeflateStream(new MemoryStream(packed,false),CompressionMode.Decompress))
            using(var m=new MemoryStream())
            using(var r=new BinaryReader(m))
            {
                var chunk=new byte[8192];
                int n;
                while((n=z.Read(chunk,0,chunk.Length))!=0)
                {
                    if(m.Length+n>Limit) throw new InvalidDataException("block limit");
                    m.Write(chunk,0,n);
                }
                m.Position=0;
                var result=Read(r,0,false);
                if(result.Key!="blocks1" && result.Key!="blocks2" || m.Position!=m.Length) throw new InvalidDataException("block format");
                return result;
            }
        }
        internal static void Drop(string reason)
        {
            // Saving can also run during Unity teardown or in a headless host.
            try { ReportDrop(reason); } catch(Exception) { }
        }
        private static void ReportDrop(string reason)
        {
            Debug.Log("DSP Layout Planner site search: reload drop "+reason);
        }
    }

    internal sealed class LocalSupplyNeeded : InvalidOperationException
    {
        internal readonly int Item;
        internal LocalSupplyNeeded(string reason) : base(reason) { }
        internal LocalSupplyNeeded(int item) : base(LayoutPlanner.ItemName(item) +
            ((item == 1003 || item == 1004) && !CompanionOre.Enabled
                ? " 부족 · 물류 기지로 보내거나 F7 설정에서 ‘다른 행성 광석 가져오기’를 켜세요."
                : " 부족 · 현지에서 확보하거나 물류 기지로 보내세요.")) { Item = item; }
    }

    internal enum CompanionGoal : byte { Automatic, Factory, Research, Supply }

    internal sealed partial class RemoteIndustry
    {
        internal LaunchContext SetAside;
        internal long Epoch;
    }

    // Observe the work that actually got the turn. The campaign itself
    // may legitimately have no job while it waits for a research choice.
    internal sealed class JobWatch
    {
        [ThreadStatic] internal static JobWatch Sample;
        [ThreadStatic] internal static JobWatch Trading;
        // Sample is deliberately intermittent. Trade must also see builders
        // nested under a research, freight or production controller between samples.
        private readonly List<AutoBuilder> live=new List<AutoBuilder>();
        internal void Track(AutoBuilder builder)
        {
            for(int i=live.Count-1;i>=0;i--)
            {
                if(!live[i].TradeActive) live.RemoveAt(i);
                else if(live[i]==builder) return;
            }
            if(builder.TradeActive) live.Add(builder);
        }
        internal bool CanHelp()
        {
            foreach(var b in live)
                if(b.TradeActive && (b.HasCommittedConstruction || !b.CanPauseForDelivery || b.CarryingLabCargo)) return false;
            return true;
        }
        internal int TradeReserve(int item)
        {
            int count=0;
            foreach(var b in live)
                if(b.TradeActive) count=Math.Max(count,b.TradeReserve(item));
            return count;
        }
        private long due,since,lastMark;
        private WeakReference previous;
        private string lastPhase,lastName;
        private long previousStart,start;
        private readonly System.Runtime.CompilerServices.ConditionalWeakTable<object,Dictionary<string,long>> retries=
            new System.Runtime.CompilerServices.ConditionalWeakTable<object,Dictionary<string,long>>();
        private Vector3 point;
        // What the job itself has changed: cargo, forge, parts. The stock of a
        // tower counts for the first clock only. The second one runs while
        // the worker walks and nothing new comes of it.
        private long work;
        private int strides;
        private int fuelItem,fuelPeak;
        private Vector3 lastStep;
        private readonly HashSet<long> seen=new HashSet<long>();

        private object key;
        private string name,phase;
        private long mark;
        private int item;
        private bool busy;
        private Action<bool> remedy;
        internal AutoBuilder Builder;
        internal bool Untracked { get { return key==null && Builder==null; } }

        internal void Note(object job,string kind,string step,int product,long progress,Action<bool> reset)
        {
            if(key==null || remedy==null)
            {
                key=job; name=kind; phase=step; remedy=reset;
                start=job is PlanetaryFreight.BlockWorks ? progress : 0;
            }
            else if(phase!=step) phase+="/"+step;
            if(product>0) item=product;
            Add(progress);
        }
        internal void Add(long n) { mark=unchecked(mark*1000003+n); work=unchecked(work*1000003+n); }
        internal void Supply(long n) { mark=unchecked(mark*1000003+n); }
        internal void Worked(long n) { work=unchecked(work*1000003+n); }
        internal void Moving() { busy=true; }
        internal void Stock(StationComponent hub,int id,bool shipment)
        {
            if(hub==null || hub.storage==null || id<=0) return;
            foreach(var slot in hub.storage)
                if(slot.itemId==id)
                {
                    Supply(slot.count);
                    Supply(slot.remoteOrder);
                    if(shipment && slot.remoteOrder>0 && hub.workShipCount>0) busy=true;
                }
        }

        internal void Tick(IAutomaticConstruction task,Player actor,long tick)
        {
            var old=Trading;
            Trading=this;
            try { TickObserved(task,actor,tick); }
            finally { Trading=old; }
        }
        private void TickObserved(IAutomaticConstruction task,Player actor,long tick)
        {
            if(tick<due && due-tick<=600) { task.Tick(); return; }
            if(tick>due+600 || tick<due) previous=null;
            due=tick+600;
            var prior=Sample;
            try
            {
                Sample=this;
                mark=0; work=0; busy=false; item=0;
                task.Tick();
                Sample=prior;
                if(task.Complete || actor.sailing || actor.factory==null || actor.package==null || actor.package.grids==null ||
                    task is IInterplanetaryRun && ((IInterplanetaryRun)task).Travelling)
                { previous=null; return; }
                if(Builder!=null && Builder.Complete || key is IAutomaticConstruction && ((IAutomaticConstruction)key).Complete)
                { previous=null; return; }
                if(Builder!=null) Builder.SampleWait(this,tick);
                if(key==null)
                {
                    if(task is DysonResearch) { previous=null; return; }
                    Note(task,task.GetType().Name,task.Status ?? "",0,0,null);
                }
                var bag=actor.package;
                int fuel=0;
                for(int i=0;i<bag.size;i++)
                {
                    var g=bag.grids[i];
                    Supply(g.itemId); Supply(g.count); Supply(g.inc);
                    if(g.itemId<=0 || g.count<=0) continue;
                    if(g.itemId==1802 || ReactorFuel.Routine(g.itemId))
                    {
                        if(g.itemId==item) fuel+=g.count;
                        continue;
                    }
                    Worked(g.itemId); Worked(g.count); Worked(g.inc);
                }
                var forge=actor.mecha.forge;
                if(forge!=null && forge.tasks!=null)
                    foreach(var part in forge.tasks) { Add(part.recipeId); Add(part.count); Add(part.tick); }
                Add(item);
                if(busy || previous==null || previous.Target!=key || previousStart!=start || name!=lastName || seen.Count>=256)
                { seen.Clear(); strides=0; fuelPeak=0; }
                // Burning the job's own fuel, or replacing just what was burnt, is not new cargo.
                if(fuelItem!=item) { fuelItem=item; fuelPeak=0; }
                if(fuel>fuelPeak) fuelPeak=fuel;
                if(fuelPeak>0) Worked(fuelPeak);
                if(seen.Add(work)) strides=0;
                else if((actor.position-lastStep).sqrMagnitude>1) strides++;
                lastStep=actor.position;
                bool restless=strides>=60;
                if(!restless && (busy || previous==null || previous.Target!=key || previousStart!=start || name!=lastName || phase!=lastPhase || mark!=lastMark ||
                    tick<since || (actor.position-point).sqrMagnitude>1))
                {
                    if(previous==null) previous=new WeakReference(key); else previous.Target=key;
                    previousStart=start; lastName=name; lastPhase=phase; lastMark=mark;
                    point=actor.position; since=tick;
                    return;
                }
                if(!restless && tick-since<18000) return;
                if(restless) { phase+=" restless"; strides=0; seen.Clear(); }
                var times=retries.GetOrCreateValue(key);
                long first;
                bool stop=times.TryGetValue(name,out first) && tick>=first && tick-first<=216000;
                if(stop) times.Remove(name); else times[name]=tick;
                string line=(stop ? "stuck given up job=" : "stuck job=")+name+" phase="+phase+
                    " status="+((Builder==null ? task.Status : Builder.Status) ?? "").Replace('\n',' ')+
                    " item="+item+" since="+since;
                if(key is PlanetaryFreight.BlockWorks) PlanetaryFreight.BlockWorks.Log(line);
                else Debug.Log("DSP Layout Planner site search: "+line+" tick="+tick);
                since=tick;
                CompanionNews.Tell(stop ? "stuck.leave" : "stuck.again",item);
                if(!stop && Builder!=null) Builder.ReplanWait();
                if(remedy!=null) remedy(stop);
                else throw new ProductionSiteUnavailable("잠시 후 다시 시도합니다.");
            }
            finally { Sample=prior; remedy=null; key=null; Builder=null; }
        }
    }

    internal sealed class Companion
    {
        internal const byte SaveTag = 0x43;
        internal readonly GameData World;
        internal int Planet;
        internal Player Body { get; private set; }
        internal bool Running { get; private set; }
        internal string Status { get; private set; }
        internal bool RemoteFinish;
        internal readonly CompanionSupport Support = new CompanionSupport();
        private readonly RemoteIndustry industry = new RemoteIndustry();
        internal string RevampStatus { get { return industry.Workshops.Status; } }
        internal bool SphereOrder { get; private set; }
        private BlockRecord loadedPurposes;
        private readonly Dictionary<int,BlockRecord> otherHomes=new Dictionary<int,BlockRecord>();
        private int sphereBase;
        internal bool ReturnsToSphere { get { return sphereBase>0; } }
        private WorkerPlanet detached;
        private RemoteTerrain preparingHome;
        private bool hidden;
        private bool Pinned { get { return SphereOrder && !Finished && !awaitingLanding; } }
        internal bool HoldsBase { get { return Running && Pinned; } }
        internal bool Offscreen { get { return hidden || Following || Pinned && (World.localPlanet==null || World.localPlanet.id!=Planet); } }
        internal int RemoteCompleted;
        internal string RemoteError;
        internal CompanionGoal Goal { get; private set; }
        internal int Target { get; private set; }
        internal int Quantity { get; private set; }
        internal bool Finished { get; private set; }
        private int delivered;
        private bool delivering, handFull, handFar, resuming;
        private SurfaceWalk handWalk;
        private Vector3 handTarget;
        private long handCheck, handRetry;
        private bool checkSites = true;
        internal bool SkippedOverlap { get; private set; }
        private Vector3 position;
        private byte[] stored;
        private IAutomaticConstruction job, orderSupply;
        private JobWatch watch=new JobWatch();
        internal static string FuelStatus(StorageComponent chamber)
        {
            if (chamber == null || chamber.grids == null) return "동료 연료 확인 중";
            var filled = chamber.grids.Take(chamber.size).Where(g=>g.itemId>0 && g.count>0).ToArray();
            var parts = filled.GroupBy(g=>g.itemId).Select(group=>
                LayoutPlanner.ItemName(group.Key) + " ×" + group.Sum(g=>g.count)).ToArray();
            return "동료 연료   " + filled.Length + " / " + chamber.size + "칸 사용" +
                (parts.Length == 0 ? "" : "   ·   " + string.Join("   ·   ",parts));
        }

        internal string MatrixStatus { get { return job is DysonResearch ? ((DysonResearch)job).MatrixStatus : null; } }
        private bool awaitingLanding;
        internal bool Waiting;
        internal int WaitingItem;
        internal RemoteProject.TripView Trip { get { return Running ? RemoteProject.ForDisplay(Body) : null; } }
        internal List<string> Together() { return CompanionNews.Together(); }

        // SupplyShortage includes the requested quantity in its message.
        // LocalSupplyNeeded only identifies an item. Offer one in that case.
        internal int Missing
        {
            get
            {
                if (!Waiting || WaitingItem<=0) return 0;
                string text=Status ?? "";
                if(text.Contains("건설 위치가 막혀")) return 0;
                int start=text.IndexOf('×'), end=start+1;
                while(end<text.Length && char.IsDigit(text[end])) end++;
                int n;
                return start>=0 && int.TryParse(text.Substring(start+1,end-start-1),out n) && n>0 ? n : 1;
            }
        }
        private long nextLandingCheck, nextSupplyCheck;
        private long nextBuild;
        private bool recovering;
        private bool autoSupply = true;
        private bool spawnFailed;
        private static bool spawning;
        private static Player visible;

        internal Companion(GameData game, int planet, Vector3 stand)
        {
            World = game;
            Planet = planet;
            position = stand;
            Running = true;
            Status = "자동 플레이 준비 중";
        }

        internal static void Install(Harmony harmony)
        {
            CompanionConstruction.Install(harmony);
            harmony.PatchAll(typeof(CameraInit));
            harmony.PatchAll(typeof(CameraAnimation));
            harmony.PatchAll(typeof(OrderGizmos));
            harmony.PatchAll(typeof(AnimationSpeed));
            harmony.PatchAll(typeof(ItemNotification));
            harmony.PatchAll(typeof(ItemPopup));
            harmony.PatchAll(typeof(PreviewNotification));
            harmony.PatchAll(typeof(RemovalNotification));
            harmony.PatchAll(typeof(WorkerMining));
        }

        // UIItemup always shows the human's backpack total, even when another
        // mecha does the work. Filter just the synchronous NPC calls.
        [HarmonyPatch(typeof(UIItemup), "Up")]
        private static class ItemNotification
        {
            private static bool Prefix() { return !AutomationActor.IsCompanion; }
        }

        [HarmonyPatch(typeof(UIRealtimeTip), "PopupItemGet")]
        private static class ItemPopup
        {
            private static bool Prefix() { return !AutomationActor.IsCompanion; }
        }

        // BuildFinally has already created the entity when this UI notification
        // runs. The NPC has no interactive preview list. Its ledger is updated
        // separately by the normal onFactoryBuildEntity event.
        [HarmonyPatch(typeof(PlayerAction_Build), "NotifyBuilt")]
        private static class PreviewNotification
        {
            private static bool Prefix(PlayerAction_Build __instance)
            {
                return !AutomationActor.IsCompanion || __instance != AutomationActor.Current.controller.actionBuild;
            }
        }

        // DoDismantleObject returns the item before DismantleFinally tells the
        // preview lists. The NPC has none, and an exception here would leave
        // the building standing with its item already in the bag.
        [HarmonyPatch(typeof(PlayerAction_Build), "NotifyDismantled")]
        private static class RemovalNotification
        {
            private static bool Prefix(PlayerAction_Build __instance)
            {
                return !AutomationActor.IsCompanion || __instance != AutomationActor.Current.controller.actionBuild;
            }
        }

        [HarmonyPatch(typeof(GameCamera), "ResetAll3rdPersonCameraPoses")]
        private static class CameraInit { private static bool Prefix() { return !spawning; } }

        [HarmonyPatch(typeof(PlayerAnimator), "LateUpdate")]
        private static class CameraAnimation
        {
            private static bool Prefix(PlayerAnimator __instance)
            {
                if (visible == null || __instance.player != visible) return true;
                // Keep the game's root-motion cancellation. Otherwise the animated
                // stride moves the model a second time and snaps back each loop.
                // Only the human animator should write to the shared GameCamera.
                if (__instance.bipBone != null && __instance.motorBone != null)
                    __instance.bipBone.localPosition -= __instance.motorBone.localPosition;
                return false;
            }
        }

        [HarmonyPatch(typeof(PlayerControlGizmo), "AddOrderGizmo")]
        private static class OrderGizmos
        {
            private static bool Prefix(PlayerControlGizmo __instance) { return visible == null || __instance != visible.gizmo; }
        }

        [HarmonyPatch(typeof(PlayerController), "get_horzSpeed")]
        private static class AnimationSpeed
        {
            private static bool Prefix(PlayerController __instance, ref float __result)
            {
                if (visible == null || __instance != visible.controller) return true;
                __result = __instance.actionWalk.moveVelocity.magnitude;
                return false;
            }
        }

        internal delegate bool StandProbe(PlanetData planet, Vector3 candidate, out Vector3 ground);

        internal static bool TryStand(PlanetData planet, Vector3 origin, StandProbe probe, out Vector3 stand)
        {
            stand = Vector3.zero;
            if (origin.sqrMagnitude < 1) return false;
            Vector3 up = origin.normalized;
            Vector3 side = Vector3.Cross(up, Math.Abs(up.y) > 0.9f ? Vector3.right : Vector3.up).normalized;
            Vector3 forward = Vector3.Cross(side, up);
            for (int ring = 1; ring <= 3; ring++)
                for (int i = 0; i < 8; i++)
                {
                    double angle = i * Math.PI / 4;
                    var offset = side * (float)Math.Cos(angle) + forward * (float)Math.Sin(angle);
                    if (probe(planet, origin + offset * (3 * ring), out stand)) return true;
                }
            return false;
        }

        // A local planet can become available long before the human touches down.
        // Keep the previous actor's inventory and planet-specific work until a safe landing.
        // A follow flight pays one leg of RemoteProject.Travel. Keep the
        // exported actor on the origin until a paid landing is possible.
        private int fromPlanet,toPlanet;
        private double legTicks,legPaid,legEnergy;
        internal bool Following { get { return toPlanet>0; } }
        internal PlanetData Destination { get { return Following ? World.galaxy.PlanetById(toPlanet) : null; } }
        internal PlanetData FollowOrigin { get { return Following ? World.galaxy.PlanetById(fromPlanet) : null; } }
        internal float FollowShare { get { return legTicks>0 ? (float)(legPaid/legTicks) : 0; } }
        internal long FollowLeft { get { return (long)Math.Ceiling(legTicks-legPaid); } }

        private bool Follow(long tick,PlanetData local)
        {
            if(!Running && !Finished) return false;
            if(!Following)
            {
                if(local==null || local.type==EPlanetType.Gas || local.id==Planet || !local.factoryLoaded ||
                    World.mainPlayer==null || World.mainPlayer.sailing || !World.mainPlayer.isAlive) return false;
                fromPlanet=Planet; toPlanet=local.id;
            }
            var target=Destination;
            var origin=FollowOrigin;
            if(target==null || origin==null || World.mainPlayer==null) return false;
            if(Body==null) Materialize();
            if(Body==null || Body.mecha==null || !Body.isAlive) return false;
            var m=Body.mecha;
            if(legTicks==0 && origin!=target)
            {
                var source=World.mainPlayer.mecha;
                if(source!=null && m.thrusterLevel<2 && source.thrusterLevel>=2)
                { m.thrusterLevel=source.thrusterLevel; m.maxSailSpeed=source.maxSailSpeed; }
                double speed=m.maxSailSpeed*.75;
                if(m.thrusterLevel<2 || speed<75 || m.thrustPowerPerAcc<=0)
                { Status="행성 간 이동에는 추진기가 필요합니다."; return false; }
                double distance=(origin.uPosition-target.uPosition).magnitude+origin.realRadius+target.realRadius;
                double duration=Math.Ceiling(60*ExpeditionSimulation.TransitSeconds(distance,speed,InterplanetaryFlight.Acceleration));
                double cost=ExpeditionSimulation.SolidLegOverhead(m.thrustPowerPerAcc,m.walkPower,m.reactorPowerConsRatio)
                    +6*speed*m.thrustPowerPerAcc*m.reactorPowerConsRatio;
                if(!(duration>0 && cost>0) || double.IsInfinity(duration+cost)) return false;
                legTicks=duration; legEnergy=cost;
            }
            if(legPaid<legTicks)
            {
                using(new AutomationActor(Body))
                {
                    m.GenerateEnergy(1.0/60);
                    double step=Math.Min(1,legTicks-legPaid);
                    legPaid+=step*m.UseEnergy(step*legEnergy/legTicks);
                }
                if(legPaid<legTicks) return false;
            }
            if(local!=target)
            {
                // A detour is another paid leg, never a free retarget.
                if(local!=null && local.type!=EPlanetType.Gas && local.factoryLoaded && !World.mainPlayer.sailing)
                {
                    fromPlanet=toPlanet; toPlanet=local.id;
                    legTicks=legPaid=legEnergy=0;
                }
                return false;
            }
            if(!PrepareLanding(tick,SurfaceGround.TryWalkPoint)) return false;
            BindToPlanet(false);
            CompanionNews.Tell(toPlanet==sphereBase ? "fly.home" : "fly.land",0,0,toPlanet);
            fromPlanet=toPlanet=0; legTicks=legPaid=legEnergy=0;
            return true;
        }

        internal bool PrepareLanding(long tick, StandProbe probe)
        {
            var planet = World.localPlanet;
            var human = World.mainPlayer;
            if (planet == null || planet.type == EPlanetType.Gas || !planet.loaded || !planet.factoryLoaded ||
                planet.factory == null || planet.physics == null || planet.physics.raycastLogic == null ||
                human == null || !human.isAlive || human.planetData != planet || human.sailing) return false;
            if (!awaitingLanding && Planet == planet.id) return true;
            if (human.movementState != EMovementState.Walk || (object)human.controller==null || human.controller.actionWalk==null || !human.controller.actionWalk.isGrounded ||
                tick < nextLandingCheck) return false;
            Vector3 stand;
            if (!TryStand(planet, human.position, probe, out stand))
            {
                nextLandingCheck = tick + 60;
                return false;
            }
            // The completed order's launcher receipts belong to the previous factory.
            if (Finished && Planet != planet.id) industry.Launch = null;
            Planet = planet.id;
            checkSites = true;
            position = stand;
            awaitingLanding = false;
            nextBuild = nextSupplyCheck = nextLandingCheck = 0;
            Status = Running ? "플레이어에게 합류했습니다. 현지 공장과 미완성 설비 확인 중" : "작업을 일시 정지했습니다.";
            return true;
        }

        internal void Materialize()
        {
            if (Body != null || GameMain.data != World) return;
            bool distant=Offscreen;
            if (distant && (stored==null || !Following && !RemoteTerrain.Idle(World.galaxy.PlanetById(Planet)))) return;
            if (!distant && (World.localPlanet==null || World.localPlanet.id!=Planet || !World.localPlanet.factoryLoaded)) return;
            var human = World.mainPlayer;
            try
            {
                spawning = true;
                Body = Player.Create(World, human.protoId);
                if (Body == null) throw new InvalidOperationException("동료 이카루스 모델을 생성할 수 없습니다.");
                visible = Body;
                Body.gameObject.name = "동료 이카루스";
                Body.gameObject.tag = "Untagged";
                Body.controller.enabled = false;
                Body.audio.enabled = false;
                Body.effect.enabled = false;
                Body.controller.rigid.isKinematic = true;
                Body.controller.rigid.detectCollisions = false;
                using (new AutomationActor(Body))
                {
                    if (stored == null) Body.SetForNewGame();
                    else using (var reader = new BinaryReader(new MemoryStream(stored, false))) Body.Import(reader);
                    BindToPlanet(distant);
                    SyncUpgrades(human.mecha);
                    ApplyGreenArmor(Body.mecha.appearance);
                    Body.SetAfterGameDataReady();
                }
                foreach (Collider collider in Body.gameObject.GetComponentsInChildren<Collider>(true)) collider.enabled = false;
                stored = null;
            }
            catch { spawnFailed = true; FreeBody(); throw; }
            finally { spawning = false; }
        }

        // Each mecha owns its appearance. Set the paint after import but before
        // the armor model opens and reads the palette into its own materials.
        internal static void ApplyGreenArmor(MechaAppearance appearance)
        {
            var primary = new Color32(49, 203, 83, 255);
            var secondary = new Color32(16, 112, 57, 255);
            appearance.mainColors[0] = primary;
            appearance.mainColors[1] = secondary;
            for (int i = 0; i < appearance.partColors.GetLength(0); i++)
            {
                appearance.partColors[i,0] = primary;
                appearance.partColors[i,1] = secondary;
            }
        }

        internal string Escort { get; private set; }
        private readonly Dictionary<int,int> escortReserve=new Dictionary<int,int>();
        private long escortUntil,escortMove,escortRetry,escortStart;
        // Called during a hop: the job goes on until both feet are down.
        private bool boarding;
        private Vector3 escortLast,escortDirection;
        internal int CollectItem,CollectCount;
        internal bool NearPlayer { get { return Escort=="come" && escortUntil>0; } }
        // What keeps it from coming at all. A hop between two sites does not
        // count, because it lands within seconds.
        internal string CannotCome()
        {
            var p=World.mainPlayer;
            if(Following || Trip!=null || job is IInterplanetaryRun && ((IInterplanetaryRun)job).Travelling) return "지금 수송 중이야";
            if(awaitingLanding || Body==null) return "아직 착륙 전이야";
            if(p==null || !p.isAlive || !Body.isAlive) return "지금은 만날 수 없어";
            if(p.sailing || Body.sailing || p.planetData==null) return "아직 우주에 있어";
            if(Offscreen || World.localPlanet!=Body.planetData || p.planetData!=Body.planetData) return "서로 다른 행성에 있어";
            return Body.package==null || Body.controller==null || Body.controller.actionWalk==null ? "지금은 움직일 수 없어" : null;
        }
        internal string CannotWalk()
        {
            string reason=CannotCome();
            if(reason!=null) return reason;
            return InterplanetaryFlight.LandingPending(Body) || Body.movementState!=EMovementState.Walk ||
                !Body.controller.actionWalk.isGrounded ? "아직 땅에 발이 안 닿았어" : null;
        }
        internal void StartEscort(string mode,string cause)
        {
            bool joined=Escort!=null && !boarding;
            if(Escort!=null) EndEscort("switch");
            Escort=mode;
            escortStart=GameMain.gameTick; escortUntil=0;
            boarding=!joined && (helping || CannotWalk()!=null);
            Debug.Log("DSP Layout Planner site search: escort "+mode+" cause="+cause+(boarding ? " waiting=landing" : ""));
            if(!boarding) Join(!joined);
        }
        // True once the escort has taken over from the job.
        private bool Board(long tick)
        {
            if(!boarding) return true;
            // The favour it is busy with comes first.
            if(helping) { escortStart=tick; return false; }
            string wait=CannotCome();
            if(wait==null) using(new AutomationActor(Body)) wait=CannotWalk();
            if(wait==null)
            {
                Debug.Log("DSP Layout Planner site search: escort landed elapsed="+(tick-escortStart));
                boarding=false;
                Join(true);
                return true;
            }
            if(CannotCome()==null && tick>=escortStart && tick-escortStart<3600) return false;
            EndEscort("unreachable");
            CompanionNews.Report("say.cannot.come",0,0,0,wait);
            return false;
        }
        private void Join(bool first)
        {
            // Changing from waiting to following has no job to put aside. It
            // may even happen in the air.
            if(first)
            {
                using(new AutomationActor(Body))
                    foreach(var grid in Body.package.grids)
                    {
                        int id=grid.itemId;
                        if(id>0 && grid.count>0 && !escortReserve.ContainsKey(id))
                            escortReserve[id]=Body.package.GetItemCount(id)-Unreserved(id);
                    }
                var asked=help;
                help=null;
                EndJob();
                help=asked;
            }
            escortLast=World.mainPlayer.position; escortDirection=Vector3.zero;
            escortStart=escortMove=GameMain.gameTick; escortUntil=escortRetry=handCheck=0;
        }
        internal void EndEscort(string cause)
        {
            if(Escort==null) return;
            if(CollectItem>0 && (cause=="blocked" || cause=="unreachable" || cause=="timeout"))
                CompanionNews.Report("help.fail",CollectItem,0,0,"물건 받으러 가는 길이 막혔어");
            Escort=null; boarding=false; CollectItem=CollectCount=0;
            if(cause!="switch" && !Running) FinishHelp("paused");
            if(cause!="switch") escortReserve.Clear();
            StopHandWalk();
            if(Body!=null && Body.controller!=null && Body.controller.actionWalk!=null) Body.controller.actionWalk.moveVelocity=Vector3.zero;
            nextSupplyCheck=0;
            Debug.Log("DSP Layout Planner site search: escort end cause="+cause);
            if(cause=="timeout" || cause=="idle") CompanionNews.Tell("escort.end");
        }
        // The same way of travelling as to a site: by air when that is
        // quicker and the core can pay for it, otherwise on foot.
        private void WalkNear(Vector3 point,float reach,float range,long tick)
        {
            if(tick<escortRetry) return;
            if(handWalk!=null && !handWalk.Travelling && tick>=handCheck && (handTarget-point).sqrMagnitude>16) StopHandWalk();
            if(handWalk==null)
            {
                handTarget=point; handCheck=tick+45;
                handWalk=SurfaceWalk.BeginApproach(Body,point,reach,range);
            }
            try { if(!handWalk.Advance(tick)) StopHandWalk(); }
            catch(SurfaceRouteUnavailable) { StopHandWalk(); escortRetry=tick+120; }
        }
        private void EscortTick(long tick)
        {
            var p=World.mainPlayer;
            if(Body==null || p==null || !p.isAlive || !Body.isAlive || p.sailing || p.planetData==null ||
                p.planetData!=Body.planetData || World.localPlanet!=p.planetData)
            { EndEscort(p!=null && !p.isAlive ? "death" : "left"); return; }
            bool follow=Escort=="follow";
            if((escortLast-p.position).sqrMagnitude>1)
            {
                escortDirection=Vector3.ProjectOnPlane(p.position-escortLast,p.position.normalized).normalized;
                escortLast=p.position; escortMove=tick;
            }
            if(!follow && escortUntil==0 && tick-escortStart>=36000) { EndEscort("unreachable"); return; }
            if(follow && tick-escortMove>=36000 || !follow && escortUntil>0 && tick>=escortUntil)
            { EndEscort(follow ? "idle" : "timeout"); return; }
            using(new AutomationActor(Body))
            {
                Body.mecha.GenerateEnergy(1.0/60);
                MoveToOrder(); Body.orders.GameTick(tick);
                InterplanetaryFlight.AdvanceCompanionHop(Body);
                if(InterplanetaryFlight.LandingPending(Body)) return;
                if(tick%600==0 && Body.mecha.coreEnergy<.3*Body.mecha.coreEnergyCap) ReactorFuel.LoadForTravel(Body);
                var below=p.position.normalized*p.planetData.realRadius;
                float arc=SurfaceGround.ArcLength(p.planetData,Body.position,below);
                if(!follow && arc<=9 && (p.position-Body.position).sqrMagnitude<=900 && escortUntil==0) escortUntil=tick+10800;
                if(follow && escortDirection.sqrMagnitude<.1f)
                    escortDirection=Vector3.ProjectOnPlane(below-Body.position,below.normalized).normalized;
                if(follow && escortDirection.sqrMagnitude<.1f)
                    escortDirection=Vector3.Cross(below.normalized,Math.Abs(below.normalized.y)<.9f ? Vector3.up : Vector3.right).normalized;
                var aim=follow ? (below-escortDirection*8).normalized*p.planetData.realRadius : below;
                if(follow ? (aim-Body.position).sqrMagnitude<=4 || arc>=6 && arc<=12 && (aim-Body.position).sqrMagnitude<16 : arc<=9)
                { StopHandWalk(); return; }
                WalkNear(aim,follow ? 1.5f : 5f,follow ? 3f : 8f,tick);
            }
        }

        internal void SetRunning(bool running, string status)
        {
            EndEscort("order");
            Running = running;
            if (running) spawnFailed = false;
            Status = status;
            nextSupplyCheck = faultUntil = 0;
            faults = 0;
            Trouble = null;
            Waiting = false;
            EndJob();
        }

        internal string Trouble { get; private set; }
        internal long RetryAt { get { return faultUntil; } }
        private long faultsSince, faultUntil;
        private int faults;
        internal void Fault(long tick, string text)
        {
            Trouble = Status = text;
            if (spawnFailed) Running = false;
            if (!Running) { faultUntil=0; return; }
            if (tick < faultsSince || tick - faultsSince >= 36000) faults = 0;
            faultsSince = tick;
            int delay = Math.Min(300,10 << faults);
            faults = Math.Min(5,faults+1);
            faultUntil = tick + delay*60;
            nextSupplyCheck = 0;
            Waiting = false;
            Status = text + " · " + delay + "초 뒤 다시 시작합니다.";
            Cleanup(EndJob);
        }

        private void CheckSphereHome()
        {
            if(World.galaxy==null) return;
            var f=FactoryAt(Planet);
            if(f==null || f.planet==null || f.planet.type==EPlanetType.Gas)
                throw new InvalidOperationException("공장이 있는 고체 행성에 착륙한 뒤 지시하세요.");
            var home=f.planet;
            if(home.id==World.galaxy.birthPlanetId) return;
            var available=new HashSet<int>();
            if(f.veinPool!=null)
                for(int i=1;i<f.veinCursor;i++)
                    if(f.veinPool[i].id==i && f.veinPool[i].amount>0) available.Add(f.veinPool[i].productId);
            if(home.waterItemId==1000 && home.landPercent<1f) available.Add(1000);
            using(new AutomationActor(Body))
                foreach(var outlet in FactoryStock.In(f)) available.Add(outlet.ItemId);
            foreach(int item in new[]{1000,1007,1006,1005,1001,1002})
                if(!available.Contains(item))
                    throw new InvalidOperationException("이 행성에 "+LayoutPlanner.ItemName(item)+" 공급이 필요합니다.");
            foreach(int item in new[]{1003,1004})
            {
                if(available.Contains(item)) continue;
                var source=OreExpedition.SourceFor(f,item);
                if(source==OreExpedition.Source.Unscanned)
                {
                    foreach(var p in home.star.planets)
                        if(p!=home && p.type!=EPlanetType.Gas && !p.scanning && !p.scanned && p.runtimeVeinGroups==null)
                            p.RunScanThread();
                    throw new InvalidOperationException("같은 항성계의 광맥을 조사 중입니다. 잠시 뒤 다시 지시하세요.");
                }
                if(source==OreExpedition.Source.None)
                    throw new InvalidOperationException("이 항성계에 "+LayoutPlanner.ItemName(item)+" 공급이 필요합니다.");
            }
        }

        internal void ReturnToSphere()
        {
            if(!ReturnsToSphere) return;
            if(Planet!=sphereBase || Body==null || Following || awaitingLanding || World.localPlanet==null || World.localPlanet.id!=Planet)
                throw new InvalidOperationException("시작 행성으로 복귀한 후 건설을 재개합니다.");
            ReturnHomeOrder();
        }

        private void ReturnHomeOrder()
        {
            resuming=true;
            try { Assign(CompanionGoal.Automatic,0,0,null); }
            finally { resuming=false; }
        }

        internal void Assign(CompanionGoal goal, int target, int quantity, ProductionOrder order)
        {
            if ((goal == CompanionGoal.Factory) != (order != null) ||
                (goal == CompanionGoal.Research || goal == CompanionGoal.Supply) && target <= 0 ||
                goal == CompanionGoal.Supply && (quantity < 1 || quantity > 100000))
                throw new InvalidOperationException("목표와 수량을 확인하세요.");
            if(goal==CompanionGoal.Automatic && (!SphereOrder || Finished) && sphereBase!=Planet) CheckSphereHome();
            if(goal==CompanionGoal.Supply && target==1099)
                throw new InvalidOperationException("토양은 가방으로 건넬 수 없습니다.");
            SetRunning(true, "새 목표를 준비하고 있습니다.");
            ConstructionRecovery.SetOrder(World, order);
            if (goal != CompanionGoal.Automatic && SphereOrder && !Finished)
            {
                sphereBase = Planet;
                industry.SetAside = industry.Launch;
                CompanionNews.Tell("order.side");
            }
            if (goal == CompanionGoal.Automatic)
            {
                bool resume = sphereBase == Planet;
                if (resume)
                {
                    industry.Launch = industry.SetAside;
                    CompanionNews.Tell("order.back");
                }
                else if (!SphereOrder || Finished)
                    industry.Epoch = Math.Max(0,GameMain.gameTick / 36000 * 36000);
                var routes=industry.LocalRoutes;
                if(routes.PendingRecord!=null && routes.PendingRecord.I[0]!=Planet)
                {
                    int old=routes.PendingRecord.I[0];
                    otherHomes[old]=routes.PendingRecord;
                    routes.PendingRecord=null;
                    routes.Blocks=null;
                    CompanionNews.Tell("home.parked",place:old);
                    Debug.Log("DSP Layout Planner site search: factory parked planet="+old);
                }
                BlockRecord returning;
                if(otherHomes.TryGetValue(Planet,out returning))
                {
                    routes.PendingRecord=returning;
                    otherHomes.Remove(Planet);
                    CompanionNews.Tell("home.resumed",place:Planet);
                    Debug.Log("DSP Layout Planner site search: factory resumed planet="+Planet);
                }
                if(!resuming && industry.Launch!=null) industry.Launch.Renew();
                industry.SetAside = null;
                sphereBase = 0;
            }
            Goal = goal;
            SphereOrder = goal == CompanionGoal.Automatic;
            if (!SphereOrder) industry.Launch=null;
            Target = target;
            Quantity = quantity;
            Finished = false;
            delivered=0; delivering=handFull=handFar=false;
            handCheck=handRetry=0;
        }

        internal byte[] Capture()
        {
            using (new AutomationActor(Body))
            {
                if(help!=null && help.Visit!=null) Cleanup(help.Visit.Saving);
                bool production = Goal == CompanionGoal.Factory;
                byte[] ledger=null;
                try { ledger=ConstructionRecovery.Capture(World, Running || production, !production); }
                catch(Exception ex)
                {
                    CampaignSave.Warn("ledger",ex);
                    var order=production ? ConstructionRecovery.GetOrder(World) : null;
                    if(order!=null) try
                    {
                        ledger=Encode(w=>{
                            w.Write((byte)3); w.Write((byte)1);
                            new ProductionOrder { Kind=order.Kind, Planet=order.Planet, Recipe=order.Recipe,
                                Product=order.Product, Rate=order.Rate, Landing=order.Landing }.Write(w);
                            w.Write(-1); w.Write(false); w.Write(ConstructionLedger.Write(new SavedWork[0]));
                        });
                    }
                    catch(Exception failure) { CampaignSave.Warn("order",failure); }
                }
                return Save(ledger);
            }
        }

        private void BindSphere()
        {
            industry.Bind(World, Body);
            if (industry.Launch==null && (LaunchContext.EnableOverlap || LaunchContext.EnableScale))
                industry.Launch=new LaunchContext { ForecastOnly=true };
            if (industry.Launch!=null)
            {
                var home=LaunchContext.CanonicalPlanet(Body.planetData);
                if (home==null || home.id!=Planet) throw new InvalidOperationException("Sphere order home changed");
                industry.Launch.Bind(World,home);
            }
        }

        private IAutomaticConstruction BeginGoal()
        {
            if (Goal == CompanionGoal.Factory)
            {
                var order = ConstructionRecovery.GetOrder(World);
                if (order == null) throw new InvalidOperationException("저장된 생산 목표를 확인할 수 없습니다. 목표를 다시 지정하세요.");
                return new StandaloneProduction(order);
            }
            if (Goal == CompanionGoal.Research)
            {
                var tech = LDB.techs.Select(Target);
                if (tech == null) throw new InvalidOperationException("연구할 기술을 다시 선택하세요.");
                if (tech.ID == DysonForecast.MissionTech && World.history.techQueueLength==0) return new DysonResearch(true);
                return new AutoBuilder(tech, FactoryStock.In(Body.factory)) { AppendStudy=true };
            }
            if (Goal == CompanionGoal.Supply) return new AutoBuilder(Target, Quantity-delivered, FactoryStock.In(Body.factory));
            if (SphereOrder) BindSphere();
            return new DysonResearch { Support = Support };
        }

        private void BindToPlanet(bool distant)
        {
            Body.planetId = Planet;
            // Native auto-fill can consume production inputs before the
            // companion's reservations and protected fuel rules run.
            Body.mecha.autoReplenishFuel = false;
            Body.position = position;
            Body.transform.localRotation = Maths.SphericalRotation(position, 0);
            Body.movementState = Body.controller.movementStateInFrame = EMovementState.Walk;
            Body.uVelocity = VectorLF3.zero;
            Body.controller.actionWalk.isGrounded = true;
            if (!distant) Body.controller.actionBuild.SetFactoryReferences();
            Body.controller.cmd.raycast = distant ? null : Body.planetData.physics.raycastLogic;
            hidden = distant;
            if (distant) Body.transform.SetParent(null,false);
            Body.gameObject.SetActive(!distant);
            UpdatePose();
        }

        // A sphere order belongs to the planet on which it was issued.
        // Detach before DSP destroys the parent scene. Other orders keep
        // the original follow-on-landing behavior, including old saves.
        internal void LeavePlanet()
        {
            EndEscort("left");
            FinishHelp("left");
            quotes.Clear();
            if(delivering && Running) WaitForPlayer();
            if (!Pinned) { Unload(true); return; }
            if (hidden || Body==null || World.localPlanet==null || World.localPlanet.id!=Planet) return;
            Cleanup(EndJob);
            ReleaseView();
            Cleanup(()=>ConstructionClearance.Release(Body.factory));
            position=Body.position;
            Body.controller.cmd.raycast=null;
            Body.transform.SetParent(null,false);
            Body.gameObject.SetActive(false);
            hidden=true;
            checkSites=true;
            nextBuild=nextSupplyCheck=0;
            if (Running) Status="작업 행성에서 독립 건설을 준비합니다.";
        }

        private WorkerPlanet ConnectWorker()
        {
            if (!HoldsBase || Body==null || World!=GameMain.data) return null;
            var home=World.galaxy.PlanetById(Planet);
            if (!RemoteTerrain.Idle(home) || home.factory==null) return null;
            if (detached==null)
            {
                if(preparingHome==null) preparingHome=new RemoteTerrain();
                if(!preparingHome.Prepare(home,true))
                {
                    Status="작업 행성의 지형과 기존 공장을 확인합니다.";
                    return null;
                }
                detached=new WorkerPlanet(home,Body,preparingHome);
                preparingHome=null;
                // The idle mining tick reads cursor hits even offscreen. Never
                // keep a raycast from the human's unloaded scene.
                Body.controller.cmd.raycast=new RaycastLogic { doCast=false };
            }
            return detached;
        }

        internal static void Cleanup(Action release)
        {
            try { release(); }
            catch (Exception error)
            {
                // Unity's logger can already be unavailable during teardown.
                try { Debug.LogWarning("DspCompanion cleanup · "+error); } catch (Exception) { }
            }
        }

        private long retryView;
        private void ReleaseView()
        {
            var pending=preparingHome;
            var view=detached;
            preparingHome=null;
            detached=null;
            if (view!=null) Cleanup(view.Dispose);
            if (pending!=null) Cleanup(pending.Dispose);
        }

        private void RetryView(long tick,Exception error)
        {
            ReleaseView();
            retryView=tick+180;
            checkSites=true;
            Status="작업 행성 연결 대기 · "+error.Message;
        }

        private void EndJob()
        {
            CloseJob(false);
        }
        private void CloseJob(bool retry)
        {
            if(!retry || helping) FinishHelp(Running ? "interrupted" : "paused");
            watch=new JobWatch();
            StopHandWalk();
            // The same controller is torn down on pause and when the human
            // lands. Preserve the job before Dispose releases its live handles.
            if(SphereOrder && Body!=null && job is DysonResearch &&
                industry.LocalRoutes.PendingRecord==null)
            {
                try
                {
                    using(new AutomationActor(Body))
                    {
                        var r=industry.LocalRoutes.Snapshot(industry,Planet);
                        if(r!=null) industry.LocalRoutes.PendingRecord=BlockRecord.Unpack(r.Checked());
                    }
                }
                catch(Exception ex) { BlockRecord.Drop("detach "+ex.Message); }
            }
            if(station!=null && industry.LocalRoutes.PendingRecord!=null)
                station.Resuming=true;
            industry.Detach();
            Support.Reset();
            if (Body == null) return;
            using (new StudyScope(this))
            using (new AutomationActor(Body))
            {
                var previous = job;
                job = null;
                var shipment = orderSupply;
                orderSupply = null;
                try
                {
                    try { if (shipment != null) shipment.Dispose(); }
                    finally { if (previous != null) previous.Dispose(); }
                }
                finally
                {
                    Body.ClearOrders();
                    if (Body.movementState == EMovementState.Fly)
                    {
                        // Down where it is. The place it left from is only for
                        // a spot without room, such as open water or a roof.
                        Vector3 below=Vector3.zero;
                        bool room=false;
                        try { room=World.localPlanet==Body.planetData && Body.planetData.factoryLoaded &&
                            SurfaceGround.TryStand(Body.planetData,Body.position,out below); }
                        catch(Exception ex) { Debug.LogWarning(ex); }
                        Body.position = room ? below : position;
                        Body.movementState = Body.controller.movementStateInFrame = EMovementState.Walk;
                        UpdatePose();
                    }
                    Body.controller.actionWalk.moveVelocity = Vector3.zero;
                    StationFeed.Stop(World, Body);
                    LegacyCleanup.EndCampaign();
                }
            }
        }

        internal void Tick(long tick)
        {
            if (spawnFailed || GameMain.isPaused || World != GameMain.data || World.guideRunning) return;
            ObservePlans(tick);
            if(interruptedPower>0)
            {
                Debug.Log("DSP Layout Planner site search: help power interrupted on load item="+interruptedPower);
                CompanionNews.Report("help.fail",interruptedPower,0,0,"하던 작업이 끊겼어");
                interruptedPower=0;
            }
            if(station!=null) AdvanceStation(tick);
            if(Escort!=null)
            {
                bool walking=true;
                try
                {
                    walking=Board(tick);
                    // A favour asked on the way comes first. The time with the
                    // person starts anew afterwards.
                    if(walking && help!=null)
                    {
                        if(!helping && help.Action!="build" && Body.movementState!=EMovementState.Fly) StopHandWalk();
                        escortMove=tick;
                        if(escortUntil>0) escortUntil=tick+10800; else escortStart=tick;
                        walking=false;
                    }
                    if(walking) EscortTick(tick);
                }
                catch(Exception ex) { EndEscort("blocked"); Debug.LogWarning(ex); }
                if(walking) return;
            }
            if (tick < faultUntil && faultUntil - tick <= 18000) return;
            faultUntil=0;
            Trouble=null;
            var local = World.localPlanet;
            if (Pinned && (local==null || local.id!=Planet))
            {
                if (!Running) return;
                if (tick<retryView) return;
                try
                {
                    if (Body==null) Materialize();
                    var workplace=ConnectWorker();
                    if (workplace==null) return;
                    using (new StudyScope(this)) workplace.Run(()=>TickWork(tick));
                }
                catch (ProductionSiteUnavailable error) { RetryView(tick,error); }
                catch (Exception error)
                {
                    Fault(tick,error is InvalidOperationException ? error.Message : "작업 행성에서 오류가 발생했습니다.");
                    ReleaseView();
                    Cleanup(()=>Debug.LogException(error));
                    CompanionNews.Tell(Running ? "error" : "error.stop");
                }
                return;
            }
            if(!Pinned && (Following || Body==null && local!=null && local.id!=Planet))
            {
                if(!Follow(tick,local)) return;
            }
            if (hidden)
            {
                if (local==null || local.id!=Planet || !local.loaded || !local.factoryLoaded ||
                    local.physics==null || local.physics.raycastLogic==null) return;
                Cleanup(EndJob);
                ReleaseView();
                ConstructionClearance.Release(local.factory);
                BindToPlanet(false);
                checkSites=true;
                nextBuild=nextSupplyCheck=0;
            }
            if (Body == null)
            {
                if (!PrepareLanding(tick, SurfaceGround.TryWalkPoint)) return;
                Materialize();
            }
            if (Finished && ReturnsToSphere && Body!=null && !awaitingLanding)
            {
                if (Planet==sphereBase) ReturnHomeOrder();
                else Status="목표 완료 · 처음 행성으로 돌아가면 다이슨 스피어 작업을 이어갑니다.";
            }
            if (delivering && Running && (local==null || local.id!=Planet || World.mainPlayer==null ||
                World.mainPlayer.sailing || World.mainPlayer.planetData!=local)) { WaitForPlayer(); return; }
            if (!Running && (Escort==null || help==null) || Body == null || local == null || !local.factoryLoaded || local.factory==null ||
                World.mainPlayer==null || local.type == EPlanetType.Gas ||
                Body.planetData != local || !HoldsBase && (World.mainPlayer.planetData != local ||
                !World.mainPlayer.isAlive || World.mainPlayer.sailing)) return;
            try { using (new StudyScope(this)) TickWork(tick); }
            catch (ProductionSiteUnavailable error) { nextBuild=tick+180; Status=error.Message; }
        }

        private void TickWork(long tick)
        {
            using (new AutomationActor(Body))
            {
                if (tick % 60 == 0) SyncUpgrades(World.mainPlayer.mecha);
                Body.mecha.GenerateEnergy(1.0 / 60);
                MoveToOrder();
                Body.orders.GameTick(tick);
                Body.controller.actionMine.GameTick(tick);
                InterplanetaryFlight.AdvanceCompanionHop(Body);
                Body.mecha.forge.GameTick(tick, 1f / 60);
                Body.mecha.lab.GameTick(tick, 1f / 60);
                StationFeed.Update(World, Body, tick);
                if (InterplanetaryFlight.LandingPending(Body))
                {
                    Status = InterplanetaryFlight.HopStatus(Body);
                    ObserveHop(tick);
                    return;
                }
                bool ready=Body.factory!=null && MuzzleClearance.For(Body.factory).Warm(Body.factory);
                if (!ConstructionClearance.Warm(Body.factory) || !ready)
                {
                    Status = "작업 행성의 건물과 건설 예정지를 확인하는 중";
                    return;
                }
                if(!Body.sailing) FactoryStock.AdvanceSurvey(Body.factory);
                if(!Body.sailing) MachineStock.Observe(Body.factory,tick);
                if(SphereOrder && tick%60==0 && !Body.sailing && RemoteIndustry.Current==industry)
                {
                    SurfacePower.ObserveStudyPower(Body.factory,tick);
                    var campaign=job as DysonResearch;
                    industry.Wind.TickCampaign(industry,Body,tick,campaign==null ? null : campaign.CampaignPhase);
                }
                if (checkSites)
                {
                    SkippedOverlap = ConstructionRecovery.CheckLegacySites(Body.factory);
                    checkSites = false;
                }
                var destination = Goal == CompanionGoal.Factory ? ConstructionRecovery.GetOrder(World) : null;
                bool away = destination != null && destination.Planet != Planet;
                if (tick >= nextBuild)
                {
                    nextBuild = tick + 5;
                    if (!away && (!SphereOrder || recovering && job is ConstructionRecovery || industry.LocalRoutes.PendingRecord==null &&
                        (industry.LocalRoutes.Blocks==null || industry.LocalRoutes.Blocks.Safe())))
                        ConstructionRecovery.BuildForCompanion(Body);
                }
                if (RemoteFinish && tick % 60 == 0)
                {
                    try
                    {
                        if (ConstructionRecovery.BuildRemoteForCompanion(Body)) RemoteCompleted++;
                    }
                    catch (Exception error)
                    {
                        RemoteFinish = false;
                        RemoteError = "원격 완공 중단 · " + error.Message;
                        Debug.LogException(error);
                    }
                }
                if (away)
                {
                    Waiting = true; WaitingItem = 0;
                    Status = "지정된 공장 행성으로 돌아가면 현장 건설을 재개합니다.";
                    return;
                }
                Help quote;
                if(help==null && quotes.TryGetValue("power",out quote) && quote.Survey!=null && quote.Entity!=0 &&
                    tick>=quote.Tick && tick-quote.Tick<1700) RequestHelp("power",quote.Owner,false);
                if(AdvanceHelp(tick)) return;
                if(Escort!=null && !boarding) return;
                if (tick < nextSupplyCheck) return;
                Waiting = false;
                if(delivering)
                {
                    if(HandOver(tick)) FinishGoal(null);
                    return;
                }
                try
                {
                    if (job == null)
                    {
                        bool campaign;
                        ConstructionRecovery.TakeWake(World, out campaign);
                        RestorePurposes();
                        if (destination != null && destination.Terminal != null && destination.Terminal.BlockedPartNumber > 0)
                        {
                            Waiting = true;
                            Status = "이미 결제한 건설 위치가 막혀 있습니다. 5초마다 다시 확인합니다.";
                            nextSupplyCheck = tick + 300;
                            return;
                        }
                        if (destination != null && destination.Terminal != null && destination.Terminal.OverlapsBuiltEntity)
                            throw new InvalidOperationException("기존 설비와 겹치는 이전 작업입니다. 새 목표를 지정하세요.");
                        BlockRecord pending=industry.LocalRoutes.PendingRecord;
                        if(pending==null || pending.I[0]!=Planet) otherHomes.TryGetValue(Planet,out pending);
                        var recovery=ConstructionRecovery.ForCompanion(World,Planet,pending);
                        recovering=recovery!=null;
                        if(recovering && SphereOrder) BindSphere();
                        else if(recovering && (sphereBase==Planet || pending!=null && pending.I[1]!=0))
                        {
                            industry.Bind(World,Body);
                            if(sphereBase==Planet && industry.SetAside!=null) industry.SetAside.Bind(World,Body.planetData);
                        }
                        job = recovering ? (IAutomaticConstruction)recovery : BeginGoal();
                        if(job is DysonResearch && station!=null && station.Resuming) AdvanceStation(tick);
                        // Commit the forecast when this companion takes on the job.
                        if (job is DysonResearch && industry.Launch!=null) industry.Launch.ForecastOnly=false;
                    }
                    if (orderSupply != null)
                    {
                        watch.Tick(orderSupply,Body,tick);
                        Status = orderSupply.Status;
                        if (orderSupply.Complete)
                        {
                            orderSupply.Dispose();
                            orderSupply = null;
                            var builder = job as AutoBuilder;
                            if (builder != null) builder.ResumeAfterExpedition();
                            var production = job as StandaloneProduction;
                            if (production != null) production.ResumeOrderSupply();
                        }
                        return;
                    }
                    try { watch.Tick(job,Body,tick); }
                    catch (SupplyShortage missing)
                    {
                        if (recovering || Goal == CompanionGoal.Automatic || !CompanionOre.Supported(missing.Item)) throw;
                        orderSupply = RemoteProcurement.Start(missing.Item,missing.Needed,FactoryStock.In(Body.factory),
                            missing.Outstanding);
                        Status = orderSupply.Status;
                        return;
                    }
                }
                catch (LocalSupplyNeeded need)
                {
                    Waiting = true; WaitingItem = need.Item;
                    CloseJob(true);
                    Status = need.Message;
                    nextSupplyCheck = tick + 1800;
                    return;
                }
                catch (SupplyShortage need)
                {
                    Waiting = true; WaitingItem = need.Item;
                    CloseJob(true);
                    Status = need.Message + " · 30초 뒤에 다시 확인합니다.";
                    nextSupplyCheck = tick + 1800;
                    return;
                }
                catch (ProductionSiteUnavailable blocked)
                {
                    CloseJob(true);
                    Status = blocked.Message + " · 주변의 다른 건설 위치를 확인합니다.";
                    nextSupplyCheck = tick + 180;
                    return;
                }
                Status = job.Status;
                if (job.Complete)
                {
                    bool finished = !recovering;
                    CloseJob(!finished);
                    if (finished && Goal==CompanionGoal.Supply)
                    {
                        delivering=true;
                        Status="물품을 건네러 갑니다.";
                    }
                    else if(finished) FinishGoal(destination);
                }
            }
        }

        // The campaign watches its home on every tick, in the air as well, and
        // starts no work before the landing. Without this every mark that fell
        // into a flight was lost: minute books, landing rates, the opening rule.
        private void ObserveHop(long tick)
        {
            // In a big factory the survey in slices and the power readings go on in
            // the air as well. Otherwise the whole factory is counted at once after a
            // landing, and the hour of power readings takes two.
            if (!Body.sailing && Body.factory!=null)
            {
                FactoryStock.AdvanceSurvey(Body.factory);
                if (SphereOrder && tick%60==0 && RemoteIndustry.Current==industry && PlayerStock.Grown(Body.factory))
                    SurfacePower.ObserveStudyPower(Body.factory,tick);
            }
            var campaign=job as DysonResearch;
            if (campaign==null || campaign.Complete || orderSupply!=null || delivering || help!=null || Escort!=null ||
                !Running || tick<nextSupplyCheck || Body.sailing || Body.factory==null) return;
            try { watch.Tick(campaign,Body,tick); }
            catch (LocalSupplyNeeded need)
            {
                Waiting=true; WaitingItem=need.Item;
                CloseJob(true);
                Status=need.Message;
                nextSupplyCheck=tick+1800;
            }
            catch (SupplyShortage need)
            {
                Waiting=true; WaitingItem=need.Item;
                CloseJob(true);
                Status=need.Message+" · 30초 뒤에 다시 확인합니다.";
                nextSupplyCheck=tick+1800;
            }
            catch (ProductionSiteUnavailable blocked)
            {
                CloseJob(true);
                Status=blocked.Message+" · 주변의 다른 건설 위치를 확인합니다.";
                nextSupplyCheck=tick+180;
            }
        }

        private void FinishGoal(ProductionOrder destination)
        {
            // Delivery can finish directly from HandOver, without another EndJob.
            FinishHelp("interrupted");
            FinishStation("ended");
            Running = false; Finished = true; Status = "목표 완료 · " + Status;
            if (Goal==CompanionGoal.Factory && destination!=null)
                CompanionNews.Tell("order.done.factory",destination.Product,(int)Math.Ceiling(destination.Rate));
            if (Goal==CompanionGoal.Research) CompanionNews.Tell("order.done.research",Target,1);
            if (Goal==CompanionGoal.Supply) CompanionNews.Tell("order.done.supply",Target,Quantity);
            if (ReturnsToSphere)
            {
                if (Planet==sphereBase) ReturnHomeOrder();
                else Status="목표 완료 · 처음 행성으로 돌아가면 다이슨 스피어 작업을 이어갑니다.";
            }
        }

        internal bool Removal(CompanionVoice.Question q,string choice)
        {
            var blocks=industry.LocalRoutes.Blocks;
            return blocks!=null && Body!=null && Body.factory==q.Factory &&
                blocks.RemovalChoice(q.Factory,q.Cue,q.Asked,choice);
        }
        internal int PickTech(bool commit)
        {
            var h=World.history;
            if(h==null || h.currentTech!=0 || h.techQueueLength!=0 || LDB.techs==null) return 0;
            var campaign=job as DysonResearch;
            int best=0;
            if(SphereOrder)
            {
                if(campaign==null) return 0;
                best=campaign.SuggestedStudy();
                if(commit && best>0 && !campaign.AcceptStudy(best)) return 0;
                return best;
            }
            long least=long.MaxValue;
            int ready=0;
            var production=World.statistics==null ? null : World.statistics.production;
            for(int item=6001;item<=6006;item++)
            {
                bool available=Body!=null && Body.package!=null && Body.package.GetItemCount(item)>0 ||
                    World.mainPlayer!=null && World.mainPlayer.package!=null && World.mainPlayer.package.GetItemCount(item)>0;
                if(production!=null && production.factoryStatPool!=null)
                    for(int j=0;!available && j<World.factoryCount && j<production.factoryStatPool.Length;j++)
                    {
                        var f=production.factoryStatPool[j];
                        if(f==null || f.productIndices==null || item>=f.productIndices.Length || f.productPool==null) continue;
                        int k=f.productIndices[item];
                        if(k<=0 || k>=f.productPool.Length || f.productPool[k]==null) continue;
                        var p=f.productPool[k];
                        available=p.storageCount>0 || p.importStorageCount>0 || p.exportStorageCount>0 ||
                            p.total!=null && p.total.Length>0 && p.total[0]>0;
                    }
                if(available) ready|=1<<(item-6001);
            }
            foreach(var t in LDB.techs.dataArray)
            {
                if(t==null || t.IsHiddenTech || t.IsObsolete || t.Items==null || !h.CanEnqueueTech(t.ID)) continue;
                bool ok=true;
                foreach(int id in t.Items)
                    if(id>=6001 && id<=6006 && (ready & (1<<(id-6001)))==0) { ok=false; break; }
                if(!ok) continue;
                long cost=DysonForecast.HashesRemaining(t,h.TechState(t.ID));
                if(cost>0 && cost<least) { best=t.ID; least=cost; }
            }
            if(commit && best>0) { h.EnqueueTech(best); if(!h.TechInQueue(best)) return 0; }
            return best;
        }

        private PlanetFactory planSite;
        private int planCursor=1,planCount,planSample,planPeak;
        private long planSince,planHint,planScan;

        internal string BuildStatus
        {
            get { return help==null || help.Action!="build" ? null : !helping ? "공동 건설 대기" :
                help.Amount==0 ? "건설 예정 확인 중" : "건설 예정 함께 짓는 중 · "+help.Done+" / "+help.Amount; }
        }

        internal string BuildReason()
        {
            var local=World.localPlanet;
            if(local==null || Body==null || Body.planetData!=local || World.mainPlayer==null ||
                World.mainPlayer.planetData!=local || local.factory==null || Body.factory!=local.factory) return "다른 행성";
            if(local.factory.prebuildCount<=0 || planSite!=local.factory || !CompanionConstruction.PlayerPlan(planSite,planSample))
                return "건설 예정 없음";
            if(help!=null) return "지원 중";
            if(Escort==null && (Finished || !Running)) return "작업 중지";
            if(!local.factoryLoaded || local.type==EPlanetType.Gas || CannotCome()!=null || Body.mecha==null ||
                Body.package==World.mainPlayer.package) return "합류 불가";
            var m=Body.mecha.constructionModule;
            return m==null || !m.droneEnabled || !m.droneConstructEnabled || m.droneAliveCount<=0 ? "건설 드론 없음" : null;
        }

        internal void StopBuild()
        {
            if(help!=null && help.Action=="build") FinishHelp("paused");
        }

        private void ObservePlans(long tick)
        {
            var local=World.localPlanet;
            var f=local==null || !local.factoryLoaded || Body==null || Body.planetData!=local ||
                World.mainPlayer==null || World.mainPlayer.planetData!=local ? null : local.factory;
            if(help!=null && help.Action=="build")
            {
                if(f==null || f!=help.Owner.Factory || Body.factory!=f || !Body.isAlive || !World.mainPlayer.isAlive ||
                    Body.sailing || World.mainPlayer.sailing) FinishHelp("left");
                else if(f.prebuildPool==null || f.entityPool==null || Body.package==null || Body.mecha==null ||
                    f.constructionSystem==null || Body.package==World.mainPlayer.package) FinishHelp("left");
                else if(help.Visit==null && f.prebuildCount==0) FinishHelp("changed");
                else if(tick-help.Tick>=72000) FinishHelp("limit");
                else if(help.Visit!=null && help.Visit.Idle(tick)) FinishHelp("idle");
                return;
            }
            if(f==null || f.prebuildPool==null || f.prebuildCount<=0) f=null;
            if(planSite!=f)
            {
                planSite=f; planCursor=1; planSample=planCount=planPeak=0; planScan=0;
            }
            if(f==null || tick<planScan) return;
            int end=Math.Min(f.prebuildCursor,f.prebuildPool.Length);
            for(int i=0;i<48 && planCursor<end;i++,planCursor++)
                if(CompanionConstruction.PlayerPlan(f,planCursor)) { planSample=planCursor; planCount++; }
            if(planCursor<end) return;
            int count=planCount;
            planCursor=1; planCount=0; planScan=tick+120;
            if(count==0) planSample=0;
            if(count<8 || count*4<planPeak*3) planPeak=0;
            if(count<8) return;
            if(planPeak==0) planSince=tick;
            planPeak=Math.Max(planPeak,count);
            if(tick-planSince>=2400 && tick>=planHint && BuildReason()==null)
            {
                planHint=tick+72000;
                CompanionNews.Tell("hint.plan",0,count,f.planetId);
                Debug.Log("DSP Layout Planner site search: help build hint open="+count+" age="+(tick-planSince));
            }
        }

        private bool BuildRequest(CompanionVoice.Question q,bool commit)
        {
            if(BuildReason()!=null || q!=null && q.Factory!=planSite) return false;
            if(commit)
            {
                help=new Help { Owner=q ?? new CompanionVoice.Question { Factory=planSite },Action="build",Tick=GameMain.gameTick };
                planPeak=0;
                HelpLog("queued");
            }
            return true;
        }

        private bool AdvanceBuild(Help h,long tick)
        {
            if(!helping)
            {
                if(Escort!=null && Body.movementState!=EMovementState.Fly) StopHandWalk();
                if(!HelpBoundary()) return false;
                HelpLog("started");
                h.Tick=tick;
                helping=true; escortRetry=handCheck=0;
                h.Visit=new BuildVisit(this,h);
            }
            if(!h.Visit.Advance(tick)) FinishHelp("finished");
            return true;
        }

        private sealed class BuildVisit
        {
            private readonly Companion npc;
            private readonly PlanetFactory f;
            private readonly Help order;
            private readonly Dictionary<int,CompanionConstruction.Plan> plans=new Dictionary<int,CompanionConstruction.Plan>();
            private readonly Dictionary<int,int> need=new Dictionary<int,int>();
            private readonly List<CompanionConstruction.Plan> air=new List<CompanionConstruction.Plan>();
            private readonly HashSet<int> unavailable=new HashSet<int>();
            private readonly IEnumerator<int> work;
            private readonly Dictionary<int,int> gathered=new Dictionary<int,int>();
            private readonly HashSet<int> bulk=new HashSet<int>();
            // What the bag held for the companion's own work at the start.
            private readonly Dictionary<int,int> own=new Dictionary<int,int>();
            private int left,skipped,landed,busy,enemy,unsupported;
            private bool surveyed,revisit;
            private long progress;
            private Vector3 last;

            internal BuildVisit(Companion owner,Help h)
            {
                npc=owner; order=h; f=h.Owner.Factory;
                last=owner.Body.position;
                progress=GameMain.gameTick;
                foreach(var pair in Bag())
                {
                    int kept=pair.Value-npc.Unreserved(pair.Key);
                    if(kept>0) own[pair.Key]=kept;
                }
                npc.industry.VisitFloor=own;
                if(own.Count>0) Log("reserved "+string.Join(",",own.Select(p=>p.Key+"x"+p.Value+" free="+Free(p.Key))));
                work=Run().GetEnumerator();
                f.onPrebuildChange+=Changed;
                PlanetFactory.onFactoryBuildEntity+=Built;
            }

            private static void Log(string message)
            {
                Debug.Log("DSP Layout Planner site search: help build "+message);
            }

            private Dictionary<int,int> Bag()
            {
                var held=new Dictionary<int,int>();
                var bag=npc.Body==null ? null : npc.Body.package;
                if(bag==null || bag.grids==null) return held;
                for(int i=0;i<bag.size && i<bag.grids.Length;i++)
                {
                    int item=bag.grids[i].itemId,count=bag.grids[i].count,n;
                    if(item<=0 || count<=0) continue;
                    held.TryGetValue(item,out n);
                    held[item]=n+count;
                }
                return held;
            }

            // An open kit of a row reserves its whole bill, also the part it
            // still has to fetch. Only the goods it held at the start are its own.
            private int Free(int item)
            {
                if(npc.Body==null || npc.Body.package==null || item<=0 || item==1099) return 0;
                int kept;
                own.TryGetValue(item,out kept);
                return Math.Max(0,Math.Min(npc.Body.package.GetItemCount(item)-kept,RemoteIndustry.Spendable(npc.Body,item)));
            }

            private void Changed(int id,int change)
            {
                try
                {
                    CompanionConstruction.Plan p;
                    if(!plans.TryGetValue(id,out p) || p.Removed) return;
                    if(change==3)
                    {
                        int due=f.prebuildPool[id].itemRequired;
                        if(p.Failures<3) need[p.Item]+=due-p.Due;
                        if(due<p.Due && AutomationActor.IsCompanion && gathered.ContainsKey(p.Item))
                            gathered[p.Item]=Math.Max(0,gathered[p.Item]+due-p.Due);
                        p.Due=due;
                        return;
                    }
                    if(change!=-1 && change!=2 && change!=1) return;
                    left--;
                    if(p.Failures>=3) CountSkip(p,-1);
                    else need[p.Item]-=p.Due;
                    p.Removed=true;
                    p.Release(f,change==2);
                }
                catch(Exception) { }
            }

            private void Built(PlanetFactory site,int entity,int ghost)
            {
                if(site!=f || ghost!=landed || ghost<=0) return;
                landed=-entity;
                // The companion's preview patch suppresses only its own controller.
                try
                {
                    var human=f.gameData.mainPlayer;
                    if(human==null || npc.Body==null || npc.Body.controller==null || human==npc.Body || human.factory!=f || f.planet==null ||
                        f.gameData.localPlanet!=f.planet || human.controller==null || human.controller.actionBuild==null ||
                        human.controller.actionBuild==npc.Body.controller.actionBuild) return;
                    human.controller.actionBuild.NotifyBuilt(-ghost,entity);
                    if(order.Done<3) Log("notify ghost="+ghost+" entity="+entity);
                }
                catch(Exception ex) { if(order.Done==0) Log("notify failed "+ex.Message); }
            }

            internal void Saving()
            {
                int count=air.Count;
                ReleaseFlights();
                Log("save released="+count+" left="+left);
            }

            private void ReleaseFlights()
            {
                if(air.Count==0) return;
                revisit=true;
                int count=air.Count;
                while(air.Count>0)
                {
                    int i=air.Count-1;
                    var p=air[i];
                    air.RemoveAt(i);
                    Cleanup(()=>p.Release(f,true));
                }
                Log("release flights="+count);
            }

            internal void Close(string reason)
            {
                f.onPrebuildChange-=Changed;
                PlanetFactory.onFactoryBuildEntity-=Built;
                npc.industry.VisitFloor=null;
                Cleanup(ReleaseFlights);
                Cleanup(work.Dispose);
                if(left>0 || !surveyed) npc.DelayPlanHint();
                if(reason=="paused" || reason=="left") return;
                if(!surveyed) { CompanionNews.Report("help.fail",0,0,0,"계획을 다 못 살폈어"); return; }
                int missing=0,item=0;
                foreach(var pair in need)
                {
                    if(!unavailable.Contains(pair.Key) || pair.Value<=missing) continue;
                    int n=pair.Value-Free(pair.Key);
                    if(n>missing) { missing=n; item=pair.Key; }
                }
                Log("end reason="+reason+" built="+order.Done+" left="+left+" skipped="+skipped+
                    " enemy="+enemy+" support="+unsupported+" item="+item+" missing="+missing);
                if(left==0)
                {
                    if(order.Done>0) CompanionNews.Tell("help.done.build",0,order.Done);
                    else CompanionNews.Tell("help.gone");
                    return;
                }
                var reasons=new List<string>();
                if(reason=="limit") reasons.Add("20분이 지났어");
                if(reason=="idle") reasons.Add("한동안 진전이 없어");
                if(item>0) reasons.Add(LayoutPlanner.ItemName(item)+" "+missing+"개를 못 구했어");
                if(enemy>0) reasons.Add(enemy+"개는 적 기지 옆이라 건너뛰었어");
                if(unsupported>0) reasons.Add(unsupported+"개는 옆 설비가 아직 없어");
                int other=skipped-enemy-unsupported;
                if(other>0) reasons.Add(other+"개는 세 번 해 보고 건너뛰었어");
                if(reasons.Count==0) reasons.Add("지금은 더 못 짓겠어");
                CompanionNews.Report("help.part.build",item,left,0,string.Join(". ",reasons.ToArray()));
            }

            private void CountSkip(CompanionConstruction.Plan p,int delta)
            {
                skipped+=delta;
                if(p.Failure=="enemy") enemy+=delta;
                if(p.Failure=="support") unsupported+=delta;
            }

            private void Gather(int item,int count)
            {
                if(count<=0) return;
                int prior;
                gathered.TryGetValue(item,out prior);
                gathered[item]=prior+count;
            }

            internal void Remainder()
            {
                if(npc.Body==null || npc.Body.package==null) return;
                var names=new List<string>();
                foreach(var pair in gathered)
                {
                    int n=Math.Min(pair.Value,Free(pair.Key));
                    if(n<=0) continue;
                    Log("remainder item="+pair.Key+" count="+n);
                    names.Add(LayoutPlanner.ItemName(pair.Key)+" "+n+"개");
                }
                if(names.Count>0) CompanionNews.Report("help.return.build",0,0,0,string.Join(", ",names.ToArray()));
            }

            private void Fail(CompanionConstruction.Plan p,string reason)
            {
                if(p.Removed || p.Failures>=3) return;
                revisit=true;
                if(p.Failure!=reason || reason=="support" && p.LastLeft!=left)
                { p.Failure=reason; p.Failures=0; }
                p.LastLeft=left;
                if(++p.Failures==3)
                {
                    CountSkip(p,1);
                    need[p.Item]-=p.Due;
                }
                if(p.Failures==3 && (skipped<=3 || skipped%25==0)) Log("skip id="+p.Id+" reason="+reason+" tries=3");
            }

            private void Land(CompanionConstruction.Plan p)
            {
                try
                {
                    if(!p.Free(f) || p.Due!=0 || f.prebuildPool[p.Id].itemRequired!=0 || !p.Supported(f) ||
                        Vector3.Distance(p.At,npc.Body.position)>npc.Body.mecha.buildArea)
                    { Fail(p,"changed"); return; }
                    landed=p.Id;
                    f.BuildFinally(npc.Body,p.Id);
                    if(landed>=0) { Fail(p,"refused"); return; }
                    order.Done++;
                    progress=GameMain.gameTick;
                    if(order.Done<=3 || order.Done%25==0 || left==0)
                        Log("land id="+p.Id+" entity="+(-landed)+" foreign="+FactoryStock.Foreign(f,-landed)+
                            " built="+order.Done+" left="+left+" companion="+AutomationActor.IsCompanion);
                }
                finally { landed=0; p.Release(f,true); }
            }

            internal bool Advance(long tick)
            {
                for(int i=0;i<air.Count;i++)
                {
                    var p=air[i];
                    if(!p.Removed && tick<p.Arrival) continue;
                    air.RemoveAt(i);
                    if(!p.Removed) Land(p);
                    else Log("cancel id="+p.Id);
                    return true;
                }
                return (!surveyed || left>0) && work.MoveNext();
            }

            internal bool Idle(long tick)
            {
                if((npc.Body.position-last).sqrMagnitude>4)
                {
                    last=npc.Body.position;
                    progress=tick;
                }
                return tick-progress>=3600;
            }

            private IEnumerable<int> Run()
            {
                var origin=npc.World.mainPlayer.position;
                var groups=new SortedDictionary<Tuple<float,int>,List<CompanionConstruction.Plan>>();
                var cells=new Dictionary<Vector3,List<CompanionConstruction.Plan>>();
                int end=Math.Min(f.prebuildCursor,f.prebuildPool.Length);
                for(int id=1;id<end;id++)
                {
                    if(id%32==0) yield return 0;
                    if(!CompanionConstruction.PlayerPlan(f,id)) continue;
                    var g=f.prebuildPool[id];
                    var p=new CompanionConstruction.Plan { Id=id,Item=g.protoId,At=g.pos,Due=g.itemRequired };
                    p.Supported(f);
                    plans.Add(id,p);
                    left++;
                    if(!need.ContainsKey(p.Item)) need.Add(p.Item,0);
                    need[p.Item]+=p.Due;
                    var cell=new Vector3(Mathf.Round(p.At.x/16),Mathf.Round(p.At.y/16),Mathf.Round(p.At.z/16));
                    List<CompanionConstruction.Plan> group;
                    if(!cells.TryGetValue(cell,out group))
                    {
                        cells[cell]=group=new List<CompanionConstruction.Plan>();
                        groups.Add(Tuple.Create((p.At-origin).sqrMagnitude,id),group);
                    }
                    group.Add(p);
                }
                surveyed=true;
                order.Amount=left;
                Log("survey planet="+f.planetId+" open="+left+" groups="+groups.Count+" deadline="+(order.Tick+72000));
                // At each stop use paid ghosts and carried stock before fetching.
                // Leave fabrication until the available stock has been tried.
                var empty=new HashSet<int>();
                for(int stage=1;stage<=2 && left>0;stage++)
                {
                    empty.Clear();
                    int stalled=0;
                    do
                    {
                        revisit=false;
                        int before=left;
                        foreach(var group in groups.Values)
                        {
                            yield return 0;
                            if(stage==1) foreach(int step in Group(group,0,empty)) yield return step;
                            foreach(int step in Group(group,stage,empty)) yield return step;
                        }
                        if(left<before) { stalled=0; revisit=true; }
                        else stalled++;
                    } while(revisit && stalled<3 && left>0);
                }
            }

            private IEnumerable<int> Group(List<CompanionConstruction.Plan> group,int stage,HashSet<int> empty)
            {
                var worker=npc.Body;
                var ready=new Queue<CompanionConstruction.Plan>();
                int checks=0;
                foreach(var p in group)
                {
                    if(++checks%24==0) yield return 0;
                    if(p.Removed || p.Failures>=3) continue;
                    if(!p.Live(f)) { Changed(p.Id,-1); continue; }
                    if(!p.Free(f))
                    {
                        if(busy++==0) Log("native drone id="+p.Id+" launched="+f.prebuildPool[p.Id].builderLaunched);
                        continue;
                    }
                    if(p.EnemyNear(f))
                    {
                        if(stage!=0) Fail(p,"enemy");
                        continue;
                    }
                    if(!p.Supported(f))
                    {
                        if(stage==2) Fail(p,"support");
                        continue;
                    }
                    if(p.Due>0 && Free(p.Item)<p.Due)
                    {
                        if(stage==0 || stage==1 && empty.Contains(p.Item) || unavailable.Contains(p.Item)) continue;
                        foreach(int step in Send(ready)) yield return step;
                        if(!p.Free(f)) continue;
                        if(!empty.Contains(p.Item))
                        {
                            foreach(int step in Collect(p.Item)) yield return step;
                            if(Free(p.Item)<p.Due) empty.Add(p.Item);
                        }
                        if(stage==2 && p.Free(f) && Free(p.Item)<p.Due)
                        {
                            foreach(int step in Buy(p.Item)) yield return step;
                            if(Free(p.Item)<p.Due) unavailable.Add(p.Item);
                        }
                        if(!p.Free(f) || Free(p.Item)<p.Due) continue;
                    }
                    float reach=worker.mecha.buildArea;
                    if(Vector3.Distance(worker.position,p.At)>reach)
                    {
                        foreach(int step in Send(ready)) yield return step;
                        float meters=SurfaceGround.ArcLength(f.planet,worker.position,p.At);
                        long budget=TravelTicks(meters);
                        long until=GameMain.gameTick+budget;
                        if(order.Done<3 || (worker.position-p.At).sqrMagnitude>10000)
                            Log("approach id="+p.Id+" meters="+(int)meters+" budget="+budget);
                        while(p.Free(f) && Vector3.Distance(worker.position,p.At)>reach && GameMain.gameTick<until)
                        {
                            npc.WalkNear(p.At.normalized*f.planet.realRadius,Math.Min(5,reach*.5f),Math.Min(8,reach*.8f),GameMain.gameTick);
                            yield return 0;
                        }
                        npc.StopHandWalk();
                        if(!p.Free(f)) continue;
                        if(Vector3.Distance(worker.position,p.At)>reach)
                        { Fail(p,"range"); continue; }
                    }
                    ready.Enqueue(p);
                    if(ready.Count>=24) foreach(int step in Send(ready)) yield return step;
                }
                foreach(int step in Send(ready)) yield return step;
            }

            private IEnumerable<int> Send(Queue<CompanionConstruction.Plan> ready)
            {
                while(ready.Count>0 || air.Count>0)
                {
                    if(ready.Count>0)
                    {
                        ConstructionRecovery.FlyPlans(npc.Body,ready,air,Free,Fail,
                            air.Count==0 && (order.Done<3 || order.Done%25==0));
                    }
                    yield return 0;
                }
            }

            private int Lot(int item)
            {
                int wanted=need[item]-Free(item);
                if(wanted<=0) return 0;
                var part=LDB.items.Select(item);
                return Math.Min(wanted,Math.Min(StudyCargo.ParcelRoom(npc.Body,part),StudyCargo.Parcel(part)));
            }

            private IEnumerable<MallStock.Box> Stores(int item,bool foreign)
            {
                var system=f.factoryStorage;
                int boxes=system==null || system.storagePool==null ? 0 : Math.Min(system.storageCursor,system.storagePool.Length);
                for(int i=1;i<boxes;i++)
                {
                    if(i%12==0) yield return null;
                    var s=system.storagePool[i];
                    if(s==null || s.id!=i || s.grids==null || s.entityId<=0 || s.entityId>=f.entityCursor || s.entityId>=f.entityPool.Length ||
                        f.entityPool[s.entityId].storageId!=i || f.entityPool[s.entityId].pos.magnitude>f.planet.realRadius+6 ||
                        s.GetItemCount(item)<=0 || !Source(s.entityId,foreign) || AutoBuilder.LogisticsBench.Reserved(f,s.entityId) ||
                        MatrixBuffers.Reserved(f,s.entityId)) continue;
                    yield return new MallStock.Box { Shelf=true,Entity=s.entityId,Storage=i,Item=item };
                }
                var tr=f.transport;
                if(tr==null || tr.stationPool==null) yield break;
                for(int i=1,end=Math.Min(tr.stationCursor,tr.stationPool.Length);i<end;i++)
                {
                    if(i%24==0) yield return null;
                    var h=tr.stationPool[i];
                    if(h==null || h.id!=i || h.storage==null || h.isCollector || h.isVeinCollector ||
                        h.entityId<=0 || h.entityId>=f.entityCursor || h.entityId>=f.entityPool.Length ||
                        f.entityPool[h.entityId].stationId!=i) continue;
                    for(int slot=0;slot<h.storage.Length;slot++)
                        if(h.storage[slot].itemId==item && h.storage[slot].count>0 && Source(h.entityId,foreign))
                            yield return new MallStock.Box { Shelf=true,Dock=i,Slot=slot,Entity=h.entityId,Item=item };
                }
            }

            private bool Source(int id,bool foreign)
            {
                return f.entityPool!=null && id>0 && id<f.entityCursor && id<f.entityPool.Length && f.entityPool[id].id==id &&
                    (foreign ? PlayerStock.FromPlayer!=PlayerStock.Policy.None && FactoryStock.Foreign(f,id) :
                    FactoryStock.Generation(f,id)>0);
            }

            private long TravelTicks(float meters)
            {
                return 1800+(long)Math.Ceiling(60.0*meters/Math.Max(.1f,npc.Body.mecha.walkSpeed));
            }

            private IEnumerable<MallStock.Box> NearestStores(int item,bool foreign)
            {
                var from=npc.Body.position;
                var sorted=new SortedDictionary<Tuple<float,int>,MallStock.Box>();
                foreach(var b in Stores(item,foreign))
                {
                    if(b==null) { yield return null; continue; }
                    float distance=SurfaceGround.ArcLength(f.planet,from,f.entityPool[b.Entity].pos);
                    sorted.Add(Tuple.Create(distance,sorted.Count),b);
                }
                int checks=0;
                foreach(var b in sorted.Values)
                {
                    if(++checks%12==0) yield return null;
                    yield return b;
                }
            }

            private IEnumerable<int> Collect(int item)
            {
                if(Lot(item)==0) yield break;
                for(int pass=0;pass<2;pass++)
                {
                    bool foreign=pass!=0;
                    if(foreign && PlayerStock.FromPlayer==PlayerStock.Policy.None) yield break;
                    foreach(var b in NearestStores(item,foreign))
                    {
                        if(b==null) { yield return 0; continue; }
                        if(!Source(b.Entity,foreign) || CompanionConstruction.Fetch(npc.Body,b,0)<=0) continue;
                        var at=f.entityPool[b.Entity].pos;
                        float meters=SurfaceGround.ArcLength(f.planet,npc.Body.position,at);
                        long budget=TravelTicks(meters);
                        long until=GameMain.gameTick+budget;
                        if(meters>30) Log("pickup item="+item+" entity="+b.Entity+" meters="+(int)meters+" budget="+budget);
                        float reach=Math.Min(b.Dock>0 ? 22 : 8,npc.Body.mecha.buildArea);
                        while((at-npc.Body.position).sqrMagnitude>reach*reach && Source(b.Entity,foreign) &&
                            need[item]>0 && GameMain.gameTick<until)
                        {
                            npc.WalkNear(at,5,reach*.9f,GameMain.gameTick);
                            yield return 0;
                        }
                        npc.StopHandWalk();
                        int n=Lot(item);
                        if(n==0) yield break;
                        if(!Source(b.Entity,foreign) || f.entityPool[b.Entity].pos!=at ||
                            (at-npc.Body.position).sqrMagnitude>reach*reach) continue;
                        int got=CompanionConstruction.Fetch(npc.Body,b,n);
                        Gather(item,got);
                        Log("fetch item="+item+" entity="+b.Entity+" tower="+b.Dock+" foreign="+foreign+
                            " policy="+PlayerStock.FromPlayer+" taken="+got);
                        yield return 0;
                        if(got>0) yield break;
                    }
                }
            }

            private IEnumerable<int> Buy(int item)
            {
                int n=Lot(item);
                if(n<=0 || !GameMain.history.ItemUnlocked(item) || !AutoBuilder.CanStartSurfaceOrder(npc.Body)) yield break;
                int target=RemoteIndustry.Spendable(npc.Body,item)+n;
                var carried=Bag();
                if(need[item]-Free(item)>3) bulk.Add(item);
                long until=GameMain.gameTick+18000;
                Log("kit item="+item+" lot="+n+" target="+target+" stockOnly=true bench="+bulk.Contains(item)+" deadline="+until);
                try
                {
                    while(GameMain.gameTick<until && need[item]>0)
                    {
                        progress=GameMain.gameTick;
                        bool refused;
                        if(!BuyStep(item,target,out refused))
                        {
                            if(!refused || n<=1) break;
                            var stopped=npc.helpBuild;
                            npc.helpBuild=null;
                            if(stopped!=null) Cleanup(stopped.Dispose);
                            n/=2;
                            target=RemoteIndustry.Spendable(npc.Body,item)+n;
                            Log("kit smaller item="+item+" lot="+n);
                        }
                        yield return 0;
                    }
                }
                finally
                {
                    var kit=npc.helpBuild;
                    npc.helpBuild=null;
                    if(kit!=null) Cleanup(kit.Dispose);
                    // Ingredients of a kit that stopped half way are named as well.
                    foreach(var pair in Bag())
                    {
                        int before;
                        carried.TryGetValue(pair.Key,out before);
                        Gather(pair.Key,pair.Value-before);
                    }
                    var bag=Bag();
                    foreach(int id in own.Keys.ToArray())
                    {
                        int count;
                        bag.TryGetValue(id,out count);
                        if(count<own[id]) own[id]=count;
                    }
                }
                Log("kit end item="+item+" free="+Free(item)+" timeout="+(GameMain.gameTick>=until));
            }

            private bool BuyStep(int item,int target,out bool refused)
            {
                refused=false;
                try
                {
                    if(npc.helpBuild==null) npc.helpBuild=new AutoBuilder(new Dictionary<int,int>{{item,target}},
                        "공동 건설 자재",FactoryStock.In(f))
                        { StockOnly=true,ExpeditionEquipment=true,BenchItem=bulk.Contains(item) ? item : 0 };
                    npc.helpBuild.Tick();
                    return !npc.helpBuild.Complete;
                }
                catch(InvalidOperationException ex)
                {
                    // Four and more of a kind come from a bench or a store. Without a
                    // bench a smaller lot would only turn the order into handcrafts.
                    var site=ex as ProductionSiteUnavailable;
                    refused=site==null || !site.NoBench;
                    Log("kit stopped item="+item+" bench="+refused+" reason="+ex.Message);
                    return false;
                }
            }
        }

        private sealed class Help
        {
            internal CompanionVoice.Question Owner;
            internal BuildVisit Visit;
            internal string Action;
            internal int Entity,Item,Amount,Index,Done,Subject;
            internal long Capacity;
            internal Vector3 Stand,At;
            internal BuildPreview[] Parts;
            internal SurfacePower.RepairSearch Survey;
            internal PlanetaryFreight.BlockWorks Station;
            internal long Checked=-1,StationChecked=-1;
            internal long Short,Seen,Gap;
            internal int StationChecks,CachedChecks;
            internal bool Resuming;
            internal MallStock.Box Source;
            internal long Tick;
        }
        private readonly Dictionary<string,Help> quotes=new Dictionary<string,Help>();
        private Help help,station;
        private int interruptedPower;
        private AutoBuilder helpBuild;
        private bool helping;
        internal string Helping { get { return helping && help!=null ? help.Action : null; } }
        private static bool LiveHelp(Help h)
        {
            var f=h.Owner.Factory;
            if(f==null || f.entityPool==null || h.Entity<=0 || h.Entity>=f.entityPool.Length) return false;
            var e=f.entityPool[h.Entity];
            if(e.id!=h.Entity || e.pos!=h.At) return false;
            var ps=f.powerSystem;
            if(h.Action!="power")
            {
                if(h.Owner.ValidTarget==null || !h.Owner.ValidTarget(h.Entity) || !FactoryStock.Foreign(f,h.Entity)) return false;
                if(h.Action!="fuel") return true;
                var gen=ps.genPool[e.powerGenId];
                return gen.networkId==h.Owner.Grid && (h.Item==0 || Suitable(h.Item,gen.fuelMask));
            }
            if(ShortGrid(h)) h.Short=GameMain.gameTick;
            return Lacking(h) && e.powerConId>0 && ps.consumerPool!=null && e.powerConId<ps.consumerPool.Length &&
                ps.consumerPool[e.powerConId].entityId==e.id && ps.consumerPool[e.powerConId].networkId==h.Owner.Grid;
        }
        // Miners and machines rest for moments. A shortage is over after half a minute without one.
        private static bool Lacking(Help h)
        {
            return h.Short>0 && GameMain.gameTick-h.Short<1800;
        }
        private static bool ShortGrid(Help h)
        {
            var ps=h.Owner.Factory.powerSystem;
            int grid=h.Owner.Grid;
            return grid>0 && ps!=null && ps.netPool!=null && grid<ps.netPool.Length && ps.netPool[grid]!=null &&
                ps.netPool[grid].id==grid && ps.netPool[grid].consumerRatio<.97;
        }
        // The job finds its own way, also by air. It only needs room to stand.
        private static bool RoomToStand(PlanetData planet,Vector3 at,out Vector3 stand)
        {
            for(int i=0;i<40;i++)
            {
                int ring=i/8;
                var side=Maths.SphericalRotation(at,45*(i%8)+22.5f*(ring%2))*Vector3.forward;
                if(SurfaceGround.TryStand(planet,(at+side*(5+2.5f*ring)).normalized*planet.realRadius,out stand)) return true;
            }
            stand=Vector3.zero;
            return false;
        }
        private bool StationHelp(Help h)
        {
            var blocks=industry.LocalRoutes.Blocks;
            if(h.Action!="power" || !PlayerStock.Grown(h.Owner.Factory)) return false;
            h.StationChecked=GameMain.gameTick;
            if(blocks==null || Escort!=null || !Running) return false;
            h.StationChecks++;
            string choice=blocks.PowerAnswer(h.Owner.Factory,h.Owner.Grid);
            if(choice==null) return false;
            if(h.Station==null) Debug.Log("DSP Layout Planner site search: help power station="+choice);
            h.Station=blocks; h.Subject=choice=="fusion" ? 2211 : 2204;
            h.Survey=null; h.Parts=null;
            return true;
        }
        private string refusal;
        private Help QuoteHelp(string action,CompanionVoice.Question q)
        {
            var f=Body.factory;
            var h=new Help { Owner=q,Action=action,Tick=GameMain.gameTick };
            refusal="target";
            if(f.entityPool==null) return null;
            if(action=="power")
            {
                var ps=f.powerSystem;
                if(ps==null || ps.netPool==null || ps.consumerPool==null || q.Grid<=0 || q.Grid>=ps.netPool.Length) return null;
                var net=ps.netPool[q.Grid];
                if(net==null || net.id!=q.Grid || net.consumers==null) return null;
                if(PlayerStock.Grown(f))
                {
                    var turbine=LDB.items.Select(2203);
                    long unit=turbine==null || turbine.prefabDesc==null || f.planet==null ? 0 :
                        (long)(f.planet.windStrength*(float)turbine.prefabDesc.genEnergyPerTick);
                    if(net.consumerRatio>=.97 || net.energyRequired-net.energyCapacity>PlanetPowerSites.MaxAdditions*unit)
                    {
                        Debug.Log("DSP Layout Planner site search: help power direct grid="+q.Grid+
                            " gapMW="+(net.energyRequired-net.energyCapacity)*.00006+" windMW="+PlanetPowerSites.MaxAdditions*unit*.00006);
                        return h;
                    }
                }
                if(net.consumerRatio>=.97) return null;
                int limit=64;
                foreach(int c in net.consumers)
                {
                    if(--limit<0) break;
                    if(c<=0 || c>=ps.consumerCursor || c>=ps.consumerPool.Length) continue;
                    var pc=ps.consumerPool[c];
                    if(pc.id==c && pc.networkId==q.Grid && pc.requiredEnergy>0 && pc.entityId>0)
                    { h.Entity=pc.entityId; break; }
                }
            }
            else
            {
                if(q.Targets==null || q.Targets.Length==0 || q.ValidTarget==null ||
                    q.Cue!=(action=="link" ? "hint.grid" : action=="fuel" ? "hint.fuel" : "hint.station")) return null;
                h.Entity=q.Targets[0];
            }
            if(h.Entity<=0 || h.Entity>=f.entityPool.Length) return null;
            var e=f.entityPool[h.Entity]; h.At=e.pos; h.Subject=e.protoId;
            if(!LiveHelp(h)) return null;
            refusal="stock";
            if(action=="fuel" || action=="drones")
            {
                int mask=action=="fuel" ? f.powerSystem.genPool[e.powerGenId].fuelMask : 0;
                h.Amount=action=="fuel" ? 10*q.Targets.Length : 10;
                foreach(var g in Body.package.grids)
                    if(g.count>0 && Suitable(g.itemId,mask) && Unreserved(g.itemId)>0) { h.Item=g.itemId; return h; }
                foreach(var b in MallStock.In(f).Where(b=>Suitable(b.Item,mask) && b.Entity>0 && b.Entity<f.entityPool.Length)
                    .OrderBy(b=>(f.entityPool[b.Entity].pos-Body.position).magnitude+(f.entityPool[b.Entity].pos-h.At).magnitude))
                    if(MallStock.LivePickupCount(f,b)>0 && Room(Body.package,b.Item,1,false)>0)
                    { h.Item=b.Item; h.Source=b; return h; }
                return null;
            }
            float distance;
            refusal="stand";
            if((CannotWalk()!=null || SurfaceGround.ArcLength(Body.planetData,Body.position,e.pos)>70 ||
                !SurfaceGround.TryApproach(Body.planetData,Body.position,e.pos,6,out h.Stand,out distance)) &&
                !RoomToStand(Body.planetData,e.pos,out h.Stand)) return null;
            var power=new SurfacePower(Body.planetData,World.history);
            float reach=Body.mecha.buildArea-2;
            if(action=="link")
            {
                power.Standing=true;
                int served=0;
                foreach(float around in new[]{30f,10f,0f})
                {
                    var loads=Unpowered(f,h.Entity,around);
                    served=loads.Length;
                    h.Parts=power.Link(power.BlockGrid(),loads,e.pos,h.Stand,reach);
                    if(h.Parts!=null && h.Parts.Length>0 && h.Parts.Length<=4) break;
                }
                refusal="poles="+(h.Parts==null ? -1 : h.Parts.Length)+" entity="+h.Entity;
                if(h.Parts==null || h.Parts.Length==0 || h.Parts.Length>4 ||
                    h.Parts.Any(p=>!p.desc.isPowerNode || p.desc.isPowerGen)) return null;
                Debug.Log("DSP Layout Planner site search: help quote action=link entity="+h.Entity+" poles="+h.Parts.Length+" serves="+served);
            }
            else
            {
                h.Survey=new SurfacePower.RepairSearch(power,h.Entity,h.Stand,reach,1);
            }
            return h;
        }
        // The machine first, then what stands without power around it: its
        // sorters would otherwise stay dark beside a running machine.
        private static BuildPreview[] Unpowered(PlanetFactory f,int entity,float around)
        {
            var ps=f.powerSystem;
            var at=f.entityPool[entity].pos;
            var near=new List<KeyValuePair<float,int>>();
            for(int c=1;c<ps.consumerCursor && c<ps.consumerPool.Length;c++)
            {
                var pc=ps.consumerPool[c];
                if(pc.id!=c || pc.networkId!=0 || pc.entityId<=0 || pc.entityId>=f.entityPool.Length ||
                    f.entityPool[pc.entityId].id!=pc.entityId) continue;
                float away=pc.entityId==entity ? -1 : (pc.plugPos-at).sqrMagnitude;
                if(away<=around*around) near.Add(new KeyValuePair<float,int>(away,c));
            }
            return near.OrderBy(p=>p.Key).Take(24).Select(p=>{
                var pc=ps.consumerPool[p.Value];
                var e=f.entityPool[pc.entityId];
                var item=LDB.items.Select(e.protoId);
                return new BuildPreview { item=item,desc=item.prefabDesc,lpos=pc.plugPos,lpos2=pc.plugPos,
                    lrot=e.rot,lrot2=e.rot,parameters=new int[0] };
            }).ToArray();
        }
        private static bool Suitable(int id,int mask)
        {
            if(mask==0) return id==PlanetaryFreight.Drone;
            var item=LDB.items.Select(id);
            return item!=null && item.HeatValue>0 && (item.FuelType & mask)!=0;
        }
        private static bool EnoughPower(Help h,bool log)
        {
            var net=h.Owner.Factory.powerSystem.netPool[h.Owner.Grid];
            long gap=net.energyRequired-net.energyCapacity;
            if(gap>0) h.Gap=gap;
            else if(Lacking(h)) gap=h.Gap;
            if(log) Debug.Log("DSP Layout Planner site search: help power quote grid="+h.Owner.Grid+
                " required="+net.energyRequired+" capacity="+net.energyCapacity+" gap="+gap+" planned="+h.Capacity+" J/tick");
            return gap>0 && h.Capacity*2>=gap;
        }
        private static bool RejectQuote(Help h,long tick)
        {
            h.Entity=0; h.Tick=tick; h.Survey=null; h.Parts=null;
            return false;
        }
        // The size of a power station is still being worked out.
        internal bool Quoting(string action)
        {
            Help quote;
            return help==null && quotes.TryGetValue(action,out quote) && quote.Entity!=0 && quote.Survey!=null &&
                GameMain.gameTick-quote.Tick<1800;
        }
        internal bool RequestHelp(string action,CompanionVoice.Question q,bool commit)
        {
            if(action=="build") return BuildRequest(q,commit);
            if(help!=null || action=="power" && station!=null || Escort==null && (Finished || !Running) || CannotCome()!=null || Body.factory==null ||
                Body.factory!=q.Factory || Body.package==null) return false;
            long tick=GameMain.gameTick,begin=0;
            Help quote;
            quotes.TryGetValue(action,out quote);
            try
            {
                using(new AutomationActor(Body))
                {
                    if(quote==null || quote.Owner.Factory!=q.Factory || quote.Owner.Grid!=q.Grid ||
                        tick<quote.Tick || (quote.StationChecked<0 || tick-quote.StationChecked>=300) &&
                        (tick-quote.Tick>=(quote.Entity==0 ? 3600 : 1800) ||
                        action=="power" && q.Cue=="power.spare" && quote.Owner.Cue!=q.Cue ||
                        quote.Owner.Targets!=q.Targets && (quote.Entity!=0 || q.Targets==null ||
                            quote.Owner.Targets==null || !q.Targets.SequenceEqual(quote.Owner.Targets))))
                    {
                        begin=System.Diagnostics.Stopwatch.GetTimestamp();
                        quotes[action]=quote=new Help { Owner=q,Action=action,Tick=tick };
                        quotes[action]=quote=QuoteHelp(action,q) ?? quote;
                        if(quote.Entity==0 && (action!="power" || !PlayerStock.Grown(q.Factory)))
                            Debug.Log("DSP Layout Planner site search: help quote action="+action+" refused="+refusal+" tick="+tick);
                    }
                    if(quote.StationChecked>=0 || quote.Entity==0 && action=="power" && PlayerStock.Grown(q.Factory))
                    {
                        if(commit || quote.StationChecked<0 || tick<quote.StationChecked || tick-quote.StationChecked>=300)
                        {
                            if(begin==0) begin=System.Diagnostics.Stopwatch.GetTimestamp();
                            if(!StationHelp(quote)) { quote.Station=null; return RejectQuote(quote,tick); }
                        }
                        else quote.CachedChecks++;
                        if(quote.Station==null || quote.Station!=industry.LocalRoutes.Blocks) return false;
                    }
                    else if(quote.Entity==0) return false;
                    else if(!LiveHelp(quote)) return RejectQuote(quote,tick);
                    if(quote.Survey!=null)
                    {
                        if(quote.Checked==tick) return false;
                        quote.Checked=tick;
                        if(begin==0) begin=System.Diagnostics.Stopwatch.GetTimestamp();
                        if(!quote.Survey.Advance()) return false;
                        quote.Parts=quote.Survey.Parts;
                        quote.Capacity=quote.Survey.PlannedCapacity();
                        quote.Survey=null;
                        if(quote.Capacity>0) quote.Subject=quote.Parts.First(p=>p.desc.isPowerGen).item.ID;
                        if(!EnoughPower(quote,true) && !StationHelp(quote)) return RejectQuote(quote,tick);
                    }
                    else if(action=="power" && quote.Station==null && !EnoughPower(quote,false) && !StationHelp(quote))
                        return RejectQuote(quote,tick);
                    if(quote.Item>0 && (quote.Source==null ? Unreserved(quote.Item)<=0 :
                        MallStock.LivePickupCount(q.Factory,quote.Source)<=0)) return RejectQuote(quote,tick);
                    if(commit)
                    {
                        quote.Owner=q; quote.Tick=tick; quotes.Remove(action);
                        if(quote.Station!=null)
                        {
                            if(!quote.Station.PowerAnchor(q.Grid,out quote.Entity,out quote.At)) return false;
                            station=quote;
                            station.Station.AskPower(station.Subject);
                            Debug.Log("DSP Layout Planner site search: help power station queued item="+station.Subject+
                                " checks="+station.StationChecks+" cached="+station.CachedChecks+" checked="+station.StationChecked);
                        }
                        else { help=quote; HelpLog("queued"); }
                    }
                    return true;
                }
            }
            catch(InvalidOperationException) { if(quote!=null) RejectQuote(quote,tick); return false; }
            finally
            {
                if(begin!=0)
                {
                    double ms=1000.0*(System.Diagnostics.Stopwatch.GetTimestamp()-begin)/System.Diagnostics.Stopwatch.Frequency;
                    if(ms>3) Debug.Log("DSP Layout Planner site search: help quote action="+action+" ms="+ms.ToString("F2")+
                        " result="+(quote==null || quote.Entity==0 && quote.Station==null ? "failed" : quote.Survey!=null ? "searching" : "ready"));
                }
            }
        }
        private void HelpLog(string result)
        {
            Debug.Log("DSP Layout Planner site search: help "+help.Action+" entity="+help.Entity+" result="+result+
                " n="+help.Done+" elapsed="+(GameMain.gameTick-help.Tick));
        }
        private void DelayPlanHint()
        {
            planHint=GameMain.gameTick+72000;
            Debug.Log("DSP Layout Planner site search: help build hint after="+planHint);
        }
        private void FinishHelp(string result)
        {
            if(help==null) return;
            Cleanup(()=>HelpLog(result));
            var h=help;
            if(h.Action=="build" && h.Visit==null && result!="changed") DelayPlanHint();
            if(h.Visit!=null)
            {
                using(new AutomationActor(Body))
                {
                    Cleanup(()=>h.Visit.Close(result));
                    if(result!="left") Cleanup(h.Visit.Remainder);
                    StopHandWalk();
                }
            }
            else if(result!="paused" && result!="left")
            {
                string cue,why=null;
                if(result=="done" || result=="built" || result=="loaded" || result=="changed" && h.Done>0)
                    cue=h.Action=="fuel" ? "help.done.fuel" : h.Action=="drones" ? "help.done.drones" :
                        h.Action=="link" ? "help.done.link" : "help.done.power";
                else if(result=="changed") cue="help.gone";
                else
                {
                    cue="help.fail";
                    why=result=="empty" ? (h.Action=="fuel" ? "쓸 수 있는 연료가 없어" : "남는 드론이 없어") :
                        result=="queued timeout" || result=="limit" ? "하던 일이 길어졌어" : result=="timeout" ? "시간이 너무 걸렸어" :
                        result=="interrupted" ? "하던 작업이 끊겼어" : result=="link" ? "전력망이 안 이어졌어" :
                        result=="stock" ? "자재가 모자라" : result=="target" ? "연결할 설비가 바뀌었어" :
                        result=="gap" ? "필요한 발전량이 달라졌어" : "작업이 막혔어";
                    if(h.Done>0) why="발전기 "+h.Done+"대는 채웠는데 "+why;
                }
                CompanionNews.Report(cue,h.Subject,h.Done,0,why);
            }
            if(helping && h.Visit==null) StopHandWalk();
            if(helping && industry.LocalRoutes.Blocks!=null) industry.LocalRoutes.Blocks.HoldClock(GameMain.gameTick-h.Tick);
            var old=helpBuild;
            help=null; helpBuild=null; helping=false;
            if(old!=null) Cleanup(old.Dispose);
        }
        private bool HelpBoundary()
        {
            if(delivering || orderSupply!=null || recovering && job!=null || !Support.CanPrioritizeDelivery ||
                !AutoBuilder.CanStartSurfaceOrder(Body) || Body.mecha.forge.tasks.Count!=0 ||
                industry.LocalRoutes.Busy || industry.LocalRoutes.Blocks!=null && industry.LocalRoutes.Blocks.Repairing) return false;
            if(!watch.CanHelp()) return false;
            var blocks=industry.LocalRoutes.Blocks;
            if(blocks!=null && blocks.Buyer!=null && blocks.Buyer.TradeActive &&
                (blocks.Buyer.HasCommittedConstruction || !blocks.Buyer.CanPauseForDelivery)) return false;
            var campaign=job as DysonResearch;
            return campaign==null || campaign.HelpBoundary();
        }
        private static bool NextGenerator(Help h)
        {
            var pool=h.Owner.Factory.entityPool;
            while(++h.Index<h.Owner.Targets.Length)
            {
                h.Entity=h.Owner.Targets[h.Index];
                if(pool==null || h.Entity<=0 || h.Entity>=pool.Length) continue;
                h.At=pool[h.Entity].pos;
                if(!LiveHelp(h)) continue;
                h.Subject=pool[h.Entity].protoId;
                return true;
            }
            return false;
        }
        private static bool Connected(Help h)
        {
            var f=h.Owner.Factory;
            var ps=f.powerSystem;
            if(f.entityPool==null || h.Entity>=f.entityPool.Length || ps==null || ps.consumerPool==null) return false;
            var e=f.entityPool[h.Entity];
            int c=e.powerConId;
            return e.id==h.Entity && e.protoId==h.Subject && e.pos==h.At && c>0 && c<ps.consumerPool.Length &&
                ps.consumerPool[c].entityId==e.id && ps.consumerPool[c].networkId>0;
        }
        private void AdvanceStation(long tick)
        {
            var h=station;
            if(tick<h.Tick || tick-h.Tick>=432000) { FinishStation("timeout"); return; }
            if(Finished || !SphereOrder) { FinishStation("ended"); return; }
            int result=h.Station==null ? h.Done : h.Station.PowerResult;
            if(result>0) { h.Subject=result; FinishStation("built"); return; }
            if(result<0) { FinishStation("unavailable"); return; }
            var current=industry.LocalRoutes.Blocks;
            if(h.Resuming && industry.LocalRoutes.PendingRecord!=null) return;
            if(current!=null && current==h.Station) return;
            // Only the controller holding this request's ticket may resume it.
            if(!h.Resuming || current==null || current.PowerTicket!=h.Tick+1)
            { FinishStation("replaced"); return; }
            h.Resuming=false;
            h.Station=current;
            if(!current.ResumePower(h.Subject,h.Entity,h.At)) { FinishStation("replaced"); return; }
            Debug.Log("DSP Layout Planner site search: help power station resumed elapsed="+(tick-h.Tick));
        }
        private void FinishStation(string result)
        {
            var h=station;
            if(h==null) return;
            station=null;
            if(h.Station!=null) h.Station.CancelPower();
            Debug.Log("DSP Layout Planner site search: help power station result="+result+" elapsed="+
                (GameMain.gameTick-h.Tick)+" item="+h.Subject);
            if(result=="built") CompanionNews.Tell("help.done.power",h.Subject,8);
            else CompanionNews.Report("help.fail",h.Subject,0,0,result=="timeout" ? "두 시간이 지났어" :
                result=="ended" ? "공장 건설 작업이 끝났어" : result=="replaced" ? "공장 건설 계획이 바뀌었어" :
                "지금은 발전소를 더 지을 수 없어");
        }
        private bool AdvanceHelp(long tick)
        {
            if(help==null) return false;
            try
            {
                var h=help;
                if(Body.factory!=h.Owner.Factory || World.localPlanet!=Body.planetData)
                { FinishHelp("left"); return false; }
                if(h.Action=="build") return AdvanceBuild(h,tick);
                if(tick-h.Tick>=(helping ? 18000 : 72000))
                { FinishHelp(helping ? "timeout" : "queued timeout"); return false; }
                // Time in which another duty held the body does not count.
                if(h.Short>0 && h.Seen>0 && tick-h.Seen>60) h.Short+=tick-h.Seen;
                h.Seen=tick;
                if((helpBuild==null || !helpBuild.HasCommittedConstruction) && !LiveHelp(h))
                {
                    if(h.Action!="fuel" || !NextGenerator(h))
                    {
                        FinishHelp(h.Action=="power" && Lacking(h) ? "target" : "changed");
                        return false;
                    }
                    if(helping) StopHandWalk();
                }
                if(!helping)
                {
                    if(!HelpBoundary()) return false;
                    if(h.Action=="power" && !EnoughPower(h,false))
                    {
                        var net=h.Owner.Factory.powerSystem.netPool[h.Owner.Grid];
                        FinishHelp(net.energyRequired>net.energyCapacity ? "gap" : "changed");
                        return false;
                    }
                    HelpLog("started");
                    helping=true; h.Tick=tick; escortRetry=handCheck=0;
                    if(h.Parts!=null)
                        helpBuild=new AutoBuilder(h.Parts,h.Stand,"전력망 지원",FactoryStock.In(Body.factory),1);
                }
                if(helpBuild!=null)
                {
                    helpBuild.Tick();
                    if(helpBuild.Complete)
                    {
                        foreach(var part in h.Parts) helpBuild.GetBuiltEntity(part);
                        FinishHelp(h.Action=="link" && !Connected(h) ? "link" : "built");
                    }
                    return true;
                }
                var f=Body.factory;
                if(h.Source!=null && (h.Source.Entity<=0 || h.Source.Entity>=f.entityPool.Length ||
                    f.entityPool[h.Source.Entity].id!=h.Source.Entity))
                { FinishHelp("empty"); return true; }
                Vector3 point=h.Source==null ? h.At : f.entityPool[h.Source.Entity].pos;
                if((point-Body.position).sqrMagnitude>64) { WalkNear(point,5,7.5f,tick); return true; }
                StopHandWalk();
                if(h.Source!=null)
                {
                    if(MallStock.Take(Body,h.Source,h.Amount)<=0) { FinishHelp("empty"); return true; }
                    h.Source=null;
                    return true;
                }
                var e=f.entityPool[h.Entity];
                int count=Math.Min(10,Unreserved(h.Item));
                if(count<=0) { FinishHelp("empty"); return true; }
                if(h.Action=="drones")
                {
                    var hub=f.transport.stationPool[e.stationId];
                    h.Done=PlanetaryFreight.DeliverDrones(Body,hub,count);
                    FinishHelp(h.Done>0 ? "loaded" : "empty");
                    return true;
                }
                int inc;
                count=Body.package.TakeItem(h.Item,count,out inc);
                if(count<=0) { FinishHelp("empty"); return true; }
                f.powerSystem.genPool[e.powerGenId].SetNewFuel(h.Item,(short)count,(short)inc);
                h.Done++;
                HelpLog("loaded");
                FactoryStock.Changed(f);
                if(!NextGenerator(h)) FinishHelp("done");
                else if(Unreserved(h.Item)<=0) FinishHelp("empty");
                return true;
            }
            catch(Exception ex) { FinishHelp(ex is SupplyShortage || ex is LocalSupplyNeeded ? "stock" : "blocked"); Debug.LogWarning(ex); return true; }
        }

        private void StopHandWalk()
        {
            var walk=handWalk;
            handWalk=null;
            if(walk!=null) Cleanup(walk.Dispose);
        }

        private void WaitForPlayer()
        {
            StopHandWalk();
            if(!handFar) CompanionNews.Tell("hand.far",Target,Quantity-delivered);
            handFar=true;
            Status="물품 전달 대기 · 같은 행성에 착륙해 주세요.";
        }

        private bool HandOver(long tick)
        {
            var human=World.mainPlayer;
            if(human==null || !human.isAlive || human==Body || Body.planetData==null ||
                human.planetData!=Body.planetData || human.sailing || human.position.sqrMagnitude<1)
            { WaitForPlayer(); return false; }
            handFar=false;
            if(Body.movementState!=EMovementState.Walk || !Body.controller.actionWalk.isGrounded) return false;
            Vector3 below=human.position.normalized*Body.planetData.realRadius;
            if(SurfaceGround.ArcLength(Body.planetData,Body.position,below)>8)
            {
                Status="물품을 건네러 걸어갑니다.";
                if(tick>=handCheck)
                {
                    handCheck=tick+180;
                    if((handTarget-below).sqrMagnitude>16) StopHandWalk();
                }
                if(handWalk==null)
                {
                    handTarget=below;
                    Vector3 ground;
                    if(SurfaceGround.TryWalkPoint(Body.planetData,below,out ground)) handTarget=ground;
                    handCheck=tick+180;
                    float arc=SurfaceGround.ArcLength(Body.planetData,Body.position,handTarget);
                    var toward=arc>100 ? Vector3.Slerp(Body.position,handTarget,80f/arc) : handTarget;
                    handWalk=SurfaceWalk.BeginApproach(Body,toward,5);
                }
                try
                {
                    if(handWalk.Travelling) throw new SurfaceRouteUnavailable("걸어갈 길을 확인합니다.");
                    if(!handWalk.Advance(tick)) StopHandWalk();
                }
                catch(SurfaceRouteUnavailable)
                {
                    StopHandWalk();
                    Status="물품 전달 대기 · 걸어서 갈 수 있는 곳으로 와 주세요.";
                    nextSupplyCheck=tick+180;
                }
                return false;
            }
            StopHandWalk();
            if(Math.Abs(human.position.magnitude-Body.position.magnitude)>20)
            { Status="물품 전달을 위해 고도를 낮추세요."; return false; }
            if(tick<handRetry || human.package==null || Body.package==null) return false;
            if(Body.package.GetItemCount(Target)<Quantity-delivered)
            { delivering=false; return false; }
            int moved=Transfer(human,Quantity-delivered);
            if(moved>0)
            {
                delivered+=moved;
                CompanionNews.Tell("hand.over",Target,moved);
                if(delivered==Quantity)
                {
                    delivering=false;
                    Status=LayoutPlanner.ItemName(Target)+" "+Quantity+"개 전달";
                    return true;
                }
            }
            if(!handFull) CompanionNews.Tell("hand.full",Target,Quantity-delivered);
            handFull=true;
            handRetry=tick+600;
            Status="가방에 자리를 비워 주세요. 10초 뒤에 다시 건넵니다.";
            return false;
        }

        private int Transfer(Player human,int count)
        {
            return MoveStack(human,false,false,Target,count,true);
        }

        // Quote with the native stacking rules on a copy. This also caps partial
        // hand gifts before splitting proliferator points on the real stack.
        internal static int Room(StorageComponent dst,int item,int count,bool reserve)
        {
            if(count<=0 || dst==null || dst.grids==null || dst.size<=0) return 0;
            var probe=new StorageComponent(dst.size) { bans=dst.bans,type=dst.type };
            try
            {
                int low=0,high=count;
                while(low<high)
                {
                    int n=high-(high-low)/2,left;
                    Array.Copy(dst.grids,probe.grids,dst.size);
                    int accepted=probe.AddItemStacked(item,n,0,out left);
                    int free=0;
                    if(reserve) for(int i=0;i<dst.size;i++) if(probe.grids[i].count==0) free++;
                    if(reserve && free*5<dst.size) high=n-1;
                    else if(accepted<n) high=accepted;
                    else low=n;
                }
                return low;
            }
            finally { probe.Free(); }
        }
        internal int Available(int item)
        {
            if(Body==null) return 0;
            using(new AutomationActor(Body))
                return Math.Max(0,Unreserved(item)-(help!=null && item==help.Item ? help.Amount : 0));
        }
        private int Unreserved(int item)
        {
            if(Body==null || Body.package==null || item<=0 || item==1099) return 0;
            int held=Body.package.GetItemCount(item);
            int keep=!Finished && Goal==CompanionGoal.Supply && item==Target ? Quantity-delivered : 0;
            if(Waiting && item==WaitingItem) keep=held;
            int parked;
            if(escortReserve.TryGetValue(item,out parked)) keep=Math.Max(keep,parked);
            keep=Math.Max(keep,watch.TradeReserve(item));
            keep=Math.Max(keep,RemoteProject.KitReserve(Body,item));
            var blocks=industry.LocalRoutes.Blocks;
            if(blocks!=null && blocks.Buyer!=null && blocks.Buyer.TradeActive)
                keep=Math.Max(keep,blocks.Buyer.TradeReserve(item));
            if(helpBuild!=null) keep=Math.Max(keep,helpBuild.TradeReserve(item));
            return Math.Max(0,Math.Min(held-keep,RemoteIndustry.Spendable(Body,item)));
        }
        internal int Exchange(Player human,bool give,bool hand,int item,int count)
        {
            return MoveStack(human,give,hand,item,count,false);
        }
        private int MoveStack(Player human,bool give,bool hand,int item,int count,bool delivery)
        {
            if(Body==null || human==null || human==Body || !human.isAlive || !Body.isAlive ||
                human.planetData==null || Body.planetData!=human.planetData || human.sailing || Body.sailing ||
                Trip!=null || Offscreen || (Body.position-human.position).sqrMagnitude>900 ||
                human.package==null || Body.package==null || human.package==Body.package ||
                item<=0 || item==1099 || count<=0 || hand && (!give || human.inhandItemId!=item)) return 0;
            var src=give ? human.package : Body.package;
            var dst=give ? Body.package : human.package;
            if(!give && !delivery) count=Math.Min(count,Available(item));
            return MovePaid(src,dst,hand ? human : null,item,count,give);
        }
        private static int MovePaid(StorageComponent src,StorageComponent dst,Player human,int item,int count,bool give)
        {
            if(src==dst || src.grids==null || dst.grids==null || count<=0) return 0;
            bool hand=human!=null;
            int a,b,id=item;
            int from=hand ? human.inhandItemCount : src.GetItemCount(id);
            if(hand) a=human.inhandItemInc; else src.GetItemCount(id,out a);
            int to=dst.GetItemCount(id,out b);
            count=Room(dst,item,Math.Min(count,from),give);
            if(count<=0) return 0;
            var before=(StorageComponent.GRID[])src.grids.Clone();
            var destBefore=(StorageComponent.GRID[])dst.grids.Clone();
            try
            {
                int inc,left,right,unused;
                if(hand)
                {
                    human.UseHandItems(count,out inc); // Native return is zero when the entire stack was used.
                    if(human.inhandItemCount==0) human.SetHandItemId_Unsafe(0);
                }
                else src.TakeTailItems(ref id,ref count,out inc);
                if(id!=item || count<=0 || dst.AddItemStacked(id,count,inc,out unused)!=count || unused!=0)
                    throw new InvalidOperationException("가방에 빈 공간이 부족합니다.");
                int after=src.GetItemCount(item,out left);
                if(hand) { after=human.inhandItemCount; left=human.inhandItemInc; }
                if(after!=from-count || dst.GetItemCount(item,out right)!=to+count || left!=a-inc || right!=b+inc)
                    throw new InvalidOperationException("수량 또는 증식제 포인트가 변경되어 전달을 취소했습니다.");
                return count;
            }
            catch
            {
                Array.Copy(before,src.grids,before.Length);
                Array.Copy(destBefore,dst.grids,destBefore.Length);
                if(hand)
                {
                    human.SetHandItemId_Unsafe(item);
                    human.SetHandItemCount_Unsafe(from);
                    human.SetHandItemInc_Unsafe(a);
                }
                throw;
            }
        }

        // Both the planner and the native mecha lab consult the human's research
        // supply switch. Give this synchronous tick its own switch and restore
        // the human's setting on every exit, including failed construction.
        private struct StudyScope : IDisposable
        {
            private readonly Companion npc;
            private readonly bool previous;
            internal StudyScope(Companion npc)
            {
                this.npc = AutomationActor.Current == npc.Body ? null : npc;
                previous = npc.World.history.autoManageLabItems;
                if (this.npc != null) npc.World.history.autoManageLabItems = npc.autoSupply;
            }
            public void Dispose()
            {
                if (npc == null) return;
                npc.autoSupply = npc.World.history.autoManageLabItems;
                npc.World.history.autoManageLabItems = previous;
            }
        }

        private void SyncUpgrades(Mecha human)
        {
            var mecha = Body.mecha;
            mecha.coreEnergyCap = human.coreEnergyCap;
            mecha.corePowerGen = human.corePowerGen;
            mecha.reactorPowerGen = human.reactorPowerGen;
            mecha.miningSpeed = human.miningSpeed;
            mecha.replicateSpeed = human.replicateSpeed;
            mecha.walkSpeed = human.walkSpeed;
            mecha.buildArea = human.buildArea;
            mecha.thrusterLevel = human.thrusterLevel;
            mecha.maxSailSpeed = human.maxSailSpeed;
            var fleet = human.constructionModule;
            if (fleet != null && mecha.constructionModule != null && mecha.constructionModule.droneCount < fleet.droneCount)
            {
                int added = fleet.droneCount - mecha.constructionModule.droneCount;
                mecha.constructionModule.droneCount += added;
                mecha.constructionModule.droneAliveCount += added;
                mecha.constructionModule.droneIdleCount += added;
            }
            if (Body.package.size < World.mainPlayer.package.size) Body.package.SetSize(World.mainPlayer.package.size);
        }

        private void MoveToOrder()
        {
            var here = Body.position;
            var next = GroundStep(Body);
            Vector3 direction = Vector3.ProjectOnPlane(next - here, next.normalized);
            if (direction.sqrMagnitude > 0.000001f)
                Body.transform.localRotation = Quaternion.LookRotation(direction, next.normalized);
            Body.position = next;
            Body.controller.actionWalk.moveVelocity = (next - here) * 60;
            UpdatePose();
        }

        internal static Vector3 GroundStep(Player worker)
        {
            var here = worker.position;
            var order = worker.currentOrder;
            if (order == null || order.targetReached || order.type != EOrderType.Move && order.type != EOrderType.Mine) return here;
            if(worker==AutomationActor.Current && CompanionTransit.On(worker.planetData))
                return CompanionTransit.Step(worker,order.target);
            Vector3 next = Vector3.MoveTowards(here, order.target, worker.mecha.walkSpeed / 60f);
            Vector3 ground, origin;
            if (!SurfaceGround.TryWalkPoint(worker.planetData, next, out ground))
            {
                if(SurfaceGround.TryWalkPoint(worker.planetData, here, out origin))
                {
                    if(order.type!=EOrderType.Move || !SurfaceGround.TrySlideStep(worker.planetData,here,next,out ground))
                        return here;
                }
                else if(!SurfaceGround.TryDry(worker.planetData,next,out ground)) return here;
            }
            if ((ground - here).sqrMagnitude < 0.000001f) return here;
            return Vector3.Lerp(here, ground, worker.mecha.UseEnergy(worker.mecha.walkPower / 60));
        }

        private void UpdatePose()
        {
            var planet = Body.planetData;
            var here = Body.position;
            if (Body.movementState == EMovementState.Walk) position = here;
            Body.uPosition = planet.uPosition + Maths.QRotateLF(planet.runtimeRotation, here);
            Body.uRotation = planet.runtimeRotation * Body.transform.localRotation;
        }

        private byte[] ExportBody()
        {
            if (Body == null) return stored;
            using (var stream = new MemoryStream())
            using (var writer = new BinaryWriter(stream))
            {
                Body.Export(writer);
                return stream.ToArray();
            }
        }

        private static byte[] Encode(Action<BinaryWriter> write)
        {
            using(var buffer=new MemoryStream())
            using(var w=new BinaryWriter(buffer)) { write(w); return buffer.ToArray(); }
        }

        private PlanetFactory FactoryAt(int id)
        {
            var p=World==null || World.galaxy==null ? null : World.galaxy.PlanetById(id);
            return p==null ? null : p.factory;
        }

        private void RestorePurposes()
        {
            if(loadedPurposes==null) return;
            ConstructionRecovery.LoadPurposes(World,loadedPurposes);
            loadedPurposes=null;
        }
        private BlockRecord SaveBlocks(int home)
        {
            var saved=industry.LocalRoutes.PendingRecord;
            if(saved!=null && saved.I[0]!=home)
            {
                if(saved.I[1]!=0) otherHomes[saved.I[0]]=saved;
                saved=null;
            }
            if(saved==null && SphereOrder && industry.LocalRoutes.PendingRecord==null) try { saved=industry.LocalRoutes.Snapshot(industry,home); }
            catch(Exception ex) { CampaignSave.Warn("blocks",ex); }
            if(saved==null) saved=new BlockRecord { Key="blocks2",I=new[]{home,0,0},D=new[]{industry.GreenReceipt} };
            var root=new BlockRecord { Key=saved.Key,I=new[]{home,saved.I[1],saved.I[2],ReturnsToSphere ? 1 : 0},
                T=planHint>GameMain.gameTick ? new[]{industry.Epoch,planHint} : new[]{industry.Epoch},D=saved.D,S=saved.S,Bytes=saved.Bytes };
            root.Children.AddRange(saved.Children.Where(c=>c.Key!="aside" && c.Key!="pauses" &&
                c.Key!="band" && c.Key!="delivery" && c.Key!="awayPaid" && c.Key!="follow" &&
                c.Key!="purpose" && c.Key!="otherHome"));
            root.Section("purpose",r=>{ RestorePurposes(); ConstructionRecovery.SavePurposes(World,r); });
            foreach(var pair in otherHomes.Where(p=>p.Key!=home))
            {
                try
                {
                    var old=pair.Value.Copy();
                    var f=FactoryAt(pair.Key);
                    if(f!=null) try { FactoryStock.MergePaid(f,old,true); }
                    catch(Exception ex) { CampaignSave.Warn("other marks",ex); }
                    var bytes=old.Checked();
                    root.Add("otherHome",pair.Key).Bytes=bytes;
                }
                catch(Exception ex) { CampaignSave.Warn("other home",ex); }
            }
            var launch=SphereOrder ? industry.Launch : industry.SetAside;
            if(launch!=null && launch.Persistent) root.Section("band",r=>launch.SaveBand(r));
            if(!SphereOrder || saved.I[1]==0 || saved==industry.LocalRoutes.PendingRecord) try
            {
                var f=FactoryAt(home);
                if(f!=null)
                {
                    FactoryStock.MergePaid(f,root,saved==industry.LocalRoutes.PendingRecord);
                }
            }
            catch(Exception ex) { CampaignSave.Warn("marks",ex); }
            if(!SphereOrder && home!=Planet) try
            {
                var local=FactoryAt(Planet);
                if(local!=null) root.Section("local marks",r=>FactoryStock.SavePaid(local,r.Add("awayPaid",Planet)));
            }
            catch(Exception ex) { CampaignSave.Warn("local marks",ex); }
            if(!SphereOrder)
            {
                try
                {
                    var aside=industry.SetAside;
                    if(aside!=null && aside.Persistent)
                    {
                        var bytes=Encode(aside.Write);
                        root.Add("aside").Bytes=bytes;
                    }
                }
                catch(Exception ex) { CampaignSave.Warn("aside",ex); }
                try
                {
                    var waits=industry.WritePauses(home);
                    if(waits!=null) root.Add("pauses").Bytes=Encode(w=>{ w.Write(waits.Length); w.Write(waits); });
                }
                catch(Exception ex) { CampaignSave.Warn("pauses",ex); }
            }
            if(Goal==CompanionGoal.Supply && !Finished && (delivering || delivered>0))
                root.Add("delivery",delivered,delivering ? 1 : 0);
            if(Following) root.Add("follow",fromPlanet,toPlanet).D=new[]{legTicks,legPaid,legEnergy};
            var rows=root.Get("blocks");
            if(station!=null && Running && SphereOrder && !Finished)
            {
                var h=station;
                int result=h.Station==null ? h.Done : h.Station.PowerResult;
                if(rows!=null)
                {
                    // Pending snapshots also serve later saves. Keep the promise on this copy only.
                    var copy=rows.Copy();
                    root.Children[root.Children.IndexOf(rows)]=copy;
                    var request=copy.Add("powerHelp",h.Subject,h.Entity,result);
                    request.D=new double[]{h.At.x,h.At.y,h.At.z};
                    request.T=new[]{h.Tick};
                }
                else root.Add("powerInterrupted",h.Subject);
            }
            else if(interruptedPower>0) root.Add("powerInterrupted",interruptedPower);
            return root;
        }

        private void ReadBlocks(BlockRecord root)
        {
            if(root==null || root.I.Length<3 || root.I[0]<=0 || SphereOrder && root.I[0]!=Planet) return;
            int home=root.I[0];
            var bookTime=System.Diagnostics.Stopwatch.StartNew();
            loadedPurposes=root;
            foreach(var a in root.All("otherHome"))
            {
                try
                {
                    var saved=BlockRecord.Unpack(a.Bytes);
                    if(saved.I.Length>=3 && saved.I[0]>0 && saved.I[0]!=home) otherHomes[saved.I[0]]=saved;
                }
                catch(Exception ex) { CampaignSave.Warn("other home",ex); }
            }
            root.Children.RemoveAll(c=>c.Key=="otherHome");
            // Older records keep this mark after a finished repair, and such a mine would never be mended again.
            // Only a loaded save clears it. The books themselves are read again after every pause and landing.
            foreach(var claim in root.All("claim"))
                if(claim.I.Length>4 && claim.Get("windBlocked")==null) claim.I[4]=0;
            var rows=root.Get("blocks");
            var request=rows==null ? null : rows.Get("powerHelp");
            if(request!=null)
            {
                rows.Children.Remove(request);
                if(Running && SphereOrder && !Finished && request.I.Length==3 && request.T.Length==1 &&
                    request.D.Length==3 && (request.I[0]==2204 || request.I[0]==2211) && request.I[1]>0 &&
                    request.T[0]>=0 && (request.I[2]==0 || request.I[2]==-1 || request.I[2]==2204 || request.I[2]==2211))
                    station=new Help { Action="power",Subject=request.I[0],Entity=request.I[1],At=request.Point(),
                        Tick=request.T[0],Done=request.I[2],Resuming=true };
            }
            var interrupted=root.Get("powerInterrupted");
            if(interrupted!=null && interrupted.I.Length==1 && station==null) interruptedPower=interrupted.I[0];
            root.Children.RemoveAll(c=>c.Key=="powerInterrupted");
            industry.LocalRoutes.PendingRecord=root;
            if(root.T.Length>0 && root.T[0]>=0 && root.T[0]<=GameMain.gameTick) industry.Epoch=root.T[0];
            if(root.T.Length>1 && root.T[1]>GameMain.gameTick && root.T[1]<=GameMain.gameTick+72000) planHint=root.T[1];
            var route=SphereOrder && !Finished ? null : root.Get("follow");
            if(route!=null && route.I!=null && route.D!=null && route.I.Length==2 && route.D.Length==3 && route.I[0]>0 && route.I[1]>0 &&
                route.D[0]>=route.D[1] && route.D[1]>=0 && route.D[2]>=0 && !double.IsInfinity(route.D[0]+route.D[2]) &&
                (route.D[0]==0 || route.D[2]>0))
            {
                fromPlanet=route.I[0]; toPlanet=route.I[1];
                legTicks=route.D[0]; legPaid=route.D[1]; legEnergy=route.D[2];
            }
            if(SphereOrder)
            {
                if(industry.Launch!=null) industry.Launch.LoadBand(root.Get("band"));
                return;
            }
            var delivery=root.Get("delivery");
            if(Goal==CompanionGoal.Supply && !Finished && delivery!=null)
            {
                if(delivery.I.Length==2 && delivery.I[0]>=0 && delivery.I[0]<Quantity)
                { delivered=delivery.I[0]; delivering=delivery.I[1]==1; }
                else BlockRecord.Drop("delivery");
            }
            if(root.I.Length>3 && root.I[3]==1) sphereBase=home;
            try
            {
                var f=FactoryAt(home);
                if(f!=null) FactoryStock.LoadPaid(f,root);
                PlanetaryFreight.PendingBooks(f,root,bookTime);
            }
            catch(Exception ex) { CampaignSave.Warn("marks",ex); }
            var away=root.Get("awayPaid");
            if(away!=null && away.I.Length==1 && away.I[0]==Planet) try
            {
                var local=FactoryAt(Planet);
                if(local!=null) FactoryStock.LoadPaid(local,away);
            }
            catch(Exception ex) { CampaignSave.Warn("local marks",ex); }
            var aside=root.Get("aside");
            if(aside!=null && ReturnsToSphere) try
            {
                using(var r=new BinaryReader(new MemoryStream(aside.Bytes,false)))
                    industry.SetAside=LaunchContext.Read(r,home);
                industry.SetAside.LoadBand(root.Get("band"));
            }
            catch(Exception ex) { CampaignSave.Warn("aside",ex); }
            var waits=root.Get("pauses");
            if(waits!=null) try
            {
                using(var r=new BinaryReader(new MemoryStream(waits.Bytes,false))) industry.ReadPauses(r,home);
            }
            catch(Exception ex) { CampaignSave.Warn("pauses",ex); }
        }

        internal byte[] Save(byte[] campaign)
        {
            var body = ExportBody() ?? new byte[0];
            using (var stream = new MemoryStream())
            using (var writer = new BinaryWriter(stream))
            {
                var launch=industry.Launch;
                int planet=Planet;
                byte[] receipts=null,waits=null,blocks=null,checksum=null,core;
                if(SphereOrder && launch!=null && launch.Persistent) try
                {
                    planet=launch.SaveHome(World,Planet,Pinned);
                    receipts=Encode(launch.Write);
                }
                catch(Exception ex) { CampaignSave.Warn("launch",ex); }
                bool pinned=receipts!=null;
                byte version;
                try
                {
                    version=industry.LocalRoutes.HasClaims ? (byte)12 : pinned ? (byte)11 : industry.SaveVersion;
                    core=Encode(w=>industry.WriteChecked(w,version));
                }
                catch(Exception ex)
                {
                    CampaignSave.Warn("industry",ex);
                    version=pinned ? (byte)11 : (byte)8;
                    core=Encode(w=>new RemoteIndustry().WriteChecked(w,version));
                }
                if(SphereOrder) try { waits=industry.WritePauses(planet); }
                catch(Exception ex) { CampaignSave.Warn("pauses",ex); }
                try
                {
                    var saved=SaveBlocks(ReturnsToSphere ? sphereBase : planet);
                    if(help!=null && help.Action=="power")
                    {
                        // ConstructionRecovery takes over a resumable repair or a fully issued one.
                        var repair=helpBuild==null ? null : helpBuild.ConstructionWork;
                        if(campaign==null || campaign.Length==0 || repair==null || repair.Retiring || repair.Invalidated ||
                            !repair.Resume && (repair.Issued==null || !repair.Issued.All(v=>v)))
                            saved.Add("powerInterrupted",help.Subject);
                    }
                    // Without any order or paid part the plain record is complete.
                    bool plain=saved.Children.Count==0 && saved.I.Skip(1).All(v=>v==0) && saved.T.All(v=>v==0) && saved.D.All(v=>v==0);
                    try { if(!plain) blocks=saved.Checked(); }
                    catch(Exception ex)
                    {
                        CampaignSave.Warn("blocks",ex);
                        // Try the standing rows and their proofs before dropping anything permanent.
                        var rows=saved.Get("blocks");
                        if(rows!=null)
                        {
                            var copy=rows.Copy();
                            copy.Children.RemoveAll(c=>c.Key=="work" || c.Key=="imports" || c.Key=="economy" || c.Key=="production");
                            saved.Children[saved.Children.IndexOf(rows)]=copy;
                        }
                        saved.Children.RemoveAll(c=>c.Key=="bench" || c.Key=="study" || c.Key=="flights");
                        try { blocks=saved.Checked(); }
                        catch(Exception)
                        {
                            saved.Children.RemoveAll(c=>c.Key!="blocks" && c.Key!="paid" && c.Key!="removedPart" && c.Key!="hub");
                            blocks=saved.Checked();
                        }
                    }
                    if(blocks!=null) checksum=BlockRecord.Digest(blocks);
                }
                catch(Exception ex) { blocks=null; CampaignSave.Warn("blocks",ex); }
                writer.Write(SaveTag);
                if(blocks!=null)
                {
                    writer.Write((byte)14);
                    writer.Write(blocks.Length); writer.Write(~blocks.Length); writer.Write(blocks.Length);
                    writer.Write(checksum); writer.Write(blocks);
                }
                int inner=(int)stream.Position;
                if (waits!=null) writer.Write((byte)13);
                writer.Write(version); writer.Write(planet); writer.Write(Running); writer.Write(autoSupply);
                writer.Write(position.x); writer.Write(position.y); writer.Write(position.z);
                writer.Write(body.Length); writer.Write(body);
                writer.Write(awaitingLanding);
                writer.Write(RemoteFinish);
                writer.Write((byte)Goal); writer.Write(Target); writer.Write(Quantity); writer.Write(Finished);
                writer.Write(SphereOrder);
                writer.Write(core);
                if (version==12) writer.Write(pinned);
                if (pinned) writer.Write(receipts);
                if (waits!=null) { writer.Write(waits.Length); writer.Write(waits); }
                if (campaign != null) writer.Write(campaign);
                if(blocks!=null && stream.Length-inner>1024) try
                {
                    var raw=stream.ToArray();
                    var zipped=BlockRecord.PackInner(raw.Skip(inner).ToArray());
                    if(zipped!=null && inner+1+zipped.Length<raw.Length)
                        return raw.Take(inner).Concat(new byte[]{0}).Concat(zipped).ToArray();
                }
                catch(Exception ex) { BlockRecord.Drop("compression "+ex.Message); }
                return stream.ToArray();
            }
        }

        internal static Companion Read(GameData game, ref byte[] record)
        {
            if (record == null || record.Length == 0 || record[0] != SaveTag) return null;
            using (var reader = new BinaryReader(new MemoryStream(record, false)))
            {
                reader.ReadByte();
                int version = reader.ReadByte();
                BlockRecord blocks=null;
                if(version==14)
                {
                    int a=reader.ReadInt32(),b=~reader.ReadInt32(),c=reader.ReadInt32();
                    int size=a==b || a==c ? a : b;
                    if(size<0 || size>reader.BaseStream.Length-reader.BaseStream.Position-33) throw new InvalidDataException("block length");
                    var sum=reader.ReadBytes(32);
                    var packed=reader.ReadBytes(size);
                    try
                    {
                        if(a!=b || b!=c || !BlockRecord.Digest(packed).SequenceEqual(sum))
                            throw new InvalidDataException("block checksum");
                        blocks=BlockRecord.Unpack(packed);
                    }
                    catch(Exception ex) { CampaignSave.Warn("blocks",ex); }
                    version=reader.ReadByte();
                    if(version==0)
                    {
                        byte[] unpacked=BlockRecord.InflateInner(reader.ReadBytes((int)(reader.BaseStream.Length-reader.BaseStream.Position)));
                        if(unpacked.Length==0 || unpacked[0]<1 || unpacked[0]>13) throw new InvalidDataException("inner version");
                        var legacy=new[]{(byte)SaveTag}.Concat(unpacked).ToArray();
                        var restored=Read(game,ref legacy);
                        if(restored==null) return null;
                        record=legacy;
                        restored.ReadBlocks(blocks);
                        return restored;
                    }
                }
                bool waits=version==13;
                if (waits && (version=reader.ReadByte())<8) throw new InvalidDataException("Invalid inner campaign version");
                if (version < 1 || version > 12) throw new InvalidDataException("지원되지 않는 동료 저장 버전입니다.");
                int planet = reader.ReadInt32();
                bool running = reader.ReadBoolean();
                bool supply = reader.ReadBoolean();
                var stand = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                int length = reader.ReadInt32();
                if (planet <= 0 || length < 0 || length > reader.BaseStream.Length - reader.BaseStream.Position)
                    throw new InvalidDataException("동료 저장 데이터가 손상되었습니다.");
                var result = new Companion(game, planet, stand) { Running = running, autoSupply = supply,
                    Status = running ? "저장된 자동 플레이 재개 중" : "작업을 일시 정지했습니다.",
                    stored = length == 0 ? null : reader.ReadBytes(length) };
                result.awaitingLanding = version >= 2 && reader.ReadBoolean();
                result.RemoteFinish = version >= 2 && reader.ReadBoolean();
                if (version >= 3)
                {
                    result.Goal = (CompanionGoal)reader.ReadByte();
                    result.Target = reader.ReadInt32();
                    result.Quantity = reader.ReadInt32();
                    result.Finished = reader.ReadBoolean();
                    if (result.Goal > CompanionGoal.Supply || result.Target < 0 || result.Quantity < 0 || result.Quantity > 100000)
                        throw new InvalidDataException("저장된 동료 목표가 올바르지 않습니다.");
                    if (result.Finished) { result.Running = false; result.Status = "목표 완료"; }
                }
                if (version >= 4)
                {
                    result.SphereOrder=reader.ReadBoolean();
                    if (result.SphereOrder && result.Goal!=CompanionGoal.Automatic)
                        throw new InvalidDataException("저장된 원격 건설 명령을 확인하세요.");
                    try
                    {
                        result.industry.Read(reader,version);
                        if (version==11 || version==12 && reader.ReadBoolean())
                        {
                            if (!result.SphereOrder) throw new InvalidDataException("No sphere order for launcher receipts");
                            result.industry.Launch=LaunchContext.Read(reader,planet);
                        }
                        if (waits)
                        {
                            if (!result.SphereOrder) throw new InvalidDataException("Paid wait requires a sphere order");
                            result.industry.ReadPauses(reader,planet);
                        }
                    }
                    catch (EndOfStreamException ex) { throw new InvalidDataException("Truncated industry",ex); }
                }
                result.ReadBlocks(blocks);
                var remaining = (int)(reader.BaseStream.Length - reader.BaseStream.Position);
                record = remaining > 0 ? reader.ReadBytes(remaining) : null;
                return result;
            }
        }

        internal void Unload(bool remember)
        {
            EndEscort("unload");
            if(!remember) FinishStation("ended");
            FinishHelp("left");
            quotes.Clear();
            if (Body != null) ConstructionClearance.Release(Body.factory);
            if (remember)
            {
                awaitingLanding = true;
                nextLandingCheck = 0;
            }
            if (Body == null) return;
            try
            {
                Cleanup(EndJob);
                if (remember) { position = Body.position; stored = ExportBody(); }
            }
            finally { FreeBody(); }
        }

        private void FreeBody()
        {
            ReleaseView();
            hidden=false;
            var body = Body;
            Body = null;
            if (visible == body) visible = null;
            if (body == null) return;
            InterplanetaryFlight.Drop(body);
            // PlayerController.Free clears the entire shared outline callback.
            var outlines = OutlineRenderer.onOutlineRender;
            if (body.gizmo != null) outlines -= body.gizmo.OnOutlineDraw;
            try { body.Free(); }
            finally { OutlineRenderer.onOutlineRender = outlines; }
        }
    }
}
