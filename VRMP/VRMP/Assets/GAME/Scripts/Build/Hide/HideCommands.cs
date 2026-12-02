// HideCommands.cs
// Hide / show-all as undoable commands, so a hide pressed by accident is one Undo away
// like every other change to the room.

using System.Collections.Generic;
using UnityEngine;
using VRMP.Core.Undo;

namespace VRMP.Build.Hide
{
    /// <summary>Hide a set of objects (the selection at the moment A was pressed).</summary>
    public class HideObjectsCommand : IUndoableCommand
    {
        private readonly List<GameObject> _roots;

        public HideObjectsCommand(List<GameObject> roots) => _roots = roots;

        public int Count => _roots.Count;

        public void Execute() { foreach (var r in _roots) HiddenObjects.Hide(r); }
        public void Undo()    { foreach (var r in _roots) HiddenObjects.Show(r); }

        public bool IsValid => AnyAlive(_roots);

        internal static bool AnyAlive(List<GameObject> roots)
        {
            foreach (var r in roots) if (r != null) return true;
            return false;
        }
    }

    /// <summary>Show every hidden object. Undo hides the same set again.</summary>
    public class ShowAllHiddenCommand : IUndoableCommand
    {
        private readonly List<GameObject> _roots;

        // Captured at construction, not at Execute: redo must re-show exactly the set
        // this press showed, not whatever happens to be hidden by then.
        public ShowAllHiddenCommand() => _roots = HiddenObjects.Roots();

        public int Count => _roots.Count;

        public void Execute() { foreach (var r in _roots) HiddenObjects.Show(r); }
        public void Undo()    { foreach (var r in _roots) HiddenObjects.Hide(r); }

        public bool IsValid => HideObjectsCommand.AnyAlive(_roots);
    }
}
