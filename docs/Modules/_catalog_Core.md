---
tags: [module, generated]
module: Core
files: 18
lines: 2482
---

# Каталог `Core`

> [!info] Автогенеровано
> 18 файлів, 2482 рядків. Таблицю створено `Meta/gen_docs.py` із шапок-коментарів у коді; не редагуй руками. Опис і рішення — в [[Architecture/Modules map]].

| Файл | Рядків | Типи | Призначення (з шапки файлу) |
|---|---:|---|---|
| `Core/ButtonExitToMain.cs` | 25 | ButtonExitToMain | A UI button that always returns to Main mode. Handy inside the room-positioning panel to exit that mode (or any non-Main mode). |
| `Core/ButtonPause.cs` | 33 | ButtonPause | UI button that opens the pause menu. Pause used to be opened with the Secondary (B/Y) button from Main, but that button is now the contextual cancel/delete (see CancelOrDeleteController), so pause mov… |
| `Core/ButtonRoomPositioning.cs` | 24 | ButtonRoomPositioning |  |
| `Core/Editor/SceneDoctor.cs` | 582 | DoctorSeverity, DoctorIssue, SceneDoctor | Editor-only scan of the game scene and its prefabs for the failures that the compiler cannot see because they live in serialized data, not in code (docs/Review/Findings F12). |
| `Core/FaceCamera.cs` | 143 | FaceCamera | Smoothly rotates this transform so it faces the local player's eyes. Put it on any pivot you want to "face the user" — a hand-held panel, a label, a marker. The full target is "square-on to the eyes":… |
| `Core/GameContext.cs` | 59 | GameContext | A lightweight service locator. Managers register themselves; consumers fetch them by type via Get<T>(). This decouples spawned UI (on the local player prefab) from scene managers — buttons ask the con… |
| `Core/InputGate.cs` | 141 | InputGate | A global short input lockout. After a click / selection / mode change, call Block(seconds) to ignore button presses for a moment — prevents accidental double-activation and lets a mode settle before t… |
| `Core/InteractionPermissions.cs` | 62 | InteractionAction, IInteractionBlocker, InteractionPermissions | A permission service that answers "may this action run right now?" so gameplay scripts don't depend directly on tool modes (PinController etc.). Tool controllers register themselves as "blockers"; con… |
| `Core/IToolMode.cs` | 125 | ToolModeId, IToolMode, ToolModes | One common way to ask "is this tool switched on right now?". OpeningEditMode, OrthoAxes and PinController are each a toggleable tool, but each grew its own vocabulary for the same idea: EditEnabled/To… |
| `Core/RecursionGuard.cs` | 68 |  | Temporary diagnostic: names the method that is recursing before the stack overflows. A native stack-overflow crash gives only libil2cpp addresses, which cannot be resolved |
| `Core/ToolModeButtonGate.cs` | 470 | ToolModeButtonGate, Trigger, Effect | Greys buttons out while a state makes them meaningless — "in room positioning, only ORTHO is available". WHY interactable AND NOT SetActive ToolModeIndicator already switches GameObjects on and off, a… |
| `Core/ToolModeIndicator.cs` | 109 | ToolModeIndicator, Entry | Universal game-state indicator: switches GameObjects on and off to match which tool modes are currently active. One of these can drive any number of indicators. Each entry says "when THIS mode is |
| `Core/ToolModeRules.cs` | 362 | ToolModeRules, Rule | Where the relationships BETWEEN tool modes are configured: which mode excludes which, and which mode needs another one on to make sense. Without this, every button would have to know about every other… |
| `Core/Undo/CompositeCommand.cs` | 57 | CompositeCommand | Several changes that must undo together as one. Used where the parts are not independently meaningful — dragging a wall that is joined to others moves the wall AND stretches its neighbours, and undoin… |
| `Core/Undo/IUndoableCommand.cs` | 27 | IUndoableCommand | A single reversible action. Execute applies it; Undo reverses it; Execute again (via Redo) re-applies it. |
| `Core/Undo/UndoButton.cs` | 45 | UndoButton | UndoButton.cs / RedoButton.cs UI buttons that undo / redo the last action. Resolve UndoManager via GameContext (works from spawned local-player UI). |
| `Core/Undo/UndoManager.cs` | 110 | UndoManager | Command-pattern undo/redo. Systems push commands here via Execute(); the Undo button pops the last one and reverses it; Redo re-applies it. Registers in GameContext so spawned UI (undo button on the l… |
| `Core/WorldPivot.cs` | 40 | WorldPivot | Marks the scene's world pivot and registers it in GameContext so any system that spawns placed objects can parent them under it — then they move/rotate together with the room in RoomPositioning mode. |
