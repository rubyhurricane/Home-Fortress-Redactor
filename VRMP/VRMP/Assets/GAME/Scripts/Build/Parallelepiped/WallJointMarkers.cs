// WallJointMarkers.cs
// THE one place wall connections are drawn.
//
// WHY THIS REPLACED TWO SYSTEMS
// Connections used to be shown by two unrelated things that looked and behaved differently:
//   - MagnetSnap's snap marker: ONE sphere at the snapped point, alive only while a wall was
//     being built or dragged, generated in code;
//   - WallJointVisualizer: generated cube bars spanning the contact height of EXISTING
//     joints.
// So the same structural fact — "these two wall ends are connected" — looked like a sphere
// in one moment and a bar in the next, and neither showed WHICH two ends were involved.
// Both are gone; this is the single owner.
//
// WHAT IS DRAWN
// A joint is a vertical line where wall ends meet, but the thing the player actually reads
// is the point on the FLOOR. So markers are prefabs placed at each wall's underside
// (WallTag.BottomY) at its end — never a generated mesh, never floating at mid-height.
//
// PAIRS
// Every kind marks BOTH ends and pairs them through WallJointMarker.Partner, so a
// connection always reads as a relationship between two walls rather than a dot in space.
//
// LIVE VERDICT
// An existing joint is drawn with the Connected prefab while it is holding and with the
// Broken prefab as soon as it would NOT survive a release — decided by the same test
// BreakIfSeparated applies, so the player sees the outcome while still dragging, not after
// letting go. Nothing is drawn only when the joint is gone from the registry entirely, and
// that moment is covered by the timed break markers instead.
//
// Everything is frame-scoped in the style of MagnetSnap's old marker: callers report what
// is true THIS frame and anything not reported is retired in LateUpdate, so no caller can
// leave a stale marker behind by forgetting to clear it.

using System.Collections.Generic;
using UnityEngine;
using VRMP.Core;

namespace VRMP.Build.Parallelepiped
{
    public class WallJointMarkers : MonoBehaviour, IToolMode
    {
        // --- IToolMode: the shared "is this tool on?" view (see IToolMode.cs). ---
        public ToolModeId ModeId => ToolModeId.JointContacts;
        public bool IsModeActive => _show;
        public void SetModeActive(bool on) => ShowMarkers = on;

        [Tooltip("Whether joint markers are drawn at all.")]
        [SerializeField] private bool _show = true;

        [Header("Prefabs")]
        [Tooltip("Marker for an EXISTING joint that is holding. One instance per joint, at " +
                 "the shared point on the floor.")]
        [SerializeField] private GameObject _connectedPrefab;

        [Tooltip("Marker for a magnet snap in progress. TWO instances — one on each end " +
                 "that is about to be joined — paired via WallJointMarker.Partner.")]
        [SerializeField] private GameObject _snappingPrefab;

        [Tooltip("Marker left where a joint was just severed. TWO instances, one on each " +
                 "end that came apart.")]
        [SerializeField] private GameObject _brokenPrefab;

        [Header("Behaviour")]
        [Tooltip("Show existing-joint markers only while a wall is hovered. Off draws every " +
                 "joint in the room at once, which gets noisy fast.")]
        [SerializeField] private bool _connectedOnHoverOnly = true;

        [Tooltip("How long a break marker stays after the joint is gone, in seconds.")]
        [SerializeField] private float _breakSeconds = 0.6f;

        [Tooltip("Lift markers this far above the wall's underside, so they do not z-fight " +
                 "with the floor.")]
        [SerializeField] private float _floorOffset = 0.005f;

        public bool ShowMarkers
        {
            get => _show;
            set { _show = value; if (!value) RetireAll(); }
        }

        public void ToggleMarkers() => ShowMarkers = !_show;

        private void OnEnable()
        {
            GameContext.Register(this);
            ToolModes.Register(this);
            WallJointRegistry.JointBroken += OnJointBroken;
        }

        private void OnDisable()
        {
            GameContext.Unregister(this);
            ToolModes.Unregister(this);
            WallJointRegistry.JointBroken -= OnJointBroken;
            _breaks.Clear();
            RetireAll();
        }

        // --- Public API: what callers report each frame ---------------------------------

        /// <summary>
        /// A magnet snap is latched this frame: <paramref name="movingEnd"/> (the end being
        /// built or dragged) is about to join <paramref name="partner"/>'s
        /// <paramref name="partnerEnd"/>.
        ///
        /// Replaces MagnetSnap.ShowSnapMarker. Takes the partner as well as the point,
        /// because a single marker at the snap position cannot show what it is snapping TO —
        /// which was the old marker's core shortcoming.
        ///
        /// <paramref name="movingBottomY"/> is the underside of the wall being moved. It is
        /// passed in rather than derived because while BUILDING there is no wall yet, only a
        /// preview, and the builder is the only thing that knows where its base sits.
        /// </summary>
        public void ReportSnap(Vector3 movingEnd, float movingBottomY, WallTag partner, int partnerEnd)
        {
            if (!_show || partner == null || partnerEnd < 0) return;

            Vector3 a = new Vector3(movingEnd.x, movingBottomY + _floorOffset, movingEnd.z);

            Vector3 pEnd = WallGeometry.EndPoint(partner, partnerEnd);
            Vector3 b = new Vector3(pEnd.x, partner.BottomY + _floorOffset, pEnd.z);

            // Once the magnet has actually pulled the end onto the partner, the two points
            // ARE the same place, and drawing a second marker there just doubles the first.
            // Collapse to one — the pair only means something while the ends are still
            // apart. Compared horizontally: the walls may have different floor heights, and
            // that does not make them two separate contact points.
            float dx = a.x - b.x, dz = a.z - b.z;
            if (dx * dx + dz * dz < 1e-6f)
            {
                Spawn(JointMarkerKind.Snapping, _snappingPrefab, b, null);
                return;
            }

            SpawnPair(JointMarkerKind.Snapping, _snappingPrefab, a, b);
        }

        /// <summary>
        /// Draw the existing joints of one wall and of the walls it is joined to — one step
        /// along the chain, so a corner shows what a drag is about to affect.
        /// </summary>
        public void ReportWallJoints(WallDataTag wall)
        {
            if (!_show || wall == null) return;

            DrawJointsOf(wall);

            for (int end = 0; end < 2; end++)
            {
                var members = WallJointRegistry.Members(wall.JointFor(end));
                for (int i = 0; i < members.Count; i++)
                {
                    var m = members[i];
                    if (m != null && m != wall && m.isActiveAndEnabled) DrawJointsOf(m);
                }
            }
        }

        // --- Frame loop -------------------------------------------------------------------

        private void LateUpdate()
        {
            if (!_show) { RetireAll(); return; }

            // Existing joints. Reported here rather than by the selection code so nothing
            // outside this file has to know how connections are drawn.
            if (!_connectedOnHoverOnly)
            {
                foreach (var w in WallTag.All)
                {
                    if (w == null) continue;
                    var d = w.GetComponent<WallDataTag>();
                    if (d != null) DrawJointsOf(d);
                }
            }
            else
            {
                var hovered = HoveredWall();
                if (hovered != null)
                {
                    var d = hovered.GetComponent<WallDataTag>();
                    if (d != null) ReportWallJoints(d);
                }
            }

            DrawBreaks();

            // Retire whatever was not claimed this frame. Snap markers are included: a
            // caller that stops snapping simply stops reporting, and the marker goes.
            //
            // Driven by a claimed-set rather than a high-water index, because Rent hands
            // back reused instances in no particular order — an index cutoff would retire
            // whichever markers happened to sit past it, including ones just placed.
            for (int i = 0; i < _all.Count; i++)
            {
                var m = _all[i];
                if (m == null) continue;
                if (_claimed.Contains(m)) continue;
                if (m.gameObject.activeSelf) m.gameObject.SetActive(false);
            }

            _claimed.Clear();
            _drawnJoints.Clear();
        }

        private void DrawJointsOf(WallDataTag data)
        {
            for (int end = 0; end < 2; end++)
            {
                int joint = data.JointFor(end);
                if (joint == 0 || !_drawnJoints.Add(joint)) continue;
                DrawConnectedJoint(joint);
            }
        }

        /// <summary>
        /// Mark a joint that still EXISTS, on every member end.
        ///
        /// Which prefab depends on whether it would survive a release right now:
        ///   touching     -> Connected. The joint is holding.
        ///   not touching -> Broken. Still recorded, but the release that follows will
        ///                   sever it, so the player is told BEFORE they commit.
        ///
        /// Drawing nothing in the second case (the old behaviour) meant the markers simply
        /// vanished part-way through a pull, which reads as "no connection here" rather
        /// than "you are about to break this one".
        /// </summary>
        private void DrawConnectedJoint(int joint)
        {
            var members = WallJointRegistry.Members(joint);
            if (members.Count < 2) return;

            // The live verdict — the same test BreakIfSeparated will apply at release, so
            // what the player sees while dragging is exactly what they will get.
            bool holding = StillTouching(joint, members);
            var prefab = holding ? _connectedPrefab : _brokenPrefab;
            var kind = holding ? JointMarkerKind.Connected : JointMarkerKind.Broken;

            // ONE MARKER PER MEMBER END, not one averaged marker for the joint.
            //
            // Averaging put a single marker at the midpoint between the two ends. While the
            // ends coincide that is invisible — but the moment a wall is dragged by its
            // arrow the ends separate, and the marker sat in the empty space BETWEEN the two
            // walls instead of on either of them. That is the "highlight in the centre"
            // the player sees while pulling a joined wall apart.
            //
            // Marking each end also matches what the other two kinds do, so a connection
            // looks the same whether it is holding, being formed, or coming apart.
            WallJointMarker first = null;
            WallJointMarker second = null;
            int drawn = 0;

            for (int i = 0; i < members.Count; i++)
            {
                var m = members[i];
                if (m == null || !m.isActiveAndEnabled || m.Wall == null) continue;

                int end = m.EndAtJoint(joint);
                if (end < 0) continue;

                Vector3 p = WallGeometry.EndPoint(m.Wall, end);
                var marker = Spawn(kind, prefab,
                                   new Vector3(p.x, m.Wall.BottomY + _floorOffset, p.z), null);

                // Pair the first two so a prefab can reach across the joint (draw a link,
                // aim at its opposite number). A junction of three or more still gets a
                // marker on every leg; only the first two are paired to each other.
                drawn++;
                if (first == null) first = marker;
                else if (second == null) second = marker;
            }

            if (drawn < 2) return;

            if (first != null) first.Configure(kind, second);
            if (second != null) second.Configure(kind, first);
        }

        /// <summary>
        /// Do at least two members still meet, by the registry's own rule? Mirrors
        /// BreakIfSeparated's "touching any one member is enough", so a T-junction held by
        /// two of its three legs still reads as connected.
        /// </summary>
        private static bool StillTouching(int joint, IReadOnlyList<WallDataTag> members)
        {
            for (int i = 0; i < members.Count; i++)
            {
                var a = members[i];
                if (a == null || !a.isActiveAndEnabled || a.Wall == null) continue;

                int endA = a.EndAtJoint(joint);
                if (endA < 0) continue;

                for (int k = i + 1; k < members.Count; k++)
                {
                    var b = members[k];
                    if (b == null || !b.isActiveAndEnabled || b.Wall == null) continue;

                    int endB = b.EndAtJoint(joint);
                    if (endB < 0) continue;

                    if (WallGeometry.Measure(a.Wall, endA, b.Wall, endB,
                                             WallJointRegistry.BreakDistance,
                                             WallJointRegistry.MinVerticalOverlap).Touching)
                        return true;
                }
            }
            return false;
        }

        /// <summary>
        /// The wall whose joints should be shown: whatever is being actively edited, else
        /// whatever the selection ray is on.
        ///
        /// A live edit WINS over hover. While an arrow is dragged the ray rests on the arrow
        /// (or wherever the hand happens to point), not on the wall, so keying off hover
        /// alone made the markers disappear during the very gesture whose outcome the player
        /// needs to see. A hand drag has the same problem once the wall leaves the ray.
        /// </summary>
        private WallTag HoveredWall()
        {
            // 1. An arrow resize in progress.
            var resize = GameContext.Get<VRMP.Build.Resize.ResizeController>();
            var dragged = resize != null ? resize.DragTarget : null;
            if (dragged != null)
            {
                var w = dragged.GetComponent<WallTag>();
                if (w != null) return w;
            }

            // 2. A wall held in the hand.
            for (int i = 0; i < WallTag.All.Count; i++)
            {
                var w = WallTag.All[i];
                if (w == null) continue;

                var drag = w.GetComponent<Draggable>();
                if (drag != null && drag.IsBeingDragged) return w;
            }

            // 3. Nothing being edited — fall back to what the ray is on.
            var sel = GameContext.Get<VRMP.Modes.SelectionController>();
            var hovered = sel != null ? sel.Hovered : null;
            return hovered != null ? hovered.GetComponent<WallTag>() : null;
        }

        // --- Breaks -----------------------------------------------------------------------
        // A severed joint leaves nothing in the registry to poll, so the break is caught as
        // an event and its two ends held just long enough to be seen.

        private readonly List<(Vector3 a, Vector3 b, float until)> _breaks = new();

        private void OnJointBroken(Vector3 mine, Vector3 theirs)
        {
            if (!_show) return;

            // One marker on EACH end that came apart. Both used to be placed at the same
            // reported point, which stacked them in the middle instead of marking the two
            // walls — the whole reason the break is reported as a pair.
            _breaks.Add((mine, theirs, Time.time + _breakSeconds));
        }

        private void DrawBreaks()
        {
            for (int i = _breaks.Count - 1; i >= 0; i--)
            {
                if (Time.time >= _breaks[i].until) { _breaks.RemoveAt(i); continue; }

                // The registry reports raw floor level; the same lift the other kinds get
                // has to be applied here too, or break markers alone z-fight with the floor.
                Vector3 a = _breaks[i].a, b = _breaks[i].b;
                a.y += _floorOffset;
                b.y += _floorOffset;

                SpawnPair(JointMarkerKind.Broken, _brokenPrefab, a, b);
            }
        }

        // --- Pool -------------------------------------------------------------------------
        // Instances are reused rather than created per frame: this runs every frame a wall
        // is hovered or dragged, and instantiating there would churn the scene continuously.
        //
        // Keyed by PREFAB, because the pool hands back whatever is next and the three kinds
        // are different objects — reusing a Connected instance as a Broken one would show
        // the wrong prefab entirely.

        // Every instance ever created, for retiring and cleanup.
        private readonly List<WallJointMarker> _all = new();

        // Free lists per prefab — a Connected instance must never be reused as a Broken one.
        private readonly Dictionary<GameObject, List<WallJointMarker>> _pool = new();

        // Claimed THIS frame. Anything absent is retired in LateUpdate.
        private readonly HashSet<WallJointMarker> _claimed = new();

        private readonly HashSet<int> _drawnJoints = new();

        private WallJointMarker Spawn(JointMarkerKind kind, GameObject prefab,
                                      Vector3 pos, WallJointMarker partner)
        {
            if (prefab == null) return null;

            var marker = Rent(prefab);
            if (marker == null) return null;

            marker.transform.SetPositionAndRotation(pos, Quaternion.identity);
            marker.Configure(kind, partner);

            if (!marker.gameObject.activeSelf) marker.gameObject.SetActive(true);
            return marker;
        }

        private void SpawnPair(JointMarkerKind kind, GameObject prefab, Vector3 a, Vector3 b)
        {
            var first = Spawn(kind, prefab, a, null);
            var second = Spawn(kind, prefab, b, first);
            // Link back, so either half can reach the other.
            if (first != null) first.Configure(kind, second);
        }

        private WallJointMarker Rent(GameObject prefab)
        {
            if (!_pool.TryGetValue(prefab, out var free))
            {
                free = new List<WallJointMarker>();
                _pool[prefab] = free;
            }

            // Reuse an instance of THIS prefab that nothing has claimed this frame.
            // Tested against _claimed rather than activeSelf: a marker placed earlier in the
            // SAME frame is still active, and handing it out again would move it and lose
            // the first placement.
            for (int i = 0; i < free.Count; i++)
            {
                var m = free[i];
                if (m == null || _claimed.Contains(m)) continue;
                _claimed.Add(m);
                return m;
            }

            var go = Instantiate(prefab);
            go.name = $"[WallJointMarker] {prefab.name}";

            // Markers sit exactly where walls are built and dragged, so ANY collider would
            // be hit by the wall builder's floor raycast or the hand ray — the bug that
            // already made walls launch themselves off opening frames. Disable before
            // destroying so they leave the physics scene this frame.
            foreach (var col in go.GetComponentsInChildren<Collider>(true))
            {
                col.enabled = false;
                Destroy(col);
            }

            var marker = go.GetComponent<WallJointMarker>();
            if (marker == null) marker = go.AddComponent<WallJointMarker>();

            // Deliberately NOT parented to this component: placement is written in world
            // space, so any rotation or scale on the host would be baked into every marker.
            go.transform.SetParent(null, worldPositionStays: true);
            go.SetActive(false);

            free.Add(marker);
            _all.Add(marker);
            _claimed.Add(marker);
            return marker;
        }

        private void RetireAll()
        {
            for (int i = 0; i < _all.Count; i++)
                if (_all[i] != null && _all[i].gameObject.activeSelf)
                    _all[i].gameObject.SetActive(false);
            _claimed.Clear();
        }

        private void OnDestroy()
        {
            for (int i = 0; i < _all.Count; i++)
                if (_all[i] != null) Destroy(_all[i].gameObject);
            _all.Clear();
            _pool.Clear();
            _claimed.Clear();
        }
    }
}
