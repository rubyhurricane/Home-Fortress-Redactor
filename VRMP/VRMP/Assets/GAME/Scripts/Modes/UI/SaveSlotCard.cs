// SaveSlotCard.cs
// One save card on the load page: one of a room's two saves — the manual one or the
// autosave, whichever the page is listing. It shows the save's picture, the room's name,
// when the save was written, and an АВТОСЕЙВ mark on autosaves.
//
// THREE STATES:
//   - the room has a save of the listed kind: the card above; tapping opens it;
//   - the room exists but has no save of this kind (built, never SAVEd): the card stays
//     in its place, dimmed, with the room's name and «Ручного збереження немає» /
//     «Автосейву немає», and does nothing when tapped — so a room sits on the same card
//     in both lists, and the player is never shown a "+" over a room they made;
//   - the slot is free: a "+" that starts a new room.
//
// DELETE ASKS TWICE. The first tap on the small cross only shows "Точно?" over the card;
// a second tap within a few seconds deletes. A trigger pull aimed a little off the
// card should not cost the player a room. The open room's own card has no cross at all —
// deleting it would leave the session saving into a slot that no longer exists.
//
// The open room's card is framed like a selected button (ISelectedState +
// SelectedOutline), so the player can see which card is the room they came from.

using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using VRMP.Build.Save;
using VRMP.Core;

namespace VRMP.Modes
{
    public class SaveSlotCard : MonoBehaviour, ISelectedState
    {
        [SerializeField] private Button _button;

        [Header("Saved")]
        [SerializeField] private GameObject _saved;
        [SerializeField] private RawImage _picture;
        [Tooltip("Shown instead of the picture when the slot has none (an old save).")]
        [SerializeField] private GameObject _noPicture;
        [SerializeField] private TMP_Text _name;
        [SerializeField] private TMP_Text _date;
        [Tooltip("The small АВТОСЕЙВ text in the card's bottom-right corner, shown only when " +
                 "the autosave wrote the slot last.")]
        [SerializeField] private GameObject _autoMark;

        [Header("Empty")]
        [SerializeField] private GameObject _empty;

        [Header("Delete")]
        [SerializeField] private Button _delete;
        [Tooltip("Shown between the first and the second tap on the cross.")]
        [SerializeField] private GameObject _confirm;
        [SerializeField] private float _confirmSeconds = 3f;

        // How visible a room's card is when it has no save of the listed kind. A constant,
        // not a field: a field added after the prefab was saved can load as 0 and hide it.
        private const float MissingAlpha = 0.4f;

        public int Slot { get; private set; } = -1;
        public SaveKind Kind { get; private set; }
        /// <summary>The room has a save of the listed kind — a tap opens it.</summary>
        public bool HasSave { get; private set; }
        /// <summary>There is a room in this slot at all, whatever saves it has.</summary>
        public bool HasRoom { get; private set; }
        public bool IsSelected { get; private set; }

        public event Action<SaveSlotCard> Clicked;
        public event Action<SaveSlotCard> DeleteClicked;

        private Texture2D _texture;
        private int _textureSlot = -1;
        private SaveKind _textureKind;
        private float _confirmUntil;
        private CanvasGroup _savedGroup;

        private void Awake()
        {
            _button.onClick.AddListener(() => Clicked?.Invoke(this));
            if (_delete != null) _delete.onClick.AddListener(OnDelete);
            if (_confirm != null) _confirm.SetActive(false);

            // Dims the saved half for a room with no save of the listed kind. Added here
            // rather than by the prefab builder, so the existing prefab needs no patching.
            _savedGroup = _saved.GetComponent<CanvasGroup>();
            if (_savedGroup == null) _savedGroup = _saved.AddComponent<CanvasGroup>();
            _savedGroup.interactable = false;
            _savedGroup.blocksRaycasts = false;
        }

        private void OnDestroy() => FreeTexture();

        private void Update()
        {
            if (_confirmUntil > 0f && Time.unscaledTime > _confirmUntil) ResetDelete();
        }

        public void Bind(int slot, SlotEntry entry, SaveKind kind, bool current, SaveSlotStore store,
                         bool reloadPicture)
        {
            bool changed = slot != Slot || kind != Kind;
            Slot = slot;
            Kind = kind;

            var meta = entry.Get(kind);
            HasSave = meta != null;
            HasRoom = !entry.Empty;
            IsSelected = current && HasRoom;

            _saved.SetActive(HasRoom);
            _empty.SetActive(!HasRoom);
            _button.interactable = HasSave || !HasRoom;
            _savedGroup.alpha = HasSave || !HasRoom ? 1f : MissingAlpha;
            if (changed) ResetDelete();
            if (_delete != null) _delete.gameObject.SetActive(HasSave && !current);

            if (!HasRoom)
            {
                FreeTexture();
                return;
            }

            if (!HasSave)
            {
                // The room is here, its save of this kind is not: name only, no picture.
                _name.text = entry.Any.name;
                _date.text = kind == SaveKind.Manual ? "Ручного збереження немає" : "Автосейву немає";
                if (_autoMark != null) _autoMark.SetActive(false);
                FreeTexture();
                ShowPicture();
                return;
            }

            _name.text = meta.name;
            _date.text = new DateTime(meta.savedUtc, DateTimeKind.Utc).ToLocalTime().ToString("dd.MM.yyyy  HH:mm");

            if (_autoMark != null) _autoMark.SetActive(kind == SaveKind.Auto);

            if (reloadPicture || _textureSlot != slot || _textureKind != kind) LoadPicture(store, slot, kind);
        }

        private void LoadPicture(SaveSlotStore store, int slot, SaveKind kind)
        {
            FreeTexture();

            byte[] jpg = store?.ReadThumb(slot, kind);
            if (jpg != null)
            {
                var tex = new Texture2D(2, 2, TextureFormat.RGB24, false) { name = $"SlotThumb {slot}" };
                if (tex.LoadImage(jpg, markNonReadable: true)) _texture = tex;
                else Destroy(tex);
            }

            _textureSlot = slot;
            _textureKind = kind;
            ShowPicture();
        }

        private void ShowPicture()
        {
            _picture.texture = _texture;
            _picture.gameObject.SetActive(_texture != null);
            if (_noPicture != null) _noPicture.SetActive(_texture == null);
        }

        private void FreeTexture()
        {
            if (_texture != null) Destroy(_texture);
            _texture = null;
            _textureSlot = -1;
            if (_picture != null) _picture.texture = null;
        }

        private void OnDelete()
        {
            if (_confirmUntil > 0f)
            {
                ResetDelete();
                DeleteClicked?.Invoke(this);
                return;
            }

            _confirmUntil = Time.unscaledTime + _confirmSeconds;
            if (_confirm != null) _confirm.SetActive(true);
        }

        private void ResetDelete()
        {
            _confirmUntil = 0f;
            if (_confirm != null) _confirm.SetActive(false);
        }
    }
}
