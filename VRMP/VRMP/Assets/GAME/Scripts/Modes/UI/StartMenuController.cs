// StartMenuController.cs
// The start menu: the first thing on screen when the game starts, and what the МЕНЮ
// button on the hand menu opens. It lives on the left-hand menu, in the place of the main
// panel and the mode buttons, which the hand menu hides in this mode.
//
//   Почати гру   — grey until a room is open; then lit, but only a stub for now
//   Завантажити  — the save cards (SaveSlotPage), manual saves or autosaves by the
//                  «Ручні | Автосейви» switch (SaveKindButton)
//   Нова кімната — name it (VirtualKeyboard), it gets its card, edit it. Was labelled
//                  «Редагувати», which read as "edit the open room" and confused players
//   Продовжити   — back to the open room; with none open, the newest manual save (the
//                  newest autosave while no room has a manual save)
//   Вихід        — save and quit
//
// IT IS THE PAUSE MODE. InteractionMode.Pause already switches every world system off
// (selection, grabbing, hiding, mobs), which is exactly what a menu needs, and a new mode
// for it would break the "modes are not for everything" rule. The scene starts in Pause,
// so the game opens on this menu; leaving it is entering Main.
//
// ON THE HAND, NOT IN FRONT OF THE FACE. It used to be placed in front of the head when it
// opened; that landed badly often enough (an untracked head at startup, a glance aside at
// the wrong moment), and a player used to the menu on the left hand looked for it there.
// So it is a canvas beside MEIN in [ Hend menu ] Left and rides the hand the same way:
// same pivot, same FaceCamera, clicked with the right hand's ray.

using System;
using TMPro;
using UnityEngine;
using UnityEngine.Serialization;
using UnityEngine.UI;
using VRMP.Build.Save;
using VRMP.Core;

namespace VRMP.Modes
{
    public class StartMenuController : MonoBehaviour
    {
        private enum Page { Main, Slots, Name }

        [Header("Panel")]
        [Tooltip("The visible menu. This object stays active so it can keep listening.")]
        [SerializeField] private GameObject _panel;
        [SerializeField] private GameObject _mainPage;
        [SerializeField] private GameObject _slotsPage;
        [SerializeField] private GameObject _namePage;

        [Header("Main page")]
        [SerializeField] private Button _play;
        [SerializeField] private Button _load;
        [FormerlySerializedAs("_edit")]
        [SerializeField] private Button _newRoom;
        [SerializeField] private Button _continue;
        [SerializeField] private Button _quit;

        [Header("Pages")]
        [SerializeField] private SaveSlotPage _slots;
        [SerializeField] private VirtualKeyboard _keyboard;
        [SerializeField] private Button _slotsBack;
        [Tooltip("The line above the keyboard. Found as Name Page/Prompt when left empty.")]
        [SerializeField] private TMP_Text _namePrompt;

        [Header("Texts")]
        [SerializeField] private TMP_Text _roomLabel;
        [SerializeField] private TMP_Text _status;

        [Tooltip("Seconds a status message stays.")]
        [SerializeField] private float _statusSeconds = 4f;

        private InteractionModeManager _mgr;
        private SaveSession _session;
        private Page _page;
        private Page _nameReturnPage;
        private int _pendingSlot = -1;
        private float _statusUntil;

        // The name page is renaming the open room (the hand menu's pencil), not naming a
        // new one. OK, cancel and Back all lead straight back into the room.
        private bool _renaming;

        private const string NewRoomPrompt = "Як назвемо кімнату?";
        private const string RenamePrompt = "Нова назва кімнати";

        private void Awake()
        {
            if (_namePrompt == null && _namePage != null)
                _namePrompt = _namePage.transform.Find("Prompt")?.GetComponent<TMP_Text>();

            _play.onClick.AddListener(OnPlay);
            _load.onClick.AddListener(OnLoad);
            _newRoom.onClick.AddListener(OnNewRoom);
            _continue.onClick.AddListener(OnContinue);
            _quit.onClick.AddListener(OnQuit);
            if (_slotsBack != null) _slotsBack.onClick.AddListener(Back);

            _slots.SlotPicked += OnSlotPicked;
            _slots.EmptyPicked += OnEmptyPicked;
            _slots.DeleteRequested += OnDeleteRequested;

            _keyboard.Submitted += OnNameSubmitted;
            _keyboard.Cancelled += Back;

            _panel.SetActive(false);
        }

        private void OnEnable()
        {
            GameContext.Register(this);
            TryBind();
        }

        private void OnDisable()
        {
            GameContext.Unregister(this);
            if (_mgr != null) _mgr.OnModeChanged -= OnModeChanged;
            if (_session != null) _session.Changed -= Refresh;
            _mgr = null;
            _session = null;
        }

        private void Update()
        {
            if (_mgr == null || _session == null) TryBind();
            if (!_panel.activeSelf) return;

            if (_status != null && _statusUntil > 0f && Time.unscaledTime > _statusUntil)
            {
                _status.text = "";
                _statusUntil = 0f;
            }
        }

        // Both live on scene objects that may register after this one does.
        private void TryBind()
        {
            if (_session == null)
            {
                _session = GameContext.Get<SaveSession>();
                if (_session != null) _session.Changed += Refresh;
            }

            if (_mgr == null)
            {
                _mgr = GameContext.Get<InteractionModeManager>();
                if (_mgr != null)
                {
                    _mgr.OnModeChanged += OnModeChanged;
                    OnModeChanged(_mgr.Current);
                }
            }
        }

        private void OnModeChanged(InteractionMode mode)
        {
            bool show = mode == InteractionMode.Pause;
            bool opening = show && !_panel.activeSelf;

            _panel.SetActive(show);
            if (!opening) return;

            _renaming = false;
            ShowPage(Page.Main);
            SetStatus("");

            // The room as it stands when the player steps out of it — the moment a save
            // costs nothing they would notice, and it refreshes the card's picture.
            _session?.SaveForMenu();
            Refresh();
        }

        // --- Public entry points -----------------------------------------------------

        /// <summary>Open the menu straight on the save cards (the hand menu's LOAD).</summary>
        public void OpenOnSlots()
        {
            _mgr?.EnterPause();
            ShowPage(Page.Slots);
        }

        /// <summary>
        /// Rename the open room (the pencil beside its name on the hand menu): the keyboard
        /// with the current name to edit; OK writes the same slot under the new name.
        /// Only from Main, and only with a room open.
        /// </summary>
        public void OpenRename()
        {
            if (_session == null || !_session.HasRoom) return;
            if (_mgr == null || _mgr.Current != InteractionMode.Main) return;

            _mgr.EnterPause();
            if (_mgr.Current != InteractionMode.Pause) return;

            _renaming = true;
            ShowPage(Page.Name);
            SetPrompt(RenamePrompt);
            _keyboard.Begin(_session.CurrentName, asPlaceholder: false);
        }

        /// <summary>
        /// The Secondary (B/Y) button while the menu is up: one page back, and from the
        /// main page back into the open room. With no room open there is nowhere to go.
        /// </summary>
        public void Back()
        {
            switch (_page)
            {
                case Page.Name:
                    if (_renaming)
                    {
                        _renaming = false;
                        _mgr?.EnterMain();
                    }
                    else
                        ShowPage(_nameReturnPage);
                    break;
                case Page.Slots:
                    ShowPage(Page.Main);
                    break;
                default:
                    if (_session != null && _session.HasRoom) _mgr?.EnterMain();
                    break;
            }
        }

        // --- Main page ---------------------------------------------------------------

        private void OnPlay() => SetStatus("Режим гри ще в розробці.");

        private void OnLoad() => ShowPage(Page.Slots);

        private void OnNewRoom()
        {
            if (_session == null) return;

            int slot = SaveSlotStore.FirstFree(_session.ListSlots());            if (slot < 0)
            {
                SetStatus("Усі слоти зайняті — видали картку в «Завантажити».");
                return;
            }

            AskName(slot, Page.Main);
        }

        private void OnContinue()
        {
            if (_session == null) return;

            if (_session.HasRoom || _session.ContinueLatest())
                _mgr?.EnterMain();
            else
                SetStatus("Збережень ще немає.");
        }

        private void OnQuit()
        {
            _session?.SaveIfDirty();
#if UNITY_EDITOR
            UnityEditor.EditorApplication.isPlaying = false;
#else
            Application.Quit();
#endif
        }

        // --- Cards -------------------------------------------------------------------

        private void OnSlotPicked(int slot, SaveKind kind)
        {
            if (_session == null) return;

            if (_session.LoadSlot(slot, kind))
                _mgr?.EnterMain();
            else
                SetStatus("Не вдалося відкрити це збереження.");
        }

        private void OnEmptyPicked(int slot) => AskName(slot, Page.Slots);

        private void OnDeleteRequested(int slot, SaveKind kind)
        {
            if (_session == null) return;
            if (!_session.DeleteSlot(slot, kind)) SetStatus("Збереження відкритої кімнати видалити не можна.");
        }

        // --- Naming ------------------------------------------------------------------

        private void AskName(int slot, Page returnTo)
        {
            _renaming = false;
            _pendingSlot = slot;
            _nameReturnPage = returnTo;
            ShowPage(Page.Name);
            SetPrompt(NewRoomPrompt);
            _keyboard.Begin(SaveSession.DefaultName(slot));
        }

        private void OnNameSubmitted(string name)
        {
            if (_session == null) return;

            if (_renaming)
            {
                // OK on an emptied field keeps the old name rather than refusing.
                if (name == null || _session.RenameCurrent(name))
                {
                    _renaming = false;
                    _mgr?.EnterMain();
                }
                else
                    SetStatus("Не вдалося перейменувати кімнату.");
                return;
            }

            if (_session.NewRoom(_pendingSlot, name))
                _mgr?.EnterMain();
            else
            {
                ShowPage(_nameReturnPage);
                SetStatus("Не вдалося створити кімнату в цьому слоті.");
            }
        }

        // --- View --------------------------------------------------------------------

        private void ShowPage(Page page)
        {
            _page = page;
            _mainPage.SetActive(page == Page.Main);
            _slotsPage.SetActive(page == Page.Slots);
            _namePage.SetActive(page == Page.Name);

            if (page == Page.Slots && _session != null)
            {
                int current = _session.CurrentSlot;
                _slots.Show(_session.Store, _session.ListSlots(), current,
                            current >= 0 ? current / SaveSlotPage.PerPage : 0);
            }

            Refresh();
        }

        private void Refresh()
        {
            bool hasRoom = _session != null && _session.HasRoom;

            if (_roomLabel != null)
                _roomLabel.text = hasRoom
                    ? $"Кімната: <color=#EECBE6>{_session.CurrentName}</color>"
                    : "Відкрий збережену кімнату або створи нову";

            if (!_panel.activeSelf) return;

            // "Lit only while a location is loaded" — a stub until the game mode exists.
            SetInteractable(_play, hasRoom);
            SetInteractable(_continue, hasRoom ||
                (_session != null && SaveSession.AnySave(_session.ListSlots())));

            if (_page == Page.Slots && _session != null)
                _slots.Refresh(_session.ListSlots(), _session.CurrentSlot);
        }

        private static void SetInteractable(Button b, bool on)
        {
            if (b == null) return;
            b.interactable = on;

            // The tint dims only the background; the label is a separate graphic.
            foreach (var t in b.GetComponentsInChildren<TMP_Text>(true))
                t.alpha = on ? 1f : 0.35f;
        }

        private void SetPrompt(string text)
        {
            if (_namePrompt != null) _namePrompt.text = text;
        }

        private void SetStatus(string text)
        {
            if (_status == null) return;
            _status.text = text;
            _statusUntil = string.IsNullOrEmpty(text) ? 0f : Time.unscaledTime + _statusSeconds;
        }
    }
}
