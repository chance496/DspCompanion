using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;

namespace DspLayoutPlanner
{
    // Exactly one native brush stroke. Preview scratch belongs to the player's
    // active tool, so neither a quote nor a commit may replace its contents.
    internal sealed class FoundationWork
    {
        internal const int Item=1131;
        private static readonly FieldInfo Scratch=typeof(PlanetFactory).GetField("tmp_levelChanges",
            BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public);
        private PlanetFactory factory;
        private Vector3 target;
        private int size,fill,cut;
        private float radius;
        private Dictionary<int,int> changes;
        internal Vector3 Center;
        internal int Tiles,Net;
        internal int[] Indices;

        private static bool Open(PlanetFactory f,Vector3 center,float radius)
        {
            float room=radius+5f;
            float distance=room*room;
            for(int i=1;i<f.entityCursor;i++)
                if(f.entityPool[i].id==i && (center-f.entityPool[i].pos).sqrMagnitude<distance) return false;
            for(int i=1;i<f.prebuildCursor;i++)
                if(f.prebuildPool[i].id==i && (center-f.prebuildPool[i].pos).sqrMagnitude<distance) return false;
            for(int i=1;i<f.veinCursor;i++)
                if(f.veinPool[i].id==i && (center-f.veinPool[i].pos).sqrMagnitude<distance) return false;
            for(int i=1;i<f.vegeCursor;i++)
                if(f.vegePool[i].id==i && (center-f.vegePool[i].pos).sqrMagnitude<distance) return false;
            return true;
        }

        internal static FoundationWork Quote(PlanetFactory f,GameHistoryData history,Vector3 point,int brush)
        {
            if(f==null || f.platformSystem==null || history==null || !history.foundationUnlocked ||
                brush<1 || brush>10 || point.sqrMagnitude<1 || Scratch==null) return null;
            var world=f.planet;
            if(world==null || world.waterItemId!=1000 || world.data==null || world.aux==null ||
                world.data.modData==null || (world.modData!=null && world.modData!=world.data.modData)) return null;
            var platform=f.platformSystem;
            platform.EnsureReformData();
            var points=new Vector3[brush*brush];
            var indices=Enumerable.Repeat(-1,points.Length).ToArray();
            Vector3 center;
            int tiles=world.aux.ReformSnapExceptDisableCircle(point,brush,1,0,Vector3.zero,0,points,indices,platform,out center);
            if(tiles<=0 || indices.Any(i=>i<0 || i>=platform.maxReformCount || platform.IsReformBanned(i))) return null;
            var fresh=indices.Where(i=>!platform.IsTerrainReformed(platform.GetReformType(i))).Distinct().ToArray();
            float radius=.990946f*brush;
            if(fresh.Length!=tiles || !Open(f,center,radius)) return null;
            var pending=Scratch.GetValue(f);
            var work=new FoundationWork {factory=f,Center=center,Tiles=tiles,Indices=fresh,target=point,size=brush,radius=radius};
            try
            {
                Scratch.SetValue(f,null);
                f.ComputeFlattenTerrainReform(points,center,radius,tiles,ref work.fill,ref work.cut,3f,1f);
                work.changes=(Dictionary<int,int>)Scratch.GetValue(f);
                work.Net=work.fill-work.cut;
                if(work.changes==null || work.changes.Count==0) return null;
                return work;
            }
            finally { Scratch.SetValue(f,pending); }
        }

        // Matches the raw vertex portion of FlattenTerrainReform. A planet
        // without scene objects has no meshes, colliders or vegetation effects.
        private void Raise(PlanetData world,PlanetRawData data)
        {
            int plane=Mathf.RoundToInt((Center.magnitude-.2f-world.realRadius)/1.3333333f);
            int floor=plane*133+(short)(world.realRadius*100+20)-60;
            foreach(var entry in changes)
            {
                int i=entry.Key;
                if(entry.Value<=0) continue;
                if(world.levelized)
                {
                    if(data.heightData[i]<floor) continue;
                    if(data.GetModLevel(i)<3) data.SetModPlane(i,plane);
                }
                data.AddModLevel(i,entry.Value);
            }
        }

        internal bool Separate(FoundationWork other)
        {
            return !Indices.Intersect(other.Indices).Any() && !changes.Keys.Any(other.changes.ContainsKey);
        }

        private static readonly MethodInfo CloneRaw=typeof(object).GetMethod("MemberwiseClone",
            BindingFlags.NonPublic|BindingFlags.Instance);
        internal PlanetRawData Preview()
        {
            var world=factory.planet;
            var copy=(PlanetRawData)CloneRaw.Invoke(world.data,null);
            copy.modData=(byte[])copy.modData.Clone();
            Raise(world,copy);
            return copy;
        }

        internal bool Dries(Vector3[] targets)
        {
            var world=factory.planet;
            var copy=Preview();
            return targets.All(p=>copy.QueryModifiedHeight(p.normalized)>world.radius+world.waterHeight+.05f);
        }

        internal bool TryApply(Player worker,int[] consumption)
        {
            var world=factory.planet;
            if(worker==null || worker.mecha==null || worker.planetData==null || worker.planetData.id!=world.id ||
                worker.planetData.factory!=factory || world.factory!=factory ||
                (worker.position-Center).sqrMagnitude>worker.mecha.buildArea*worker.mecha.buildArea ||
                consumption==null || consumption.Length<=Item || worker.package.GetItemCount(Item)<Tiles) return false;
            bool local=world==GameMain.localPlanet;
            if(local ? (!world.loaded || world.physics==null) : world.loaded) return false;
            var current=Quote(factory,GameMain.history,target,size);
            if(current==null || current.fill!=fill || current.cut!=cut || !Indices.SequenceEqual(current.Indices)) return false;
            int id=Item,count=Tiles,inc;
            worker.package.TakeTailItems(ref id,ref count,out inc,false);
            double multi=inc>0 ? 1+Cargo.incTableMilli[Math.Min(10,inc/Tiles)] : 1;
            int soil=(int)(fill/multi)-(int)(cut*multi);
            if(count!=Tiles || worker.sandCount<soil)
            {
                int restored;
                if(count>0) worker.package.AddItemStacked(Item,count,inc,out restored);
                return false;
            }
            if(local)
            {
                var pending=Scratch.GetValue(factory);
                try
                {
                    Scratch.SetValue(factory,current.changes);
                    factory.FlattenTerrainReform(Center,radius,size,false,true,3f);
                }
                finally { Scratch.SetValue(factory,pending); }
            }
            else
            {
                current.Raise(world,world.data);
                world.modData=world.data.modData;
                PlanetAlgorithm.CalcLandPercent(world);
            }
            var platform=factory.platformSystem;
            foreach(int i in Indices)
            {
                platform.SetReformType(i,1);
                platform.SetReformColor(i,0);
            }
            worker.SetSandCount(worker.sandCount-soil,(ESandSource)0);
            consumption[Item]+=Tiles;
            if(GameMain.gameScenario!=null && Tiles>0) GameMain.gameScenario.NotifyOnBuild(world.id,Item,0);
            GameMain.history.MarkItemBuilt(Item,Tiles);
            if(local) factory.RefreshPlantersAfterReform();
            ConstructionClearance.Release(factory);
            FactoryStock.Changed(factory);
            return true;
        }
    }
}
