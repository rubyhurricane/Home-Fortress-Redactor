// GameRegistry.cs
// Who is on the board right now: the nexuses and the spawners.
//
// ⚠ REGISTRATION, NOT SEARCHING, AND NOT CACHED POSITIONS.
//
// A nexus and a spawner are ordinary placed BLOCKS. They carry Draggable and Selectable
// like any other, which means the player can pick one up and move it, or delete it, in
// the middle of a running wave. Two tempting shortcuts are both wrong here:
//
//   FindObjectsByType every frame — correct, but it is a full scene scan and every agent
//   would pay for it on every repath.
//
//   Caching the position at spawn — cheap, but an agent would keep walking to where the
//   nexus USED to be, which reads as broken pathfinding rather than as a stale cache.
//
// So: objects add themselves in OnEnable and remove themselves in OnDisable, and callers
// read transform.position fresh each time they need it. Destroying a block runs OnDisable,
// so deletion is handled by the same mechanism, with nothing to keep in sync.
//
// NOT GameContext. That holds ONE instance per service type, and the whole point here is
// that there may be several spawners and more than one nexus.

using System.Collections.Generic;
using UnityEngine;

namespace VRMP.Game
{
    public static class GameRegistry
    {
        private static readonly List<Nexus> _nexuses = new();
        private static readonly List<Spawner> _spawners = new();

        public static IReadOnlyList<Nexus> Nexuses => _nexuses;
        public static IReadOnlyList<Spawner> Spawners => _spawners;

        // Statics survive a scene load in the Editor's play-mode-without-domain-reload,
        // so a stale entry from the previous run would otherwise be a destroyed object
        // that every caller has to null-check.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset()
        {
            _nexuses.Clear();
            _spawners.Clear();
            _fields.Clear();
        }

        public static void Register(Nexus n)
        {
            if (n != null && !_nexuses.Contains(n)) _nexuses.Add(n);
        }

        public static void Unregister(Nexus n)
        {
            _nexuses.Remove(n);
            _fields.Remove(n);
        }

        // --- Shared flow fields ----------------------------------------------------------
        //
        // One per nexus, keyed by it. Every mob heading to the same nexus reads the same
        // field instead of running its own A* — the difference between 9 searches and 1
        // on a frame where nine mobs want a route.
        //
        // Held here rather than on Nexus because a flow field is navigation state, not part
        // of what a nexus IS: the nexus prefab is placed by the player and knows nothing
        // about pathfinding. Keying on the component also means a deleted nexus takes its
        // field with it, above.

        private static readonly Dictionary<Nexus, NexusField> _fields = new();

        /// <summary>The shared field for this nexus, created on first use.</summary>
        public static NexusField FieldFor(Nexus nexus)
        {
            if (nexus == null) return null;

            if (!_fields.TryGetValue(nexus, out var field))
            {
                field = new NexusField(nexus);
                _fields[nexus] = field;
            }

            return field;
        }

        public static void Register(Spawner s)
        {
            if (s != null && !_spawners.Contains(s)) _spawners.Add(s);
        }

        public static void Unregister(Spawner s) => _spawners.Remove(s);

        /// <summary>
        /// The nexus nearest to a world position, or null when none is placed.
        ///
        /// Nearest by straight line rather than by path length: computing the true path to
        /// every nexus just to choose one would cost several A* searches per agent, and
        /// the answer is the same in every room that has one nexus — which is the normal
        /// case. An agent that picks a nexus behind a wall still walks a correct path to
        /// it; it just may not be the closest one to WALK to.
        /// </summary>
        public static Nexus NearestNexus(Vector3 to)
        {
            Nexus best = null;
            float bestSqr = float.MaxValue;

            for (int i = 0; i < _nexuses.Count; i++)
            {
                var n = _nexuses[i];
                if (n == null || !n.IsAlive) continue;

                float d = (n.transform.position - to).sqrMagnitude;
                if (d >= bestSqr) continue;

                bestSqr = d;
                best = n;
            }

            return best;
        }
    }
}
