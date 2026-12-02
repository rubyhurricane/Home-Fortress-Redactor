// PlaceBlockCommand.cs
// Undoable placement of a block. Execute spawns the block (or re-spawns on redo);
// Undo destroys it. Re-spawning recreates the PlacedBlockTag so save/load and
// further undo keep working.

using UnityEngine;
using VRMP.Core.Undo;
using VRMP.Build.Save;

namespace VRMP.Build.Commands
{
    public class PlaceBlockCommand : IUndoableCommand
    {
        private readonly BlockDefinition _block;
        private readonly Vector3 _position;
        private readonly Quaternion _rotation;
        private readonly Transform _parent;

        private GameObject _instance;

        public PlaceBlockCommand(BlockDefinition block, Vector3 position, Quaternion rotation, Transform parent = null)
        {
            _block = block;
            _position = position;
            _rotation = rotation;
            _parent = parent;
        }

        public GameObject Instance => _instance;

        // Stays valid with a null instance: after Undo the block IS destroyed, and redo
        // re-spawns it from the definition. Only a missing definition makes it dead.
        public bool IsValid => _block != null && _block.Prefab != null;

        public void Execute()
        {
            if (_block == null || _block.Prefab == null) return;

            // Parent under the world pivot so it moves/rotates with the room.
            var parent = _parent != null ? _parent : WorldPivot.Root;
            _instance = Object.Instantiate(_block.Prefab, _position, _rotation, parent);

            var tag = _instance.GetComponent<PlacedBlockTag>();
            if (tag == null) tag = _instance.AddComponent<PlacedBlockTag>();
            tag.BlockId = _block.Id;
        }

        public void Undo()
        {
            if (_instance != null)
            {
                Object.Destroy(_instance);
                _instance = null;
            }
        }
    }
}
