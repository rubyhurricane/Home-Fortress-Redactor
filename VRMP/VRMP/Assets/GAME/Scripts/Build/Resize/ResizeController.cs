// ResizeController.cs
// Resize arrows on the selected object (Main mode only).
//
// Arrows appear on whatever SelectionController reports as Primary. Gripping an
// arrow with the right hand scales the object along that one axis; the OPPOSITE
// face stays welded in place, and the object rotates to follow the hand.
//
// --- Interaction with pinned points -------------------------------------------
// A pin is never the scale anchor. The anchor is always geometric (the opposite
// face). Pins only decide WHICH arrows are legal and HOW the object may rotate:
//
//   an arrow is allowed  <=>  dragging it would not move any pinned point
//
// Because pins and bounds are both in root-local unscaled space, that reduces to a
// coordinate comparison (PinState.AllowsAxisResize). The behaviour everyone expects
// then falls out on its own — 1 pin in a corner leaves the 3 arrows growing away
// from it; 2 pins on an edge leave that edge's 2; 3+ pins leave none.
//
// Blocked arrows stay visible in grey rather than disappearing, so the player can
// see which pin is holding them.
//
// With ORTHO on, the dragged END (the face centre) only travels along one ortho axis from
// where it started — the dominant one, as in a plain drag — and the object turns about its
// anchor to reach it. A square object stays square while pulled along its arrow; a slanted
// one keeps its slant, but its end keeps e.g. its height.
//
// Input is GRIP, not trigger: in Main mode the trigger is already select
// (SelectionController) and duplicate-drag (GrabHand.HandleTriggerDuplicate).

using System.Collections.Generic;
using UnityEngine;
using VRMP.Core;
using VRMP.Core.Undo;
using VRMP.DebugTools;
using VRMP.Modes;
using VRMP.Net;

namespace VRMP.Build.Resize
{
    public class ResizeController : MonoBehaviour, IInteractionBlocker
    {
        [Header("Ray (right hand)")]
        [SerializeField] private HandSide _hand = HandSide.Right;
        [SerializeField] private ControllerInputListener _listener;
        [SerializeField] private LayerMask _mask = ~0;
        [SerializeField] private float _maxDistance = 20f;
        [SerializeField] private float _gripThreshold = 0.5f;

        [Header("Arrows")]
        [Tooltip("Shape and size of the arrows. Create one with " +
                 "Assets > Create > VRMP > Resize Arrow Style. Leave empty to use the " +
                 "built-in defaults, overridden by the two fields below.")]
        [SerializeField] private ResizeArrowStyle _arrowStyle;

        [Tooltip("Optional arrow prefab. Must point along +Z. Ignored when a style is " +
                 "assigned — set the prefab on the style instead.")]
        [SerializeField] private GameObject _arrowPrefab;
        [Tooltip("World length of an arrow, in metres. Ignored when a style is assigned.")]
        [SerializeField] private float _arrowLength = 0.22f;
        [Tooltip("Gap between the object's face and the arrow's tail. Ignored when a " +
                 "style is assigned.")]
        [SerializeField] private float _arrowGap = 0.03f;

        [Tooltip("How much wider than the arrow its grab collider is. 1 = exactly the " +
                 "arrow's width (hard to hit at range). Ignored when a style is assigned.")]
        [Range(1f, 4f)]
        [SerializeField] private float _grabRadiusMargin = 1.5f;
        [Tooltip("Extra collider half-width on top of the margin, as a fraction of the " +
                 "arrow's length. Ignored when a style is assigned.")]
        [Range(0f, 0.5f)]
        [SerializeField] private float _grabRadiusPadding = 0.05f;
        [Tooltip("Extra collider length at the tip and tail, as a fraction of the arrow's " +
                 "length. Ignored when a style is assigned.")]
        [Range(0f, 0.5f)]
        [SerializeField] private float _grabLengthPadding = 0.05f;
        [Tooltip("Walls only: how far past the wall's surface the arrows sit, on the " +
                 "player's side. Small — just enough to clear the wall and stay grabbable.")]
        [SerializeField] private float _wallSurfaceGap = 0.02f;
        [SerializeField] private Material _freeMaterial;
        [SerializeField] private Material _hoverMaterial;
        [Tooltip("Grey material for arrows a pinned point forbids.")]
        [SerializeField] private Material _blockedMaterial;

        [Header("Behaviour")]
        [Tooltip("Rotate the object to follow the hand while an arrow is dragged, " +
                 "the same way a pinned grab rotates it.")]
        [SerializeField] private bool _rotateWhileDragging = true;

        // --- IInteractionBlocker ---
        // While the laser is on an arrow (or one is being dragged) the grip belongs to
        // the gizmo, not to dragging the object behind it, and the sticks must hold the
        // selection still. Note this blocks the other hand's grip too for as long as the
        // laser rests on an arrow — acceptable, and it clears as soon as you look away.
        //
        // The trigger is blocked too: with the laser on an arrow, the arrow is what the
        // player is pointing at, and a trigger acting on the object behind it (clone,
        // select) reads as nonsense. Small objects stay reachable because hidden arrows
        // do not count as hovered (RaycastHandle).
        public bool IsBlocking => _hoveredHandle >= 0 || IsDragging;

        public bool Forbids(InteractionAction action) =>
            action == InteractionAction.Drag ||
            action == InteractionAction.Duplicate ||
            action == InteractionAction.SelectForEdit ||
            action == InteractionAction.StickManipulate;

        public bool IsDragging => _dragHandle >= 0;

        /// <summary>Read-only: the laser rests on an arrow (controller hints).</summary>
        public bool IsHovering => _hoveredHandle >= 0;

        /// <summary>What is being resized right now, or null. Lets a target recognise
        /// that the arrows are acting on it (see OpeningMarker).</summary>
        public Transform DragTarget => IsDragging ? _target : null;

        /// <summary>
        /// Which handle is being dragged: axis (0=X, 1=Y, 2=Z) and its outward sign.
        /// False when no drag is running.
        ///
        /// A target that owns its own data model rather than living in its transform
        /// (OpeningMarker) needs this to know which edge the player grabbed, so it can
        /// hold the OPPOSITE edge still. Only these two values are exposed — the rest of
        /// ResizeHandleDef is about this controller's own scaling maths.
        /// </summary>
        public bool TryGetDragHandle(out int axis, out float sign)
        {
            axis = 0;
            sign = 0f;
            if (!IsDragging) return false;

            axis = _dragDef.Axis;
            sign = _dragDef.Sign;
            return true;
        }

        private Transform _handT;
        private bool _prevGrip;

        private Transform _target;
        private ResizeProfile _profile;
        private VRMP.Build.Pin.PinState _pin;
        private Draggable _draggable;   // supplies the type's own positional constraint
        private ResizeShape _shape;
        private Bounds _localBounds;

        private readonly List<ResizeHandleDef> _defs = new();
        private readonly List<ResizeHandleVisual> _handles = new();
        private readonly List<bool> _allowed = new();
        private int _hoveredHandle = -1;

        // The style the pooled arrows were actually built from, and its revision at the
        // time. Either changing means the pool is stale and has to be rebuilt.
        private ResizeArrowStyle _builtStyle;
        private int _builtRevision = -1;

        // Legacy inspector fields folded into a style, so the rest of the class only ever
        // reads one thing. Built once, then kept in sync by ResolveStyle.
        private ResizeArrowStyle _legacyStyle;

        /// <summary>The arrow style in force: the assigned asset, or one synthesised from
        /// the legacy per-controller fields so old scenes look exactly as before.</summary>
        private ResizeArrowStyle Style
        {
            get
            {
                if (_arrowStyle != null) return _arrowStyle;

                if (_legacyStyle == null)
                    _legacyStyle = ScriptableObject.CreateInstance<ResizeArrowStyle>();

                // Cheap enough to refresh every access, and it means dragging the old
                // Length slider in play mode still does something.
                if (!Mathf.Approximately(_legacyStyle.Length, _arrowLength) ||
                    !Mathf.Approximately(_legacyStyle.Gap, _arrowGap) ||
                    !Mathf.Approximately(_legacyStyle.GrabRadiusMargin, _grabRadiusMargin) ||
                    !Mathf.Approximately(_legacyStyle.GrabRadiusPadding, _grabRadiusPadding) ||
                    !Mathf.Approximately(_legacyStyle.GrabLengthPadding, _grabLengthPadding) ||
                    _legacyStyle.Prefab != _arrowPrefab)
                {
                    _legacyStyle.Length = _arrowLength;
                    _legacyStyle.Gap = _arrowGap;
                    _legacyStyle.GrabRadiusMargin = _grabRadiusMargin;
                    _legacyStyle.GrabRadiusPadding = _grabRadiusPadding;
                    _legacyStyle.GrabLengthPadding = _grabLengthPadding;
                    _legacyStyle.Prefab = _arrowPrefab;
                    _legacyStyle.Source = _arrowPrefab != null
                        ? ResizeArrowSource.Prefab
                        : ResizeArrowSource.Procedural;
                    _legacyStyle.Revision++;
                }

                return _legacyStyle;
            }
        }

        // Throw away the pooled arrows when the style they were built from has changed.
        // Arrows are unparented world objects, so they must be destroyed explicitly.
        private void EnsurePoolMatchesStyle()
        {
            var style = Style;
            if (_builtStyle == style && _builtRevision == style.Revision) return;

            foreach (var h in _handles)
                if (h != null) Destroy(h.gameObject);
            _handles.Clear();

            _builtStyle = style;
            _builtRevision = style.Revision;
            _hoveredHandle = -1;
        }

        // --- Drag state ---
        private int _dragHandle = -1;

        // MAGNET → JOINT: the wall end this drag is currently snapped to, carried from
        // ApplyDrag to EndDrag so a released snap becomes a real connection.
        private VRMP.Build.Parallelepiped.WallTag _snapPartner;
        private int _snapPartnerEnd = -1;
        private ResizeHandleDef _dragDef;
        private float _dragStartScale;
        private float _dragStartOffset;

        // Distance along the hand's ray at which the arrow was taken. Held fixed for the
        // drag, so the tracked point moves with the wrist the way a far-grabbed object does.
        private float _grabRayDistance;

        // Where along the hand's ray the laser last touched the hovered arrow. Measured
        // once, at grab time — there is no raycast during the drag.
        private float _hoveredHitDistance;

        // The grabbed spot on the arrow, relative to the dragged face's centre, in the
        // target's ROTATION frame (unscaled metres). It rides with the face as the object
        // scales, and the rotator turns the object so this spot stays on the hand point.
        private Vector3 _grabFromFaceLocal;

        // ORTHO for this drag (null when off): the end's path is snapped to its axes.
        private VRMP.Build.Ortho.OrthoAxes _dragOrtho;
        private Vector3 _handStartPoint, _faceStartWorld;
        private float _dragStartFaceOffset;

        // The ORTHO axis guide (OrthoAxisGuide) for this drag — same threshold as a held
        // object's (Draggable).
        private const float OrthoGuideShowDistance = 0.01f;
        private bool _orthoGuideShown;

        private ConstrainedRotator _rotator;
        private Vector3 _startPos, _startScale;
        private Quaternion _startRot;

        private GrabHand[] _grabHands;
        private static readonly RaycastHit[] _hits = new RaycastHit[32];

        private void OnEnable()
        {
            GameContext.Register(this);
            InteractionPermissions.Register(this);
        }

        private void OnDisable()
        {
            GameContext.Unregister(this);
            InteractionPermissions.Unregister(this);
            CancelDrag();
            Clear();
        }

        private void OnDestroy()
        {
            // Arrows are unparented world objects — clean up the pool explicitly.
            foreach (var h in _handles)
                if (h != null) Destroy(h.gameObject);
            _handles.Clear();

            // Synthesised in code, so nothing else will collect it.
            if (_legacyStyle != null) Destroy(_legacyStyle);
        }

        private void Update()
        {
            ResolveRefs();
            if (_handT == null || _listener == null) { Clear(); return; }

            var mgr = GameContext.Get<InteractionModeManager>();
            if (mgr != null && mgr.Current != InteractionMode.Main) { CancelDrag(); Clear(); return; }

            bool grip = _listener.Grip >= _gripThreshold;

            // An in-progress drag owns everything until the grip is released.
            if (IsDragging)
            {
                if (!grip) { EndDrag(); }
                else
                {
                    UpdateDrag();
                    RefreshPoses();
                    RefreshColors();
                    _prevGrip = grip;
                    return;
                }
            }

            var sel = GameContext.Get<SelectionController>();
            var primary = sel != null ? sel.Primary : null;
            if (primary == null) { Clear(); _prevGrip = grip; return; }

            // The GROUP tool builds a MULTI-selection, and Primary is only its most recent
            // entry — arrows would appear around whichever object was picked last and jump
            // to the next one on every pick, claiming "this is what you are editing" while
            // the player is looking at a set of equally-picked things. The grip that drags
            // an arrow is also the grip that drags objects, which stays available in that
            // mode, so a stray arrow would silently steal it.
            //
            // Grab and duplicate are allowed there precisely because they act on what the
            // hand is POINTING AT, which is unambiguous. Resize acts on Primary, which is
            // not — so it is not the same trade-off, and it stands down.
            //
            // Nothing else does this: ResizeController is gated on InteractionMode, not on
            // InteractionPermissions.
            if (VRMP.Core.ToolModes.IsActive(VRMP.Core.ToolModeId.Group))
            { Clear(); _prevGrip = grip; return; }

            Transform t = primary.transform;

            // A CEILING HAS NO SCALE TO CHANGE. Its transform is held at identity and its
            // geometry lives in the vertices, which are re-derived from the walls it hangs
            // from every frame — so a localScale written here would be visibly ignored,
            // and the position nudge that follows it would be undone by the next follow
            // pass. It is selectable (to be seen and deleted), not resizable; its shape is
            // edited by moving the walls, or its vertices in ceiling mode.
            if (t.GetComponent<VRMP.Ceiling.CeilingSurface>() != null)
            { Clear(); _prevGrip = grip; return; }

            // A hand-held object is being dragged whole — don't offer to resize it.
            if (IsHeldByAnyHand(t)) { Clear(); _prevGrip = grip; return; }

            if (t != _target) SetTarget(t);

            RefreshPoses();

            // Hand within reach of an object: its ray is unreliable (it starts inside the
            // collider and reports what is behind), so stop offering arrows. An arrow
            // drag already in progress is untouched — the early-out for IsDragging runs
            // above, and yanking a live drag away mid-motion would be worse than the bug.
            // Pointing at the menu mutes the ray for the same reason: the arrows sit
            // behind the panel and must not be grabbable through it. Only the GATE comes
            // from HandRay here — the handle test is a non-alloc sweep of its own.
            UpdateEndOn(_handT.forward);

            _hoveredHandle = VRMP.Build.HandRay.Blocked(_hand)
                ? -1
                : RaycastHandle(new Ray(_handT.position, _handT.forward));

            RefreshColors();

            if (grip && !_prevGrip && _hoveredHandle >= 0 && _allowed[_hoveredHandle])
                BeginDrag(_hoveredHandle);

            _prevGrip = grip;
        }

        // --- Target / handle set ---

        private void SetTarget(Transform t)
        {
            _target = t;
            _profile = t.GetComponent<ResizeProfile>();
            _pin = t.GetComponent<VRMP.Build.Pin.PinState>();
            _draggable = t.GetComponent<Draggable>();
            _shape = _profile != null ? _profile.Shape : ResizeProfile.ShapeFor(t);

            _localBounds = ResizeGeometry.LocalBounds(t);
            ResizeGeometry.BuildHandles(_shape, _profile, _localBounds, _defs);

            EnsurePoolMatchesStyle();

            while (_handles.Count < _defs.Count)
                _handles.Add(ResizeHandleVisual.Create(Style));

            _allowed.Clear();
            for (int i = 0; i < _defs.Count; i++) _allowed.Add(true);

            _hoveredHandle = -1;
        }

        // Arrow poses follow the object's current scale/rotation, so they are rebuilt
        // every frame rather than cached.
        private void RefreshPoses()
        {
            if (_target == null) return;

            // Style edits land at any time (Inspector, play mode), not only when the
            // selection changes — so the pool is validated here, every frame, not in
            // SetTarget alone.
            EnsurePoolMatchesStyle();

            var style = Style;
            float length = Mathf.Max(0.005f, style.Length);

            while (_handles.Count < _defs.Count)
                _handles.Add(ResizeHandleVisual.Create(style));

            for (int i = 0; i < _handles.Count; i++)
            {
                bool used = i < _defs.Count;
                _handles[i].SetVisible(used);
                if (!used) continue;

                var d = _defs[i];
                Vector3 faceWorld = _target.TransformPoint(d.FaceLocal);
                Vector3 outward = OutwardWorld(_target, d);

                Vector3 pos;
                if (_shape == ResizeShape.Wall)
                {
                    // A wall's arrows must never reach past the line it was built along,
                    // so the arrow sits INSIDE the wall's own length with its tip on the
                    // end face. That would bury it in the wall, so it is also lifted off
                    // the surface on the player's side — the visual and its collider move
                    // together, which is what makes it grabbable there.
                    pos = faceWorld - outward * length + WallLateralOffset(style, length);
                }
                else
                {
                    pos = faceWorld + outward * style.Gap;
                }

                _handles[i].SetPose(pos, outward, length);
            }
        }

        // Sideways shift for wall arrows: out through the wall's thickness, on whichever
        // side the player's head is.
        private Vector3 WallLateralOffset(ResizeArrowStyle style, float length)
        {
            // Thickness is the wall's local X (BoxBuildState: X = width/thickness).
            Vector3 axis = _target.rotation * Vector3.right;
            float half = Mathf.Abs(_target.localScale.x) * _localBounds.extents.x;

            // Clear the arrow's own girth too, or half of it sinks into the wall. The
            // girth comes from the style — a custom mesh reports the radius it measured,
            // so a fat authored head is cleared as well as the generated cone.
            //
            // UnitGrabRadius, not UnitRadius: the trigger box is wider than the visual,
            // and it is the box the laser actually has to reach. Clearing only the
            // visible arrow would leave the box buried in the wall, so the wall's own
            // collider would swallow the ray on exactly the side the player aims from.
            float clearance = half + style.UnitGrabRadius * length + _wallSurfaceGap;

            var head = XRRigReference.Instance != null ? XRRigReference.Instance.Head : null;
            float sign = 1f;
            if (head != null && Vector3.Dot(head.position - _target.position, axis) < 0f)
                sign = -1f;

            return axis * (sign * clearance);
        }

        // --- End-on arrows ---------------------------------------------------------
        // An arrow pointing (almost) straight along the laser is seen tip-first: a fat
        // disc of trigger box parked right in front of its own face. On a small object
        // that disc covers the WHOLE object, so the laser could never reach it — no
        // clone, no grab, no select, since a hovered arrow takes all of those. Such an
        // arrow is also the hardest one to drag meaningfully (straight at yourself).
        // So, like the axis handles of an editor gizmo, it stands down: greyed, not
        // hoverable, until the player looks at the object a little from the side.
        //
        // A constant, not a serialized field: a field added now would load as 0 from
        // the already-saved prefab and switch every arrow off.
        private const float EndOnAngleDeg = 25f;
        private static readonly float EndOnCos = Mathf.Cos(EndOnAngleDeg * Mathf.Deg2Rad);

        private readonly List<bool> _endOn = new();

        private void UpdateEndOn(Vector3 rayDir)
        {
            while (_endOn.Count < _defs.Count) _endOn.Add(false);

            for (int i = 0; i < _defs.Count; i++)
            {
                bool endOn = false;
                if (i < _handles.Count && _target != null)
                    endOn = Mathf.Abs(Vector3.Dot(OutwardWorld(_target, _defs[i]), rayDir)) > EndOnCos;
                _endOn[i] = endOn;
            }
        }

        private bool IsEndOn(int i) => i >= 0 && i < _endOn.Count && i < _defs.Count && _endOn[i];

        // Grey out any arrow whose drag would move a pinned point, or that is end-on.
        private void RefreshColors()
        {
            // Pins can be added or removed at any time by the PIN tool.
            if (_target != null && _pin == null)
                _pin = _target.GetComponent<VRMP.Build.Pin.PinState>();

            for (int i = 0; i < _defs.Count && i < _handles.Count; i++)
            {
                _allowed[i] = IsHandleAllowed(_defs[i]);

                Material m = !_allowed[i] || IsEndOn(i) ? Blocked
                           : (i == _hoveredHandle ? Hover : Free);
                _handles[i].SetMaterial(m);
            }
        }

        // --- Materials -------------------------------------------------------------
        // Inspector-assigned materials win. Falling back to generated ones means the
        // controller works the moment the script is dropped on a GameObject, with no
        // wiring — useful given arrows are meant to be self-evident.

        private Material _fallbackFree, _fallbackHover, _fallbackBlocked;

        private Material Free => _freeMaterial != null
            ? _freeMaterial
            : _fallbackFree ??= MakeMaterial(new Color(0.25f, 0.65f, 1f));

        private Material Hover => _hoverMaterial != null
            ? _hoverMaterial
            : _fallbackHover ??= MakeMaterial(new Color(1f, 0.85f, 0.2f));

        private Material Blocked => _blockedMaterial != null
            ? _blockedMaterial
            : _fallbackBlocked ??= MakeMaterial(new Color(0.45f, 0.45f, 0.45f));

        private static Material MakeMaterial(Color c)
        {
            // URP first (the pipeline this project is moving to), then built-in.
            Shader s = Shader.Find("Universal Render Pipeline/Unlit")
                    ?? Shader.Find("Unlit/Color")
                    ?? Shader.Find("Standard");

            var m = new Material(s) { color = c };
            if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", c);
            return m;
        }

        // The whole rule, in one place.
        private bool IsHandleAllowed(ResizeHandleDef d)
        {
            if (_pin == null) return true;

            return d.CoupledRadius
                ? _pin.AllowsRadiusResize(d.AnchorPointLocal.x, d.AnchorPointLocal.z)
                : _pin.AllowsAxisResize(d.Axis, d.AnchorLocal);
        }

        /// <summary>
        /// The point this drag tracks: the tip of the hand's ray, held at the distance the
        /// arrow was grabbed at. This is what the hand "is" for the duration of the drag.
        ///
        /// Using the ray tip rather than the hand itself is what makes an arrow keep up
        /// with the hand. Arrows are grabbed at a distance, and at distance D a wrist turn
        /// of a few degrees sweeps the tip several centimetres while the hand barely
        /// translates — so tracking the hand alone made every distant drag feel geared down.
        /// </summary>
        private Vector3 HandPoint() => _handT.position + _handT.forward * _grabRayDistance;

        /// <summary>The spot on the arrow that was grabbed, where it is on the object NOW.</summary>
        private Vector3 GrabWorld() =>
            _target.TransformPoint(_dragDef.FaceLocal) + _target.rotation * _grabFromFaceLocal;

        /// <summary>
        /// How many world metres one unit of the target's localScale is worth along
        /// <paramref name="axis"/> — i.e. the parent's accumulated scale on that axis.
        ///
        /// Needed because localScale is expressed in the parent's units while the drag is
        /// measured in world metres. Returns 1 for an object with no parent (or an unscaled
        /// one), so the ordinary case is untouched.
        ///
        /// The axis is taken from the PARENT's lossy scale rather than the target's, and by
        /// the target's own axis index, so a rotated wall still reports the scale that
        /// actually applies to the axis being dragged.
        /// </summary>
        private float ParentScaleAlong(int axis)
        {
            var parent = _target != null ? _target.parent : null;
            if (parent == null) return 1f;

            Vector3 s = parent.lossyScale;
            return Mathf.Max(1e-4f, Mathf.Abs(s[axis]));
        }

        // Outward direction of an arrow in world space. Built from rotation alone so
        // the object's non-uniform scale can't skew it.
        private static Vector3 OutwardWorld(Transform t, ResizeHandleDef d)
        {
            Vector3 axis = Vector3.zero;
            axis[d.Axis] = d.Sign;
            return t.rotation * axis;
        }

        // --- Drag ---

        private void BeginDrag(int index)
        {
            _dragHandle = index;
            _dragDef = _defs[index];

            // Each drag decides its own connection from scratch.
            _snapPartner = null;
            _snapPartnerEnd = -1;

            CaptureDetachingPartners();
            SnapshotJointNeighbours();

            _startPos = _target.position;
            _startRot = _target.rotation;
            _startScale = _target.localScale;

            _dragStartScale = _target.localScale[_dragDef.Axis];

            Vector3 anchorWorld = _target.TransformPoint(_dragDef.AnchorPointLocal);

            // Grab the arrow at the point on the hand's RAY where the handle actually is,
            // and hold that distance for the drag. An arrow is taken from across the room,
            // so tracking the bare hand position made the drag feel heavily damped: a held
            // object at distance D sweeps D*angle when the wrist turns, while the hand
            // itself has barely moved. Following the ray's tip restores the 1:1 feel that
            // a grabbed object has (Draggable's far grab keeps its distance the same way).
            //
            // The distance is where the laser actually TOUCHED the arrow, not the depth of
            // the face centre: the latter put the tracked point beside the arrow (for a wall
            // by half its thickness), and that offset turned into an error that grew with
            // every metre the player walked.
            _grabRayDistance = Mathf.Max(0.05f, _hoveredHitDistance);
            _grabFromFaceLocal = Quaternion.Inverse(_target.rotation) *
                                 (HandPoint() - _target.TransformPoint(_dragDef.FaceLocal));

            _dragStartOffset = Vector3.Dot(HandPoint() - anchorWorld, OutwardWorld(_target, _dragDef));

            // ORTHO is read once per drag, so flipping the toggle mid-drag cannot jump the
            // object between the two tracking rules.
            var ortho = GameContext.Get<VRMP.Build.Ortho.OrthoAxes>();
            _dragOrtho = ortho != null && ortho.OrthoEnabled ? ortho : null;
            _handStartPoint = HandPoint();
            _faceStartWorld = _target.TransformPoint(_dragDef.FaceLocal);
            _dragStartFaceOffset = Vector3.Dot(_faceStartWorld - anchorWorld, OutwardWorld(_target, _dragDef));

            // Floor-anchored types (walls) may only turn about world up, never tilt.
            bool yawOnly = _draggable != null && _draggable.KeepsUpright;

            // A profile may forbid rotation outright (an opening can only face the way its
            // wall does), on top of the global switch.
            bool mayRotate = _rotateWhileDragging && (_profile == null || _profile.AllowRotation);

            // Only the hand's POSITION is tracked, deliberately. An arrow drag points the
            // object where the hand takes it; inheriting the wrist's orientation as well
            // made a resize tumble the object according to how the controller happened to
            // be held.
            // At this moment GrabWorld() == HandPoint(), so the first Align is a no-op and
            // taking hold never snaps the object.
            _rotator = mayRotate
                ? ConstrainedRotator.Begin(_pin, anchorWorld, yawOnly)
                : null;

            Debug.Log($"[VRMP] Resize begin: {_target.name} axis={_dragDef.Axis} sign={_dragDef.Sign}");
        }

        private void UpdateDrag()
        {
            if (_target == null) { CancelDrag(); return; }

            var d = _dragDef;

            // 1. Rotate first, so the grabbed spot faces the hand point again. Absolute,
            //    from the current pose — any drift is corrected next frame instead of
            //    accumulating. The anchor point moves when the pivot is a pin, so it is
            //    recomputed and handed in fresh each frame.
            //
            //    ORTHO: it is the object's END (the dragged face's centre) that is
            //    constrained, not the grabbed spot — the hand's travel since the grab is
            //    snapped to the dominant ortho axis and applied to where the end started.
            //    The face centre lies on the anchor->face axis, so once it is aligned the
            //    scale below puts it exactly on that point. A slanted object is therefore
            //    NOT squared up to the grid; only the end's path is.
            Vector3 handPoint = HandPoint();
            Vector3 trackPoint, objectPoint;
            float baseOffset;
            if (_dragOrtho != null)
            {
                Vector3 handDelta = handPoint - _handStartPoint;
                trackPoint = _dragOrtho.SnapPosition(_faceStartWorld, _faceStartWorld + handDelta);

                // The same dash-dot axis line a held object shows, through where the end
                // started. Past 1 cm of hand travel only — below it the dominant axis is
                // tremor and the line would flick between axes.
                if (_orthoGuideShown || handDelta.sqrMagnitude > OrthoGuideShowDistance * OrthoGuideShowDistance)
                {
                    _orthoGuideShown = true;
                    VRMP.Build.Ortho.OrthoAxisGuide.Show(this, _faceStartWorld,
                        _dragOrtho.DominantAxis(handDelta));
                }
                objectPoint = _target.TransformPoint(d.FaceLocal);
                baseOffset = _dragStartFaceOffset;
            }
            else
            {
                trackPoint = handPoint;
                objectPoint = GrabWorld();
                baseOffset = _dragStartOffset;
            }
            _rotator?.Align(_target, objectPoint, trackPoint, _target.TransformPoint(d.AnchorPointLocal));

            // 2. Scale so the dragged face tracks the hand 1:1 along the arrow.
            Vector3 anchorWorld = _target.TransformPoint(d.AnchorPointLocal);
            float offset = Vector3.Dot(trackPoint - anchorWorld, OutwardWorld(_target, d));

            // localScale is measured in the PARENT's units, but the offset above is in world
            // metres, so a scaled parent has to be divided out. An opening marker is a child
            // of its wall: inside a 4 m wall every hand movement was being geared down 4x,
            // which is exactly the "multiplier" that made openings crawl. Objects parented
            // to the unscaled world pivot have parentScale 1 and are unaffected.
            float span = d.HalfSpan * ParentScaleAlong(d.Axis);

            float newScale = _dragStartScale + (offset - baseOffset) / span;

            float minSize = _profile != null ? _profile.MinSize : ResizeProfile.DefaultMinSize;
            float maxSize = _profile != null ? _profile.MaxSize : 10f;

            // Min/Max are world metres too, so they divide by the same span — otherwise a
            // marker in a big wall would clamp at the wrong size.
            newScale = Mathf.Clamp(newScale, minSize / span, maxSize / span);

            // MAGNET: pull the moving end onto a nearby wall end. Done after the rotator
            // ran (OutwardWorld depends on this frame's rotation) and before the scale is
            // applied. A wall's face centre is already on the centreline, so unlike the
            // build path there is no corner offset to undo here.
            //
            // Snapping the LENGTH alone (projecting onto the old outward direction) is
            // not enough — if the wall isn't already pointing at the neighbour, the
            // projected distance is shorter than the true distance, so the wall stretches
            // toward the target without ever actually reaching it. The wall must also be
            // TURNED to face the snapped point, pivoting about the anchor (the fixed end)
            // so that end doesn't move.
            if (_shape == ResizeShape.Wall)
            {
                var magnet = GameContext.Get<VRMP.Build.Magnet.MagnetSnap>();
                if (magnet != null && magnet.MagnetEnabled)
                {
                    // span, not HalfSpan: these convert between WORLD distances and scale,
                    // so they use the same parent-corrected factor as the drag above.
                    Vector3 outward = OutwardWorld(_target, d);
                    Vector3 movingEnd = anchorWorld + outward * (newScale * span);

                    // Re-arm the magnet for any partner this end has now clearly left.
                    UpdateDetachEscapes(movingEnd, magnet.Radius);

                    // _target is excluded so a wall can't snap to its own far end.
                    // The partner is captured (not just the position) so the snap can
                    // become a lasting joint when the drag ends — dragging an end onto a
                    // neighbour is the same structural statement as building into it.
                    if (magnet.TrySnapEndpoint(movingEnd, _target, TargetFloor(), out var snapped,
                                               out var snapWall, out int snapEnd) &&
                        !IsDetachingFrom(snapWall))
                    {
                        _snapPartner = snapWall;
                        _snapPartnerEnd = snapEnd;

                        Vector3 toSnapped = snapped - anchorWorld;
                        if (toSnapped.sqrMagnitude > 1e-8f)
                        {
                            // Turn about the anchor so outward faces the snapped point
                            // exactly (yaw only — KeepsUpright objects never tilt).
                            float turn = ConstrainedRotator.HandAngleAboutAxis(snapped, anchorWorld, Vector3.up)
                                       - ConstrainedRotator.HandAngleAboutAxis(anchorWorld + outward, anchorWorld, Vector3.up);
                            ConstrainedRotator.RotateAbout(_target, anchorWorld,
                                Quaternion.AngleAxis(turn, Vector3.up));

                            outward = OutwardWorld(_target, d);
                            newScale = toSnapped.magnitude / span;
                        }

                        // Re-clamp: the magnet must not drag it past Min/MaxSize.
                        newScale = Mathf.Clamp(newScale, minSize / span, maxSize / span);

                        // Show BOTH ends that are about to join. The moving wall is real
                        // here (unlike while building), so its own underside is the height
                        // the marker belongs at.
                        //
                        // WHERE THIS WALL'S END WILL BE, not where the hand is.
                        //
                        // `movingEnd` above is a PREDICTION from the raw hand input, made
                        // before the snap adjusts anything — and the scale is not written to
                        // the transform until much later in this method. Reporting it made
                        // the marker chase the cursor instead of sitting on the wall.
                        //
                        // The lines above have just turned the wall toward the snapped point
                        // and set newScale so its end reaches exactly that far, so recompute
                        // the end from those settled values. `snapped` is no good either: it
                        // carries the PARTNER'S x/z, which would stack both halves of the
                        // pair on the partner's end.
                        Vector3 snappedEnd = anchorWorld + OutwardWorld(_target, d) * (newScale * span);

                        var markers = GameContext.Get<VRMP.Build.Parallelepiped.WallJointMarkers>();
                        var selfWall = _target.GetComponent<VRMP.Build.Parallelepiped.WallTag>();
                        if (markers != null && selfWall != null)
                            markers.ReportSnap(snappedEnd, selfWall.BottomY, snapWall, snapEnd);
                    }
                    else
                    {
                        // Pulled back out of range: forget the partner, or releasing here
                        // would weld the wall to a neighbour it is no longer touching.
                        _snapPartner = null;
                        _snapPartnerEnd = -1;
                    }
                }
            }

            // Apply, then translate by however far the anchor drifted — this keeps the
            // anchored face welded regardless of pivot offset or bounds asymmetry.
            Vector3 before = _target.TransformPoint(d.AnchorPointLocal);

            // A GROUP scales UNIFORMLY, whichever arrow is pulled.
            //
            // Not a cosmetic choice. A member rotated relative to a non-uniformly scaled
            // parent is a SHEAR, which no localScale Vector3 can represent — Unity
            // approximates it, and RoomSaveManager.Capture (which divides parent scales back
            // out to keep the saved value pivot-relative) cannot reproduce it either, so
            // the group would come back from a save subtly wrong. Under a uniform root
            // scale both are exact for any member rotation.
            Vector3 s = _target.localScale;
            if (_target.GetComponent<VRMP.Build.Group.GroupRootTag>() != null)
                s = Vector3.one * newScale;
            else if (d.CoupledRadius) { s[0] = newScale; s[2] = newScale; }
            else s[d.Axis] = newScale;
            _target.localScale = s;

            _target.position += before - _target.TransformPoint(d.AnchorPointLocal);

            // 3. Let the object re-assert its own rule. A wall snaps its base back onto
            //    the floor for the NEW height/scale, exactly as it does while dragged
            //    (DraggableWall.ConstrainTarget). Plain blocks are unaffected.
            if (_draggable != null)
                _target.position = _draggable.ApplyPositionConstraint(_target.position);
        }

        private void EndDrag()
        {
            HideOrthoGuide();

            // An opening marker is only a VIEW of a hole: its transform is re-derived from
            // the OpeningRect every frame, and it may not even exist at undo time (the edit
            // toggle can be off). So it records an undo entry carrying the rect itself, and
            // a ScaleCommand must not also be written.
            var marker = _target != null
                ? _target.GetComponent<VRMP.Build.Openings.OpeningMarker>()
                : null;

            if (marker != null)
            {
                marker.RecordResizeUndo();
                _dragHandle = -1;
                _rotator = null;
                _snapPartner = null;
                _snapPartnerEnd = -1;
                return;
            }

            // The end that was dragged onto a neighbour is now genuinely connected to it.
            // Recorded before the undo entry below simply so the joint exists by the time
            // anything reacts to the scale change.
            CommitSnapJoint();

            // SETTLE THE JOINTS THAT SURVIVED, exactly as a hand drag does every frame.
            //
            // DraggableWall.UpdateDrag runs the solver continuously, so a wall dragged by
            // hand always leaves its neighbours sitting on their shared points. The arrow
            // path never ran it at all: stretching an end moved THIS wall only, and any
            // joint that was not broken above was left geometrically stale — the record
            // said "joined" while the ends sat apart on screen. The next time either wall
            // moved, the solver finally acted on that record and yanked the neighbour back,
            // which is the connection appearing to restore itself after the release.
            //
            // Running it here, after CommitSnapJoint, means the two agree at rest: joints
            // that were genuinely pulled apart are already gone, and whatever remains is
            // made true on screen.
            PropagateSurvivingJoints();

            if (_target != null &&
                (_target.position != _startPos ||
                 _target.rotation != _startRot ||
                 _target.localScale != _startScale))
            {
                var undo = GameContext.Get<UndoManager>();

                // PropagateSurvivingJoints may have moved joined neighbours, so the undo
                // entry has to carry them too — otherwise undoing the resize would restore
                // this wall and leave every neighbour it dragged along sitting where the
                // solver put them. DraggableWall.RecordUndo does the same for hand drags.
                var self = new Commands.ScaleCommand(
                    _target, _startPos, _startRot, _startScale,
                    _target.position, _target.rotation, _target.localScale);

                undo?.Record(BuildResizeUndo(self));
            }

            _dragHandle = -1;
            _rotator = null;
        }

        /// <summary>
        /// Turn a released magnet snap into a lasting joint, so a wall dragged onto a
        /// neighbour by its end arrow is connected exactly as a wall built into it is.
        /// </summary>
        // The walls this wall was ALREADY joined to when the drag began.
        //
        // Pulling an end off its neighbour is how a connection is broken, but the magnet
        // radius (0.35) is wider than BreakDistance (0.25), so the neighbour you were
        // detaching from immediately re-latched and snapped the end straight back onto it.
        // The joint then survived the whole gesture — it was re-committed at release — and
        // the break effect never played, because nothing was ever actually separated.
        //
        // So a partner you are leaving is excluded from the magnet for the rest of THAT
        // drag. Re-connecting to it is still one grab away; it just cannot happen by
        // accident in the middle of deliberately pulling away.
        private readonly List<Transform> _detachingFrom = new();

        // --- Undo across joints ---------------------------------------------------------
        // Settling the joints on release moves the NEIGHBOURS, so the undo entry has to
        // carry them. Snapshots are taken when the drag begins, not at release, so a
        // neighbour whose joint is broken part-way through is still restorable — the same
        // reasoning as DraggableWall's.

        private readonly List<Transform> _jointNeighbours = new();
        private readonly List<Vector3> _jnPos = new();
        private readonly List<Quaternion> _jnRot = new();
        private readonly List<Vector3> _jnScale = new();

        // The floor the dragged wall stands on, so the magnet offers only walls on that storey.
        // Null (unknown) makes the magnet fall back to a height test.
        private VRMP.Floor.FloorLevel TargetFloor()
        {
            var data = _target != null ? _target.GetComponent<VRMP.Build.Parallelepiped.WallDataTag>() : null;
            if (data == null) return null;
            if (!data.HasFloor) data.BindFloorFromGeometry();
            return data.HasFloor ? data.Floor : null;
        }

        private void SnapshotJointNeighbours()
        {
            _jointNeighbours.Clear(); _jnPos.Clear(); _jnRot.Clear(); _jnScale.Clear();

            if (_shape != ResizeShape.Wall || _target == null) return;

            var data = _target.GetComponent<VRMP.Build.Parallelepiped.WallDataTag>();
            if (data == null) return;

            for (int end = 0; end < 2; end++)
            {
                var members = VRMP.Build.Parallelepiped.WallJointRegistry.Members(data.JointFor(end));
                for (int i = 0; i < members.Count; i++)
                {
                    var m = members[i];
                    if (m == null || m == data || !m.isActiveAndEnabled) continue;
                    if (_jointNeighbours.Contains(m.transform)) continue;   // T-junction: once each

                    _jointNeighbours.Add(m.transform);
                    _jnPos.Add(m.transform.position);
                    _jnRot.Add(m.transform.rotation);
                    _jnScale.Add(m.transform.localScale);
                }
            }
        }

        /// <summary>
        /// Combine this wall's own resize with any neighbour the joint settle moved, so one
        /// undo puts the whole connection back. Returns the bare command when nothing else
        /// actually changed.
        /// </summary>
        private IUndoableCommand BuildResizeUndo(IUndoableCommand self)
        {
            var parts = new List<IUndoableCommand>();
            if (self != null) parts.Add(self);

            for (int i = 0; i < _jointNeighbours.Count; i++)
            {
                var t = _jointNeighbours[i];
                if (t == null) continue;

                // Unchanged neighbours contribute nothing.
                if (t.position == _jnPos[i] && t.rotation == _jnRot[i] &&
                    t.localScale == _jnScale[i]) continue;

                parts.Add(new Commands.ScaleCommand(
                    t, _jnPos[i], _jnRot[i], _jnScale[i],
                    t.position, t.rotation, t.localScale));
            }

            _jointNeighbours.Clear();

            if (parts.Count == 1) return parts[0];
            return new CompositeCommand(parts);
        }

        /// <summary>
        /// Pull the neighbours of every joint this wall still has back onto their shared
        /// points — the settle step a hand drag performs continuously and the arrow path
        /// never did.
        ///
        /// Runs AFTER CommitSnapJoint so it only ever acts on connections that survived the
        /// release: a joint the player genuinely pulled apart has already been detached and
        /// is not reached here.
        /// </summary>
        private void PropagateSurvivingJoints()
        {
            if (_shape != ResizeShape.Wall || _target == null) return;

            var data = _target.GetComponent<VRMP.Build.Parallelepiped.WallDataTag>();
            if (data == null) return;

            VRMP.Build.Parallelepiped.WallJointSolver.PropagateFrom(data);
        }

        /// <summary>
        /// Is this the wall we are in the middle of pulling away from?
        ///
        /// The exclusion is not permanent: once the end has been taken clearly outside the
        /// magnet's reach, the player has finished detaching, and bringing it back is a new
        /// intent to connect. Without that release the neighbour would stay un-snappable for
        /// the whole drag, so you could never change your mind without letting go first.
        /// </summary>
        private bool IsDetachingFrom(VRMP.Build.Parallelepiped.WallTag wall)
        {
            if (wall == null) return false;

            int i = _detachingFrom.IndexOf(wall.transform);
            if (i < 0) return false;

            if (_leftDetachRange.Contains(wall.transform))
            {
                // Already escaped once — the magnet is live again for this wall.
                _detachingFrom.RemoveAt(i);
                return false;
            }
            return true;
        }

        // Partners whose range the dragged end has left at least once this drag.
        private readonly List<Transform> _leftDetachRange = new();

        /// <summary>
        /// Note which excluded partners the moving end is now clear of. Called every drag
        /// frame with the end's current position, BEFORE the snap test.
        /// </summary>
        private void UpdateDetachEscapes(Vector3 movingEnd, float magnetRadius)
        {
            if (_detachingFrom.Count == 0) return;

            // A margin past the magnet radius, so hovering exactly at the boundary cannot
            // flicker between escaped and not.
            float clearSqr = (magnetRadius * 1.5f) * (magnetRadius * 1.5f);

            for (int i = 0; i < _detachingFrom.Count; i++)
            {
                var t = _detachingFrom[i];
                if (t == null || _leftDetachRange.Contains(t)) continue;

                var w = t.GetComponent<VRMP.Build.Parallelepiped.WallTag>();
                if (w == null) continue;

                // Horizontal distance to the nearer of the partner's two ends.
                float best = Mathf.Min(FlatSqr(movingEnd, w.EndA), FlatSqr(movingEnd, w.EndB));
                if (best > clearSqr) _leftDetachRange.Add(t);
            }
        }

        private static float FlatSqr(Vector3 a, Vector3 b)
        {
            float dx = a.x - b.x, dz = a.z - b.z;
            return dx * dx + dz * dz;
        }

        private void CaptureDetachingPartners()
        {
            _detachingFrom.Clear();
            _leftDetachRange.Clear();

            if (_shape != ResizeShape.Wall || _target == null) return;

            var data = _target.GetComponent<VRMP.Build.Parallelepiped.WallDataTag>();
            if (data == null) return;

            for (int end = 0; end < 2; end++)
            {
                var members = VRMP.Build.Parallelepiped.WallJointRegistry.Members(data.JointFor(end));
                for (int i = 0; i < members.Count; i++)
                {
                    var m = members[i];
                    if (m == null || m == data || m.Wall == null) continue;
                    if (!_detachingFrom.Contains(m.transform)) _detachingFrom.Add(m.transform);
                }
            }
        }

        private void CommitSnapJoint()
        {
            var partner = _snapPartner;
            int partnerEnd = _snapPartnerEnd;
            _snapPartner = null;
            _snapPartnerEnd = -1;

            if (_shape != ResizeShape.Wall || _target == null) return;

            // Whatever else happens, an end that was pulled OFF its neighbour stops being
            // joined to it. This is the release that visually broke the connection, so it
            // is where the bookkeeping must catch up — leaving it for later meant the
            // stale joint sprang back the next time the wall was grabbed.
            var selfDataForBreak = _target.GetComponent<VRMP.Build.Parallelepiped.WallDataTag>();
            if (selfDataForBreak != null)
                VRMP.Build.Parallelepiped.WallJointRegistry.BreakSeparated(selfDataForBreak);

            if (partner == null || partnerEnd < 0) return;
            if (partner.transform == _target) return;   // never join a wall to itself

            var self = _target.GetComponent<VRMP.Build.Parallelepiped.WallTag>();
            if (self == null) return;

            // WHICH end of this wall moved? Resolved by geometry rather than from the
            // handle's axis sign: the magnet may have TURNED the wall about its anchor, so
            // the moving end is simply whichever endpoint now sits nearer the partner.
            Vector3 target = partnerEnd == 0 ? partner.EndA : partner.EndB;
            int myEnd = (self.EndA - target).sqrMagnitude <= (self.EndB - target).sqrMagnitude
                ? 0 : 1;

            var selfData = VRMP.Build.Parallelepiped.WallDataTag.Ensure(_target.gameObject);
            if (selfData.WallUid == 0)
                selfData.WallUid = VRMP.Build.Parallelepiped.WallJointRegistry.NewWallUid();

            var partnerData = VRMP.Build.Parallelepiped.WallDataTag.Ensure(partner.gameObject);
            if (partnerData.WallUid == 0)
                partnerData.WallUid = VRMP.Build.Parallelepiped.WallJointRegistry.NewWallUid();

            VRMP.Build.Parallelepiped.WallJointRegistry.Join(
                selfData, myEnd, partnerData, partnerEnd);
        }

        private void CancelDrag()
        {
            HideOrthoGuide();
            _dragHandle = -1;
            _rotator = null;
        }

        private void HideOrthoGuide()
        {
            if (!_orthoGuideShown) return;
            _orthoGuideShown = false;
            VRMP.Build.Ortho.OrthoAxisGuide.Hide(this);
        }

        // --- Handle picking (arrow colliders are triggers, so they need their own pass) ---

        private int RaycastHandle(Ray ray)
        {
            int count = Physics.RaycastNonAlloc(ray, _hits, _maxDistance, _mask,
                                                QueryTriggerInteraction.Collide);
            // An arrow hidden behind something solid is not under the laser. Without this
            // the arrow on the FAR side of a small object — sitting on the very ray that
            // passes through the object — counted as hovered, so the grip resized via an
            // arrow the player could not even see instead of grabbing the object.
            float occluder = float.MaxValue;
            for (int h = 0; h < count; h++)
            {
                var c = _hits[h].collider;
                if (c.isTrigger) continue;   // arrows and other triggers do not occlude
                if (_hits[h].distance < occluder) occluder = _hits[h].distance;
            }

            float best = float.MaxValue;
            int found = -1;

            for (int h = 0; h < count; h++)
            {
                var visual = _hits[h].collider.GetComponentInParent<ResizeHandleVisual>();
                if (visual == null || _hits[h].distance >= best) continue;
                if (_hits[h].distance > occluder) continue;

                int index = _handles.IndexOf(visual);
                if (index < 0 || index >= _defs.Count) continue;
                if (!_handles[index].gameObject.activeSelf) continue;
                if (IsEndOn(index)) continue;   // seen tip-first: stands down, see UpdateEndOn

                best = _hits[h].distance;
                found = index;
            }

            if (found >= 0) _hoveredHitDistance = best;
            return found;
        }

        // --- Housekeeping ---

        private void Clear()
        {
            _target = null;
            _profile = null;
            _pin = null;
            _draggable = null;
            _defs.Clear();
            _allowed.Clear();
            _hoveredHandle = -1;
            foreach (var h in _handles) if (h != null) h.SetVisible(false);
        }

        private bool IsHeldByAnyHand(Transform t)
        {
            if (_grabHands == null) return false;
            foreach (var g in _grabHands)
                if (g != null && g.HeldTransform == t) return true;
            return false;
        }

        private void ResolveRefs()
        {
            if (_handT == null && XRRigReference.Instance != null)
                _handT = _hand == HandSide.Left
                    ? XRRigReference.Instance.LeftHand
                    : XRRigReference.Instance.RightHand;

            if (_listener == null)
                _listener = ControllerInputListener.For(_hand);

            if (_grabHands == null || _grabHands.Length == 0)
                _grabHands = FindObjectsByType<GrabHand>(FindObjectsSortMode.None);
        }
    }
}
