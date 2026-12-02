// LoadRoomButton.cs
// A LOAD button on the hand menu: opens the start menu on its save cards. Loading itself
// happens there, from a card — this only gets the player to them.

using UnityEngine;
using UnityEngine.UI;

namespace VRMP.Build.Save
{
    [RequireComponent(typeof(Button))]
    public class LoadRoomButton : MonoBehaviour
    {
        private void Awake()
        {
            GetComponent<Button>().onClick.AddListener(LoadRoom);
        }

        public void LoadRoom()
        {
            if (VRMP.Core.InputGate.Blocked) return;

            var menu = VRMP.Core.GameContext.Get<VRMP.Modes.StartMenuController>();
            if (menu != null)
                menu.OpenOnSlots();
            else
                Debug.LogWarning("[VRMP] LoadRoomButton: no StartMenuController registered.");
        }
    }
}
