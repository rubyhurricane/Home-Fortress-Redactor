---
tags: [moc, home]
---

# Home Fortress — карта проєкту

Точка входу в сховище. Мета цього сховища: **задокументувати те, що є**, знайти найвразливіші та найневдаліші місця й спланувати рефакторинг.

> [!tip] Як відкрити
> Obsidian → *Open folder as vault* → `VR_BASE_GAME/docs`. Дивись [[Meta/Obsidian setup]].

## 1. Що це за проєкт
VR/MR-редактор кімнати («Home Fortress»): гравець у шоломі Quest/PICO будує стіни, підлогу, стелю, вікна й двері, потім розмічає навігацію (власна сітка)  й запускає хвилі ботів проти Nexus. Unity 6 + URP + OpenXR + XRI 3 + Photon Fusion 2 (лише аватари).
→ [[Architecture/Overview]]

## 2. Архітектура
- [[Architecture/Overview]] — що з чого складається, потік керування
- [[Architecture/Modules map]] — модулі, розміри, відповідальність
- [[Architecture/Layers and dependencies]] — реальні залежності між модулями (з метрик) і порушення шарів
- [[Architecture/Mode system]] — `InteractionMode`, `IToolMode`, `ToolModeRules`, `InputGate`
- [[Architecture/Input and hand ray]] — як рука стає «наміром»: `HandRay`, `HandReach`, `HandUI`
- [[Architecture/Save and load]] — формат кімнати, секції, сумісність
- [[Architecture/Conventions]] — правила, на яких тримається кодова база

## 3. Модулі
[[Modules/Core]] · [[Modules/Modes]] · [[Modules/Build]] · [[Modules/Floor]] · [[Modules/Ceiling]] · [[Modules/Navigation]] · [[Modules/Game]] · [[Modules/Net and Avatar]] · [[Modules/UITutorial]]

Автогенеровані каталоги файлів: `Modules/_catalog_*.md`.

## 4. Рев'ю і рефакторинг
- [[Review/Findings]] — **ранжований список вразливих місць** (почни тут)
- [[Review/Optimization candidates]] — де можна виграти кадровий бюджет
- [[Review/Refactoring roadmap]] — порядок робіт
- [[Review/Doc drift]] — де `CLAUDE.md`/README розійшлися з кодом
- [[Review/Metrics]] — цифри: розмір, fan-in/fan-out
- [[Meta/Testing and Scene Doctor]] — як запускати тести й валідатор сцени

## 5. Існуючі README у коді
Живуть у `Assets/GAME/Scripts/...` (поза сховищем, бо Unity створює `.meta` для файлів в `Assets/`). Це першоджерела для відповідних модулів:
`README_Controls.md` · `Floor/README_Floor.md` · `Ceiling/README_Ceiling.md` · `Navigation/README_Navigation.md` · `Build/Openings/README_Openings.md` · `Build/Group/README_Groups.md` · `Build/Pin/README_WallPins.md` · `Build/Physical/README_PhysicalButtons.md` · `Net/README_Multiplayer.md`

## 6. Стан на 2026-10-20
- Гілка `NavMesh`, ~249 `.cs`-файлів, ~49 тис. рядків у `Assets/GAME/Scripts`.
- Є 105 EditMode-тестів (`Assets/GAME/Tests/Editor`) і Scene Doctor; `.asmdef` немає (увесь код у `Assembly-CSharp`).
- Останній APK у репозиторії: `HomeFortress_v_0.0.300`.
