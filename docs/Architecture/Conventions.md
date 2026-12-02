---
tags: [architecture, conventions]
---

# Конвенції, на яких тримається код

Зібрано з `CLAUDE.md`, шапок файлів і пам'яті проєкту. Позначка ⚠ — конвенція без технічного захисту (порушення не ловить компілятор).

| Конвенція | Де діє | Захист |
|---|---|---|
| Сервіси через `GameContext.Get<T>()`, не `FindObjectOfType` | усюди (85 файлів) | ⚠ 58 звернень до `Find*` лишилось |
| Зміни через `UndoManager.Execute(cmd)` | редагування | ⚠ тільки ~27 файлів торкаються `UndoManager` |
| Enum'и, серіалізовані у сцену, — **лише append** | `InteractionMode`, `ToolModeId`, `ControlContext` | ⚠ жодного |
| Новий вхід з променем → перевір `HandReach`/`HandUI` | будь-який контролер | через `HandRay.Cast` (м'яко) |
| `InputGate.Trigger` лише на *початок* дії | UI→світ | ⚠ |
| Явні layer mask замість `~0` | рейкасти | ⚠ (див. пам'ять про шар `FromHendsRay`) |
| Колайдер зі скрипта → `Physics.SyncTransforms()` | 20 місць | ⚠ Auto Sync Transforms вимкнено |
| Реактивні цикли трансформів → `RecursionGuard.Enter` | діагностика | лише 9 викликів |
| Керування — в `README_Controls.md` + `ControlHints.cs` | біндінги | ⚠ ручна синхронізація |
| Не редагувати `.unity/.prefab/.meta` руками | сцена | політика |
| Реєстри очищати на `SubsystemRegistration` | статичні реєстри | копіпаст у кожному |

> [!important] Висновок
> Більшість конвенцій — це «знання в голові» й пам'яті проєкту. Кожна ⚠ — кандидат на автоматичну перевірку (EditMode-тест, аналізатор, `OnValidate`). Див. [[Review/Refactoring roadmap]].
