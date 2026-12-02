// ControlHints.cs
// The short controller hints, per context × hand × control, in both languages.
//
// THE SOURCE OF TRUTH FOR WHAT THE BUTTONS DO IS README_Controls.md (next to the
// Scripts folder). This table is the in-game copy of its "Підказка UK / EN" columns.
// Change a binding in code → update README_Controls.md → update this table.
//
// A row may carry a condition (When): it is shown only while the button really does
// that — "Remove axis" only with an axis, "Storey" only with more than one storey, the
// stick on the hand that holds something only when that grab reels. For one button
// the FIRST row whose condition holds wins, so variants are listed most specific first.
// No matching row = nothing to say: the slot is hidden.
//
// Hints are one or two words. HintHand.Both rows feed the two-handed ("doble") panel.

using System;
using System.Collections.Generic;
using VRMP.Build.Parallelepiped;

namespace VRMP.UI
{
    public static class ControlHints
    {
        private delegate bool When(in ControlState s, HintHand hand);

        private readonly struct Row
        {
            public readonly ControlContext Ctx;
            public readonly HintHand Hand;
            public readonly HintControl Control;
            public readonly string Uk;
            public readonly string En;
            public readonly When Cond;

            public Row(ControlContext ctx, HintHand hand, HintControl control, string uk, string en, When cond)
            {
                Ctx = ctx; Hand = hand; Control = control; Uk = uk; En = en; Cond = cond;
            }
        }

        private const HintHand L = HintHand.Left;
        private const HintHand R = HintHand.Right;
        private const HintHand B = HintHand.Both;

        private const HintControl Trig = HintControl.Trigger;
        private const HintControl Grip = HintControl.Grip;
        private const HintControl Pri = HintControl.Primary;
        private const HintControl Sec = HintControl.Secondary;
        private const HintControl SY = HintControl.StickY;
        private const HintControl SX = HintControl.StickX;
        private const HintControl SClick = HintControl.StickClick;

        // ── Conditions ───────────────────────────────────────────────────
        private static bool Sel(in ControlState s, HintHand h) => s.Has(StateFlags.HasSelection);
        private static bool NoSel(in ControlState s, HintHand h) => !s.Has(StateFlags.HasSelection);
        private static bool Hover(in ControlState s, HintHand h) => s.Has(StateFlags.ResizeHover);
        private static bool NoHover(in ControlState s, HintHand h) => !s.Has(StateFlags.ResizeHover);
        private static bool SelCeiling(in ControlState s, HintHand h) => s.Has(StateFlags.SelectedCeiling);
        // Sticks move the selection: something selected, not a ceiling, no arrow under the laser.
        private static bool Sticks(in ControlState s, HintHand h) =>
            s.Has(StateFlags.HasSelection) && !s.Has(StateFlags.SelectedCeiling) && !s.Has(StateFlags.ResizeHover);
        // Resize arrows exist: a non-ceiling selection.
        private static bool Arrows(in ControlState s, HintHand h) =>
            s.Has(StateFlags.HasSelection) && !s.Has(StateFlags.SelectedCeiling);

        private static bool GripHolds(in ControlState s, HintHand h) => s.Holding(h) && !s.Duplicating(h);
        private static bool DupHolds(in ControlState s, HintHand h) => s.Duplicating(h);
        private static bool Free(in ControlState s, HintHand h) => !s.Holding(h);
        private static bool Reels(in ControlState s, HintHand h) => s.Reels(h);

        private static bool Ghost(in ControlState s, HintHand h) => s.Has(StateFlags.GhostValid);
        private static bool NoGhost(in ControlState s, HintHand h) => !s.Has(StateFlags.GhostValid);

        private static bool StIdle(in ControlState s, HintHand h) => s.Stage == BoxStage.Idle;
        private static bool StLength(in ControlState s, HintHand h) => s.Stage == BoxStage.Length;
        private static bool StWidth(in ControlState s, HintHand h) => s.Stage == BoxStage.Width;
        private static bool StHeight(in ControlState s, HintHand h) => s.Stage == BoxStage.Height;
        private static bool StExtra(in ControlState s, HintHand h) => s.Stage == BoxStage.Extra;
        private static bool Building(in ControlState s, HintHand h) => s.Stage != BoxStage.Idle || s.Has(StateFlags.WallChain);
        private static bool NotBuilding(in ControlState s, HintHand h) => !Building(s, h);

        private static bool Pending(in ControlState s, HintHand h) => s.Has(StateFlags.OpeningPending);
        private static bool NotPending(in ControlState s, HintHand h) => !s.Has(StateFlags.OpeningPending);

        // A picked wall forbids grabbing for both hands — even while PIN/GROUP suspend building.
        private static bool CanGrab(in ControlState s, HintHand h) => !s.Has(StateFlags.WallArmed) && !s.Has(StateFlags.ResizeHover);
        private static bool WallResize(in ControlState s, HintHand h) => s.Has(StateFlags.WallArmed) && Arrows(s, h);
        private static bool GrabOrResize(in ControlState s, HintHand h) => CanGrab(s, h) && Arrows(s, h);

        private static bool Axis(in ControlState s, HintHand h) => s.Has(StateFlags.HasAxis);
        private static bool NoAxis(in ControlState s, HintHand h) => !s.Has(StateFlags.HasAxis);

        // Floor tools freeze entirely while both grips carry a storey.
        private static bool FloorFree(in ControlState s, HintHand h) => !s.Has(StateFlags.FloorPositioning);
        private static bool FloorMulti(in ControlState s, HintHand h) => FloorFree(s, h) && s.Has(StateFlags.MultiStorey);
        private static bool FloorRemovable(in ControlState s, HintHand h) => FloorFree(s, h) && s.Has(StateFlags.HasActiveStorey);

        private static bool CanBuild(in ControlState s, HintHand h) => s.Has(StateFlags.ContourCanBuild);
        private static bool NavDifficult(in ControlState s, HintHand h) => s.Has(StateFlags.NavDifficult);

        private static Row H(ControlContext c, HintHand h, HintControl k, string uk, string en, When when = null)
            => new(c, h, k, uk, en, when);

        // Order between buttons does not matter; for ONE button, most specific first.
        // Keep sections in README order.
        private static readonly Row[] Rows =
        {
            // ── main.idle ────────────────────────────────────────────────
            H(ControlContext.MainIdle, R, Trig, "Вибір / клон", "Select / clone"),
            H(ControlContext.MainIdle, L, Trig, "Клон", "Clone"),
            H(ControlContext.MainIdle, L, Grip, "Схопити", "Grab"),
            H(ControlContext.MainIdle, R, Grip, "Схопити", "Grab"),
            H(ControlContext.MainIdle, R, Pri, "Сховати", "Hide"),
            H(ControlContext.MainIdle, R, Sec, "Видалити", "Delete"),

            // ── main.selected ────────────────────────────────────────────
            // An arrow under the laser claims the grip and blocks select, clone, grab, sticks.
            H(ControlContext.MainSelected, R, Trig, "Вибір / клон", "Select / clone", NoHover),
            H(ControlContext.MainSelected, L, Trig, "Клон", "Clone", NoHover),
            H(ControlContext.MainSelected, L, Grip, "Схопити", "Grab", NoHover),
            H(ControlContext.MainSelected, R, Grip, "Розмір", "Resize", Hover),
            H(ControlContext.MainSelected, R, Grip, "Схопити", "Grab", SelCeiling),
            H(ControlContext.MainSelected, R, Grip, "Схопити / розмір", "Grab / resize"),
            H(ControlContext.MainSelected, L, SX, "Обертати", "Rotate", Sticks),
            H(ControlContext.MainSelected, L, SY, "Масштаб / висота", "Scale / height", Sticks),
            H(ControlContext.MainSelected, R, SX, "Обертати", "Rotate", Sticks),
            H(ControlContext.MainSelected, R, SY, "Ближче / далі", "Near / far", Sticks),
            H(ControlContext.MainSelected, R, Pri, "Сховати", "Hide"),
            H(ControlContext.MainSelected, R, Sec, "Вийти", "Exit"),

            // ── main.grab — per hand: the one that holds vs the free one ──
            H(ControlContext.MainGrab, L, Grip, "Тримати", "Hold", GripHolds),
            H(ControlContext.MainGrab, L, Grip, "Схопити", "Grab", Free),
            H(ControlContext.MainGrab, R, Grip, "Тримати", "Hold", GripHolds),
            H(ControlContext.MainGrab, R, Grip, "Схопити", "Grab", Free),
            H(ControlContext.MainGrab, L, Trig, "Тримати копію", "Hold copy", DupHolds),
            H(ControlContext.MainGrab, L, Trig, "Клон", "Clone"),
            H(ControlContext.MainGrab, R, Trig, "Тримати копію", "Hold copy", DupHolds),
            H(ControlContext.MainGrab, R, Trig, "Вибір / клон", "Select / clone"),
            H(ControlContext.MainGrab, L, SY, "Ближче / далі", "Near / far", Reels),
            H(ControlContext.MainGrab, L, SX, "Обертати", "Rotate", Reels),
            H(ControlContext.MainGrab, R, SY, "Ближче / далі", "Near / far", Reels),
            H(ControlContext.MainGrab, R, SX, "Обертати", "Rotate", Reels),
            // No B (CancelOrDelete waits while a hand holds) and no A (HideController busy).

            // ── main.resize ──────────────────────────────────────────────
            H(ControlContext.MainResize, R, Grip, "Тягнути розмір", "Resize"),

            // ── build.block ──────────────────────────────────────────────
            H(ControlContext.BuildBlock, R, Trig, "Поставити", "Place", Ghost),
            H(ControlContext.BuildBlock, R, Trig, "Вибір", "Select"),
            H(ControlContext.BuildBlock, L, Grip, "Схопити", "Grab", NoHover),
            H(ControlContext.BuildBlock, R, Grip, "Розмір", "Resize", Hover),
            H(ControlContext.BuildBlock, R, Grip, "Схопити", "Grab"),
            H(ControlContext.BuildBlock, L, SX, "Обертати", "Rotate", Sticks),
            H(ControlContext.BuildBlock, L, SY, "Масштаб / висота", "Scale / height", Sticks),
            H(ControlContext.BuildBlock, R, SX, "Обертати", "Rotate", Sticks),
            H(ControlContext.BuildBlock, R, SY, "Ближче / далі", "Near / far", Sticks),
            H(ControlContext.BuildBlock, R, Pri, "Сховати", "Hide"),
            H(ControlContext.BuildBlock, R, Sec, "Прибрати блок", "Put away"),

            // ── build.box ────────────────────────────────────────────────
            H(ControlContext.BuildBox, R, Trig, "Початок", "Start", StIdle),
            H(ControlContext.BuildBox, R, Trig, "Довжина", "Length", StLength),
            H(ControlContext.BuildBox, R, Trig, "Ширина", "Width", StWidth),
            H(ControlContext.BuildBox, R, Trig, "Висота", "Height", StHeight),
            H(ControlContext.BuildBox, L, Grip, "Схопити", "Grab", NoHover),
            H(ControlContext.BuildBox, R, Grip, "Розмір", "Resize", Hover),
            H(ControlContext.BuildBox, R, Grip, "Схопити", "Grab"),
            H(ControlContext.BuildBox, L, SX, "Обертати", "Rotate", Sticks),
            H(ControlContext.BuildBox, L, SY, "Масштаб / висота", "Scale / height", Sticks),
            H(ControlContext.BuildBox, R, SX, "Обертати", "Rotate", Sticks),
            H(ControlContext.BuildBox, R, SY, "Ближче / далі", "Near / far", Sticks),
            H(ControlContext.BuildBox, R, Pri, "Сховати", "Hide"),
            H(ControlContext.BuildBox, R, Sec, "Скасувати", "Cancel", Building),
            H(ControlContext.BuildBox, R, Sec, "Прибрати блок", "Put away"),

            // ── build.column ─────────────────────────────────────────────
            H(ControlContext.BuildColumn, R, Trig, "Початок", "Start", StIdle),
            H(ControlContext.BuildColumn, R, Trig, "Довжина", "Length", StLength),
            H(ControlContext.BuildColumn, R, Trig, "Ширина", "Width", StWidth),
            H(ControlContext.BuildColumn, R, Trig, "Висота", "Height", StHeight),
            H(ControlContext.BuildColumn, L, Grip, "Схопити", "Grab", NoHover),
            H(ControlContext.BuildColumn, R, Grip, "Розмір", "Resize", Hover),
            H(ControlContext.BuildColumn, R, Grip, "Схопити", "Grab"),
            H(ControlContext.BuildColumn, L, SX, "Обертати", "Rotate", Sticks),
            H(ControlContext.BuildColumn, L, SY, "Масштаб / висота", "Scale / height", Sticks),
            H(ControlContext.BuildColumn, R, SX, "Обертати", "Rotate", Sticks),
            H(ControlContext.BuildColumn, R, SY, "Ближче / далі", "Near / far", Sticks),
            H(ControlContext.BuildColumn, R, Pri, "Сховати", "Hide"),
            H(ControlContext.BuildColumn, R, Sec, "Скасувати", "Cancel", Building),
            H(ControlContext.BuildColumn, R, Sec, "Прибрати блок", "Put away"),

            // ── build.table — the cabinet's three clicks, then the legs ──
            H(ControlContext.BuildTable, R, Trig, "Початок", "Start", StIdle),
            H(ControlContext.BuildTable, R, Trig, "Довжина", "Length", StLength),
            H(ControlContext.BuildTable, R, Trig, "Ширина", "Width", StWidth),
            H(ControlContext.BuildTable, R, Trig, "Висота", "Height", StHeight),
            H(ControlContext.BuildTable, R, Trig, "Ніжки", "Legs", StExtra),
            H(ControlContext.BuildTable, L, Grip, "Схопити", "Grab", NoHover),
            H(ControlContext.BuildTable, R, Grip, "Розмір", "Resize", Hover),
            H(ControlContext.BuildTable, R, Grip, "Схопити", "Grab"),
            H(ControlContext.BuildTable, L, SX, "Обертати", "Rotate", Sticks),
            H(ControlContext.BuildTable, L, SY, "Масштаб / висота", "Scale / height", Sticks),
            H(ControlContext.BuildTable, R, SX, "Обертати", "Rotate", Sticks),
            H(ControlContext.BuildTable, R, SY, "Ближче / далі", "Near / far", Sticks),
            H(ControlContext.BuildTable, R, Pri, "Сховати", "Hide"),
            H(ControlContext.BuildTable, R, Sec, "Скасувати", "Cancel", Building),
            H(ControlContext.BuildTable, R, Sec, "Прибрати блок", "Put away"),

            // ── build.trunk — cylinder on the floor ──────────────────────
            H(ControlContext.BuildTrunk, R, Trig, "Центр", "Centre", StIdle),
            H(ControlContext.BuildTrunk, R, Trig, "Радіус", "Radius", StLength),
            H(ControlContext.BuildTrunk, R, Trig, "Висота", "Height", StHeight),
            H(ControlContext.BuildTrunk, L, Grip, "Схопити", "Grab", NoHover),
            H(ControlContext.BuildTrunk, R, Grip, "Розмір", "Resize", Hover),
            H(ControlContext.BuildTrunk, R, Grip, "Схопити", "Grab"),
            H(ControlContext.BuildTrunk, L, SX, "Обертати", "Rotate", Sticks),
            H(ControlContext.BuildTrunk, L, SY, "Масштаб / висота", "Scale / height", Sticks),
            H(ControlContext.BuildTrunk, R, SX, "Обертати", "Rotate", Sticks),
            H(ControlContext.BuildTrunk, R, SY, "Ближче / далі", "Near / far", Sticks),
            H(ControlContext.BuildTrunk, R, Pri, "Сховати", "Hide"),
            H(ControlContext.BuildTrunk, R, Sec, "Скасувати", "Cancel", Building),
            H(ControlContext.BuildTrunk, R, Sec, "Прибрати блок", "Put away"),

            // ── build.cup — free cylinder ────────────────────────────────
            H(ControlContext.BuildCup, R, Trig, "Центр", "Centre", StIdle),
            H(ControlContext.BuildCup, R, Trig, "Радіус", "Radius", StLength),
            H(ControlContext.BuildCup, R, Trig, "Верх", "Top", StHeight),
            H(ControlContext.BuildCup, L, Grip, "Схопити", "Grab", NoHover),
            H(ControlContext.BuildCup, R, Grip, "Розмір", "Resize", Hover),
            H(ControlContext.BuildCup, R, Grip, "Схопити", "Grab"),
            H(ControlContext.BuildCup, L, SX, "Обертати", "Rotate", Sticks),
            H(ControlContext.BuildCup, L, SY, "Масштаб / висота", "Scale / height", Sticks),
            H(ControlContext.BuildCup, R, SX, "Обертати", "Rotate", Sticks),
            H(ControlContext.BuildCup, R, SY, "Ближче / далі", "Near / far", Sticks),
            H(ControlContext.BuildCup, R, Pri, "Сховати", "Hide"),
            H(ControlContext.BuildCup, R, Sec, "Скасувати", "Cancel", Building),
            H(ControlContext.BuildCup, R, Sec, "Прибрати блок", "Put away"),

            // ── build.wall — grabbing is forbidden while a wall is picked ──
            H(ControlContext.BuildWall, R, Trig, "Початок стіни", "Wall start", NotBuilding),
            H(ControlContext.BuildWall, R, Trig, "Наступна точка", "Next point"),
            H(ControlContext.BuildWall, L, SY, "Висота", "Height"),
            H(ControlContext.BuildWall, R, Grip, "Розмір", "Resize", Hover),
            H(ControlContext.BuildWall, L, SX, "Обертати", "Rotate", Sticks),
            H(ControlContext.BuildWall, R, SX, "Обертати", "Rotate", Sticks),
            H(ControlContext.BuildWall, R, SY, "Ближче / далі", "Near / far", Sticks),
            H(ControlContext.BuildWall, R, Pri, "Сховати", "Hide"),
            H(ControlContext.BuildWall, R, Sec, "Завершити", "Done", Building),
            H(ControlContext.BuildWall, R, Sec, "Прибрати блок", "Put away"),

            // ── build.opening ────────────────────────────────────────────
            H(ControlContext.BuildOpening, R, Trig, "Другий кут", "Second corner", Pending),
            H(ControlContext.BuildOpening, R, Trig, "Кут на стіні", "Corner on wall"),
            H(ControlContext.BuildOpening, L, Grip, "Схопити", "Grab", NoHover),
            H(ControlContext.BuildOpening, R, Grip, "Розмір", "Resize", Hover),
            H(ControlContext.BuildOpening, R, Grip, "Схопити", "Grab"),
            H(ControlContext.BuildOpening, L, SX, "Обертати", "Rotate", Sticks),
            H(ControlContext.BuildOpening, L, SY, "Масштаб / висота", "Scale / height", Sticks),
            H(ControlContext.BuildOpening, R, SX, "Обертати", "Rotate", Sticks),
            H(ControlContext.BuildOpening, R, SY, "Ближче / далі", "Near / far", Sticks),
            H(ControlContext.BuildOpening, R, Pri, "Сховати", "Hide"),
            H(ControlContext.BuildOpening, R, Sec, "Скасувати", "Cancel", Pending),
            H(ControlContext.BuildOpening, R, Sec, "Прибрати", "Put away"),

            // ── tool.pin ─────────────────────────────────────────────────
            H(ControlContext.ToolPin, R, Trig, "Закріпити / вибрати", "Pin / pick", Sel),
            H(ControlContext.ToolPin, R, Trig, "Вибрати", "Pick"),
            H(ControlContext.ToolPin, L, Grip, "Схопити", "Grab", CanGrab),
            H(ControlContext.ToolPin, R, Grip, "Розмір", "Resize", Hover),
            H(ControlContext.ToolPin, R, Grip, "Розмір", "Resize", WallResize),
            H(ControlContext.ToolPin, R, Grip, "Схопити / розмір", "Grab / resize", GrabOrResize),
            H(ControlContext.ToolPin, R, Grip, "Схопити", "Grab", CanGrab),
            H(ControlContext.ToolPin, L, SX, "Обертати", "Rotate", Sticks),
            H(ControlContext.ToolPin, L, SY, "Масштаб / висота", "Scale / height", Sticks),
            H(ControlContext.ToolPin, R, SX, "Обертати", "Rotate", Sticks),
            H(ControlContext.ToolPin, R, SY, "Ближче / далі", "Near / far", Sticks),
            H(ControlContext.ToolPin, R, Pri, "Сховати", "Hide"),
            H(ControlContext.ToolPin, R, Sec, "Зняти вибір", "Deselect", Sel),
            H(ControlContext.ToolPin, R, Sec, "Видалити", "Delete"),

            // ── tool.group — sticks and A are blocked here ───────────────
            H(ControlContext.ToolGroup, R, Trig, "У групу / клон", "Pick / clone"),
            H(ControlContext.ToolGroup, L, Trig, "Клон", "Clone"),
            H(ControlContext.ToolGroup, L, Grip, "Схопити", "Grab", CanGrab),
            H(ControlContext.ToolGroup, R, Grip, "Схопити", "Grab", CanGrab),
            H(ControlContext.ToolGroup, R, Sec, "Скинути", "Clear", Sel),
            H(ControlContext.ToolGroup, R, Sec, "Видалити", "Delete"),

            // ── pause ────────────────────────────────────────────────────
            H(ControlContext.Pause, R, Trig, "Натиснути", "Click"),
            H(ControlContext.Pause, L, Sec, "Назад", "Back"),

            // ── room.positioning ─────────────────────────────────────────
            H(ControlContext.RoomPositioning, L, Trig, "Перенести вісь", "Move axis", Axis),
            H(ControlContext.RoomPositioning, L, Trig, "Поставити вісь", "Place axis"),
            H(ControlContext.RoomPositioning, R, Trig, "Перенести вісь", "Move axis", Axis),
            H(ControlContext.RoomPositioning, R, Trig, "Поставити вісь", "Place axis"),
            H(ControlContext.RoomPositioning, L, Grip, "Висота (біля осі)", "Height (at axis)", Axis),
            H(ControlContext.RoomPositioning, R, Grip, "Висота (біля осі)", "Height (at axis)", Axis),
            H(ControlContext.RoomPositioning, R, Pri, "Сховати", "Hide"),
            H(ControlContext.RoomPositioning, R, Sec, "Прибрати вісь", "Remove axis", Axis),
            H(ControlContext.RoomPositioning, B, Grip, "Крутити на осі", "Spin on axis", Axis),
            H(ControlContext.RoomPositioning, B, Grip, "Рух / поворот", "Move / turn"),

            // ── ortho.setup ──────────────────────────────────────────────
            H(ControlContext.OrthoSetup, R, Pri, "Сховати", "Hide"),
            H(ControlContext.OrthoSetup, B, Grip, "Рух / поворот осей", "Move / turn axes"),

            // ── floor.brush — the floor mode's one tool ──────────────────
            // (floor.void was merged into it; ControlContextResolver no longer
            // returns FloorVoid, and its rows are gone.)
            H(ControlContext.FloorBrush, R, Trig, "Додати підлогу", "Add floor", FloorFree),
            H(ControlContext.FloorBrush, R, Pri, "Вирізати", "Cut", FloorFree),
            H(ControlContext.FloorBrush, R, Grip, "Рельєф", "Relief", FloorFree),
            H(ControlContext.FloorBrush, R, SY, "Радіус", "Radius", FloorFree),
            H(ControlContext.FloorBrush, R, SClick, "Скинути радіус", "Reset radius", FloorFree),
            H(ControlContext.FloorBrush, L, SY, "Поверх", "Storey", FloorMulti),
            H(ControlContext.FloorBrush, R, Sec, "Видалити поверх", "Delete storey", FloorRemovable),
            H(ControlContext.FloorBrush, B, Grip, "Висота поверху", "Storey height"),

            // ── ceiling ──────────────────────────────────────────────────
            // "Точка / вершина" while vertex dragging was on — see CeilingController.VertexDragEnabled.
            H(ControlContext.Ceiling, R, Trig, "Точка", "Point"),
            H(ControlContext.Ceiling, R, Sec, "Видалити панель", "Delete panel"),

            // ── ceiling.contour ──────────────────────────────────────────
            H(ControlContext.CeilingContour, R, Trig, "Точка", "Point"),
            H(ControlContext.CeilingContour, R, Pri, "Побудувати", "Build", CanBuild),
            H(ControlContext.CeilingContour, R, Sec, "Скасувати", "Cancel"),

            // ── nav.ground ───────────────────────────────────────────────
            H(ControlContext.NavGround, R, Trig, "Важкий шлях", "Rough path", NavDifficult),
            H(ControlContext.NavGround, R, Trig, "Малювати", "Paint"),
            H(ControlContext.NavGround, R, Pri, "Стерти", "Erase"),
            H(ControlContext.NavGround, R, SY, "Радіус", "Radius"),
            H(ControlContext.NavGround, R, SClick, "Скинути радіус", "Reset radius"),

            // ── nav.air ──────────────────────────────────────────────────
            H(ControlContext.NavAir, R, Trig, "Важкий шлях", "Rough path", NavDifficult),
            H(ControlContext.NavAir, R, Trig, "Малювати", "Paint"),
            H(ControlContext.NavAir, R, Pri, "Стерти", "Erase"),
            H(ControlContext.NavAir, R, SY, "Радіус", "Radius"),
            H(ControlContext.NavAir, R, SClick, "Скинути радіус", "Reset radius"),

            // ── nav.filling ──────────────────────────────────────────────
            H(ControlContext.NavFilling, R, Trig, "Скасувати (меню)", "Cancel (menu)"),

            // ── dollhouse ────────────────────────────────────────────────
            H(ControlContext.Dollhouse, L, Grip, "Взяти модель", "Grab model"),
            H(ControlContext.Dollhouse, R, Grip, "Взяти модель", "Grab model"),
            H(ControlContext.Dollhouse, R, Pri, "Сховати", "Hide"),
            H(ControlContext.Dollhouse, B, Grip, "Рух / оберт / масштаб", "Move / turn / scale"),
        };

        // Rows grouped by (context, hand, control), in table order.
        private static Dictionary<(ControlContext, HintHand, HintControl), List<int>> _index;

        private static void Build()
        {
            if (_index != null) return;
            _index = new Dictionary<(ControlContext, HintHand, HintControl), List<int>>();
            for (int i = 0; i < Rows.Length; i++)
            {
                var r = Rows[i];
                var key = (r.Ctx, r.Hand, r.Control);
                if (!_index.TryGetValue(key, out var list)) _index[key] = list = new List<int>(2);
                list.Add(i);
            }
        }

        /// <summary>The hint in the current language, or "" when there is none.</summary>
        public static string Get(in ControlState s, HintHand hand, HintControl control)
            => Get(s, hand, control, HintLanguage.Current);

        public static string Get(in ControlState s, HintHand hand, HintControl control, HintLang lang)
        {
            Build();
            if (!_index.TryGetValue((s.Context, hand, control), out var list)) return "";
            for (int i = 0; i < list.Count; i++)
            {
                var r = Rows[list[i]];
                if (r.Cond != null && !r.Cond(s, hand)) continue;
                return lang == HintLang.En ? r.En : r.Uk;
            }
            return "";
        }

        /// <summary>Is a two-handed gesture available right now (show the "doble" panel)?</summary>
        public static bool HasTwoHanded(in ControlState s)
        {
            foreach (HintControl c in Enum.GetValues(typeof(HintControl)))
                if (c != HintControl.None && Get(s, HintHand.Both, c).Length > 0) return true;
            return false;
        }
    }
}
