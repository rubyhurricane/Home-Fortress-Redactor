// ControlState.cs
// A snapshot of everything the controller hints depend on: the context plus the few
// conditions that decide whether a button really does something right now (is there
// an axis, which hand is holding...). Built each frame by
// ControlContextResolver; consumers redraw only when it changes.
//
// Hint rows in ControlHints carry a HintWhen mask that is checked against this.

using System;
using VRMP.Build.Parallelepiped;

namespace VRMP.UI
{
    [Flags]
    public enum StateFlags
    {
        None = 0,
        HasSelection     = 1 << 0,
        SelectedCeiling  = 1 << 1,  // selection is a ceiling: sticks / arrows do nothing
        ResizeHover      = 1 << 2,  // laser on a resize arrow: grip resizes, much else blocked
        GhostValid       = 1 << 3,  // ordinary block: trigger will place
        WallChain        = 1 << 4,  // wall chain in progress
        OpeningPending   = 1 << 5,  // first corner of an opening placed
        WallArmed        = 1 << 6,  // a wall block is picked (blocks grabbing, even under PIN/GROUP)
        HasAxis          = 1 << 7,  // room positioning axis set
        // 1 << 8 was Stepped (floor terraces), removed with the terraces.
        MultiStorey      = 1 << 9,  // more than one floor storey
        FloorPositioning = 1 << 10, // two-hand storey carry in progress
        ContourCanBuild  = 1 << 11, // ceiling contour has enough points
        NavDifficult     = 1 << 12, // navigation brush paints difficult cost
        HoldLeft         = 1 << 13, // left hand holds (grip or duplicate)
        HoldRight        = 1 << 14,
        DupLeft          = 1 << 15, // left hand holds a trigger-duplicate copy
        DupRight         = 1 << 16,
        ReelLeft         = 1 << 17, // left stick reels / yaws what it holds
        ReelRight        = 1 << 18,
        HasActiveStorey  = 1 << 19, // floor mode: a storey is highlighted (B removes it)
    }

    public readonly struct ControlState : IEquatable<ControlState>
    {
        public readonly ControlContext Context;
        public readonly StateFlags Flags;
        public readonly BoxStage Stage; // box / column / wall builder stage

        public ControlState(ControlContext context, StateFlags flags, BoxStage stage)
        {
            Context = context; Flags = flags; Stage = stage;
        }

        public bool Has(StateFlags f) => (Flags & f) == f;

        public bool Holding(HintHand h) => h == HintHand.Left ? Has(StateFlags.HoldLeft) : h == HintHand.Right && Has(StateFlags.HoldRight);
        public bool Duplicating(HintHand h) => h == HintHand.Left ? Has(StateFlags.DupLeft) : h == HintHand.Right && Has(StateFlags.DupRight);
        public bool Reels(HintHand h) => h == HintHand.Left ? Has(StateFlags.ReelLeft) : h == HintHand.Right && Has(StateFlags.ReelRight);

        public bool Equals(ControlState o) => Context == o.Context && Flags == o.Flags && Stage == o.Stage;
        public override bool Equals(object obj) => obj is ControlState o && Equals(o);
        public override int GetHashCode() => ((int)Context * 397) ^ (int)Flags ^ ((int)Stage << 24);
        public override string ToString() => $"{Context} [{Flags}] {Stage}";
    }
}
