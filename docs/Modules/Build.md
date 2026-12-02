---
tags: [module]
module: Build
---

# Build — найбільший модуль (112 файлів, ~18 тис. рядків)

Каталог: [[Modules/_catalog_Build]].

## Підмодулі
| Теки | Роль | Первинна документація |
|---|---|---|
| корінь | `BuildManager` (поточний блок, `IsBuilding`), `BlockCatalog/Definition`, `GrabHand`, `Draggable`, `HandRay/HandReach/HandUI/HandUIClicker/HandRaycaster`, підсвітки | — |
| `Commands/` | `PlaceBlockCommand`, `DeleteBlockCommand`, `ScaleCommand`, `MoveCommand`… | — |
| `Parallelepiped/` | `ParallelepipedBuilder`, `WallBuilder`, `WallJointRegistry/Markers`, колони | — |
| `Openings/` | вікна й двері як справжні дірки в стіні (`WallOpenings`, `HoledBoxMeshBuilder`) | `README_Openings.md` |
| `Group/` | об'єднання предметів у групу (синтезований корінь) | `README_Groups.md` |
| `Pin/` | піни на стінах | `README_WallPins.md` |
| `Physical/` | фізичні кнопки на меню, `HandHaptics` | `README_PhysicalButtons.md` |
| `Resize/` | зміна розміру стрілками (`ResizeController`, 1100 р.) | — |
| `Magnet/`, `Ortho/`, `Hide/` | магніт, ортогональні осі, приховування | — |
| `Save/` | `RoomSaveManager`, `RoomData` | [[Architecture/Save and load]] |
| `Editor/` | `ApkBuilder`, налаштувальні інструменти | CLAUDE.md |

## Що працює добре
- Дірки у стінах як справжній меш із T-стиком, без CSG (пам'ять «Wall openings»).
- Команди/Undo охоплюють основні дії.
- Групи, піни, магніт — окремі підтеки з власним README.

## Проблеми
- Занадто широкий: будівництво, хапання, UI руки, збереження, редактор-інструменти в одному модулі й **одному namespace-дереві** `VRMP.Build.*`.
- `ResizeController` (1100 р., fan-out 30, `Update`=79 р., `UpdateDrag`=144 р.), `GrabHand` (fan-out 20), `OpeningController` (20), `GroupController` (18) — кандидати на розбиття.
- `HandUIClicker` — повне сканування сцени щокадру. [[Review/Findings]] F1.
- `WorldPivot` фізично в `Core`, логічно тут.
- Шар введення (`HandRay`, `HandReach`, `HandUI`) живе тут, хоча його читають усі модулі.
