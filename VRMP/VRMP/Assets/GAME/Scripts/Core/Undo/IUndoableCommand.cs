// IUndoableCommand.cs
// A single reversible action. Execute applies it; Undo reverses it; Execute again
// (via Redo) re-applies it.

namespace VRMP.Core.Undo
{
    public interface IUndoableCommand
    {
        /// <summary>Apply (or re-apply on redo) the action.</summary>
        void Execute();

        /// <summary>Reverse the action.</summary>
        void Undo();

        /// <summary>
        /// Can this command still do anything? False once the object it acts on is gone
        /// (destroyed, or wiped by a room load).
        ///
        /// Without this a dead command still sits in the history and silently no-ops, so
        /// pressing Undo appears to do nothing — and pressing it repeatedly then skips
        /// *past* live entries, which reads as "undo is stuck" or "it undid the wrong
        /// thing". UndoManager drops dead commands instead of running them.
        /// </summary>
        bool IsValid { get; }
    }
}
