// ActionSfx.cs
// Sound-only feedback for player actions that have no particle puff (BlockFx covers clone
// and delete):
//
//   BuildStep — every step of building: a block placed, a box/wall/column stage confirmed
//               (origin, each corner, the finished block), a window/door corner marked.
//   Rotate    — a ratchet tick every RotateStepDegrees while an object turns. Turning is
//               continuous (stick yaw), so the tick is what makes the angle readable.
//   Invalid   — the action was refused: a gated button pressed, a pinned object asked to
//               turn/scale/move, an opening that does not fit its wall.
//   SavePress — the hand menu's SAVE button was pressed; Saved — the room was written
//               (SaveRoomButton plays Invalid when there was nothing to save).
//
// Same rules as BlockFx: the player's own action only (never undo/redo), NO SCENE WIRING
// (clips and volumes in Resources/BlockFxSettings.asset), a throwaway spatial AudioSource at
// the point of the action.
//
// Each cue has a short minimum gap: two systems reporting the same press in one frame (both
// hands' UI clickers, a builder and its subclass) would otherwise stack into one louder,
// phasey sound.

using UnityEngine;

namespace VRMP.Build.Fx
{
    public static class ActionSfx
    {
        private const float MinGap = 0.05f;

        private static float _lastBuildStep = -1f, _lastRotate = -1f, _lastInvalid = -1f;
        private static float _lastSavePress = -1f, _lastSaved = -1f;

        public static void BuildStep(Vector3 at) =>
            Play(BlockFxSettings.Instance.BuildStep, at, ref _lastBuildStep);

        public static void RotateTick(Vector3 at) =>
            Play(BlockFxSettings.Instance.Rotate, at, ref _lastRotate);

        public static void Invalid(Vector3 at) =>
            Play(BlockFxSettings.Instance.Invalid, at, ref _lastInvalid);

        public static void SavePress(Vector3 at) =>
            Play(BlockFxSettings.Instance.SavePress, at, ref _lastSavePress);

        public static void Saved(Vector3 at) =>
            Play(BlockFxSettings.Instance.Saved, at, ref _lastSaved);

        /// <summary>Degrees of turning between two Rotate ticks (never 0: a field added
        /// after the asset was saved could load as 0, which would tick every frame).</summary>
        public static float RotateStep
        {
            get
            {
                float s = BlockFxSettings.Instance.RotateStepDegrees;
                return s > 0.5f ? s : 15f;
            }
        }

        private static void Play(BlockFxSettings.Cue cue, Vector3 at, ref float last)
        {
            if (cue == null || cue.Clip == null || cue.Volume <= 0f) return;

            float now = Time.unscaledTime;
            if (last >= 0f && now - last < MinGap) return;
            last = now;

            var settings = BlockFxSettings.Instance;

            var go = new GameObject("ActionSfx (runtime)");
            go.transform.position = at;

            var src = go.AddComponent<AudioSource>();
            src.playOnAwake = false;
            src.clip = cue.Clip;
            src.volume = cue.Volume;
            src.pitch = 1f + Random.Range(-settings.PitchJitter, settings.PitchJitter);
            src.spatialBlend = 1f;
            src.dopplerLevel = 0f;
            src.rolloffMode = AudioRolloffMode.Linear;
            src.minDistance = settings.AudioMinDistance;
            src.maxDistance = settings.AudioMaxDistance;
            src.Play();

            Object.Destroy(go, cue.Clip.length / Mathf.Max(0.01f, src.pitch) + 0.1f);
        }
    }

    /// <summary>
    /// Turns measured rotation into Rotate ticks. Feed it the object before and after each
    /// turn; it ticks each time the accumulated angle passes another step. Measuring the
    /// real change (not the requested degrees) keeps it silent when a pin or a constrained
    /// grab swallowed the turn.
    /// </summary>
    public sealed class RotateTicker
    {
        private float _accumulated;

        public void Add(Quaternion before, Transform after)
        {
            if (after == null) return;
            _accumulated += Quaternion.Angle(before, after.rotation);

            float step = ActionSfx.RotateStep;
            if (_accumulated < step) return;

            _accumulated %= step;
            ActionSfx.RotateTick(after.position);
        }

        /// <summary>Start counting from zero (a new gesture or a new object).</summary>
        public void Reset() => _accumulated = 0f;
    }
}
