using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Cell=DspLayoutPlanner.BeltRouting.Cell;

namespace DspLayoutPlanner
{
    // A station attachment has one export lane and, when needed, a separate
    // import lane. Keep both ends free until a complete set of paths exists.
    internal sealed class StationBranch : IDisposable
    {
        internal readonly PlanetFactory Factory;
        internal readonly StationComponent Hub;
        internal readonly int Model;
        internal int TakeSlot=-1,SendSlot=-1;
        internal BuildPreview Machine;
        internal BuildPreview[] Parts,Take,Send;
        private readonly BuildPreview terminal;
        private readonly int network;
        private readonly long production;
        private readonly bool pair;
        private IEnumerator<int> search;
        private int paths;
        private int sites,linked,level,portsReady,unblocked,routed,paired;
        internal string Diagnostic { get { return " sites="+sites+" linked="+linked+" dry="+level+" available="+portsReady+
            " paths="+paths+" routed="+routed+" clear="+unblocked+" pairs="+paired+" selected="+(Parts!=null); } }
        private readonly ItemProto belt;
        private readonly Dictionary<Vector3,bool> clear=new Dictionary<Vector3,bool>();

        private readonly StellarExposure.Orbit exposure;
        internal long Forecast { get; private set; }

        internal StationBranch(PlanetFactory f,StationComponent hub,int model,bool twoLanes,long chargePower=0,StellarExposure.Orbit sky=null)
        {
            Factory=f; Hub=hub; Model=model; pair=twoLanes; exposure=sky;
            var e=f.entityPool[hub.entityId];
            terminal=NaturalPower.Part(e.protoId,e.pos);
            terminal.lrot=terminal.lrot2=e.rot;
            network=f.powerSystem.consumerPool[hub.pcId].networkId;
            production=chargePower;
            belt=LDB.items.Select(2001);
        }

        internal bool SameHub()
        {
            return Hub!=null && Hub.entityId>0 && Hub.entityId<Factory.entityCursor &&
                RemoteOreStation.Lookup(Factory,Hub.entityId)==Hub && Factory.entityPool[Hub.entityId].pos.Equals(terminal.lpos) &&
                Factory.entityPool[Hub.entityId].rot.Equals(terminal.lrot) && Hub.storage!=null && Hub.slots!=null &&
                Hub.pcId>0 && Hub.pcId<Factory.powerSystem.consumerCursor && (network>0 || production>0 || Model==PhotonSupply.Receiver) &&
                Factory.powerSystem.consumerPool[Hub.pcId].networkId==network;
        }

        internal static bool Spare(StationComponent hub,int slot)
        {
            if(hub==null || hub.storage==null || slot<0 || slot>=hub.storage.Length) return false;
            var s=hub.storage[slot];
            return s.itemId==0 && s.count==0 && s.remoteOrder==0 && s.localOrder==0 &&
                s.localLogic==ELogisticStorage.None && s.remoteLogic==ELogisticStorage.None &&
                !hub.slots.Any(p=>p.beltId>0 && p.storageIdx==slot+1);
        }

        private bool Vacant(int slot)
        {
            if(slot<0 || slot>=Hub.slots.Length || Hub.slots[slot].beltId!=0) return false;
            bool output; int other,otherSlot;
            Factory.ReadObjectConn(Hub.entityId,slot,out output,out other,out otherSlot);
            return other==0;
        }

        internal bool Ready()
        {
            return Parts!=null && SameHub() && Vacant(SendSlot) && (!pair || Vacant(TakeSlot)) &&
                OnGrid(Machine) && ConstructionClearance.Fits(Factory,Parts);
        }

        private bool OnGrid(BuildPreview machine)
        {
            var ps=Factory.powerSystem;
            bool connects=false;
            for(int i=1;i<ps.nodeCursor;i++)
            {
                var n=ps.nodePool[i];
                if(n.id!=i || n.entityId<=0 || n.entityId>=Factory.entityCursor) continue;
                var pos=Factory.entityPool[n.entityId].pos;
                float dist=(pos-machine.lpos).sqrMagnitude;
                float link=Math.Max(n.connectDistance,machine.desc.powerConnectDistance);
                if(dist<PowerSimulation.NodeSpacing*PowerSimulation.NodeSpacing) return false;
                if(dist<=link*link)
                {
                    if(production==0 && Model!=PhotonSupply.Receiver && n.networkId!=network) return false;
                    connects=true;
                }
            }
            return connects || production>0 || Model==PhotonSupply.Receiver;
        }

        private bool Supported(BuildPreview part)
        {
            // The worker builds the home end with its own drones and normal
            // vegetation handling. A separate expedition must find a clear site.
            if(Factory!=AutomationActor.Current.factory) return RemoteMineSite.Dry(Factory,part);
            Vector3 ground;
            return SurfaceGround.TryDry(Factory.planet,part.lpos,out ground) &&
                SurfaceGround.SupportsFacility(Factory.planet,part.desc,part.lpos,part.lrot);
        }

        private bool Free(Vector3 position)
        {
            bool result;
            if(!clear.TryGetValue(position,out result))
            {
                var point=position+position.normalized*.4f;
                clear[position]=result=ConstructionClearance.BeltFits(Factory,point,Hub.entityId) &&
                    Supported(new BuildPreview{lpos=position,desc=belt.prefabDesc,lrot=Quaternion.identity});
            }
            return result;
        }

        private sealed class Socket
        {
            internal int Index,Heading;
            internal Cell Tile;
            internal HashSet<Cell> Inside;
        }

        private IEnumerable<Socket> Ports(BeltSurfaceGrid grid,BuildPreview part,Vector3 toward)
        {
            var ports=part.desc.portPoses;
            for(int i=0;i<ports.Length;i++)
            {
                if(part==terminal && !Vacant(i)) continue;
                var port=ports[i];
                var pos=part.lpos+part.lrot*port.position;
                var forward=part.lrot*port.forward;
                Cell tile; int heading;
                if(Vector3.Dot(forward,toward-part.lpos)<-2 || !grid.TryPort(pos,forward,out tile,out heading) ||
                    !grid.Contains(tile) || !Free(grid.World(tile))) continue;
                yield return new Socket{Index=i,Heading=heading,Tile=tile,
                    Inside=SurfaceSupply.SocketCells(grid,tile,heading,part)};
            }
        }

        private sealed class Line
        {
            internal Socket Port,Socket;
            internal BuildPreview[] Parts;
            internal HashSet<Cell> Tiles;
        }

        private IEnumerable<Line> Runs(BeltSurfaceGrid grid,Socket[] ports,Socket[] slots,bool take,Line prior)
        {
            var choices=from port in ports from slot in slots
                where prior==null || (port!=prior.Port && slot!=prior.Socket && !prior.Tiles.Contains(port.Tile) &&
                    !prior.Tiles.Contains(slot.Tile))
                orderby (grid.World(port.Tile)-grid.World(slot.Tile)).sqrMagnitude
                select new {port,slot};
            foreach(var candidate in choices.Take(8))
            {
                if(++paths>256) yield break;
                yield return null;
                var port=candidate.port;var slot=candidate.slot;
                var a=take?port:slot;var b=take?slot:port;
                Func<Cell,bool> possible=c=>{
                    if(!grid.Contains(c) || prior!=null && prior.Tiles.Contains(c)) return false;
                    var pos=grid.World(c);
                    return (port.Inside.Contains(c) || SurfaceSupply.OutsideFacility(pos,terminal,.5f)) &&
                        (slot.Inside.Contains(c) || SurfaceSupply.OutsideFacility(pos,Machine,.5f)) && Free(pos);
                };
                var path=BeltRouting.Find(a.Tile,a.Heading,b.Tile,b.Heading^2,possible,240,grid.Neighbors);
                if(path==null || path.Length<2 || path.Length>34 || path.Distinct().Count()!=path.Length) continue;
                routed++;
                var tiles=SurfaceSupply.MakeBelt(belt,take?Machine:null,path,grid);
                var head=tiles[0]; var tail=tiles[tiles.Length-1];
                if(take) head.inputObjId=Hub.entityId;
                else { head.input=Machine; tail.outputObjId=Hub.entityId; }
                head.inputFromSlot=a.Index;tail.outputToSlot=b.Index;
                var delta=Vector3.ProjectOnPlane(tail.lpos-tiles[tiles.Length-2].lpos,tail.lpos.normalized);
                tail.lrot=tail.lrot2=Quaternion.LookRotation(delta,tail.lpos.normalized);
                var parts=new[]{Machine}.Concat(tiles);
                if(prior!=null) parts=parts.Concat(prior.Parts);
                if(!ConstructionClearance.Fits(Factory,parts.ToArray())) continue;
                unblocked++;
                yield return new Line{Port=port,Socket=slot,Parts=tiles,Tiles=new HashSet<Cell>(path)};
            }
        }

        private IEnumerable<Vector3> Pads(PlanetData world,Vector3 middle)
        {
            var seen=new HashSet<Vector3>();
            for(int range=0;range<5;range++)
            for(int sector=0;sector<32;sector++)
            {
                float angle=(sector*13+range*.5f)*Mathf.PI/16;
                var next=world.aux.Snap(middle+terminal.lrot*new Vector3(Mathf.Cos(angle),0,Mathf.Sin(angle))*(14+range*2.6f),true);
                if(seen.Add(next)) yield return next;
            }
        }

        private IEnumerable<int> Search()
        {
            if(!SameHub() || !GameMain.history.ItemUnlocked(Model) || !GameMain.history.ItemUnlocked(belt.ID)) yield break;
            var world=Factory.planet;
            var middle=terminal.lpos;
            var grid=new BeltSurfaceGrid(world,middle,Vector3.zero,true);
            IEnumerable<Vector3> candidates=Pads(world,middle);
            var estimates=new Dictionary<Vector3,StellarExposure.Site>();
            if(exposure!=null)
            {
                foreach(var point in candidates)
                {
                    var site=exposure.At(point);
                    if(site.Profile.Mean>0) estimates[point]=site;
                    yield return 0;
                }
                candidates=estimates.Values.OrderByDescending(s=>s.Score+.35*s.Profile.Opening)
                    .ThenBy(s=>(s.Point-middle).sqrMagnitude).Select(s=>s.Point);
            }
            foreach(var next in candidates)
            {
                if(paths>=256) yield break;
                yield return 0;
                if(exposure!=null) Forecast=estimates[next].Profile.Mean;
                Machine=NaturalPower.Part(Model,next);
                sites++;
                if(!OnGrid(Machine)) continue;
                linked++;
                if(!Supported(Machine)) continue;
                level++;
                if(!MuzzleClearance.Fits(Factory,Machine.desc,next,Machine.lrot) ||
                    !ConstructionClearance.FacilityFits(Factory,Machine.desc,next,Machine.lrot)) continue;
                var ports=Ports(grid,terminal,next).ToArray();
                var slots=Ports(grid,Machine,middle).ToArray();
                if(ports.Length<(pair?2:1) || slots.Length<(pair?2:1)) continue;
                portsReady++;
                // Try both reservation orders. A short return belt must not
                // consume the only usable socket of the incoming belt.
                for(int pass=0;pass<(pair?2:1);pass++)
                foreach(var first in Runs(grid,ports,slots,pass==1,null))
                {
                    if(first==null) {yield return 0;continue;}
                    if(!pair) {Accept(first,null); yield break;}
                    foreach(var second in Runs(grid,ports,slots,pass==0,first))
                    {
                        if(second==null) {yield return 0;continue;}
                        Accept(pass==0?first:second,pass==0?second:first);
                        if(production>0)
                        {
                            bool done=false;
                            var full=new List<BuildPreview>(Parts);
                            foreach(bool ok in RemoteMineSite.ExtendGridSteps(Factory,terminal.lpos,full,production,
                                new List<Vector3>{Machine.lpos},terminal,true))
                            {
                                if(ok) done=true;
                                else yield return 0;
                            }
                            if(!done) {Parts=null;continue;}
                            Parts=full.ToArray();
                        }
                        yield break;
                    }
                }
            }
        }

        private void Accept(Line export,Line import)
        {
            paired++;
            SendSlot=export.Port.Index;Send=export.Parts;
            TakeSlot=import==null?-1:import.Port.Index;
            Take=import==null?new BuildPreview[0]:import.Parts;
            Parts=new[]{Machine}.Concat(Send).Concat(Take).ToArray();
        }

        internal bool Survey()
        {
            if(search==null) search=Search().GetEnumerator();
            for(int step=0;step<4;step++) if(!search.MoveNext()) return true;
            return false;
        }

        internal void Install(Player worker)
        {
            if(!Ready() || Parts.Any(b=>!RemoteMineSite.Dry(Factory,b) || !RemoteTerrain.CanPlace(Factory.planet,b.lpos,b.item.ID)))
                throw new ProductionSiteUnavailable("전력 설비와 물류 기지 사이의 건설 공간을 다시 확인합니다.");
            int previous=0;
            foreach(var b in Parts)
            {
                int input=b.input==null?b.inputObjId:b.input.objId;
                int output=b.output==null?b.outputObjId:b.output.objId;
                if(b.desc.isBelt && input==0) input=previous;
                UnloadedConstruction.FreeSlot(Factory,input,b.inputFromSlot,false);
                UnloadedConstruction.FreeSlot(Factory,output,b.outputToSlot,false);
                int id=RemoteMineSite.Place(Factory,worker,UnloadedConstruction.Request(Factory,b),ghost=>{
                    if(input>0) Factory.WriteObjectConn(ghost,b.inputToSlot,false,input,b.inputFromSlot);
                    if(output>0) Factory.WriteObjectConn(ghost,b.outputFromSlot,true,output,b.outputToSlot);
                });
                if(id<=0) throw new ProductionSiteUnavailable("물류 부속 설비의 설치 자재 또는 부지가 바뀌었습니다.");
                b.objId=id;
                previous=b.desc.isBelt && output==0 ? id : 0;
            }
        }

        public void Dispose()
        {
            if(search!=null) search.Dispose();
            clear.Clear();
        }
    }
}
