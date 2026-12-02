// AirNavDiagnostics.cs
// Names what cut a flying link, in the device log.
//
// WHY: "two patches of air grid on the same flat floor do not connect" was reported from
// the headset with nothing in the log to say why. The probe that rejected the link knows
// exactly which collider it overlapped — this collects those, groups them by collider, and
// prints a summary every couple of seconds instead of a line per failed probe (a fill can
// fail thousands of probes against perfectly legitimate walls).
//
// Only probes that SHOULD have succeeded on height alone are reported: the two gaps overlap
// by more than a flyer, so the only thing that can have refused the link is geometry in
// between. A wall between two rooms shows up here too — that is expected; an unexpected
// name (the player, a decoration, a marker, the floor itself) is the bug.

using System.Collections.Generic;
using System.Text;
using UnityEngine;

namespace VRMP.Navigation
{
    public static class AirNavDiagnostics
    {
        private struct Entry
        {
            public int Count;
            public Vector3 FirstAt;
            public string Path;
            public int Layer;
        }

        private static readonly Dictionary<int, Entry> _blocked = new();
        private static float _nextFlushAt;

        /// <summary>A link between two height-compatible gaps was refused by <paramref name="blocker"/>.</summary>
        public static void ReportBlocked(Vector3 at, Collider blocker)
        {
            int key = blocker != null ? blocker.GetInstanceID() : 0;

            if (_blocked.TryGetValue(key, out var e))
            {
                e.Count++;
                _blocked[key] = e;
                return;
            }

            _blocked[key] = new Entry
            {
                Count = 1,
                FirstAt = at,
                Path = blocker != null ? PathOf(blocker.transform) : "(band too short after subdivision)",
                Layer = blocker != null ? blocker.gameObject.layer : -1,
            };
        }

        /// <summary>Print and clear the summary. Rate-limited unless forced.</summary>
        public static void Flush(bool force = false)
        {
            if (_blocked.Count == 0) return;
            if (!force && Time.unscaledTime < _nextFlushAt) return;

            _nextFlushAt = Time.unscaledTime + 2f;

            var sb = new StringBuilder("[VRMP] AirNav: links refused by geometry —");
            foreach (var kv in _blocked)
            {
                var e = kv.Value;
                sb.Append($"\n  ×{e.Count} '{e.Path}' (layer {e.Layer}), first at {e.FirstAt:F2}");
            }

            Debug.Log(sb.ToString());
            _blocked.Clear();
        }

        private static string PathOf(Transform t)
        {
            var sb = new StringBuilder(t.name);
            for (var p = t.parent; p != null; p = p.parent) sb.Insert(0, p.name + "/");
            return sb.ToString();
        }
    }
}
