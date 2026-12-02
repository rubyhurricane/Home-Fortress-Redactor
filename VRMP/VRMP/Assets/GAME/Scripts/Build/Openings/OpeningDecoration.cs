// OpeningDecoration.cs
// One question, asked from several places: "is this thing decoration attached to a wall
// (living INSIDE an opening, or hung below it as a foundation), rather than part of the
// wall itself?"
//
// Frames and edit markers are both spawned as children of the wall, so every walker that
// asks "what shape is this wall?" or "what is under my ray?" would otherwise pick them
// up. That has already caused two real bugs:
//   - a frame counted as wall geometry enlarged WallTag's bounds, moving the wall ends
//     the magnet snaps to;
//   - a frame collider was hit by DraggableWall's downward floor ray, so the wall treated
//     its own decoration as ground and launched itself upward.
// Markers make this worse: they deliberately stick out past the wall faces.
//
// Centralising the test means adding a third kind of decoration later only touches here.

using UnityEngine;

namespace VRMP.Build.Openings
{
    public static class OpeningDecoration
    {
        /// <summary>
        /// True if <paramref name="c"/> is (or sits under) a frame or an edit marker.
        /// </summary>
        public static bool IsDecoration(Component c)
        {
            if (c == null) return false;
            return c.GetComponentInParent<OpeningFrameTag>() != null
                || c.GetComponentInParent<OpeningMarker>() != null
                || c.GetComponentInParent<VRMP.Build.Parallelepiped.WallFoundationPiece>() != null;
        }

        /// <summary>Name of the layer edit markers live on.</summary>
        public const string MarkerLayerName = "OpeningMarkers";

        private static int _markerMask = -1;

        /// <summary>
        /// Layer mask matching opening markers.
        ///
        /// Markers are deliberately kept OUT of the wall/surface masks — otherwise they
        /// would hijack every ray aimed at a wall. But that also means a wall ray passes
        /// straight through them and hits the wall behind, which is how clicking a marker
        /// used to cut a brand-new opening on top of the existing one. Anything that needs
        /// to notice "a marker is in the way" casts a second ray with this.
        ///
        /// Resolved from the layer name and cached, so no inspector wiring can silently
        /// disable the check by leaving a mask at zero.
        /// </summary>
        public static int MarkerMask
        {
            get
            {
                if (_markerMask == -1)
                {
                    _markerMask = LayerMask.GetMask(MarkerLayerName);
                    if (_markerMask == 0)
                    {
                        Debug.LogWarning(
                            $"[VRMP] Layer '{MarkerLayerName}' does not exist — opening " +
                            "markers cannot shield the wall behind them. Add the layer in " +
                            "Project Settings ▸ Tags and Layers.");
                    }
                }
                return _markerMask;
            }
        }

        /// <summary>
        /// Is an opening marker in front of something already hit at
        /// <paramref name="hitDistance"/> along this ray?
        ///
        /// A marker's collider protrudes past both wall faces, so whenever the ray hits
        /// both, the marker is the nearer one. The distance test still matters: a ray can
        /// pass through one hole and strike a marker on a further wall, which must not
        /// block work on the near wall.
        /// </summary>
        public static bool IsMarkerInFront(Ray ray, float hitDistance, float maxDistance)
        {
            if (MarkerMask == 0) return false;

            if (!Physics.Raycast(ray, out var hit, maxDistance, MarkerMask,
                                 QueryTriggerInteraction.Ignore))
                return false;

            if (hit.distance > hitDistance) return false;   // behind the thing we hit

            var marker = hit.collider.GetComponentInParent<OpeningMarker>();
            return marker != null && marker.IsValid;
        }
    }
}
