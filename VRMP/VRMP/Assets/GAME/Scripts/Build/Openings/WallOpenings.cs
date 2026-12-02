// WallOpenings.cs
// Holds the list of holes cut into one wall and owns the mesh generated from them.
// Added lazily by OpeningController when the first hole is cut — walls without
// openings stay exactly as they were.
//
// ⚠ THE ONE RULE: never touch MeshFilter.mesh, only .sharedMesh.
// The wall prefab points at Unity's BUILT-IN cube (fileID 10202), which every block in
// the scene shares. Writing to .mesh would either mutate that shared asset — punching
// the same hole through every cube in the game — or silently leak an instantiated
// copy. This class always assigns a mesh it allocated itself, and puts the pristine
// one back when the last hole is removed.

using System.Collections.Generic;
using UnityEngine;
using VRMP.Build.Parallelepiped;
using VRMP.Build.Resize;

namespace VRMP.Build.Openings
{
    [DisallowMultipleComponent]
    public class WallOpenings : MonoBehaviour
    {
        [Tooltip("Mesh to regenerate. Auto-resolved to the first non-frame MeshFilter under this wall.")]
        [SerializeField] private MeshFilter _target;

        [Tooltip("Resolves an opening's DefId back to its frame prefab. Set by OpeningController; " +
                 "also needed on walls restored from a save.")]
        [SerializeField] private OpeningCatalog _catalog;

        [Tooltip("Remove colliders from spawned frames. Keep this on while frames are " +
                 "decoration — their colliders sit in the opening and hijack every ray " +
                 "aimed at the wall. Turn off only when frames become interactive " +
                 "(an openable door), and give them their own layer if you do.")]
        [SerializeField] private bool _stripFrameColliders = true;

        /// <summary>Catalog used to find frame prefabs.</summary>
        public OpeningCatalog Catalog
        {
            get => _catalog;
            set => _catalog = value;
        }

        private readonly List<OpeningRect> _openings = new();
        private readonly List<SpawnedFrame> _frames = new();
        private readonly List<OpeningMarker> _markers = new();

        // One frame instance, keyed by the opening it fills (Uid) and the prefab it was
        // made from. Kept across rebuilds — see RebuildFrames.
        private sealed class SpawnedFrame
        {
            public int Uid;
            public GameObject Prefab;
            public GameObject Go;
            public OpeningFrameTag Tag;
            public bool Claimed;   // scratch for one reconcile pass
        }

        // --- Registry -------------------------------------------------------------------
        // The edit toggle has to reach every wall at once, and walls gain this component at
        // runtime — so they enrol themselves, exactly as WallTag does for the magnet.

        private static readonly List<WallOpenings> _all = new();

        /// <summary>Every wall in the scene that can carry openings.</summary>
        public static IReadOnlyList<WallOpenings> All => _all;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetRegistry() => _all.Clear();

        private void OnEnable()
        {
            if (!_all.Contains(this)) _all.Add(this);

            // Ask the toggle for its current state rather than waiting to be told: this
            // wall may have just been created, or restored by an undone deletion.
            var edit = VRMP.Core.GameContext.Get<OpeningEditMode>();
            if (edit != null && edit.EditEnabled) SetEditMarkersVisible(true);
        }

        private void OnDisable() => _all.Remove(this);

        /// <summary>How far the edit marker protrudes past each wall face, as a fraction
        /// of thickness. Read by OpeningMarker when posing itself.</summary>
        public float MarkerThicknessPad =>
            VRMP.Core.GameContext.Get<OpeningEditMode>()?.MarkerThicknessPad ?? 0.15f;

        // Frames are hidden once their hole is cut and only shown while the wall is
        // hovered — see SetFramesVisible.
        private bool _framesVisible;

        private Mesh _generated;      // ours to destroy
        private Mesh _pristine;       // the shared built-in cube — never modified
        private Bounds _pristineBounds;
        private bool _init;

        private WallTag _wallTag;

        /// <summary>The holes in this wall, in the order they were cut.</summary>
        public IReadOnlyList<OpeningRect> Openings => _openings;

        /// <summary>The generated mesh, or null while the wall is still uncut.</summary>
        public Mesh GeneratedMesh => _generated;

        /// <summary>
        /// The GameObject carrying the wall's mesh — where its collider belongs too.
        /// Usually the wall itself, but [ B ] Cube Portall keeps its mesh on a child, and
        /// a MeshCollider posed by the wrong transform would not line up with the holes.
        /// </summary>
        public GameObject MeshHost
        {
            get
            {
                EnsureInitialized();
                return _target != null ? _target.gameObject : null;
            }
        }

        public bool HasOpenings => _openings.Count > 0;

        private void Awake()
        {
            EnsureInitialized();
            _lastScale = transform.localScale;

            // Generate immediately, before anything is ever cut. The prefab's shared cube
            // is UV-mapped to the unit square, so leaving it in place would mean a wall
            // shows stretched tiling until its first hole — and Update only reacts to a
            // CHANGE in scale, so a wall that is placed and never resized would never
            // catch up on its own.
            Rebuild();
        }

        // Wall size at the last rebuild. Openings store a normalized centre and a metric
        // size, so stretching the wall slides them without stretching them — but that has
        // to be RE-DERIVED. ResizeController scales the wall directly and knows nothing
        // about openings, so without this the holes (and their markers) would keep the
        // geometry of the old wall length until the next cut.
        private Vector3 _lastScale;

        // COLLIDER CATCH-UP. Cooking the MeshCollider of a holed wall costs milliseconds,
        // and a drag — the wall being resized, or an opening's edit marker — rebuilds on
        // every frame of it. Those LIVE rebuilds regenerate the mesh (the player must see
        // it follow the hand) but only mark the collider stale; Update cooks it once the
        // drag has left a whole frame untouched. Until then the collider is the previous
        // mesh under the CURRENT scale: the outer shell is exact (the mesh lives in the
        // unscaled box), only the holes lag the hand slightly.
        //
        // Discrete changes — a cut, an undo, a load — still cook at once: rays aimed
        // straight after them, and navigation recomputed on load, need the holes there.
        private bool _colliderStale;
        private int _lastRebuildFrame = -1;

        // Runs for holeless walls too: their UVs are metric, so a resize has to re-emit
        // them or the tiling would stretch — the very thing the metric mapping prevents.
        private void Update()
        {
            // A joint-driven stretch is mid-flight: it writes localScale, and rebuilding
            // in response would move the markers, which moves the wall, which stretches
            // again — the loop that overflowed the stack. Catch up on the next frame.
            if (VRMP.Build.Parallelepiped.WallGeometry.IsStretching) return;

            Vector3 s = transform.localScale;
            if ((s - _lastScale).sqrMagnitude >= 1e-10f)
            {
                _lastScale = s;
                Rebuild(live: true);
                return;
            }

            // Settled: no rebuild during the whole previous frame. ">= 2", not "> 0": an
            // edit marker writes its rect from ITS update, which may run after this one,
            // so a rebuild stamped last frame can still be mid-drag.
            if (_colliderStale && Time.frameCount - _lastRebuildFrame >= 2)
                RefreshCollider();
        }

        private void OnDestroy()
        {
            // Generated meshes are not garbage collected — leaking one per wall per
            // session would be a slow bleed on a Quest.
            if (_generated != null) Destroy(_generated);
        }

        /// <summary>
        /// Capture the untouched mesh and its bounds before anything is cut. Runs from
        /// Awake, but every public entry point calls it too: AddComponent runs Awake
        /// synchronously, yet a caller that sets fields before the first frame would
        /// otherwise race it.
        /// </summary>
        private void EnsureInitialized()
        {
            if (_init) return;

            using var guard = VRMP.Core.RecursionGuard.Enter("WallOpenings.EnsureInitialized");
            if (guard.TooDeep) return;

            _init = true;

            if (_target == null) _target = ResolveTargetFilter();
            if (_target == null)
            {
                Debug.LogWarning($"[VRMP] WallOpenings on '{name}': no MeshFilter found, disabled.");
                enabled = false;
                return;
            }

            _pristine = _target.sharedMesh;
            _wallTag = GetComponent<WallTag>();

            // Bounds are captured ONCE from the uncut mesh. Re-deriving them later would
            // feed a generated mesh back into the generator; they happen to match today
            // (the outer shell is always complete) but relying on that is a trap.
            _pristineBounds = ResizeGeometry.LocalBounds(transform);

            if (_target.transform != transform &&
                (_target.transform.localScale != Vector3.one ||
                 _target.transform.localRotation != Quaternion.identity))
            {
                Debug.LogWarning(
                    $"[VRMP] WallOpenings on '{name}': mesh child '{_target.name}' has a " +
                    "non-identity transform; holes are generated in the wall's space and may " +
                    "not line up.");
            }
        }

        // The wall's own mesh — never a frame's (frames are children carrying their own
        // MeshFilter, and cutting holes into one would be nonsense).
        private MeshFilter ResolveTargetFilter()
        {
            foreach (var mf in GetComponentsInChildren<MeshFilter>())
            {
                if (OpeningDecoration.IsDecoration(mf)) continue;
                if (mf.sharedMesh == null) continue;
                return mf;
            }
            return null;
        }

        // --- Mutators ------------------------------------------------------------------
        // Every one of these ends in Rebuild().

        /// <summary>
        /// Add a hole. Returns false (with a reason) if it fails validation — the caller
        /// should not create an undo entry in that case.
        /// </summary>
        public bool TryAdd(OpeningRect rect, out int index, out string reason)
        {
            EnsureInitialized();
            index = -1;

            rect = rect.ClampedInto(LengthMetres, HeightMetres);
            if (!Validate(rect, out reason)) return false;

            if (rect.Uid == 0) rect.Uid = NextUid();

            _openings.Add(rect);
            index = _openings.Count - 1;
            Rebuild();
            reason = null;
            return true;
        }

        /// <summary>
        /// A fresh identity for a new opening on this wall. Uid 0 means "unset", so ids
        /// start at 1; uniqueness only has to hold within one wall, since every command
        /// already knows which wall it targets.
        /// </summary>
        private int NextUid()
        {
            int max = 0;
            for (int i = 0; i < _openings.Count; i++)
                if (_openings[i].Uid > max) max = _openings[i].Uid;
            return max + 1;
        }

        /// <summary>Index of the opening with this Uid, or -1. Commands resolve through
        /// this at the moment they run, so a shifted list can't misdirect them.</summary>
        public int IndexOfUid(int uid)
        {
            if (uid == 0) return -1;
            for (int i = 0; i < _openings.Count; i++)
                if (_openings[i].Uid == uid) return i;
            return -1;
        }

        /// <summary>Re-insert a hole at a specific slot (redo keeps indices stable).</summary>
        public void Insert(int index, OpeningRect rect)
        {
            EnsureInitialized();
            index = Mathf.Clamp(index, 0, _openings.Count);
            _openings.Insert(index, rect);
            Rebuild();
        }

        public void RemoveAt(int index)
        {
            EnsureInitialized();
            if (index < 0 || index >= _openings.Count) return;
            _openings.RemoveAt(index);
            Rebuild();
        }

        /// <summary>
        /// Replace one opening in place — the write-back path for the edit marker's
        /// resize. Clamped like everything else, so the caller cannot push a hole out of
        /// its wall. Pass <paramref name="live"/> from a drag that calls this every frame:
        /// the collider then catches up once the drag settles (see Update).
        /// </summary>
        public void SetRect(int index, OpeningRect rect, bool live = false)
        {
            EnsureInitialized();
            if (index < 0 || index >= _openings.Count) return;

            rect.Uid = _openings[index].Uid;    // identity is not editable
            _openings[index] = rect.ClampedInto(LengthMetres, HeightMetres);
            Rebuild(live);
        }

        /// <summary>Replace the whole list (used by save/load). Clamps each entry.</summary>
        public void SetAll(IEnumerable<OpeningRect> rects)
        {
            EnsureInitialized();
            _openings.Clear();
            if (rects != null)
            {
                foreach (var r in rects)
                {
                    var rect = r.ClampedInto(LengthMetres, HeightMetres);
                    // Saves written before Uid existed load as 0; give them identities now
                    // so edit/undo works on restored rooms too.
                    if (rect.Uid == 0) rect.Uid = NextUid();
                    _openings.Add(rect);
                }
            }
            Rebuild();
        }

        // --- Validation ------------------------------------------------------------------

        /// <summary>
        /// Is this hole allowed? The live preview and the actual cut both call this, so
        /// they can never disagree about what is legal.
        /// </summary>
        public bool Validate(OpeningRect rect, out string reason) =>
            ValidateExcluding(0, rect, out reason);

        /// <summary>
        /// Validate a candidate while ignoring one existing opening, identified by Uid.
        /// Used while resizing: an opening must not be judged to overlap itself.
        /// Pass 0 (no such Uid) to check against everything.
        /// </summary>
        public bool ValidateExcluding(int skipUid, OpeningRect rect, out string reason)
        {
            EnsureInitialized();

            float lengthM = LengthMetres, heightM = HeightMetres;

            if (rect.WidthM < MinSizeMetres || rect.HeightM < MinSizeMetres)
            {
                reason = "надто малий отвір";
                return false;
            }

            if (!rect.IsVisible(lengthM, heightM))
            {
                reason = "отвір не вміщається у стіну";
                return false;
            }

            rect.GetSpan(lengthM, heightM, out float z0, out float z1, out float y0, out float y1);
            if ((z1 - z0) * (y1 - y0) > 0.95f)
            {
                reason = "отвір з'їдає майже всю стіну";
                return false;
            }

            for (int i = 0; i < _openings.Count; i++)
            {
                if (skipUid != 0 && _openings[i].Uid == skipUid) continue;   // itself

                if (_openings[i].Overlaps(rect, lengthM, heightM))
                {
                    reason = "перетинається з наявним отвором";
                    return false;
                }
            }

            reason = null;
            return true;
        }

        [Tooltip("Smallest hole that can be cut, in metres — filters out mis-clicks.")]
        [SerializeField] private float _minSizeMetres = 0.15f;
        public float MinSizeMetres => _minSizeMetres;

        // --- Wall dimensions -------------------------------------------------------------
        // Metres along the wall's own axes, from the PRISTINE bounds times the live scale,
        // so these track resizing without ever consulting the generated mesh.

        public float LengthMetres
        {
            get
            {
                EnsureInitialized();
                return Mathf.Max(1e-6f, _pristineBounds.size.z * Mathf.Abs(transform.localScale.z));
            }
        }

        public float HeightMetres
        {
            get
            {
                EnsureInitialized();
                return Mathf.Max(1e-6f, _pristineBounds.size.y * Mathf.Abs(transform.localScale.y));
            }
        }

        /// <summary>The uncut bounds, in the wall's local unscaled space.</summary>
        public Bounds PristineBounds
        {
            get { EnsureInitialized(); return _pristineBounds; }
        }

        // --- Rebuild -----------------------------------------------------------------------

        /// <summary>Regenerate the mesh from the current hole list, collider included.</summary>
        public void Rebuild() => Rebuild(live: false);

        /// <param name="live">Part of a drag: leave the collider for Update to cook once
        /// the drag settles, instead of re-cooking it on every frame.</param>
        private void Rebuild(bool live)
        {
            using var guard = VRMP.Core.RecursionGuard.Enter("WallOpenings.Rebuild");
            if (guard.TooDeep) return;

            EnsureInitialized();
            if (_target == null) return;

            _lastScale = transform.localScale;   // keep Update's dirty-check in step

            // A wall with no holes is still generated rather than handed back the shared
            // cube. The cube's UVs are the unit square, so a texture on it stretches with
            // localScale — a 6 m wall and a 1 m one would look nothing alike, and a wall
            // would visibly change appearance the moment its first hole was cut. The
            // builder emits the same box with metric UVs, so every wall matches.
            if (_generated == null)
            {
                _generated = new Mesh { name = $"WallOpenings_{GetInstanceID()}" };
                _generated.MarkDynamic(); // rebuilt on every cut
            }

            HoledBoxMeshBuilder.Build(_generated, LocalBoundsForMesh(), _openings,
                                      transform.localScale);

            _target.sharedMesh = _generated;   // sharedMesh — see the file header

            // WallTag caches LocalBounds on the assumption that the mesh never changes.
            // It does now.
            _wallTag?.InvalidateBounds();

            RebuildFrames();
            RebuildMarkers();

            _lastRebuildFrame = Time.frameCount;
            if (live) _colliderStale = true;
            else RefreshCollider();
        }

        private void RefreshCollider()
        {
            _colliderStale = false;
            WallColliderBuilder.Refresh(this);
        }

        // --- Frames ----------------------------------------------------------------------
        // Optional prefabs filling the openings. Whether an opening wants one is decided
        // when it is cut and stored on the opening itself, so toggling the global frame
        // switch later never rewrites holes that already exist.

        /// <summary>
        /// Bring the frames in line with the opening list.
        ///
        /// RECONCILES rather than recreating, like RebuildMarkers: a drag rebuilds on every
        /// frame, and destroying and re-instantiating every frame of the wall 60 times a
        /// second was pure churn — allocations, collider stripping, renderer setup — for a
        /// frame that only needed moving. A frame is reused while its opening (Uid) still
        /// wants the same prefab; it is created or destroyed only when that changes.
        /// </summary>
        private void RebuildFrames()
        {
            for (int i = 0; i < _frames.Count; i++) _frames[i].Claimed = false;

            if (_catalog != null)
                PoseFrames();

            // Unclaimed: the opening is gone, shrank out of sight, or no longer wants
            // this prefab.
            for (int i = _frames.Count - 1; i >= 0; i--)
            {
                if (_frames[i].Claimed) continue;
                if (_frames[i].Go != null) Destroy(_frames[i].Go);
                _frames.RemoveAt(i);
            }

            // Freshly built frames default to visible; apply the current hover state so a
            // rebuild (undo, resize, load) doesn't make them pop into view.
            ApplyFrameVisibility();
        }

        private void PoseFrames()
        {
            float lengthM = LengthMetres, heightM = HeightMetres;
            Bounds b = _pristineBounds;

            for (int i = 0; i < _openings.Count; i++)
            {
                var o = _openings[i];
                if (!o.Frame || !o.IsVisible(lengthM, heightM)) continue;

                var def = _catalog.Find(o.DefId);
                if (def == null || def.FramePrefab == null) continue;

                o.GetSpan(lengthM, heightM, out float z0, out float z1, out float y0, out float y1);

                var frame = ClaimFrame(o.Uid, def.FramePrefab) ?? SpawnFrame(o.Uid, def.FramePrefab);
                frame.Tag.OpeningIndex = i;
                var go = frame.Go;

                go.transform.localPosition = new Vector3(
                    b.center.x,
                    Mathf.Lerp(b.min.y, b.max.y, (y0 + y1) * 0.5f),
                    Mathf.Lerp(b.min.z, b.max.z, (z0 + z1) * 0.5f));
                go.transform.localRotation = Quaternion.identity;

                // As a child of the wall, localScale is already expressed in the wall's
                // units, so the hole's fraction of the unscaled bounds is exactly right —
                // the wall's own non-uniform scale then maps it to metres. Assumes the
                // prefab is a unit cube with a centred pivot (see FramePrefab's tooltip).
                go.transform.localScale = new Vector3(
                    b.size.x,
                    b.size.y * (y1 - y0),
                    b.size.z * (z1 - z0));
            }
        }

        /// <summary>The unclaimed frame already made for this opening from this prefab,
        /// claimed; null if there is none.</summary>
        private SpawnedFrame ClaimFrame(int uid, GameObject prefab)
        {
            for (int i = 0; i < _frames.Count; i++)
            {
                var f = _frames[i];
                if (f.Claimed || f.Go == null || f.Uid != uid || f.Prefab != prefab) continue;
                f.Claimed = true;
                return f;
            }
            return null;
        }

        private SpawnedFrame SpawnFrame(int uid, GameObject prefab)
        {
            var go = Instantiate(prefab, transform);
            var frameTag = go.GetComponent<OpeningFrameTag>();
            if (frameTag == null) frameTag = go.AddComponent<OpeningFrameTag>();

            // A frame is decoration inside the wall, so it must be invisible to
            // physics: its collider sits in the opening and would otherwise be hit by
            // every ray aimed at the wall — including the wall's own floor ray, which
            // then reads the frame as ground and launches the wall upward. Disable
            // before destroying so they leave the physics scene this frame (the same
            // order MagnetSnap and OpeningPreview use).
            if (_stripFrameColliders)
            {
                foreach (var col in go.GetComponentsInChildren<Collider>(true))
                {
                    col.enabled = false;
                    Destroy(col);
                }
            }

            var frame = new SpawnedFrame { Uid = uid, Prefab = prefab, Go = go, Tag = frameTag, Claimed = true };
            _frames.Add(frame);
            return frame;
        }

        /// <summary>
        /// Show or hide this wall's frames. Called by OpeningFrameVisibility as the ray
        /// moves on and off the wall: once a hole is cut the frame box has done its job,
        /// so it stays hidden until the player points at the wall again.
        /// </summary>
        public void SetFramesVisible(bool visible)
        {
            _framesVisible = visible;
            ApplyFrameVisibility();
        }

        private void ApplyFrameVisibility()
        {
            for (int i = 0; i < _frames.Count; i++)
                if (_frames[i].Tag != null) _frames[i].Tag.SetVisible(_framesVisible);
        }

        // --- Edit markers ------------------------------------------------------------------
        // One selectable stand-in per opening, existing ONLY while the edit toggle is on.
        // Create/destroy rather than show/hide, so there is zero physics cost when off.

        private bool _editMarkersVisible;

        /// <summary>Turn the selectable opening markers on or off for this wall.</summary>
        public void SetEditMarkersVisible(bool visible)
        {
            EnsureInitialized();
            if (_editMarkersVisible == visible) return;
            _editMarkersVisible = visible;
            RebuildMarkers();
        }

        /// <summary>
        /// Bring the markers in line with the opening list.
        ///
        /// RECONCILES rather than recreating: a resize calls SetRect → Rebuild() on every
        /// frame of the drag, and destroying the marker that ResizeController is currently
        /// holding would break the drag outright. So markers are only created/destroyed
        /// when the set of openings actually changes; otherwise they are just re-posed.
        /// </summary>
        private void RebuildMarkers()
        {
            using var guard = VRMP.Core.RecursionGuard.Enter("WallOpenings.RebuildMarkers");
            if (guard.TooDeep) return;

            if (!_editMarkersVisible)
            {
                for (int i = 0; i < _markers.Count; i++)
                    if (_markers[i] != null) Destroy(_markers[i].gameObject);
                _markers.Clear();
                return;
            }

            var edit = VRMP.Core.GameContext.Get<OpeningEditMode>();
            var prefab = edit != null ? edit.MarkerPrefab : null;

            // Drop markers whose opening is gone or no longer has area.
            for (int i = _markers.Count - 1; i >= 0; i--)
            {
                var m = _markers[i];

                // IsValid must be tested BEFORE indexing: OpeningIndex is -1 once the
                // opening is gone, and _openings[-1] throws.
                bool stale = m == null || !m.IsValid;
                if (!stale)
                {
                    int idx = m.OpeningIndex;
                    stale = idx < 0 || idx >= _openings.Count ||
                            !_openings[idx].IsVisible(LengthMetres, HeightMetres);
                }
                if (!stale) continue;

                if (m != null) Destroy(m.gameObject);
                _markers.RemoveAt(i);
            }

            // Add markers for openings that don't have one yet.
            for (int i = 0; i < _openings.Count; i++)
            {
                var o = _openings[i];
                if (!o.IsVisible(LengthMetres, HeightMetres)) continue;
                if (HasMarkerFor(o.Uid)) continue;

                var marker = CreateMarker(prefab, o);
                if (marker != null) _markers.Add(marker);
            }

            for (int i = 0; i < _markers.Count; i++)
                if (_markers[i] != null) _markers[i].SetPoseFromRect();
        }

        private bool HasMarkerFor(int uid)
        {
            for (int i = 0; i < _markers.Count; i++)
                if (_markers[i] != null && _markers[i].Uid == uid) return true;
            return false;
        }

        private OpeningMarker CreateMarker(GameObject prefab, OpeningRect rect)
        {
            GameObject go = prefab != null
                ? Instantiate(prefab, transform)
                : GameObject.CreatePrimitive(PrimitiveType.Cube);

            if (prefab == null) go.transform.SetParent(transform, false);
            go.name = $"[Opening {rect.KindEnum}]";

            var marker = go.GetComponent<OpeningMarker>();
            if (marker == null) marker = go.AddComponent<OpeningMarker>();
            marker.Bind(this, rect.Uid);

            // A door's sill is welded to the floor by OpeningRect.ClampedInto, so a
            // downward arrow would fight the clamp — give doors no -Y handle.
            var profile = go.GetComponent<VRMP.Build.Resize.ResizeProfile>();
            if (profile != null)
            {
                profile.MinusY = rect.KindEnum != OpeningKind.Door;
                profile.MinSize = MinSizeMetres;
            }

            marker.SetPoseFromRect();
            return marker;
        }

        // The generator works in the MESH's local space. On the 1x1x1 prefab the mesh
        // child is identity so this is a no-op, but [ B ] Cube Portall has a 1.05-scaled
        // FBX child — converting keeps that case honest.
        private Bounds LocalBoundsForMesh()
        {
            if (_target.transform == transform) return _pristineBounds;

            Vector3 c = _target.transform.InverseTransformPoint(
                transform.TransformPoint(_pristineBounds.center));
            Vector3 e = _target.transform.InverseTransformVector(
                transform.TransformVector(_pristineBounds.extents));

            return new Bounds(c, new Vector3(Mathf.Abs(e.x), Mathf.Abs(e.y), Mathf.Abs(e.z)) * 2f);
        }

#if UNITY_EDITOR
        [ContextMenu("Cut test hole (window)")]
        private void CutTestWindow() => CutTest(OpeningKind.Window);

        [ContextMenu("Cut test hole (door)")]
        private void CutTestDoor() => CutTest(OpeningKind.Door);

        // Lets the whole generator be exercised by right-clicking a wall in Play mode,
        // with no headset and no UI wiring.
        private void CutTest(OpeningKind kind)
        {
            var rect = OpeningRect.FromCorners(
                new Vector2(0.35f, 0.3f), new Vector2(0.65f, 0.8f),
                kind, "", false, LengthMetres, HeightMetres);

            if (TryAdd(rect, out int i, out string why))
                Debug.Log($"[VRMP] Test {kind} cut into '{name}' (index {i}).");
            else
                Debug.LogWarning($"[VRMP] Test {kind} rejected: {why}");
        }

        [ContextMenu("Clear openings")]
        private void ClearOpenings()
        {
            _openings.Clear();
            Rebuild();
            Debug.Log($"[VRMP] Openings cleared on '{name}'.");
        }
#endif
    }
}
