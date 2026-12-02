// MarkerLook.cs
// The look of a pickable bead, as the PIN mode defined it: COLOUR says only the bead's
// state (two states), and the bead under the ray is shown by a RIM painted on its own edge
// plus a slight growth — never by a third colour. So a hovered bead still reads as what it
// is, and the player still sees which one the trigger will hit.
//
// The same scheme as PinController.EnsureMarkerMaterials, as a reusable piece. The ceiling
// mode uses it for its wall-top beads; PinController still carries its own copy and can be
// moved onto this one.
//
// Four runtime materials (state x hover) rather than one plus a MaterialPropertyBlock, so
// the beads stay SRP-batched. Colours are read from the inspector materials (_BaseColor), so
// the scene keeps the say over them. The shader lives in Resources (VRMP/PinMarker) so a
// build keeps it although nothing in a scene references it; without it the beads fall back
// to the inspector materials with no rim.

using UnityEngine;

namespace VRMP.Build.Pin
{
    public sealed class MarkerLook
    {
        private const string ShaderResource = "PinMarker";
        private const string ShaderName = "VRMP/PinMarker";

        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        private static readonly int RimColorId = Shader.PropertyToID("_RimColor");
        private static readonly int RimWidthId = Shader.PropertyToID("_RimWidth");

        private readonly Material _plain0, _plain1, _rimSource;
        private readonly float _grow;
        private readonly string _owner;

        private Material _off, _on, _offRim, _onRim;
        private bool _failed;

        /// <param name="state0">Bead colour in the first state (e.g. free, not chosen).</param>
        /// <param name="state1">Bead colour in the second state (pinned, chosen).</param>
        /// <param name="rim">Only its colour is used: the rim of the hovered bead.</param>
        /// <param name="grow">How much bigger the hovered bead is drawn (&gt; 1). The rim is
        /// exactly that growth, so the coloured centre keeps the normal size.</param>
        public MarkerLook(Material state0, Material state1, Material rim, float grow, string owner)
        {
            _plain0 = state0;
            _plain1 = state1;
            _rimSource = rim;
            _grow = Mathf.Max(1f, grow);
            _owner = owner;
        }

        public float Grow => _grow;

        /// <summary>True when the rim is drawn; false when the shader is missing.</summary>
        public bool HasRim => Ensure();

        /// <summary>The material for a bead in <paramref name="state"/>, hovered or not.</summary>
        public Material For(bool state, bool hovered)
        {
            if (!Ensure())
            {
                // Fallback: no rim, so hover cannot be shown without stealing the colour.
                var plain = state ? _plain1 : _plain0;
                return plain != null ? plain : _plain0;
            }

            return state ? (hovered ? _onRim : _on) : (hovered ? _offRim : _off);
        }

        public void Dispose()
        {
            Kill(ref _off);
            Kill(ref _on);
            Kill(ref _offRim);
            Kill(ref _onRim);
        }

        private bool Ensure()
        {
            if (_failed) return false;
            if (_off != null) return true;

            var sh = Resources.Load<Shader>(ShaderResource);
            if (sh == null) sh = Shader.Find(ShaderName);
            if (sh == null)
            {
                // Loud, once: the beads still draw, just without the hover rim.
                _failed = true;
                Debug.LogError($"[{_owner}] Shader '{ShaderName}' not found (expected at a " +
                               $"Resources/{ShaderResource}.shader). Beads fall back to plain " +
                               "materials with no hover rim.");
                return false;
            }

            Color c0 = ColorOf(_plain0, new Color(0.937f, 0.812f, 0.906f));
            Color c1 = ColorOf(_plain1, new Color(0.847f, 0.259f, 0.075f));
            Color rim = ColorOf(_rimSource, new Color(0.553f, 0.373f, 0.725f));
            float width = 1f - 1f / _grow;

            _off = Make(sh, "Off", c0, rim, 0f);
            _on = Make(sh, "On", c1, rim, 0f);
            _offRim = Make(sh, "Off Rim", c0, rim, width);
            _onRim = Make(sh, "On Rim", c1, rim, width);
            return true;
        }

        private Material Make(Shader sh, string name, Color baseCol, Color rimCol, float width)
        {
            var m = new Material(sh) { name = $"{_owner} Marker {name} (runtime)", hideFlags = HideFlags.DontSave };
            m.SetColor(BaseColorId, baseCol);
            m.SetColor(RimColorId, rimCol);
            m.SetFloat(RimWidthId, width);
            return m;
        }

        private static Color ColorOf(Material m, Color fallback)
        {
            if (m == null) return fallback;
            if (m.HasProperty(BaseColorId)) return m.GetColor(BaseColorId);
            return m.HasProperty("_Color") ? m.color : fallback;
        }

        private static void Kill(ref Material m)
        {
            if (m == null) return;
            if (Application.isPlaying) Object.Destroy(m); else Object.DestroyImmediate(m);
            m = null;
        }
    }
}
