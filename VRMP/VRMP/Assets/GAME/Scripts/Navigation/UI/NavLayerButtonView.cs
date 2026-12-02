// NavLayerButtonView.cs
// Shows on the ground / air button which grid navigation mode is editing right now: its
// icon swaps between two sprites (the lit half hatched in orange) and its label names
// the current layer.
//
// Display only — the click stays in ButtonNavLayer, on the same button.
//
// Polls CurrentLayer every frame and touches the UI only on a change, like
// NavigationStatusView and the ISelectedState buttons: no event to subscribe to, and the
// button cannot drift out of step whatever switched the layer.
//
// Sprites: Tools > HomeFortress > Bake Navigation Layer Sprites
// (palet_UI_NAV_LAYER.png: nav_icon_layer_ground, nav_icon_layer_air).

using TMPro;
using UnityEngine;
using UnityEngine.UI;
using VRMP.Core;

namespace VRMP.Navigation
{
    [RequireComponent(typeof(ButtonNavLayer))]
    public class NavLayerButtonView : MonoBehaviour
    {
        [Tooltip("The button's icon Image (the child that showed nav_icon_layer).")]
        [SerializeField] private Image _icon;

        [Tooltip("The button's label.")]
        [SerializeField] private TMP_Text _label;

        [SerializeField] private Sprite _groundSprite;
        [SerializeField] private Sprite _airSprite;

        [SerializeField] private string _groundText = "Земля";
        [SerializeField] private string _airText = "Повітря";

        private NavLayer? _shown;

        private void Reset()
        {
            _label = GetComponentInChildren<TMP_Text>(true);

            // The icon is a child Image, not the button's own background.
            foreach (var image in GetComponentsInChildren<Image>(true))
                if (image.gameObject != gameObject) { _icon = image; break; }
        }

        private void OnEnable()
        {
            _shown = null;
            Refresh();
        }

        private void Update() => Refresh();

        private void Refresh()
        {
            var ctrl = GameContext.Get<NavigationController>();
            if (ctrl == null) return;

            NavLayer layer = ctrl.CurrentLayer;
            if (_shown == layer) return;
            _shown = layer;

            bool air = layer == NavLayer.Air;

            // An empty slot leaves the image alone rather than blanking it.
            Sprite sprite = air ? _airSprite : _groundSprite;
            if (_icon != null && sprite != null) _icon.sprite = sprite;

            if (_label != null) _label.text = air ? _airText : _groundText;
        }
    }
}
