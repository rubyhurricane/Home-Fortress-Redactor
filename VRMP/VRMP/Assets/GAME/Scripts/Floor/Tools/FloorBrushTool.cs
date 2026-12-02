// FloorBrushTool.cs
// Raises and lowers the floor under the tool hand.
//
// GRIP AND PULL. Squeeze the grip over the floor, then move the hand up or down:
// the ground under the disc follows the hand's height, 1:1 at the centre and
// fading to nothing at the rim. There is no raise button and no lower button any
// more, and no rate to tune — the hand IS the height.
//
// This replaced "trigger raises, grip lowers at a fixed speed". That made height a
// function of how LONG a button was held, which is hard to judge in a headset:
// the player overshot, reversed, overshot again. Pulling is direct — where the
// hand stops is where the ground stops — and it frees the trigger entirely.
//
// ONE STROKE IS ONE UNDO ENTRY. Not negotiable: a command per frame fills the
// 100-deep history in under two seconds of painting and makes undo useless. The
// stroke snapshots the heights it is about to touch on the trigger press, and
// records a single command on release.
//
// THE STROKE IS FIXED AT ITS START. The vertices, their starting heights and
// their falloff weights are captured when the grip closes, and every later frame
// only re-applies "start + hand delta x weight". Nothing accumulates frame to
// frame, so moving the hand back to where it began puts the ground back exactly
// — the gesture is reversible mid-stroke, which a rate-based brush never was.
//
// COLLIDER COOKING HAPPENS ONCE, ON RELEASE. Rebuilding the render mesh every
// frame costs a fraction of a millisecond; re-cooking a MeshCollider costs tens.
// See FloorLevel.Rebuild.

using System.Collections.Generic;
using UnityEngine;
using VRMP.Build;
using VRMP.Core;
using VRMP.Core.Undo;
using VRMP.Floor.Geometry;

namespace VRMP.Floor
{
    public class FloorBrushTool
    {
        private bool _stroking;
        private FloorLevel _level;

        // Vertices under the disc when the grip closed, their heights at that
        // moment, and their falloff weights. Captured once; see the file header.
        private readonly List<int> _touched = new(256);
        private readonly List<float> _before = new(256);
        private readonly List<float> _weight = new(256);

        // Tool-hand height when the grip closed. The stroke's whole state is the
        // difference between this and the hand now.
        private float _startHandY;

        /// <summary>
        /// Brush weight at <paramref name="dist"/> metres from the centre: 1 inside
        /// <paramref name="inner"/>, easing to 0 at <paramref name="radius"/>.
        ///
        /// ⚠ DO NOT WRITE THIS AS Mathf.SmoothStep(inner, radius, dist).
        ///
        /// Unity's Mathf.SmoothStep(from, to, t) is NOT the GPU/HLSL smoothstep.
        /// HLSL's takes an edge pair and a VALUE BETWEEN THEM; Unity's takes two
        /// endpoints and a 0-1 BLEND FACTOR, and it clamps t to [0,1] internally:
        ///
        ///     t = Clamp01(t);  t = -2t^3 + 3t^2;  return to*t + from*(1-t);
        ///
        /// So feeding it a distance in metres interpolates BETWEEN inner and radius
        /// instead of measuring where the distance falls between them. The result is
        /// a weight of roughly `inner` near the centre rather than 1 — and once
        /// inner exceeds 1 m (any radius above about 1.5 m at the default softness)
        /// `1 - result` goes NEGATIVE, the `falloff <= 0` guard skips every vertex,
        /// and the brush silently stops working.
        ///
        /// That was the real bug behind "at a bigger radius it changes height more
        /// slowly and then not at all". On-device: radius 2.52, inner 1.64, twenty
        /// vertices inside the disc, the nearest 0.32 m from the centre — and zero
        /// of them passed, because the weight there computed as -0.85.
        ///
        /// It hid from every standalone test because the test shim implemented
        /// SmoothStep the HLSL way, which is the behaviour this code assumed. The
        /// simulation and the game were running different mathematics.
        /// </summary>
        private static float Falloff(float dist, float inner, float radius)
        {
            if (dist <= inner) return 1f;
            if (dist >= radius) return 0f;

            float t = (dist - inner) / Mathf.Max(radius - inner, 1e-5f);
            return 1f - (t * t * (3f - 2f * t));   // smoothstep, the HLSL meaning
        }

        /// <summary>True from the grip closing on the floor until it opens.</summary>
        public bool Stroking => _stroking;

        /// <summary>
        /// GRIP ONLY. The trigger and A belong to the floor's add and cut (FloorVoidTool).
        ///
        /// The stroke needs a point ON the mesh to start — there is nothing to pull
        /// in empty space — but once it has started, aim no longer matters: the hand
        /// is usually pointing well away from the floor while lifting it, and ending
        /// the stroke because the ray wandered off would drop the ground mid-pull.
        /// </summary>
        public void Tick(FloorController ctrl, FloorSystem system, bool grip)
        {
            var level = system.ActiveLevel;
            if (level?.Data == null) { Cancel(); ctrl.PinAim(null); return; }

            Transform hand = HandRay.Transform(ctrl.ToolHand);

            if (!_stroking)
            {
                // AimingOffMesh counts as no aim: that point lies on the storey
                // plane past the floor's edge, where there is nothing to lift.
                if (grip && hand != null && ctrl.HasBrushPoint && !ctrl.AimingOffMesh)
                    BeginStroke(ctrl, level, hand);
                else
                {
                    ctrl.SetStrokeActive(false);
                    return;
                }
            }

            // THE STROKE'S OWN LEVEL, not the active one. The captured vertex ids
            // belong to the storey the grip closed on; switching storeys with the
            // off-hand stick mid-pull must not apply them to a different mesh.
            var strokeLevel = _level != null && _level.Data != null ? _level : level;

            if (!grip || hand == null)
            {
                EndStroke(strokeLevel);
                ctrl.SetStrokeActive(false);
                ctrl.PinAim(null);
                return;
            }

            // Hold the disc where the ground was grabbed, riding the surface as it
            // rises, rather than following the hand as a painting tool does.
            ctrl.SetStrokeActive(true);

            ApplyPull(ctrl, strokeLevel, hand.position.y - _startHandY);
        }

        private void BeginStroke(FloorController ctrl, FloorLevel level, Transform hand)
        {
            _stroking = true;
            _level = level;
            _touched.Clear();
            _before.Clear();
            _weight.Clear();
            _startHandY = hand.position.y;

            // Into the level's own space: the vertices live under WorldPivot, which
            // the room positioner moves. The pivot only yaws, so a vertical hand
            // delta is the same in both spaces and needs no conversion.
            Vector3 anchor = ctrl.BrushWorldPoint;
            Vector3 local = level.transform.InverseTransformPoint(anchor);

            // Freeze the disc here for the whole stroke; see Tick.
            ctrl.PinAim(new Vector2(anchor.x, anchor.z));

            var data = level.Data;
            float radius = ctrl.BrushRadius;
            float inner = Mathf.Max(radius * (1f - Mathf.Clamp01(ctrl.BrushSoftness)), 1e-5f);

            data.QueryVerticesInRadius(local.x, local.z, radius, _touched);

            // Weights once, at the start. Recomputing them as the hand moves would
            // make the shape drift, and a radius change mid-pull would jump the rim.
            int kept = 0;
            for (int i = 0; i < _touched.Count; i++)
            {
                int v = _touched[i];
                float dx = data.VX(v) - local.x;
                float dz = data.VZ(v) - local.z;

                // Same falloff the highlight shader draws, so what the player sees
                // is what the pull moves.
                float w = data.HasVFlag(v, FloorVertexFlags.Locked)
                    ? 0f
                    : Falloff(Mathf.Sqrt(dx * dx + dz * dz), inner, radius);

                if (w <= 0f) continue;

                _touched[kept++] = v;
                _weight.Add(w);
                _before.Add(data.VY(v));
            }
            _touched.RemoveRange(kept, _touched.Count - kept);
        }

        /// <summary>
        /// Set every captured vertex to its starting height plus the hand's vertical
        /// travel, scaled by its falloff weight and the pull gain.
        ///
        /// ABSOLUTE, NOT INCREMENTAL: each frame is computed from the snapshot, so
        /// the result depends only on where the hand is, never on the frame rate or
        /// on the path it took to get there.
        /// </summary>
        private void ApplyPull(FloorController ctrl, FloorLevel level, float handDelta)
        {
            var data = level.Data;
            float lift = handDelta * ctrl.PullGain;
            bool moved = false;

            for (int i = 0; i < _touched.Count; i++)
            {
                int v = _touched[i];
                float y = _before[i] + lift * _weight[i];

                // Skip unchanged vertices so a hand held still does not rebuild the
                // mesh every frame.
                if (y != data.VY(v))
                {
                    data.SetVY(v, y);
                    moved = true;
                }
            }

            if (!moved) return;

            // Render only — the collider is cooked once, on release.
            level.Rebuild(withCollider: false);
        }

        private void EndStroke(FloorLevel level)
        {
            _stroking = false;

            if (_touched.Count == 0) { _level = null; return; }

            var data = level.Data;

            // Capture the result, and skip the command entirely if nothing moved —
            // a stray trigger tap should not consume an undo slot.
            var after = new float[_touched.Count];
            bool changed = false;
            for (int i = 0; i < _touched.Count; i++)
            {
                after[i] = data.VY(_touched[i]);
                if (!changed && Mathf.Abs(after[i] - _before[i]) > GeoPredicates.HeightEps)
                    changed = true;
            }

            // The one collider cook of the stroke.
            level.Rebuild(withCollider: true);

            if (changed)
            {
                var cmd = new FloorHeightCommand(level, _touched.ToArray(), _before.ToArray(), after);

                // Record, not Execute: the heights are already applied. This is the
                // same path a finished drag uses.
                var undo = GameContext.Get<UndoManager>();
                if (undo != null) undo.Record(cmd);
            }

            _touched.Clear();
            _before.Clear();
            _weight.Clear();
            _level = null;
        }

        /// <summary>Abandon any stroke in progress, leaving the heights as they are.
        /// Called when the mode exits or the tool changes.</summary>
        public void Cancel()
        {
            if (_stroking && _level != null) EndStroke(_level);
            _stroking = false;
            _level = null;
            _touched.Clear();
            _before.Clear();
            _weight.Clear();
        }
    }
}
