// OpeningController.cs
// Cuts window/door openings into walls in three clicks.
//   1. pick "window" or "door" in the palette  (OpeningMenuButton -> BuildManager)
//   2. trigger on a wall face                  -> first corner
//   3. trigger again                           -> second corner, hole is cut
// A door's bottom edge is welded to the foot of the wall automatically.
//
// NOT A MODE, AND NOT A BLOCKER.
// An opening is an ordinary palette item, exactly like a block: "am I cutting?" is just
// "is BuildManager.CurrentOpening set?". There is nothing to switch on or off, and this
// no longer suppresses select/grab/drag the way a modal tool would.
//
// It shares the RIGHT trigger with selection, so the two agree on one rule, asked through
// OpeningPickGate: a click that lands on a WALL marks a corner, anything else is an
// ordinary selection. That way you can pick an opening marker or a block without losing
// the window you have armed.
//
// Secondary (B/Y) cancels an in-progress opening; choosing something else disarms it.

using UnityEngine;
using VRMP.Core;
using VRMP.Core.Undo;
using VRMP.DebugTools;
using VRMP.Net;
using VRMP.Build.Commands;

namespace VRMP.Build.Openings
{
    public class OpeningController : MonoBehaviour
    {
        [Header("Ray (right hand)")]
        [SerializeField] private HandSide _hand = HandSide.Right;
        [SerializeField] private ControllerInputListener _listener;
        [Tooltip("Layers the wall ray may hit. Exclude the frames and opening-marker layers.")]
        [SerializeField] private LayerMask _wallMask = ~0;
        [SerializeField] private float _maxDistance = 20f;
        [SerializeField] private float _triggerThreshold = 0.5f;

        [Header("Palette")]
        [Tooltip("Catalog used to resolve frame prefabs when a room is loaded.")]
        [SerializeField] private OpeningCatalog _catalog;

        [Header("Preview")]
        [SerializeField] private OpeningPreview _preview;

        /// <summary>
        /// What the palette has armed, or null. Read straight from BuildManager so there
        /// is exactly one answer to "what is the player about to place" — blocks and
        /// openings can't both be armed.
        /// </summary>
        public OpeningDefinition Current => GameContext.Get<BuildManager>()?.CurrentOpening;

        public OpeningCatalog Catalog => _catalog;

        /// <summary>True while an opening is armed and we may act on it.</summary>
        public bool Armed
        {
            get
            {
                if (Current == null) return false;

                var mgr = GameContext.Get<VRMP.Modes.InteractionModeManager>();
                if (mgr != null && mgr.Current != VRMP.Modes.InteractionMode.Main) return false;

                return InteractionPermissions.Allows(InteractionAction.SpawnBlock);
            }
        }

        /// <summary>
        /// True between the first and second corner click. CancelOrDeleteController
        /// checks this so Secondary cancels the opening instead of deleting something —
        /// this tool handles its own cancel in HandleButton below.
        /// </summary>
        public bool HasPendingAction => Current != null && _state.Stage != OpeningStage.Idle;

        /// <summary>
        /// Would a trigger pull right now mark an opening corner rather than select
        /// something? True when an opening is armed AND this hand's ray is on a wall.
        ///
        /// SelectionController asks this before treating a click as a selection, so the
        /// two never both act on one press. Both sides call THIS method rather than
        /// re-deriving the rule, the same way the preview and the commit both call
        /// WallOpenings.Validate.
        /// </summary>
        public bool WouldMarkCorner()
        {
            if (!Armed) return false;

            // Mid-placement the second corner is resolved against the locked wall's plane,
            // so the ray need not be on a wall at all — the click is still ours.
            if (_state.Stage != OpeningStage.Idle) return true;

            ResolveRefs();
            if (_handT == null) return false;

            return TryPickWall(new Ray(_handT.position, _handT.forward), out _, out _);
        }

        /// <summary>The hand whose trigger marks corners.</summary>
        public HandSide Hand => _hand;

        /// <summary>
        /// Does this hand's current trigger press belong to the opening tool? GrabHand asks
        /// on its trigger-down edge so holding the trigger while stretching an opening does
        /// not turn into a duplicate-drag of the wall. A press on anything else stays free,
        /// so duplicating works as usual even with a window still armed.
        ///
        /// Both halves are needed because the Update order is not fixed: before this
        /// component has seen the press WouldMarkCorner answers; after it has, the second
        /// corner has already returned the stage to Idle, and the frame stamp answers.
        /// </summary>
        public bool ClaimsPress => _claimFrame == Time.frameCount || WouldMarkCorner();

        private readonly OpeningPlacementState _state = new();
        private Transform _handT;
        private bool _prevTrigger;
        private int _claimFrame = -1;

        private void OnEnable() => GameContext.Register(this);

        private void OnDisable()
        {
            GameContext.Unregister(this);
            UnsubscribeButtons();
        }

        // --- Update ------------------------------------------------------------------------

        private void Update()
        {
            // Disarmed (nothing chosen, wrong mode, or another tool owns the trigger):
            // drop any half-placed opening rather than leaving it dangling.
            if (!Armed)
            {
                if (_state.Stage != OpeningStage.Idle) { _state.Cancel(); _preview?.Hide(); }
                _prevTrigger = false;
                return;
            }

            ResolveRefs();
            if (_handT == null || _listener == null) return;

            // The wall being cut could be destroyed (or a room loaded) mid-placement.
            if (_state.Stage == OpeningStage.FirstCorner && _state.Wall == null)
            {
                _state.Cancel();
                _preview?.Hide();
            }

            var ray = new Ray(_handT.position, _handT.forward);

            if (_state.Stage == OpeningStage.Idle) UpdateIdle(ray);
            else UpdateDragging(ray);

            // Trigger edge — same shape as PinController's.
            bool trig = _listener.Trigger >= _triggerThreshold;
            if (trig && !_prevTrigger && !InputGate.Blocked) OnTriggerPressed(ray);
            _prevTrigger = trig;
        }

        // Looking for a wall to start on.
        private void UpdateIdle(Ray ray)
        {
            if (TryPickWall(ray, out _, out _))
                _preview?.ShowCursor();
            else
                _preview?.Hide();
        }

        // Corner A is down; corner B follows the ray across the locked wall's plane.
        private void UpdateDragging(Ray ray)
        {
            if (!TryProjectOntoWall(_state.Wall, ray, out Vector2 corner)) return;

            _state.UpdatePoint(corner);

            var rect = _state.ToRect();
            bool ok = _state.Wall.Validate(rect, out _);
            _preview?.ShowRect(_state.Wall, rect, ok);
        }

        private void OnTriggerPressed(Ray ray)
        {
            if (_state.Stage == OpeningStage.Idle)
            {
                if (!TryPickWall(ray, out WallOpenings wall, out Vector2 corner)) return;

                var def = Current;
                if (def == null) return;   // Armed already guarantees this, but be safe

                // The definition alone decides whether this opening carries a frame: there
                // is no global override any more, so a window and a door can differ.
                bool frame = def.SpawnFrameByDefault && def.FramePrefab != null;
                _state.Begin(wall, corner, def.Kind, def.Id, frame);
                _claimFrame = Time.frameCount;
                InputGate.Trigger();
                VRMP.Build.Fx.ActionSfx.BuildStep(_handT.position);
                return;
            }

            // Second corner — commit.
            _claimFrame = Time.frameCount;
            var rect = _state.ToRect();
            var target = _state.Wall;

            _state.Cancel();
            _preview?.Hide();
            InputGate.Trigger();

            if (target == null) return;

            if (!target.Validate(rect, out string reason))
            {
                Debug.Log($"[VRMP] Opening rejected: {reason}");
                VRMP.Build.Fx.ActionSfx.Invalid(_handT.position);
                return;
            }

            var cmd = new CutOpeningCommand(target, rect);
            var undo = GameContext.Get<UndoManager>();
            if (undo != null) undo.Execute(cmd); else cmd.Execute();
            VRMP.Build.Fx.ActionSfx.BuildStep(_handT.position);
        }

        // --- Picking ------------------------------------------------------------------------

        /// <summary>
        /// Find a wall under the ray and where on its face the ray landed. Only the two
        /// large faces count — a hit on the top or an end would give a meaningless
        /// rectangle.
        /// </summary>
        private bool TryPickWall(Ray ray, out WallOpenings wall, out Vector2 corner)
        {
            wall = null;
            corner = default;

            // HandRay stands the ray down when the hand is touching something (its ray
            // would start inside that object and report the wall behind, cutting an
            // opening in the wrong place) or is aiming at the menu.
            //
            // Cast from _hand rather than from the passed-in ray: they are the same ray,
            // and going through HandRay is what applies the muting rules.
            var probe = VRMP.Build.HandRay.Cast(_hand, _wallMask, _maxDistance);
            if (!probe.Usable) return false;
            var hit = probe.Hit;

            // Only walls can take openings.
            var wallTransform = ResolveWallRoot(hit.collider);
            if (wallTransform == null) return false;

            // Reject hits on anything but the wall's broad faces (local X).
            Vector3 localNormal = wallTransform.InverseTransformDirection(hit.normal);
            if (Mathf.Abs(localNormal.x) < 0.9f) return false;

            // An existing opening is in the way: that click belongs to selecting THAT
            // opening, not to cutting a new one on top of it. Markers are excluded from
            // _wallMask (they must be, or they would hijack every cut), so they need their
            // own pass — see OpeningDecoration.IsMarkerInFront.
            //
            // Returning false here is what makes the whole thing consistent: the preview
            // cursor stops appearing over a marker, no corner is placed, and
            // WouldMarkCorner() tells SelectionController the press is free — so the
            // marker gets selected instead.
            if (OpeningDecoration.IsMarkerInFront(ray, hit.distance, _maxDistance))
                return false;

            wall = GetOrAddOpenings(wallTransform);
            if (wall == null) return false;

            corner = ToFaceCoords(wall, hit.point);
            return true;
        }

        /// <summary>
        /// Where the ray crosses the locked wall's face, regardless of what it actually
        /// hits. This is what makes overshooting past the wall's end — or sweeping across
        /// a neighbouring wall — behave, instead of retargeting mid-placement. It also
        /// keeps the tool working if the solid BoxCollider is ever swapped for a
        /// hole-aware MeshCollider.
        /// </summary>
        private bool TryProjectOntoWall(WallOpenings wall, Ray ray, out Vector2 corner)
        {
            corner = default;
            if (wall == null) return false;

            Transform t = wall.transform;
            Bounds b = wall.PristineBounds;

            // The face nearer the ray origin, in world space.
            Vector3 originLocal = t.InverseTransformPoint(ray.origin);
            float faceX = originLocal.x >= b.center.x ? b.max.x : b.min.x;

            Vector3 planePoint = t.TransformPoint(new Vector3(faceX, b.center.y, b.center.z));
            Vector3 planeNormal = t.TransformDirection(Vector3.right).normalized;

            var plane = new Plane(planeNormal, planePoint);
            if (!plane.Raycast(ray, out float dist))
            {
                // Ray parallel to (or facing away from) the face — keep the last corner.
                return false;
            }

            corner = ToFaceCoords(wall, ray.GetPoint(dist));
            return true;
        }

        // World point -> normalized (z, y) on the wall face. InverseTransformPoint handles
        // rotation and non-uniform scale exactly, the same way WallTag.EndPoint does.
        private static Vector2 ToFaceCoords(WallOpenings wall, Vector3 worldPoint)
        {
            Bounds b = wall.PristineBounds;
            Vector3 local = wall.transform.InverseTransformPoint(worldPoint);

            return new Vector2(
                Mathf.Clamp01(Mathf.InverseLerp(b.min.z, b.max.z, local.z)),
                Mathf.Clamp01(Mathf.InverseLerp(b.min.y, b.max.y, local.y)));
        }

        // Only objects tagged as walls may be cut.
        private static Transform ResolveWallRoot(Collider col)
        {
            var wallTag = col.GetComponentInParent<VRMP.Build.Parallelepiped.WallTag>();
            return wallTag != null ? wallTag.transform : null;
        }

        // WallOpenings is added on first use, so untouched walls carry no extra component.
        private WallOpenings GetOrAddOpenings(Transform wallRoot)
        {
            var wo = wallRoot.GetComponent<WallOpenings>();
            if (wo == null) wo = wallRoot.gameObject.AddComponent<WallOpenings>();

            // Upgrade the save tag at the same time, so whatever gets cut round-trips.
            VRMP.Build.Parallelepiped.WallDataTag.Ensure(wallRoot.gameObject);

            if (wo.Catalog == null) wo.Catalog = _catalog;
            return wo;
        }

        // --- Refs / buttons ------------------------------------------------------------------

        private bool _subscribed;

        private void ResolveRefs()
        {
            if (_handT == null && XRRigReference.Instance != null)
                _handT = _hand == HandSide.Left
                    ? XRRigReference.Instance.LeftHand
                    : XRRigReference.Instance.RightHand;

            if (_listener == null)
            {
                _listener = ControllerInputListener.For(_hand);
            }

            if (_listener != null && !_subscribed)
            {
                _listener.OnButtonChanged += HandleButton;
                _subscribed = true;
            }
        }

        private void UnsubscribeButtons()
        {
            if (_listener != null && _subscribed) _listener.OnButtonChanged -= HandleButton;
            _subscribed = false;
        }

        private void HandleButton(string button, bool pressed)
        {
            if (Current == null || !pressed) return;
            if (button != "Secondary") return;
            if (_state.Stage == OpeningStage.Idle) return;

            _state.Cancel();
            _preview?.Hide();
            Debug.Log("[VRMP] Opening cancelled.");
        }
    }
}
