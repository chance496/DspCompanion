using System;
using System.Linq;
using System.Collections.Generic;
using UnityEngine;

namespace DspLayoutPlanner
{
    internal sealed partial class RemoteIndustry
    {
        internal IAutomaticConstruction NextLight(PlanetData home,SurfaceOutlet[] known,long local,long units)
        {
            if(Current!=this || units<=0 || worker.factory!=home.factory || !game.history.ItemUnlocked(PhotonSupply.Receiver) ||
                !game.history.ItemUnlocked(PhotonSupply.Item) || worker.mecha.thrusterLevel<2 || game.history.universeObserveLevel<2 ||
                !AutoBuilder.CanStartSurfaceOrder(worker) || Deferred(PhotonSupply.Item)) return null;
            var sphere=home.factory.dysonSphere;
            if(sphere==null || sphere.energyGenCurrentTick<=0) return null;
            int gid=Receiver(home,PhotonSupply.Item,true);
            if(gid<=0) return null;
            var hub=game.galacticTransport.stationPool[gid];
            if(!Owns(home,hub) || hub.storage==null || hub.idleShipCount+hub.workShipCount<=0 ||
                !hub.storage.Select((s,i)=>i).Any(i=>StationBranch.Spare(hub,i))) return null;
            var points=new List<LightPort.Option>();
            foreach(var claim in AllClaims)
            {
                if(claim.Station<=0) continue;
                var p=game.galaxy.PlanetById(claim.Planet);
                if(p==null || p==home || p.star!=home.star || p.sunDistance<=0 || !claim.Matches(p.factory,true)) continue;
                var station=RemoteOreStation.Lookup(p.factory,claim.Station);
                if(!OwnsColony(p,station) || station.storage==null) continue;
                if(station.storage.Any(s=>s.itemId==PhotonSupply.Item))
                {
                    if(!FreightNetwork.HasOutlet(hub,PhotonSupply.Item) && StationSupply.CanStartRecurring(home.factory,PhotonSupply.Item))
                        return Schedule(PhotonSupply.Item,()=>StationSupply.Recurring(new MissingFactoryFeed(PhotonSupply.Item,units),known));
                    return null;
                }
                if(hub.storage.Any(s=>s.itemId==PhotonSupply.Item)) continue;
                var option=LightPort.Quote(hub,station,p,home,sphere,local,units);
                if(option!=null) points.Add(option);
            }
            var choice=points.OrderBy(p=>p.Finish).FirstOrDefault();
            return choice==null ? null : Schedule(PhotonSupply.Item,()=>new LightPort(choice,known));
        }
    }

    internal sealed class LightPort : IAutomaticConstruction
    {
        internal sealed class Option
        {
            internal StationComponent Source,Home;
            internal PlanetFactory Factory;
            internal StellarExposure.Orbit Orbit;
            internal long Units,Local;
            internal int Slot,Batch;
            internal double Finish,Trip;
        }

        private static double Completion(long units,long mean,double overhead)
        {
            if(mean<=0) return double.PositiveInfinity;
            return overhead+units*(double)LDB.items.Select(PhotonSupply.Receiver).prefabDesc.powerProductHeat/(60*mean);
        }

        internal static Option Quote(StationComponent home,StationComponent port,PlanetData p,PlanetData local,
            DysonSphere sphere,long rate,long units)
        {
            var h=GameMain.history;
            int slot=port.storage.Length-1;
            while(slot>=2 && !StationBranch.Spare(port,slot)) slot--;
            if(slot<2 || port.pcId<=0 || h.logisticShipSailSpeedModified<=0) return null;
            double metres=(p.uPosition-local.uPosition).magnitude+p.realRadius+local.realRadius;
            bool warp=FreightNetwork.CanWarp(home,metres,h);
            if(home.tripRangeShips<metres || home.warperNecessary && metres>=home.warpEnableDist && !warp ||
                home.CalcTripEnergyCost(metres,h.logisticShipSailSpeedModified,h.logisticShipWarpDrive)>home.energyMax) return null;
            double seconds=FreightNetwork.Travel(local,home,port,h.logisticShipSailSpeedModified,
                warp?h.logisticShipWarpSpeedModified:0)/60d;
            if(seconds<=0) return null;
            var sky=new StellarExposure.Orbit(p,GameMain.gameTick,(float)sphere.grossRadius,1-h.solarEnergyLossRate,true,sphere.energyGenCurrentTick);
            long forecast=sky.At(p.factory.entityPool[port.entityId].pos).Profile.Mean;
            if(forecast<=0) return null;
            double finish=Completion(units,forecast,seconds+90);
            if(finish>=Completion(units,rate,0)) return null;
            int batch=(int)Math.Max(1,Math.Min(Math.Min((long)h.logisticShipCarries,units),
                Math.Ceiling(seconds*60*forecast/LDB.items.Select(PhotonSupply.Receiver).prefabDesc.powerProductHeat)));
            return new Option{Home=home,Source=port,Slot=slot,Batch=batch,Factory=p.factory,Orbit=sky,
                Units=units,Local=rate,Trip=seconds,Finish=finish};
        }

        private readonly Option option;
        private readonly StationBranch branch;
        private readonly SurfaceOutlet[] stock;
        private readonly RemoteIndustry owner;
        private readonly Player worker;
        private RemoteProject project;
        private StationSupply outlet;
        private bool commissioned;
        public bool Complete {get;private set;}
        public string Status {get;private set;}

        internal LightPort(Option o,SurfaceOutlet[] known)
        {
            option=o;
            owner=RemoteIndustry.Current; worker=AutomationActor.Current;
            stock=known??new SurfaceOutlet[0];
            branch=new StationBranch(o.Factory,o.Source,PhotonSupply.Receiver,false,sky:o.Orbit);
            project=new RemoteProject(branch,new Dictionary<int,int>(),Reserved,stock);
            Status=o.Factory.planet.displayName+" · 광선 수신기와 임계 광자 수송 경로 확인";
        }

        private bool Reserved()
        {
            return RemoteIndustry.Current==owner && owner.Owns(worker.factory.planet,option.Home) &&
                owner.OwnsColony(option.Factory.planet,option.Source) && branch.SameHub() &&
                StationBranch.Spare(option.Source,option.Slot) && option.Home.storage.Select((s,i)=>i).Any(i=>StationBranch.Spare(option.Home,i)) &&
                !option.Home.storage.Concat(option.Source.storage).Any(s=>s.itemId==PhotonSupply.Item) &&
                (branch.Parts==null || Completion(option.Units,branch.Forecast,option.Trip+90)<Completion(option.Units,option.Local,0));
        }

        private bool ExportIntact()
        {
            int entity=branch.Machine.objId;
            var f=option.Factory;
            var hub=option.Source;
            if(RemoteIndustry.Current!=owner || !owner.OwnsColony(f.planet,hub) || !branch.SameHub() ||
                entity<=0 || entity>=f.entityCursor || f.entityPool[entity].id!=entity ||
                f.entityPool[entity].protoId!=PhotonSupply.Receiver || option.Slot>=hub.storage.Length ||
                branch.SendSlot>=hub.slots.Length || hub.storage[option.Slot].itemId!=PhotonSupply.Item ||
                hub.storage[option.Slot].remoteLogic!=ELogisticStorage.Supply || hub.storage[option.Slot].max<=0)
                return false;
            int gen=f.entityPool[entity].powerGenId;
            if(gen<=0 || gen>=f.powerSystem.genCursor) return false;
            var generator=f.powerSystem.genPool[gen];
            if(generator.id!=gen || generator.entityId!=entity || !generator.gamma ||
                generator.productId!=PhotonSupply.Item || generator.productHeat<=0) return false;
            var port=hub.slots[branch.SendSlot];
            if(port.dir!=IODir.Input || port.beltId<=0) return false;
            int next=port.beltId;
            for(int i=branch.Send.Length-1;i>=0;i--)
            {
                int part=branch.Send[i].objId;
                if(part<=0 || part>=f.entityCursor || f.entityPool[part].id!=part) return false;
                int id=f.entityPool[part].beltId;
                if(id<=0 || id>=f.cargoTraffic.beltCursor) return false;
                var belt=f.cargoTraffic.beltPool[id];
                if(belt.id!=id || belt.entityId!=part ||
                    (i==branch.Send.Length-1 ? id!=next : belt.outputId!=next)) return false;
                next=id;
            }
            return true;
        }

        public void Tick()
        {
            if(Complete || GameMain.isPaused) return;
            if(!commissioned)
            {
                if(!Reserved()) throw new ProductionSiteUnavailable("광선 수신 부지와 수송 조건이 바뀌었습니다.");
                if(!project.Complete) {project.Tick();Status=project.Status;return;}
                var machine=branch.Machine;
                var terminal=option.Source;
                int tail=branch.Send.Last().objId;
                if(tail<=0 || terminal.slots[branch.SendSlot].dir!=IODir.Input ||
                    terminal.slots[branch.SendSlot].beltId!=option.Factory.entityPool[tail].beltId ||
                    !PhotonSupply.SetMode(option.Factory,machine.objId,machine))
                    throw new ProductionSiteUnavailable("원격 광선 수신기와 물류 입구를 확인합니다.");
                option.Factory.transport.SetStationStorage(terminal.id,option.Slot,PhotonSupply.Item,ImportStationPower.SlotLimit(option.Batch),
                    ELogisticStorage.None,ELogisticStorage.Supply,worker);
                FactoryStock.Changed(option.Factory);
                FactoryStock.Changed(worker.factory);
                commissioned=true;
                Status="개척 행성 임계 광자 수출 가동 · 본거지 수신 벨트 연결";
                return;
            }
            if(outlet==null)
            {
                if(!ExportIntact()) throw new ProductionSiteUnavailable("원격 광선 수신 설비가 바뀌었습니다.");
                FactoryStock.Changed(worker.factory);
                outlet=StationSupply.ConnectReceiver(option.Units,stock,ExportIntact);
            }
            outlet.Tick(); Status=outlet.Status;
            Complete=outlet.Complete;
        }

        public void Dispose()
        {
            if(project!=null) project.Dispose();
            if(outlet!=null) outlet.Dispose();
        }
    }
}
