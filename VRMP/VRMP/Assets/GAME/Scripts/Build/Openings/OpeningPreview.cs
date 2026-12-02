// OpeningPreview.cs
// Shows the opening being dragged out between the first and second corner, as a thin
// box laid onto the wall face. Green = will cut, red = rejected.
//
// The preview never rebuilds the real mesh — regenerating geometry every frame to show
// a rectangle would be wasteful and would make undo/save bookkeeping ambiguous. It also
// never asks its own question about legality: it renders whatever WallOpenings.Validate
// says, so the preview and the actual cut cannot disagree.

using UnityEngine;

namespace VRMP.Build.Openings
{
    public class OpeningPreview : MonoBehaviour
    {
        [Tooltip("Material for a valid opening. Leave empty for a generated green.")]
        [SerializeField] private Material _validMaterial;
        [Tooltip("Material for a rejected opening. Leave empty for a generated red.")]
        [SerializeField] private Material _invalidMaterial;

        [Tooltip("How far the preview pokes out of each wall face, in metres.")]
        [SerializeField] private float _overshoot = 0.02f;

        private Transform _box;
        private Renderer _renderer;
        private Material _fallbackValid, _fallbackInvalid;

        /// <summary>Draw the rectangle on the wall.</summary>
        public void ShowRect(WallOpenings wall, OpeningRect rect, bool valid)
        {
            if (wall == null) { Hide(); return; }

            EnsureBox();

            Bounds b = wall.PristineBounds;
            rect.GetSpan(wall.LengthMetres, wall.HeightMetres,
                         out float z0, out float z1, out float y0, out float y1);

            // Parent to the wall so the preview inherits its rotation and scale for free.
            _box.SetParent(wall.transform, false);

            Vector3 centre = new Vector3(
                b.center.x,
                Mathf.Lerp(b.min.y, b.max.y, (y0 + y1) * 0.5f),
                Mathf.Lerp(b.min.z, b.max.z, (z0 + z1) * 0.5f));

            // Local scale, with the thickness padded so the preview is visible on both
            // faces rather than z-fighting with them.
            Vector3 s = wall.transform.localScale;
            float padX = _overshoot / Mathf.Max(1e-6f, Mathf.Abs(s.x));

            _box.localPosition = centre;
            _box.localRotation = Quaternion.identity;
            _box.localScale = new Vector3(
                b.size.x + padX * 2f,
                Mathf.Max(1e-4f, b.size.y * (y1 - y0)),
                Mathf.Max(1e-4f, b.size.z * (z1 - z0)));

            ApplyMaterial(valid);

            if (!_box.gameObject.activeSelf) _box.gameObject.SetActive(true);
        }

        /// <summary>Tool is armed but no corner placed yet — nothing to draw.</summary>
        public void ShowCursor() => Hide();

        public void Hide()
        {
            if (_box != null && _box.gameObject.activeSelf)
                _box.gameObject.SetActive(false);
        }

        private void OnDisable() => Hide();

        private void OnDestroy()
        {
            if (_box != null) Destroy(_box.gameObject);
            if (_fallbackValid != null) Destroy(_fallbackValid);
            if (_fallbackInvalid != null) Destroy(_fallbackInvalid);
        }

        private void EnsureBox()
        {
            if (_box != null) return;

            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = "[OpeningPreview]";

            // The preview sits exactly where the player is aiming, so any collider on it
            // would be hit by this tool's own wall raycast and hijack the pick. Disable
            // before destroying so they leave the physics scene this frame.
            foreach (var col in go.GetComponentsInChildren<Collider>(true))
            {
                col.enabled = false;
                Destroy(col);
            }

            _renderer = go.GetComponent<Renderer>();
            go.SetActive(false);
            _box = go.transform;
        }

        private void ApplyMaterial(bool valid)
        {
            if (_renderer == null) return;

            Material m = valid
                ? (_validMaterial != null ? _validMaterial : Fallback(ref _fallbackValid, new Color(0.2f, 1f, 0.45f, 0.5f)))
                : (_invalidMaterial != null ? _invalidMaterial : Fallback(ref _fallbackInvalid, new Color(1f, 0.3f, 0.25f, 0.5f)));

            if (m != null && _renderer.sharedMaterial != m) _renderer.sharedMaterial = m;
        }

        // URP first (the pipeline this project is moving to), then built-in — same order
        // MagnetSnap uses for its marker.
        private Material Fallback(ref Material cache, Color c)
        {
            if (cache != null) return cache;

            Shader s = Shader.Find("Universal Render Pipeline/Unlit")
                    ?? Shader.Find("Unlit/Color")
                    ?? Shader.Find("Standard");
            if (s == null) return null;

            cache = new Material(s) { color = c };
            if (cache.HasProperty("_BaseColor")) cache.SetColor("_BaseColor", c);
            return cache;
        }
    }
}
