// CeilingSystem.cs
// Owns the ceiling panels: creates them, keeps the list, drives their per-frame follow,
// and carries them through save/load. Resolved through GameContext, like every other
// service here.
//
// Surfaces live under WorldPivot.Root — mandatory, not tidiness. A ceiling outside the
// pivot slides out from under itself the moment the player repositions the room, while
// the walls it is bound to move with the pivot.
//
// UNLIKE FloorSystem THERE IS NO "ACTIVE" SURFACE. Storeys are exclusive because a brush
// stroke has to land on exactly one of them; ceiling panels are separate objects that are
// each edited by pointing at them, so there is nothing to arbitrate.
//
// THE FOLLOW LOOP LIVES HERE, NOT ON THE SURFACES. One LateUpdate walking a short list
// beats N MonoBehaviour.Update calls, and — more importantly — LateUpdate is the ONLY
// correct place for it: walls are moved from Update (drag, resize, the joint solver), so a
// ceiling that resolved its anchors in Update would render a frame behind whichever
// systems happened to run after it. See the note on ordering below.

using System.Collections.Generic;
using UnityEngine;
using VRMP.Core;

namespace VRMP.Ceiling
{
    [DisallowMultipleComponent]
    public class CeilingSystem : MonoBehaviour
    {
        // THREE MATERIALS, ASSIGNED BY HAND — the same shape Selectable uses for every
        // other object in the game (Normal / Hovered / Selected), so a ceiling highlights
        // the way a block or a wall does and there is one convention to learn.
        //
        // Swapped whole rather than tinted through a MaterialPropertyBlock: an earlier
        // version multiplied a tint over one shared material, which meant the highlight
        // depended on whatever that material happened to look like. Three explicit slots
        // are what the rest of the project does, and they are the author's to choose.

        [Header("Materials")]
        [Tooltip("Normal, idle appearance of a ceiling panel.")]
        [SerializeField] private Material _normalMaterial;

        [Tooltip("Shown while the hand ray is on the panel.")]
        [SerializeField] private Material _hoveredMaterial;

        [Tooltip("Shown while the panel is the one being edited.")]
        [SerializeField] private Material _selectedMaterial;

        /// <summary>The three highlight materials, for CeilingSurface to apply.</summary>
        public Material NormalMaterial => _normalMaterial;
        public Material HoveredMaterial => _hoveredMaterial;
        public Material SelectedMaterial => _selectedMaterial;

        [Tooltip("Layer every panel is placed on. MUST NOT be Floor (7): DraggableWall " +
                 "and the builders raycast DOWN against that layer to seat walls, so a " +
                 "ceiling on it would have walls stand on the roof. Leave at 0 or " +
                 "NEGATIVE to use the default, layer 6 (FromHendsRay) — where every wall " +
                 "and block already lives, and what the hand ray looks at.")]
        // 0 AND NEGATIVE BOTH MEAN "NOT SET", and the default is 6 (FromHendsRay).
        //
        // Layer 0 (Default) is not a legitimate choice here, which is what lets it double
        // as the sentinel: a panel on layer 0 is invisible to the hand ray every other
        // system uses, so it can never be pointed at — and pointing at it is the only way
        // to delete it or reach its vertices. The panel renders perfectly and is
        // completely inert, with nothing anywhere to say why.
        //
        // That is not hypothetical: this field was serialized into the scene as 0 before
        // the default was 6, and a serialized value beats a code initializer — so panels
        // came up unselectable and un-hoverable until this fallback existed.
        //
        // Safe against the floor raycasts despite sharing a layer with walls: those cast
        // DOWNWARD from a wall's base, and a ceiling is above it. DraggableWall also
        // ignores its own colliders and now rejects anything carrying a CeilingSurface.
        [SerializeField] private int _ceilingLayer = DefaultCeilingLayer;

        private const int DefaultCeilingLayer = 6;   // FromHendsRay

        /// <summary>Layer to use, falling back to the default when unset (0 or negative).</summary>
        private int CeilingLayer =>
            _ceilingLayer <= 0 ? DefaultCeilingLayer : _ceilingLayer;

        [Tooltip("Seconds of stillness before a moved ceiling re-cooks its collider. " +
                 "Cooking is 8-40 ms, so it must not run while a wall is being dragged.")]
        [SerializeField] private float _settleDelay = 0.25f;

        private readonly List<CeilingSurface> _surfaces = new();

        public IReadOnlyList<CeilingSurface> Surfaces => _surfaces;

        private int _nextUid = 1;

        // Per-surface "moving" bookkeeping for the deferred cook.
        private readonly Dictionary<CeilingSurface, float> _settleAt = new();


        private void OnEnable() => GameContext.Register(this);
        private void OnDisable() => GameContext.Unregister(this);

        private void Start()
        {
            EnforceDoubleSided();
            CollectExistingSurfaces();
        }

        /// <summary>
        /// Force an EXPLICITLY ASSIGNED ceiling material to render both faces.
        ///
        /// A ceiling is seen from both sides in normal play: from underneath in its own
        /// room, and from above by anyone on the storey it separates. Either single-sided
        /// setting hides it half the time, and the failure reads as "the ceiling is
        /// missing" rather than as a material setting.
        ///
        /// Only the NORMAL material is touched — that is the one a panel wears almost all
        /// the time. The hover and select materials are momentary, and forcing settings on
        /// three assets that the author chose deliberately is more surprise than help.
        ///
        /// ⚠ Point these slots at materials the CEILINGS own, not at one shared with the
        /// walls: this writes into the asset (and persists it in the Editor), so a shared
        /// material would turn every wall in the game double-sided as a side effect.
        /// </summary>
        private void EnforceDoubleSided()
        {
            if (_normalMaterial == null) return;

            int cullId = Shader.PropertyToID("_Cull");
            if (!_normalMaterial.HasProperty(cullId)) return;

            if (Mathf.Approximately(_normalMaterial.GetFloat(cullId),
                                    (float)UnityEngine.Rendering.CullMode.Off))
                return;

            _normalMaterial.SetFloat(cullId, (float)UnityEngine.Rendering.CullMode.Off);
            Debug.Log("[Ceiling] set the ceiling material's Render Face to Both — a ceiling " +
                      "is seen from below and from above, and either single-sided setting " +
                      "hides it half the time.");
        }

        private void CollectExistingSurfaces()
        {
            _surfaces.Clear();
            foreach (var s in GetComponentsInChildren<CeilingSurface>(true))
                Adopt(s);

            // Also pick up anything authored under the pivot rather than under this
            // object, so a hand-placed panel is not silently unmanaged.
            Transform root = VRMP.Build.WorldPivot.Root;
            if (root != null && root != transform)
                foreach (var s in root.GetComponentsInChildren<CeilingSurface>(true))
                    Adopt(s);
        }

        private void Adopt(CeilingSurface s)
        {
            if (s == null || _surfaces.Contains(s)) return;
            _surfaces.Add(s);

            // Repair a panel that was authored, or created by an earlier build, on a layer
            // the hand ray cannot see. Without this an existing room stays unselectable
            // even after the default is fixed, because the panel object already exists.
            if (s.gameObject.layer != CeilingLayer)
            {
                Debug.Log($"[Ceiling] surface {s.SurfaceUid} was on layer " +
                          $"{s.gameObject.layer}; moved to {CeilingLayer} so the hand ray " +
                          $"can reach it.");
                s.gameObject.layer = CeilingLayer;
            }

            // An authored panel gets the same three materials as a drawn one, so the
            // highlight works on it too.
            s.SetMaterials(_normalMaterial, _hoveredMaterial, _selectedMaterial);

            if (s.SurfaceUid == 0) s.SurfaceUid = _nextUid++;
            else if (s.SurfaceUid >= _nextUid) _nextUid = s.SurfaceUid + 1;
        }

        // --- The follow loop --------------------------------------------------------

        /// <summary>
        /// Keep every panel sitting on its walls.
        ///
        /// LateUpdate, NOT Update. Walls are moved during Update by several independent
        /// systems — DraggableWall, WallGeometry.StretchEndTo via the joint solver, the
        /// resize arrows, WallTag.ChangeHeight — and Unity gives no ordering between
        /// those and this. Resolving in Update would leave the ceiling a frame behind
        /// whichever of them happened to run later, which reads on-device as the roof
        /// lagging the wall you are dragging.
        ///
        /// The mesh is rebuilt WITHOUT the collider while things move, and the collider is
        /// cooked once the surface has held still for _settleDelay. Cooking every frame of
        /// a drag would cost more than the entire frame budget.
        /// </summary>
        private void LateUpdate()
        {
            // FROZEN WHILE THE HOUSE IS A DOLLHOUSE MODEL. Anchors resolve to WORLD points
            // and the mesh is built from them under a surface that sits inside the pivot —
            // with the pivot shrunk and moved, a rebuild would apply its transform twice
            // and the roof would fly off the model. Frozen, the existing mesh simply rides
            // along as a child; on exit the walls are back where _resolved remembers them,
            // so AnchorsMoved() reports nothing and no rebuild happens at all.
            if (VRMP.Modes.DollhouseViewController.IsActive) return;

            float now = Time.unscaledTime;

            for (int i = _surfaces.Count - 1; i >= 0; i--)
            {
                var s = _surfaces[i];
                if (s == null) { _surfaces.RemoveAt(i); continue; }

                // A deactivated panel (deleted, pending undo) must not be rebuilt: it is
                // not visible, and its anchors may point at walls that are also gone.
                if (!s.isActiveAndEnabled) continue;

                if (s.AnchorsMoved())
                {
                    s.Rebuild(withCollider: false);
                    _settleAt[s] = now + _settleDelay;
                }
                else if (_settleAt.TryGetValue(s, out float due) && now >= due)
                {
                    _settleAt.Remove(s);
                    s.FlushCollider();
                }
            }
        }

        // --- Creation / removal -----------------------------------------------------

        /// <summary>
        /// Build a panel from a finished contour. Returns null when the ring cannot make a
        /// surface, having created nothing.
        /// </summary>
        public CeilingSurface CreateSurface(List<CeilingAnchor> contour)
        {
            if (contour == null || contour.Count < CeilingMeshBuilder.MinPoints)
            {
                Debug.LogWarning($"[Ceiling] refused a contour of " +
                                 $"{(contour == null ? 0 : contour.Count)} points; " +
                                 $"{CeilingMeshBuilder.MinPoints} are needed to enclose an area.");
                return null;
            }

            var surface = CreateSurfaceObject();
            surface.SetContour(contour);

            // A ring with no area builds no mesh. Take the object back out rather than
            // leaving an invisible, collider-less panel in the scene.
            if (surface.GeneratedMesh == null || surface.GeneratedMesh.vertexCount == 0)
            {
                Debug.LogWarning("[Ceiling] contour encloses no area — no panel created.");
                Remove(surface);
                Destroy(surface.gameObject);
                return null;
            }

            // Report what was actually built, once per panel.
            //
            // Every way this feature has failed so far looked identical from inside the
            // headset — "the ceiling is there but nothing happens" — and each diagnosis
            // cost a build-and-deploy round trip. The layer, the collider and its cooked
            // mesh are exactly the three things that decide whether the panel can be
            // pointed at, so they are stated rather than inferred.
            var col = surface.GetComponent<MeshCollider>();
            var rend = surface.GetComponent<MeshRenderer>();
            Debug.Log($"[Ceiling] built surface {surface.SurfaceUid}: " +
                      $"layer={surface.gameObject.layer} " +
                      $"mat='{(rend != null && rend.sharedMaterial != null ? rend.sharedMaterial.name : "NONE")}' " +
                      $"verts={surface.GeneratedMesh.vertexCount} " +
                      $"tris={surface.GeneratedMesh.triangles.Length / 3} " +
                      $"collider={(col == null ? "NONE" : (col.sharedMesh == null ? "no mesh" : "ok"))} " +
                      $"enabled={(col != null && col.enabled)} " +
                      $"bounds={surface.GeneratedMesh.bounds.size}");

            return surface;
        }

        private CeilingSurface CreateSurfaceObject()
        {
            var go = new GameObject("CeilingSurface");
            go.layer = CeilingLayer;

            // Under the world pivot, at identity: all geometry is in the vertices.
            Transform parent = VRMP.Build.WorldPivot.Root != null
                ? VRMP.Build.WorldPivot.Root
                : transform;
            go.transform.SetParent(parent, false);
            go.transform.localPosition = Vector3.zero;
            go.transform.localRotation = Quaternion.identity;
            go.transform.localScale = Vector3.one;

            go.AddComponent<MeshFilter>();
            var mr = go.AddComponent<MeshRenderer>();
            // Materials are handed to the surface, which owns the Normal/Hovered/Selected
            // swap (see CeilingSurface.SetMaterials). Done after the CeilingSurface
            // component exists, further down.
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;

            go.AddComponent<MeshCollider>();

            var surface = go.AddComponent<CeilingSurface>();
            surface.SetMaterials(_normalMaterial, _hoveredMaterial, _selectedMaterial);
            surface.SurfaceUid = _nextUid++;

            // SELECTABLE IN MAIN MODE.
            //
            // SelectionController needs no changes for this: its _selectMask in the scene
            // is 705 (layers 0, 6, 7, 9), which already includes the ceiling layer, and it
            // resolves a hit with Get<Selectable>(). So the panel simply has to carry one.
            //
            // Its three materials are handed over so a ceiling highlights on hover and
            // selection the way a block does, using the same assets CeilingSurface uses in
            // ceiling mode — one look for the object, in both modes.
            var selectable = go.AddComponent<VRMP.Modes.Selectable>();
            selectable.SetMaterials(_normalMaterial, _hoveredMaterial, _selectedMaterial);
            selectable.SetHighlightRenderer(mr);
            go.name = $"CeilingSurface {surface.SurfaceUid}";

            _surfaces.Add(surface);
            return surface;
        }

        /// <summary>Stop managing a panel. Does not destroy it.</summary>
        public void Remove(CeilingSurface surface)
        {
            if (surface == null) return;
            _surfaces.Remove(surface);
            _settleAt.Remove(surface);
        }

        /// <summary>Destroy every panel. Used when a room is cleared or loaded.</summary>
        public void Clear()
        {
            for (int i = 0; i < _surfaces.Count; i++)
                if (_surfaces[i] != null) Destroy(_surfaces[i].gameObject);

            _surfaces.Clear();
            _settleAt.Clear();
            _nextUid = 1;
        }

        // --- Save / load ------------------------------------------------------------

        /// <summary>Capture every panel for a room file.</summary>
        public VRMP.Ceiling.Save.CeilingSaveData CaptureSave()
        {
            var save = new VRMP.Ceiling.Save.CeilingSaveData();

            for (int i = 0; i < _surfaces.Count; i++)
            {
                var s = _surfaces[i];

                // ACTIVE ONLY, matching how RoomSaveManager sweeps blocks: a panel
                // deleted with undo still pending is deactivated, and saving it would
                // bring a deleted ceiling back through the save file.
                if (s == null || !s.gameObject.activeSelf) continue;

                string encoded = VRMP.Ceiling.Save.CeilingCodec.Encode(s);
                if (!string.IsNullOrEmpty(encoded)) save.surfaces.Add(encoded);
            }

            return save;
        }

        /// <summary>
        /// Restore every panel from a room file. A null or empty payload leaves the scene
        /// exactly as it is, which is what a save written before ceilings existed must do.
        /// </summary>
        public void ApplySave(VRMP.Ceiling.Save.CeilingSaveData save)
        {
            if (save?.surfaces == null || save.surfaces.Count == 0) return;

            Clear();

            for (int i = 0; i < save.surfaces.Count; i++)
            {
                var surface = CreateSurfaceObject();

                if (!VRMP.Ceiling.Save.CeilingCodec.Decode(save.surfaces[i], surface))
                {
                    // Decode already logged why. Drop the empty panel rather than
                    // leaving an invisible object in the scene.
                    Remove(surface);
                    Destroy(surface.gameObject);
                    continue;
                }

                if (surface.SurfaceUid >= _nextUid) _nextUid = surface.SurfaceUid + 1;
                surface.gameObject.name = $"CeilingSurface {surface.SurfaceUid}";
                surface.Rebuild(withCollider: true);
            }
        }
    }
}
