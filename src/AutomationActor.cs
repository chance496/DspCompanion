using System;

namespace DspLayoutPlanner
{
    // Only the planner consults this scope. The game's main player, input and
    // camera continue to belong to the human, including during factory events.
    internal struct AutomationActor : IDisposable
    {
        [ThreadStatic] private static Player executing;
        private readonly Player previous;
        internal static Player Current { get { return executing ?? GameMain.mainPlayer; } }
        internal static bool IsCompanion { get { return executing != null && executing != GameMain.mainPlayer; } }
        // DSP's local planet always belongs to the camera. A detached worker
        // has a private terrain view of the real factory it continues to run.
        internal static PlanetData Planet
        {
            get
            {
                if (IsCompanion && executing.planetData!=null && executing.planetData.factory!=null)
                    return executing.planetData.factory.planet;
                return GameMain.localPlanet;
            }
        }
        internal static StarData Star { get { return IsCompanion && Planet!=null ? Planet.star : GameMain.localStar; } }
        internal static bool Away
        {
            get
            {
                // Planet already falls back to the local planet outside a worker scope.
                var world=Planet;
                return world!=null && world!=GameMain.localPlanet;
            }
        }
        internal static Player ForGame(GameData game)
        {
            return executing != null && executing.controller.gameData == game ? executing : game.mainPlayer;
        }
        internal AutomationActor(Player actor)
        {
            previous = executing;
            executing = actor;
        }
        public void Dispose() { executing = previous; }
    }
}
