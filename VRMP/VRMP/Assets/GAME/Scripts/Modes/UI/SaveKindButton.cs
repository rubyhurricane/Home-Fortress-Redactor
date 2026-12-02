// SaveKindButton.cs
// One half of the «Ручні | Автосейви» pair on the start menu's load page. Tapping it makes
// the page list that kind of save; the half that matches the listed kind wears the orange
// selected frame (ISelectedState + SelectedOutline), so the pair reads as a two-way
// switch — the same look as «Правша | Лівша» (ButtonHandedness).

using UnityEngine;
using UnityEngine.UI;
using VRMP.Build.Save;
using VRMP.Core;

namespace VRMP.Modes
{
    [RequireComponent(typeof(Button))]
    public class SaveKindButton : MonoBehaviour, ISelectedState
    {
        [Tooltip("The kind of save this half lists.")]
        [SerializeField] private SaveKind _kind = SaveKind.Manual;

        [Tooltip("The load page. Found among the parents when left empty.")]
        [SerializeField] private SaveSlotPage _page;

        public bool IsSelected => Page != null && Page.Kind == _kind;

        private SaveSlotPage Page => _page != null ? _page : (_page = GetComponentInParent<SaveSlotPage>(true));

        private void Awake() => GetComponent<Button>().onClick.AddListener(Choose);

        private void Choose()
        {
            if (InputGate.Blocked) return;
            Page?.SetKind(_kind);
        }
    }
}
