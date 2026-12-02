---
tags: [module, generated]
module: Navigation
files: 36
lines: 9261
---

# Каталог `Navigation`

> [!info] Автогенеровано
> 36 файлів, 9261 рядків. Таблицю створено `Meta/gen_docs.py` із шапок-коментарів у коді; не редагуй руками. Опис і рішення — в [[Architecture/Modules map]].

| Файл | Рядків | Типи | Призначення (з шапки файлу) |
|---|---:|---|---|
| `Navigation/Air/AirFloodFill.cs` | 274 | AirFloodFill, Status | Grows the flying grid outward from the player, a slice of work per frame. NavFloodFill's design — budgeted, resumable, cancellable, additive, no InputGate hold — for the same |
| `Navigation/Air/AirGrid.cs` | 649 | AirGrid | The flying-navigation data: XZ columns of free air, each node a vertical gap [floor, ceiling], with a passage band stored on every link to a neighbour. WHY COLUMNS, NOT VOXELS |
| `Navigation/Air/AirNavDiagnostics.cs` | 82 | AirNavDiagnostics, Entry | Names what cut a flying link, in the device log. WHY: "two patches of air grid on the same flat floor do not connect" was reported from the headset with nothing in the log to say why. The probe that r… |
| `Navigation/Air/AirNavigationSystem.cs` | 268 | AirNavigationSystem | Owns the FLYING grid. The air twin of NavigationSystem: resolved through GameContext, outlives the navigation mode, saved into the room file, read by flyers during play. IT ADDS ITSELF. NavigationSyst… |
| `Navigation/Air/AirNavOverlay.cs` | 869 | AirNavOverlay, PointData, LinkData | Draws the flying grid. Same technique as NavMeshOverlay — procedural instancing from a GraphicsBuffer, re-uploaded only when AirGrid.Version moves — and the SAME TWO SHADERS |
| `Navigation/Air/AirPointFlags.cs` | 33 | AirPointFlags | Per-node state of the flying grid that is not a number. Same rules as NavPointFlags: a byte, cost lives on the grid as a float, and Passable is derived and never saved. |
| `Navigation/Air/AirSampler.cs` | 349 | AirSampler, Settings, Gap | THE ONLY PLACE THE FLYING GRID QUERIES PHYSICS. Two questions, both answered here so the fill and the brush cannot disagree about them: SampleColumn — which vertical gaps of free air does this XZ colu… |
| `Navigation/Editor/AirNavTestBench.cs` | 556 | AirNavTestBench, Opening, Materials | Tools ▸ VRMP ▸ Air Nav Test Bench — a repeatable bake test for the flying grid, with pictures. One click: enter Play Mode, build a test ground far from the room, run the SAME |
| `Navigation/Editor/NavShaderRegistrar.cs` | 113 | NavShaderRegistrar | Keeps the navigation shaders in Graphics ▸ Always Included Shaders. WHY THIS EXISTS RATHER THAN A LINE IN A README. The navigation shaders are found by Shader.Find at runtime and referenced by nothing |
| `Navigation/NavBrushHighlight.cs` | 283 | NavBrushHighlight | Publishes where the navigation brush is and how big it is, as shader globals. ⚠ WITHOUT THIS THE BRUSH RADIUS IS INVISIBLE, and that is the bug it was written for. NavPoints.shader and NavLinks.shader… |
| `Navigation/NavCell.cs` | 101 |  | The key of one navigation point: integer grid indices, not metres. THREE INTS, NOT A PACKED LONG. Packing (x,y,z) into a single long is the usual trick and it is wrong here. The room |
| `Navigation/NavFloodFill.cs` | 255 | NavFloodFill, Status | Grows the navigation grid outward from under the player, a slice of work per frame. INCREMENTAL, AND THAT IS THE WHOLE DESIGN. The previous generation ran in one blocking call, overran the input gate'… |
| `Navigation/NavFlowField.cs` | 487 | NavFlowField | Distance-to-goal for EVERY point in the grid, computed once and read by every agent. WHY THIS REPLACES PER-AGENT A* A* costs the same for each agent that asks. On an open 20x20 m room at 0.10 m cells … |
| `Navigation/NavGrid.cs` | 584 | NavGrid | The navigation data: a sparse set of points, keyed by grid cell, each carrying a real height, a traversal cost and a few flags. WHY THIS EXISTS AT ALL Unity's bake decided walkability by voxelising th… |
| `Navigation/NavigationController.cs` | 613 | NavigationController | Drives navigation mode while InteractionMode.Navigation is active. Modelled on FloorController — the same lifecycle, for the same reasons. EXCLUSIVITY IS FREE. Roughly ten systems (BuildManager, GrabH… |
| `Navigation/NavigationSystem.cs` | 508 | NavigationSystem | Owns the navigation grid. Resolved through GameContext like every other service here. THIS NO LONGER USES UNITY'S NAVMESH AT ALL, and that is the point of the rewrite. The previous version baked a Uni… |
| `Navigation/NavLayer.cs` | 13 | NavLayer | Which grid navigation mode is editing: the ground one walkers use, or the flying one. Serialized as an int into button prefabs, so APPEND ONLY. |
| `Navigation/NavMeshOverlay.cs` | 416 | NavMeshOverlay, PointData, LinkData | Draws the navigation grid: one instanced quad per point, in a single draw call. ⚠ THE CLASS NAME IS HISTORICAL. It used to draw Unity's baked NavMesh; it now draws this project's own NavGrid, and noth… |
| `Navigation/NavPath.cs` | 449 | NavPath | A* over NavGrid, returning a list of world points to walk. ⚠ CURRENTLY UNUSED BY THE GAME, AND KEPT ON PURPOSE. NavAgent moved to a shared flow field (NavFlowField) because every mob walks to the |
| `Navigation/NavPointFlags.cs` | 45 | NavPointFlags | Per-point state that is not a number. A [Flags] byte rather than several bools: the grid holds hundreds of thousands of points in parallel arrays, and one byte per point against three is 400 KB saved … |
| `Navigation/NavRayDebugDraw.cs` | 274 | NavRayDebugDraw, Outcome, Entry | Shows the rays the navigation system is casting right now, as coloured line segments. A RING BUFFER OF THE LAST FEW, NOT ALL OF THEM. The fill casts on the order of a thousand rays a frame and the bru… |
| `Navigation/NavSampler.cs` | 327 | NavSampler, Sample, Settings | One column of downward rays at an XZ position, returning every surface something could stand on. THE ONLY PLACE IN THE NAVIGATION SYSTEM THAT RAYCASTS. Concentrating it here is not tidiness. The tests… |
| `Navigation/Save/AirCodec.cs` | 205 | AirCodec, StoredLink | Encodes the flying grid to base64 and back. NavCodec's rules apply unchanged — magic versioned, decoded into a fresh grid and only then copied in, Passable never stored. LINKS ARE STORED, unlike passa… |
| `Navigation/Save/AirNavSaveData.cs` | 17 | AirNavSaveData | The flying grid in the room file. One base64 blob plus the volume it was filled in — the volume's top is "the sky", and a brush stroke after loading has to agree with it. |
| `Navigation/Save/NavCodec.cs` | 173 | NavCodec | Encodes the navigation grid to a base64 blob and back. Modelled on FloorCodec, with the same rules — they are what make a save format survivable. MAGIC-VERSIONED. The header is checked before anything… |
| `Navigation/Save/NavSaveData.cs` | 21 | NavSaveData | The navigation grid's slot in the room file. One base64 string, exactly like FloorSaveData's per-storey blobs, and for the same reason: base64's alphabet is already JSON-safe, so it passes through Jso… |
| `Navigation/Tools/AirBrushTool.cs` | 336 | AirBrushTool | Paints the flying grid under the hand: trigger writes, grip erases. NavBrushTool's stroke state machine (read its header for the non-edge start test and the resumable scan), applied to air gaps instea… |
| `Navigation/Tools/AirPaintCommand.cs` | 177 | AirLinkState, AirNodeState, AirPaintCommand | One stroke of the flying-grid brush, undone and redone as a unit. NavPaintCommand's contract — Record not Execute, lazy "before" snapshot — plus links. A NODE'S STATE INCLUDES ALL ITS LINKS — as many … |
| `Navigation/Tools/NavBrushTool.cs` | 309 | NavBrushTool | Paints navigation points under the hand: trigger writes, grip erases. THE STROKE STATE LIVES HERE, NOT IN THE CONTROLLER. The controller passes raw held booleans every frame and this decides what a st… |
| `Navigation/Tools/NavPaintCommand.cs` | 114 | NavPaintCommand | One brush stroke, undone and redone as a unit. ONE STROKE = ONE UNDO ENTRY, and it goes through UndoManager.Record rather than Execute: by the time the stroke ends the points are already painted, so E… |
| `Navigation/Tools/NavTool.cs` | 27 | NavTool | Which brush the trigger drives. Not an InteractionMode (these are not exclusive interaction contexts) and not a ToolModeId (those combine freely; these are mutually exclusive) — an enum owned by the |
| `Navigation/UI/ButtonNavigationAction.cs` | 69 | ButtonNavigationAction, Action | The buttons inside the navigation panel. One class with a serialized enum rather than one class per action, matching ButtonFloorTool and ButtonCeilingAction. The enum is serialized as an int into the |
| `Navigation/UI/ButtonNavigationMode.cs` | 41 | ButtonNavigationMode | Toggles navigation mode. Attach to the "Button ROOM LAYOUT Навігація" in the main canvas prefab and leave its onClick list EMPTY — the listener is wired here in Awake, matching how every other mode bu… |
| `Navigation/UI/ButtonNavLayer.cs` | 41 | ButtonNavLayer | Switches navigation mode between the ground grid and the flying grid. Every other panel button (bake, clear, show/hide, the two brushes) then acts on the chosen grid. Same self-wiring as ButtonNavTool… |
| `Navigation/UI/ButtonNavTool.cs` | 39 | ButtonNavTool | Selects one navigation brush. Set the tool in the inspector. A clone of ButtonFloorTool, deliberately: same self-wiring in Awake, same InputGate discipline, same "leave the onClick list EMPTY" rule. T… |
| `Navigation/UI/NavigationStatusView.cs` | 144 | NavigationStatusView | Writes what the navigation system is doing into a TMP_Text in the panel. Optional: the mode works without it, and the same numbers go to the log. IT EXISTS BECAUSE THE LOG IS NOT READABLE IN A HEADSET… |
