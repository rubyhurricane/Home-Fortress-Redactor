// ButtonFloorStorey.cs
// Adds a storey under the player, removes the one being edited, or steps which one
// is being edited.
//
// ONE "ADD" BUTTON, NOT TWO. "Above" and "below" describe the STACK, which the
// player cannot see; they can see themselves. The slab now appears where they are
// standing, so there is nothing left for them to choose between.
//
// Two behaviours in one component because they share every line except the call:
// a separate class per button would be four near-identical files.
//
// RemoveActive does the same as B in floor mode (FloorController); both stay while
// it is decided which feels better. Undoable — see FloorStoreyRemoveCommand.

using UnityEngine;
using UnityEngine.UI;
using VRMP.Core;

namespace VRMP.Floor
{
    [RequireComponent(typeof(Button))]
    public class ButtonFloorStorey : MonoBehaviour
    {
        public enum Action
        {
            // 0 and 1 were the two "add" actions, replaced by the single AddAtPlayer.
            // THE VALUES ARE LEFT IN PLACE rather than renumbered: an enum serialises
            // as an int, so renumbering would silently turn every scene's existing
            // button into a different action. AddAtPlayer takes 0, which is also what
            // an unset field deserialises to — so a button wired to either old add
            // action, or to nothing at all, now does the one thing the panel offers.
            AddAtPlayer = 0,
            SelectUp = 2,
            SelectDown = 3,
            RemoveActive = 4, // appended: values are serialised, never renumber
        }

        [SerializeField] private Action _action = Action.AddAtPlayer;

        private void Awake() => GetComponent<Button>().onClick.AddListener(Press);

        public void Press()
        {
            if (InputGate.Blocked) return;

            var system = GameContext.Get<FloorSystem>();
            if (system == null) return;

            switch (_action)
            {
                case Action.AddAtPlayer: system.AddStoreyAtPlayer(); break;
                case Action.SelectUp: system.StepActive(1); break;
                case Action.SelectDown: system.StepActive(-1); break;
                case Action.RemoveActive: system.RemoveActiveStorey(); break;
            }

            InputGate.Trigger();
        }
    }
}
