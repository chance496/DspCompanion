using System;
using System.Reflection;
using System.Threading;
using HarmonyLib;
using UnityEngine;

namespace DspLayoutPlanner
{
    // PlanetFactory.Init keeps veins and buildings, but releases the copy
    // used to generate an unvisited planet. Borrow a terrain-only copy while
    // quoting a footprint. Never run PlanetData.Load or leave a scene behind.
    internal sealed class RemoteTerrain : IDisposable
    {
        private PlanetData copy, world;
        private Preparation pending;
        private bool generatedVeins;

        // This is the same detached input that the game's planet scan thread
        // uses. Never register a factory, read inventory or attach a world on
        // the pool thread. A cancelled job owns only its disposable copy.
        private sealed class Preparation
        {
            private PlanetData input;
            internal readonly bool Full;
            private Exception failure;
            private bool abandoned;
            internal volatile bool Finished;
            internal Preparation(PlanetData source,bool full)
            {
                Full=full;
                input=PlanetData.GetUnloadedCopy(source);
                if(!ThreadPool.QueueUserWorkItem(Generate))
                {
                    PlanetData.ReleaseCopy(input);
                    throw new ProductionSiteUnavailable("원격 지형 계산을 다시 예약합니다.");
                }
            }
            private void Generate(object state)
            {
                try
                {
                    if(Full) input.RegenerateRawDataImmediately();
                    else input.RegenerateRawDataTerrainOnlyImmediately();
                }
                catch(Exception error) { failure=error; }
                lock(this)
                {
                    if(abandoned) PlanetData.ReleaseCopy(input);
                    Finished=true;
                }
            }
            internal PlanetData Take()
            {
                if(!Finished || abandoned) throw new InvalidOperationException();
                var result=input;
                input=null;
                if(failure==null) return result;
                PlanetData.ReleaseCopy(result);
                throw new ProductionSiteUnavailable("원격 지형 재조사 · "+failure.Message);
            }
            internal void Cancel()
            {
                lock(this)
                {
                    if(Finished) PlanetData.ReleaseCopy(input);
                    abandoned=true;
                }
            }
        }

        internal bool Prepare(PlanetData planet,bool worker)
        {
            if(world!=planet) Dispose();
            if(!worker && planet.data!=null && planet.aux!=null) return true;
            if(!Idle(planet)) return false;
            if(copy!=null) return true;
            if(pending==null)
            {
                world=planet;
                pending=new Preparation(planet,!worker && planet.factory==null && !planet.loaded);
                return false;
            }
            if(!pending.Finished) return false;
            var ready=pending;
            pending=null;
            copy=ready.Take();
            generatedVeins=ready.Full;
            UseFoundations(planet);
            return true;
        }

        private void UseFoundations(PlanetData planet)
        {
            if(planet.modData!=null && copy.modData!=planet.modData)
                copy.modData=copy.data.InitModData(planet.modData);
        }

        // GetOrCreateFactory -> Init creates a temporary planet and then
        // frees its raw data. Give it its own header over the prepared arrays.
        // Free() releases references on that header only. No flags or scene
        // objects on the real planet need to change.
        [ThreadStatic] private static PlanetData factoryInput;
        [HarmonyPatch(typeof(PlanetData),"RegenerateRawDataImmediately")]
        internal static class RawPatch
        {
            private static readonly MethodInfo CloneHeader=typeof(object).GetMethod("MemberwiseClone",
                BindingFlags.NonPublic|BindingFlags.Instance);
            internal static bool Prefix(PlanetData __instance)
            {
                var source=factoryInput;
                if(source==null || __instance==source || __instance.id!=source.id ||
                   __instance.star!=source.star || __instance.seed!=source.seed ||
                   __instance.precision!=source.precision || __instance.algoId!=source.algoId ||
                   __instance.factory!=null || __instance.data!=null || __instance.loaded ||
                   source.star==null || source.star.galaxy==null || source.data==null ||
                   source.star.galaxy.PlanetById(source.id)==__instance || CloneHeader==null) return true;
                factoryInput=null;
                // If reflection is unavailable, let DSP generate the untouched copy.
                PlanetRawData header;
                try { header=(PlanetRawData)CloneHeader.Invoke(source.data,null); }
                catch(Exception ex) { Companion.HookFailure("terrain copy",ex); return true; }
                __instance.data=header;
                __instance.modData=source.modData;
                __instance.veinGroups=source.veinGroups;
                return false;
            }
        }
        internal PlanetFactory OpenFactory(GameData game, PlanetData planet)
        {
            if(planet.factory!=null || planet.loaded || planet!=world || !generatedVeins || copy==null ||
               copy.data==null || factoryInput!=null) return game.GetOrCreateFactory(planet);
            factoryInput=copy;
            try { return game.GetOrCreateFactory(planet); }
            finally { factoryInput=null; }
        }

        internal static bool Idle(PlanetData planet)
        {
            return planet!=null && planet!=GameMain.localPlanet && planet.type!=EPlanetType.Gas &&
                !planet.scanning && !planet.loading && !planet.factoryLoading && !planet.factoryLoaded &&
                planet.physics==null;
        }

        // A visitor can land on the supplier while the worker remains at
        // home. Use the visitor's already-loaded terrain strictly in place.
        internal static bool Available(PlanetData planet)
        {
            if (Idle(planet)) return true;
            return planet!=null && planet!=AutomationActor.Planet && planet==GameMain.localPlanet &&
                planet.type!=EPlanetType.Gas && !planet.scanning && !planet.loading && !planet.factoryLoading &&
                planet.loaded && planet.factoryLoaded && planet.physics!=null && planet.factory!=null &&
                planet.data!=null && planet.aux!=null && GameMain.mainPlayer!=null &&
                GameMain.mainPlayer.planetData==planet;
        }

        internal static bool CanPlace(PlanetData planet,Vector3 position,int item)
        {
            if (!Available(planet)) return false;
            if (planet!=GameMain.localPlanet) return true;
            var desc=LDB.items.Select(item).prefabDesc;
            float radius=desc.isBelt ? 1.5f : 2f;
            var shapes=desc.buildColliders;
            int count=shapes==null ? 0 : shapes.Length;
            for(int i=0;i<Math.Max(1,count);i++)
            {
                var box=count==0 ? desc.buildCollider : shapes[i];
                float x=Math.Abs(box.pos.x)+box.ext.x;
                float z=Math.Abs(box.pos.z)+box.ext.z;
                radius=Math.Max(radius,1.5f+(float)Math.Sqrt(x*x+z*z));
            }
            return (GameMain.mainPlayer.position-position).sqrMagnitude>radius*radius;
        }

        internal PlanetData View(PlanetData planet)
        {
            if (!Idle(planet)) throw new ProductionSiteUnavailable("대상 행성의 장면 전환이 끝나면 재개합니다.");
            if (world!=planet || copy==null)
            {
                Dispose();
                var sample=PlanetData.GetUnloadedCopy(planet);
                try { sample.RegenerateRawDataTerrainOnlyImmediately(); }
                catch { PlanetData.ReleaseCopy(sample); throw; }
                world=planet;
                copy=sample;
                UseFoundations(planet);
            }
            return copy;
        }

        internal void With(PlanetData planet, Action operation)
        {
            if (!Available(planet)) throw new ProductionSiteUnavailable("대상 행성의 장면 전환이 끝나면 재개합니다.");
            if (planet.data!=null && planet.aux!=null) { operation(); return; }
            View(planet);
            var data=planet.data;
            var aux=planet.aux;
            try
            {
                planet.data=copy.data;
                planet.aux=copy.aux;
                operation();
            }
            finally
            {
                planet.aux=aux;
                planet.data=data;
            }
        }

        public void Dispose()
        {
            if(pending!=null) pending.Cancel();
            pending=null;
            generatedVeins=false;
            if (copy!=null) PlanetData.ReleaseCopy(copy);
            copy=world=null;
        }
    }
}
