// RadialHighlightSettings.cs
// Editable tuning for the radial highlight: the hand disc and the player's glow.
//
// WHY AN ASSET RATHER THAN INSPECTOR FIELDS ON THE COMPONENT
// RaycastDecorHighlight spawns ITSELF when the scene has no active instance, and in
// this project that is always: 1_Game.unity's "Radial Debug Point" carries the
// component but is deactivated, so the runtime object is created from code and there
// is nothing in the Hierarchy to select. Its serialized fields are therefore
// unreachable — editing them means editing the source and rebuilding, which is not
// tuning.
//
// A ScriptableObject fixes that without giving up the self-spawning guarantee: the
// component loads this from Resources, so there is still no inspector step to forget,
// but the numbers live in an asset anyone can select and drag sliders on.
//
// LOADED BY NAME FROM Resources, not assigned in an inspector. An assigned reference
// is exactly what a self-spawned object cannot have. If the asset is missing the
// component falls back to these defaults, so a fresh clone still looks right.
//
// ⚠ Values changed in PLAY MODE persist, unlike component fields — that is a property
// of ScriptableObject assets, and here it is the point: tune in play, keep the result.

using UnityEngine;

namespace VRMP.Build
{
    [CreateAssetMenu(menuName = "VRMP/Radial Highlight Settings",
                     fileName = "RadialHighlightSettings")]
    public class RadialHighlightSettings : ScriptableObject
    {
        /// <summary>Path inside a Resources folder, without extension.</summary>
        public const string ResourcePath = "RadialHighlightSettings";

        [Header("Hand disc")]
        [Tooltip("Radius of the disc painted under the hand ray, in metres. " +
                 "A material may scale this further with its Radius Multiplier.")]
        [Min(0.01f)]
        public float DiscRadius = 0.18f;

        [Tooltip("Softness of the disc edge as a fraction of its radius. " +
                 "0 = hard circle, 1 = fades all the way from the centre. " +
                 "Only materials with 'Use Global Softness' on read this.")]
        [Range(0f, 1f)]
        public float DiscSoftness = 0.35f;

        [Tooltip("Brightness of the hand discs, 0..1. Independent of Glow Strength — " +
                 "the sources are combined with max(), so the disc needs its own " +
                 "strength or the player's pool silently caps how bright it can be.")]
        [Range(0f, 1f)]
        public float DiscStrength = 1f;

        // ⚠ A FIELD ADDED AFTER THE ASSET WAS CREATED DESERIALIZES AS ZERO, not as the
        // initialiser above — the initialiser only applies to a NEW instance, and the
        // existing .asset simply has no line for it. For a brightness that means the
        // hand disc silently disappears, which reads as "the highlight broke again"
        // rather than "a field was added".
        //
        // Treated as unset and restored on load. 0 is not a useful setting anyway:
        // it is indistinguishable from switching the disc off, which the radius or
        // the driver already express.
        private void OnEnable()
        {
            if (DiscStrength <= 0f) DiscStrength = 1f;
        }

        [Header("Player glow")]
        [Tooltip("Light the surfaces around the player, independently of where the " +
                 "hands point. Off leaves only the hand discs — but the player's " +
                 "position is still published, because the distance fade measures " +
                 "from it.")]
        public bool GlowEnabled = true;

        [Tooltip("Brightness of the player's glow, 0..1. Low by default: the radius is " +
                 "large, and at full strength a wide pool washes out the hand disc " +
                 "inside it instead of sitting behind it.")]
        [Range(0f, 1f)]
        public float GlowStrength = 0.1f;

        [Tooltip("Radius of the player's glow in metres — a room-scale pool, not a " +
                 "cursor. Also scaled by a material's Player Glow Radius Multiplier.")]
        [Min(0.05f)]
        public float GlowRadius = 1.5f;

        [Tooltip("Softness of the pool's edge as a fraction of its radius. High values " +
                 "suit a glow; a hard edge reads as a painted circle on the floor.")]
        [Range(0f, 1f)]
        public float GlowSoftness = 0.85f;

        [Tooltip("Metres dropped from the head to reach the feet. The glow is centred " +
                 "at floor level so it does not rise and fall as the player crouches, " +
                 "and the distance fade uses the same point.")]
        public float HeightOffset = 1.6f;

        // --- Loading -------------------------------------------------------------

        private static RadialHighlightSettings _cached;
        private static bool _looked;

        /// <summary>
        /// The settings asset, or a default instance when none exists.
        ///
        /// Never returns null: a missing asset must not switch the highlight off, or
        /// the failure looks exactly like a broken shader — the trap this whole
        /// feature is arranged to avoid.
        /// </summary>
        public static RadialHighlightSettings Instance
        {
            get
            {
                if (_cached != null) return _cached;

                if (!_looked)
                {
                    _looked = true;
                    _cached = Resources.Load<RadialHighlightSettings>(ResourcePath);

                    if (_cached == null)
                    {
                        Debug.Log($"[RadialHighlight] no '{ResourcePath}' asset in a " +
                                  "Resources folder; using built-in defaults. Create one " +
                                  "via Assets > Create > VRMP > Radial Highlight Settings " +
                                  "to tune the disc and the player glow.");
                    }
                }

                if (_cached == null)
                {
                    _cached = CreateInstance<RadialHighlightSettings>();
                    _cached.hideFlags = HideFlags.HideAndDontSave;
                }

                return _cached;
            }
        }

        /// <summary>Drop the cache so the next read re-loads. Called when the asset is
        /// edited, so play-mode changes take effect on the next frame.</summary>
        public static void Invalidate()
        {
            // Only the LOOKUP is reset. A runtime-created fallback is left in place:
            // recreating it every edit would leak an instance per keystroke.
            if (_cached != null && _cached.hideFlags == HideFlags.HideAndDontSave) return;
            _cached = null;
            _looked = false;
        }

        private void OnValidate() => RaycastDecorHighlight.NotifySettingsChanged();
    }
}
