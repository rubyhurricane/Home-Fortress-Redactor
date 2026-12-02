// CreateCeilingCommand.cs
// Drawing a ceiling panel, as a single undo entry.
//
// The panel is built by Execute rather than handed in already-made, so REDO rebuilds it
// from the same contour instead of needing the object kept alive. That matters because
// undo here DESTROYS the panel: unlike a wall, a freshly drawn ceiling holds nothing that
// cannot be rebuilt from its contour — the anchors ARE the panel, and the player has had
// no chance to edit vertex heights between drawing it and undoing it.
//
// (Contrast DeleteCeilingCommand, which deactivates rather than destroys precisely because
// by then the panel MAY carry hand-edited heights.)

using System.Collections.Generic;
using UnityEngine;
using VRMP.Core.Undo;

namespace VRMP.Ceiling.Commands
{
    public class CreateCeilingCommand : IUndoableCommand
    {
        private readonly CeilingSystem _system;
        private readonly List<CeilingAnchor> _contour;

        private CeilingSurface _instance;

        public CreateCeilingCommand(CeilingSystem system, List<CeilingAnchor> contour)
        {
            _system = system;

            // COPIED, not referenced. The controller reuses its working list for the next
            // contour, so holding the caller's list would have this command rebuild
            // whatever the player drew afterwards.
            _contour = new List<CeilingAnchor>(contour);
        }

        /// <summary>The panel this command made, or null before Execute / after Undo.</summary>
        public CeilingSurface Instance => _instance;

        // Valid while it can still build something — the instance may legitimately be null
        // between an undo and a redo, exactly like PlaceBlockCommand.
        public bool IsValid =>
            _system != null && _contour != null &&
            _contour.Count >= CeilingMeshBuilder.MinPoints;

        public void Execute()
        {
            if (_system == null) return;
            _instance = _system.CreateSurface(_contour);
        }

        public void Undo()
        {
            if (_instance == null) return;

            _system?.Remove(_instance);
            Object.Destroy(_instance.gameObject);
            _instance = null;
        }
    }
}
