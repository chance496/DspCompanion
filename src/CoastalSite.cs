using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace DspLayoutPlanner
{
    // The pads, the neighbouring cut and the assembly line share one worksite.
    // Reserve all material first. Never level the world to search for a layout.
    internal sealed class CoastalSite
    {
        internal FoundationWork[] Strokes;
        internal int Tiles { get { return Strokes.Sum(s=>s.Tiles); } }
        internal bool Within(Vector3 from,float reach)
        {
            return Strokes.All(s=>(s.Center-from).sqrMagnitude<=reach*reach);
        }

        internal static CoastalSite Survey(PlanetFactory f,GameHistoryData history,Vector3[] targets,long soil,float reach)
        {
            if(f==null || f.platformSystem==null || f.planet.waterItemId!=1000 || !history.foundationUnlocked ||
                targets.Length==0 || targets.Length>128 || reach<5) return null;
            var world=f.planet;
            var raw=world.data;
            if(raw==null || world.aux==null) return null;
            var wet=targets.Where(p=>raw.QueryModifiedHeight(p.normalized)<=world.radius+world.waterHeight).ToArray();
            if(wet.Length==0) return null;
            Vector3 mid=wet.Aggregate(Vector3.zero,(a,p)=>a+p.normalized).normalized*(world.realRadius+.2f);
            float extent=wet.Max(v=>(mid-v).magnitude);
            if(extent>7) return null;
            FoundationWork pad=null;
            for(int brush=Math.Max(1,(int)(extent*1.1f));brush<=8;brush++)
            {
                var p=FoundationWork.Quote(f,history,mid,brush);
                if(p!=null && p.Dries(wet)) { pad=p; break; }
            }
            if(pad==null) return null;
            if(pad.Net<=soil) return new CoastalSite{Strokes=new[]{pad}};
            var rot=Maths.SphericalRotation(mid,0);
            var options=new List<Vector3>();
            float reachCut=Math.Min(26f,reach*.72f);
            for(int i=0;i<32;i++)
            {
                float angle=i*2.399963f, distance=reachCut*Mathf.Sqrt((i+1)/32f);
                var pos=(mid+rot*new Vector3(Mathf.Sin(angle),0,Mathf.Cos(angle))*distance).normalized;
                if(raw.QueryModifiedHeight(pos)>world.realRadius+.35f) options.Add(pos*(world.realRadius+.2f));
            }
            FoundationWork cut=null;
            foreach(var pos in options.OrderByDescending(p=>raw.QueryModifiedHeight(p.normalized)).Take(5))
            {
                for(int brush=1;brush<=6 && (cut==null || brush*brush<cut.Tiles);brush++)
                {
                    var candidate=FoundationWork.Quote(f,history,pos,brush);
                    if(candidate==null || (long)pad.Net+candidate.Net>soil || !pad.Separate(candidate)) continue;
                    cut=candidate; break;
                }
            }
            return cut==null ? null : new CoastalSite{Strokes=new[]{cut,pad}};
        }
        internal bool Supports(PlanetData world,BuildPreview[] parts)
        {
            var raw=Strokes.Last().Preview();
            foreach(var part in parts)
            {
                if(part.desc.isInserter || part.desc.isBelt && part.lpos.magnitude>world.realRadius+.5f) continue;
                if(!RemoteMineSite.SupportsGround(world,raw,part.desc,part.lpos,part.lrot)) return false;
            }
            return true;
        }
    }

    internal sealed partial class AutoBuilder
    {
        private CoastalSite coast;
        private int coastalStep;
        private bool coastAnnounced;

        private bool SupportPoint(Vector3 pos,List<Vector3> wet)
        {
            Vector3 ground;
            if(TryDryGround(pos,out ground)) return true;
            if(wet==null || planet.data==null || planet.data.QueryModifiedHeight(pos.normalized)>planet.radius+planet.waterHeight) return false;
            wet.Add(pos);
            return true;
        }

        private bool FootFits(PrefabDesc desc,Vector3 pos,List<Vector3> wet)
        {
            Vector3 ground;
            if(TryDryGround(pos,out ground)) return !SurfaceGround.Sunk(planet,desc,ground);
            return SupportPoint(pos,wet);
        }

        private bool PrepareCoast(long tick)
        {
            var work=coast.Strokes[coastalStep];
            if(!coast.Within(player.position,player.mecha.buildArea-.5f))
            {
                walk=SurfaceWalk.Begin(player,standingPoint,p=>coast.Within(p,player.mecha.buildArea-.5f),work.Center);
                Status=summary+"\n매립과 건설을 함께 할 수 있는 지점으로 이동 중";
                return true;
            }
            if(!coastAnnounced)
            {
                Status=summary+"\n"+LayoutPlanner.ItemName(productId)+" 공장 부지 확보 · "+
                    (work.Net<0?"평탄화로 모래 확보":"해안 매립")+" · 토대 "+work.Tiles+"개 사용 예정";
                coastAnnounced=true;
                nextTick=tick+60;
                return true;
            }
            var parts=steps.SelectMany(group=>group).ToArray();
            var pool=GameMain.statistics.production.factoryStatPool;
            var stat=factory.index>=0 && factory.index<pool.Length ? pool[factory.index] : null;
            if(stat==null || !LandingGround.Fits(factory,parts) ||
                player.package.GetItemCount(FoundationWork.Item)<coast.Strokes.Skip(coastalStep).Sum(s=>s.Tiles) ||
                !work.TryApply(player,stat.consumeRegister))
                throw new ProductionSiteUnavailable("토대·모래 또는 매립 예정지 변경으로 공장 위치를 다시 확인합니다.");
            if(++coastalStep>=coast.Strokes.Length)
            {
                coast=null;
                bill.Remove(FoundationWork.Item);
                if(stockBill!=null) stockBill.Remove(FoundationWork.Item);
                Status=summary+"\n해안 매립 완료 · 지면과 공장 간격 재확인 중";
                pendingClearance=parts;
            }
            coastAnnounced=false;
            nextTick=tick+6;
            return true;
        }
    }
}
