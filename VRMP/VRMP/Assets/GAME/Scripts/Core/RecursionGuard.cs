// RecursionGuard.cs
// Temporary diagnostic: names the method that is recursing before the stack overflows.
//
// A native stack-overflow crash gives only libil2cpp addresses, which cannot be resolved
// to C# method names without symbols. This trips first — at a depth far below the real
// limit — and logs WHICH guard was re-entered, turning an unreadable address into a name.
//
// Usage in a suspected method:
//     using (var g = RecursionGuard.Enter("WallOpenings.Rebuild"))
//     {
//         if (g.TooDeep) return;   // bail instead of crashing
//         ...
//     }
//
// Once the culprit is fixed this file can go, or stay as a cheap safety net — the
// non-recursive path costs one increment and one decrement.

using System;
using System.Collections.Generic;
using UnityEngine;

namespace VRMP.Core
{
    public readonly struct RecursionGuard : IDisposable
    {
        private const int MaxDepth = 32;   // far below the real stack limit

        private static readonly Dictionary<string, int> _depth = new();
        private static readonly HashSet<string> _reported = new();

        private readonly string _key;

        /// <summary>True when this method is already running further up the stack.</summary>
        public bool TooDeep { get; }

        private RecursionGuard(string key, bool tooDeep)
        {
            _key = key;
            TooDeep = tooDeep;
        }

        public static RecursionGuard Enter(string key)
        {
            _depth.TryGetValue(key, out int d);
            d++;
            _depth[key] = d;

            bool tooDeep = d > MaxDepth;
            if (tooDeep && _reported.Add(key))
            {
                Debug.LogError(
                    $"[VRMP] RECURSION: '{key}' re-entered {d} deep — bailing out to avoid a " +
                    "stack overflow. This is the method to fix.");
            }
            return new RecursionGuard(key, tooDeep);
        }

        public void Dispose()
        {
            if (_key == null) return;
            if (_depth.TryGetValue(_key, out int d)) _depth[_key] = d - 1;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset() { _depth.Clear(); _reported.Clear(); }
    }
}
