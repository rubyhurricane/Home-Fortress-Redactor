// MagnetSnap.cs
// The MAGNET module: pulls a wall's end onto the nearest end of another wall, both
// while building and while dragging a resize arrow.
//
// Built on the same shape as OrthoAxes — a toggleable modifier that registers itself
// in GameContext and exposes pure query methods, so builders and the resize controller
// depend on nothing but this one service.
//
// End-to-end only: a wall end snaps to a wall end, never to the middle of another
// wall's side, and no angle alignment is applied. Walls only, for now.
//
// Snapping compares in XZ ONLY. Walls sit on uneven floors (DraggableWall raycasts
// down per wall), so matching height would fight the floor anchoring; the caller's own
// Y is preserved and re-settled afterwards by DraggableWall.ConstrainTarget.
//
// Put this on a "MagnetSnap" object in the scene, next to -ORTO-.

using UnityEngine;
using VRMP.Build.Parallelepiped;
using VRMP.Core;

namespace VRMP.Build.Magnet
{
    public class MagnetSnap : MonoBehaviour, IToolMode
    {
        // --- IToolMode: the shared "is this tool on?" view (see IToolMode.cs). ---
        public ToolModeId ModeId => ToolModeId.Magnet;
        public bool IsModeActive => _enabled;
        public void SetModeActive(bool on) => MagnetEnabled = on;  // hides the snap marker


        [Tooltip("Whether magnet snapping is currently on.")]
        [SerializeField] private bool _enabled = true;

        [Tooltip("How close a wall end must come before it latches, in metres.")]
        [SerializeField] private float _radius = 0.35f;

        // The snap MARKER used to live here — a single generated sphere at the snapped
        // point. It is gone: WallJointMarkers now draws every kind of wall connection, so
        // callers report a latched snap to that instead (ReportSnap), and a snap looks the
        // same as the joint it is about to become. See that file's header for why the two
        // systems were merged.

        public bool MagnetEnabled
        {
            get => _enabled;
            set => _enabled = value;
        }

        public void ToggleMagnet() => MagnetEnabled = !_enabled;

        public float Radius => _radius;

        private void OnEnable() { GameContext.Register(this); ToolModes.Register(this); }
        private void OnDisable()
        {
            GameContext.Unregister(this);
            ToolModes.Unregister(this);
        }

        // --- Query -------------------------------------------------------------------

        /// <summary>
        /// Find the nearest endpoint of another wall within the snap radius.
        /// <paramref name="ignore"/> excludes the wall being edited, so a wall can never
        /// snap to its own far end. Returns the snapped point with the CALLER'S Y kept.
        /// </summary>
        public bool TrySnapEndpoint(Vector3 point, Transform ignore, out Vector3 snapped) =>
            TrySnapEndpoint(point, ignore, out snapped, out _, out _);

        /// <summary>
        /// As above, but also reports WHICH wall end was latched onto (end: 0 = A, 1 = B).
        /// Callers that turn a snap into a lasting joint need to know the partner, not
        /// just the position.
        /// </summary>
        public bool TrySnapEndpoint(Vector3 point, Transform ignore, out Vector3 snapped,
                                    out WallTag hitWall, out int hitEnd) =>
            TrySnapEndpoint(point, ignore, null, out snapped, out hitWall, out hitEnd);

        /// <summary>
        /// As above, restricted to walls on the same storey as <paramref name="floor"/> — the
        /// floor of the wall being built or edited. A wall directly above or below is not a
        /// neighbour, so its ends are never offered, however close they are in plan.
        ///
        /// With no floor (null) or a partner that does not know its floor, the test falls back
        /// to height: the caller's Y has to lie within the partner's vertical span.
        /// </summary>
        public bool TrySnapEndpoint(Vector3 point, Transform ignore, VRMP.Floor.FloorLevel floor,
                                    out Vector3 snapped, out WallTag hitWall, out int hitEnd)
        {
            snapped = point;
            hitWall = null;
            hitEnd = -1;
            if (!_enabled) return false;

            float bestSqr = _radius * _radius;
            bool found = false;

            var walls = WallTag.All;
            for (int i = 0; i < walls.Count; i++)
            {
                var w = walls[i];
                if (w == null) continue;
                if (ignore != null && w.transform == ignore) continue;
                if (!SameStorey(w, floor, point.y)) continue;

                if (Nearer(point, w.EndA, ref bestSqr, ref snapped)) { found = true; hitWall = w; hitEnd = 0; }
                if (Nearer(point, w.EndB, ref bestSqr, ref snapped)) { found = true; hitWall = w; hitEnd = 1; }
            }

            return found;
        }

        // Is this wall a candidate partner for something standing on `floor` at height y?
        private static bool SameStorey(WallTag w, VRMP.Floor.FloorLevel floor, float y)
        {
            var theirs = WallDataTag.FloorOf(w.gameObject);
            if (floor != null && theirs != null) return theirs == floor;

            // One side does not know its floor: judge by height. The slack below the base
            // covers a wall seated a little under a neighbour on a slope; the top is
            // exclusive, so the storey above — whose base is at or past this wall's top — is out.
            return y >= w.BottomY - 0.5f && y < w.TopY - 0.05f;
        }

        // Horizontal distance test; keeps the caller's own height.
        private static bool Nearer(Vector3 point, Vector3 end, ref float bestSqr, ref Vector3 snapped)
        {
            float dx = end.x - point.x;
            float dz = end.z - point.z;
            float sqr = dx * dx + dz * dz;
            if (sqr >= bestSqr) return false;

            bestSqr = sqr;
            snapped = new Vector3(end.x, point.y, end.z);
            return true;
        }

    }
}
