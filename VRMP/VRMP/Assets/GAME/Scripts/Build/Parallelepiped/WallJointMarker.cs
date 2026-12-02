// WallJointMarker.cs
// One spawned joint marker: the prefab instance that sits at a wall end, on the floor.
//
// Markers come in PAIRS for the states that describe two ends coming together (a magnet
// snap, a break). Each half knows the other, so a prefab can point at its partner, draw a
// line between them, scale with the gap, or animate — all without the spawner having to
// know anything about how the prefab is built.
//
// The pairing is the whole reason this component exists. A lone marker in the middle of a
// joint cannot show WHICH two ends are involved, and that is exactly what the player needs
// to see while dragging a wall toward a neighbour.
//
// Nothing here moves the marker: WallJointMarkers owns placement. This is the prefab-facing
// API only.

using UnityEngine;

namespace VRMP.Build.Parallelepiped
{
    /// <summary>What a marker is saying. Drives which prefab is spawned.</summary>
    public enum JointMarkerKind
    {
        /// <summary>A joint that exists and is holding.</summary>
        Connected,

        /// <summary>Two ends about to be joined — the magnet is latched.</summary>
        Snapping,

        /// <summary>A connection that has just been severed.</summary>
        Broken,
    }

    public class WallJointMarker : MonoBehaviour
    {
        /// <summary>What this marker represents.</summary>
        public JointMarkerKind Kind { get; private set; }

        /// <summary>
        /// The other half of the pair, or null for a lone marker (Connected).
        /// Set on both halves before either is shown.
        /// </summary>
        public WallJointMarker Partner { get; private set; }

        /// <summary>World position of the partner, or this marker's own if it has none.</summary>
        public Vector3 PartnerPosition =>
            Partner != null ? Partner.transform.position : transform.position;

        /// <summary>Distance to the partner, or 0 when unpaired.</summary>
        public float PartnerDistance =>
            Partner != null ? Vector3.Distance(transform.position, Partner.transform.position) : 0f;

        /// <summary>
        /// Called by the spawner once the pair is established. Override-friendly hook for
        /// prefab scripts that want to react (aim at the partner, size a connecting beam).
        /// </summary>
        public virtual void OnPairChanged() { }

        internal void Configure(JointMarkerKind kind, WallJointMarker partner)
        {
            Kind = kind;
            Partner = partner;
            OnPairChanged();
        }
    }
}
