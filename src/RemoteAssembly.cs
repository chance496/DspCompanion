using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

namespace DspLayoutPlanner
{
    // A mine, one local bar and a copper import share a terminal. Slots are
    // fixed so a restored order cannot appropriate an unrelated player's line.
    internal static class RemoteAssembly
    {
        internal const int Copper=1104, Import=2, Output=3;
        internal static int Primary(int product)
        {
            switch(product)
            {
                case 1302: return 1105;
                case 1301: return 1101;
                case 1202: return 1102;
                default: return 0;
            }
        }

        internal static bool CanUse(StationComponent port,int primary)
        {
            return port!=null && port.storage!=null && port.storage.Length>Output &&
                port.storage[1].itemId==primary && port.storage[1].remoteLogic==ELogisticStorage.Supply &&
                port.storage.Skip(Import).All(s=>s.itemId==0);
        }
    }

    internal sealed partial class RemoteIndustry
    {
        private readonly HashSet<int> assemblyOrders=new HashSet<int>();
        internal bool HasAssembly { get { return assemblyOrders.Count!=0; } }

        private IAutomaticConstruction NextAssembly(PlanetData home,SurfaceOutlet[] known)
        {
            if(!game.history.ItemUnlocked(2303)) return null;
            foreach(int product in assemblyOrders.OrderByDescending(id=>id))
            {
                var recipe=LDB.items.Select(product).maincraft;
                if(Deferred(product) || recipe==null || !game.history.RecipeUnlocked(recipe.ID) ||
                    StockedAtHome(home,product)) continue;
                int primary=RemoteAssembly.Primary(product);
                var site=Site(RemoteSmelter.SiteKey(primary));
                var planet=site.Planet==0 ? null : game.galaxy.PlanetById(site.Planet);
                if(planet==null || !site.Matches(planet.factory,true))
                {
                    if(worker.mecha.thrusterLevel<2 || game.history.universeObserveLevel<2 || !CanSparePort(home)) continue;
                    return Schedule(product,()=>RemoteProject.Processing(null,primary,known,true));
                }
                if(planet==home || home.star!=planet.star) continue;
                SurfaceGround.SiteState previous;
                if(blocked.TryGetValue(product,out previous) && previous.Matches(planet.factory)) continue;
                if(site.Mills.Count==0)
                    return Schedule(product,()=>RemoteProject.Processing(planet,primary,known,true));
                if(Exporter(home,primary)!=planet) continue;
                var port=RemoteOreStation.Lookup(planet.factory,site.Station);
                if(site.Assembly!=null)
                {
                    if(AssemblyExporter(home,product)!=planet) continue;
                    var receivers=home.factory.transport;
                    if(Enumerable.Range(1,receivers.stationCursor-1).Select(i=>receivers.stationPool[i])
                        .Any(s=>Owns(home,s) && (FreightNetwork.HasOutlet(s,product) || StationFeed.HasActive(s,product)))) continue;
                    if(StationSupply.CanStartRecurring(home.factory,product))
                        return Schedule(product,()=>StationSupply.Recurring(new MissingFactoryFeed(product,10000),known));
                    continue;
                }
                if(!RemoteAssembly.CanUse(port,primary)) continue;
                const int copper=RemoteAssembly.Copper;
                var exporter=Exporter(home,copper);
                if(exporter==null)
                {
                    var secondary=Site(copper);
                    var remote=secondary.Planet>0 ? game.galaxy.PlanetById(secondary.Planet) : null;
                    if(remote==planet || remote==home || secondary.Mills.Count>0) continue;
                    if(remote!=null && !secondary.Matches(remote.factory,true)) remote=null;
                    if(remote!=null && blocked.TryGetValue(copper,out previous) && previous.Matches(remote.factory)) continue;
                    if((remote==null || !secondary.Matches(remote.factory,true)) && !CanSparePort(home)) continue;
                    return Schedule(product,()=>RemoteProject.Processing(remote,copper,known,true,planet.id));
                }
                if(exporter==planet) continue;
                return Schedule(product,()=>RemoteProject.Processing(planet,product,known));
            }
            return null;
        }

        internal Mill AssemblyAt(StationComponent port)
        {
            if(port.storage.Length<=RemoteAssembly.Output || port.slots==null) return null;
            int product=port.storage[RemoteAssembly.Output].itemId;
            int primary=RemoteAssembly.Primary(product);
            Claim site;
            if(primary==0 || !assemblyOrders.Contains(product) || port.storage[1].itemId!=primary ||
                (site=FindStation(primary,port))==null ||
                site.Planet!=port.planetId || site.Station!=port.entityId || site.Assembly==null) return null;
            var line=site.Assembly;
            var world=game.galaxy.PlanetById(site.Planet);
            if(world==null || !site.Matches(world.factory,true) || !line.Processes(world.factory,product) ||
                line.Inlet>=port.slots.Length || line.SourcePort>=port.slots.Length || line.CopperPort>=port.slots.Length ||
                port.storage[2].itemId!=RemoteAssembly.Copper || port.storage[2].remoteLogic!=ELogisticStorage.Demand ||
                port.storage[3].remoteLogic!=ELogisticStorage.Supply ||
                port.storage[2].localLogic!=ELogisticStorage.None || port.storage[3].localLogic!=ELogisticStorage.None) return null;
            return line;
        }

        private PlanetData AssemblyExporter(PlanetData home,int product)
        {
            return Exporter(home,product);
        }

        private void WriteAssemblies(BinaryWriter writer)
        {
            writer.Write((byte)assemblyOrders.Count);
            foreach(int product in assemblyOrders.OrderBy(i=>i))
            {
                writer.Write(product);
                Claim site;
                var line=sites.TryGetValue(RemoteSmelter.SiteKey(RemoteAssembly.Primary(product)),out site)
                    ? site.Assembly : null;
                writer.Write(line==null?0:line.Entity);
                if(line==null) continue;
                writer.Write(line.Inlet); writer.Write(line.SourcePort); writer.Write(line.CopperPort);
                writer.Write(line.Position.x); writer.Write(line.Position.y); writer.Write(line.Position.z);
            }
        }

        private void ReadAssemblies(BinaryReader reader,HashSet<long> used, bool allowEmpty)
        {
            int count=reader.ReadByte();
            if(count<(allowEmpty ? 0 : 1) || count>3) throw new InvalidDataException("개척지 조립 주문 수를 확인하세요.");
            for(int i=0;i<count;i++)
            {
                int product=reader.ReadInt32(), entity=reader.ReadInt32();
                int primary=RemoteAssembly.Primary(product);
                if(primary==0 || !assemblyOrders.Add(product) || entity<0)
                    throw new InvalidDataException("개척지 조립 주문이 올바르지 않습니다.");
                if(entity==0) continue;
                var line=new Mill{Entity=entity, Inlet=reader.ReadInt32(), SourcePort=reader.ReadInt32(),
                    CopperPort=reader.ReadInt32(), Position=new Vector3(reader.ReadSingle(),reader.ReadSingle(),reader.ReadSingle())};
                var ports=new[]{line.Inlet,line.SourcePort,line.CopperPort};
                Claim site;
                if(!sites.TryGetValue(RemoteSmelter.SiteKey(primary),out site) || site.Station<=0 ||
                    site.Mills.Count==0 || site.Assembly!=null || ports.Any(p=>p<0 || p>=16) || ports.Distinct().Count()!=3 ||
                    site.Mills.Any(m=>ports.Contains(m.Inlet) || ports.Contains(m.SourcePort)) ||
                    !(line.Position.sqrMagnitude>1) || float.IsInfinity(line.Position.sqrMagnitude))
                    throw new InvalidDataException("개척지 조립 설비의 위치와 기지 포트를 확인하세요.");
                ClaimAsset(used,site.Planet,entity);
                site.Assembly=line;
            }
        }
    }
}
