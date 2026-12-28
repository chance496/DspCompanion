using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Cell=DspLayoutPlanner.BeltRouting.Cell;

namespace DspLayoutPlanner
{
    internal sealed partial class RemoteSmelter
    {
        private readonly bool assembling;
        private int copperSlot=-1;
        private BuildPreview chargePole;
        private int chargeAttempts, largestGrid;

        private IEnumerable<int> ReserveCharge()
        {
            // The station and its work load are fixed. A failed lead-in should
            // not force a new power search for every pair of conveyor paths.
            for(int choice=0;choice<24;choice++)
            {
                chargeAttempts++;
                var grid=new List<BuildPreview>();
                bool fits=false;
                foreach(bool done in RemoteMineSite.ExtendGridSteps(f,terminal.lpos,grid,
                    ImportStationPower.MinimumCharge(terminal.desc),new List<Vector3>(),null,true,powerSites,
                    choice%8*45+choice/8*5))
                {
                    if(done) fits=true;
                    else yield return 0;
                }
                largestGrid=Math.Max(largestGrid,grid.Count);
                if(!fits) continue;
                chargePole=grid[0];
                yield break;
            }
        }

        private bool RoomForCharge(IEnumerable<BuildPreview> parts)
        {
            return LandingGround.Fits(f,parts.Concat(new[]{chargePole}).ToArray());
        }

        private bool CanAssemble()
        {
            return site.Assembly==null && site.Processes(f,ore) && RemoteAssembly.CanUse(hub,ore) &&
                RemoteIndustry.Current!=null && RemoteIndustry.Current.Exporter(f.planet,RemoteAssembly.Copper)!=null;
        }

        private IEnumerable<int> CopperLane(BuildPreview machine,BuildPreview tap,BuildPreview export,
            List<BuildPreview> existing,int returned,BeltSurfaceGrid grid,Func<Cell,bool> free)
        {
            var sockets=machine.desc.slotPoses;
            var ports=terminal.desc.portPoses;
            var blocked=existing.Where(p=>p.desc.isBelt).Select(p=>grid.Cell(p.lpos)).ToArray();
            var choices=Enumerable.Range(0,sockets.Length).Where(k=>k!=tap.outputToSlot && k!=export.inputFromSlot)
                .OrderBy(k=>(machine.lpos+machine.lrot*sockets[k].position-terminal.lpos).sqrMagnitude).ToArray();
            int tested=0;
            foreach(int slot in Enumerable.Range(0,Math.Min(ports.Length,hub.slots.Length))
                .Where(k=>hub.slots[k].beltId==0 && k!=returned && k!=spur[0].inputFromSlot)
                .OrderBy(k=>(terminal.lpos+terminal.lrot*ports[k].position-machine.lpos).sqrMagnitude))
            {
                var pos=terminal.lpos+terminal.lrot*ports[slot].position;
                Cell start; int direction;
                if(!grid.TryPort(pos,terminal.lrot*ports[slot].forward,out start,out direction) ||
                    !free(start) || blocked.Contains(start)) continue;
                var exit=new HashSet<Cell>();
                for(var c=start;grid.Contains(c) && !SurfaceSupply.OutsideFacility(grid.World(c),terminal,0.5f);
                    c=BeltSurfaceGrid.Step(c,direction)) exit.Add(c);
                foreach(int socket in choices)
                {
                    var end=machine.lpos+machine.lrot*sockets[socket].position;
                    var forward=machine.lrot*sockets[socket].forward;
                    foreach(var port in BoxFeedPort.Candidates(grid,end,forward,f.planet,machine.lpos)
                        .Where(p=>free(p.Tile) && !blocked.Contains(p.Tile))
                        .OrderBy(p=>(grid.World(p.Tile)-pos).sqrMagnitude+2*p.Span).Take(4))
                    {
                        if(++tested>64) yield break;
                        yield return 0;
                        var path=BeltRouting.Find(start,direction,port.Tile,port.Heading,c=>
                            free(c) && !blocked.Contains(c) && (exit.Contains(c) ||
                            SurfaceSupply.OutsideFacility(grid.World(c),terminal,0.5f)),480,grid.Neighbors);
                        if(path==null || path.Length<2 || path.Length>48 || path.Distinct().Count()!=path.Length) continue;
                        var run=SurfaceSupply.MakeBelt(belt,null,path,grid);
                        run[0].inputObjId=site.Station;
                        run[0].inputFromSlot=slot;
                        var tail=run.Last();
                        var delta=Vector3.ProjectOnPlane(tail.lpos-run[run.Length-2].lpos,tail.lpos.normalized);
                        tail.lrot=tail.lrot2=Quaternion.LookRotation(delta,tail.lpos.normalized);
                        var arm2=CompactWorkshop.Part(arm,tail.lpos,Quaternion.LookRotation(-port.Direction,tail.lpos.normalized));
                        arm2.input=tail; arm2.inputFromSlot=-1; arm2.inputToSlot=1;
                        arm2.lpos2=end; arm2.output=machine; arm2.outputToSlot=socket;
                        arm2.filterId=RemoteAssembly.Copper; arm2.parameters=new[]{port.Span}; arm2.paramCount=1;
                        var parts=new List<BuildPreview>(existing);
                        parts.InsertRange(1+spur.Length,run);
                        parts.Add(arm2);
                        parts.Add(chargePole);
                        if(!LandingGround.Fits(f,parts.ToArray())) continue;
                        paired++;
                        long work=machine.desc.workEnergyPerTick+3*arm.prefabDesc.workEnergyPerTick;
                        bool machineReady=false;
                        foreach(bool done in RemoteMineSite.ExtendGridSteps(f,machine.lpos,parts,work,new List<Vector3>(),terminal,true,powerSites))
                        {
                            if(done) machineReady=true;
                            else yield return 0;
                        }
                        if(!machineReady) continue;
                        wired++;
                        bool stationReady=false;
                        foreach(bool done in RemoteMineSite.ExtendGridSteps(f,terminal.lpos,parts,
                            ImportStationPower.MinimumCharge(terminal.desc),new List<Vector3>{chargePole.lpos},null,true,powerSites))
                        {
                            if(done) stationReady=true;
                            else yield return 0;
                        }
                        if(!stationReady) continue;
                        powered++;
                        inlet=returned;
                        copperSlot=slot;
                        layout=parts.ToArray();
                        yield break;
                    }
                }
            }
        }

        private void CommissionAssembly(Player worker)
        {
            if(hub.slots[copperSlot].dir!=IODir.Output ||
                hub.slots[copperSlot].beltId!=f.entityPool[layout[1+spur.Length].objId].beltId)
                throw new ProductionSiteUnavailable("조립기의 구리괴 연결을 확인합니다.");
            commissioned.CopperPort=copperSlot;
            site.Assembly=commissioned;
            StationSupply.RegisterCompanionShip(worker,hub);
            if(hub.idleShipCount+hub.workShipCount<1) throw new ProductionSiteUnavailable("구리괴 수송선이 필요합니다.");
            hub.warperNecessary=false;
            hub.tripRangeShips=ImportStationPower.ShipRange(Math.Max(hub.tripRangeShips,90000*f.planet.star.planets.Max(p=>
                p.orbitRadius+(p.orbitAroundPlanet==null ? 0 : p.orbitAroundPlanet.orbitRadius))));
            hub.warpEnableDist=ImportStationPower.WarpDistance(Math.Max(hub.warpEnableDist,hub.tripRangeShips));
            hub.deliveryShips=100;
            f.transport.SetStationStorage(hub.id,RemoteAssembly.Import,RemoteAssembly.Copper,
                ImportStationPower.SlotLimit(Math.Min(terminal.desc.stationMaxItemCount,2*GameMain.history.logisticShipCarries)),
                ELogisticStorage.None,ELogisticStorage.Demand,worker);
            f.transport.SetStationStorage(hub.id,RemoteAssembly.Output,product,terminal.desc.stationMaxItemCount,
                ELogisticStorage.None,ELogisticStorage.Supply,worker);
            lock(hub.storage) hub.slots[copperSlot].storageIdx=3;
            ImportStationPower.Commission(f,hub);
        }
    }
}
