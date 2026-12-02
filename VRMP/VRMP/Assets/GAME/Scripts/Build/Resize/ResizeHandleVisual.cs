// ResizeHandleVisual.cs
// One resize arrow. Pooled and driven by ResizeController.
//
// Built along local +Z with total length 1, so the controller can point it with
// Quaternion.LookRotation(outward) and size it with a single uniform scale.
//
// Shape and proportions come from a ResizeArrowStyle asset (procedural, custom
// mesh, or prefab) rather than from consts here — see ResizeArrowStyle.
//
// Deliberately NOT parented to the target object: the target carries non-uniform
// scale, which would squash and shear the arrow. Like PinController's vertex
// markers, arrows live in world space and are re-posed every frame.
//
// The collider is an enlarged TRIGGER so the existing body raycasts
// (GrabHand.FindByRaycast, SelectionController.RaycastSelectable — both
// QueryTriggerInteraction.Ignore) never see it.

using UnityEngine;

namespace VRMP.Build.Resize
{
    public class ResizeHandleVisual : MonoBehaviour
    {
        private Renderer[] _renderers;
        private Material _current;
        private Mesh _ownedMesh;   // procedural cone — this instance's, so it must be freed

        /// <summary>Build an arrow from <paramref name="style"/>. Null uses the default
        /// style. A Mesh/Prefab source must point along +Z; its authored size does not
        /// matter, it is normalised to length 1 here.</summary>
        public static ResizeHandleVisual Create(ResizeArrowStyle style)
        {
            style ??= ResizeArrowStyle.Default;

            // A Mesh/Prefab source with nothing assigned falls through to the generated
            // arrow — showing the default beats showing no handles at all.
            if (style.Source == ResizeArrowSource.Prefab && style.Prefab != null)
                return Finish(BuildFromPrefab(style), style, null);

            if (style.Source == ResizeArrowSource.Mesh && style.Mesh != null)
                return Finish(BuildFromMesh(style), style, null);

            var root = BuildProceduralArrow(style, out Mesh cone);
            return Finish(root, style, cone);
        }

        private static ResizeHandleVisual Finish(GameObject root, ResizeArrowStyle style, Mesh ownedMesh)
        {
            root.name = "[ResizeArrow]";

            var handle = root.GetComponent<ResizeHandleVisual>();
            if (handle == null) handle = root.AddComponent<ResizeHandleVisual>();
            handle._renderers = root.GetComponentsInChildren<Renderer>();
            handle._ownedMesh = ownedMesh;

            // A single generous trigger box covering the whole arrow, so it is easy to
            // hit with the laser. Sized from the style, in unit-arrow space: always a
            // little larger than the visual, and it stays CENTRED on the arrow (0..1
            // along +Z) while the length padding grows it off both ends equally.
            float r = Mathf.Max(0.01f, style.UnitGrabRadius);
            float len = Mathf.Max(0.05f, style.UnitGrabLength);

            var col = root.GetComponent<BoxCollider>();
            if (col == null) col = root.AddComponent<BoxCollider>();
            col.isTrigger = true;
            col.center = new Vector3(0f, 0f, 0.5f);
            col.size = new Vector3(2f * r, 2f * r, len);

            root.SetActive(false);
            return handle;
        }

        private void OnDestroy()
        {
            if (_ownedMesh != null) Destroy(_ownedMesh);
        }

#if UNITY_EDITOR
        // The grab box is a trigger with no renderer, so it is invisible both in the
        // headset and in the Scene view unless gizmos are on. Drawing it is the only
        // practical way to tune the margin against the arrow it wraps.
        private void OnDrawGizmosSelected()
        {
            var col = GetComponent<BoxCollider>();
            if (col == null) return;

            Gizmos.matrix = transform.localToWorldMatrix;
            Gizmos.color = new Color(0.25f, 1f, 0.5f, 0.9f);
            Gizmos.DrawWireCube(col.center, col.size);
        }
#endif

        public void SetPose(Vector3 position, Vector3 outward, float length)
        {
            transform.SetPositionAndRotation(position, Quaternion.LookRotation(outward));
            transform.localScale = Vector3.one * length;
        }

        public void SetMaterial(Material m)
        {
            if (m == null || m == _current || _renderers == null) return;
            _current = m;
            foreach (var r in _renderers)
                if (r != null) r.sharedMaterial = m;
        }

        public void SetVisible(bool on)
        {
            if (gameObject.activeSelf != on) gameObject.SetActive(on);
        }

        // --- Custom mesh / prefab sources ------------------------------------------
        //
        // An authored arrow is modelled at whatever size was convenient, so it is
        // measured and normalised to length 1 along +Z under a wrapper. The wrapper is
        // what the controller scales; the child keeps the correction. Its measured
        // radius goes back to the style, so wall clearance (WallLateralOffset) accounts
        // for a fat custom head instead of assuming the procedural cone's girth.

        private static GameObject BuildFromMesh(ResizeArrowStyle style)
        {
            var root = new GameObject("[ResizeArrow]");

            var child = new GameObject("Mesh");
            child.transform.SetParent(root.transform, false);
            child.AddComponent<MeshFilter>().sharedMesh = style.Mesh;
            child.AddComponent<MeshRenderer>();

            Normalise(child.transform, style.Mesh.bounds, style);
            return root;
        }

        private static GameObject BuildFromPrefab(ResizeArrowStyle style)
        {
            var root = new GameObject("[ResizeArrow]");

            var child = Instantiate(style.Prefab);
            child.transform.SetParent(root.transform, false);
            child.transform.localPosition = Vector3.zero;
            child.transform.localRotation = Quaternion.identity;

            // Colliders on an authored prefab would be picked up by the body raycasts
            // that deliberately ignore the arrow's own trigger box, so an arrow could be
            // selected or grabbed as if it were a wall. Disable before destroying so they
            // leave the physics scene this frame rather than at the end of it.
            foreach (var c in child.GetComponentsInChildren<Collider>(true))
            {
                c.enabled = false;
                Destroy(c);
            }

            if (TryMeasure(child.transform, out Bounds local))
                Normalise(child.transform, local, style);

            return root;
        }

        // Bounds of every mesh under t, in t's own local space.
        private static bool TryMeasure(Transform t, out Bounds bounds)
        {
            bounds = default;
            bool any = false;

            foreach (var mf in t.GetComponentsInChildren<MeshFilter>(true))
            {
                var mesh = mf.sharedMesh;
                if (mesh == null) continue;

                Bounds mb = mesh.bounds;
                for (int i = 0; i < 8; i++)
                {
                    var corner = new Vector3(
                        (i & 1) == 0 ? mb.min.x : mb.max.x,
                        (i & 2) == 0 ? mb.min.y : mb.max.y,
                        (i & 4) == 0 ? mb.min.z : mb.max.z);

                    Vector3 p = t.InverseTransformPoint(mf.transform.TransformPoint(corner));
                    if (!any) { bounds = new Bounds(p, Vector3.zero); any = true; }
                    else bounds.Encapsulate(p);
                }
            }
            return any;
        }

        // Scale and shift the child so the source spans z = 0..1, and report how wide it
        // ended up so wall clearance can account for it.
        private static void Normalise(Transform child, Bounds local, ResizeArrowStyle style)
        {
            float depth = local.size.z;
            if (depth < 1e-5f) return;   // flat along +Z — not an arrow; leave it alone

            float k = 1f / depth;
            child.localScale = child.localScale * k;

            // Tail to the origin: after scaling, the source's own min.z must land on 0.
            child.localPosition -= child.localScale.z * local.min.z * Vector3.forward
                                 + child.localScale.x * local.center.x * Vector3.right
                                 + child.localScale.y * local.center.y * Vector3.up;

            float radius = 0.5f * Mathf.Max(local.size.x, local.size.y) * k;
            style.ReportMeasuredRadius(radius);
        }

        // --- Procedural arrow: cylinder shaft + cone head, along +Z, total length 1 ---

        private static GameObject BuildProceduralArrow(ResizeArrowStyle style, out Mesh cone)
        {
            var root = new GameObject("[ResizeArrow]");

            float shaftLength = Mathf.Clamp(style.ShaftLength, 0.05f, 0.95f);
            float shaftDiameter = Mathf.Max(0.001f, style.ShaftDiameter);
            float headRadius = Mathf.Max(0.001f, style.HeadRadius);
            int segments = Mathf.Clamp(style.HeadSegments, 3, 48);

            // Shaft. Unity's cylinder primitive runs along Y and is 2 units tall, so
            // rotating +90 about X maps its Y onto +Z.
            var shaft = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            shaft.name = "Shaft";

            // The primitive's capsule collider is not wanted — the arrow carries one
            // trigger box on its root. Disable before destroying so it leaves the
            // physics scene this frame rather than at the end of it.
            var stray = shaft.GetComponent<Collider>();
            if (stray != null) { stray.enabled = false; Destroy(stray); }

            shaft.transform.SetParent(root.transform, false);
            shaft.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
            shaft.transform.localPosition = new Vector3(0f, 0f, shaftLength * 0.5f);
            shaft.transform.localScale = new Vector3(shaftDiameter, shaftLength * 0.5f, shaftDiameter);

            // Head.
            cone = BuildCone(segments, headRadius, 1f - shaftLength);

            var head = new GameObject("Head");
            head.transform.SetParent(root.transform, false);
            head.transform.localPosition = new Vector3(0f, 0f, shaftLength);
            head.AddComponent<MeshFilter>().sharedMesh = cone;
            head.AddComponent<MeshRenderer>();

            return root;
        }

        // Cone with its base at z=0 and apex at z=height, wound so the outside faces out.
        private static Mesh BuildCone(int segments, float radius, float height)
        {
            var verts = new Vector3[segments * 6];
            var tris = new int[segments * 6];
            var apex = new Vector3(0f, 0f, height);

            for (int i = 0; i < segments; i++)
            {
                float a0 = (i / (float)segments) * Mathf.PI * 2f;
                float a1 = ((i + 1) / (float)segments) * Mathf.PI * 2f;
                var p0 = new Vector3(Mathf.Cos(a0) * radius, Mathf.Sin(a0) * radius, 0f);
                var p1 = new Vector3(Mathf.Cos(a1) * radius, Mathf.Sin(a1) * radius, 0f);

                int v = i * 6;
                // Side, outward-facing.
                verts[v + 0] = apex; verts[v + 1] = p0; verts[v + 2] = p1;
                // Base cap, facing -Z.
                verts[v + 3] = Vector3.zero; verts[v + 4] = p1; verts[v + 5] = p0;

                for (int k = 0; k < 6; k++) tris[v + k] = v + k;
            }

            var mesh = new Mesh { name = "[ResizeArrowCone]" };
            mesh.vertices = verts;
            mesh.triangles = tris;
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }
    }
}
