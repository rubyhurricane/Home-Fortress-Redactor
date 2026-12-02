// ResizeArrowStyle.cs
// Shape and size of the resize arrows, as an asset.
//
// Pulled out of ResizeHandleVisual's consts so the arrows can be tuned without a
// recompile, and so a hand-authored mesh or prefab can replace the generated one.
//
// A style is OPTIONAL. ResizeController falls back to Default, which reproduces
// the old hardcoded numbers exactly, so a scene with nothing assigned behaves as
// before.
//
// Create with:  Assets > Create > VRMP > Resize Arrow Style
//
// Units: Length is world metres. Everything else is a FRACTION of Length, so
// changing Length alone rescales the whole arrow and its proportions hold.

using UnityEngine;

namespace VRMP.Build.Resize
{
    public enum ResizeArrowSource
    {
        /// <summary>Generate a cylinder shaft + cone head from the numbers below.</summary>
        Procedural,

        /// <summary>Use Mesh, on a single renderer.</summary>
        Mesh,

        /// <summary>Instantiate Prefab as-is.</summary>
        Prefab,
    }

    [CreateAssetMenu(menuName = "VRMP/Resize Arrow Style", fileName = "ResizeArrowStyle")]
    public class ResizeArrowStyle : ScriptableObject
    {
        [Header("Size")]
        [Tooltip("World length of an arrow, in metres, tip to tail.")]
        [Min(0.005f)]
        public float Length = 0.22f;

        [Tooltip("Gap between the object's face and the arrow's tail. Not used by walls " +
                 "— a wall's arrows sit inside its own length (see ResizeController).")]
        public float Gap = 0.03f;

        [Header("Shape")]
        public ResizeArrowSource Source = ResizeArrowSource.Procedural;

        [Tooltip("Mesh source: must point along +Z. It is rescaled to Length automatically, " +
                 "so its authored size does not matter.")]
        public Mesh Mesh;

        [Tooltip("Prefab source: must point along +Z. Rescaled to Length automatically.")]
        public GameObject Prefab;

        [Header("Procedural arrow (fractions of Length)")]
        [Tooltip("Where the cone starts. The head takes up the rest.")]
        [Range(0.05f, 0.95f)]
        public float ShaftLength = 0.65f;

        [Tooltip("Shaft thickness across.")]
        [Range(0.005f, 1f)]
        public float ShaftDiameter = 0.10f;

        [Tooltip("Half-width of the cone at its base — the arrow's widest point.")]
        [Range(0.01f, 1f)]
        public float HeadRadius = 0.17f;

        [Range(3, 48)]
        public int HeadSegments = 12;

        // --- Grab collider ---------------------------------------------------------
        // The trigger box is deliberately a bit BIGGER than the arrow you see. A resize
        // arrow is aimed at from across the room, where a couple of degrees of wrist
        // shake sweeps the ray tip several centimetres, so a collider matching the
        // visual exactly is fiddly to land on — the smaller the arrow, the worse it
        // gets. The margin is what buys that tolerance back.
        //
        // Applied as  collider = visual * Margin + Padding,  so the multiplier keeps the
        // slack proportional as Length changes, while the padding guarantees a minimum
        // grab area even for a very thin arrow.

        [Header("Grab collider — bigger than the visual, on purpose")]
        [Tooltip("How much wider than the arrow the trigger box is. 1 = exactly the " +
                 "arrow's own width (hard to hit at range), 1.5 = half again as wide.")]
        [Range(1f, 4f)]
        public float GrabRadiusMargin = 1.5f;

        [Tooltip("Extra half-width added on top of the margin, as a fraction of Length. " +
                 "Guarantees a grabbable area even for a very thin arrow.")]
        [Range(0f, 0.5f)]
        public float GrabRadiusPadding = 0.05f;

        [Tooltip("Extra length added at the tip and the tail, as a fraction of Length. " +
                 "0.05 makes the box 10% longer than the arrow overall.")]
        [Range(0f, 0.5f)]
        public float GrabLengthPadding = 0.05f;

        [Tooltip("Override: exact half-width of the trigger box as a fraction of Length, " +
                 "ignoring the margin and padding above. 0 = off (use the margin).")]
        [Min(0f)]
        public float GrabRadiusOverride = 0f;

        /// <summary>Half-width of the arrow at its widest, as a fraction of Length.
        /// Callers multiply by the world length to place an arrow flush against a
        /// surface without sinking into it (ResizeController.WallLateralOffset).</summary>
        public float UnitRadius => Source == ResizeArrowSource.Procedural
            ? HeadRadius
            : _measuredRadius > 0f ? _measuredRadius : HeadRadius;

        /// <summary>Half-width of the trigger box, as a fraction of Length. Never
        /// smaller than the arrow itself — a collider inside the visual would let the
        /// laser cross a lit arrow without picking it up.</summary>
        public float UnitGrabRadius
        {
            get
            {
                if (GrabRadiusOverride > 0f) return GrabRadiusOverride;

                float r = UnitRadius * Mathf.Max(1f, GrabRadiusMargin)
                        + Mathf.Max(0f, GrabRadiusPadding);
                return Mathf.Max(r, UnitRadius);
            }
        }

        /// <summary>Length of the trigger box, as a fraction of Length. The padding is
        /// added at BOTH ends, so the box overhangs the tip and the tail equally.</summary>
        public float UnitGrabLength => 1f + 2f * Mathf.Max(0f, GrabLengthPadding);

        // Radius of a Mesh/Prefab source, measured from its bounds the first time one is
        // built. Not serialized: it is derived from the asset, not authored.
        [System.NonSerialized] private float _measuredRadius;

        public void ReportMeasuredRadius(float unitRadius)
        {
            if (unitRadius > 0f) _measuredRadius = unitRadius;
        }

        // --- Default ---------------------------------------------------------------
        // The values ResizeHandleVisual used to hardcode. Built on demand so the
        // controller works with nothing assigned.

        private static ResizeArrowStyle _default;

        public static ResizeArrowStyle Default =>
            _default != null ? _default : _default = CreateInstance<ResizeArrowStyle>();

        private void OnValidate()
        {
            // A change in the Inspector must rebuild the pooled arrows, or the old
            // geometry stays on screen until the selection changes.
            Revision++;
            _measuredRadius = 0f;
        }

        /// <summary>Bumped on every edit. ResizeController compares it against the
        /// revision its pooled arrows were built at, and rebuilds them when it moves —
        /// that is what makes tweaking the numbers live in play mode work.</summary>
        [System.NonSerialized] public int Revision;
    }
}
