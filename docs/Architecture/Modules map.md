---
tags: [architecture, modules]
---

# Карта модулів

Модуль = верхня тека в `Assets/GAME/Scripts/`. Розмір — із [[Review/Metrics]].

| Модуль | Файлів | Рядків | Відповідальність | Нотатка |
|---|---:|---:|---|---|
| Build | 112 | 18 312 | стіни/колони, вікна/двері, групи, пін, магніт, ортo, зміна розміру, хапання, UI руки, збереження кімнати | [[Modules/Build]] |
| Navigation | 36 | 9 225 | власна розріджена сітка навігації (пензель + автозаповнення), flow field, повітряна сітка; Unity NavMesh прибрано | [[Modules/Navigation]] |
| Floor | 24 | 8 301 | скульптинг підлоги: пензель, «Пустота», нарощування, поверхи (ніж прибрано; його CDT-код лишився мертвим) | [[Modules/Floor]] |
| Game | 15 | 3 326 | Nexus, Spawner, NavAgent, AirAgent, здоров'я, реєстр | [[Modules/Game]] |
| Ceiling | 15 | 2 934 | панелі стелі, підвішені до верхів стін | [[Modules/Ceiling]] |
| Modes | 12 | 2 720 | режими взаємодії, виділення, позиціювання кімнати, макет-«лялькова хата» | [[Modules/Modes]] |
| Core | 17 | 1 883 | `GameContext`, Undo, `InputGate`, `ToolMode*`, `RecursionGuard` | [[Modules/Core]] |
| UITutorial | 8 | 1 172 | підказки на руці за контекстом | [[Modules/UITutorial]] |
| Avatar | 4 | 983 | IK/пози кистей | [[Modules/Net and Avatar]] |
| Debug | 3 | 291 | `ControllerInputListener` (!) і дебаг-вʼю | [[Modules/Core]] |
| Net | 3 | 250 | `XRRigReference`, Fusion-сесія, аватар | [[Modules/Net and Avatar]] |

> [!warning] Зверни увагу
> `Debug/ControllerInputListener.cs` — це **основний шар введення** (fan-in 40), а лежить у «Debug» і в namespace `VRMP.DebugTools`. Так само `Net/XRRigReference` — не мережа, а «де голова і руки». Назви тек більше не описують відповідальність. Див. [[Review/Findings]] F2.

## Namespace ≠ теки
- `Core/WorldPivot.cs` оголошений у `VRMP.Build`.
- `Debug/*` → `VRMP.DebugTools`; `Net/XRRigReference` → `VRMP.Net`.
- Є ще `VRMP.UI` (8 файлів) без своєї теки верхнього рівня.
