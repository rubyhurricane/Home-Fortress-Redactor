---
tags: [module, generated]
module: Floor
files: 24
lines: 8325
---

# Каталог `Floor`

> [!info] Автогенеровано
> 24 файлів, 8325 рядків. Таблицю створено `Meta/gen_docs.py` із шапок-коментарів у коді; не редагуй руками. Опис і рішення — в [[Architecture/Modules map]].

| Файл | Рядків | Типи | Призначення (з шапки файлу) |
|---|---:|---|---|
| `Floor/Commands/FloorHeightCommand.cs` | 73 | FloorHeightCommand | One brush stroke, as a single undo entry. Stores only the vertices the stroke touched, with their heights before and after. A stroke is bounded in space, so this is a few hundred bytes even for a |
| `Floor/Commands/FloorPlaceCommand.cs` | 101 | FloorPlaceCommand | One two-handed positioning gesture, as a single undo entry. STORES A POSE, NOT VERTICES. The gesture is a rigid motion — a yaw about a vertical line, plus a translation — so however many thousand vert… |
| `Floor/Commands/FloorVoidCommand.cs` | 78 | FloorVoidCommand | One void stroke, as a single undo entry. Cheap, unlike FloorCutCommand: marking a triangle as a hole does not touch topology, so undo is just flipping the flags back. No snapshot, no budget, no |
| `Floor/Editor/FloorBrushShaderGUI.cs` | 239 | FloorBrushShaderGUI, FloorExpandable | Material inspector for VRMP/FloorBrush. Same reasoning as LitRadialShaderGUI, and the same trap: pointing CustomEditor at URP's own LitShader GUI looks correct and silently hides every brush property, |
| `Floor/FloorBrushHighlight.cs` | 163 | FloorBrushHighlight | Publishes the floor tool's position and radius to the shader globals VRMPFloorBrushMask.hlsl reads, and drives the wireframe overlay on each level. GLOBALS, NOT PER-MATERIAL. Every level shares one ma… |
| `Floor/FloorController.cs` | 853 | FloorTool, FloorController | Drives floor sculpting while InteractionMode.Floor is active. Modelled closely on RoomPositioner — the same lifecycle, for the same reasons. EXCLUSIVITY IS FREE. Roughly ten systems (BuildManager, Gra… |
| `Floor/FloorLevel.cs` | 409 | FloorLevel | One storey of the floor: owns a FloorMeshData, the Mesh generated from it, and the MeshCollider the rest of the game raycasts against. ⚠ THE SAME RULE AS WallOpenings: only ever assign MeshFilter.shar… |
| `Floor/FloorSystem.cs` | 873 | FloorSystem | Owns the storeys and says which one is being edited. Resolved through GameContext, like every other service here. Levels live under WorldPivot.Root — mandatory, not tidiness. A floor outside |
| `Floor/FloorWireOverlay.cs` | 256 | FloorWireOverlay | The wireframe overlay for one FloorLevel: a child object carrying a line mesh of the level's real triangulation. A CHILD OBJECT, NOT A SECOND MATERIAL ON THE LEVEL. A second submesh on the level's own… |
| `Floor/Geometry/EdgeInsertion.cs` | 1103 | EdgeInsertion, CutResult | The knife core: force a straight edge (a -> b) to exist in the triangulation and mark it constrained, so FloorMeshBuilder shades a hard crease across it. WHY CAVITY RETRIANGULATION AND NOT EDGE FLIPPI… |
| `Floor/Geometry/FloorMeshBuilder.cs` | 485 | FloorMeshBuilder | Turns a FloorMeshData into a renderable Unity Mesh. SHARP EDGES ARE MADE HERE, NOT IN THE CDT. The triangulation stores each position exactly once — line editing, snapping |
| `Floor/Geometry/FloorMeshData.cs` | 1070 | FloorVertexFlags, FloorTriFlags, FloorMeshData | The floor's topological truth: a triangulation of the XZ plane with a height carried per vertex. Every tool mutates this; FloorMeshBuilder reads it to produce a renderable Mesh. |
| `Floor/Geometry/FloorWireBuilder.cs` | 323 | FloorWireBuilder | Builds the wireframe overlay: the REAL triangulation edges and vertices, as line geometry drawn over the surface. WHY A SEPARATE MESH RATHER THAN A SHADER EFFECT ON THE SURFACE |
| `Floor/Geometry/GeoPredicates.cs` | 237 | GeoPredicates | The geometric decisions every other file in Floor/Geometry defers to: which side of a line a point is on, whether a point is inside a circumcircle, and where two segments cross. Pure maths — no Unity … |
| `Floor/Geometry/PointLocation.cs` | 232 | PointLocation, Proximity | "Which triangle is under this world point, and how high is the floor there?" Straight-walk (Lawson) location, seeded from the caller's last result. The brush moves continuously, so a cached seed makes… |
| `Floor/Geometry/VertexInsertion.cs` | 517 | VertexInsertion | Adding a vertex to the triangulation: either inside a triangle (split into 3) or on an edge (split the two triangles either side into 2 each), followed by Delaunay restoration that flips outward from … |
| `Floor/Save/FloorCodec.cs` | 250 | FloorCodec | Encodes one FloorLevel's triangulation as a base64 string, for storage inside a BlockParam value. WHY NOT NESTED JsonUtility, WHICH IS WHAT WallDataTag DOES A wall carries a handful of OpeningRects; a… |
| `Floor/Save/FloorSaveData.cs` | 40 | FloorSaveData | The floor's slot in the room file, and the glue that reads and writes it. WHY NOT A SYNTHETIC BlockDefinition + FloorDataTag The plan's first sketch was to give the floor a catalog entry with Id |
| `Floor/Tools/FloorBrushTool.cs` | 283 | FloorBrushTool | Raises, lowers and terraces the floor under the tool hand. GRIP AND PULL. Squeeze the grip over the floor, then move the hand up or down: the ground under the disc follows the hand's height, 1:1 at th… |
| `Floor/Tools/FloorPlaceTool.cs` | 272 | FloorPlaceTool | Two-handed positioning of ONE storey, mirroring RoomPositioner's free-placement grab — the gesture the player already knows from moving the whole room. WHY THIS IS NOT A TOOL ON THE PANEL. Every other… |
| `Floor/Tools/FloorVoidTool.cs` | 341 | FloorVoidTool | Cuts holes in the floor — the basement tool. MARKS TRIANGLES DEAD, DOES NOT REMOVE THEM. Removal would need id compaction (breaking every stored triangle reference) or free-list churn on a per-frame |
| `Floor/UI/ButtonFloorMode.cs` | 41 | ButtonFloorMode | Toggles floor-sculpting mode. Attach to the existing "Button ROOM LAYOUT Підлога" in the main canvas prefab and leave its onClick list EMPTY — the listener is wired here in Awake, matching how every o… |
| `Floor/UI/ButtonFloorStorey.cs` | 55 | ButtonFloorStorey, Action | Adds a storey under the player, or steps which one is being edited. ONE "ADD" BUTTON, NOT TWO. "Above" and "below" describe the STACK, which the player cannot see; they can see themselves. The slab no… |
| `Floor/UI/ButtonFloorTool.cs` | 31 | ButtonFloorTool | ButtonFloorTool.cs / ButtonFloorStorey.cs The floor mode's own panel buttons. Same self-wiring + InputGate discipline as ButtonFloorMode. |
