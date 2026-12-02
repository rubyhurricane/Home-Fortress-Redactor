---
tags: [module, generated]
module: Ceiling
files: 15
lines: 2949
---

# Каталог `Ceiling`

> [!info] Автогенеровано
> 15 файлів, 2949 рядків. Таблицю створено `Meta/gen_docs.py` із шапок-коментарів у коді; не редагуй руками. Опис і рішення — в [[Architecture/Modules map]].

| Файл | Рядків | Типи | Призначення (з шапки файлу) |
|---|---:|---|---|
| `Ceiling/CeilingAnchor.cs` | 137 | CeilingAnchor | One vertex of a ceiling, and what it is attached to. A ceiling is not an independent surface that happens to sit at wall height — it HANGS FROM THE WALLS. So a vertex does not store a position; it sto… |
| `Ceiling/CeilingController.cs` | 801 | CeilingController | Drives ceiling drawing and editing while InteractionMode.Ceiling is active. Modelled closely on FloorController — the same lifecycle, for the same reasons. EXCLUSIVITY IS FREE. Roughly ten systems (Bu… |
| `Ceiling/CeilingMarkers.cs` | 215 | CeilingMarkers | The pool of hoverable beads the ceiling mode puts on wall tops and on ceiling vertices. Lifted from PinController.CreateMarker, which is the system this feature was asked to |
| `Ceiling/CeilingMeshBuilder.cs` | 267 | CeilingMeshBuilder | Turns a ring of world-space contour points into a ceiling mesh. A FAN FROM THE CENTROID, NOT A CDT. The floor needed a full constrained Delaunay triangulation because a brush inserts vertices anywhere… |
| `Ceiling/CeilingPreview.cs` | 225 | CeilingPreview | The live outline of the contour being drawn, shown from the third point on. WHY THE THIRD POINT. Two points are a line — there is nothing to preview that the two beads do not already say. Three are th… |
| `Ceiling/CeilingSurface.cs` | 380 | CeilingSurface, HighlightState | ONE ceiling panel: a ring of CeilingAnchors, the Mesh built from them, and the MeshCollider the rest of the game raycasts against. Modelled on FloorLevel, minus the triangulation — see CeilingMeshBuil… |
| `Ceiling/CeilingSystem.cs` | 392 | CeilingSystem | Owns the ceiling panels: creates them, keeps the list, drives their per-frame follow, and carries them through save/load. Resolved through GameContext, like every other service here. |
| `Ceiling/Commands/CeilingVertexHeightCommand.cs` | 55 | CeilingVertexHeightCommand | One drag of one ceiling vertex, as a single undo entry. Stores the OFFSET, not the resulting world height. The offset is the player's edit; the world position is that plus wherever the wall's top happ… |
| `Ceiling/Commands/CreateCeilingCommand.cs` | 61 | CreateCeilingCommand | Drawing a ceiling panel, as a single undo entry. The panel is built by Execute rather than handed in already-made, so REDO rebuilds it from the same contour instead of needing the object kept alive. T… |
| `Ceiling/Commands/DeleteCeilingCommand.cs` | 59 | DeleteCeilingCommand | Undoable deletion of one ceiling panel. WHY IT DEACTIVATES INSTEAD OF DESTROYING — the same reasoning as DeleteBlockCommand. A panel that has been in the room a while is not just its contour: the play… |
| `Ceiling/Save/CeilingCodec.cs` | 129 | CeilingCodec | Encodes one CeilingSurface as a base64 string, for storage inside the room file. A ceiling is TINY compared to a floor — a dozen anchors of six numbers each, against a floor's thousands of vertices — … |
| `Ceiling/Save/CeilingSaveData.cs` | 34 | CeilingSaveData | The ceilings' slot in the room file. WHY NOT A SYNTHETIC BlockDefinition Same answer as the floor, for the same reasons: BlockCatalog.asset already contains a duplicate-id collision, BuildLookup logs … |
| `Ceiling/UI/ButtonCeilingAction.cs` | 54 | ButtonCeilingAction, Action | The buttons inside the ceiling panel: close the contour, or throw it away. Both are also reachable from the controller — A/X builds the mesh from the contour, and B/Y cancels it — but a menu button is… |
| `Ceiling/UI/ButtonCeilingMode.cs` | 41 | ButtonCeilingMode | Toggles ceiling mode. Attach to the "Button ROOM LAYOUT Стеля" in the main canvas prefab and leave its onClick list EMPTY — the listener is wired here in Awake, matching how every other mode button in… |
| `Ceiling/WallTopPoints.cs` | 99 | WallTopPoints | Where a WALL's TOP points are — the points a ceiling hangs from. Deliberately the same shape as WallPinPoints: pure maths over WallTag.LocalBounds, no state, no components, no spawned objects. WallPin… |
