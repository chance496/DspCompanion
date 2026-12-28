using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using GridNode = PowerNetworkStructures.Node;

namespace DspLayoutPlanner
{
    // Read-only quotes. The only mutation is Commit after walking to the
    // selected site and checking the same generations, grid and clearances.
    internal sealed class SiteRecovery
    {
        private readonly PlanetFactory f;
        private readonly PowerNetwork grid;
        private readonly Func<int,bool> retired;
        private readonly Dictionary<int,long> serial=new Dictionary<int,long>();
        internal readonly HashSet<int> Possible=new HashSet<int>();
        internal int Main { get { return grid.id; } }

        internal SiteRecovery(PlanetFactory factory,int main,Dictionary<int,long> old,Func<int,bool> legacy)
        {
            f=factory; retired=legacy; grid=f.powerSystem.netPool[main];
            if(!LegacyCleanup.CanRemove(f)) return;
            foreach(var n in grid.nodes)
            {
                int id=f.powerSystem.nodePool[n.id].entityId;
                var e=f.entityPool[id];
                if(e.powerNodeId!=n.id || e.protoId!=2201 && e.protoId!=2203 || n.consumers==null ||
                    n.consumers.Count>0 && !Covered(n,null)) continue;
                Include(id);
            }
            foreach(var pair in old)
                if(FactoryStock.Generation(f,pair.Key)==pair.Value && retired(pair.Key)) Include(pair.Key);
        }

        // A dry lane is one indivisible, ordered refund. Its native links,
        // empty buffers and ownership receipts must still match at commit.
        private sealed class DryLane
        {
            internal int[] Ids;
            internal Func<bool> Valid;
            internal Action Done;
        }
        private readonly List<DryLane> lanes=new List<DryLane>();

        internal void OfferLane(int[] ids,Func<bool> valid,Action done)
        {
            if(ids.Length==0 || ids.Length>10 || !LegacyCleanup.CanRemove(f) || ids.Any(id=>Possible.Contains(id) ||
                FactoryStock.Generation(f,id)<=0 || FactoryStock.MeteredPart(f,id) || AutoBuilder.MotorReserved(f,id))) return;
            foreach(int id in ids) Include(id);
            lanes.Add(new DryLane {Ids=ids,Valid=valid,Done=done});
        }

        private void Include(int id)
        {
            long g=FactoryStock.Generation(f,id);
            if(g<=0 || FactoryStock.MeteredPart(f,id) || AutoBuilder.MotorReserved(f,id)) return;
            Possible.Add(id); serial[id]=g;
        }

        private bool Covered(GridNode n,HashSet<int> lost)
        {
            foreach(int cid in n.consumers)
            {
                var c=f.powerSystem.consumerPool[cid];
                if(c.id!=cid || c.networkId!=Main || !n.conns.Any(a=>a!=null && a!=n && (lost==null || !lost.Contains(a.id)) &&
                    a.consumers!=null && a.consumers.Contains(cid) &&
                    (new Vector3(a.x,a.y,a.z)-c.plugPos).sqrMagnitude<a.coverRadius2)) return false;
            }
            return true;
        }

        private bool Connected(HashSet<int> lost)
        {
            var first=grid.nodes.FirstOrDefault(n=>!lost.Contains(n.id));
            if(first==null) return false;
            var seen=new HashSet<int>{first.id};
            var q=new Queue<GridNode>(); q.Enqueue(first);
            while(q.Count>0)
                foreach(var n in q.Dequeue().conns)
                    if(n!=null && !lost.Contains(n.id) && seen.Add(n.id)) q.Enqueue(n);
            return seen.Count+lost.Count==grid.nodes.Count && grid.nodes.Where(n=>lost.Contains(n.id)).All(n=>Covered(n,lost));
        }

        // Preflight the entire removal order on the current graph. When a
        // leaf is also going away it must be removed before its only relay.
        private int[] Peel(IEnumerable<int> candidates)
        {
            var rest=candidates.OrderBy(id=>id).ToList();
            var order=new List<int>();
            foreach(var lane in lanes)
            {
                if(!lane.Ids.Any(rest.Contains)) continue;
                if(!lane.Ids.All(rest.Contains)) return null;
                order.AddRange(lane.Ids);
                foreach(int id in lane.Ids) rest.Remove(id);
            }
            order.AddRange(rest.Where(id=>f.entityPool[id].powerNodeId==0));
            rest.RemoveAll(id=>f.entityPool[id].powerNodeId==0);
            var lost=new HashSet<int>();
            while(rest.Count>0)
            {
                int next=0;
                foreach(int id in rest)
                {
                    int node=f.entityPool[id].powerNodeId;
                    if(!lost.Add(node)) return null;
                    if(Connected(lost) && WindRetirement.CoveredWithout(f.powerSystem,grid,node,lost))
                    { next=id; break; }
                    lost.Remove(node);
                }
                if(next==0) return null;
                order.Add(next); rest.Remove(next);
            }
            return order.ToArray();
        }

        internal bool Facility(PrefabDesc d,Vector3 pos,Quaternion rot)
        {
            var box=d.buildCollider;
            int mask=(d.oilMiner ? 0 : 1<<(int)Layer.Vein) | (1<<(int)Layer.BuildPreview) | SurfaceGround.Plants;
            return !ConstructionClearance.CheckBox(pos+rot*box.pos,box.ext,rot*box.q,mask,QueryTriggerInteraction.Collide) &&
                SurfaceGround.SupportsFacility(f.planet,d,pos,rot) &&
                Fits(new[]{new BuildPreview {desc=d,lpos=pos,lpos2=pos,lrot=rot,lrot2=rot,parameters=new int[0]}});
        }

        internal bool Fits(BuildPreview[] layout)
        {
            return SurfaceSupply.KeepsMiners(f,layout) && MuzzleClearance.Layout(f,layout,Possible) && LandingGround.FitsAfterRecovery(f,layout,Possible,false);
        }

        // Narrow the read-only view down to actual conflicts. Keep every
        // structure whose return to the scene does not invalidate this quote.
        internal BuildPreview[] Quote(BuildPreview[] layout,Vector3 stand,float reach,out int[] remove)
        {
            BuildPreview[] result=null;
            int[] ids=null;
            foreach(int step in QuoteSteps(layout,stand,reach,(plan,order)=>{ result=plan; ids=order; })) { }
            remove=ids;
            return result;
        }

        internal IEnumerable<int> QuoteSteps(BuildPreview[] layout,Vector3 stand,float reach,Action<BuildPreview[],int[]> ready)
        {
            if(!Fits(layout)) yield break;
            yield return 1;
            var ids=new HashSet<int>();
            int scanned=0;
            foreach(int i in Possible)
            {
                if(++scanned%64==0) yield return 1;
                if(i>0 && i<f.entityPool.Length && (f.entityPool[i].pos-stand).sqrMagnitude<=reach*reach &&
                    layout.Any(p=>(p.lpos-f.entityPool[i].pos).sqrMagnitude<144)) ids.Add(i);
            }
            yield return 1;
            if(ids.Count==0 || !MuzzleClearance.Layout(f,layout,ids) ||
                !LandingGround.FitsAfterRecovery(f,layout,ids,false)) yield break;
            foreach(int id in ids.OrderBy(i=>i).ToArray())
            {
                yield return 1;
                ids.Remove(id);
                if(!MuzzleClearance.Layout(f,layout,ids) || (ids.Count==0 ? !LandingGround.Fits(f,layout) :
                    !LandingGround.FitsAfterRecovery(f,layout,ids,false))) ids.Add(id);
            }
            foreach(var lane in lanes)
                if(lane.Ids.Any(ids.Contains))
                {
                    if(lane.Ids.Any(i=>(f.entityPool[i].pos-stand).sqrMagnitude>reach*reach)) yield break;
                    ids.UnionWith(lane.Ids);
                }
            if(ids.Count==0 || ids.Count>10) yield break;
            yield return 1;
            var lost=new HashSet<int>(ids.Select(i=>f.entityPool[i].powerNodeId).Where(i=>i>0));
            var order=Peel(ids);
            if(order==null) yield break;
            yield return 1;
            var poles=new List<BuildPreview>();
            var nodes=grid.nodes.Where(n=>!lost.Contains(n.id) && (new Vector3(n.x,n.y,n.z)-stand).magnitude<reach+40).ToList();
            var d=LDB.items.Select(2201).prefabDesc;
            bool pad=layout.Any(p=>p.desc.isEjector);
            float cover=d.powerCoverRadius-(pad ? .005f : .25f);
            foreach(var load in layout.Where(p=>p.desc.isPowerConsumer))
            {
                yield return 1;
                var at=LabStack.PowerPosition(f,load);
                if(nodes.Any(n=>(new Vector3(n.x,n.y,n.z)-at).sqrMagnitude<n.coverRadius2) ||
                    poles.Any(p=>(p.lpos-at).magnitude<cover)) continue;
                bool placed=false;
                var sites=PlanetPowerSites.Near(f.planet,at,Mathf.CeilToInt(d.powerCoverRadius));
                if(pad) sites=sites.Concat(PlanetPowerSites.Covering(f.planet,at,cover,stand,reach)).Distinct();
                foreach(var pos in sites.OrderBy(x=>(x-at).sqrMagnitude))
                {
                    if((pos-at).magnitude>=cover || (pos-stand).magnitude>reach ||
                        !nodes.Any(n=>(new Vector3(n.x,n.y,n.z)-pos).magnitude<d.powerConnectDistance-.3f) &&
                        !poles.Any(p=>(p.lpos-pos).magnitude<d.powerConnectDistance-.3f)) continue;
                    yield return 1;
                    var pole=NaturalPower.Part(2201,pos);
                    if(pad && layout.Any(g=>g.desc.isEjector && !MuzzleClearance.Apart(f,g.lpos,d,pos,pole.lrot))) continue;
                    if(!Facility(d,pos,pole.lrot) ||
                        !LandingGround.FitsAfterRecovery(f,layout.Concat(poles).Concat(new[]{pole}).ToArray(),ids,false)) continue;
                    poles.Add(pole); placed=true; break;
                }
                if(!placed) yield break;
            }
            yield return 1;
            ready(poles.Concat(layout).ToArray(),order);
        }

        internal bool CurrentPad(int main,BuildPreview[] plan,int[] ids)
        {
            return f!=null && f.powerSystem!=null && f.powerSystem.netPool!=null && f.powerSystem.nodePool!=null &&
                f.powerSystem.consumerPool!=null && main>0 && main<f.powerSystem.netPool.Length &&
                f.powerSystem.netPool[main]==grid && Main==main && grid.nodes!=null &&
                (plan==null || ids!=null && ids.All(i=>serial.ContainsKey(i) && FactoryStock.Generation(f,i)==serial[i]) &&
                LandingGround.FitsAfterRecovery(f,plan,new HashSet<int>(ids),false));
        }

        internal bool Powered(int[] ids,SurfacePower power,long work)
        {
            return RowPowered(ids,power,work,100000L,false);
        }
        internal bool RowPowered(int[] ids,SurfacePower power,long work,long buffer,bool generator)
        {
            bool unstable;
            return CheckRowPower(ids,power,work,buffer,generator,out unstable);
        }
        internal bool CheckRowPower(int[] ids,SurfacePower power,long work,long buffer,bool generator,out bool unstable)
        {
            return RemovalPower(ids,power,work,buffer,generator,false,true,out unstable);
        }
        internal bool RemovalPower(int[] ids,SurfacePower power,long work,long buffer,bool generator,bool fuel,bool report,out bool unstable)
        {
            unstable=false;
            int main=power.BlockGrid();
            bool changed=main<=0 || main!=Main || f.powerSystem.netPool[main]!=grid;
            bool wind=ids.Any(i=>i>0 && i<f.entityCursor && f.entityPool[i].protoId==2203);
            // A future reactor cannot repay a turbine taken out now.
            if(!changed && (generator || fuel) && !wind) return true;
            if(generator && wind)
            {
                unstable=changed || SurfacePower.Firm(f,grid)-ids.Sum(i=>SurfacePower.FirmCapacity(f,f.entityPool[i].powerGenId))<grid.energyRequired;
                return !unstable;
            }
            bool retry=changed || grid.consumerRatio<.9999;
            if(retry && (main<=0 || !PlayerStock.Grown(f))) return false;
            long loss=ids.Sum(i=>SurfacePower.FirmCapacity(f,f.entityPool[i].powerGenId));
            long reserve=work+loss+(wind ? Math.Max(100000L,buffer) : buffer);
            if(power.BlockReserve(main)<reserve) return false;
            if(retry)
            {
                unstable=true;
                if(report) UnityEngine.Debug.Log("DSP Layout Planner site search: wind clearing unstable grid="+main+
                    " changed="+changed+" ratio="+grid.consumerRatio+" marginMW="+power.BlockReserve(main)*.00006+
                    " needMW="+reserve*.00006);
                return false;
            }
            long peak,low;
            if(!SurfacePower.StableWindow(grid,GameMain.gameTick,out peak,out low))
            {
                if(wind) { unstable=true; return false; }
                peak=grid.energyRequired; low=grid.energyCapacity;
            }
            unstable=Math.Min(SurfacePower.Firm(f,grid),low)<peak+reserve+(wind ? peak/10 : 0);
            if(report && wind && !unstable) UnityEngine.Debug.Log("DSP Layout Planner site search: wind recovery grid="+main+
                " lossMW="+loss*.00006+" peakMW="+peak*.00006+" floorMW="+low*.00006+" reserveMW="+reserve*.00006);
            return !unstable;
        }

        internal bool Commit(Player actor,int[] ids,BuildPreview[] layout,Action<string> log)
        {
            var ps=f.powerSystem;
            if(ids.Any(i=>LegacyCleanup.PendingNear(f,i,true))) { log("defer prebuild"); return false; }
            if(actor.factory!=f || grid.id<=0 || ps.netPool[grid.id]!=grid)
            { log("defer grid id="+grid.id+" home="+(actor.factory==f)); return false; }
            var removing=new HashSet<int>(ids);
            if(!MuzzleClearance.Layout(f,layout,removing) || !LandingGround.FitsAfterRecovery(f,layout,removing,true))
            { log("defer clearance"); return false; }
            if(ids.Any(id=>FactoryStock.Generation(f,id)!=serial[id] || AutoBuilder.MotorReserved(f,id)))
            { log("defer ownership"); return false; }
            ids=Peel(ids);
            if(ids==null) { log("defer grid split"); return false; }
            var spent=lanes.Where(l=>ids.Contains(l.Ids[0])).ToList();
            if(spent.Any(l=>!l.Valid())) { log("defer changed lane"); return false; }
            log("order="+string.Join(",",ids));
            var bag=actor.package;
            var preview=new StorageComponent(bag.size){bans=bag.bans};
            try
            {
                Array.Copy(bag.grids,preview.grids,bag.size);
                foreach(int id in ids)
                {
                    int left;
                    var e=f.entityPool[id];
                    if(FactoryStock.Generation(f,id)!=serial[id] || (actor.position-e.pos).magnitude>actor.mecha.buildArea-1 ||
                        ReactorFuel.Room(preview,LDB.items.Select(e.protoId))<1 ||
                        preview.AddItemStacked(e.protoId,1,0,out left)!=1)
                    { log("defer serial, range or bag item="+e.protoId); return false; }
                    if(e.powerNodeId>0)
                    {
                        if(ps.nodePool[e.powerNodeId].networkId!=Main) { log("defer moved node="+e.powerNodeId); return false; }
                    }
                    else if(!spent.Any(l=>l.Ids.Contains(id)) && !retired(id)) { log("defer live entity="+id); return false; }
                }
            }
            finally { preview.Free(); }
            // Track the exact set of consumers affected by this order.
            var lost=new HashSet<int>();
            var affected=new HashSet<int>();
            foreach(int id in ids)
            {
                int node=f.entityPool[id].powerNodeId;
                if(node==0) continue;
                lost.Add(node);
                affected.UnionWith(grid.nodes.First(n=>n.id==node).consumers);
            }
            int main=Main,before=grid.nodes.Count;
            foreach(int id in ids)
            {
                var e=f.entityPool[id];
                if(e.powerNodeId>0 && !WindRetirement.CoveredAfterRemoval(ps,grid,e.powerNodeId))
                { log("defer native cover node="+e.powerNodeId); return false; }
                if(!LegacyCleanup.Refund(actor,id,serial[id],log))
                { log("defer refund entity="+id); return false; }
                if(RemoteIndustry.Current!=null) RemoteIndustry.Current.Wind.Forget(f,id);
            }
            foreach(var lane in spent) lane.Done();
            bool intact=main==Main && ps.netPool[main]==grid && grid.nodes.Count==before-lost.Count &&
                Connected(new HashSet<int>());
            bool served=affected.All(cid=>ps.consumerPool[cid].networkId==main &&
                grid.nodes.Any(n=>n.consumers.Contains(cid) && (new Vector3(n.x,n.y,n.z)-ps.consumerPool[cid].plugPos).sqrMagnitude<n.coverRadius2));
            log("checked grid="+main+" connected="+intact+" covered="+served+" consumers="+affected.Count);
            return intact && served;
        }
    }

    internal sealed class WindRetirement
    {
        private const int Turbine=2203;
        private sealed class Site
        {
            internal readonly Dictionary<int,EntityData> Paid=new Dictionary<int,EntityData>();
            internal int Proposed,Relay,Cursor;
            internal readonly Dictionary<int,Transition> Transitions=new Dictionary<int,Transition>();
            internal readonly HashSet<int> Bridged=new HashSet<int>();
            internal long Earliest,Next;
        }
        private readonly System.Runtime.CompilerServices.ConditionalWeakTable<PlanetFactory,Site> sites =
            new System.Runtime.CompilerServices.ConditionalWeakTable<PlanetFactory,Site>();

        private sealed class Transition
        {
            internal int Opening, Charged;
            internal readonly HashSet<int> Dense=new HashSet<int>();
        }

        internal static int BridgeRoom(int commissioned,int pending,int held)
        {
            if (commissioned<0 || pending<0 || held<0) return 0;
            return (int)Math.Max(0L,12L-commissioned-pending-held);
        }

        // A transition follows the native grid. A retry, a new socket or an
        // unrelated entity does not renew it. A new dense block must actually
        // carry the full local reserve before a later transition can start.
        internal static int Allowance(PlanetFactory f,int grid,AutoBuilder except=null)
        {
            var owner=RemoteIndustry.Current;
            if (owner==null || !AutomationActor.IsCompanion || f==null || grid<=0 ||
                AutomationActor.Current.factory!=f || f.powerSystem==null ||
                grid>=f.powerSystem.netCursor || f.powerSystem.netPool==null ||
                grid>=f.powerSystem.netPool.Length) return int.MaxValue;
            var net=f.powerSystem.netPool[grid];
            if (net==null || net.id!=grid || net.generators==null || net.consumers==null ||
                net.consumers.Count==0) return int.MaxValue;
            var ps=f.powerSystem;
            var site=owner.Wind.sites.GetOrCreateValue(f);
            int wind=0;
            var dense=new HashSet<int>();
            bool ownPlant=false;
            foreach (int id in net.generators)
            {
                if (id<=0 || id>=ps.genCursor) continue;
                var g=ps.genPool[id];
                if (g.id!=id || g.networkId!=grid || g.entityId<=0 || g.entityId>=f.entityCursor) continue;
                if (FactoryStock.Foreign(f,g.entityId)) continue;
                if (g.wind) wind++;
                int type=f.entityPool[g.entityId].protoId;
                if (type!=2204 && type!=2211) continue;
                ownPlant=true;
                if (g.fuelCount>0 || g.fuelEnergy>0) dense.Add(g.entityId);
            }
            if(!ownPlant) return int.MaxValue;
            Transition state;
            bool seen=site.Transitions.TryGetValue(grid,out state);
            if (!seen)
            {
                // A remote start or an unstaffed isolated rack is not a
                // transition. Respect an existing save even before T1704.
                if (dense.Count==0 || owner.Scaling && owner.Workload==null) return int.MaxValue;
                state=new Transition { Opening=wind };
                state.Dense.UnionWith(dense);
                site.Transitions[grid]=state;
            }
            if (dense.Any(id=>!state.Dense.Contains(id)) &&
                SurfacePower.Firm(f,net)>=PhaseADecisions.GridQuote.Required(SurfacePower.Design(f,net)))
            {
                state.Opening=wind;
                state.Charged=0;
                state.Dense.UnionWith(dense);
            }
            // On rebind an ambiguous existing bank is charged conservatively.
            state.Charged=Math.Max(state.Charged,Math.Max(0,wind-state.Opening));
            int pending=owner.Scaling && owner.Campaign.Local(f) ? owner.Campaign.ReservedWind(grid,except) : 0;
            return BridgeRoom(state.Charged,pending,0);
        }

        internal static bool Fits(PlanetFactory f,BuildPreview[] parts,AutoBuilder except=null)
        {
            var owner=RemoteIndustry.Current;
            if (owner==null || !AutomationActor.IsCompanion || parts==null) return true;
            int count=parts.Count(p=>p.item.ID==Turbine);
            if (count==0 || f==null || f.powerSystem==null) return true;
            var ps=f.powerSystem;
            foreach (var part in parts.Where(p=>p.desc.isPowerNode))
            for (int i=1;i<ps.nodeCursor;i++)
            {
                var node=ps.nodePool[i];
                if (node.id!=i || node.entityId<=0 || node.entityId>=f.entityCursor || node.networkId<=0) continue;
                float reach=Math.Max(part.desc.powerConnectDistance,node.connectDistance);
                if ((part.lpos-f.entityPool[node.entityId].pos).sqrMagnitude<=reach*reach &&
                    count>Allowance(f,node.networkId,except)) return false;
            }
            return true;
        }

        internal void Record(PlanetFactory f,SavedWork job)
        {
            if(f==null || job==null || !job.ByCompanion || job.PaidOnly || job.Retiring ||
                job.Planet!=f.planet.id || job.Issued==null || job.Parts==null || job.Owners==null) return;
            for(int i=0;i<job.Parts.Length;i++)
            {
                var p=job.Parts[i];
                if(p.item==null || p.item.ID!=Turbine || !job.Issued[i]) continue;
                int id=job.Owners[i];
                if(id<=0 || id>=f.entityCursor) continue;
                var e=f.entityPool[id];
                if(e.id==id && e.protoId==Turbine && e.powerNodeId>0 && e.powerGenId>0 &&
                    (e.pos-p.lpos).sqrMagnitude<0.01f) sites.GetOrCreateValue(f).Paid[id]=e;
            }
        }

        internal void Forget(PlanetFactory f,int id)
        {
            Site site;
            if(id<=0 || !sites.TryGetValue(f,out site)) return;
            site.Paid.Remove(id);
            site.Bridged.Remove(id);
            if(site.Proposed==id) site.Proposed=0;
            if(site.Relay==id) site.Relay=0;
        }

        internal void SaveWind(PlanetFactory f,BlockRecord root)
        {
            Site s;
            if(!sites.TryGetValue(f,out s)) return;
            var r=root.Add("windSite",s.Proposed,s.Relay,s.Cursor);
            r.T=new[]{s.Earliest,s.Next};
            r.Add("bridged",s.Bridged.ToArray());
            var ids=s.Paid.Keys.Where(i=>Owns(f,i)).OrderBy(i=>i).ToArray();
            for(int i=0;i<ids.Length;i+=64)
            {
                var proof=r.Add("wind",ids.Skip(i).Take(64).ToArray());
                proof.Bytes=FactoryStock.Proof(f,proof.I);
            }
            foreach(var p in s.Transitions)
                r.Add("transition",p.Key,p.Value.Opening,p.Value.Charged).Add("dense",p.Value.Dense.ToArray());
        }
        internal void LoadWind(PlanetFactory f,BlockRecord r)
        {
            if(r==null) return;
            sites.Remove(f);
            var s=sites.GetOrCreateValue(f);
            foreach(var proof in r.All("wind"))
                if(FactoryStock.ValidProof(f,proof))
                    foreach(int id in proof.I) s.Paid[id]=f.entityPool[id];
            s.Bridged.UnionWith(r.Get("bridged").I.Where(s.Paid.ContainsKey));
            s.Proposed=s.Paid.ContainsKey(r.I[0]) ? r.I[0] : 0;
            s.Relay=s.Paid.ContainsKey(r.I[1]) ? r.I[1] : 0;
            s.Cursor=r.I[2]; s.Earliest=r.T[0]; s.Next=r.T[1];
            foreach(var a in r.All("transition"))
            {
                var t=new Transition { Opening=a.I[1],Charged=a.I[2] };
                t.Dense.UnionWith(a.Get("dense").I.Where(i=>FactoryStock.Generation(f,i)>0));
                s.Transitions[a.I[0]]=t;
            }
        }

        internal bool Owns(PlanetFactory f,int id)
        {
            Site site;
            EntityData paid;
            if(id<=0 || id>=f.entityCursor || !sites.TryGetValue(f,out site) || !site.Paid.TryGetValue(id,out paid)) return false;
            var e=f.entityPool[id];
            return e.id==paid.id && e.protoId==Turbine && e.powerNodeId==paid.powerNodeId &&
                e.powerGenId==paid.powerGenId && e.pos.Equals(paid.pos) && e.rot.Equals(paid.rot);
        }

        internal static bool CanBridge(PowerSystem ps,GridNode node,Vector3 point,float connect,float cover)
        {
            if(node==null || node.conns==null || node.consumers==null || connect<=0 || cover<=0) return false;
            foreach(var neighbour in node.conns)
                if(neighbour==null || (new Vector3(neighbour.x,neighbour.y,neighbour.z)-point).sqrMagnitude>=connect*connect) return false;
            foreach(int id in node.consumers)
                if(id<=0 || id>=ps.consumerCursor || ps.consumerPool[id].id!=id ||
                    (ps.consumerPool[id].plugPos-point).sqrMagnitude>=cover*cover) return false;
            return true;
        }

        // Quote the complete pole chain and its generating endpoint before ordering a segment.
        internal static PowerOffer QuoteOutskirt(Player worker, SurfaceOutlet[] stock, int target, PhaseAState phase)
        {
            if (!phase.Local(worker.factory) || target<=0 || !GameMain.history.ItemUnlocked(2201) ||
                !GameMain.history.ItemUnlocked(2203) || worker.factory.planet.windStrength<=0) return null;
            var f=worker.factory;
            var ps=f.powerSystem;
            if (ps==null || ps.netPool==null || target>=ps.netCursor || target>=ps.netPool.Length ||
                ps.netPool[target]==null || ps.netPool[target].nodes==null) return null;
            if (Allowance(f,target)<=0) return null;
            var pole=LDB.items.Select(2201).prefabDesc;
            var wind=LDB.items.Select(2203).prefabDesc;
            var map=SurfaceGround.Map(f.planet,worker.position);
            float reach=worker.mecha.buildArea-2;
            foreach (var node in ps.netPool[target].nodes.Where(n=>n!=null).OrderBy(n=>(new Vector3(n.x,n.y,n.z)-worker.position).sqrMagnitude).Take(24))
            {
                var start=new Vector3(node.x,node.y,node.z);
                for (int turn=0; turn<8; ++turn)
                {
                    var dir=Maths.SphericalRotation(start,45*turn).Forward();
                    var row=new List<BuildPreview>();
                    var at=start;
                    for (int hop=0; hop<4; ++hop)
                    {
                        var next=f.planet.aux.Snap(at+dir*(pole.powerConnectDistance*.8f),true);
                        if ((next-at).magnitude>pole.powerConnectDistance || next.Equals(at)) break;
                        var turbine=NaturalPower.Part(2203,next);
                        var group=row.Concat(new[]{turbine}).ToArray();
                        if ((next-at).magnitude<=Math.Max(wind.powerConnectDistance,pole.powerConnectDistance) &&
                            SurfaceGround.FacilityFits(f.planet,wind,next,turbine.lrot) &&
                            SurfaceSupply.KeepsMiners(f,group) && LandingGround.Fits(f,group) && AutoBuilder.WorksitesReachable(map,group,worker.position,reach) &&
                            phase.CanBuild(group) && SurfacePower.JoinsOnly(f,group,target))
                            return new PowerOffer(PhaseADecisions.Step.Outskirt,group,worker.position,
                                ()=>new AutoBuilder(group,worker.position,"외곽 풍력 송전 연결",stock,1));
                        var part=NaturalPower.Part(2201,next);
                        if (!SurfaceGround.FacilityFits(f.planet,pole,next,part.lrot)) break;
                        row.Add(part);
                        if (!SurfaceSupply.ClearMiner(f,pole,next) || !LandingGround.Fits(f,row.ToArray())) break;
                        at=next;
                    }
                }
            }
            return null;
        }

        internal AutoBuilder PlanBridge(Player worker,SurfaceOutlet[] stock)
        {
            Site site;
            var f=worker.factory;
            if(!sites.TryGetValue(f,out site) || site.Relay==0 || site.Proposed!=0 ||
                !GameMain.history.ItemUnlocked(2201)) return null;
            int id=site.Relay;
            PowerNetwork grid;
            if(site.Bridged.Contains(id) || !Surplus(f,id,GameMain.gameTick,out grid)) return null;
            var source=f.entityPool[id];
            int node=source.powerNodeId;
            if(CoveredAfterRemoval(f.powerSystem,grid,node)) {site.Relay=0; return null;}
            var old=grid.nodes.FirstOrDefault(n=>n.id==node);
            var pole=LDB.items.Select(2201);
            if(old==null || pole==null || worker.package.GetItemCount(2201)+MallStock.CollectableCount(f,2201)<=0)
                return null;
            var d=pole.prefabDesc;
            float reach=worker.mecha.buildArea-2;
            foreach(var pos in PlanetPowerSites.Covering(f.planet,source.pos,7f,worker.position,reach)
                .OrderBy(p=>(p-source.pos).sqrMagnitude))
            {
                var rot=Maths.SphericalRotation(pos,0);
                if(!CanBridge(f.powerSystem,old,pos+rot*d.powerPoint,d.powerConnectDistance,d.powerCoverRadius) ||
                    grid.nodes.Any(n=>(pos-new Vector3(n.x,n.y,n.z)).sqrMagnitude<PowerSimulation.NodeSpacing*PowerSimulation.NodeSpacing) ||
                    !SurfaceGround.SupportsFacility(f.planet,d,pos,rot)) continue;
                var parts=new[]{new BuildPreview {item=pole,desc=d,lpos=pos,lpos2=pos,lrot=rot,lrot2=rot,parameters=new int[0]}};
                if(!SurfaceSupply.KeepsMiners(f,parts) || !ConstructionWorksite.CanBuild(worker.position,parts,reach) || !LandingGround.Fits(f,parts)) continue;
                var order=new AutoBuilder(parts,worker.position,"전력망 개선 · 풍력 철거에 앞서 우회 전력탑 연결",stock,0.1);
                site.Bridged.Add(id);
                site.Relay=0;
                return order;
            }
            return null;
        }

        // No storage, exchange or other loads may depend on this little grid.
        internal static bool EmptyIsland(PlanetFactory f,PowerNetwork grid,Dictionary<int,long> removing)
        {
            var ps=f.powerSystem;
            if(grid==null || grid.nodes==null || grid.nodes.Count==0 || grid.nodes.Count>32 ||
                grid.accumulators==null || grid.accumulators.Count!=0 || grid.exchangers==null || grid.exchangers.Count!=0 ||
                grid.generators==null || grid.consumers==null || grid.consumers.Any(c=>removing==null ||
                    c<=0 || c>=ps.consumerCursor || !removing.ContainsKey(ps.consumerPool[c].entityId))) return false;
            int generators=0;
            foreach(var n in grid.nodes)
            {
                if(n==null || n.id<=0 || n.id>=ps.nodeCursor) return false;
                var node=ps.nodePool[n.id];
                int id=node.entityId;
                if(node.id!=n.id || node.networkId!=grid.id || FactoryStock.Generation(f,id)<=0 ||
                    FactoryStock.MeteredPart(f,id) || LegacyCleanup.Retained(f,id)) return false;
                var e=f.entityPool[id];
                if(e.powerNodeId!=n.id || e.protoId!=2201 && e.protoId!=2203 && e.protoId!=2205) return false;
                if(e.powerGenId<=0) continue;
                var g=ps.genPool[e.powerGenId];
                if(g.id!=e.powerGenId || g.entityId!=id || !grid.generators.Contains(g.id) ||
                    !g.wind && !g.photovoltaic) return false;
                generators++;
            }
            return generators==grid.generators.Count;
        }

        internal bool UnusedNode(PlanetFactory f,int id,Dictionary<int,long> removing)
        {
            var e=f.entityPool[id];
            var ps=f.powerSystem;
            int k=e.powerNodeId;
            if(k<=0 || k>=ps.nodeCursor || ps.nodePool[k].id!=k || ps.nodePool[k].entityId!=id) return false;
            int grid=ps.nodePool[k].networkId;
            if(grid<=0 || grid>=ps.netCursor) return false;
            var net=ps.netPool[grid];
            if(net==null || net.id!=grid || net.nodes==null) return false;
            if(EmptyIsland(f,net,removing) && net.nodes.All(n=>removing.ContainsKey(ps.nodePool[n.id].entityId))) return true;
            if(e.protoId!=2201 && e.protoId!=2203) return false;
            var node=net.nodes.FirstOrDefault(n=>n!=null && n.id==k);
            if(node==null || node.conns==null || node.consumers==null ||
                node.consumers.Any(c=>c<=0 || c>=ps.consumerCursor || !removing.ContainsKey(ps.consumerPool[c].entityId)) ||
                node.conns.Any(n=>n==null || FactoryStock.Generation(f,ps.nodePool[n.id].entityId)<=0)) return false;
            PowerNetwork check;
            return (e.protoId==2201 || Surplus(f,id,GameMain.gameTick,out check,RemoteIndustry.Current.Campaign) && check==net) &&
                (node.consumers.Count>0 ? node.conns.Count==1 : CoveredAfterRemoval(ps,net,k));
        }

        private bool fusionEnabled;
        private bool Surplus(PlanetFactory f,int id,long tick,out PowerNetwork grid,PhaseAState phase=null)
        {
            grid=null;
            if(!Owns(f,id) || LegacyCleanup.PendingNear(f,id)) return false;
            var e=f.entityPool[id];
            var ps=f.powerSystem;
            if(ps==null || ps.nodePool==null || ps.netPool==null || ps.genPool==null ||
                e.powerNodeId>=ps.nodeCursor || e.powerGenId>=ps.genCursor) return false;
            var node=ps.nodePool[e.powerNodeId];
            int network=node.networkId;
            if(node.id!=e.powerNodeId || node.entityId!=id || network<=0 || network>=ps.netCursor) return false;
            grid=ps.netPool[network];
            long peak,low;
            if(grid==null || grid.id!=network || grid.generators==null || grid.consumers==null ||
                grid.nodes==null || grid.nodes.Any(n=>n==null) ||
                !SurfacePower.StableWindow(grid,tick,out peak,out low) || low<=peak ||
                !grid.generators.Contains(e.powerGenId) || !ps.genPool[e.powerGenId].wind ||
                ps.genPool[e.powerGenId].entityId!=id) return false;
            long wind=SurfacePower.FirmCapacity(f,e.powerGenId);
            long firm=NaturalPower.SolarCapacity(f,grid,true),passive=0,renewable=firm;
            long runningFusion=0;
            foreach(int g in grid.generators)
            {
                if(g<=0 || g>=ps.genCursor) return false;
                var gen=ps.genPool[g];
                if(gen.id!=g || gen.networkId!=network) return false;
                // Ignore intermittent generation, station imports and stored charge, even on a sunny day.
                long available=Math.Min(gen.capacityCurrentTick,SurfacePower.FirmCapacity(f,g));
                if(available<=0) continue;
                if(gen.wind) passive+=available;
                else if(gen.geothermal) renewable+=available;
                else if(gen.currentStrength>0 && gen.fuelEnergy>0 && gen.entityId>0 && gen.entityId<f.entityCursor &&
                    f.entityPool[gen.entityId].protoId==2211 && f.entityPool[gen.entityId].powerGenId==g)
                    runningFusion+=available;
                firm+=available;
            }
            if (phase!=null && phase.Local(f) &&
                firm-wind<PhaseADecisions.GridQuote.Required(SurfacePower.Design(f,grid)+phase.ReservedDraw(network))) return false;
            // Without the running fusion capacity even the measured peak would fail.
            fusionEnabled=runningFusion>0 && firm-wind-runningFusion<peak;
            return CanRetire(f,grid,firm,passive,wind,tick,renewable);
        }

        private static bool Space(Player worker)
        {
            var turbine=LDB.items.Select(Turbine);
            return turbine!=null && worker.package.grids.Any(s=>s.itemId==Turbine && s.count<turbine.StackSize ||
                s.itemId==0 && (s.filter==0 || s.filter==Turbine));
        }

        // Never teleport the worker or hold up a production order. Notice and removal
        // happen on separate visits to this function, while the other jobs keep running.
        internal void Tick(RemoteIndustry industry,Player worker,long tick)
        {
            TickCampaign(industry,worker,tick,null);
        }
        internal void TickCampaign(RemoteIndustry industry,Player worker,long tick,PhaseAState phase)
        {
            Site site;
            var f=worker.factory;
            if(f==null || industry!=RemoteIndustry.Current || !sites.TryGetValue(f,out site) ||
                site.Paid.Count==0 || tick<site.Next) return;
            site.Next=tick+60;
            if(worker.sailing || !AutoBuilder.CanStartSurfaceOrder(worker) || !Space(worker) || LegacyCleanup.PendingBuilds(f))
            { site.Proposed=0; return; }
            float reach=worker.mecha.buildArea-2;
            int id=site.Proposed;
            bool confirmed=id!=0;
            if(confirmed)
            {
                if(tick<site.Earliest) return;
                site.Proposed=0;
                if(tick>site.Earliest+120 || !Owns(f,id) || (worker.position-f.entityPool[id].pos).sqrMagnitude>reach*reach ||
                    industry.Workshops.Status!=Notice) return;
                FactoryStock.Changed(f);
            }
            else
            {
                if(!string.IsNullOrEmpty(industry.Workshops.Status)) return;
                site.Next=tick+300;
                int first=0;
                foreach(var e in site.Paid.Values)
                {
                    if((worker.position-e.pos).sqrMagnitude>reach*reach) continue;
                    if(first==0 || e.id<first) first=e.id;
                    if(e.id>site.Cursor && (id==0 || e.id<id)) id=e.id;
                }
                if(id==0) id=first;
                if(id==0) return;
                site.Cursor=id;
            }
            PowerNetwork grid;
            if(!Surplus(f,id,tick,out grid,phase)) return;
            if(!CoveredAfterRemoval(f.powerSystem,grid,f.entityPool[id].powerNodeId))
            {
                site.Relay=id;
                return;
            }
            if(!confirmed)
            {
                site.Proposed=id;
                site.Next=site.Earliest=tick+120;
                industry.Workshops.RecoveryNotice(Notice);
                return;
            }
            site.Next=tick+1800;
            bool fusion=fusionEnabled;
            if(LegacyCleanup.PendingNear(f,id,true) || !Recover(worker,f,id)) return;
            Forget(f,id);
            CompanionNews.Tell(fusion ? "wind.fusion" : "wind.recover",Turbine,1);
            ConstructionRecovery.Invalidate(f,id);
            FactoryStock.Changed(f);
            industry.Workshops.RecoveryNotice("전력망 개선 완료 · 대체 발전량과 송전 연결 확인 · 풍력 1기 회수");
        }

        private const string Notice="전력망 개선 중 · 발전 여유 확보 · 풍력 1기 철거 전 송전·급전 재확인";

        private static bool Recover(Player worker,PlanetFactory f,int id)
        {
            int old=worker.package.GetItemCount(Turbine);
            if(AutomationActor.Away)
            {
                int item=0,unused;
                f.DismantleFinally(worker,id,ref item);
                if(item!=Turbine || f.entityPool[id].id==id) return false;
                if(worker.package.AddItemStacked(item,1,0,out unused)!=1)
                    throw new InvalidOperationException("회수한 풍력발전기 보관 공간을 확인하세요.");
            }
            else
            {
                var tool=NativeConstruction.RecoveryTool(worker,f);
                if(tool==null || !tool.DoDismantleObject(id)) return false;
            }
            return f.entityPool[id].id!=id && worker.package.GetItemCount(Turbine)==old+1;
        }

        internal static bool CanRetire(PlanetFactory factory,PowerNetwork grid,long firm,long passive,long wind,long tick,long renewable)
        {
            long peak,live;
            if(grid.consumerRatio<0.9999 || !SurfacePower.StableWindow(grid,tick,out peak,out live)) return false;
            long design=0;
            var ps=factory.powerSystem;
            foreach(int id in grid.consumers)
            {
                if(id<=0 || id>=ps.consumerCursor || id>=ps.consumerPool.Length) return false;
                var pc=ps.consumerPool[id];
                if(pc.id!=id || pc.networkId!=grid.id) return false;
                design+=Math.Max(pc.workEnergyPerTick,pc.idleEnergyPerTick);
            }
            return GridReserve.CanRetire(firm,passive,wind,design,peak,live,renewable);
        }

        // The visual lines are a subset. DSP removes edges from conns and reassigns the
        // consumers registered on the removed node to surviving nodes in the network.
        // Record only small, private grids serving this one load. A turned
        // miner often reuses the turbine, so decide after commissioning.
        internal static Dictionary<int,long> PrivateSupply(PlanetFactory f,int pc)
        {
            var ps=f.powerSystem;
            if(pc<=0 || pc>=ps.consumerCursor || ps.consumerPool[pc].id!=pc) return null;
            int id=ps.consumerPool[pc].networkId;
            if(id<=0 || id>=ps.netCursor) return null;
            var grid=ps.netPool[id];
            if(grid==null || grid.nodes==null || grid.nodes.Count>3 || grid.consumers==null ||
                grid.consumers.Count!=1 || !grid.consumers.Contains(pc)) return null;
            var parts=new Dictionary<int,long>();
            foreach(var node in grid.nodes)
            {
                if(node==null || node.id<=0 || node.id>=ps.nodeCursor) return null;
                int owner=ps.nodePool[node.id].entityId;
                long paid=FactoryStock.Generation(f,owner);
                if(paid<=0 || OutletGrid(f,owner)!=grid) return null;
                parts[owner]=paid;
            }
            return parts;
        }

        internal static void CollectPrivate(Player actor,Dictionary<int,long> parts,Action<string> log)
        {
            if(parts==null) return;
            var f=actor.factory;
            foreach(var part in parts)
            {
                int id=part.Key;
                var grid=OutletGrid(f,id);
                if(grid==null || grid.consumers.Count!=0 || grid.nodes.Count>parts.Count ||
                    grid.nodes.Any(n=>n==null || n.id<=0 || n.id>=f.powerSystem.nodeCursor ||
                        !parts.ContainsKey(f.powerSystem.nodePool[n.id].entityId)) ||
                    FactoryStock.Generation(f,id)!=part.Value || AutoBuilder.MotorReserved(f,id) ||
                    grid.nodes.Count>1 && !CoveredAfterRemoval(f.powerSystem,grid,f.entityPool[id].powerNodeId)) continue;
                if(LegacyCleanup.Refund(actor,id,part.Value,log) && RemoteIndustry.Current!=null)
                    RemoteIndustry.Current.Wind.Forget(f,id);
            }
        }

        internal static PowerNetwork OutletGrid(PlanetFactory f,int id)
        {
            if(f==null || id<=0 || !GroundNews.Live(f,id)) return null;
            var ps=f.powerSystem;
            var e=f.entityPool[id];
            if(ps==null || ps.nodePool==null || ps.netPool==null || e.powerNodeId<=0 || e.powerNodeId>=ps.nodeCursor ||
                e.protoId!=2201 && e.protoId!=Turbine) return null;
            var node=ps.nodePool[e.powerNodeId];
            int grid=node.networkId;
            if(node.id!=e.powerNodeId || node.entityId!=id || grid<=0 || grid>=ps.netCursor) return null;
            var net=ps.netPool[grid];
            return net!=null && net.id==grid && net.nodes!=null && net.consumers!=null ? net : null;
        }

        internal static bool OutletRedundant(PlanetFactory f,int id,int replacement,PhaseAState phase)
        {
            var grid=OutletGrid(f,id);
            if(grid==null || AutoBuilder.MotorReserved(f,id) || FactoryStock.ReservedCell(f,id)) return false;
            var e=f.entityPool[id];
            var ps=f.powerSystem;
            if(grid.nodes.Count==1 && grid.consumers.Count==0) return true;
            if(!CoveredAfterRemoval(ps,grid,e.powerNodeId)) return false;
            if(e.protoId==2201 || grid.consumers.Count==0) return true;
            if(replacement>0 && replacement!=id && OutletGrid(f,replacement)==grid &&
                FactoryStock.Generation(f,replacement)>0 && f.entityPool[replacement].protoId==Turbine)
            {
                int g=f.entityPool[replacement].powerGenId;
                return g>0 && g<ps.genCursor && ps.genPool[g].entityId==replacement &&
                    ps.genPool[g].networkId==grid.id && ps.genPool[g].wind &&
                    ps.genPool[g].capacityCurrentTick>=SurfacePower.FirmCapacity(f,e.powerGenId);
            }
            PowerNetwork spare;
            return RemoteIndustry.Current!=null &&
                RemoteIndustry.Current.Wind.Surplus(f,id,GameMain.gameTick,out spare,phase) && spare==grid;
        }

        // A substitute has to fit while the old node is still standing.
        // Quote the spur as occupied too, even where the old node presently hides it.
        internal static IEnumerable<BuildPreview> OutletSubstitute(PlanetFactory f,int id,SurfaceSupply.OutletRepair job)
        {
            var grid=OutletGrid(f,id);
            if(grid==null) yield break;
            var ps=f.powerSystem;
            var e=f.entityPool[id];
            var old=grid.nodes.FirstOrDefault(n=>n!=null && n.id==e.powerNodeId);
            if(old==null || !GameMain.history.ItemUnlocked(e.protoId)) yield break;
            bool covered=CoveredAfterRemoval(ps,grid,old.id);
            var d=LDB.items.Select(e.protoId).prefabDesc;
            float reach=AutomationActor.Current.mecha.buildArea-2;
            var remove=new HashSet<int>(job.Remove.Keys);
            int tried=0;
            foreach(var pos in PlanetPowerSites.Covering(f.planet,e.pos,e.protoId==Turbine ? 15 : 8,job.Stand,reach))
            {
                if(++tried%8==0)
                {
                    yield return null;
                    if(OutletGrid(f,id)!=grid || !job.Current(f) ||
                        FactoryStock.Generation(f,id)!=job.Remove[id]) yield break;
                }
                float spacing=e.protoId==Turbine ? PowerSimulation.WindSpacing : PowerSimulation.NodeSpacing;
                if((pos-e.pos).sqrMagnitude<spacing*spacing) continue;
                var part=NaturalPower.Part(e.protoId,pos);
                var one=new[]{part};
                var point=pos+part.lrot*d.powerPoint;
                if(!covered && !CanBridge(ps,old,point,d.powerConnectDistance,d.powerCoverRadius) ||
                    !grid.nodes.Any(n=>n!=null && n.id>0 && n.id<ps.nodeCursor && (point-new Vector3(n.x,n.y,n.z)).sqrMagnitude<
                        Math.Pow(Math.Max(d.powerConnectDistance,ps.nodePool[n.id].connectDistance),2)) ||
                    !SurfaceSupply.KeepsMiners(f,one) || !ConstructionWorksite.CanBuild(job.Stand,one,reach) ||
                    !SurfaceGround.FacilityFits(f.planet,d,pos,part.lrot) || !LandingGround.Fits(f,one) ||
                    !LandingGround.FitsAfterRecovery(f,job.Clearance.Concat(one).ToArray(),remove,true) ||
                    !SurfacePower.JoinsOnly(f,one,grid.id) || !Fits(f,one)) continue;
                yield return part;
                yield break;
            }
        }

        internal static bool CoveredAfterRemoval(PowerSystem ps,PowerNetwork grid,int id)
        {
            if(ps==null || grid==null || grid.id<=0 || grid.nodes==null || id<=0) return false;
            return CoveredWithout(ps,grid,id,null);
        }

        internal static bool CoveredWithout(PowerSystem ps,PowerNetwork grid,int id,HashSet<int> prefix)
        {
            var nodes=prefix==null ? grid.nodes : grid.nodes.Where(n=>n.id==id || !prefix.Contains(n.id)).ToList();
            var index=new Dictionary<GridNode,int>(nodes.Count);
            int removed=-1;
            for(int i=0;i<nodes.Count;i++)
            {
                var n=nodes[i];
                if(n==null || n.id<=0 || n.conns==null || index.ContainsKey(n)) return false;
                if(n.id==id) { if(removed>=0) return false; removed=i; }
                index.Add(n,i);
            }
            if(!GridReserve.ConnectedWithout(nodes.Count,removed,i=>nodes[i].conns.Where(n=>prefix==null || n==null || n.id==id || !prefix.Contains(n.id)).Select(n=>Index(index,n)))) return false;
            var source=nodes[removed];
            if(source.consumers==null || grid.consumers==null) return false;
            foreach(int cid in source.consumers)
            {
                if(cid<=0 || cid>=ps.consumerCursor || ps.consumerPool==null || cid>=ps.consumerPool.Length) return false;
                var demand=ps.consumerPool[cid];
                if(demand.id!=cid || demand.networkId!=grid.id || !grid.consumers.Contains(cid)) return false;
                if(!nodes.Any(n=>n!=source && n.consumers!=null && n.consumers.Contains(cid) &&
                    Covers(n,demand.plugPos))) return false;
            }
            return true;
        }

        static bool Covers(GridNode node,Vector3 plug)
        {
            return node.coverRadius2>0 && (new Vector3(node.x,node.y,node.z)-plug).sqrMagnitude<node.coverRadius2;
        }

        static int Index(Dictionary<GridNode,int> index,GridNode node)
        {
            int i;
            return node!=null && index.TryGetValue(node,out i) ? i : -1;
        }
    }
}
