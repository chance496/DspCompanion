using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace DspLayoutPlanner
{
    // The deposits and mining arc are fixed, the available pads are not.
    // This is a soft cost map. Every committed placement still passes the
    // existing live terrain, reachability, socket and collider checks.
    internal sealed class MiningDistrict
    {
        private sealed class Patch
        {
            internal int Group;
            internal MinerSite[] Pads;
            internal long Checked;
            internal int Miners, Entities;
        }

        private readonly Dictionary<int,List<Patch>> sectors=new Dictionary<int,List<Patch>>();
        private readonly PlanetFactory factory;
        private readonly PrefabDesc desc;
        private readonly int cursor;
        private static readonly ConditionalWeakTable<PlanetFactory,MiningDistrict> maps=
            new ConditionalWeakTable<PlanetFactory,MiningDistrict>();

        private static int Cell(float p) { return Mathf.FloorToInt(p/32f); }
        private static int Key(int x,int y,int z) { return (x*256+y)*256+z; }

        private MiningDistrict(PlanetFactory f)
        {
            factory=f;
            cursor=f.veinCursor;
            var proto=LDB.items.Select(2301);
            desc=proto==null?null:proto.prefabDesc;
            if(desc==null) return;
            var groups=new Dictionary<int,Patch>();
            for(int i=1;i<cursor;i++)
            {
                var v=f.veinPool[i];
                if(v.id!=i || v.amount<=0 || v.type==EVeinType.Oil || v.groupIndex<=0) continue;
                Patch patch;
                if(!groups.TryGetValue(v.groupIndex,out patch))
                    groups.Add(v.groupIndex,patch=new Patch { Group=v.groupIndex });
                // Reach of the miner, its first output tile and neighbouring building.
                for(int x=Cell(v.pos.x-22);x<=Cell(v.pos.x+22);x++)
                for(int y=Cell(v.pos.y-22);y<=Cell(v.pos.y+22);y++)
                for(int z=Cell(v.pos.z-22);z<=Cell(v.pos.z+22);z++)
                {
                    int key=Key(x,y,z);
                    List<Patch> list;
                    if(!sectors.TryGetValue(key,out list)) sectors.Add(key,list=new List<Patch>());
                    if(!list.Contains(patch)) list.Add(patch);
                }
            }
        }

        internal static MiningDistrict In(PlanetFactory f)
        {
            if(!AutomationActor.IsCompanion || f==null || f.planet==null || f.planet.aux==null ||
               f.veinPool==null || f.veinCursor<=1 || f.veinCursor>f.veinPool.Length) return null;
            MiningDistrict prior;
            if(maps.TryGetValue(f,out prior) && prior.cursor==f.veinCursor) return prior;
            maps.Remove(f);
            return maps.GetValue(f,p=>new MiningDistrict(p));
        }

        private static Vector3 Exit(PrefabDesc miner,MinerSite site)
        {
            if(miner.portPoses==null || miner.portPoses.Length==0)
                return site.Position+site.Rotation.Forward()*4f;
            var port=miner.portPoses[0];
            return site.Position+site.Rotation*(port.position+port.forward*1.4f);
        }

        internal static MinerSite[] ReservePads(PlanetData world,PrefabDesc miner,VeinData[] deposits,int group,bool live)
        {
            var patch=deposits.Where(v=>v.groupIndex==group && v.id>0 && v.amount>0).ToArray();
            if(patch.Length==0) return new MinerSite[0];
            var origin=patch[0].pos;
            var grid=new BeltSurfaceGrid(world,origin);
            var index=new Dictionary<int,int>();
            for(int i=0;i<patch.Length;i++) index[patch[i].id]=i;
            var options=MiningPlacement.Survey(world,miner,deposits,grid,grid.Cell(origin),origin,
                patch[0].productId,1,1,1,1,new HashSet<int>(),origin,45)
                .Where(p=>p.Veins.All(index.ContainsKey))
                .OrderByDescending(p=>p.Veins.Length).ThenByDescending(p=>p.Reserve)
                .Where(p=>!live || SurfaceGround.FacilityFits(world,miner,p.Position,p.Rotation))
                .GroupBy(p=>p.Position).Select(g=>g.First()).Take(72).ToArray();
            var exits=Array.ConvertAll(options,p=>Exit(miner,p));
            var pads=Array.ConvertAll(options,p=>Array.ConvertAll(p.Veins,id=>index[id]));
            int[] planned=ProductionSimulation.MineCluster(pads,Array.ConvertAll(patch,v=>v.minerCount),
                (a,b)=>(options[a].Position-options[b].Position).sqrMagnitude>=100 &&
                    (options[a].Position-exits[b]).sqrMagnitude>=25 &&
                    (options[b].Position-exits[a]).sqrMagnitude>=25 &&
                    (exits[a]-exits[b]).sqrMagnitude>=4,4);
            return Array.ConvertAll(planned,i=>options[i]);
        }

        private MinerSite[] Pads(Patch area)
        {
            if(factory.veinPool==null) return new MinerSite[0];
            long tick=GameMain.gameTick;
            int miners=factory.factorySystem==null?0:factory.factorySystem.minerCursor;
            if(area.Pads==null || tick<area.Checked || area.Miners!=miners ||
               (factory.entityCursor!=area.Entities && tick-area.Checked>=600) || tick-area.Checked>=7200)
            {
                if(MuzzleClearance.WaitForGround(factory)) return area.Pads ?? new MinerSite[0];
                area.Pads=ReservePads(factory.planet,desc,factory.veinPool.Take(factory.veinCursor).ToArray(),area.Group,true);
                area.Checked=tick; area.Miners=miners; area.Entities=factory.entityCursor;
            }
            return area.Pads;
        }

        internal int Loss(Vector3 position,float radius,int[] mined=null)
        {
            List<Patch> local;
            if(!sectors.TryGetValue(Key(Cell(position.x),Cell(position.y),Cell(position.z)),out local)) return 0;
            int lost=0;
            float body=4.5f+radius, outlet=0.7f+radius;
            foreach(var patch in local)
            foreach(var site in Pads(patch))
            {
                if((position-site.Position).sqrMagnitude>=body*body &&
                   (position-Exit(desc,site)).sqrMagnitude>=outlet*outlet) continue;
                if(mined==null) lost+=site.Veins.Length;
                else foreach(int vein in site.Veins) if(Array.IndexOf(mined,vein)<0) ++lost;
            }
            return lost;
        }

        internal int Footprint(BuildPreview[] parts)
        {
            int lost=0;
            foreach(var p in parts)
            {
                if(p.desc.isInserter) continue;
                float range=p.desc.isBelt ? 0.4f : Mathf.Max(p.desc.buildCollider.ext.x,p.desc.buildCollider.ext.z);
                lost+=Loss(p.lpos,range,p.desc.veinMiner ? p.parameters : null);
                if(lost>64) return 64;
            }
            return lost;
        }
    }
}
