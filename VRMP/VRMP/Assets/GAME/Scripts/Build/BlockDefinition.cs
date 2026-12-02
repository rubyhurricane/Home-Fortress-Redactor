// BlockDefinition.cs
// One buildable block: its prefab plus UI metadata (name, icon).
// Create via Assets > Create > VRMP > Block Definition.

using UnityEngine;

namespace VRMP.Build
{
    /// <summary>
    /// The shape a parallelepiped-built block takes inside its bounding box.
    ///
    /// ⚠ Box MUST stay 0: this field was added after every existing definition asset was
    /// saved, and a serialized field missing from an asset loads as zero — so every old
    /// block reads back as Box, which is what it always was. Append new values only.
    /// </summary>
    public enum BlockShape
    {
        /// <summary>The plain cube scaled to the box (box, cabinet, wall).</summary>
        Box = 0,
        /// <summary>Table top + one round leg in the centre; 4th stage = leg diameter.</summary>
        PedestalTable = 1,
        /// <summary>Table top + four square legs; 4th stage = leg inset from the edge.</summary>
        FourLegTable = 2,
        /// <summary>Solid cylinder along local Y, built centre -> radius -> height.</summary>
        Cylinder = 3,
    }

    [CreateAssetMenu(menuName = "VRMP/Block Definition", fileName = "Block")]
    public class BlockDefinition : ScriptableObject
    {
        [Tooltip("Stable unique id used when saving/loading rooms. Never reuse or change once shipped.")]
        public string Id = "";

        [Tooltip("Display name shown in the build menu.")]
        public string DisplayName = "Block";

        [Tooltip("Icon shown on the menu button.")]
        public Sprite Icon;

        [Tooltip("The prefab placed when building.")]
        public GameObject Prefab;

        [Header("Parallelepiped mode")]
        [Tooltip("If true, this block is built with the 3-stage parallelepiped tool " +
                 "(no fixed size) instead of being placed as a fixed-size ghost.")]
        public bool IsParallelepiped = false;

        [Tooltip("If true, this block is built as a COLUMN: stages 1-2 are placed by " +
                 "raycasting the floor (must hit), so the base is anchored to the ground.")]
        public bool IsColumn = false;

        [Tooltip("If true, this block is built as a WALL: floor-anchored like a column, " +
                 "but the width stage is skipped — fixed thickness, line then height.")]
        public bool IsWall = false;

        [Tooltip("Shape generated inside the built box. Box = the plain scaled cube. " +
                 "Combined with IsColumn: on the floor (cabinet, tables, trunk) or free " +
                 "(box, cup).")]
        public BlockShape Shape = BlockShape.Box;
    }
}
