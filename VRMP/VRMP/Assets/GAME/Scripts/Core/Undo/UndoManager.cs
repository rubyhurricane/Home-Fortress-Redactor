// UndoManager.cs
// Command-pattern undo/redo. Systems push commands here via Execute(); the Undo
// button pops the last one and reverses it; Redo re-applies it.
//
// Registers in GameContext so spawned UI (undo button on the local player) can
// reach it via GameContext.Get<UndoManager>().

using System.Collections.Generic;
using UnityEngine;

namespace VRMP.Core.Undo
{
    public class UndoManager : MonoBehaviour
    {
        [Tooltip("Max actions kept in history (0 = unlimited).")]
        [SerializeField] private int _historyLimit = 100;

        private readonly List<IUndoableCommand> _undo = new();
        private readonly Stack<IUndoableCommand> _redo = new();

        public bool CanUndo => _undo.Count > 0;
        public bool CanRedo => _redo.Count > 0;

        /// <summary>
        /// Goes up on every recorded, undone or redone step. Autosave compares it with the
        /// value at its last save to tell "the room changed" without diffing the room.
        /// </summary>
        public int Revision { get; private set; }

        [Tooltip("Ignore repeat presses within this many seconds. The VR ray can register " +
                 "a second click before the first action is visible, which otherwise " +
                 "undoes several steps from what felt like one press.")]
        [SerializeField] private float _repeatLockout = 0.15f;

        private float _lastActionAt = -999f;

        // True if Undo/Redo was used so recently that this press is almost certainly a
        // duplicate rather than a deliberate second step.
        private bool Debouncing
        {
            get
            {
                if (Time.unscaledTime - _lastActionAt < _repeatLockout) return true;
                _lastActionAt = Time.unscaledTime;
                return false;
            }
        }

        private void OnEnable()  => GameContext.Register(this);
        private void OnDisable() => GameContext.Unregister(this);

        /// <summary>Run a command and record it. Clears the redo stack.</summary>
        public void Execute(IUndoableCommand command)
        {
            if (command == null) return;
            command.Execute();
            Record(command);
        }

        /// <summary>
        /// Record an already-applied command (e.g. a drag that finished in its new pose)
        /// without running Execute again. Clears the redo stack.
        /// </summary>
        public void Record(IUndoableCommand command)
        {
            if (command == null) return;
            _undo.Add(command);
            _redo.Clear();
            Revision++;

            if (_historyLimit > 0 && _undo.Count > _historyLimit)
                _undo.RemoveAt(0); // drop oldest
        }

        public void Undo()
        {
            if (Debouncing) return;

            // Walk back past dead entries (their object was destroyed or a room was
            // loaded) rather than spending the press on a no-op. They are dropped, not
            // pushed to redo — re-applying them could not work either.
            while (_undo.Count > 0)
            {
                var cmd = _undo[_undo.Count - 1];
                _undo.RemoveAt(_undo.Count - 1);

                if (!cmd.IsValid) continue;

                cmd.Undo();
                _redo.Push(cmd);
                Revision++;
                return;
            }
        }

        public void Redo()
        {
            if (Debouncing) return;

            while (_redo.Count > 0)
            {
                var cmd = _redo.Pop();
                if (!cmd.IsValid) continue;

                cmd.Execute();
                _undo.Add(cmd);
                Revision++;
                return;
            }
        }

        public void Clear()
        {
            _undo.Clear();
            _redo.Clear();
        }
    }
}
