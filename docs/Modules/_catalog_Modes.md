---
tags: [module, generated]
module: Modes
files: 12
lines: 2732
---

# Каталог `Modes`

> [!info] Автогенеровано
> 12 файлів, 2732 рядків. Таблицю створено `Meta/gen_docs.py` із шапок-коментарів у коді; не редагуй руками. Опис і рішення — в [[Architecture/Modules map]].

| Файл | Рядків | Типи | Призначення (з шапки файлу) |
|---|---:|---|---|
| `Modes/CancelOrDeleteController.cs` | 352 | CancelOrDeleteController | The contextual Secondary (B/Y) button: CANCEL or DELETE, depending on what is going on right now. One button, three meanings, checked strictly in this order: 1. An action is half-finished  -> cancel i… |
| `Modes/DollhouseViewController.cs` | 532 | DollhouseViewController, Swapped | View-only mode: the whole built house shrinks to a hand-sized model floating in front of the player, who can grab it to turn it over and look at it. Leaving the mode puts the |
| `Modes/InteractionModeManager.cs` | 135 | InteractionMode, InteractionModeManager | Central state machine for the player's interaction mode. Main  - default editor: drag objects around Build - building new things Edit  - tweaking a selected object Switching is API-only for now: call … |
| `Modes/MenuManager.cs` | 175 | MenuManager, MenuEntry, MenuAnimationEntry | Shows the menu panel that matches the current interaction mode and hides the rest. Fill the _menus list with one entry per mode (mode -> panel GameObject). When the mode changes, only the matching pan… |
| `Modes/ModeBehaviour.cs` | 74 | ModeBehaviour | Base component that is active only in selected interaction modes. Pick which modes this behaviour should be active in (the _activeModes mask), add it next to (or as a base of) a system you want gated … |
| `Modes/ModeDebugView.cs` | 60 | ModeDebugView | Simple view that shows the current interaction mode as text (Main/Build/Pause). Updates whenever the mode changes. Put on a debug canvas; assign a TMP_Text. |
| `Modes/ModeTransitionController.cs` | 84 | ModeTransitionController | Drives transitions between interaction modes based on the Secondary (B/Y) button. Transition rules: Pause + Y/B  -> Main (close menu) Almost nothing is a mode any more. Selecting for edit, and now BUI… |
| `Modes/RoomPositioner.cs` | 540 | RoomPositioner | Positioning of the whole room (World Pivot). Active only in RoomPositioning mode. EVERYTHING IS TWO-HANDED. The axis does not add a gesture, it CHANGES what the two-handed grab means — so there is onl… |
| `Modes/Selectable.cs` | 157 | Selectable, HighlightState | Marks an object as editable. Only objects with this component can be hovered (cursor on it) and selected (trigger-clicked by ray) to enter Edit mode. Three visual states, shown by swapping the rendere… |
| `Modes/SelectionController.cs` | 275 | SelectionController | Handles selecting objects for editing — as a standalone system, NOT a mode. Runs in Main mode alongside dragging: you can select/re-select an object with the trigger while still being able to grab and… |
| `Modes/SelectionManipulator.cs` | 297 | SelectionManipulator | In Main mode, the thumbsticks manipulate the selected object (Primary) wherever the laser points (no hover check). Not while a hand holds it, not for a ceiling, not while StickManipulate is forbidden.… |
| `Modes/UI/ButtonDollhouseView.cs` | 51 | ButtonDollhouseView | Toggles the view-only dollhouse. Attach to a button on the hand palette and leave its onClick list EMPTY — the listener is wired here in Awake, like every other mode button. |
