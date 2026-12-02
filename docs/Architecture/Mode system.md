---
tags: [architecture, modes]
---

# Система режимів

У проєкті **три незалежні механізми** «що зараз дозволено», і вони накладаються. Це головне джерело плутанини.

## 1. `InteractionMode` — ексклюзивний стан гравця
`Modes/InteractionModeManager.cs`. Один поточний режим, події `OnModeLeaving` (до) і `OnModeChanged` (після).

| Значення | Сенс |
|---|---|
| `Main` | редактор за замовчуванням; будівництво й редагування — **підстани** Main |
| `Build` | **DEPRECATED**, лишений, щоб не зсунути серіалізовані int'и |
| `Pause`, `RoomPositioning`, `OrthoSetup` | службові |
| `Floor`, `Ceiling`, `Navigation`, `DollhouseView` | повноцінні інструменти (додано пізніше) |

> [!warning] Enum серіалізований як int у сцену/префаби
> `ToolModeButtonGate.WhenMode`, `MenuManager.MenuEntry.mode`, `ModeBehaviour._activeModes`. Тільки додавати в кінець. Це **правило без захисту**: порушення нічого не ламає на компіляції, а мовчки перенацілює кнопки.

Споживачі: або підписка на `OnModeChanged`, або наслідування `ModeBehaviour` (маска активних режимів + список об'єктів для вмикання).

## 2. `IToolMode` / `ToolModes` — увімкнені «тулзи» поверх Main
`Core/IToolMode.cs`. Шість `ToolModeId`: `OpeningEdit, Ortho, Pin, Magnet, Group, JointContacts` (append-only). Це перемикачі, що *комбінуються*, на відміну від `InteractionMode`.
Окремий реєстр `ToolModes` (не `GameContext`, бо той тримає по одному екземпляру на тип).

## 3. `ToolModeRules` + `ToolModeButtonGate` — арбітраж
- `ToolModeRules` (інспектор): `Excludes` (взаємне виключення) і `Requires` (залежність). `Request(id,on)` — «хто попросив останнім, той виграв». Внутрішній код може **оминати** арбітраж, прямо ставлячи властивості тулзи — це свідоме рішення («ризик дедлоку»).
- `ToolModeButtonGate`: правила «коли режим/тулза X активні → вимкнути/сховати перелічені кнопки». Теж може вирішувати, що певна тулза заблокована.
- Обидва за замовчуванням **перевіряють щокадру** (`_enforceContinuously`, `_poll`).

## 4. `InputGate` — часове блокування
`Trigger(seconds)` після кліку по меню, `Hold/Release` для безстрокових утримань (з таймаутом-запобіжником). Див. пам'ять проєкту «InputGate: безстрокові холди».

## Як вони взаємодіють (приклад: Floor)
`EnterFloor()` → `OnModeLeaving(old)` → `Current=Floor` → `InputGate.Trigger(0.2s)` → `OnModeChanged(Floor)` → `ModeBehaviour`-и вмикаються, `ToolModeButtonGate` ховає кнопки будівництва, `FloorController` починає читати руки.

## Проблеми
- Правило в `CLAUDE.md` «не додавайте нові режими» **суперечить** фактичному стану (додано 4). Треба або переглянути правило, або повернути ці режими в підстани. → [[Review/Findings]] F7, [[Review/Doc drift]].
- `InteractionModeManager` має по методу `EnterX` + `ToggleX` на кожен режим — кожен новий режим означає редагування менеджера.
- Три механізми не мають спільної моделі «хто чим володіє» — наприклад, `CancelOrDeleteController.AnyPendingAction` вручну опитує будівельників, `OpeningController`, `ResizeController`, `GrabHand`.
