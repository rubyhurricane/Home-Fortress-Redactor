// InverseCommand.cs
// Runs another command backwards: Execute undoes it, Undo re-applies it.
//
// For an action that is the exact mirror of an existing command. A trigger-drag CLONE of a
// group is "a group appeared", which is DeleteGroupCommand turned around — and reusing it
// keeps its rule of deactivating every member explicitly, not just the root.
//
// Recorded (not executed) once the thing it describes has already happened.

namespace VRMP.Core.Undo
{
    public class InverseCommand : IUndoableCommand
    {
        private readonly IUndoableCommand _inner;

        public InverseCommand(IUndoableCommand inner)
        {
            _inner = inner;
        }

        public bool IsValid => _inner != null && _inner.IsValid;

        public void Execute() => _inner?.Undo();

        public void Undo() => _inner?.Execute();
    }
}
