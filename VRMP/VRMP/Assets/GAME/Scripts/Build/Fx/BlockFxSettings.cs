// BlockFxSettings.cs
// Tuning for the clone / delete feedback (BlockFx): one particle look and one sound per
// event.
//
// An asset rather than inspector fields for the same reason as OutlineSettings: the
// effects are fired from code (GrabHand, CancelOrDeleteController), so there is no single
// component to select. Loaded by name from Resources; when the asset is missing these
// defaults apply and the game stays silent.
//
// Colours are the game palette (#F9F9F9 #EECBE6 #8D5FB9 #211E49 #D84213) — never [HDR].
//
// ⚠ Values changed in PLAY MODE persist (ScriptableObject asset): tune in play, keep it.

using UnityEngine;

namespace VRMP.Build.Fx
{
    [CreateAssetMenu(menuName = "VRMP/Block Fx Settings", fileName = "BlockFxSettings")]
    public class BlockFxSettings : ScriptableObject
    {
        /// <summary>Path inside a Resources folder, without extension.</summary>
        public const string ResourcePath = "BlockFxSettings";

        [System.Serializable]
        public class Look
        {
            [Tooltip("Played at the object. Empty = no sound.")]
            public AudioClip Clip;
            [Range(0f, 1f)] public float Volume = 0.8f;

            [Tooltip("Colour a particle is born with (palette).")]
            public Color StartColor = Color.white;
            [Tooltip("Colour it fades towards as it dies (palette). Alpha goes to 0 anyway.")]
            public Color EndColor = Color.white;

            [Tooltip("Seconds a particle lives (random between x and y). Keep it short.")]
            public Vector2 Lifetime = new(0.25f, 0.4f);
            [Tooltip("Metres per second outward from the object's surface (random x..y).")]
            public Vector2 Speed = new(0.05f, 0.2f);
            [Tooltip("Multiple of gravity. Positive = particles settle downward.")]
            public float Gravity = 0f;

            [Tooltip("Particles per square metre of the object's surface.")]
            public float Density = 40f;
            [Tooltip("Particle count limits, whatever the object's size.")]
            public int MinCount = 16;
            public int MaxCount = 120;

            [Tooltip("Particle diameter (m) for a small object / a large one.")]
            public Vector2 SizeRange = new(0.015f, 0.04f);
        }

        [Tooltip("Spatial sound: full volume within this distance (m).")]
        public float AudioMinDistance = 0.3f;
        [Tooltip("Spatial sound: silent beyond this distance (m).")]
        public float AudioMaxDistance = 8f;
        [Tooltip("Random pitch spread, so repeated actions don't sound like a machine gun.")]
        [Range(0f, 0.3f)] public float PitchJitter = 0.05f;

        public Look Clone = new()
        {
            StartColor = Hex(0xEECBE6), EndColor = Hex(0xF9F9F9),
            Lifetime = new(0.25f, 0.4f), Speed = new(0.05f, 0.2f), Gravity = 0f,
        };

        public Look Delete = new()
        {
            StartColor = Hex(0xD84213), EndColor = Hex(0x211E49),
            Lifetime = new(0.3f, 0.45f), Speed = new(0.02f, 0.1f), Gravity = 0.3f,
        };

        // --- Sound-only cues (ActionSfx) ----------------------------------------------------

        [System.Serializable]
        public class Cue
        {
            [Tooltip("Empty = silent.")]
            public AudioClip Clip;
            [Range(0f, 1f)] public float Volume = 0.8f;
        }

        [Header("Sound-only cues")]
        [Tooltip("Every build step: a block placed, a wall/box corner or stage confirmed, " +
                 "a window/door corner marked.")]
        public Cue BuildStep = new();

        [Tooltip("A ratchet tick while an object turns (stick yaw), once per Rotate Step.")]
        public Cue Rotate = new();
        [Tooltip("Degrees of turning between two Rotate ticks.")]
        public float RotateStepDegrees = 15f;

        [Tooltip("The action was refused: a disabled button pressed, a pinned object asked to " +
                 "turn/scale/move, an opening that does not fit the wall.")]
        public Cue Invalid = new();

        [Tooltip("The SAVE button on the hand menu was pressed (before the room is written).")]
        public Cue SavePress = new();

        [Tooltip("The room was written as its manual save. A failed save plays Invalid instead.")]
        public Cue Saved = new();

        private static BlockFxSettings _cached;
        private static bool _looked;

        /// <summary>The settings asset, or a default instance when none exists. Never null.</summary>
        public static BlockFxSettings Instance
        {
            get
            {
                if (_cached != null) return _cached;

                if (!_looked)
                {
                    _looked = true;
                    _cached = Resources.Load<BlockFxSettings>(ResourcePath);
                    if (_cached == null)
                        Debug.Log($"[BlockFx] no '{ResourcePath}' asset in a Resources folder; " +
                                  "using built-in defaults (no sound).");
                }

                if (_cached == null)
                {
                    _cached = CreateInstance<BlockFxSettings>();
                    _cached.hideFlags = HideFlags.HideAndDontSave;
                }
                return _cached;
            }
        }

        private static Color Hex(int rgb) => new(
            ((rgb >> 16) & 0xFF) / 255f, ((rgb >> 8) & 0xFF) / 255f, (rgb & 0xFF) / 255f, 1f);
    }
}
