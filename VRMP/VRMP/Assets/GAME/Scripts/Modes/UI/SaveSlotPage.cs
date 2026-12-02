// SaveSlotPage.cs
// The start menu's load page: 120 save slots shown 12 at a time (6 x 2), with arrows
// to turn the page. Each card is a SaveSlotCard, made from one template at startup, so
// restyling the template restyles them all.
//
// ONE KIND AT A TIME. Every room has a manual save and an autosave; the page lists one
// kind (Kind), switched by the «Ручні | Автосейви» pair, so the player never has to tell
// two cards of the same room apart. A room keeps its slot's place in both lists — where
// it lacks the listed kind its card is dimmed rather than gone (SaveSlotCard).
//
// Cards hold their picture as a texture decoded from the save's thumb.jpg. Turning the
// page or switching the kind rebinds the same twelve cards and decodes only what is now
// shown; each card frees its old texture when it is rebound.

using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using VRMP.Build.Save;

namespace VRMP.Modes
{
    public class SaveSlotPage : MonoBehaviour
    {
        public const int PerPage = 12;
        public static int PageCount => SaveSlotStore.Capacity / PerPage;

        [Tooltip("One card, laid out as all twelve will be. Hidden; the cards are copies.")]
        [SerializeField] private SaveSlotCard _template;
        [Tooltip("Where the copies go — a GridLayoutGroup of 6 columns.")]
        [SerializeField] private Transform _grid;
        [SerializeField] private Button _previous;
        [SerializeField] private Button _next;
        [SerializeField] private TMP_Text _pageLabel;

        /// <summary>A save was tapped: open it.</summary>
        public event Action<int, SaveKind> SlotPicked;
        /// <summary>An empty card was tapped: start a new room in it.</summary>
        public event Action<int> EmptyPicked;
        /// <summary>A card's delete was confirmed: delete that one save.</summary>
        public event Action<int, SaveKind> DeleteRequested;
        /// <summary>The listed kind changed.</summary>
        public event Action KindChanged;

        /// <summary>Which of the rooms' two saves the cards show. Manual until switched.</summary>
        public SaveKind Kind { get; private set; } = SaveKind.Manual;

        private SaveSlotCard[] _cards;
        private SaveSlotStore _store;
        private SlotEntry[] _entries = new SlotEntry[SaveSlotStore.Capacity];
        private int _current = -1;
        private int _page;

        private void Awake()
        {
            BuildCards();
            _previous.onClick.AddListener(() => Turn(-1));
            _next.onClick.AddListener(() => Turn(+1));
        }

        private void BuildCards()
        {
            if (_cards != null) return;

            _template.gameObject.SetActive(false);
            _cards = new SaveSlotCard[PerPage];
            for (int i = 0; i < PerPage; i++)
            {
                var card = Instantiate(_template, _grid);
                card.name = $"Card {i + 1:00}";
                card.gameObject.SetActive(true);
                card.Clicked += OnCardClicked;
                card.DeleteClicked += c => DeleteRequested?.Invoke(c.Slot, c.Kind);
                _cards[i] = card;
            }
        }

        /// <summary>Show the slots on the given page, pictures re-read from disk.</summary>
        public void Show(SaveSlotStore store, SlotEntry[] entries, int currentSlot, int page)
        {
            BuildCards();
            _store = store;
            _page = Mathf.Clamp(page, 0, PageCount - 1);
            Bind(entries, currentSlot, reloadPictures: true);
        }

        /// <summary>The same page after a save or a delete; unchanged pictures are kept.</summary>
        public void Refresh(SlotEntry[] entries, int currentSlot) =>
            Bind(entries, currentSlot, reloadPictures: false);

        /// <summary>List the other kind of save, on the same page.</summary>
        public void SetKind(SaveKind kind)
        {
            if (kind == Kind) return;
            Kind = kind;
            Bind(_entries, _current, reloadPictures: true);
            KindChanged?.Invoke();
        }

        private void Turn(int step)
        {
            int page = Mathf.Clamp(_page + step, 0, PageCount - 1);
            if (page == _page) return;
            _page = page;
            Bind(_entries, _current, reloadPictures: true);
        }

        private void Bind(SlotEntry[] entries, int currentSlot, bool reloadPictures)
        {
            if (_cards == null) return;

            _entries = entries ?? new SlotEntry[SaveSlotStore.Capacity];
            _current = currentSlot;

            for (int i = 0; i < PerPage; i++)
            {
                int slot = _page * PerPage + i;
                _cards[i].Bind(slot, slot < _entries.Length ? _entries[slot] : default, Kind,
                               slot == currentSlot, _store, reloadPictures);
            }

            if (_pageLabel != null) _pageLabel.text = $"{_page + 1} / {PageCount}";
            _previous.interactable = _page > 0;
            _next.interactable = _page < PageCount - 1;
        }

        private void OnCardClicked(SaveSlotCard card)
        {
            if (card.HasSave) SlotPicked?.Invoke(card.Slot, card.Kind);
            else if (!card.HasRoom) EmptyPicked?.Invoke(card.Slot);
            // A room without a save of this kind: nothing to open.
        }
    }
}
