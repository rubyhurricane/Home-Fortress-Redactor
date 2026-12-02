---
tags: [module]
module: Core
---

# Core (+ Debug)

Каталог файлів: [[Modules/_catalog_Core]] · [[Modules/_catalog_Debug]].

## Що тут
| Компонент | Роль |
|---|---|
| `GameContext` | статичний словник `Type → object`; `Register/Unregister/Get`. Один екземпляр на *конкретний* тип. Очищається на `SubsystemRegistration`. |
| `Undo/UndoManager` + `IUndoableCommand` | список + стек; `Execute` / `Record` (вже застосована дія) / `Undo` / `Redo`; антидребезг 0.15 с; ліміт історії 100; мертві команди (`IsValid==false`) пропускаються. `CompositeCommand` групує. |
| `InputGate` | часове й безстрокове (Hold/Release) блокування введення після кліку по меню |
| `IToolMode`, `ToolModes`, `ToolModeRules`, `ToolModeButtonGate`, `ToolModeIndicator` | арбітраж інструментів — [[Architecture/Mode system]] |
| `RecursionGuard` | діагностика реактивних циклів (9 викликів у коді) |
| `WorldPivot` | півот світу (кімната рухається/масштабується ним) — але namespace `VRMP.Build` |
| `InteractionPermissions`, `FaceCamera`, кнопки `ButtonExitToMain/Pause/RoomPositioning` | дрібне UI/політики |

### Debug (по суті — шар введення)
`ControllerInputListener` (+ `HandSide`) — єдиний читач `InputActionReference` для руки; `ControllerDebugDisplay`; `ModeDebugView` лежить у Modes.

## Сильні сторони
- Мала, зрозуміла поверхня API.
- Тихе вироджування при відсутності менеджера.
- Коментарі пояснюють *чому* (напр. чому `Record` окремо від `Execute`).

## Проблеми
- Файли `ButtonExit…`, `ButtonPause`, `ButtonRoomPositioning`, `ToolModeButtonGate`, `UndoButton`, `WorldPivot` залежать від `Build`/`Modes` — [[Architecture/Layers and dependencies]].
- `GameContext` без життєвого циклу: перезаписує сервіс із попередженням, але споживачі, що закешували старий, не дізнаються.
- Три паралельні реєстри (`GameContext`, `ToolModes`, `GameRegistry`) мають однаковий шаблон — [[Review/Findings]] F6.
- `UndoManager` не знає про мультиплеєр (кімната не синхронізована).
