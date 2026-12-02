// AirNavTestBench.cs
// Tools ▸ VRMP ▸ Air Nav Test Bench — a repeatable bake test for the flying grid, with
// pictures. One click: enter Play Mode, build a test ground far from the room, run the SAME
// fill the «Запекти» button runs on the Air layer, photograph the overlay from fixed
// cameras, write a report, leave Play Mode.
//
// WHAT IS ON THE GROUND (local metres; the whole bench sits at +500, +500 so the room's own
// colliders cannot leak into it):
//   - Ten compartments in a row under one roof, each reachable ONLY through the opening in
//     its own front wall. A compartment that fills means a flyer gets through that opening;
//     one that stays empty means it does not. The openings vary the one thing at a time:
//     width (0.25 — narrower than the flyer — to 1.2), height (0.3 — too low — and 0.6, the
//     edge), wall thickness (0.3, and a 0.6 tunnel), and two doors.
//   - Outside: boxes of 0.15 / 0.6 / 1.5 m — below the ground clearance, within a flyer's
//     climb, above it — and three slabs ("bridges") with 0.45 / 0.8 / 1.3 m of air under
//     them.
//   The roof is a collider only, like a ceiling panel but with no renderer, so the
//   cameras see into the compartments.
//
// WHERE THE RESULT GOES: Application.temporaryCachePath/AirNavTestBench/<time>/ — PNGs and
// report.txt — and the folder is written to AirNavTestBench/latest.txt and the console.
//
// Play Mode only because that is where the real overlay draws; nothing here touches the
// scene file, and every object it makes dies with Play Mode.

using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEngine;
using VRMP.Core;

namespace VRMP.Navigation.EditorTools
{
    internal static class AirNavTestBench
    {
        private const string PendingKey = "VRMP.AirNavTestBench.Pending";

        private const float OX = 500f, OZ = 500f;
        private const float RoomDepth = 3f, RoomHeight = 2.6f, BayWidth = 2f;
        private const int ShotWidth = 1600, ShotHeight = 900;

        private struct Opening
        {
            public string Name;
            public float Width, Sill, Lintel, Thickness;

            public Opening(string name, float width, float sill, float lintel, float thickness)
            {
                Name = name;
                Width = width;
                Sill = sill;
                Lintel = lintel;
                Thickness = thickness;
            }

            public bool IsDoor => Sill <= 0f;
        }

        // One bay each, left (x = -10) to right.
        private static readonly Opening[] Openings =
        {
            new("1 вікно 0.25 шир. (вужче за дрон)", 0.25f, 1.0f, 1.6f, 0.1f),
            new("2 вікно 0.40 шир.",                  0.40f, 1.0f, 1.6f, 0.1f),
            new("3 вікно 0.60 × 0.9",                 0.60f, 0.9f, 1.8f, 0.1f),
            new("4 вікно 1.20 × 1.1",                 1.20f, 0.9f, 2.0f, 0.1f),
            new("5 вікно 1.0 × 0.30 (нижче за дрон)", 1.00f, 1.0f, 1.3f, 0.1f),
            new("6 вікно 1.0 × 0.60 (на межі)",       1.00f, 1.0f, 1.6f, 0.1f),
            new("7 вікно 1×1, стіна 0.3",             1.00f, 0.9f, 1.9f, 0.3f),
            new("8 тунель 1×1, стіна 0.6",            1.00f, 0.9f, 1.9f, 0.6f),
            new("9 двері 0.5",                        0.50f, 0.0f, 2.0f, 0.1f),
            new("10 двері 0.9",                       0.90f, 0.0f, 2.0f, 0.1f),
        };

        private static readonly float[] BoxHeights = { 0.15f, 0.6f, 1.5f };
        private static readonly float[] BoxX = { -6f, -2f, 2f };
        private static readonly float[] BridgeClearance = { 0.45f, 0.8f, 1.3f };
        private static readonly float[] BridgeX = { 5.25f, 7.25f, 9.25f };

        private static IEnumerator _routine;
        private static bool _exitWhenDone;

        [MenuItem("Tools/VRMP/Air Nav Test Bench")]
        private static void Run()
        {
            if (_routine != null)
            {
                Debug.LogWarning("[AirNavTestBench] already running.");
                return;
            }

            if (EditorApplication.isPlaying)
            {
                Begin(exitWhenDone: false);
                return;
            }

            SessionState.SetBool(PendingKey, true);
            EditorApplication.isPlaying = true;
        }

        // Entering Play Mode may reload the domain, which clears every static here — the
        // request survives in SessionState and is picked up once Play Mode has started.
        [InitializeOnLoadMethod]
        private static void Hook()
        {
            EditorApplication.playModeStateChanged += state =>
            {
                if (state != PlayModeStateChange.EnteredPlayMode) return;
                if (!SessionState.GetBool(PendingKey, false)) return;

                SessionState.EraseBool(PendingKey);
                Begin(exitWhenDone: true);
            };
        }

        private static void Begin(bool exitWhenDone)
        {
            _exitWhenDone = exitWhenDone;
            _routine = Routine();
            EditorApplication.update += Tick;
        }

        private static void Tick()
        {
            bool alive;
            try
            {
                alive = EditorApplication.isPlaying && _routine != null && _routine.MoveNext();
            }
            catch (System.Exception e)
            {
                Debug.LogException(e);
                alive = false;
            }

            if (alive) return;

            EditorApplication.update -= Tick;
            _routine = null;
            if (_exitWhenDone && EditorApplication.isPlaying) EditorApplication.isPlaying = false;
        }

        // --- The run -------------------------------------------------------------------

        private static IEnumerator Routine()
        {
            // Let the scene come up: GameContext registrations, the air system NavigationSystem
            // attaches in Awake, the overlay NavigationController makes in OnEnable.
            for (int until = Time.frameCount + 30; Time.frameCount < until;) yield return null;

            var air = GameContext.Get<AirNavigationSystem>();
            var ctrl = GameContext.Get<NavigationController>();
            if (air == null)
            {
                Debug.LogError("[AirNavTestBench] no AirNavigationSystem in the running scene.");
                yield break;
            }

            var root = new GameObject("[ Air Nav Test Bench ]");
            var mats = new Materials();
            BuildGround(root.transform, mats);
            Physics.SyncTransforms();

            // The fill's own per-frame budget is sized for 72 Hz in a headset; here it only
            // has to finish. The volume is trimmed to the bench so the fill does not spend
            // itself on the void beyond the slab. Both changes die with Play Mode.
            SetField(air, "_fillBudgetMs", 50f);
            SetField(air, "_fillQueryCeiling", 1_000_000);
            SetField(air, "_fillHalfExtents", new Vector3(12f, 6f, 6.5f));

            air.Clear();
            var seed = new Vector3(OX, 1.6f, OZ - 1f);
            float started = Time.realtimeSinceStartup;
            if (!air.BeginFill(seed))
            {
                Debug.LogError("[AirNavTestBench] the fill refused to start at " + seed);
                yield break;
            }

            while (air.IsFilling && Time.realtimeSinceStartup - started < 180f) yield return null;
            bool finished = !air.IsFilling;
            if (!finished) air.CancelFill();
            float seconds = Time.realtimeSinceStartup - started;
            yield return null;

            // Show the flying grid the way the Air layer does.
            if (ctrl != null) ctrl.SetLayer(NavLayer.Air);
            var overlay = ctrl != null ? ctrl.GetComponentInChildren<AirNavOverlay>(true) : null;
            if (overlay == null) overlay = Object.FindFirstObjectByType<AirNavOverlay>(FindObjectsInactive.Include);
            if (overlay != null)
            {
                overlay.SetVisible(true);
                overlay.Invalidate();
            }

            var dir = Path.Combine(Application.temporaryCachePath, "AirNavTestBench",
                                   System.DateTime.Now.ToString("yyyyMMdd_HHmmss"));
            Directory.CreateDirectory(dir);

            var rt = new RenderTexture(ShotWidth, ShotHeight, 24, RenderTextureFormat.ARGB32,
                                       RenderTextureReadWrite.sRGB) { antiAliasing = 4 };
            var camGo = new GameObject("Bench Camera");
            camGo.transform.SetParent(root.transform, false);
            var cam = camGo.AddComponent<Camera>();
            cam.stereoTargetEye = StereoTargetEyeMask.None;
            cam.targetTexture = rt;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.10f, 0.11f, 0.13f, 1f);
            cam.fieldOfView = 60f;
            cam.nearClipPlane = 0.05f;
            cam.farClipPlane = 200f;

            var shots = new List<(string name, Vector3 pos, Vector3 look)>
            {
                ("01_overview", new Vector3(0f, 9f, -10f), new Vector3(0f, 0.5f, 0.5f)),
                ("02_top", new Vector3(0f, 16f, -1.2f), new Vector3(0f, 0f, -1f)),
                ("03_bays_1-2", new Vector3(-8f, 1.9f, -3.4f), new Vector3(-8f, 1.1f, 0.6f)),
                ("04_bays_3-4", new Vector3(-4f, 1.9f, -3.4f), new Vector3(-4f, 1.1f, 0.6f)),
                ("05_bays_5-6", new Vector3(0f, 1.9f, -3.4f), new Vector3(0f, 1.1f, 0.6f)),
                ("06_bays_7-8", new Vector3(4f, 1.9f, -3.4f), new Vector3(4f, 1.1f, 0.6f)),
                ("07_bays_9-10", new Vector3(8f, 1.9f, -3.4f), new Vector3(8f, 1.1f, 0.6f)),
                ("08_bay4_from_inside", new Vector3(-3f, 1.7f, 2.7f), new Vector3(-3f, 1.1f, -1f)),
                ("09_bay8_tunnel_side", new Vector3(2.2f, 2.2f, -1.6f), new Vector3(3f, 1.2f, 0.3f)),
                ("10_boxes", new Vector3(-2f, 3.2f, -6.2f), new Vector3(-2f, 0.3f, -2f)),
                ("11_bridges", new Vector3(7.2f, 2.4f, -7.2f), new Vector3(7.2f, 0.5f, -4f)),
            };

            foreach (var shot in shots)
            {
                // The overlay fades out from 6 to 20 m (a headset never needs more); the two
                // wide shots are taken from further than that, so they get a longer fade.
                bool wide = shot.pos.y > 5f;
                SetOverlayFade(overlay, wide ? 40f : 6f, wide ? 80f : 20f);

                Aim(cam, shot.pos, shot.look);
                for (int until = Time.frameCount + 3; Time.frameCount < until;) yield return null;
                Capture(rt, Path.Combine(dir, shot.name + ".png"));
            }

            // The frame a hand ray points at lights up — needs a tracked hand in the mode,
            // which a bench does not have. Show the look instead: every frame lit, once.
            if (TryLightFrames(overlay, out var restore))
            {
                Aim(cam, new Vector3(-4f, 1.9f, -3.4f), new Vector3(-4f, 1.1f, 0.6f));
                for (int until = Time.frameCount + 3; Time.frameCount < until;) yield return null;
                Capture(rt, Path.Combine(dir, "12_bays_3-4_frame_highlight.png"));
                restore();
            }

            File.WriteAllText(Path.Combine(dir, "report.txt"), Report(air, finished, seconds), Encoding.UTF8);
            File.WriteAllText(Path.Combine(Application.temporaryCachePath, "AirNavTestBench", "latest.txt"), dir);
            Debug.Log("[AirNavTestBench] done — " + dir);

            cam.targetTexture = null;
            rt.Release();
        }

        // --- Ground --------------------------------------------------------------------

        private sealed class Materials
        {
            public readonly Material Floor = Make(new Color(0.22f, 0.23f, 0.25f));
            public readonly Material Wall = Make(new Color(0.70f, 0.70f, 0.72f));
            public readonly Material Box = Make(new Color(0.85f, 0.55f, 0.25f));
            public readonly Material Bridge = Make(new Color(0.30f, 0.55f, 0.85f));

            private static Material Make(Color c)
            {
                var sh = Shader.Find("Universal Render Pipeline/Lit");
                var m = new Material(sh != null ? sh : Shader.Find("Standard"));
                if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", c);
                if (m.HasProperty("_Color")) m.SetColor("_Color", c);
                return m;
            }
        }

        private static void BuildGround(Transform root, Materials mats)
        {
            const int RoomLayer = 6, FloorLayer = 7;   // FromHendsRay, Floor — see the README
            const float T = 0.05f;

            var lightGo = new GameObject("Bench Light");
            lightGo.transform.SetParent(root, false);
            var light = lightGo.AddComponent<Light>();
            light.type = LightType.Directional;
            light.intensity = 1.1f;
            lightGo.transform.rotation = Quaternion.Euler(55f, -35f, 0f);

            Block(root, "Floor", FloorLayer, new Vector3(-11f, -0.1f, -6.5f), new Vector3(11f, 0f, 4f), mats.Floor);

            float x0 = -Openings.Length * BayWidth * 0.5f;
            for (int i = 0; i < Openings.Length; i++)
            {
                var o = Openings[i];
                float bx0 = x0 + i * BayWidth, bx1 = bx0 + BayWidth, cx = bx0 + BayWidth * 0.5f;
                float h = o.Thickness * 0.5f;
                float ox0 = cx - o.Width * 0.5f, ox1 = cx + o.Width * 0.5f;

                Block(root, $"Bay {i + 1} wall L", RoomLayer, new Vector3(bx0, 0f, -h), new Vector3(ox0, RoomHeight, h), mats.Wall);
                Block(root, $"Bay {i + 1} wall R", RoomLayer, new Vector3(ox1, 0f, -h), new Vector3(bx1, RoomHeight, h), mats.Wall);
                if (!o.IsDoor)
                    Block(root, $"Bay {i + 1} sill", RoomLayer, new Vector3(ox0, 0f, -h), new Vector3(ox1, o.Sill, h), mats.Wall);
                Block(root, $"Bay {i + 1} lintel", RoomLayer, new Vector3(ox0, o.Lintel, -h), new Vector3(ox1, RoomHeight, h), mats.Wall);

                Block(root, $"Bay {i + 1} partition", RoomLayer, new Vector3(bx0 - T, 0f, 0f), new Vector3(bx0 + T, RoomHeight, RoomDepth), mats.Wall);
            }

            float xEnd = x0 + Openings.Length * BayWidth;
            Block(root, "Partition end", RoomLayer, new Vector3(xEnd - T, 0f, 0f), new Vector3(xEnd + T, RoomHeight, RoomDepth), mats.Wall);
            Block(root, "Back wall", RoomLayer, new Vector3(x0 - T, 0f, RoomDepth - T), new Vector3(xEnd + T, RoomHeight, RoomDepth + T), mats.Wall);

            // A ceiling panel as the game builds it — zero thickness, double-sided, sitting
            // on the wall tops — but with no renderer, so the cameras look into the bays.
            RoofPanel(root, RoomLayer, x0 - T, xEnd + T, -0.35f, RoomDepth + T, RoomHeight);

            for (int i = 0; i < BoxHeights.Length; i++)
                Block(root, $"Box {BoxHeights[i]:F2}", RoomLayer,
                      new Vector3(BoxX[i] - 0.5f, 0f, -2.5f), new Vector3(BoxX[i] + 0.5f, BoxHeights[i], -1.5f), mats.Box);

            for (int i = 0; i < BridgeClearance.Length; i++)
                Block(root, $"Bridge {BridgeClearance[i]:F2}", RoomLayer,
                      new Vector3(BridgeX[i] - 0.75f, BridgeClearance[i], -4.6f),
                      new Vector3(BridgeX[i] + 0.75f, BridgeClearance[i] + 0.1f, -3.4f), mats.Bridge);
        }

        private static void Block(Transform root, string name, int layer, Vector3 min, Vector3 max, Material mat)
        {
            var size = max - min;
            if (size.x <= 0.001f || size.y <= 0.001f || size.z <= 0.001f) return;

            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = name;
            go.layer = layer;
            go.transform.SetParent(root, false);
            go.transform.position = new Vector3(OX + (min.x + max.x) * 0.5f, (min.y + max.y) * 0.5f, OZ + (min.z + max.z) * 0.5f);
            go.transform.localScale = size;
            go.GetComponent<MeshRenderer>().sharedMaterial = mat;

            // A collider made from script answers no query until both filters are cleared —
            // see the runtime-collider memory / FloorLevel.NormaliseColliderFilters.
            var col = go.GetComponent<BoxCollider>();
            col.includeLayers = 0;
            col.excludeLayers = 0;
        }

        private static void RoofPanel(Transform root, int layer, float x0, float x1, float z0, float z1, float y)
        {
            var go = new GameObject("Roof (collider only)") { layer = layer };
            go.transform.SetParent(root, false);
            go.transform.position = new Vector3(OX, y, OZ);

            var mesh = new Mesh { name = "Bench roof" };
            mesh.vertices = new[]
            {
                new Vector3(x0, 0f, z0), new Vector3(x1, 0f, z0), new Vector3(x1, 0f, z1), new Vector3(x0, 0f, z1),
            };
            mesh.triangles = new[] { 0, 2, 1, 0, 3, 2, 0, 1, 2, 0, 2, 3 };
            mesh.RecalculateBounds();

            var col = go.AddComponent<MeshCollider>();
            col.sharedMesh = mesh;
            col.includeLayers = 0;
            col.excludeLayers = 0;
        }

        // --- Pictures ------------------------------------------------------------------

        private static void Aim(Camera cam, Vector3 localPos, Vector3 localLook)
        {
            var p = new Vector3(OX + localPos.x, localPos.y, OZ + localPos.z);
            var l = new Vector3(OX + localLook.x, localLook.y, OZ + localLook.z);
            var fwd = l - p;
            var up = Mathf.Abs(Vector3.Dot(fwd.normalized, Vector3.up)) > 0.98f ? Vector3.forward : Vector3.up;
            cam.transform.SetPositionAndRotation(p, Quaternion.LookRotation(fwd, up));
        }

        private static void Capture(RenderTexture rt, string path)
        {
            // The camera renders multisampled (thin lines alias badly otherwise); a Blit into
            // a plain texture resolves it, which reading the MSAA target directly may not.
            var resolved = RenderTexture.GetTemporary(rt.width, rt.height, 0, RenderTextureFormat.ARGB32,
                                                      RenderTextureReadWrite.sRGB);
            Graphics.Blit(rt, resolved);

            var prev = RenderTexture.active;
            RenderTexture.active = resolved;
            var tex = new Texture2D(rt.width, rt.height, TextureFormat.RGB24, false);
            tex.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0);
            tex.Apply();
            RenderTexture.active = prev;
            RenderTexture.ReleaseTemporary(resolved);

            File.WriteAllBytes(path, tex.EncodeToPNG());
            Object.Destroy(tex);
        }

        private static void SetOverlayFade(AirNavOverlay overlay, float start, float end)
        {
            if (overlay == null) return;

            var flags = BindingFlags.Instance | BindingFlags.NonPublic;
            foreach (var name in new[] { "_pointMats", "_linkMats" })
            {
                if (typeof(AirNavOverlay).GetField(name, flags)?.GetValue(overlay) is not Material[] mats) continue;
                foreach (var m in mats)
                {
                    if (m == null) continue;
                    m.SetFloat("_FadeStart", start);
                    m.SetFloat("_FadeEnd", end);
                }
            }
        }

        /// <summary>Paint every window frame in the hover colour for one shot. Reflection:
        /// the overlay keeps its materials private, and should.</summary>
        private static bool TryLightFrames(AirNavOverlay overlay, out System.Action restore)
        {
            restore = null;
            if (overlay == null) return false;

            var flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var mats = typeof(AirNavOverlay).GetField("_linkMats", flags)?.GetValue(overlay) as Material[];
            var hot = typeof(AirNavOverlay).GetField("_frameHotColor", flags)?.GetValue(overlay);
            var hotWidth = typeof(AirNavOverlay).GetField("_frameHotWidth", flags)?.GetValue(overlay);
            const int Frame = 5;   // AirNavOverlay's link kind index
            if (mats == null || mats.Length <= Frame || mats[Frame] == null || hot == null || hotWidth == null) return false;

            var m = mats[Frame];
            var oldColor = m.GetColor("_LinkColor");
            float oldWidth = m.GetFloat("_LinkWidth");
            m.SetColor("_LinkColor", (Color)hot);
            m.SetFloat("_LinkWidth", (float)hotWidth);
            restore = () =>
            {
                m.SetColor("_LinkColor", oldColor);
                m.SetFloat("_LinkWidth", oldWidth);
            };
            return true;
        }

        // --- Report --------------------------------------------------------------------

        private static string Report(AirNavigationSystem air, bool finished, float seconds)
        {
            var grid = air.Grid;
            var sb = new StringBuilder();
            sb.AppendLine($"Air Nav Test Bench — {System.DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            sb.AppendLine($"fill: {(finished ? "done" : "TIMED OUT")}, {seconds:F1} s, {air.LastFillQueries:N0} queries, " +
                          $"{grid.Count:N0} nodes, cell {grid.CellSize:F2} m");
            sb.AppendLine($"flyer {air.AgentSize:F2} m, ground clearance {air.GroundClearance:F2} m, climb {air.MaxClimb:F2} m");
            sb.AppendLine();

            float x0 = -Openings.Length * BayWidth * 0.5f;
            sb.AppendLine("BAYS — a bay fills only if a flyer gets through its opening:");
            for (int i = 0; i < Openings.Length; i++)
            {
                var o = Openings[i];
                float bx0 = x0 + i * BayWidth, cx = bx0 + BayWidth * 0.5f, h = o.Thickness * 0.5f;

                int inside = 0, holes = 0, crossings = 0;
                float bandLo = float.MaxValue, bandHi = float.MinValue;

                for (int s = 0; s < grid.Count; s++)
                {
                    var c = grid.GetCell(s);
                    float lx = (c.X + 0.5f) * grid.CellSize - OX;
                    float lz = (c.Z + 0.5f) * grid.CellSize - OZ;
                    float floor = grid.GetFloor(s);

                    if (lx > bx0 + 0.25f && lx < bx0 + BayWidth - 0.25f && lz > h + 0.4f && lz < RoomDepth - 0.3f && floor < 0.3f)
                        inside++;

                    bool inOpening = lx > cx - o.Width * 0.5f - 0.1f && lx < cx + o.Width * 0.5f + 0.1f;
                    if (!inOpening) continue;

                    if (Mathf.Abs(lz) <= h + 0.06f && (grid.GetFlags(s) & AirPointFlags.OpenSky) == 0 &&
                        grid.GetCeil(s) < RoomHeight - 0.2f)
                        holes++;

                    // Links that cross the wall line z = 0 (from the -Z side going +Z) BELOW the
                    // roof — the roof-top grid crosses the same line above it.
                    if (lz < 0f && lz > -h - 0.2f && floor < RoomHeight - 0.3f)
                    {
                        for (int l = grid.FirstLink(s, AirGrid.PosZ); l >= 0; l = grid.NextLink(l))
                        {
                            if (!grid.TryGetLink(s, AirGrid.PosZ, l, out float lo, out float hi, out int far)) continue;

                            var fc = grid.GetCell(far);
                            if ((fc.Z + 0.5f) * grid.CellSize - OZ <= 0f || grid.GetFloor(far) >= RoomHeight - 0.3f) continue;

                            crossings++;
                            bandLo = Mathf.Min(bandLo, lo);
                            bandHi = Mathf.Max(bandHi, hi);
                        }
                    }
                }

                string verdict = inside > 0 ? "ПРОХОДИТЬ" : "не проходить";
                string band = crossings > 0 ? $", смуга {bandLo:F2}..{bandHi:F2} м" : "";
                sb.AppendLine($"  {o.Name,-38} {verdict,-13} вузлів у відсіку {inside,5}, " +
                              $"вузлів в отворі {holes,4}, зв'язків крізь стіну {crossings,3}{band}");
            }

            sb.AppendLine();
            sb.AppendLine("BOXES (1×1 m) — top nodes are the grid draped over the box:");
            for (int i = 0; i < BoxHeights.Length; i++)
            {
                int top = CountNodes(grid, BoxX[i] - 0.4f, BoxX[i] + 0.4f, -2.4f, -1.6f,
                                     f => Mathf.Abs(f - BoxHeights[i]) < 0.05f);
                sb.AppendLine($"  box {BoxHeights[i]:F2} m: {top} nodes on top");
            }

            sb.AppendLine();
            sb.AppendLine("BRIDGES — nodes UNDER the slab (floor 0, ceiling at the slab):");
            for (int i = 0; i < BridgeClearance.Length; i++)
            {
                float clearance = BridgeClearance[i];
                int under = CountNodes(grid, BridgeX[i] - 0.6f, BridgeX[i] + 0.6f, -4.5f, -3.5f,
                                       f => f < 0.05f, c => Mathf.Abs(c - clearance) < 0.05f);
                int over = CountNodes(grid, BridgeX[i] - 0.6f, BridgeX[i] + 0.6f, -4.5f, -3.5f,
                                      f => Mathf.Abs(f - (clearance + 0.1f)) < 0.05f);
                sb.AppendLine($"  clearance {clearance:F2} m: {under} nodes under, {over} on top");
            }

            return sb.ToString();
        }

        private static int CountNodes(AirGrid grid, float x0, float x1, float z0, float z1,
                                      System.Func<float, bool> floorTest, System.Func<float, bool> ceilTest = null)
        {
            int n = 0;
            for (int s = 0; s < grid.Count; s++)
            {
                var c = grid.GetCell(s);
                float lx = (c.X + 0.5f) * grid.CellSize - OX;
                float lz = (c.Z + 0.5f) * grid.CellSize - OZ;
                if (lx < x0 || lx > x1 || lz < z0 || lz > z1) continue;
                if (!floorTest(grid.GetFloor(s))) continue;
                if (ceilTest != null && !ceilTest(grid.GetCeil(s))) continue;
                n++;
            }
            return n;
        }

        private static void SetField(object target, string name, object value)
        {
            var f = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            if (f != null) f.SetValue(target, value);
            else Debug.LogWarning($"[AirNavTestBench] {target.GetType().Name}.{name} not found — left as is.");
        }
    }
}
