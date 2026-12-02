// HandRay.cs
// One place that answers "what is this hand pointing at, and may it act?"
//
// WHY THIS EXISTS
// Nine systems used to repeat the same six steps: resolve the hand transform, find the
// hand's ControllerInputListener, ask HandReach, ask HandUI, build a Ray, then
// Physics.Raycast with their own mask. Adding ONE new muting rule meant editing all nine
// — that is exactly how HandUI came to be added by hand across seven files, and why
// CLAUDE.md carries a written reminder where a seam should have been.
//
// Now: consumers call HandRay.Cast(hand, mask, distance) and read the result. A new
// muting rule is one edit here.
//
// BLOCKED IS NOT THE SAME AS MISSED
// A blocked ray means "this hand's intent belongs to someone else" (it is touching an
// object, or pointing at menu UI). A missed ray means "nothing is there". Consumers must
// usually treat them the same — stand down — but not always: BuildManager hides its ghost
// for both, while a system that freezes on a miss must NOT freeze on a block. Reason
// carries the distinction, and Blocked/HasHit keep the common case one field away.
//
// CACHING
// Results are memoised per (hand, mask, distance) for the current frame, so several
// systems sharing a mask cost one Physics.Raycast between them instead of one each. The
// key MUST include the mask: keying on the hand alone would let whichever consumer ran
// first pin its own mask for every later caller that frame — a silent mis-hit that is far
// worse than the duplication this replaces.

using System.Collections.Generic;
using UnityEngine;
using VRMP.DebugTools;
using VRMP.Net;

namespace VRMP.Build
{
    /// <summary>Why a hand ray is not acting this frame.</summary>
    public enum RayBlockReason
    {
        None,        // the ray ran
        NoHand,      // no rig / hand transform yet
        Reach,       // hand is close enough to grab by touch (HandReach)
        MenuUI,      // hand is pointing at world-space UI (HandUI)
    }

    /// <summary>The outcome of one hand ray. A struct: this is produced every frame.</summary>
    public readonly struct HandRayResult
    {
        public readonly RayBlockReason Reason;
        public readonly bool HasHit;
        public readonly RaycastHit Hit;
        public readonly Ray Ray;

        public HandRayResult(RayBlockReason reason, bool hasHit, RaycastHit hit, Ray ray)
        {
            Reason = reason;
            HasHit = hasHit;
            Hit = hit;
            Ray = ray;
        }

        /// <summary>True when this hand's ray must not act on the world at all.</summary>
        public bool Blocked => Reason != RayBlockReason.None;

        /// <summary>The usual test: there is a hit AND the hand is allowed to use it.</summary>
        public bool Usable => !Blocked && HasHit;

        /// <summary>Collider hit, or null.</summary>
        public Collider Collider => HasHit ? Hit.collider : null;

        /// <summary>Nearest component of type T at or above the hit collider, or null.</summary>
        public T Get<T>() where T : Component =>
            HasHit && Hit.collider != null ? Hit.collider.GetComponentInParent<T>() : null;
    }

    public static class HandRay
    {
        private readonly struct Key : System.IEquatable<Key>
        {
            public readonly HandSide Hand;
            public readonly int Mask;
            public readonly float Distance;

            public Key(HandSide hand, int mask, float distance)
            {
                Hand = hand; Mask = mask; Distance = distance;
            }

            public bool Equals(Key o) =>
                Hand == o.Hand && Mask == o.Mask && Distance.Equals(o.Distance);

            public override bool Equals(object o) => o is Key k && Equals(k);

            public override int GetHashCode() =>
                ((int)Hand * 397 ^ Mask) * 397 ^ Distance.GetHashCode();
        }

        private static readonly Dictionary<Key, HandRayResult> _cache = new();
        private static int _cacheFrame = -1;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset()
        {
            _cache.Clear();
            _cacheFrame = -1;
        }

        /// <summary>The hand's transform, or null before the rig exists.</summary>
        public static Transform Transform(HandSide hand)
        {
            var rig = XRRigReference.Instance;
            if (rig == null) return null;
            return hand == HandSide.Left ? rig.LeftHand : rig.RightHand;
        }

        /// <summary>
        /// Why this hand's ray may not act, ignoring what it would hit. Consumers that do
        /// their own casting (an overlap test, a non-alloc sweep) can gate on this without
        /// paying for a raycast they will not use.
        /// </summary>
        public static RayBlockReason BlockReason(HandSide hand)
        {
            if (Transform(hand) == null) return RayBlockReason.NoHand;

            // A ray starting inside a collider reports whatever is BEHIND it, so a hand
            // that can already grab by touch must not also point.
            if (HandReach.RayBlocked(hand)) return RayBlockReason.Reach;

            // Pointing at the menu: UI owns this ray, or the world is built through the panel.
            if (HandUI.RayBlocked(hand)) return RayBlockReason.MenuUI;

            return RayBlockReason.None;
        }

        /// <summary>True when this hand's ray must not act on the world this frame.</summary>
        public static bool Blocked(HandSide hand) => BlockReason(hand) != RayBlockReason.None;

        /// <summary>
        /// Cast this hand's ray, honouring every muting rule. Returns a blocked result
        /// (with no hit) when the hand's intent belongs to touch or to the menu.
        /// </summary>
        public static HandRayResult Cast(HandSide hand, LayerMask mask, float distance)
        {
            // One cache generation per frame; cleared lazily so no driver is needed.
            if (_cacheFrame != Time.frameCount)
            {
                _cache.Clear();
                _cacheFrame = Time.frameCount;
            }

            var key = new Key(hand, mask.value, distance);
            if (_cache.TryGetValue(key, out var cached)) return cached;

            HandRayResult result;
            var reason = BlockReason(hand);
            if (reason != RayBlockReason.None)
            {
                result = new HandRayResult(reason, false, default, default);
            }
            else
            {
                var t = Transform(hand);
                var ray = new Ray(t.position, t.forward);
                bool hit = Physics.Raycast(ray, out RaycastHit info, distance, mask,
                                           QueryTriggerInteraction.Ignore);
                result = new HandRayResult(RayBlockReason.None, hit, info, ray);
            }

            _cache[key] = result;
            return result;
        }
    }
}
