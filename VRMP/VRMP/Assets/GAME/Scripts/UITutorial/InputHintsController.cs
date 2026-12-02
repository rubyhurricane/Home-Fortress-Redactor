using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using VRMP.Core;
using VRMP.DebugTools;
using VRMP.Modes;

namespace VRMP.UI
{
    /// <summary>
    /// Контролер, що показує актуальні підказки по кнопках для поточного контексту
    /// (ControlContextResolver) однієї руки, або жесту двома руками.
    ///
    /// Сидить на KONTROLLDER_UI.prefab. Кожен HintSet — один слот BUTTON … з картинкою
    /// кнопки й TMP-підписом усередині. Текст береться з ControlHints; порожній текст
    /// ховає слот цілком. Що робить кожна кнопка — README_Controls.md.
    /// </summary>
    public class InputHintsController : MonoBehaviour
    {
        [Tooltip("Застаріле: лише для SetMode(). Контекст тепер визначає ControlContextResolver.")]
        [SerializeField]
        private InteractionMode currentModeId = InteractionMode.Main;

        [Header("Which hand this listener represents")]
        [SerializeField] private HandSide _hand = HandSide.Right;
        [SerializeField] private Sprite _spiteRight;
        [SerializeField] private Sprite _spiteLeft;
        [SerializeField] private Image _imageHand;

        [Tooltip("Панель жесту двома руками (doble): показує рядки HintHand.Both. " +
                 "Вмикається й сама, якщо цей контролер вкладений в інший InputHintsController.")]
        [SerializeField] private bool _twoHanded;

        [Header("Config")]
        [SerializeField] private List<HintSet> hintSetsPerMode; // слоти кнопок, налаштування в інспекторі

        private ControlContextResolver _resolver;
        private ControlState _shown;
        private bool _hasShown;
        private bool _slotsDiscovered;

        // Slots of KONTROLLDER_UI that may be missing from hintSetsPerMode, found by name.
        private static readonly (string name, HintControl control)[] KnownSlots =
        {
            ("BUTTON TRIGGER", HintControl.Trigger),
            ("BUTTON GRIP", HintControl.Grip),
            ("BUTTON A", HintControl.Primary),
            ("BUTTON B", HintControl.Secondary),
            ("BUTTON UPDOWN", HintControl.StickY),
            ("BUTTON LEFT RIGHT", HintControl.StickX),
            ("BUTTON LEFT RIGHT (1)", HintControl.StickClick),
        };

        private HintHand HintHand
        {
            get
            {
                if (_twoHanded) return HintHand.Both;
                // Mini controllers inside the doble panel are nested under its controller.
                var p = transform.parent;
                if (p != null && p.GetComponentInParent<InputHintsController>(true) != null) return HintHand.Both;
                // _hand is the controller in the picture. A left-handed player holds the
                // working role in the left one, so the picture shows that role's hints.
                return VRMP.Core.Handedness.Logical(_hand) == HandSide.Left ? HintHand.Left : HintHand.Right;
            }
        }

        private void OnValidate()
        {
            // Only the hand sprite. Slots are not toggled in edit mode: that would write
            // active states into the prefab.
            if (_imageHand != null)
                _imageHand.sprite = _hand == HandSide.Right ? _spiteRight : _spiteLeft;
        }

        private void OnEnable()
        {
            HintLanguage.Changed += OnLanguageChanged;
            VRMP.Core.Handedness.Changed += OnHandednessChanged;
            _hasShown = false;
            TrySubscribe();
        }

        private void OnDisable()
        {
            HintLanguage.Changed -= OnLanguageChanged;
            VRMP.Core.Handedness.Changed -= OnHandednessChanged;
            if (_resolver != null) _resolver.Changed -= OnContextChanged;
            _resolver = null;
        }

        private void Update()
        {
            // The resolver bootstraps after scene load, possibly after we enabled.
            if (_resolver == null) TrySubscribe();
        }

        private void TrySubscribe()
        {
            _resolver = GameContext.Get<ControlContextResolver>();
            if (_resolver == null) return;
            _resolver.Changed += OnContextChanged;
            Apply(_resolver.Current);
        }

        private void OnContextChanged(ControlState state) => Apply(state);

        private void OnLanguageChanged(HintLang _)
        {
            if (_hasShown) Apply(_shown);
        }

        private void OnHandednessChanged()
        {
            if (_hasShown) Apply(_shown);
        }

        /// <summary>Show the hints of the given state.</summary>
        public void Apply(ControlState state)
        {
            _shown = state;
            _hasShown = true;
            hintSetsPerMode ??= new List<HintSet>();
            if (!_slotsDiscovered) DiscoverSlots();

            var hand = HintHand;
            foreach (var hintSet in hintSetsPerMode)
            {
                if (hintSet == null) continue;
                var control = hintSet.ResolveControl();
                string text = control == HintControl.None ? "" : ControlHints.Get(state, hand, control);
                if (string.IsNullOrEmpty(text)) hintSet.Clear();
                else hintSet.Show(text);
            }
        }

        /// <summary>Show the hints of a context with no extra conditions.</summary>
        public void Apply(ControlContext ctx) => Apply(new ControlState(ctx, default, default));

        // Adds runtime HintSets for slots the inspector list does not cover (e.g. the
        // stick-click slot, which is not in the prefab's list). Runtime only; the
        // serialized list is not touched because this runs in play mode.
        private void DiscoverSlots()
        {
            _slotsDiscovered = true;
            var covered = new HashSet<HintControl>();
            foreach (var hs in hintSetsPerMode)
                if (hs != null && hs.image != null) covered.Add(hs.ResolveControl());

            foreach (var (slotName, control) in KnownSlots)
            {
                if (covered.Contains(control)) continue;
                var slot = FindChild(transform, slotName);
                if (slot == null) continue;
                var image = slot.GetComponent<Image>();
                if (image == null) continue;
                hintSetsPerMode.Add(new HintSet { name = slotName, control = control, image = image });
                covered.Add(control);
            }
        }

        private static Transform FindChild(Transform root, string name)
        {
            for (int i = 0; i < root.childCount; i++)
            {
                var c = root.GetChild(i);
                if (c.name == name) return c;
            }
            for (int i = 0; i < root.childCount; i++)
            {
                // Do not descend into a nested hint controller (doble's mini controllers).
                var c = root.GetChild(i);
                if (c.GetComponent<InputHintsController>() != null) continue;
                var found = FindChild(c, name);
                if (found != null) return found;
            }
            return null;
        }

        /// <summary>Застаріле: по режиму, без підстанів Main. Лишено для сумісності.</summary>
        public void SetMode(InteractionMode modeId)
        {
            currentModeId = modeId;
            Apply(modeId switch
            {
                InteractionMode.Pause => ControlContext.Pause,
                InteractionMode.RoomPositioning => ControlContext.RoomPositioning,
                InteractionMode.OrthoSetup => ControlContext.OrthoSetup,
                InteractionMode.Floor => ControlContext.FloorBrush,
                InteractionMode.Ceiling => ControlContext.Ceiling,
                InteractionMode.Navigation => ControlContext.NavGround,
                InteractionMode.DollhouseView => ControlContext.Dollhouse,
                _ => ControlContext.MainIdle,
            });
        }
    }

    [System.Serializable]
    public class HintSet
    {
        public string name;

        [Tooltip("Яку кнопку підписує слот. None — визначити з name (GRIP / Trigger / A / B / up-down / left-right / click).")]
        public HintControl control;

        [Tooltip("Застаріле: режими тепер не налаштовуються тут, див. ControlHints.")]
        public InteractionMode[] mods;

        [Tooltip("Застаріле: тексти тепер у ControlHints.")]
        public HintData hint;

        [Tooltip("Image самого слота BUTTON …; його GameObject вмикається / вимикається цілком.")]
        public Image image;

        [Tooltip("Підпис. Порожньо — береться перший TMP усередині слота.")]
        public TextMeshProUGUI textMesh;

        public HintControl ResolveControl()
        {
            if (control != HintControl.None) return control;
            if (string.IsNullOrEmpty(name)) return HintControl.None;

            string n = name.ToLowerInvariant();
            if (n.Contains("grip")) return HintControl.Grip;
            if (n.Contains("trigger")) return HintControl.Trigger;
            if (n.Contains("click")) return HintControl.StickClick;
            if (n.Contains("up-down") || n.Contains("updown")) return HintControl.StickY;
            if (n.Contains("left-right") || n.Contains("leftright")) return HintControl.StickX;
            if (n.StartsWith("a ") || n == "a" || n.StartsWith("x ")) return HintControl.Primary;
            if (n.StartsWith("b ") || n == "b" || n.StartsWith("y ")) return HintControl.Secondary;
            return HintControl.None;
        }

        private TextMeshProUGUI Label
        {
            get
            {
                if (textMesh == null && image != null)
                    textMesh = image.GetComponentInChildren<TextMeshProUGUI>(true);
                return textMesh;
            }
        }

        public void Clear()
        {
            if (image != null) image.gameObject.SetActive(false);
            else if (Label != null) Label.gameObject.SetActive(false);
        }

        public void Show(string text)
        {
            if (image != null) image.gameObject.SetActive(true);

            var label = Label;
            if (label != null)
            {
                label.gameObject.SetActive(true);
                label.text = text;
            }
        }
    }

    [System.Serializable]
    public class HintData
    {
        public string GetHintText()
        {
            return actionDescription;
        }

        public string actionDescription;
    }
}
