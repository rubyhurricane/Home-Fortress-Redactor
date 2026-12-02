---
tags: [module]
module: Navigation
---

# Navigation

Каталог: [[Modules/_catalog_Navigation]]. Первинне джерело: `Scripts/Navigation/README_Navigation.md`.

> [!info] Unity NavMesh прибрано
> Спроба на `NavMeshBuilder` не витримала: Unity віддає 6 із 15 параметрів Recast, тонкі стіни (0,1 м) растеризувались нестабільно, нульової товщини панелі стелі не огороджують об'єм, а підвищення вертикальної точності кубічно дорожчає. Зараз прохідність визначають **рейкасти**, дані — розріджена сітка з числовою вартістю клітини.

## Складові
- Наземна: `NavCell` (ключ, 3 int), `NavGrid` (розріджене SoA-сховище), `NavFloodFill`, `NavSampler`, `NavPath` (A\*), `NavFlowField` (Dijkstra-карта для багатьох агентів на одну ціль), `NavigationSystem`, `NavigationController`, `NavMeshOverlay` (візуалізація).
- Повітряна (`Air/`): `AirGrid` (648 р.), `AirFloodFill`, `AirSampler`, `AirNavigationSystem`, `AirNavOverlay` (868 р.).
- `Tools/`: пензлі (`NavBrushTool`, `AirBrushTool`) + команди undo. `Save/`: `NavCodec`, `AirCodec` — версіоновані.

## Сильні сторони
- Flow field замість A\* на агента — виміряне рішення (3–5 мс на агента → 0 у стаціонарі).
- Кодеки версіонують формат і не довіряють старим даним.

## Проблеми
- Назви `NavMeshOverlay`/гілка `NavMesh`/пам'ять проєкту про `NavMeshBuilder` — застаріли після відмови від NavMesh. [[Review/Doc drift]].
- Два паралельні стеки (Nav і Air) з майже дзеркальним кодом (Grid/FloodFill/Sampler/Overlay/Codec/BrushTool/Command) — дублювання, F9.
- `NavigationController` (612 р.) читає руки як усі інші — F2.
