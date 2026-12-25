using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

namespace DspLayoutPlanner
{
    // One order owns the off-world assets. Selector code may only see them
    // while it is running for the bound companion in the correct game.
    internal sealed partial class RemoteIndustry
    {
        // The recovery suffix owns outstanding ghosts. This list contains
        // ONLY fully paid layouts that have already left that suffix. Saving
        // the layouts here cannot enqueue their construction a second time.
        internal sealed class ParkReceipt
        {
            internal SavedWork Paid;
            internal int Goal,Item,Endpoint,Lot,Collected;
            internal bool Matrix,Process,Power,Bench;
            internal long[] Stamp;
            internal int[] Components;
            internal PlanetFactory Factory;
            internal bool Detached;

            private static int[] Ids(PlanetFactory f,int id)
            {
                var e=f.entityPool[id];
                return new int[]{e.modelIndex,e.assemblerId,e.labId,e.inserterId,e.storageId,e.beltId,
                    e.powerConId,e.powerGenId,e.powerNodeId,e.minerId,e.stationId};
            }

            internal bool Check(PlanetFactory f,bool restore)
            {
                if (f==null || f.planet==null || Paid==null || Paid.Planet!=f.planet.id || !Paid.ByCompanion ||
                    Paid.PaidOnly || Paid.Retiring || Paid.Invalidated || Paid.OverlapsBuiltEntity ||
                    !restore && Factory!=f || Array.IndexOf(Paid.Owners,Endpoint)<0) return false;
                for (int i=0;i<Paid.Owners.Length;i++)
                {
                    int id=Paid.Owners[i];
                    if (!Paid.Issued[i] || id<=0 || !ConstructionRecovery.Matches(f,id,Paid.Parts[i]) ||
                        f.entityPool[id].modelIndex!=Paid.Parts[i].item.ModelIndex) return false;
                    var ids=Ids(f,id);
                    for (int j=0;j<ids.Length;j++)
                        if (Components[ids.Length*i+j]!=ids[j]) return false;
                    if (!restore && (Stamp[i]<=0 || Stamp[i]!=FactoryStock.Generation(f,id))) return false;
                }
                return ConstructionRecovery.RequiredConnections(f,Paid);
            }

            internal void Bind(PlanetFactory f)
            {
                Factory=f;
                Stamp=Paid.Owners.Select(id=>FactoryStock.Generation(f,id)).ToArray();
            }

            internal void Sign(PlanetFactory f)
            {
                Bind(f);
                Components=Paid.Owners.SelectMany(id=>Ids(f,id)).ToArray();
            }
        }

        private readonly List<ParkReceipt> pausedLines=new List<ParkReceipt>();
        internal ParkReceipt ParkLine(PlanetFactory f,SavedWork paid,int goal,int item,int endpoint,int lot)
        {
            if (paid==null || f==null || f.planet==null || paid.Planet!=f.planet.id ||
                !paid.ByCompanion || paid.ChargeItem!=0 || paid.PaidOnly || paid.Retiring ||
                goal<=0 || item<=0 || lot<0 || lot>500 ||
                paid.Owners.Any(id=>id<=0 || FactoryStock.Generation(f,id)<=0)) return null;
            int index=Array.IndexOf(paid.Owners,endpoint);
            bool bench=index>=0 && lot==0 && goal==2104 && item==2101 && paid.Parts[index].item.ID==2101;
            if (index<0 || lot==0 && !bench && !paid.Parts[index].desc.isBelt ||
                lot!=0 && (goal!=2104 || item!=1203 || paid.Parts[index].item.ID!=2101)) return null;
            var receipt=new ParkReceipt { Bench=bench,Paid=paid,Goal=goal,Item=item,Endpoint=endpoint,Lot=lot,
                Matrix=paid.Owners.Any(id=>FactoryStock.MatrixPart(f,id)),
                Process=paid.Owners.Any(id=>FactoryStock.MeteredPart(f,id) && !FactoryStock.MatrixPart(f,id)),
                Power=paid.Owners.Any(id=>FactoryStock.PowerRods(f,id)) };
            receipt.Sign(f);
            pausedLines.Add(receipt);
            return receipt;
        }

        // Keep automatic feeder construction away from finite machines even
        // between orders. Only their surplus stock becomes available.
        internal SavedWork BenchWork(int id)
        {
            var r=pausedLines.FirstOrDefault(x=>x.Bench && !x.Detached && x.Endpoint==id);
            return r==null ? null : r.Paid;
        }
        internal bool BindBenchCore(PlanetFactory f,SavedWork paid,int id)
        {
            var fresh=ParkLine(f,paid,2104,2101,id,0);
            if(fresh==null) return false;
            pausedLines.RemoveAll(x=>x!=fresh && x.Bench && x.Endpoint==id && x.Paid.Planet==paid.Planet);
            return true;
        }
        internal readonly OreBalance Balance=new OreBalance();
        private Claim iceMine=new Claim();
        internal void SaveClaims(BlockRecord root)
        {
            Balance.Save(root);
            PruneClaims();
            foreach(var entry in hubs)
            {
                var c=entry.Value;
                var h=root.Add("hub",c.Station);
                h.T=new long[]{entry.Key};
                h.Bytes=FactoryStock.Proof(game.galaxy.PlanetById(c.Planet).factory,h.I);
            }
            foreach(var c in AllClaims.Where(x=>x.Miner>0))
            {
                var f=game.galaxy.PlanetById(c.Planet).factory;
                var r=root.Add("claim",c.Planet,c.Miner,c.Gid,c.SurveyedShaft ? 1 : 0,c.RepairSent ? 1 : 0);
                if(c.Fuel!=null) c.Fuel.Save(r);
                if(c.WindOnly) r.Add("mineWind");
                if(c.Crowded) r.Add("windBlocked",c.WindAnchor,c.WindCount);
                if(c.WindReturn) r.Add("windReturn",c.WindAnchor,c.WindCount);
                if(c==iceMine)
                {
                    var ice=root.Add("fireMine",c.Planet,c.Miner,c.Station,c.Gid);
                    ice.Point("mine",c.MineAt); ice.Point("port",c.PortAt);
                }
                var signed=r.Add("signed",new[]{c.Miner,c.Station}.Where(i=>i>0).ToArray());
                signed.Bytes=FactoryStock.Proof(f,signed.I);
                foreach(var s in c.Shafts) s.SaveShaft(r.Add("shaft"));
                foreach(var l in c.Lanes) l.SaveLane(r.Add("lane"));
            }
        }
        internal void LoadClaims(BlockRecord root)
        {
            Balance.Load(root);
            foreach(var h in root.All("hub"))
            {
                Claim c;
                if(h.T.Length==0 || !hubs.TryGetValue((int)h.T[0],out c)) continue;
                var planet=game.galaxy.PlanetById(c.Planet);
                if(planet==null || h.I.Length!=1 || h.I[0]!=c.Station || c.Port(planet.factory,(int)h.T[0])==null)
                {
                    hubs.Remove((int)h.T[0]);
                    if(root.Get("blocks")==null) BlockRecord.Drop("hub "+h.T[0]);
                }
                else if(!FactoryStock.ValidProof(planet.factory,h)) Debug.Log("Remote landing retained gid="+h.T[0]);
            }
            var ice=root.Get("fireMine");
            if(ice!=null && ice.I.Length==4 && ice.I[1]>0 && ice.Get("mine")!=null && ice.Get("mine").D.Length==3 &&
                ice.Get("port")!=null && ice.Get("port").D.Length==3 &&
                root.All("claim").Any(r=>r.I.Length>=4 && r.I[0]==ice.I[0] && r.I[1]==ice.I[1]))
                iceMine=new Claim { Planet=ice.I[0],Miner=ice.I[1],Station=ice.I[2],Gid=ice.I[3],
                    MineAt=ice.Get("mine").Point(),PortAt=ice.Get("port").Point() };
            foreach(var r in root.All("claim"))
            {
                if(r.I.Length<4) { BlockRecord.Drop("claim"); continue; }
                var c=AllClaims.FirstOrDefault(x=>x.Planet==r.I[0] && x.Miner==r.I[1]);
                if(c==null) continue;
                var world=game.galaxy.PlanetById(c.Planet);
                var f=world==null ? null : world.factory;
                int key=Claims.First(x=>x.Value==c).Key;
                if(!c.Matches(f,false))
                {
                    ForgetMine(key,c,f);
                    BlockRecord.Drop("mine "+c.Planet+"/"+c.Miner);
                    continue;
                }
                c.Shafts.Clear(); c.Lanes.Clear();
                c.SurveyedShaft=r.I[3]!=0;
                c.RepairSent=r.I.Length>4 && r.I[4]!=0;
                c.WindOnly=r.Get("mineWind")!=null;
                var blocked=r.Get("windBlocked");
                c.Crowded=blocked!=null;
                if(c.Crowded && blocked.I.Length>=2 && blocked.I[1]>0 && blocked.I[1]<=48)
                { c.WindAnchor=blocked.I[0]; c.WindCount=blocked.I[1]; }
                var wind=r.Get("windReturn");
                c.WindReturn=wind!=null && wind.I.Length>=2 && wind.I[1]>=0 && wind.I[1]<=48;
                if(c.WindReturn) { c.WindAnchor=wind.I[0]; c.WindCount=wind.I[1]; }
                c.Fuel=MineFuel.Read(r.Get("mineFuel"),f);
                if(r.Get("mineFuel")!=null && c.Fuel==null) c.ForgetFuel();
                bool changed=!FactoryStock.ValidProof(f,r.Get("signed"));
                if(changed) Debug.Log("Remote mine retained planet="+c.Planet+" miner="+c.Miner);
                if(c.Station==0) continue;
                // Legacy primaries stored no gid. Only a complete proof can bind those.
                int gid=c.Gid>0 ? c.Gid : r.I[2];
                var station=c.Port(f,gid);
                if(station==null || gid==0 && changed) { ForgetPort(key,c); continue; }
                c.Gid=station.gid;
                foreach(var a in r.All("shaft"))
                try
                {
                    var shaft=RemoteMineSite.Shaft.LoadShaft(f,station,a);
                    if(shaft!=null) c.Shafts.Add(shaft); else BlockRecord.Drop("shaft "+c.Gid);
                }
                catch(Exception ex) { BlockRecord.Drop("shaft "+ex.Message); }
                foreach(var a in r.All("lane"))
                try
                {
                    var lane=ImportLane.LoadLane(f,station,a);
                    if(lane!=null) c.Lanes.Add(lane); else BlockRecord.Drop("lane "+c.Gid);
                }
                catch(Exception ex) { BlockRecord.Drop("lane "+ex.Message); }
            }
        }

        internal static bool BenchMachine(PlanetFactory f,int id)
        {
            if(AutoBuilder.MotorReserved(f,id)) return true;
            if(Current==null || f==null || id<=0) return false;
            foreach(var r in Current.pausedLines)
            {
                if(!r.Bench || r.Detached || r.Factory!=f || r.Paid.Invalidated) continue;
                int slot=Array.IndexOf(r.Paid.Owners,id);
                if(slot>=0 && r.Stamp[slot]>0 && r.Stamp[slot]==FactoryStock.Generation(f,id)) return true;
            }
            return false;
        }

        // A reloaded or released bench has no live bill. Its actual contents
        // are ordinary finite stock, never a promise of recurring supply.
        internal MallStock.Box[] BenchStock(PlanetFactory f,MallStock.Box[] boxes)
        {
            List<MallStock.Box> result=null;
            foreach(var receipt in pausedLines)
            {
                var r=receipt;
                if(!r.Bench || r.Detached || r.Factory!=f || AutoBuilder.MotorReserved(f,r.Endpoint) ||
                    !r.Check(f,false)) continue;
                var store=f.factoryStorage.storagePool[f.entityPool[r.Endpoint].storageId];
                if(store==null || store.entityId!=r.Endpoint) continue;
                foreach(int item in store.grids.Where(g=>g.count>0).Select(g=>g.itemId).Distinct())
                {
                    if(result==null) result=new List<MallStock.Box>(boxes);
                    result.Add(new MallStock.Box{Storage=store.id,Entity=r.Endpoint,Item=item,
                        Locker=(world,s)=>world==f && s==store && !AutoBuilder.MotorReserved(f,r.Endpoint) &&
                            r.Check(f,false)});
                }
            }
            return result==null ? boxes : result.ToArray();
        }
        internal void EndWait(ParkReceipt receipt)
        {
            if (receipt!=null) pausedLines.Remove(receipt);
        }

        internal byte[] WritePauses(int planet)
        {
            var lines=pausedLines.Where(r=>r.Paid.Planet==planet &&
                (r.Detached || r.Check(r.Factory,false))).ToArray();
            if (lines.Length==0) return null;
            if (lines.Length>128) throw new InvalidDataException("Too many paid waits");
            using (var bytes=new MemoryStream())
            using (var w=new BinaryWriter(bytes))
            {
                w.Write((byte)(lines.Any(r=>r.Bench) ? 2 : 1));
                w.Write(lines.Length);
                foreach (var r in lines)
                {
                    w.Write(r.Goal); w.Write(r.Item); w.Write(r.Endpoint); w.Write(r.Lot); w.Write(r.Collected);
                    w.Write((byte)((r.Matrix ? 1 : 0)|(r.Process ? 2 : 0)|(r.Power ? 4 : 0)|(r.Bench ? 8 : 0)));
                    w.Write(r.Components.Length);
                    foreach (int id in r.Components) w.Write(id);
                }
                w.Write(ConstructionLedger.Write(lines.Select(r=>r.Paid)));
                if (bytes.Length>MaxPauseBytes) throw new InvalidDataException("Oversized paid wait");
                return bytes.ToArray();
            }
        }

        private const int MaxPauseBytes=16*1024*1024;
        internal void ReadPauses(BinaryReader outer,int planet)
        {
            int size=outer.ReadInt32();
            if (size<5 || size>MaxPauseBytes || size>outer.BaseStream.Length-outer.BaseStream.Position)
                throw new InvalidDataException("Invalid paid wait length");
            using (var reader=new BinaryReader(new MemoryStream(outer.ReadBytes(size),false)))
            {
                int version=reader.ReadByte();
                if (version!=1 && version!=2) throw new InvalidDataException("Unknown paid wait format");
                int count=reader.ReadInt32();
                if (count<1 || count>128 || pausedLines.Count!=0) throw new InvalidDataException("Invalid paid wait count");
                var rows=new ParkReceipt[count];
                bool motor=false;
                for (int i=0;i<count;i++)
                {
                    var r=rows[i]=new ParkReceipt { Goal=reader.ReadInt32(),Item=reader.ReadInt32(),
                        Endpoint=reader.ReadInt32(),Lot=reader.ReadInt32(),Collected=reader.ReadInt32(),Detached=true };
                    int flags=reader.ReadByte(),length=reader.ReadInt32();
                    r.Bench=(flags&8)!=0;
                    if (flags>(version==1 ? 7 : 15) || r.Bench && (r.Lot!=0 || r.Goal!=2104 || r.Item!=2101) || r.Goal<=0 || r.Item<=0 || r.Endpoint<=0 || r.Collected<0 ||
                        r.Collected>r.Lot || r.Lot>500 || r.Lot>0 && (motor || r.Item!=1203 || r.Goal!=2104) ||
                        length<11 || length>2200000 || length%11!=0 ||
                        length*4>reader.BaseStream.Length-reader.BaseStream.Position)
                        throw new InvalidDataException("Invalid paid wait entry");
                    motor|=r.Lot>0;
                    r.Matrix=(flags&1)!=0; r.Process=(flags&2)!=0; r.Power=(flags&4)!=0;
                    r.Components=new int[length];
                    for (int k=0;k<length;k++)
                        if ((r.Components[k]=reader.ReadInt32())<0) throw new InvalidDataException("Invalid part identity");
                }
                var works=ConstructionLedger.Read(reader.ReadBytes((int)(reader.BaseStream.Length-reader.BaseStream.Position)));
                if (works.Count!=count) throw new InvalidDataException("Missing paid line");
                var ids=new HashSet<int>();
                for (int i=0;i<count;i++)
                {
                    var r=rows[i];
                    var p=r.Paid=works[i];
                    int index=Array.IndexOf(p.Owners,r.Endpoint);
                    if (p.Planet!=planet || !p.ByCompanion || p.Retiring || p.PaidOnly || p.ChargeItem!=0 ||
                        p.Issued.Any(v=>!v) || p.Owners.Any(id=>id<=0 || !ids.Add(id)) || index<0 ||
                        r.Components.Length!=11*p.Owners.Length || r.Lot>0 && p.Parts[index].item.ID!=2101 ||
                        r.Bench && p.Parts[index].item.ID!=2101 || r.Lot==0 && !r.Bench && !p.Parts[index].desc.isBelt)
                        throw new InvalidDataException("Inconsistent paid line");
                }
                pausedLines.AddRange(rows);
            }
        }

        private void RebindPauses(PlanetFactory f)
        {
            if (f==null || f.gameData!=game) return;
            foreach (var r in pausedLines.Where(x=>x.Detached && x.Paid.Planet==f.planet.id).ToArray())
            {
                // A changed port, recipe or identity voids the claim. Never
                // restore links, set recipes, or transfer inventory here.
                if (!r.Check(f,true)) { EndWait(r); continue; }
                FactoryStock.RecordOwned(f,r.Paid,r.Matrix);
                if (r.Process) FactoryStock.RecordProcess(f,r.Paid);
                if (r.Power) FactoryStock.PowerPath(f,r.Paid);
                r.Bind(f);
                r.Detached=false;
                // A new campaign controller surveys paid outlets and prices
                // only the outstanding demand from the restored body.
                FactoryStock.Changed(f);
                if (!r.Bench && (r.Lot==0 || !AutoBuilder.RestoreMotors(worker,r))) EndWait(r);
            }
        }

        private static RemoteIndustry active;
        private GameData game;
        private WeakReference claimWorld;
        private Player worker;
        internal readonly PlanetaryFreight LocalRoutes=new PlanetaryFreight();
        private RemoteProject request;
        internal LaunchContext Launch;

        // Dated requests in products/minute. This is a production bill, never inventory
        // or credit for freight capacity. Natural D2 is credited only once, at delivery.
        internal sealed class ScaleBill
        {
            internal readonly double Titanium, Silicon, DirectHydrogen, Deuterium, PlantRods,
                RocketRods, ComponentSails, DirectSails, Science;
            internal ScaleBill(double science,double rockets,double shots,int plants)
            {
                Science=science;
                PlantRods=1.5*Math.Max(0,plants);
                RocketRods=4*rockets;
                Titanium=OreLoad(1004,science,science,science,rockets)+PlantRods;
                Silicon=OreLoad(1003,science,science,science,rockets);
                DirectHydrogen=14*science+48*rockets;
                Deuterium=5*science+40*rockets+10*PlantRods;
                ComponentSails=6*rockets;
                DirectSails=shots;
            }
            internal double Hydrogen(double delivered)
            {
                return HydrogenBill(DirectHydrogen,Deuterium,delivered);
            }
            internal int Collectors(double h,double d,double efficiency)
            {
                if (!(h>0) || !(d>=0) || !(efficiency>0 && efficiency<=1)) return 0;
                for (int n=1;n<=40;n++)
                    if (n*h*efficiency+.0001>=Hydrogen(n*d*efficiency)) return n;
                return 0; // no such site count on this giant
            }
        }

        internal ScaleBill Workload;
        internal bool ScalingSupply
        {
            get { return Scaling && GreenReceipt>0 && Launch!=null && Launch.Stretch &&
                DysonResearch.StressShift(GameMain.gameTick,game.history.currentTech); }
        }

        internal void RepriceScale(PlanetData home)
        {
            Workload=null;
            if (!ScalingSupply || worker.factory!=home.factory || !Launch.AtHome(worker)) return;
            var f=home.factory;
            var gas=FactoryStock.Freight(f);
            var need=Launch.ReadLaunchDemand();
            var bill=new ScaleBill(40,need.PlanSP>need.LoadedR ? Launch.Rate(2312) : 0,
                need.PlanCP>need.LoadedE+need.Free ? Launch.Rate(2311) : 0,FactoryStock.FusionCount(f));
            Workload=bill;
            demandRates[1003]=bill.Silicon;
            demandRates[1004]=bill.Titanium;
            demandRates[1121]=bill.Deuterium;
            demandRates[1120]=bill.Hydrogen(Math.Min(gas.Assigned(1121),gas.SourceRate(1121)));
            foreach (int id in new[]{1003,1004,1120,1121}) deadlines[id]=GameMain.gameTick+36000;
            FactoryStock.Changed(f);
        }

        // The parts stay in the companion package. Only the parked project
        // can release its floor. Later purchases above it remain spendable.
        private RemoteProject parkedKit;
        internal bool CollectorParked { get { return parkedKit!=null; } }
        private readonly Dictionary<int,int> kitFloor=new Dictionary<int,int>();
        // Goods of the own paused work while the companion helps with somebody's plans.
        internal Dictionary<int,int> VisitFloor;

        internal static int KitHold(int item,int held,int thrusters)
        {
            int limit=item==1205 ? 50 : item==1406 || item==2207 ? 20 :
                item==1107 ? Math.Min(25,5*(20-Math.Max(0,thrusters))) : 0;
            return Math.Max(0,Math.Min(held,limit));
        }

        internal static int Spendable(Player actor,int item)
        {
            int all=actor.package.GetItemCount(item),held=all,floor;
            var industry=Current;
            if(industry==null || industry.worker!=actor) return held;
            if(industry.parkedKit!=null && industry.kitFloor.TryGetValue(item,out floor)) held=Math.Max(0,held-floor);
            var blocks=industry.LocalRoutes.Blocks;
            if(blocks!=null) held-=blocks.ExpeditionReserve(item,held);
            // BuildVisit took its snapshot after both reservations.
            if(industry.VisitFloor!=null && industry.VisitFloor.TryGetValue(item,out floor))
                held=Math.Min(held,Math.Max(0,all-floor));
            return held;
        }

        internal void ParkCollector(RemoteProject paid)
        {
            if (paid==null || !paid.CollectorOrder || !paid.PaidCollectorStage ||
                !paid.CanStudyAtHome || parkedKit!=null || worker.mecha.forge.tasks.Count!=0)
                throw new InvalidOperationException("Collector must yield at a paid boundary");
            parkedKit=paid;
            int thrusters=worker.package.GetItemCount(1406);
            foreach (int id in new[]{1107,1205,1406,2207})
                kitFloor[id]=KitHold(id,worker.package.GetItemCount(id),thrusters);
            Debug.Log("DSP Layout Planner site search: collector reserve tick="+GameMain.gameTick+
                " alloy="+kitFloor[1107]+" rings="+kitFloor[1205]+" thrusters="+kitFloor[1406]+" cells="+kitFloor[2207]);
        }

        private void ReleaseKit(RemoteProject paid)
        {
            if (parkedKit!=paid) return;
            parkedKit=null;
            kitFloor.Clear();
        }

        internal void ResumeCollector(RemoteProject paid)
        {
            if (parkedKit!=paid || kitFloor.Any(x=>worker.package.GetItemCount(x.Key)<x.Value))
                throw new InvalidOperationException("Collector inventory changed");
            Debug.Log("DSP Layout Planner site search: collector resume tick="+GameMain.gameTick+
                " alloy="+worker.package.GetItemCount(1107)+" rings="+worker.package.GetItemCount(1205)+
                " thrusters="+worker.package.GetItemCount(1406));
            ReleaseKit(paid);
            scheduledBranch=null;
            scheduledItem=1120;
            forecast=new WeakReference(paid);
        }
        internal PhaseAState Campaign;
        internal bool Scaling { get { return Current==this && Campaign!=null && Campaign.Bound; } }
        internal bool PendingRemote { get { return request!=null; } }
        internal readonly FactoryRevamp Workshops=new FactoryRevamp();
        internal readonly WindRetirement Wind=new WindRetirement();

        internal static void ForgetWorkshop(PlanetFactory factory,int id)
        {
            if(active!=null && factory!=null && factory.gameData==active.game)
            {
                try
                {
                    if(id>0 && factory.planet!=null) active.ForgetRemote(factory,id);
                    if (active.Launch!=null) active.Launch.Forget(factory,id);
                    active.Workshops.Forget(factory,id);
                    active.Wind.Forget(factory,id);
                }
                catch(Exception ex) { Debug.LogWarning("Remote removal "+id+" "+ex.Message); }
            }
        }
        private void ForgetRemote(PlanetFactory f,int id)
        {
            int planet=f.planet.id;
            foreach(var h in hubs.Where(x=>x.Value.Planet==planet && x.Value.Station==id).ToArray())
            {
                hubs.Remove(h.Key);
                if(LocalRoutes.Blocks!=null) LocalRoutes.Blocks.ForgetLanding(h.Key);
                Debug.Log("Remote landing removed gid="+h.Key);
            }
            foreach(var pair in Claims.Where(x=>x.Value.Planet==planet).ToArray())
            {
                var c=pair.Value;
                if(c.Fuel!=null && (id==c.Fuel.Box || id==c.Fuel.Arm || id==c.Fuel.Plant))
                {
                    c.ForgetFuel();
                    Debug.Log("DSP Layout Planner site search: imports tick="+GameMain.gameTick+" fuel removed gid="+c.Gid);
                }
                if(c.Miner==id) ForgetMine(pair.Key,c,f);
                else if(c.Station==id) ForgetPort(pair.Key,c);
                else
                {
                    c.Mills.RemoveAll(m=>m.Entity==id);
                    if(c.Assembly!=null && c.Assembly.Entity==id) c.Assembly=null;
                    if(c.Lanes.RemoveAll(l=>l.Removed(id))+c.Shafts.RemoveAll(s=>s.Removed(f,id))>0)
                    {
                        c.SurveyedShaft=false;
                        Debug.Log("Remote inlet removed planet="+planet+" entity="+id);
                    }
                }
            }
        }

        internal void ForgetPort(int key,Claim c)
        {
            Debug.Log("Remote station removed gid="+c.Gid+" mine="+c.Miner);
            c.Station=c.Gid=0; c.PortAt=Vector3.zero;
            c.Shafts.Clear(); c.Lanes.Clear(); c.SurveyedShaft=false;
            c.Mills.Clear(); c.Assembly=null;
            if(LocalRoutes.Blocks!=null) LocalRoutes.Blocks.ForgetImport(key,c);
        }

        internal void ForgetMine(int key,Claim c,PlanetFactory f)
        {
            int branch=BranchNumber(c);
            Claim first;
            if(c==iceMine) iceMine=new Claim();
            else if(branch>0) branches.Remove(branch);
            else if(sites.TryGetValue(key,out first) && first==c)
            {
                sites.Remove(key);
                foreach(var entry in branches.Where(x=>x.Value.Key==key).ToArray())
                {
                    var next=entry.Value.Value;
                    var world=game ?? (claimWorld==null ? null : claimWorld.Target as GameData);
                    var planet=world==null ? null : world.galaxy.PlanetById(next.Planet);
                    if(planet==null || !next.Matches(planet.factory,false))
                    {
                        ForgetMine(key,next,planet==null ? null : planet.factory);
                        continue;
                    }
                    branches.Remove(entry.Key);
                    sites[key]=next;
                    Debug.Log("Remote mine promoted key="+key+" miner="+next.Miner);
                    break;
                }
            }
            else return;
            if(f!=null) RemoteMineSite.Vacated(f,c.Miner,c.MineAt);
            if(LocalRoutes.Blocks!=null) LocalRoutes.Blocks.ForgetImport(key,c);
            Debug.Log("Remote mine removed planet="+c.Planet+" miner="+c.Miner);
        }

        private readonly Dictionary<int,Claim> sites = new Dictionary<int,Claim>();
        private readonly Dictionary<int,Claim> hubs = new Dictionary<int,Claim>();
        private readonly Dictionary<int,int> crowded = new Dictionary<int,int>();
        private readonly Dictionary<int,SurfaceGround.SiteState> blocked = new Dictionary<int,SurfaceGround.SiteState>();
        private readonly Dictionary<int,Retry> deferred = new Dictionary<int,Retry>();
        private SurfaceGround.SiteState sealedHome;
        private bool flightCharged;
        internal void NoReceiverPad()
        {
            sealedHome=new SurfaceGround.SiteState(worker.factory);
            flightCharged=worker.mecha.coreEnergy>=worker.mecha.coreEnergyCap*0.65;
        }
        internal bool NoReceiverSpace(PlanetData home)
        {
            return worker!=null && home!=null && worker.factory==home.factory && sealedHome.Matches(home.factory) &&
                (flightCharged || worker.mecha.coreEnergy<worker.mecha.coreEnergyCap*0.65);
        }
        private WeakReference forecast;
        private int scheduledItem;

        // Only opportunistic orders go through this queue. A direct request
        // inside a paid recipe still belongs to its original caller.
        private sealed class Retry
        {
            internal string Terrain;
            internal int Openings,Unlocks,Slots,Ports,Inventories;
            internal long[] Kit;
        }
        private static readonly int[] equipment={2001,2011,2201,2203,2205,2301,2302,2303,2104,5002,1405,1107,1303,1206,2206,2209};
        private Retry Observe(int item)
        {
            var f=worker.factory;
            return new Retry {
                Terrain=Scaling && (item==1003 || item==1004) ? OreExpedition.ScanEvidence(worker,item) : null,
                Openings=ConstructionClearance.Reopened(f),Unlocks=game.history.recipeUnlocked.Count,
                Slots=RemoteProcurement.CargoRoom(worker,item),Ports=game.galacticTransport.stationCursor,
                Inventories=f.factoryStorage.storageCursor,
                Kit=equipment.Select(id=>Math.Min(id==2001?200:20,worker.package.GetItemCount(id)+MallStock.CollectableCount(f,id))).ToArray()
            };
        }
        internal bool Deferred(int item)
        {
            Retry last;
            if(!deferred.TryGetValue(item,out last)) return false;
            if (StillDeferred(last,Observe(item))) return true;
            deferred.Remove(item);
            return false;
        }
        private static bool StillDeferred(Retry last, Retry now)
        {
            return now.Terrain==last.Terrain && now.Openings==last.Openings && now.Unlocks==last.Unlocks && now.Ports==last.Ports &&
                now.Inventories==last.Inventories && now.Slots<=last.Slots &&
                !now.Kit.Where((count,i)=>count>last.Kit[i]).Any();
        }
        private IAutomaticConstruction Schedule(int item,Func<IAutomaticConstruction> plan)
        {
            if (!Scaling) scheduledBranch=null;
            try
            {
                var order=plan();
                if(order==null) return null;
                forecast=new WeakReference(order);
                scheduledItem=item;
                return order;
            }
            catch(ProductionSiteUnavailable) { BlockOrder(item); return null; }
            catch(LocalSupplyNeeded) { BlockOrder(item); return null; }
        }
        // Gross, simultaneous ore load. A backed-up receiver has stock for
        // the next trip but does not permanently replace extraction capacity.
        internal static double OreLoad(int ore,double yellow,double purple,double green,double rockets)
        {
            if (ore==1004) return 6*yellow+2*purple+10*green+80*rockets;
            if (ore==1003) return 20*purple+8*green+92*rockets;
            return 0;
        }

        internal static bool NeedsExtractor(double goal,double source,int exporters)
        {
            // A new mine must be seen in the live survey before ordering
            // another. No expansion on a missing survey or a zero-rate outage.
            return exporters>0 && source>0 && source+.01<goal && exporters<Math.Ceiling(goal/90);
        }

        // Additional shafts are speculative until the first Green line
        // discharges. A mine already paid for must still be connected.
        internal static bool HoldNewMine(int ore,bool opening,bool paid,bool approaching,int collectors,double green)
        {
            return (ore==1003 || ore==1004) && !opening && !paid && approaching &&
                (collectors<=0 || green<=0);
        }

        internal bool ReserveCollectorTurn(PlanetData home,int ore)
        {
            if (!Scaling || Launch==null || !Launch.Stretch || home==null || home.factory==null) return false;
            if (!game.history.TechUnlocked(1704))
            {
                // During the last mixed studies do not send the only worker
                // away for speculative capacity beyond the next paid pair.
                if (!game.history.TechUnlocked(1143) || Campaign.Controller==null ||
                    !Campaign.Controller.CampaignStudy(game.history.currentTech) ||
                    FactoryStock.Freight(home.factory).SourceRate(ore)<(ore==1003 ? 120 : 102)) return false;
            }
            return HoldNewMine(ore,!OreDock(home,ore),false,true,RemoteGas.Installed(home),GreenReceipt);
        }

        internal IAutomaticConstruction GrowOre(PlanetData home,int item,double goal,SurfaceOutlet[] known)
        {
            if (!Scaling || (item!=1003 && item!=1004) || !ReadyForRoute(home) || Deferred(item) ||
                !CanCommission(home) || !Standing(home,item).Any() || !OreDock(home,item)) return null;
            var claims=SitesFor(item).ToArray();
            var pending=claims.FirstOrDefault(c=>c.Miner>0 && c.Station==0 && BranchNumber(c)>0);
            int live=Exporters(home,item,true).Count();
            double actual=FactoryStock.Freight(home.factory).SourceRate(item);
            if(goal>0)
            {
                goal-=PlayerStock.Rate(home.factory,item,goal);
                if(goal<=0 || OtherRate(home,item)>=goal) return null;
            }
            if (live==0 || (ScalingSupply ? pending==null && goal<=actual+.01 :
                !NeedsExtractor(goal,actual,live))) return null;
            scheduledBranch=null;
            if (pending!=null)
            {
                var key=Tuple.Create(item,BranchNumber(pending));
                Retry last;
                if (branchRetry.TryGetValue(key,out last) && StillDeferred(last,Observe(item))) return null;
                scheduledBranch=key;
                branchRetry.Remove(key);
                return Schedule(item,()=>RemoteProject.ResumeBranch(item,known,pending));
            }
            if (ScalingSupply && LocalRoutes.CanExtend)
            {
                var next=claims.Where(c=>c.Station>0 && c.Mills.Count==0 && c.Assembly==null &&
                    !c.SurveyedShaft && c.Shafts.Count<8).OrderBy(c=>c.Shafts.Count).FirstOrDefault();
                if (next!=null)
                    return Schedule(item,()=>RemoteProject.AddShaft(item,known,next));
            }
            if (live!=claims.Length || branches.Count>=BranchLimit || ReserveCollectorTurn(home,item)) return null;
            return Schedule(item,()=>RemoteProject.NewBranch(item,known));
        }

        internal IAutomaticConstruction ExpandSciencePort(PlanetData home,int ore,double rate,SurfaceOutlet[] known)
        {
            if (!Scaling || !ReadyForRoute(home) || Deferred(ore) || NoReceiverSpace(home) ||
                !Standing(home,ore).Any() || rate<=0) return null;
            // A saturated import may need an entirely new tower. Its
            // procurement still pays the full station and ship bill.
            if (!CanSparePort(home,true) && (!game.history.TechUnlocked(1126) ||
                !Standing(home,ore).Any(h=>h.workShipCount>0 && h.workShipCount+h.idleShipCount>=10) ||
                FactoryStock.Freight(home.factory).SourceRate(ore)<120)) return null;
            scheduledBranch=null;
            return Schedule(ore,()=>StationSupply.Connect(ore,10000,known,rate));
        }

        internal IAutomaticConstruction GrowScienceFleet(int material,StationComponent dock,int target,SurfaceOutlet[] known)
        {
            if (Deferred(material) || !Scaling) return null;
            scheduledBranch=null;
            return Schedule(material,()=>StationSupply.Grow(material,dock,target,known));
        }
        private void BlockOrder(int item)
        {
            if (Scaling && scheduledBranch!=null) branchRetry[scheduledBranch]=Observe(item);
            else deferred[item]=Observe(item);
        }
        internal bool DeferOrder(IAutomaticConstruction order)
        {
            if(order==null || forecast==null || forecast.Target!=order ||
                worker==null || worker.factory==null || worker.sailing) return false;
            BlockOrder(scheduledItem);
            forecast=null;
            return true;
        }
        internal static bool TryDefer(ref IAutomaticConstruction order,PlanetData home)
        {
            if(Current==null || home!=AutomationActor.Planet) return false;
            if(!Current.DeferOrder(order))
            {
                var mandatory=order as RemoteProject;
                var port=order as StationSupply;
                if(mandatory==null && port==null || Current.worker==null || Current.worker.sailing ||
                    Current.worker.factory!=home.factory) return false;
                int ore=mandatory!=null ? mandatory.ReturnByCourier() : port.ReturnByCourier();
                if(ore==0) return false;
                Current.deferred[ore]=Current.Observe(ore);
                return true;
            }
            order.Dispose();
            order=null;
            return true;
        }
        internal sealed class Mill
        {
            internal int Entity, Inlet, SourcePort=-1, CopperPort=-1;
            internal Vector3 Position;

            internal bool Processes(PlanetFactory f,int product)
            {
                if(Entity<=0 || Inlet<0 || Entity>=f.entityCursor) return false;
                var e=f.entityPool[Entity];
                return e.id==Entity && e.protoId==(CopperPort>=0 ? 2303 : 2302) && (e.pos-Position).sqrMagnitude<0.01f &&
                    e.assemblerId>0 && e.assemblerId<f.factorySystem.assemblerCursor &&
                    f.factorySystem.assemblerPool[e.assemblerId].entityId==Entity &&
                    f.factorySystem.assemblerPool[e.assemblerId].recipeId==LDB.items.Select(product).maincraft.ID;
            }
        }

        internal sealed class Claim
        {
            internal int Planet, Miner, Station, Gid;
            internal Vector3 MineAt, PortAt;
            internal readonly List<Mill> Mills=new List<Mill>();
            internal Mill Assembly;
            internal readonly List<RemoteMineSite.Shaft> Shafts=new List<RemoteMineSite.Shaft>();
            internal readonly List<ImportLane> Lanes=new List<ImportLane>();
            internal bool SurveyedShaft,RepairSent,WindOnly,Crowded,WindReturn;
            internal int WindAnchor,WindCount;
            internal MineFuel Fuel;
            internal void ForgetFuel()
            {
                Fuel=null; WindOnly=true; RepairSent=false;
            }

            internal bool Processes(PlanetFactory f,int product)
            {
                if(!Matches(f,true)) return false;
                foreach(var line in Mills) if(line.Processes(f,product)) return true;
                return false;
            }

            internal StationComponent Port(PlanetFactory f,int gid)
            {
                if(!Matches(f,true)) return null;
                var s=RemoteOreStation.Lookup(f,Station);
                return s!=null && (gid==0 || s.gid==gid) ? s : null;
            }

            internal bool Collector(PlanetFactory f)
            {
                if(f==null || f.planet==null || f.planet.id!=Planet || f.transport==null || f.entityPool==null ||
                    Station<=0 || Station>=f.entityCursor || Station>=f.entityPool.Length) return false;
                var e=f.entityPool[Station];
                if(e.id!=Station || e.protoId!=ItemProto.stationCollectorId || e.stationId<=0 ||
                    e.stationId>=f.transport.stationCursor || !((e.pos-PortAt).sqrMagnitude<.01f)) return false;
                var s=f.transport.GetStationComponent(e.stationId);
                return s!=null && s.id==e.stationId && s.entityId==Station && s.planetId==Planet &&
                    s.isCollector && Gid>0 && s.gid==Gid && f.gameData.galacticTransport!=null &&
                    Gid<f.gameData.galacticTransport.stationCursor && f.gameData.galacticTransport.stationPool[Gid]==s;
            }

            internal bool Matches(PlanetFactory f, bool station)
            {
                int id=station ? Station : Miner;
                if (f==null || f.planet==null || f.planet.id!=Planet || f.entityPool==null ||
                    id<=0 || id>=f.entityCursor || id>=f.entityPool.Length) return false;
                var e=f.entityPool[id];
                if(!station)
                {
                    var sys=f.factorySystem;
                    if(sys==null || sys.minerPool==null || e.minerId<=0 || e.minerId>=sys.minerCursor ||
                        e.minerId>=sys.minerPool.Length || sys.minerPool[e.minerId].id!=e.minerId ||
                        sys.minerPool[e.minerId].entityId!=id || sys.minerPool[e.minerId].type!=EMinerType.Vein) return false;
                }
                return e.id==id && e.protoId==(station ? StationSupply.StationItem : 2301) &&
                    (e.pos-(station ? PortAt : MineAt)).sqrMagnitude<0.01f;
            }
        }

        internal string SiteEvidence(int item)
        {
            return string.Join("",Claims.Where(p=>p.Key==item).Select(p=>"/"+p.Value.Planet+":"+
                p.Value.Miner+":"+p.Value.Station+":"+p.Value.Gid).ToArray());
        }

        internal Claim Site(int item)
        {
            Claim site;
            if(item==1011) return iceMine;
            if (!sites.TryGetValue(item,out site)) sites.Add(item,site=new Claim());
            return site;
        }

        // Stone smelting is a fallback for the first panels on a windless
        // world. Once sailing is possible, use the actual silicon deposit.
        internal static bool MineSilicon(PlanetFactory home)
        {
            return Current!=null && AutomationActor.Current.mecha.thrusterLevel>=2 &&
                GameMain.history.universeObserveLevel>=2 && OreExpedition.CanImport(home,1003);
        }

        internal void RegisterHub(PlanetFactory factory,StationComponent hub)
        {
            if (factory!=worker.factory || hub.planetId!=factory.planet.id || hub.entityId<=0 ||
                hub.entityId>=factory.entityCursor || hub.gid<=0 || !hub.isStellar || hub.isCollector ||
                factory.entityPool[hub.entityId].stationId!=hub.id)
                throw new ProductionSiteUnavailable("완공한 수입 기지의 등록 정보를 확인합니다.");
            // The factory may reuse a vacated entity before the galactic network
            // reuses its old global station id.
            foreach(int old in hubs.Where(p=>p.Key!=hub.gid && p.Value.Planet==hub.planetId &&
                p.Value.Station==hub.entityId).Select(p=>p.Key).ToArray()) hubs.Remove(old);
            hubs[hub.gid]=new Claim { Planet=hub.planetId, Station=hub.entityId, PortAt=factory.entityPool[hub.entityId].pos };
        }

        // A global id can be recycled after dismantling. Match the home,
        // local entity, footprint and transport record before taking control.
        internal bool Owns(PlanetData home,StationComponent hub)
        {
            Claim claim;
            return hub!=null && home!=null && hub.planetId==home.id && hubs.TryGetValue(hub.gid,out claim) &&
                claim.Station==hub.entityId && claim.Matches(home.factory,true) && hub.isStellar && !hub.isCollector &&
                home.factory.entityPool[hub.entityId].stationId==hub.id &&
                home.factory.transport.GetStationComponent(hub.id)==hub && hub.gid<game.galacticTransport.stationCursor &&
                game.galacticTransport.stationPool[hub.gid]==hub;
        }

        // Only surplus from our own dedicated import slots. Do not change orders,
        // settings, or take material feeding a belt or claimed by an outbound trip.
        private int StudySlot(PlanetData home,StationComponent hub,int item)
        {
            if(Current!=this || worker.factory!=home.factory || !Owns(home,hub) || hub.storage==null ||
                StationFeed.HasActive(hub,item) || FreightNetwork.HasOutlet(hub,item)) return -1;
            int found=-1;
            for(int k=0;k<hub.storage.Length;k++)
            {
                var s=hub.storage[k];
                if(s.itemId!=item) continue;
                if(found>=0 || s.localLogic!=ELogisticStorage.None || s.remoteLogic==ELogisticStorage.Supply ||
                    s.keepMode!=0 || RemoteOreStation.Unreserved(s)==0) return -1;
                found=k;
            }
            return found;
        }

        // A staffed demand slot survives the interval between a withdrawal
        // and the next ship. Empty inventory alone is not a missing route.
        internal bool OreDock(PlanetData home,int item)
        {
            var net=game.galacticTransport;
            return hubs.Keys.Where(id=>id>0 && id<net.stationCursor).Select(id=>net.stationPool[id])
                .Any(h=>Owns(home,h) && h.workShipCount+h.idleShipCount>0 && h.storage!=null &&
                    h.storage.Any(s=>s.itemId==item && s.max>0 && s.remoteLogic==ELogisticStorage.Demand));
        }

        // A full ship can overfill a recurring ore receiver. Its target
        // and all outbound orders stay reserved for the belt. Never price
        // inbound reservations as cargo that the courier could collect.
        internal static int StudyOverflow(StationStore store)
        {
            if (store.itemId!=1003 && store.itemId!=1004 || store.max<=0 || store.keepMode!=0 ||
                store.localLogic!=ELogisticStorage.None || store.remoteLogic!=ELogisticStorage.Demand) return 0;
            return Math.Max(0,RemoteOreStation.Unreserved(store)-store.max);
        }

        // A saturated dedicated ore slot can replenish a paid finite row.
        // Leave a full vessel and half the target for the standing belt.
        // Rechecked under the station lock before physical pickup.
        internal static int StudyReserveLot(StationStore store,int cargo)
        {
            int extra=StudyOverflow(store);
            if (store.itemId!=1004 && store.itemId!=1003 || store.localLogic!=ELogisticStorage.None ||
                store.remoteLogic!=ELogisticStorage.Demand || store.keepMode!=0 || cargo<=0 ||
                store.max<=0 || RemoteOreStation.Unreserved(store)<store.max) return extra;
            return Math.Max(extra,Math.Min(3*cargo,RemoteOreStation.Unreserved(store)-Math.Max(cargo,(store.max+1)/2)));
        }

        // When the old finite Yellow pair runs dry between arrivals,
        // protect half the target and two shiploads for the live belt.
        internal static int YellowReserve(int free,int target,int cargo)
        {
            if (cargo<=0 || target<=0 || free<=0) return 0;
            long spare=free-Math.Max((target+1L)/2,2L*cargo);
            return spare<cargo ? 0 : (int)Math.Min(spare,3L*cargo);
        }

        private int StudyCargo(PlanetData home,StationComponent hub,int item,out int available)
        {
            available=0;
            if(LocalRoutes.Blocks!=null && LocalRoutes.Blocks.PrivateItem(hub,item)) return -1;
            int slot=StudySlot(home,hub,item);
            if (slot>=0)
            {
                available=RemoteOreStation.Unreserved(hub.storage[slot]);
                return slot;
            }
            if (!Scaling || worker.factory!=home.factory || !Owns(home,hub) || hub.storage==null ||
                (!CompanionOre.Supported(item) && item!=1120 && item!=1121) || hub.idleShipCount+hub.workShipCount<=0 ||
                StationFeed.HasActive(hub,item) || !FreightNetwork.HasOutlet(hub,item)) return -1;
            for(int i=0;i<hub.storage.Length;i++)
            {
                if (hub.storage[i].itemId!=item) continue;
                if (slot>=0) return -1;
                slot=i;
            }
            if (slot>=0)
            {
                if (item==1120 || item==1121)
                {
                    var gas=hub.storage[slot];
                    if (gas.keepMode!=0 || gas.localLogic!=ELogisticStorage.None ||
                        gas.remoteLogic!=ELogisticStorage.Demand || gas.max<=0 ||
                        FactorySurvey.NetworkFraction(home.factory.powerSystem,hub.pcId,hub.entityId)<=0) return -1;
                    int floor=Math.Max(game.history.logisticShipCarries,(gas.max+1)/2);
                    available=Math.Max(0,RemoteOreStation.Unreserved(gas)-floor);
                    return available>0 ? slot : -1;
                }
                available=StudyOverflow(hub.storage[slot]);
                if (game.history.TechUnlocked(1312) && StockedOre(hub,slot,item,
                    FactorySurvey.NetworkFraction(home.factory.powerSystem,hub.pcId,hub.entityId,0)))
                {
                    available=StudyReserveLot(hub.storage[slot],game.history.logisticShipCarries);
                    if (item==1004 && game.history.TechUnlocked(1141))
                        available=Math.Max(available,YellowReserve(RemoteOreStation.Unreserved(hub.storage[slot]),
                            hub.storage[slot].max,game.history.logisticShipCarries));
                }
            }
            return available>0 ? slot : -1;
        }

        internal StationComponent StudyImport(PlanetData home,int item,out int units)
        {
            var network=game.galacticTransport;
            StationComponent source=null;
            units=0;
            foreach(int gid in hubs.Keys)
            {
                if(gid<=0 || gid>=network.stationCursor) continue;
                var hub=network.stationPool[gid];
                int available;
                if(StudyCargo(home,hub,item,out available)<0) continue;
                if(available>units) { units=available; source=hub; }
            }
            return source;
        }

        internal int PickupImport(PlanetData home,StationComponent hub,int item,int amount)
        {
            if(hub==null || hub.storage==null || amount<=0) return 0;
            lock(hub.storage)
            {
                int available;
                int slot=StudyCargo(home,hub,item,out available);
                if(slot<0 || (home.factory.entityPool[hub.entityId].pos-worker.position).sqrMagnitude>22*22) return 0;
                return RemoteOreStation.TakeAvailable(hub,worker,item,Math.Min(available,amount),slot);
            }
        }

        internal int Receiver(PlanetData home,int item=0,bool recurring=false)
        {
            int available=0;
            var network=game.galacticTransport;
            foreach(int gid in hubs.Keys)
            {
                if (gid>=network.stationCursor) continue;
                var hub=network.stationPool[gid];
                if (!Owns(home,hub) || hub.storage==null || LocalRoutes.Reserved(hub)) continue;
                if (item==0) { if (hub.workShipCount+hub.idleShipCount>0) return gid; continue; }
                if (StationFeed.HasActive(hub,item)) continue;
                bool attached=FreightNetwork.HasOutlet(hub,item);
                if (recurring && attached && Scaling && StationSupply.SecondOrePort(hub,item)) return gid;
                if(hub.storage.Any(s=>s.itemId==item))
                {
                    if(hub.storage.Any(s=>s.itemId==item &&
                        (s.remoteLogic==ELogisticStorage.None && !attached ||
                         s.remoteLogic==ELogisticStorage.Demand && (!recurring || !attached && s.localLogic!=ELogisticStorage.Supply))))
                        return gid;
                    continue;
                }
                if(!attached && hub.storage.Any(s=>s.itemId==0)) available=gid;
            }
            return available;
        }

        private IEnumerable<KeyValuePair<int,Claim>> Claims
        {
            get
            {
                var all=sites.Concat(branches.Values);
                return iceMine.Miner==0 ? all : all.Concat(new[]{new KeyValuePair<int,Claim>(1011,iceMine)});
            }
        }
        private IEnumerable<Claim> AllClaims { get { return Claims.Select(p=>p.Value); } }

        // Identity only. Connected calls Dedicated, which asks us for MillPorts again.
        internal Claim FindStation(int item,StationComponent hub)
        {
            if (hub==null || game==null || hub.gid<=0 || hubs.ContainsKey(hub.gid)) return null;
            var world=game.galaxy.PlanetById(hub.planetId);
            if (world==null || world.factory==null || RemoteOreStation.Lookup(world.factory,hub.entityId)!=hub) return null;
            Claim found=null;
            foreach (var c in SitesFor(item))
            {
                if (c.Planet!=world.id || c.Station!=hub.entityId || !c.Matches(world.factory,true)) continue;
                if (found!=null || c.Gid!=0 && c.Gid!=hub.gid ||
                    branches.Values.Any(p=>p.Value!=c && p.Value.Gid==hub.gid)) return null;
                found=c;
            }
            return found;
        }

        internal int InitialTowerBill(PlanetData home,int item,int exporters)
        {
            // A fully equipped first mining trip need not wait for a
            // speculative third tower. Keep the paired procurement
            // when a silicon mine is already waiting for freight.
            bool readyPair=Scaling && item==1004 && exporters==1 &&
                !SitesFor(1003).Any() && worker.package.GetItemCount(StationSupply.StationItem)>=2 &&
                worker.package.GetItemCount(StationSupply.ShipItem)>0;
            bool silicon=!readyPair && Scaling && item==1004 && exporters==1 && Campaign.Local(home.factory) &&
                Rate(1003)>0 && Exporter(home,1003)==null && OreExpedition.CanImport(home.factory,1003);
            return RemoteProject.InitialTowers(exporters,Scaling,item==1004,silicon);
        }

        internal bool HasDock(PlanetData home)
        {
            var net=game.galacticTransport;
            return hubs.Keys.Any(id=>id>0 && id<net.stationCursor && Owns(home,net.stationPool[id]));
        }
        internal int BranchNumber(Claim c)
        {
            return branches.FirstOrDefault(p=>p.Value.Value==c).Key;
        }
        internal Claim LiveFirst(int key)
        {
            var c=Site(key);
            if(c.Miner>0)
            {
                var planet=game.galaxy.PlanetById(c.Planet);
                if(planet==null || !c.Matches(planet.factory,false))
                    ForgetMine(key,c,planet==null ? null : planet.factory);
                else if(c.Station>0 && c.Port(planet.factory,c.Gid)==null) ForgetPort(key,c);
            }
            return Site(key);
        }
        internal bool CanBranch(int key)
        {
            return Scaling && LiveFirst(key).Miner>0 && branches.Count<BranchLimit && !branches.ContainsKey(int.MaxValue);
        }
        internal int ReserveBranch(int key)
        {
            if (!CanBranch(key)) throw new ProductionSiteUnavailable("No available colony branch");
            return branches.Count==0 ? 1 : checked(branches.Keys.Last()+1);
        }

        internal int MillPorts(StationComponent hub,int ore,bool outlets=false)
        {
            Claim site;
            if(hub==null || hub.storage==null || hub.storage.Length<2) return 0;
            int product=hub.storage[1].itemId;
            // Additional raw lanes use only the input mask. They grant
            // no output rights, smelter slots, reservations or production.
            if (product==0 && !outlets && ore>=1001 && ore<=1004)
            {
                var raw=FindStation(ImportOrder.ClaimKey(ore),hub);
                if (raw!=null && raw.Mills.Count==0 && raw.Assembly==null)
                    return raw.Shafts.Aggregate(0,(bits,line)=>bits|line.Mask(hub,ore)) |
                        raw.Lanes.Aggregate(0,(bits,line)=>bits|line.Mask(hub,ore));
            }
            if(product==0)
            {
                // The first furnace's two physical connections must be
                // verified before its empty supply slot can be enabled.
                foreach(var pair in Claims)
                {
                    var claim=pair.Value;
                    if(claim.Planet!=hub.planetId || claim.Station!=hub.entityId || claim.Mills.Count==0) continue;
                    product=pair.Key==1003 ? 1105 : pair.Key==1004 ? 1106 : pair.Key;
                    break;
                }
            }
            if(ore<=0 || RemoteSmelter.Ore(product)!=ore || (site=FindStation(product,hub))==null ||
                site.Planet!=hub.planetId ||
               site.Station!=hub.entityId || site.Mills.Count==0 || hub.slots==null) return 0;
            var world=game.galaxy.PlanetById(site.Planet);
            if(world==null || !site.Matches(world.factory,true)) return 0;
            int mask=0;
            foreach(var line in site.Mills)
            {
                if(line.Inlet>=hub.slots.Length || !line.Processes(world.factory,product)) continue;
                int slot=outlets?line.SourcePort:line.Inlet;
                if(slot==-2)
                {
                    // v6 allowed at most one raw spur and did not store its slot.
                    if (hub.slots.Count(s=>s.beltId>0 && s.dir==IODir.Output && s.storageIdx==1)!=1) continue;
                    slot=Array.FindIndex(hub.slots,s=>s.beltId>0 && s.dir==IODir.Output && s.storageIdx==1);
                }
                if(slot>=0 && slot<hub.slots.Length) mask|=1<<slot;
            }
            return mask;
        }

        internal void NeedRoom(int product)
        {
            if(RemoteAssembly.Primary(product)>0)
            {
                if(Current==this && StationSupply.HasOwnedHub(AutomationActor.Planet)) assemblyOrders.Add(product);
                return;
            }
            int ore=RemoteSmelter.Ore(product);
            if(ore==0 || RemoteSmelter.Dedicated(product) && (Current!=this ||
                !StationSupply.HasOwnedHub(AutomationActor.Planet))) return;
            Claim claim;
            int count=sites.TryGetValue(RemoteSmelter.SiteKey(product),out claim) ? claim.Mills.Count : 0;
            // One new shortage can grow the line by one. Identical reports
            // before the first physical installation do not accumulate orders.
            crowded[product]=Math.Min(15,count+1);
        }
        internal bool HasMillRequest { get { return crowded.Count>0 || HasAssembly; } }

        // A failed local route is not by itself a shortage. Keep the request
        // queued while one full accessible depot can cover local withdrawals.
        private bool StockedAtHome(PlanetData home,int product)
        {
            return MallStock.CollectableCount(home.factory,product)>=MallStock.Target(product);
        }

        // A new optional export port must not occupy the worker while an
        // entire processor or alloy industry is still missing. Quote the two
        // station recipes against the same stock ledger (both need particle containers).
        // Mandatory ore, existing ports and extra mills on them bypass this.
        internal bool CanSparePort(PlanetData home,bool vessel=false)
        {
            const int localPort=2103, stellar=StationSupply.StationItem;
            if(worker.package.GetItemCount(stellar)>0 && (!vessel || worker.package.GetItemCount(StationSupply.ShipItem)>0)) return true;
            var plan=new FabricationPlan(
                id=>worker.package.GetItemCount(id)+(int)Math.Min(int.MaxValue/2,MallStock.CollectableCount(home.factory,id)),
                id=>AutoBuilder.FabricationRecipes(game.history,id,true).ToArray(),
                id=>id!=localPort && id!=stellar && (!vessel || id!=StationSupply.ShipItem),true);
            var order=new Dictionary<int,int>{{stellar,1}};
            if(vessel) order.Add(StationSupply.ShipItem,1);
            return plan.Build(order).All(step=>step.Recipe!=null);
        }

        internal void NoRoomOnBranch(int product,PlanetFactory f,Claim claim)
        {
            if (Scaling) branchSites[Tuple.Create(product,BranchNumber(claim))]=new SurfaceGround.SiteState(f);
            else NoRoomOnColony(product,f);
        }

        internal void NoRoomOnColony(int product,PlanetFactory f)
        {
            blocked[product]=new SurfaceGround.SiteState(f);
        }

        internal IAutomaticConstruction NextMill(PlanetData home,SurfaceOutlet[] known)
        {
            if(Current!=this || !HasMillRequest || worker.factory!=home.factory ||
                !AutoBuilder.CanStartSurfaceOrder(worker) || !CanCommission(home) ||
                !game.history.ItemUnlocked(2302) || !game.history.ItemUnlocked(2011)) return null;
            if(!StationSupply.HasOwnedHub(home)) return null;
            if(HasAssembly)
            {
                var order=NextAssembly(home,known);
                if(order!=null) return order;
            }
            foreach(int product in crowded.Keys.OrderBy(RemoteSmelter.Dedicated).ThenBy(i=>i))
            {
                if(Deferred(product) || StockedAtHome(home,product)) continue;
                var recipe=LDB.items.Select(product).maincraft;
                if(recipe==null || !game.history.RecipeUnlocked(recipe.ID)) continue;
                int ore=RemoteSmelter.Ore(product);
                bool dedicated=RemoteSmelter.Dedicated(product);
                var site=Site(RemoteSmelter.SiteKey(product));
                var world=dedicated ? (site.Planet>0 ? game.galaxy.PlanetById(site.Planet) : null) : Exporter(home,ore);
                if(dedicated && (world==null || !site.Matches(world.factory,true)))
                {
                    if(worker.mecha.thrusterLevel<2 || game.history.universeObserveLevel<2 || !CanSparePort(home)) continue;
                    return Schedule(product,()=>RemoteProject.Processing(null,product,known));
                }
                if(world==null || world==home || world.star!=home.star || !dedicated && !site.Matches(world.factory,true)) continue;
                SurfaceGround.SiteState previous;
                if(blocked.TryGetValue(product,out previous) && previous.Matches(world.factory)) continue;
                if(site.Mills.Count>0)
                {
                    if(!site.Processes(world.factory,product)) continue;
                    var attached=Enumerable.Range(1,home.factory.transport.stationCursor-1)
                        .Select(i=>home.factory.transport.stationPool[i]).FirstOrDefault(s=>Owns(home,s) &&
                        (FreightNetwork.HasOutlet(s,product) || StationFeed.HasActive(s,product)));
                    if(attached!=null)
                    {
                        if(crowded[product]>site.Mills.Count && FreightNetwork.StandingDemand(attached,product) &&
                           RemoteSmelter.CanExpand(world.factory,site,product))
                            return Schedule(product,()=>RemoteProject.Processing(world,product,known));
                    }
                    else if(StationSupply.CanStartRecurring(home.factory,product))
                        return Schedule(product,()=>StationSupply.Recurring(new MissingFactoryFeed(product,10000),known));
                    continue;
                }
                return Schedule(product,()=>RemoteProject.Processing(world,product,known));
            }
            return null;
        }

        // Once mining stops, only an unreserved, dispatchable final load can
        // supply the receiver. A stranded remainder must not block prospecting.
        private bool Dispatchable(PlanetData home,int item,int count)
        {
            if(count<=0) return false;
            var network=game.galacticTransport;
            foreach(int gid in hubs.Keys)
            {
                if(gid<=0 || gid>=network.stationCursor) continue;
                var receiver=network.stationPool[gid];
                if(!Owns(home,receiver) || receiver.storage==null ||
                    receiver.workShipCount+receiver.idleShipCount==0) continue;
                int minimum=LogisticsSimulation.LoadMinimum(game.history.logisticShipCarries,receiver.deliveryShips);
                if(count>=minimum && receiver.storage.Any(s=>s.itemId==item &&
                    s.remoteLogic==ELogisticStorage.Demand && s.max>=minimum)) return true;
            }
            return false;
        }

        // Only the output slot of a registered mill may serve a courier.
        // An identical shipment at another station belongs to its own network.
        internal StationComponent FinishedStock(PlanetData home,int item,out int slot,StationComponent exact=null)
        {
            int primary=RemoteAssembly.Primary(item);
            slot=primary>0 ? RemoteAssembly.Output : 1;
            if (Current!=this || worker.factory!=home.factory || primary==0 && RemoteSmelter.Ore(item)==0) return null;
            StationComponent best=null;
            foreach (var hub in Exporters(home,item))
            {
                if (exact!=null && exact!=hub || slot>=hub.storage.Length || hub.storage.Count(s=>s.itemId==item)!=1) continue;
                var cargo=hub.storage[slot];
                if (cargo.itemId!=item || cargo.remoteLogic!=ELogisticStorage.Supply ||
                    cargo.localLogic!=ELogisticStorage.None || cargo.keepMode!=0) continue;
                if (best==null || RemoteOreStation.Unreserved(cargo)>RemoteOreStation.Unreserved(best.storage[slot])) best=hub;
            }
            return best;
        }

        internal IEnumerable<StationComponent> Exporters(PlanetData home,int item,bool liveOnly=false)
        {
            bool assembly=RemoteAssembly.Primary(item)>0;
            int ore=RemoteSmelter.Ore(assembly ? RemoteAssembly.Primary(item) : item);
            foreach (var site in SitesFor(item))
            {
                if (site.Station<=0) continue;
                var p=game.galaxy.PlanetById(site.Planet);
                if (p==null || p==home || p.star!=home.star || !site.Matches(p.factory,true)) continue;
                var port=RemoteOreStation.Lookup(p.factory,site.Station);
                if (port==null || FindStation(item,port)!=site) continue;
                if (assembly ? site.Assembly==null || AssemblyAt(port)!=site.Assembly :
                    ore>0 && !site.Processes(p.factory,item)) continue;
                int index=assembly ? RemoteAssembly.Output : ore>0 ? 1 : 0;
                if (port.storage.Length<=index) continue;
                var slot=port.storage[index];
                if (slot.itemId!=item || slot.remoteLogic!=ELogisticStorage.Supply ||
                    (ore>0 || !CompanionOre.Supported(item)) && (slot.localLogic!=ELogisticStorage.None || slot.keepMode!=0)) continue;
                if (site.Matches(p.factory,false) &&
                    (CompanionOre.Supported(item) ? Supplying(p.factory,site,item) && Digging(p.factory,site,item) :
                    RemoteOreStation.Connected(p.factory,ore>0?ore:item,site.Miner,site.Station)) &&
                    (ore==0 || RemoteSmelter.Connected(p.factory,site,port,item)) ||
                    !liveOnly && Dispatchable(home,item,slot.remoteSupplyCount)) yield return port;
            }
        }

        // Read-only supply test. Extra station slots and unrelated belts confer
        // no construction rights. A surviving paid inlet can still supply ore.
        internal bool OwnedExport(PlanetFactory f,int id)
        {
            return AllClaims.Any(c=>c.Planet==f.planet.id && c.Station==id && c.Port(f,c.Gid)!=null);
        }
        internal static IEnumerable<int> PaidMiners(PlanetFactory f,Claim c,StationComponent s,int ore)
        {
            if(s.storage[0].itemId!=ore || s.storage[0].remoteLogic!=ELogisticStorage.Supply ||
                s.storage[0].max<=0 || f.cargoTraffic==null) yield break;
            var m=f.factorySystem.minerPool[f.entityPool[c.Miner].minerId];
            if(FeedsPort(f,m,s)) yield return c.Miner;
            foreach(var shaft in c.Shafts)
            {
                int id=shaft.PaidMiner(s,ore);
                if(id>0) yield return id;
            }
            foreach(var lane in c.Lanes)
            {
                int id=lane.PaidMiner(s,ore);
                if(id>0) yield return id;
            }
        }
        internal static bool Supplying(PlanetFactory f,Claim c,int ore)
        {
            var s=c.Port(f,c.Gid);
            return s!=null && c.Matches(f,false) && PaidMiners(f,c,s,ore).Any();
        }

        // Used up veins leave the list of their miner.
        private static bool Digging(PlanetFactory f,Claim c,int ore)
        {
            return PaidMiners(f,c,c.Port(f,c.Gid),ore)
                .Any(id=>f.factorySystem.minerPool[f.entityPool[id].minerId].veinCount>0);
        }

        // Observation only. Never expose another player's tower through the
        // owned Exporters enumeration used for construction and manual pickup.
        internal IEnumerable<StationComponent> OtherSources(PlanetData home,int ore)
        {
            if(ore!=1003 && ore!=1004) yield break;
            var net=game.galacticTransport;
            if(net==null || net.stationPool==null) yield break;
            for(int i=1;i<net.stationCursor;i++)
            {
                var s=net.stationPool[i];
                if(s==null || s.gid!=i || !s.isStellar || s.isCollector || s.planetId==home.id ||
                    s.planetId/100!=home.id/100 || s.storage==null ||
                    !s.storage.Any(x=>x.itemId==ore && x.remoteLogic==ELogisticStorage.Supply && x.max>0)) continue;
                var p=game.galaxy.PlanetById(s.planetId);
                if(p==null || p.star!=home.star || p.factory==null || p.factory.transport==null ||
                    s.id<=0 || s.id>=p.factory.transport.stationCursor || p.factory.transport.stationPool[s.id]!=s ||
                    s.entityId<=0 || s.entityId>=p.factory.entityCursor || p.factory.entityPool[s.entityId].id!=s.entityId ||
                    p.factory.entityPool[s.entityId].stationId!=s.id || FindStation(ore,s)!=null) continue;
                if(PlayerStock.Allowed(p.factory,s.entityId,ore)) yield return s;
            }
        }

        // Follow actual belt outputs, including mergers and faster belt grades.
        // Splitters and drone-fed towers use the stock sample.
        internal static bool FeedsPort(PlanetFactory f,MinerComponent m,StationComponent s)
        {
            var t=f.cargoTraffic;
            if(t==null || s.slots==null || m.insertTarget<=0 || m.insertTarget>=f.entityCursor) return false;
            int belt=f.entityPool[m.insertTarget].beltId;
            for(int n=0;n<t.beltCursor && belt>0 && belt<t.beltCursor;n++)
            {
                var tile=t.beltPool[belt];
                if(tile.id!=belt || tile.entityId<=0 || tile.entityId>=f.entityCursor ||
                    f.entityPool[tile.entityId].beltId!=belt || n==0 && tile.entityId!=m.insertTarget) return false;
                if(tile.outputId==0) return s.slots.Any(x=>x.beltId==belt && x.dir==IODir.Input);
                if(tile.outputId<0 || tile.outputId>=t.beltCursor ||
                    !ConstructionRecovery.BeltConnected(t,belt,tile.outputId)) return false;
                belt=tile.outputId;
            }
            return false;
        }

        private sealed class Shipments
        {
            internal StationComponent Port;
            internal long Last=-1,Total;
            internal int Stock;
            internal readonly Queue<Tuple<long,int>> Drops=new Queue<Tuple<long,int>>();
        }
        private readonly Dictionary<Tuple<int,int>,Shipments> shipping=new Dictionary<Tuple<int,int>,Shipments>();
        internal double SamplePort(StationComponent s,int ore)
        {
            var key=Tuple.Create(s.gid,ore);
            long now=GameMain.gameTick;
            Shipments log;
            if(!shipping.TryGetValue(key,out log) || log.Port!=s || now<log.Last)
                shipping[key]=log=new Shipments {Port=s};
            if(log.Last!=now)
            {
                int held=s.storage.Where(x=>x.itemId==ore && x.remoteLogic==ELogisticStorage.Supply).Sum(x=>x.count);
                if(log.Last>=0 && now-log.Last<=36000 && log.Stock>held)
                {
                    log.Drops.Enqueue(Tuple.Create(now,log.Stock-held));
                    log.Total+=log.Stock-held;
                }
                while(log.Drops.Count>0 && now-log.Drops.Peek().Item1>=36000) log.Total-=log.Drops.Dequeue().Item2;
                log.Stock=held; log.Last=now;
            }
            return log.Total/10d;
        }

        internal double OtherRate(PlanetData home,int ore)
        {
            return OtherSources(home,ore).Sum(s=>PortRate(s,ore));
        }

        private double PortRate(StationComponent s,int ore)
        {
            var world=game.galaxy.PlanetById(s.planetId);
            if(world==null || world.factory==null) return 0;
            var f=world.factory;
            var sys=f.factorySystem;
            double rate=0;
            for(int i=1;sys!=null && i<sys.minerCursor;i++)
            {
                var m=sys.minerPool[i];
                if(m.id!=i || m.type!=EMinerType.Vein || m.veinCount<=0 || m.veins==null ||
                    !FeedsPort(f,m,s)) continue;
                int contacts=0;
                for(int j=0;j<m.veinCount && j<m.veins.Length;j++)
                {
                    int v=m.veins[j];
                    if(v>0 && v<f.veinCursor && f.veinPool[v].id==v && f.veinPool[v].amount>0 &&
                        f.veinPool[v].productId==ore) contacts++;
                }
                rate+=contacts*game.history.miningSpeedScale*(m.period>0 ? 3600d*m.speed/m.period : 30d);
            }
            double shipped=SamplePort(s,ore);
            if(GameMain.gameTick%36000==0) Debug.Log("Remote shared ore="+ore+" gid="+s.gid+" minerPM="+rate+" shippedPM="+shipped);
            double gross=rate>0 ? rate : shipped;
            return FactoryStock.Generation(f,s.entityId)>0 ? gross : gross*2/3;
        }

        internal PlanetData Exporter(PlanetData home,int item)
        {
            var hub=Exporters(home,item).FirstOrDefault() ?? SharedSource(home,item);
            return hub==null ? null : game.galaxy.PlanetById(hub.planetId);
        }

        // Somebody else's tower supplies us while its mine runs, or while it
        // holds a load that a ship would fetch. A smaller rest never leaves.
        internal StationComponent SharedSource(PlanetData home,int item)
        {
            return OtherSources(home,item).FirstOrDefault(s=>s.storage.Any(x=>x.itemId==item &&
                x.remoteLogic==ELogisticStorage.Supply && Dispatchable(home,item,x.remoteSupplyCount)) || PortRate(s,item)>0);
        }

        // The logistics technologies do not require all the technologies
        // that manufacture their components. Keep the courier available
        // until the worker can pay for a complete, usable route.
        internal static bool CanCommission(PlanetData home)
        {
            var history=GameMain.history;
            if (Current==null || !history.ItemUnlocked(StationSupply.StationItem) ||
                !history.ItemUnlocked(StationSupply.ShipItem) || !history.ItemUnlocked(2001)) return false;
            var actor=AutomationActor.Current;
            bool docked=StationSupply.HasOwnedHub(home);
            if(!docked && Current.Scaling && Current.Campaign.Controller!=null &&
                Current.Campaign.Controller.BenchPending) return false;
            if (actor.package.GetItemCount(StationSupply.StationItem)>=(docked || Current.Scaling && Current.HasDock(home) ? 1 : 2) &&
                (docked || actor.package.GetItemCount(StationSupply.ShipItem)>0)) return true;
            return history.ItemUnlocked(1303) && history.ItemUnlocked(1206) && history.ItemUnlocked(1107);
        }

        // Promote the initial courier mines to standing ship routes at the
        // first free research boundary. Prioritize the larger remaining bill
        // and commission only one route at a time so the second can use it.
        internal IAutomaticConstruction NextRoute(PlanetData home,Dictionary<int,long> demand,SurfaceOutlet[] known)
        {
            if (Current!=this || worker.factory!=home.factory || !AutoBuilder.CanStartSurfaceOrder(worker) ||
                !CanCommission(home) || worker.mecha.thrusterLevel<2 ||
                game.history.universeObserveLevel<2 || demand==null) return null;
            if(NoReceiverSpace(home) && !StationSupply.HasOwnedHub(home)) return null;
            var warp=NextWarp(home,demand);
            if(warp!=null) return warp;
            var exchange=NextEnergy(home,known);
            if(exchange!=null) return exchange;
            var mill=NextMill(home,known);
            if(mill!=null) return mill;
            int toBelt=0;
            foreach(var need in demand.Where(p=>p.Value>0 && CompanionOre.Supported(p.Key))
                .OrderByDescending(p=>p.Value).ThenBy(p=>p.Key))
            {
                int ore=need.Key;
                if(Deferred(ore) || PlayerStock.StartOre(home.factory,ore)) continue;
                var source=Exporter(home,ore);
                if (source!=null)
                {
                    var stations=home.factory.transport;
                    bool ready=false;
                    for(int i=1;i<stations.stationCursor;i++)
                    {
                        var hub=stations.stationPool[i];
                        if (Owns(home,hub) && hub.idleShipCount+hub.workShipCount>0 &&
                            hub.storage.Any(slot=>slot.itemId==ore && slot.remoteLogic==ELogisticStorage.Demand && slot.max>0))
                        {
                            ready=true;
                            // A direct belt must not claim the only available
                            // ore before the second export station is paid for.
                            if (toBelt==0 && need.Value>game.history.logisticShipCarries &&
                                !FreightNetwork.HasOutlet(hub,ore) && !StationFeed.HasActive(hub,ore) &&
                                StationSupply.CanStartRecurring(home.factory,ore)) toBelt=ore;
                            break;
                        }
                    }
                    if (ready) continue;
                }
                else if (!OreExpedition.CanImport(home.factory,ore)) continue;
                int load=(int)Math.Min(ResearchSupply.DeliveryBatch,need.Value);
                if (RemoteProcurement.CargoRoom(worker,ore)<load) continue;
                return Schedule(ore,()=>RemoteProcurement.Start(ore,load,known,need.Value));
            }
            if (toBelt>0)
                return Schedule(toBelt,()=>StationSupply.Recurring(new MissingFactoryFeed(toBelt,demand[toBelt]),known));
            return NextGas(home,demand,known);
        }

        private void WriteCore(BinaryWriter writer,int version)
        {
            var owned=sites.Where(e=>e.Value.Miner>0).OrderBy(e=>e.Key).ToArray();
            writer.Write((byte)owned.Length);
            foreach (var entry in owned)
            {
                var site=entry.Value;
                WriteClaim(writer,entry.Key,site);
            }
            int silicon,titanium;
            crowded.TryGetValue(1105,out silicon); crowded.TryGetValue(1106,out titanium);
            writer.Write((byte)(silicon|(titanium<<4)));
            writer.Write(hubs.Count);
            foreach(var entry in hubs.OrderBy(e=>e.Key))
            {
                var site=entry.Value;
                writer.Write(entry.Key); writer.Write(site.Planet); writer.Write(site.Station);
                writer.Write(site.PortAt.x); writer.Write(site.PortAt.y); writer.Write(site.PortAt.z);
            }
            var factoryOrders=crowded.Where(e=>RemoteSmelter.Dedicated(e.Key)).OrderBy(e=>e.Key).ToArray();
            writer.Write((byte)factoryOrders.Length);
            foreach(var order in factoryOrders) { writer.Write(order.Key); writer.Write((byte)order.Value); }
            if (version>=9) WriteAssemblies(writer);
            if (version>=10) WriteBranches(writer);
            if (version>=12) LocalRoutes.Write(writer);
        }

        private static void ClaimAsset(HashSet<long> used,int planet,int entity)
        {
            if(!used.Add(((long)planet<<32)|(uint)entity))
                throw new InvalidDataException("같은 행성의 한 설비가 여러 개척 공장에 중복 등록되었습니다.");
        }

        internal void Read(BinaryReader reader,int version)
        {
            var used=new HashSet<long>();
            int count=reader.ReadByte();
            if (count>(version>=8 ? 8 : 2)) throw new InvalidDataException("원격 광산 수가 올바르지 않습니다.");
            for (int i=0;i<count;i++)
            {
                int item=reader.ReadInt32();
                var site=ReadClaim(reader,version,used,item,false);
                sites.Add(item,site);
            }
            if (version<5) return;
            if(version>=6)
            {
                byte flags=reader.ReadByte();
                if(version==6 && flags>3)throw new InvalidDataException("원격 공장 요청이 올바르지 않습니다.");
                int silicon=flags&(version==6?1:15),titanium=flags>>(version==6?1:4);
                if(silicon!=0) crowded[1105]=silicon;
                if(titanium!=0) crowded[1106]=titanium;
            }
            count=reader.ReadInt32();
            if (count<0 || count>(reader.BaseStream.Length-reader.BaseStream.Position)/24)
                throw new InvalidDataException("저장된 수입 기지 목록이 올바르지 않습니다.");
            for (int i=0;i<count;i++)
            {
                int gid=reader.ReadInt32();
                var site=new Claim { Planet=reader.ReadInt32(), Station=reader.ReadInt32(),
                    PortAt=new Vector3(reader.ReadSingle(),reader.ReadSingle(),reader.ReadSingle()) };
                if (gid<=0 || hubs.ContainsKey(gid) || site.Planet<=0 || site.Station<=0 ||
                    !(site.PortAt.sqrMagnitude>1) || float.IsInfinity(site.PortAt.sqrMagnitude))
                    throw new InvalidDataException("수입 기지의 건물 정보가 올바르지 않습니다.");
                ClaimAsset(used,site.Planet,site.Station);
                hubs.Add(gid,site);
            }
            if(version<8) return;
            count=reader.ReadByte();
            if(count>6) throw new InvalidDataException("개척 공장 주문 수를 확인하세요.");
            for(int i=0;i<count;i++)
            {
                int product=reader.ReadInt32(), target=reader.ReadByte();
                if(!RemoteSmelter.Dedicated(product) || crowded.ContainsKey(product) || target<1 || target>15)
                    throw new InvalidDataException("개척 공장의 제련품과 증설 수량을 확인하세요.");
                crowded.Add(product,target);
            }
            if (version>=9) ReadAssemblies(reader,used,version>=10);
            if (version>=10) ReadBranches(reader,used,version>=11);
            if (version>=12) LocalRoutes.Read(reader);
        }
        
        private static void WriteClaim(BinaryWriter writer,int key,Claim site)
        {
            writer.Write(key); writer.Write(site.Planet);
            writer.Write(site.Miner); writer.Write(site.MineAt.x); writer.Write(site.MineAt.y); writer.Write(site.MineAt.z);
            writer.Write(site.Station); writer.Write(site.PortAt.x); writer.Write(site.PortAt.y); writer.Write(site.PortAt.z);
            writer.Write((byte)site.Mills.Count);
            foreach(var line in site.Mills)
            {
                writer.Write(line.Entity); writer.Write(line.Inlet); writer.Write(line.SourcePort);
                writer.Write(line.Position.x); writer.Write(line.Position.y); writer.Write(line.Position.z);
            }
        }

        private Claim ReadClaim(BinaryReader reader,int version,HashSet<long> used,int item,bool branch)
        {
            var site=new Claim { Planet=reader.ReadInt32(), Miner=reader.ReadInt32(),
                MineAt=new Vector3(reader.ReadSingle(),reader.ReadSingle(),reader.ReadSingle()),
                Station=reader.ReadInt32(), PortAt=new Vector3(reader.ReadSingle(),reader.ReadSingle(),reader.ReadSingle()) };
            bool extra=version>=8 && RemoteSmelter.Dedicated(item);
            if ((!extra && item!=1003 && item!=1004) || (!branch && sites.ContainsKey(item)) || site.Planet<=0 || site.Miner<=0 ||
                site.Station<0 || !(site.MineAt.sqrMagnitude>1) || float.IsInfinity(site.MineAt.sqrMagnitude) ||
                branch && (float.IsNaN(site.PortAt.sqrMagnitude) || float.IsInfinity(site.PortAt.sqrMagnitude)) ||
                site.Station>0 && (!(site.PortAt.sqrMagnitude>1) || float.IsInfinity(site.PortAt.sqrMagnitude)))
                throw new InvalidDataException("원격 기지의 건물 정보가 올바르지 않습니다.");
            ClaimAsset(used,site.Planet,site.Miner);
            if(site.Station>0) ClaimAsset(used,site.Planet,site.Station);
            if(version>=6)
            {
                int lines=version==6 ? 1 : reader.ReadByte();
                if(lines>15) throw new InvalidDataException("원격 제련소 수를 확인하세요.");
                for(int j=0;j<lines;j++)
                {
                    var line=new Mill{Entity=reader.ReadInt32(),Inlet=reader.ReadInt32(),SourcePort=version==6 ? -2 : reader.ReadInt32(),
                        Position=new Vector3(reader.ReadSingle(),reader.ReadSingle(),reader.ReadSingle())};
                    if(version==6 && line.Entity==0 && line.Inlet==-1) continue;
                    if(line.Entity<=0 || site.Station<=0 || line.Entity==site.Miner || line.Entity==site.Station ||
                       line.Inlet<0 || line.Inlet>=16 ||
                       line.SourcePort< -2 || line.SourcePort>=16 || line.SourcePort==line.Inlet ||
                       !(line.Position.sqrMagnitude>1) || float.IsInfinity(line.Position.sqrMagnitude) ||
                       site.Mills.Any(other=>other.Inlet==line.Inlet || other.Entity==line.Entity ||
                           other.SourcePort==line.Inlet || other.Inlet==line.SourcePort))
                        throw new InvalidDataException("원격 제련소 정보가 올바르지 않습니다.");
                    ClaimAsset(used,site.Planet,line.Entity);
                    site.Mills.Add(line);
                }
            }
            return site;
        }

        internal static RemoteIndustry Current
        {
            get
            {
                return AutomationActor.IsCompanion && active != null && active.game == GameMain.data &&
                    active.worker == AutomationActor.Current ? active : null;
            }
        }

        internal void Bind(GameData world, Player body)
        {
            if (body == null || world == null || world.mainPlayer == body || world != GameMain.data)
                throw new InvalidOperationException("동료의 작업 행성을 확인할 수 없습니다.");
            game = world;
            claimWorld=new WeakReference(world);
            worker = body;
            active = this;
            if(LocalRoutes.PendingRecord!=null) Balance.Load(LocalRoutes.PendingRecord);
            Balance.Bind(body.planetData);
            if (pausedLines.Count!=0) RebindPauses(body.factory);
            // A legacy primary has no GID. Resolve its old one-spur marker only
            // on an unambiguous live bind, never as a side effect of a quote.
            foreach (var c in AllClaims.Where(c=>c.Station>0 && c.Mills.Any(m=>m.SourcePort==-2)))
            {
                var p=world.galaxy.PlanetById(c.Planet);
                if (p==null || !c.Matches(p.factory,true)) continue;
                var hub=RemoteOreStation.Lookup(p.factory,c.Station);
                if (hub==null || hub.slots.Count(s=>s.beltId>0 && s.dir==IODir.Output && s.storageIdx==1)!=1) continue;
                int slot=Array.FindIndex(hub.slots,s=>s.beltId>0 && s.dir==IODir.Output && s.storageIdx==1);
                if (c.Mills.All(m=>m.Inlet!=slot)) foreach (var m in c.Mills.Where(m=>m.SourcePort==-2)) m.SourcePort=slot;
            }
            ReactorFuel.HasRocketOrder=()=>Current!=null;
            ReactorFuel.ProductionClaim=(who,id)=>{
                var buyer=LocalRoutes.Blocks==null ? null : LocalRoutes.Blocks.Buyer;
                int due=Math.Max(MatrixBuffers.FuelReserve(who,id),buyer==null ? 0 : buyer.CraftFuel(id));
                return id==1802 && who==worker && LocalRoutes.Blocks!=null ? Math.Max(due,LocalRoutes.Blocks.TripRods) : due;
            };
        }

        internal void Detach()
        {
            Balance.Detach();
            AutoBuilder.UnbindMotorWait(worker,this);
            if (active == this) { active = null; ReactorFuel.HasRocketOrder=null; ReactorFuel.ProductionClaim=null; }
            request = null;
            Campaign = null;
            parkedKit=null;
            kitFloor.Clear();
            offers.Clear(); receipts.Clear(); demandRates.Clear(); deadlines.Clear(); launchGrowth.Clear();
            branchRetry.Clear(); branchSites.Clear(); scheduledBranch=null;
            worker = null;
            game = null;
        }

        // Only LateUpdate can create an unloaded factory or submit remote
        // prebuilds. No player, camera, or local-planet swap is needed.
        internal void Post(RemoteProject project)
        {
            if (request!=null && request!=project) throw new InvalidOperationException("동시에 두 원격 작업을 진행할 수 없습니다.");
            request=project;
        }
        internal void Cancel(RemoteProject project) { ReleaseKit(project); if (request==project) request=null; }
        internal static void Process(Player body)
        {
            var owner=active;
            if(owner!=null && owner.worker==body && !GameMain.isPaused) owner.Balance.Poll(owner.game);
            if (owner==null || owner.request==null || body==null || body!=owner.worker || !body.isAlive ||
                owner.game!=GameMain.data || owner.game.mainPlayer==body || GameMain.isPaused) return;
            var project=owner.request;
            owner.request=null;
            using(new AutomationActor(body)) project.Apply();
        }

        // The first row still needs a paid, writable anchor. Never substitute
        // the player's supplier for that anchor, even on a fully shared start.
        private sealed class SharedHub : IAutomaticConstruction
        {
            private readonly RemoteIndustry owner;
            private readonly PlanetFactory f;
            private readonly SurfaceOutlet[] known;
            private IEnumerator<int> survey;
            private StationPlacement site;
            private AutoBuilder job;
            public string Status { get; private set; }
            public bool Complete { get; private set; }

            internal SharedHub(RemoteIndustry industry,PlanetData home,SurfaceOutlet[] sources)
            {
                owner=industry; f=home.factory; known=sources;
                Status="공동 생산용 물류 기지 부지 확인 중";
                survey=StationPlacement.Survey(owner.worker,LDB.items.Select(2104),p=>site=p,true,null,0,
                    PlanetaryFreight.BlockWorks.HubRoom(home,owner.worker.mecha.buildArea-2)).GetEnumerator();
            }
            public void Tick()
            {
                if(Complete || GameMain.isPaused) return;
                if(owner!=Current || owner.worker!=AutomationActor.Current || owner.worker.factory!=f)
                    throw new ProductionSiteUnavailable("물류 기지 부지를 다시 확인합니다.");
                if(job==null)
                {
                    long allowed=SearchBudget.Ticks(2),start=System.Diagnostics.Stopwatch.GetTimestamp();
                    if(allowed<=0) return;
                    for(int i=0;survey.MoveNext();i++)
                        if(i>=95 || System.Diagnostics.Stopwatch.GetTimestamp()-start>=allowed) return;
                    if(site==null) throw new ProductionSiteUnavailable("물류 기지를 놓을 공간이 필요합니다.");
                    job=new AutoBuilder(site.Parts,site.Stand,"공동 생산용 물류 기지",known,site.MinimumPower)
                        { Phase=owner.Campaign,CommissioningPower=true };
                }
                job.Tick(); Status=job.Status;
                if(!job.Complete) return;
                int entity=job.GetFacility(2104);
                var h=entity<=0 || entity>=f.entityCursor || f.transport==null ? null :
                    f.transport.GetStationComponent(f.entityPool[entity].stationId);
                if(h==null || h.entityId!=entity || FactoryStock.Generation(f,entity)<=0)
                    throw new ProductionSiteUnavailable("물류 기지를 다시 확인합니다.");
                owner.RegisterHub(f,h);
                ImportStationPower.Commission(f,h);
                Complete=true;
            }
            public void Dispose()
            {
                if(job!=null) job.Dispose();
                if(survey!=null) survey.Dispose();
            }
        }

        private enum ActionKind { Ore, Receiver, Mill, Branch, Collector, Fleet, Warp, Exchange, Shared }
        private sealed class Intent
        {
            internal ActionKind Kind;
            internal int Item, Rank, Fleet, Except, Branch, Quantity;
            internal bool Local;
            internal long Units;
            internal double Rate;
            internal PlanetData World;
            internal StationComponent Dock, Source;
            internal Claim Site;
            internal RemoteGas Gas;
            internal RouteQuote Quote;
        }

        private readonly Dictionary<RouteQuote,Intent> offers=new Dictionary<RouteQuote,Intent>();
        private readonly Dictionary<int,double> demandRates=new Dictionary<int,double>();
        private readonly Dictionary<int,long> deadlines=new Dictionary<int,long>();
        private readonly Dictionary<Tuple<int,int>,Retry> branchRetry=new Dictionary<Tuple<int,int>,Retry>();
        private readonly Dictionary<Tuple<int,int>,SurfaceGround.SiteState> branchSites=
            new Dictionary<Tuple<int,int>,SurfaceGround.SiteState>();
        private Tuple<int,int> scheduledBranch;
        internal double Rate(int item) { double rate; return demandRates.TryGetValue(item,out rate)?rate:0; }
        internal long Deadline(int item) { long due; return deadlines.TryGetValue(item,out due)?due:long.MaxValue; }
        internal bool ManagedItem(int item)
        {
            return CompanionOre.Supported(item) || RemoteSmelter.Ore(item)>0 || RemoteAssembly.Primary(item)>0 ||
                item==1120 || item==1121 || item==1011;
        }
        internal void UpdateRates(Dictionary<int,long> raw,Dictionary<int,long> production,double minutes)
        {
            demandRates.Clear(); deadlines.Clear();
            if (!Scaling || !(minutes>0) || double.IsInfinity(minutes)) return;
            foreach (var p in raw.Concat(production).Where(p=>p.Value>0 && ManagedItem(p.Key)))
            {
                demandRates[p.Key]=Math.Max(Rate(p.Key),p.Value/minutes);
                deadlines[p.Key]=GameMain.gameTick+(long)Math.Ceiling(3600*minutes);
            }
        }

        // The campaign forecast is a net lifetime bill. Independently quote the next
        // ten minutes from unlocked roots, then cap each peak by that lifetime bill.
        // FreightNetwork prices the shared source, charge, ports and 80% fleet limits.
        internal void PriceOverlap(PlanetData home,Dictionary<int,long> raw,Dictionary<int,long> products,
            SurfaceOutlet[] known,double science)
        {
            if (!Scaling || Launch==null || !Launch.Stretch || !game.history.TechUnlocked(1605) ||
                !StationSupply.HasOwnedHub(home)) return;
            var f=home.factory;
            var net=game.galacticTransport;
            var receivers=hubs.Keys.Where(i=>i>0 && i<net.stationCursor).Select(i=>net.stationPool[i])
                .Where(h=>Owns(home,h) && h.storage!=null && h.workShipCount+h.idleShipCount>0 &&
                    h.storage.Any(s=>s.remoteLogic==ELogisticStorage.Demand && s.max>0)).ToArray();
            if (receivers.Length==0) return;
            var freight=FactoryStock.Freight(f);
            var streams=known.Where(o=>o.SelfFed && !o.Finite && FactoryStock.Available(f,o))
                .GroupBy(o=>o.EntityId).Select(g=>g.First()).ToArray();
            var balance=new Dictionary<int,long>();
            var peak=new Dictionary<int,long>();
            var remainingLots=new Dictionary<int,long>();
            var path=new HashSet<int>();
            var collector=LDB.recipes.Select(111);
            bool gasReady=game.history.TechUnlocked(1606) && game.history.ItemUnlocked(ItemProto.stationCollectorId) &&
                (worker.package.GetItemCount(ItemProto.stationCollectorId)>0 ||
                collector!=null && game.history.RecipeUnlocked(111) && (RemoteGas.CanSubmit(worker,collector) ||
                    BatteryCharge.CanMake(2207)));
            Action<int,long> quote=null;
            quote=(id,count)=>{
                if (count<=0 || !path.Add(id)) return;
                try
                {
                    long held;
                    if (!balance.TryGetValue(id,out held))
                    {
                        held=worker.package.GetItemCount(id)+MallStock.OwnedReserves(f,id)
                            .Sum(b=>(long)MallStock.LivePickupCount(f,b));
                        foreach(var h in receivers)
                            foreach(var slot in h.storage)
                                if(slot.itemId==id && slot.remoteLogic==ELogisticStorage.Demand)
                                    held+=RemoteOreStation.Unreserved(slot)+Math.Max(0,slot.remoteOrder);
                        // GasOffers deducts local gas production itself. Imported belts are
                        // already priced in the freight graph and are never local capacity.
                        if (id!=1120 && id!=1121)
                            held+=(long)Math.Floor(10*FactoryExpansion.Available(id,streams.Where(o=>
                                o.ItemId==id && freight.ReceiverForBelt(o.EntityId,id)==null).ToArray(),f));
                    }
                    balance[id]=Math.Max(0,held-count);
                    count-=held;
                    if (count<=0) return;
                    // Forecast production is net of existing stock. Cap the priced
                    // lot after paying from inventory, including sails inside rockets.
                    if (id>=6001 && id<=6005 || id==1503 || id==1501)
                    {
                        long left;
                        if (!remainingLots.TryGetValue(id,out left) && !products.TryGetValue(id,out left)) return;
                        count=Math.Min(count,left);
                        if (count<=0) return;
                        remainingLots[id]=left-count;
                    }
                    bool gas=id==1120 || id==1121;
                    if (id==1003 || id==1004 || gas && (gasReady || freight.Supplier(id)!=null) &&
                        home.star.planets.Any(w=>w.type==EPlanetType.Gas && w.gasItems!=null && w.gasItems.Contains(id)))
                    {
                        long previous;
                        peak.TryGetValue(id,out previous);
                        peak[id]=previous+count;
                        return;
                    }
                    if (id==1120 || id==1011) return;
                    var proto=LDB.items.Select(id);
                    var r=proto==null ? null : proto.maincraft;
                    int k=r==null || !LayoutPlanner.HasMaterialStreams(r) || !game.history.RecipeUnlocked(r.ID)
                        ? -1 : Array.IndexOf(r.Results,id);
                    if (k<0) return;
                    for(int j=0;j<r.Items.Length;j++)
                        quote(r.Items[j],ProductionSimulation.CoProductForOutput(count,r.ResultCounts[k],r.ItemCounts[j]));
                }
                finally { path.Remove(id); }
            };
            foreach(int id in new[]{6001,6002,6003,6004,6005,1503,1501})
            {
                long remaining;
                if (!products.TryGetValue(id,out remaining) || remaining<=0 || !game.history.ItemUnlocked(id)) continue;
                double rate=id==1503 ? Launch.Rate(2312) : id==1501 ? Launch.Rate(2311) : science;
                quote(id,(long)Math.Ceiling(10*rate));
            }
            foreach(var p in peak)
            {
                long rest;
                if (!raw.TryGetValue(p.Key,out rest) && !products.TryGetValue(p.Key,out rest) || rest<=0) continue;
                if (!raw.ContainsKey(p.Key) && (p.Key==1003 || p.Key==1004) && !OreExpedition.CanImport(f,p.Key)) continue;
                raw[p.Key]=rest;
                double target=Math.Min(rest,p.Value)/10d;
                if (target<=Rate(p.Key)) continue;
                demandRates[p.Key]=target;
                deadlines[p.Key]=GameMain.gameTick+36000;
            }
            FactoryStock.Changed(f);
        }

        internal IEnumerable<StationComponent> Standing(PlanetData home,int item)
        {
            var net=game.galacticTransport;
            return hubs.Keys.Where(id=>id>0 && id<net.stationCursor).OrderBy(id=>id).Select(id=>net.stationPool[id])
                .Where(h=>Owns(home,h) && h.storage!=null && FreightNetwork.StandingDemand(h,item) &&
                    !StationFeed.HasActive(h,item));
        }
        private sealed class Receipt
        {
            internal int Belt, Held, Loaded, Unloaded, Used, PreviousLoads;
            internal long Tick;
            internal StationComponent Hub;
        }
        private readonly Dictionary<long,Receipt> receipts=new Dictionary<long,Receipt>();

        // Observe the same owned output between planning passes. A loaded ship
        // counts once per load, irrespective of how long it remains in transit.
        internal void ObserveRoutes(PlanetData home)
        {
            if (receipts.Count==0 || home==null || home.factory==null) return;
            var net=game.galacticTransport;
            foreach (int id in hubs.Keys)
            {
                if (id<=0 || id>=net.stationCursor) continue;
                var hub=net.stationPool[id];
                if (!Owns(home,hub) || hub.storage==null) continue;
                for (int i=0;i<hub.storage.Length;i++)
                {
                    var slot=hub.storage[i];
                    if (slot.itemId>0 && slot.remoteLogic==ELogisticStorage.Demand &&
                        receipts.ContainsKey(RouteKey(id,slot.itemId))) Serving(hub,slot.itemId);
                }
            }
        }
        private static long RouteKey(int gid,int item) { return ((long)gid<<32) | (uint)item; }
        // Stock at the target suppresses dispatch, not the belt. A funded,
        // powered owned demand with cargo can start feeding before trip two.
        internal static bool StockedOre(StationComponent hub,int slot,int item,double power)
        {
            if ((item!=1003 && item!=1004) || hub==null || !hub.isStellar || hub.isCollector ||
                slot<0 || hub.storage==null || slot>=hub.storage.Length || !(power>0) ||
                hub.idleShipCount+hub.workShipCount<=0 || StationFeed.HasActive(hub,item)) return false;
            var s=hub.storage[slot];
            return s.itemId==item && s.remoteLogic==ELogisticStorage.Demand &&
                s.localLogic==ELogisticStorage.None && s.keepMode==0 && s.max>0 &&
                RemoteOreStation.Unreserved(s)>0;
        }

        private bool Serving(StationComponent hub,int item)
        {
            int slot=-1, head=0;
            for (int i=0;i<hub.storage.Length;i++)
                if (hub.storage[i].itemId==item && hub.storage[i].remoteLogic==ELogisticStorage.Demand) { slot=i; break; }
            if (slot<0 || hub.slots==null || hub.workShipDatas==null) return false;
            foreach (var port in hub.slots)
                if (port.storageIdx==slot+1 && port.dir==IODir.Output && port.beltId>0) { head=port.beltId; break; }
            int held=hub.storage[slot].count;
            long now=GameMain.gameTick;
            var key=RouteKey(hub.gid,item);
            if (head==0 || StationFeed.HasActive(hub,item)) { receipts.Remove(key); return false; }
            Receipt r;
            if (!receipts.TryGetValue(key,out r) || r.Hub!=hub || now<r.Tick || r.Belt!=head)
                receipts[key]=r=new Receipt { Hub=hub,Belt=head,Held=held,Tick=now };
            if (now>r.Tick)
            {
                if (held>r.Held) r.Unloaded++;
                if (held<r.Held) r.Used++;
                int loaded=0;
                for (int i=0;i<hub.workShipCount && i<hub.workShipDatas.Length;i++)
                    if (hub.workShipDatas[i].itemId==item && hub.workShipDatas[i].itemCount>0) loaded++;
                r.Loaded+=Math.Max(0,loaded-r.PreviousLoads);
                r.PreviousLoads=loaded; r.Held=held; r.Tick=now;
            }
            if ((item==1003 || item==1004) && held>0 && worker.factory!=null &&
                Owns(worker.factory.planet,hub) && StockedOre(hub,slot,item,
                    FactorySurvey.NetworkFraction(worker.factory.powerSystem,hub.pcId,hub.entityId,0))) return true;
            return r.Unloaded>=2 && r.Used>=2 && r.Loaded>=2;
        }

        private bool Waiting(int item)
        {
            Retry last;
            return deferred.TryGetValue(item,out last) && StillDeferred(last,Observe(item));
        }

        private IEnumerable<Intent> ProductionOffers(PlanetData home,FreightNetwork freight)
        {
            if (!StationSupply.HasOwnedHub(home) || !game.history.ItemUnlocked(2302) || !game.history.ItemUnlocked(2011)) yield break;
            var products=crowded.Keys.Concat(assemblyOrders).Concat(demandRates.Keys.Where(i=>
                RemoteSmelter.Ore(i)>0 && SitesFor(i).Any(c=>c.Mills.Count>0))).Distinct().OrderBy(i=>i);
            foreach (int item in products)
            {
                int primary=RemoteAssembly.Primary(item);
                bool assembly=primary!=0;
                var recipe=LDB.items.Select(item).maincraft;
                if (recipe==null || !game.history.RecipeUnlocked(recipe.ID) || assembly && !game.history.ItemUnlocked(2303)) continue;
                int product=assembly ? primary : item;
                var paths=Standing(home,item).ToArray();
                bool grow=paths.Any(h=>Serving(h,item)) && Rate(item)>freight.SourceRate(item)+.01 &&
                    freight.TransportRate(item)>freight.SourceRate(item)+.01;
                if (!grow && StockedAtHome(home,item)) continue;
                var sitesFor=SitesFor(product).ToArray();
                if (sitesFor.Length==0)
                {
                    if ((assembly || RemoteSmelter.Dedicated(product)) && !Waiting(item) && CanSparePort(home))
                        yield return new Intent { Kind=ActionKind.Mill,Item=product,Local=assembly,Rank=3 };
                    continue;
                }
                bool admitted=false;
                foreach (var site in sitesFor)
                {
                    int branch=BranchNumber(site);
                    Retry last;
                    int action=site.Mills.Count==0 ? product : item;
                    var key=Tuple.Create(action,branch);
                    var world=game.galaxy.PlanetById(site.Planet);
                    if (world==null || world==home || world.star!=home.star || !site.Matches(world.factory,false)) continue;
                    SurfaceGround.SiteState failed;
                    if (branchSites.TryGetValue(key,out failed) ? failed.Matches(world.factory) :
                        branchRetry.TryGetValue(key,out last) && StillDeferred(last,Observe(action))) continue;
                    if (site.Station==0)
                    {
                        if (CanSparePort(home))
                            yield return new Intent { Kind=ActionKind.Mill,Item=product,Site=site,Local=assembly,Rank=2,Branch=branch };
                        admitted=true;
                        continue;
                    }
                    var hub=RemoteOreStation.Lookup(world.factory,site.Station);
                    if (FindStation(product,hub)!=site || !RemoteOreStation.Connected(world.factory,RemoteSmelter.Ore(product),site.Miner,site.Station)) continue;
                    if (site.Mills.Count==0)
                    {
                        yield return new Intent { Kind=ActionKind.Mill,Item=product,Site=site,World=world,Local=assembly,Rank=2,Branch=branch };
                        admitted=true;
                        continue;
                    }
                    if (!site.Processes(world.factory,product)) continue;
                    if (assembly && site.Assembly==null)
                    {
                        if (!RemoteAssembly.CanUse(hub,primary)) continue;
                        if (!Exporters(home,RemoteAssembly.Copper,true).Any(c=>c.planetId!=world.id))
                        {
                            var copper=SitesFor(RemoteAssembly.Copper).FirstOrDefault(c=>c.Planet!=world.id && c.Mills.Count==0);
                            if (copper==null && SitesFor(RemoteAssembly.Copper).Any() || Waiting(RemoteAssembly.Copper)) continue;
                            if (copper==null && !CanSparePort(home)) continue;
                            int copperBranch=BranchNumber(copper);
                            if (branchRetry.TryGetValue(Tuple.Create(RemoteAssembly.Copper,copperBranch),out last) &&
                                StillDeferred(last,Observe(RemoteAssembly.Copper))) continue;
                            yield return new Intent { Kind=ActionKind.Mill,Item=RemoteAssembly.Copper,Site=copper,Branch=copperBranch,
                                World=copper==null || copper.Station==0 ? null : game.galaxy.PlanetById(copper.Planet),
                                Local=true,Except=world.id,Rank=3 };
                        }
                        else yield return new Intent { Kind=ActionKind.Mill,Item=item,Site=site,World=world,Rank=3,Branch=branch };
                        admitted=true;
                        continue;
                    }
                    if (paths.Length==0)
                    {
                        if (!Waiting(item) && StationSupply.CanStartRecurring(home.factory,item))
                            yield return new Intent { Kind=ActionKind.Receiver,Item=item,Units=10000,Rank=2 };
                        continue;
                    }
                    int target; crowded.TryGetValue(item,out target);
                    if (!assembly && (grow || branch==0 && site.Mills.Count<target) && RemoteSmelter.CanExpand(world.factory,site,product))
                    {
                        yield return new Intent { Kind=ActionKind.Mill,Item=item,World=world,Site=site,Rank=3,Branch=branch };
                        admitted=true;
                    }
                }
                if (!admitted && grow && !Waiting(product) && branches.Count<BranchLimit &&
                    !branches.ContainsKey(int.MaxValue) && CanSparePort(home))
                    yield return new Intent { Kind=ActionKind.Branch,Item=product,Rank=4 };
            }
        }

        private IEnumerable<Intent> Discover(PlanetData home,Dictionary<int,long> demand,SurfaceOutlet[] known,bool duringStudy)
        {
            var freight=FactoryStock.Freight(home.factory);
            bool missingExport=false;
            if(!HasDock(home) && game.history.ItemUnlocked(2104) && PlayerStock.StartOre(home.factory,1003) &&
                PlayerStock.StartOre(home.factory,1004))
            {
                yield return new Intent { Kind=ActionKind.Shared,Item=1004,Rank=0 };
                yield break;
            }
            foreach (var p in demand.Where(p=>p.Value>0 && CompanionOre.Supported(p.Key)).OrderByDescending(p=>p.Value))
            {
                int item=p.Key;
                if(PlayerStock.StartOre(home.factory,item)) continue;
                var source=Exporter(home,item);
                var net=game.galacticTransport;
                var dock=hubs.Keys.Where(i=>i>0 && i<net.stationCursor).Select(i=>net.stationPool[i])
                    .FirstOrDefault(h=>Owns(home,h) && h.storage!=null && h.storage.Any(s=>s.itemId==item &&
                        s.max>0 && s.remoteLogic==ELogisticStorage.Demand) && h.workShipCount+h.idleShipCount>0);
                if (Waiting(item)) continue;
                if (source==null || dock==null)
                {
                    if (source==null && !OreExpedition.CanImport(home.factory,item)) continue;
                    int load=(int)Math.Min(p.Value,ResearchSupply.DeliveryBatch);
                    if (RemoteProcurement.CargoRoom(worker,item)<load) continue;
                    missingExport=true;
                    var site=LiveFirst(item);
                    if(site.Miner==0) site=null;
                    if (!duringStudy || site!=null || game.history.TechUnlocked(1605))
                        yield return new Intent { Kind=ActionKind.Ore,Rank=0,Item=item,Quantity=load,Units=p.Value,
                            Site=site,World=source ?? (site==null?null:game.galaxy.PlanetById(site.Planet)) };
                }
                else if (p.Value>game.history.logisticShipCarries && !FreightNetwork.HasOutlet(dock,item) &&
                    !StationFeed.HasActive(dock,item) && StationSupply.CanStartRecurring(home.factory,item))
                    yield return new Intent { Kind=ActionKind.Receiver,Rank=1,Item=item,Units=p.Value,Dock=dock };
            }
            if (missingExport) yield break;
            foreach (var intent in ProductionOffers(home,freight)) yield return intent;
            foreach (var p in demandRates.OrderBy(p=>p.Key))
            {
                int item=p.Key;
                double unmet=p.Value-PlayerStock.Rate(home.factory,item,p.Value);
                if (Waiting(item) || unmet<=freight.Assigned(item)+.01) continue;
                var paths=Standing(home,item).ToArray();
                bool running=false;
                foreach (var hub in paths)
                {
                    int have=hub.idleShipCount+hub.workShipCount;
                    bool live=Serving(hub,item);
                    running|=live;
                    if (!live && have>0 || hub.workShipDatas==null) continue;
                    int need=Math.Max(1,freight.RequiredShips(hub.gid));
                    int target=StationSupply.NextShips(need,hub.idleShipCount,hub.workShipCount,0,hub.workShipDatas.Length);
                    if (target>have)
                        yield return new Intent { Kind=ActionKind.Fleet,Item=item,Dock=hub,Fleet=target,Quantity=have,Rank=2 };
                }
                if (!running) continue;
                if (freight.SourceRate(item)>freight.Assigned(item)+.01 &&
                    paths.All(h=>Serving(h,item) && h.workShipDatas!=null && h.workShipDatas.Length>0 &&
                        (h.idleShipCount+h.workShipCount>=Math.Min(10,h.workShipDatas.Length) || freight.OutletBound(h.gid,item))) &&
                    (Receiver(home,item,true)>0 || !NoReceiverSpace(home) && CanSparePort(home,true)))
                    yield return new Intent { Kind=ActionKind.Receiver,Rank=3,Item=item,Units=10000,Rate=unmet-freight.Assigned(item) };
                if (CompanionOre.Supported(item) && freight.SourceRate(item)+.01<unmet && OtherRate(home,item)<unmet &&
                    SitesFor(item).Any() && CanSparePort(home))
                {
                    var pending=SitesFor(item).FirstOrDefault(c=>c.Station==0 && BranchNumber(c)>0);
                    if (pending!=null)
                    {
                        int branch=BranchNumber(pending);
                        Retry last;
                        if (!branchRetry.TryGetValue(Tuple.Create(item,branch),out last) || !StillDeferred(last,Observe(item)))
                            yield return new Intent { Kind=ActionKind.Branch,Item=item,Rank=3,Branch=branch,Site=pending,
                                World=game.galaxy.PlanetById(pending.Planet) };
                    }
                    else if (branches.Count<BranchLimit && !branches.ContainsKey(int.MaxValue) &&
                        !ReserveCollectorTurn(home,item))
                        yield return new Intent { Kind=ActionKind.Branch,Item=item,Rank=4 };
                }
            }
            foreach (var gas in GasOffers(home,demand,known,freight))
            {
                double target=Math.Max(1,Rate(gas.Item));
                if(PlayerStock.Rate(home.factory,gas.Item,target)<target) yield return gas;
            }
            double saved=0;
            StationComponent warp=null;
            foreach (int gid in hubs.Keys.OrderBy(i=>i))
            {
                var net=game.galacticTransport;
                if (gid<=0 || gid>=net.stationCursor) continue;
                var dock=net.stationPool[gid];
                if (!Owns(home,dock)) continue;
                if (game.history.logisticShipWarpDrive && GameMain.gameTick>=nextWarpOffer)
                {
                    WarpSupply unused;
                    double gain=WarpSupply.Bid(worker,home,dock,demand,false,out unused);
                    if (gain>saved) { saved=gain; warp=dock; }
                }
                var ps=home.factory.powerSystem;
                if (!CanExchange || Waiting(EnergyRoute.Exchange) || dock.pcId<=0 || dock.pcId>=ps.consumerCursor) continue;
                int grid=ps.consumerPool[dock.pcId].networkId;
                if (grid<=0 || grid>=ps.netCursor || !SurfacePower.NeedsImports(ps.netPool[grid],GameMain.gameTick)) continue;
                foreach (var c in AllClaims.Where(c=>c.Station>0))
                {
                    var world=game.galaxy.PlanetById(c.Planet);
                    if (world==null || !c.Matches(world.factory,true)) continue;
                    var port=RemoteOreStation.Lookup(world.factory,c.Station);
                    int[] a,b; int count;
                    if (EnergyRoute.Eligible(worker,dock,port,out a,out b,out count))
                        yield return new Intent { Kind=ActionKind.Exchange,Rank=1,Dock=dock,Source=port,World=world,Item=EnergyRoute.Exchange };
                }
            }
            if (warp!=null) yield return new Intent { Kind=ActionKind.Warp,Item=1210,Dock=warp,Rank=5 };
        }

        private bool ReadyForRoute(PlanetData home)
        {
            return Scaling && Campaign.Local(home.factory) && request==null && AutoBuilder.CanStartSurfaceOrder(worker) &&
                CanCommission(home) && worker.mecha.thrusterLevel>=2 && game.history.universeObserveLevel>=2 &&
                (!NoReceiverSpace(home) || HasDock(home));
        }

        private RouteQuote Price(PlanetData home,Intent plan)
        {
            long now=GameMain.gameTick;
            var kit=new Dictionary<int,int>();
            bool mining=plan.Kind==ActionKind.Mill || plan.Kind==ActionKind.Branch ||
                plan.Kind==ActionKind.Ore && Exporter(home,plan.Item)==null;
            if (mining)
            {
                if (plan.Site==null || plan.Site.Miner==0) kit[2301]=1;
                if (plan.Site==null || plan.Site.Station==0) kit[2104]=1;
                if (plan.Kind==ActionKind.Mill) kit[RemoteAssembly.Primary(plan.Item)>0 ? 2303 : 2302]=1;
            }
            if (plan.Kind==ActionKind.Shared) kit[2104]=1;
            if (plan.Kind==ActionKind.Collector) kit=plan.Gas.Bill(home);
            if (mining && !StationSupply.HasOwnedHub(home))
            {
                if (!HasDock(home)) kit[2104]=InitialTowerBill(home,plan.Item,kit.ContainsKey(2104)?kit[2104]:0);
                kit[5002]=1;
            }
            if (plan.Kind==ActionKind.Receiver && Receiver(home,plan.Item,true)==0) { kit[2104]=1; kit[5002]=1; }
            if (plan.Kind==ActionKind.Fleet) kit[5002]=plan.Fleet-plan.Quantity;
            if (mining || plan.Gas!=null || plan.Kind==ActionKind.Exchange) kit[1405]=1;
            var missing=kit.Where(p=>p.Value>worker.package.GetItemCount(p.Key))
                .ToDictionary(p=>p.Key,p=>p.Value-worker.package.GetItemCount(p.Key));
            int prerequisite=mining ? RemoteProject.RequiredStudy(game.history,worker.mecha,plan.World) : 0;
            long ready=now+15L*missing.Values.Sum();
            if (plan.Gas!=null && missing.ContainsKey(ItemProto.stationCollectorId))
            {
                double duration=BatteryCharge.EstimateMinutes(2207,RemoteGas.MissingCells(worker,LDB.recipes.Select(111)));
                if (!double.IsInfinity(duration)) ready=Math.Max(ready,now+(long)Math.Ceiling(duration*3600));
            }
            long back=ready;
            var world=plan.World;
            if (world!=null && worker.mecha.maxSailSpeed>0)
                back+=(long)Math.Ceiling(120*ExpeditionSimulation.TransitSeconds(
                    (world.uPosition-home.uPosition).magnitude+home.realRadius+world.realRadius,
                    .75*worker.mecha.maxSailSpeed,InterplanetaryFlight.Acceleration));
            double rate=plan.Rate>0 ? plan.Rate : Rate(plan.Item);
            long held=worker.package.GetItemCount(plan.Item)+MallStock.CollectableCount(home.factory,plan.Item);
            long empty=rate>0 ? now+(long)Math.Min(1e12,3600*held/rate) : Deadline(plan.Item);
            // Unsurveyed sites have no promised return, cargo or flow. Rank the
            // earliest legal discovery separately from a verified arrival.
            long use=back+(long)ConstructionRecovery.PartTicks(worker)*Math.Max(1,kit.Values.Sum());
            return new RouteQuote(home.id,plan.Item,world==null?0:world.id,now,ready,ready,
                mining && world==null ? long.MaxValue : back,long.MaxValue,use,empty,
                mining && world==null ? 0 : rate,prerequisite,missing);
        }

        // Re-use the ordinary owned route auction after the last study.
        // A second purchase of the same action needs evidence of more service.
        private readonly Dictionary<Tuple<int,ActionKind>,double> launchGrowth=new Dictionary<Tuple<int,ActionKind>,double>();
        internal static bool GrowthDue(double target,double assigned,double prior,double service)
        {
            return target>assigned+.01 && (prior<0 || service>prior+.01);
        }

        internal IAutomaticConstruction LaunchRoute(PlanetData home,Dictionary<int,long> raw,
            Dictionary<int,long> products,SurfaceOutlet[] known,double minutes)
        {
            if (!ReadyForRoute(home) || minutes<=0) return null;
            UpdateRates(raw,products,minutes);
            PriceOverlap(home,raw,products,known,0);
            FactoryStock.Changed(home.factory);
            var freight=FactoryStock.Freight(home.factory);
            var snapshot=RouteSnapshot(home,raw,known,false);
            Func<Intent,double> service=p=>p.Kind==ActionKind.Fleet ? freight.TransportRate(p.Item) :
                p.Kind==ActionKind.Receiver ? freight.Assigned(p.Item) : freight.SourceRate(p.Item);
            var quote=QuoteNextRoute(home,snapshot.Where(q=>{
                var p=offers[q];
                if (p.Kind==ActionKind.Warp || p.Kind==ActionKind.Exchange || p.Kind==ActionKind.Ore) return true;
                double prior;
                if (!launchGrowth.TryGetValue(Tuple.Create(p.Item,p.Kind),out prior)) prior=-1;
                return GrowthDue(Rate(p.Item),freight.Assigned(p.Item),prior,service(p));
            }));
            if (quote==null) return null;
            var plan=offers[quote];
            double before=service(plan);
            var order=CommitRoute(home,raw,known,quote);
            if (order!=null) launchGrowth[Tuple.Create(plan.Item,plan.Kind)]=before;
            return order;
        }

        internal RouteQuote[] RouteSnapshot(PlanetData home,Dictionary<int,long> demand,SurfaceOutlet[] known,bool during)
        {
            offers.Clear();
            if (demand==null || !ReadyForRoute(home)) return new RouteQuote[0];
            var candidates=Discover(home,demand,known,during).ToArray();
            if (candidates.Length==0) return new RouteQuote[0];
            int rank=candidates.Min(c=>c.Rank);
            foreach (var c in candidates.Where(c=>c.Rank==rank))
            {
                c.Quote=Price(home,c);
                offers.Add(c.Quote,c);
            }
            return offers.Values.OrderBy(c=>c.Quote.Shortfall.Values.Sum()).ThenBy(c=>c.Branch)
                .ThenBy(c=>c.Dock==null?0:c.Dock.gid).Select(c=>c.Quote).ToArray();
        }

        internal IAutomaticConstruction CommitRoute(PlanetData home,Dictionary<int,long> demand,SurfaceOutlet[] known,RouteQuote quote)
        {
            Intent plan;
            if (quote==null || quote.BusyFrom!=GameMain.gameTick || quote.Home!=home.id ||
                !offers.TryGetValue(quote,out plan) || !ReadyForRoute(home)) return null;
            offers.Clear();
            if (plan.Dock!=null && !Owns(home,plan.Dock) || plan.Site!=null && !SitesFor(plan.Item).Contains(plan.Site) ||
                plan.Kind==ActionKind.Ore && (!demand.ContainsKey(plan.Item) || demand[plan.Item]!=plan.Units ||
                RemoteProcurement.CargoRoom(worker,plan.Item)<plan.Quantity)) return null;
            if (!quote.Shortfall.OrderBy(p=>p.Key).SequenceEqual(Price(home,plan).Shortfall.OrderBy(p=>p.Key))) return null;
            if (plan.Kind==ActionKind.Warp)
            {
                nextWarpOffer=GameMain.gameTick+600;
                return WarpSupply.Offer(worker,home,plan.Dock,demand);
            }
            if (plan.Site==null && (Deferred(plan.Item) ||
                plan.Kind==ActionKind.Branch && ReserveCollectorTurn(home,plan.Item))) return null;
            scheduledBranch=(plan.Kind==ActionKind.Mill || plan.Kind==ActionKind.Branch) && plan.Site!=null ? Tuple.Create(plan.Item,plan.Branch) : null;
            if (scheduledBranch!=null) { branchSites.Remove(scheduledBranch); branchRetry.Remove(scheduledBranch); }
            return Schedule(plan.Item,()=>{
                switch (plan.Kind)
                {
                    case ActionKind.Shared: return new SharedHub(this,home,known);
                    case ActionKind.Ore: return RemoteProcurement.Start(plan.Item,plan.Quantity,known,plan.Units);
                    case ActionKind.Fleet: return StationSupply.Grow(plan.Item,plan.Dock,plan.Fleet,known);
                    case ActionKind.Receiver: return StationSupply.Connect(plan.Item,plan.Units,known,plan.Rate>0 ? plan.Rate : Rate(plan.Item));
                    case ActionKind.Branch: return plan.Site==null ? RemoteProject.NewBranch(plan.Item,known) :
                        RemoteProject.ResumeBranch(plan.Item,known,plan.Site);
                    case ActionKind.Mill: return RemoteProject.Processing(plan.World,plan.Item,known,plan.Local,plan.Except,plan.Site);
                    case ActionKind.Collector: return new RemoteProject(plan.Gas,known);
                    case ActionKind.Exchange: return EnergyRoute.ForStations(worker,plan.Dock,plan.Source,known);
                    default: return null;
                }
            });
        }

        internal sealed class RouteQuote
        {
            internal readonly int Home, Item, World, Prerequisite;
            internal readonly long BusyFrom, Charged, Depart, Return, Unload, FirstUse, EmptyAt;
            internal readonly double Rate;
            readonly Dictionary<int,int> shortfall;
            internal Dictionary<int,int> Shortfall { get {return new Dictionary<int,int>(shortfall);} }
            internal RouteQuote(int home,int item,int world,long busy,long charged,long depart,long back,
                long unload,long first,long empty,double rate,int prerequisite,Dictionary<int,int> kit)
            {
                Home=home; Item=item; World=world; BusyFrom=busy; Charged=charged; Depart=depart; Return=back;
                Unload=unload; FirstUse=first; EmptyAt=empty; Rate=rate; Prerequisite=prerequisite;
                shortfall=new Dictionary<int,int>(kit);
            }
        }
        internal static RouteQuote QuoteNextRoute(int home,IEnumerable<RouteQuote> snapshot)
        {
            return snapshot.Where(x=>x.Home==home && x.FirstUse>=0 && x.FirstUse<long.MaxValue)
                .OrderBy(x=>(decimal)x.EmptyAt-x.FirstUse).ThenBy(x=>x.FirstUse)
                .ThenBy(x=>x.Return-x.Depart).ThenBy(x=>x.World).ThenBy(x=>x.Item).FirstOrDefault();
        }
        internal static RouteQuote QuoteNextRoute(PlanetData home,IEnumerable<RouteQuote> snapshot)
        { return home==null ? null : QuoteNextRoute(home.id,snapshot); }

        const int BranchLimit=1024, MaxPayload=4+BranchLimit*441;
        readonly SortedDictionary<int,KeyValuePair<int,Claim>> branches=new SortedDictionary<int,KeyValuePair<int,Claim>>();
        private static bool KeepMachine(PlanetFactory f,Mill m,HashSet<long> used)
        {
            if(m.Entity<=0 || m.Entity>=f.entityCursor) return false;
            var e=f.entityPool[m.Entity];
            return e.id==m.Entity && e.protoId==(m.CopperPort>=0 ? 2303 : 2302) &&
                (e.pos-m.Position).sqrMagnitude<.01f && used.Add(((long)f.planet.id<<32)|(uint)e.id);
        }

        // Prune before choosing the wire version. Version 10 needs a nonempty branch list.
        private void PruneClaims()
        {
            var world=game ?? (claimWorld==null ? null : claimWorld.Target as GameData);
            if(world==null || world.galaxy==null || world!=GameMain.data) return;
            var gids=new HashSet<int>();
            var used=new HashSet<long>();
            foreach(var h in hubs.ToArray())
            {
                var c=h.Value;
                try
                {
                    var p=world.galaxy.PlanetById(c.Planet);
                    if(p!=null && c.Port(p.factory,h.Key)!=null && gids.Add(h.Key) &&
                        used.Add(((long)c.Planet<<32)|(uint)c.Station)) continue;
                }
                catch(Exception ex) { Debug.LogWarning("Remote landing check "+ex.Message); }
                hubs.Remove(h.Key);
                if(LocalRoutes.Blocks!=null) LocalRoutes.Blocks.ForgetLanding(h.Key);
                Debug.Log("Remote save dropped landing gid="+h.Key);
            }
            // For two receipts naming one live miner, prefer the one with a live port.
            var paid=Claims.Where(x=>x.Value.Miner>0).ToArray();
            foreach(var pair in paid.OrderByDescending(x=>{
                var c=x.Value;
                if(c.Station<=0) return false;
                try
                {
                    var p=world.galaxy.PlanetById(c.Planet);
                    return p!=null && c.Port(p.factory,c.Gid)!=null;
                }
                catch(Exception) { return false; }
            }))
            {
                var c=pair.Value;
                PlanetFactory f=null;
                try
                {
                    var p=world.galaxy.PlanetById(c.Planet);
                    f=p==null ? null : p.factory;
                    if(c.Matches(f,false) && used.Add(((long)c.Planet<<32)|(uint)c.Miner))
                    {
                        var port=c.Port(f,c.Gid);
                        if(port==null || !gids.Add(port.gid) || !used.Add(((long)c.Planet<<32)|(uint)c.Station))
                        {
                            if(c.Station!=0 || c.Gid!=0 || c.Mills.Count!=0 || c.Assembly!=null) ForgetPort(pair.Key,c);
                            continue;
                        }
                        c.Gid=port.gid;
                        c.Mills.RemoveAll(m=>!KeepMachine(f,m,used));
                        if(c.Assembly!=null && (c.Mills.Count==0 || !KeepMachine(f,c.Assembly,used))) c.Assembly=null;
                        continue;
                    }
                }
                catch(Exception ex) { Debug.LogWarning("Remote mine check "+ex.Message); }
                ForgetMine(pair.Key,c,f);
            }
        }
        internal byte SaveVersion
        {
            get
            {
                PruneClaims();
                return (byte)(LocalRoutes.HasClaims?12:branches.Count>0?10:HasAssembly?9:8);
            }
        }
        internal IEnumerable<Claim> SitesFor(int item)
        {
            int primary=RemoteAssembly.Primary(item);
            int key=RemoteSmelter.SiteKey(primary!=0?primary:item);
            Claim first;
            if(key==1011 && iceMine.Miner>0) yield return iceMine;
            if(sites.TryGetValue(key,out first) && first.Miner>0) yield return first;
            foreach(var pair in branches.Values) if(pair.Key==key) yield return pair.Value;
        }
        internal void AttachPaidBranch(int key,int branch,Claim site)
        {
            Claim first;
            if(game!=null && site!=null && site.Miner>0 && (!sites.TryGetValue(key,out first) || first.Miner==0) &&
                !AllClaims.Any(c=>c.Planet==site.Planet && c.Miner==site.Miner))
            {
                sites[key]=site;
                Debug.Log("Remote first mine key="+key+" miner="+site.Miner);
                return;
            }
            if(!sites.TryGetValue(key,out first) || first.Miner<=0 || site==null || site.Miner<=0 ||
                branch<=0 || branches.ContainsKey(branch) || branches.Count>=BranchLimit ||
                sites.Values.Concat(branches.Values.Select(p=>p.Value)).Any(c=>c.Planet==site.Planet && c.Miner==site.Miner))
            {
                if(game!=null) throw new ProductionSiteUnavailable("Changed paid branch");
                throw new InvalidDataException("Invalid paid branch");
            }
            branches.Add(branch,new KeyValuePair<int,Claim>(key,site));
        }
        internal void Write(BinaryWriter writer)
        {
            int version=SaveVersion;
            if(version<10) { WriteCore(writer,version); return; }
            WriteChecked(writer,version);
        }
        internal void WriteChecked(BinaryWriter writer,int version)
        {
            byte[] bytes;
            try
            {
                PruneClaims();
                bytes=CheckedBytes(version);
            }
            catch(Exception ex)
            {
                // A malformed auxiliary line must not cost the worker its whole save.
                // Keep the verified mines and landings, omitting processing equipment.
                Debug.LogWarning("Remote save recovery "+ex.Message);
                var clean=new RemoteIndustry();
                foreach(var h in hubs) clean.hubs[h.Key]=h.Value;
                foreach(var pair in Claims.Where(x=>x.Value.Miner>0))
                {
                    var c=pair.Value;
                    var basic=new Claim {Planet=c.Planet,Miner=c.Miner,MineAt=c.MineAt,
                        Station=c.Station,Gid=c.Gid,PortAt=c.PortAt};
                    int branch=BranchNumber(c);
                    if(c==iceMine) continue;
                    if(branch==0) clean.sites[pair.Key]=basic;
                    else clean.branches[branch]=new KeyValuePair<int,Claim>(pair.Key,basic);
                }
                // The local freight suffix is independent of mine ownership.
                // Version 10 was selected only after pruning its mandatory branch.
                int core=Math.Min(version,11);
                try { bytes=clean.CheckedBytes(core); }
                catch(Exception retry)
                {
                    Debug.LogWarning("Remote save isolated claims "+retry.Message);
                    var minimal=new RemoteIndustry();
                    if(core==10)
                    {
                        var branch=clean.branches.FirstOrDefault(x=>clean.sites.ContainsKey(x.Value.Key));
                        if(branch.Key>0)
                        {
                            var first=clean.sites[branch.Value.Key];
                            first.Station=first.Gid=0;
                            branch.Value.Value.Station=branch.Value.Value.Gid=0;
                            minimal.sites[branch.Value.Key]=first;
                            minimal.branches.Add(branch.Key,branch.Value);
                        }
                    }
                    minimal.WriteCore(writer,core);
                    if(version>=12) LocalRoutes.Write(writer);
                    return;
                }
                writer.Write(bytes);
                if(version>=12) LocalRoutes.Write(writer);
                return;
            }
            writer.Write(bytes);
        }
        private byte[] CheckedBytes(int version)
        {
            using(var buffer=new MemoryStream()) {
                using(var w=new BinaryWriter(buffer,System.Text.Encoding.UTF8,true)) WriteCore(w,version);
                buffer.Position=0;
                using(var r=new BinaryReader(buffer,System.Text.Encoding.UTF8,true)) {
                    new RemoteIndustry().Read(r,version);
                    if(buffer.Position!=buffer.Length) throw new InvalidDataException("Trailing industry data");
                }
                return buffer.ToArray();
            }
        }
        static void WriteAssemblyLine(BinaryWriter w,Mill m)
        {
            w.Write(m.Entity); w.Write(m.Inlet); w.Write(m.SourcePort); w.Write(m.CopperPort);
            w.Write(m.Position.x); w.Write(m.Position.y); w.Write(m.Position.z);
        }
        void WriteBranches(BinaryWriter writer)
        {
            using(var buffer=new MemoryStream())
            using(var w=new BinaryWriter(buffer)) {
                w.Write(branches.Count);
                foreach(var entry in branches) {
                    int key=entry.Value.Key;
                    var s=entry.Value.Value;
                    w.Write(entry.Key); w.Write(s.Gid);
                    WriteClaim(w,key,s);
                    int product=s.Assembly==null ? 0 : assemblyOrders.Single(p=>RemoteSmelter.SiteKey(RemoteAssembly.Primary(p))==key);
                    w.Write(product);
                    if(product!=0) WriteAssemblyLine(w,s.Assembly);
                }
                writer.Write(checked((int)buffer.Length)); writer.Write(buffer.ToArray());
            }
        }
        void ReadBranches(BinaryReader reader,HashSet<long> used,bool allowEmpty)
        {
            int length=reader.ReadInt32();
            // Only v11 can carry a plan with no additional industrial branches.
            if (allowEmpty && length==4)
            {
                if (reader.ReadInt32()!=0) throw new InvalidDataException("Invalid empty branch list");
                return;
            }
            if(length<57 || length>MaxPayload || length>reader.BaseStream.Length-reader.BaseStream.Position)
                throw new InvalidDataException("Invalid branch length");
            var bytes=reader.ReadBytes(length);
            if(bytes.Length!=length) throw new InvalidDataException("Short branch read");
            var gids=new HashSet<int>(hubs.Keys);
            try {
                using(var r=new BinaryReader(new MemoryStream(bytes,false))) {
                    int n=r.ReadInt32();
                    if(n<1 || n>BranchLimit || n>(length-4)/53) throw new InvalidDataException("Invalid branch count");
                    int prior=0;
                    for(int i=0;i<n;i++) {
                        int branch=r.ReadInt32(), gid=r.ReadInt32(), key=r.ReadInt32();
                        if (branch<=prior) throw new InvalidDataException("Invalid branch order");
                        prior=branch;
                        Claim s=ReadClaim(r,10,used,key,true);
                        if(s.Station==0 ? gid!=0 : gid<=0 || !gids.Add(gid))
                            throw new InvalidDataException("Invalid station gid");
                        s.Gid=gid;
                        int product=r.ReadInt32();
                        if(product!=0) {
                            var m=new Mill{Entity=r.ReadInt32(),Inlet=r.ReadInt32(),SourcePort=r.ReadInt32(),
                                CopperPort=r.ReadInt32(),Position=new Vector3(r.ReadSingle(),r.ReadSingle(),r.ReadSingle())};
                            var ports=new[]{m.Inlet,m.SourcePort,m.CopperPort};
                            if(!assemblyOrders.Contains(product) || RemoteSmelter.SiteKey(RemoteAssembly.Primary(product))!=key ||
                                s.Station<=0 || s.Mills.Count==0 || m.Entity<=0 || ports.Any(p=>p<0 || p>=16) ||
                                ports.Distinct().Count()!=3 || s.Mills.Any(line=>ports.Contains(line.Inlet) || ports.Contains(line.SourcePort)) ||
                                !(m.Position.sqrMagnitude>1) || float.IsInfinity(m.Position.sqrMagnitude))
                                throw new InvalidDataException("Invalid assembly");
                            ClaimAsset(used,s.Planet,m.Entity);
                            s.Assembly=m;
                        }
                        AttachPaidBranch(key,branch,s);
                    }
                    if(r.BaseStream.Position!=length) throw new InvalidDataException("Trailing branch bytes");
                }
            } catch(EndOfStreamException ex) { throw new InvalidDataException("Truncated branch",ex); }
        }
    }
}

namespace DspLayoutPlanner
{
    internal sealed partial class PlanetaryFreight
    {
        internal sealed partial class BlockWorks
        {
            private readonly ImportScale imports;
            internal List<ImportOrder> FuelStops(PlanetData world)
            {
                var stops=new List<ImportOrder>();
                if(imports!=null && world!=null && world.factory!=null && GameMain.history.ItemUnlocked(1802))
                    imports.AddStops(world,stops);
                return stops;
            }
            internal int MineRods() { return imports.FreeRods(); }
            internal int TripRods { get { return imports==null || !imports.HasTrip ? 0 : imports.FuelTrip.TripRods; } }
            internal void ForgetImport(int key,RemoteIndustry.Claim c) { imports.ForgetClaim(key,c); }
            internal void ForgetLanding(int gid) { imports.ForgetLanding(gid); }
            private readonly List<StationComponent> fusionRows=new List<StationComponent>();
            private int[] fusionEntities;
            private StationComponent tubeBank;
            private long lastFusion;
            private void ReserveTubes()
            {
                if(tubeBank!=null || !GameMain.history.TechUnlocked(1416)) return;
                int slot=Array.FindIndex(dock.storage,s=>s.itemId==0 && s.count==0 && s.localOrder==0 && s.remoteOrder==0);
                if(slot<0) return;
                f.transport.SetStationStorage(dock.id,slot,1124,64,ELogisticStorage.Demand,ELogisticStorage.None,actor);
                tubeBank=dock; RememberSettings(dock);
            }
            private int TubeStock()
            {
                return tubeBank!=null && tubeBank.storage!=null && owned.Contains(tubeBank) && f.transport.GetStationComponent(tubeBank.id)==tubeBank ?
                    tubeBank.storage.Where(s=>s.itemId==1124 && s.localLogic==ELogisticStorage.Demand)
                        .Sum(s=>RemoteOreStation.Unreserved(s)) : 0;
            }
            private double FusionBurn()
            {
                if(!PlayerStock.Grown(f)) return fusionRows.Count*RowBurn();
                return fusionRows.Sum(h=>hardware.ContainsKey(h.id) ? hardware[h.id].Count(id=>id>0 && id<f.entityCursor &&
                    f.entityPool[id].protoId==2211 && Marked(id)) : 0)*RowBurn()/8;
            }
            private double RowBurn()
            {
                return 8*ThermalFuelBudget.FullLoad(LDB.items.Select(2211).prefabDesc.useFuelPerTick,
                    LDB.items.Select(1802).HeatValue);
            }
            private void CommissionFusion()
            {
                if(fusionEntities==null || fusionEntities.Length<4 || fusionEntities.Length>8) throw new ProductionSiteUnavailable("missing fusion plants");
                SurfacePower.BindFusion(f,dock,fusionEntities);
                fusionRows.Add(dock);
                lastFusion=GameMain.gameTick;
                ReleaseRods("commissioned");
                // With this many rods both the new plants and the rockets are served.
                plantsFirst=Available(1802)<32+(int)Math.Ceiling(2*FusionBurn())+RocketAppetite();
                holdUntil=holdAgain=0; nextInletCheck=0;
                RetryPower();
                used.Accumulate(1802,row.Inputs[1802]);
                Log("fusion commissioned grid="+f.powerSystem.consumerPool[dock.pcId].networkId+
                    " plants="+fusionEntities.Length+" totalRodsPM="+FusionBurn()+" rowMW="+
                    (fusionEntities.Length*LDB.items.Select(2211).prefabDesc.genEnergyPerTick*.00006));
                fusionEntities=null;
            }
            private void ReportFusion()
            {
                var sys=f.powerSystem;
                int grid=sys.consumerPool[hub.pcId].networkId;
                if(grid<=0) return;
                var net=sys.netPool[grid];
                int hot=0,total=0;
                long firm=0;
                foreach(int id in net.generators)
                {
                    var g=sys.genPool[id];
                    if(g.id!=id || g.entityId<=0 || f.entityPool[g.entityId].protoId!=2211) continue;
                    total++;
                    if(g.fuelEnergy>0 || g.fuelCount>0) hot++;
                    firm+=SurfacePower.FirmCapacity(f,id);
                }
                Log("fusion grid="+grid+" hot="+hot+"/"+total+" firmMW="+(firm*.00006).ToString("0.0")+
                    " rods="+Available(1802)+" buyers="+Stored(1802)+" tubes="+(KitStock(1124)+TubeStock())+
                    " alloy="+KitStock(1107)+" rings="+KitStock(1205)+" D="+Available(1121)+" H="+Available(1120));
            }
            private bool growRods;
            private bool PowerRow(string key,int recipe,int count,int west=0,int more=0)
            {
                attempts.TryGetValue(key,out failures);
                return Row(key,recipe,count,west,more);
            }
            private long marginAt,margin;
            private long measuredUntil;
            // While no further station can be built, the waiting rows are judged
            // by what the grid really draws. This lapses by itself after ten minutes.
            private long RowMargin(long now)
            {
                long spare=LaunchMargin(now);
                return now<measuredUntil ? SurfacePower.MeasuredReserve(f,powerMain,spare) : spare;
            }
            private long LaunchMargin(long now)
            {
                if(now>=marginAt || powerMain==0 && PlayerStock.Grown(f))
                {
                    if(PlayerStock.Grown(f))
                    {
                        margin=SurfacePower.HomeReserve(f,out powerMain);
                        marginAt=now+300;
                    }
                    else
                    {
                        var grid=QuotedGrid();
                        powerMain=grid.BlockGrid();
                        margin=grid.BlockReserve(powerMain);
                        marginAt=now+1800;
                    }
                }
                return margin;
            }
            private void LaunchWatch(long now)
            {
                if(!feeds.Contains(6005)) return;
                if(lastRow==0) lastRow=now;
                // Leave five minutes for closed inlets to reopen between freezes.
                if(now-lastRow<108000 || lastTrap>0 && now-lastTrap<234000 || !LaunchWanted) return;
                bool pending=powerWait.Count>0 || powerNeed.Count>0 || failedSurveys.Count>0 || kitNeeds.Count>0 ||
                    cooldown.Any(p=>p.Value>now) || LaunchPending || hungry.Count>0 || row!=null;
                if(!pending || ShellCovered()) return;
                long spare=LaunchMargin(now);
                freezeUntil=now+216000; watchOrder=true;
                string cause=powerNeed.Values.Any(n=>n>spare) || spare<200000 ? "power" : failedSurveys.Count>0 ? "ground" : "goods";
                Log("launch trapped cause="+cause+" margin="+(spare*.00006).ToString("0.0")+" fusion="+fusionRows.Count+
                    " rods="+Available(1802)+" wind="+(WindSpent ? windFailed : 0)+" idle="+(now-lastRow)+
                    " power="+string.Join(",",powerNeed.Select(p=>p.Key+"/"+p.Value))+" sites="+string.Join(",",failedSurveys)+
                    " goods="+string.Join(",",kitNeeds.Keys)+" cooldowns="+cooldown.Count+
                    " plans="+string.Join(">",lastPlans)+" freezeUntil="+freezeUntil);
                lastTrap=now;
                cooldown.Clear(); failedSurveys.Clear(); next=now;
                foreach(var v in land.Values) { v.Misses=0; v.Retry=0; }
            }
            // A project owns only the current placement. Each prerequisite is
            // requoted from actual receipts before another can take its place.
            private string project,warming,orderCause,stationKind;
            private long rodUntil;
            private int rodInput;
            internal long PowerTicket;
            private int heatFuel,orderRows,powerMain,windCount;
            private bool partialWind;
            private long orderUntil,restPower,holdNews,spareNews,waitEnds,warmUntil;
            private int[] warmingIds;
            private bool askedPower,askedHeat,noRodRoute,measuredOrder;
            private readonly Dictionary<string,string> heldStation=new Dictionary<string,string>();
            internal int PowerResult;
            private readonly Dictionary<string,long> retryStation=new Dictionary<string,long>();
            private readonly Dictionary<string,int> failedStation=new Dictionary<string,int>();
            private readonly Queue<long> windHistory=new Queue<long>();
            private bool Supporting { get { return project=="fusion" && name!="Fusion"; } }
            private bool ReadyChoice(string choice)
            {
                long until;
                if(!retryStation.TryGetValue(choice,out until) || GameMain.gameTick>=until) return true;
                string key;
                if(!heldStation.TryGetValue(choice,out key) || powerWait.Contains(key)) return false;
                retryStation.Remove(choice);
                heldStation.Remove(choice);
                Log("power order retry key="+choice+" released="+key);
                return true;
            }
            private void RejectStation(string choice,string reason)
            {
                int failuresSoFar;
                failedStation.TryGetValue(choice,out failuresSoFar);
                failedStation[choice]=Math.Min(2,failuresSoFar+1);
                bool hold=reason=="power hold";
                if(hold) heldStation[choice]=name==null || name.StartsWith("Tap",StringComparison.Ordinal) ? "Tap" : name;
                else heldStation.Remove(choice);
                retryStation[choice]=GameMain.gameTick+(failuresSoFar==0 ? 7200L : failuresSoFar==1 || hold ? 36000L : 144000L);
                stationKind=null;
                rodUntil=0;
                if(choice=="fusion" && warming=="Fusion") { warming=null; warmingIds=null; }
                Log("power order failed key="+choice+" reason="+reason+" next="+retryStation[choice]);
                next=GameMain.gameTick+60;
                waitEnds=0;
            }
            private void EndPowerStep(string reason)
            {
                string choice=project;
                project=null;
                rodInput=0;
                if(reason!=null && (reason=="controller closed" || reason=="bag" || reason=="already supplied" ||
                    reason=="slot changed" || reason=="tower removed" || reason=="crewed" ||
                    reason=="replan stalled link" || reason=="waiting for parts" || SurveyReplan(reason) ||
                    reason.StartsWith("repair",StringComparison.Ordinal) || reason.StartsWith("staffed ",StringComparison.Ordinal) ||
                    reason.StartsWith("waiting for mall ",StringComparison.Ordinal)))
                {
                    next=GameMain.gameTick+60;
                    Log("power order replan key="+choice+" reason="+reason+" next="+next);
                    return;
                }
                if(choice=="wind" && parts!=null && name=="Wind")
                {
                    // Extend the booking to the last possible placement, even on a partial build.
                    int booked=Math.Min(windHistory.Count,parts.Length);
                    long[] times=windHistory.ToArray();
                    windHistory.Clear();
                    for(int i=0;i<times.Length;i++)
                        windHistory.Enqueue(i<times.Length-booked ? times[i] : GameMain.gameTick);
                }
                if(reason=="grid restored") return;
                if(reason==null) reason="interrupted";
                bool station=name=="Fusion" || name=="Heat" || name=="Heat2";
                if(reason=="done" || reason.StartsWith("paid inlet ",StringComparison.Ordinal) ||
                    reason.StartsWith("paid growth ",StringComparison.Ordinal) ||
                    reason.StartsWith("paid turbines=",StringComparison.Ordinal))
                {
                    marginAt=0;
                    if(station)
                    {
                        List<int> ids;
                        int proto=name=="Fusion" ? 2211 : 2204;
                        if(dock!=null && hardware.TryGetValue(dock.id,out ids))
                        {
                            warmingIds=ids.Where(i=>i>0 && i<f.entityCursor && f.entityPool[i].protoId==proto && Marked(i))
                                .Distinct().Take(8).ToArray();
                            warming=name; warmUntil=GameMain.gameTick+36000;
                            Log("power order warming key="+warming+" until="+warmUntil);
                            return;
                        }
                    }
                    else if(choice=="wind")
                    {
                        failedStation.Remove(choice);
                        RetryPower();
                        orderRows++;
                        Log("power order done key=Wind marginMW="+LaunchMargin(GameMain.gameTick)*.00006);
                        return;
                    }
                    else if(lastPaid>=jobStamp)
                    {
                        rodUntil=0;
                        orderRows++;
                        next=GameMain.gameTick+60;
                        return;
                    }
                }
                RejectStation(choice,reason);
            }
            private bool WarmingUp(long now)
            {
                if(warming==null) return false;
                int proto=warming=="Fusion" ? 2211 : 2204;
                string choice=proto==2211 ? "fusion" : "thermal";
                var ps=f.powerSystem;
                int hot=0;
                foreach(int id in warmingIds)
                {
                    if(id<=0 || id>=f.entityCursor || f.entityPool[id].protoId!=proto || !Marked(id)) continue;
                    int k=f.entityPool[id].powerGenId;
                    if(k<=0 || k>=ps.genCursor || ps.genPool[k].entityId!=id || ps.genPool[k].id!=k) continue;
                    var g=ps.genPool[k];
                    if(g.networkId==powerMain && g.capacityCurrentTick>0 && (g.fuelCount>0 || g.fuelEnergy>0)) hot++;
                }
                if(hot==warmingIds.Length && hot>=(warming=="Fusion" ? 4 : 2))
                {
                    stationKind=null;
                    rodUntil=0;
                    failedStation.Remove(choice);
                    orderRows++;
                    RetryPower();
                    Log("power order done key="+warming+" marginMW="+LaunchMargin(now)*.00006);
                    if(askedPower) { PowerResult=proto; askedPower=false; }
                    else CompanionNews.Tell("power.build",proto,hot);
                }
                else if(now<warmUntil) return true;
                else RejectStation(choice,"ignition hot="+hot);
                warming=null; warmingIds=null;
                return false;
            }
            private bool PlantKit(int id)
            {
                var h=GameMain.history;
                if(!h.ItemUnlocked(id)) return false;
                long stock=KitStock(id);
                if(stock>=8 || PlayerStock.Offered(f,id) || MallStock.In(f).Any(b=>b.Item==id && b.Locker==null &&
                    b.PickupCount(f)>0 && (PlayerStock.Makes(f,id) || FactoryStock.BoxRate(f,b.Entity)>0))) return true;
                if(!h.ItemUnlocked(2303)) return false;
                foreach(var r in AutoBuilder.FabricationRecipes(h,id,true))
                {
                    if(r.Output<=0) continue;
                    long n=(8-stock+r.Output-1)/r.Output;
                    bool ready=true;
                    for(int i=0;i<r.Inputs.Length;i++)
                    {
                        int part=r.Inputs[i];
                        if(KitStock(part)<n*r.Counts[i] && !PlayerStock.Offered(f,part) &&
                            !(feeds.Contains(part) && !DryInput(part))) { ready=false; break; }
                    }
                    if(ready) return true;
                }
                return false;
            }
            // What the plants are made of and nobody delivers yet, per minute.
            private bool plantOrder;
            private int plantRounds;
            private long plantUntil;
            private Rates PlantParts(int id)
            {
                var missing=new Rates();
                var h=GameMain.history;
                if(!h.ItemUnlocked(id) || !h.ItemUnlocked(2303)) return missing;
                long stock=KitStock(id);
                var r=AutoBuilder.FabricationRecipes(h,id,true).FirstOrDefault(x=>x.Output>0);
                if(r==null) return missing;
                long n=(8-stock+r.Output-1)/r.Output;
                for(int i=0;i<r.Inputs.Length;i++)
                {
                    int part=r.Inputs[i];
                    if(KitStock(part)<n*r.Counts[i] && !PlayerStock.Offered(f,part) &&
                        !(feeds.Contains(part) && !DryInput(part))) missing[part]=Math.Max(1,n*r.Counts[i]/6.0);
                }
                return missing;
            }
            private double RodSupply()
            {
                return Math.Max(0,Supply(1802)-blockedRates.At(1802));
            }
            private double RodGoal()
            {
                return FusionBurn()+RowBurn()+(installed.Contains("Rocket") ? RocketRods() : 0);
            }
            private bool OilBuyersLow()
            {
                // DryInput excludes crackers and includes the second heat tower itself.
                return flows.Any(p=>p.Value.In.Contains(1114) && Standing(p.Key) &&
                    p.Key.storage.Any(s=>s.itemId==1114 && s.localLogic==ELogisticStorage.Demand && s.count*5<s.max));
            }
            private bool OilHeatRoom()
            {
                double rate;
                int full=StoppedOil(out rate);
                if(full<2 || rate<296 || OilBuyersLow() || Available(1114)<6000) return false;
                bool burning=false;
                foreach(var line in lines)
                {
                    if(line.S[0]!="Heat" && line.S[0]!="Heat2") continue;
                    var h=Station(line.I[0]);
                    if(h==null || !h.storage.Any(s=>s.itemId==1114)) continue;
                    if(OilClosed(h)) return false;
                    burning=true;
                }
                return !burning ? full>=3 : GameMain.gameTick-lastRow>=7200;
            }
            // Reuse the paid oil inlet visit. Reopening needs a power order and a fresh surplus.
            private bool HeatValve(bool open)
            {
                if(!installed.Contains("Heat") && !installed.Contains("Heat2") || !SwitchAllowed("Crack valve") ||
                    !OrderAllowed("Crack valve")) return false;
                foreach(var line in lines)
                {
                    if(line.S[0]!="Heat" && line.S[0]!="Heat2" || suspended.ContainsKey(line)) continue;
                    var h=Station(line.I[0]);
                    if(h==null || PrivateItem(h,1114) || open && !CanSwitch(h)) continue;
                    int slot=Array.FindIndex(h.storage,s=>s.itemId==1114 && s.remoteLogic==ELogisticStorage.None &&
                        s.localLogic==(open ? ELogisticStorage.None : ELogisticStorage.Demand));
                    int[] prior;
                    if(slot<0 || !settings.TryGetValue(h,out prior) || prior.Length<=9+5*slot ||
                        prior[9+5*slot]!=(int)h.storage[slot].localLogic) continue;
                    double rate;
                    int full=StoppedOil(out rate);
                    if(open ? full<3 || rate<296 || OilBuyersLow() || Available(1114)<6000 :
                        !OilBuyersLow() && (full>=2 || Available(1114)>=6000)) return false;
                    valve=h; oilShut=!open;
                    name="Crack valve"; start=GameMain.gameTick; phase="limit";
                    Log("thermal oil valve id="+h.id+" open="+open+" fullOil="+full+" stoppedPM="+rate);
                    return true;
                }
                return false;
            }
            private int HeatSource()
            {
                bool grown=PlayerStock.Grown(f);
                if(grown && OilHeatRoom()) return 1114;
                foreach(int id in new[]{1120,1114})
                {
                    if(grown && id==1114 || DryInput(id)) continue;
                    double burn=id==1120 ? 144 : 296;
                    if((PlayerStock.Offered(f,id) || owned.Any(h=>h!=null && h.storage!=null &&
                        h.storage.Any(s=>s.itemId==id && s.localLogic==ELogisticStorage.Supply &&
                            RemoteOreStation.Unreserved(s)>=burn))) && Supply(id)-used.At(id)>=burn) return id;
                }
                return 0;
            }
            private string HeatKey()
            {
                if(PlayerStock.Grown(f))
                {
                    int rows=lines.Count(l=>l.S[0]=="Heat" || l.S[0]=="Heat2");
                    if(rows>=8 || rows>=2 && !OilHeatRoom()) return null;
                    if(rows>=2) return "Heat2";
                }
                return !installed.Contains("Heat") ? "Heat" : !installed.Contains("Heat2") ? "Heat2" : null;
            }
            internal string PowerAnswer(PlanetFactory home,int grid)
            {
                if(home==null || home!=f || grid<=0 || f.planet==null || f.entityPool==null || f.powerSystem==null ||
                    f.powerSystem.netPool==null || f.powerSystem.genPool==null || f.powerSystem.consumerPool==null ||
                    grid>=f.powerSystem.netCursor || f.powerSystem.netPool[grid]==null || f.transport==null ||
                    f.factoryStorage==null || GameMain.history==null || askedPower ||
                    GameMain.gameTick<restPower || !PlayerStock.Grown(f) || Revoked) return null;
                if(GameMain.gameTick>=marginAt || powerMain==0) LaunchMargin(GameMain.gameTick);
                if(powerMain!=grid) return null;
                var net=f.powerSystem.netPool[grid];
                if(net.id!=grid) return null;
                if(orderCause!=null && GameMain.gameTick<orderUntil)
                {
                    if(warming!=null) return warming=="Fusion" ? "fusion" : "thermal";
                    if(orderRows>=8) return null;
                    if((project=="fusion" || project=="thermal") && PlantKit(project=="fusion" ? 2211 : 2204)) return project;
                    if(stationKind!=null && PlantKit(stationKind=="fusion" ? 2211 : 2204)) return stationKind;
                }
                if(net.consumerRatio>=.97 && margin>=900000 && powerWait.Count==0) return null;
                if(ReadyChoice("fusion") && GameMain.history.TechUnlocked(1416) && OrderAllowed("Fusion") &&
                    !ColdFusion() && PlantKit(2211))
                {
                    double missing=RodGoal()-RodSupply();
                    if(missing<=0 ? LocalSupply(1802)>=32 :
                        PlayerStock.Options(f,1802).Any(e=>OpenTap(e.Entity) && e.Capacity>=missing) ||
                        !feeds.Contains(1802) && Boxes(1802).Any(b=>FactoryStock.BoxRate(f,b.Entity)>=missing)) return "fusion";
                }
                string key=HeatKey();
                return key!=null && ReadyChoice("thermal") && OrderAllowed(key) && HeatSource()>0 && PlantKit(2204) ? "thermal" : null;
            }
            internal void AskPower(int plant)
            {
                askedHeat=plant==2204;
                askedPower=true; PowerResult=0; marginAt=0; next=GameMain.gameTick;
                PowerTicket=GameMain.gameTick+1;
                if(orderCause!=null) { orderRows=0; orderUntil=GameMain.gameTick+432000; }
                if(orderCause!=null && (stationKind!=null || warming!=null || project=="fusion" || project=="thermal"))
                    PowerChoice(askedHeat ? "thermal" : "fusion","already building",powerNeed.Values.DefaultIfEmpty(900000L).Min());
            }
            internal void CancelPower()
            {
                PowerTicket=0;
                askedPower=false;
            }
            private void PowerChoice(string choice,string reason,long need)
            {
                stationKind=choice=="fusion" || choice=="thermal" ? choice : null;
                Log("power order cause="+(askedPower ? "asked" : orderCause)+" marginMW="+margin*.00006+" needMW="+need*.00006+
                    " choice="+choice+" reason="+reason);
            }
            private long LocalSupply(int item)
            {
                long held=PlayerStock.LocalSupply(f,item);
                foreach(var h in owned)
                {
                    if(h==null || h.storage==null || f.transport.GetStationComponent(h.id)!=h || PrivateItem(h,item)) continue;
                    foreach(var s in h.storage)
                        if(s.itemId==item && s.localLogic==ELogisticStorage.Supply)
                            held+=RemoteOreStation.Unreserved(s);
                }
                return held;
            }
            private bool SupplyFusion(long need,bool cold,long stock)
            {
                long now=GameMain.gameTick;
                stationKind="fusion";
                // Snapshot only the missing ingredients. Never hold a live row iterator over a yield.
                var dry=new Rates();
                var recipe=LDB.recipes.Select(41);
                if(recipe!=null)
                    foreach(var p in flows)
                    {
                        if(p.Value.Key!="Rod" || !Standing(p.Key)) continue;
                        for(int n=0;n<recipe.Items.Length;n++)
                        {
                            int id=recipe.Items[n];
                            if(dry.ContainsKey(id)) continue;
                            int slot=Array.FindIndex(p.Key.storage,slotEntry=>slotEntry.itemId==id);
                            if(slot<0 || PrivateSlot(p.Key,slot)) continue;
                            var s=p.Key.storage[slot];
                            if(s.count>=recipe.ItemCounts[n] || s.localOrder>0) continue;
                            long added;
                            if(addedAt.TryGetValue(id,out added) && now-added<7200) continue;
                            dry[id]=Math.Max(1,used.At(id));
                        }
                    }
                if(dry.Count>0)
                {
                    // Give an offered tower one delivery window. A still-empty buyer
                    // then needs another source even if the offer is still listed.
                    if(now<rodUntil && dry.Keys.All(id=>LocalSupply(id)>0)) return false;
                    return FuelOrder(need,dry);
                }
                if(rodUntil==0 && !PlayerStock.RodPending(f) && RodSupply()<RodGoal()-(cold ? RowBurn() : 0))
                    return FuelOrder(need);
                if(rodUntil==0)
                {
                    rodUntil=now+7200;
                    PowerChoice("fusion","waiting rods stock="+stock+" cold="+cold+" until="+rodUntil,need);
                }
                if(now>=rodUntil) RejectStation("fusion","ignition stock="+stock+" cold="+cold);
                return false;
            }
            private IEnumerable<int> FuelSteps(Need walk,Rates inputs)
            {
                foreach(int item in inputs.Keys)
                {
                    rodInput=item==1802 ? 0 : item;
                    foreach(int step in NeedItem(walk,item,item==1802 ? "Fusion" : "Rod",inputs,0)) yield return step;
                    if(walk.Done) yield break;
                }
            }
            private bool FuelOrder(long need)
            {
                var inputs=new Rates();
                inputs[1802]=RodGoal();
                return FuelOrder(need,inputs);
            }
            private bool FuelOrder(long need,Rates inputs,bool plants=false)
            {
                Catalogue();
                asking.Clear();
                plantOrder=plants;
                var walk=new Need();
                project="fusion"; name="Need"; start=GameMain.gameTick;
                return PlaceLater(FuelSteps(walk,inputs),()=>{
                    long now=GameMain.gameTick;
                    name=null;
                    if(walk.Pending || walk.Cooling && walk.Ends==null && walk.Order==null && walk.RodTower==0)
                    {
                        if(waitEnds==0) waitEnds=now+18000;
                        if(now<waitEnds)
                        {
                            project=null; rodInput=0; next=now+(walk.Pending ? 60 : 600);
                            // Waiting for a survey is no round of ordering parts.
                            if(plants) { plantRounds--; if(walk.Pending) plantUntil=0; }
                            return;
                        }
                    }
                    waitEnds=0;
                    // The missing link can be ingots from imported ore.
                    if(walk.Order!=null && walk.Order.Key=="Import" && PlayerStock.Grown(f)) imports.LandedSmelter(walk);
                    if(walk.Ends!=null || walk.Order!=null)
                    {
                        string key=walk.Order==null ? "belt" : walk.Order.Key;
                        PowerChoice("fusion","supply "+key+" item="+(rodInput==0 ? 1802 : rodInput),need);
                        growRods=true;
                        try
                        {
                            if(walk.Ends!=null ? ChooseTap(new TapQuote{Ends=walk.Ends},false) :
                                key=="Rod" ? PowerRow("Rod",41,2,41,2) : OrderBlock(walk.Order,null)) return;
                        }
                        finally { growRods=false; }
                    }
                    else if(walk.RodTower>0 && !walk.Pending && walk.Seen.Count==0)
                    {
                        project=null; rodInput=0;
                        if(rodUntil==0) rodUntil=now+7200;
                        PowerChoice("fusion","supply tower item="+walk.RodTower+" until="+rodUntil,need);
                        next=now+60;
                        return;
                    }
                    else if(!walk.Cooling) noRodRoute=true;
                    if(project!=null) { project=null; rodInput=0; RejectStation("fusion","rod supply"); }
                });
            }
            private int Turbines(long gap)
            {
                if(gap<=0) return 0;
                var item=LDB.items.Select(2203);
                long unit=item==null || item.prefabDesc==null ? 0 : (long)(f.planet.windStrength*(float)item.prefabDesc.genEnergyPerTick);
                // Five percent of the new firm capacity stays free too.
                return unit<=0 ? int.MaxValue : (int)Math.Ceiling(gap/(unit*.95));
            }
            private bool StationDelayed(string choice,string key,long now)
            {
                long until,since;
                Land site;
                return LostRow(key) || kitNeeds.ContainsKey(key) && postponed.TryGetValue(key,out since) && now-since>7200 ||
                    retryStation.TryGetValue(choice,out until) && until>now+7200 ||
                    cooldown.TryGetValue(key,out until) && until>now+7200 ||
                    feeds.Contains(6005) && plannerHold.TryGetValue(key,out until) && until>now+7200 ||
                    land.TryGetValue(key,out site) && site.Retry>now+7200;
            }
            private bool PowerOrder()
            {
                long now=GameMain.gameTick;
                if(f==null || f.powerSystem==null || f.powerSystem.netPool==null || f.powerSystem.genPool==null ||
                    f.powerSystem.consumerPool==null || f.entityPool==null || f.factoryStorage==null ||
                    f.transport==null || f.transport.stationPool==null || f.planet==null || GameMain.history==null) return false;
                LaunchMargin(now);
                if(WarmingUp(now))
                {
                    // The warming station itself takes one of the eight rows.
                    if(FusionHelps() && warming=="Fusion" && now<orderUntil && orderRows<7 && ReadyChoice("fusion") && ColdFusion(true))
                        return SupplyFusion(900000L,true,LocalSupply(1802));
                    return false;
                }
                if(PlayerStock.Grown(f) && HeatValve(false)) return true;
                long spare=margin;
                if(now<restPower || powerMain<=0 || powerMain>=f.powerSystem.netCursor) return false;
                var net=f.powerSystem.netPool[powerMain];
                if(net==null || net.id!=powerMain) { marginAt=0; return false; }
                foreach(string key in powerWait.ToArray())
                {
                    if(!powerNeed.ContainsKey(key)) powerWait.Remove(key);
                    else if(key=="ImportPower") imports.ReviewImportPower(now);
                    else PowerBlocked(key);
                }
                bool wait=powerWait.Count>0,shortGrid=SurfacePower.ShortAverage(net);
                // A failed retry can leave its old estimate after the wait was removed.
                long need=wait ? powerWait.Where(key=>powerNeed.ContainsKey(key)).Select(key=>powerNeed[key]).DefaultIfEmpty(900000L).Min() : 900000L;
                if(orderCause!=null && (orderRows>=8 || now>=orderUntil || spare*60>100000000 && !askedPower && !wait))
                {
                    bool limit=orderRows>=8 || now>=orderUntil;
                    orderCause=stationKind=null;
                    rodUntil=0;
                    if(limit)
                    {
                        restPower=now+36000;
                        if(askedPower) { askedPower=false; PowerResult=-1; }
                        Log("power order failed key=order reason=limit next="+restPower);
                        return false;
                    }
                    return false;
                }
                if(orderCause==null)
                {
                    if(!askedPower && !wait && !shortGrid && spare>=900000) return false;
                    orderCause=shortGrid ? "short" : wait ? "wait" : "low";
                    orderRows=0; orderUntil=now+432000; measuredOrder=false;
                }
                if(orderCause=="asked") orderCause=shortGrid ? "short" : wait ? "wait" : "low";
                if(!askedPower && now>=spareNews && net.consumerRatio>=.9999 && (wait || spare<900000))
                {
                    spareNews=now+36000;
                    CompanionNews.Tell("power.spare",0,powerMain);
                }
                var h=GameMain.history;
                bool fusion=h.TechUnlocked(1416) && h.ItemUnlocked(2211);
                if(PlayerStock.Grown(f) && HeatValve(true)) return true;
                string keyHeat=HeatKey();
                bool oilFirst=PlayerStock.Grown(f) && fusion && keyHeat!=null && ReadyChoice("thermal") &&
                    OrderAllowed(keyHeat) && OilHeatRoom() && (RodSupply()<RodGoal() || LocalSupply(1802)<32) && PlantKit(2204);
                if(fusion && FusionHelps() && !oilFirst && !(askedPower && askedHeat && ReadyChoice("thermal") && keyHeat!=null && HeatSource()>0) &&
                    ReadyChoice("fusion") && OrderAllowed("Fusion"))
                {
                    noRodRoute=false;
                    bool cold=ColdFusion();
                    long stock=LocalSupply(1802);
                    if(cold) return SupplyFusion(need,true,stock);
                    bool kit=PlantKit(2211);
                    if(kit && plantRounds>0) { plantRounds=0; rodUntil=0; }
                    var missing=kit || plantRounds>=6 ? null : PlantParts(2211);
                    if(!kit && (missing==null || missing.Count==0))
                    {
                        plantRounds=0;
                        RejectStation("fusion","no kit");
                    }
                    else if(!kit)
                    {
                        // One source at a time, and a minute for it to arrive.
                        stationKind="fusion";
                        if(now<plantUntil) return false;
                        plantUntil=now+3600;
                        plantRounds++;
                        return FuelOrder(need,missing,true);
                    }
                    else if(RodSupply()<RodGoal() || stock<32) return SupplyFusion(need,false,stock);
                    else
                    {
                        rodUntil=0;
                        PowerChoice("fusion","rods "+RodSupply()+"/"+RodGoal()+" stock="+stock,need);
                        project="fusion";
                        if(PowerRow("Fusion",0,8)) return true;
                        project=null; RejectStation("fusion","row unavailable");
                    }
                }
                int fuel=keyHeat!=null && h.ItemUnlocked(2204) ? HeatSource() : 0;
                if(fuel>0 && ReadyChoice("thermal") && OrderAllowed(keyHeat))
                {
                    if(PlantKit(2204))
                    {
                        heatFuel=fuel;
                        if(fuel==1114 && PlayerStock.Grown(f))
                        {
                            double rate;
                            Log("thermal oil row="+keyHeat+" fullOil="+StoppedOil(out rate)+" stoppedPM="+rate+
                                " committed="+used.At(1114)+" rodsShort="+oilFirst);
                        }
                        PowerChoice("thermal","fuel "+fuel,need);
                        project="thermal";
                        if(PowerRow(keyHeat,0,8)) return true;
                        project=null;
                    }
                    RejectStation("thermal","no kit or site");
                }
                if(ColdRelief() || FuelFirst(powerMain,spare)) return false;
                if(askedPower) { askedPower=false; PowerResult=-1; }
                while(windHistory.Count>0 && now-windHistory.Peek()>=648000) windHistory.Dequeue();
                int cap=(!fusion || noRodRoute) && fuel==0 ? 30 : wait ? 12 : 0;
                // No station can be built now. Look at the real draw before any turbine:
                // rows that fit into it go on, and turbines only close a real gap.
                long real=SurfacePower.MeasuredReserve(f,powerMain,spare);
                bool byMeasure=(!fusion || noRodRoute || StationDelayed("fusion","Fusion",now)) &&
                    (fuel==0 || StationDelayed("thermal",keyHeat,now));
                if(byMeasure && real>spare && real>=need)
                {
                    if(now>=measuredUntil)
                        Log("power order rows by measure needMW="+need*.00006+" realMW="+real*.00006+" honestMW="+spare*.00006+
                            " waiting="+string.Join(",",powerWait)+" fusionLost="+(fusion && LostRow("Fusion"))+
                            " heatLost="+(fuel>0 && LostRow(keyHeat))+" kits="+string.Join(",",kitNeeds.Keys));
                    measuredUntil=now+36000;
                }
                windCount=Turbines(need-real);
                long retry;
                bool delayed=retryStation.TryGetValue("fusion",out retry) && retry>now+36000;
                // Thirty turbines for a gap of fifteen hundred only cost time and land.
                partialWind=wait && (!fusion || noRodRoute || delayed) && windCount!=int.MaxValue &&
                    (!PlayerStock.Grown(f) || windCount<=60-windHistory.Count);
                if(partialWind) windCount=Math.Min(windCount,Math.Min(cap,60-windHistory.Count));
                if(windCount>0 && windCount<=cap && windHistory.Count+windCount<=60 &&
                    h.ItemUnlocked(2203) && ReadyChoice("wind") && OrderAllowed("Wind"))
                {
                    PowerChoice("wind","turbines "+windCount,need);
                    project="wind"; windCost=need;
                    name="Wind"; start=now; failures=0;
                    return QueryWind(QuotedGrid(),powerMain,new BuildPreview[0],f.entityPool[hub.entityId].pos,"wind retry",false);
                }
                if(now>=holdNews)
                {
                    holdNews=now+36000;
                    PowerChoice("hold","station unavailable turbines="+windCount+" cap="+cap+" recent="+windHistory.Count+
                        " measureAllowed="+byMeasure+" fusionDelayed="+delayed,need);
                }
                return false;
            }
            private bool PlanFusion()
            {
                if(!feeds.Contains(6005) && !ColdFusion()) return false;
                long now=GameMain.gameTick;
                long spare=LaunchMargin(now);
                if(holdUntil>0 && !Ignition)
                {
                    Log("fusion reserve expired tick="+now+" rods="+Available(1802)+" rows="+fusionRows.Count);
                    ReleaseRods("expired");
                }
                bool first=fusionRows.Count==0;
                bool urgent=spare<900000L;
                var h=GameMain.history;
                if(!ColdRelief() && h.TechUnlocked(1416) && h.ItemUnlocked(2211) && h.RecipeUnlocked(41) &&
                    (feeds.Contains(1802) || feeds.Contains(1205) && feeds.Contains(1107)))
                {
                    long rods=owned.Where(s=>s!=null && s.storage!=null && f.transport.GetStationComponent(s.id)==s)
                        .Sum(s=>s.storage.Where(t=>t.itemId==1802 && t.localLogic==ELogisticStorage.Supply)
                            .Sum(t=>(long)RemoteOreStation.Unreserved(t)));
                    bool fuel=feeds.Contains(1802);
                    double burn=FusionBurn();
                    bool expand=first || urgent && now-lastFusion>=10800 && burn<(GasIdle ? 5 : 3)*RowBurn();
                    double after=burn+(expand ? RowBurn() : 0);
                    double need=after+RocketRods(),rate=Supply(1802);
                    bool shortRods=!fuel || rate+.01<need;
                    bool addRod=shortRods && OrderAllowed("Rod") && (!fuel ||
                        (expand && !first || RodRoom()) &&
                        (!hungry.ContainsKey("Rod") || Available(1121)>=240 && hungry["Rod"].Missing==1121));
                    long d=Available(1121);
                    double liveD=Supply(1121)-blockedRates.At(1121);
                    bool convert=addRod && feeds.Contains(1121) && (d>=240 || liveD>used.At(1121) ||
                        liveD>0 && (!fuel || d>=60 || PowerBlocked("Deuterium")));
                    // Grow conversion first when D is on hand, even with
                    // ample power. Book its 450/min before adding a district.
                    if(convert)
                    {
                        Log("fusion rod request rows="+fusionRows.Count+" rods="+rods+" D="+d+" Dpm="+liveD+
                            "/"+(used.At(1121)+450)+" supply="+rate+"/"+need+" spareMW="+spare*.00006);
                        // The next district burns more than the rows make now.
                        // A full rod box says nothing about that.
                        growRods=expand && !first;
                        try { return PowerRow("Rod",41,2,41,2); }
                        finally { growRods=false; }
                    }
                    if((!first || !fuel || rods<32 && d<240) && (addRod || fuel && (urgent || fusionRows.Count>0)) &&
                        FusionDeuteriumDue()) return PowerRow("Deuterium",40,2);
                    // Independent of the buffered rods, the next district
                    // must have a sustainable D route after strange matter.
                    double dNeed=Math.Max(0,used.At(1121)-10*made.At(1802))+10*need;
                    if(fuel && expand && !shortRods && (first || liveD+.01>=dNeed && !ColdFusion()))
                    {
                        long alloy=KitStock(1107)+imports.AlloyReserve(),rings=KitStock(1205),tubes=KitStock(1124)+TubeStock();
                        bool kit=alloy>=116 && rings>=100 && tubes>=64 && KitStock(1303)>=52 && KitStock(Planetary)>=1;
                        int ignition=first ? 32 : 32+(int)Math.Ceiling(2*burn);
                        bool ready=kit && rods>=ignition && rate-blockedRates.At(1802)+.01>=need &&
                            OrderAllowed("Fusion");
                        // With this many rods the new plants light up while the rockets go on drawing.
                        bool plenty=(kit || !first) && rods>=ignition+RocketAppetite();
                        // A later row waits for rods only. Closing the rockets brings it no alloy.
                        bool gather=now>=holdAgain && feeds.Contains(1124) && feeds.Contains(1303) &&
                            (kits!=null || Available(Planetary)>0) &&
                            (first || rods<ignition && alloy>=116 && rings>=100 && tubes>=64);
                        if(plenty) ReleaseRods("stock");
                        else if((SwitchAllowed("Launch inlet") || ready && !PausedJob("Launch inlet")) &&
                            (ready || Ignition || gather))
                        {
                            HoldIgnition(rods,tubes,alloy,rings);
                            if(ReviewInlets()) return true;
                        }
                        if(ready && (plenty || !RocketDrawing()))
                        {
                            Log("fusion request spareMW="+(spare*.00006).ToString("0.0")+" rods="+rods+
                                " rows="+fusionRows.Count+" tubes="+tubes+" alloy="+alloy+" rings="+rings+
                                " need="+need+" supply="+rate+" burnAfter="+after+" ignition="+ignition+
                                " Dpm="+liveD+"/"+dNeed);
                            return PowerRow("Fusion",0,8);
                        }
                    }
                }
                if((spare<300000L || spare<500000L && powerWait.Contains("Deuterium") || ColdRelief()) && (WindSpent || ColdFusion()) &&
                    h.ItemUnlocked(2204) && Available(1120)>=3500 &&
                    (!DryInput(1120) || imports.LandingStock>=3500))
                {
                    latched.Add("relief");
                    // The opening closed Heat's inlet when study started.
                    // Give those paid burners a chance before buying another row.
                    if(trimmed && Standing(heater) && heater.storage.Any(s=>s.itemId==1120 && s.localLogic==ELogisticStorage.None))
                    {
                        var pair=new KeyValuePair<StationComponent,int>(heater,1120);
                        if(!launchInlets.Contains(pair))
                        {
                            launchInlets.Add(pair); inletModes[pair]=(int)ELogisticStorage.None;
                            Log("thermal reuse id="+heater.id+" H="+Available(1120)+" spareMW="+spare*.00006);
                        }
                        nextInletCheck=0;
                        if(ReviewInlets()) return true;
                    }
                    string key=installed.Contains("Heat") ? "Heat2" : "Heat";
                    if(!installed.Contains(key) && OrderAllowed(key))
                    {
                        Log("thermal relief row="+key+" H="+Available(1120)+" spareMW="+spare*.00006);
                        return PowerRow(key,0,8);
                    }
                }
                return false;
            }
            // Lower bound on physical landings over the last completed ten
            // minutes. A full station suppresses this rate even with idle ships.
            internal double LandedOrePerMinute(int ore)
            {
                return Safe() ? imports.Landed(ore) : 0;
            }

            // This is part of the block queue. Only Turn can start work, so
            // home construction and paid remote work are mutually exclusive.
            internal int ExpeditionReserve(int item,int held) { return imports.Kept(item,held); }
            internal bool IndependentMine { get { return imports.Independent; } }
            internal bool LandingKit { get { return name=="Landing" && imports.YoungLanding; } }
            private sealed class ImportScale
            {
                private readonly BlockWorks b;
                private readonly List<StationComponent> landings=new List<StationComponent>();
                private readonly HashSet<RemoteIndustry.Claim> visited=new HashSet<RemoteIndustry.Claim>();
                // A walk can stop at either ingot before it reaches an ore buyer.
                private sealed class Shortage
                {
                    internal readonly int Item;
                    internal long Lost,Next,Drain;
                    internal int Changes,Gid,Slot,Old,SkipGid,SkipSlot,Tries,Evidence;
                    internal bool Had,Moved,StartSupply;
                    internal StationComponent Port;
                    internal string Wait;
                    internal long Since,Retry,Report,Arrival,Stopped;
                    internal long Early,Stock,ClearSince;
                    internal double Hours;
                    internal bool Supplied,AlternateSupply;
                    internal int Failures,Pauses,Last,Inbound;
                    internal int GasGid,GasDock,GasShip,GasFrom;
                    internal long GasSince,GasRoute;
                    internal bool GasHeld;
                    internal int FleetAway,FleetRun;
                    internal long FleetUntil;
                    internal Queue<int> OreSamples;
                    internal readonly Dictionary<int,long> DirectEmpty=new Dictionary<int,long>();
                    internal long SampleAt;
                    internal int SampleGid,ShipTicks,FleetTicks;
                    internal bool Received,Watching;
                    internal bool LimitTold;
                    internal readonly Queue<KeyValuePair<long,long>> Past=new Queue<KeyValuePair<long,long>>();
                    internal string Reason;
                    internal Shortage(int item) { Item=item; }
                }
                private readonly Shortage[] shortages={new Shortage(1004),new Shortage(1003),new Shortage(1120)};
                private Shortage moving;
                private StationComponent targetPort;
                private int targetSlot,targetItem;
                private RemoteProject courier;
                private long fetchAfter,nextLanding,keepUntil;
                private int expeditionOre,quoteShips,quoteTowers;
                private bool reliefTrip;
                private int fetchTries;
                private bool reserve,risk,fetchDue,fetchTold,reserveTold,recoveryDue;
                private Shortage quotingLanding;
                private long mineGuard;
                private readonly Dictionary<int,int> landingKeep=new Dictionary<int,int>();
                internal bool YoungLanding
                {
                    get { return (shortages[0].Lost>0 || shortages[1].Lost>0 || shortages[2].Lost>0) && !PlayerStock.Grown(b.f); }
                }

                internal void Replaced(int item)
                {
                    foreach(var q in shortages)
                        if(q.Item==item)
                        {
                            q.Changes=Math.Min(2,q.Changes+1); q.Had=true; ChangePort(q,null);
                            if(item==1004) risk=true;
                        }
                }
                private bool Ours(StationComponent h)
                {
                    return h!=null && h.isStellar && !h.isCollector && !h.isVeinCollector && b.Standing(h) &&
                        !FactoryStock.Foreign(b.f,h.entityId) && StationFeed.Live(b.f,h,h.id,h.gid,h.entityId);
                }
                private IEnumerable<StationComponent> Ports()
                {
                    if(Ours(b.hub)) yield return b.hub;
                    foreach(var h in b.owned)
                        if(h!=b.hub && Ours(h)) yield return h;
                }
                private int DemandSlot(StationComponent h,int item)
                {
                    if(h==null || h.storage==null) return -1;
                    for(int i=0;i<h.storage.Length;i++)
                    {
                        var s=h.storage[i];
                        if(s.itemId==item && s.max>0 && s.remoteLogic==ELogisticStorage.Demand &&
                            !b.PrivateSlot(h,i)) return i;
                    }
                    return -1;
                }
                // Sample the component pools in slices. Shelf and tower quotes already
                // exclude private stock and apply the player's surplus policy.
                private IEnumerator<int> sourceSurvey;
                private static bool WorkingPower(PlanetFactory f,int id)
                {
                    var ps=f==null ? null : f.powerSystem;
                    if(ps==null || ps.consumerPool==null || ps.networkServes==null || id<=0 ||
                        id>=ps.consumerCursor || id>=ps.consumerPool.Length || ps.consumerPool[id].id!=id) return false;
                    int net=ps.consumerPool[id].networkId;
                    return net>0 && net<ps.netCursor && net<ps.networkServes.Length && ps.networkServes[net]>=.1f;
                }
                private IEnumerable<int> SurveySupply()
                {
                    var f=b.f;
                    if(f==null || b.actor==null || b.actor.package==null) yield break;
                    var sys=f.factorySystem;
                    var tr=f.transport;
                    if(sys==null || sys.assemblerPool==null || sys.minerPool==null || tr==null || tr.stationPool==null) yield break;
                    bool ti=false,si=false;
                    int end=Math.Min(sys.assemblerCursor,sys.assemblerPool.Length);
                    for(int i=1;i<end && !(ti && si);i++)
                    {
                        if(i%96==0) yield return 0;
                        if(sys.assemblerPool==null || i>=sys.assemblerPool.Length) yield break;
                        var m=sys.assemblerPool[i];
                        if(m.id!=i || m.recipeId!=65 && m.recipeId!=59 ||
                            !m.replicating && (m.produced==null || m.produced.Length==0 || m.produced[0]<50) ||
                            !WorkingPower(f,m.pcId)) continue;
                        if(!m.replicating && (m.recipeId==65 ? !ti : !si) && (m.recipeId==65 ? shortages[0] : shortages[1]).Early!=0)
                            Note("smelter stocked recipe="+m.recipeId+" output="+m.produced[0]);
                        if(m.recipeId==65) ti=true; else si=true;
                    }
                    if(sys.minerPool==null) yield break;
                    end=Math.Min(sys.minerCursor,sys.minerPool.Length);
                    for(int i=1;i<end && !(ti && si);i++)
                    {
                        if(i%64==0) yield return 0;
                        if(sys.minerPool==null || i>=sys.minerPool.Length) yield break;
                        var m=sys.minerPool[i];
                        if(m.id!=i || m.type!=EMinerType.Vein || m.veins==null || m.veinCount<=0 || m.veins.Length==0 ||
                            m.workstate!=EWorkState.Running || m.productCount>=50 || !WorkingPower(f,m.pcId)) continue;
                        int v=m.veins[0];
                        if(v<=0 || v>=f.veinCursor || f.veinPool==null || v>=f.veinPool.Length ||
                            f.veinPool[v].id!=v || f.veinPool[v].amount<=0) continue;
                        if(f.veinPool[v].productId==1004) ti=true;
                        if(f.veinPool[v].productId==1003) si=true;
                    }
                    if(tr.stationPool==null) yield break;
                    end=Math.Min(tr.stationCursor,tr.stationPool.Length);
                    for(int i=1;i<end && !(ti && si);i++)
                    {
                        if(i%48==0) yield return 0;
                        if(tr.stationPool==null || i>=tr.stationPool.Length) yield break;
                        var h=tr.stationPool[i];
                        if(h==null || h.id!=i || !h.isStellar || h.storage==null) continue;
                        foreach(var s in h.storage)
                        {
                            if(s.remoteOrder<=0 || s.remoteLogic!=ELogisticStorage.Demand) continue;
                            if(s.itemId==1004 || s.itemId==1106) ti=true;
                            if(s.itemId==1003 || s.itemId==1105) si=true;
                        }
                    }
                    if(f==b.f && f.factorySystem==sys && f.transport==tr)
                    {
                        CheckDraw(shortages[0],ti);
                        CheckDraw(shortages[1],si);
                    }
                }
                private void CheckDraw(Shortage q,bool supplied)
                {
                    int bar=q.Item+102;
                    double draw=b.used.At(bar);
                    q.Supplied=supplied || PlayerStock.Delivered(b.f,bar)>0 || PlayerStock.Delivered(b.f,q.Item)>0;
                    q.Stock=b.KitStock(bar);
                    q.Hours=draw>0 ? q.Stock/(60*draw) : double.PositiveInfinity;
                    double lost=Sinking(q);
                    var first=q.Past.Peek();
                    long span=GameMain.gameTick-first.Key;
                    if(q.Early!=0 && span<36000) return; // Rebuild the history after loading.
                    if(q.Supplied)
                    {
                        // Our own ingot slots hold ten minutes. A full one, or rows that
                        // make at least the draw, end the alarm without a big stock.
                        // One full tower of the player says nothing while the piles
                        // shrink: 300 ingots once hid the loss of 13,000.
                        bool flows=b.Flowing(bar)+.01>=b.Drawing(bar),falling=false;
                        if(lost>0 && q.Stock<180*lost)
                        {
                            var middle=q.Past.OrderBy(p=>Math.Abs(p.Key-first.Key-span/2)).First();
                            falling=first.Value>middle.Value && middle.Value>q.Stock;
                        }
                        falling|=!flows && Racing(q);
                        bool covered=lost<=0 && flows || b.OwnFull(bar) && (q.Early==0 ? !falling : lost<=0) ||
                            q.Early==0 && !falling && q.Stock>=10*draw && PlayerStock.Stocked(b.f,bar) && PlayerStock.Spare(b.f,bar)>=0;
                        bool low=!covered && (falling || lost>=0 && draw>0 && q.Stock<10*draw);
                        if(q.Early==0 ? !low : falling || !covered && (q.Stock<240*Math.Max(0,lost) || q.Stock<20*draw)) return;
                        q.Early=q.Early==0 ? GameMain.gameTick : 0;
                        Note((q.Early!=0 ? "stock sinking" : "stock steady")+" item="+bar+" stock="+q.Stock+" perMinute="+
                            lost.ToString("0",System.Globalization.CultureInfo.InvariantCulture));
                        return;
                    }
                    if(q.Stock>=4000 && q.Hours>=3) q.Early=0;
                    else if(q.Early==0) q.Early=GameMain.gameTick;
                }
                // Less than an hour is left at the pace of the last ten minutes.
                private static bool Racing(Shortage q)
                {
                    long now=GameMain.gameTick;
                    var old=q.Past.LastOrDefault(p=>now-p.Key>=36000);
                    if(old.Key==0) return false;
                    double pace=(old.Value-q.Stock)*3600.0/(now-old.Key);
                    return pace>0 && q.Stock<60*pace &&
                        q.Past.Where(p=>p.Key>old.Key).All(p=>p.Value<=old.Value && p.Value>=q.Stock);
                }
                // Ingots lost per minute over the last half hour, zero with less than ten minutes of readings.
                private static double Sinking(Shortage q)
                {
                    long now=GameMain.gameTick;
                    var past=q.Past;
                    if(past.Count>0 && now<past.Peek().Key) past.Clear();
                    while(past.Count>0 && now-past.Peek().Key>126000) past.Dequeue();
                    if(past.Count==0 || now-past.Last().Key>=18000) past.Enqueue(new KeyValuePair<long,long>(now,q.Stock));
                    long span=now-past.Peek().Key;
                    return span<36000 ? 0 : (past.Peek().Value-q.Stock)*3600.0/span;
                }
                private static long Since(Shortage q)
                {
                    return q.Early==0 || q.Since!=0 && q.Since<q.Early ? q.Since : q.Early;
                }
                private static string StockLog(Shortage q)
                {
                    return "shortage item="+q.Item+" stock="+q.Stock+" hours="+
                        q.Hours.ToString("0.00",System.Globalization.CultureInfo.InvariantCulture);
                }
                private const string SlotChanged="광석 수입 칸 설정 변경";
                internal bool DisabledOreSlot(StationComponent h,int i)
                {
                    var s=h.storage[i];
                    if(s.itemId!=1003 && s.itemId!=1004 || b.PrivateSlot(h,i) || !PlayerStock.Grown(b.f) ||
                        s.max>0 && s.remoteLogic==ELogisticStorage.Demand && s.localLogic==ELogisticStorage.Supply) return false;
                    var q=s.itemId==1004 ? shortages[0] : shortages[1];
                    int[] prior;
                    int at=7+i*5;
                    return h==b.hub && (b.hubReady || q.Had || s.max<=0) || h==q.Port ||
                        q.Had && landings.Contains(h) || b.settings.TryGetValue(h,out prior) && prior!=null &&
                        prior.Length>at+3 && prior[at]==s.itemId && prior[at+3]==(int)ELogisticStorage.Demand;
                }
                private bool DisabledOre(Shortage q)
                {
                    if(q.Item==1120 || !PlayerStock.Grown(b.f) || Inlet(q.Item)) return false;
                    foreach(var h in Ports())
                        for(int i=0;i<h.storage.Length;i++)
                            if(h.storage[i].itemId==q.Item && DisabledOreSlot(h,i)) return true;
                    return false;
                }
                private bool RespectSlot(Shortage q)
                {
                    if(!DisabledOre(q))
                    {
                        if(q.Wait==SlotChanged) { q.Wait=null; q.Next=q.Retry=0; }
                        return false;
                    }
                    if(q.Wait!=SlotChanged) Log("landing waits item="+q.Item+" reason="+SlotChanged);
                    q.Had=true; ChangePort(q,null); q.Lost=q.Drain=0; q.Wait=SlotChanged;
                    if(q.Item==1004) { expeditionOre=0; keepUntil=0; }
                    return true;
                }
                private void ImportPower()
                {
                    if(!PlayerStock.Grown(b.f)) return;
                    b.powerNeed["ImportPower"]=LandingCost;
                    if(b.powerWait.Add("ImportPower"))
                    {
                        b.powerReview["ImportPower"]=GameMain.gameTick+216000;
                        Log("power hold key=ImportPower needMW="+LandingCost*.00006+" grid="+b.powerMain);
                    }
                }
                private long LandingCost
                {
                    get { return ImportStationPower.MinimumCharge(LDB.items.Select(Stellar).prefabDesc)+b.PowerReserve("Landing"); }
                }
                // RowSteps sites a new Landing on the main grid. An existing fleet adds no new station load.
                private bool LandingPower
                {
                    get { return PlayerStock.Grown(b.f) ? b.RowMargin(GameMain.gameTick)>=LandingCost : HomePower; }
                }
                internal void ReviewImportPower(long now)
                {
                    const string key="ImportPower";
                    if(!b.powerWait.Contains(key)) return;
                    long until;
                    if(!b.powerReview.TryGetValue(key,out until)) b.powerReview[key]=until=now+216000;
                    bool dry=shortages.Any(q=>q.Lost!=0 && q.Wait=="성간 물류 기지 전력 부족" ||
                        q.Wait!=SlotChanged && Since(q)!=0 && q.Reason=="수입 기지 전력 부족");
                    if(dry && now<until && (b.marginAt<=now || b.RowMargin(now)<LandingCost)) return;
                    b.powerWait.Remove(key); b.powerNeed.Remove(key); b.powerReview.Remove(key);
                    foreach(var q in shortages)
                    {
                        if(q.Reason=="수입 기지 전력 부족") { q.Retry=0; q.Pauses=0; q.Reason=null; }
                        if(q.Wait=="성간 물류 기지 전력 부족") { q.Next=q.Retry=0; q.Wait=null; q.Pauses=0; }
                    }
                    Log("power released key=ImportPower reason="+(!dry ? "supplied" : now<until ? "restored" :
                        "expired")+" grid="+b.powerMain+" marginMW="+b.margin*.00006);
                }
                private void ChangePort(Shortage q,StationComponent h)
                {
                    if(q.Port!=h && PlayerStock.Grown(b.f))
                    {
                        Note("landing switch item="+q.Item+" from="+Id(q.Port)+" to="+Id(h));
                        q.Watching=q.Received=false; q.Last=q.Inbound=0; q.Arrival=0;
                        q.OreSamples=null; q.FleetUntil=0; q.FleetRun=q.FleetAway=0;
                    }
                    q.Port=h;
                }
                private void CheckLandings(long now)
                {
                    if(b.f==null || b.f.transport==null || b.f.planet==null || b.f.planet.star==null ||
                        b.actor==null || b.actor.package==null) return;
                    foreach(var q in shortages)
                    {
                        bool hydrogen=q.Item==1120;
                        // Keep recovery state intact if the player supplies the item another way.
                        q.AlternateSupply=(q.Wait!=null || q.Lost!=0 || q.Moved) &&
                            (PlayerStock.Delivered(b.f,q.Item)>0 || !hydrogen && PlayerStock.Delivered(b.f,q.Item+102)>0 ||
                            !b.DryInput(q.Item) && b.Served(q.Item,1));
                        if(!hydrogen && !q.Had && !q.StartSupply && PlayerStock.StartOre(b.f,q.Item))
                        {
                            q.StartSupply=true;
                            Note("landing initial supply item="+q.Item);
                        }
                        if(RespectSlot(q)) continue;
                        var h=hydrogen ? gasPort : q.Moved && PlayerStock.Grown(b.f) ? OrePort(q) : b.hub;
                        if(!Ours(h) || DemandSlot(h,q.Item)<0)
                        {
                            if(!q.Had && !q.StartSupply && !(hydrogen ? gas.Receipts.Count>0 || gasSlot>=0 ||
                                q.Since>0 && b.used.At(1120)>0 && b.DryInput(1120) && RemoteGas.Installed(b.f.planet)>0 :
                                b.parent.owner.SitesFor(q.Item).Any(c=>c.Station>0) ||
                                b.used.At(q.Item)>0 && b.DryInput(q.Item))) continue;
                            h=Ports().FirstOrDefault(x=>DemandSlot(x,q.Item)>=0);
                            if(h==null && !q.Had && q.StartSupply) continue;
                        }
                        if(h!=null)
                        {
                            q.Had=true;
                            if(q.Lost>0 || q.Moved || q.Changes>0 || (hydrogen ? h==secondGas : h!=b.hub) && PlayerStock.Grown(b.f))
                            {
                                if(q.Lost>0) { q.Next=0; q.Wait=null; }
                                if(hydrogen && !Receiver() && h.includeOrbitCollector && b.parent.owner.Owns(b.f.planet,h))
                                { gasPort=h; gasSlot=DemandSlot(h,1120); }
                                if(hydrogen && h==secondGas && h==gasPort && PlayerStock.Grown(b.f))
                                { secondGas=null; secondSlot=-1; }
                                ChangePort(q,h); q.Moved=true; q.Lost=q.Drain=0;
                                if(Ships(h)>0) { q.Wait=null; q.Tries=q.Evidence=0; }
                            }
                            if(!hydrogen && PlayerStock.Grown(b.f)) SampleOre(q,now);
                            continue;
                        }
                        ChangePort(q,null);
                        if(q.Lost!=0) continue;
                        q.Had=true; q.Lost=now; q.Next=now+36000; q.Tries=q.Evidence=q.SkipGid=0;
                        Log("landing lost item="+q.Item+" since="+now+" private="+q.Changes);
                        if(!hydrogen && !PlayerStock.Grown(b.f))
                        {
                            q.Next=now;
                            RecycleImport(now);
                        }
                    }
                    if(!risk) risk=shortages[0].Lost>0 || shortages[0].Changes>0 ||
                        shortages[0].Since>0 && now-shortages[0].Since>=36000 ||
                        b.losses.Any(l=>l.S[0]=="Import" || l.S[0]=="Import2" || l.S[0]=="Import3" ||
                            l.S[0]=="Import4" || MoreSmelters.Contains(l.S[0]) && l.I[1]==1106) ||
                        b.suspended.Keys.Any(l=>l.Get("feeds")!=null && l.Get("feeds").I.Contains(1106));
                    if(PlayerStock.Grown(b.f))
                    {
                        // A pre-upgrade import hold shared the mine row's key. Keep its failure cooldown.
                        long old;
                        if(b.powerNeed.TryGetValue("MineFleet",out old) && old==2500000 && b.powerWait.Remove("MineFleet"))
                        {
                            b.powerNeed.Remove("MineFleet"); b.powerReview.Remove("MineFleet");
                            Log("power hold migrated key=MineFleet");
                            ImportPower();
                        }
                        ReviewImportPower(now);
                    }
                    if(risk || YoungLanding || landingKeep.Count>0) CheckReserve(now);
                    recoveryDue=fetchDue || shortages.Any(q=>q.Lost>0 || q.Moved && q.Port!=null && Ships(q.Port)==0);
                }
                // YieldSlot already forgot the hub's production, even for a suspended row.
                // The paid parts still point to that exact receipt, never to its replacement.
                private void RecycleImport(long now)
                {
                    List<int> ids;
                    if(!Ours(b.hub) || b.privateHubSlots.Count==0 || !b.hardware.TryGetValue(b.hub.id,out ids)) return;
                    var loss=b.losses.LastOrDefault(l=>l.S[0]=="Import");
                    if(loss==null || loss.Get("given")!=null) return;
                    var left=ids.Where(id=>{
                        BlockRecord line;
                        return id!=b.hub.entityId && b.Marked(id) && b.partLines.TryGetValue(id,out line) &&
                            line.I[0]==b.hub.id && line.S[0]=="Import" && !b.lines.Contains(line) &&
                            b.f.entityPool[id].stationId==0;
                    }).ToArray();
                    if(left.Length>0) b.QueueRemoval("Import",left,now);
                }
                // Price one receiver and one ship together. Credit finished parts first.
                // When testing another order, reserve only the receiver's share of the stock.
                private int LandingOre(int bases,int towers,int ships,bool keep)
                {
                    if(b.pricing!=null) b.pricing.Counts.Clear();
                    landingKeep.Clear();
                    Func<int,int,int> missing=(item,n)=>{
                        if(n<=0) return 0;
                        long stock=b.KitStock(item);
                        if(!b.ImportAccess && b.Standing(b.importBank) && !b.PrivateItem(b.importBank,item))
                            stock+=b.importBank.storage.Where(s=>s.itemId==item && s.localLogic==ELogisticStorage.Demand)
                                .Sum(s=>RemoteOreStation.Unreserved(s));
                        int paid=(int)Math.Min(n,stock);
                        if(keep) landingKeep[item]=Math.Min(paid,RemoteIndustry.Spendable(b.actor,item));
                        return n-paid;
                    };
                    int build=missing(Stellar,1+towers),make=missing(5002,1+ships);
                    int pads=missing(Planetary,build+bases),boosters=missing(1406,2*make);
                    int alloy=missing(1107,40*build+10*make+5*boosters);
                    int bars=missing(1106,40*pads+4*((alloy+3)/4));
                    int ore=missing(1004,2*bars);
                    if(b.pricing!=null) b.pricing.Counts.Clear();
                    return ore;
                }
                internal bool SpareLanding(int bases,int towers,int ships)
                {
                    if(!YoungLanding) return true;
                    int combined=LandingOre(bases,towers,ships,false);
                    return combined<=LandingOre(0,0,0,true);
                }
                private void CheckReserve(long now)
                {
                    if(YoungLanding)
                    {
                        fetchDue=LandingOre(0,0,0,true)>0;
                        if(fetchDue && fetchAfter==0) fetchAfter=now+36000;
                        return;
                    }
                    if(landingKeep.Count>0)
                    {
                        landingKeep.Clear();
                        fetchDue=false;
                        if(!risk) return;
                    }
                    bool working=b.lines.Any(l=>l.Get("feeds")!=null && l.Get("feeds").I.Contains(1106) &&
                        !b.suspended.ContainsKey(l) && !b.LostRow(l.S[0]) && OreAt(b.Station(l.I[0])));
                    bool grown=PlayerStock.Grown(b.f);
                    bool need=Since(shortages[0])!=0 || shortages[0].Lost!=0;
                    if(grown && !need) ReleaseOre(now);
                    bool relief=expeditionOre>0 && !shortages[0].Supplied && need && grown;
                    if(working && !reserve && !relief) { fetchDue=false; return; }
                    long bars=b.KitStock(1106),towers=b.KitStock(Planetary);
                    bool other=PlayerStock.Delivered(b.f,1106)>0 || PlayerStock.Delivered(b.f,Planetary)>0 ||
                        PlayerStock.ShelfCount(b.f,1106)>=40 || PlayerStock.ShelfCount(b.f,Planetary)>0;
                    bool hold=!other && !working && bars<=400;
                    if(hold!=reserve)
                    {
                        reserve=hold; reserveTold=false;
                        Log("titanium reserve "+(hold ? "on" : "off")+" cause="+
                            (other ? "delivery" : working ? "smelting" : bars>400 ? "stock" : "no feed")+
                            " stock1106="+bars+" stock2103="+towers+" held="+(b.LostRow("Import") ? "Import" : "-"));
                    }
                    if(!hold && !relief && now>=keepUntil) { fetchTries=0; fetchAfter=0; }
                    fetchDue=relief || (!grown || !need && shortages[0].Wait!=SlotChanged) && hold &&
                        towers==0 && bars<40 && now>=keepUntil && b.KitStock(1004)<2*(40-bars);
                    if(!fetchDue) { if(fetchTries==0) fetchAfter=0; return; }
                    if(fetchAfter!=0) return;
                    fetchAfter=now+36000;
                }
                private void ReleaseOre(long now)
                {
                    if(keepUntil>now) Note("lifeline reserve released shortage ended");
                    keepUntil=0; expeditionOre=0;
                }
                private bool OreAt(StationComponent h)
                {
                    return b.Standing(h) && b.SlotCount(h,1004)>0;
                }
                internal bool Protect(Dictionary<int,int> kit)
                {
                    if(YoungLanding ? b.name=="Landing" :
                        !risk || b.name=="Import" || b.row!=null && b.row.Products.ContainsKey(1106) ||
                        b.taps!=null && b.taps.Any(p=>p.Key==1004 || p.Key==1106 || p.Key==Planetary) ||
                        b.name=="Landing" && moving==shortages[0]) return false;
                    int bases,stellar;
                    kit.TryGetValue(Planetary,out bases); kit.TryGetValue(Stellar,out stellar);
                    return GuardTower(b.name,bases,stellar);
                }
                private bool GuardTower(string key,int bases,int stellar)
                {
                    if(bases+stellar==0) return false;
                    if(YoungLanding)
                    {
                        if(SpareLanding(bases,stellar,IsRow(key) ? RowShips : 0)) return false;
                    }
                    else
                    {
                        if(!risk) return false;
                        long need=bases+Math.Max(0,stellar-b.KitStock(Stellar));
                        if(need==0) return false;
                        CheckReserve(GameMain.gameTick);
                        if(!reserve || b.KitStock(Planetary)+b.KitStock(1106)/40>need) return false;
                    }
                    Log("rows wait row="+key+" cause=titanium reserve");
                    if(!reserveTold) { CompanionNews.Tell("import.reserve",1106); reserveTold=true; }
                    b.cooldown[key]=GameMain.gameTick+36000;
                    if(key=="MineFleet") mineGuard=b.cooldown[key];
                    return true;
                }
                private bool Unused(StationComponent h,int i)
                {
                    var s=h.storage[i];
                    int id=s.itemId;
                    int[] prior;
                    int at=7+5*i;
                    if(id<=0 || id==1003 || id==1004 || h==b.importBank || h==b.depot || h==b.colliderBank || h==b.tubeBank ||
                        s.keepMode!=0 || s.localOrder!=0 || s.remoteOrder!=0 ||
                        s.remoteLogic!=ELogisticStorage.None || b.PrivateSlot(h,i) || b.retryPads.ContainsValue(h) ||
                        !b.settings.TryGetValue(h,out prior) || prior.Length<=at+4 ||
                        prior[at]!=id || prior[at+1]!=s.max || prior[at+2]!=(int)s.localLogic ||
                        prior[at+3]!=(int)s.remoteLogic || prior[at+4]!=s.keepMode ||
                        h.storage.Count(x=>x.itemId==id)!=1) return false;
                    if(StationFeed.HasActive(h,id) || h.slots.Any(p=>p.beltId>0 && (p.storageIdx==i+1 || p.storageIdx==0))) return false;
                    Flow flow;
                    if(b.flows.TryGetValue(h,out flow) && (flow.In.Contains(id) || flow.Out.Contains(id))) return false;
                    return !b.lines.Any(l=>l.I[0]==h.id && l.Children.Any(a=>
                        (a.Key=="feeds" || a.Key=="made" || a.Key=="used" || a.Key=="tap") && a.I.Contains(id)));
                }
                private void Delay(Shortage q,string why,long pause=36000)
                {
                    q.Wait=why;
                    q.Next=GameMain.gameTick+pause;
                    Log("landing waits item="+q.Item+" reason="+why+" next="+q.Next);
                }
                // Check for new options hourly. After six unchanged checks try the ground again.
                private bool AnotherAttempt(Shortage q)
                {
                    if(q.Tries<3) return true;
                    int options=1;
                    if(b.KitStock(5002)>0) options|=2;
                    if(b.KitStock(Stellar)>0) options|=4;
                    if(LandingPower) options|=8;
                    if(q.Changes<2 && Ports().Any(h=>Serviced(b.f,h) && FreeSlot(h)>=0)) options|=16;
                    bool changed=q.Evidence!=0 && (options & ~q.Evidence)!=0;
                    q.Evidence=options;
                    if(changed) { q.Tries=0; return true; }
                    if(q.Tries>=9)
                    {
                        q.Tries=2; q.Evidence=0;
                        Log("landing retry item="+q.Item+" reason=timed review");
                        return true;
                    }
                    q.Tries++;
                    Delay(q,"수입 기지 재확인 대기",216000);
                    return false;
                }
                private string LandingShortfall()
                {
                    int make=InStock(5002)>0 ? 0 : 1,build=InStock(Stellar)>0 ? 0 : 1;
                    int bases=build>0 && InStock(Planetary)==0 ? 1 : 0;
                    int boosters=Math.Max(0,2*make-(int)InStock(1406));
                    int part=InStock(1106)<40*bases ? 1106 : InStock(1103)<40*bases ? 1103 :
                        InStock(1206)<20*(build+bases) ? 1206 : InStock(1303)<10*make+40*bases ? 1303 :
                        InStock(1204)<5*boosters ? 1204 : 1107;
                    return "성간 물류 기지 · "+LayoutPlanner.ItemName(part)+" 부족";
                }
                private bool Visit(Shortage q,StationComponent h,int slot)
                {
                    moving=q; targetPort=h; targetSlot=slot; targetItem=h.storage[slot].itemId;
                    // Staff a bare slot before clearing Lost, while the courier can still pay for a ship.
                    if(YoungLanding && Ships(h)==0)
                    {
                        berth=h; b.fleetTarget=1;
                        b.name="ImportShips"; b.start=GameMain.gameTick;
                        Log("landing kit item="+q.Item+" towers=0 ships=1 gid="+h.gid);
                        b.Start(new AutoBuilder(new Dictionary<int,int>{{5002,1}},b.name,FactoryStock.In(b.f)),"fleet");
                        return true;
                    }
                    b.name="LandingSlot"; b.start=GameMain.gameTick; b.phase="gas inlet";
                    return true;
                }
                private bool ImportAllowed(Shortage q,string key)
                {
                    if(!reserve || q.Item!=1004 || YoungLanding) return b.OrderAllowed(key);
                    if(b.HeldRow(key)) return false;
                    long until;
                    if(b.cooldown.TryGetValue(key,out until) && GameMain.gameTick<until)
                        Note("titanium priority row="+key+" sharedUntil="+until);
                    return true;
                }
                private bool Replace(Shortage q)
                {
                    var ports=Ports().Where(h=>!h.storage.Any(s=>s.itemId==q.Item) &&
                        Serviced(b.f,h)).ToArray();
                    bool young=YoungLanding;
                    if(young ? q.Tries<2 : q.Changes<2)
                    {
                        foreach(var h in ports)
                        {
                            int slot=FreeSlot(h);
                            if(slot>=0) return Visit(q,h,slot);
                        }
                        StationComponent stocked=null;
                        int at=-1;
                        foreach(var h in ports)
                            for(int i=0;i<h.storage.Length;i++)
                            {
                                if(!Unused(h,i)) continue;
                                if(h.storage[i].count==0) return Visit(q,h,i);
                                if(h.gid==q.SkipGid && i==q.SkipSlot) continue;
                                if(stocked==null || h.gid==q.Gid && i==q.Slot) {stocked=h;at=i;}
                            }
                        if(stocked!=null && q.Tries<2) return Visit(q,stocked,at);
                    }
                    if(PlayerStock.Grown(b.f))
                    {
                        string hold=LandingHold(false);
                        if(hold!=null) { Delay(q,hold); return false; }
                    }
                    if(!ImportAllowed(q,"Landing") || !GameMain.history.ItemUnlocked(Stellar) || !GameMain.history.ItemUnlocked(5002))
                    { Delay(q,"성간 물류 기지 건설 대기"); return false; }
                    // A titanium courier can leave while the new receiver waits for power.
                    bool titanium=q.Item==1004 && PlayerStock.Grown(b.f);
                    bool funded=!titanium || LandingBill(q);
                    if(young)
                    {
                        long ore=LandingOre(0,0,0,true);
                        Log("landing kit item="+q.Item+" towers=1 ships=1 missingOre="+ore+" nextFetch="+fetchAfter);
                        if(ore>0)
                        {
                            q.Tries=0; // Recheck slots while the tower waits for ore.
                            Delay(q,"수입 기지용 티타늄 광석 운송 대기");
                            return false;
                        }
                    }
                    else if(!LandingPower) { ImportPower(); Delay(q,"성간 물류 기지 전력 부족"); return false; }
                    else if(q.Item!=1004 && GuardTower("Landing",0,1))
                    { Delay(q,"티타늄 생산 라인용 기지 확보 대기"); return false; }
                    else if(q.Item!=1120 && PlayerStock.Grown(b.f))
                    {
                        if(!funded || !titanium && !LandingBill(q)) { Delay(q,q.Reason ?? LandingShortfall()); return false; }
                    }
                    else if(!Funded(1,1)) { Delay(q,LandingShortfall()); return false; }
                    moving=q;
                    if(PlayerStock.Grown(b.f)) b.attempts.TryGetValue("Landing",out b.failures);
                    if(b.Row("Landing",0,0)) return true;
                    moving=null; Delay(q,"성간 물류 기지 부지 대기"); return false;
                }
                private bool LandingBill(Shortage q)
                {
                    active=q;
                    try { return ExpeditionBill(1,1,true); }
                    finally { active=null; }
                }
                private int LandingSize(int item)
                {
                    return (item>=1001 && item<=1004 || item==1120) && PlayerStock.Grown(b.f) ?
                        Math.Min(10000,Math.Max(5000,15*GameMain.history.logisticShipCarries)) : 5000;
                }
                private bool sizedLandings;
                private void SizeLandings()
                {
                    if(sizedLandings || GameMain.history==null || b.f==null || b.f.entityPool==null || b.f.transport==null ||
                        b.f.transport.stationPool==null || b.actor==null || !PlayerStock.Grown(b.f) || !Ours(b.hub)) return;
                    int size=LandingSize(1120);
                    if(size<=5000) return;
                    foreach(var h in Ports().ToArray())
                    {
                        int[] prior;
                        if(!b.settings.TryGetValue(h,out prior) || prior==null) continue;
                        for(int i=0;i<h.storage.Length;i++)
                        {
                            var s=h.storage[i];
                            int at=7+i*5;
                            if(s.max!=5000 || s.itemId!=1003 && s.itemId!=1004 && s.itemId!=1120 ||
                                s.localLogic!=ELogisticStorage.Supply || s.remoteLogic!=ELogisticStorage.Demand ||
                                s.itemId==1120 && !h.includeOrbitCollector || b.PrivateSlot(h,i) ||
                                at+4>=prior.Length || prior[at+1]!=5000 || prior[at+2]!=(int)s.localLogic ||
                                prior[at+3]!=(int)s.remoteLogic || prior[at+4]!=s.keepMode) continue;
                            b.f.transport.SetStationStorage(h.id,i,s.itemId,size,s.localLogic,s.remoteLogic,b.actor);
                            prior[at+1]=h.storage[i].max;
                            Log("landing resized item="+s.itemId+" gid="+h.gid+" slot="+i+" max="+prior[at+1]);
                            FactoryStock.Changed(b.f);
                        }
                    }
                    sizedLandings=true;
                }
                private void SetLanding(Shortage q,StationComponent h,int i,string from)
                {
                    if(!b.parent.owner.Owns(b.f.planet,h)) b.parent.owner.RegisterHub(b.f,h);
                    b.f.transport.SetStationStorage(h.id,i,q.Item,LandingSize(q.Item),ELogisticStorage.Supply,ELogisticStorage.Demand,b.actor);
                    if(q.Item==1120)
                    {
                        h.includeOrbitCollector=true; gasPort=h; gasSlot=i;
                        orbitCargo=receivedGas=false; gasLast=gasFlow=lowSamples=0; landedHydrogen=0;
                    }
                    b.RememberSettings(h);
                    FactoryStock.Changed(b.f);
                    if(DemandSlot(h,q.Item)!=i) throw new ProductionSiteUnavailable("landing slot changed");
                    if(!landings.Contains(h)) landings.Add(h);
                    ChangePort(q,h); q.Had=q.Moved=true; q.Lost=q.Next=q.Drain=0; q.Wait=null;
                    if(q.Item==1004 && fetchDue) fetchAfter=Math.Max(fetchAfter,GameMain.gameTick+36000);
                    q.Watching=q.Received=false; q.Last=q.Inbound=q.Tries=q.SkipGid=0;
                    ObserveLanding(q,h.storage[i],h.gid);
                    Log("landing moved item="+q.Item+" gid="+h.gid+" slot="+i+" from="+from);
                    if(active!=q) CompanionNews.Tell("import.moved",q.Item);
                    moving=null;
                }
                internal void Commission()
                {
                    var h=b.dock;
                    b.parent.owner.RegisterHub(b.f,h);
                    Configure(h,b.hub);
                    StationSupply.SupplyCompanionShips(b.actor,h,LandingShips);
                    b.RememberSettings(h);
                    int slot=FreeSlot(h);
                    if(moving!=null && RespectSlot(moving)) { moving=null; return; }
                    if(moving!=null && moving==active && slot>=0)
                    {
                        var q=moving;
                        if(q.Item==1120)
                        {
                            SetSecondGas(h,slot,LandingSize(1120));
                            if(!landings.Contains(h)) landings.Add(h);
                            moving=null;
                        }
                        else SetLanding(q,h,slot,"capacity");
                        q.OreSamples=null; q.Arrival=0;
                        Opened(q);
                        q.Retry=GameMain.gameTick+36000;
                        q.Reason="추가 수입 기지 운송 확인 대기";
                        Note("ore landing added item="+q.Item+" gid="+h.gid+" fleet="+Ships(h)+
                            " max="+h.storage[slot].max+" retry="+q.Retry+" reason="+q.Reason);
                    }
                    else if(moving!=null && slot>=0 && !Ports().Any(x=>DemandSlot(x,moving.Item)>=0))
                        SetLanding(moving,h,slot,"tower");
                    if(moving==null && PlayerStock.Grown(b.f)) { b.attempts.Remove("Landing"); b.plannerHold.Remove("Landing"); }
                }
                private bool MoveSlot()
                {
                    var q=moving;
                    var h=targetPort;
                    int i=targetSlot;
                    long now=GameMain.gameTick;
                    if(q==null) { b.End("landing replan"); return true; }
                    if(q.Changes>=2 && !YoungLanding || now-b.start>10800 || !Ours(h) || !Serviced(b.f,h) ||
                        !b.settings.ContainsKey(h) || ChangedSlot(h,b.settings[h],7,5) ||
                        h.slots.Any(p=>p.beltId>0 && p.storageIdx==i+1) ||
                        i>=h.storage.Length || h.storage[i].itemId!=targetItem || b.PrivateSlot(h,i) ||
                        (targetItem==0 ? FreeSlot(h)!=i : !Unused(h,i)))
                        throw new ProductionSiteUnavailable("landing changed");
                    if(!b.Near(h)) return true;
                    if(RespectSlot(q) || Ports().Any(x=>DemandSlot(x,q.Item)>=0)) { moving=null; b.End("already supplied"); return true; }
                    var s=h.storage[i];
                    if(s.count>0)
                    {
                        if(q.Drain==0 || q.Gid!=h.gid || q.Slot!=i || q.Old!=targetItem)
                        {
                            if(s.localLogic!=ELogisticStorage.Supply)
                            {
                                b.f.transport.SetStationStorage(h.id,i,targetItem,s.max,ELogisticStorage.Supply,s.remoteLogic,b.actor);
                                b.RememberSettings(h); FactoryStock.Changed(b.f);
                            }
                            q.Gid=h.gid; q.Slot=i; q.Old=targetItem; q.Drain=now;
                            Delay(q,"기존 물품 반출 중");
                            moving=null; b.End("draining"); return true;
                        }
                        if(ReactorFuel.Room(b.actor.package,LDB.items.Select(targetItem))<s.count ||
                            RemoteOreStation.TakeAvailable(h,b.actor,targetItem,s.count,i)!=s.count || h.storage[i].count!=0)
                        {
                            q.SkipGid=h.gid; q.SkipSlot=i; q.Drain=0; q.Tries++;
                            b.RequestRoom("kit",0);
                            Delay(q,"기존 물품 보관 공간 부족",600);
                            moving=null; b.End("bag"); return true;
                        }
                        b.RequestRoom("kit",0);
                    }
                    if(YoungLanding) Log("landing slot freed item="+q.Item+" gid="+h.gid+" slot="+i+" prior="+targetItem);
                    SetLanding(q,h,i,targetItem==0 ? "free" : targetItem.ToString());
                    b.End("opened"); return true;
                }
                private void ResetQuote(Shortage q)
                {
                    stockQuote.Clear();
                    // Counts include spendable bag stock. Never reuse them across the reserve boundary.
                    if(q==shortages[0] && b.pricing!=null && GameMain.gameTick<keepUntil) b.pricing.Counts.Clear();
                }
                internal bool Recover()
                {
                    long now=GameMain.gameTick;
                    if(!recoveryDue || b.askedPower || b.project!=null || trip!=null || carrier!=null ||
                        active!=null || b.parent.owner.PendingRemote || b.f.powerSystem==null) return false;
                    if(courier!=null || moving!=null) ReleaseRecovery();
                    foreach(var q in shortages)
                    {
                        if(now<q.Next) continue;
                        if(q.Lost>0)
                        {
                            if(RespectSlot(q) || Ports().Any(x=>DemandSlot(x,q.Item)>=0)) continue;
                            ResetQuote(q); quotingLanding=q;
                            try { if(AnotherAttempt(q) && Replace(q)) return true; }
                            finally { quotingLanding=null; ResetQuote(q); }
                        }
                        else if(q.Moved && Ours(q.Port) && Ships(q.Port)==0 && DemandSlot(q.Port,q.Item)>=0)
                        {
                            ResetQuote(q); quotingLanding=q;
                            try
                            {
                                if(!AnotherAttempt(q)) continue;
                            if(!Serviced(b.f,q.Port) || !b.OrderAllowed("ImportShips"))
                            { Delay(q,"화물선 또는 기지 전력 대기"); continue; }
                            if(q.Item!=1120 && PlayerStock.Grown(b.f)) active=q;
                            if(!ExpeditionBill(1,0,true))
                            {
                                active=null;
                                Delay(q,PlayerStock.Grown(b.f) && q.Reason!=null ? q.Reason : "화물선 또는 기지 전력 대기"); continue;
                            }
                            q.Tries++; q.Next=now+36000;
                            if(StaffPort(q,q.Port)) return true;
                            active=null;
                            }
                            finally { quotingLanding=null; ResetQuote(q); }
                        }
                    }
                    var campaign=b.parent.owner.Campaign;
                    if(!fetchDue || now<fetchAfter || !CompanionOre.Supported(1004) ||
                        campaign!=null && campaign.Controller!=null && campaign.Controller.Support!=null &&
                        !campaign.Controller.Support.CanPrioritizeDelivery ||
                        !CompanionOre.Enabled && !b.parent.owner.Scaling || !AutoBuilder.CanStartSurfaceOrder(b.actor)) return false;
                    CheckReserve(now);
                    if(!fetchDue) return false;
                    if(expeditionOre>0 && PlayerStock.Grown(b.f))
                    {
                        active=shortages[0];
                        ResetQuote(active);
                        try { ExpeditionBill(quoteShips,quoteTowers,true); }
                        finally { ResetQuote(active); active=null; }
                        if(expeditionOre==0)
                        {
                            fetchDue=false;
                            Log("lifeline reprice cancelled reason="+(shortages[0].Reason ?? "stock"));
                            return false;
                        }
                    }
                    int n=Math.Min(expeditionOre>0 ? expeditionOre : 800,RemoteProcurement.CargoRoom(b.actor,1004,2));
                    fetchAfter=now+(36000L<<Math.Min(3,fetchTries));
                    if(fetchTries>=3 || n<80)
                    {
                        if(expeditionOre>0)
                            shortages[0].Reason=n<80 ? "원정 화물 가방 공간 부족" : "광석 운송 재시도 대기";
                        if(fetchTries>=3) { fetchTries=2; fetchAfter=now+1296000; }
                        if(n<80) { b.RequestRoom("kit",0); fetchAfter=Math.Max(fetchAfter,now+72000); }
                        Log("landing waits item=1004 reason="+(n<80 ? "cargo room" : "courier attempts exhausted")+" next="+fetchAfter);
                        return false;
                    }
                    fetchTries++;
                    b.name="Lifeline"; b.phase="gas inlet"; b.start=now;
                    try { courier=RemoteProject.FetchTitanium(b.parent.owner,b.f,n); }
                    catch(LocalSupplyNeeded e) { throw new ProductionSiteUnavailable(e.Message); }
                    fetchTold=false;
                    reliefTrip=expeditionOre>0 && PlayerStock.Grown(b.f);
                    return true;
                }
                private bool FetchOre()
                {
                    if(courier==null) { b.End("courier replan"); return true; }
                    if(reliefTrip && expeditionOre==0 && !fetchTold && !courier.Departed)
                    {
                        courier.Dispose(); courier=null;
                        fetchDue=false; fetchTries=Math.Max(0,fetchTries-1);
                        b.End("relief cancelled before departure"); return true;
                    }
                    if(GameMain.gameTick-b.start>108000)
                        throw new ProductionSiteUnavailable("titanium courier timeout");
                    try { courier.Tick(); }
                    catch(LocalSupplyNeeded e) { throw new ProductionSiteUnavailable(e.Message); }
                    if(!fetchTold && courier.Departed)
                    {
                        Log("lifeline trip start item=1004 n="+courier.LoadTarget);
                        CompanionNews.Tell("import.fetch",1004);
                        fetchTold=true;
                    }
                    if(!courier.Complete) return true;
                    int n=courier.Pickup;
                    Log("lifeline trip home item=1004 n="+n);
                    courier.Dispose(); courier=null;
                    if(n<80) Log("landing waits item=1004 reason=short pickup next="+fetchAfter);
                    else
                    {
                        fetchDue=false;
                        if(expeditionOre>0)
                        {
                            keepUntil=GameMain.gameTick+1296000;
                            expeditionOre=0;
                            shortages[0].Retry=0;
                            shortages[0].Reason="원정용 티타늄 제련 대기";
                            Note("lifeline reserved ore="+n+" until="+keepUntil);
                        }
                        else if(reliefTrip) Note("lifeline relief ended skip kit");
                        else if(YoungLanding)
                        {
                            CheckReserve(GameMain.gameTick);
                            foreach(var q in shortages) if(q.Lost>0) { q.Next=0; q.Tries=0; }
                            Log("landing kit repriced pickup="+n+" fetch="+fetchDue+" next="+fetchAfter);
                        }
                        else if(b.KitStock(Planetary)==0)
                        {
                            b.Start(new AutoBuilder(new Dictionary<int,int>{{Planetary,1}},b.name,FactoryStock.In(b.f)),"lifeline kit");
                            return true;
                        }
                    }
                    b.End("returned"); return true;
                }
                internal void CalledHome()
                {
                    if(courier==null || !PlayerStock.Grown(b.f)) return;
                    fetchTries=Math.Max(0,fetchTries-1);
                    fetchAfter=GameMain.gameTick+3600;
                    ReleaseRecovery();
                    // CloseJob took the resume snapshot before closing the controller.
                    var pending=b.parent.PendingRecord;
                    var blocks=pending==null ? null : pending.Get("blocks");
                    var saved=blocks==null ? null : blocks.Get("imports");
                    var life=saved==null ? null : saved.Get("lifeline");
                    if(life!=null && life.I.Length>=4 && life.T.Length>=2 && saved.Get("courier")!=null)
                    {
                        life.I[0]=fetchTries;
                        if(saved.Get("courier").Get("commission")==null) life.I[3]=expeditionOre;
                        life.T[0]=fetchAfter; life.T[1]=keepUntil;
                    }
                    Log("lifeline recalled attempts="+fetchTries);
                }
                internal void WindPaid()
                {
                    if(moving==null || !YoungLanding) return;
                    Delay(moving,"수입 기지 풍력 발전 재확인",600);
                    moving=null;
                }
                private void ReleaseRecovery()
                {
                    if(courier!=null)
                    {
                        if(b.actor!=null && b.actor.package!=null && b.actor.package.grids!=null &&
                            PlayerStock.Grown(b.f) && b.actor.package.GetItemCount(1004)>=80)
                        {
                            keepUntil=GameMain.gameTick+1296000;
                            expeditionOre=0; fetchDue=false; shortages[0].Retry=0;
                            Note("lifeline interrupted reserve until="+keepUntil);
                        }
                        courier.Dispose(); courier=null;
                        Log("landing waits item=1004 reason=courier interrupted next="+fetchAfter);
                    }
                    if(moving==null) return;
                    if(moving==active)
                    {
                        moving.Reason=LandingHold() ?? moving.Reason ?? "추가 수입 기지 건설 재시도 대기";
                        Note("landing interrupted item="+moving.Item+" reason="+moving.Reason);
                        moving=null; return;
                    }
                    moving.Tries++;
                    Delay(moving,"수입 기지 변경 또는 건설 중단");
                    moving=null;
                }
                private Shortage active;
                // The banks of our own rows count while a landing row with its ships is priced.
                private bool quotingSmelter;
                internal bool QuotingOre { get { return active!=null && active.Item!=1120 || quotingSmelter; } }
                private long repairRetry;
                internal bool Independent { get { return active!=null && active.Item!=1120 ||
                    trip!=null && trip.Orders.Count>0 && trip.Orders[0].Repair>0 && PlayerStock.Grown(b.f); } }
                private static bool ShowWait(Shortage q)
                {
                    return q.Wait!=null && !q.Supplied && !q.AlternateSupply;
                }
                internal string ImportStatus
                {
                    get
                    {
                        foreach(var q in shortages) if(q.Wait==SlotChanged && ShowWait(q)) return "공급 대기 · "+SlotChanged;
                        if(shortages[2].Since!=0 && shortages[2].Reason=="수소 수입 칸 설정 변경" && PlayerStock.Grown(b.f))
                            return "공급 대기 · "+shortages[2].Reason;
                        if(shortages[2].GasHeld && shortages[2].Since!=0) return "공급 대기 · "+GasHold;
                        if(shortages.Any(q=>q.FleetUntil>GameMain.gameTick && Since(q)>0)) return "공급 대기 · 광석 화물선 왕복 대기";
                        foreach(var q in shortages) if(ShowWait(q)) return LayoutPlanner.ItemName(q.Item)+" 부족 · "+q.Wait;
                        if(reserve && reserveTold) return "티타늄 부족 · 생산 라인용 물류 기지 확보 대기";
                        foreach(var q in shortages)
                            if(q.Reason!=null && Since(q)>0 && (q.Wait==null || ShowWait(q)))
                                return LayoutPlanner.ItemName(q.Item)+" 부족 · "+q.Reason;
                        if(repair!=null && GameMain.gameTick<repairRetry) return "광산 전력 복구 자재 대기";
                        return null;
                    }
                }
                private bool WaitFor(Shortage q,string reason)
                {
                    long now=GameMain.gameTick;
                    q.Reason=reason;
                    q.Retry=now+Math.Min(PlayerStock.Grown(b.f) ? 36000 : 216000,3600L<<Math.Min(q.Pauses,6));
                    if(q.Pauses<6) q.Pauses++;
                    if(PlayerStock.Grown(b.f) && (reason=="광석 수송량 확인 대기" || reason=="광석 화물선 배차 대기" ||
                        reason=="광석 수입 칸 여유 대기" || reason=="광석 화물선 왕복 대기" || reason=="수소 화물선 배차 대기"))
                        q.Retry=Math.Min(q.Retry,now+3600);
                    if(now>=q.Report)
                    {
                        q.Report=now+216000;
                        Note("shortage item="+q.Item+" reason="+reason+" retry="+q.Retry+" failures="+q.Failures);
                    }
                    q.Retry=Math.Min(q.Retry,q.Report);
                    return false;
                }
                private void Progress(Shortage q)
                {
                    q.Failures=q.Pauses=0; q.Reason=null; q.Retry=q.Stopped=0;
                }
                internal void MissingPart(int item)
                {
                    if(active==null || active.Item==1120 || b.name!="MineFleet" && b.name!="ImportShips") return;
                    active.Reason="원정 자재 · "+LayoutPlanner.ItemName(item)+" 부족";
                    // A shelf changed during pickup. Reprice the whole job on the next plan.
                    if(active.Item==1004) expeditionOre=0;
                }
                private void FinishShortage()
                {
                    var q=active;
                    active=null;
                    if(q==null) return;
                    bool delivered=trip!=null && trip.Orders.Any(o=>o.Done && !o.Refill && o.Ore==q.Item) ||
                        carrier!=null && carrier.InstalledCollectors>0;
                    if(delivered)
                    {
                        Progress(q);
                        if(q.Item==1004) { keepUntil=0; expeditionOre=0; }
                        if(carrier!=null) TrackCollector(q,GameMain.gameTick);
                        else { q.OreSamples=null; q.Retry=GameMain.gameTick+(PlayerStock.Grown(b.f) ? 3600 : 36000); }
                    }
                    else if((trip!=null && trip.Left>0 || carrier!=null && carrier.Left>0) && ++q.Failures>=3)
                    {
                        q.Stopped=GameMain.gameTick+1296000;
                        WaitFor(q,"원정 중단 · 공급 변화 대기");
                        Note("trip held item="+q.Item+" until="+q.Stopped);
                    }
                    else
                    {
                        Dictionary<int,int> missing;
                        if(q.Reason==null && b.name=="MineFleet" && b.kitNeeds.TryGetValue(b.name,out missing) && missing.Count>0)
                            q.Reason="원정 자재 · "+LayoutPlanner.ItemName(missing.Keys.First())+" 부족";
                        WaitFor(q,q.Reason ?? "원정 준비 재시도 대기");
                    }
                }
                private void Departure(RemoteProject flight,long before,int planet)
                {
                    if(before==0 && flight.Left>0)
                        CompanionNews.Tell("import.leave",active.Item,0,planet);
                }
                private bool Recovering(Shortage q)
                {
                    return q.Lost!=0 || q.Changes>0 && (!Ours(q.Port) || DemandSlot(q.Port,q.Item)<0);
                }
                private int OreSlot(int item)
                {
                    var h=b.hub;
                    if(h==null || h.storage==null) return -1;
                    for(int i=0;i<h.storage.Length;i++)
                        if(h.storage[i].itemId==item && !b.PrivateSlot(h,i)) return i;
                    return -1;
                }
                internal bool RoomForPair()
                {
                    var h=b.hub;
                    return h!=null && h.storage!=null && Enumerable.Range(0,h.storage.Length).Count(i=>
                        !b.PrivateSlot(h,i) && h.storage[i].itemId==0 && h.storage[i].count==0 &&
                        h.storage[i].localOrder==0 && h.storage[i].remoteOrder==0)>=2;
                }
                internal void OpenOreSlots()
                {
                    var h=b.hub;
                    foreach(int id in new[]{active.Item,active.Item==1004 ? 1003 : 1004})
                    {
                        if(b.PrivateItem(h,id) || Inlet(id) || ModeChanged(id) ||
                            shortages.Any(x=>x.Item==id && Recovering(x))) continue;
                        if(PlayerStock.Grown(b.f) && LandingLimit(id==1004 ? shortages[0] : shortages[1],LandingCount(id))) continue;
                        int i=OreSlot(id);
                        if(i<0) i=FreeSlot(h);
                        if(i<0) continue;
                        b.f.transport.SetStationStorage(h.id,i,id,Math.Max(LandingSize(id),h.storage[i].max),
                            ELogisticStorage.Supply,ELogisticStorage.Demand,b.actor);
                        b.RememberSettings(h);
                        var q=shortages.First(x=>x.Item==id);
                        q.Watching=false;
                        ObserveLanding(q,h.storage[i],h.gid);
                    }
                    if(!landings.Contains(h)) landings.Add(h);
                    Note("hub="+h.id+" slots="+string.Join(",",h.storage.Select(s=>s.itemId+"/"+s.localLogic+"/"+s.remoteLogic))+
                        " ships="+Ships(h));
                }
                private StationComponent OrePort(Shortage q)
                {
                    if(q!=null && q.Item!=1120 && q.Moved && Ours(q.Port) && DemandSlot(q.Port,q.Item)>=0)
                        return q.Port;
                    return b.hub;
                }
                private bool Inlet(int item)
                {
                    var q=item==1004 ? shortages[0] : shortages[1];
                    if(q.Moved && Ours(q.Port))
                    {
                        int at=DemandSlot(q.Port,item);
                        if(at>=0) return q.Port.storage[at].localLogic==ELogisticStorage.Supply;
                    }
                    int i=OreSlot(item);
                    if(i<0) return false;
                    var s=b.hub.storage[i];
                    return s.max>0 && s.localLogic==ELogisticStorage.Supply && s.remoteLogic==ELogisticStorage.Demand;
                }
                private void ObserveLanding(Shortage q,StationStore slot,int gid)
                {
                    int count=slot.count;
                    // An existing stack or a manual deposit is not a ship receipt.
                    if(q.Watching && q.Inbound>0 && count>q.Last)
                    {
                        q.Arrival=GameMain.gameTick;
                        if(q.Item==1004) { expeditionOre=0; keepUntil=0; }
                        bool grown=PlayerStock.Grown(b.f);
                        if(q.Item!=1120 || !grown)
                        {
                            q.Failures=0; q.Stopped=0;
                            q.Retry=Math.Min(q.Retry,q.Arrival+36000);
                        }
                        if(!q.Received)
                        {
                            q.Received=true;
                            if(q.Item!=1120 && grown) q.Retry=0;
                            Note("first load item="+q.Item+" count="+(count-q.Last)+" gid="+gid);
                            CompanionNews.Tell("import.landed",q.Item,count-q.Last,b.f.planet.id);
                        }
                        if(!grown) q.Early=0;
                        else q.DirectEmpty.Remove(gid);
                        if(q.Reason!=null && (!grown || q.Reason!="화물선 재료 대기")) { q.Reason=null; q.Pauses=0; }
                    }
                    q.Last=count; q.Inbound=slot.remoteOrder; q.Watching=true;
                }
                internal void ObserveWalk(Need walk)
                {
                    if(walk.Pending) return;
                    foreach(var q in shortages)
                    {
                        int id=q.Item;
                        if(id==1120) continue;
                        if(walk.Seen.Contains(id) && (walk.Ends==null || !walk.Ends.Any(e=>e.Item==id)) ||
                            walk.Seen.Contains(id+102) && !b.Served(id,1) && (walk.Ends==null || !walk.Ends.Any(e=>e.Item==id+102)))
                        {
                            if(q.Since==0) q.Since=GameMain.gameTick;
                        }
                        else if(!walk.Done || b.Served(id,1) && !b.DryInput(id)) q.Since=0;
                    }
                }
                internal void LandedSupply()
                {
                    foreach(var q in shortages)
                    {
                        if(q.Item==1120) continue;
                        if(q.Received && q.Last>0 && Inlet(q.Item))
                            b.made.Floor(q.Item,Math.Max(Landed(q.Item),q.Last/4d));
                        // Offshore output alone cannot supply a local row without a receiver.
                        else if(b.made.At(q.Item)>0 && !landings.Any(h=>(h!=b.hub || !q.Watching || q.Received || q.Last>0) &&
                            b.Standing(h) && !b.PrivateItem(h,q.Item) &&
                            h.storage.Any(s=>s.itemId==q.Item && s.remoteLogic==ELogisticStorage.Demand)))
                            b.made[q.Item]=0;
                    }
                }
                private int SmeltingNeed(Need walk,Shortage q)
                {
                    int ore=q.Item,bar=ore+102;
                    if(!q.Received || !Inlet(ore) || q.Last<=0 && Landed(ore)<=0 ||
                        q.Early==0 && (!walk.Seen.Contains(bar) || b.Served(bar,1)) ||
                        !GameMain.history.RecipeUnlocked(ore==1003 ? 59 : 65)) return 0;
                    // RegisterProducer charges the actual layout before another walk can start.
                    double drawn=b.used.At(ore),spare=Landed(ore)-drawn;
                    // A full landing takes in only what the smelters draw. The mines give more.
                    var seen=q.OreSamples;
                    bool held=seen!=null && seen.Count>=3 && 5*seen.Count(x=>(x&1)!=0)>=4*seen.Count;
                    if(held) spare=Math.Max(spare,SourceRate(ore)-drawn);
                    if(spare<=0 && drawn>0) return 0;
                    // An empty row beside heaps of ore waits for its own ships or drones,
                    // not for the mine. It must not keep the others from smelting.
                    if(!held) foreach(var row in b.flows)
                    {
                        var line=row.Value;
                        long empty;
                        if((line.Empty.TryGetValue(ore,out empty) || line.In.Contains(ore) &&
                            q.DirectEmpty.TryGetValue(row.Key.gid,out empty)) && GameMain.gameTick-empty>=36000)
                        {
                            if(b.BalanceNote("smelt"+ore,line.Key)) Note("smelter dry key="+line.Key+" ore="+ore);
                            return 0;
                        }
                    }
                    // The first cargo can precede the first ten-minute rate.
                    return Math.Max(2,Math.Min(7,(int)Math.Floor(spare/60)));
                }
                // How much of the wanted ingots comes out of the smelters now.
                private double Share(int bar)
                {
                    double draw=b.Drawing(bar);
                    return draw<=.01 ? 1 : b.Flowing(bar)/draw;
                }
                private bool SmelterReady(string key)
                {
                    quotingSmelter=true; stockQuote.Clear();
                    try { return RowReady(key); }
                    finally { quotingSmelter=false; stockQuote.Clear(); }
                }
                internal void LandedSmelter(Need walk)
                {
                    if(walk.Pending || b.f==null || b.f.transport==null || GameMain.history==null || !b.Standing(b.hub)) return;
                    int si=SmeltingNeed(walk,shortages[1]),ti=SmeltingNeed(walk,shortages[0]);
                    int silicon=si,titanium=ti;
                    if(walk.Ends!=null && walk.Ends.Any(e=>e.Item==1105 && si>0 || e.Item==1106 && ti>0)) return;
                    if(walk.Order!=null && walk.Order.Key=="Import" && (shortages[0].Received || shortages[1].Received))
                        walk.Order=null;
                    if(si+ti==0) return;
                    bool pair=si>0 && ti>0;
                    string key=null;
                    int tries;
                    if((pair || Plain==Smelters.Length) && !b.installed.Contains("Import") && b.OrderAllowed("Import") &&
                        !b.PrivateItem(b.hub,1003) && !b.PrivateItem(b.hub,1004) &&
                        !ModeChanged(1003) && !ModeChanged(1004) && (pair ? RoomForPair() : FreeSlot(b.hub)>=0) &&
                        (!b.attempts.TryGetValue("Import",out tries) || tries<3)) key="Import";
                    if(key==null)
                    {
                        key=NextSmelter();
                        // The ingot that is worse covered goes first, not the ore that lies in a bigger heap.
                        if(key!=null && pair) { if(Share(1105)<=Share(1106)) ti=0; else si=0; }
                    }
                    if(key==null && MoreSmelters.All(k=>b.installed.Contains(k)))
                    {
                        // These rows buy their own stellar station and crew. Only open slots for the recipes ordered.
                        if(si>0 && (ChangedLanding(1003) || LandingLimit(shortages[1],LandingCount(1003)))) si=0;
                        if(ti>0 && (ChangedLanding(1004) || LandingLimit(shortages[0],LandingCount(1004)))) ti=0;
                        if(si+ti>0)
                            key=new[]{"Import2","Import3"}.FirstOrDefault(k=>b.OrderAllowed(k) && SmelterReady(k));
                    }
                    if(key==null) return;
                    var row=si==0 ? new Block(key,65,ti) : new Block(key,59,si,ti==0 ? 0 : 65,ti);
                    if(!b.RowReady(row))
                    {
                        // One ore may be short or still settling. The other one need not wait for
                        // it, and the order that the walk found stays when neither is ready.
                        key=pair ? NextSmelter() : null;
                        if(key==null) return;
                        var bars=new[]{new Block(key,59,silicon),new Block(key,65,titanium)};
                        row=(Share(1105)<=Share(1106) ? bars : bars.Reverse()).FirstOrDefault(r=>b.RowReady(r));
                        if(row==null) return;
                        si=row.East==59 ? silicon : 0; ti=row.East==65 ? titanium : 0;
                    }
                    walk.Ends=null;
                    walk.Order=row;
                    Note("landed smelter key="+key+" silicon="+si+" titanium="+ti+
                        " landedPM="+Landed(1003)+"/"+Landed(1004)+" usedPM="+b.used.At(1003)+"/"+b.used.At(1004));
                }
                internal Block SmallSmelter(Need walk)
                {
                    if(walk.Pending || walk.Ends!=null || walk.Order!=null && walk.Order.Key!="Import") return null;
                    foreach(var q in shortages)
                    {
                        if(q.Item==1120 || !q.Received || q.Last<=0 || !Inlet(q.Item) ||
                            !walk.Seen.Contains(q.Item+102) || b.Served(q.Item+102,1) && !b.DryInput(q.Item+102)) continue;
                        int recipe=q.Item==1003 ? 59 : 65;
                        string key=Smelters.FirstOrDefault(k=>!b.installed.Contains(k) && b.OrderAllowed(k));
                        if(key==null || !GameMain.history.RecipeUnlocked(recipe)) continue;
                        var row=new Block(key,recipe,2);
                        if(!b.Served(q.Item,b.Buyers(row).At(q.Item))) continue;
                        Note("small smelter "+key+" ore="+q.Item+" held="+q.Last);
                        return row;
                    }
                    return null;
                }

                // One walk can miss the buyer. Keep the ore retry history through a brief recovery.
                private static void ClearShortage(Shortage q,long now)
                {
                    if(q.Item!=1120)
                    {
                        if(q.ClearSince==0) q.ClearSince=now;
                        if(now-q.ClearSince<36000) return;
                        if(q.Failures>0 || q.Stopped>0 || q.Reason!=null) Note("shortage clear item="+q.Item+" since="+q.ClearSince);
                    }
                    q.Reason=null; q.Failures=0; q.Stopped=0;
                }
                internal bool PlanShortages()
                {
                    long now=GameMain.gameTick;
                    if(active!=null) FinishShortage(); // A saved order may have been discarded on load.
                    if(RepairDue()) return true;
                    LandedSupply();
                    int first=b.installed.Contains("Rocket") ? 2 : 0;
                    for(int i=0;i<shortages.Length;i++)
                    {
                        var q=shortages[(first+i)%shortages.Length];
                        if(q.Item==1120)
                        {
                            long since;
                            q.Since=b.DryInput(1120) && b.lowSince.TryGetValue(1120,out since) ? since : 0;
                        }
                        else if(q.Since>0 && !b.DryInput(q.Item) && b.Served(q.Item,1)) q.Since=0;
                        long start=Since(q);
                        if(start==0)
                        {
                            if(q.Item==1004 && q.Lost==0) ReleaseOre(now);
                            ClearShortage(q,now); continue;
                        }
                        q.ClearSince=0;
                        if(RespectSlot(q) || Recovering(q)) continue;
                        if(q.Reason!=null && q.Retry>now+36000) q.Retry=now+36000;
                        // The player's own line may only be slow. It gets half an hour, not for ever.
                        bool steady=q.Item!=1120 && q.Supplied && q.Early==0;
                        if(now-start<(steady ? 108000 : 36000) || now<q.Retry) continue;
                        if(q.Failures>=3)
                        {
                            if(q.Stopped==0) q.Stopped=now+1296000;
                            if(now<q.Stopped)
                            {
                                WaitFor(q,"원정 중단 · 공급 변화 대기");
                                q.Retry=Math.Min(q.Retry,q.Stopped);
                                continue;
                            }
                            q.Failures=2; q.Stopped=0;
                            Note("trip retry item="+q.Item);
                        }
                        if(!b.Standing(b.hub) || !b.parent.owner.Owns(b.f.planet,b.hub))
                        { WaitFor(q,"수입 기지 대기"); continue; }
                        if(!GameMain.history.ItemUnlocked(5002)) { WaitFor(q,"화물선 연구 대기"); continue; }
                        active=q;
                        q.Reason=null;
                        ResetQuote(q);
                        if(q.Item==1120 ? DryGas(q) : DryOre(q))
                        {
                            q.Reason=null;
                            if(q.Item!=1120 && q.Early!=0) Note(StockLog(q)+" order="+b.name);
                            else Note("shortage item="+q.Item+" dryTicks="+(now-start)+" order="+b.name);
                            return true;
                        }
                        active=null;
                        ResetQuote(q);
                    }
                    if(!shortages.Any(q=>q.Reason=="화물선 재료 대기")) b.kitNeeds.Remove("ImportShips");
                    return false;
                }
                private bool ModeChanged(int ore)
                {
                    var q=ore==1004 ? shortages[0] : shortages[1];
                    int slot=OreSlot(ore);
                    return DisabledOre(q) || !Inlet(ore) && (slot>=0 && (b.hubReady || b.hub.storage[slot].max<=0 ||
                        q.Had && b.hub.storage[slot].remoteLogic!=ELogisticStorage.Demand) ||
                        q.Moved && Ours(q.Port) && q.Port.storage.Any(s=>s.itemId==ore));
                }
                // SurveyRows watches drone buyers. A smelter on the landing itself draws from a supply slot.
                private void SampleDirect(Shortage q,StationComponent h,int slot,long now)
                {
                    Flow line;
                    if(h.storage[slot].count>0 || !b.flows.TryGetValue(h,out line) || !line.In.Contains(q.Item))
                        q.DirectEmpty.Remove(h.gid);
                    else if(!q.DirectEmpty.ContainsKey(h.gid)) q.DirectEmpty[h.gid]=now;
                }
                // Ten one-minute observations of this receiver and our paid export slots.
                // Low bits record local stock, dispatchable ore, a backed-up mine, covered demand,
                // weak miners, a live mine and no idle ships across the receivers.
                // The high byte is the percentage of ship time spent away.
                private void SampleOre(Shortage q,long now)
                {
                    var h=OrePort(q);
                    if(h==null || GameMain.data==null || GameMain.data.galaxy==null || GameMain.history==null ||
                        now-q.SampleAt<3600 && q.SampleGid==h.gid) return;
                    int i=DemandSlot(h,q.Item);
                    if(i<0 || h.storage[i].localLogic!=ELogisticStorage.Supply) return;
                    if(q.OreSamples==null || q.SampleGid!=h.gid || now-q.SampleAt>7200)
                    {
                        q.OreSamples=new Queue<int>(10);
                        q.ShipTicks=q.FleetTicks=0;
                    }
                    if(now-q.SampleAt>7200) q.DirectEmpty.Clear();
                    q.SampleAt=now; q.SampleGid=h.gid;
                    SampleDirect(q,h,i,now);
                    int load=GameMain.history.logisticShipCarries;
                    int minimum=LogisticsSimulation.LoadMinimum(load,h.deliveryShips);
                    var slot=h.storage[i];
                    int sample=RemoteOreStation.Unreserved(slot)>=2*load ? 1 : 0;
                    bool idle=h.idleShipCount>0;
                    foreach(var other in landings)
                    {
                        if(other==h || !Ours(other)) continue;
                        int j=DemandSlot(other,q.Item);
                        if(j<0) continue;
                        SampleDirect(q,other,j,now);
                        if(other.idleShipCount>0) idle=true;
                        if(RemoteOreStation.Unreserved(other.storage[j])>=2*load) sample|=1;
                    }
                    if(!idle) sample|=64;
                    int busy=q.FleetTicks>0 ? (int)(100L*q.ShipTicks/q.FleetTicks) : 100*h.workShipCount/Math.Max(1,Ships(h));
                    sample|=busy<<8;
                    q.ShipTicks=q.FleetTicks=0;
                    if(slot.remoteDemandCount<=0 || slot.totalDemandCount<=0) sample|=8;
                    foreach(var c in b.parent.owner.SitesFor(q.Item))
                    {
                        var p=GameMain.data.galaxy.PlanetById(c.Planet);
                        if(p==null || p.loading || p.factoryLoading || p.factory==null || fading.Contains(c)) continue;
                        var f=p.factory;
                        if(f.transport==null || f.transport.stationPool==null || f.powerSystem==null ||
                            f.powerSystem.consumerPool==null || f.powerSystem.netPool==null || !c.Matches(f,false)) continue;
                        var s=c.Port(f,c.Gid);
                        if(s==null || s.storage==null || s.storage.Length==0 || !RemoteIndustry.Supplying(f,c,q.Item)) continue;
                        var store=s.storage[0];
                        if(RemoteOreStation.Unreserved(store)>=Math.Min(minimum,store.max)) sample|=2;
                        if(store.count*5L>=store.max*4L) sample|=4;
                        if(RemoteIndustry.PaidMiners(f,c,s,q.Item).Any(id=>
                            FactorySurvey.NetworkFraction(f.powerSystem,f.entityPool[id].powerConId,id)<.9)) sample|=16;
                        sample|=32;
                    }
                    if(q.OreSamples.Count==10) q.OreSamples.Dequeue();
                    q.OreSamples.Enqueue(sample);
                }
                private string LandingHold(bool extra=true)
                {
                    long now=GameMain.gameTick,until;
                    if(b.losses.Any(l=>l.S[0]=="Landing" && now-l.T[0]<(extra ? 648000 : 36000)))
                        return "철거한 수입 기지 재건 대기";
                    return b.plannerHold.TryGetValue("Landing",out until) && now<until ? "수입 기지 부지 재탐색 대기" : null;
                }
                private bool ChangedLanding(int item)
                {
                    return landings.Any(h=>Ours(h) && h.storage.Any(s=>s.itemId==item &&
                        (s.max<=0 || s.remoteLogic!=ELogisticStorage.Demand || s.localLogic!=ELogisticStorage.Supply ||
                        item==1120 && !h.includeOrbitCollector)));
                }
                private int LandingCount(int item)
                {
                    return Ports().Count(x=>DemandSlot(x,item)>=0);
                }
                private bool LandingLimit(Shortage q,int count)
                {
                    // A further ore landing is only asked for when ten ships of the last one
                    // are busy and its mines are full. One brings about 650 a minute.
                    if(count<(q.Item==1120 ? 2 : PlayerStock.Grown(b.f) ? 5 : 3)) return false;
                    if(!q.LimitTold) Note("landing limit item="+q.Item+" ports="+count);
                    q.LimitTold=true;
                    return true;
                }
                private bool SecondOre(Shortage q,StationComponent h)
                {
                    string hold=LandingHold();
                    if(hold!=null) return WaitFor(q,hold);
                    if(ChangedLanding(q.Item)) return WaitFor(q,q.Item==1120 ? "수소 수입 칸 설정 변경" : SlotChanged);
                    int count=LandingCount(q.Item);
                    if(LandingLimit(q,count)) return WaitFor(q,"수입 기지 증설 한도");
                    if(!ImportAllowed(q,"Landing") || q.Item!=1004 && GuardTower("Landing",0,1))
                        return WaitFor(q,"추가 수입 기지 건설 대기");
                    if(q.Item!=1120 && q.Moved && !q.Received)
                        return WaitFor(q,"추가 수입 기지 첫 화물 대기");
                    if(count>1 && Landed(q.Item)<=0) return WaitFor(q,"광석 수입 기지 수송량 재확인 대기");
                    bool titanium=q.Item==1004 && PlayerStock.Grown(b.f);
                    bool funded=!titanium || ExpeditionBill(1,1,true);
                    if(!LandingPower) { ImportPower(); return WaitFor(q,"수입 기지 전력 부족"); }
                    if(!funded) return WaitFor(q,q.Reason ?? LandingShortfall());
                    int ships=10;
                    bool launch=KeepLaunch();
                    while(ships>1 && !ExpeditionBill(ships,1,false,launch)) ships--;
                    if((ships>1 || !titanium || launch) && !ExpeditionBill(ships,1,true,launch))
                        return WaitFor(q,q.Reason ?? LandingShortfall());
                    b.attempts.TryGetValue("Landing",out b.failures);
                    RowShips=ships; moving=q;
                    if(!b.Row("Landing",0,0))
                    {
                        moving=null;
                        return WaitFor(q,"추가 수입 기지 부지 대기");
                    }
                    Note("ore landing order item="+q.Item+" prior="+h.gid+" ports="+count+" ships="+ships+" launchReserve="+launch);
                    return true;
                }
                internal int LandingShips
                {
                    get { return moving!=null && moving==active ? Math.Max(1,Math.Min(10,RowShips)) : 1; }
                }
                private bool DryOre(Shortage q)
                {
                    int ore=q.Item;
                    int other=ore==1004 ? 1003 : 1004;
                    if(ModeChanged(ore) || ChangedLanding(ore)) return WaitFor(q,SlotChanged);
                    var partner=other==1004 ? shortages[0] : shortages[1];
                    if(!Inlet(ore) && LandingLimit(q,LandingCount(ore))) return WaitFor(q,"수입 기지 증설 한도");
                    if(!Inlet(ore) || !Inlet(other) && !ModeChanged(other) && !Recovering(partner) &&
                        !b.PrivateItem(b.hub,other) && (OreSlot(other)>=0 || FreeSlot(b.hub)>=0) &&
                        !LandingLimit(partner,LandingCount(other)))
                    {
                        if(!b.OrderAllowed("MineInlet") || !Inlet(ore) && (b.PrivateItem(b.hub,ore) ||
                            OreSlot(ore)<0 && FreeSlot(b.hub)<0)) return WaitFor(q,"광석 수입 칸 부족");
                        b.name="MineInlet"; b.start=GameMain.gameTick; b.phase="gas inlet";
                        return true;
                    }
                    b.kitNeeds.Remove("MineFleet");
                    var h=OrePort(q);
                    if(!Ours(h) || !Serviced(b.f,h)) return WaitFor(q,"광석 수입 기지 전력 대기");
                    if(!GameMain.history.ItemUnlocked(Stellar) || !GameMain.history.ItemUnlocked(2301))
                        return WaitFor(q,"광산 연구 대기");
                    int living=Living(ore);
                    if(living>0)
                    {
                        if(shortages.Any(x=>x.FleetUntil>GameMain.gameTick && OrePort(x)==h)) return WaitFor(q,"광석 화물선 왕복 대기");
                        if(Ships(h)==0) return GrowFleet(q);
                        var samples=q.OreSamples;
                        if(samples==null || samples.Count<3 || q.SampleGid!=h.gid || GameMain.gameTick-q.SampleAt>7200)
                            return WaitFor(q,"광석 수송량 확인 대기");
                        int held=samples.Count(x=>(x&1)!=0), ready=samples.Count(x=>(x&2)!=0);
                        int busy=samples.Sum(x=>x>>8)/samples.Count, full=samples.Count(x=>(x&8)!=0);
                        int weak=samples.Count(x=>(x&16)!=0), backed=samples.Count(x=>(x&4)!=0);
                        int away=samples.Count(x=>(x&64)!=0);
                        int target=TargetRate(ore),source=SourceRate(ore);
                        double duty=Math.Max(b.used.At(ore),b.Required(b.totalNeed,ore));
                        double goal=duty>0 ? Math.Min(target,duty) : target;
                        // Existing smelters can be much smaller than the ingot load.
                        if(q.Early!=0) goal=Math.Max(goal,2*b.used.At(ore+102));
                        int n=samples.Count;
                        if(GameMain.gameTick>=q.Report || q.Pauses==0 || n==3 || n==10 && backed>=5 && away>=7 && busy>=80 &&
                            b.BalanceNote("ore flow"+ore,h.gid+"/"+Ships(h)))
                            Note("ore flow item="+ore+" gid="+h.gid+" sourcePM="+source+" targetPM="+target+
                                " dutyPM="+duty.ToString("0")+" landedPM="+Landed(ore)+" samples="+n+" held="+held+
                                " ready="+ready+" backed="+backed+" noIdle="+away+" busyPct="+busy+
                                " demandCovered="+full+" weak="+weak+" ships="+Ships(h));
                        if(held*5>=4*n || Landed(ore)>=goal)
                            return WaitFor(q,"광석 행성 내 운송 대기");
                        if(backed*2>=n && away*3>=2*n && busy>=80 && (samples.Last()&4)!=0)
                        {
                            if(Ships(h)<10) return GrowFleet(q);
                            if(q.Received || n==10) return SecondOre(q,h);
                        }
                        if(ready*2>=n || backed>0)
                        {
                            return WaitFor(q,full*2>=n ? "광석 수입 칸 여유 대기" : "광석 화물선 배차 대기");
                        }
                        if(weak*2>=n && GameMain.gameTick-Since(q)<216000)
                            return WaitFor(q,"광산 전력 복구 대기");
                        if(!Renewal(ore) && PendingMine(ore)==null && UnfinishedMine(ore,true)==null &&
                            (n<10 || samples.Count(x=>(x&32)!=0)<8 ||
                            q.Arrival==0 && GameMain.gameTick-Since(q)<72000))
                            return WaitFor(q,"광산 화물 도착 대기");
                        Note("ore mine short item="+ore+" sourcePM="+source+" landedPM="+Landed(ore)+" goal="+goal);
                    }
                    if(!ImportAllowed(q,"MineFleet")) return WaitFor(q,"광산 원정 재시도 대기");
                    var jobs=new List<ImportOrder>();
                    if(!Outpost(jobs,ore)) return WaitFor(q,q.Reason ?? "채굴 가능한 광맥 대기");
                    if(!Send(jobs)) return WaitFor(q,"화물선 재료 대기");
                    return true;
                }
                private int FreeSlot(StationComponent h)
                {
                    for(int i=0;h!=null && h.storage!=null && i<h.storage.Length;i++)
                    {
                        var s=h.storage[i];
                        if(!b.PrivateSlot(h,i) && s.itemId==0 && s.count==0 && s.localOrder==0 && s.remoteOrder==0 &&
                            (!(quotingLanding!=null || b.name=="LandingSlot") ||
                            s.keepMode==0 && !h.slots.Any(p=>p.beltId>0 && p.storageIdx==i+1))) return i;
                    }
                    return -1;
                }
                private bool GasDemand(StationComponent h)
                {
                    return GasBusy(h,false);
                }
                private bool GasBusy(StationComponent h,bool booked=true)
                {
                    if(!Ours(h) || !h.includeOrbitCollector || !landings.Contains(h) && !GasDock(h)) return false;
                    int i=DemandSlot(h,1120);
                    if(i<0) return false;
                    var s=h.storage[i];
                    // A full crew can reserve the entire slot before the first ship returns.
                    return s.localLogic==ELogisticStorage.Supply && (s.remoteDemandCount>0 && s.totalDemandCount>0 ||
                        booked && h.idleShipCount==0 && h.workShipCount>0);
                }
                private bool ShipShortage(Shortage q)
                {
                    // Quote one more ship, crediting any finished thrusters. The builder still pays the real bill.
                    int boosters=Math.Max(0,2-(int)InStock(1406));
                    var missing=new Dictionary<int,int>();
                    if(InStock(5002)==0)
                    {
                        if(InStock(1303)<10) missing[1303]=10;
                        if(InStock(1107)<10+5*boosters) missing[1107]=10+5*boosters;
                        if(InStock(1204)<5*boosters) missing[1204]=5*boosters;
                    }
                    if(missing.Count==0) return WaitFor(q,q.Reason ?? "화물선 재료 대기");
                    b.kitNeeds["ImportShips"]=missing;
                    string parts=string.Join(",",missing.Select(p=>p.Key+"x"+p.Value));
                    if(b.BalanceNote("ship parts",parts)) Note("fleet short item="+q.Item+" need="+parts);
                    return WaitFor(q,"화물선 재료 대기");
                }
                internal IEnumerable<int> FleetNeeds(Need walk)
                {
                    Dictionary<int,int> missing;
                    if(b.kitNeeds.TryGetValue("ImportShips",out missing) &&
                        shortages.Any(q=>Since(q)!=0 && q.Reason=="화물선 재료 대기" && !Recovering(q)))
                    {
                        b.Catalogue();
                        b.asking.Clear();
                        foreach(var part in missing.ToArray())
                        {
                            if(b.KitStock(part.Key)>=part.Value) continue;
                            var needs=new Rates{{part.Key,part.Value}};
                            foreach(int step in b.NeedItem(walk,part.Key,"ImportShips",needs,0)) yield return step;
                            if(walk.Done) yield break;
                        }
                    }
                    foreach(int step in b.NeedSteps(walk)) yield return step;
                }
                private bool GrowFleet(Shortage q)
                {
                    var h=q.Item==1120 ? (GasBusy(gasPort) && Ships(gasPort)<10 ? gasPort : secondGas) : OrePort(q);
                    if(!Ours(h) || !Serviced(b.f,h)) return WaitFor(q,q.Item==1120 ? "수소 수입 기지 전력 대기" : "광석 수입 기지 전력 대기");
                    int fleet=Ships(h);
                    int target=Math.Min(fleet+2,Math.Min(10,h.workShipDatas==null ? 0 : h.workShipDatas.Length));
                    if(target<=fleet || !b.OrderAllowed("ImportShips")) return WaitFor(q,"화물선 재료 대기");
                    if(target-fleet==2 && !ExpeditionBill(2,0,false)) target--;
                    // Each order costs two walks and a round trip of counting.
                    // With finished parts in stock one order brings the crew.
                    if(PlayerStock.Grown(b.f))
                        for(int crew=Math.Min(10,h.workShipDatas.Length);crew>target;crew--)
                            if(Funded(crew-fleet,0) && ExpeditionBill(crew-fleet,0,false)) { target=crew; break; }
                    if(!ExpeditionBill(target-fleet,0,true)) return ShipShortage(q);
                    b.kitNeeds.Remove("ImportShips");
                    berth=h; b.fleetTarget=target;
                    b.name="ImportShips"; b.start=GameMain.gameTick;
                    b.attempts.TryGetValue(b.name,out b.failures);
                    Note("fleet busy ore="+q.Item+" fleet="+fleet+" target="+target+" gid="+h.gid);
                    PrepareFleet(target);
                    return true;
                }
                private void WatchFleet(Shortage q,long now)
                {
                    var h=OrePort(q);
                    int away=0;
                    if(h!=null && h.workShipDatas!=null)
                        for(int i=0;i<h.workShipCount && i<h.workShipDatas.Length;i++)
                        {
                            var ship=h.workShipDatas[i];
                            int bit=1<<ship.shipIndex;
                            away|=bit;
                            if(ship.direction>0 && ship.itemId==q.Item && (bit&q.FleetAway)==0) q.FleetRun|=bit;
                        }
                    q.FleetAway&=away;
                    if((q.FleetRun & ~away)==0 && now<q.FleetUntil) return;
                    Note("fleet wait ended ore="+q.Item+" returned="+((q.FleetRun & ~away)!=0));
                    q.FleetUntil=0; q.Retry=0;
                    foreach(var other in shortages)
                        if(other!=q && other.Item!=1120 && other.Reason=="광석 화물선 왕복 대기" && OrePort(other)==h)
                            other.Retry=0;
                }
                private bool StaffPort(Shortage q,StationComponent h)
                {
                    if(!b.OrderAllowed("ImportShips") || h.workShipDatas==null || h.workShipDatas.Length==0 ||
                        !ExpeditionBill(1,0,true)) return WaitFor(q,q.Reason ?? "화물선 재료 대기");
                    berth=h; b.fleetTarget=h.workShipDatas.Length>=2 && ExpeditionBill(2,0,false) ? 2 : 1;
                    if(quotingLanding==shortages[0] && GameMain.gameTick<keepUntil) active=q;
                    b.name="ImportShips"; b.start=GameMain.gameTick;
                    b.attempts.TryGetValue(b.name,out b.failures);
                    Note("fleet gid="+h.gid+" target="+b.fleetTarget);
                    b.Start(new AutoBuilder(new Dictionary<int,int>{{5002,b.fleetTarget}},b.name,FactoryStock.In(b.f)),"fleet");
                    return true;
                }
                internal bool AwaitingGas
                {
                    get
                    {
                        var q=shortages[2];
                        return q.Since>0 && (q.Retry>GameMain.gameTick && q.Reason==null ||
                            q.GasSince!=0 && !q.GasHeld && PlayerStock.Grown(b.f)) && Receiver();
                    }
                }
                private bool DryGas(Shortage q)
                {
                    b.kitNeeds.Remove("GasFleet");
                    var h=GameMain.history;
                    var home=b.f.planet;
                    if(!home.star.planets.Any(p=>p!=null && p.type==EPlanetType.Gas && p.gasItems!=null && p.gasItems.Contains(1120)))
                        return WaitFor(q,"수소 공급 행성 없음");
                    if(ChangedLanding(1120)) return WaitFor(q,"수소 수입 칸 설정 변경");
                    if(!b.OrderAllowed("GasFleet") || !gas.Intact(home)) return WaitFor(q,"수소 수입 재시도 대기");
                    int installed;
                    double rated=RemoteGas.Hydrogen(home,out installed);
                    if(installed==0 && (!h.TechUnlocked(1606) || !h.RecipeUnlocked(111) || !h.ItemUnlocked(ItemProto.stationCollectorId)))
                        return WaitFor(q,"궤도 채집기 연구 대기");
                    if(!PickGasPort(true) || !b.Standing(gasPort) || gasSlot>=0 && b.PrivateSlot(gasPort,gasSlot))
                        return WaitFor(q,"수소 수입 칸 부족");
                    if(gasPort!=b.hub && !Receiver() && !Serviced(b.f,gasPort)) return WaitFor(q,"수입 기지 전력 부족");
                    if(Ships(gasPort)==0) return StaffPort(q,gasPort);
                    if(!Receiver())
                    {
                        if(!b.SwitchAllowed("GasInlet")) return WaitFor(q,"수소 수입 설정 대기");
                        gasTarget=0;
                    }
                    else
                    {
                        if(LandingStock>=DryLanding) return WaitFor(q,"수소 행성 내 운송 대기");
                        TrackCollector(q,GameMain.gameTick);
                        int collectors;
                        long waiting=WaitingGas(true,out collectors);
                        if(collectors>0 && waiting>=2L*h.logisticShipCarries*collectors)
                        {
                            bool first=GasBusy(gasPort),second=GasBusy(secondGas);
                            if(GameMain.gameTick>=q.Report || b.BalanceNote("gas backlog",first+"/"+second+"/"+(gasBusySince>0)))
                                Note("gas backlog waiting="+waiting+" collectors="+collectors+" load="+h.logisticShipCarries+
                                    " idle="+((first ? gasPort.idleShipCount : 0)+(second ? secondGas.idleShipCount : 0))+
                                    " eligible="+first+"/"+second+" busySince="+gasBusySince);
                            if(!first && !second || gasBusySince==0 || GameMain.gameTick-gasBusySince<3600 ||
                                first && gasPort.idleShipCount>0 || second && secondGas.idleShipCount>0)
                                return WaitFor(q,"수소 화물선 배차 대기");
                            if(ExtraGasInlet()) return true;
                            if(first && Ships(gasPort)<10 || second && Ships(secondGas)<10) return GrowFleet(q);
                            if(secondGas!=null) return WaitFor(q,"수소 화물선 운송 대기");
                            return SecondOre(q,gasPort);
                        }
                        if(q.GasHeld) { q.Reason=GasHold; q.Retry=GameMain.gameTick+3600; return false; }
                        if(q.GasSince!=0) return WaitFor(q,"수소 화물 도착 대기");
                        if(!h.TechUnlocked(1606) || !h.RecipeUnlocked(111) || !h.ItemUnlocked(ItemProto.stationCollectorId) ||
                            b.parent.owner.CollectorParked || gas.Receipts.Count>=GasLimit ||
                            !gas.Survey(home,Math.Min(10,GasLimit-gas.Receipts.Count)))
                            return WaitFor(q,"궤도 채집기 설치 대기");
                        double local=Math.Max(0,b.RunningGas-b.Gas-b.Delivery(1120));
                        double shortage=Math.Max(b.used.At(1120),b.totalNeed.At(1120))-local-Math.Max(rated,b.Delivery(1120));
                        int wanted=Math.Min(gas.Count,Math.Max(1,LogisticsSimulation.CollectorsNeeded(shortage,gas.PerMinute)));
                        gasTarget=GasLot(wanted);
                        if(gasTarget>0 && gasTarget<4 && wanted>gasTarget && committed==0 && PlayerStock.Grown(b.f))
                        {
                            // Charging and flying take nearly as long for one collector as for five.
                            // Give the stock a little time, but never more than ten minutes.
                            long now=GameMain.gameTick;
                            if(smallGas==0)
                            {
                                smallGas=now;
                                Note("gas small lot="+gasTarget+" wanted="+wanted+" until="+(now+36000));
                            }
                            if(now-smallGas<36000)
                            {
                                // Look again every minute. This pause must not lengthen later ones.
                                int pauses=q.Pauses;
                                gasTarget=0;
                                bool held=WaitFor(q,"궤도 채집기 재료 대기");
                                q.Pauses=pauses;
                                q.Retry=Math.Min(q.Retry,now+3600);
                                return held;
                            }
                        }
                        if(gasTarget==0 || !GasReady())
                        {
                            Dictionary<int,int> shortKit;
                            if(GameMain.gameTick>=q.Report && b.kitNeeds.TryGetValue("GasFleet",out shortKit))
                                Note("gas short wanted="+wanted+" bill="+string.Join(",",shortKit.Select(p=>p.Key+"x"+p.Value)));
                            return WaitFor(q,"궤도 채집기 재료 대기");
                        }
                        if(gas.Count>gasTarget) gas.Sites.RemoveRange(gasTarget,gas.Count-gasTarget);
                        committed=gasTarget; preparation=0; smallGas=0;
                        Note("gas order="+gasTarget+" installed="+installed+" port="+gasPort.gid+" dry10=True"+
                            " shortagePM="+shortage.ToString("0.#")+" yield="+gas.PerMinute.ToString("0.#")+" wanted="+wanted+
                            " r111="+Ingredients(LDB.recipes.Select(111)));
                    }
                    b.name="GasFleet"; b.start=GameMain.gameTick; b.phase="orbit";
                    b.attempts.TryGetValue(b.name,out b.failures);
                    return true;
                }
                private void Opened(Shortage q)
                {
                    if(q==null) return;
                    Progress(q);
                    if(q.Item==1120 && Receiver() && RemoteGas.Installed(b.f.planet)>0)
                        q.Retry=GameMain.gameTick+36000;
                    active=null;
                }

                private readonly OrbitalOrder gas=new OrbitalOrder();
                private StationComponent gasPort,secondGas,pendingGas;
                private int secondSlot=-1,lowSamples;
                private double tripSeconds;
                private BatteryCharge charge;
                private RemoteProject carrier;
                private int gasSlot=-1, gasTarget, gasLast, gasFlow;
                private long gasAbsent,gasWork;
                private int gasTrips,preparation,committed;
                private bool receivedGas,loggedRecipe,orbitCargo,icePlanned;
                private double landedHydrogen;
                internal readonly bool IceGiant;
                internal double GasSupply
                {
                    get
                    {
                        int count;
                        if(!receivedGas || !Receiver()) return 0;
                        double rate=RemoteGas.Hydrogen(b.f.planet,out count);
                        if(IceGiant) return Math.Min(rate,landedHydrogen);
                        return count==gas.Receipts.Count && gas.PerMinute>0 ? count*gas.PerMinute : rate;
                    }
                }
                // Ten collectors carry the opening. When rockets are made the
                // wells are worn, and nothing at home replaces their hydrogen
                // or the oil that reforming makes from it.
                private int GasLimit { get { return IceGiant || PlayerStock.Grown(b.f) ? 40 : !b.feeds.Contains(6005) ? 5 : b.installed.Contains("Rocket") ? 20 : 10; } }
                private static int DryLanding { get { return Math.Max(1000,2*GameMain.history.logisticShipCarries); } }
                internal int Collectors
                {
                    get
                    {
                        if(!receivedGas || !Receiver()) return 0;
                        int count;
                        RemoteGas.Hydrogen(b.f.planet,out count);
                        return count;
                    }
                }

                private bool Receiver()
                {
                    if(gasPort==null || gasPort.storage==null || !b.parent.owner.Owns(b.f.planet,gasPort) || gasSlot<0 ||
                        gasSlot>=gasPort.storage.Length || !gasPort.includeOrbitCollector) return false;
                    var s=gasPort.storage[gasSlot];
                    return s.itemId==1120 && s.max>0 && s.localLogic==ELogisticStorage.Supply &&
                        s.remoteLogic==ELogisticStorage.Demand;
                }
                internal bool GasDock(StationComponent station)
                {
                    return station!=null && (station==gasPort || station==secondGas);
                }
                internal int LandingStock { get { return Receiver() ? LandedGas() : SecondLanding(); } }
                private int LandedGas()
                {
                    return gasPort.storage[gasSlot].count+SecondLanding();
                }
                private int SecondLanding()
                {
                    return secondGas!=null && secondGas.storage!=null && secondSlot>=0 && secondSlot<secondGas.storage.Length &&
                        b.parent.owner.Owns(b.f.planet,secondGas) &&
                        secondGas.storage[secondSlot].itemId==1120 ? secondGas.storage[secondSlot].count : 0;
                }
                private long WaitingGas(bool grown,out int count)
                {
                    count=0;
                    long waiting=0;
                    foreach(var site in gas.Receipts)
                    {
                        if(!grown && site.Planet!=gas.World.id) continue;
                        var p=grown ? b.f.planet.star.planets.FirstOrDefault(x=>x!=null && x.id==site.Planet) : gas.World;
                        if(p==null || grown && (p.loading || p.factoryLoading)) continue;
                        var f=p.factory;
                        if(f==null || f.entityPool==null || f.transport==null || f.transport.stationPool==null ||
                            site.Station<=0 || site.Station>=f.entityCursor || site.Station>=f.entityPool.Length) continue;
                        var entity=f.entityPool[site.Station];
                        if(entity.id!=site.Station || entity.stationId<=0 || entity.stationId>=f.transport.stationCursor ||
                            entity.stationId>=f.transport.stationPool.Length) continue;
                        var station=f.transport.GetStationComponent(entity.stationId);
                        if(station==null || station.storage==null || !station.isCollector ||
                            station.entityId!=entity.id || station.gid!=site.Gid) continue;
                        count++;
                        waiting+=station.storage.Where(s=>s.itemId==1120).Sum(s=>(long)RemoteOreStation.Unreserved(s));
                    }
                    return waiting;
                }
                // If ships leave gas waiting offshore for two consecutive
                // windows, share an existing import tower and its paid fleet.
                private bool ExtraGasInlet()
                {
                    if(secondGas!=null || lowSamples<2 && active!=shortages[2] || !Receiver() || !Ready("GasInlet") ||
                        !gas.Intact(b.f.planet) || !b.DryInput(1120)) return false;
                    int load=GameMain.history.logisticShipCarries;
                    if(LandedGas()>=DryLanding || gas.World==null || gas.World.factory==null) return false;
                    bool grown=PlayerStock.Grown(b.f);
                    int count;
                    long waiting=WaitingGas(grown,out count);
                    if(grown ? count==0 || waiting<2L*load*count : waiting<2*load) return false;
                    if(grown && (gasBusySince==0 || GameMain.gameTick-gasBusySince<3600 || !GasBusy(gasPort) ||
                        ChangedLanding(1120) || LandingLimit(shortages[2],LandingCount(1120)))) return false;
                    pendingGas=landings.Where(s=>s!=null && s.storage!=null && s!=gasPort &&
                        (grown ? Ours(s) && FreeGasSlot(s)>=0 && s.idleShipCount>0 : s!=b.hub && Ships(s)>=4) &&
                        b.parent.owner.Owns(b.f.planet,s) && s.storage.Any(t=>t.itemId==0))
                        .OrderByDescending(Ships).FirstOrDefault();
                    if(pendingGas==null) return false;
                    if(grown) Note("gas inlet reuse gid="+pendingGas.gid+" idle="+pendingGas.idleShipCount);
                    b.name="GasInlet"; b.phase="gas inlet"; b.start=GameMain.gameTick;
                    return true;
                }
                internal bool OpenGasInlet()
                {
                    if(b.name=="LandingSlot") return MoveSlot();
                    if(b.name=="Lifeline") return FetchOre();
                    if(b.name=="MineInlet")
                    {
                        if(active==null || active.Item==1120 || GameMain.gameTick-b.start>10800 ||
                            !b.Standing(b.hub) || !b.parent.owner.Owns(b.f.planet,b.hub))
                            throw new ProductionSiteUnavailable("ore hub changed");
                        if(!b.Near(b.hub)) return true;
                        b.SupplyHub();
                        if(!Inlet(active.Item)) throw new ProductionSiteUnavailable("ore slot changed");
                        Opened(active);
                        b.End("opened"); return true;
                    }
                    if(iceSlot<0 && icePort!=null)
                    {
                        int free=FreeIceSlot(icePort);
                        if(free<0) { icePort=null; b.End("changed"); return true; }
                        if(!b.Near(icePort)) return true;
                        b.f.transport.SetStationStorage(icePort.id,free,1011,10000,ELogisticStorage.Supply,
                            ELogisticStorage.Demand,b.actor);
                        if(IceGiant) icePort.includeOrbitCollector=true;
                        iceSlot=free; b.RememberSettings(icePort);
                        FactoryStock.Changed(b.f);
                        Note("fire ice inlet gid="+icePort.gid+" slot="+free);
                        b.End("opened"); return true;
                    }
                    if(pendingGas==null || !b.parent.owner.Owns(b.f.planet,pendingGas))
                        throw new ProductionSiteUnavailable("gas inlet changed");
                    if(PlayerStock.Grown(b.f) && (GameMain.gameTick-b.start>10800 || !Ours(pendingGas)))
                        throw new ProductionSiteUnavailable("gas inlet changed");
                    if(!b.Near(pendingGas)) return true;
                    if(PlayerStock.Grown(b.f) && (!Receiver() || FreeGasSlot(pendingGas)<0 || ChangedLanding(1120) ||
                        LandingLimit(shortages[2],LandingCount(1120))))
                        throw new ProductionSiteUnavailable("gas inlet changed");
                    int slot=PlayerStock.Grown(b.f) ? FreeSlot(pendingGas) :
                        Array.FindIndex(pendingGas.storage,s=>s.itemId==0 && s.count==0 && s.localOrder==0 && s.remoteOrder==0);
                    if(slot<0) throw new ProductionSiteUnavailable("no second gas inlet");
                    SetSecondGas(pendingGas,slot,PlayerStock.Grown(b.f) ? LandingSize(1120) : 2500);
                    pendingGas=null;
                    if(active==shortages[2]) Opened(active);
                    b.End("opened");
                    return true;
                }
                private void SetSecondGas(StationComponent h,int slot,int max)
                {
                    b.f.transport.SetStationStorage(h.id,slot,1120,max,ELogisticStorage.Supply,ELogisticStorage.Demand,b.actor);
                    h.includeOrbitCollector=true; b.RememberSettings(h);
                    secondGas=h; secondSlot=slot;
                    FactoryStock.Changed(b.f);
                    Note("hydrogen second="+secondGas.gid+" ships="+Ships(secondGas)+" max="+h.storage[slot].max);
                }
                private const string GasHold="궤도 채집기 수소 운송 미확인";
                private int gasCursor=1;
                private long gasRoute,nextGasScan;
                private long gasBusySince;
                private long smallGas;
                private bool gasIdle,gasWorking;
                private void TrackCollector(Shortage q,long now)
                {
                    int n=gas.Receipts.Count;
                    // The first surviving receipt marks this lot. A ship from any member proves it.
                    int placed=carrier==null ? 0 : Math.Min(n,carrier.InstalledCollectors);
                    if(placed==0 && q.GasGid>0)
                        for(int i=n-1;i>=0;i--) if(gas.Receipts[i].Gid==q.GasGid) return;
                    int gid=n==0 ? 0 : gas.Receipts[n-Math.Max(1,placed)].Gid;
                    if(q.GasGid==gid) return;
                    if(q.Reason==GasHold) q.Reason=null;
                    q.GasGid=gid; q.GasSince=gid==0 ? 0 : now; q.GasHeld=false;
                    q.GasRoute=gasRoute=nextGasScan=0; gasCursor=1;
                    gasBusySince=0; gasIdle=gasWorking=false;
                    Note("collector watch gid="+gid+" since="+q.GasSince);
                }
                private bool WatchedGas(Shortage q,int gid)
                {
                    if(q.GasSince==0 || gid<=0 || q.GasGid<=0) return false;
                    for(int i=gas.Receipts.Count-1;i>=0;i--)
                    {
                        if(gas.Receipts[i].Gid==gid)
                        {
                            var p=GameMain.data.galaxy==null ? null : GameMain.data.galaxy.PlanetById(gas.Receipts[i].Planet);
                            return p!=null && p.factory!=null && p.factory.transport!=null && p.factory.transport.stationPool!=null &&
                                gas.Receipts[i].Collector(p.factory);
                        }
                        if(gas.Receipts[i].Gid==q.GasGid) break;
                    }
                    return false;
                }
                private bool HydrogenPort(StationComponent h,int slot)
                {
                    return h!=null && h.isStellar && !h.isCollector && h.storage!=null && h.workShipDatas!=null &&
                        slot>=0 && slot<h.storage.Length && h.storage[slot].itemId==1120 &&
                        (h.storage[slot].localLogic==ELogisticStorage.Supply || FactoryStock.Generation(b.f,h.entityId)>0);
                }
                // The game compacts the work array when the ship unloads. Follow its
                // disk index, not its array position or a net change in tower stock.
                private void WatchHomeGas(long now)
                {
                    var q=shortages[2];
                    if(q.Since==0 && gas.Receipts.Count==0 && q.GasGid==0 || b.f==null || b.f.planet==null || b.f.transport==null ||
                        b.f.transport.stationPool==null || GameMain.data==null || !PlayerStock.Grown(b.f)) return;
                    var net=GameMain.data.galacticTransport;
                    if(net==null || net.stationPool==null) return;
                    TrackCollector(q,now);
                    if(q.Since==0 && q.GasSince==0 && q.GasDock==0) { gasBusySince=0; return; }
                    if(q.GasDock>0)
                    {
                        var h=q.GasDock<net.stationCursor && q.GasDock<net.stationPool.Length ? net.stationPool[q.GasDock] : null;
                        int slot=h==null || h.storage==null ? -1 : Array.FindIndex(h.storage,s=>s.itemId==1120);
                        if(HydrogenPort(h,slot) && h.gid==q.GasDock && h.planetId==b.f.planetId)
                        {
                            bool flying=false;
                            for(int i=0;i<h.workShipCount && i<h.workShipDatas.Length;i++)
                            {
                                var ship=h.workShipDatas[i];
                                if(ship.shipIndex!=q.GasShip) continue;
                                if(ship.direction>=0 || ship.otherGId!=q.GasFrom || ship.itemId!=1120 || ship.itemCount<=0)
                                    q.GasDock=0;
                                flying=true; break;
                            }
                            if(!flying)
                            {
                                bool watched=WatchedGas(q,q.GasFrom);
                                if(q.Arrival==0 || watched)
                                    Note("hydrogen landed collector="+q.GasFrom+" home="+q.GasDock);
                                q.Arrival=now;
                                if(watched)
                                {
                                    q.GasSince=0; q.GasHeld=false;
                                    Progress(q);
                                }
                                q.GasDock=0;
                            }
                        }
                        else q.GasDock=0;
                    }
                    if(now<nextGasScan) return;
                    var tr=b.f.transport;
                    int end=Math.Min(tr.stationCursor,tr.stationPool.Length);
                    int stop=Math.Min(end,gasCursor+16);
                    for(;gasCursor<stop;gasCursor++)
                    {
                        var h=tr.stationPool[gasCursor];
                        if(h==null || h.id!=gasCursor || !h.isStellar || h.storage==null) continue;
                        int slot=Array.FindIndex(h.storage,x=>x.itemId==1120);
                        if(!HydrogenPort(h,slot)) continue;
                        var s=h.storage[slot];
                        if(Ours(h) && (GasDock(h) || landings.Contains(h)) && !b.PrivateSlot(h,slot))
                        {
                            gasIdle|=h.idleShipCount>0 && GasDemand(h);
                            gasWorking|=h.workShipCount>0;
                            gasRoute=unchecked((gasRoute*1000003+h.gid)*100003+s.max);
                            gasRoute=unchecked(gasRoute*65537+slot*1024+Ships(h)*64+(int)s.remoteLogic*16+
                                (int)s.localLogic*4+(h.includeOrbitCollector ? 2 : 0)+(WorkingPower(b.f,h.pcId) ? 1 : 0));
                        }
                        if(q.GasDock>0 && WatchedGas(q,q.GasFrom)) continue;
                        for(int i=0;i<h.workShipCount && i<h.workShipDatas.Length;i++)
                        {
                            var ship=h.workShipDatas[i];
                            int from=ship.otherGId;
                            if(ship.direction>=0 || ship.itemId!=1120 || ship.itemCount<=0 || from<=0 ||
                                from>=net.stationCursor || from>=net.stationPool.Length || q.GasDock>0 && !WatchedGas(q,from)) continue;
                            var source=net.stationPool[from];
                            if(source==null || !source.isCollector || source.gid!=from) continue;
                            q.GasDock=h.gid; q.GasShip=ship.shipIndex; q.GasFrom=from;
                            if(WatchedGas(q,from)) break;
                        }
                    }
                    if(gasCursor<end) return;
                    gasCursor=1; nextGasScan=now+60;
                    if(gasIdle || !gasWorking || q.GasRoute!=gasRoute) gasBusySince=0;
                    else if(gasBusySince==0) gasBusySince=now;
                    gasIdle=gasWorking=false;
                    if(q.GasHeld && (q.GasRoute!=gasRoute || now-q.GasSince>=216000))
                    {
                        Note("collector "+(q.GasRoute!=gasRoute ? "route changed" : "watch retry")+" gid="+q.GasGid);
                        q.GasHeld=false; q.GasSince=now; q.Retry=0; q.Reason=null;
                    }
                    q.GasRoute=gasRoute; gasRoute=0;
                    bool inbound=q.GasDock>0 && WatchedGas(q,q.GasFrom);
                    if(q.GasSince!=0 && now-q.GasSince>=(inbound ? 144000 : 72000) && !q.GasHeld)
                    {
                        q.GasHeld=true; q.Reason=GasHold;
                        Note("collector held gid="+q.GasGid+" reason="+(inbound ? "ship overdue" : "no home pickup")+" ticks="+(now-q.GasSince));
                    }
                }
                // A favour, a visit or a fault can swallow a whole ten-minute mark.
                // Divide by the time the count really covers.
                private long flowMark=-1,gasMark=-1;
                private static double FlowMinutes(ref long mark,long now)
                {
                    double minutes=mark<0 || now<=mark ? 10 : Math.Max(10,(now-mark)/3600d);
                    mark=now;
                    return minutes;
                }
                private void WatchHydrogen(long now)
                {
                    if(!Receiver()) { if(now%36000==0) gasMark=now; return; }
                    if(!receivedGas && gasPort.workShipDatas!=null)
                    {
                        var net=GameMain.data.galacticTransport;
                        for(int i=0;i<gasPort.workShipCount && i<gasPort.workShipDatas.Length;i++)
                        {
                            var ship=gasPort.workShipDatas[i];
                            if(ship.direction>0 || ship.itemId!=1120 || ship.itemCount<=0 ||
                                ship.otherGId<=0 || ship.otherGId>=net.stationCursor) continue;
                            var source=net.stationPool[ship.otherGId];
                            if(source!=null && source.isCollector && source.gid==ship.otherGId) orbitCargo=true;
                        }
                    }
                    int n=LandedGas();
                    if(n>gasLast)
                    {
                        gasFlow+=n-gasLast;
                        if(!receivedGas && (orbitCargo || gas.Receipts.Count>0 && !UnreceivedCollectors))
                        {
                            Note("hydrogen first="+(n-gasLast)+" gid="+gasPort.gid);
                            b.feeds.Add(1120);
                            receivedGas=true;
                        }
                    }
                    gasLast=n;
                    if(now%36000!=0) return;
                    var h=GameMain.history;
                    double minutes=FlowMinutes(ref gasMark,now);
                    if(IceGiant) landedHydrogen=gasFlow/minutes;
                    lowSamples=receivedGas && n<DryLanding ? lowSamples+1 : 0;
                    if(receivedGas && gas.World!=null)
                        tripSeconds=FreightNetwork.FlightSeconds(b.f.planet,gas.World,gasPort,1120,h);
                    // A supplied tower with all its drones out and empty
                    // buyers needs local carrying capacity, not a gas flight.
                    if(!b.feeds.Contains(6005) && n>=1000 && gasPort.idleDroneCount==0 && gasPort.workDroneCount>0 && b.DryInput(1120) && b.crews.ContainsKey(gasPort))
                        b.crews[gasPort]=Math.Min(LDB.items.Select(2104).prefabDesc.stationMaxDroneCount,Math.Min(90,Math.Max(b.crews[gasPort],gasPort.workDroneCount+20)));
                    Note("hydrogen landedPM="+(gasFlow/minutes).ToString("0.0")+" held="+n+
                        " collectors="+Collectors+" awayTicks="+gasAbsent+" ships="+Ships(gasPort)+
                        " dry="+b.DryInput(1120)+" blocked="+b.blockedRates.At(1120)+" fullLanding="+(n>=2000)+
                        " drones="+(gasPort.idleDroneCount+gasPort.workDroneCount)+" cargo="+
                        h.logisticShipCarries+"/"+h.logisticDroneCarries+" work="+gasPort.workShipCount+"/"+gasPort.workDroneCount+
                        " flightSeconds="+tripSeconds.ToString("0.0")+" shipCeiling="+
                        (tripSeconds>0 ? (Ships(gasPort)*h.logisticShipCarries*60/tripSeconds).ToString("0") : "?"));
                    gasFlow=0;
                }
                private static string Ingredients(RecipeProto recipe)
                {
                    return string.Join(",",recipe.Items.Select((id,i)=>id+"x"+recipe.ItemCounts[i]));
                }
                private int Held(int id) { return RemoteIndustry.Spendable(b.actor,id); }
                private long gasCheck;
                private StationComponent crystal;
                internal void ReserveContainers(StationComponent station)
                {
                    int free=Array.FindIndex(station.storage,s=>s.itemId==0 && s.count==0 && s.localOrder==0 && s.remoteOrder==0);
                    if(free<0) return;
                    b.f.transport.SetStationStorage(station.id,free,1206,40,ELogisticStorage.Demand,
                        ELogisticStorage.None,b.actor);
                    crystal=station;
                    int alloy=Array.FindIndex(station.storage,s=>s.itemId==0 && s.count==0 && s.localOrder==0 && s.remoteOrder==0);
                    if(alloy>=0) b.f.transport.SetStationStorage(station.id,alloy,1107,140,ELogisticStorage.Demand,
                        ELogisticStorage.None,b.actor);
                    b.RememberSettings(station);
                }
                internal StationComponent AlloyBank { get { return AlloyReserve()>0 ? crystal : null; } }
                internal int AlloyReserve()
                {
                    return crystal!=null && crystal.storage!=null && b.owned.Contains(crystal) && b.f.transport.GetStationComponent(crystal.id)==crystal ?
                        crystal.storage.Where(s=>s.itemId==1107 && s.localLogic==ELogisticStorage.Demand)
                            .Sum(s=>RemoteOreStation.Unreserved(s)) : 0;
                }
                internal StationComponent Containers
                {
                    get
                    {
                        return crystal!=null && b.owned.Contains(crystal) &&
                            b.f.transport.GetStationComponent(crystal.id)==crystal &&
                            crystal.storage.Any(s=>s.itemId==1206 && s.localLogic==ELogisticStorage.Demand &&
                                RemoteOreStation.Unreserved(s)>0) ? crystal : null;
                    }
                }
                private bool KeepLaunch()
                {
                    return b.LaunchWanted || b.installed.Any(LaunchCrew) || b.kitNeeds.Keys.Any(LaunchCrew);
                }
                private static int LaunchKeep(int id)
                {
                    return id==1205 ? 60 : id==1107 ? 30 : id==1303 ? 40 : id==1206 ? 20 : id==1305 ? 8 : 0;
                }
                // Quote the entire paid load once, including the raw inputs to craft missing parts.
                private int GasLot(int wanted)
                {
                    var stock=new Dictionary<int,long>();
                    bool launch=KeepLaunch();
                    int collector=ItemProto.stationCollectorId;
                    if(b.actor==null || b.actor.package==null || b.actor.package.grids==null || b.actor.mecha==null) return 0;
                    int free=StudyCargo.FreeSlots(b.actor.package);
                    var partProto=LDB.items.Select(collector);
                    if(partProto==null || partProto.StackSize<=0) return 0;
                    int study=ReactorFuel.Room(b.actor.package,partProto)-StudyCargo.ParcelRoom(b.actor,partProto);
                    int usable=Math.Max(0,free-study/partProto.StackSize);
                    long reserved=FactoryStock.InstallationNeeds(b.f).Due(2207);
                    for(int n=wanted;n>0;n--)
                    {
                        var bill=new Dictionary<int,int>{{collector,n},{1405,1}};
                        int room=usable;
                        bool fits=true;
                        foreach(int id in new[]{collector,2207,2206,1406,Stellar,Planetary,1405})
                        {
                            int units;
                            if(!bill.TryGetValue(id,out units)) continue;
                            long have=GasStock(stock,id);
                            if(id==2207)
                            {
                                if(reserved>int.MaxValue-units) { fits=false; break; }
                                units+=(int)reserved;
                            }
                            bill[id]=units;
                            int make=units-(int)Math.Min(units,have);
                            if(make<=0) continue;
                            if(id==Stellar && reserve && GasStock(stock,Planetary)+GasStock(stock,1106)/40<=make)
                            { fits=false; break; }
                            if(id==2207)
                            {
                                if(make>200) { fits=false; break; }
                                bill[2206]=make;
                                continue;
                            }
                            var itemProto=LDB.items.Select(id);
                            var recipe=id==collector ? LDB.recipes.Select(111) : itemProto==null ? null : itemProto.maincraft;
                            int index=recipe==null ? -1 : Array.IndexOf(recipe.Results,id);
                            if(index<0 || recipe.ResultCounts[index]<=0 || !GameMain.history.RecipeUnlocked(recipe.ID))
                            { fits=false; break; }
                            int runs=1+(make-1)/recipe.ResultCounts[index];
                            for(int j=0;j<recipe.Items.Length;j++)
                            {
                                int item=recipe.Items[j],part=recipe.ItemCounts[j],priorCount;
                                if(id==collector && item==1406) part=Math.Max(25,part);
                                bill.TryGetValue(item,out priorCount);
                                bill[item]=priorCount+runs*part;
                            }
                        }
                        if(!fits) continue;
                        foreach(var p in bill)
                        {
                            int id=p.Key;
                            int keep=launch ? LaunchKeep(id) : 0;
                            if(id!=collector && id!=2207 && id!=2206 && id!=1406 && id!=Stellar && id!=Planetary && id!=1405 &&
                                GasStock(stock,id)<p.Value+keep)
                            {
                                if(n==1) b.kitNeeds["GasFleet"]=new Dictionary<int,int>{{id,p.Value+keep}};
                                fits=false; break;
                            }
                            int add=p.Value-Held(id);
                            if(add<=0) continue;
                            var proto=LDB.items.Select(id);
                            if(proto==null || proto.StackSize<=0) { fits=false; break; }
                            int stack=proto.StackSize;
                            int own=Math.Max(0,ReactorFuel.Room(b.actor.package,proto)-free*stack);
                            if(add>own) room-=1+(add-own-1)/stack;
                        }
                        if(fits && room>=0) return n;
                        if(n==1 && room<0) b.RequestRoom("kit",0);
                    }
                    return 0;
                }
                private long GasStock(Dictionary<int,long> stock,int id)
                {
                    long have;
                    if(stock.TryGetValue(id,out have)) return have;
                    have=id==Planetary ? b.Available(id,false) : b.KitStock(id);
                    if(id==1107 && b.name!="GasFleet" && crystal!=null && !b.PrivateItem(crystal,id)) have+=AlloyReserve();
                    if(id==1206 && crystal!=null && crystal.storage!=null && Containers!=null && !b.PrivateItem(crystal,id))
                        have+=crystal.storage.Where(s=>s.itemId==id && s.localLogic==ELogisticStorage.Demand).Sum(s=>(long)RemoteOreStation.Unreserved(s));
                    return stock[id]=have;
                }
                private int CellsDue()
                {
                    return (int)Math.Min(200,Math.Max(0,20L*(gasTarget-Held(ItemProto.stationCollectorId))+
                        FactoryStock.InstallationNeeds(b.f).Due(2207)-Held(2207)));
                }
                // Price the complete rack and one assembly lot. The alloy
                // and container buffers are smaller than a whole flight.
                // Recheck between lots and yield the builder when short.
                private bool GasReady()
                {
                    if(Held(ItemProto.stationCollectorId)>=gasTarget || active!=null && b.KitStock(ItemProto.stationCollectorId)>=gasTarget) return true;
                    if((risk || YoungLanding) && GuardTower("GasFleet",0,Math.Max(0,gasTarget-(int)b.KitStock(ItemProto.stationCollectorId)))) return false;
                    if(active!=null)
                    {
                        if(b.name!="GasFleet") return true;
                        int paid=GasLot(gasTarget);
                        if(paid<=0) return false;
                        if(paid<gasTarget)
                        {
                            Note("gas lot reduced from="+gasTarget+" to="+paid);
                            gasTarget=paid;
                            if(gas.Count>paid) gas.Sites.RemoveRange(paid,gas.Count-paid);
                        }
                        return true;
                    }
                    int due=CellsDue();
                    int cells=active!=null && b.KitStock(2207)>=Held(2207)+due ? 0 : Math.Max(0,due-(int)b.KitStock(2206));
                    int boosters=Math.Max(0,20-(int)b.KitStock(1406));
                    bool tower=b.KitStock(2104)<1;
                    bool baseTower=tower && b.Available(Planetary,false)<1;
                    int containers=tower ? (baseTower ? 40 : 20) : 0;
                    long supply=b.KitStock(1206)+(Containers==null ? 0 :
                        crystal.storage.Where(s=>s.itemId==1206).Sum(s=>RemoteOreStation.Unreserved(s)));
                    var bill=new Dictionary<int,int>{{1113,3*cells},{1205,50+cells},{1204,5*boosters},
                        {1107,5*boosters+(tower ? 40 : 0)},{1206,containers}};
                    long alloy=b.KitStock(1107)+(b.name=="GasFleet" ? 0 : AlloyReserve());
                    var missing=bill.Where(p=>p.Value>0 && (p.Key==1206 ? supply : p.Key==1107 ? alloy : b.KitStock(p.Key))<p.Value)
                        .ToDictionary(p=>p.Key,p=>p.Value);
                    if(missing.Count>0) b.kitNeeds["GasFleet"]=missing;
                    bool ready=b.KitStock(1113)>=3*cells && b.KitStock(1205)>=50+cells &&
                        b.KitStock(1204)>=5*boosters && alloy>=5*boosters+(tower ? 40 : 0) &&
                        supply>=containers && (!baseTower ||
                            b.KitStock(1103)>=40 && b.KitStock(1106)>=40 && b.KitStock(1303)>=40);
                    if(!ready && active==null && GameMain.gameTick>=gasCheck)
                    {
                        gasCheck=GameMain.gameTick+7200;
                        Note("gas wait cells="+cells+" containers="+supply+"/"+containers+" stock="+
                            string.Join(",",new[]{1113,1205,1204,1107,1206,1103,1106,1303,2104,1406}.Select(i=>i+"x"+b.KitStock(i))));
                    }
                    return ready;
                }
                private bool PlanCrystal()
                {
                    var h=GameMain.history;
                    if(b.HasReader && (h.TechUnlocked(1606) || h.currentTech==1606) &&
                        h.RecipeUnlocked(37) && b.feeds.Contains(1105) && !b.feeds.Contains(1113) &&
                        Ready("Crystal") && !b.parent.owner.CollectorParked)
                    {
                        b.name="Crystal";
                        b.attempts.TryGetValue(b.name,out b.failures);
                        return b.Row(b.name,37,2);
                    }
                    return false;
                }
                private int FreeGasSlot(StationComponent h)
                {
                    if(h==null || !b.parent.owner.Owns(b.f.planet,h) || h.storage==null ||
                        h.storage.Any(x=>x.itemId==1120)) return -1;
                    if(active!=null || PlayerStock.Grown(b.f)) return FreeSlot(h);
                    return Array.FindIndex(h.storage,x=>x.itemId==0 && x.count==0 && x.localOrder==0 && x.remoteOrder==0);
                }
                private bool PickGasPort(bool existing)
                {
                    if(Recovering(shortages[2])) return false;
                    if(Receiver()) return true;
                    if(gasSlot>=0)
                    {
                        landedHydrogen=0;
                        gasSlot=-1; receivedGas=orbitCargo=false; gasLast=gasFlow=lowSamples=0;
                    }
                    if(active!=null)
                    {
                        gasPort=landings.Concat(new[]{b.hub}).Where(h=>b.Standing(h) && FreeGasSlot(h)>=0)
                            .OrderByDescending(Ships).FirstOrDefault();
                        return gasPort!=null;
                    }
                    if(FreeGasSlot(gasPort)<0 || Ships(gasPort)<(existing ? 1 : 2))
                        gasPort=landings.Where(h=>h!=b.hub && FreeGasSlot(h)>=0)
                            .OrderByDescending(Ships).FirstOrDefault();
                    if(existing && (gasPort==null || Ships(gasPort)==0))
                        gasPort=landings.Where(h=>FreeGasSlot(h)>=0).OrderByDescending(Ships).FirstOrDefault();
                    return gasPort!=null && Ships(gasPort)>=(existing ? 1 : 2);
                }
                private StationComponent icePort;
                private int iceSlot=-1,iceLast,iceTotal;
                private long iceMinute,iceCheck;
                private readonly int[] iceFlow=new int[60];
                internal bool UsedIce;
                internal double IceRate { get { return icePort==null ? 0 : iceTotal/60d; } }
                private bool IceReceiver()
                {
                    if(icePort==null || icePort.storage==null || iceSlot<0 || iceSlot>=icePort.storage.Length ||
                        !b.parent.owner.Owns(b.f.planet,icePort) || IceGiant && !icePort.includeOrbitCollector) return false;
                    var s=icePort.storage[iceSlot];
                    return s.itemId==1011 && s.max>0 && s.localLogic==ELogisticStorage.Supply &&
                        s.remoteLogic==ELogisticStorage.Demand;
                }
                private void WatchIce(long now)
                {
                    if(icePort==null || iceSlot<0) return;
                    if(!IceReceiver())
                    {
                        icePort=null; iceSlot=-1; iceLast=iceTotal=0;
                        Array.Clear(iceFlow,0,60);
                        return;
                    }
                    long minute=now/3600;
                    for(long m=Math.Max(iceMinute+1,minute-59);m<=minute;m++)
                    {
                        iceTotal-=iceFlow[m%60]; iceFlow[m%60]=0;
                    }
                    iceMinute=minute;
                    int n=icePort.storage[iceSlot].count;
                    if(n>iceLast)
                    {
                        iceFlow[minute%60]+=n-iceLast; iceTotal+=n-iceLast;
                        b.feeds.Add(1011);
                    }
                    iceLast=n;
                    if(now%36000==0) Note("fire ice hour="+iceTotal+" held="+n+" gid="+icePort.gid);
                }
                private int FreeIceSlot(StationComponent h)
                {
                    if(h==null || h.storage==null || !h.isStellar || !b.parent.owner.Owns(b.f.planet,h) ||
                        h.storage.Any(s=>s.itemId==1011) || Ships(h)==0) return -1;
                    return Array.FindIndex(h.storage,s=>s.itemId==0 && s.count==0 && s.localOrder==0 && s.remoteOrder==0);
                }
                private bool FireIceDue()
                {
                    if(GameMain.gameTick<iceCheck || !b.HasReader) return false;
                    iceCheck=GameMain.gameTick+3600;
                    PlanetData world=null;
                    RemoteIndustry.Claim site=null;
                    if(IceGiant)
                    {
                        if(IceReceiver() || !Receiver() && (!b.Covered(1120) || RemoteGas.Installed(b.f.planet)==0)) return false;
                    }
                    else
                    {
                        if(!b.Purple || !b.parent.owner.Balance.FireVein || !GameMain.history.RecipeUnlocked(32) || !b.ImportStands ||
                            (b.Fleet<10 && !HomePower) || !Ready("MineFleet") || b.Covered(1123)) return false;
                        site=b.parent.owner.LiveFirst(1011);
                        world=site.Miner>0 ? GameMain.data.galaxy.PlanetById(site.Planet) : Source(1011);
                        if(site.Station>0 && IceReceiver() && (visited.Contains(site) ||
                            world!=null && RemoteIndustry.Supplying(world.factory,site,1011))) return false;
                        // At least six hours for one plant, replacing three coal per graphene.
                        if(world==null || Refused(world) || site.Miner==0 &&
                            (Reserve(world,OreExpedition.TypesFor(1011))<21600 || b.totalNeed.At(1123)<60 ||
                             !MineFunded(2,1))) return false;
                    }
                    if(!IceReceiver())
                    {
                        icePort=IceGiant && FreeIceSlot(gasPort)>=0 ? gasPort :
                            landings.Where(h=>FreeIceSlot(h)>=0).OrderByDescending(Ships).FirstOrDefault();
                        if(icePort==null) return false;
                        iceSlot=-1; iceLast=iceTotal=0;
                        Array.Clear(iceFlow,0,60);
                        b.name="GasInlet"; b.phase="gas inlet"; b.start=GameMain.gameTick;
                        return true;
                    }
                    var order=new ImportOrder(world,site,1011){New=true};
                    return order.CanStart(b.parent.owner) && Send(new List<ImportOrder>{order});
                }
                private bool GasInletDue()
                {
                    if(RepairDue()) return true;
                    if(!b.SwitchAllowed("GasInlet")) return false;
                    if(FireIceDue()) return true;
                    if(PlayerStock.Grown(b.f) || Receiver() || b.Covered(1120) || RemoteGas.Installed(b.f.planet)==0 || !PickGasPort(true)) return false;
                    gasTarget=0;
                    b.name="GasFleet"; b.start=GameMain.gameTick; b.phase="orbit";
                    return true;
                }
                private bool PlanGas()
                {
                    b.kitNeeds.Remove("GasFleet");
                    var h=GameMain.history;
                    if(!loggedRecipe)
                    {
                        Note("gas bill r111="+Ingredients(LDB.recipes.Select(111))+
                            " empty="+Ingredients(LDB.items.Select(2206).maincraft)+
                            " booster="+Ingredients(LDB.items.Select(1406).maincraft));
                        loggedRecipe=true;
                    }
                    if(!gas.Intact(b.f.planet)) return false;
                    int installed=Math.Max(gas.Receipts.Count,Collectors);
                    bool replace=gas.Lost>0 && installed<GasLimit;
                    bool launch=b.feeds.Contains(6005);
                    int landed=launch ? LandingStock : 0;
                    bool dry=launch && (installed<10 || lowSamples>0) && b.DryFor(1120,36000) && landed<1000;
                    if(launch && landed>=2000) return false;
                    if(!b.HasReader || !h.TechUnlocked(1606) || !h.RecipeUnlocked(111) ||
                        !h.ItemUnlocked(ItemProto.stationCollectorId) || installed>=Math.Max(10,GasLimit) ||
                        !IceGiant && !replace && (!launch || committed==0) && (gasTrips>=8 || installed>=10 && (lowSamples<2 && !dry || !b.GasShort) ||
                        gasTrips>0 && installed>0 && (!receivedGas || !Receiver() || (launch ? !b.GasShort :
                            !b.DryInput(1120) || LandedGas()>=GameMain.history.logisticShipCarries && lowSamples<2))) ||
                        !Ready("GasFleet") || b.parent.owner.CollectorParked || !PickGasPort(false)) return false;
                    if(!b.feeds.Contains(1205) || !b.feeds.Contains(1113)) return false;
                    if(IceGiant && committed==0 && installed>0 && (!receivedGas || !dry && (lowSamples<2 || !b.IceDeficit))) return false;
                    if(!gas.Survey(b.f.planet,1)) return false;
                    // Size the flight for sustained launch and research duty.
                    // A refinery blocked on the other output cannot pay this bill.
                    b.Catalogue();
                    var peak=new Rates();
                    b.Forecast(peak,true);
                    double duty=b.Required(peak,1120);
                    if(launch) duty=Math.Max(duty,b.used.At(1120));
                    double shared=PlayerStock.Rate(b.f,1120,duty);
                    if(shared>0 && shared>=duty && committed==0 && !dry) return false;
                    duty=Math.Max(0,duty-shared);
                    double refining=b.flows.Where(p=>b.f.transport.GetStationComponent(p.Key.id)==p.Key &&
                        p.Value.Missing==0 && p.Value.Full==0).Sum(p=>p.Value.RefineryHydrogen);
                    // Before Green a full second load would only hold up
                    // the rows that wait for this hydrogen.
                    int target=Math.Min(gas.Receipts.Count<10 ? Math.Min(10,GasLimit) : GasLimit,
                        LogisticsSimulation.CollectorsNeeded(duty-refining,gas.PerMinute*(gasTrips>0 ? .85 : 1)));
                    // Kit, charge and flight take as long for two as for
                    // five. Launch, fuel and reforming use the gas of ten.
                    if(IceGiant)
                    {
                        refining=b.flows.Where(p=>p.Key.storage!=null && b.f.transport.GetStationComponent(p.Key.id)==p.Key &&
                            p.Value.Missing==0 && p.Value.Full==0 && (p.Value.Key!="Crack" || !OilClosed(p.Key)))
                            .Sum(p=>p.Value.Rated.At(1120));
                        // Leave the marginal load to a cracking row if its oil is already spare.
                        double spare=b.Available(1114)>=6000 && h.RecipeUnlocked(58) && !b.CrackChoked() ? 60 : 0;
                        if(spare==0 && h.RecipeUnlocked(16) && b.DryInput(1114))
                            spare=Math.Min(90,Math.Max(0,b.Supply(1007)-b.used.At(1007))/2);
                        // A saturated fleet cannot deliver the next collector's output.
                        int ships=Ships(gasPort)+(secondGas!=null && b.parent.owner.Owns(b.f.planet,secondGas) ? Ships(secondGas) : 0);
                        if(committed==0 && installed>0 && tripSeconds>0 &&
                            landedHydrogen>=.95*ships*h.logisticShipCarries*60/tripSeconds) return false;
                        target=Math.Min(40,LogisticsSimulation.CollectorsNeeded(duty-refining-spare,gas.PerMinute));
                    }
                    else if(shared==0 && gasTrips>0 && target>installed) target=installed<10 ?
                        Math.Min(10,Math.Max(target,installed+5)) : Math.Min(GasLimit,installed+5);
                    if(dry && installed>0) target=Math.Max(target,Math.Min(GasLimit,installed+5));
                    if(replace && !IceGiant) target=Math.Max(target,Math.Min(GasLimit,installed+gas.Lost));
                    // A changing refinery mix must not add another charging
                    // cycle to a paid flight that yielded for alloy.
                    gasTarget=committed>0 ? committed : target-installed;
                    if(IceGiant) gasTarget=Math.Min(5,gasTarget);
                    if(gasTarget<=0 || !GasReady() || !gas.Survey(b.f.planet,gasTarget)) return false;
                    gasTarget=committed=gas.Count;
                    if(IceGiant && !icePlanned)
                    {
                        icePlanned=true;
                        int slot=Array.IndexOf(gas.World.gasItems,1011);
                        var d=LDB.items.Select(ItemProto.stationCollectorId).prefabDesc;
                        double ice=slot<0 || slot>=gas.World.gasSpeeds.Length ? 0 :
                            LogisticsSimulation.CollectorPerMinute(gas.World.gasSpeeds[slot],d.stationCollectSpeed,
                                gas.World.gasTotalHeat,d.workEnergyPerTick,h.miningSpeedScale);
                        CompanionNews.Tell("ice.giant",0,0,gas.World.id);
                        Note("ice giant planet="+gas.World.id+" target="+target+" yield="+gas.PerMinute+" icePM="+ice);
                    }
                    preparation=0;
                    b.name="GasFleet"; b.start=GameMain.gameTick;
                    b.attempts.TryGetValue(b.name,out b.failures);
                    b.phase="orbit";
                    Note("gas order="+gasTarget+" installed="+gas.Receipts.Count+" port="+gasPort.gid+
                        " required="+duty.ToString("0.0")+" refinery="+refining.ToString("0.0")+
                        " yield="+gas.PerMinute.ToString("0.0")+" blocked="+b.blockedRates.At(1120)+
                        " landed="+landed+" dry10="+dry+" draw="+b.used.At(1120));
                    return true;
                }
                private void GasKit(int item,int count)
                {
                    Note("gas kit="+item+"x"+count);
                    b.Start(new AutoBuilder(new Dictionary<int,int>{{item,count}},b.name,FactoryStock.In(b.f)),"orbit");
                }
                // Real pickups and fabrication can proceed while native grid
                // ticks fill the rack. Only one builder job may own the actor.
                private bool PrepareGas(int remaining)
                {
                    if(active!=null)
                    {
                        if(preparation>=3) return false;
                        int id=preparation==0 ? 1205 : preparation==1 ? 1406 : Stellar;
                        var recipe=LDB.recipes.Select(111);
                        int at=Array.IndexOf(recipe.Items,id);
                        preparation++;
                        if(at<0) return false;
                        int units=remaining*recipe.ItemCounts[at];
                        if(units<=Held(id)) return false;
                        GasKit(id,units);
                        return true;
                    }
                    if(preparation==0)
                    {
                        int want=50*remaining-Held(1205);
                        var rings=want>0 ? b.Stock(1205) : null;
                        if(rings!=null)
                        {
                            if(!b.Near(rings)) return true;
                            int slot=Array.FindIndex(rings.storage,s=>s.itemId==1205);
                            if(slot>=0 && RemoteOreStation.TakeAvailable(rings,b.actor,1205,want,slot)>0)
                                FactoryStock.Changed(b.f);
                        }
                        preparation++;
                    }
                    if(preparation==1)
                    {
                        preparation++;
                        int n=Math.Min(remaining*20,Math.Max(Held(1406)+20,(int)b.KitStock(1406)));
                        if(n>Held(1406)) { GasKit(1406,n); return true; }
                    }
                    if(preparation==2)
                    {
                        preparation++;
                        // One walk for every tower that the stock can pay.
                        int lot=(int)Math.Min(remaining-Held(2104),Math.Min(b.Available(Planetary,false),
                            Math.Min(b.KitStock(1107)/40,(b.KitStock(1206)+(Containers==null ? 0 :
                            crystal.storage.Where(s=>s.itemId==1206).Sum(s=>(long)RemoteOreStation.Unreserved(s))))/20)));
                        if(Held(2104)<remaining) { GasKit(2104,Held(2104)+Math.Max(1,lot)); return true; }
                    }
                    return false;
                }
                internal bool Orbit()
                {
                    if(active!=null && (GameMain.gameTick-b.start>72000L+Math.Max(0,Math.Max(gasTarget,committed)-1)*36000L || gasPort==null || Ships(gasPort)==0 ||
                        !b.Standing(gasPort) || gasSlot>=0 && (!Receiver() || b.PrivateSlot(gasPort,gasSlot))))
                        throw new ProductionSiteUnavailable("gas receiver changed or timed out");
                    if(!gas.Intact(b.f.planet) || !PickGasPort(true))
                        throw new ProductionSiteUnavailable("orbital ownership changed");
                    if(gasSlot<0)
                    {
                        if(!b.Near(gasPort)) return true;
                        int free=FreeGasSlot(gasPort);
                        if(free<0) throw new ProductionSiteUnavailable("no hydrogen slot");
                        b.f.transport.SetStationStorage(gasPort.id,free,1120,LandingSize(1120),ELogisticStorage.Supply,
                            ELogisticStorage.Demand,b.actor);
                        gasPort.includeOrbitCollector=true; b.RememberSettings(gasPort);
                        gasSlot=free;
                        if(active!=null) ObserveLanding(active,gasPort.storage[free],gasPort.gid);
                        Note("hydrogen inlet gid="+gasPort.gid+" slot="+gasSlot+" max="+gasPort.storage[free].max);
                        FactoryStock.Changed(b.f);
                    }
                    if(!Receiver()) throw new ProductionSiteUnavailable("hydrogen slot changed");
                    if(gasTarget==0 && carrier==null) { Opened(active); b.End("opened"); return true; }
                    if(carrier!=null)
                    {
                        long left=carrier.Left;
                        carrier.Tick();
                        if(active!=null && gas.World!=null) Departure(carrier,left,gas.World.id);
                        if(carrier.Complete) b.End("returned");
                        return true;
                    }
                    if(b.job!=null)
                    {
                        try { b.job.Tick(); }
                        catch(SupplyShortage)
                        {
                            if(charge==null) throw;
                            preparation=3; b.ClearJob(); return true;
                        }
                        catch(ProductionSiteUnavailable)
                        {
                            if(charge==null) throw;
                            preparation=3; b.ClearJob(); return true;
                        }
                        if(b.waitExpired)
                        {
                            if(charge==null) b.Postpone();
                            else { preparation=3; b.ClearJob(); b.waitExpired=false; b.waitUntil=0; }
                            return true;
                        }
                        if(GameMain.gameTick%3600==0) Note("gas build "+b.job.Status.Replace("\n"," "));
                        if(b.job.Complete) b.ClearJob();
                        return true;
                    }
                    if(charge!=null)
                    {
                        if(charge.Gathering && PrepareGas(gasTarget-Held(ItemProto.stationCollectorId))) return true;
                        charge.Tick();
                        if(GameMain.gameTick%3600==0) Note("gas charge "+charge.Status.Replace("\n"," "));
                        // The rack holds paid cells. A short dip of the grid
                        // is no reason to leave them behind.
                        if(!charge.Parked) parkedSince=0;
                        else if(parkedSince==0) parkedSince=GameMain.gameTick;
                        else if(GameMain.gameTick-parkedSince>36000)
                        {
                            parkedSince=0;
                            throw new ProductionSiteUnavailable("collector charge parked");
                        }
                        if(charge.Complete)
                        {
                            charge.Dispose(); charge=null;
                            Note("gas full="+Held(2207));
                        }
                        return true;
                    }
                    if(Held(1405)<1) { GasKit(1405,1); return true; }
                    int collector=ItemProto.stationCollectorId;
                    if(Held(collector)>=gasTarget)
                    {
                        carrier=new RemoteProject(b,gas,gasPort);
                        return true;
                    }
                    if(active!=null)
                    {
                        int ready=(int)Math.Min(gasTarget,b.KitStock(collector));
                        if(ready>Held(collector)) { GasKit(collector,ready); return true; }
                    }
                    var r=LDB.recipes.Select(111);
                    int need=CellsDue();
                    if(need>0)
                    {
                        int full=active==null ? 0 : (int)Math.Min(Held(2207)+need,b.KitStock(2207));
                        if(full>Held(2207)) GasKit(2207,full);
                        else if(Held(2206)<need) GasKit(2206,Math.Min(need,Held(2206)+80));
                        else charge=new BatteryCharge(2207,need,FactoryStock.In(b.f)){ CollectorCells=need };
                        return true;
                    }
                    if(!GasReady())
                    {
                        // Two collectors give more hydrogen than all the first
                        // refineries. The rest follows on the next flight.
                        if(active!=null ? Held(collector)>0 : gasTrips==0 && Held(collector)>=2)
                        {
                            gasTarget=committed=Held(collector);
                            if(!gas.Survey(b.f.planet,gasTarget)) throw new ProductionSiteUnavailable("gas equator changed");
                            Note("gas leaves early with "+gasTarget);
                            return true;
                        }
                        b.End("waiting for collector stock"); return true;
                    }
                    if(active!=null && Held(collector)>=gasTarget) return true;
                    for(int i=0;i<r.Items.Length;i++)
                    {
                        int id=r.Items[i], n=r.ItemCounts[i];
                        // One walk for the whole flight. Its size was quoted with all parts in the bag.
                        if(active!=null && PlayerStock.Grown(b.f)) n*=gasTarget-Held(collector);
                        if(Held(id)>=n) continue;
                        GasKit(id,n);
                        return true;
                    }
                    if(!RemoteGas.CanSubmit(b.actor,r)) throw new ProductionSiteUnavailable("collector parts reserved");
                    // Everything the parts in the bag allow is one order, so that four and more go to the bench.
                    int lot=gasTarget-Held(collector);
                    for(int i=0;i<r.Items.Length;i++) lot=Math.Min(lot,Held(r.Items[i])/Math.Max(1,r.ItemCounts[i]));
                    GasKit(collector,Held(collector)+Math.Max(1,lot));
                    return true;
                }
                private RemoteProject trip;
                private long absent;
                private long lastSample;
                private readonly int[] prior=new int[6], flow=new int[6];
                private readonly double[] landed=new double[4];
                internal double Landed(int ore) { return ore>=1001 && ore<=1004 ? landed[ore-1001] : 0; }

                internal bool IsLanding(StationComponent h) { return landings.Contains(h); }
                internal void ForgetLanding(int gid)
                {
                    // Remote removal can precede CheckTowers, even after the game clears the gid.
                    if(PlayerStock.Grown(b.f))
                    {
                        foreach(var h in landings)
                        {
                            TowerMark mark;
                            if(h!=null && (h.gid<=0 || h.gid==gid) && b.towers.TryGetValue(h,out mark))
                                mark.WasLanding=true;
                        }
                        foreach(var q in shortages)
                        {
                            q.DirectEmpty.Remove(gid);
                            if(q.Port!=null && (q.Port.gid<=0 || q.Port.gid==gid)) ChangePort(q,null);
                        }
                    }
                    landings.RemoveAll(h=>h==null || h.gid<=0 || h.gid==gid);
                    if(icePort!=null && (icePort.gid<=0 || icePort.gid==gid))
                    {
                        icePort=null; iceSlot=-1; iceLast=iceTotal=0;
                        Array.Clear(iceFlow,0,60);
                    }
                    if(gasPort!=null && (gasPort.gid<=0 || gasPort.gid==gid)) { gasPort=null; gasSlot=-1; receivedGas=orbitCargo=false; gasLast=0; landedHydrogen=0; }
                    if(secondGas!=null && (secondGas.gid<=0 || secondGas.gid==gid)) { secondGas=null; secondSlot=-1; }
                    if(pendingGas!=null && (pendingGas.gid<=0 || pendingGas.gid==gid)) pendingGas=null;
                }
                internal void ForgetClaim(int key,RemoteIndustry.Claim c)
                {
                    int ore=RemoteSmelter.BasicOre(key) ? key : RemoteSmelter.Ore(key);
                    int n;
                    if(visited.Remove(c) && prospects.TryGetValue(ore,out n))
                    {
                        if(n>1) prospects[ore]=n-1; else prospects.Remove(ore);
                    }
                    fading.Remove(c); replaced.Remove(c); knownVeins.Remove(c);
                }
                internal ImportScale(BlockWorks blocks)
                {
                    b=blocks; landings.Add(b.hub);
                    IceGiant=b.f.planet.star.planets.Any(p=>p!=null && p.type==EPlanetType.Gas &&
                        p.gasItems!=null && p.gasItems.Contains(1011) && p.gasItems.Contains(1120));
                }
                // A replacement covers one old claim, even when several mines
                // work the same group. Keep both identities and sample order.
                private void SaveRenewal(BlockRecord r)
                {
                    r.I=new[]{homeIronDue ? 1 : 0,homeIronCovered ? 1 : 0};
                    r.T=new[]{ironSample,ironBefore};
                    r.Add("planetRetry",1); r.Times("refused",refused); r.Counts("refusals",refusals);
                    foreach(var g in fadingGroups) r.Add("dry",g.Item1,g.Item2);
                    foreach(var p in historyByGroup)
                        r.Add("window",p.Key.Item1,p.Key.Item2).T=p.Value.SelectMany(x=>new[]{x.Item1,x.Item2}).ToArray();
                    foreach(var c in knownVeins.Keys.Union(fading).Union(replaced))
                    {
                        var a=r.Add("mine",c.Planet,c.Miner,c.Gid,fading.Contains(c) ? 1 : 0,replaced.Contains(c) ? 1 : 0);
                        HashSet<int> veins;
                        if(knownVeins.TryGetValue(c,out veins)) a.Add("veins",veins.ToArray());
                    }
                }
                private void LoadRenewal(BlockRecord r)
                {
                    if(r==null) return;
                    homeIronDue=r.I[0]!=0; homeIronCovered=r.I[1]!=0;
                    ironSample=r.T[0]; ironBefore=r.T[1];
                    // Earlier records keyed refusals by ore. Those cannot identify a planet.
                    if(r.Get("planetRetry")!=null)
                    {
                        if(r.Get("refused")!=null) r.Get("refused").Restore(refused);
                        if(r.Get("refusals")!=null) r.Get("refusals").Restore(refusals);
                    }
                    foreach(var g in r.All("dry")) fadingGroups.Add(Tuple.Create(g.I[0],g.I[1]));
                    foreach(var p in r.All("window"))
                    {
                        var history=new Queue<Tuple<long,long>>();
                        for(int i=0;i<p.T.Length;i+=2) history.Enqueue(Tuple.Create(p.T[i],p.T[i+1]));
                        var key=Tuple.Create(p.I[0],p.I[1]);
                        if(!historyByGroup.ContainsKey(key)) historyByGroup.Add(key,history);
                    }
                    foreach(var a in r.All("mine"))
                    {
                        var c=new[]{1003,1004,1104,1101}.SelectMany(k=>b.parent.owner.SitesFor(k))
                            .FirstOrDefault(x=>x.Planet==a.I[0] && x.Miner==a.I[1] && x.Gid==a.I[2]);
                        if(c==null) continue;
                        if(a.I[3]!=0) fading.Add(c);
                        if(a.I[4]!=0) replaced.Add(c);
                        if(a.Get("veins")!=null) knownVeins[c]=new HashSet<int>(a.Get("veins").I);
                    }
                }
                internal void SaveImports(BlockRecord r)
                {
                    if(sizedLandings) r.Add("sizedLandings");
                    if(repairRetry>0) r.Add("repairRetry").T=new[]{repairRetry};
                    foreach(var q in shortages)
                        if(q.Had || q.Lost!=0 || q.Moved || q.StartSupply)
                        {
                            var z=r.Add("landing",q.Item,q.Changes,q.Gid,q.Slot,q.Old,q.SkipGid,q.SkipSlot,
                                q.Tries,q.Moved ? 1 : 0,moving==q && b.name=="Landing" ? 1 : 0,q.Evidence,
                                q.StartSupply ? 1 : 0,q.Had ? 1 : 0);
                            z.T=new[]{q.Lost,q.Next,q.Drain};
                            if(q.Wait!=null) z.S=new[]{q.Wait};
                        if(q.Moved && q.Item!=1120 && q.Port!=null && q.Port!=b.hub && PlayerStock.Grown(b.f))
                            z.Add("oreBerth",q.Port.gid);
                        }
                    if(risk) r.Add("lifeline",fetchTries,reserve ? 1 : 0,reserveTold ? 1 : 0,expeditionOre,quoteShips,quoteTowers).T=new[]{fetchAfter,keepUntil,mineGuard};
                    if(courier!=null)
                    {
                        try { courier.SaveCommission(reliefTrip ? r.Add("courier",fetchTold ? 1 : 0,1) : r.Add("courier",fetchTold ? 1 : 0)); }
                        catch(Exception ex) { BlockRecord.Drop("courier "+ex.Message); }
                    }
                    r.I=new[]{Id(berth),RowShips};
                    foreach(var q in shortages)
                        if(Since(q)>0 || q.Watching || q.Received || q.Failures>0 || q.Report>0 || active==q || q.GasGid>0 || q.GasDock>0 || q.FleetUntil>0)
                        {
                            var a=r.Add("shortage",q.Item,q.Failures,q.Pauses,q.Last,q.Received ? 1 : 0,active==q ? 1 : 0,q.Watching ? 1 : 0,q.Inbound,
                                q.GasGid,q.GasDock,q.GasShip,q.GasFrom,q.GasHeld ? 1 : 0,q.FleetAway,q.FleetRun);
                            a.T=new[]{q.Since,q.Retry,q.Report,q.Arrival,q.Stopped,q.Early,q.GasSince,q.GasRoute,q.FleetUntil};
                            if(q.Reason!=null) a.S=new[]{q.Reason};
                        }
                    SaveRenewal(r.Add("renewal"));
                    r.T=new[]{absent,lastSample};
                    r.Add("land",landings.Select(Id).ToArray());
                    r.Add("prior",prior); r.Add("flow",flow);
                    r.Counts("prospects",prospects);
                    foreach(var c in visited) r.Add("seen",c.Planet,c.Miner);
                    if(trip!=null) trip.SaveImport(r.Add("trip"));
                    gas.Intact(b.f.planet);
                    var v=r.Add("orbit",Id(gasPort),Id(secondGas),Id(pendingGas),secondSlot,lowSamples,gasSlot,
                        gasTarget,gasLast,gasFlow,gasTrips,preparation,committed,receivedGas ? 1 : 0,Id(crystal),
                        gas.World==null ? 0 : gas.World.id,priorIron,ironFlow,gas.Lost);
                    v.T=new[]{gasAbsent,gasWork,gasCheck,ironLeft,rowsFrom,parkedSince};
                    v.D=new[]{tripSeconds,gas.PerMinute};
                    if(icePort!=null || UsedIce)
                    {
                        var fire=v.Add("fire",Id(icePort),iceSlot,iceLast,UsedIce ? 1 : 0);
                        fire.T=new[]{iceMinute};
                        fire.Add("hour",iceFlow);
                    }
                    if(IceGiant) v.Add("ice",icePlanned ? 1 : 0).D=new[]{landedHydrogen};
                    v.Add("landed").D=landed; v.Add("bank",bankBefore);
                    foreach(var point in gas.Sites) v.Point("site",point);
                    foreach(var c in gas.Receipts)
                    {
                        var paid=v.Add("collector",c.Planet,c.Station,c.Gid);
                        paid.Point("pos",c.PortAt);
                        var proof=paid.Add("proof",c.Station);
                        var p=GameMain.data.galaxy.PlanetById(c.Planet);
                        proof.Bytes=p==null || p.factory==null ? new byte[0] : FactoryStock.Proof(p.factory,proof.I);
                    }
                    if(orbitCargo && !receivedGas) v.Add("orbitCargo",1);
                    if(carrier!=null) carrier.SaveOrbit(v.Add("carrier"));
                    if(charge!=null) charge.SaveCharge(v.Add("charge"));
                }
                internal void LoadImports(BlockRecord r)
                {
                    sizedLandings=r.Get("sizedLandings")!=null;
                    var pause=r.Get("repairRetry");
                    if(pause!=null && pause.T.Length>0) repairRetry=pause.T[0];
                    foreach(var z in r.All("landing"))
                    {
                        if(z.I.Length<10 || z.T.Length<3) continue;
                        var q=shortages.FirstOrDefault(x=>x.Item==z.I[0]);
                        if(q==null) continue;
                        q.StartSupply=z.I.Length>11 && z.I[11]!=0;
                        q.Had=z.I.Length<13 || z.I[12]!=0; q.Changes=z.I[1]; q.Gid=z.I[2]; q.Slot=z.I[3]; q.Old=z.I[4];
                        q.SkipGid=z.I[5]; q.SkipSlot=z.I[6]; q.Tries=z.I[7]; q.Moved=z.I[8]!=0;
                        q.Lost=z.T[0]; q.Next=z.T[1]; q.Drain=z.T[2];
                        if(z.S.Length>0) q.Wait=z.S[0];
                        if(z.I[9]!=0) moving=q;
                        if(z.I.Length>10) q.Evidence=z.I[10];
                        if(q.Moved) q.Port=Ports().FirstOrDefault(h=>DemandSlot(h,q.Item)>=0);
                        var dock=z.Get("oreBerth");
                        if(q.Moved && dock!=null && dock.I.Length>0)
                            q.Port=Ports().FirstOrDefault(h=>h.gid==dock.I[0] && DemandSlot(h,q.Item)>=0) ??
                                (PlayerStock.Grown(b.f) ? null : q.Port);
                    }
                    var life=r.Get("lifeline");
                    if(life!=null && life.I.Length>=3 && life.T.Length>0)
                    {
                        risk=true; fetchTries=Math.Max(0,Math.Min(3,life.I[0])); reserve=life.I[1]!=0;
                        reserveTold=life.I[2]!=0; fetchAfter=life.T[0];
                        if(life.I.Length>3) expeditionOre=Math.Max(0,Math.Min(800,life.I[3]));
                        if(life.T.Length>1) keepUntil=life.T[1];
                        if(life.T.Length>2) mineGuard=life.T[2];
                        if(life.I.Length>5) { quoteShips=Math.Max(0,Math.Min(10,life.I[4])); quoteTowers=Math.Max(0,Math.Min(2,life.I[5])); }
                        else if(expeditionOre>0) { quoteShips=1; quoteTowers=1; }
                    }
                    var flight=r.Get("courier");
                    if(flight!=null && flight.Get("commission")!=null)
                    {
                        try
                        {
                            courier=RemoteProject.LoadCommission(flight.Get("commission"));
                            fetchTold=flight.I.Length>0 && flight.I[0]!=0;
                            reliefTrip=flight.I.Length>1 ? flight.I[1]!=0 : expeditionOre>0;
                        }
                        catch(Exception ex) { BlockRecord.Drop("courier "+ex.Message); }
                    }
                    foreach(var a in r.All("shortage"))
                    {
                        if(a.I.Length<6 || a.T.Length<4) continue;
                        var q=shortages.FirstOrDefault(x=>x.Item==a.I[0]);
                        if(q==null) continue;
                        q.Failures=Math.Max(0,Math.Min(3,a.I[1])); q.Pauses=Math.Max(0,Math.Min(6,a.I[2]));
                        q.Last=Math.Max(0,a.I[3]); q.Received=a.I[4]!=0;
                        q.Watching=a.I.Length>6 && a.I[6]!=0;
                        q.Inbound=a.I.Length>7 ? a.I[7] : 0;
                        q.Since=a.T[0]; q.Retry=a.T[1]; q.Report=a.T[2]; q.Arrival=a.T[3]; q.Stopped=a.T.Length>4 ? a.T[4] : 0;
                        q.Early=a.T.Length>5 ? a.T[5] : 0;
                        if(a.I.Length>=13 && a.T.Length>=8 && q.Item==1120)
                        {
                            q.GasGid=a.I[8]; q.GasDock=a.I[9]; q.GasShip=a.I[10]; q.GasFrom=a.I[11];
                            q.GasHeld=a.I[12]!=0; q.GasSince=a.T[6]; q.GasRoute=a.T[7];
                        }
                        if(a.I.Length>=15 && a.T.Length>=9 && q.Item!=1120)
                        { q.FleetAway=a.I[13]; q.FleetRun=a.I[14]; q.FleetUntil=a.T[8]; }
                        if(a.S.Length>0) q.Reason=a.S[0];
                        if(a.I[5]!=0) active=q;
                    }
                    berth=b.Station(r.I[0]); RowShips=r.I[1];
                    try { LoadRenewal(r.Get("renewal")); }
                    catch(Exception ex) { BlockRecord.Drop("renewal "+ex.Message); }
                    absent=r.T[0]; lastSample=r.T[1];
                    landings.Clear();
                    landings.AddRange(r.Get("land").I.Select(b.Station).Where(h=>h!=null));
                    r.Get("prior").I.CopyTo(prior,0); r.Get("flow").I.CopyTo(flow,0);
                    r.Get("prospects").Restore(prospects);
                    foreach(var v in r.All("seen"))
                    {
                        var c=new[]{1003,1004,1104,1101,1011}.SelectMany(k=>b.parent.owner.SitesFor(k))
                            .FirstOrDefault(x=>x.Planet==v.I[0] && x.Miner==v.I[1]);
                        if(c!=null && c.Station>0) visited.Add(c);
                    }
                    try { if(r.Get("trip")!=null) trip=RemoteProject.LoadImport(b,OrePort(active),r.Get("trip")); }
                    catch(Exception ex) { BlockRecord.Drop("trip "+ex.Message); }
                    var o=r.Get("orbit");
                    if(o==null) return;
                    gasPort=b.Station(o.I[0]); secondGas=b.Station(o.I[1]); pendingGas=b.Station(o.I[2]);
                    secondSlot=o.I[3]; lowSamples=o.I[4]; gasSlot=o.I[5]; gasTarget=o.I[6];
                    gasLast=o.I[7]; gasFlow=o.I[8]; gasTrips=o.I[9]; preparation=o.I[10]; committed=o.I[11];
                    crystal=b.Station(o.I[13]); priorIron=o.I[15]; ironFlow=o.I[16];
                    gasAbsent=o.T[0]; gasWork=o.T[1]; gasCheck=o.T[2]; ironLeft=o.T[3];
                    rowsFrom=o.T[4]; parkedSince=o.T[5]; tripSeconds=o.D[0]; gas.PerMinute=o.D[1];
                    o.Get("landed").D.CopyTo(landed,0); o.Get("bank").I.CopyTo(bankBefore,0);
                    if(o.I[14]>0) gas.World=GameMain.data.galaxy.PlanetById(o.I[14]);
                    gas.Sites.AddRange(o.All("site").Select(x=>x.Point()));
                    gas.Lost=o.I.Length>17 ? o.I[17] : 0;
                    var fire=o.Get("fire");
                    if(fire!=null && fire.I.Length>=4 && fire.T.Length>0 && fire.Get("hour")!=null &&
                        fire.Get("hour").I.Length==60)
                    {
                        icePort=b.Station(fire.I[0]); iceSlot=fire.I[1]; iceLast=fire.I[2]; UsedIce=fire.I[3]!=0;
                        iceMinute=fire.T[0];
                        if(IceReceiver())
                        {
                            fire.Get("hour").I.CopyTo(iceFlow,0);
                            iceTotal=(int)Math.Min(int.MaxValue,iceFlow.Sum(x=>(long)x));
                        }
                    }
                    var ice=o.Get("ice");
                    if(ice!=null && ice.I.Length>0 && ice.D.Length>0)
                    {
                        icePlanned=ice.I[0]!=0;
                        landedHydrogen=ice.D[0];
                    }
                    foreach(var paid in o.All("collector"))
                    {
                        if(paid.I.Length<3) { BlockRecord.Drop("collector"); continue; }
                        var world=GameMain.data.galaxy.PlanetById(paid.I[0]);
                        var receipt=new RemoteIndustry.Claim { Planet=paid.I[0],Station=paid.I[1],
                            Gid=paid.I[2],PortAt=paid.Get("pos").Point() };
                        if(world==null || !receipt.Collector(world.factory) || gas.Receipts.Any(c=>c.Gid==receipt.Gid))
                        { gas.Lost++; BlockRecord.Drop("collector "+paid.I[2]); continue; }
                        if(!FactoryStock.ValidProof(world.factory,paid.Get("proof"))) Note("collector retained gid="+receipt.Gid);
                        gas.Receipts.Add(receipt);
                    }
                    orbitCargo=o.Get("orbitCargo")!=null && Receiver();
                    receivedGas=o.I[12]!=0 && gasPort!=null && Receiver() && gas.Intact(b.f.planet);
                    try { if(o.Get("carrier")!=null) carrier=RemoteProject.LoadOrbit(b,gas,gasPort,o.Get("carrier")); }
                    catch(Exception ex) { BlockRecord.Drop("carrier "+ex.Message); }
                    try { if(o.Get("charge")!=null) charge=BatteryCharge.LoadCharge(b.f,o.Get("charge")); }
                    catch(Exception ex) { BlockRecord.Drop("charge "+ex.Message); }
                }
                internal bool HasTrip { get { return trip!=null; } }
                internal RemoteProject FuelTrip { get { return trip; } }
                internal void DropFlight()
                {
                    ReleaseRefill(GameMain.gameTick+36000);
                    ReleaseRecovery();
                    if(charge!=null) { charge.Dispose(); charge=null; }
                    if(carrier!=null) { carrier.Dispose(); carrier=null; }
                    if(trip!=null) { trip.Dispose(); trip=null; }
                }
                internal static bool IsRow(string key)
                {
                    return key=="Import2" || key=="Import3" || key=="Import4" || key=="ImportCu" || key=="ImportFe";
                }
                internal static void Note(string message)
                {
                    Debug.Log("DSP Layout Planner site search: imports tick="+GameMain.gameTick+" "+message);
                }
                private static int Ships(StationComponent h) { return h.idleShipCount+h.workShipCount; }

                // Count only laden flights between a paid mine and a paid
                // receiver. Either side may own the vessel.
                private readonly HashSet<string> routes=new HashSet<string>();
                private void WatchShips(StationComponent h,StationComponent mine,int ore)
                {
                    if(h.workShipDatas==null) return;
                    for(int i=0;i<h.workShipCount;i++)
                    {
                        var ship=h.workShipDatas[i];
                        if(ship.itemId!=ore || ship.itemCount<=0) continue;
                        bool outbound=ship.direction>0;
                        if((outbound ? h.gid : ship.otherGId)!=mine.gid) continue;
                        int gid=outbound ? ship.otherGId : h.gid;
                        if(!landings.Any(s=>s.gid==gid && b.parent.owner.Owns(b.f.planet,s))) continue;
                        string route="ore="+ore+" supplier="+mine.gid+" planet="+mine.planetId+" buyer="+gid;
                        if(routes.Add(route)) Note("laden "+route+" cargo="+ship.itemCount);
                    }
                }

                private readonly Dictionary<Tuple<int,int>,Tuple<long,long>> balances=
                    new Dictionary<Tuple<int,int>,Tuple<long,long>>();
                // Once a claim enters its last three hours, short stops in
                // shipping must not cancel a replacement already ordered.
                private readonly HashSet<Tuple<int,int>> fadingGroups=new HashSet<Tuple<int,int>>();
                private readonly HashSet<RemoteIndustry.Claim> fading=new HashSet<RemoteIndustry.Claim>();
                private readonly HashSet<RemoteIndustry.Claim> replaced=new HashSet<RemoteIndustry.Claim>();
                private readonly Dictionary<RemoteIndustry.Claim,HashSet<int>> knownVeins=
                    new Dictionary<RemoteIndustry.Claim,HashSet<int>>();
                // Each group can supply more than one station. Observe it
                // once per window and share the measured loss with all owners.
                private readonly Dictionary<Tuple<int,int>,Queue<Tuple<long,long>>> historyByGroup=
                    new Dictionary<Tuple<int,int>,Queue<Tuple<long,long>>>();
                private double Drain(Tuple<int,int> key,long now,long left,double recent)
                {
                    Queue<Tuple<long,long>> history;
                    if(!historyByGroup.TryGetValue(key,out history))
                        historyByGroup[key]=history=new Queue<Tuple<long,long>>();
                    while(history.Count>0 && now-history.Peek().Item1>216000) history.Dequeue();
                    if(history.Count>0 && now>history.Peek().Item1)
                        recent=Math.Max(recent,(history.Peek().Item2-left)*3600d/(now-history.Peek().Item1));
                    history.Enqueue(Tuple.Create(now,left));
                    return Math.Max(0,recent);
                }
                private bool Renewal(int ore)
                {
                    return ore==1001 && homeIronDue && !homeIronCovered && b.installed.Contains("ImportFe") ||
                        fading.Count!=0 && b.parent.owner.SitesFor(ImportOrder.ClaimKey(ore))
                            .Any(c=>fading.Contains(c) && !replaced.Contains(c));
                }
                private bool NeedsDelivery(int ore)
                {
                    if(b.used.At(ore)<=0 && b.totalNeed.At(ore)<=0) return false;
                    int load=GameMain.history.logisticShipCarries;
                    return landings.Any(h=>b.parent.owner.Owns(b.f.planet,h) && h.storage.Any(s=>
                        s.itemId==ore && s.remoteLogic==ELogisticStorage.Demand &&
                        s.max>0 && s.max-s.count>=Math.Min(s.max,load)));
                }
                private void CheckLife(PlanetFactory f,RemoteIndustry.Claim c,int ore,Dictionary<int,int> active)
                {
                    if(ore<1001 || ore>1004 || c.Mills.Count!=0 || c.Assembly!=null) return;
                    HashSet<int> known;
                    if(!knownVeins.TryGetValue(c,out known)) knownVeins[c]=known=new HashSet<int>();
                    foreach(int v in active.Keys)
                        if(v>0 && v<f.veinCursor && f.veinPool[v].id==v && f.veinPool[v].productId==ore)
                            known.Add(v);
                    if(known.Count==0 || fading.Contains(c)) return;
                    // Losing one of two shared groups also removes real
                    // output. Replace the claim once, never once per group.
                    var live=known.Where(v=>v<f.veinCursor && f.veinPool[v].id==v &&
                        f.veinPool[v].amount>0).ToArray();
                    if(live.Length>0 && !live.Any(v=>fadingGroups.Contains(
                        Tuple.Create(c.Planet,(int)f.veinPool[v].groupIndex)))) return;
                    fading.Add(c);
                    Note("renew due ore="+ore+" planet="+c.Planet+" gid="+c.Gid+" veins="+known.Count);
                }
                // Retain ten minutes of the home rocket and fusion budget,
                // including a launch forecast between production surveys.
                internal int FreeRods()
                {
                    if(!GameMain.history.ItemUnlocked(1802)) return 0;
                    long free=b.Available(1802,false);
                    foreach(var h in b.owned)
                    {
                        if(h==null || h.storage==null || b.PrivateItem(h,1802)) continue;
                        foreach(var s in h.storage)
                            if(s.itemId==1802 && s.localLogic==ELogisticStorage.Supply &&
                                PlayerStock.Allowed(b.f,h.entityId,1802))
                            {
                                int held=RemoteOreStation.Unreserved(s);
                                free-=held-PlayerStock.Free(b.f,h.entityId,1802,held);
                            }
                    }
                    return (int)Math.Min(int.MaxValue,Math.Max(0,free-Math.Ceiling(10*(b.RocketRods()+b.FusionBurn()))));
                }
                private bool CanPack(int count)
                {
                    var quote=new FabricationPlan(id=>(int)Math.Min(int.MaxValue,b.KitStock(id)),
                        id=>AutoBuilder.FabricationRecipes(GameMain.history,id,true).ToArray(),b.feeds.Contains,true);
                    var steps=quote.Build(new Dictionary<int,int>{{2211,count},{2101,count},{2011,count}});
                    return steps.All(w=>w.Recipe!=null || b.feeds.Contains(w.Item)) &&
                        steps.Where(w=>w.Recipe!=null && w.Recipe.Handcraft && LDB.items.Select(w.Item).CanBuild)
                            .Sum(w=>w.Units)<4;
                }
                private static double MineBurn(RemoteIndustry.Claim c)
                {
                    long load=(1L+c.Shafts.Count+c.Lanes.Count)*LDB.items.Select(2301).prefabDesc.workEnergyPerTick;
                    // A connected tower may be filling its buffer, or the
                    // player may have added other loads since commissioning.
                    var f=GameMain.data.galaxy.PlanetById(c.Planet).factory;
                    int grid=f.powerSystem.genPool[f.entityPool[c.Fuel.Plant].powerGenId].networkId;
                    var net=grid>0 && grid<f.powerSystem.netCursor ? f.powerSystem.netPool[grid] : null;
                    if(net!=null && net.id==grid) load=Math.Max(load,net.energyRequired);
                    return MineFuel.Burn(load);
                }
                private static int LoadRods(double burn,int free)
                {
                    return Math.Min(free,(int)Math.Min(600,Math.Max(120,Math.Ceiling(2400*burn))));
                }
                private IEnumerable<ImportOrder> LowFuel(PlanetData world)
                {
                    if(world.factory==null) yield break;
                    foreach(int key in new[]{1003,1004,1104,1101,1011})
                    foreach(var c in b.parent.owner.SitesFor(key))
                    {
                        if(c.Planet!=world.id || c.Fuel==null) continue;
                        var fuel=c.Fuel;
                        var store=fuel.Store(world.factory);
                        if(store==null || fuel.Left(world.factory,store)>=180*MineBurn(c)) continue;
                        var order=new ImportOrder(world,c,key==1104 ? 1002 : key==1101 ? 1001 : key){Refill=true};
                        if(order.CanStart(b.parent.owner)) yield return order;
                    }
                }
                internal int AddStops(PlanetData world,List<ImportOrder> stops)
                {
                    int free=-1;
                    foreach(var stop in LowFuel(world))
                    {
                        if(stops.Any(o=>o.Site==stop.Site)) continue;
                        if(free<0) free=Math.Max(0,FreeRods()-stops.Sum(o=>o.Rods));
                        if(free<LDB.items.Select(1802).StackSize) break;
                        stop.Rods=LoadRods(MineBurn(stop.Site),free);
                        free-=stop.Rods;
                        stops.Add(stop);
                    }
                    return free;
                }
                private void PackFuel(List<ImportOrder> jobs)
                {
                    var world=jobs[0].World;
                    var h=GameMain.history;
                    if(!h.ItemUnlocked(2211) || !h.ItemUnlocked(1802)) return;
                    var stops=new List<ImportOrder>();
                    int free=AddStops(world,stops);
                    if(free<0 && HomePower) free=FreeRods();
                    if(HomePower && free<120) Note("keep field planet="+world.id+" freeRods="+free);
                    if(HomePower && free>=120 && h.ItemUnlocked(2101) && h.ItemUnlocked(2011))
                    {
                        int kits=0;
                        long wind=b.KitStock(world.windStrength>0 ? 2203 : 2205);
                        foreach(var job in jobs)
                        {
                            if(job.Ships>0 || job.Backup || job.Site.WindOnly || job.Site.Fuel!=null || free<120) continue;
                            int field=RemoteProject.MineField(job);
                            long load=RemoteProject.MineLoad(job);
                            if(field<8 && world.windStrength>=.6f && field-wind<4 && !job.Site.Crowded ||
                                load>LDB.items.Select(2211).prefabDesc.genEnergyPerTick || !CanPack(kits+1))
                            {
                                wind=Math.Max(0,wind-field);
                                Note("keep field planet="+world.id+" units="+field);
                                continue;
                            }
                            double burn=MineFuel.Burn(load);
                            if(burn<=0) continue;
                            job.Rods=LoadRods(burn,free);
                            free-=job.Rods;
                            kits++;
                        }
                    }
                    jobs.AddRange(stops);
                }
                private ImportOrder urgentFuel;
                private void WatchFuel(PlanetFactory f,RemoteIndustry.Claim c,int ore,long now)
                {
                    var fuel=c.Fuel;
                    if(fuel==null) return;
                    var store=fuel.Store(f);
                    if(store==null)
                    {
                        c.ForgetFuel();
                        Note("fuel changed gid="+c.Gid);
                        return;
                    }
                    fuel.Announce(f,store);
                    int left=fuel.Left(f,store);
                    double burn=MineBurn(c);
                    if(left>=180*burn) { fuel.Warned=false; return; }
                    int free=FreeRods();
                    if(!fuel.Warned)
                    {
                        fuel.Warned=true;
                        Note("fuel low gid="+c.Gid+" rods="+left+" minutes="+(int)(left/burn)+" free="+free);
                    }
                    if(free>=LDB.items.Select(1802).StackSize && left<60*burn && urgentFuel==null && (fuel.Sent==0 || now-fuel.Sent>=432000))
                    {
                        var order=new ImportOrder(f.planet,c,ore){Refill=true};
                        if(!InletOff(order)) urgentFuel=order;
                    }
                }
                // Nobody takes this ore at present. Its mine must not keep the
                // only place in the queue from the others.
                private bool InletOff(ImportOrder order)
                {
                    return PlayerStock.Grown(b.f) && !ServiceInlet(order);
                }
                private bool ServiceInlet(ImportOrder order)
                {
                    return b.ImportStands || shortages.Any(q=>q.Item==order.Ore && q.Watching && Inlet(q.Item)) && PlayerStock.Grown(b.f);
                }
                private void StartManifest(Dictionary<int,int> bill)
                {
                    roomTried=false;
                    b.Start(new AutoBuilder(bill,b.name,FactoryStock.In(b.f)),"manifest");
                    int rods;
                    if(bill.TryGetValue(1802,out rods) && b.actor.package.GetItemCount(1802)>rods &&
                        StudyCargo.FreeSlots(b.actor.package)<4) b.KitBlocked(b.f,b.actor);
                }
                private bool RefuelDue()
                {
                    if(urgentFuel!=null && InletOff(urgentFuel)) urgentFuel=null;
                    if(urgentFuel==null || !Ready("MineFleet") || !ServiceInlet(urgentFuel)) return false;
                    var order=urgentFuel;
                    urgentFuel=null;
                    if(!order.CanStart(b.parent.owner)) return false;
                    var fuel=order.Site.Fuel;
                    long now=GameMain.gameTick;
                    double burn=MineBurn(order.Site);
                    if(fuel.Left(order.World.factory,fuel.Store(order.World.factory))>=60*burn ||
                        fuel.Sent!=0 && now-fuel.Sent<432000) return false;
                    order.Rods=LoadRods(burn,FreeRods());
                    if(order.Rods<LDB.items.Select(1802).StackSize) return false;
                    var stops=new List<ImportOrder>{order};
                    AddStops(order.World,stops);
                    var flight=new RemoteProject(b,stops,b.hub);
                    var bill=flight.ManifestBill();
                    bool fits=flight.FitFuel(bill,int.MaxValue);
                    if(MakeRoom(flight) || !fits)
                    {
                        flight.Dispose();
                        return false;
                    }
                    fuel.Sent=now;
                    b.name="MineFleet"; b.start=now;
                    b.attempts.TryGetValue(b.name,out b.failures);
                    trip=flight;
                    Note("refuel trip gid="+order.Site.Gid+" rods="+order.Rods);
                    StartManifest(bill);
                    return true;
                }
                private ImportOrder repair;
                private long fuelRetry,roomRetry;
                private bool roomTried;
                private readonly Dictionary<int,Queue<long>> repairTimes=new Dictionary<int,Queue<long>>();
                private readonly Dictionary<int,long> repairPause=new Dictionary<int,long>();
                // Empty the bag once when it alone keeps fuel at home. The
                // quote after that leaves with what fits.
                private bool MakeRoom(RemoteProject load)
                {
                    if(b.returnManifest) return load.RoomWanted>0;
                    long now=GameMain.gameTick;
                    if(load.RoomWanted<=0 || roomTried || now<roomRetry || now<b.stowAfter) { roomTried=false; return false; }
                    roomTried=true;
                    roomRetry=now+36000;
                    b.manifestRoom=load.RoomWanted; b.returnManifest=true;
                    Note("fuel waits for room slots="+load.RoomWanted+" free="+StudyCargo.FreeSlots(b.actor.package));
                    return true;
                }
                // Three flights in two hours have not helped this mine. A
                // fourth one of the same kind will not either.
                private bool TooOften(int gid)
                {
                    long now=GameMain.gameTick;
                    Queue<long> times;
                    if(!repairTimes.TryGetValue(gid,out times)) return false;
                    while(times.Count>0 && now-times.Peek()>=432000) times.Dequeue();
                    return times.Count>=3;
                }
                private void CheckPower(PlanetFactory f,RemoteIndustry.Claim c,StationComponent dock,int ore)
                {
                    long until;
                    if(TooOften(c.Gid) || repairPause.TryGetValue(c.Gid,out until) && GameMain.gameTick<until) return;
                    if(repair==null && !ServiceInlet(new ImportOrder(f.planet,c,ore))) return;
                    if(c.WindReturn && repair==null)
                    {
                        var retry=new ImportOrder(f.planet,c,ore){Anchor=c.WindAnchor,Repair=c.WindCount};
                        if(retry.CanStart(b.parent.owner)) { repair=retry; return; }
                        if(!RemoteTerrain.Available(f.planet)) return;
                        c.WindReturn=false;
                    }
                    if(repair==null && c.Crowded && !c.WindOnly && c.Fuel==null && GameMain.gameTick>=fuelRetry && !TooOften(c.Gid) && HomePower && FreeRods()>=120 &&
                        GameMain.history.ItemUnlocked(2211) && CanPack(1))
                    {
                        var retry=new ImportOrder(f.planet,c,ore){Anchor=c.WindAnchor,Repair=c.WindCount};
                        if(retry.CanStart(b.parent.owner)) { repair=retry; return; }
                    }
                    if(c.RepairSent || repair!=null || !ImportOrder.PoweredWorld(f.planet) ||
                        !GameMain.history.ItemUnlocked(2201) || dock.storage==null || dock.storage.Length==0) return;
                    var planet=f.planet;
                    bool wind=planet.windStrength>0;
                    int generator=wind ? 2203 : 2205;
                    long output=(long)(LDB.items.Select(generator).prefabDesc.genEnergyPerTick*
                        (wind ? planet.windStrength : planet.luminosity*.45f));
                    if(output<=0 || !GameMain.history.ItemUnlocked(generator)) return;
                    // Less than one stack is never sent, see RefuelDue.
                    bool backup=c.Fuel!=null && c.Fuel.Warned && FreeRods()<LDB.items.Select(1802).StackSize;
                    var grids=new HashSet<int>();
                    foreach(int entity in RemoteIndustry.PaidMiners(f,c,dock,ore))
                    {
                        var ps=f.powerSystem;
                        int pc=f.entityPool[entity].powerConId;
                        if(ps==null || pc<=0 || pc>=ps.consumerCursor || !grids.Add(ps.consumerPool[pc].networkId)) continue;
                        long gap=backup ? ImportOrder.GapWithout(f,entity,b.parent.owner,c.Fuel.Plant) :
                            ImportOrder.PowerGap(f,entity,b.parent.owner);
                        if(!backup && c.Fuel!=null && c.Fuel.Warned &&
                            ps.genPool[f.entityPool[c.Fuel.Plant].powerGenId].networkId==ps.consumerPool[pc].networkId) continue;
                        if(gap<=0) continue;
                        repair=new ImportOrder(planet,c,ore){ Anchor=entity,Backup=backup,Repair=(int)Math.Min(48,Math.Ceiling((double)gap/output)) };
                        Note("repair due gid="+dock.gid+" miner="+entity+" gap="+gap+" fuelBackup="+backup);
                        break;
                    }
                }
                private bool RepairDue()
                {
                    if(RefuelDue()) return true;
                    if(repair!=null && !ServiceInlet(repair))
                    {
                        repairPause[repair.Site.Gid]=GameMain.gameTick+3600;
                        Note("repair waits for inlet gid="+repair.Site.Gid);
                        repair=null;
                    }
                    if(repair==null || !Ready("MineFleet") ||
                        GameMain.gameTick<repairRetry && PlayerStock.Grown(b.f)) return false;
                    var order=repair;
                    repair=null;
                    if(!order.CanStart(b.parent.owner)) return false;
                    if(order.Backup && (order.Site.Fuel==null || !order.Site.Fuel.Warned || FreeRods()>=LDB.items.Select(1802).StackSize)) return false;
                    // No turbine fits there any more. The trip is worth it only with fuel.
                    order.FuelOnly=order.Site.Crowded && !order.Site.WindReturn;
                    // The next mine must get its turn while this one waits.
                    if(order.FuelOnly && GameMain.gameTick<fuelRetry) { repairPause[order.Site.Gid]=fuelRetry; return false; }
                    if(TooOften(order.Site.Gid)) { Note("repair too often gid="+order.Site.Gid); return false; }
                    var jobs=new List<ImportOrder>{order};
                    PackFuel(jobs);
                    if(order.FuelOnly && order.Rods==0) { repairPause[order.Site.Gid]=GameMain.gameTick+36000; return false; }
                    trip=new RemoteProject(b,jobs,b.hub);
                    var bill=trip.ManifestBill();
                    if(!trip.FitFuel(bill,int.MaxValue))
                    {
                        fuelRetry=GameMain.gameTick+(MakeRoom(trip) ? 3600 : 36000);
                        // Give another mine the first WatchMines scan after fuelRetry.
                        repairPause[order.Site.Gid]=fuelRetry+3600;
                        trip.Dispose(); trip=null;
                        Note("repair without fuel gid="+order.Site.Gid+" retry="+fuelRetry+" mine="+repairPause[order.Site.Gid]);
                        return false;
                    }
                    b.name="MineFleet"; b.start=GameMain.gameTick;
                    b.attempts.TryGetValue(b.name,out b.failures);
                    Note("repair kit gid="+order.Site.Gid+" generators="+order.Repair);
                    StartManifest(bill);
                    return true;
                }
                private void WatchMines(long now)
                {
                    var owner=b.parent.owner;
                    foreach(int key in new[]{1003,1004,1104,1101,1011})
                    foreach(var c in owner.SitesFor(key))
                    {
                        var planet=GameMain.data.galaxy.PlanetById(c.Planet);
                        if(planet==null || !c.Matches(planet.factory,true) || !c.Matches(planet.factory,false)) continue;
                        var f=planet.factory;
                        var s=RemoteOreStation.Lookup(f,c.Station);
                        int ore=key==1104 ? 1002 : key==1101 ? 1001 : key;
                        if(s==null || owner.FindStation(key,s)!=c || !RemoteIndustry.Supplying(f,c,ore)) continue;
                        if(trip==null && !planet.loading && !planet.factoryLoading)
                        {
                            WatchFuel(f,c,ore,now);
                            CheckPower(f,c,s,ore);
                        }
                        WatchShips(s,s,ore);
                        foreach(var h in landings) if(owner.Owns(b.f.planet,h)) WatchShips(h,s,ore);
                        if(Ships(s)>0 && s.energy<s.energyMax) ChargeSample(f,c,s,ore);
                        if(now%36000!=0) continue;
                        var active=ImportLane.ContactsAt(f,c,ore);
                        foreach(int group in active.Keys.Where(id=>id>0 && id<f.veinCursor && f.veinPool[id].id==id)
                            .Select(id=>(int)f.veinPool[id].groupIndex).Distinct())
                        {
                            var id=Tuple.Create(planet.id,group);
                            Tuple<long,long> last;
                            if(balances.TryGetValue(id,out last) && last.Item1==now) continue;
                            long left=0;
                            for(int v=1;v<f.veinCursor;v++)
                            {
                                var vein=f.veinPool[v];
                                if(vein.id==v && vein.groupIndex==group && vein.productId==ore)
                                    left+=vein.amount;
                            }
                            balances[id]=Tuple.Create(now,left);
                            double rate=Drain(id,now,left,last==null || now<=last.Item1 ? 0 :
                                3600d*(last.Item2-left)/(now-last.Item1));
                            if(last==null || now<=last.Item1) continue;
                            if(rate>0 && left<180*rate) fadingGroups.Add(id);
                            // Net extraction incorporates real power, idle time
                            // and veins utilization. Re-estimate every ten minutes.
                            Note("reserve planet="+planet.id+" ore="+ore+" group="+group+" remaining="+left+
                                " lossPM="+rate.ToString("0.0")+" dryHour="+
                                (rate>0 ? (now/216000d+left/rate/60).ToString("0.0") : "idle"));
                        }
                        CheckLife(f,c,ore,active);
                    }
                }
                private readonly Dictionary<int,double> lowPower=new Dictionary<int,double>();
                private void ChargeSample(PlanetFactory f,RemoteIndustry.Claim c,StationComponent s,int ore)
                {
                    var grids=new HashSet<int>();
                    ImportLane.ContactsAt(f,c,ore,grids);
                    var power=f.powerSystem;
                    double ratio=1;
                    foreach(int net in grids)
                    {
                        var grid=net>0 && net<power.netCursor ? power.netPool[net] : null;
                        ratio=Math.Min(ratio,grid==null ? 0 : grid.energyRequired==0 ? 1 : grid.consumerRatio);
                    }
                    double last;
                    if(!lowPower.TryGetValue(s.gid,out last) || ratio<last || GameMain.gameTick%36000==0)
                        Note("charging gid="+s.gid+" ore="+ore+" consumerRatio="+ratio.ToString("0.000")+
                            " energyMJ="+s.energy/1000000);
                    lowPower[s.gid]=ratio;
                }
                private readonly int[] bankBefore=new int[5];
                private long ironLeft;
                private long ironSample,ironBefore;
                private bool homeIronDue,homeIronCovered;
                private int priorIron,ironFlow;
                private void WatchStock(long now)
                {
                    var bank=b.importBank;
                    if(bank!=null && b.f.transport.GetStationComponent(bank.id)==bank)
                    for(int i=0;i<bank.storage.Length && i<bankBefore.Length;i++)
                    {
                        var slot=bank.storage[i];
                        if(slot.count<bankBefore[i])
                            Note("bank job="+b.name+" item="+slot.itemId+" took="+(bankBefore[i]-slot.count)+
                                " left="+slot.count+" import="+b.ImportAccess);
                        bankBefore[i]=slot.count;
                    }
                    if(now%36000!=0 && ironSample!=0) return;
                    ironLeft=0;
                    for(int i=1;i<b.f.veinCursor;i++)
                    {
                        var v=b.f.veinPool[i];
                        if(v.id==i && v.productId==1001) ironLeft+=v.amount;
                    }
                    if(!homeIronDue)
                    {
                        double loss=Drain(Tuple.Create(b.f.planet.id,0),now,ironLeft,ironSample==0 || now<=ironSample ?
                            0 : (ironBefore-ironLeft)*3600d/(now-ironSample));
                        if(loss>0 && ironLeft<180*loss)
                        {
                            homeIronDue=true;
                            Note("renew homeFe left="+ironLeft+" lossPM="+loss.ToString("0.0"));
                        }
                    }
                    ironBefore=ironLeft; ironSample=now;
                    if(now%216000==0) Note("homeFe left="+ironLeft+" planPM="+IronDuty+
                        " dryHour="+(now/216000d+ironLeft/(60d*IronDuty)).ToString("0.0"));
                }
                private double IronDuty { get { return Math.Max(b.Purple ? 1750d : 750d,b.totalNeed.At(1001)); } }
                private bool IronDue()
                {
                    // Compare remaining work to actual home ore. The mission
                    // horizon sets the forecast length, never a departure time.
                    double minutes=Math.Max(0,50*60-GameMain.gameTick/3600d);
                    // The lanes at home wear out hours before their groups.
                    // In T83 22,000 plates were gone three hours after the
                    // smelters had begun to outrun them.
                    bool behind=b.installed.Contains("Rocket") && b.Supply(1001)<b.Required(b.totalNeed,1001);
                    return homeIronDue || (b.installed.Contains("Import4") || behind || Low(1001,1101)) && ironLeft<IronDuty*minutes;
                }
                // Contacts abroad and lanes at home against the forecast.
                private bool Undersupplied(int ore)
                {
                    if(b.Covered(ore)) return false;
                    int remote=SourceRate(ore);
                    return remote==0 || remote+b.Supply(ore)-Landed(ore)<1.1*b.Required(b.totalNeed,ore);
                }
                // Visits and recalls can suspend observation while native ships keep flying.
                // Ordinary controller retries already leave gaps of up to 1800 ticks.
                private void ResumeWatches(long now)
                {
                    long missed=now-lastSample-1;
                    foreach(var q in shortages)
                    {
                        if(q.FleetUntil>lastSample) q.FleetUntil+=missed;
                        else if(q.GasSince>0 && !q.GasHeld) q.GasSince+=missed;
                        else continue;
                        Note("import watch resumed item="+q.Item+" missed="+missed);
                    }
                }
                internal void Sample()
                {
                    long now=GameMain.gameTick;
                    if(now==lastSample) return;
                    if(lastSample>0 && now-lastSample>1800) ResumeWatches(now);
                    if(now>=nextLanding)
                    {
                        nextLanding=now+600;
                        SizeLandings();
                        CheckLandings(now);
                        if(sourceSurvey==null && PlayerStock.Grown(b.f)) sourceSurvey=SurveySupply().GetEnumerator();
                    }
                    if(sourceSurvey!=null && !sourceSurvey.MoveNext()) { sourceSurvey.Dispose(); sourceSurvey=null; }
                    lastSample=now;
                    if(now%60==0)
                        foreach(int ore in new[]{1003,1004})
                            foreach(var s in b.parent.owner.OtherSources(b.f.planet,ore)) b.parent.owner.SamplePort(s,ore);
                    WatchHydrogen(now);
                    WatchHomeGas(now);
                    for(int k=0;k<shortages.Length;k++)
                    {
                        var q=shortages[k];
                        if(q.FleetUntil>0) WatchFleet(q,now);
                        if(!q.Watching && Since(q)==0 && q.Retry==0) continue;
                        if(q.Item==1120)
                        {
                            if(Receiver() && !b.PrivateSlot(gasPort,gasSlot))
                                ObserveLanding(q,gasPort.storage[gasSlot],gasPort.gid);
                            else { q.Watching=false; q.Last=0; }
                        }
                        else
                        {
                            if(q.OreSamples!=null && q.FleetTicks<10000000)
                            {
                                var port=q.Moved ? q.Port : b.hub;
                                if(port!=null && port.gid==q.SampleGid)
                                {
                                    q.ShipTicks+=port.workShipCount;
                                    q.FleetTicks+=Ships(port);
                                }
                            }
                            if(q.Moved && q.Port!=null && q.Port!=b.hub && b.Standing(q.Port))
                            {
                                int at=DemandSlot(q.Port,q.Item);
                                if(at>=0) ObserveLanding(q,q.Port.storage[at],q.Port.gid);
                                continue;
                            }
                            if(q.Moved && q.Port!=b.hub && PlayerStock.Grown(b.f)) continue;
                            int slot=OreSlot(q.Item);
                            if(slot>=0 && b.hub.storage[slot].remoteLogic==ELogisticStorage.Demand &&
                                b.hub.storage[slot].localLogic==ELogisticStorage.Supply)
                                ObserveLanding(q,b.hub.storage[slot],b.hub.gid);
                            else { q.Watching=false; q.Last=0; }
                        }
                    }
                    WatchIce(now);
                    WatchStock(now);
                    if(b.installed.Contains("ImportFe"))
                    {
                        int iron=0;
                        foreach(var h in landings)
                            if(b.f.transport.GetStationComponent(h.id)==h)
                                foreach(var s in h.storage)
                                    if(s.itemId==1001 && s.remoteLogic==ELogisticStorage.Demand) iron+=s.count;
                        ironFlow+=Math.Max(0,iron-priorIron);
                        priorIron=iron;
                    }
                    // Positive station deltas are a lower bound when a drone
                    // or belt draws from the same slot during this tick.
                    for(int i=0;i<6;i++)
                    {
                        int id=i<3 ? 1002+i : 1101+i;
                        int total=0;
                        for(int j=0;j<landings.Count;j++)
                        {
                            var h=landings[j];
                            if(b.f.transport.GetStationComponent(h.id)!=h) continue;
                            foreach(var s in h.storage)
                                if(s.itemId==id && (i<3 ? s.remoteLogic==ELogisticStorage.Demand :
                                    s.localLogic==ELogisticStorage.Supply)) total+=s.count;
                        }
                        flow[i]+=Math.Max(0,total-prior[i]);
                        prior[i]=total;
                    }
                    if(now%3600==0) WatchMines(now);
                    if(now%36000!=0) return;
                    double minutes=FlowMinutes(ref flowMark,now);
                    landed[0]=ironFlow/minutes;
                    for(int i=0;i<3;i++) landed[i+1]=flow[i]/minutes;
                    Note("tenMin Cu/Si/Ti ore then bars="+string.Join("/",flow.Select(n=>(n/minutes).ToString("0.#")))+
                        " homeShips="+landings.Sum(h=>Ships(h))+" awayTicks="+absent+" ironPM="+(ironFlow/minutes).ToString("0.#"));
                    ironFlow=0;
                    Array.Clear(flow,0,flow.Length);
                }
                internal void Demand(int slot,int id)
                {
                    // Drones share the heap with the hub and with the plain
                    // smelter rows, as in any planetary landing.
                    b.f.transport.SetStationStorage(b.dock.id,slot,id,LandingSize(id),
                        ELogisticStorage.Supply,ELogisticStorage.Demand,b.actor);
                }
                internal void Dispatch()
                {
                    var dock=b.dock;
                    if(b.name=="Import")
                    {
                        if(dock!=b.hub) landings.Add(dock);
                        return;
                    }
                    b.parent.owner.RegisterHub(b.f,dock);
                    Configure(dock,b.hub);
                    StationSupply.SupplyCompanionShips(b.actor,dock,RowShips);
                    landings.Add(dock);
                    Note(b.name+" gid="+dock.gid+" ships="+Ships(dock));
                }
                private bool Ready(string key)
                {
                    long until;
                    return !b.installed.Contains(key) && (!b.feeds.Contains(6005) || !b.HeldRow(key) &&
                        (key!="GasInlet" || b.SwitchAllowed(key))) &&
                        (!b.cooldown.TryGetValue(key,out until) || GameMain.gameTick>=until);
                }

                private StationComponent berth;
                internal int RowShips { get; private set; }
                private readonly Dictionary<int,long> stockQuote=new Dictionary<int,long>();
                private long InStock(int item)
                {
                    if(active!=null || quotingLanding!=null || quotingSmelter)
                    {
                        long stock;
                        if(stockQuote.TryGetValue(item,out stock)) return stock;
                        stock=b.KitStock(item);
                        if(!b.ImportAccess && b.importBank!=null && b.owned.Contains(b.importBank) &&
                            b.importBank.storage!=null && !b.PrivateItem(b.importBank,item))
                            stock+=b.importBank.storage.Where(s=>s.itemId==item && s.localLogic==ELogisticStorage.Demand)
                                .Sum(s=>RemoteOreStation.Unreserved(s));
                        stockQuote[item]=stock;
                        return stock;
                    }
                    long count=b.ImportAvailable(item);
                    // The depot is a buyer as well as the builder's pickup
                    // point. On-hub smelters also return their plates here.
                    foreach(var h in new[]{b.depot,b.hub})
                        if(h!=null && h.storage!=null && b.f.transport.GetStationComponent(h.id)==h)
                            foreach(var s in h.storage)
                                if(s.itemId==item && (h==b.depot || s.localLogic==ELogisticStorage.Supply))
                                    count+=RemoteOreStation.Unreserved(s);
                    return count;
                }

                // The hub uses FleetLot. Only complete partially crewed
                // extra receivers here, after committed outbound kits.
                private bool MoreShips()
                {
                    if(!Ready("ImportShips")) return false;
                    berth=landings.FirstOrDefault(h=>h!=null && h!=b.hub && h.isStellar && b.parent.owner.Owns(b.f.planet,h) &&
                        Ships(h)<10 && (!PlayerStock.Grown(b.f) || h.storage!=null &&
                        !h.storage.Any(s=>s.itemId==1003 || s.itemId==1004 || s.itemId==1120)));
                    if(berth==null) return false;
                    int n=Ships(berth);
                    for(int target=10;target>=Math.Min(10,n+2);target--)
                    {
                        if(!Funded(target-n,0)) continue;
                        b.name="ImportShips"; b.start=GameMain.gameTick;
                        b.attempts.TryGetValue(b.name,out b.failures);
                        b.fleetTarget=target;
                        PrepareFleet(target);
                        return true;
                    }
                    return false;
                }
                internal void PrepareFleet(int target)
                {
                    if(b.name=="Ships") berth=b.hub;
                    if(!b.parent.owner.Owns(b.f.planet,berth) || active!=null && active.Item!=1120 &&
                        (berth!=OrePort(active) || GameMain.gameTick-b.start>36000)) throw new ProductionSiteUnavailable("fleet berth changed");
                    int ships=target-Ships(berth);
                    if(ships<=0) { b.End("already staffed"); return; }
                    int need=10*(ships-RemoteIndustry.Spendable(b.actor,5002))-RemoteIndustry.Spendable(b.actor,1303);
                    var chips=need>0 ? b.Stock(1303) : null;
                    if(chips==null && !b.PrivateItem(b.processors,1303)) chips=b.processors;
                    if(need>0 && chips!=null && chips.storage!=null && b.f.transport.GetStationComponent(chips.id)==chips)
                    {
                        b.phase="processors";
                        if(!b.Near(chips)) return;
                        int slot=Array.FindIndex(chips.storage,s=>s.itemId==1303 &&
                            (chips==b.importBank || chips==b.depot || s.localLogic==ELogisticStorage.Supply));
                        int got=RemoteOreStation.TakeAvailable(chips,b.actor,1303,need,slot);
                        if(got>0) FactoryStock.Changed(b.f);
                        if(got<need && GameMain.gameTick-b.start<7200) return;
                    }
                    Note("fleet gid="+berth.gid+" target="+target+" order="+ships);
                    b.Start(new AutoBuilder(new Dictionary<int,int>{{5002,ships}},b.name,FactoryStock.In(b.f)),"fleet");
                }
                internal void Staff(int target)
                {
                    if(!b.parent.owner.Owns(b.f.planet,berth) || active!=null &&
                        (!b.Standing(berth) || GameMain.gameTick-b.start>36000 ||
                        active.Item!=1120 && (berth!=OrePort(active) || !Inlet(active.Item))))
                        throw new ProductionSiteUnavailable("fleet berth changed");
                    if(!b.Near(berth)) return;
                    StationSupply.SupplyCompanionShips(b.actor,berth,target);
                    b.RememberSettings(berth);
                    if(Ships(berth)<target) throw new ProductionSiteUnavailable("incomplete batch");
                    FactoryStock.Changed(b.f);
                    if(active!=null && active.Item!=1120 && berth==OrePort(active) && berth.workShipDatas!=null)
                    {
                        active.FleetUntil=GameMain.gameTick+(PlayerStock.Grown(b.f) ? 36000 : 72000);
                        active.FleetRun=active.FleetAway=0;
                        for(int i=0;i<berth.workShipCount && i<berth.workShipDatas.Length;i++)
                            active.FleetAway|=1<<berth.workShipDatas[i].shipIndex;
                        Note("fleet round trip ore="+active.Item+" until="+active.FleetUntil);
                    }
                    if(moving!=null && YoungLanding) { moving.Next=0; moving=null; }
                    Opened(active);
                    b.End("staffed "+Ships(berth)+" gid="+berth.gid);
                }
                // One collector takes 140 alloy and a tower's chips. The first
                // flight ends the hydrogen shortage, so it is served first.
                internal bool FlightDue { get { return b.Purple && !receivedGas && gasTrips==0 && !b.parent.owner.CollectorParked &&
                    GameMain.history.TechUnlocked(1606); } }
                private bool Funded(int ships,int towers)
                {
                    int alloy=active==null && quotingLanding==null && FlightDue && !PlayerStock.Grown(b.f) ? 140 : 0,chips=alloy>0 ? 40 : 0;
                    int make=Math.Max(0,ships-(int)InStock(5002));
                    int build=Math.Max(0,towers-(int)InStock(Stellar));
                    int boosters=Math.Max(0,2*make-(int)InStock(1406));
                    int bases=Math.Max(0,build-(int)InStock(Planetary));
                    return InStock(1303)>=make*10+bases*40+chips &&
                        InStock(1107)>=make*10+boosters*5+build*40+alloy && InStock(1204)>=boosters*5 &&
                        (build==0 || InStock(1206)>=20*(build+bases) && (bases==0 ||
                            InStock(1106)>=40*bases && InStock(1103)>=40*bases)) &&
                        (quotingLanding!=null || SpareLanding(0,towers,ships));
                }
                private bool RowReady(string key)
                {
                    if(!Ready(key)) return false;
                    // With a staffed bank size the first lot to its four-ship
                    // reserve. Before it opens, use already available parts.
                    if(b.importBank!=null && b.ImportReserveReady(4,1) && Funded(4,1))
                    {
                        RowShips=4;
                        return true;
                    }
                    // Start smelting with a small paid fleet, then use the
                    // added chip supply for the rest of this station's crew.
                    for(int n=key=="Import2" ? 4 : 10;n>=2;n--)
                        if(Funded(n,1)) { RowShips=n; return true; }
                    return false;
                }
                private bool Row(string key)
                {
                    b.name=key;
                    b.attempts.TryGetValue(key,out b.failures);
                    if(key=="ImportFe") return b.Row(key,1,6,1,6);
                    return key=="ImportCu" ? b.Row(key,3,5,3,4) : b.Row(key,59,7,65,5);
                }

                private bool CopperDue()
                {
                    long unworked=0;
                    for(int i=1;i<b.f.veinCursor;i++)
                    {
                        var v=b.f.veinPool[i];
                        if(v.id==i && v.productId==1002 && v.minerCount==0) unworked+=v.amount;
                    }
                    return unworked<800L*600 || b.DryInput(1104) || b.installed.Contains("Import4");
                }
                private static long Reserve(PlanetData p,HashSet<EVeinType> types)
                {
                    lock(p.veinGroupsLock)
                        return p.runtimeVeinGroups==null ? 0 : p.runtimeVeinGroups.Where(g=>types.Contains(g.type))
                            .Sum(g=>(long)g.amount);
                }
                // Rank each world's best unclaimed bank, not its gross ore.
                // SurveyForOrder then checks real miner contacts and exits.
                private Tuple<int,long> FreshGroup(PlanetData p,int ore,HashSet<EVeinType> types)
                {
                    var f=p.factory;
                    var planned=Independent ? RemoteProject.PlannedVeins(f) : null;
                    if(f!=null && f.veinPool!=null)
                        return f.veinPool.Take(f.veinCursor).Where(v=>v.id>0 && v.amount>0 &&
                            v.productId==ore && v.minerCount==0 && (planned==null || !planned.Contains(v.id)) &&
                            !RemoteMineSite.Reserved(f,v.pos) && !fadingGroups.Contains(Tuple.Create(p.id,(int)v.groupIndex)))
                            .GroupBy(v=>v.groupIndex).Select(g=>Tuple.Create(g.Count(),g.Sum(v=>(long)v.amount)))
                            .OrderByDescending(g=>g.Item1).ThenByDescending(g=>g.Item2).FirstOrDefault();
                    lock(p.veinGroupsLock)
                        return p.runtimeVeinGroups==null ? null : p.runtimeVeinGroups.Where(g=>g.amount>0 && types.Contains(g.type))
                            .Select(g=>Tuple.Create((int)g.count,(long)g.amount)).OrderByDescending(g=>g.Item1)
                            .ThenByDescending(g=>g.Item2).FirstOrDefault();
                }
                private bool Refused(PlanetData p)
                {
                    long until;
                    return p!=null && refused.TryGetValue(p.id,out until) && GameMain.gameTick<until;
                }
                private PlanetData Source(int ore)
                {
                    var types=OreExpedition.TypesFor(ore);
                    var home=b.f.planet;
                    var choices=home.star.planets.Where(p=>p!=home && !Refused(p) &&
                            ImportOrder.PoweredWorld(p) && RemoteTerrain.Available(p))
                        .Select(p=>new { World=p, Best=FreshGroup(p,ore,types) }).Where(p=>p.Best!=null)
                        .OrderByDescending(p=>p.Best.Item1).ThenByDescending(p=>p.Best.Item2)
                        .ThenBy(p=>(p.World.uPosition-home.uPosition).magnitude).Select(p=>p.World).ToArray();
                    if(Independent && choices.Any(p=>!RepeatedRefusal(p.id)))
                        choices=choices.Where(p=>!RepeatedRefusal(p.id)).ToArray();
                    if(OreBalance.Shortages.Any(s=>s.Item==ore))
                        return choices.FirstOrDefault(p=>OreBalance.Preferred(ore,p.id)) ?? choices.FirstOrDefault();
                    // Preserve a viable old wind destination before taking the ranked fallback.
                    if(!Renewal(ore))
                    {
                        var old=home.star.planets.Where(p=>p!=null && p!=home && p.windStrength>0 &&
                            RemoteTerrain.Available(p) && Reserve(p,types)>0).OrderByDescending(p=>Reserve(p,types))
                            .ThenBy(p=>(p.uPosition-home.uPosition).magnitude).FirstOrDefault();
                        if(old!=null && choices.Contains(old)) return old;
                    }
                    return choices.FirstOrDefault(p=>p.windStrength>0) ?? choices.FirstOrDefault();
                }
                private readonly Dictionary<int,int> prospects=new Dictionary<int,int>();
                // A mine that cannot be finished must not take every flight.
                // In T78 one of iron did, and silicon never had its turn.
                private readonly Dictionary<int,long> refused=new Dictionary<int,long>();
                private readonly Dictionary<int,int> refusals=new Dictionary<int,int>();
                private void Refuse(int ore)
                {
                    // The existing signature is retained. Its key is now the destination planet.
                    int n;
                    refusals.TryGetValue(ore,out n);
                    refusals[ore]=n+1;
                    refused[ore]=GameMain.gameTick+Math.Min(432000,36000L<<Math.Min(n,4));
                    Note("refused planet="+ore+" until="+refused[ore]);
                }
                internal bool UnreceivedCollectors
                {
                    get { return (!receivedGas || !Receiver()) && RemoteGas.Installed(b.f.planet)>gas.Receipts.Count; }
                }
                private int Living(int ore)
                {
                    return b.parent.owner.SitesFor(ImportOrder.ClaimKey(ore)).Count(c=>{
                        if(fading.Contains(c)) return false;
                        var p=GameMain.data.galaxy.PlanetById(c.Planet);
                        return p!=null && ImportLane.ContactsAt(p.factory,c,ore).Count>0;
                    });
                }
                private int TargetRate(int ore)
                {
                    bool launch=b.Purple || GameMain.history.RecipeUnlocked(83);
                    int target=ore==1003 ? (launch ? 1560 : 840)+420*Plain : (launch ? 1140 : 540)+300*Plain;
                    return (int)Math.Max(0,Math.Ceiling(target-PlayerStock.Rate(b.f,ore,target)));
                }
                // Mine receipts, unlike home row marks, persist on unloaded worlds.
                private bool RepeatedRefusal(int planet)
                {
                    int n;
                    return refusals.TryGetValue(planet,out n) && n>=2;
                }
                private RemoteIndustry.Claim PendingMine(int ore)
                {
                    return UnfinishedMine(ore,false);
                }
                private RemoteIndustry.Claim UnfinishedMine(int ore,bool retry)
                {
                    var owner=b.parent.owner;
                    foreach(var c in owner.SitesFor(ImportOrder.ClaimKey(ore)))
                    {
                        if(RepeatedRefusal(c.Planet)!=retry || retry && Refused(GameMain.data.galaxy.PlanetById(c.Planet))) continue;
                        if(c.Miner<=0 || visited.Contains(c) || fading.Contains(c) || c.Mills.Count!=0 || c.Assembly!=null) continue;
                        var p=GameMain.data.galaxy.PlanetById(c.Planet);
                        if(p==null || !c.Matches(p.factory,false)) continue;
                        if(c.Station==0) return c;
                        var s=c.Port(p.factory,c.Gid);
                        if(s!=null && s.storage!=null && s.storage.Length>0 && s.storage[0].itemId==ore &&
                            s.storage[0].remoteLogic==ELogisticStorage.None && s.storage[0].localLogic==ELogisticStorage.None &&
                            owner.FindStation(ore,s)==c && !RemoteIndustry.Supplying(p.factory,c,ore)) return c;
                    }
                    return null;
                }
                private bool Outpost(List<ImportOrder> jobs,int ore)
                {
                    if(ore<=1002 && b.Covered(ore) || active==null && (ore==1003 || ore==1004) && PlayerStock.Grown(b.f)) return false;
                    if(active==null && ore>=1003 && b.parent.owner.OtherRate(b.f.planet,ore)>=TargetRate(ore)) return false;
                    int count=Living(ore);
                    var owner=b.parent.owner;
                    int key=ImportOrder.ClaimKey(ore);
                    // Iron and copper open their first claim here. Later
                    // outposts are branches, as for silicon and titanium.
                    var first=owner.LiveFirst(key);
                    var unfinished=Independent ? PendingMine(ore) : null;
                    PlanetData alternative=null;
                    if(active!=null && Independent && unfinished==null)
                    {
                        var later=UnfinishedMine(ore,true);
                        if(later!=null)
                        {
                            if(owner.CanBranch(key)) alternative=Source(ore);
                            if(alternative==null || alternative.id==later.Planet) unfinished=later;
                            else if(GameMain.gameTick>=active.Report) Note("defer mine planet="+later.Planet+" alternative="+alternative.id);
                        }
                    }
                    if(unfinished!=null && Refused(GameMain.data.galaxy.PlanetById(unfinished.Planet)))
                    { active.Reason="기존 광산 재방문 대기"; return false; }
                    bool branch=first.Miner>0 && (first.Station>0 && (key==ore && unfinished!=first || visited.Contains(first)) ||
                        Independent && RepeatedRefusal(first.Planet) || Refused(GameMain.data.galaxy.PlanetById(first.Planet)));
                    if(Renewal(ore) && !NeedsDelivery(ore)) return false;
                    if(fading.Contains(first) || first.Miner>0 && first.Station>0 && !branch && !Opens(owner,first,ore))
                        branch=true;
                    int limit=ore==1002 ? 2 : 3;
                    if(count>=limit && (count>=5 || (ore<=1002 ? !Undersupplied(ore) : active==null && SourceRate(ore)>=TargetRate(ore))))
                        return false;
                    // A branch whose ships fly already can never start again.
                    // It hid every later outpost of its ore.
                    var claim=branch ? owner.SitesFor(key).FirstOrDefault(c=>owner.BranchNumber(c)>0 &&
                        (!Independent || !RepeatedRefusal(c.Planet)) && !visited.Contains(c) && !fading.Contains(c) &&
                        Opens(owner,c,ore)) ?? new RemoteIndustry.Claim() : first;
                    if(unfinished!=null) { claim=unfinished; branch=owner.BranchNumber(claim)>0; }
                    if(visited.Contains(claim) || jobs.Any(j=>j.Site==claim)) return false;
                    var world=claim.Miner>0 ? GameMain.data.galaxy.PlanetById(claim.Planet) : alternative ?? Source(ore);
                    if(Independent && claim.Miner>0 && (world==null || !claim.Matches(world.factory,false) ||
                        claim.Station>0 && claim.Port(world.factory,claim.Gid)==null)) return false;
                    if(active!=null && world!=null && !Refused(world) && claim.Station==0 &&
                        !MineFunded(2,1)) { active.Reason=active.Reason ?? "성간 물류 기지 재료 대기"; return false; }
                    if(world==null || Refused(world) || jobs.Count>0 && world!=jobs[0].World ||
                        !MineFunded(2*(jobs.Count+1),(claim.Station>0 ? 0 : 1)+jobs.Count(j=>j.New && j.Site.Station==0))) return false;
                    var job=new ImportOrder(world,claim,ore){ New=true, Branch=branch };
                    if(!job.CanStart(owner)) return false;
                    if(unfinished!=null) Note("resume ore="+ore+" planet="+claim.Planet+" miner="+claim.Miner+" gid="+claim.Gid);
                    if(Renewal(ore))
                    {
                        // The old fleet remains in service. Quote ten new ships.
                        if(jobs.Count!=0 || !MineFunded(10,claim.Station>0 ? 0 : 1)) return false;
                        Note("renew order ore="+ore+" planet="+world.id+" sourcePM="+SourceRate(ore));
                    }
                    if(count>=limit) Note("extra mine ore="+ore+" living="+count+" sourcePM="+SourceRate(ore));
                    jobs.Add(job);
                    return true;
                }
                private bool Opens(RemoteIndustry owner,RemoteIndustry.Claim c,int ore)
                {
                    var world=c.Miner>0 ? GameMain.data.galaxy.PlanetById(c.Planet) : Source(ore);
                    return world!=null && !Refused(world) && new ImportOrder(world,c,ore){ New=true, Branch=owner.BranchNumber(c)>0 }.CanStart(owner);
                }
                private int SourceRate(int ore)
                {
                    int contacts=0;
                    int key=ImportOrder.ClaimKey(ore);
                    foreach(var c in b.parent.owner.SitesFor(key))
                    {
                        if(fading.Contains(c)) continue;
                        var p=GameMain.data.galaxy.PlanetById(c.Planet);
                        if(p==null || !c.Matches(p.factory,true) || !c.Matches(p.factory,false)) continue;
                        var s=RemoteOreStation.Lookup(p.factory,c.Station);
                        if(s==null || b.parent.owner.FindStation(key,s)!=c ||
                            !RemoteIndustry.Supplying(p.factory,c,ore)) continue;
                        contacts+=ImportLane.ContactsAt(p.factory,c,ore).Values.Sum();
                    }
                    return (int)(contacts*30*GameMain.history.miningSpeedScale+b.parent.owner.OtherRate(b.f.planet,ore));
                }
                // Twenty minutes of the five-colour draw, as ingots.
                private bool Low(int ore,int bar)
                {
                    long n=0;
                    foreach(var h in b.owned.Concat(landings).Distinct())
                        if(h!=null && b.f.transport.GetStationComponent(h.id)==h)
                            foreach(var s in h.storage)
                                n+=s.itemId==bar ? (ore<=1002 ? 1L : 2L)*s.count : s.itemId==ore ? s.count : 0;
                    return n<8000;
                }
                private long rowsFrom,parkedSince;
                private static readonly string[] Smelters={"Smelt1","Smelt2","Smelt3","Smelt4"};
                // Four small rows and one at the hub cover a young home. The factory of a
                // player takes many times as much. These rows use the ore at the hub, and
                // the ore limits them. The names must not.
                private static readonly string[] MoreSmelters=Enumerable.Range(1,24).Select(n=>"Smelt"+n).ToArray();
                // Without ground every free name would search the whole planet in turn.
                private string NextSmelter()
                {
                    return MoreSmelters.Where(k=>!b.installed.Contains(k) && !b.LostRow(k)).Take(2).FirstOrDefault(k=>b.OrderAllowed(k));
                }
                private int Plain { get { return Smelters.Count(k=>b.installed.Contains(k)); } }
                internal string FreeSmelter()
                {
                    return (PlayerStock.Grown(b.f) ? MoreSmelters : Smelters).FirstOrDefault(k=>!b.installed.Contains(k));
                }
                internal bool Plan()
                {
                    if(GasInletDue()) return true;
                    if(!b.ImportStands || !HomePower && (b.Fleet<10 || !b.Fed(1303))) return false;
                    // The kits are in stock and the first study row is a dozen
                    // short jobs away. An expedition can wait for it.
                    if(b.kits!=null && !b.HasReader)
                    {
                        if(rowsFrom==0) rowsFrom=GameMain.gameTick;
                        if(GameMain.gameTick-rowsFrom<540000) return false;
                    }
                    // A full Import can consume only 720 ore/min. Commission
                    // the next pair ahead of the 840/min four-colour load.
                    // The grown walk accounts for committed ore before ordering any of these rows.
                    bool shared=b.IngotsCovered || PlayerStock.Grown(b.f);
                    if(!shared && RowReady("Import2")) return Row("Import2");
                    bool second=shared || b.installed.Contains("Import2"), third=b.installed.Contains("Import3");
                    if(!second) return false;
                    bool launch=b.Purple || GameMain.history.RecipeUnlocked(83);
                    // The two branches and the third row take half an hour. Until
                    // Purple stands the first two rows cover their buyers.
                    bool expand=launch || b.HasReader && (b.DryFor(1105,18000) || b.DryFor(1106,18000));
                    bool copper=b.installed.Contains("ImportCu");
                    // The rows up to Green come first. Until then only a
                    // shortage at the landings is worth an expedition.
                    bool five=b.feeds.Contains(6005);
                    bool silicon=Low(1003,1105) && !b.Covered(1105), titanium=Low(1004,1106) && !b.Covered(1106);
                    if(PlanCrystal() || five && ExtraGasInlet() || (five || b.Purple) && !PlayerStock.Grown(b.f) && PlanGas()) return true;
                    // Ore lies in heaps at the hub while its smelters run
                    // without a pause. Twelve more beside a plain tower need
                    // no ships and a fifth of the reserve power of a landing.
                    if(launch && !PlayerStock.Grown(b.f) && b.SmeltersDue())
                    {
                        string key=Smelters.FirstOrDefault(k=>!b.installed.Contains(k));
                        int si=landings.Sum(h=>b.SlotCount(h,1003)), ti=landings.Sum(h=>b.SlotCount(h,1004));
                        if(key!=null && Ready(key) && si>=2500 && ti>=2500)
                        {
                            Note("smelters "+key+" ore="+si+"/"+ti);
                            b.attempts.TryGetValue(key,out b.failures);
                            return b.Row(key,59,7,65,5);
                        }
                    }
                    if(PlayerStock.Grown(b.f)) silicon=titanium=false;
                    // A young home batches ores without a Shortage. Only bypass the
                    // reserve refusal itself, never the cooldown of a failed trip.
                    long until;
                    bool titaniumOnly=reserve && GameMain.gameTick<mineGuard &&
                        b.cooldown.TryGetValue("MineFleet",out until) && until==mineGuard &&
                        !b.installed.Contains("MineFleet") && !b.HeldRow("MineFleet") &&
                        (titanium || !PlayerStock.Grown(b.f) && Renewal(1004));
                    if((titaniumOnly || Ready("MineFleet")) && MineFunded(2,0))
                    {
                        var jobs=new List<ImportOrder>();
                        if(homeIronDue || fading.Count>0)
                        {
                            foreach(int ore in new[]{1003,1004,1001,1002})
                                if((!titaniumOnly || ore==1004) && Renewal(ore) && Outpost(jobs,ore)) return Send(jobs);
                        }
                        foreach(int ore in new[]{1003,1004})
                        foreach(var c in b.parent.owner.SitesFor(ore))
                        {
                            var world=GameMain.data.galaxy.PlanetById(c.Planet);
                            if(!(ore==1003 ? silicon && !titaniumOnly : titanium) || b.parent.owner.OtherRate(b.f.planet,ore)>=TargetRate(ore)) continue;
                            if(fading.Contains(c) || visited.Contains(c) || b.parent.owner.BranchNumber(c)>0 || !ImportOrder.Valid(world,c,ore) ||
                                jobs.Count!=0 && jobs[0].World!=world || !MineFunded(Math.Max(2,jobs.Count+1),0)) continue;
                            jobs.Add(new ImportOrder(world,c,ore));
                        }
                        // Until Green one iron mine will do. The flights
                        // are worth more on the way to it.
                        if(!titaniumOnly && b.installed.Contains("ImportFe") && (five || Living(1001)==0) &&
                            Undersupplied(1001)) Outpost(jobs,1001);
                        if(!titaniumOnly && copper && (five || b.Parched(1104)) && Undersupplied(1002)) Outpost(jobs,1002);
                        if(jobs.Count==0 && expand)
                        {
                            foreach(int ore in new[]{1003,1004})
                                if((ore==1003 ? silicon && !titaniumOnly : titanium) && SourceRate(ore)<TargetRate(ore))
                                    Outpost(jobs,ore);
                        }
                        if(titaniumOnly && jobs.Count!=0) Note("titanium priority row=MineFleet sharedUntil="+mineGuard);
                        if(jobs.Count!=0) return Send(jobs);
                    }
                    if((five || b.Parched(1104)) && CopperDue() && RowReady("ImportCu")) return Row("ImportCu");
                    if(expand && (silicon || titanium) && RowReady("Import3")) return Row("Import3");
                    if(launch && third && (silicon || titanium) && RowReady("Import4")) return Row("Import4");
                    if((five || b.Parched(1101)) && IronDue() && RowReady("ImportFe")) return Row("ImportFe");
                    // Ten ships more are four trips. The rockets come first.
                    return (b.installed.Contains("Rocket") || !five && (silicon || titanium) || HomePower) && MoreShips();
                }
                private bool HomePower
                {
                    get { return b.hub!=null && SurfacePower.Spare(b.f,b.hub.pcId)>=2500000; }
                }
                // Price the two vehicles together. Both draw from the same alloy,
                // processor and container piles. Only the ordinary builder makes parts.
                private bool ExpeditionBill(int ships,int towers,bool required)
                {
                    return ExpeditionBill(ships,towers,required,false);
                }
                private bool ExpeditionBill(int ships,int towers,bool required,bool launch)
                {
                    if(active==null || active.Item==1120 && !launch) return Funded(ships,towers);
                    if(active.Item==1120 && !Funded(ships,towers)) return false;
                    if(required && active.Item==1004) expeditionOre=0;
                    var bill=new Dictionary<int,int>{{5002,ships},{Stellar,towers}};
                    int alloy=0,bars=0;
                    bool containers=false;
                    foreach(int id in new[]{5002,Stellar,1406,Planetary,1206,1107,1106})
                    {
                        int n;
                        if(!bill.TryGetValue(id,out n)) continue;
                        int keep=launch ? LaunchKeep(id) : 0;
                        if(keep>0 && n>0 && InStock(id)<n+keep) return BillShort(required,id,n+keep);
                        bill.Remove(id);
                        n-=(int)Math.Min(n,InStock(id));
                        if(n<=0) continue;
                        if(id==1107) alloy=n;
                        if(id==1106) bars=n;
                        var proto=LDB.items.Select(id);
                        var r=proto==null ? null : proto.maincraft;
                        int slot=r==null ? -1 : Array.IndexOf(r.Results,id);
                        if(id==1206) containers=true;
                        if(slot<0 || r.ResultCounts[slot]<=0 || !GameMain.history.RecipeUnlocked(r.ID) ||
                            id==1206 && (r.ID!=99 || !LayoutPlanner.HasMaterialStreams(r) ||
                            !(r.Handcraft && r.Results.Length==1) && !LDB.items.dataArray.Any(m=>m!=null &&
                                m.prefabDesc!=null && m.prefabDesc.isAssembler && GameMain.history.ItemUnlocked(m.ID) &&
                                LayoutPlanner.Supports(m,r))))
                        {
                            if(required) active.Reason=LayoutPlanner.ItemName(id)+" 제작 대기";
                            return false;
                        }
                        int runs=1+(n-1)/r.ResultCounts[slot];
                        for(int j=0;j<r.Items.Length;j++)
                        {
                            int held;
                            bill.TryGetValue(r.Items[j],out held);
                            bill[r.Items[j]]=held+runs*r.ItemCounts[j];
                        }
                    }
                    // Reserve the other inputs together before committing the courier.
                    int ore;
                    bill.TryGetValue(1004,out ore);
                    bill.Remove(1004);
                    if(launch)
                    {
                        foreach(var p in bill)
                        {
                            int keep=LaunchKeep(p.Key);
                            if(keep>0 && InStock(p.Key)<p.Value+keep) return BillShort(required,p.Key,p.Value+keep);
                        }
                    }
                    var shortPart=bill.FirstOrDefault(p=>InStock(p.Key)<p.Value);
                    if(containers && shortPart.Key!=0)
                    {
                        var plan=new FabricationPlan(id=>(int)Math.Min(int.MaxValue,InStock(id)),
                            id=>AutoBuilder.FabricationRecipes(GameMain.history,id,false).ToArray(),id=>id==1004);
                        var missing=plan.Build(bill).FirstOrDefault(w=>w.Recipe==null);
                        shortPart=missing==null ? default(KeyValuePair<int,int>) :
                            new KeyValuePair<int,int>(missing.Item,missing.Units+(int)InStock(missing.Item));
                    }
                    if(shortPart.Key!=0) return BillShort(required,shortPart.Key,shortPart.Value);
                    if(required && containers && GameMain.gameTick>=active.Report)
                        Note("expedition bill recipe=99 ships="+ships+" towers="+towers+" ore="+ore);
                    if(ore==0) return true;
                    if(required && active.Item==1004)
                    {
                        int missing=ore-(int)Math.Min(ore,InStock(1004));
                        if(missing>0 && !active.Supplied)
                        {
                            risk=true;
                            quoteShips=ships; quoteTowers=towers;
                            expeditionOre=Math.Min(800,Math.Max(400,missing));
                            if(fetchAfter==0) fetchAfter=GameMain.gameTick;
                            recoveryDue=fetchDue=true;
                            active.Reason="화물선·기지용 티타늄 광석 운송 대기";
                            if(GameMain.gameTick>=active.Report)
                                Note("lifeline bill ships="+ships+" towers="+towers+" alloy="+alloy+" bars="+bars+
                                    " ore="+missing+" pickup="+expeditionOre);
                            return false;
                        }
                    }
                    return InStock(1004)>=ore || BillShort(required,1004,ore);
                }
                private bool BillShort(bool required,int item,int units)
                {
                    if(required)
                    {
                        active.Reason="원정 자재 · "+LayoutPlanner.ItemName(item)+" 부족";
                        b.kitNeeds["MineFleet"]=new Dictionary<int,int>{{item,units}};
                    }
                    return false;
                }
                internal bool MakingMetal(int item)
                {
                    return (item==1106 || item==1107 || item==1406 || item==1206) &&
                        (Independent && (b.name=="MineFleet" || b.name=="ImportShips") ||
                        moving!=null && (b.name=="Landing" && (YoungLanding || moving.Item!=1120 && PlayerStock.Grown(b.f)) ||
                        b.name=="ImportShips" && YoungLanding));
                }
                internal int Kept(int item,int held)
                {
                    // Escort inventory is sampled before the controller is closed.
                    if(item==1004 && held>=80 && courier!=null && PlayerStock.Grown(b.f)) return Math.Min(held,800);
                    int due;
                    if(held>0 && b.name!="Landing" && !(b.name=="ImportShips" && moving!=null) &&
                        landingKeep.TryGetValue(item,out due) && YoungLanding)
                        return Math.Min(held,due);
                    if(held<=0 || GameMain.gameTick>=keepUntil || active==shortages[0] ||
                        moving==shortages[0] || quotingLanding==shortages[0]) return 0;
                    if(item==1004) return Math.Min(held,800);
                    if(item==1106) return Math.Min(held,400);
                    if(item==1107) return Math.Min(held,80);
                    if(item==1406) return Math.Min(held,4);
                    if(item==5002) return Math.Min(held,2);
                    return item==Stellar || item==Planetary ? 1 : 0;
                }
                private bool MineFunded(int ships,int towers)
                {
                    return ExpeditionBill(active!=null || HomePower ? (Ships(OrePort(active))>0 ? 0 : 1) : ships,towers,true);
                }
                private bool Send(List<ImportOrder> jobs)
                {
                    // The receivers also send ships. Do not wait for 400
                    // alloy when one paid lot can serve two opening mines.
                    int towers=jobs.Count(j=>j.New && j.Site.Station==0);
                    if((YoungLanding || !jobs.Any(j=>j.Ore==1004)) && GuardTower("MineFleet",0,towers)) return false;
                    // Shortage orders use the existing receiver. Other orders retain the 150 MW rule.
                    bool fetch=active!=null || HomePower;
                    var port=OrePort(active);
                    int homeLot=0;
                    if(fetch)
                    {
                        if(port.workShipDatas==null || !ExpeditionBill(0,towers,false)) return false;
                        homeLot=Math.Max(0,Math.Min(Independent ? 2 : 10,port.workShipDatas.Length)-Ships(port));
                        while(homeLot>0 && !ExpeditionBill(homeLot,towers,false)) homeLot--;
                        if(Ships(port)+homeLot==0) return false;
                        Note("home pickup gid="+port.gid+" fleet="+Ships(port)+" buy="+homeLot+" planet="+jobs[0].World.id);
                    }
                    int fleet=fetch ? 0 : jobs.Count*10;
                    while(!fetch && fleet>=2 && !Funded(fleet,towers)) fleet--;
                    if(!fetch && fleet<Math.Max(2,jobs.Count)) return false;
                    for(int i=0;i<jobs.Count;i++)
                        jobs[i].Ships=fleet/jobs.Count+(i<fleet%jobs.Count ? 1 : 0);
                    string priorName=b.name;
                    long priorStart=b.start;
                    int priorFailures=b.failures;
                    b.name="MineFleet";
                    b.start=GameMain.gameTick;
                    b.attempts.TryGetValue(b.name,out b.failures);
                    PackFuel(jobs);
                    trip=new RemoteProject(b,jobs,port){HomeTarget=homeLot>0 ? Ships(port)+homeLot : 0};
                    var bill=trip.ManifestBill();
                    bool fits=trip.FitFuel(bill,int.MaxValue);
                    if(MakeRoom(trip))
                    {
                        trip.Dispose(); trip=null;
                        b.name=priorName; b.start=priorStart; b.failures=priorFailures;
                        return false;
                    }
                    if(!fits) throw new ProductionSiteUnavailable("fuel load deferred");
                    if(fetch) CompanionNews.Tell("ships.fetch",jobs[0].Ore,0,jobs[0].World.id);
                    Note("kit "+string.Join(",",bill.Select(x=>x.Key+"x"+x.Value)));
                    StartManifest(bill);
                    return true;
                }
                internal bool Advance()
                {
                    if(active!=null && (!Inlet(active.Item) || GameMain.gameTick-b.start>108000))
                        throw new ProductionSiteUnavailable("ore receiver changed or timed out");
                    if(trip.HomeTarget>0)
                    {
                        var port=OrePort(active);
                        if(!b.parent.owner.Owns(b.f.planet,port))
                            throw new ProductionSiteUnavailable("home berth changed");
                        if(!b.Near(port)) return true;
                        StationSupply.SupplyCompanionShips(b.actor,port,trip.HomeTarget);
                        b.RememberSettings(port);
                        FactoryStock.Changed(b.f);
                        if(Ships(port)<trip.HomeTarget) throw new ProductionSiteUnavailable("home fleet incomplete");
                        Note("home staffed gid="+port.gid+" fleet="+Ships(port));
                        trip.HomeTarget=0;
                    }
                    long left=trip.Left;
                    trip.Tick();
                    if(active!=null) Departure(trip,left,trip.Orders[0].World.id);
                    b.phase="flight";
                    if(trip.Complete) b.End("returned");
                    return true;
                }
                internal void DeferManifest(long retry)
                {
                    if(active!=null)
                    {
                        active.Retry=retry;
                        active.Reason="원정 화물 가방 공간 부족";
                        active=null;
                    }
                    ReleaseRefill(retry);
                }
                private void ReleaseRefill(long retry)
                {
                    if(trip==null || trip.Left!=0) return;
                    foreach(var order in trip.Orders)
                        if(order.Refill && order.Site!=null && order.Site.Fuel!=null && b.jobStamp>0 && order.Site.Fuel.Sent==b.jobStamp)
                        {
                            order.Site.Fuel.Sent=0;
                            Log("refill deferred stamp="+b.jobStamp+" next="+retry);
                        }
                }
                internal void Release()
                {
                    ReleaseRecovery();
                    if(b.parent.PendingRecord==null) ReleaseRefill(GameMain.gameTick+36000);
                    if(active!=null) FinishShortage();
                    if(b.name=="GasFleet")
                    {
                        gasWork+=GameMain.gameTick-b.start;
                        Note("gas workTicks="+gasWork+" installed="+gas.Receipts.Count);
                    }
                    if(charge!=null) { charge.Dispose(); charge=null; }
                    if(carrier!=null)
                    {
                        if(carrier.Left>0)
                        {
                            long ticks=GameMain.gameTick-carrier.Left;
                            gasAbsent+=ticks;
                            if(carrier.InstalledCollectors>0)
                            {
                                gasTrips++;
                                gas.Lost=Math.Max(0,gas.Lost-carrier.InstalledCollectors);
                            }
                            committed=0;
                            lowSamples=0;
                            Note("gas back ticks="+ticks+" total="+gasAbsent);
                        }
                        carrier.Dispose(); carrier=null;
                    }
                    if(trip==null) return;
                    var home=trip.Left==0 && b.parent.PendingRecord==null ? trip.Orders.FirstOrDefault() : null;
                    if(home!=null && home.Site!=null && !home.New && !home.Refill &&
                        (home.Repair>0 || home.FuelOnly || home.Site.WindReturn))
                    {
                        long until=GameMain.gameTick+36000;
                        repairPause[home.Site.Gid]=until;
                        if(home.Repair>0 && PlayerStock.Grown(b.f)) repairRetry=until;
                        Note("repair waits ore="+home.Ore+" retry="+until+" gid="+home.Site.Gid);
                    }
                    if(trip.Left>0)
                    {
                        long ticks=GameMain.gameTick-trip.Left;
                        absent+=ticks;
                        var mended=trip.Orders.FirstOrDefault(o=>o.Site!=null && !o.Refill && (o.Repair>0 || o.FuelOnly));
                        if(mended!=null)
                        {
                            Queue<long> times;
                            if(!repairTimes.TryGetValue(mended.Site.Gid,out times)) repairTimes[mended.Site.Gid]=times=new Queue<long>();
                            times.Enqueue(GameMain.gameTick);
                        }
                        foreach(var order in trip.Orders)
                        {
                            if(order.Site.WindReturn && !order.Refill)
                            {
                                repair=new ImportOrder(order.World,order.Site,order.Ore){Repair=order.Repair,Anchor=order.Anchor};
                                continue;
                            }
                            if(order.Repair>0 && order.Done && !order.Refill) order.Site.RepairSent=false;
                            if(order.Repair>0 || order.Refill) continue;
                            if(!order.Done)
                            {
                                if(order.New && !Refused(order.World)) Refuse(order.World.id);
                                continue;
                            }
                            if(!Refused(order.World)) refusals.Remove(order.World.id);
                            if(order.Site.Station==0 || !b.parent.owner.SitesFor(order.Key).Contains(order.Site)) continue;
                            visited.Add(order.Site);
                            if(!order.New) continue;
                            if(order.Ore==1001 && homeIronDue && !homeIronCovered)
                            {
                                homeIronCovered=true;
                                Note("renew homeFe served gid="+order.Site.Gid);
                            }
                            else if(fading.Count>0)
                            {
                                var priorSite=b.parent.owner.SitesFor(order.Key).FirstOrDefault(c=>
                                    c!=order.Site && fading.Contains(c) && !replaced.Contains(c));
                                if(priorSite!=null)
                                {
                                    replaced.Add(priorSite);
                                    Note("renew served ore="+order.Ore+" from="+priorSite.Gid+" to="+order.Site.Gid);
                                }
                            }
                            int n;
                            prospects.TryGetValue(order.Ore,out n);
                            prospects[order.Ore]=n+1;
                        }
                        Note("back planet="+trip.Orders[0].World.id+" ticks="+ticks+" total="+absent);
                    }
                    trip.Dispose(); trip=null;
                }
            }
            internal static void Configure(StationComponent station,StationComponent hub)
            {
                station.deliveryShips=hub.deliveryShips;
                station.tripRangeShips=hub.tripRangeShips;
                station.warperNecessary=hub.warperNecessary;
                station.warpEnableDist=hub.warpEnableDist;
            }
        }
    }
}

