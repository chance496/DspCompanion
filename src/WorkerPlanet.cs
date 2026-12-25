using System;
using System.Reflection;

namespace DspLayoutPlanner
{
    // Player.factory checks planetData.factoryLoaded, even for a fully
    // simulated distant factory. Only the worker sees this private view.
    // The real world's loaded flags, physics and galaxy entry stay unchanged.
    internal sealed class WorkerPlanet : IDisposable
    {
        private static readonly MethodInfo SetPlanet=typeof(Player).GetProperty("planetData").GetSetMethod(true);
        private readonly RemoteTerrain terrain;
        private readonly PlanetData source, view;
        private readonly Player worker;
        private bool closed;

        internal WorkerPlanet(PlanetData planet,Player actor) : this(planet,actor,new RemoteTerrain()) {}

        internal WorkerPlanet(PlanetData planet,Player actor,RemoteTerrain prepared)
        {
            var game=GameMain.data;
            if (game==null || actor==null || actor==game.mainPlayer || planet==null || actor.planetId!=planet.id ||
                !RemoteTerrain.Idle(planet) || planet.factory==null || planet.factory.gameData!=game ||
                game.galaxy.PlanetById(planet.id)!=planet)
                throw new ProductionSiteUnavailable("동료의 작업 행성이 준비되지 않았습니다.");
            worker=actor;
            source=planet;
            terrain=prepared;
            view=terrain.View(planet);
            view.factory=source.factory;
            view.factoryIndex=source.factoryIndex;
            view.factoryLoaded=true;
            SetPlanet.Invoke(worker,new object[]{view});
        }

        internal void Run(Action operation)
        {
            if (closed || worker.planetData!=view || worker.factory!=source.factory || !RemoteTerrain.Idle(source))
                throw new ProductionSiteUnavailable("원격 행성의 공장 연결을 다시 확인합니다.");
            view.uPosition=source.uPosition;
            view.runtimeRotation=source.runtimeRotation;
            view.runtimeLocalSunDirection=source.runtimeLocalSunDirection;
            using (new AutomationActor(worker)) terrain.With(source,operation);
        }

        public void Dispose()
        {
            if (closed) return;
            closed=true;
            try
            {
                if (worker.planetData==view) SetPlanet.Invoke(worker,new object[]{source});
            }
            finally
            {
                view.factoryLoaded=false;
                view.factory=null;
                try { SurfaceGround.Invalidate(source.factory); }
                finally { terrain.Dispose(); }
            }
        }
    }
}
