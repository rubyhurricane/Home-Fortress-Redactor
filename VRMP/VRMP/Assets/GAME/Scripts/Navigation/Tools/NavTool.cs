// NavTool.cs
// Which brush the trigger drives.
//
// Not an InteractionMode (these are not exclusive interaction contexts) and not a
// ToolModeId (those combine freely; these are mutually exclusive) — an enum owned by the
// navigation controller, exactly as FloorTool is owned by the floor controller.
//
// APPEND ONLY. ButtonNavTool serialises this as an int into the canvas prefab, so
// inserting or renumbering a value silently repoints every button already set.
//
// THE TWO BRUSHES DIFFER ONLY IN THE COST THEY WRITE. That is the whole distinction —
// same aiming, same stroke handling, same undo. Making them two enum values rather than a
// cost field on one tool is what lets the panel have two buttons the player can tell
// apart without reading a number.

namespace VRMP.Navigation
{
    public enum NavTool
    {
        /// <summary>Ordinary ground: cost 1.</summary>
        PaintNormal = 0,

        /// <summary>Hard going: cost above 1, so a path prefers to route around it.</summary>
        PaintDifficult = 1,
    }
}
