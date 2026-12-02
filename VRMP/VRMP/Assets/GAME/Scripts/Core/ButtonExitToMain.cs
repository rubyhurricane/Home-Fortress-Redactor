// ButtonExitToMain.cs
// A UI button that always returns to Main mode. Handy inside the room-positioning
// panel to exit that mode (or any non-Main mode).

using UnityEngine;
using UnityEngine.UI;
using VRMP.Modes;

namespace VRMP.Build.Save
{
    [RequireComponent(typeof(Button))]
    public class ButtonExitToMain : MonoBehaviour
    {
        private void Awake()
        {
            GetComponent<Button>().onClick.AddListener(ExitToMain);
        }

        public void ExitToMain()
        {
            VRMP.Core.GameContext.Get<InteractionModeManager>()?.EnterMain();
        }
    }
}
