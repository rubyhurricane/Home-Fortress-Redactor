// HandHoldTarget.cs
// "This hand is holding something out at a distance — where on it?"
//
// WHY THIS EXISTS
// A far grab (Draggable.BeginDrag through GrabHand) holds the object along the hand's
// ray, but the hand then reports itself as touching (HandReach), which mutes its ray —
// so the visible line vanished at the very moment the player took hold. The line should
// instead stay attached to what is held and bend to it as the wrist turns, the way a
// tractor beam does, so the player can see which object this hand is carrying.
//
// GrabHand publishes the grabbed point (fixed on the object) every frame it holds by
// ray; HandRaycaster draws an arc to it. Purely visual: no raycast reads this, and the
// physical ray is untouched.
//
// Same frame-stamp trick as HandCursorTarget / HandReach / HandUI: a holder that stops
// publishing (released, mode changed, component disabled) stops counting on its own.

using System.Collections.Generic;
using UnityEngine;
using VRMP.DebugTools;

namespace VRMP.Build
{
    public static class HandHoldTarget
    {
        private readonly struct Entry
        {
            public readonly Vector3 Point;
            public readonly int Frame;
            public Entry(Vector3 point, int frame) { Point = point; Frame = frame; }
        }

        private static readonly Dictionary<HandSide, Entry> _points = new();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset() => _points.Clear();

        /// <summary>
        /// Called every frame by the hand that holds an object by ray, with the grabbed
        /// point in world space. Not for in-hand (near) grabs — there is no gap to bridge.
        /// </summary>
        public static void Report(HandSide hand, Vector3 point) =>
            _points[hand] = new Entry(point, Time.frameCount);

        /// <summary>The held point, if this hand published one this frame or last.</summary>
        public static bool TryGet(HandSide hand, out Vector3 point)
        {
            if (_points.TryGetValue(hand, out var e) && Time.frameCount - e.Frame <= 1)
            {
                point = e.Point;
                return true;
            }
            point = default;
            return false;
        }
    }
}
