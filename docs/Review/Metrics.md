---
tags: [metrics, generated]
---

# Метрики коду (автогенеровано)

`fan-out` — від скількох інших файлів проєкту залежить файл; `fan-in` — скільки файлів залежать від нього (за збігом імен типів, груба оцінка).

## Розмір модулів

| Модуль | Файлів | Рядків |
|---|---:|---:|
| [[Modules/_catalog_Build\|Build]] | 112 | 18424 |
| [[Modules/_catalog_Navigation\|Navigation]] | 36 | 9261 |
| [[Modules/_catalog_Floor\|Floor]] | 24 | 8325 |
| [[Modules/_catalog_Game\|Game]] | 15 | 3341 |
| [[Modules/_catalog_Ceiling\|Ceiling]] | 15 | 2949 |
| [[Modules/_catalog_Modes\|Modes]] | 12 | 2732 |
| [[Modules/_catalog_Core\|Core]] | 18 | 2482 |
| [[Modules/_catalog_UITutorial\|UITutorial]] | 8 | 1180 |
| [[Modules/_catalog_Avatar\|Avatar]] | 4 | 987 |
| [[Modules/_catalog_Debug\|Debug]] | 3 | 294 |
| [[Modules/_catalog_Net\|Net]] | 3 | 253 |

## Найбільші файли

| Файл | Рядків | fan-out | fan-in |
|---|---:|---:|---:|
| `Floor/Geometry/EdgeInsertion.cs` | 1103 | 3 | 0 |
| `Build/Resize/ResizeController.cs` | 1101 | 30 | 6 |
| `Floor/Geometry/FloorMeshData.cs` | 1070 | 2 | 10 |
| `Floor/FloorSystem.cs` | 873 | 8 | 11 |
| `Navigation/Air/AirNavOverlay.cs` | 869 | 8 | 3 |
| `Floor/FloorController.cs` | 853 | 12 | 5 |
| `Ceiling/CeilingController.cs` | 801 | 21 | 2 |
| `Build/Physical/PhysicalButton.cs` | 713 | 7 | 5 |
| `Game/NavAgent.cs` | 705 | 9 | 3 |
| `Build/Openings/WallOpenings.cs` | 672 | 16 | 12 |
| `Navigation/Air/AirGrid.cs` | 649 | 1 | 9 |
| `Navigation/NavigationController.cs` | 613 | 18 | 10 |
| `Navigation/NavGrid.cs` | 584 | 1 | 10 |
| `Core/Editor/SceneDoctor.cs` | 582 | 0 | 0 |
| `Navigation/Editor/AirNavTestBench.cs` | 556 | 8 | 8 |
| `Modes/RoomPositioner.cs` | 540 | 8 | 1 |
| `Modes/DollhouseViewController.cs` | 532 | 7 | 6 |
| `Build/RaycastDecorHighlight.cs` | 518 | 6 | 4 |
| `Floor/Geometry/VertexInsertion.cs` | 517 | 3 | 1 |
| `Navigation/NavigationSystem.cs` | 508 | 10 | 8 |

## Найбільш залежні (fan-out)

| Файл | fan-out | Рядків |
|---|---:|---:|
| `Build/Resize/ResizeController.cs` | 30 | 1101 |
| `Modes/CancelOrDeleteController.cs` | 25 | 352 |
| `UITutorial/ControlContextResolver.cs` | 23 | 240 |
| `Ceiling/CeilingController.cs` | 21 | 801 |
| `Build/GrabHand.cs` | 20 | 439 |
| `Build/Openings/OpeningController.cs` | 20 | 360 |
| `Build/Save/RoomSaveManager.cs` | 19 | 367 |
| `Build/Group/GroupController.cs` | 18 | 444 |
| `Navigation/NavigationController.cs` | 18 | 613 |
| `Build/Parallelepiped/ParallelepipedBuilder.cs` | 17 | 502 |
| `Build/Hide/HideController.cs` | 16 | 218 |
| `Build/Openings/WallOpenings.cs` | 16 | 672 |
| `Build/Pin/PinController.cs` | 15 | 414 |
| `Modes/SelectionManipulator.cs` | 15 | 297 |
| `Build/Parallelepiped/WallBuilder.cs` | 14 | 422 |

## Найбільш використовувані (fan-in)

| Файл | fan-in |
|---|---:|
| `Core/GameContext.cs` | 85 |
| `Core/ToolModeButtonGate.cs` | 48 |
| `Core/InputGate.cs` | 40 |
| `Debug/ControllerInputListener.cs` | 40 |
| `Modes/InteractionModeManager.cs` | 34 |
| `Core/Undo/IUndoableCommand.cs` | 25 |
| `Net/XRRigReference.cs` | 25 |
| `Modes/Selectable.cs` | 22 |
| `Build/HandRay.cs` | 19 |
| `Core/IToolMode.cs` | 19 |
| `Core/Undo/UndoManager.cs` | 19 |
| `Navigation/Air/AirSampler.cs` | 17 |
| `Build/Parallelepiped/WallTag.cs` | 15 |
| `Build/Draggable.cs` | 14 |
| `Build/Parallelepiped/WallDataTag.cs` | 14 |
