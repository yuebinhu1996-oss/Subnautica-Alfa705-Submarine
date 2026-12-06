using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using UnityEngine.LowLevel;

namespace AlfaSubMod.Testing
{
    // Only installed while the automated walker is sampling the return to the bridge.
    internal sealed class WalkFrameProfile : IDisposable
    {
        private sealed class Clock
        {
            internal string Name;
            internal long Start, Total;
        }

        private sealed class TimingMarker { }
        private readonly List<Clock> clocks = new List<Clock>();
        private long begin;
        private int collections;
        private static WalkFrameProfile current;
        private readonly Dictionary<string,long> methods = new Dictionary<string,long>();
        internal readonly struct Scope : IDisposable
        {
            private readonly WalkFrameProfile profile;
            private readonly string method;
            private readonly long start;
            internal Scope(WalkFrameProfile profile, string method)
            {
                this.profile = profile;
                this.method = method;
                start = profile == null ? 0 : Stopwatch.GetTimestamp();
            }
            public void Dispose()
            {
                if (profile == null) return;
                profile.methods.TryGetValue(method, out long previous);
                profile.methods[method] = previous + Stopwatch.GetTimestamp() - start;
            }
        }
        internal static Scope Measure(string method) => new Scope(current, method);

        internal WalkFrameProfile()
        {
            current = this;
            PlayerLoop.SetPlayerLoop(Wrap(PlayerLoop.GetCurrentPlayerLoop()));
        }

        private PlayerLoopSystem Wrap(PlayerLoopSystem node)
        {
            var children = node.subSystemList;
            if (children == null) return node;
            var result = new List<PlayerLoopSystem>(children.Length * 3);
            foreach (var child in children)
            {
                if (child.subSystemList != null && child.subSystemList.Length > 0)
                    result.Add(Wrap(child));
                else
                {
                    var clock = new Clock { Name = child.type?.FullName ?? "native" };
                    clocks.Add(clock);
                    result.Add(new PlayerLoopSystem { type = typeof(TimingMarker),
                        updateDelegate = () => clock.Start = Stopwatch.GetTimestamp() });
                    result.Add(child);
                    result.Add(new PlayerLoopSystem { type = typeof(TimingMarker), updateDelegate = () =>
                    {
                        if (begin != 0 && clock.Start != 0)
                            clock.Total += Stopwatch.GetTimestamp() - Math.Max(begin, clock.Start);
                        clock.Start = 0;
                    } });
                }
            }
            node.subSystemList = result.ToArray();
            return node;
        }

        internal void Begin(long stamp)
        {
            methods.Clear();
            foreach (var c in clocks) c.Total = 0;
            collections = GC.CollectionCount(0);
            begin = stamp;
        }

        internal Dictionary<string, object> End(double elapsedMs)
        {
            long stop = Stopwatch.GetTimestamp();
            var result = new Dictionary<string, object>();
            foreach (var c in clocks)
                if (c.Start != 0) c.Total += stop - Math.Max(begin, c.Start);
            begin = 0;
            result["mod_methods_ms"] = methods.OrderByDescending(m => m.Value).Take(10).ToDictionary(m => m.Key, m => Math.Round(m.Value * 1000.0 / Stopwatch.Frequency, 2));
            result["gc0"] = GC.CollectionCount(0) - collections;
            double accounted = clocks.Sum(c => (double)c.Total) * 1000 / Stopwatch.Frequency;
            result["outside_markers_ms"] = Math.Round(elapsedMs - accounted, 2);
            foreach (var c in clocks.OrderByDescending(c => c.Total).Take(6))
                result[c.Name] = Math.Round(c.Total * 1000.0 / Stopwatch.Frequency, 2);
            return result;
        }

        private static PlayerLoopSystem RemoveMarkers(PlayerLoopSystem node)
        {
            if (node.subSystemList != null)
                node.subSystemList = node.subSystemList.Where(s => s.type != typeof(TimingMarker)).Select(RemoveMarkers).ToArray();
            return node;
        }

        public void Dispose() { current = null; PlayerLoop.SetPlayerLoop(RemoveMarkers(PlayerLoop.GetCurrentPlayerLoop())); }
    }
}
