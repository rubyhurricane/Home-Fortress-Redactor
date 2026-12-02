// WallHeightSnap.cs
// Pulls a wall's TOP onto the top of the walls joined to it, while its height is being
// changed with the stick.
//
// WHAT IT SNAPS TO
// The world height of the top edge of every wall sharing a joint with this one — not the
// height NUMBER. The base sits on the floor, and what the player sees (and what ceilings hang
// from) is the top line continuing from the neighbour. On a flat floor these are the same.
//
// THE RAW TOP IS THE CALLER'S, NOT OURS
// The caller keeps accumulating what the stick asks for (the "raw" top) and asks Resolve what
// to show for it. Snapping the SHOWN height and feeding that back would eat the stick's motion
// and make the wall impossible to pull off a candidate.
//
// CHOOSING AMONG SIMILAR HEIGHTS
// Several walls can meet here with nearly equal tops (2.30 and 2.33). So:
//   - CAPTURE is small, and the NEAREST candidate within it wins — never the first, and never
//     the one already held when another is closer. Each height stays reachable.
//   - HOLD is larger, and only keeps an already-captured candidate while nothing nearer is
//     in capture range. Without it the whole window is a few centimetres, which a normal
//     stick tilt crosses in a fraction of a second, so the snap could not be felt or used.

using System.Collections.Generic;
using UnityEngine;

namespace VRMP.Build.Parallelepiped
{
    public sealed class WallHeightSnap
    {
        private readonly List<float> _candidates = new(8);
        // Parallel to _candidates: whose top it is, and at which end of the SNAPPING wall the
        // two are joined. For the marker that shows where the wall has latched on.
        private readonly List<WallDataTag> _sources = new(8);
        private readonly List<int> _ends = new(8);

        private bool _holding;
        private float _held;
        private WallDataTag _heldWall;
        private int _heldEnd;

        /// <summary>True while a candidate is captured.</summary>
        public bool Holding => _holding;

        /// <summary>The captured top, valid while <see cref="Holding"/>.</summary>
        public float Held => _held;

        /// <summary>The neighbour whose top is captured; may be null if it has since gone.</summary>
        public WallDataTag HeldWall => _holding ? _heldWall : null;

        /// <summary>The end (0 = A, 1 = B) of the snapping wall that joins <see cref="HeldWall"/>.</summary>
        public int HeldEnd => _heldEnd;

        /// <summary>Forget the captured candidate (the gesture ended, or the wall changed).</summary>
        public void Reset() { _holding = false; _heldWall = null; }

        /// <summary>
        /// The top to show for a wanted top of <paramref name="rawTop"/>.
        /// <paramref name="captured"/> is true on the frame a NEW candidate is taken, so the
        /// caller can give feedback once rather than every frame.
        /// </summary>
        public float Resolve(WallDataTag wall, float rawTop, float capture, float hold,
                             out bool captured)
        {
            captured = false;
            Gather(wall);

            // A held candidate that is no longer a neighbour's top (it was moved, or the
            // joint was cut) is not held any more.
            if (_holding && !Contains(_held)) _holding = false;

            float best = 0f;
            float bestDist = float.PositiveInfinity;
            int bestIndex = -1;
            for (int i = 0; i < _candidates.Count; i++)
            {
                float d = Mathf.Abs(rawTop - _candidates[i]);
                if (d <= capture && d < bestDist) { bestDist = d; best = _candidates[i]; bestIndex = i; }
            }

            if (bestIndex >= 0)
            {
                captured = !_holding || Mathf.Abs(_held - best) > 1e-4f;
                _holding = true;
                _held = best;
                _heldWall = _sources[bestIndex];
                _heldEnd = _ends[bestIndex];
                return best;
            }

            if (_holding && Mathf.Abs(rawTop - _held) <= hold) return _held;

            _holding = false;
            _heldWall = null;
            return rawTop;
        }

        /// <summary>The tops of the walls joined to <paramref name="wall"/>, for tests and tools.</summary>
        public IReadOnlyList<float> CandidatesFor(WallDataTag wall)
        {
            Gather(wall);
            return _candidates;
        }

        private void Gather(WallDataTag wall)
        {
            _candidates.Clear();
            _sources.Clear();
            _ends.Clear();
            if (wall == null) return;

            for (int end = 0; end < 2; end++)
            {
                var members = WallJointRegistry.Members(wall.JointFor(end));
                for (int i = 0; i < members.Count; i++)
                {
                    var m = members[i];
                    if (m == null || m == wall || !m.isActiveAndEnabled || m.Wall == null) continue;

                    float top = m.Wall.TopY;
                    if (Contains(top)) continue;   // a T-junction lists a wall twice
                    _candidates.Add(top);
                    _sources.Add(m);
                    _ends.Add(end);
                }
            }
        }

        private bool Contains(float top)
        {
            for (int i = 0; i < _candidates.Count; i++)
                if (Mathf.Abs(_candidates[i] - top) < 1e-3f) return true;
            return false;
        }
    }
}
