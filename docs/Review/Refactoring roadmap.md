---
tags: [review, roadmap]
---

# План рефакторингу

Принципи: (1) спочатку страхувальна сітка, потім зміни; (2) кожен крок компілюється й перевіряється Roslyn-командою з `CLAUDE.md`; (3) **Unity — тільки з Editor** для перейменувань/переносів, щоб `.meta` і GUID лишились; (4) один PR — одна ідея.

> [!danger] Обмеження, що диктує порядок
> `UnityEvent` у сцені зберігають **рядкове ім'я типу**. Перенесення класу в інший namespace чи `.asmdef` мовчки обриває кнопки. Тому фази 2–3 потребують валідатора з [[Review/Findings]] F12, і їх треба тестувати в гарнітурі.

## Фаза 0 · Страхувальна сітка (до будь-яких змін)
- [x] EditMode-тести: інваріант площі підлоги, кругові проходи кодеків, `UndoManager`, `GameContext` (F10): 105 тестів, 99 проходять, 6 `[Ignore]` (мертвий код ножа, F14)
- [x] Golden-JSON `RoomData` (F8): `Tests/Editor/Golden/`
- [x] «Scene Doctor» (F12): нульові поля, биті `UnityEvent`, невідомі int-enum, з baseline. Інструкція: [[Meta/Testing and Scene Doctor]]
- [ ] Профайл-базліні на пристрої → [[Review/Optimization candidates]]
- F14–F16: **рішення автора: нічого не міняти.** Ніж прибрано остаточно, працююче не чіпаємо. Видалення мертвого коду ножа (~1600 р.) можливе пізніше, окремим рішенням. Див. [[Review/Findings-Phase0]]

## Фаза 1 · Швидкі перемоги (низький ризик)
- [ ] F1: кеш UI в `HandUIClicker`
- [ ] F2: сервіс `HandInput`; замінити 22 копії пошуку слухача
- [ ] F11: `Log` з `[Conditional]`
- [ ] F5: події замість покадрового поллінгу в `ToolModeRules/ButtonGate/ModeBehaviour`
- [ ] Оновити `CLAUDE.md` за [[Review/Doc drift]]

## Фаза 2 · Розплутування (середній ризик)
- [ ] Перемістити `ControllerInputListener/HandSide/XRRigReference` у `Input/` (через Editor, зберігаючи GUID)
- [ ] Перемістити UI-кнопки з `Core` у `UI/`; `WorldPivot` — в namespace `VRMP.Core`
- [ ] Інтерфейси `IPendingAction`, `IContextSource` + реєстри; переписати `CancelOrDeleteController` і `ControlContextResolver` на них (F4)
- [ ] Узагальнений `Registry<T>` (F6)
- [ ] Рішення по режимах (F7): політика + `Toggle(mode)`

## Фаза 3 · Збірки
Тільки коли цикл Build↔Modes розрізано. Порядок: `VRMP.Core` → `VRMP.Input` → `VRMP.Modes` → фічі (`Floor`, `Ceiling`, `Navigation`) → `Build` → `Game`. `Net` (Fusion) — окремо, вже майже ізольований (3 файли).
Ціль: ітераційна компіляція й заборона зворотних залежностей на рівні компілятора.

## Фаза 4 · Розбиття гігантів
`ResizeController` → стан/ввід/візуал; `FloorController.Update` → ввід vs діагностика; `CeilingController`; `NavAgent` (рух / слоти / атака).

## Фаза 5 · Збереження
`ISaveSection { Order; Capture; Restore }` з декларованими залежностями; версія на секцію; видалити `floorHeight` лише після того, як golden-тести підтвердять сумісність (F8).

## Фаза 6 · Nav ↔ Air
Узагальнити кодек/оверлей/пензель (F9) — лише якщо Фаза 0 покриває обидва.

## Поза планом (свідомо)
Мережева синхронізація кімнати — окрема функція, не рефакторинг.
