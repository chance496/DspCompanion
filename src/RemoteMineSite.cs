using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace DspLayoutPlanner
{
    // All writes are made by the companion on the main thread between game
    // ticks. The game's off-world power and facility ticks produce the ore.
    internal sealed class RemoteMineSite
    {
        private const int Miner = 2301, Wind = 2203, Solar = 2205, Pole = 2201;
        private static readonly ConditionalWeakTable<PlanetFactory,Dictionary<int,Tuple<int,Vector3>>> commissioned =
            new ConditionalWeakTable<PlanetFactory,Dictionary<int,Tuple<int,Vector3>>>();
        private readonly PlanetFactory factory;
        private readonly BuildPreview machine;
        private readonly List<BuildPreview> powerParts = new List<BuildPreview>();
        internal int Item { get; private set; }
        internal int PlanetId { get { return factory.planet.id; } }
        internal Vector3 Position { get { return machine.lpos; } }
        internal int[] Veins { get { return (int[])machine.parameters.Clone(); } }
        internal int Entity { get; private set; }
        internal bool Shared;

        internal Dictionary<int,int> Bill
        {
            get
            {
                var bill = new Dictionary<int,int>();
                if (Entity == 0) bill[machine.item.ID] = 1;
                foreach (var parts in powerParts.GroupBy(p=>p.item.ID)) bill[parts.Key] = parts.Count();
                return bill;
            }
        }

        private RemoteMineSite(PlanetFactory f, int item, int entity, Vector3 position, Quaternion rotation, int[] veins)
        {
            factory = f;
            Item = item;
            Entity = entity;
            machine = Part(item==1116 ? 2306 : Miner, position, rotation);
            if(item==1116) veins=new int[0];
            machine.parameters = veins;
            machine.paramCount = veins.Length;
        }

        internal void SaveMine(BlockRecord r)
        {
            r.I=new[]{Item,Entity};
            if(Shared) r.Add("shared");
            var pieces=new[]{machine}.Concat(powerParts).ToArray();
            r.Bytes=ConstructionLedger.Write(new[]{AutoBuilder.BlockPlan(factory,pieces,Position,"mine")});
            if(Entity>0) r.Add("paid",Entity).Bytes=FactoryStock.Proof(factory,new[]{Entity});
        }
        internal static RemoteMineSite LoadMine(PlanetFactory f,BlockRecord r)
        {
            if(f==null || r==null || r.I.Length<2 || f.factorySystem==null)
                throw new System.IO.InvalidDataException("missing mine");
            var pieces=ConstructionLedger.Read(r.Bytes).Single().Parts;
            var p=pieces[0];
            if(r.I[1]>0 && (!FactoryStock.ValidProof(f,r.Get("paid")) || r.Get("paid").I.Length!=1 ||
                r.Get("paid").I[0]!=r.I[1] || f.entityPool[r.I[1]].minerId<=0))
                throw new System.IO.InvalidDataException("changed mine");
            var mine=new RemoteMineSite(f,r.I[0],r.I[1],p.lpos,p.lrot,p.parameters);
            mine.Shared=r.Get("shared")!=null;
            mine.powerParts.AddRange(pieces.Skip(1));
            return mine;
        }
        private static BuildPreview Part(int id, Vector3 pos, Quaternion rot)
        {
            var item = LDB.items.Select(id);
            return new BuildPreview { item=item, desc=item.prefabDesc, lpos=pos, lpos2=pos, lrot=rot, lrot2=rot };
        }

        private static bool Remote(PlanetFactory f)
        {
            var game = GameMain.data;
            if (!AutomationActor.IsCompanion || game == null || f == null || f.gameData != game ||
                f.index < 0 || f.index >= game.factoryCount || game.factories[f.index] != f) return false;
            return RemoteTerrain.Available(f.planet) && f.planet!=AutomationActor.Planet && f.planet.factory == f;
        }

        private static bool Terrain(PlanetFactory f)
        {
            return f.planet.data!=null && f.planet.aux!=null;
        }

        private static bool Available(PlanetFactory f, int item)
        {
            return (RemoteSmelter.BasicOre(item) || WarpPlan.Rare(item)) && Remote(f) && f.factorySystem != null && f.powerSystem != null &&
                f.gameData.history.ItemUnlocked(Miner) && (f.planet.windStrength>0 ?
                    f.gameData.history.ItemUnlocked(Wind) : f.planet.luminosity>0 &&
                    f.gameData.history.ItemUnlocked(Solar) && f.gameData.history.ItemUnlocked(Pole));
        }

        private static readonly ConditionalWeakTable<GameData,List<Tuple<int,Vector3,long>>> cleared =
            new ConditionalWeakTable<GameData,List<Tuple<int,Vector3,long>>>();

        internal static void Vacated(PlanetFactory f,int id,Vector3 at)
        {
            var cache=commissioned.GetOrCreateValue(f);
            foreach(int key in cache.Where(p=>p.Value.Item1==id).Select(p=>p.Key).ToArray()) cache.Remove(key);
            var list=cleared.GetOrCreateValue(f.gameData);
            list.RemoveAll(x=>x.Item3<=GameMain.gameTick);
            list.Add(Tuple.Create(f.planet.id,at,GameMain.gameTick+432000));
        }

        internal static bool Reserved(PlanetFactory f,Vector3 at)
        {
            if(EnemyGround.Active && (EnemyGround.Near(f,at,0) || CompanionConstruction.Unsafe(f,at))) return true;
            List<Tuple<int,Vector3,long>> list;
            return cleared.TryGetValue(f.gameData,out list) && list.Any(x=>x.Item1==f.planet.id &&
                x.Item3>GameMain.gameTick && (x.Item2-at).sqrMagnitude<144f);
        }

        internal static RemoteMineSite Survey(PlanetFactory remote, int item)
        {
            return SurveyForOrder(remote,item,false);
        }

        internal static RemoteMineSite SurveyForOrder(PlanetFactory remote,int item,bool fresh)
        {
            if (!Available(remote,item) || remote.veinPool==null) return null;
            // Another order may arrive after the first payment but before
            // the controller updates its persisted ownership record.
            Tuple<int,Vector3> mine;
            if (!fresh && (item==1003 || item==1004) && commissioned.GetOrCreateValue(remote).TryGetValue(item,out mine) &&
                mine.Item1>0 && mine.Item1<remote.entityCursor)
            {
                var known=remote.entityPool[mine.Item1];
                if(known.id==mine.Item1 && known.protoId==Miner && (known.pos-mine.Item2).sqrMagnitude<0.01f &&
                    known.minerId>0 && known.minerId<remote.factorySystem.minerCursor)
                {
                    var minerData=remote.factorySystem.minerPool[known.minerId];
                    var live=MiningPlacement.LiveTargets(remote,minerData.veins,minerData.veinCount,minerData.veins,minerData.veinCount);
                    if(live!=null && live.Length>0) return Existing(remote,item,mine.Item1);
                }
            }
            if (!Terrain(remote) || !MuzzleClearance.Ready(remote)) return null;
            var planet = remote.planet;
            var history = remote.gameData.history;
            var ore = remote.veinPool.Take(remote.veinCursor).Where(v=>v.id>0 && v.amount>0).ToArray();
            var unclaimed=ore.Where(v=>v.productId==item && v.minerCount==0 && !Reserved(remote,v.pos));
            // A branch should start at the richest still usable patch, not
            // at an isolated leftover next to a paid miner.
            if (fresh && remote.factorySystem.minerPool.Take(remote.factorySystem.minerCursor)
                .Any(m=>m.id>0 && m.productId==item))
                unclaimed=unclaimed.GroupBy(v=>v.groupIndex).OrderByDescending(g=>g.Count())
                    .ThenByDescending(g=>g.Sum(v=>(long)v.amount)).Take(1).SelectMany(g=>g);
            var first = unclaimed.OrderByDescending(v=>v.amount).FirstOrDefault();
            if (first.id<=0)
            {
                if(EnemyGround.Active && ore.Any(v=>v.productId==item && v.minerCount==0 && EnemyGround.SurveyEnemy(remote,v.pos)))
                    EnemyGround.NoSite(remote);
                return null;
            }
            var miner = LDB.items.Select(Miner).prefabDesc;
            var choices = MiningPlacement.BootstrapSites(planet,miner,ore,item,1,history.miningSpeedScale,
                history.miningCostRate,first.pos,36f,0f,1f).Select(c=>c.Site);
            // Late shaft kits pay for an entire station and flight. Rank
            // the full angular survey with the bootstrap locations before
            // committing that kit to the first small deposit.
            if (fresh && (item==1003 || item==1004) &&
                DysonResearch.StressShift(GameMain.gameTick,history.currentTech) &&
                RemoteIndustry.Current!=null && RemoteIndustry.Current.GreenReceipt>0)
                choices=choices.Concat(OtherAngles(planet,miner,ore,item));
            RemoteMineSite courier = null;
            foreach (var pass in new[]{choices,OtherAngles(planet,miner,ore,item)})
            foreach (var s in pass.OrderByDescending(o=>o.Veins.Length).ThenByDescending(o=>o.Reserve))
            {
                if (Reserved(remote,s.Position) || s.Veins.Any(id=>remote.veinPool[id].minerCount>0)) continue;
                var site = new RemoteMineSite(remote,item,0,s.Position,s.Rotation,s.Veins);
                if (!Dry(remote,site.machine) || !LandingGround.Fits(remote,new[]{site.machine}) || !site.PlanPower())
                    continue;
                // Leave the best accessible output for a later export belt.
                // A hand-carried trip still works on a landlocked deposit.
                if (RemoteOreStation.HasExit(remote,site.machine,site.powerParts)) return site;
                if (courier==null) courier=site;
            }
            if(EnemyGround.Active && courier==null && ore.Any(v=>v.productId==item && v.minerCount==0 && EnemyGround.SurveyEnemy(remote,v.pos)))
                EnemyGround.NoSite(remote);
            return courier;
        }

        // A partially exhausted patch may have no cardinal approach between
        // the old miner, its belt and the remaining veins. Only after the
        // normal survey fails, try angled miners at every unclaimed vein.
        private static IEnumerable<MinerSite> OtherAngles(PlanetData planet, PrefabDesc desc, VeinData[] ore, int item)
        {
            var tested=new HashSet<Tuple<Vector3,int>>();
            var feet=new GroundFootprint(desc);
            foreach(var vein in ore.Where(v=>v.productId==item && v.minerCount==0))
            {
                if(EnemyGround.Active && EnemyGround.Near(planet.factory,vein.pos,0)) continue;
                var nearby=ore.Where(v=>(v.pos-vein.pos).sqrMagnitude<24*24).ToArray();
                for(int yaw=0;yaw<360;yaw+=15)
                {
                    var direction=Maths.SphericalRotation(vein.pos,yaw).Forward();
                    for(int distance=6;distance<=9;distance++)
                    {
                        var pos=planet.aux.Snap(vein.pos+direction*distance,true);
                        if(!tested.Add(Tuple.Create(pos,yaw))) continue;
                        var rotation=Maths.SphericalRotation(pos,yaw);
                        if(feet.Overlaps(pos,rotation,nearby,nearby.Length)) continue;
                        var pose=new Pose(pos,rotation);
                        var covered=nearby.Where(v=>v.type!=EVeinType.Oil &&
                            MinerComponent.IsTargetVeinInRange(v.pos,pose,desc)).ToArray();
                        if(covered.Length==0 || covered.Any(v=>v.productId!=item || v.minerCount!=0)) continue;
                        yield return new MinerSite { Position=pos,Rotation=rotation,Yaw=yaw,
                            Veins=covered.Select(v=>v.id).ToArray(), Reserve=covered.Sum(v=>(long)v.amount) };
                    }
                }
            }
        }

        // The caller persists the companion's miner id. Never infer ownership
        // from the presence of a matching product on a player's planet.
        // Match the same land pads and intake depth as SurfaceSupply. A pump
        // extracts the planet's fluid, never a manufactured acid product.
        private static bool AcidShore(PlanetData p,PrefabDesc d,Vector3 point,Quaternion rot)
        {
            if(p.waterItemId!=1116 || d.waterTypes==null || !d.waterTypes.Contains(1116) ||
                d.landPoints==null || d.waterPoints==null || d.waterPoints.Length==0) return false;
            float surface=p.radius+p.waterHeight;
            foreach(var foot in d.landPoints)
            {
                var up=(point+rot*new Vector3(foot.x,0,foot.z)).normalized;
                if(p.data.QueryHeight(up)<=surface || p.data.QueryModifiedHeight(up)<=surface) return false;
            }
            foreach(var foot in d.waterPoints)
            {
                var up=(point+rot*new Vector3(foot.x,p.waterHeight,foot.z)).normalized;
                if(p.data.QueryHeight(up)>=surface-.27f || p.data.QueryModifiedHeight(up)>=surface-.27f) return false;
            }
            return true;
        }
        internal static IEnumerable<RemoteMineSite> AcidSites(PlanetFactory f)
        {
            if(!Available(f,1116) || !Terrain(f) || !GameMain.history.ItemUnlocked(2306)) yield break;
            var p=f.planet;
            var d=LDB.items.Select(2306).prefabDesc;
            for(int i=0;i<12000;i++)
            {
                if(i%8==0) yield return null;
                float y=1-(i+.5f)/6000, r=Mathf.Sqrt(1-y*y), a=i*2.399963f;
                var pos=p.aux.Snap(new Vector3(r*Mathf.Cos(a),y,r*Mathf.Sin(a))*p.realRadius,true);
                if(NaturalPower.Water(p,pos) || Reserved(f,pos)) continue;
                for(int j=0;j<360;j+=90)
                {
                    var rot=Maths.SphericalRotation(pos,j);
                    if(!AcidShore(p,d,pos,rot)) continue;
                    yield return null;
                    var site=new RemoteMineSite(f,1116,0,pos,rot,new int[0]);
                    if(!Dry(f,site.machine) || !ConstructionClearance.Fits(f,new[]{site.machine}) ||
                        !site.PlanPower() || !RemoteOreStation.HasExit(f,site.machine,site.powerParts)) continue;
                    yield return site;
                    yield break;
                }
            }
        }
        internal static RemoteMineSite Existing(PlanetFactory remote, int item, int entity)
        {
            if (!Available(remote,item) || entity<=0 || entity>=remote.entityCursor) return null;
            var e=remote.entityPool[entity];
            var sys=remote.factorySystem;
            if(item==1116)
            {
                var pump=new RemoteMineSite(remote,item,entity,e.pos,e.rot,new int[0]);
                return pump.Matches() && pump.PlanPower() ? pump : null;
            }
            if (e.id!=entity || e.protoId!=Miner || e.minerId<=0 || e.minerId>=sys.minerCursor) return null;
            var m=sys.minerPool[e.minerId];
            if (m.id!=e.minerId || m.entityId!=entity || m.type!=EMinerType.Vein ||
                m.productCount>0 && m.productId!=item) return null;
            var live=MiningPlacement.LiveTargets(remote,m.veins,m.veinCount,m.veins,m.veinCount);
            if (live==null || live.Length==0 || live.Any(id=>remote.veinPool[id].productId!=item)) return null;
            var site=new RemoteMineSite(remote,item,entity,e.pos,e.rot,live);
            return site.PlanPower() ? site : null;
        }

        // Physics belongs to the active planet. On an inactive world sample
        // the modified terrain under the model, including the outer feet of a
        // miner. Plants never block a building in the game. It removes them
        // and levels the ground at the next visit (LocalizeEntities).
        internal static bool Dry(PlanetFactory factory, BuildPreview part)
        {
            if (factory==null || part==null || part.desc==null || part.lpos.sqrMagnitude<1) return false;
            var planet=factory.planet;
            if (planet==null || !Terrain(factory)) return false;
            if(EnemyGround.Active && (planet!=AutomationActor.Planet && EnemyGround.Blocked(factory,part) || CompanionConstruction.Unsafe(factory,part)))
            {
                EnemyGround.Note(factory,"site","refused candidate");
                return false;
            }
            var position=part.lpos;
            if(!part.desc.isBelt && !part.desc.isInserter && !MuzzleClearance.Fits(factory,part.desc,position,part.lrot)) return false;
            if(!Supports(planet,part.desc,position,part.lrot)) return false;
            if(!PrefersLevel(planet)) return true;
            var footprint=new GroundFootprint(part.desc);
            float radius=footprint.Range;
            float limit=radius*radius;
            var across=part.lrot*Vector3.right;
            var along=part.lrot*Vector3.forward;
            foreach(int i in greenery.GetValue(factory,key=>new Plants()).Around(factory,position,radius))
            {
                if(factory.vegePool[i].id!=i) continue;
                var pos=factory.vegePool[i].pos;
                if((pos-position).sqrMagnitude>limit) continue;
                if(part.desc.isBelt || part.desc.isInserter)
                {
                    if((pos-position).sqrMagnitude<1f) return false;
                    continue;
                }
                // The circumscribed radius is only a broad phase. Check the
                // rotated feet with the same one-metre buffer as solid ore.
                var obstacle=new VeinData{id=i,pos=pos,amount=1};
                if(footprint.Overlaps(position,across,along,ref obstacle)) return false;
            }
            return true;
        }

        // A planet has tens of thousands of trees and stones, and one survey
        // asks for thousands of spots. Plants never move, so sort them into
        // cells once. A cleared plant fails its own id test in Dry.
        private sealed class Plants
        {
            private const float Cell=8;
            private readonly Dictionary<long,List<int>> cells=new Dictionary<long,List<int>>();
            private readonly List<int> near=new List<int>();
            private int cursor=-1,count;
            internal readonly PowerSites Power=new PowerSites();

            private static int Index(float v) { return Mathf.FloorToInt(v/Cell)+4096; }
            private static long Key(int x,int y,int z) { return ((long)x<<40)+((long)y<<20)+z; }

            internal List<int> Around(PlanetFactory f,Vector3 at,float radius)
            {
                if(cursor!=f.vegeCursor || f.vegeCount>count)
                {
                    cells.Clear();
                    cursor=f.vegeCursor;
                    for(int i=1;i<cursor;i++)
                    {
                        if(f.vegePool[i].id!=i) continue;
                        var p=f.vegePool[i].pos;
                        long key=Key(Index(p.x),Index(p.y),Index(p.z));
                        List<int> cell;
                        if(!cells.TryGetValue(key,out cell)) cells.Add(key,cell=new List<int>());
                        cell.Add(i);
                    }
                }
                count=f.vegeCount;
                near.Clear();
                float reach=radius+0.01f;
                int right=Index(at.x+reach),top=Index(at.y+reach),back=Index(at.z+reach);
                for(int x=Index(at.x-reach);x<=right;x++)
                for(int y=Index(at.y-reach);y<=top;y++)
                for(int z=Index(at.z-reach);z<=back;z++)
                {
                    List<int> cell;
                    if(cells.TryGetValue(Key(x,y,z),out cell)) near.AddRange(cell);
                }
                return near;
            }
        }
        private static readonly ConditionalWeakTable<PlanetFactory,Plants> greenery=
            new ConditionalWeakTable<PlanetFactory,Plants>();
        // Terrain answers of quotes that only compare prices. They stay valid
        // until something on the planet changes (PowerSites.Begin).
        internal static PowerSites Ground(PlanetFactory f)
        {
            return greenery.GetValue(f,key=>new Plants()).Power;
        }

        // Level ground without plants is a taste of the opening at home, where the companion walks and
        // hands parts over. The game levels any footprint, and a mine elsewhere is reached from the air.
        private static bool PrefersLevel(PlanetData planet)
        {
            var industry=RemoteIndustry.Current;
            return SurfaceGround.Level && planet==AutomationActor.Planet && (industry==null || industry.Campaign==null ||
                planet==null || planet.factory==null || industry.Campaign.Local(planet.factory));
        }

        internal static bool Supports(PlanetData planet,PrefabDesc desc,Vector3 position,Quaternion rotation)
        {
            return SupportsGround(planet,planet==null?null:planet.data,desc,position,rotation);
        }

        internal static bool SupportsGround(PlanetData planet,PlanetRawData raw,PrefabDesc desc,Vector3 position,Quaternion rotation)
        {
            if(planet==null || raw==null || desc==null || position.sqrMagnitude<1) return false;
            if(desc.geothermal) return NaturalPower.Submerged(planet,desc,position,rotation);
            float height=raw.QueryModifiedHeight(position.normalized);
            float water=planet.waterItemId==0 ? float.NegativeInfinity : planet.radius+planet.waterHeight+0.05f;
            // BuildTool_Click casts a ray from 3 m above every land point. The
            // ground must start below it and reach at least 0.3 m under the base
            // level. Slopes are fine because the game levels the footprint.
            bool level=PrefersLevel(planet);
            float low=planet.realRadius-(level ? 1.5f : 0.3f), high=planet.realRadius+(level ? 1.5f : 3f);
            if(NaturalPower.MayFloat(planet,desc))
                return height>0 && height<=high;
            if (!(height>water) || height<low || height>high) return false;
            if (desc.landPoints!=null)
            foreach(var foot in desc.landPoints)
            {
                var p=position+rotation*new Vector3(foot.x,0,foot.z);
                float h=raw.QueryModifiedHeight(p.normalized);
                if (!(h>water) || (level ? Math.Abs(h-height)>0.35f : h<low || h>high)) return false;
            }
            return true;
        }

        private bool PlanPower()
        {
            var grid=factory.powerSystem;
            var planet=factory.planet;
            bool solar=planet.windStrength<=0;
            int generator=solar ? Solar : Wind;
            var model=LDB.items.Select(generator).prefabDesc;
            // Size the panels for mean sunlight. Native generation still varies by tick.
            float strength=solar ? planet.luminosity*.45f : planet.windStrength;
            if(model==null || solar && !model.photovoltaic) return false;
            long output=(long)(model.genEnergyPerTick*strength);
            if(output<=0 || machine.desc.workEnergyPerTick<=0) return false;
            long required=machine.desc.workEnergyPerTick;
            var nodes=new List<Vector3>();
            if(Entity>0)
            {
                int pc=factory.entityPool[Entity].powerConId;
                if(pc<=0 || pc>=grid.consumerCursor || grid.consumerPool[pc].entityId!=Entity) return false;
                int net=grid.consumerPool[pc].networkId;
                if(net>0 && SurfacePower.Carries(factory,net,pc,Position)) return true;
                if(net>0)
                {
                    for(int i=1;i<grid.genCursor;i++)
                    {
                        var g=grid.genPool[i];
                            if(g.id!=i || g.networkId!=net || !(g.geothermal || (solar ? g.photovoltaic : g.wind))) continue;
                            nodes.Add(factory.entityPool[g.entityId].pos);
                            required-=(long)(g.genEnergyPerTick*(g.geothermal ? g.gthStrength*g.gthAffectStrength : strength));
                    }
                    if(solar || NaturalPower.Lava(planet))
                        for(int i=1;i<grid.nodeCursor;i++)
                        {
                            var node=grid.nodePool[i];
                            if(node.id==i && node.networkId==net && node.coverRadius>0)
                                nodes.Add(factory.entityPool[node.entityId].pos);
                        }
                    for(int i=1;i<grid.consumerCursor;i++)
                        if(i!=pc && grid.consumerPool[i].id==i && grid.consumerPool[i].networkId==net)
                            required+=grid.consumerPool[i].workEnergyPerTick;
                }
            }
            if (required<=0) return true;
            if (!Terrain(factory) || !MuzzleClearance.Ready(factory)) return false;
            var layout=new List<BuildPreview>();
            if(Entity==0) layout.Add(machine);
            if(!ExtendGrid(factory,Position,layout,required,nodes,null)) return false;
            powerParts.AddRange(layout.Where(p=>p.item.ID!=machine.item.ID));
            return true;
        }

        internal static bool ExtendGrid(PlanetFactory factory,Vector3 center,List<BuildPreview> layout,long required,
            List<Vector3> nodes,BuildPreview avoid,bool usePole=false)
        {
            return ExtendGridSteps(factory,center,layout,required,nodes,avoid,usePole).Any(done=>done);
        }

        // Reuse terrain tests only within one survey. Every alternative still
        // validates its own belts, buildings, power-node spacing and live obstacles.
        internal sealed class PowerSites
        {
            internal bool PackedGeneration;
            private readonly Dictionary<Vector3,bool> poles=new Dictionary<Vector3,bool>();
            private readonly Dictionary<Vector3,bool> generation=new Dictionary<Vector3,bool>();
            private SurfaceGround.SiteState state;
            private PlanetRawData data;
            private int source;
            internal void Begin(PlanetFactory f,int generator)
            {
                if(data==f.planet.data && source==generator && state.Matches(f)) return;
                poles.Clear(); generation.Clear();
                data=f.planet.data; source=generator;
                state=new SurfaceGround.SiteState(f);
            }
            internal bool Allows(PlanetFactory f,int id,BuildPreview part)
            {
                // Only terrain can be reused across ticks. An enemy refusal expires.
                if(EnemyGround.Active && (f.planet!=AutomationActor.Planet && EnemyGround.Blocked(f,part) || CompanionConstruction.Unsafe(f,part))) return false;
                var index=id==Pole ? poles : generation;
                bool result;
                if(!index.TryGetValue(part.lpos,out result)) index.Add(part.lpos,result=Dry(f,part));
                return result;
            }
        }

        internal static IEnumerable<bool> ExtendGridSteps(PlanetFactory factory,Vector3 center,
            List<BuildPreview> layout,long required,List<Vector3> nodes,BuildPreview avoid,bool usePole,PowerSites sites=null,
            int direction=0,float reach=0)
        {
            var planet=factory.planet;
            bool solar=planet.windStrength<=0;
            int generator=solar ? Solar : Wind;
            var model=LDB.items.Select(generator).prefabDesc;
            if(solar && (!factory.gameData.history.ItemUnlocked(Solar) || !factory.gameData.history.ItemUnlocked(Pole))) yield break;
            long output=(long)(model.genEnergyPerTick*(solar ? planet.luminosity*.45f : planet.windStrength));
            if(output<=0) yield break;
            // A turbine powers the miner directly. Panels have zero coverage
            // and need a Tesla tower within reach of the consumer.
            bool lava=(sites==null || !sites.PackedGeneration) && NaturalPower.Lava(planet) && factory.gameData.history.ItemUnlocked(NaturalPower.GeothermalPlant)
                && factory.gameData.history.ItemUnlocked(Pole);
            // Prefer packed generation over dismantling a colony kit to make a vent.
            if (lava && AutomationActor.IsCompanion && AutomationActor.Current.factory!=null &&
                layout.Any(part=>part.item.ID==Miner))
            {
                var bag=AutomationActor.Current.package;
                var industry=RemoteIndustry.Current;
                bool standalone=industry!=null && industry.Scaling && (industry.Campaign.Controller==null ||
                    !industry.Campaign.Controller.SupportsSpareMines);
                bool study=AutomationActor.Current.factory.factorySystem.labCount==0 &&
                    bag.GetItemCount(2901)>0 && bag.GetItemCount(2302)>0 && bag.GetItemCount(2303)>0;
                if ((standalone || study) && bag.GetItemCount(NaturalPower.GeothermalPlant)==0 &&
                    bag.GetItemCount(generator)*output>=required && (!(solar || usePole) || bag.GetItemCount(Pole)>0))
                    lava=false;
            }
            if(nodes.Count==0) nodes.Add(center);
            if(sites!=null) sites.Begin(factory,generator);
            var reserve=MuzzleClearance.PowerExtension(factory,layout.ToArray());
            for(int n=0; n<nodes.Count && required>0; n++)
            {
                var anchor=nodes[n];
                bool first=anchor==center;
                if(lava && !first)
                {
                    foreach(var vent in NaturalPower.Vents(planet,anchor))
                    {
                        if(reach>0 && (vent.lpos-center).sqrMagnitude>reach*reach ||
                            !Dry(factory,vent) || !reserve(vent)) continue;
                        layout.Add(vent);
                        nodes.Add(vent.lpos);
                        required-=NaturalPower.Geothermal(planet,vent.lpos,vent.lrot);
                        if(required<=0) break;
                    }
                    if(required<=0) break;
                }
                int id=first && (solar || usePole || lava) ? Pole : generator;
                float range=first ? LDB.items.Select(id).prefabDesc.powerCoverRadius : model.powerConnectDistance;
                if(range<=0) yield break;
                for(int a=0;a<(avoid!=null && first ? 72:24) && required>0;a++)
                {
                    if((a&3)==0) yield return false;
                    var dir=Maths.SphericalRotation(anchor,90+15*a+(first?direction:0)).Forward();
                    float ratio=a<24?0.83f:a<48?0.63f:0.48f;
                    var point=planet.aux.Snap(anchor+dir*(range*ratio),true);
                    if(reach>0 && (point-center).sqrMagnitude>reach*reach) continue;
                    if((point-anchor).sqrMagnitude>range*range || (point-center).sqrMagnitude<(avoid==null?25:9)) continue;
                    var part=Part(id,point,Maths.SphericalRotation(point,0));
                    if(avoid!=null)
                    {
                        // A passive exporter has no ships to charge. Leave
                        // it disconnected rather than consume the forge budget.
                        if((point-avoid.lpos).magnitude<part.desc.powerCoverRadius+0.2f) continue;
                        if(first && layout.Any(p=>p.desc.isPowerConsumer && ((point-p.lpos).magnitude>range-0.1f ||
                            p.desc.isInserter && (point-p.lpos2).magnitude>range-0.1f))) continue;
                    }
                    if(!(sites!=null ? sites.Allows(factory,id,part) : Dry(factory,part)) || !reserve(part)) continue;
                    layout.Add(part);
                    nodes.Add(point);
                    if(id==generator) required-=output;
                    if(first) break;
                }
            }
            if(required<=0) yield return true;
        }

        // Verify the actual native power network, including neighbours added
        // since survey. Quote a deficit before spending any additional gear.
        private bool Powered()
        {
            if(powerParts.Count>0) return false;
            if(!PlanPower())
            {
                if(!Terrain(factory)) return false;
                throw new ProductionSiteUnavailable("원격 채굴기의 전력망과 발전 부지를 다시 확인해야 합니다.");
            }
            return powerParts.Count==0;
        }

        internal void CheckGround()
        {
            if(Entity>0) EnemyGround.Note(factory,"skip","paid miner="+Entity+" unpaid power="+powerParts.Count);
            EnemyGround.Require(factory,Entity==0 ? new[]{machine}.Concat(powerParts).ToArray() : powerParts.ToArray());
        }

        // The four native sockets hold entity ids, not miner component ids.
        // Each contact consumes a full share even on a different export belt.
        internal static bool Scarce(PlanetData home,int ore,double target)
        {
            if(home==null || home.star==null || ore<1001 || ore>1004 || target<=0) return false;
            var types=OreExpedition.TypesFor(ore);
            var banks=new List<int>();
            foreach(var p in home.star.planets)
            {
                if(p==null || p==home || p.type==EPlanetType.Gas || !ImportOrder.PoweredWorld(p)) continue;
                var f=p.factory;
                if(f==null || f.veinPool==null)
                {
                    lock(p.veinGroupsLock)
                        if(p.runtimeVeinGroups!=null)
                            banks.AddRange(p.runtimeVeinGroups.Where(g=>g.amount>0 && types.Contains(g.type)).Select(g=>(int)g.count));
                    continue;
                }
                var ghosts=RemoteProject.PlannedVeins(f);
                banks.AddRange(f.veinPool.Take(f.veinCursor).Where(v=>v.id>0 && v.amount>0 && v.productId==ore &&
                    !ghosts.Contains(v.id) && !Reserved(f,v.pos) && (v.minerCount==0 ||
                    new[]{v.minerId0,v.minerId1,v.minerId2,v.minerId3}.All(i=>i==0 || !FactoryStock.Foreign(f,i))))
                    .GroupBy(v=>v.groupIndex).Select(g=>g.Count()));
            }
            int count=banks.OrderByDescending(n=>n).Take(3).Sum();
            return count>0 && count<60 && count*30d*GameMain.history.miningSpeedScale<target;
        }

        internal static bool Lasts(PlanetFactory f,VeinData v,int count)
        {
            var history=f.gameData.history;
            return count<=3 && (history.miningCostRate<=0 || f.gameData.gameDesc.isInfiniteResource ||
                v.amount>=240d*30*history.miningSpeedScale*history.miningCostRate*count);
        }

        internal static bool Shareable(PlanetFactory f,VeinData v,int ore)
        {
            return ShareAfter(f,v,ore,null);
        }

        internal static bool ShareAfter(PlanetFactory f,VeinData v,int ore,HashSet<int> removed)
        {
            if(v.id<=0 || v.amount<=0 || v.productId!=ore || v.minerCount<0 ||
                Reserved(f,v.pos)) return false;
            int moved=0;
            int count=0;
            foreach(int id in new[]{v.minerId0,v.minerId1,v.minerId2,v.minerId3})
            {
                if(id==0) continue;
                if(id<0 || id>=f.entityCursor || f.entityPool[id].id!=id || FactoryStock.Foreign(f,id)) return false;
                int i=f.entityPool[id].minerId;
                if(i<=0 || i>=f.factorySystem.minerCursor) return false;
                var m=f.factorySystem.minerPool[i];
                if(m.id!=i || m.entityId!=id || m.type!=EMinerType.Vein || m.veins==null ||
                    !m.veins.Take(m.veinCount).Contains(v.id)) return false;
                if(removed!=null && removed.Contains(id)) moved++;
                count++;
            }
            return count==v.minerCount && Lasts(f,v,count-moved+1);
        }

        internal static bool SharedTargets(PlanetFactory f,int[] ids,int ore)
        {
            return !RemoteProject.PlannedVeins(f).Overlaps(ids) && ids.All(id=>id>0 && id<f.veinCursor &&
                f.veinPool[id].id==id && Shareable(f,f.veinPool[id],ore));
        }

        internal bool Build(Player worker)
        {
            if(!Remote(factory) || worker!=AutomationActor.Current) return false;
            if(Entity>0 && !Matches()) throw new ProductionSiteUnavailable("원격 채굴기와 광맥 배정이 달라졌습니다.");
            if(Entity>0 && powerParts.Count==0) return Powered();
            if(!Terrain(factory) || !MuzzleClearance.Ready(factory)) return false;
            if(Bill.Any(p=>worker.package.GetItemCount(p.Key)<p.Value)) return false;
            var remaining=Entity==0 ? new[]{machine}.Concat(powerParts).ToArray() : powerParts.ToArray();
            if(EnemyGround.Active) CheckGround();
            if(Entity==0 && Item==1116 && !AcidShore(factory.planet,machine.desc,Position,machine.lrot))
                throw new ProductionSiteUnavailable("acid shore changed");
            if(remaining.Any(p=>!Dry(factory,p)) || Entity==0 && (Shared ?
                !SharedTargets(factory,machine.parameters,Item) : machine.parameters.Any(v=>v<=0 || v>=factory.veinCursor ||
                factory.veinPool[v].id!=v || factory.veinPool[v].amount<=0 || factory.veinPool[v].productId!=Item ||
                factory.veinPool[v].minerCount!=0)))
                throw new ProductionSiteUnavailable("원격 채굴 부지의 지형이나 광맥이 변경됐습니다.");
            ConstructionClearance.Require(factory,remaining);
            var part=remaining[0];
            // PlanetFactory.RefreshVeinMiningDisplay adds the targets AND
            // emits their rings on the active planet (CheckRemoteMineSite).
            // Build the filtered miner first, then bind its targets once.
            var ghost=new PrebuildData {protoId=(short)part.item.ID,modelIndex=(short)part.item.ModelIndex,
                pos=part.lpos,rot=part.lrot,rot2=Quaternion.identity,filterId=Entity==0 ? Item : 0};
            int id=Place(factory,worker,ghost);
            if(id<=0) return false;
            if(Entity==0)
            {
                Entity=id;
                BindVeins(factory,id,machine.parameters);
                if(!Matches()) throw new ProductionSiteUnavailable("원격 채굴기에서 계획한 광맥을 확인할 수 없습니다.");
                commissioned.GetOrCreateValue(factory)[Item]=Tuple.Create(Entity,Position);
            }
            else powerParts.RemoveAt(0);
            return Powered();
        }

        // Shared with construction on the companion's inactive home planet.
        // BuildFinally has created the component, power plug and product sign.
        // Validate the entire request before attaching the first deposit.
        internal static void BindVeins(PlanetFactory factory, int entity, int[] veins)
        {
            if(factory==null || factory.factorySystem==null || entity<=0 || entity>=factory.entityCursor)
                throw new ProductionSiteUnavailable("광맥을 연결할 채굴기를 찾을 수 없습니다.");
            var e=factory.entityPool[entity];
            var sys=factory.factorySystem;
            if(e.id!=entity || e.minerId<=0 || e.minerId>=sys.minerCursor)
                throw new ProductionSiteUnavailable("채굴기 건물과 설비의 연결을 확인할 수 없습니다.");
            var m=sys.minerPool[e.minerId];
            if(m.id!=e.minerId || m.entityId!=entity || m.veinCount!=0)
                throw new ProductionSiteUnavailable("원격 채굴기의 초기 광맥 배정을 확인할 수 없습니다.");
            // A water pump derives its product from planet.waterItemId.
            if(m.type==EMinerType.Water && (veins==null || veins.Length==0)) return;
            bool oil=m.type==EMinerType.Oil;
            var proto=LDB.items.Select(e.protoId);
            if(proto==null || proto.prefabDesc==null || proto.prefabDesc.isVeinCollector ||
                (!oil && m.type!=EMinerType.Vein) || veins==null || veins.Length==0 ||
                (oil && veins.Length!=1) || veins.Distinct().Count()!=veins.Length)
                throw new ProductionSiteUnavailable("채굴기 종류와 광맥 수가 맞지 않습니다.");
            var pose=new Pose(e.pos,e.rot);
            int product=0;
            foreach(int id in veins)
            {
                if(id<=0 || id>=factory.veinCursor) throw new ProductionSiteUnavailable("광맥 번호가 올바르지 않습니다.");
                var v=factory.veinPool[id];
                if(v.id!=id || v.amount<=0 || v.productId<=0 || (product!=0 && product!=v.productId) ||
                    oil!=(v.type==EVeinType.Oil) || v.minerCount>=4 ||
                    (oil ? v.minerCount!=0 || (v.pos-e.pos).sqrMagnitude>2.25f*2.25f :
                        !MinerComponent.IsTargetVeinInRange(v.pos,pose,proto.prefabDesc)))
                    throw new ProductionSiteUnavailable("채굴기 범위 안의 광맥 배정이 변경됐습니다.");
                product=v.productId;
            }
            m.InitVeinArray(veins.Length);
            Array.Copy(veins,m.veins,veins.Length);
            bool loaded=factory.planet==factory.gameData.localPlanet && factory.planet.factoryLoaded;
            foreach(int id in veins)
            {
                if(loaded) factory.RefreshVeinMiningDisplay(id,entity,0);
                else factory.veinPool[id].AddMiner(entity);
            }
            if(loaded) Debug.Log("Remote veins refreshed planet="+factory.planet.id+" miner="+entity);
            m.ArrangeVeinArray();
            m.GetMinimumVeinAmount(factory,factory.veinPool);
            if(!oil && !factory.gameData.gameDesc.isInfiniteResource) m.GetTotalVeinAmount(factory.veinPool);
            sys.minerPool[e.minerId]=m;
            factory.entitySignPool[entity].iconId0=(uint)product;
            factory.entitySignPool[entity].iconType=1;
        }

        // Companion-only mineral extensions to a verified raw export.
        // Each shaft has its own paid wind/solar circuit and input port.
        // The normal survey measures the sum of their real belt flows.
        internal sealed class Shaft
        {
            private RemoteMineSite mine;
            private StationComponent hub;
            private StationStore[] stores;
            private SlotData[] sockets;
            private BuildPreview[] run;
            private int[] built;
            private int port, count;
            private int[] targets;

            internal static Shaft Survey(PlanetFactory f,StationComponent station,int ore)
            {
                if (!Available(f,ore) || !Terrain(f) || !MuzzleClearance.Ready(f) ||
                    !f.gameData.history.ItemUnlocked(2001) || station==null || station.slots==null) return null;
                var dock=f.entityPool[station.entityId];
                var veins=f.veinPool.Take(f.veinCursor).Where(v=>v.id>0 && v.amount>0).ToArray();
                var poses=LDB.items.Select(dock.protoId).prefabDesc.portPoses;
                var belt=LDB.items.Select(2001);
                int examined=0;
                var choices=OtherAngles(f.planet,LDB.items.Select(Miner).prefabDesc,veins,ore)
                    .Where(o=>(o.Position-dock.pos).sqrMagnitude<76*76)
                    .OrderByDescending(o=>o.Veins.Length).ThenBy(o=>(o.Position-dock.pos).sqrMagnitude)
                    .ThenByDescending(o=>o.Reserve);
                foreach (var choice in choices)
                {
                    if(Reserved(f,choice.Position)) continue;
                    var miner=new RemoteMineSite(f,ore,0,choice.Position,choice.Rotation,choice.Veins);
                    if (!Dry(f,miner.machine) || !LandingGround.Fits(f,new[]{miner.machine}) ||
                        !miner.PlanPower() || miner.powerParts.Any(part=>(part.lpos-dock.pos).magnitude<
                            part.desc.powerCoverRadius+.2f)) continue;
                    if (++examined>40) break;
                    var grid=new BeltSurfaceGrid(f.planet,choice.Position,choice.Rotation.Forward(),true);
                    var pose=miner.machine.desc.portPoses[0];
                    BeltRouting.Cell start; int heading;
                    if (!grid.TryPort(choice.Position+choice.Rotation*pose.position,
                        choice.Rotation*pose.forward,out start,out heading)) continue;
                    var bodies=new[]{miner.machine}.Concat(miner.powerParts).ToArray();
                    var free=new Dictionary<BeltRouting.Cell,bool>();
                    Func<BeltRouting.Cell,bool> open=c=>{
                        bool ok;
                        if (!grid.Contains(c)) return false;
                        if (free.TryGetValue(c,out ok)) return ok;
                        var p=grid.World(c);
                        return free[c]=LandingGround.BeltFits(f,p+p.normalized*.4f,dock.id) &&
                            bodies.All(b=>c.Equals(start) && b==miner.machine || SurfaceSupply.OutsideFacility(p,b)) &&
                            Dry(f,new BuildPreview{lpos=p,desc=belt.prefabDesc});
                    };
                    if (!open(start)) continue;
                    foreach (int i in Enumerable.Range(0,Math.Min(poses.Length,station.slots.Length))
                        .Where(n=>SurfaceSupply.LocalInputFree(f,station,n))
                        .OrderBy(n=>(dock.pos+dock.rot*poses[n].position-choice.Position).sqrMagnitude))
                    {
                        var end=dock.pos+dock.rot*poses[i].position;
                        BeltRouting.Cell goal; int dir;
                        if (!grid.TryPort(end,dock.rot*poses[i].forward,out goal,out dir) || !open(goal)) continue;
                        var path=BeltRouting.FindSteps(start,heading,goal,dir^2,open,1800,grid.Neighbors,32)
                            .FirstOrDefault(route=>route!=null);
                        if (path==null || path.Length<2 || path.Length>64 || path.Distinct().Count()!=path.Length) continue;
                        var lane=SurfaceSupply.MakeBelt(belt,null,path,grid);
                        lane[0].input=miner.machine;
                        var tail=lane.Last();
                        tail.outputObjId=dock.id; tail.outputToSlot=i;
                        tail.lrot=tail.lrot2=Quaternion.LookRotation(Vector3.ProjectOnPlane(end-tail.lpos,
                            tail.lpos.normalized),tail.lpos.normalized);
                        if (!LandingGround.Fits(f,bodies.Concat(lane).ToArray())) continue;
                        return new Shaft { mine=miner, hub=station, stores=station.storage, sockets=station.slots,
                            run=lane, built=new int[lane.Length], port=i };
                    }
                }
                if(EnemyGround.Active && veins.Any(v=>v.productId==ore && v.minerCount==0 &&
                    (v.pos-dock.pos).sqrMagnitude<86*86 && EnemyGround.SurveyEnemy(f,v.pos)))
                    EnemyGround.NoSite(f);
                return null;
            }

            internal Dictionary<int,int> Bill
            {
                get
                {
                    var bill=mine.Bill;
                    if (count<run.Length) bill.Add(2001,run.Length-count);
                    return bill;
                }
            }

            internal void SaveOpening(BlockRecord r)
            {
                r.I=new[]{port,count};
                mine.SaveMine(r.Add("mine"));
                // The miner has a separate receipt and is not a member of this belt plan.
                var source=run[0].input;
                try
                {
                    if(count==0 && source==mine.machine) run[0].input=null;
                    r.Bytes=ConstructionLedger.Write(new[]{AutoBuilder.BlockPlan(mine.factory,run,mine.Position,"shaft")});
                }
                finally { run[0].input=source; }
                var tiles=r.Add("tiles",built.Take(count).ToArray());
                tiles.Bytes=FactoryStock.Proof(mine.factory,tiles.I);
            }
            internal static Shaft LoadOpening(PlanetFactory f,StationComponent h,BlockRecord r)
            {
                if(f==null || h==null || r==null || r.I.Length<2 || h.slots==null || r.I[0]<0 ||
                    r.I[0]>=h.slots.Length || !FactoryStock.ValidProof(f,r.Get("tiles")))
                    throw new System.IO.InvalidDataException("changed shaft");
                var mine=LoadMine(f,r.Get("mine"));
                var run=ConstructionLedger.Read(r.Bytes).Single().Parts;
                if(r.I[1]<0 || r.I[1]>run.Length || r.I[1]!=r.Get("tiles").I.Length || run.Length==0)
                    throw new System.IO.InvalidDataException("shaft length");
                if(r.I[1]==0 && run[0].inputObjId==0) run[0].input=mine.machine;
                var s=new Shaft {mine=mine,hub=h,stores=h.storage,sockets=h.slots,port=r.I[0],count=r.I[1],
                    built=new int[run.Length],run=run};
                r.Get("tiles").I.CopyTo(s.built,0);
                if(mine.Entity>0) s.targets=f.factorySystem.minerPool[f.entityPool[mine.Entity].minerId].veins;
                return s;
            }
            internal bool Removed(PlanetFactory f,int id)
            {
                if(mine.Entity==id) Vacated(f,id,mine.Position);
                return mine.Entity==id || Array.IndexOf(built,id)>=0;
            }
            internal int[] PaidTiles { get { return (int[])built.Clone(); } }
            internal void SaveShaft(BlockRecord r)
            {
                r.I=new[]{mine.Item,port,mine.Entity};
                r.Point("miner",mine.Position);
                var signed=r.Add("signed",new[]{mine.Entity}.Concat(built).ToArray());
                if(signed.I.All(i=>!FactoryStock.Foreign(mine.factory,i))) signed.Bytes=FactoryStock.Proof(mine.factory,signed.I);
            }
            internal static Shaft LoadShaft(PlanetFactory f,StationComponent h,BlockRecord r)
            {
                if(f==null || h==null || h.storage==null || h.storage.Length==0 || h.slots==null || r==null ||
                    r.I.Length<3 || r.I[1]<0 || r.I[1]>=h.slots.Length || f.factorySystem==null) return null;
                var signed=r.Get("signed");
                if(signed==null || signed.I.Length<2 || signed.I[0]!=r.I[2] ||
                    signed.I.Any(k=>k<=0 || k>=f.entityCursor || f.entityPool[k].id!=k) ||
                    f.entityPool[r.I[2]].minerId<=0) return null;
                bool verified=FactoryStock.ValidProof(f,signed);
                if(!verified)
                {
                    var pos=r.Get("miner");
                    if(pos==null || !((f.entityPool[r.I[2]].pos-pos.Point()).sqrMagnitude<.01f)) return null;
                }
                int id=r.I[2];
                var e=f.entityPool[id];
                var m=f.factorySystem.minerPool[e.minerId];
                var tiles=signed.I.Skip(1).ToArray();
                var s=new Shaft { mine=new RemoteMineSite(f,r.I[0],id,e.pos,e.rot,m.veins.Take(m.veinCount).ToArray()),
                    hub=h,stores=h.storage,sockets=h.slots,targets=m.veins,port=r.I[1],built=tiles,count=tiles.Length,
                    run=tiles.Select(k=>Part(2001,f.entityPool[k].pos,f.entityPool[k].rot)).ToArray() };
                if(s.PaidMiner(h,r.I[0])<=0) return null;
                if(verified) foreach(int paid in signed.I) FactoryStock.NoteBuilt(f,paid);
                return s;
            }
            private bool Same(StationComponent s,int item)
            {
                return hub==s && s.storage==stores && s.slots==sockets && item==mine.Item &&
                    RemoteOreStation.Lookup(mine.factory,s.entityId)==s && stores[0].itemId==item &&
                    stores[0].remoteLogic==ELogisticStorage.Supply && stores[0].localLogic==ELogisticStorage.None &&
                    stores.Skip(1).All(z=>z.itemId==0) && port<sockets.Length;
            }

            // No recognition by position alone, including on reload. Check
            // the same native ore list, every reciprocal link and every belt.
            private bool Prefix()
            {
                var f=mine.factory;
                if (mine.Entity<=0 || mine.Entity>=f.entityCursor) return false;
                var e=f.entityPool[mine.Entity];
                if (e.id!=mine.Entity || e.protoId!=Miner || (e.pos-mine.Position).sqrMagnitude>.01f ||
                    e.minerId<=0 || e.minerId>=f.factorySystem.minerCursor) return false;
                var m=f.factorySystem.minerPool[e.minerId];
                if (m.id!=e.minerId || m.entityId!=e.id || m.type!=EMinerType.Vein || m.veins!=targets ||
                    m.insertTarget!=(count==0 ? 0 : built[0]) || m.productCount>0 && m.productId!=mine.Item) return false;
                int from=e.id;
                for (int j=0;j<count;j++)
                {
                    int id=built[j];
                    if (id<=0 || id>=f.entityCursor) return false;
                    var part=f.entityPool[id];
                    if (part.id!=id || part.protoId!=2001 || part.beltId<=0 ||
                        part.beltId>=f.cargoTraffic.beltCursor || f.cargoTraffic.beltPool[part.beltId].entityId!=id ||
                        (part.pos-run[j].lpos).sqrMagnitude>.01f || !Link(f,from,id,1) ||
                        j>0 && !ConstructionRecovery.BeltConnected(f.cargoTraffic,f.entityPool[from].beltId,part.beltId))
                        return false;
                    for(int slot=2;slot<16;slot++)
                    {
                        bool output; int peer,k;
                        f.ReadObjectConn(id,slot,out output,out peer,out k);
                        if (peer!=0) return false;
                    }
                    from=id;
                }
                if (count==run.Length) return Link(f,from,hub.entityId,port) && sockets[port].dir==IODir.Input &&
                    sockets[port].beltId==f.entityPool[from].beltId;
                bool sends; int next,index;
                f.ReadObjectConn(from,0,out sends,out next,out index);
                return next==0;
            }
            private static bool Link(PlanetFactory f,int source,int sink,int inlet)
            {
                bool sends,reverse; int next,slot,back,port;
                f.ReadObjectConn(source,0,out sends,out next,out slot);
                f.ReadObjectConn(sink,inlet,out reverse,out back,out port);
                return sends && next==sink && slot==inlet && !reverse && back==source && port==0;
            }
            internal int PaidMiner(StationComponent station,int item)
            {
                return count==run.Length && hub==station && mine.Item==item && port<sockets.Length &&
                    sockets==station.slots && Prefix() ? mine.Entity : 0;
            }
            internal int Mask(StationComponent station,int item)
            {
                // Completed shafts remain inputs when the mine adds a furnace.
                // Dedicated validates all storage modes and mill receipts separately.
                return station!=null && stores!=null && stores.Length>0 && stores==station.storage &&
                    stores[0].itemId==item && stores[0].remoteLogic==ELogisticStorage.Supply &&
                    stores[0].localLogic==ELogisticStorage.None && PaidMiner(station,item)>0 ? 1<<port : 0;
            }
            internal void CheckGround()
            {
                mine.CheckGround();
                EnemyGround.Require(mine.factory,run.Skip(count).ToArray());
            }

            internal bool Build(Player actor)
            {
                var f=mine.factory;
                if (!Same(hub,mine.Item) || !SurfaceSupply.LocalInputFree(f,hub,port) ||
                    !Remote(f) || !Terrain(f) || actor!=AutomationActor.Current)
                    throw new ProductionSiteUnavailable("Remote ore berth changed");
                if (mine.Bill.Count!=0)
                {
                    mine.Build(actor);
                    if (mine.Entity>0 && targets==null)
                        targets=f.factorySystem.minerPool[f.entityPool[mine.Entity].minerId].veins;
                    return false;
                }
                if (!mine.Matches() || !Prefix()) throw new ProductionSiteUnavailable("Remote mine changed");
                int from=count==0 ? mine.Entity : built[count-1];
                var p=run[count];
                p.input=null; p.inputObjId=from;
                var remaining=run.Skip(count).ToArray();
                if (!Dry(f,p)) throw new ProductionSiteUnavailable("Remote belt site changed");
                ConstructionClearance.Require(f,remaining);
                var ghost=new PrebuildData {protoId=2001,modelIndex=(short)p.item.ModelIndex,
                    pos=p.lpos,rot=p.lrot,rot2=Quaternion.identity};
                int tile=Place(f,actor,ghost,id=>{
                    f.WriteObjectConn(id,1,false,from,0);
                    if (count+1==run.Length) f.WriteObjectConn(id,0,true,hub.entityId,port);
                });
                if (tile<=0) return false;
                FactoryStock.NoteBuilt(f,tile);
                built[count++]=tile;
                if (!Prefix()) throw new ProductionSiteUnavailable("Remote ore link missing");
                if (count!=run.Length) return false;
                Debug.Log("DSP Layout Planner site search: shaft receipt tick="+GameMain.gameTick+" planet="+f.planet.id+
                    " ore="+mine.Item+" gid="+hub.gid+" miner="+mine.Entity+" veins="+mine.Veins.Length+
                    " tiles="+count+" port="+port);
                return true;
            }
        }

        private bool Matches()
        {
            if(Entity<=0 || Entity>=factory.entityCursor) return false;
            var e=factory.entityPool[Entity];
            if(e.id!=Entity || e.protoId!=machine.item.ID || (e.pos-Position).sqrMagnitude>0.01f ||
                e.minerId<=0 || e.minerId>=factory.factorySystem.minerCursor) return false;
            var m=factory.factorySystem.minerPool[e.minerId];
            if(Item==1116) return factory.planet.waterItemId==1116 && m.id==e.minerId && m.entityId==Entity &&
                m.type==EMinerType.Water;
            if(m.id!=e.minerId || m.entityId!=Entity || m.type!=EMinerType.Vein) return false;
            var live=MiningPlacement.LiveTargets(factory,machine.parameters,machine.paramCount,m.veins,m.veinCount);
            return live!=null && live.Length>0 && live.All(v=>factory.veinPool[v].productId==Item);
        }

        internal int Collect(Player worker, int maximum)
        {
            if(maximum<=0 || worker!=AutomationActor.Current || !Remote(factory) || !Matches()) return 0;
            int id=factory.entityPool[Entity].minerId;
            if(factory.factorySystem.minerPool[id].insertTarget!=0) return 0;
            int count=Math.Min(maximum,ReactorFuel.Room(worker.package,LDB.items.Select(Item)));
            return AutoBuilder.TakeMinedProduct(worker,factory,id,Item,count);
        }

        // Quarantine uncertain direct installations for this factory. Even a
        // new preview must not debit the same site again after a native fault.
        internal static readonly ConditionalWeakTable<PlanetFactory,HashSet<Tuple<int,Vector3>>> unsettled =
            new ConditionalWeakTable<PlanetFactory,HashSet<Tuple<int,Vector3>>>();

        // A connection callback receives the signed prebuild object id. An
        // inserter must carry its selected endpoints through the entire call.
        // Capture the allocator's actual slot, including recycled ids. A remote
        // payment must never search the planet for a similar looking building.
        [ThreadStatic] private static PlanetFactory completing;
        [ThreadStatic] private static int allocated;
        private static readonly System.Reflection.FieldInfo freeIds=typeof(PlanetFactory).GetField("entityRecycle",
            System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic);
        // Without the allocation hook only the free list tells which number the next building gets.
        private static int NextId(PlanetFactory f)
        {
            int free=f.entityCursor-f.entityCount-1;
            if(free<=0) return f.entityCursor;
            var ids=freeIds==null ? null : freeIds.GetValue(f) as int[];
            return ids!=null && free<=ids.Length ? ids[free-1] : 0;
        }
        internal static void Allocated(PlanetFactory f,int id)
        {
            if(completing==f && allocated==0) allocated=id;
        }
        internal static int Place(PlanetFactory factory,Player worker,PrebuildData ghost,Action<int> link=null,
            BuildPreview arm=null)
        {
            bool orbital=ghost.protoId==ItemProto.stationCollectorId && RemoteGas.CanBuild(factory,ghost.pos);
            if(!orbital && (!Remote(factory) || !Terrain(factory)) || AutomationActor.Planet==null || worker!=AutomationActor.Current || !worker.isAlive ||
                worker.factory!=AutomationActor.Planet.factory || !factory.gameData.history.ItemUnlocked(ghost.protoId)) return 0;
            var item=LDB.items.Select(ghost.protoId);
            if(item==null || item.prefabDesc==null || item.ModelIndex!=ghost.modelIndex || ghost.itemRequired!=0 ||
                !(ghost.pos.sqrMagnitude>=1) || factory.prebuildPool==null || factory.prebuildCursor<=0 ||
                factory.prebuildCursor>factory.prebuildPool.Length)
                throw new ProductionSiteUnavailable("원격 건물 규격을 확인할 수 없습니다.");
            bool box=item.ID==2101 && item.prefabDesc.isStorage;
            if (item.prefabDesc.isLab || item.prefabDesc.isStorage && !box)
                throw new ProductionSiteUnavailable("적층 건물은 지지대를 확인한 뒤 설치합니다.");
            UnloadedConstruction.RequireAllocator(factory);
            var preview=arm ?? Part(ghost.protoId,ghost.pos,ghost.rot);
            SorterPlacement.RequireItem(factory,preview);
            if(box)
            {
                if(link!=null || arm!=null || ghost.paramCount!=0 || ghost.recipeId!=0 ||
                    !UnloadedConstruction.StackAllowed(factory,preview,1) || !Dry(factory,preview)) return 0;
                ConstructionClearance.Require(factory,new[]{preview});
            }
            if (item.prefabDesc.isInserter || arm!=null)
            {
                if (arm==null || link==null || !item.prefabDesc.isInserter || !SorterPlacement.Fresh(arm) ||
                    SorterPlacement.MayBeBuried(factory,arm) ||
                    !new SorterPlacement.ArmOrder(factory,arm).MatchesRequest(ghost))
                    throw new RejectedSorterSite(arm,"원격 분류기의 결제 내역을 확인할 수 없습니다.");
                ConstructionClearance.RequireCandidate(factory,new[]{arm});
            }
            if (!orbital && !RemoteTerrain.CanPlace(factory.planet,ghost.pos,item.ID)) return 0;
            if (worker.package.GetItemCount(item.ID)<1) return 0;
            // PlanetFactory copies the struct, retaining this one private array.
            // Even a request without parameters needs an allocation identity.
            ghost.parameters=ghost.parameters==null ? new int[0] : (int[])ghost.parameters.Clone();
            var sites=unsettled.GetOrCreateValue(factory);
            var key=Tuple.Create(item.ID,ghost.pos);
            if (!sites.Add(key)) throw new ProductionSiteUnavailable("원격 건설 결제 내역을 먼저 확인합니다.");
            int pending=0,entity=0;
            bool paid=false;
            try
            {
                bool confirmed=CompanionConstruction.Submit(factory,new[]{preview},delegate {
                    int inc;
                    if (worker.package.TakeItem(item.ID,1,out inc)!=1) return;
                    paid=true;
                    try
                    {
                        pending=factory.AddPrebuildDataWithComponents(ghost);
                    }
                    catch
                    {
                        pending=UnloadedConstruction.Published(factory,ghost);
                        if (pending>0) preview.objId=-pending;
                        // Even an empty scan cannot prove non-publication: a
                        // callback could have canceled and recycled the ID.
                        throw;
                    }
                    if (pending<=0)
                    {
                        // Native returns zero only before entering the allocator.
                        int extra;
                        paid=worker.package.AddItemStacked(item.ID,1,inc,out extra)!=1;
                        throw new ProductionSiteUnavailable("원격 건설 예약에 실패했습니다.");
                    }
                    preview.objId=-pending;
                    if (arm!=null) CompanionConstruction.CheckAllocation(factory,arm,ghost);
                    if (link!=null) link(-pending);
                });
                if (!paid) return 0;
                if (!confirmed) throw new InvalidOperationException("원격 분류기의 결제 또는 연결을 확인할 수 없습니다.");
                bool loaded=!orbital && factory.planet==factory.gameData.localPlanet && factory.planet.factoryLoaded;
                if(box && !UnloadedConstruction.StackAllowed(factory,preview,1,-pending))
                    throw new ProductionSiteUnavailable("mine fuel storage changed");
                var previous=completing;
                int prior=allocated;
                completing=factory;
                allocated=0;
                try
                {
                    int next=NextId(factory), count=factory.entityCount;
                    factory.BuildFinally(worker,pending,loaded,loaded);
                    entity=allocated==0 && factory.entityCount==count+1 ? next : allocated;
                }
                finally { completing=previous; allocated=prior; }
            }
            finally
            {
                if (!paid) sites.Remove(key);
                if (pending>0) ConstructionClearance.Changed(factory,-pending);
            }
            if(entity>0 && entity<factory.entityCursor)
            {
                var e=factory.entityPool[entity];
                if(e.id==entity && e.protoId==item.ID && (e.pos-ghost.pos).sqrMagnitude<=0.01f)
                {
                    ConstructionClearance.Changed(factory,entity);
                    sites.Remove(key);
                    // Direct off-world builds have no ChangedOwner job. Keep
                    // their paid ids in the same removal-aware ownership set.
                    if(AutomationActor.IsCompanion) FactoryStock.RemoteReceipt(factory,entity);
                    return entity;
                }
            }
            throw new ProductionSiteUnavailable("원격 건설 예약의 완공을 확인할 수 없습니다.");
        }
    }
}
