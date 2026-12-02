// OpeningDefinition.cs
// One entry in the openings palette: a window or a door, and the frame that goes in it.
// Create via Assets > Create > VRMP > Opening Definition.
//
// Deliberately NOT a BlockDefinition. A block is "a prefab that gets instantiated when
// you build"; an opening instantiates nothing (in bare-hole mode) and instead modifies
// a wall that already exists. Folding it into BlockDefinition would mean a null-prefab
// special case in BuildManager.SelectBlock, an extra exclusion in all three builders'
// IsActive(), and a null-prefab landmine in RoomSaveManager.Load, which calls
// Instantiate on every catalog entry it resolves.

using UnityEngine;

namespace VRMP.Build.Openings
{
    [CreateAssetMenu(menuName = "VRMP/Opening Definition", fileName = "Opening")]
    public class OpeningDefinition : ScriptableObject
    {
        [Tooltip("Stable unique id used when saving/loading rooms. Never reuse or change once shipped.")]
        public string Id = "";

        [Tooltip("Display name shown in the openings menu.")]
        public string DisplayName = "Window";

        [Tooltip("Icon shown on the menu button.")]
        public Sprite Icon;

        [Tooltip("Window or Door. A door has its bottom edge snapped to the foot of the wall.")]
        public OpeningKind Kind = OpeningKind.Window;

        [Header("Frame")]
        [Tooltip("Optional frame placed in the opening. Leave empty for a bare hole. " +
                 "Should be a 1x1x1 box with a centred pivot — it is scaled to the hole.")]
        public GameObject FramePrefab;

        [Tooltip("Whether this opening carries a frame. This is the only thing that decides " +
                 "it — a frame still needs Frame Prefab set above.")]
        public bool SpawnFrameByDefault = true;

        [Header("Limits")]
        [Tooltip("Smallest opening of this type, in metres.")]
        public float MinWidth = 0.3f;
        public float MinHeight = 0.3f;
    }
}
