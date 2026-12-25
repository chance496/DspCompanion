using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace DspLayoutPlanner
{
    internal static class PhotonSupply
    {
        internal const int Receiver = 2208, Item = 1208, Antimatter = 1122, White = 6006;

        internal static long FrameBudget(StarData star, DysonSphere sphere)
        {
            // A full, unboosted receiver converts six photons per minute.
            // Budget its orbital draw including the researched transmission loss.
            var receiver = LDB.items.Select(Receiver);
            long heat = receiver != null && receiver.prefabDesc != null ? receiver.prefabDesc.powerProductHeat : 0;
            double demand = heat > 0 ? heat / 600.0 : 2000000.0;
            double usable = Math.Max(0.1, 1 - GameMain.history.solarEnergyLossRate);
            long perPoint = sphere != null ? sphere.energyGenPerFrame : 0;
            if (perPoint <= 0)
            {
                // The mode may not exist yet when planning from the landing screen.
                // Use the vanilla frame output only until the native data is available.
                var mode = Configs.freeMode;
                long frame = mode != null && mode.dysonFrameEnergyPerTick > 0 ? mode.dysonFrameEnergyPerTick : 1600L;
                perPoint = (long)(frame * (double)star.dysonLumino);
            }
            return Math.Max(1L, (long)Math.Ceiling(demand / usable / Math.Max(1, perPoint)));
        }

        // A collider consumes a pair. A small frame at dawn can take much
        // longer than the ordinary two-minute construction check to make it.
        internal static long PairWindow(double perMinute)
        {
            if (!(perMinute > 0)) return 0;
            // Even a fast line has to warm up at dawn and receive two
            // photons before the first antimatter can leave the collider.
            return (long)Math.Min(216000, Math.Max(10800, Math.Ceiling(7200 / perMinute) * 2 + 3600));
        }

        // A receiver can stop completely at sunset. Forecast with a copy of the
        // native generator so planning neither warms it nor requests any power.
        internal static long NextPhotonWindow(PlanetFactory factory,long tick)
        {
            var planet=factory.planet;
            var sphere=factory.dysonSphere;
            if (sphere==null || sphere.energyGenCurrentTick<=0 || planet.sunDistance<=0) return 0;
            var grid=factory.powerSystem;
            float gain=(float)(sphere.grossRadius/(40000.0*planet.sunDistance));
            float efficiency=1-GameMain.history.solarEnergyLossRate;
            if (efficiency<=0) return 0;
            var receivers=new List<PowerGeneratorComponent>();
            for (int i=1;i<grid.genCursor;i++)
            {
                var unit=grid.genPool[i];
                if (unit.id!=i || !unit.gamma || unit.productId!=Item || unit.productHeat<=0 ||
                    unit.entityId<=0 || unit.entityId>=factory.entityCursor || factory.entityPool[unit.entityId].powerGenId!=i) continue;
                if (unit.capacityCurrentTick>0) return 0;
                receivers.Add(unit);
            }
            if (receivers.Count==0) return 0;
            for (int seconds=15;seconds<=1500;seconds+=15)
            {
                VectorLF3 center;
                Quaternion rotation;
                planet.PredictUPose(tick/60.0+seconds,out center,out rotation);
                var dir=(Vector3)Maths.QInvRotateLF(rotation,(planet.star.uPosition-center).normalized);
                for (int i=0;i<receivers.Count;i++)
                {
                    var sample=receivers[i];
                    long request=sample.EnergyCap_Gamma_Req(dir.x,dir.y,dir.z,gain,efficiency);
                    if (request>0 && sample.capacityCurrentTick>0) return tick+seconds*60L;
                }
            }
            return 0;
        }

        // The native receiver produces its own cargo. Only switch the newly paid
        // building attached to this order, exactly as the generator window does.
        internal static bool SetMode(PlanetFactory factory,int entity,BuildPreview part)
        {
            if (entity <= 0 || entity >= factory.entityCursor || part == null || part.item.ID != Receiver ||
                !part.desc.gammaRayReceiver || part.desc.powerProductId != Item || !GameMain.history.ItemUnlocked(Item)) return false;
            var e = factory.entityPool[entity];
            var power = factory.powerSystem;
            if (e.id != entity || e.protoId != Receiver || e.powerGenId <= 0 || e.powerGenId >= power.genCursor ||
                (part.lpos - e.pos).sqrMagnitude > 0.05f) return false;
            var g = power.genPool[e.powerGenId];
            if (g.id != e.powerGenId || g.entityId != entity || !g.gamma || g.productId != 0 && g.productId != Item) return false;
            power.genPool[e.powerGenId].productId = Item;
            return true;
        }

        internal static BuildPreview[] Plan(Player worker,SurfaceOutlet[] known,out Vector3 stand,out long generation)
        {
            stand=worker.position;
            generation=0;
            var history = GameMain.history;
            var site = worker.planetData;
            var receiver = LDB.items.Select(Receiver);
            var belt = LDB.items.dataArray.Where(p=>p!=null && p.prefabDesc!=null && p.prefabDesc.isBelt &&
                history.ItemUnlocked(p.ID)).OrderBy(p=>p.Grade).FirstOrDefault();
            if (receiver == null || belt == null || !history.ItemUnlocked(Receiver) || !history.ItemUnlocked(Item) ||
                receiver.prefabDesc.portPoses == null || receiver.prefabDesc.powerProductId != Item) return null;
            var supply = new SurfaceSupply(site,history,known);
            Vector3 origin = worker.position;
            var frame = Maths.SphericalRotation(origin,0);
            float reach = worker.mecha.buildArea - 2;
            var options = new List<Vector3>();
            for (float r=8;r<reach;r+=6)
                for (int i=0;i<16;i++)
                {
                    float angle=i*Mathf.PI/8;
                    var pos=site.aux.Snap(origin+frame*new Vector3(r*Mathf.Cos(angle),0,r*Mathf.Sin(angle)),true);
                    if ((pos-origin).sqrMagnitude < reach*reach) options.Add(pos);
                }
            var sphere=site.factory.dysonSphere;
            if(sphere==null || sphere.energyGenCurrentTick<=0 || site.sunDistance<=0) return null;
            var sky=new StellarExposure.Orbit(site,GameMain.gameTick,(float)sphere.grossRadius,
                1-history.solarEnergyLossRate,true,sphere.energyGenCurrentTick);
            foreach(var sample in sky.Globe()) options.Add(site.aux.Snap(sample.Point,true));
            // Compare delivered energy, not latitude. A walk and eventual collection both
            // cost time. Break ties in favour of nearby fed workshops.
            var ranked=options.Distinct().Select(p=>sky.At(p)).Where(s=>s.Score>0)
                .OrderByDescending(s=>(s.Score*0.7+s.Profile.Opening*0.75) /
                    (1+Math.Max(0,(s.Point-origin).magnitude-reach)/(Math.Max(1,worker.mecha.walkSpeed)*240)))
                .ThenBy(s=>(s.Point-origin).sqrMagnitude);
            foreach (var forecast in ranked)
            {
                var pos=forecast.Point;
                Vector3 ground;
                var rot=Maths.SphericalRotation(pos,0);
                if(!SurfaceGround.TryDry(site,pos,out ground) || !SurfaceGround.FacilityFits(site,receiver.prefabDesc,pos,rot)) continue;
                var part = new BuildPreview {item=receiver,desc=receiver.prefabDesc,lpos=pos,lpos2=pos,
                    lrot=rot,lrot2=rot,parameters=new int[0],condition=EBuildCondition.Ok};
                var parts = new List<BuildPreview> {part};
                Vector3 worksite=origin;
                if ((pos-origin).sqrMagnitude>=(reach-2)*(reach-2) &&
                    !StationPlacement.TryApproach(site,origin,pos,receiver.prefabDesc,out worksite)) continue;
                if (!supply.AddReceiverBelt(part,belt,new BeltSurfaceGrid(site,pos),worksite,reach,parts)) continue;
                var proposed = parts.ToArray();
                if (!ConstructionClearance.Fits(site.factory,proposed) ||
                    !ConstructionWorksite.CanBuild(worksite,proposed,reach)) continue;
                stand=worksite;
                generation=forecast.Profile.Mean;
                return proposed;
            }
            return null;
        }
    }

    internal sealed partial class DysonResearch
    {
        private bool launchForScience;
        private long sciencePowerSince, sciencePowerPeak;
        private AutoBuilder receiverBuilder;
        private BuildPreview pendingReceiver;
        private long receiverCheck;

        private bool HasDysonPower()
        {
            var sphere = game.dysonSpheres[star.index];
            return sphere != null && sphere.energyGenCurrentTick > 0;
        }

        private bool CanStartScienceLaunch()
        {
            return growingLayer != null && growingLayer.nodeCount > 0 &&
                growingLayer.dysonSphere.GetLayer(growingLayer.id) == growingLayer &&
                history.ItemUnlocked(2312) && history.ItemUnlocked(1503);
        }

        private bool SciencePowerReady()
        {
            if (!HasDysonPower()) return false;
            long power = game.dysonSpheres[star.index].energyGenCurrentTick;
            if (power > sciencePowerPeak)
            {
                sciencePowerPeak = power;
                sciencePowerSince = GameMain.gameTick;
            }
            return power >= launch.AvailableSciencePower() || GameMain.gameTick - sciencePowerSince >= 10800;
        }

        private void StartScienceLaunch()
        {
            if (preparation != null) { preparation.Dispose(); preparation = null; }
            // A single arriving rocket yields very little power. Price the
            // stock already paid for, including recoverable warehouse inputs.
            launch = DysonLaunch.ForScience(growingLayer, supplies, foreignOreDemand);
            sciencePowerSince = sciencePowerPeak = 0;
            launchForScience = true;
            Status = "백색 큐브 · 광자 생산용 다이슨 발전 시작";
        }

        // The first stress upgrade can already be funded from storage. Keep
        // the worker ready for deliveries and the paid first launch instead
        // of consuming its construction kit on unrelated workshop projects.
        private bool FirstLaunchProvisioned()
        {
            if (!missionFirst || active.ID != DysonForecast.StressTech || history.dysonNodeLatitude > 0 ||
                HasDysonPower() || PhysicalStock(1503) == 0 || PhysicalStock(2312) == 0 ||
                PhysicalStock(PhotonSupply.Receiver) == 0 || PhysicalStock(2310) == 0) return false;
            return active.Items != null && active.Items.All(item => MissingItems(active,item) <= ResearchStock(item) &&
                PhysicalStock(item) >= ResearchSupply.DeliveryBatch);
        }

        private bool NeedPhotons()
        {
            if (!history.TechUnlocked(1507) || history.TechUnlocked(DysonForecast.MissionTech)) return false;
            var tech=LDB.techs.Select(DysonForecast.MissionTech);
            if (tech==null || tech.Items==null || Array.IndexOf(tech.Items,PhotonSupply.White)<0) return false;
            long white = MissingItems(tech,PhotonSupply.White)-ResearchStock(PhotonSupply.White);
            return white>PhysicalStock(PhotonSupply.Antimatter)+PhysicalStock(PhotonSupply.Item);
        }

        private bool EnsurePhotonProduction(SurfaceOutlet[] known,long tick)
        {
            // Once a swarm expires, a stale rated belt cannot demonstrate that
            // power is available. Still accept real incoming cargo.
            bool powered = HasDysonPower();
            if (known.Any(o=>(o.ItemId==PhotonSupply.Item || o.ItemId==PhotonSupply.Antimatter) && o.PerMinute>0 &&
                (powered || o.HasCargo(player.factory))) || powered && MatrixSupply(PhotonSupply.White,known)>0) return false;
            if (!powered)
            {
                if (CanStartScienceLaunch()) StartScienceLaunch();
                else
                {
                    nextTick = tick + 300;
                    Status = "백색 큐브 · 광자 생산에 필요한 다이슨 구조물과 수직 발사대 연구 확인 중";
                }
                return true;
            }
            var power = player.factory.powerSystem;
            int count = 0;
            for(int i=1;i<power.genCursor;i++)
            {
                var g=power.genPool[i];
                if (g.id!=i || !g.gamma || g.productId!=PhotonSupply.Item) continue;
                count++;
                if (g.capacityCurrentTick>0 && g.entityId>0 && g.entityId<player.factory.entityCursor &&
                    FactorySurvey.PhotonRate(player.factory,g.entityId)>0) return false;
            }
            if (count > 0 && tick >= receiverCheck)
            {
                long daylight = PhotonSupply.NextPhotonWindow(player.factory, tick);
                if (daylight > tick)
                {
                    receiverCheck = daylight + 900;
                    nextTick = Math.Min(daylight, tick + 300);
                    Status = "백색 큐브 · 기존 광선 수신기 일조 대기";
                    return true;
                }
            }
            if (tick < receiverCheck || count >= 3)
            {
                nextTick = tick+300;
                Status = "광선 수신기 · 임계 광자 생산 및 출력 확인 중";
                return true;
            }
            receiverCheck = tick+7200;
            Vector3 stand; long generation;
            var layout=PhotonSupply.Plan(player,known,out stand,out generation);
            if(RemoteIndustry.Current!=null && expedition==null)
            {
                var remaining=MissingItems(LDB.techs.Select(DysonForecast.MissionTech),PhotonSupply.White)
                    -ResearchStock(PhotonSupply.White)-PhysicalStock(PhotonSupply.Antimatter)-PhysicalStock(PhotonSupply.Item);
                expedition=RemoteIndustry.Current.NextLight(home,known,generation,remaining);
                if(expedition!=null) {Status=expedition.Status;return true;}
            }
            if (layout==null)
            {
                Status = "광선 수신기와 출력 벨트를 설치할 빈 땅을 다시 찾습니다.";
                return true;
            }
            pendingReceiver=layout[0];
            receiverBuilder = new AutoBuilder(layout,stand,"백색 큐브 · 임계 광자 생산 라인 · 예상 평균 "+
                (generation*0.00006).ToString("0.#")+" MW",known,1,
                stockItem:PhotonSupply.Item);
            Status = receiverBuilder.Status;
            return true;
        }

        private void AdvanceReceiver()
        {
            try
            {
                receiverBuilder.Tick();
                Status = receiverBuilder.Status;
                if (!receiverBuilder.Complete) return;
                int entity = receiverBuilder.GetBuiltEntity(pendingReceiver);
                if (!PhotonSupply.SetMode(player.factory,entity,pendingReceiver))
                    Status = "광선 수신기의 광자 생산 모드를 확인할 수 없습니다.";
                FactoryStock.Changed(player.factory);
            }
            catch (ProductionSiteUnavailable problem)
            {
                labRecovery=ConstructionRecovery.RetireProject(game,receiverBuilder.ConstructionWork);
                Status = "광선 수신기 재계획 · " + problem.Message;
            }
            receiverBuilder.Dispose();
            receiverBuilder=null;
            pendingReceiver=null;
            receiverCheck = GameMain.gameTick+7200;
        }
    }
}
