using System;
using System.IO;
using System.Globalization;
using UnityEngine;

namespace DspLayoutPlanner
{
    // Fixed event vocabulary. No text from orders, saves or exception messages.
    internal sealed class CompanionDiagnostics
    {
        private readonly string path;
        private long next, since;
        private int stock, target, planet, quantity;
        private CompanionGoal goal;
        private bool running, stalled, blocked, disabled;
        private Vector3 anchor;

        internal CompanionDiagnostics(string folder)
        {
            path = Path.Combine(folder,"companion-events.tsv");
        }

        internal void Record(long tick, Companion worker, string code, int item)
        {
            if (disabled) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                var file = new FileInfo(path);
                if (file.Exists && file.Length >= 262144)
                {
                    File.Copy(path,path+".previous",true);
                    File.WriteAllText(path,string.Empty);
                }
                File.AppendAllText(path,string.Format(CultureInfo.InvariantCulture,"{0}\t{1}\t{2}\t{3}\t{4}\n",
                    tick,worker.Goal,worker.Target,code,item));
            }
            catch (Exception) { disabled = true; }
        }

        internal void Sample(Companion worker,long tick)
        {
            if (disabled) return;
            try
            {
                if (worker.Support.Event != null)
                {
                    Record(tick,worker,worker.Support.Event,worker.Support.EventItem);
                    worker.Support.Event = null;
                }
                var p = worker.Body;
                if (!worker.Running || p == null || p.planetData != worker.World.localPlanet || worker.World.guideRunning ||
                    worker.World.mainPlayer.sailing || !worker.World.mainPlayer.isAlive)
                {
                    if (running && worker.Finished) Record(tick,worker,"finished",0);
                    running = false;
                    return;
                }
                bool reset = !running || planet != worker.Planet || goal != worker.Goal || target != worker.Target || quantity != worker.Quantity;
                if (!reset && tick < next) return;
                next = tick + 300;
                if (reset)
                {
                    planet = worker.Planet; goal = worker.Goal; target = worker.Target; quantity = worker.Quantity;
                    running = true; stalled = blocked = false;
                    Record(tick,worker,"start",0);
                }
                if (worker.Waiting)
                {
                    if (!blocked) Record(tick,worker,"waiting",worker.WaitingItem);
                    blocked = true;
                    since = tick;
                    return;
                }
                int stamp = worker.RemoteCompleted;
                var bag = p.package;
                unchecked
                {
                    for (int i=0;i<bag.size;i++)
                        stamp = (stamp*31+bag.grids[i].itemId)*31+bag.grids[i].count;
                    var history = worker.World.history;
                    if (history.currentTech > 0)
                        stamp = stamp*31+(int)history.TechState(history.currentTech).hashUploaded;
                }
                if (reset || blocked || stock != stamp || (p.position-anchor).sqrMagnitude > 16)
                {
                    if (blocked || stalled) Record(tick,worker,"resumed",0);
                    stalled = blocked = false;
                    since = tick; stock = stamp; anchor = p.position;
                }
                else if (!stalled && tick-since >= 10800)
                {
                    stalled = true;
                    Record(tick,worker,"stalled",0);
                }
            }
            catch (Exception) { disabled = true; }
        }
    }
}
