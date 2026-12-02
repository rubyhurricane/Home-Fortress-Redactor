// InteractionPermissions.cs
// A permission service that answers "may this action run right now?" so gameplay
// scripts don't depend directly on tool modes (PinController etc.). Tool controllers
// register themselves as "blockers"; consumers just ask Allows(action).
//
// Example:
//   if (!InteractionPermissions.Allows(InteractionAction.SpawnBlock)) return;
//
// A blocker implements IInteractionBlocker and reports which actions it forbids
// while active. The service ORs all active blockers.

using System.Collections.Generic;
using UnityEngine;

namespace VRMP.Core
{
    public enum InteractionAction
    {
        SpawnBlock,      // placing/building new blocks
        Duplicate,       // trigger-drag duplication
        SelectForEdit,   // trigger-click selecting an object
        Drag,            // grip dragging objects
        StickManipulate, // stick resize/rotate/move of the selection
    }

    /// <summary>A system that can forbid certain actions while it is active.</summary>
    public interface IInteractionBlocker
    {
        bool IsBlocking { get; }
        bool Forbids(InteractionAction action);
    }

    public class InteractionPermissions : MonoBehaviour
    {
        private static readonly List<IInteractionBlocker> _blockers = new();

        private void OnEnable()  => GameContext.Register(this);
        private void OnDisable() => GameContext.Unregister(this);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset() => _blockers.Clear();

        public static void Register(IInteractionBlocker b)
        {
            if (b != null && !_blockers.Contains(b)) _blockers.Add(b);
        }

        public static void Unregister(IInteractionBlocker b) => _blockers.Remove(b);

        /// <summary>True if no active blocker forbids the action.</summary>
        public static bool Allows(InteractionAction action)
        {
            for (int i = 0; i < _blockers.Count; i++)
            {
                var b = _blockers[i];
                if (b != null && b.IsBlocking && b.Forbids(action)) return false;
            }
            return true;
        }

        /// <summary>
        /// The first active blocker that forbids the action, or null. Diagnostics only —
        /// gameplay asks Allows(); this exists so a silently refused action can say who
        /// refused it in the log.
        /// </summary>
        public static IInteractionBlocker BlockerOf(InteractionAction action)
        {
            for (int i = 0; i < _blockers.Count; i++)
            {
                var b = _blockers[i];
                if (b != null && b.IsBlocking && b.Forbids(action)) return b;
            }
            return null;
        }
    }
}
