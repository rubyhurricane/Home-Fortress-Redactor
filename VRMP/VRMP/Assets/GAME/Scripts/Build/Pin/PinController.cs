// PinController.cs
// The PIN (fixation) tool mode. While Active:
//   - the right trigger on an object SELECTS it (shared SelectionController) and shows
//     its mesh vertices as markers; nothing is pinned by that first click;
//   - a marker's COLOUR says only whether it is pinned (free / pinned colour). The
//     marker under the ray grows a little and gets a thick RIM painted on its own edge
//     (shader VRMP/PinMarker) instead of a third colour, so hover and pin state never
//     fight over the same channel — a hovered pinned point still reads as pinned, and
//     the player still sees which point the trigger will hit;
//   - trigger on a marker of the selected object toggles that vertex's pin (max 2; a
//     3rd fully pins);
//   - trigger on the selected object's face (not a marker) toggles it WHOLE pinned;
//   - trigger on another object moves the selection there;
//   - B works as in Main (CancelOrDeleteController): with a selection it only clears
//     it; from a clean hand it deletes the object under the ray.
//
// Two marker sets: the SELECTED object's points stay up and are clickable; the object
// under the ray shows its points as a preview (real free/pinned state, not clickable).
//
// While Active, ordinary select-by-click and duplicate are suspended (this tool selects
// itself). Resize arrows and stick editing of the selection work as in Main.
// Leaving the mode hides the markers, but all pins stay applied — and stay VISIBLE as
// small indicator beads (PinIndicators), so an object that refuses to move in Main
// shows why instead of looking broken.
//
// Toggled from the left-hand finger tool palette (FingerButtonPin).

using System.Collections.Generic;
using UnityEngine;
using VRMP.Net;
using VRMP.DebugTools;
using VRMP.Core;

namespace VRMP.Build.Pin
{
    public class PinController : MonoBehaviour, IInteractionBlocker, IToolMode
    {
        [Header("Ray (right hand)")]
        [SerializeField] private HandSide _hand = HandSide.Right;
        [SerializeField] private ControllerInputListener _listener;
        [SerializeField] private LayerMask _mask = ~0;
        [SerializeField] private float _maxDistance = 20f;
        [SerializeField] private float _triggerThreshold = 0.5f;

        [Header("Vertex markers")]
        [Tooltip("Minimum distance between two pin points, in the target's local units. " +
                 "Vertices closer than this become ONE point, placed midway between them. " +
                 "Matters most on GROUPS: blocks butted together produce clusters of " +
                 "near-coincident corners, and without this a ten-block group shows " +
                 "eighty markers where the player sees a dozen usable corners. " +
                 "Leave NEGATIVE to use the default (5 cm).")]
        // -1 means "not set": a field ADDED to a component that is already serialized in a
        // scene or prefab deserializes to the type's default (0 for a float), NOT to this
        // initializer — initializers only run when the component is first added. A 0 here
        // would read as "merge nothing" and silently keep the old behaviour, which is
        // exactly what happened. A negative sentinel is unambiguous: no real separation is
        // negative, so it cannot collide with a value the designer actually chose,
        // including a deliberate 0.
        [SerializeField] private float _minPointSeparation = -1f;

        /// <summary>Separation to use, falling back to the default when unset.</summary>
        private float MinPointSeparation =>
            _minPointSeparation < 0f ? MeshVertexUtil.DefaultMinSeparation : _minPointSeparation;

        [Tooltip("Diameter of a pin-mode marker bead, in metres.")]
        [SerializeField] private float _markerScale = 0.03f;

        [Tooltip("Size of the always-visible pinned-point beads shown OUTSIDE the pin " +
                 "mode, as a fraction of Marker Scale. Leave NEGATIVE for the default (1/3).")]
        // Same -1 sentinel as _minPointSeparation: added after the scene was saved, so the
        // serialized value arrives as 0, not as an initializer.
        [SerializeField] private float _indicatorScaleFraction = -1f;

        private float IndicatorScaleFraction =>
            _indicatorScaleFraction < 0f ? 1f / 3f : _indicatorScaleFraction;

        [Tooltip("Material for free (unpinned) vertex markers.")]
        [SerializeField] private Material _freeMaterial;
        [Tooltip("Colour of the HOVER RIM on the marker under the ray. Only its colour " +
                 "(_BaseColor) is used.")]
        [SerializeField] private Material _hoverMaterial;
        [Tooltip("Material for pinned vertices.")]
        [SerializeField] private Material _pinnedMaterial;

        [Tooltip("How much bigger the hovered marker gets (> 1). The growth IS the rim: " +
                 "its inner disc keeps the normal size and the rim fills the rest. " +
                 "The HITBOX is always this size, hovered or not. " +
                 "Leave NEGATIVE for the default (1.3).")]
        // -1 sentinel: added after the prefab was saved, so it would arrive as 0.
        [SerializeField] private float _hoverGrow = -1f;

        private float HoverGrow => _hoverGrow < 0f ? 1.3f : Mathf.Max(1f, _hoverGrow);

        public bool Active { get; private set; }

        // --- IToolMode: the shared "is this tool on?" view (see IToolMode.cs). ---
        public ToolModeId ModeId => ToolModeId.Pin;
        public bool IsModeActive => Active;
        public void SetModeActive(bool on) => SetActive(on);  // also clears hover/markers

        // --- IInteractionBlocker: while active, the trigger is for pinning only. ---
        public bool IsBlocking => Active;
        public bool Forbids(InteractionAction action) =>
            action == InteractionAction.SpawnBlock ||
            action == InteractionAction.Duplicate ||
            action == InteractionAction.SelectForEdit;

        private Transform _handT;
        private bool _prevTrigger;

        // One object's pin points and the marker objects drawing them.
        private sealed class MarkerSet
        {
            public Transform Obj;                              // object whose points are shown
            public List<Vector3> Verts;                        // its unique local vertices
            public readonly List<Transform> Markers = new();
        }

        private readonly MarkerSet _sel = new();    // selected: persistent and clickable
        private readonly MarkerSet _hover = new();  // under the ray: preview only
        private int _hoveredMarker = -1;            // _sel marker index the ray currently hits

        // Shorthands for the pin target, which is the selected object.
        private Transform _target => _sel.Obj;
        private List<Vector3> _targetVerts => _sel.Verts;

        private void OnEnable()
        {
            GameContext.Register(this);
            InteractionPermissions.Register(this);
            ToolModes.Register(this);
        }
        private void OnDisable()
        {
            GameContext.Unregister(this);
            InteractionPermissions.Unregister(this);
            ToolModes.Unregister(this);
            _indicators.Dispose();
            DestroyMarkerMaterials();
        }

        // Small beads on every pinned point, shown whether or not this tool is on.
        private readonly PinIndicators _indicators = new();

        // LateUpdate: after this frame's drags, stick rotations and joint solving have
        // moved the objects, so the beads sit where the pins now are.
        private void LateUpdate()
        {
            // While the tool is on, the objects it draws markers on get no beads — a
            // pin-mode marker already sits on the same spot, three times bigger.
            Transform skipA = Active ? _sel.Obj : null;
            Transform skipB = Active ? _hover.Obj : null;

            _indicators.Refresh(_pinnedMaterial,
                                _markerScale * IndicatorScaleFraction,
                                MinPointSeparation, skipA, skipB);
        }

        public void Toggle() => SetActive(!Active);

        /// <summary>True while the tool is on and an object is picked for pinning.</summary>
        public bool HasSelection => Active && _sel.Obj != null;

        public void SetActive(bool on)
        {
            Active = on;
            if (!on)
            {
                // Markers off; the pins themselves stay. The SELECTION stays too: it is
                // the shared one, and keeping it in Main is what the player expects.
                SetObj(_sel, null);
                SetObj(_hover, null);
                HideAllMarkers();
            }
        }

        private void HideAllMarkers()
        {
            foreach (var set in new[] { _sel, _hover })
                foreach (var m in set.Markers)
                    if (m != null) m.gameObject.SetActive(false);

            _hoveredMarker = -1;
        }

        private void Update()
        {
            if (!Active) return;
            ResolveRefs();
            if (_handT == null || _listener == null) return;

            // PICK FIRST, THEN PIN. Markers belong to the SELECTED object, not to whatever
            // the ray passes over: when they followed the hover, a trigger on the body of
            // anything in the room locked it whole, and that happened by accident far more
            // often than on purpose. The selection lives in SelectionController (shared
            // highlight, and an object selected in Main is already the target here); this
            // tool forbids SelectForEdit so that controller does not ALSO act on the click,
            // and selects through SelectExternally itself.
            var selection = GameContext.Get<VRMP.Modes.SelectionController>();
            SetObj(_sel, ResolveRoot(selection != null ? selection.Primary : null));

            // Ray muted (hand touching something, or aiming at the menu): its hits would
            // report whatever is behind. The selected object's markers stay up — they do
            // not depend on the ray — but nothing is hovered, previewed or clicked.
            var probe = VRMP.Build.HandRay.Cast(_hand, _mask, _maxDistance);
            if (probe.Blocked)
            {
                SetObj(_hover, null);
                UpdateMarkers(_sel);
                UpdateMarkers(_hover);
                _hoveredMarker = -1;
                RefreshMarkerColors(_sel, -1);
                return;
            }

            var ray = probe.Ray;

            // Resolved to the GROUP, like every other system that turns a hit into a
            // target. probe.Get<T> is GetComponentInParent<T>, which RETURNS DISABLED
            // components — so a group member's own stood-down Draggable is the first
            // match and the walk stops there. Without this, pointing at one block of a
            // group pinned the member's PinState, which nothing reads. See GroupRoot.
            var drag = VRMP.Build.Group.GroupRoot.ResolveDraggable(probe.Get<Draggable>());
            Transform hovered = drag != null ? drag.transform : null;

            // Preview the hovered object's points — but not the selected one's a second
            // time: it already has its own, clickable set.
            SetObj(_hover, hovered != _sel.Obj ? hovered : null);
            UpdateMarkers(_sel);
            UpdateMarkers(_hover);

            // Which selected-object marker is the ray on? Preview markers are not
            // clickable: a trigger on the hovered object selects it, never pins it.
            _hoveredMarker = RaycastMarker(ray);
            RefreshMarkerColors(_sel, _hoveredMarker);
            RefreshMarkerColors(_hover, -1);

            // Trigger edge:
            //   on another object          -> select it (nothing is pinned);
            //   on a vertex of the target  -> toggle that point's pin;
            //   on the target's body       -> toggle the WHOLE object.
            //   on nothing                 -> nothing; dropping the selection is B's job.
            bool trig = _listener.Trigger >= _triggerThreshold;
            if (trig && !_prevTrigger && !InputGate.Blocked)
            {
                bool onTarget = _target != null && (_hoveredMarker >= 0 || hovered == _target);

                if (onTarget)
                {
                    TogglePin();
                    InputGate.Trigger();
                }
                else if (selection != null)
                {
                    var sel = VRMP.Build.Group.GroupRoot.ResolveSelectable(
                        probe.Get<VRMP.Modes.Selectable>());
                    if (sel != null)
                    {
                        selection.SelectExternally(sel);
                        InputGate.Trigger();
                    }
                }
            }
            _prevTrigger = trig;
        }

        // The selection's pin target: the (group-resolved) Draggable on it, or null.
        private static Transform ResolveRoot(VRMP.Modes.Selectable primary)
        {
            if (primary == null) return null;
            var drag = VRMP.Build.Group.GroupRoot.ResolveDraggable(
                primary.GetComponentInParent<Draggable>());
            return drag != null ? drag.transform : null;
        }

        // Toggle the hovered marker's pin, or the whole target when no marker is hovered.
        private void TogglePin()
        {
            // A WALL pins by END FACE, and a pinned face is shared with every wall
            // joined there — so the toggle goes through WallPinPoints, which carries
            // it to the neighbours. Pinning a corner of a room on one wall only would
            // leave the neighbour free to drag that same corner away.
            var wall = VRMP.Build.Pin.WallPinPoints.WallOf(_target);

            if (wall != null && _hoveredMarker >= 0)
            {
                // Marker 0 is EndA, marker 1 is EndB — the order WallPinPoints fills.
                VRMP.Build.Pin.WallPinPoints.ToggleEndWithNeighbours(wall, _hoveredMarker);
                return;
            }

            var pin = _target.GetComponent<PinState>();
            if (pin == null) pin = _target.gameObject.AddComponent<PinState>();

            if (_hoveredMarker >= 0) pin.TogglePoint(_targetVerts[_hoveredMarker]);
            else pin.ToggleFull();
        }

        // Ray-test the active marker colliders; return the hovered marker index or -1.
        private int RaycastMarker(Ray ray)
        {
            int hits = Physics.RaycastNonAlloc(ray, _markerHits, _maxDistance,
                _mask, QueryTriggerInteraction.Collide);
            float best = float.MaxValue;
            int found = -1;
            for (int h = 0; h < hits; h++)
            {
                var markers = _sel.Markers;
                for (int i = 0; i < markers.Count; i++)
                {
                    if (!markers[i].gameObject.activeSelf) continue;
                    if (_markerHits[h].collider.transform == markers[i] &&
                        _markerHits[h].distance < best)
                    {
                        best = _markerHits[h].distance;
                        found = i;
                    }
                }
            }
            return found;
        }

        private static readonly RaycastHit[] _markerHits = new RaycastHit[32];

        // --- Target / markers ---
        private void SetObj(MarkerSet set, Transform obj)
        {
            if (set.Obj == obj) return;
            set.Obj = obj;
            set.Verts = obj != null
                ? MeshVertexUtil.UniqueLocalVertices(obj, MinPointSeparation)
                : null;

            if (obj != null && set == _sel)
                Debug.Log($"[VRMP] Pin target: {obj.name}, verts={set.Verts.Count}");
        }

        // Place/activate markers at each vertex (colors set by RefreshMarkerColors).
        private void UpdateMarkers(MarkerSet set)
        {
            int needed = (set.Obj != null && set.Verts != null) ? set.Verts.Count : 0;

            // Every marker is a round BEAD, a wall's included (its two points are the
            // end-face centres, see WallPinPoints). One shape for every object reads as
            // "a pin point" without the player having to learn a second symbol.
            while (set.Markers.Count < needed) set.Markers.Add(CreateMarker());
            for (int i = 0; i < set.Markers.Count; i++)
            {
                bool used = i < needed;
                set.Markers[i].gameObject.SetActive(used);
                if (!used) continue;

                set.Markers[i].SetPositionAndRotation(
                    set.Obj.TransformPoint(set.Verts[i]), Quaternion.identity);
                SetMarkerSize(set.Markers[i], hovered: false);
            }
        }

        // THE HITBOX IS ALWAYS THE HOVERED SIZE. Its world diameter is
        // _markerScale * HoverGrow whether or not the bead is hovered, so:
        //   - not hovered: the hitbox is a little bigger than the bead (easy to hit);
        //   - hovered: the bead grows to fill it exactly, rim included.
        // A hitbox that grew WITH the bead would change size under the ray at the very
        // moment the ray found it, and flicker on the boundary. The collider radius is in
        // the marker's local units, so it is divided back by whatever the visual scale is.
        private void SetMarkerSize(Transform marker, bool hovered)
        {
            float grow = HoverGrow;
            float visual = hovered ? grow : 1f;

            marker.localScale = Vector3.one * (_markerScale * visual);

            var col = marker.GetComponent<SphereCollider>();
            if (col != null) col.radius = 0.5f * grow / visual;  // primitive radius is 0.5
        }

        // Material per marker: free / pinned, and for the hovered one the same colour with
        // a rim, plus a slightly bigger bead. Hover is NOT a third colour — the rim is
        // painted on the bead's own edge (VRMP/PinMarker), so whatever covers the bead
        // covers the rim exactly as much. hoveredIdx -1 = nothing hovered in this set.
        private void RefreshMarkerColors(MarkerSet set, int hoveredIdx)
        {
            if (set.Obj == null || set.Verts == null) return;
            var pin = set.Obj.GetComponent<PinState>();

            // Asked the same way the wall RULES ask it (by end, matched by side) rather
            // than by exact position — otherwise a wall whose bounds shifted, which is
            // what cutting an opening does, would draw its marker unpinned while every
            // system that acts on it still treats that end as fixed.
            var wall = VRMP.Build.Pin.WallPinPoints.WallOf(set.Obj);

            bool rimShader = EnsureMarkerMaterials();

            for (int i = 0; i < set.Verts.Count && i < set.Markers.Count; i++)
            {
                if (!set.Markers[i].gameObject.activeSelf) continue;

                bool pinned = wall != null
                    ? VRMP.Build.Pin.WallPinPoints.IsEndPinned(wall, i)
                    : pin != null && (pin.FullyPinned || pin.IsPinned(set.Verts[i]));
                bool hovered = i == hoveredIdx;

                Material mat;
                if (rimShader)
                    mat = pinned ? (hovered ? _matPinnedRim : _matPinned)
                                 : (hovered ? _matFreeRim : _matFree);
                else
                    mat = pinned ? _pinnedMaterial : _freeMaterial;   // fallback: no rim
                if (mat == null) mat = _freeMaterial;

                var r = set.Markers[i].GetComponent<Renderer>();
                if (mat != null && r.sharedMaterial != mat) r.sharedMaterial = mat;

                // Grown by HoverGrow; the rim width is that growth, so the coloured
                // centre keeps the normal bead size and the rim sits around it. The
                // hitbox does not change (see SetMarkerSize).
                if (hovered && rimShader)
                    SetMarkerSize(set.Markers[i], hovered: true);
            }
        }

        // --- Marker materials (VRMP/PinMarker) ----------------------------------------
        // Four runtime materials — state x hover — rather than one material plus a
        // MaterialPropertyBlock, so the markers stay SRP-batched. Colours are taken from
        // the inspector materials (_BaseColor), so the scene keeps the say over them.
        private const string MarkerShaderResource = "PinMarker";
        private const string MarkerShaderName = "VRMP/PinMarker";

        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        private static readonly int RimColorId  = Shader.PropertyToID("_RimColor");
        private static readonly int RimWidthId  = Shader.PropertyToID("_RimWidth");

        private Material _matFree, _matPinned, _matFreeRim, _matPinnedRim;
        private bool _markerShaderFailed;
        private float _builtForGrow = -1f;

        /// <summary>True when the rim materials are ready; false = use the plain ones.</summary>
        private bool EnsureMarkerMaterials()
        {
            if (_markerShaderFailed) return false;

            // Rebuilt if the grow factor was tuned in the inspector while playing: the rim
            // width is derived from it.
            float grow = HoverGrow;
            if (_matFree != null && Mathf.Approximately(_builtForGrow, grow)) return true;

            DestroyMarkerMaterials();

            var sh = Resources.Load<Shader>(MarkerShaderResource);
            if (sh == null) sh = Shader.Find(MarkerShaderName);
            if (sh == null)
            {
                // Loud, once: markers still draw, just without the hover rim.
                _markerShaderFailed = true;
                Debug.LogError($"[PinController] Shader '{MarkerShaderName}' not found " +
                               $"(expected at a Resources/{MarkerShaderResource}.shader). " +
                               "Pin markers fall back to plain materials with no hover rim.");
                return false;
            }

            Color free   = ColorOf(_freeMaterial,   new Color(0.937f, 0.812f, 0.906f));
            Color pinned = ColorOf(_pinnedMaterial, new Color(0.847f, 0.259f, 0.075f));
            Color rim    = ColorOf(_hoverMaterial,  new Color(0.553f, 0.373f, 0.725f));
            float width  = 1f - 1f / grow;

            _matFree      = MakeMarkerMaterial(sh, "PinMarker Free",       free,   rim, 0f);
            _matPinned    = MakeMarkerMaterial(sh, "PinMarker Pinned",     pinned, rim, 0f);
            _matFreeRim   = MakeMarkerMaterial(sh, "PinMarker Free Rim",   free,   rim, width);
            _matPinnedRim = MakeMarkerMaterial(sh, "PinMarker Pinned Rim", pinned, rim, width);
            _builtForGrow = grow;
            return true;
        }

        private static Color ColorOf(Material m, Color fallback)
        {
            if (m == null) return fallback;
            if (m.HasProperty(BaseColorId)) return m.GetColor(BaseColorId);
            return m.HasProperty("_Color") ? m.color : fallback;
        }

        private static Material MakeMarkerMaterial(Shader sh, string name,
                                                   Color baseCol, Color rimCol, float width)
        {
            var m = new Material(sh) { name = name + " (runtime)" };
            m.SetColor(BaseColorId, baseCol);
            m.SetColor(RimColorId, rimCol);
            m.SetFloat(RimWidthId, width);
            return m;
        }

        private void DestroyMarkerMaterials()
        {
            if (_matFree != null)      Destroy(_matFree);
            if (_matPinned != null)    Destroy(_matPinned);
            if (_matFreeRim != null)   Destroy(_matFreeRim);
            if (_matPinnedRim != null) Destroy(_matPinnedRim);
            _matFree = _matPinned = _matFreeRim = _matPinnedRim = null;
            _builtForGrow = -1f;
        }

        private Transform CreateMarker()
        {
            // A SPHERE, always scaled uniformly — so the SphereCollider (which scales by
            // the largest axis) is exactly as round as what is drawn.
            var go = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            go.name = "[PinMarker]";

            // Trigger only; its radius is kept at the hovered size by SetMarkerSize.
            var col = go.GetComponent<SphereCollider>();
            col.isTrigger = true;
            col.radius = 0.5f * HoverGrow;  // sphere primitive radius is 0.5

            var r = go.GetComponent<Renderer>();
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;

            go.SetActive(false);
            return go.transform;
        }

        private void ResolveRefs()
        {
            if (_handT == null && XRRigReference.Instance != null)
                _handT = _hand == HandSide.Left
                    ? XRRigReference.Instance.LeftHand
                    : XRRigReference.Instance.RightHand;

            if (_listener == null)
                _listener = ControllerInputListener.For(_hand);
        }
    }
}
