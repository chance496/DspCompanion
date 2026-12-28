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
        // The framework's Enumerable.SequenceEqual advances two enumerators
        // for every byte. Keep the exact round-trip check on the arrays.
        private static bool SamePayload(byte[] a,byte[] b)
        {
            if(a.Length!=b.Length) return false;
            for(int i=0;i<a.Length;i++) if(a[i]!=b[i]) return false;
            return true;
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
                if(!SamePayload(InflateInner(packed),raw)) throw new InvalidDataException("inner roundtrip");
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
        // Lines may still belong to live or parked rows. Keep their ids, types and proofs.
        internal void DropRowGeometry()
        {
            var rows=Get("blocks");
            if(rows==null) return;
            var small=rows.Copy();
            small.Children.RemoveAll(c=>c.Key=="work" && c.Get("repair")!=null);
            for(int i=0;i<rows.Children.Count;i++)
            {
                var line=rows.Children[i];
                var layout=line.Key=="line" ? line.Get("layout") : null;
                if(layout==null) continue;
                var a=layout.Copy();
                a.Bytes=new byte[0];
                // Even without a gap these flags would start a scan of the absent plan.
                a.Children.RemoveAll(c=>c.Key=="geometry" || c.Key=="retry" || c.Key=="verify");
                var plain=line.Copy();
                plain.Children[line.Children.IndexOf(layout)]=a;
                small.Children[small.Children.IndexOf(line)]=plain;
            }
            Children[Children.IndexOf(rows)]=small;
            Drop("row repair geometry");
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
                if(!SamePayload(Unpack(packed).Raw(),raw)) throw new InvalidDataException("block roundtrip");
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
        internal Func<bool> CollectionInterrupted;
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
        private readonly Dictionary<int,int> fuelPeaks=new Dictionary<int,int>();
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
                { seen.Clear(); strides=0; fuelPeaks.Clear(); }
                // Burning the job's own fuel, or replacing just what was burnt, is not new cargo.
                int fuelPeak;
                fuelPeaks.TryGetValue(item,out fuelPeak);
                if(fuel>fuelPeak) fuelPeaks[item]=fuelPeak=fuel;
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
                if(restless) { phase+=" restless"; strides=0; seen.Clear(); fuelPeaks.Clear(); }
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

    internal sealed partial class PlanetaryFreight
    {
        internal sealed partial class BlockWorks
        {
            internal bool OnFlight { get { return phase=="flight"; } }
            internal PowerNetwork HelpNetwork(int entity,Vector3 at)
            {
                int id=AnchorGrid(entity,at);
                return id<=0 ? null : f.powerSystem.netPool[id];
            }
            // A request owns no inventory outside the native bag. Held is a floor,
            // and Given changes only after a successful transfer.
            private sealed class Wish
            {
                internal CompanionGoal Kind;
                internal int Item,Count,Given,Held,Missing,Rows,Level;
                internal int BagRounds;
                internal double Rate,Made;
                internal long Gain,Retry,Wait,ReturnSince;
                internal string Subject
                {
                    get
                    {
                        if(Kind!=CompanionGoal.Research) return LayoutPlanner.ItemName(Item);
                        var t=LDB.techs.Select(Item);
                        return t==null ? "연구" : t.name+" 연구";
                    }
                }
                internal Vector3 Last;
                internal bool Away,Full,Final,Queued;
                internal string Reason="";
                internal int[] Studies=new int[0];
                internal readonly List<int> Added=new List<int>();
                internal readonly HashSet<int> Counted=new HashSet<int>();
                internal void Withdraw()
                {
                    var h=GameMain.history;
                    // Do not remove a pre-existing entry or invalidate a later
                    // player choice which relies on one of our prerequisites.
                    for(int n=Added.Count-1;n>=0;n--)
                    {
                        int id=Added[n],slot=Array.IndexOf(h.techQueue,id);
                        if(slot<0 || h.TechQueuedCount(id)!=1 || h.TechUnlocked(id) ||
                            id==Item && h.TechState(id).curLevel>Level) continue;
                        bool needed=false;
                        for(int j=slot+1;j<h.techQueueLength;j++)
                        {
                            var t=LDB.techs.Select(h.techQueue[j]);
                            if(t!=null && (t.PreTechs!=null && t.PreTechs.Contains(id) ||
                                t.PreTechsImplicit!=null && t.PreTechsImplicit.Contains(id))) needed=true;
                        }
                        if(needed) continue;
                        h.RemoveTechInQueue(slot);
                        Log("wish withdrawn tech="+id);
                    }
                }

                internal string Label()
                {
                    if(Kind==CompanionGoal.Research)
                    {
                        var t=LDB.techs.Select(Item);
                        int slot=Array.IndexOf(GameMain.history.techQueue,Item);
                        string waiting=GameMain.history.techQueueLength>=GameMain.history.techQueue.Length ? "연구 대기열 가득 참" : "연구 등록 대기";
                        return "요청 · "+(t==null ? "기술" : t.name)+" 연구 · "+(slot<0 ? waiting : "대기열 "+(slot+1)+"번째")+
                            (Reason=="" ? "" : "\n"+Reason);
                    }
                    string title="요청 · "+LayoutPlanner.ItemName(Item);
                    return (Kind==CompanionGoal.Factory ? title+" +"+Rate.ToString("0.##")+"/분 · "+Rows+"줄 완공" :
                        title+" "+Count+(Item==5002 ? "척" : "개")+" · "+Given+"개 전달")+
                        (Reason=="" ? "" : "\n"+Reason);
                }
                internal void TellEnd(string why)
                {
                    if(why=="done")
                    {
                        if(Kind==CompanionGoal.Supply) CompanionNews.Tell("order.done.supply",Item,Count);
                        if(Kind==CompanionGoal.Factory) CompanionNews.Tell("order.done.factory",Item,(int)Math.Ceiling(Rate));
                        if(Kind==CompanionGoal.Research) CompanionNews.Tell("order.done.research",Item,1);
                        return;
                    }
                    string cause=why=="cancel" ? "요청 취소" : why=="replaced" ? "요청 변경" :
                        why=="campaign finished" ? "스피어 작업 종료" : why=="delivery expired" ? "전달 시간 만료" :
                        why=="study timeout" ? "연구 진행 정지" : why=="removed" || why=="prerequisite removed" ? "연구 대기열 변경" :
                        why=="row limit" ? "요청당 12줄 한도" : why=="row timeout" ? "증설 시간 만료" :
                        why=="bag" ? "동료 가방 공간 부족" : "수집 시간 만료";
                    if(Kind==CompanionGoal.Supply)
                        CompanionNews.Report("wish.delivery",Item,Given,0,cause+" · "+Count+"개 중 "+Given+"개 전달, "+(Count-Given)+"개 미전달"+
                            (why=="timeout" && Missing>0 ? " · "+LayoutPlanner.ItemName(Missing)+" 부족" : ""));
                    else if(Kind==CompanionGoal.Factory)
                        CompanionNews.Report("wish.rows",Item,Rows,0,cause+" · "+LayoutPlanner.ItemName(Item)+" "+Rows+"줄 완공, "+
                            Math.Max(0,Rate-Made).ToString("0.##")+"/분 미달"+(why=="row timeout" && Reason!="" ? " · "+Reason : ""));
                    else
                    {
                        var t=LDB.techs.Select(Item);
                        CompanionNews.Report("wish.study",0,0,0,cause+" · "+(t==null ? "기술" : t.name)+(Reason=="" ? "" : " · "+Reason));
                    }
                }
                internal void Save(BlockRecord root)
                {
                    var r=root.Add("wish",(int)Kind,Item,Count,Given,Held,Missing,Rows,Level,
                        Away?1:0,Full?1:0,Final?1:0,Queued?1:0);
                    r.T=new[]{Gain,Retry,Wait};
                    r.D=new[]{Rate,Made};
                    r.S=new[]{Reason};
                    r.Point("last",Last);
                    r.Add("studies",Studies);
                    r.Add("added",Added.ToArray());
                    if(ReturnSince>0) r.Add("returnWait").T=new[]{ReturnSince};
                    if(BagRounds>0) r.Add("bagRounds",BagRounds);
                    if(Counted.Count>0) r.Add("counted",Counted.ToArray());
                }
                internal static Wish Read(BlockRecord r)
                {
                    if(r==null) return null;
                    var i=r.I;
                    if(i.Length!=12 || i[0]<1 || i[0]>3 || i[1]<=0 || i[2]<0 || i[2]>100000 ||
                        i[3]<0 || i[3]>i[2] || i[4]<0 || i[4]>i[2]-i[3] || r.T.Length!=3 ||
                        r.D.Length!=2 || r.S.Length!=1 || r.Get("last")==null || r.Get("last").D.Length!=3 ||
                        r.Get("studies")==null) return null;
                    var w=new Wish { Kind=(CompanionGoal)i[0],Item=i[1],Count=i[2],Given=i[3],Held=i[4],
                        Missing=i[5],Rows=i[6],Level=i[7],Away=i[8]!=0,Full=i[9]!=0,Final=i[10]!=0,Queued=i[11]!=0,
                        Gain=r.T[0],Retry=r.T[1],Wait=r.T[2],Rate=r.D[0],Made=r.D[1],Reason=r.S[0],
                        Last=r.Get("last").Point(),Studies=r.Get("studies").I };
                    if(r.Get("added")!=null) w.Added.AddRange(r.Get("added").I);
                    if(r.Get("counted")!=null) w.Counted.UnionWith(r.Get("counted").I);
                    var wait=r.Get("returnWait");
                    if(wait!=null && wait.T.Length==1 && wait.T[0]>0 && wait.T[0]<=GameMain.gameTick)
                        w.ReturnSince=wait.T[0];
                    var rounds=r.Get("bagRounds");
                    if(rounds!=null && rounds.I.Length>0) w.BagRounds=Math.Max(0,Math.Min(3,rounds.I[0]));
                    return w;
                }
            }
            // The person asked for the visit, so it costs their request no time.
            internal static void VisitWish(BlockRecord rows,long now,bool leaving)
            {
                var record=rows==null ? null : rows.Get("wish");
                if(record==null || record.T.Length!=3) return;
                var wait=record.Get("returnWait");
                if(leaving)
                {
                    if(wait==null) wait=record.Add("returnWait");
                    wait.T=new[]{now};
                    return;
                }
                long away=wait==null || wait.T.Length!=1 ? 0 : now-wait.T[0];
                if(away<=0) return;
                record.T[0]=Math.Min(now,record.T[0]+away);
                if(record.T[2]>0) record.T[2]=Math.Min(now,record.T[2]+away);
                Log("wish visit ticks="+away);
            }
            // Trades during a pause must update the snapshot that will be restored.
            internal static string PendingWish(BlockRecord rows,int item,int moved,bool cancel)
            {
                if(rows==null) return null;
                var record=rows.Get("wish");
                var w=Wish.Read(record);
                if(w==null) return null;
                if(!cancel && (item!=w.Item || moved<=0 || w.Held==0))
                {
                    if(w.Held>0) w.Reason="동료 가방에 "+w.Held+"개 보관";
                    return w.Label();
                }
                rows.Children.Remove(record);
                if(cancel)
                {
                    w.Withdraw();
                    w.TellEnd("cancel");
                    Log("wish cancel pending item="+w.Item);
                }
                else
                {
                    int n=Math.Min(moved,w.Held);
                    w.Given+=n; w.Held-=n; w.Gain=GameMain.gameTick;
                    Log("wish trade pending item="+item+" given="+w.Given+" held="+w.Held);
                    if(w.Held>0) { w.Reason="남은 물품 전달 대기"; w.Save(rows); return null; }
                    if(w.Given==w.Count) w.TellEnd("done");
                    else if(!w.Final)
                    {
                        w.Wait=w.Retry=0; w.Full=w.Away=false; w.Reason="";
                        w.Save(rows);
                    }
                    else w.TellEnd("partial");
                }
                rows.Children.RemoveAll(a=>(a.Key=="work" || a.Key=="cool" || a.Key=="kit" || a.Key=="delay") &&
                    a.S.Length>0 && a.S[0]=="Wish");
                var economy=rows.Get("economy");
                if(economy!=null) economy.Children.RemoveAll(a=>(a.Key=="kit" || a.Key=="delay" || a.Key=="fleetPartTries") &&
                    a.S.Length>0 && a.S[0]=="Wish");
                var parts=rows.Get("collection");
                if(parts!=null) parts.Children.RemoveAll(a=>a.Key=="part" && a.S.Length>0 && a.S[0]=="Wish");
                return null;
            }
            private Wish wish;
            // Match SurveyRows' two-minute input stall and recheck the actual slots.
            internal bool WaitingForHydrogen(PlanetFactory site)
            {
                if(f==null || f!=site || f.entityPool==null || f.transport==null || f.transport.stationPool==null) return false;
                long now=GameMain.gameTick;
                foreach(var pair in flows)
                {
                    var line=pair.Value;
                    var h=pair.Key;
                    if(line.Missing!=1120 || line.Full!=0 || now-line.Since<7200 || h.storage==null ||
                        h.id<=0 || h.id>=f.transport.stationCursor || h.id>=f.transport.stationPool.Length ||
                        f.transport.stationPool[h.id]!=h || !Standing(h)) continue;
                    bool dry=false,full=false;
                    foreach(var slot in h.storage)
                    {
                        if(slot.itemId==1120 && slot.localLogic==ELogisticStorage.Demand &&
                            slot.count<Math.Max(1,Math.Min(slot.max/10,60))) dry=true;
                        if(slot.max>0 && line.Out.Contains(slot.itemId) && slot.count*2>=slot.max) full=true;
                    }
                    if(dry && !full) return true;
                }
                return false;
            }
            internal bool WishHome(Player worker)
            {
                return actor==worker && actor!=null && actor.factory==f && f!=null && f.planet!=null &&
                    f.entityPool!=null && !Revoked && PlayerStock.Grown(f);
            }
            internal RemoteProject Expedition
            {
                get { return RemoteProject.AwayProject(actor,imports==null ? null : imports.Expedition); }
            }
            internal string ReturnWait
            {
                get
                {
                    var p=wish==null || wish.Queued ? null : Expedition;
                    if(p==null) return null;
                    int minutes=p.ReturnMinutes;
                    return p.WorkWorld.displayName+" 원정 중 · 복귀 후 요청 진행"+(minutes>0 ? " · 복귀까지 약 "+minutes+"분" : "");
                }
            }
            internal string WishLabel
            {
                get
                {
                    if(wish==null) return null;
                    string wait=ReturnWait;
                    return wait==null ? wish.Label() : "요청 · "+wish.Subject+
                        (wish.Kind==CompanionGoal.Supply ? " "+wish.Count+"개" :
                         wish.Kind==CompanionGoal.Factory ? " +"+wish.Rate.ToString("0.##")+"/분" : "")+"\n"+wait;
                }
            }
            internal bool HasWish { get { return wish!=null; } }
            internal bool WishCue(string cue,int item)
            {
                if(wish==null) return false;
                if(cue=="wish.accept" && wish.ReturnSince>0) return false;
                if(cue=="wish.away" || cue=="wish.back")
                    return wish.Item==item && (cue=="wish.away")==(Expedition!=null);
                if(cue=="wish.ready") return HandingWish && wish.Item==item && wish.Held>0;
                if(cue=="wish.part") return wish.Missing==item && wish.Held==0 && !wish.Final && !ShoppingWish;
                return true;
            }
            internal bool HandingWish { get { return name=="Wish" && phase=="delivery"; } }
            internal int WishReserve(int item)
            {
                return wish!=null && wish.Kind==CompanionGoal.Supply && wish.Item==item ? wish.Held : 0;
            }
            private void WishReason(string reason)
            {
                if(wish==null || wish.Reason==reason) return;
                wish.Reason=reason;
                Log("wish wait item="+wish.Item+" reason="+reason);
            }
            private void RejectWish(int item,string why)
            {
                Log("wish refused item="+item+" reason="+why);
                throw new InvalidOperationException(LayoutPlanner.ItemName(item)+" · "+why);
            }
            private Block WishBlock(int item)
            {
                Block b;
                if(!suppliers.TryGetValue(item,out b)) return null;
                if(item==1120) b=Schedule.First(x=>x.Key=="Refine");
                if(b.East<0) b=new Block(b.Key,formulas[item].ID,b.Count);
                if(GameMain.history==null) return null;
                return GameMain.history.RecipeUnlocked(b.East) && (b.West<=0 || GameMain.history.RecipeUnlocked(b.West)) ? b : null;
            }
            private void StudyList(int id,List<int> order,HashSet<int> seen)
            {
                if(id<=0 || !seen.Add(id) || GameMain.history.TechUnlocked(id)) return;
                var t=LDB.techs.Select(id);
                if(t==null) throw new InvalidOperationException("연구할 기술을 확인하세요.");
                if(!t.IsLabTech) throw new InvalidOperationException(t.name+" · 연구소에서 연구할 수 없는 기술입니다.");
                foreach(int parentId in (t.PreTechs??new int[0]).Concat(t.PreTechsImplicit??new int[0])) StudyList(parentId,order,seen);
                foreach(int item in t.Items??new int[0])
                {
                    if(item<6001 || item>6006 || feeds.Contains(item) || WishBlock(item)!=null) continue;
                    long need=0;
                    foreach(int tech in order.Concat(new[]{id}))
                    {
                        var topic=LDB.techs.Select(tech);
                        int index=Array.IndexOf(topic.Items??new int[0],item);
                        if(index<0) continue;
                        if(topic.ItemPoints==null || index>=topic.ItemPoints.Length) RejectWish(item,"연구 비용 확인 불가");
                        long hashes=DysonForecast.HashesRemaining(topic,GameMain.history.TechState(tech));
                        need+=ResearchSupply.ItemsNeeded(hashes,topic.ItemPoints[index],0);
                    }
                    if(Math.Max(Stored(item),KitStock(item)+WishReserve(item))<Math.Max(2L,need))
                        RejectWish(item,"생산 라인 또는 연구에 필요한 재고 부족");
                }
                order.Add(id);
            }
            internal void Ask(CompanionGoal kind,int item,int count,ProductionOrder order)
            {
                var w=new Wish { Kind=kind,Item=item,Count=kind==CompanionGoal.Supply ? count : 0,Gain=GameMain.gameTick };
                Catalogue();
                if(kind==CompanionGoal.Factory)
                {
                    w.Item=order.Product; w.Rate=order.Rate;
                    var b=WishBlock(w.Item);
                    if(b==null) RejectWish(w.Item,"건설 가능한 생산 라인이 없습니다.");
                    foreach(var line in flows)
                        if((line.Value.Key==b.Key || line.Value.Rated.At(w.Item)>0) && Standing(line.Key)) w.Counted.Add(line.Key.id);
                        foreach(var receipt in lines)
                        {
                            var madeHere=receipt.Get("made");
                            int index=madeHere==null ? -1 : Array.IndexOf(madeHere.I,w.Item);
                            if((receipt.S[0]==b.Key || index>=0 && index<madeHere.D.Length && madeHere.D[index]>0) &&
                                Station(receipt.I[0])!=null) w.Counted.Add(receipt.I[0]);
                        }
                }
                else if(kind==CompanionGoal.Research)
                {
                    var studies=new List<int>();
                    StudyList(item,studies,new HashSet<int>());
                    w.Studies=studies.ToArray();
                    w.Level=GameMain.history.TechState(item).curLevel;
                }
                else if(LDB.items.Select(item)==null || !AutoBuilder.FabricationRecipes(GameMain.history,item,true).Any() &&
                    KitStock(item)+WishReserve(item)<=0)
                    RejectWish(item,"재고가 없고 연구한 제조법으로 만들 수 없습니다.");
                if(wish!=null) EndWish("replaced");
                wish=w;
                Log("wish accepted kind="+kind+" item="+w.Item+" count="+count+" rate="+w.Rate+" existing="+w.Counted.Count);
                if(WaitForExpedition(w,GameMain.gameTick)) return;
                CompanionNews.Tell("wish.accept");
                if(kind==CompanionGoal.Research) QueueWish();
            }
            private bool WaitForExpedition(Wish w,long now)
            {
                var p=Expedition;
                if(p!=null)
                {
                    if(w.ReturnSince==0)
                    {
                        w.ReturnSince=now;
                        Log("wish away item="+w.Item+" planet="+p.WorkWorld.id+" minutes="+p.ReturnMinutes);
                        CompanionNews.Report("wish.away",w.Item,p.ReturnMinutes,p.WorkWorld.id,w.Subject);
                    }
                    return true;
                }
                if(w.ReturnSince>0)
                {
                    long waited=now-w.ReturnSince;
                    w.ReturnSince=0;
                    Log("wish back item="+w.Item+" waited="+waited);
                    if(waited>3600) CompanionNews.Report("wish.back",w.Item,0,0,w.Subject);
                }
                return false;
            }
            // A single normal trade, in reach, without suspending or repricing the builder.
            internal void OfferTripStock(Companion npc)
            {
                var w=wish;
                var human=npc.World.mainPlayer;
                if(w==null || w.Kind!=CompanionGoal.Supply || w.ReturnSince!=0 || w.Given!=0 || w.Held!=0 ||
                    w.Final || w.Retry!=0 || GameMain.gameTick-w.Gain>3600 || Expedition!=null ||
                    !(name=="MineFleet" && phase=="manifest" || name=="GasFleet" && phase=="orbit") ||
                    RemoteIndustry.Current==null || actor.package==null || actor.package.grids==null ||
                    job==null || !job.CanPauseForDelivery || job.HasCommittedConstruction || job.CarryingLabCargo ||
                    !Present(human,actor) || human.package.grids==null || (actor.position-human.position).sqrMagnitude>900 ||
                    actor.package.GetItemCount(w.Item)<w.Count || w.Item==1802 || ReactorFuel.Routine(w.Item) ||
                    job.TradeReserve(w.Item)>0 || HeldFor(name,w.Item)>0 || w.Item==1405) return;
                if(name=="GasFleet")
                {
                    var recipe=LDB.recipes.Select(111);
                    if(recipe==null || recipe.Items==null || recipe.Items.Contains(w.Item) || w.Item==2206 ||
                        w.Item==2207 || w.Item==ItemProto.stationCollectorId) return;
                }
                if(QuoteParts("Wish",()=>Spare(w.Item))<w.Count || npc.Available(w.Item)<w.Count ||
                    Companion.Room(human.package,w.Item,w.Count,false)<w.Count) return;
                int moved=npc.MoveStack(human,false,false,w.Item,w.Count,false);
                if(moved<=0) return;
                Log("wish before departure row="+name+" item="+w.Item+" n="+moved);
                w.Held=moved;
                ReceiveWish(w.Item,moved);
            }
            internal bool ReturningWish { get { return wish!=null && wish.ReturnSince>0 && Expedition==null; } }
            internal void EndWish(string why)
            {
                var w=wish;
                if(w==null) return;
                Log("wish end cause="+why+" item="+w.Item+" given="+w.Given+" held="+w.Held+
                    " rows="+w.Rows+" rate="+w.Made+" reason="+w.Reason);
                wish=null;
                if(why!="done") w.Withdraw();
                if(name=="Wish" || collectFor=="Wish") End("request ended");
                ReleaseParts("Wish",why);
                kitNeeds.Remove("Wish"); postponed.Remove("Wish"); fleetPartTries.Remove("Wish");
                cooldown.Remove("Wish"); refusedKit.Remove("Wish");
                w.TellEnd(why);
            }
            internal bool RequestedStudy(int id)
            {
                return wish!=null && wish.ReturnSince==0 && wish.Kind==CompanionGoal.Research && Array.IndexOf(wish.Studies,id)>=0;
            }
            internal string WishStudyWait(int id)
            {
                var w=wish;
                if(w==null) return "연구 진행 대기";
                if(GameMain.gameTick>=w.Retry || w.Reason=="")
                {
                    w.Retry=GameMain.gameTick+600;
                    var t=LDB.techs.Select(id);
                    int empty=t==null || t.Items==null ? 0 : t.Items.FirstOrDefault(i=>starved.ContainsKey(i) || Stored(i)==0);
                    WishReason(empty==0 ? "연구소 가동 대기" : LayoutPlanner.ItemName(empty)+" 보급 대기");
                }
                return "요청 연구 정체 · "+w.Reason;
            }
            private void QueueWish()
            {
                var h=GameMain.history;
                var w=wish;
                if(h.TechUnlocked(w.Item) || h.TechState(w.Item).curLevel>w.Level) { EndWish("done"); return; }
                if(w.Queued && !h.TechInQueue(w.Item)) { EndWish("removed"); return; }
                if(w.Queued) return;
                foreach(int id in w.Added)
                    if(!h.TechUnlocked(id) && !h.TechInQueue(id) && h.TechState(id).maxLevel<=1)
                    { EndWish("prerequisite removed"); return; }
                foreach(int id in w.Studies)
                {
                    if(h.TechUnlocked(id) || h.TechInQueue(id)) continue;
                    if(h.techQueueLength>=h.techQueue.Length || !h.CanEnqueueTech(id)) break;
                    h.EnqueueTech(id);
                    if(h.TechInQueue(id)) w.Added.Add(id);
                    Log("wish queued tech="+id+" length="+h.techQueueLength);
                }
                w.Queued=h.TechInQueue(w.Item);
            }
            private static bool Present(Player human,Player worker)
            {
                return human!=null && human!=worker && human.isAlive && !human.sailing && human.package!=null &&
                    worker.planetData!=null && human.planetData==worker.planetData && human.position.sqrMagnitude>=1;
            }
            private void WaitWish(Player human,bool full)
            {
                var w=wish;
                long now=GameMain.gameTick;
                if(w.Wait==0) w.Wait=now;
                w.Retry=now+36000;
                w.Away=!Present(human,actor);
                w.Last=w.Away ? Vector3.zero : human.position;
                if(full && !w.Full) CompanionNews.Tell("hand.full",w.Item,w.Held);
                w.Full|=full;
                WishReason(w.Away ? "플레이어 귀환 대기" : full ? "플레이어 가방 공간 부족" :
                    human.position.magnitude-human.planetData.realRadius>25 ? "플레이어 착륙 대기" : "전달 경로 확인 대기");
                Log("wish reserved item="+w.Item+" held="+w.Held+" since="+w.Wait+" retry="+w.Retry);
                End("delivery deferred");
            }
            internal void ReceiveWish(int item,int moved)
            {
                int n=Math.Min(moved,WishReserve(item));
                if(n<=0) return;
                var w=wish;
                w.Held-=n; w.Given+=n; w.Gain=GameMain.gameTick;
                Log("wish delivered item="+item+" n="+n+" total="+w.Given+" held="+w.Held);
                if(w.Given==w.Count) { EndWish("done"); return; }
                if(w.Held!=0) return;
                if(w.Final) { EndWish("partial"); return; }
                w.Retry=w.Wait=0; w.Full=w.Away=false; w.Reason="";
                if(HandingWish) End("lot delivered");
            }
            internal void DeliverWish(Companion npc,long now)
            {
                var human=npc.World.mainPlayer;
                var w=wish;
                if(!Present(human,actor) || npc.Offscreen || now-start>=3600 ||
                    now-start>=600 && human.position.magnitude-human.planetData.realRadius>25)
                {
                    npc.StopHandWalk();
                    WaitWish(human,false);
                    return;
                }
                if(!npc.ApproachHuman(human,now)) return;
                int moved=npc.MoveStack(human,false,false,w.Item,w.Held,true);
                if(moved>0)
                {
                    if(w.Given+moved<w.Count && (!w.Final || moved<w.Held)) CompanionNews.Tell("hand.over",w.Item,moved);
                    ReceiveWish(w.Item,moved);
                }
                if(HandingWish) WaitWish(human,Companion.Room(human.package,w.Item,1,false)==0);
            }
            internal bool ShoppingWish { get { return name=="Wish" && phase=="fleet"; } }
            internal int WishRoom(int item)
            {
                var proto=LDB.items.Select(item);
                if(proto==null || StudyCargo.FreeSlots(actor.package)<=6) return 0;
                return Math.Max(0,Math.Min(StudyCargo.ParcelRoom(actor,proto),
                    ReactorFuel.Room(actor.package,proto)-6*proto.StackSize));
            }
            private void ReserveWish(JobWatch other=null)
            {
                var w=wish;
                if(w.Held!=0) return;
                int n=QuoteParts("Wish",()=>Spare(w.Item));
                if(other!=null)
                {
                    int keep=Math.Max(other.TradeReserve(w.Item),job==null ? 0 : job.TradeReserve(w.Item));
                    n=Math.Min(n,Math.Max(0,RemoteIndustry.Spendable(actor,w.Item)-keep));
                }
                int due=w.Count-w.Given;
                // A handful is not worth a flight while more can still be
                // gathered. Ten minutes without a delivery: bring what is
                // there, but collect first what the home has beyond the bag,
                // as long as the bag has room for it.
                if(n>0 && n*4<due && !w.Final && (GameMain.gameTick-w.Gain<36000 ||
                    WishRoom(w.Item)>0 && QuoteParts("Wish",()=>WishStock(w.Item))>n)) return;
                w.Held=Math.Min(due,n);
                if(w.Held==0) return;
                w.Reason="물품 전달 대기";
                w.Wait=GameMain.gameTick;
                w.Missing=0;
                w.Gain=GameMain.gameTick;
                w.Retry=0;
                ReleaseParts("Wish","ready");
                kitNeeds.Remove("Wish"); postponed.Remove("Wish");
                Log("wish ready item="+w.Item+" held="+w.Held);
            }
            private int WishFloor(int item)
            {
                return Math.Max(RemoteIndustry.Spendable(actor,item),
                    Math.Max(RemoteProject.KitReserve(actor,item),SiloReserve(item)));
            }
            // What the home can add to a request beyond the bag and the parts
            // which the companion keeps for its own kits.
            private long WishStock(int item) { return KitStock(item)-WishFloor(item); }
            private void WishBag()
            {
                var w=wish;
                if(w.BagRounds>=3)
                {
                    // Hand over what is there before giving up.
                    w.Final=true; w.Retry=0;
                    ReserveWish();
                    if(w.Held==0) EndWish("bag");
                    return;
                }
                w.Retry=GameMain.gameTick+7200;
                WishReason("동료 가방 공간 부족");
                if(stowCause!=null || GameMain.gameTick<stowAfter) return;
                RequestRoom("kit",0);
                if(stowCause==null) return;
                w.BagRounds++;
                stowGoal=Math.Max(stowGoal,9);
                Log("wish tidy item="+w.Item+" round="+w.BagRounds+" goal="+stowGoal);
            }
            private bool PlanWish()
            {
                var w=wish;
                long now=GameMain.gameTick;
                if(w.Kind!=CompanionGoal.Supply || now<w.Retry || WaitForExpedition(w,now)) return false;
                if(w.Held==0) ReserveWish();
                if(w.Held>0)
                {
                    name="Wish"; phase="delivery"; start=now;
                    var human=GameMain.data.mainPlayer;
                    if(!Present(human,actor))
                    {
                        WaitWish(human,false);
                        return false;
                    }
                    w.Reason="물품 전달 중";
                    Log("wish delivery item="+w.Item+" held="+w.Held+" distance="+(human.position-actor.position).magnitude);
                    CompanionNews.Tell("wish.ready",w.Item,w.Held);
                    return true;
                }
                if(w.Final) { EndWish("timeout"); return false; }
                // Less than a quarter lies in the bag already and stays part of the order.
                int own=Math.Max(0,QuoteParts("Wish",()=>Spare(w.Item)));
                int lot=Math.Min(w.Count-w.Given-own,Math.Min(WishRoom(w.Item),10*LDB.items.Select(w.Item).StackSize));
                if(lot<=0)
                {
                    WishBag();
                    return false;
                }
                name="Wish"; start=now;
                int prior=RemoteIndustry.Spendable(actor,w.Item);
                long stock=KitStock(w.Item)-prior;
                if(stock>0 && stock<lot && !AutoBuilder.FabricationRecipes(GameMain.history,w.Item,true).Any())
                    lot=(int)stock;
                int floor=WishFloor(w.Item);
                // Four pieces short of four hundred is no reason to let the
                // person wait. A quarter of the rest is worth a trip, after
                // ten minutes whatever is there. The rows go on drawing from
                // the same stations, so a tenth is left to them.
                long ready=WishStock(w.Item);
                if(ready>0 && ready<lot && NetworkPart(w.Item) && !QuickForge(w.Item,lot-(int)ready) &&
                    ((ready-ready/10+own)*4>=w.Count-w.Given || now-w.Gain>=36000)) lot=(int)(ready-ready/10);
                var bill=new Dictionary<int,int>{{w.Item,floor+lot}};
                Log("wish shop item="+w.Item+" lot="+lot+" floor="+floor+" free="+StudyCargo.FreeSlots(actor.package));
                if(!KitReady(bill)) return false;
                w.Reason="요청 물품 준비 중";
                Start(new AutoBuilder(bill,name,FactoryStock.In(f)),"fleet");
                return true;
            }
            private void WishShort()
            {
                var p=kitNeeds["Wish"].First();
                int missing=(int)Math.Max(1,p.Value-KitStock(p.Key));
                if(wish.Missing!=p.Key) CompanionNews.Tell("wish.part",p.Key);
                wish.Missing=p.Key;
                wish.Retry=GameMain.gameTick+7200;
                WishReason(LayoutPlanner.ItemName(p.Key)+" "+missing+"개 부족");
                Log("wish short item="+p.Key+" need="+missing+" retry="+wish.Retry);
            }
            internal void ReviewWish(long now,JobWatch other)
            {
                var w=wish;
                // Keep the existing deadlines, including on interrupted trips.
                if(!w.Queued && WaitForExpedition(w,now))
                {
                    if(w.Held>0 && w.Wait>0 && now-w.Wait>=216000) EndWish("delivery expired");
                    else if(w.Held==0 && now-w.Gain>=144000)
                        EndWish(w.Kind==CompanionGoal.Research ? "study timeout" :
                            w.Kind==CompanionGoal.Factory ? "row timeout" : "timeout");
                    return;
                }
                if(w.Kind==CompanionGoal.Research)
                {
                    QueueWish();
                    if(wish!=w) return;
                    int head=GameMain.history.currentTech;
                    double hash=head<=0 ? 0 : GameMain.history.TechState(head).hashUploaded;
                    if(w.Rows!=head || w.Made!=hash)
                    {
                        w.Rows=head; w.Made=hash; w.Gain=now;
                        if(w.Retry>0) { w.Retry=0; w.Reason=""; }
                    }
                    else if(now-w.Gain>=144000) EndWish("study timeout");
                    return;
                }
                if(w.Held>0)
                {
                    int there=actor.package.GetItemCount(w.Item);
                    if(there<w.Held)
                    {
                        Log("wish reconcile item="+w.Item+" held="+w.Held+" bag="+there);
                        w.Held=there;
                        if(there==0)
                        {
                            w.Wait=w.Retry=0;
                            if(HandingWish) End("goods gone");
                            if(w.Final) EndWish("partial");
                            else WishReason("요청 물품 재확보 대기");
                            return;
                        }
                    }
                    var human=GameMain.data.mainPlayer;
                    if(w.Wait==0 && !Present(human,actor)) w.Wait=now;
                    if(w.Wait>0 && now-w.Wait>=216000) { EndWish("delivery expired"); return; }
                    if(!HandingWish && w.Retry>now)
                    {
                        if(!Present(human,actor)) w.Away=true;
                        else if(w.Away || now>=w.Retry-28800 && (w.Last-human.position).sqrMagnitude>2500)
                        {
                            w.Retry=0;
                            Log("wish retry moved or returned");
                        }
                    }
                    return;
                }
                if(w.Final || now-w.Gain<144000) return;
                if(w.Kind==CompanionGoal.Factory)
                {
                    EndWish("row timeout");
                    return;
                }
                if(name=="Wish" || collectFor=="Wish") End("shopping timeout");
                w.Final=true; w.Retry=0;
                ReserveWish(Running ? other : null);
                if(w.Held==0) EndWish("timeout");
            }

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
        internal bool RemoteFinish; // Legacy save slot only.
        internal readonly CompanionSupport Support = new CompanionSupport();
        private readonly RemoteIndustry industry = new RemoteIndustry();
        private FlightReturn flightReturn { get { return industry.Turnback; } }
        private bool ReturnBeforeRecovery()
        {
            if(!recovering || !FlightDue) return false;
            flightReturn.CancelFlight(industry.LocalRoutes.PendingRecord);
            return true;
        }
        internal bool FlightDue { get { return flightReturn!=null && flightReturn.Away; } }
        internal string RevampStatus { get { return industry.Workshops.Status; } }
        internal bool SphereOrder { get; private set; }
        private readonly FogMending mending;
        private bool openCubes;
        private BlockRecord loadedPurposes;
        private readonly Dictionary<int,BlockRecord> otherHomes=new Dictionary<int,BlockRecord>();
        private int sphereBase;
        internal bool ReturnsToSphere { get { return sphereBase>0; } }
        private WorkerPlanet detached;
        private RemoteTerrain preparingHome;
        private bool hidden;
        private bool Pinned { get { return SphereOrder && !Finished && !awaitingLanding; } }
        internal bool HoldsBase { get { return Running && Pinned; } }
        internal bool Offscreen { get { return hidden || Following || (Pinned || Visiting || OnExpedition) && (World.localPlanet==null || World.localPlanet.id!=Planet); } }
        internal int RemoteCompleted=0;
        internal string RemoteError=null;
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
        internal RemoteProject Expedition
        {
            get
            {
                var b=industry.LocalRoutes.Blocks;
                return b==null ? RemoteProject.AwayProject(Body,null) : b.Expedition;
            }
        }
        internal string RequestWait
        {
            get
            {
                var b=industry.LocalRoutes.Blocks;
                return Running && SphereOrder && b!=null && industry.LocalRoutes.PendingRecord==null ? b.ReturnWait : null;
            }
        }
        internal string AwayNote(bool speech)
        {
            var p=Expedition;
            if(p==null && !Following && !Offscreen) return null;
            var world=p!=null ? p.WorkWorld : Following ? Destination : Body==null ? null : Body.planetData;
            string place=world==null ? "다른 행성" : world.displayName;
            int minutes=p!=null ? p.ReturnMinutes : HomeFlight && Following && Running ? (int)((FollowLeft+1800)/3600) : 0;
            string estimate=minutes<=0 ? "" : speech ? ". 복귀까지 약 "+minutes+"분 남았어" : " · 복귀까지 약 "+minutes+"분";
            if(p!=null) return place+(speech ? " 쪽으로 원정 나왔어" : " 원정 중")+estimate;
            if(Following) return place+(speech ? " 쪽으로 이동 중이야" : " 이동 중")+estimate;
            if(Offscreen && world!=null && world!=World.localPlanet) return place+(speech ? "에 있어" : " 체류 중");
            return null;
        }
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
        private static Companion visibleOwner;
        internal bool OnExpedition { get { return FlightDue; } }
        internal static FlightReturn FlightOf(Player actor)
        {
            var npc=visibleOwner;
            return npc!=null && actor!=null && actor==npc.Body && npc.World==GameMain.data ? npc.industry.Turnback : null;
        }

        private bool SettleReturn()
        {
            if(!flightReturn.Detached || Body==null) return false;
            if(!Running && !Finished || !Body.isAlive) return true;
            using(new AutomationActor(Body))
            {
                Body.mecha.GenerateEnergy(1.0/60);
                flightReturn.PayReturn(Body,GameMain.gameTick);
                if(!FlightDue && Running && !Finished && hidden && !Pinned &&
                    (World.localPlanet==null || World.localPlanet.id!=Planet))
                {
                    awaitingLanding=true;
                    nextLandingCheck=0;
                }
                Status="원격 작업 중단 · 복귀 중";
            }
            return true;
        }

        internal static int PendingGoods(Player actor,int item)
        {
            var npc=visibleOwner;
            if(npc==null || actor==null || actor!=npc.Body || npc.World!=GameMain.data) return 0;
            var pending=npc.industry.LocalRoutes.PendingRecord;
            var rows=pending==null ? null : pending.Get("blocks");
            var parcel=rows==null ? null : rows.Get("kitParcel");
            int cargo=parcel!=null && parcel.I.Length==6 && parcel.I[0]==item ? Math.Max(0,Math.Min(600,parcel.I[1])) : 0;
            return cargo+PendingWishGoods(rows,item);
        }
        // A person may collect their order, never the station's parcel.
        private static int PendingWishGoods(BlockRecord rows,int item)
        {
            var record=rows==null ? null : rows.Get("wish");
            return record!=null && record.I.Length==12 && record.I[0]==(int)CompanionGoal.Supply && record.I[1]==item ?
                Math.Max(0,Math.Min(record.I[4],record.I[2]-record.I[3])) : 0;
        }
        internal static void ForgetBody() { visible=null; visibleOwner=null; }

        internal Companion(GameData game, int planet, Vector3 stand)
        {
            industry.CollectionInterrupted=()=>help!=null || station!=null || Escort!=null || AlongPending || Following ||
                orderSupply!=null || delivering || !Support.CanPrioritizeDelivery || Trip!=null;
            World = game;
            mending=FogMending.For(game);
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
            harmony.PatchAll(typeof(NetworkRemoval));
        }

        // RemoveNetwork resets the object in place. NewNetwork can reuse it on this tick.
        [HarmonyPatch(typeof(PowerSystem),"RemoveNetwork")]
        private static class NetworkRemoval
        {
            private static void Prefix(PowerSystem __instance,int id)
            {
                var pool=__instance==null ? null : __instance.netPool;
                if(pool==null || id<=0 || id>=pool.Length || pool[id]==null || pool[id].id!=id) return;
                try { SurfacePower.ForgetNetwork(pool[id]); }
                catch(Exception ex) { HookFailure("power network removal",ex); }
            }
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
                return !AutomationActor.IsCompanion || (object)AutomationActor.Current.controller==null ||
                    __instance != AutomationActor.Current.controller.actionBuild;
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
                return !AutomationActor.IsCompanion || (object)AutomationActor.Current.controller==null ||
                    __instance != AutomationActor.Current.controller.actionBuild;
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
                try
                {
                    if (__instance.bipBone != null && __instance.motorBone != null)
                        __instance.bipBone.localPosition -= __instance.motorBone.localPosition;
                }
                catch(Exception ex) { HookFailure("pose",ex); }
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
                __result = __instance.actionWalk==null ? 0 : __instance.actionWalk.moveVelocity.magnitude;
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
        internal long FollowLeft
        {
            get
            {
                double left=legTicks-legPaid;
                var m=Body==null ? null : Body.mecha;
                // Without fuel the core generator pays for the rest of the leg.
                if(left>0 && m!=null && m.corePowerGen>0 && m.reactorStorage!=null && m.reactorStorage.grids!=null)
                    left=Math.Max(left,60*((1-FollowShare)*legEnergy-ReactorFuel.StoredEnergy(m))/m.corePowerGen);
                return (long)Math.Ceiling(left);
            }
        }

        // The campaign stays in the ordinary side-order book. Planet is the
        // last landing, even on a paid leg that turns back without landing.
        private enum Along { None, Waiting, Out, Here, Fuel, Back, Parked }
        private Along along;
        private long alongUntil,busyUntil,alongIdle;
        private Vector3 homeStand,alongLast;
        private bool recall,alongTalk,alongRest;
        internal int ParkedCount(int item)
        {
            int held,own;
            escortReserve.TryGetValue(item,out held);
            return industry.VisitFloor!=null && industry.VisitFloor.TryGetValue(item,out own) ? Math.Max(held,own) : held;
        }
        internal bool AlongPending { get { return along!=Along.None; } }
        internal bool Visiting { get { return AlongPending && along!=Along.Waiting; } }
        internal bool GoingHome { get { return recall || along==Along.Back || along==Along.Fuel; } }
        internal bool HomeFlight { get { return along==Along.Back; } }
        internal int CampaignPlanet { get { return Visiting ? sphereBase : Planet; } }
        internal string AlongStatus
        {
            get
            {
                if(along==Along.Waiting) return busyUntil>0 ? "수송·요청 완료 대기" : "플레이어 착륙 대기";
                if(!Visiting) return null;
                if(!Running) return "동행 일시 정지";
                if(along==Along.Fuel || along==Along.Parked) return "복귀 연료 대기";
                if(along==Along.Back) return "본진 복귀 중";
                return along==Along.Out ? "합류 비행 중" : "현지 동행";
            }
        }
        internal bool Across
        {
            get
            {
                var p=World.mainPlayer;
                return Pinned && p!=null && (p.sailing || p.planetData==null || p.planetData.id!=Planet ||
                    World.localPlanet==null || World.localPlanet.id!=Planet);
            }
        }
        internal bool OtherStar()
        {
            var home=World.galaxy==null ? null : World.galaxy.PlanetById(CampaignPlanet);
            var here=World.mainPlayer==null ? null : World.mainPlayer.planetData;
            var star=here==null ? World.localStar : here.star;
            return home==null || star!=null && star!=home.star;
        }
        private void AlongNews(string cue)
        {
            Debug.Log("DSP Layout Planner site search: "+cue+" planet="+Planet+" base="+sphereBase+
                " leg="+fromPlanet+"->"+toPlanet+" ticks="+legTicks+" energy="+legEnergy+" tick="+GameMain.gameTick);
            CompanionNews.Tell(cue);
        }
        internal void AskAlong()
        {
            if(OtherStar()) { AlongNews("along.star"); return; }
            if(along==Along.Waiting)
            {
                AlongNews(busyUntil>0 ? "along.busy" : Grounded(World.localPlanet) ? "along.accept" : "along.wait");
                return;
            }
            if(AlongPending) return;
            along=Along.Waiting;
            alongUntil=GameMain.gameTick+72000;
            busyUntil=0;
            if(!Grounded(World.localPlanet)) AlongNews("along.wait");
            else AlongNews("along.accept");
        }
        private bool Grounded(PlanetData p)
        {
            var h=World.mainPlayer;
            return p!=null && p.type!=EPlanetType.Gas && p.loaded && p.factoryLoaded && p.factory!=null &&
                p.physics!=null && p.physics.raycastLogic!=null && h!=null && h.isAlive && h.planetData==p &&
                !h.sailing && h.movementState==EMovementState.Walk && (object)h.controller!=null &&
                h.controller.actionWalk!=null && h.controller.actionWalk.isGrounded;
        }
        private bool AlongBusy()
        {
            if(OnExpedition || station!=null || Expedition!=null || industry.LocalRoutes.Busy ||
                job is IInterplanetaryRun && ((IInterplanetaryRun)job).Travelling ||
                orderSupply is IInterplanetaryRun && ((IInterplanetaryRun)orderSupply).Travelling) return true;
            var pending=industry.LocalRoutes.PendingRecord;
            var rows=pending==null ? null : pending.Get("blocks");
            var work=rows==null ? null : rows.Get("work");
            return pending==null ? industry.LocalRoutes.Blocks!=null && industry.LocalRoutes.Blocks.OnFlight :
                work!=null && work.S.Length>1 && work.S[1]=="flight";
        }
        private void CancelAlong(string cue)
        {
            along=Along.None;
            busyUntil=0;
            AlongNews(cue);
        }
        private void ClearLeg()
        {
            fromPlanet=toPlanet=0;
            legTicks=legPaid=legEnergy=0;
        }
        private double AlongShortage(double cost)
        {
            var m=Body.mecha;
            if(m==null || m.reactorStorage==null || m.reactorStorage.grids==null ||
                Body.package==null || Body.package.grids==null) return cost;
            double left=cost-ReactorFuel.StoredEnergy(m);
            if(left<=0) return 0;
            using(new AutomationActor(Body))
            {
                foreach(var fuel in ReactorFuel.Types())
                {
                    int id=fuel.ID;
                    if(id==1802) continue;
                    int count=Unreserved(id);
                    if(ReactorFuel.ProductionClaim!=null)
                        count=Math.Min(count,Body.package.GetItemCount(id)-ReactorFuel.ProductionClaim(Body,id));
                    count=ReactorFuel.PickupCount(Body,fuel,FuelBudget.Required(left,fuel.HeatValue),count);
                    if(count<=0) continue;
                    int moved=ReactorFuel.LoadDepot(Body.package,m.reactorStorage,fuel,
                        Math.Min(count,FuelBudget.Required(left,fuel.HeatValue)));
                    if(moved>0) Debug.Log("DSP Layout Planner site search: along refill item="+id+" n="+moved);
                    left-=(double)moved*fuel.HeatValue;
                    if(left<=0) break;
                }
            }
            return Math.Max(0,left);
        }
        private void HideAlong()
        {
            ReleaseView();
            if(Body==null || hidden) return;
            InterplanetaryFlight.Drop(Body);
            if(Body.factory!=null) Cleanup(()=>ConstructionClearance.Release(Body.factory));
            position=Body.position;
            Body.controller.cmd.raycast=null;
            Body.transform.SetParent(null,false);
            Body.gameObject.SetActive(false);
            hidden=true;
        }
        private bool TryAlong(long tick,PlanetData local)
        {
            if(!Pinned || !World.mainPlayer.isAlive) { CancelAlong("along.stop"); return false; }
            if(OtherStar()) { CancelAlong("along.star"); return false; }
            if(local!=null && local.id==Planet && Grounded(local)) { CancelAlong("along.stop"); return false; }
            bool busy=AlongBusy();
            if(busy && busyUntil==0) { busyUntil=tick+36000; AlongNews("along.busy"); }
            if(busyUntil>0 && tick>=busyUntil) { CancelAlong("along.limit"); return false; }
            if(!busy) busyUntil=0;
            if(tick>=alongUntil) { CancelAlong("along.timeout"); return false; }
            if(busy || !Grounded(local)) return false;
            if(EnemyGround.Active && HomeAttacked()) return false;
            if(Body==null) Materialize();
            if(Body==null || Body.mecha==null || Body.package==null || Body.package.grids==null ||
                Body.mecha.reactorStorage==null || Body.mecha.reactorStorage.grids==null || !Body.isAlive ||
                Body.sailing || Body.movementState==EMovementState.Fly) return false;
            if(!PlanLeg(World.galaxy.PlanetById(Planet),local,Body.mecha))
            { ClearLeg(); CancelAlong("along.thrust"); return false; }
            double shortfall=AlongShortage(2*legEnergy);
            Debug.Log("DSP Layout Planner site search: along round trip energy="+(2*legEnergy)+" short="+shortfall);
            if(shortfall>legEnergy)
            { ClearLeg(); CancelAlong("along.empty"); return false; }

            // Match Join's protection for the paid goods before disposing the builders.
            var home=industry.LocalRoutes.Blocks;
            using(new AutomationActor(Body))
                foreach(var grid in Body.package.grids)
                    if(grid.itemId>0 && grid.count>0 && !escortReserve.ContainsKey(grid.itemId))
                    {
                        int held=Body.package.GetItemCount(grid.itemId);
                        int claim=ReactorFuel.ProductionClaim==null ? 0 : ReactorFuel.ProductionClaim(Body,grid.itemId);
                        int goods=industry.LocalRoutes.PendingRecord!=null ? PendingGoods(Body,grid.itemId) :
                            home==null ? 0 : home.WishReserve(grid.itemId);
                        int reserved=held-Unreserved(grid.itemId);
                        if(goods>0) reserved=Math.Max(BagReserve(grid.itemId,held),reserved-goods);
                        escortReserve[grid.itemId]=Math.Max(reserved,Math.Min(held-goods,claim));
                    }
            EndJob();
            var rest=industry.LocalRoutes.PendingRecord;
            PlanetaryFreight.BlockWorks.VisitWish(rest==null ? null : rest.Get("blocks"),tick,true);
            quotes.Clear();
            HideAlong();
            homeStand=position;
            sphereBase=Planet;
            industry.SetAside=industry.Launch;
            industry.Launch=null;
            SphereOrder=false;
            alongRest=!Running;
            Running=true;
            Trouble=null; faultUntil=0;
            Waiting=false;
            WaitingItem=0;
            fromPlanet=Planet; toPlanet=local.id;
            along=Along.Out; recall=false;
            RemoteIndustry.Visitor=this;
            alongUntil=0;
            Status="합류 비행 중 · 본진 작업 대기 중";
            AlongNews("along.go");
            return true;
        }
        internal void ActivityAlong()
        {
            if(along!=Along.Here) return;
            alongIdle=GameMain.gameTick;
        }
        internal void WorkAlong(string action)
        {
            if(action=="go" && Visiting && !Running)
            {
                SetRunning(true,"동행 재개 중");
                ActivityAlong();
                TellAlong();
                return;
            }
            if(action!="home") alongRest=false;
            bool going=GoingHome;
            SendHome();
            if(going && Visiting) TellAlong();
            if(action!="home" && !Visiting && !Running && !Finished) SetRunning(true,"작업을 재개합니다.");
        }
        // The answer names what it really goes on with.
        private void TellAlong()
        {
            AlongNews(along==Along.Fuel ? "along.fuel" : along==Along.Parked ? "along.limitfuel" : along==Along.Back ? "along.back" :
                recall ? "along.return" : along==Along.Out ? "along.go" : "along.resume");
        }
        internal void SendHome()
        {
            if(along==Along.Waiting) { CancelAlong("along.stop"); return; }
            if(!Visiting) return;
            if(!Running) SetRunning(true,"본진 복귀 준비 중");
            if(along==Along.Fuel) EndEscort("home");
            if(GoingHome) return;
            recall=true;
            AlongNews("along.return");
        }
        private void StartBack(long tick,int origin)
        {
            if(along!=Along.Fuel)
            {
                EndEscort("home");
                FinishHelp("left");
                quotes.Clear();
                EndJob();
            }
            double completed=legTicks,energy=legEnergy;
            legTicks=legPaid=legEnergy=0;
            var home=World.galaxy.PlanetById(sphereBase);
            if(!PlanLeg(World.galaxy.PlanetById(origin),home,Body.mecha))
            {
                // A turn in space still owes the whole return, even after a load.
                legTicks=legPaid=completed; legEnergy=energy;
                StopAlong();
                AlongNews("along.thrust");
                return;
            }
            double missing=AlongShortage(legEnergy);
            // A detour is already in space. Keep generating and paying there.
            if(missing>0 && Planet!=sphereBase && along!=Along.Parked)
            {
                ClearLeg();
                if(along!=Along.Fuel)
                {
                    along=Along.Fuel; alongUntil=tick+36000;
                    AlongNews("along.fuel");
                }
                Waiting=true; WaitingItem=ThermalFuelBudget.Coal;
                var coal=LDB.items.Select(WaitingItem);
                int count=coal==null ? 1 : FuelBudget.Required(missing,coal.HeatValue);
                if(Missing!=count || Status==null || !Status.Contains("석탄 ×")) Status="복귀 연료 대기 · 석탄 ×"+count;
                return;
            }
            if(along==Along.Fuel && Escort!=null) { EndEscort("home"); EndJob(); }
            Waiting=false; WaitingItem=0;
            HideAlong();
            fromPlanet=origin; toPlanet=sphereBase;
            along=Along.Back; alongUntil=0;
            Status="본진 복귀 중 · 본진 작업 대기 중";
            AlongNews("along.back");
        }
        private void HoldShortVisit(long tick)
        {
            // LoadWork calls HoldClock for longer pauses. Cover its debounce
            // interval too, without changing the job stamp or charging time twice.
            var pending=industry.LocalRoutes.PendingRecord;
            var rows=pending==null ? null : pending.Get("blocks");
            var work=rows==null ? null : rows.Get("work");
            if(work==null || work.T.Length<4 || work.T[0]<=0) return;
            long elapsed=tick-work.T[2];
            if(elapsed<=0 || elapsed>1800) return;
            work.T[0]=Math.Min(tick,work.T[0]+elapsed);
            work.T[2]=tick;
            Debug.Log("DSP Layout Planner site search: along pause ticks="+elapsed+" stamp="+work.T[3]);
        }
        private bool AlongLanding(long tick,PlanetData local,PlanetData target)
        {
            if(along==Along.Back)
            {
                Planet=sphereBase;
                position=homeStand;
                bool distant=local!=target || !target.loaded || !target.factoryLoaded || target.factory==null ||
                    target.physics==null || target.physics.raycastLogic==null;
                BindToPlanet(distant);
                Debug.Log("DSP Layout Planner site search: along landed home="+Planet+" distant="+distant+
                    " paid="+legPaid+"/"+legTicks);
                ClearLeg();
                along=Along.None; recall=false;
                if(RemoteIndustry.Visitor==this) RemoteIndustry.Visitor=null;
                escortReserve.Clear();
                checkSites=true; nextBuild=nextSupplyCheck=retryView=0;
                HoldShortVisit(tick);
                var parked=industry.LocalRoutes.PendingRecord;
                PlanetaryFreight.BlockWorks.VisitWish(parked==null ? null : parked.Get("blocks"),tick,false);
                ReturnHomeOrder();
                if(alongRest) SetRunning(false,"본진 작업 일시 정지");
                AlongNews(alongRest ? "along.rest" : "along.home");
                alongRest=false;
                return true;
            }
            if(alongUntil==0)
            {
                alongUntil=tick+72000;
                Debug.Log("DSP Layout Planner site search: along reached planet="+target.id+" paid="+legPaid+"/"+legTicks);
            }
            if(recall || local!=null && local!=target || tick>=alongUntil)
            {
                if(!recall) SendHome();
                StartBack(tick,target.id);
                return false;
            }
            if(!PrepareLanding(tick,SurfaceGround.TryWalkPoint)) return false;
            BindToPlanet(false);
            ClearLeg();
            along=Along.Here; alongUntil=0;
            Status="현지 동행 · 본진 작업 대기 중";
            alongLast=World.mainPlayer.position; alongIdle=tick; alongTalk=false;
            StartEscort("follow","along");
            AlongNews("along.here");
            return true;
        }
        // True when the flight or the fuel stop owns this tick. Only a local
        // escort or a quoted favour may reach the surface code during a visit.
        private bool TickAlong(long tick)
        {
            var local=World.localPlanet;
            var human=World.mainPlayer;
            if(human==null)
            {
                if(along==Along.Waiting && tick>=alongUntil) CancelAlong("along.timeout");
                return true;
            }
            if(along==Along.Waiting) return TryAlong(tick,local);
            bool here=local!=null && local.id==Planet && human.isAlive && human.planetData==local && !human.sailing;
            if(tick<faultUntil && faultUntil-tick<=18000) return true;
            if(faultUntil>0)
            {
                faultUntil=0; Trouble=null;
                Debug.Log("DSP Layout Planner site search: along retry="+along+" tick="+tick);
            }
            if(!Running && Trouble!=null) return true;
            if(!Running && along!=Along.Here)
                return along!=Along.Fuel || !here || hidden || Escort==null;
            if(Body==null) Materialize();
            if(Body==null || Body.mecha==null || !Body.isAlive || Body.mecha.reactorStorage==null ||
                Body.mecha.reactorStorage.grids==null || Body.package==null || Body.package.grids==null)
            {
                if(alongUntil==0) alongUntil=tick+36000;
                if(tick>=alongUntil) StopAlong();
                return true;
            }
            if(RemoteIndustry.Visitor!=this) RemoteIndustry.Visitor=this;
            if(Following)
            {
                if(along==Along.Out && (!human.isAlive || local!=null && local.id==sphereBase || OtherStar())) SendHome();
                double paid=legPaid;
                Follow(tick,local);
                if(Following && legPaid<legTicks)
                {
                    if(legPaid!=paid) alongUntil=0;
                    else if(alongUntil==0) alongUntil=tick+36000;
                    else if(tick>=alongUntil) StopAlong();
                }
                return true;
            }
            if(here && hidden && local.loaded && local.factoryLoaded && local.factory!=null &&
                local.physics!=null && local.physics.raycastLogic!=null) BindToPlanet(false);
            if(along==Along.Here)
            {
                if(!here && !recall)
                {
                    if(alongUntil==0)
                    {
                        alongUntil=tick+3600;
                        Debug.Log("DSP Layout Planner site search: along orbit until="+alongUntil);
                    }
                    if(human.isAlive && (local==null || local.id==Planet) && tick<alongUntil) return true;
                    alongUntil=0;
                    SendHome();
                }
                if(!recall)
                {
                    alongUntil=0;
                    if(!Running) return hidden || Escort==null;
                    if(hidden || local.factory==null || !local.factoryLoaded)
                    {
                        if(tick-alongIdle>=36000) SendHome();
                        return true;
                    }
                    if(help!=null || (alongLast-human.position).sqrMagnitude>1)
                    { alongLast=human.position; alongIdle=tick; }
                    if(!alongTalk && tick-alongIdle>=1800)
                    { alongTalk=true; AlongNews("along.chat"); }
                    if(tick-alongIdle>=36000)
                    { recall=true; AlongNews("along.idle"); return true; }
                    else
                    {
                        if(Escort==null && help==null) StartEscort("follow","visit");
                        return false;
                    }
                }
                if(here && !hidden && local.factoryLoaded && local.factory!=null && Body.movementState==EMovementState.Fly)
                {
                    if(alongUntil==0) alongUntil=tick+3600;
                    if(tick>=alongUntil) { StopAlong(); return true; }
                    using(new AutomationActor(Body))
                    {
                        Body.mecha.GenerateEnergy(1.0/60);
                        InterplanetaryFlight.AdvanceCompanionHop(Body);
                        InterplanetaryFlight.LandingPending(Body);
                    }
                    return true;
                }
                StartBack(tick,Planet);
                return true;
            }
            if(along==Along.Fuel && tick>=alongUntil)
            {
                EndEscort("fuel timeout");
                along=Along.Parked; recall=true;
                AlongNews("along.limitfuel");
            }
            if(Escort!=null && here && !hidden && CollectItem>0) return false;
            if(along==Along.Parked || tick%60==0)
            {
                StartBack(tick,Planet);
                if(Following) return true;
            }
            if(Escort!=null && here && !hidden) return false;
            using(new AutomationActor(Body)) Body.mecha.GenerateEnergy(1.0/60);
            return true;
        }

        private void StopAlong()
        {
            Running=false;
            alongUntil=0;
            Trouble=Status="동행 중단 · 이동 상태 확인 필요";
            AlongNews("error.stop");
        }

        private bool HomeAttacked()
        {
            var home=World.galaxy.PlanetById(Planet);
            if(Body==null)
            {
                if(home!=null && CompanionConstruction.Recent(home.factory))
                    EnemyGround.Note(home.factory,"skip","follow without body");
                return false;
            }
            return home!=null && CompanionConstruction.Recent(home.factory);
        }

        private bool Follow(long tick,PlanetData local)
        {
            if(!Running && !Finished) return false;
            if(!Following)
            {
                if(local==null || local.type==EPlanetType.Gas || local.id==Planet || !local.factoryLoaded ||
                    World.mainPlayer==null || World.mainPlayer.sailing || !World.mainPlayer.isAlive) return false;
                if(EnemyGround.Active && HomeAttacked()) return false;
                fromPlanet=Planet; toPlanet=local.id;
            }
            var target=Destination;
            var origin=FollowOrigin;
            if(target==null || origin==null || World.mainPlayer==null) return false;
            if(Body==null) Materialize();
            if(Body==null || Body.mecha==null || !Body.isAlive) return false;
            var m=Body.mecha;
            if(SettleReturn()) return false;
            if(!PlanLeg(origin,target,m)) return false;
            return PayLeg(tick,local,target,m);
        }

        private bool PlanLeg(PlanetData origin,PlanetData target,Mecha m)
        {
            if(origin==null || target==null || m==null) return false;
            if(legTicks==0 && origin!=target)
            {
                var source=World.mainPlayer.mecha;
                if(source!=null && m.thrusterLevel<2 && source.thrusterLevel>=2)
                { m.thrusterLevel=source.thrusterLevel; m.maxSailSpeed=source.maxSailSpeed; }
                double speed=m.maxSailSpeed*.75;
                if(m.thrusterLevel<2 || speed<75 || m.thrustPowerPerAcc<=0)
                { Status="행성 간 이동에는 추진기가 필요합니다."; return false; }
                double distance=(origin.uPosition-target.uPosition).magnitude+origin.realRadius+target.realRadius;
                double lift=ExpeditionSimulation.SolidLegOverhead(m.thrustPowerPerAcc,m.walkPower,m.reactorPowerConsRatio);
                double thrust=6*m.thrustPowerPerAcc*m.reactorPowerConsRatio;
                speed=ExpeditionSimulation.ThriftyCruise(distance,speed,InterplanetaryFlight.Acceleration,1,0,lift,thrust,
                    m.coreEnergy,ReactorFuel.Income(m));
                if(!(speed>0)) return false;
                double duration=Math.Ceiling(60*(ExpeditionSimulation.TransitSeconds(distance,speed,InterplanetaryFlight.Acceleration)+
                    ExpeditionSimulation.AtmosphereSeconds(m.walkSpeed)));
                double cost=lift+speed*thrust;
                if(!(duration>0 && cost>0) || double.IsInfinity(duration+cost)) return false;
                legTicks=duration; legEnergy=cost;
            }
            return true;
        }

        private bool PayLeg(long tick,PlanetData local,PlanetData target,Mecha m)
        {
            if(legPaid<legTicks)
            {
                using(new AutomationActor(Body))
                {
                    m.GenerateEnergy(1.0/60);
                    double step=Math.Min(1,legTicks-legPaid);
                    legPaid+=step*EnergyLedger.Pay(m,step*legEnergy/legTicks,4);
                }
                if(legPaid<legTicks) return false;
            }
            if(Visiting) return AlongLanding(tick,local,target);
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
                flightReturn.AttachPilot(Body);
                visible = Body;
                visibleOwner=this;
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
            string away=AwayNote(true);
            if(away!=null) return away;
            if(OnExpedition || Following || Trip!=null || job is IInterplanetaryRun && ((IInterplanetaryRun)job).Travelling) return "지금 수송 중이야";
            if(awaitingLanding || Body==null) return "아직 착륙 전이야";
            if(p==null || !p.isAlive || !Body.isAlive) return "지금은 만날 수 없어";
            if(p.sailing || Body.sailing || p.planetData==null) return "아직 우주에 있어";
            if(Offscreen || World.localPlanet!=Body.planetData || p.planetData!=Body.planetData) return "서로 다른 행성에 있어";
            // A managed-only worker has no Unity component. Keep rejecting destroyed scene controllers.
            return Body.package==null || Body.controller==null && !PhaseAState.HasController(Body,World) ||
                Body.controller.actionWalk==null ? "지금은 움직일 수 없어" : null;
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
            boarding=!joined && (helping || SharedPowerBusy() || CannotWalk()!=null);
            Debug.Log("DSP Layout Planner site search: escort "+mode+" cause="+cause+(boarding ? " waiting=landing" : ""));
            if(!boarding) Join(!joined);
        }
        // Keep the owning support job alive until its last paid step.
        private bool SharedPowerBusy()
        {
            return Running && help!=null && help.Shared!=null;
        }
        private bool Board(long tick)
        {
            if(SharedPowerBusy())
            {
                escortStart=escortMove=tick;
                if(escortUntil>0) escortUntil=tick+10800;
                return false;
            }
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
                var rows=industry.LocalRoutes.Blocks;
                using(new AutomationActor(Body))
                    foreach(var grid in Body.package.grids)
                    {
                        int id=grid.itemId;
                        if(id>0 && grid.count>0 && !escortReserve.ContainsKey(id))
                        {
                            int held=Body.package.GetItemCount(id);
                            int goods=industry.LocalRoutes.PendingRecord!=null ? PendingGoods(Body,id) : rows==null ? 0 : rows.WishReserve(id);
                            int reserved=held-Unreserved(id);
                            escortReserve[id]=goods==0 ? reserved : Math.Max(BagReserve(id,held),reserved-goods);
                            if(goods>0) Debug.Log("DSP Layout Planner site search: wish escort item="+id+" held="+goods+" parked="+escortReserve[id]);
                        }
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
            if(CollectItem>0 && cause!="give" && cause!="unload")
            {
                Debug.Log("DSP Layout Planner site search: help give interrupted cause="+cause+" item="+CollectItem);
                CompanionNews.Report("help.fail",CollectItem,0,0,cause=="blocked" || cause=="unreachable" || cause=="timeout" ?
                    "물건 받으러 가는 길이 막혔어" : "물건을 받기 전에 이동이 중단됐어");
            }
            Escort=null; boarding=false; CollectItem=CollectCount=0;
            if(cause!="switch" && !Running) FinishHelp("paused");
            if(cause!="switch" && !Visiting) escortReserve.Clear();
            StopHandWalk();
            if(Body!=null && Body.controller!=null && Body.controller.actionWalk!=null) Body.controller.actionWalk.moveVelocity=Vector3.zero;
            nextSupplyCheck=0;
            Debug.Log("DSP Layout Planner site search: escort end cause="+cause);
            if(along==Along.Here && (cause=="blocked" || cause=="unreachable")) SendHome();
            if(!Visiting && (cause=="timeout" || cause=="idle")) CompanionNews.Tell("escort.end");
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
            catch(SurfaceRouteUnavailable ex) { StopHandWalk(); escortRetry=tick+(EnemyGround.FogReason(ex.Message) ? 600 : 120); }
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
            if(follow && along!=Along.Here && tick-escortMove>=36000 || !follow && escortUntil>0 && tick>=escortUntil)
            { EndEscort(follow ? "idle" : "timeout"); return; }
            using(new AutomationActor(Body))
            {
                Body.mecha.GenerateEnergy(1.0/60);
                MoveToOrder(); Body.orders.GameTick(tick);
                InterplanetaryFlight.AdvanceCompanionHop(Body);
                if(InterplanetaryFlight.LandingPending(Body)) return;
                if(tick%600==0 && Body.mecha.coreEnergy<.3*Body.mecha.coreEnergyCap)
                {
                    if(Visiting) AlongShortage(Body.mecha.coreEnergyCap);
                    else ReactorFuel.LoadForTravel(Body);
                }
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
            if(!running) industry.LocalRoutes.ReturnDrains(World,GameMain.gameTick,true);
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
            if(Visiting) { SendHome(); return; }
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

        internal string WishHold
        {
            get
            {
                if(!SphereOrder || Finished || Running && Escort==null && GameMain.gameTick>=faultUntil &&
                    industry.LocalRoutes.PendingRecord==null) return null;
                return RequestLabel==null ? null : "공장 작업을 다시 시작한 뒤 요청하세요.";
            }
        }
        internal bool CanWish(CompanionGoal goal,bool chain)
        {
            var b=industry.LocalRoutes.Blocks;
            if(!SphereOrder || Finished || goal==CompanionGoal.Automatic || goal==CompanionGoal.Factory && !chain ||
                b==null || Body==null || Body.planetData==null || Body.planetData.id!=Planet ||
                Body.planetData!=World.localPlanet || Visiting || Body.sailing || industry.LocalRoutes.PendingRecord!=null) return false;
            using(new AutomationActor(Body)) return b.WishHome(Body);
        }
        internal bool WishCue(string cue,int item)
        {
            var rows=industry.LocalRoutes.Blocks;
            return Running && rows!=null && rows.WishCue(cue,item);
        }
        internal string RequestLabel
        {
            get
            {
                var b=industry.LocalRoutes.Blocks;
                if(!SphereOrder || Finished) return null;
                if(industry.LocalRoutes.PendingRecord!=null)
                    return PlanetaryFreight.BlockWorks.PendingWish(industry.LocalRoutes.PendingRecord.Get("blocks"),0,0,false);
                return b==null ? null : b.WishLabel;
            }
        }
        internal void CancelWish()
        {
            var b=industry.LocalRoutes.Blocks;
            if(industry.LocalRoutes.PendingRecord!=null)
            {
                PlanetaryFreight.BlockWorks.PendingWish(industry.LocalRoutes.PendingRecord.Get("blocks"),0,0,true);
                return;
            }
            if(b==null || !b.HasWish || Body==null) return;
            using(new AutomationActor(Body))
            {
                if(b.HandingWish) StopHandWalk();
                b.EndWish("cancel");
            }
        }
        internal void Assign(CompanionGoal goal, int target, int quantity, ProductionOrder order)
        {
            if ((goal == CompanionGoal.Factory) != (order != null) ||
                (goal == CompanionGoal.Research || goal == CompanionGoal.Supply) && target <= 0 ||
                goal == CompanionGoal.Supply && (quantity < 1 || quantity > 100000))
                throw new InvalidOperationException("목표와 수량을 확인하세요.");
            if(Visiting && (Following || Offscreen)) throw new InvalidOperationException("동료 착륙 후 목표를 설정하세요.");
            if(goal==CompanionGoal.Automatic && (!SphereOrder || Finished) && sphereBase!=Planet) CheckSphereHome();
            if(goal==CompanionGoal.Supply && target==1099)
                throw new InvalidOperationException("토양은 가방으로 건넬 수 없습니다.");
            string hold=goal==CompanionGoal.Automatic ? null : WishHold;
            if(hold!=null) throw new InvalidOperationException(hold);
            if(CanWish(goal,order!=null && order.Kind==ProductionOrderKind.Chain && order.Planet==Planet))
            {
                using(new AutomationActor(Body))
                {
                    var b=industry.LocalRoutes.Blocks;
                    bool walking=b.HandingWish;
                    b.Ask(goal,target,quantity,order);
                    b.OfferTripStock(this);
                    if(walking) StopHandWalk();
                }
                return;
            }
            if(!resuming) CancelWish();
            industry.LocalRoutes.ReturnDrains(World,GameMain.gameTick,true);
            if(AlongPending)
            {
                if(Visiting) FinishHelp("left");
                if(RemoteIndustry.Visitor==this) RemoteIndustry.Visitor=null;
                along=Along.None; recall=alongRest=false;
                escortReserve.Clear();
                Debug.Log("DSP Layout Planner site search: along order="+goal+" base="+sphereBase);
            }
            SetRunning(true, "새 목표를 준비하고 있습니다.");
            ConstructionRecovery.SetOrder(World, order);
            if (goal != CompanionGoal.Automatic && SphereOrder && !Finished)
            {
                sphereBase = Planet;
                industry.SetAside = industry.Launch;
                CompanionNews.Tell("order.side");
            }
            // The rockets closed the cube rows. A study needs them again, whatever order came in between.
            openCubes=goal==CompanionGoal.Research && sphereBase==Planet;
            OpenCubes();
            if (goal == CompanionGoal.Automatic)
            {
                bool resume = sphereBase == Planet;
                if (resume)
                {
                    industry.Launch = industry.SetAside;
                    if(!alongRest) CompanionNews.Tell("order.back");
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
                    RestoreSites(Planet,returning);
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

        private void OpenCubes()
        {
            var rows=openCubes ? industry.LocalRoutes.Blocks : null;
            if(rows==null) return;
            openCubes=false;
            Cleanup(()=>rows.OpenValves(true));
        }

        internal byte[] Capture()
        {
            using (new AutomationActor(Body))
            {
                if(Visiting && helpBuild!=null) Cleanup(()=>helpBuild.TakeLot());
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

        // The builder waits for its entire bill. Leave room for inputs and
        // returning lab cubes, and send any larger lot already in the bag.
        private int SupplyLot()
        {
            int due=Quantity-delivered;
            var item=LDB.items.Select(Target);
            if(item==null || item.StackSize<=0 || Body==null || Body.package==null) return due;
            int held=RemoteIndustry.Spendable(Body,Target);
            if(held>=due) return due;
            int room=Math.Max(0,StudyCargo.ParcelRoom(Body,item)-2*item.StackSize);
            int lot=Math.Max(held,Math.Min(10*item.StackSize,held+room));
            return Math.Min(due,lot>0 ? lot : item.StackSize);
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
            if (Goal == CompanionGoal.Supply) return new AutoBuilder(Target, SupplyLot(), FactoryStock.In(Body.factory));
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
            if(industry.LocalRoutes.Blocks!=null && industry.LocalRoutes.Blocks.HandingWish) StopHandWalk();
            if(Visiting)
            {
                if(!Following && !hidden) { Cleanup(EndJob); HideAlong(); }
                return;
            }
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

        // A broken pose or station may be observed every frame. Log each hook once.
        private static readonly HashSet<string> hookWarnings=new HashSet<string>();
        internal static void HookFailure(string operation,Exception error)
        {
            try
            {
                lock(hookWarnings) if(!hookWarnings.Add(operation)) return;
                Debug.LogWarning("DSP Companion "+operation+" failed: "+error.Message);
            }
            catch(Exception) { } // The logger may already be gone during teardown.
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
            retryView=tick+(EnemyGround.FogReason(error.Message) ? 1800 : 180);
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
            flightReturn.CancelFlight(industry.LocalRoutes.PendingRecord);
            industry.Detach();
            Support.Reset();
            if (Body == null) return;
            using (new StudyScope(this))
            using (new AutomationActor(Body))
            {
                if(mending.Planets!=null) mending.Stop();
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
            if(World!=null && World==GameMain.data) LegacyCleanup.ObserveHands(World.mainPlayer);
            industry.LocalRoutes.ReturnDrains(World,tick,false);
            if (spawnFailed || GameMain.isPaused || World != GameMain.data || World.guideRunning) return;
            if(flightReturn.Detached)
            {
                if(!Running && !Finished) return;
                if(Body==null) Materialize();
                SettleReturn();
                return;
            }
            // Check before landing, escort and job waits can bypass AdvanceHelp.
            if(help!=null && !Running && (help.Shared!=null || delivering && !helping))
                using(new AutomationActor(Body)) FinishHelp("paused");
            if(help!=null && help.Action!="build" && (tick<help.Tick ||
                tick-help.Tick>=(help.Action=="power" ? 18000 : helping ? 18000+Math.Min(help.Extra,108000) : 72000)))
                using(new AutomationActor(Body)) FinishHelp(helping ? "timeout" : "queued timeout");
            if(help!=null && help.Owner.Finding!=null)
            {
                if(helping && (tick<help.Progress || tick-help.Progress>=7200) || tick-help.Tick>=(helping ? 18000 : 72000))
                    using(new AutomationActor(Body)) FinishHelp(helping ? "timeout" : "queued timeout");
                else if(Body!=null && (Body.position-help.LastPosition).sqrMagnitude>4)
                { help.LastPosition=Body.position; help.Progress=tick; }
            }
            ObservePlans(tick);
            if(interruptedRequest!=null)
            {
                Debug.Log("DSP Layout Planner site search: help interrupted on load action="+interruptedRequest);
                CompanionNews.Report("help.fail",0,0,0,interruptedRequest=="give" ? "물건을 받기 전에 저장을 불러왔어" :
                    interruptedRequest=="come" || interruptedRequest=="follow" ? "저장을 불러와서 동행이 끊겼어" :
                    "저장을 불러와서 지원이 중단됐어");
                interruptedRequest=null;
            }
            if(interruptedCargo!=null)
            {
                CompanionNews.Report("help.fail",0,0,0,"점검 때 상자에서 꺼낸 "+
                    InspectionRemainder(interruptedCargo[0],interruptedCargo[1])+"는 쓰지 못했어");
                interruptedCargo=null;
            }
            if(interruptedPower>=0)
            {
                Debug.Log("DSP Layout Planner site search: help power interrupted on load item="+interruptedPower);
                CompanionNews.Report("help.fail",interruptedPower,0,0,"하던 작업이 끊겼어");
                interruptedPower=-1;
            }
            if(SettleReturn()) return;
            if(station!=null && !OnExpedition) AdvanceStation(tick);
            if(AlongPending && TickAlong(tick)) return;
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
            if(Visiting && help==null && !boarding) return;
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
            if(!Pinned && (Following || (Body==null || hidden && awaitingLanding) && local!=null && local.id!=Planet))
            {
                if(!Follow(tick,local)) return;
            }
            if (hidden)
            {
                if (local==null || local.id!=Planet || !local.loaded || !local.factoryLoaded ||
                    local.physics==null || local.physics.raycastLogic==null) return;
                if(awaitingLanding && !PrepareLanding(tick,SurfaceGround.TryWalkPoint)) return;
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
            catch (ProductionSiteUnavailable error) { nextBuild=tick+(EnemyGround.FogReason(error.Message) ? 1800 : 180); Status=error.Message; }
        }

        private void TickWork(long tick)
        {
            if(SettleReturn()) return;
            using (new AutomationActor(Body))
            {
                if (tick % 60 == 0) SyncUpgrades(World.mainPlayer.mecha);
                Body.mecha.GenerateEnergy(1.0 / 60);
                if(!OnExpedition)
                {
                    MoveToOrder();
                    Body.orders.GameTick(tick);
                    Body.controller.actionMine.GameTick(tick);
                    InterplanetaryFlight.AdvanceCompanionHop(Body);
                }
                Body.mecha.forge.GameTick(tick, 1f / 60);
                if(!Visiting) Body.mecha.lab.GameTick(tick, 1f / 60);
                if(!Visiting && !OnExpedition) StationFeed.Update(World, Body, tick);
                if (InterplanetaryFlight.LandingPending(Body))
                {
                    Status = InterplanetaryFlight.HopStatus(Body);
                    ObserveHop(tick);
                    return;
                }
                if (Body.factory==null || Body.factory.planet==null || MuzzleClearance.WaitForGround(Body.factory))
                {
                    Status = "작업 행성의 건물과 건설 예정지를 확인하는 중";
                    return;
                }
                if(!Body.sailing) FactoryStock.AdvanceSurvey(Body.factory);
                if(!Body.sailing) MachineStock.Observe(Body.factory,tick);
                if(!Body.sailing && !Visiting) SurfaceSupply.ObserveMiners(Body.factory,tick);
                if(Visiting)
                {
                    if(helpBuild!=null && tick%5==0) ConstructionRecovery.BuildForCompanion(Body);
                    AdvanceHelp(tick);
                    return;
                }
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
                if (!OnExpedition && tick >= nextBuild)
                {
                    nextBuild = tick + 5;
                    if (!away && (!SphereOrder || recovering && job is ConstructionRecovery || industry.LocalRoutes.PendingRecord==null &&
                        (industry.LocalRoutes.Blocks==null || industry.LocalRoutes.Blocks.Safe() || industry.LocalRoutes.Blocks.WaitingHub)))
                        ConstructionRecovery.BuildForCompanion(Body);
                    // Following the person closes the campaign. The favour asked on the way still needs its drones.
                    else if (!away && helping && help!=null) ConstructionRecovery.BuildFavor(Body,help.Before);
                }
                if (away)
                {
                    Waiting = true; WaitingItem = 0;
                    Status = "지정된 공장 행성으로 돌아가면 현장 건설을 재개합니다.";
                    return;
                }
                // Accepted requests survey in AdvanceHelp. Button refreshes never run site searches.
                if((help!=null || Escort!=null || orderSupply!=null || delivering) && job is DysonResearch) ((DysonResearch)job).StopTidying();
                if(AdvanceHelp(tick)) return;
                if(Escort!=null && (!Running || !boarding && !(help!=null && delivering))) return;
                var rows=industry.LocalRoutes.Blocks;
                if(SphereOrder && rows!=null && rows.HasWish && industry.LocalRoutes.PendingRecord==null && !Body.sailing)
                {
                    bool walking=rows.HandingWish;
                    if(tick%60==0 || rows.ReturningWish)
                    {
                        rows.ReviewWish(tick,watch);
                        rows.OfferTripStock(this);
                    }
                    if(rows.HandingWish) { rows.DeliverWish(this,tick); return; }
                    if(walking) StopHandWalk();
                }
                if(openCubes) OpenCubes();
                bool mend=!OnExpedition && mending.Planets!=null && !delivering && handWalk==null && orderSupply==null && !Body.sailing &&
                    Body.planetId==Planet && !Support.Visiting && (!SphereOrder || industry.LocalRoutes.PendingRecord==null) &&
                    (rows==null || !rows.Walking);
                if(!mend && mending.Busy) mending.Stop();
                if(mend && mending.Turn(Body,tick,mending.Busy || HelpBoundary()))
                {
                    Status="공격으로 파손된 설비 복구 중";
                    return;
                }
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
                        // Recovery, unlike DysonResearch, never rebinds a saved flight.
                        if(ReturnBeforeRecovery()) return;
                        if(job is DysonResearch && station!=null && station.Resuming && !OnExpedition) AdvanceStation(tick);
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
                    nextSupplyCheck = tick + (EnemyGround.FogReason(blocked.Message) ? 1800 : 180);
                    return;
                }
                Status = job.Status;
                if (job.Complete)
                {
                    bool finished = !recovering;
                    // CloseJob snapshots the campaign, including any outstanding request.
                    var currentRows=industry.LocalRoutes.Blocks;
                    if(finished && SphereOrder && currentRows!=null && currentRows.HasWish) currentRows.EndWish("campaign finished");
                    if(finished && SphereOrder && currentRows!=null) currentRows.OpenValves(false);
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
                nextSupplyCheck=tick+(EnemyGround.FogReason(blocked.Message) ? 1800 : 180);
            }
        }

        private void FinishGoal(ProductionOrder destination)
        {
            industry.LocalRoutes.ReturnDrains(World,GameMain.gameTick,true);
            if(SphereOrder && industry.LocalRoutes.Blocks!=null && industry.LocalRoutes.Blocks.HasWish)
                industry.LocalRoutes.Blocks.EndWish("campaign finished");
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

        internal int OriginalLimit(PlanetFactory f,StationComponent h,StationStore s)
        {
            return industry.LocalRoutes.OriginalLimit(f,h,s);
        }
        internal bool KeepDrain(CompanionVoice.Question q) { return industry.LocalRoutes.KeepDrain(q.Drain); }
        internal bool Drain(CompanionVoice.Question q,string choice)
        {
            var blocks=industry.LocalRoutes.Blocks;
            return Running && SphereOrder && !Finished && blocks!=null && Body!=null && Body.factory==q.Factory &&
                blocks.DrainChoice(q,choice);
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
                            p.total!=null && (p.total.Length>2 && p.total[2]>0 ? p.total[2]/10d :
                                p.total.Length>1 ? p.total[1] : 0)>0;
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
            string away=AwayNote(false);
            if(away!=null) return away;
            if(Visiting && (along!=Along.Here || recall)) return "이동 준비 중";
            if(Visiting && !Running) return "작업 중지";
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
                    Body.sailing || World.mainPlayer.sailing && !Visiting) FinishHelp("left");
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
                ActivityAlong();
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
                h.Before=ConstructionRecovery.OpenOrders(World);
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
                if(reason=="paused" || reason=="left")
                {
                    CompanionNews.Report("help.fail",0,order.Done,0,reason=="left" ? "건설 현장을 떠났어" : "공동 건설이 중단됐어");
                    return;
                }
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
                return work.MoveNext();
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

            // Looks for plans that are not in the list yet. A finished plan
            // gives its number back, and the next one can carry it again.
            private IEnumerable<int> Survey(Vector3 origin,SortedDictionary<Tuple<float,int>,List<CompanionConstruction.Plan>> groups,
                Dictionary<Vector3,List<CompanionConstruction.Plan>> cells)
            {
                for(int id=1;f.prebuildPool!=null && id<f.prebuildCursor && id<f.prebuildPool.Length;id++)
                {
                    if(id%32==0) yield return 0;
                    CompanionConstruction.Plan known;
                    if(plans.TryGetValue(id,out known) && !known.Removed || !CompanionConstruction.PlayerPlan(f,id)) continue;
                    var g=f.prebuildPool[id];
                    var p=new CompanionConstruction.Plan { Id=id,Item=g.protoId,At=g.pos,Due=g.itemRequired };
                    p.Supported(f);
                    plans[id]=p;
                    left++; order.Amount++;
                    if(!need.ContainsKey(p.Item)) need.Add(p.Item,0);
                    need[p.Item]+=p.Due;
                    var cell=new Vector3(Mathf.Round(p.At.x/16),Mathf.Round(p.At.y/16),Mathf.Round(p.At.z/16));
                    List<CompanionConstruction.Plan> group;
                    if(!cells.TryGetValue(cell,out group))
                    {
                        cells[cell]=group=new List<CompanionConstruction.Plan>();
                        var key=Tuple.Create((p.At-origin).sqrMagnitude,id);
                        while(groups.ContainsKey(key)) key=Tuple.Create(key.Item1+1f,id);
                        groups.Add(key,group);
                    }
                    group.Add(p);
                }
            }

            private IEnumerable<int> Run()
            {
                var origin=npc.World.mainPlayer.position;
                var groups=new SortedDictionary<Tuple<float,int>,List<CompanionConstruction.Plan>>();
                var cells=new Dictionary<Vector3,List<CompanionConstruction.Plan>>();
                var empty=new HashSet<int>();
                // The person goes on planning while the companion builds.
                // The job ends when a last look finds nothing new.
                for(;;)
                {
                    int known=order.Amount;
                    foreach(int step in Survey(origin,groups,cells)) yield return step;
                    if(surveyed && order.Amount==known) yield break;
                    surveyed=true;
                    Log("survey planet="+f.planetId+" open="+left+" new="+(order.Amount-known)+" groups="+groups.Count+" deadline="+(order.Tick+72000));
                    // At each stop use paid ghosts and carried stock before fetching.
                    // Leave fabrication until the available stock has been tried.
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
                            // New plans come before a long wait for parts that the home lacks.
                            known=order.Amount;
                            foreach(int step in Survey(origin,groups,cells)) yield return step;
                            if(order.Amount>known) { stalled=0; revisit=true; stage=1; empty.Clear(); }
                        } while(revisit && stalled<3 && left>0);
                    }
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
                        f.entityPool[s.entityId].battleBaseId!=0 || f.entityPool[s.entityId].storageId!=i || f.entityPool[s.entityId].pos.magnitude>f.planet.realRadius+6 ||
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
                        if(count<own[id] && !npc.Visiting) own[id]=count;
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
            internal int PowerProto;
            internal long PowerGeneration;
            internal object PowerBook;
            internal CompanionVoice.Question Owner;
            internal BuildVisit Visit;
            // Orders that already stood when the favour began. They belong to the campaign.
            internal HashSet<SavedWork> Before;
            internal string Action;
            internal int Entity,Item,Amount,Index,Done,Subject;
            internal int Limit;
            internal int Units;
            internal int Unused;
            internal long Progress;
            internal Vector3 LastPosition;
            internal Func<bool> LinkChanged;
            internal int[] Plugs;
            internal long Capacity;
            internal Vector3 Stand,At;
            internal BuildPreview[] Parts;
            internal SurfacePower.RepairSearch Survey;
            internal AutoBuilder Shared;
            internal IEnumerator<int> Supplies;
            internal PlanetaryFreight.BlockWorks Station;
            internal long StationChecked=-1;
            internal long Short,Seen,Gap,Extra,VerifyAt;
            internal int StationChecks,CachedChecks;
            internal bool Resuming;
            internal MallStock.Box Source;
            internal Vector3 SourceAt;
            internal bool SourceForeign;
            internal long Tick;
        }
        private readonly Dictionary<string,Help> quotes=new Dictionary<string,Help>();
        private Help help,station;
        private string interruptedRequest;
        private int interruptedPower=-1;
        private int[] interruptedCargo;
        private AutoBuilder helpBuild;
        private bool helping;
        internal string PowerStatus
        {
            get
            {
                if(station!=null && help==null) return "발전소 건설 요청 진행 중";
                if(help==null || help.Action!="power") return null;
                if(help.Shared!=null) return "진행 중인 전력망 지원 계속";
                if(!helping) return help.Parts==null ? "발전 설비 자리 확인 중" : "전력망 지원 대기";
                return help.Supplies!=null ? "발전 설비 자재 준비 중" : "전력망 지원 중";
            }
        }
        internal string Helping { get { return helping && help!=null ? help.Action : null; } }
        internal bool HelpNeedsLine { get { return helping && helpBuild!=null && helpBuild.Fabricating; } }
        // The game can retire either network ID when a new node joins two grids.
        internal static PowerNetwork RequestNetwork(PlanetFactory f,int entity,Vector3 at,bool node)
        {
            var ps=f==null ? null : f.powerSystem;
            if(ps==null || ps.netPool==null || f.entityPool==null || entity<=0 ||
                entity>=f.entityCursor || entity>=f.entityPool.Length) return null;
            var e=f.entityPool[entity];
            if(e.id!=entity || e.pos!=at) return null;
            int grid;
            if(node)
            {
                int n=e.powerNodeId;
                if(ps.nodePool==null || n<=0 || n>=ps.nodePool.Length || ps.nodePool[n].id!=n ||
                    ps.nodePool[n].entityId!=entity) return null;
                grid=ps.nodePool[n].networkId;
            }
            else
            {
                int c=e.powerConId;
                if(ps.consumerPool==null || c<=0 || c>=ps.consumerPool.Length || ps.consumerPool[c].id!=c ||
                    ps.consumerPool[c].entityId!=entity) return null;
                grid=ps.consumerPool[c].networkId;
            }
            return grid>0 && grid<ps.netPool.Length && ps.netPool[grid]!=null &&
                ps.netPool[grid].id==grid ? ps.netPool[grid] : null;
        }
        // A foreign machine has generation zero. Invalidate its request on
        // removal too, even when another machine reuses all the same ids.
        internal static void LostPowerTarget(PlanetFactory f,int id)
        {
            var npc=visibleOwner;
            var h=npc==null ? null : npc.help;
            if(h!=null && h.Action=="power" && h.Owner!=null && h.Owner.Factory==f && h.Entity==id)
                h.PowerProto=0;
        }
        private static PowerNetwork PowerTarget(Help h)
        {
            var f=h.Owner.Factory;
            var grid=RequestNetwork(f,h.Entity,h.At,false);
            if(grid==null || h.PowerProto<=0 || f.entityPool[h.Entity].protoId!=h.PowerProto ||
                FactoryStock.Generation(f,h.Entity)!=h.PowerGeneration) return null;
            h.PowerBook=SurfacePower.NetworkBook(grid);
            return grid;
        }
        // The consumer only names the grid. Once the job is paid for, its
        // nearest neighbour on the same grid can stand in for it.
        private static bool Reanchor(Help h,AutoBuilder paid)
        {
            var f=h.Owner.Factory;
            var ps=f==null ? null : f.powerSystem;
            if(ps==null || ps.netPool==null || ps.consumerPool==null || f.entityPool==null) return false;
            int grid=paid==null ? 0 : paid.HelpGridOf();
            bool proven=grid>0;
            if(!proven) grid=h.Owner.Grid;
            if(grid<=0 || grid>=ps.netPool.Length || ps.netPool[grid]==null || ps.netPool[grid].id!=grid) return false;
            if(!proven && h.PowerBook!=SurfacePower.NetworkBook(ps.netPool[grid])) return false;
            int best=0;
            // Without a standing generator the old number may name another grid by now.
            float near=proven ? float.MaxValue : 3600;
            foreach(int c in ps.netPool[grid].consumers)
            {
                if(c<=0 || c>=ps.consumerCursor || c>=ps.consumerPool.Length) continue;
                var pc=ps.consumerPool[c];
                if(pc.id!=c || pc.networkId!=grid || pc.entityId<=0 || pc.entityId>=f.entityCursor ||
                    f.entityPool[pc.entityId].id!=pc.entityId || f.entityPool[pc.entityId].powerConId!=c) continue;
                float away=(f.entityPool[pc.entityId].pos-h.At).sqrMagnitude;
                if(away<near) { near=away; best=pc.entityId; }
            }
            if(best==0) return false;
            h.Entity=best; h.At=f.entityPool[best].pos; h.PowerProto=f.entityPool[best].protoId;
            h.PowerGeneration=FactoryStock.Generation(f,best);
            Debug.Log("DSP Layout Planner site search: help power anchor="+best+" grid="+grid+" proven="+proven);
            return true;
        }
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
                if(ps==null || ps.genPool==null || e.powerGenId<=0 || e.powerGenId>=ps.genPool.Length) return false;
                var gen=ps.genPool[e.powerGenId];
                // ValidTarget rechecks the current largest grid. A retired ID can no longer own this generator.
                int old=h.Owner.Grid;
                bool retired=ps.netPool!=null && old>0 && (old>=ps.netPool.Length || ps.netPool[old]==null || ps.netPool[old].id!=old);
                return gen.id==e.powerGenId && gen.entityId==e.id && gen.fuelCount==0 &&
                    (h.Owner.Finding!=null || gen.networkId==old || retired && gen.networkId>0 &&
                    gen.networkId<ps.netPool.Length && ps.netPool[gen.networkId]!=null && ps.netPool[gen.networkId].id==gen.networkId) &&
                    (h.Item==0 || Suitable(h.Item,gen.fuelMask));
            }
            if(ShortGrid(h)) h.Short=GameMain.gameTick;
            return Lacking(h) && PowerTarget(h)!=null;
        }
        // Miners and machines rest for moments. A shortage is over after half a minute without one.
        private static bool Lacking(Help h)
        {
            return h.Short>0 && GameMain.gameTick-h.Short<1800;
        }
        private static bool ShortGrid(Help h)
        {
            var grid=PowerTarget(h);
            return grid!=null && grid.consumerRatio<.97;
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
            if(h.Action!="power" || !SphereOrder || !PlayerStock.Grown(h.Owner.Factory) ||
                Support.WorkingGrid(h.Owner.Factory,h.Owner.Grid)) return false;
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
                if(net.consumerRatio>=.97) return null;
                h.Gap=net.energyRequired-net.energyCapacity;
                int limit=64;
                foreach(int c in net.consumers)
                {
                    if(--limit<0) break;
                    if(c<=0 || c>=ps.consumerCursor || c>=ps.consumerPool.Length) continue;
                    var pc=ps.consumerPool[c];
                    if(pc.id==c && pc.networkId==q.Grid && pc.entityId>0 && pc.entityId<f.entityPool.Length &&
                        f.entityPool[pc.entityId].id==pc.entityId && f.entityPool[pc.entityId].powerConId==c)
                    { h.Entity=pc.entityId; if(pc.requiredEnergy>0) break; }
                }
            }
            else
            {
                if(q.Targets==null || q.Targets.Length==0 || q.ValidTarget==null ||
                    (q.Finding!=null ? q.Finding.Favour!=action :
                    q.Cue!=(action=="link" ? "hint.grid" : action=="fuel" ? "hint.fuel" : "hint.station"))) return null;
                h.Entity=q.Targets[0];
            }
            if(h.Entity<=0 || h.Entity>=f.entityPool.Length) return null;
            var e=f.entityPool[h.Entity]; h.At=e.pos; h.Subject=action=="power" ? 0 : e.protoId;
            if(action=="power")
            {
                h.PowerProto=e.protoId;
                h.PowerGeneration=FactoryStock.Generation(f,h.Entity);
            }
            if(!LiveHelp(h))
            {
                if(action!="fuel" || q.Finding!=null || !NextGenerator(h)) return null;
                e=f.entityPool[h.Entity];
            }
            if(action=="power") { h.Stand=h.At; return h; }
            refusal="stock";
            if(action=="fuel" || action=="drones")
            {
                int mask=action=="fuel" ? f.powerSystem.genPool[e.powerGenId].fuelMask : 0;
                if(q.Finding!=null) return InspectionSource(h,mask);
                h.Amount=action=="fuel" ? 10*(q.Targets.Length-h.Index) : 10;
                foreach(var g in Body.package.grids)
                    if(g.count>0 && Suitable(g.itemId,mask) && Unreserved(g.itemId)>0)
                    { h.Item=g.itemId; return h; }
                foreach(var b in MallStock.In(f).Concat(PlayerStock.Shelves(f)).Where(b=>Suitable(b.Item,mask) &&
                    b.Entity>0 && b.Entity<f.entityPool.Length && !AutoBuilder.LogisticsBench.Reserved(f,b.Entity))
                    .OrderBy(b=>FactoryStock.Foreign(f,b.Entity))
                    .ThenBy(b=>(f.entityPool[b.Entity].pos-Body.position).magnitude+(f.entityPool[b.Entity].pos-h.At).magnitude))
                    if(MallStock.LivePickupCount(f,b)>0 && Room(Body.package,b.Item,1,false)>0)
                    {
                        h.Item=b.Item; h.Source=b;
                        h.SourceAt=f.entityPool[b.Entity].pos; h.SourceForeign=FactoryStock.Foreign(f,b.Entity);
                        return h;
                    }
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
                foreach(float around in q.Finding==null ? new[]{30f,10f,0f} : InspectionSizes(q.Targets.Length))
                {
                    h.Plugs=null;
                    var loads=q.Finding==null ? Unpowered(f,h.Entity,around) : InspectionLoads(h,(int)around);
                    if(loads==null) { h.Parts=null; continue; }
                    served=q.Finding==null ? loads.Length : h.Limit;
                    h.Parts=power.Link(power.BlockGrid(),loads,e.pos,h.Stand,reach);
                    if(h.Parts!=null && h.Parts.Length>0 && h.Parts.Length<=4)
                    {
                        if(q.Finding!=null) q.LinkPole=h.Parts[0].item.ID;
                        if(q.Finding==null || InspectionPoles(h)) break;
                        q.LimitNote=CompanionLines.InspectionNote("poles",0);
                        h.Parts=null;
                    }
                }
                refusal="poles="+(h.Parts==null ? -1 : h.Parts.Length)+" entity="+h.Entity;
                if(h.Parts!=null && q.Finding==null && !PolesInReach(f,h.Parts)) return null;
                if(h.Parts==null || h.Parts.Length==0 || h.Parts.Length>4 ||
                    h.Parts.Any(p=>!p.desc.isPowerNode || p.desc.isPowerGen)) return null;
                if(Visiting && h.Parts.GroupBy(p=>p.item.ID).Any(g=>escortReserve.ContainsKey(g.Key) &&
                    escortReserve[g.Key]>0 && Unreserved(g.Key)<g.Count())) return null;
                Debug.Log("DSP Layout Planner site search: help quote action=link entity="+h.Entity+" poles="+h.Parts.Length+" serves="+served);
            }

            return h;
        }
        private static IEnumerable<float> InspectionSizes(int count)
        {
            for(;count>0;count/=2) yield return count;
        }
        private Help InspectionSource(Help h,int mask)
        {
            var q=h.Owner;
            var f=q.Factory;
            int targets=q.Targets.Length;
            var seen=new HashSet<int>();
            foreach(var g in Body.package.grids)
            {
                if(g.count<=0 || !seen.Add(g.itemId) || !Suitable(g.itemId,mask)) continue;
                InspectionCandidate(h,g.itemId,null,Unreserved(g.itemId));
                if(h.Limit==targets) break;
            }
            if(h.Limit<targets)
            {
                var room=new Dictionary<int,int>();
                var gaps=new Dictionary<int,int>();
                Func<MallStock.Box,bool> matches=b=>b!=null && b.Entity>0 && b.Entity<f.entityPool.Length &&
                    Suitable(b.Item,mask);
                var boxes=MallStock.In(f);
                // Share one live export survey across competing boxes. Take checks it again after the walk.
                if(boxes.Any(b=>matches(b) && b.FeedsAnotherLine(f)))
                {
                    FactoryStock.BeforePickup(f,"inspect");
                    boxes=MallStock.In(f);
                }
                foreach(var b in boxes.Concat(PlayerStock.Shelves(f)).Where(matches)
                    .Where(b=>!AutoBuilder.LogisticsBench.Reserved(f,b.Entity)).OrderBy(b=>FactoryStock.Foreign(f,b.Entity))
                    .ThenBy(b=>(f.entityPool[b.Entity].pos-Body.position).magnitude+
                    (f.entityPool[b.Entity].pos-h.At).magnitude))
                {
                    int capacity;
                    if(!room.TryGetValue(b.Item,out capacity))
                    {
                        int own=gaps[b.Item]=InspectionGap(b.Item);
                        room[b.Item]=capacity=own>1000000 ? 0 : Room(Body.package,b.Item,own+targets*(mask==0 ? 1 : 10),false);
                    }
                    int gap=gaps[b.Item];
                    if(capacity-gap<=h.Limit) continue;
                    InspectionCandidate(h,b.Item,b,Math.Min(capacity,b.PickupCount(f))-gap);
                    if(h.Limit==targets) break;
                }
                if(h.Source!=null) h.Amount+=gaps[h.Item];
            }
            if(h.Limit==0) { q.LimitNote=CompanionLines.InspectionNote("cargo",0); return null; }
            Debug.Log("DSP Layout Planner site search: inspect source action="+h.Action+" item="+h.Item+
                " box="+(h.Source==null ? 0 : h.Source.Entity)+" count="+h.Limit+" each="+h.Units+
                " reserve="+(h.Amount-h.Limit*h.Units));
            return h;
        }
        private static void InspectionCandidate(Help h,int item,MallStock.Box source,int available)
        {
            // The bag and then the boxes are visited in order of travel distance.
            if(available<=h.Limit) return;
            var candidate=new Help { Owner=h.Owner,Entity=h.Entity,Action=h.Action,Item=item };
            if(InspectionCargo(candidate,available)==null || candidate.Limit<=h.Limit) return;
            h.Item=item; h.Source=source; h.Limit=candidate.Limit; h.Amount=candidate.Amount; h.Units=candidate.Units;
            if(source!=null)
            {
                h.SourceAt=h.Owner.Factory.entityPool[source.Entity].pos;
                h.SourceForeign=FactoryStock.Foreign(h.Owner.Factory,source.Entity);
            }
        }
        private static int InspectionMinimum(Help h)
        {
            if(h.Action=="drones") return 1;
            var f=h.Owner.Factory;
            var gen=f.powerSystem.genPool[f.entityPool[h.Entity].powerGenId];
            double rate=ThermalFuelBudget.FullLoad(gen.useFuelPerTick,LDB.items.Select(h.Item).HeatValue);
            return (int)Math.Max(1,Math.Min(5,Math.Ceiling(5*rate)));
        }
        private static Help InspectionCargo(Help h,int available)
        {
            if(available<=0) return null;
            h.Limit=Math.Min(available/InspectionMinimum(h),h.Owner.Targets.Length);
            if(h.Limit==0) return null;
            h.Units=h.Action=="drones" ? 1 : Math.Min(10,available/h.Limit);
            h.Amount=h.Limit*h.Units;
            return h;
        }
        // HelpMaterials makes three by hand at most. Do not offer more.
        private bool PolesInReach(PlanetFactory f,BuildPreview[] parts)
        {
            if(AutoBuilder.HelpCell(f)) return true;
            foreach(var g in parts.GroupBy(p=>p.item.ID))
            {
                int left=g.Count()-3-Unreserved(g.Key);
                if(left>0) foreach(var b in HelpStores(f,g.Key))
                    if(PlayerStock.FromPlayer!=PlayerStock.Policy.None || !FactoryStock.Foreign(f,b.Entity))
                        left-=MallStock.LivePickupCount(f,b);
                if(left>0) return false;
            }
            return true;
        }
        private bool InspectionPoles(Help h)
        {
            return h.Parts.GroupBy(p=>p.item.ID).All(g=>Unreserved(g.Key)>=g.Count());
        }
        private Func<bool> InspectionLinkInputs(CompanionVoice.Question q)
        {
            var f=q.Factory;
            var at=q.Finding.First.At;
            int revision=GroundNews.Revision(f),terrain=GroundNews.Terrain(f);
            int nodes=f.powerSystem.nodeCursor,poles=Math.Min(4,Unreserved(q.LinkPole));
            float reach=Body.mecha.buildArea;
            return ()=>{
                if(f.powerSystem==null || f.powerSystem.nodeCursor!=nodes || GroundNews.Terrain(f)!=terrain ||
                    GroundNews.Touched(f,revision,at,reach+80) || Body.mecha.buildArea!=reach ||
                    Math.Min(4,Unreserved(q.LinkPole))!=poles) return true;
                revision=GroundNews.Revision(f);
                return false;
            };
        }
        private static BuildPreview[] InspectionLoads(Help h,int limit)
        {
            var q=h.Owner;
            var f=q.Factory;
            var ps=f.powerSystem;
            var loads=new List<BuildPreview>();
            var ids=new List<int>();
            if(f.entityConnPool==null) return null;
            for(int i=0;i<limit;i++)
            {
                int id=q.Targets[i];
                if(!q.ValidTarget(id))
                {
                    if(h.Plugs!=null) continue; // Rechecking an accepted plan with fewer loads.
                    return null;
                }
                if(id>=f.entityConnPool.Length/16) return null;
                ids.Add(id);
                loads.AddRange(InspectionLoad(f,f.entityPool[id]));
                for(int slot=0;slot<16;slot++)
                {
                    int peer,port; bool output;
                    f.ReadObjectConn(id,slot,out output,out peer,out port);
                    if(peer<=0 || peer>=f.entityCursor || peer>=f.entityPool.Length) continue;
                    var arm=f.entityPool[peer];
                    int c=arm.powerConId;
                    if(arm.id!=peer || arm.inserterId<=0 || c<=0 || c>=ps.consumerCursor || c>=ps.consumerPool.Length ||
                        ps.consumerPool[c].id!=c || ps.consumerPool[c].entityId!=peer || ps.consumerPool[c].networkId!=0 ||
                        ids.Contains(peer)) continue;
                    ids.Add(peer);
                    loads.AddRange(InspectionLoad(f,arm));
                }
            }
            h.Limit=limit; h.Plugs=ids.ToArray();
            return loads.ToArray();
        }
        private bool InspectionQuote(Help h,bool commit)
        {
            var q=h.Owner;
            for(int i=0;i<h.Limit;i++)
                if(!q.Finding.Target(q.Factory,q.Targets[i])) return false;
            string cost;
            if(h.Parts!=null)
            {
                if(!InspectionPoles(h)) return false;
                cost=string.Join(", ",h.Parts.GroupBy(p=>p.item.ID).Select(g=>
                    CompanionActivity.ItemName(g.Key)+" "+g.Count()+"개").ToArray());
            }
            else
            {
                int available=h.Source==null ? Unreserved(h.Item) : commit ? MallStock.LivePickupCount(q.Factory,h.Source) :
                    h.Source.PickupCount(q.Factory);
                int gap=h.Amount-h.Limit*h.Units;
                if(available<h.Amount || h.Source!=null && (InspectionGap(h.Item)!=gap ||
                    commit && Room(Body.package,h.Item,h.Amount,false)<h.Amount)) return false;
                cost=CompanionActivity.ItemName(h.Item)+" "+h.Amount+"개";
                if(gap>0) cost+=" (보관 "+gap+"개 포함)";
            }
            cost=h.Limit+"/"+q.Finding.Remaining+"대 · "+cost;
            if((commit || q.Cost!=null) && q.Cost!=cost) { q.Requote=true; return false; }
            q.Cost=cost;
            q.LimitNote=h.Limit<q.Finding.Remaining ? CompanionLines.InspectionNote("limit",h.Limit) : null;
            return true;
        }
        internal void ClearInspectionQuotes()
        {
            for(int i=0;i<3;i++)
            {
                quotes.Remove("fuel/inspect/"+i);
                quotes.Remove("link/inspect/"+i);
                quotes.Remove("drones/inspect/"+i);
            }
        }
        private static BuildPreview[] InspectionLoad(PlanetFactory f,EntityData e)
        {
            var pc=f.powerSystem.consumerPool[e.powerConId];
            var item=LDB.items.Select(e.protoId);
            return new[]{new BuildPreview { item=item,desc=item.prefabDesc,lpos=pc.plugPos,lpos2=pc.plugPos,
                lrot=e.rot,lrot2=e.rot,parameters=new int[0] }};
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
            var net=PowerTarget(h);
            if(net==null) return false;
            long gap=net.energyRequired-net.energyCapacity;
            if(gap>0) h.Gap=gap;
            else if(Lacking(h)) gap=h.Gap;
            if(log) Debug.Log("DSP Layout Planner site search: help power quote grid="+net.id+
                " required="+net.energyRequired+" capacity="+net.energyCapacity+" gap="+gap+" planned="+h.Capacity+" J/tick");
            return gap>0 && h.Capacity>0;
        }
        private static bool RejectQuote(Help h,long tick)
        {
            h.Entity=0; h.Tick=tick; h.Survey=null; h.Parts=null; h.LinkChanged=null;
            return false;
        }
        internal bool Quoting(string action)
        {
            return help!=null && help.Action==action && help.Survey!=null;
        }

        internal static bool CanOfferPower(long gap,long wind,double ratio,bool plants)
        {
            return gap>0 && ratio<.97 && (wind>0 && gap<=PlanetPowerSites.MaxAdditions*wind || plants && ratio>=.1);
        }
        private bool PowerOffer(CompanionVoice.Question q,bool commit)
        {
            var f=q.Factory;
            var ps=f.powerSystem;
            var history=World.history;
            if(history==null || f.planet==null || f.entityPool==null || ps==null || ps.netPool==null ||
                ps.consumerPool==null || q.Grid<=0 || q.Grid>=ps.netPool.Length) return false;
            var grid=ps.netPool[q.Grid];
            if(grid==null || grid.id!=q.Grid || grid.consumers==null || grid.consumers.Count==0 ||
                grid.consumerRatio>=.97 || grid.energyRequired<=grid.energyCapacity) return false;
            var wind=history.ItemUnlocked(2203) ? LDB.items.Select(2203) : null;
            long unit=wind==null || wind.prefabDesc==null ? 0 : (long)(f.planet.windStrength*(float)wind.prefabDesc.genEnergyPerTick);
            if(!CanOfferPower(grid.energyRequired-grid.energyCapacity,unit,grid.consumerRatio,
                (history.ItemUnlocked(2204) || history.ItemUnlocked(2211)) && history.ItemUnlocked(2011))) return false;
            if(!commit) return true;
            var h=QuoteHelp("power",q);
            if(h==null)
            {
                Debug.Log("DSP Layout Planner site search: help power refused=target grid="+q.Grid);
                CompanionNews.Report("help.fail",0,0,0,"연결할 설비를 찾지 못했어");
                return true;
            }
            h.Shared=Support.ClaimGrid(f,q.Grid);
            help=h;
            ActivityAlong();
            HelpLog(h.Shared==null ? "queued" : "takeover");
            if(h.Shared!=null) CompanionNews.Tell("help.grid");
            return true;
        }
        internal bool RequestHelp(string action,CompanionVoice.Question q,bool commit)
        {
            if(Visiting && (along!=Along.Here || recall || action=="power" || !Running)) return false;
            if(action=="build") return BuildRequest(q,commit);
            if(q==null || q.Factory==null) return false;
            if(help!=null || action=="power" && station!=null || Escort==null && (Finished || !Running) ||
                !Running && delivering || CannotCome()!=null || Body.factory==null ||
                Body.factory!=q.Factory || Body.package==null) return false;
            long tick=GameMain.gameTick,begin=0;
            Help quote;
            string key=q.Finding==null ? action : action+"/inspect/"+q.Finding.Rank;
            bool inspectionLink=q.Finding!=null && action=="link";
            quotes.TryGetValue(key,out quote);
            if(q.Finding!=null && commit && (quote==null || quote.Owner!=q || quote.Entity==0)) return false;
            if(inspectionLink && quote!=null && quote.Owner!=q && quote.Owner.Finding==q.Finding &&
                tick>=quote.Tick && tick-quote.Tick<600) return false;
            try
            {
                using(new AutomationActor(Body))
                {
                    if(action=="power")
                    {
                        if(CompanionConstruction.Zone(q.Factory) || CompanionConstruction.AttackRunning(q.Factory,tick)) return false;
                        if(q.Cue!="power.spare") return PowerOffer(q,commit);
                    }
                    if(quote==null || q.Finding!=null && (quote.Owner!=q || !inspectionLink && quote.Entity==0 && tick-quote.Tick>=600) ||
                        inspectionLink && (commit || tick-quote.Tick>=600) && (quote.LinkChanged==null || quote.LinkChanged()) ||
                        quote.Owner.Factory!=q.Factory || quote.Owner.Grid!=q.Grid ||
                        tick<quote.Tick || (quote.StationChecked<0 || tick-quote.StationChecked>=300) &&
                        (!inspectionLink && tick-quote.Tick>=(quote.Entity==0 ? (action=="fuel" || action=="drones" ? 300 : 3600) : 1800) ||
                        action=="power" && q.Cue=="power.spare" && quote.Owner.Cue!=q.Cue ||
                        quote.Owner.Targets!=q.Targets && (quote.Entity!=0 || q.Targets==null ||
                            quote.Owner.Targets==null || !q.Targets.SequenceEqual(quote.Owner.Targets))))
                    {
                        begin=System.Diagnostics.Stopwatch.GetTimestamp();
                        if(commit && q.Finding!=null && !inspectionLink) return false;
                        quotes[key]=quote=new Help { Owner=q,Action=action,Tick=tick };
                        if(inspectionLink) q.LimitNote=null;
                        if(action!="power") quotes[key]=quote=QuoteHelp(action,q) ?? quote;
                        if(inspectionLink) quote.LinkChanged=InspectionLinkInputs(q);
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

                    if(quote.Source!=null && !HelpBoxLive(q.Factory,quote.Source,quote.SourceAt,quote.SourceForeign))
                        return RejectQuote(quote,tick);
                    if(q.Finding==null && quote.Item>0 && (quote.Source==null ? Unreserved(quote.Item)<=0 :
                        MallStock.LivePickupCount(q.Factory,quote.Source)<=0)) return RejectQuote(quote,tick);
                    if(q.Finding!=null && !InspectionQuote(quote,commit)) return RejectQuote(quote,tick);
                    if(commit)
                    {
                        quote.Owner=q; quote.Tick=tick; quotes.Remove(key);
                        if(q.Finding!=null) { quote.Progress=tick; quote.LastPosition=Body.position; }
                        if(q.Finding!=null) Debug.Log("DSP Layout Planner site search: inspect commit action="+action+
                            " count="+quote.Limit+" cost="+q.Cost);
                        if(quote.Station!=null)
                        {
                            if(!quote.Station.PowerAnchor(q.Grid,out quote.Entity,out quote.At)) return false;
                            station=quote;
                            Support.ClaimGrid(q.Factory,q.Grid);
                            station.Station.AskPower(station.Subject);
                            Debug.Log("DSP Layout Planner site search: help power station queued item="+station.Subject+
                                " checks="+station.StationChecks+" cached="+station.CachedChecks+" checked="+station.StationChecked);
                        }
                        else { help=quote; ActivityAlong(); HelpLog("queued"); }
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
                    if(ms>3 || inspectionLink) Debug.Log("DSP Layout Planner site search: help quote action="+action+" ms="+ms.ToString("F2")+
                        " result="+(quote==null || quote.Entity==0 && quote.Station==null ? "failed" : quote.Survey!=null ? "searching" : "ready")+
                        (inspectionLink ? " rank="+q.Finding.Rank+" tick="+tick+" commit="+commit : ""));
                }
            }
        }
        private void HelpLog(string result)
        {
            Debug.Log("DSP Layout Planner site search: help "+help.Action+" entity="+help.Entity+" result="+result+
                " n="+help.Done+" elapsed="+(GameMain.gameTick-help.Tick)+" grid="+help.Owner.Grid+" item="+help.Subject);
        }
        private void DelayPlanHint()
        {
            planHint=GameMain.gameTick+72000;
            Debug.Log("DSP Layout Planner site search: help build hint after="+planHint);
        }
        private static string InspectionRemainder(int item,int count)
        {
            Debug.Log("DSP Layout Planner site search: inspect remainder item="+item+" count="+count);
            return CompanionActivity.ItemName(item)+" "+count+"개";
        }
        private static void PartialPower(Help h,string detail)
        {
            string key="help.part.power";
            if(CompanionLines.Find(ref key)==null || key!="help.part.power") key="help.fail";
            Debug.Log("DSP Layout Planner site search: help power partial item="+h.Subject+" n="+h.Done+" cue="+key);
            CompanionNews.Report(key,h.Subject,h.Done,0,detail);
        }
        private void FinishHelp(string result)
        {
            if(help==null) return;
            var h=help;
            if(h.Action=="power" && (helpBuild!=null || h.Shared!=null) && result!="built" && result!="partial")
            {
                h.Done=0;
                Cleanup(()=>{
                    var grid=PowerTarget(h);
                    if(grid==null && Reanchor(h,helpBuild ?? h.Shared)) grid=PowerTarget(h);
                    if(grid==null) return;
                    h.Owner.Grid=grid.id;
                    h.Done=(helpBuild ?? h.Shared).HelpGridCount(grid.id);
                });
            }
            Cleanup(()=>HelpLog(result));
            if(h.Action=="build" && h.Visit==null && result!="changed") DelayPlanHint();
            if(h.Visit!=null)
            {
                using(new AutomationActor(Body))
                {
                    if(Visiting && helpBuild!=null) Cleanup(()=>helpBuild.TakeLot());
                    Cleanup(()=>h.Visit.Close(result));
                    if(result!="left") Cleanup(h.Visit.Remainder);
                    StopHandWalk();
                }
            }
            else if(result=="partial" || result=="shared partial")
            {
                PartialPower(h,h.Done>0 ? "발전기 "+h.Done+"대를 지었지만 전력이 더 필요해" : "전력망을 손봤지만 아직 전기가 모자라");
            }
            else
            {
                string cue,why=null;
                if(h.Unused>0 && h.Amount>0)
                {
                    cue="help.fail";
                    why="상자에서 꺼낸 "+InspectionRemainder(h.Item,h.Unused)+"는 쓰지 못했어";
                }
                else if(result=="shared") cue="power.back";
                else if(result=="done" || result=="built" || result=="loaded" || result=="changed" && h.Done>0)
                    cue=h.Action=="fuel" ? "help.done.fuel" : h.Action=="drones" ? "help.done.drones" :
                        h.Action=="link" ? "help.done.link" : "help.done.power";
                else if(result=="changed") cue="help.gone";
                else
                {
                    cue="help.fail";
                    why=result=="empty" ? (h.Action=="fuel" ? "쓸 수 있는 연료가 없어" : "남는 드론이 없어") :
                        result=="queued timeout" || result=="limit" ? "하던 일이 길어졌어" : result=="timeout" ? "시간이 너무 걸렸어" :
                        result=="interrupted" ? "하던 작업이 끊겼어" : result=="link" ? "전력망이 안 이어졌어" :
                        result=="plant" ? "풍력으로는 어렵고 쓸 수 있는 발전소도 없어" :
                        result=="sorter" ? "풍력으로는 어렵고 연료를 넣을 분류기가 없어" :
                        result=="feed" ? "풍력으로는 어렵고 연결할 연료 공급원도 없어" :
                        result=="site" ? "전력망에 연결할 발전 설비 자리를 못 찾았어" :
                        result=="bench" ? "조립기에서 부품을 만들 수 없어" : result=="room" ? "가방에 자리가 없어" :
                        result=="danger" ? "교전 중이라 지을 수 없어" : result=="left" ? "작업 현장을 떠났어" :
                        result=="paused" ? "작업이 중지됐어" : result=="stock" ? "자재가 모자라" : result=="target" ? "연결할 설비가 바뀌었어" :
                        result=="gap" ? "필요한 발전량이 달라졌어" : "작업이 막혔어";
                }
                if(cue=="help.fail" && h.Done>0) why=(h.Action=="drones" ? "드론 "+h.Done+"대는 넣었는데 " :
                    h.Action=="power" ? "발전기 "+h.Done+"대는 지었는데 " : "발전기 "+h.Done+"대는 채웠는데 ")+why;
                if(cue=="help.fail" && h.Action=="power" && h.Done>0) PartialPower(h,why);
                else CompanionNews.Report(cue,h.Subject,h.Done,0,why);
                if(h.Unused>0 && cue!="help.fail")
                    CompanionNews.Report("help.return.build",0,0,0,InspectionRemainder(h.Item,h.Unused));
            }
            if(helping && h.Visit==null) StopHandWalk();
            if(helping && !Visiting && industry.LocalRoutes.Blocks!=null) industry.LocalRoutes.Blocks.HoldClock(GameMain.gameTick-
                (h.Action=="power" ? h.Progress : h.Tick));
            if(h.Action=="power") Support.ReleaseGrid();
            if(helping && (h.Action=="power" || h.Action=="link")) industry.VisitFloor=null;
            if(h.Supplies!=null) Cleanup(h.Supplies.Dispose);
            var old=helpBuild;
            help=null; helpBuild=null; helping=false;
            if(old!=null) Cleanup(old.Dispose);
        }
        private bool HelpBoundary()
        {
            if(OnExpedition) return false;
            if(Visiting) return AutoBuilder.CanStartSurfaceOrder(Body) && Body.mecha.forge.tasks.Count==0;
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
            while(++h.Index<(h.Limit>0 ? h.Limit : h.Owner.Targets.Length))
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
            if(h.Plugs!=null) foreach(int id in h.Plugs)
            {
                if(id<=0 || id>=f.entityPool.Length || f.entityPool[id].id!=id) continue;
                int plug=f.entityPool[id].powerConId;
                if(plug<=0) continue;
                if(plug>=ps.consumerPool.Length || ps.consumerPool[plug].entityId!=id ||
                    ps.consumerPool[plug].networkId<=0) return false;
            }
            var e=f.entityPool[h.Entity];
            int c=e.powerConId;
            return e.id==h.Entity && e.protoId==h.Subject && e.pos==h.At && c>0 && c<ps.consumerPool.Length &&
                ps.consumerPool[c].entityId==e.id && ps.consumerPool[c].networkId>0;
        }
        private void AdvanceStation(long tick)
        {
            var h=station;
            int result=h.Station==null ? h.Done : h.Station.PowerResult;
            if(result>0) { h.Subject=result; h.Done=0; FinishStation("built"); return; }
            if(result<0) { FinishStation("unavailable"); return; }
            if(tick<h.Tick || tick-h.Tick>=72000) { FinishStation("timeout"); return; }
            if(Finished || !SphereOrder) { FinishStation("ended"); return; }
            var current=industry.LocalRoutes.Blocks;
            if(h.Resuming && industry.LocalRoutes.PendingRecord!=null) return;
            if(current!=null && current==h.Station)
            {
                var live=current.HelpNetwork(h.Entity,h.At);
                if(live!=null) Support.HoldGrid(live);
                return;
            }
            // Only the controller holding this request's ticket may resume it.
            if(!h.Resuming || current==null || current.PowerTicket!=h.Tick+1)
            { FinishStation("replaced"); return; }
            h.Resuming=false;
            h.Station=current;
            var grid=current.HelpNetwork(h.Entity,h.At);
            if(grid==null) { FinishStation("replaced"); return; }
            Support.HoldGrid(grid);
            if(!current.ResumePower(h.Subject,h.Entity,h.At)) { FinishStation("replaced"); return; }
            Debug.Log("DSP Layout Planner site search: help power station resumed elapsed="+(tick-h.Tick));
        }
        private void FinishStation(string result)
        {
            var h=station;
            if(h==null) return;
            station=null;
            Support.ReleaseGrid();
            if(h.Station!=null) h.Station.CancelPower();
            var grid=h.Station==null ? RequestNetwork(FactoryAt(Planet),h.Entity,h.At,true) :
                h.Station.HelpNetwork(h.Entity,h.At);
            Debug.Log("DSP Layout Planner site search: help power station result="+result+" elapsed="+
                (GameMain.gameTick-h.Tick)+" item="+h.Subject+" grid="+(grid==null ? 0 : grid.id)+
                " ratio="+(grid==null ? -1 : grid.consumerRatio)+" restored="+(h.Station==null));
            if(result=="built" && grid==null)
                CompanionNews.Report("help.fail",h.Subject,0,0,"발전소를 지었지만 전력망을 확인할 수 없어");
            else if(result=="built" && grid.consumerRatio<.97)
                PartialPower(h,"발전소를 지었지만 아직 전기가 모자라");
            else if(result=="built") CompanionNews.Tell("help.done.power",h.Subject);
            else CompanionNews.Report("help.fail",h.Subject,0,0,result=="timeout" ? "20분이 지났어" :
                result=="ended" ? "공장 건설 작업이 끝났어" : result=="replaced" ? "공장 건설 계획이 바뀌었어" :
                "지금은 발전소를 더 지을 수 없어");
        }
        private IEnumerable<MallStock.Box> HelpStores(PlanetFactory f,int item)
        {
            return MallStock.In(f).Concat(PlayerStock.Shelves(f)).Where(b=>b.Item==item && b.Locker==null &&
                b.Entity>0 && b.Entity<f.entityCursor && b.Entity<f.entityPool.Length &&
                (FactoryStock.Generation(f,b.Entity)>0 || FactoryStock.Foreign(f,b.Entity)) &&
                !AutoBuilder.LogisticsBench.Reserved(f,b.Entity) && !SurfaceWalk.UnreachableDepot(f,b.Entity) &&
                b.PickupCount(f)>0);
        }

        private bool PlanPowerHelp(Help h,long tick)
        {
            var f=h.Owner.Factory;
            int grid=h.Owner.Grid;
            if(CompanionConstruction.Zone(f) || CompanionConstruction.AttackRunning(f,tick))
            { FinishHelp("danger"); return false; }
            if(h.Survey==null)
            {
                var stock=new Dictionary<int,int>();
                foreach(int id in new[]{2203,2204,2211,2011,2012,2013,2014})
                    if(World.history.ItemUnlocked(id))
                        stock[id]=Unreserved(id)+(int)Math.Min(12,HelpStores(f,id).Sum(b=>(long)b.PickupCount(f)));
                var power=new SurfacePower(f.planet,World.history) { HelpStock=stock,HelpGap=h.Gap };
                h.Survey=new SurfacePower.RepairSearch(power,h.Entity,h.At,Body.mecha.buildArea-2,1);
                HelpLog("survey");
                return false;
            }
            if(!h.Survey.Advance()) return false;
            h.Parts=h.Survey.Parts;
            h.Capacity=h.Survey.PlannedCapacity();
            var survey=h.Survey;
            h.Survey=null;
            if(EnoughPower(h,true))
            {
                h.Subject=h.Parts.First(p=>p.desc.isPowerGen).item.ID;
                float distance;
                var point=h.Parts[0].lpos;
                if(!SurfaceGround.TryApproach(Body.planetData,Body.position,point,6,out h.Stand,out distance) &&
                    !RoomToStand(Body.planetData,point,out h.Stand)) { FinishHelp("site"); return false; }
                return true;
            }
            if(SphereOrder && StationHelp(h) && h.Station.PowerAnchor(grid,out h.Entity,out h.At))
            {
                station=h; help=null; h.Tick=tick;
                station.Station.AskPower(h.Subject);
                Debug.Log("DSP Layout Planner site search: help power station queued item="+h.Subject+" grid="+grid);
                return false;
            }
            FinishHelp(survey.HelpFailure());
            return false;
        }

        private static bool HelpBoxLive(PlanetFactory f,MallStock.Box box,Vector3 at,bool foreign)
        {
            int id=box.Entity;
            if(f==null || f.entityPool==null || id<=0 || id>=f.entityCursor || id>=f.entityPool.Length ||
                f.entityPool[id].id!=id || at==Vector3.zero || f.entityPool[id].pos!=at ||
                FactoryStock.Foreign(f,id)!=foreign || AutoBuilder.LogisticsBench.Reserved(f,id)) return false;
            if(foreign ? PlayerStock.FromPlayer==PlayerStock.Policy.None : FactoryStock.Generation(f,id)<=0) return false;
            return box.Dock>0 ? f.entityPool[id].stationId==box.Dock : box.Find(f)!=null;
        }

        private IEnumerable<int> FetchHelp(int item,int need,bool foreign)
        {
            if(Unreserved(item)>=need || foreign && PlayerStock.FromPlayer==PlayerStock.Policy.None) yield break;
            var f=Body.factory;
            var stops=HelpStores(f,item).Where(b=>FactoryStock.Foreign(f,b.Entity)==foreign)
                .OrderBy(b=>(f.entityPool[b.Entity].pos-Body.position).sqrMagnitude).Take(8)
                .Select(b=>new { Box=b,At=f.entityPool[b.Entity].pos }).ToArray();
            foreach(var stop in stops)
            {
                var box=stop.Box;
                var at=stop.At;
                long until=GameMain.gameTick+3600;
                while((at-Body.position).sqrMagnitude>64 && GameMain.gameTick<until)
                {
                    if(!HelpBoxLive(f,box,at,foreign)) break;
                    WalkNear(at,5,7.5f,GameMain.gameTick);
                    yield return 0;
                }
                StopHandWalk();
                if(!HelpBoxLive(f,box,at,foreign))
                {
                    Debug.Log("DSP Layout Planner site search: help pickup skipped entity="+box.Entity+" policy="+PlayerStock.FromPlayer);
                    continue;
                }
                if((at-Body.position).sqrMagnitude>64) continue;
                int n=MallStock.Take(Body,box,Math.Max(0,need-Unreserved(item)));
                Debug.Log("DSP Layout Planner site search: help pickup item="+item+" foreign="+foreign+
                    " policy="+PlayerStock.FromPlayer+" taken="+n);
                if(Unreserved(item)>=need) yield break;
                yield return 0;
            }
        }

        private static bool MallShortage(Exception ex)
        {
            var site=ex as ProductionSiteUnavailable;
            return ex is SupplyShortage || ex is LocalSupplyNeeded ||
                site!=null && site.Message.EndsWith("재고 부족",StringComparison.Ordinal);
        }
        private IEnumerable<int> MallWind(int need,bool supply)
        {
            var f=Body.factory;
            var mall=AutoBuilder.LogisticsBench.HelpMall(f);
            int missing=need-Unreserved(2203);
            if(missing<=0 || mall==null || !supply && mall.SpareWind()==0) yield break;
            if(supply)
            {
                var bill=mall.WindInputs(Math.Max(0,missing-mall.SpareWind()),true);
                Debug.Log("DSP Layout Planner site search: help wind order missing="+missing+" inputs="+bill.Count);
                if(bill.Count>0)
                {
                    bool failed=false;
                    while(true)
                    {
                        try
                        {
                            if(helpBuild==null) helpBuild=new AutoBuilder(bill,"발전기 작업대 자재",FactoryStock.In(f))
                                { StockOnly=true,ExpeditionEquipment=true };
                            if(helpBuild.Complete) break;
                            helpBuild.Tick();
                        }
                        catch(InvalidOperationException ex)
                        {
                            if(!MallShortage(ex)) throw;
                            failed=true;
                            break;
                        }
                        yield return 0;
                    }
                    var old=helpBuild;
                    helpBuild=null;
                    if(old!=null) Cleanup(old.Dispose);
                    if(failed)
                    {
                        HelpLog("mall shortage");
                        yield return -1;
                        yield break;
                    }
                }
            }
            long until=GameMain.gameTick+3600;
            if(AutoBuilder.LogisticsBench.HelpMall(f)!=mall) yield break;
            int bin=mall.WindBin();
            var at=f.entityPool[bin].pos;
            bool load=supply;
            while(GameMain.gameTick<until)
            {
                if(AutoBuilder.LogisticsBench.HelpMall(f)!=mall || mall.WindBin()!=bin ||
                    f.entityPool[bin].id!=bin || f.entityPool[bin].pos!=at || at==Vector3.zero) break;
                if((at-Body.position).sqrMagnitude>64) WalkNear(at,5,7.5f,GameMain.gameTick);
                else
                {
                    StopHandWalk();
                    if(AutoBuilder.LogisticsBench.HelpMall(f)!=mall || Unreserved(2203)>=need) yield break;
                    int got=mall.WindTransfer(need-Unreserved(2203),load);
                    load=false;
                    if(got>0) Debug.Log("DSP Layout Planner site search: help wind mall taken="+got);
                    if(got>0 && help!=null && help.Action=="power" && help.Owner.Factory==f)
                        CompanionNews.Tell("help.wind",2203,got);
                    if(!supply || Unreserved(2203)>=need) yield break;
                    for(int i=0;i<30;i++) yield return 0;
                    continue;
                }
                yield return 0;
            }
            StopHandWalk();
        }

        private IEnumerable<int> HelpMaterials(Help h)
        {
            var f=h.Owner.Factory;
            int bench=0,missing=0;
            foreach(var g in h.Parts.GroupBy(p=>p.item.ID))
            {
                int item=g.Key,need=g.Count();
                foreach(int step in FetchHelp(item,need,false)) yield return step;
                if(item==2203) foreach(int step in MallWind(need,false)) yield return step;
                foreach(int step in FetchHelp(item,need,true)) yield return step;
                bool shortage=false;
                if(item==2203) foreach(int step in MallWind(need,true))
                {
                    if(step<0) shortage=true;
                    else yield return step;
                }
                int left=need-Unreserved(item);
                if(left<=0) continue;
                if(item==2203 && left>3 && (shortage || !AutoBuilder.HelpCell(f)))
                {
                    // A stalled mall or emptied box leaves only a hand-sized
                    // balance. WindSurvey grows a connected field in order.
                    int keep=need-left+3;
                    HelpLog("wind reduced="+keep+" from="+need);
                    h.Capacity=h.Capacity/need*keep;
                    h.Parts=h.Parts.Take(keep).ToArray();
                    left=3;
                }
                if(h.Action=="power" && item!=2203 || left>3 && !AutoBuilder.HelpCell(f))
                    throw new SupplyShortage(item,left);
                bench=item; missing=left;
            }
            EnemyGround.Require(f,h.Parts);
            if(!WindRetirement.Fits(f,h.Parts) || !LandingGround.Fits(f,h.Parts))
                throw new ProductionSiteUnavailable("발전 설비 자리가 바뀌었어");
            HelpLog("kit missing="+missing+" item="+bench);
            // Match the fuel district's sorter startup threshold. Full design
            // power would launch a second repair even after the first fuel arrived.
            helpBuild=new AutoBuilder(h.Parts,h.Stand,"전력망 지원",FactoryStock.In(f),h.Action=="power" ? .1 : 1);
            helpBuild.HelpKit(bench,missing);
        }

        private static bool StillShort(double ratio,long required,long capacity,long pending)
        {
            return ratio<.97 && (pending<=0 || required>0 && (capacity+pending)<.97*required);
        }

        private void VerifyPower(Help h,PowerNetwork grid)
        {
            var ps=h.Owner.Factory.powerSystem;
            long producing=0;
            bool starting=false;
            foreach(var part in h.Parts)
            {
                int id=helpBuild.GetBuiltEntity(part);
                if(!part.desc.isPowerGen) continue;
                if(!helpBuild.HelpOnGrid(part,grid.id)) { FinishHelp("link"); return; }
                var g=ps.genPool[h.Owner.Factory.entityPool[id].powerGenId];
                producing+=g.capacityCurrentTick;
                if(!g.wind && g.capacityCurrentTick==0) starting=true;
                h.Done++;
            }
            // Credit only the portion of the paid fuel batch absent from the live reading.
            long pending=starting ? Math.Max(0,h.Capacity-producing) : 0;
            Debug.Log("DSP Layout Planner site search: help power verify grid="+grid.id+
                " required="+grid.energyRequired+" capacity="+grid.energyCapacity+" pending="+pending+" ratio="+grid.consumerRatio);
            FinishHelp(StillShort(grid.consumerRatio,grid.energyRequired,grid.energyCapacity,pending) ? "partial" : "built");
        }

        private bool AdvanceHelp(long tick)
        {
            if(help==null) return false;
            try
            {
                var h=help;
                if(Body.factory!=h.Owner.Factory || World.localPlanet!=Body.planetData)
                { FinishHelp("left"); return false; }
                if(Body.package==null || Body.package.grids==null)
                { FinishHelp("stock"); return false; }
                if(h.Action=="build") return AdvanceBuild(h,tick);
                // Without parts in stock their production line comes first. Its time is not the time of the request.
                if(HelpNeedsLine && h.Seen>0 && tick-h.Seen<=60) h.Extra+=tick-h.Seen;
                if(tick-h.Tick>=(helping ? 18000+Math.Min(h.Extra,108000) : 72000))
                { FinishHelp(helping ? "timeout" : "queued timeout"); return false; }
                PowerNetwork target=null;
                if(h.Action=="power")
                {
                    target=PowerTarget(h);
                    if(target==null && (h.VerifyAt!=0 || h.Shared!=null || helpBuild!=null && helpBuild.HasCommittedConstruction) &&
                        Reanchor(h,helpBuild ?? h.Shared)) target=PowerTarget(h);
                    if(target==null) { FinishHelp("target"); return false; }
                    if(h.Owner.Grid!=target.id)
                    {
                        int old=h.Owner.Grid;
                        h.Owner.Grid=target.id;
                        if(!helping)
                        {
                            h.Survey=null; h.Parts=null; h.Subject=0;
                            h.Gap=Math.Max(0,target.energyRequired-target.energyCapacity);
                        }
                        HelpLog("grid changed from="+old);
                    }
                    Support.HoldGrid(target);
                    if(h.VerifyAt!=0)
                    {
                        if(tick>=h.VerifyAt) VerifyPower(h,target);
                        return true;
                    }
                }
                if(h.Shared!=null)
                {
                    if(Support.FinishingGrid(h.Shared))
                    {
                        Support.ContinueGrid(Body,tick,target.id);
                        return true;
                    }
                    if(h.Shared.Complete)
                    {
                        FinishHelp(ShortGrid(h) ? "shared partial" : "shared");
                        return false;
                    }
                    h.Shared=null;
                    HelpLog("support stopped");
                }
                bool retarget=false;
                // Time in which another duty held the body does not count.
                if(h.Short>0 && h.Seen>0 && tick-h.Seen>60) h.Short+=tick-h.Seen;
                h.Seen=tick;
                if((helpBuild==null || !helpBuild.HasCommittedConstruction) && !LiveHelp(h))
                {
                    if(h.Plugs!=null) { h.Index=-1; retarget=true; }
                    bool lost=h.Entity<=0 || h.Owner.Factory.entityPool==null || h.Entity>=h.Owner.Factory.entityPool.Length ||
                        h.Owner.Factory.entityPool[h.Entity].id!=h.Entity || h.Owner.Factory.entityPool[h.Entity].pos!=h.At;
                    if(!retarget && h.Action!="fuel" && !(h.Action=="drones" && h.Limit>0) || !NextGenerator(h))
                    {
                        FinishHelp(lost || h.Action=="power" && Lacking(h) ? "target" : "changed");
                        return false;
                    }
                    if(helping) StopHandWalk();
                    if(retarget) Debug.Log("DSP Layout Planner site search: inspect link next entity="+h.Entity+" limit="+h.Limit);
                }
                if(h.Action=="power" && h.Parts==null && !PlanPowerHelp(h,tick)) return false;
                if(!helping && !HelpBoundary()) return false;
                if(h.Plugs!=null && (!helping || retarget))
                {
                    var plugs=h.Plugs;
                    if(InspectionLoads(h,h.Limit)==null || h.Plugs.Any(id=>!plugs.Contains(id)) ||
                        !LandingGround.Fits(h.Owner.Factory,h.Parts))
                    {
                        h.Owner.Requote=true;
                        Debug.Log("DSP Layout Planner site search: inspect link requote entity="+h.Entity);
                        FinishHelp("target"); return false;
                    }
                    if(!InspectionPoles(h)) { FinishHelp("stock"); return false; }
                }
                if(!helping)
                {
                    if(h.Action=="power" && !EnoughPower(h,false))
                    {
                        FinishHelp(target.energyRequired>target.energyCapacity ? "gap" : "changed");
                        return false;
                    }
                    HelpLog("started");
                    if(h.Action!="power") h.Tick=tick;
                    helping=true; h.Progress=tick; h.LastPosition=Body.position; escortRetry=handCheck=0;
                    h.Before=ConstructionRecovery.OpenOrders(World);
                    if(h.Parts!=null)
                    {
                        var floor=new Dictionary<int,int>();
                        foreach(var slot in Body.package.grids)
                            if(slot.count>0 && slot.itemId>0 && !floor.ContainsKey(slot.itemId))
                                floor[slot.itemId]=Body.package.GetItemCount(slot.itemId)-Unreserved(slot.itemId);
                        industry.VisitFloor=floor;
                        h.Supplies=HelpMaterials(h).GetEnumerator();
                    }
                }
                if(h.Supplies!=null)
                {
                    if(h.Supplies.MoveNext()) return true;
                    h.Supplies.Dispose(); h.Supplies=null;
                }
                if(helpBuild!=null)
                {
                    try { helpBuild.Tick(); }
                    catch(ProductionSiteUnavailable failure)
                    {
                        int item=helpBuild.BenchItem;
                        if(!failure.NoBench || item==0 || !helpBuild.HelpByHand(
                            h.Parts.Count(p=>p.item.ID==item)-RemoteIndustry.Spendable(Body,item))) throw;
                        return true;
                    }
                    if(helpBuild.Complete)
                    {
                        // A newly placed generator is reflected by the next PowerSystem.GameTick.
                        if(h.Action=="power") { h.VerifyAt=tick+1; return true; }
                        foreach(var part in h.Parts) helpBuild.GetBuiltEntity(part);
                        FinishHelp(h.Action=="link" && !Connected(h) ? "link" : "built");
                    }
                    return true;
                }
                var f=Body.factory;
                if(h.Source!=null && !HelpBoxLive(f,h.Source,h.SourceAt,h.SourceForeign))
                { FinishHelp("stock"); return true; }
                Vector3 point=h.Source==null ? h.At : h.SourceAt;
                if((point-Body.position).sqrMagnitude>64) { WalkNear(point,5,7.5f,tick); return true; }
                StopHandWalk();
                if(h.Source!=null)
                {
                    int wanted=h.Amount;
                    if(h.Limit>0)
                    {
                        int gap=InspectionGap(h.Item);
                        if(gap>h.Amount-h.Limit*h.Units) { FinishHelp("stock"); return true; }
                        wanted=gap+(h.Limit-h.Index)*h.Units;
                        if(gap>0 && (MallStock.LivePickupCount(f,h.Source)<=gap || Room(Body.package,h.Item,wanted,false)<=gap))
                        { FinishHelp("stock"); return true; }
                    }
                    int taken=MallStock.Take(Body,h.Source,wanted);
                    if(h.Limit>0)
                    {
                        h.Unused=taken;
                        h.Progress=tick;
                        int available=Math.Min(taken,Unreserved(h.Item));
                        int planned=h.Amount;
                        // After pickup track the promised delivery separately from all goods taken.
                        h.Amount=(h.Limit-h.Index)*h.Units;
                        if(available>0 && available<h.Amount)
                        {
                            int targets=Math.Min(h.Limit-h.Index,Math.Max(1,available/InspectionMinimum(h)));
                            h.Units=Math.Min(h.Units,available/targets);
                            h.Limit=h.Index+targets;
                            h.Amount=targets*h.Units;
                        }
                        Debug.Log("DSP Layout Planner site search: inspect pickup planned="+planned+
                            " taken="+taken+" usable="+available+" count="+(h.Limit-h.Index)+" each="+h.Units);
                        if(available<=0) { FinishHelp("stock"); return true; }
                    }
                    else if(taken<=0) { FinishHelp("empty"); return true; }
                    h.Source=null;
                    return true;
                }
                var e=f.entityPool[h.Entity];
                int count=Math.Min(10,Unreserved(h.Item));
                if(h.Limit>0) count=Math.Min(count,h.Units);
                if(count<=0) { FinishHelp("empty"); return true; }
                if(h.Action=="drones")
                {
                    if(f.transport==null || f.transport.stationPool==null || e.stationId<=0 || e.stationId>=f.transport.stationPool.Length)
                    { FinishHelp("target"); return true; }
                    var hub=f.transport.stationPool[e.stationId];
                    if(hub==null || hub.entityId!=e.id) { FinishHelp("target"); return true; }
                    int added=PlanetaryFreight.DeliverDrones(Body,hub,count);
                    if(h.Unused>0) { h.Unused-=added; h.Amount-=added; }
                    if(added>0) h.Progress=tick;
                    h.Done+=added;
                    if(added>0 && h.Limit>0 && NextGenerator(h)) return true;
                    FinishHelp(added>0 ? "loaded" : "empty");
                    return true;
                }
                int inc;
                count=Body.package.TakeItem(h.Item,count,out inc);
                if(count<=0) { FinishHelp("empty"); return true; }
                f.powerSystem.genPool[e.powerGenId].SetNewFuel(h.Item,(short)count,(short)inc);
                if(h.Unused>0) { h.Unused-=count; h.Amount-=count; }
                h.Progress=tick;
                h.Done++;
                HelpLog("loaded");
                FactoryStock.Changed(f);
                if(!NextGenerator(h)) FinishHelp("done");
                else if(Unreserved(h.Item)<=0) FinishHelp("empty");
                return true;
            }
            catch(Exception ex)
            {
                var site=ex as ProductionSiteUnavailable;
                string reason=EnemyGround.FogReason(ex.Message) ? "danger" : MallShortage(ex) ? "stock" :
                    site!=null && site.NoBench ? "bench" : site!=null && site.CargoFull ? "room" : "blocked";
                FinishHelp(reason);
                Debug.LogWarning(ex);
                return true;
            }
        }

        internal void StopHandWalk()
        {
            var walk=handWalk;
            handWalk=null;
            // A button stops the walk outside the companion's own turn. A walk takes back its order only for
            // the acting player. The order left behind would refuse the next walk.
            if(walk!=null) using(new AutomationActor(Body)) Cleanup(walk.Dispose);
        }

        internal bool ApproachHuman(Player human,long tick)
        {
            if(handWalk==null && (Body.movementState!=EMovementState.Walk || !Body.controller.actionWalk.isGrounded)) return false;
            Vector3 below=human.position.normalized*Body.planetData.realRadius;
            if(handWalk!=null && handWalk.Travelling || SurfaceGround.ArcLength(Body.planetData,Body.position,below)>8)
            {
                if(EnemyGround.Active && (handWalk==null || !handWalk.Travelling) && CompanionConstruction.Unsafe(Body.factory,below))
                {
                    StopHandWalk();
                    EnemyGround.Note(Body.factory,"far","handover deferred");
                    Status="공격 지역 밖에서 전달 대기";
                    return false;
                }
                bool flying=handWalk!=null && handWalk.Travelling;
                WalkNear(below,5,8,tick);
                if(!flying && handWalk!=null && handWalk.Travelling)
                    Debug.Log("DSP Layout Planner site search: wish handover flight");
                Status=tick<escortRetry ? "물품 전달 대기 · 걸어서 갈 수 있는 곳으로 와 주세요." : "물품을 건네러 이동 중";
                return false;
            }
            StopHandWalk();
            if(Math.Abs(human.position.magnitude-Body.position.magnitude)>20)
            { Status="물품 전달을 위해 고도를 낮추세요."; return false; }
            return true;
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
            if(!ApproachHuman(human,tick)) return false;
            if(tick<handRetry || human.package==null || Body.package==null) return false;
            int lot=Math.Min(Quantity-delivered,RemoteIndustry.Spendable(Body,Target));
            if(lot<=0)
            { delivering=false; return false; }
            int moved=Transfer(human,lot);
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
                if(moved==lot)
                {
                    delivering=handFull=false;
                    handRetry=0;
                    Status=LayoutPlanner.ItemName(Target)+" "+delivered+" / "+Quantity+"개 전달";
                    Debug.Log("DSP Layout Planner site search: supply part item="+Target+" moved="+moved+
                        " delivered="+delivered+" remaining="+(Quantity-delivered));
                    return false;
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
            {
                var b=industry.LocalRoutes.Blocks;
                int held=industry.LocalRoutes.PendingRecord!=null ? PendingWishGoods(industry.LocalRoutes.PendingRecord.Get("blocks"),item) :
                    b==null ? 0 : b.WishReserve(item);
                int free=Math.Max(0,Unreserved(item)-(help!=null && item==help.Item ? help.Amount : 0));
                return held==0 ? free : Math.Min(Body.package.GetItemCount(item),free+held);
            }
        }
        private int Unreserved(int item)
        {
            if(Body==null || Body.package==null || item<=0 || item==1099) return 0;
            int held=Body.package.GetItemCount(item);
            var rows=industry.LocalRoutes.Blocks;
            int goods=industry.LocalRoutes.PendingRecord!=null ? PendingGoods(Body,item) : rows==null ? 0 : rows.WishReserve(item);
            return Math.Max(0,Math.Min(held-BagReserve(item,held)-goods,RemoteIndustry.Spendable(Body,item)));
        }
        internal bool InspectionHydrogen(PlanetFactory site)
        {
            var rows=industry.LocalRoutes.Blocks;
            if(!Running || !SphereOrder || Finished || Body==null || industry.LocalRoutes.PendingRecord!=null || rows==null)
                return false;
            return rows.WaitingForHydrogen(site);
        }
        private int InspectionGap(int item)
        {
            // A waiting order keeps even the next stack.
            if(item==1099 || Waiting && !Visiting && item==WaitingItem) return int.MaxValue;
            int held=Body.package.GetItemCount(item);
            return Math.Max(0,BagReserve(item,held)-held);
        }
        private int BagReserve(int item,int held)
        {
            int keep=!Finished && Goal==CompanionGoal.Supply && item==Target ? Quantity-delivered : 0;
            if(Waiting && !Visiting && item==WaitingItem) keep=held;
            int parked;
            if(escortReserve.TryGetValue(item,out parked)) keep=Math.Max(keep,parked);
            keep=Math.Max(keep,watch.TradeReserve(item));
            keep=Math.Max(keep,RemoteProject.KitReserve(Body,item));
            var blocks=industry.LocalRoutes.Blocks;
            if(blocks!=null && blocks.Buyer!=null && blocks.Buyer.TradeActive)
                keep=Math.Max(keep,blocks.Buyer.TradeReserve(item));
            if(helpBuild!=null) keep=Math.Max(keep,helpBuild.TradeReserve(item));
            return keep;
        }
        internal int Exchange(Player human,bool give,bool hand,int item,int count)
        {
            int moved=MoveStack(human,give,hand,item,count,false);
            if(moved>0)
            {
                var b=industry.LocalRoutes.Blocks;
                if(!give && industry.LocalRoutes.PendingRecord!=null)
                    PlanetaryFreight.BlockWorks.PendingWish(industry.LocalRoutes.PendingRecord.Get("blocks"),item,moved,false);
                else if(!give && b!=null && b.WishReserve(item)>0)
                    using(new AutomationActor(Body))
                    {
                        bool walking=b.HandingWish;
                        b.ReceiveWish(item,moved);
                        if(walking && !b.HandingWish) StopHandWalk();
                    }
                ActivityAlong();
                if(give && along==Along.Parked && ReactorFuel.Types().Any(p=>p.ID==item)) SendHome();
            }
            return moved;
        }
        internal int MoveStack(Player human,bool give,bool hand,int item,int count,bool delivery)
        {
            if(Body==null || human==null || human==Body || !human.isAlive || !Body.isAlive ||
                human.planetData==null || Body.planetData!=human.planetData || human.sailing || Body.sailing ||
                OnExpedition || Expedition!=null || Offscreen || (Body.position-human.position).sqrMagnitude>900 ||
                human.package==null || Body.package==null || human.package==Body.package ||
                item<=0 || item==1099 || count<=0 || hand && (!give || human.inhandItemId!=item)) return 0;
            if(Visiting && give && helpBuild!=null)
            {
                bool ready=false;
                using(new AutomationActor(Body)) Cleanup(()=>ready=helpBuild.TakeLot());
                if(!ready) return 0;
            }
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

        // Older records keep this mark after a finished repair, and such a mine would never be mended again.
        // Only a loaded save clears it. The books themselves are read again after every pause and landing.
        private static void ReopenClaims(BlockRecord books)
        {
            foreach(var claim in books.All("claim"))
                if(claim.I.Length>4 && claim.Get("windBlocked")==null) claim.I[4]=0;
        }

        internal static Vector3 GroundStep(Player worker)
        {
            var here = worker.position;
            bool afloat=CompanionTransit.SupportDrift(worker);
            var order = worker.currentOrder;
            if (order == null || order.targetReached || order.type != EOrderType.Move && order.type != EOrderType.Mine) return here;
            if(EnemyGround.Active && AutomationActor.IsCompanion && worker==AutomationActor.Current &&
                CompanionConstruction.Unsafe(worker.factory,order.target)) return here;
            if(worker==AutomationActor.Current && CompanionTransit.On(worker.planetData))
                return afloat ? CompanionTransit.Step(worker,order.target) : CompanionTransit.Wade(worker,order.target);
            if(!afloat) return here;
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
            return Vector3.MoveTowards(here, ground, FuelBudget.PaidSpeed(worker.mecha.walkSpeed,CompanionTransit.PayStride(worker.mecha)) / 60f);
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
        private void SaveAlong(BlockRecord root)
        {
            var r=root.Add("along",(int)along,recall ? 1 : 0,alongTalk ? 1 : 0,Waiting ? Missing : 0,
                Running ? 1 : 0,alongRest ? 1 : 0);
            r.T=new[]{alongUntil,busyUntil,alongIdle};
            if(!Visiting) return;
            r.Point("stand",homeStand);
            r.Point("last",alongLast);
            r.Counts("held",escortReserve);
        }
        private void ReadAlong(BlockRecord root)
        {
            var r=root.Get("along");
            if(r==null || Finished || r.I.Length<4 || r.T.Length!=3 || r.I[0]<1 || r.I[0]>(int)Along.Parked) return;
            var mode=(Along)r.I[0];
            if(mode==Along.Waiting)
            {
                if(!Pinned) return;
            }
            else
            {
                var stand=r.Get("stand");
                var last=r.Get("last");
                if(SphereOrder || Goal!=CompanionGoal.Automatic || root.I.Length<4 || root.I[3]!=1 ||
                    stand==null || stand.D.Length!=3 || last==null || last.D.Length!=3 ||
                    !(stand.Point().sqrMagnitude>1) || (mode==Along.Out || mode==Along.Back)!=Following ||
                    mode==Along.Out && (fromPlanet!=root.I[0] || Planet!=fromPlanet) ||
                    mode==Along.Back && toPlanet!=root.I[0]) return;
                homeStand=stand.Point(); alongLast=last.Point();
                var kept=r.Get("held");
                if(kept!=null) kept.Restore(escortReserve);
                if(mode==Along.Fuel || mode==Along.Parked)
                {
                    Waiting=true; WaitingItem=ThermalFuelBudget.Coal;
                    Status="복귀 연료 대기 · 석탄 ×"+Math.Max(1,r.I[3]);
                }
                else Status="본진 작업 대기 중";
            }
            along=mode; recall=r.I[1]!=0; alongTalk=r.I[2]!=0;
            if(mode!=Along.Waiting && r.I.Length>4) Running=r.I[4]!=0;
            alongRest=r.I.Length>5 && r.I[5]!=0;
            alongUntil=r.T[0]; busyUntil=r.T[1]; alongIdle=r.T[2];
            Debug.Log("DSP Layout Planner site search: along load="+along+" home="+root.I[0]+
                " planet="+Planet+" paid="+legPaid+"/"+legTicks);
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
                c.Key!="band" && c.Key!="delivery" && c.Key!="awayPaid" && c.Key!="follow" && c.Key!="along" &&
                c.Key!="purpose" && c.Key!="otherHome" && c.Key!="turnback" && c.Key!="warpStarted"));
            if(mending.Planets!=null) root.Section("fogMends",mending.Save);
            root.Section("purpose",r=>{ RestorePurposes(); ConstructionRecovery.SavePurposes(World,r); });
            foreach(var pair in otherHomes.Where(p=>p.Key!=home))
            {
                try
                {
                    var old=pair.Value.Copy();
                    var f=FactoryAt(pair.Key);
                    if(f!=null) try { FactoryStock.MergePaid(f,old,true); }
                    catch(Exception ex) { CampaignSave.Warn("other marks",ex); }
                    byte[] bytes;
                    try { bytes=old.Checked(); }
                    catch(InvalidDataException) { old.DropRowGeometry(); bytes=old.Checked(); }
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
                    if(!SphereOrder && home==Planet)
                    {
                        root.Children.RemoveAll(c=>c.Key=="craft");
                        root.Section("craft",r=>AutoBuilder.SaveCell(f,r));
                    }
                }
            }
            catch(Exception ex) { CampaignSave.Warn("marks",ex); }
            if(!SphereOrder && home!=Planet) try
            {
                var local=FactoryAt(Planet);
                if(local!=null) root.Section("local marks",r=>{
                    var away=r.Add("awayPaid",Planet);
                    FactoryStock.SavePaid(local,away);
                    AutoBuilder.SaveCell(local,away);
                });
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
            industry.Workshops.SaveLots(FactoryAt(home),root);
            if(AlongPending) SaveAlong(root);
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
            else if(interruptedPower>=0) root.Add("powerInterrupted",interruptedPower);
            string stopped=help!=null && help.Action!="power" && help.Unused==0 ? help.Action :
                CollectItem>0 ? "give" : !Visiting && Escort!=null ? Escort : interruptedRequest;
            if(stopped!=null) root.Add("requestInterrupted").S=new[]{stopped};
            if(help!=null && help.Unused>0) root.Add("inspectionCargo",help.Item,help.Unused);
            else if(interruptedCargo!=null) root.Add("inspectionCargo",interruptedCargo);
            industry.LocalRoutes.SaveDrains(root);
            if(root.I[1]!=0 || root.Children.Any(c=>c.Key!="band" && c.Key!="spentSites"))
                root.Add("warpStarted",industry.WarpStarted ? 1 : 0);
            flightReturn.SaveReturn(root);
            return root;
        }

        // A paused sphere can be saved again before the row controller exists.
        // Bind the receipts first so player inspections keep their generation.
        private void RestoreSites(int home,BlockRecord root)
        {
            try
            {
                var f=FactoryAt(home);
                if(f==null) return;
                FactoryStock.LoadPaid(f,root);
                industry.Workshops.LoadLots(f,root);
                if((object)GameMain.instance!=null)
                    Debug.Log("DSP Layout Planner site search: restore sites home="+home+" owned="+FactoryStock.OwnedCount(f));
            }
            catch(Exception ex) { CampaignSave.Warn("sites",ex); }
        }

        internal void ReadBlocks(BlockRecord root)
        {
            if(root==null || root.I.Length<3 || root.I[0]<=0 || SphereOrder && root.I[0]!=Planet) return;
            int home=root.I[0];
            var bookTime=System.Diagnostics.Stopwatch.StartNew();
            var firstFlight=root.Get("warpStarted");
            industry.WarpStarted=firstFlight==null || firstFlight.I==null || firstFlight.I.Length!=1 || firstFlight.I[0]!=0;
            mending.Load(root);
            industry.LocalRoutes.ReadDrains(root);
            flightReturn.ReadReturn(root);
            loadedPurposes=root;
            foreach(var a in root.All("otherHome"))
            {
                try
                {
                    var saved=BlockRecord.Unpack(a.Bytes);
                    ReopenClaims(saved);
                    if(saved.I.Length>=3 && saved.I[0]>0 && saved.I[0]!=home) otherHomes[saved.I[0]]=saved;
                }
                catch(Exception ex) { CampaignSave.Warn("other home",ex); }
            }
            root.Children.RemoveAll(c=>c.Key=="otherHome");
            ReopenClaims(root);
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
            if(interrupted!=null && interrupted.I.Length==1 && station==null)
            {
                int item=interrupted.I[0];
                interruptedPower=item==2203 || item==2204 || item==2211 ? item : 0;
            }
            root.Children.RemoveAll(c=>c.Key=="powerInterrupted");
            var notice=root.Get("requestInterrupted");
            if(notice!=null && notice.S!=null && notice.S.Length==1 && new[]{"come","follow","give","build","link","fuel","drones"}.Contains(notice.S[0]))
                interruptedRequest=notice.S[0];
            root.Children.RemoveAll(c=>c.Key=="requestInterrupted");
            var cargo=root.Get("inspectionCargo");
            if(cargo!=null && cargo.I.Length==2 && cargo.I[0]>0 && cargo.I[1]>0) interruptedCargo=cargo.I;
            root.Children.RemoveAll(c=>c.Key=="inspectionCargo");
            industry.LocalRoutes.PendingRecord=root;
            if(!SphereOrder || Finished) flightReturn.CancelFlight(root);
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
            try { ReadAlong(root); }
            catch(Exception ex) { CampaignSave.Warn("along",ex); }
            if(SphereOrder)
            {
                RestoreSites(home,root);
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
                industry.Workshops.LoadLots(f,root);
                if(f!=null && home==Planet) AutoBuilder.LoadCell(f,root);
                PlanetaryFreight.PendingBooks(f,root,bookTime);
            }
            catch(Exception ex) { CampaignSave.Warn("marks",ex); }
            var away=root.Get("awayPaid");
            if(away!=null && away.I.Length==1 && away.I[0]==Planet) try
            {
                var local=FactoryAt(Planet);
                if(local!=null) FactoryStock.LoadPaid(local,away);
                if(local!=null) AutoBuilder.LoadCell(local,away);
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
                            saved.DropRowGeometry();
                            try { blocks=saved.Checked(); }
                            catch(Exception)
                            {
                                var sites=saved.Get("spentSites");
                                saved.Children.RemoveAll(c=>c.Key!="along" && c.Key!="follow" && c.Key!="aside" && c.Key!="pauses" &&
                                    c.Key!="blocks" && c.Key!="paid" && c.Key!="removedPart" && c.Key!="hub" && c.Key!="drains" &&
                                    c.Key!="claim" && c.Key!="fireMine" && c.Key!="awayPaid" && c.Key!="otherHome" && c.Key!="depot" &&
                                    c.Key!="wish" && c.Key!="craft" && c.Key!="windSite" && c.Key!="formerPart" && c.Key!="delivery" &&
                                    c.Key!="turnback" && c.Key!="carried" && c.Key!="purpose" && c.Key!="fogMends" && c.Key!="inspectionCargo" && c.Key!="powerInterrupted" && c.Key!="requestInterrupted" && c.Key!="band");
                                // Keep inspection marks with paid ownership even when the lot
                                // history is too large. Fall back to the old minimum if necessary.
                                if(sites!=null && sites.Get("keep")!=null)
                                {
                                    var marks=saved.Add("spentSites");
                                    marks.Children.AddRange(sites.All("keep"));
                                    try { blocks=saved.Checked(); }
                                    catch(InvalidDataException) { saved.Children.Remove(marks); }
                                }
                                if(blocks==null) blocks=saved.Checked();
                            }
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
                writer.Write(version); writer.Write(planet); writer.Write(Running && !Visiting); writer.Write(autoSupply);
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
            BlockRecord blocks;
            var restored=ReadPending(game,ref record,out blocks);
            if(restored!=null) restored.ReadBlocks(blocks);
            return restored;
        }

        // A game load must validate the ledger before publishing per-factory ownership.
        internal static Companion ReadPending(GameData game,ref byte[] record,out BlockRecord blocks)
        {
            blocks=null;
            if (record == null || record.Length == 0 || record[0] != SaveTag) return null;
            using (var reader = new BinaryReader(new MemoryStream(record, false)))
            {
                reader.ReadByte();
                int version = reader.ReadByte();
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
                result.industry.WarpStarted=true; // Unknown until a named record is loaded.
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
                var remaining = (int)(reader.BaseStream.Length - reader.BaseStream.Position);
                record = remaining > 0 ? reader.ReadBytes(remaining) : null;
                return result;
            }
        }

        internal void Unload(bool remember)
        {
            industry.LocalRoutes.ReturnDrains(World,GameMain.gameTick,true);
            EndEscort("unload");
            if(!remember)
            {
                if(Visiting) FinishHelp("left");
                if(RemoteIndustry.Visitor==this) RemoteIndustry.Visitor=null;
                along=Along.None; recall=alongRest=false;
                escortReserve.Clear();
                FinishStation("ended");
            }
            FinishHelp("left");
            quotes.Clear();
            if (Body != null) ConstructionClearance.Release(Body.factory);
            if (remember)
            {
                awaitingLanding = true;
                nextLandingCheck = 0;
            }
            if (Body == null) return;
            Cleanup(EndJob);
            if (remember) try
            {
                position = Body.position;
                stored = ExportBody();
            }
            catch(Exception ex)
            {
                // Freeing the only copy of the bag would respawn a new mecha on landing.
                Cleanup(HideAlong);
                // A lost transform can also interrupt HideAlong. Keep the landing path live.
                hidden=true;
                CampaignSave.Warn("planet departure",ex);
                return;
            }
            FreeBody();
        }

        private void FreeBody()
        {
            ReleaseView();
            hidden=false;
            var body = Body;
            Body = null;
            if (visible == body) ForgetBody();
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
