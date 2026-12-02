# Home Fortress — MR-редактор кімнати

> Mixed-reality room editor for Meta Quest and PICO. One APK, both headsets.

**Home Fortress** — гра в доповненій реальності на двох гравців: у кожного свій нексус
у реальному будинку, мета — знищити нексус суперника мобами або власноруч і захистити свій.

Цей репозиторій — **перший етап: редактор середовища**. У шоломі ти відтворюєш свою
справжню квартиру чи будинок — стіни, підлогу, стелю, вікна, двері, меблі — і вона стає
ігровим полем, по якому ходять і літають моби.

> **Статус:** робоча збірка, основний цикл «побудуй кімнату» працює на пристрої.
> Це ще не готова гра: багато не зроблено, є відомі баги. Поточна збірка — `v0.0.380`.

## Можливості редактора

- **Стіни** з вікнами й дверима як справжніми отворами в меші.
- **Меблі**: тумба, стіл на одній ніжці, стіл на чотирьох, стовбур, ящик, чашка; також відеоплеєр.
- **Підлога** з кількома рівнями, сходами й похилими ділянками; **багатоповерховість**.
- **Стеля**, яка тримається верхів стін, різна висота стелі.
- **Позиціонування будинку** по реальному: тягнеш усю хату двома руками й фіксуєш точки.
- **Інструменти**: орто, магніт, піни, зміна розміру, групи, клонування, ховання об'єктів.
- **Undo / redo** для всіх змін, автозбереження, 120 слотів збережень.
- **Режим перегляду будинку** (ляльковий будиночок) — уся кімната зменшеною моделлю.
- **Навігаційні сітки** для наземних і літаючих мобів, власний A* на робочому потоці.
- **Мультиплеєр** (Photon Fusion 2, Shared Mode): синхронізуються аватари — голова й руки.
  Сама кімната поки не синхронізується.
- **Лівша / правша**: інтерфейс перемикається на іншу руку.

Усі кнопки описано в [`README_Controls.md`](VRMP/VRMP/Assets/GAME/Scripts/README_Controls.md).

## Технології

| | |
|---|---|
| Рушій | Unity **6000.0.67f1** (Unity 6 LTS), URP 17 (Forward), Linear |
| XR | OpenXR + XR Interaction Toolkit **3.0.10**, AR Foundation 6.5 |
| Пристрої | Meta Quest і PICO 4 — **один APK** (Android, API 32+, Vulkan) |
| Мережа | Photon Fusion 2, Shared Mode |

Passthrough налаштовано через AR Foundation, власної абстракції під вендорів немає.

## Структура

```
VR_BASE_GAME/            корінь репозиторію
├─ docs/                 Obsidian-сховище: архітектура, модулі, рев'ю, SETUP.md
└─ VRMP/
   ├─ Tools/Blender/     допоміжні скрипти Blender
   └─ VRMP/              ← проєкт Unity (відкривати цю теку)
```

Код гри — `VRMP/VRMP/Assets/GAME/Scripts/` (Core, Modes, Build, Floor, Ceiling,
Navigation, Game, Net, Avatar, UITutorial).

## Як запустити

> **Сторонніх SDK у репозиторії немає.** PICO OpenXR Plugin (з нашим патчем) і Photon Fusion 2
> кожен ставить собі сам. Покрокова інструкція: **[`docs/SETUP.md`](docs/SETUP.md)**.

1. Відкрити `VRMP/VRMP` в Unity **6000.0.67f1** (саме цій версії, щоб не було апгрейду).
2. Поставити PICO OpenXR Plugin і Photon Fusion 2 за [`docs/SETUP.md`](docs/SETUP.md).
3. Сцена — `Assets/GAME/1_Game.unity`.
4. Збірка: `File ▸ Build Settings` (Android) або з командного рядка через
   `VRMP.Build.EditorTools.ApkBuilder.BuildAndroid`. Встановлення: `adb install -r <apk>`.
   Готові APK — у GitHub Releases.

## Документація

- [`docs/SETUP.md`](docs/SETUP.md) — встановлення SDK, патч PICO, налаштування OpenXR, збірка.
- [`docs/PICO_PATCHES.md`](docs/PICO_PATCHES.md) — що саме і навіщо змінено в PICO OpenXR Plugin.
- [`docs/Home.md`](docs/Home.md) — карта проєкту (Obsidian-сховище).
- README модулів лежать поруч із кодом у `Assets/GAME/Scripts/…`.

## Ліцензія

Copyright © 2026 Ruby Hurricane.

Код і власні ассети проєкту поширюються за ліцензією
**GNU General Public License v3.0**: див. [`LICENSE`](LICENSE).
Можна використовувати, змінювати й поширювати, але похідні проєкти теж мають бути
відкритими під GPL-3.0.

**Виняток для закритих SDK (§7 GPL):** гру можна збирати й поширювати разом із Unity,
Photon Fusion, PICO і Meta SDK, не відкриваючи їхнього коду. Див.
[`LINKING_EXCEPTION.md`](LINKING_EXCEPTION.md).

Сторонні компоненти мають власні ліцензії, і GPL на них не поширюється:

- **Unity** і пакети Unity (URP, OpenXR, AR Foundation, XR Interaction Toolkit, TextMesh Pro):
  умови Unity / Unity Companion License;
- **Photon Fusion 2** і **PICO OpenXR Plugin**: у репозиторії їх немає, кожен ставить
  сам (див. [`docs/SETUP.md`](docs/SETUP.md)), на умовах їхніх власників;
- шрифти **Liberation Sans** і **Noto Emoji**: SIL Open Font License 1.1
  (тексти ліцензій лежать поруч зі шрифтами).
