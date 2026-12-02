// NavMeshOverlay.cs
// Draws the navigation grid: one instanced quad per point, in a single draw call.
//
// ⚠ THE CLASS NAME IS HISTORICAL. It used to draw Unity's baked NavMesh; it now draws
// this project's own NavGrid, and nothing here touches UnityEngine.AI. The name is kept
// because the scene references this script by GUID — renaming the file or the class would
// write `m_Script: {fileID: 0}` into 1_Game.unity and the overlay would silently vanish
// from the scene object with no warning anywhere. Not worth a rename.
//
// PROCEDURAL INSTANCING, NOT A GENERATED MESH.
// A 20x20 m room at 0.10 m cells is ~40k points; at 0.05 m it is ~160k. Built as quads
// that is 160k-640k vertices, rebuilt on every change — and during a brush stroke the
// grid changes every frame. Here the mesh is four vertices and the per-point buffer is
// only re-uploaded when NavGrid.Version moves.
//
// IT CREATES ITSELF. No inspector wiring: mesh, material and buffer are all built in
// code, matching FloorWireOverlay and FloorBrushHighlight. The reasoning is not stylistic
// — a guide that fails to appear because a reference was left empty is indistinguishable
// from a broken shader, and this project has burned several build cycles on exactly that.

using UnityEngine;
using UnityEngine.Rendering;
using VRMP.Core;

namespace VRMP.Navigation
{
    [DisallowMultipleComponent]
    public class NavMeshOverlay : MonoBehaviour
    {
        /// <summary>
        /// Per-point GPU data. MUST match the NavPoint struct in NavPoints.shader field
        /// for field — a mismatch here does not error, it draws garbage.
        /// </summary>
        private struct PointData
        {
            public Vector3 Position;
            public float Cost;
            public float Flags;
        }

        private const int Stride = sizeof(float) * 5;

        /// <summary>
        /// One connection between two points. MUST match NavLink in NavLinks.shader.
        /// </summary>
        private struct LinkData
        {
            public Vector3 From;
            public Vector3 To;
        }

        private const int LinkStride = sizeof(float) * 6;

        // Sizes in fractions of a cell, thinner than the shaders' defaults (0.28 / 0.12): at
        // those the floor read as a carpet rather than a lattice. Matches AirNavOverlay, so
        // flipping between the two grids does not change the look. Constants, not serialized
        // fields — this component lives in the scene, where a field added now loads as 0.
        private const float PointScale = 0.20f;
        private const float LinkWidth = 0.04f;
        private static readonly int PointScaleId = Shader.PropertyToID("_PointScale");
        private static readonly int LinkWidthId = Shader.PropertyToID("_LinkWidth");

        [Header("Links")]
        // POINTS ALONE DO NOT SAY WHAT IS CONNECTED.
        //
        // A staircase where every tread was found but no riser is climbable looks exactly
        // like one that is fully navigable — the points are all there either way. The
        // links are what make the difference visible, which is why they are on by default
        // rather than being a debug extra.
        [Tooltip("Draw the connections between neighbouring points. ⚠ THE thing that " +
                 "shows whether the grid is actually navigable rather than merely " +
                 "populated — a gap in the links is a gap nothing can cross.")]
        [SerializeField] private bool _drawLinks = true;

        [Header("Look")]
        [Tooltip("Metres the points are lifted above the surface they describe, so they " +
                 "do not z-fight with the floor they are lying on.")]
        [SerializeField] private float _lift = 0.015f;

        [Tooltip("Optional. Replaces the runtime material — for looking AT the grid with " +
                 "a different shader rather than through it. Leave empty for normal use.")]
        [SerializeField] private Material _materialOverride;

        [Header("Budget")]
        [Tooltip("Stop drawing past this many points. A safety valve, not a feature: if " +
                 "it ever trips, the grid is larger than the headset should be asked to " +
                 "draw and the cell size wants raising.")]
        [SerializeField] private int _maxDrawn = 400_000;

        private Mesh _quad;
        private Material _material;
        private Material _linkMaterial;
        private GraphicsBuffer _buffer;
        private GraphicsBuffer _linkBuffer;
        private PointData[] _cpu;
        private LinkData[] _linkCpu;
        private int _linkCount;

        // Scratch for NavGrid.GetLinks — at most two per point (+X and +Z).
        private readonly NavCell[] _linkScratch = new NavCell[2];

        private int _uploadedVersion = -1;
        private int _uploadedCount;

        private static readonly int NavPointsId = Shader.PropertyToID("_NavPoints");
        private static readonly int NavLinksId = Shader.PropertyToID("_NavLinks");
        private static readonly int CellSizeId = Shader.PropertyToID("_VRMPNavCellSize");

        /// <summary>Whether the overlay is currently drawing.</summary>
        public bool IsVisible { get; private set; }

        public void SetVisible(bool visible) => IsVisible = visible;

        /// <summary>Force a re-upload on the next draw. The grid bumps its own Version on
        /// every mutation, so this is only needed when the SOURCE changes — a different
        /// grid instance, or a reload.</summary>
        public void Invalidate() => _uploadedVersion = -1;

        private void OnDisable()
        {
            // Release here as well as OnDestroy: a GraphicsBuffer surviving a disable is a
            // native allocation with no owner, which on a Quest is a slow bleed.
            ReleaseBuffer();
            ReleaseLinkBuffer();
        }

        private void OnDestroy()
        {
            ReleaseBuffer();
            ReleaseLinkBuffer();

            if (_quad != null) Destroy(_quad);
            if (_material != null) Destroy(_material);
            if (_linkMaterial != null) Destroy(_linkMaterial);
        }

        private void LateUpdate()
        {
            if (!IsVisible) return;

            // Not drawn in the dollhouse view: the grid now follows the pivot (NavSpace) and
            // would shrink with the model, but the overlay is an editing aid and the
            // dollhouse is not an editing mode. Skipped here rather than via SetVisible so
            // the player's own toggle survives.
            if (VRMP.Modes.DollhouseViewController.IsActive) return;

            var system = GameContext.Get<NavigationSystem>();
            var grid = system != null ? system.Grid : null;

            if (grid == null || grid.Count == 0) return;

            if (!EnsureResources()) return;

            if (grid.Version != _uploadedVersion) Upload(grid);
            if (_uploadedCount == 0) return;

            var mat = _materialOverride != null ? _materialOverride : _material;
            if (mat == null) return;

            mat.SetBuffer(NavPointsId, _buffer);
            mat.SetFloat(CellSizeId, grid.CellSize);

            // The buffer is in pivot space (NavSpace): the shader takes it to world with
            // the room's matrix, set every frame so Room Setup drags the overlay along.
            var toWorld = NavSpace.LocalToWorld;
            mat.SetMatrix(NavSpace.NavToWorldId, toWorld);

            // The bounds MUST enclose the whole grid: DrawMeshInstancedProcedural culls
            // against it, so bounds that are too small make the overlay disappear at
            // certain head angles — which reads as a flickering render bug, not a wrong
            // number. In WORLD, hence the conversion.
            var worldBounds = NavSpace.BoundsToWorld(grid.Bounds);

            Graphics.DrawMeshInstancedProcedural(
                _quad, 0, mat, worldBounds, _uploadedCount,
                properties: null,
                castShadows: ShadowCastingMode.Off,
                receiveShadows: false,
                layer: gameObject.layer);

            if (!_drawLinks || _linkCount == 0 || _linkMaterial == null) return;

            _linkMaterial.SetBuffer(NavLinksId, _linkBuffer);
            _linkMaterial.SetFloat(CellSizeId, grid.CellSize);
            _linkMaterial.SetMatrix(NavSpace.NavToWorldId, toWorld);

            Graphics.DrawMeshInstancedProcedural(
                _quad, 0, _linkMaterial, worldBounds, _linkCount,
                properties: null,
                castShadows: ShadowCastingMode.Off,
                receiveShadows: false,
                layer: gameObject.layer);
        }

        // --- Upload ---------------------------------------------------------------------

        /// <summary>
        /// Copy the grid into the GPU buffer.
        ///
        /// Whole-buffer, not incremental. A partial upload keyed on a dirty range would be
        /// the obvious optimisation and it is premature: the grid's slots move on removal
        /// (swap-with-last), so a "dirty range" is not a range at all after the first
        /// erase. Uploading 40k points is ~800 KB, which is affordable at the rate a brush
        /// actually changes things.
        /// </summary>
        private void Upload(NavGrid grid)
        {
            int count = Mathf.Min(grid.Count, _maxDrawn);

            if (count > _maxDrawn && !_warnedOverBudget)
            {
                _warnedOverBudget = true;
                Debug.LogWarning($"[NavMeshOverlay] {grid.Count} points exceeds the " +
                                 $"{_maxDrawn} draw budget; the rest are not drawn. Raise " +
                                 "the cell size.", this);
            }

            if (_cpu == null || _cpu.Length < count)
                _cpu = new PointData[Mathf.NextPowerOfTwo(Mathf.Max(count, 1024))];

            float cell = grid.CellSize;

            for (int slot = 0; slot < count; slot++)
            {
                var c = grid.GetCell(slot);

                _cpu[slot].Position = new Vector3(
                    (c.X + 0.5f) * cell,
                    grid.GetY(slot) + _lift,
                    (c.Z + 0.5f) * cell);

                _cpu[slot].Cost = grid.GetCost(slot);
                _cpu[slot].Flags = (float)(byte)grid.GetFlags(slot);
            }

            EnsureBuffer(count);
            if (_buffer == null) return;

            _buffer.SetData(_cpu, 0, 0, count);

            _uploadedCount = count;
            _uploadedVersion = grid.Version;

            if (_drawLinks) UploadLinks(grid, count);
            else _linkCount = 0;
        }

        /// <summary>
        /// Build the connection ribbons.
        ///
        /// Done in the same pass as the points and keyed on the same Version, so the two
        /// can never disagree about what the grid contains — a link drawn to a point that
        /// is no longer there would be worse than no link at all.
        ///
        /// Each link is found from ONE end only (NavGrid.GetLinks walks +X and +Z), so
        /// the count is bounded at twice the point count and nothing is drawn twice.
        /// </summary>
        private void UploadLinks(NavGrid grid, int pointCount)
        {
            int capacity = pointCount * 2;

            if (_linkCpu == null || _linkCpu.Length < capacity)
                _linkCpu = new LinkData[Mathf.NextPowerOfTwo(Mathf.Max(capacity, 1024))];

            float cell = grid.CellSize;
            float maxStep = 0.2f;

            var system = GameContext.Get<NavigationSystem>();
            if (system != null) maxStep = system.MaxStep;

            int written = 0;

            for (int slot = 0; slot < pointCount; slot++)
            {
                // A point about to be removed (red, fading) draws no links: they would
                // outlive it on screen by the fade's length, connecting to nothing.
                if ((grid.GetFlags(slot) & NavPointFlags.Doomed) != 0) continue;

                int n = grid.GetLinks(slot, maxStep, _linkScratch);
                if (n == 0) continue;

                var from = _cpu[slot].Position;

                for (int i = 0; i < n && written < _linkCpu.Length; i++)
                {
                    if (!grid.TryGetSlot(_linkScratch[i], out int farSlot)) continue;
                    if ((grid.GetFlags(farSlot) & NavPointFlags.Doomed) != 0) continue;

                    var c = _linkScratch[i];

                    _linkCpu[written].From = from;
                    _linkCpu[written].To = new Vector3(
                        (c.X + 0.5f) * cell,
                        grid.GetY(farSlot) + _lift,
                        (c.Z + 0.5f) * cell);

                    written++;
                }
            }

            _linkCount = written;
            if (written == 0) return;

            EnsureLinkBuffer(written);
            if (_linkBuffer == null)
            {
                _linkCount = 0;
                return;
            }

            _linkBuffer.SetData(_linkCpu, 0, 0, written);
        }

        private bool _warnedOverBudget;

        // --- Resources ------------------------------------------------------------------

        private bool EnsureResources()
        {
            if (_quad == null) _quad = BuildQuad();

            if (_material == null && _materialOverride == null)
            {
                _material = MakeMaterial("VRMP/NavPoints", "NavPoints (runtime)");
                if (_material == null) return false;
                _material.SetFloat(PointScaleId, PointScale);
            }

            if (_drawLinks && _linkMaterial == null)
            {
                _linkMaterial = MakeMaterial("VRMP/NavLinks", "NavLinks (runtime)");
                if (_linkMaterial != null) _linkMaterial.SetFloat(LinkWidthId, LinkWidth);
            }

            return true;
        }

        private void EnsureLinkBuffer(int count)
        {
            if (_linkBuffer != null && _linkBuffer.count >= count) return;

            ReleaseLinkBuffer();

            int capacity = Mathf.NextPowerOfTwo(Mathf.Max(count, 1024));
            _linkBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured,
                                             capacity, LinkStride);
        }

        private void ReleaseLinkBuffer()
        {
            if (_linkBuffer == null) return;

            _linkBuffer.Release();
            _linkBuffer = null;
            _linkCount = 0;
        }

        private void EnsureBuffer(int count)
        {
            if (_buffer != null && _buffer.count >= count) return;

            ReleaseBuffer();

            int capacity = Mathf.NextPowerOfTwo(Mathf.Max(count, 1024));
            _buffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, capacity, Stride);
        }

        private void ReleaseBuffer()
        {
            if (_buffer == null) return;

            _buffer.Release();
            _buffer = null;
            _uploadedVersion = -1;
            _uploadedCount = 0;
        }

        /// <summary>
        /// The four-vertex quad every instance draws.
        ///
        /// The positions are placeholders — the vertex shader rebuilds the corners from
        /// SV_VertexID and the cell size, so only the COUNT matters here. Bounds are set
        /// large because Unity would otherwise cull the source mesh itself; the real
        /// culling bounds are the ones passed to DrawMeshInstancedProcedural.
        /// </summary>
        private static Mesh BuildQuad()
        {
            var m = new Mesh { name = "NavPoint Quad" };
            m.hideFlags = HideFlags.HideAndDontSave;

            m.SetVertices(new[]
            {
                new Vector3(-0.5f, 0f, -0.5f),
                new Vector3( 0.5f, 0f, -0.5f),
                new Vector3(-0.5f, 0f,  0.5f),
                new Vector3( 0.5f, 0f,  0.5f),
            });

            m.SetTriangles(new[] { 0, 2, 1, 1, 2, 3 }, 0, calculateBounds: false);
            m.bounds = new Bounds(Vector3.zero, Vector3.one * 10000f);

            return m;
        }

        private static Material MakeMaterial(string shaderName, string materialName)
        {
            // NOTHING IN A SCENE REFERENCES THIS SHADER, so a player build strips it
            // unless it is listed in Project Settings > Graphics > Always Included
            // Shaders. In the Editor Shader.Find searches the whole project and succeeds
            // regardless — which is exactly how this kind of bug reaches a headset: it
            // works every time you test it and is missing in the build.
            var sh = Shader.Find(shaderName);
            if (sh == null)
            {
                Debug.LogError($"[NavMeshOverlay] Shader '{shaderName}' not found. Add " +
                               "it to Project Settings > Graphics > Always Included " +
                               "Shaders — nothing in a scene references it, so the build " +
                               "strips it. The navigation grid will be invisible until then.");
                return null;
            }

            return new Material(sh)
            {
                name = materialName,
                hideFlags = HideFlags.HideAndDontSave,
            };
        }
    }
}
