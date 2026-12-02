// HealthBar.cs
// A floating health bar over anything that implements IHealthSource.
//
// Put it on the same object as the source (the nexus block, later a mob or a turret) —
// or anywhere under it — and it finds the source itself. Nothing here knows about Nexus.
//
// ⚠ THE BAR IS A SEPARATE ROOT OBJECT, NOT A CHILD OF THE BLOCK. A child would inherit the
// block's scale (a scaled nexus would get a stretched bar), would be picked up by anything
// that walks a block's hierarchy — grouping, bounds, colliders-in-children — and would
// ride along into every system that treats children as part of the block. Following the
// position in LateUpdate costs one vector add and avoids all of that. The bar is
// destroyed together with this component, so deleting the block still cleans it up.
//
// ⚠ A WORLD-SPACE CANVAS, NOT QUADS. Plain UI Images need no material, no shader lookup
// that could be stripped from the build, and a CanvasRenderer is not a Renderer, so the
// bar never leaks into renderer-bounds calculations. Every Graphic has raycastTarget off:
// HandUIClicker mutes the world ray on ANY raycast-target graphic of a world canvas, and
// a bar over the nexus would otherwise swallow the player's building ray.
//
// POLLED, NOT EVENT-DRIVEN. Reading two floats a frame is cheaper than keeping an event
// subscription correct across enable/disable/reset, and it means any IHealthSource works
// without having to raise anything.

using UnityEngine;
using UnityEngine.UI;
using VRMP.Net;

namespace VRMP.Game
{
    [DisallowMultipleComponent]
    public class HealthBar : MonoBehaviour
    {
        [Header("Source")]
        [Tooltip("A component implementing IHealthSource. Leave empty to find one on this " +
                 "object or its parents.")]
        [SerializeField] private MonoBehaviour _source;

        [Header("Placement")]
        [Tooltip("Optional point the bar hangs over. Empty = above the top of this " +
                 "object's renderers.")]
        [SerializeField] private Transform _anchor;

        [Tooltip("Metres above the anchor (or above the top of the renderers).")]
        [SerializeField] private float _heightOffset = 0.15f;

        [Tooltip("Turn only around the vertical axis. Off = face the head fully, which " +
                 "reads better when looking down at a bar on the floor.")]
        [SerializeField] private bool _yawOnly = false;

        [Header("Size (metres)")]
        [SerializeField] private float _width = 0.4f;
        [SerializeField] private float _height = 0.05f;
        [Tooltip("Frame around the fill, in metres.")]
        [SerializeField] private float _border = 0.004f;

        [Header("Look")]
        [SerializeField] private Color _backgroundColor = new(0f, 0f, 0f, 0.6f);
        [Tooltip("The chunk that was just lost, shrinking after the fill.")]
        [SerializeField] private Color _trailColor = new(1f, 0.9f, 0.6f, 0.9f);
        [Tooltip("Fill colour by health fraction: left = empty, right = full.")]
        [SerializeField] private Gradient _fillColor = DefaultGradient();

        [Tooltip("Show \"75 / 100\" on the bar.")]
        [SerializeField] private bool _showNumbers = true;
        [SerializeField] private Color _textColor = Color.white;

        [Header("Animation")]
        [Tooltip("Seconds the lost chunk waits before it starts shrinking.")]
        [SerializeField] private float _trailDelay = 0.4f;
        [Tooltip("How fast the lost chunk shrinks, in bar fractions per second.")]
        [SerializeField] private float _trailSpeed = 0.8f;

        [Header("Visibility")]
        [Tooltip("Hide while the player is editing (GameRuntime.IsPlaying is false).")]
        [SerializeField] private bool _onlyWhilePlaying = true;
        [Tooltip("Hide at full health — useful for many small bars, e.g. on mobs.")]
        [SerializeField] private bool _hideWhenFull = false;
        [Tooltip("Hide once health reaches zero.")]
        [SerializeField] private bool _hideWhenDead = false;

        // Canvas units per metre. The canvas is authored in these units and scaled down,
        // which gives the text enough resolution to stay sharp in the headset.
        private const float UnitsPerMetre = 2000f;

        private IHealthSource _health;
        private Renderer[] _renderers;

        private GameObject _root;
        private RectTransform _fillRect, _trailRect;
        private Image _fill;
        private Text _label;

        private float _shown = -1f;     // fraction the fill currently shows
        private float _trail = 1f;      // fraction the trail currently shows
        private float _trailWaitUntil;
        private float _labelHealth = float.NaN, _labelMax = float.NaN;

        /// <summary>Point the bar at another source at runtime (e.g. a spawned mob).</summary>
        public void SetSource(IHealthSource source)
        {
            _health = source;
            _source = source as MonoBehaviour;
            _shown = -1f;
        }

        private void Awake()
        {
            ResolveSource();
            BuildBar();
        }

        private void OnEnable()
        {
            // Cached here rather than every frame: a bar per mob must not walk the
            // hierarchy each frame. Re-read on enable, which covers a re-placed block.
            _renderers = GetComponentsInChildren<Renderer>();
            _shown = -1f;
        }

        private void OnDisable()
        {
            if (_root != null) _root.SetActive(false);
        }

        private void OnDestroy()
        {
            if (_root != null) Destroy(_root);
        }

        private void LateUpdate()
        {
            if (_health == null || (_health is Object o && o == null))
            {
                ResolveSource();
                if (_health == null) { _root.SetActive(false); return; }
            }

            float max = Mathf.Max(0.0001f, _health.MaxHealth);
            float frac = Mathf.Clamp01(_health.Health / max);

            bool visible = !(_onlyWhilePlaying && !GameRuntime.IsPlaying)
                           && !(_hideWhenFull && frac >= 1f)
                           && !(_hideWhenDead && !_health.IsAlive);

            if (_root.activeSelf != visible) _root.SetActive(visible);
            if (!visible) { _shown = -1f; return; }

            UpdateValue(frac);
            UpdateLabel(_health.Health, _health.MaxHealth);
            UpdatePose();
        }

        // --- Value --------------------------------------------------------------------

        private void UpdateValue(float frac)
        {
            if (_shown < 0f)
            {
                // First visible frame: no trail from a stale value.
                _trail = frac;
            }
            else if (frac < _shown)
            {
                // Hit: keep the trail where the bar was, restart the wait.
                _trail = Mathf.Max(_trail, _shown);
                _trailWaitUntil = Time.time + _trailDelay;
            }
            else if (frac > _shown)
            {
                // Healed or reset: a trail BEHIND a growing bar means nothing, snap it.
                _trail = frac;
            }

            if (_trail > frac && Time.time >= _trailWaitUntil)
                _trail = Mathf.MoveTowards(_trail, frac, _trailSpeed * Time.deltaTime);

            // Anchors are only touched when something changed — a canvas rebuild per
            // frame per bar is what would make many bars expensive.
            if (!Mathf.Approximately(frac, _shown))
            {
                _shown = frac;
                _fillRect.anchorMax = new Vector2(frac, 1f);
                _fill.color = _fillColor.Evaluate(frac);
            }

            if (!Mathf.Approximately(_trailRect.anchorMax.x, _trail))
                _trailRect.anchorMax = new Vector2(_trail, 1f);
        }

        private void UpdateLabel(float health, float max)
        {
            if (_label == null) return;
            if (health == _labelHealth && max == _labelMax) return;

            _labelHealth = health;
            _labelMax = max;
            _label.text = $"{Mathf.CeilToInt(health)} / {Mathf.CeilToInt(max)}";
        }

        // --- Pose ---------------------------------------------------------------------

        private void UpdatePose()
        {
            _root.transform.position = AnchorPoint() + Vector3.up * _heightOffset;

            var head = HeadPosition();
            if (head == null) return;

            // A canvas is seen from the side its forward points AWAY from, so forward is
            // the direction from the head to the bar.
            Vector3 dir = _root.transform.position - head.Value;
            if (_yawOnly) dir.y = 0f;
            if (dir.sqrMagnitude < 1e-6f) return;

            _root.transform.rotation = Quaternion.LookRotation(dir, Vector3.up);
        }

        private Vector3 AnchorPoint()
        {
            if (_anchor != null) return _anchor.position;

            bool any = false;
            Bounds b = default;
            if (_renderers != null)
            {
                foreach (var r in _renderers)
                {
                    if (r == null || !r.enabled || !r.gameObject.activeInHierarchy) continue;
                    if (!any) { b = r.bounds; any = true; }
                    else b.Encapsulate(r.bounds);
                }
            }

            if (!any) return transform.position;
            return new Vector3(b.center.x, b.max.y, b.center.z);
        }

        private static Vector3? HeadPosition()
        {
            var rig = XRRigReference.Instance;
            if (rig != null && rig.Head != null) return rig.Head.position;

            var cam = Camera.main;
            return cam != null ? cam.transform.position : null;
        }

        // --- Setup --------------------------------------------------------------------

        private void ResolveSource()
        {
            _health = _source as IHealthSource;
            if (_health != null) return;

            if (_source != null)
                Debug.LogWarning($"[VRMP] HealthBar on '{name}': '{_source.GetType().Name}' " +
                                 "does not implement IHealthSource; searching instead.", this);

            _health = GetComponent<IHealthSource>() ?? GetComponentInParent<IHealthSource>();
            _source = _health as MonoBehaviour;
        }

        private void BuildBar()
        {
            _root = new GameObject($"HealthBar ({name})");
            _root.SetActive(false);

            var canvas = _root.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;

            var rootRect = (RectTransform)_root.transform;
            rootRect.sizeDelta = new Vector2(_width, _height) * UnitsPerMetre;
            rootRect.localScale = Vector3.one / UnitsPerMetre;

            float inset = _border * UnitsPerMetre;

            Image bg = NewImage("Background", rootRect, _backgroundColor);
            Stretch(bg.rectTransform, 0f);

            var inner = new GameObject("Inner", typeof(RectTransform)).GetComponent<RectTransform>();
            inner.SetParent(rootRect, false);
            Stretch(inner, inset);

            Image trail = NewImage("Trail", inner, _trailColor);
            _trailRect = trail.rectTransform;
            Stretch(_trailRect, 0f);

            _fill = NewImage("Fill", inner, _fillColor.Evaluate(1f));
            _fillRect = _fill.rectTransform;
            Stretch(_fillRect, 0f);

            if (_showNumbers)
            {
                var go = new GameObject("Label", typeof(RectTransform));
                go.transform.SetParent(rootRect, false);
                _label = go.AddComponent<Text>();
                _label.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
                _label.alignment = TextAnchor.MiddleCenter;
                _label.color = _textColor;
                _label.fontSize = Mathf.Max(1, Mathf.RoundToInt(_height * UnitsPerMetre * 0.7f));
                _label.horizontalOverflow = HorizontalWrapMode.Overflow;
                _label.verticalOverflow = VerticalWrapMode.Overflow;
                _label.raycastTarget = false;
                Stretch(_label.rectTransform, 0f);
            }
        }

        private static Image NewImage(string name, Transform parent, Color color)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var img = go.AddComponent<Image>();
            img.color = color;
            img.raycastTarget = false; // see header: must never mute the hand ray
            return img;
        }

        private static void Stretch(RectTransform rt, float inset)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.offsetMin = new Vector2(inset, inset);
            rt.offsetMax = new Vector2(-inset, -inset);
        }

        private static Gradient DefaultGradient()
        {
            var g = new Gradient();
            g.SetKeys(
                new[]
                {
                    new GradientColorKey(new Color(0.90f, 0.20f, 0.20f), 0f),
                    new GradientColorKey(new Color(0.95f, 0.80f, 0.20f), 0.5f),
                    new GradientColorKey(new Color(0.30f, 0.85f, 0.35f), 1f),
                },
                new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(1f, 1f) });
            return g;
        }
    }
}
