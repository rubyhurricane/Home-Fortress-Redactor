// DollhouseViewController.cs
// View-only mode: the whole built house shrinks to a hand-sized model floating in front
// of the player, who can grab it to turn it over and look at it. Leaving the mode puts the
// house back exactly where it was.
//
//   One grip  -> the model follows that hand rigidly (full 6DOF — turn it upside down).
//   Two grips -> midpoint moves it, the hand-to-hand vector turns it, their distance
//                scales it (clamped around the fitted size).
//   Release   -> it stays floating where it was left.
//
// IT IS THE WORLD PIVOT THAT SHRINKS. Everything built lives under WorldPivot.Root
// (blocks, walls, openings, groups, floor storeys, ceilings), so the model is one transform
// pose plus scale, and the exit is restoring three saved values. Nothing is cloned or
// re-parented — a copy would have to be kept in sync with walls that own live sub-objects.
//
// EDITING IS BLOCKED BY THE MODE ALONE. Every editor checks Current == Main, so a
// non-Main mode stops building, selection, grabbing and deletion without touching them.
// What does NOT check the mode and would corrupt data while the pivot is scaled is gated
// explicitly against IsActive: save/load (world-space floor height, ceiling and nav data),
// undo (MoveCommand stores world poses), the ceiling follow loop (rebuilds from world
// points under a transformed pivot) and the nav overlay (world-space, would not follow).
//
// THE RESTORE RUNS ON OnModeLeaving, NOT OnModeChanged — before any other mode sees the
// change. Otherwise Pause or Floor could begin on a room that is still a 40 cm model.
//
// Put one in the scene. Pivot and listeners resolve themselves if left empty.

using System.Collections.Generic;
using UnityEngine;
using VRMP.Build;
using VRMP.Ceiling;
using VRMP.Core;
using VRMP.DebugTools;
using VRMP.Floor;
using VRMP.Net;

namespace VRMP.Modes
{
    public class DollhouseViewController : MonoBehaviour
    {
        [Header("Target")]
        [Tooltip("The world pivot. Left empty, WorldPivot.Root is used.")]
        [SerializeField] private Transform _worldPivot;

        [Header("Input")]
        [SerializeField] private ControllerInputListener _leftListener;
        [SerializeField] private ControllerInputListener _rightListener;
        [SerializeField] private float _gripThreshold = 0.5f;

        [Header("Model placement")]
        [Tooltip("Largest side of the house is fitted to this size (metres) on entry.")]
        [SerializeField] private float _targetSize = 0.4f;
        [Tooltip("How far in front of the head the model appears (metres, horizontal).")]
        [SerializeField] private float _spawnDistance = 0.5f;
        [Tooltip("How far below eye level the model's centre appears (metres).")]
        [SerializeField] private float _spawnDrop = 0.15f;

        [Header("Two-handed scaling (relative to the fitted size)")]
        [SerializeField] private float _minScaleFactor = 0.25f;
        [SerializeField] private float _maxScaleFactor = 4f;

        [Header("Model look")]
        [Tooltip("VRMP/PassthroughWindowDecorEdges. Filled in automatically in the Editor; " +
                 "the reference is what puts the shader into the build.")]
        [SerializeField] private Shader _edgeShader;
        [Tooltip("Opacity of the outline drawn on every box edge.")]
        [SerializeField, Range(0f, 1f)] private float _edgeAlpha = 0.85f;
        [Tooltip("Outline colour = the wall's own tint times this.")]
        [SerializeField, Range(0f, 4f)] private float _edgeBoost = 1.5f;
        [Tooltip("Outline width in screen pixels (constant at any zoom).")]
        [SerializeField, Range(0.25f, 6f)] private float _edgePixels = 1.5f;
        [Tooltip("Floor storeys are drawn at this alpha in the view, with the distance fade off.")]
        [SerializeField, Range(0f, 1f)] private float _floorMinAlpha = 0.6f;

        /// <summary>True while the house is a model and nothing may edit or persist it.</summary>
        public static bool IsActive
        {
            get
            {
                var mgr = GameContext.Get<InteractionModeManager>();
                return mgr != null && mgr.Current == InteractionMode.DollhouseView;
            }
        }

        // Pose of the pivot before the model was made — restored exactly on exit.
        private bool _shrunk;
        private Vector3 _savedLocalPos;
        private Quaternion _savedLocalRot;
        private Vector3 _savedLocalScale;
        private Transform _savedParent;

        private float _fittedScale = 1f;    // uniform factor applied on entry

        // Grab state. Re-captured whenever the number of holding hands changes, so going
        // 1 -> 2 -> 1 hands never makes the model jump.
        private int _grabHands;             // 0 none, 1 one hand, 2 both
        private Transform _grabHand;        // the hand of a one-handed grab
        private Vector3 _grabLocalPos;      // pivot position in the grabbing hand's frame
        private Quaternion _grabLocalRot;   // pivot rotation in the grabbing hand's frame
        private Vector3 _startMid;          // two-handed: hand midpoint at grab start
        private Vector3 _startSpan;         // two-handed: left->right vector at grab start
        private Vector3 _pivotStartPos;
        private Quaternion _pivotStartRot;
        private Vector3 _pivotStartScale;

        private InteractionModeManager _subscribedMgr;

        // Materials swapped for the view, restored exactly on exit. The arrays are kept as
        // they were — including the per-renderer instances Selectable makes — and so is
        // any property block the renderer already carried. Each original gets ONE edged
        // copy (shared by every renderer using it), destroyed on exit.
        private struct Swapped
        {
            public Renderer renderer;
            public Material[] materials;
            public MaterialPropertyBlock block;   // null: the renderer had none
        }
        private readonly List<Swapped> _swapped = new();
        private readonly Dictionary<Material, Material> _edgedCopies = new();
        private MaterialPropertyBlock _mpb;

        private const string EdgeShaderName = "VRMP/PassthroughWindowDecorEdges";
        private const string EdgeShaderPath = "Assets/GAME/Shaders/PassthroughWindowDecorEdges.shader";

        // Only the film-carrying window shaders: the edged shader is a superset of them, so
        // the copy keeps their tint and alpha by property name. The plain mask-only
        // PassthroughWindow has no film to keep and is left alone.
        private static readonly string[] SwapShaders =
            { "VRMP/PassthroughWindowDecor", "VRMP/PassthroughWindowDecorRadial" };

        private static readonly int EdgeAlphaId = Shader.PropertyToID("_EdgeAlpha");
        private static readonly int EdgeBoostId = Shader.PropertyToID("_EdgeBoost");
        private static readonly int EdgePixelsId = Shader.PropertyToID("_EdgePixels");
        private static readonly int BoxMinId = Shader.PropertyToID("_BoxMin");
        private static readonly int BoxMaxId = Shader.PropertyToID("_BoxMax");
        private static readonly int EdgeEnabledId = Shader.PropertyToID("_EdgeEnabled");
        private static readonly int EdgeColorId = Shader.PropertyToID("_EdgeColor");
        private static readonly int CornerGapId = Shader.PropertyToID("_CornerGap");
        private static readonly int CornerFadeId = Shader.PropertyToID("_CornerFade");

        // A field added after the component was saved into the scene loads as 0, not as its
        // C# initializer — and a 0 here means an invisible model or no grip at all. Lift
        // zeros to working values; anything meaningful set in the inspector wins.
        private void ClampSettings()
        {
            if (_gripThreshold <= 0f) _gripThreshold = 0.5f;
            if (_targetSize <= 0f) _targetSize = 0.4f;
            if (_spawnDistance <= 0f) _spawnDistance = 0.5f;
            if (_minScaleFactor <= 0f) _minScaleFactor = 0.25f;
            if (_maxScaleFactor <= 0f) _maxScaleFactor = 4f;
            if (_floorMinAlpha <= 0f) _floorMinAlpha = 0.6f;
            if (_edgeAlpha <= 0f) _edgeAlpha = 0.85f;
            if (_edgeBoost <= 0f) _edgeBoost = 1.5f;
            if (_edgePixels <= 0f) _edgePixels = 1.5f;
        }

        private void Awake() => ClampSettings();

        private void OnValidate()
        {
            ClampSettings();
#if UNITY_EDITOR
            // Nothing to assign by hand: the serialized reference is only there so the
            // shader ships in the build (Shader.Find alone would return null on device).
            if (_edgeShader == null)
            {
                _edgeShader = UnityEditor.AssetDatabase.LoadAssetAtPath<Shader>(EdgeShaderPath);
                if (_edgeShader != null) UnityEditor.EditorUtility.SetDirty(this);
            }
#endif
        }

        private void OnEnable()
        {
            GameContext.Register(this);
            ResolveRefs();
        }

        private void OnDisable()
        {
            GameContext.Unregister(this);
            Unsubscribe();
            // A model must never outlive the component that knows how to put it back.
            Restore();
        }

        private void Subscribe()
        {
            if (_subscribedMgr != null) return;
            var mgr = GameContext.Get<InteractionModeManager>();
            if (mgr == null) return;
            mgr.OnModeChanged += HandleModeChanged;
            mgr.OnModeLeaving += HandleModeLeaving;
            _subscribedMgr = mgr;
            // Late subscription (the manager appeared after us): catch up.
            if (mgr.Current == InteractionMode.DollhouseView) Shrink();
        }

        private void Unsubscribe()
        {
            if (_subscribedMgr == null) return;
            _subscribedMgr.OnModeChanged -= HandleModeChanged;
            _subscribedMgr.OnModeLeaving -= HandleModeLeaving;
            _subscribedMgr = null;
        }

        private void HandleModeChanged(InteractionMode mode)
        {
            if (mode == InteractionMode.DollhouseView) Shrink();
        }

        private void HandleModeLeaving(InteractionMode old)
        {
            if (old == InteractionMode.DollhouseView) Restore();
        }

        /// <summary>
        /// Whether there is anything to look at. The menu button asks first, so an empty
        /// room never enters a mode that would only show nothing.
        /// </summary>
        public bool HasHouse()
        {
            ResolveRefs();
            return _worldPivot != null && TryHouseBounds(out _);
        }

        // --- Enter / exit -------------------------------------------------------------

        private void Shrink()
        {
            ResolveRefs();
            if (_shrunk || _worldPivot == null) return;

            if (!TryHouseBounds(out Bounds bounds))
            {
                Debug.Log("[VRMP] Dollhouse: nothing built under the world pivot — no model to show.");
                return;
            }

            _savedParent = _worldPivot.parent;
            _savedLocalPos = _worldPivot.localPosition;
            _savedLocalRot = _worldPivot.localRotation;
            _savedLocalScale = _worldPivot.localScale;
            _shrunk = true;
            _grabHands = 0;

            float largest = Mathf.Max(bounds.size.x, Mathf.Max(bounds.size.y, bounds.size.z));
            _fittedScale = largest > 1e-4f ? _targetSize / largest : 1f;

            // Centre of the house in pivot-local space, measured before anything moves.
            Vector3 centreLocal = _worldPivot.InverseTransformPoint(bounds.center);

            _worldPivot.localScale = _savedLocalScale * _fittedScale;

            // Put that centre at the target in front of the head; rotation unchanged.
            Vector3 target = SpawnPoint();
            _worldPivot.position += target - _worldPivot.TransformPoint(centreLocal);

            Physics.SyncTransforms(); // Auto Sync Transforms is off in this project

            SwapMaterials();
            var floor = GameContext.Get<FloorSystem>();
            if (floor != null) floor.SetViewOverride(true, _floorMinAlpha);

            Debug.Log($"[VRMP] Dollhouse: house {bounds.size} fitted at x{_fittedScale:F3}, " +
                      $"{_swapped.Count} renderers re-skinned.");
        }

        private void Restore()
        {
            if (!_shrunk) return;
            _shrunk = false;
            _grabHands = 0;

            // Looks first: they do not depend on the pivot, and must come back even if it
            // has gone.
            RestoreMaterials();
            var floor = GameContext.Get<FloorSystem>();
            if (floor != null) floor.SetViewOverride(false, 0f);

            if (_worldPivot == null) return;

            if (_worldPivot.parent != _savedParent)
                Debug.LogWarning("[VRMP] Dollhouse: the pivot changed parent while in the " +
                                 "view; restoring its local pose under the new parent.");

            _worldPivot.localPosition = _savedLocalPos;
            _worldPivot.localRotation = _savedLocalRot;
            _worldPivot.localScale = _savedLocalScale;
            Physics.SyncTransforms();
            Debug.Log("[VRMP] Dollhouse: house restored to its original pose.");
        }

        private Vector3 SpawnPoint()
        {
            var rig = XRRigReference.Instance;
            Transform head = rig != null ? rig.Head : null;
            if (head == null && Camera.main != null) head = Camera.main.transform;
            if (head == null) return _worldPivot.position;

            Vector3 fwd = head.forward;
            fwd.y = 0f;
            if (fwd.sqrMagnitude < 1e-6f) fwd = Vector3.forward;
            fwd.Normalize();
            return head.position + fwd * _spawnDistance + Vector3.down * _spawnDrop;
        }

        // World bounds of every visible renderer under the pivot. Hidden objects
        // (HideController disables them) and deactivated, pending-undo ones are skipped,
        // so the fit matches what the player actually sees.
        private bool TryHouseBounds(out Bounds bounds)
        {
            bounds = default;
            bool any = false;
            foreach (var r in _worldPivot.GetComponentsInChildren<Renderer>(false))
            {
                if (!r.enabled || r is ParticleSystemRenderer) continue;
                if (!any) { bounds = r.bounds; any = true; }
                else bounds.Encapsulate(r.bounds);
            }
            return any;
        }

        // --- Model look -----------------------------------------------------------------

        // Only renderers on the film-carrying passthrough-window shaders are touched
        // (blocks, walls, columns, ceilings). They keep EXACTLY their look — same film,
        // same tint, same transparency — and only gain outlined edges. A solid lit model
        // was tried and rejected: walls the player did not recognise as their own room.
        // Floor storeys have their own override; anything else is left alone.
        private void SwapMaterials()
        {
            _swapped.Clear();

            var shader = _edgeShader != null ? _edgeShader : Shader.Find(EdgeShaderName);
            if (shader == null)
            {
                Debug.LogWarning($"[VRMP] Dollhouse: shader {EdgeShaderName} not found, so the " +
                                 "model has no outlines. Select the DollhouseViewController in " +
                                 "the Editor so it picks the shader up, then save the scene.");
                return;
            }

            _mpb ??= new MaterialPropertyBlock();

            foreach (var r in _worldPivot.GetComponentsInChildren<Renderer>(true))
            {
                var mats = r.sharedMaterials;
                var replaced = new Material[mats.Length];
                bool any = false;
                for (int i = 0; i < mats.Length; i++)
                {
                    replaced[i] = mats[i];

                    // Placed objects carry the selection outline (SelectionOutline) in
                    // every mode. The model keeps the dollhouse's own look instead —
                    // solid edges in the film's tint — so go back to the state material
                    // the outline copy was made from and edge THAT.
                    var source = SelectionOutline.OriginalOf(mats[i]);
                    if (!IsSwapShader(source)) continue;
                    replaced[i] = EdgedCopy(source, shader);
                    any = true;
                }
                if (!any) continue;

                MaterialPropertyBlock old = null;
                if (r.HasPropertyBlock())
                {
                    old = new MaterialPropertyBlock();
                    r.GetPropertyBlock(old);
                }
                _swapped.Add(new Swapped { renderer = r, materials = mats, block = old });

                r.sharedMaterials = replaced;

                // The edge test needs this mesh's own box. Ceilings are flat fans of any
                // outline, not boxes, so they keep the film without edges.
                var mf = r.GetComponent<MeshFilter>();
                var mesh = mf != null ? mf.sharedMesh : null;
                bool box = mesh != null && r.GetComponentInParent<CeilingSurface>(true) == null;

                // Start from the block the renderer already had, so its own overrides keep
                // applying to the copy.
                _mpb.Clear();
                if (old != null) r.GetPropertyBlock(_mpb);
                if (mesh != null)
                {
                    _mpb.SetVector(BoxMinId, mesh.bounds.min);
                    _mpb.SetVector(BoxMaxId, mesh.bounds.max);
                }
                _mpb.SetFloat(EdgeEnabledId, box ? 1f : 0f);
                r.SetPropertyBlock(_mpb);
            }
        }

        private Material EdgedCopy(Material original, Shader shader)
        {
            if (_edgedCopies.TryGetValue(original, out var copy) && copy != null) return copy;

            // new Material(original) keeps every value; swapping the shader keeps the ones
            // whose names match (_OverlayTex, _OverlayColor, _OverlayAlpha).
            copy = new Material(original) { name = original.name + " (Dollhouse)" };
            copy.shader = shader;
            copy.renderQueue = original.renderQueue;
            copy.SetFloat(EdgeAlphaId, _edgeAlpha);
            copy.SetFloat(EdgeBoostId, _edgeBoost);
            copy.SetFloat(EdgePixelsId, _edgePixels);

            // The dollhouse's edges are SOLID and in the film's own tint — the selection
            // outline's corner fade and state colour are for the room, not the model.
            // Set explicitly: the original's shader has none of these properties, so the
            // copy would otherwise pick up the edges shader's defaults (a faded corner).
            copy.SetColor(EdgeColorId, Color.clear);
            copy.SetFloat(CornerGapId, 0f);
            copy.SetFloat(CornerFadeId, 0f);
            _edgedCopies[original] = copy;
            return copy;
        }

        private void RestoreMaterials()
        {
            foreach (var s in _swapped)
            {
                if (s.renderer == null) continue;   // destroyed meanwhile
                s.renderer.sharedMaterials = s.materials;
                s.renderer.SetPropertyBlock(s.block);   // null clears it
            }
            _swapped.Clear();

            foreach (var copy in _edgedCopies.Values)
                if (copy != null) Destroy(copy);
            _edgedCopies.Clear();
        }

        private static bool IsSwapShader(Material m)
        {
            if (m == null || m.shader == null) return false;
            string name = m.shader.name;
            foreach (var s in SwapShaders)
                if (name == s) return true;
            return false;
        }

        // --- Manipulation -------------------------------------------------------------

        private void Update()
        {
            ResolveRefs();
            Subscribe();

            if (!_shrunk || !IsActive || _worldPivot == null || !HandsReady())
            {
                _grabHands = 0;
                return;
            }

            bool left = _leftListener.Grip >= _gripThreshold;
            bool right = _rightListener.Grip >= _gripThreshold;
            int hands = (left ? 1 : 0) + (right ? 1 : 0);

            if (hands != _grabHands)
            {
                _grabHands = hands;
                if (hands == 1) BeginOneHand(left ? LeftHand : RightHand);
                else if (hands == 2) BeginTwoHands();
            }

            if (_grabHands == 1) UpdateOneHand();
            else if (_grabHands == 2) UpdateTwoHands();
        }

        private void BeginOneHand(Transform hand)
        {
            _grabHand = hand;
            _grabLocalPos = hand.InverseTransformPoint(_worldPivot.position);
            _grabLocalRot = Quaternion.Inverse(hand.rotation) * _worldPivot.rotation;
        }

        private void UpdateOneHand()
        {
            // InverseTransformPoint / TransformPoint go through the hand's scale too; the
            // controllers are unscaled, but the round-trip is exact either way.
            _worldPivot.SetPositionAndRotation(
                _grabHand.TransformPoint(_grabLocalPos),
                _grabHand.rotation * _grabLocalRot);
        }

        private void BeginTwoHands()
        {
            _startMid = HandMidpoint();
            _startSpan = RightHand.position - LeftHand.position;
            _pivotStartPos = _worldPivot.position;
            _pivotStartRot = _worldPivot.rotation;
            _pivotStartScale = _worldPivot.localScale;
        }

        private void UpdateTwoHands()
        {
            Vector3 span = RightHand.position - LeftHand.position;
            float startLen = _startSpan.magnitude;
            if (startLen < 1e-3f || span.sqrMagnitude < 1e-6f) return;

            Quaternion turn = Quaternion.FromToRotation(_startSpan, span);

            // Scale ratio, clamped so the result stays within the fitted range.
            float ratio = span.magnitude / startLen;
            float startFactor = _pivotStartScale.x / Mathf.Max(1e-6f, _savedLocalScale.x);
            float min = _fittedScale * _minScaleFactor;
            float max = _fittedScale * _maxScaleFactor;
            float factor = Mathf.Clamp(startFactor * ratio, min, max);
            ratio = factor / Mathf.Max(1e-6f, startFactor);

            // Turn and scale about the start midpoint, then carry it with the hands.
            Vector3 mid = HandMidpoint();
            Vector3 fromMid = turn * (_pivotStartPos - _startMid) * ratio;

            _worldPivot.localScale = _pivotStartScale * ratio;
            _worldPivot.SetPositionAndRotation(mid + fromMid, turn * _pivotStartRot);
        }

        private Vector3 HandMidpoint() => (LeftHand.position + RightHand.position) * 0.5f;

        private static Transform LeftHand => XRRigReference.Instance.LeftHand;
        private static Transform RightHand => XRRigReference.Instance.RightHand;

        private bool HandsReady() =>
            _leftListener != null && _rightListener != null &&
            XRRigReference.Instance != null &&
            XRRigReference.Instance.LeftHand != null &&
            XRRigReference.Instance.RightHand != null;

        private void ResolveRefs()
        {
            if (_worldPivot == null) _worldPivot = WorldPivot.Root;

            // The listeners live on the spawned local-player prefab, so they can appear
            // after this component is enabled.
            if (_leftListener == null) _leftListener = ControllerInputListener.For(HandSide.Left);
            if (_rightListener == null) _rightListener = ControllerInputListener.For(HandSide.Right);
        }
    }
}
