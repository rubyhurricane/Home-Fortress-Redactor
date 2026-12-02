---
tags: [review, findings]
status: draft-1
date: 2026-10-20
---

# Знахідки: вразливі місця й невдалі рішення

Ранжовано за **ризик × вартість виправлення**. Доказ у кожному пункті — або цитата коду/число з grep, або явна позначка «гіпотеза». Профайлінгу на пристрої я не робив; числа часу — лише ті, що є в README проєкту.

| # | Знахідка | Тип | Вага | Складність |
|---|---|---|---|---|
| F1 | Повне сканування сцени UI щокадру | перформанс | 🔴 висока | 🟢 мала |
| F2 | Шар введення розкиданий і неправильно названий | дизайн | 🟠 середня | 🟢 мала |
| F3 | Цикл Build↔Modes, інверсія в Core, немає `.asmdef` | архітектура | 🔴 висока | 🔴 велика |
| F4 | Контролери-«боги» опитують інструменти вручну | архітектура | 🟠 | 🟠 |
| F5 | Покадрове опитування замість подій | перформанс | 🟡 (гіпотеза) | 🟢 |
| F6 | Три реєстри + статичний стан із копіпастом | дизайн | 🟡 | 🟢 |
| F7 | Політика режимів розійшлася з реальністю | дизайн/доки | 🟠 | 🟢 |
| F8 | Load — крихка послідовність; формат без міграцій | надійність | 🔴 | 🟠 |
| F9 | Дзеркальне дублювання Nav ↔ Air | дублювання | 🟡 | 🟠 |
| F10 | Жодного тесту | надійність | 🔴 | 🟠 |
| F11 | 288 `Debug.Log` без умовної компіляції | перформанс/шум | 🟡 | 🟢 |
| F12 | Крихкість «зашитого в сцену» | надійність | 🔴 | — (політика) |
| F13 | Видалення = деактивація; повний Find при save | надійність | 🟡 | 🟠 |
| F14 | Мертвий код ножа (`EdgeInsertion`+`VertexInsertion`, ~1600 р.); неспрацьовна перевірка non-manifold у `RebuildNeighbours` | мертвий код / низький ризик | 🟡 | 🟢 |
| F15 | Кнопки в меню зі значеннями прибраних enum'ів (`FloorTool`=3, `Action`=1) — свідомо лишені, задокументовано в коді | залишок | ⚪ інфо | — |
| F16 | `_maxHeight` серіалізується двічі в `ParallelepipedBuilder`/`WallBuilder` | відкрите питання | 🟡 | 🟢 |

---

## F1 · Повне сканування сцени UI щокадру
**Де:** [`HandUIClicker.cs`](../../VRMP/VRMP/Assets/GAME/Scripts/Build/HandUIClicker.cs) — `Update` → `RaycastUI()` (`FindObjectsByType<Selectable>`) і `RaycastBlockingGraphic()` (`FindObjectsByType<Graphic>`). Компонент «по одному на руку» ⇒ **2 × 2 повних сканування сцени кожен кадр**, плюс алокація масивів. `Graphic` — це *кожен* текст/зображення, включно з TMP.
**Чому погано:** вартість росте з розміром UI (палітра, підказки, меню), а не з тим, на що дивиться гравець. На Quest/PICO бюджет кадру 13,9 мс (72 Гц) — README Navigation сам називає 3–5 мс «дорогим».
**Виправлення:** реєстр world-space канвасів/Selectable (реєстрація в `OnEnable`, як `GameRegistry`), опитування лише їх; спільний на обидві руки кеш за кадр. Очікуваний виграш: кардинальний для UI-важких сцен. **Виміряти до/після.**

## F2 · Шар введення розкиданий і неправильно названий
- `ControllerInputListener` + `HandSide` лежать у `Debug/` (`VRMP.DebugTools`), fan-in **40** — найпоширеніший тип проєкту.
- Патерн «знайти слухача своєї руки» скопійовано **22 рази** (`FindObjectsByType<ControllerInputListener>` + `if (l.Hand == _hand)`): `GrabHand`, `BuildManager`, `HideController`, `PinController`, `CeilingController`, `FloorController`, `NavigationController`, `RoomPositioner`, `SelectionController`… Той самий слухач резолвить `HandHaptics`/`XRRigReference`.
- `XRRigReference` лежить у `Net/`, хоча це платформа.
**Виправлення:** сервіс `HandInput` (в `GameContext`): `HandInput.Get(HandSide)` → слухач + трансформ + haptics. Перенести типи в `Input/` (namespace `VRMP.Input`). Механічна заміна 22 місць.

## F3 · Цикл Build↔Modes, інверсія в Core, немає `.asmdef`
Цифри в [[Architecture/Layers and dependencies]]. Наслідки: (а) компілятор не боронить жодної залежності; (б) будь-яка правка перекомпілює ~49 тис. рядків (час ітерації); (в) не можна ізолювати чисту логіку для тестів (F10). **Розрізати цикл потрібно *до* створення збірок.** Спосіб: інтерфейси в Core (`IPendingAction`, `IContextSource`, `IHandHolder`), які реалізують інструменти й реєструють їх у реєстрі.

## F4 · Контролери-«боги»
`ResizeController` 1100 р. (fan-out **30**, `UpdateDrag` 144 р.); `CancelOrDeleteController` 352 р. з fan-out **25**; `ControlContextResolver` 240 р. fan-out **23**; `FloorController.Update` 188 р.; `CeilingController` 800 р.
Типовий симптом: «хто зараз зайнятий?» вирішується опитуванням конкретних типів (`CancelOrDeleteController.AnyPendingAction` — `FindObjectsByType<ParallelepipedBuilder>` і `<GrabHand>`). Додати новий інструмент ⇒ правити 3–4 чужі файли. **Виправлення:** `IPendingAction`/`IBusySource` + реєстр (як `ToolModes`); `ControlContext` повідомляє сам інструмент.

## F5 · Покадрове опитування замість подій *(гіпотеза — виміряти)*
`ToolModeRules._enforceContinuously = true` за замовчуванням ⇒ `Enforce()` щокадру; `ToolModeButtonGate._poll` ⇒ `Refresh()` щокадру по всіх шлюзах; кожен `ModeBehaviour.Update` викликає `TryBind` доки не знайде менеджера; `ControlContextResolver` перераховує контекст щокадру. Окремо кожне дрібне; разом — десятки викликів на кадр, що змінюються раз на хвилини. **Виправлення:** dirty-прапорці від подій (`OnModeChanged`, зміни `IToolMode`), поллінг лише як запасний.

## F6 · Реєстри й статичний стан
`GameContext`, `ToolModes`, `GameRegistry` — три реалізації «реєстру» з однаковим `ResetOnLoad`-шаблоном; плюс статичні `ToolModeRules._instance`, `XRRigReference.Instance`, `InputGate`, `HandUI`, `HandReach`, `HandRay._cache`, `FloorMeshBuilder` (кеш на всі поверхи), `FloorWireBuilder` (10 статичних полів), `NavPath`, `AirSampler`. Кожен статик — ще одна точка, яку треба скидати при вході в Play без domain reload, і ще один прихований порядок ініціалізації (`ModeBehaviour` досі поллить, чекаючи менеджер).
**Виправлення:** один узагальнений `Registry<T>` (мульти-екземплярний) і `GameContext` на ньому; єдине місце скидання.

## F7 · Політика режимів розійшлася з реальністю
`CLAUDE.md` і пам'ять: «режими лише `Main/Pause/RoomPositioning/OrthoSetup`; не додавайте нові». Фактично є ще `Floor`, `Ceiling`, `Navigation`, `DollhouseView`. `InteractionModeManager` має пару `EnterX/ToggleX` на кожен. Enum серіалізований як int ⇒ тільки append. **Рішення потрібне від автора:** або сформулювати правило як «режим = ексклюзивний повноекранний інструмент» (і оновити доки), або повернути підстанами. Практично: замінити пару методів на `Toggle(InteractionMode)` (старі лишити для UnityEvent).

## F8 · Load — крихка послідовність, формат без міграцій
[[Architecture/Save and load]]. Порядок підлога → блоки(тег→параметри) → SyncTransforms → Weld → Groups → Ceiling → Nav тримається на коментарях; кожна нова секція додає нове «обов'язково після». Формат: `version = 1` назавжди, сумісність — конвенція «нове поле = null у старих»; мертве `floorHeight`. Немає golden-файлів і тесту кругового проходу.
**Виправлення:** `ISaveSection { Order; Capture; Restore }` з декларованими залежностями, версія на секцію, golden-JSON у тестах. Не чіпати зовнішній формат без тесту.

## F9 · Дзеркальне дублювання Nav ↔ Air
`NavGrid/AirGrid`, `NavFloodFill/AirFloodFill`, `NavSampler/AirSampler`, `NavMeshOverlay/AirNavOverlay`, `NavCodec/AirCodec`, `NavBrushTool/AirBrushTool`, `NavPaintCommand/AirPaintCommand`, `NavFlowField/AirFlowField`, `NavAgent/AirAgent`. ~9 пар. Не обов'язково зливати (різна вимірність), але спільні шматки (кодек, оверлей, пензель) можна узагальнити — тоді правка в одному не забувається в другому.

## F10 · Жодного тесту
`Packages` має Test Framework, тестів 0. При цьому найкритичніша логіка — **чиста**: геометрія підлоги (`FloorMeshData`: `SeedGrid`/`GrowDisc`, `PointLocation`, `GeoPredicates`), `NavGrid`/`NavPath`/flow field, кодеки, `UndoManager`, `GameContext`. Пам'ять згадує, що тести-харнес знаходили пастки в підлозі — але в репозиторії його немає. **Мінімум:** EditMode-збірка з тестами на геометрію (інваріант площі), кругові проходи кодеків, `UndoManager`, golden `RoomData`.

## F11 · Логування
288 `Debug.Log`; `ToolModeRules._log = true` за замовчуванням. Кожен інтерпольований рядок аллокує. **Виправлення:** обгортка `Log.Info` з `[Conditional("VRMP_LOG")]`; рівні.

## F12 · Крихкість «зашитого в сцену»
Не код, а процес. (а) Enum'и серіалізовані як int ⇒ append-only без захисту; (б) нове серіалізоване поле в сцені приходить нулем (пам'ять «Серіалізовані поля приходять нулями» — вже двічі ламало навігацію); (в) **UnityEvent зберігають ім'я типу рядком** — перейменування/перенесення класу або перехід у `.asmdef` мовчки обриває кнопки; (г) ручні кроки в README. **Виправлення:** Editor-валідатор «Scene Doctor» (скан сцени на нульові обов'язкові поля, битий UnityEvent, невідомі enum'и) і правило: перед будь-яким перейменуванням — запуск валідатора.

> [!info] F14–F16
> Знайдені у Фазі 0: [[Review/Findings-Phase0]]. Після звірки з тим, що реально працює в грі, вони **не вимагають змін**; ніж прибрано остаточно.

## F13 · Видалення = деактивація
Видалений блок деактивується (для undo), а `RoomSaveManager` збирає лише активні через `FindObjectsByType<PlacedBlockTag>`. Деактивовані об'єкти накопичуються, поки не буде `Clear()` історії, і кожен покадровий пошук їх оминає неоднорідно (`FindObjectsInactive`). **Гіпотеза:** після довгої сесії зростає кількість мертвих об'єктів. Перевірити лічильником.
