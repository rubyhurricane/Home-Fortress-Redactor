---
tags: [module]
module: Ceiling
---

# Ceiling

Каталог: [[Modules/_catalog_Ceiling]]. Первинне джерело: `Scripts/Ceiling/README_Ceiling.md`.

## Ідея
Стеля — полотно, **підвішене до верхів стін**: кожна вершина пам'ятає, за який верх якої стіни (за `uid`) вона тримається, і щокадру питає стіну, де та зараз (`LateUpdate`). Тому рух/поворот/зміна висоти стіни веде стелю. Меш будується одразу в два боки (нульова товщина).

## Складові
`CeilingSystem` (дані) · `CeilingSurface` · `CeilingController` (800 р., `Update` ~99 р.) · `CeilingMeshBuilder` · `CeilingAnchor` · `WallTopPoints` · `CeilingMarkers/Preview` · `Commands/` · `Save/` · `UI/`.

## Залежності
Ceiling → Build (7), Modes (8): залежить від стін. Збереження: відновлюється **останньою**, бо висить на зварених стінах — [[Architecture/Save and load]].

## Проблеми
- `LateUpdate`-опитування стін для всіх панелей — вартість росте з кількістю вершин (README декларує «ціну кадру», але на пристрої не профайлилось тут — перевірити).
- `CeilingController` дублює шаблон «знайти слухача руки» — F2.
