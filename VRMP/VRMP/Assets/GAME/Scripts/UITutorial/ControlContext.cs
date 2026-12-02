// ControlContext.cs
// What the player is doing right now, as far as the controller hints care.
//
// InteractionMode alone is too coarse: "nothing selected", "a block picked from the
// build menu", "drawing a wall" and "something selected" are all Main. Each value here
// is one section of README_Controls.md — the id in the comment is that section's
// anchor (README_Controls.md#main.idle and so on). Keep the two in step.
//
// APPEND ONLY. Like InteractionMode, this may end up serialized as an int (inspector
// overrides, debug views), so inserting a value would silently re-point those.

namespace VRMP.UI
{
    public enum ControlContext
    {
        MainIdle = 0,        // main.idle        — Main, nothing selected, nothing picked
        MainSelected = 1,    // main.selected    — an object is selected for editing
        MainGrab = 2,        // main.grab        — a hand is holding / duplicating an object
        MainResize = 3,      // main.resize      — dragging a resize arrow

        BuildBlock = 4,      // build.block      — an ordinary block picked from the menu
        BuildBox = 5,        // build.box        — box (ящик, free parallelepiped) picked
        BuildColumn = 6,     // build.column     — cabinet (тумба, the old "column") picked
        BuildWall = 7,       // build.wall       — wall picked
        BuildOpening = 8,    // build.opening    — window / door picked

        ToolPin = 9,         // tool.pin         — PIN tool on
        ToolGroup = 10,      // tool.group       — GROUP tool on

        Pause = 11,          // pause
        RoomPositioning = 12,// room.positioning
        OrthoSetup = 13,     // ortho.setup
        FloorBrush = 14,     // floor.brush
        FloorVoid = 15,      // floor.void — merged into FloorBrush, no longer produced
        Ceiling = 16,        // ceiling          — ceiling mode, no contour in progress
        CeilingContour = 17, // ceiling.contour  — a contour is being drawn
        NavGround = 18,      // nav.ground
        NavAir = 19,         // nav.air
        NavFilling = 20,     // nav.filling      — a bake / fill is running
        Dollhouse = 21,      // dollhouse

        BuildTable = 22,     // build.table      — pedestal / four-leg table picked
        BuildTrunk = 23,     // build.trunk      — trunk (cylinder on the floor) picked
        BuildCup = 24,       // build.cup        — cup (free cylinder) picked
    }

    /// <summary>One physical control a hint can label. Mirrors the BUTTON slots of
    /// KONTROLLDER_UI.prefab. APPEND ONLY — serialized on HintSet.</summary>
    public enum HintControl
    {
        None = 0,       // not set: InputHintsController infers it from the HintSet name
        Trigger = 1,
        Grip = 2,
        Primary = 3,    // A on the right hand, X on the left
        Secondary = 4,  // B on the right hand, Y on the left
        StickY = 5,     // thumbstick up / down
        StickX = 6,     // thumbstick left / right
        StickClick = 7,
    }

    /// <summary>Whose hint it is. Both = a two-handed gesture (the "doble" panel).</summary>
    public enum HintHand
    {
        Left = 0,
        Right = 1,
        Both = 2,
    }
}
