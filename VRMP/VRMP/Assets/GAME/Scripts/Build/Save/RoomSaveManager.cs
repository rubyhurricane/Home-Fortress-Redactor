// RoomSaveManager.cs
// Turns the room into a RoomData and back. It touches no files: SaveSession decides when
// and into which slot, SaveSlotStore writes the bytes.
//
// Captures: placed blocks (id + pose + future params), the floor, ceiling and navigation.
// Load clears existing placed blocks and rebuilds from the catalog by block id.
// ResetToBlank clears the room back to the scene's authored floor — a new room.

using System.Collections.Generic;
using UnityEngine;

namespace VRMP.Build.Save
{
    public class RoomSaveManager : MonoBehaviour
    {
        [Header("References")]
        [Tooltip("Catalog used to resolve block ids back to prefabs on load.")]
        [SerializeField] private BlockCatalog _catalog;
        [Tooltip("The movable floor whose height is saved/restored.")]
        [SerializeField] private DraggableFloor _floor;
        [Tooltip("Parent for spawned blocks on load (optional).")]
        [SerializeField] private Transform _blocksParent;

        // The scene's authored floor, as it stood before anything was edited. A new room
        // starts from it. Captured in Start because FloorSystem.ApplySave(null) leaves the
        // floor exactly as it is — there is no other way back to the authored one once a
        // loaded room has replaced it. The game starts in the start menu, so nothing can
        // have been edited yet when Start runs.
        private VRMP.Floor.Save.FloorSaveData _blankFloor;

        // ------------------------ Register -----------------
        private void OnEnable()  => VRMP.Core.GameContext.Register(this);
        private void OnDisable() => VRMP.Core.GameContext.Unregister(this);

        private void Start()
        {
            _blankFloor = VRMP.Core.GameContext.Get<VRMP.Floor.FloorSystem>()?.CaptureSave();
            if (_blankFloor == null || _blankFloor.levels.Count == 0)
                Debug.LogWarning("[VRMP] RoomSaveManager: no authored floor to start new rooms from.");
        }

        /// <summary>Placed blocks in the room right now (active only, like Capture).</summary>
        public static int CountBlocks() =>
            FindObjectsByType<PlacedBlockTag>(FindObjectsSortMode.None).Length;

        // ---- Capture ----
        /// <summary>The room as data, or null where it cannot be captured right now.</summary>
        public RoomData Capture()
        {
            // The pivot is a shrunk, moved model in the dollhouse view: floor height,
            // ceiling and nav data are written in world space and would be saved wrong.
            if (VRMP.Modes.DollhouseViewController.IsActive)
            {
                Debug.Log("[VRMP] Save ignored: leave the dollhouse view first.");
                return null;
            }

            var data = new RoomData();

            if (_floor != null)
                data.floorHeight = _floor.transform.position.y;

            // The sculpted floor, if there is one. Captured before the blocks so the
            // written file reads floor-then-blocks, matching the order Load needs.
            data.floor = VRMP.Core.GameContext.Get<VRMP.Floor.FloorSystem>()?.CaptureSave();

            // The ceiling panels. Order in the file does not matter here the way it does
            // for the floor — Load restores ceilings last regardless, because they hang
            // off walls that have to exist and be welded first.
            data.ceiling = VRMP.Core.GameContext.Get<VRMP.Ceiling.CeilingSystem>()?.CaptureSave();
            data.nav = VRMP.Core.GameContext.Get<VRMP.Navigation.NavigationSystem>()?.CaptureSave();
            data.air = VRMP.Core.GameContext.Get<VRMP.Navigation.AirNavigationSystem>()?.CaptureSave();

            // Store poses LOCAL to the world pivot so they restore correctly no matter
            // where the room has been moved/rotated.
            var pivot = VRMP.Build.WorldPivot.Root;

            // Active only, deliberately: a block deleted with the cancel/delete button is
            // deactivated rather than destroyed (so undo can restore it), and a deleted
            // block must not come back through a save.
            foreach (var tag in FindObjectsByType<PlacedBlockTag>(FindObjectsSortMode.None))
            {
                Vector3 pos = pivot != null ? pivot.InverseTransformPoint(tag.transform.position)
                                            : tag.transform.position;
                Quaternion rot = pivot != null ? Quaternion.Inverse(pivot.rotation) * tag.transform.rotation
                                               : tag.transform.rotation;
                var entry = new PlacedBlock
                {
                    blockId = tag.BlockId,
                    position = pos,
                    rotation = rot,
                    scale = ScaleRelativeToPivot(tag.transform, pivot),
                };
                tag.CollectParameters(entry.parameters);
                data.blocks.Add(entry);
            }

            return data;
        }

        /// <summary>
        /// The block's scale expressed relative to the world pivot.
        ///
        /// localScale is relative to the block's PARENT. For a block parented straight to
        /// the pivot that IS pivot-relative, which is why this used to be a bare read. A
        /// GROUP MEMBER's parent is its group root, so its localScale is relative to the
        /// root instead — saving it raw would drop the group's own scale on load, since
        /// the root is rebuilt at unit scale from the members' restored poses.
        ///
        /// Written as a conversion rather than by redefining the field, so saves written
        /// before groups existed still load to exactly the same geometry.
        ///
        /// Exact only while the intermediate parents are axis-aligned with the child — a
        /// member rotated under a NON-uniformly scaled root is a shear that no Vector3 can
        /// hold. That is why a group is resized uniformly only; see the group branch in
        /// ResizeController.UpdateDrag. Under a uniform root scale this is exact for any
        /// member rotation.
        /// </summary>
        private static Vector3 ScaleRelativeToPivot(Transform t, Transform pivot)
        {
            Vector3 scale = t.localScale;

            for (var p = t.parent; p != null && p != pivot; p = p.parent)
            {
                Vector3 ps = p.localScale;
                scale = new Vector3(scale.x * ps.x, scale.y * ps.y, scale.z * ps.z);
            }

            return scale;
        }

        // ---- New room ----
        /// <summary>Clear everything back to the authored floor: the start of a new room.</summary>
        public bool ResetToBlank()
        {
            if (VRMP.Modes.DollhouseViewController.IsActive)
            {
                Debug.Log("[VRMP] New room ignored: leave the dollhouse view first.");
                return false;
            }

            ClearExistingBlocks();
            VRMP.Core.GameContext.Get<VRMP.Floor.FloorSystem>()?.ApplySave(_blankFloor);
            Physics.SyncTransforms();
            return true;
        }

        // ---- Load ----
        public bool Load(RoomData data)
        {
            // Loading rebuilds in world space (floor-seated walls, ceilings, nav) — under a
            // shrunk pivot it would land in the wrong frame and then be "restored" with it.
            if (VRMP.Modes.DollhouseViewController.IsActive)
            {
                Debug.Log("[VRMP] Load ignored: leave the dollhouse view first.");
                return false;
            }

            if (data == null) { Debug.LogError("[VRMP] Load: no room data."); return false; }

            // A ROOM FROM A NEWER BUILD IS REFUSED WHOLE, and before anything is cleared.
            // Read as this version's layout it would come back partly — sections this
            // build cannot decode simply missing — and the next autosave would then write
            // that partial room over the real one. Refusing keeps both the room on screen
            // and the file on disk intact. Older versions need no migration yet: none has
            // been bumped (see RoomData.version); when one is, migrate here.
            if (data.version > RoomData.CurrentVersion)
            {
                Debug.LogError($"[VRMP] Load: this room was saved by a newer build (room format " +
                               $"{data.version}, this build reads up to {RoomData.CurrentVersion}). " +
                               "Refusing to open it rather than load it partly.");
                return false;
            }

            ClearExistingBlocks();

            if (_floor != null)
            {
                var p = _floor.transform.position;
                _floor.transform.position = new Vector3(p.x, data.floorHeight, p.z);
            }

            // Restore the sculpted floor BEFORE spawning blocks: walls are seated by
            // downward raycasts, so they need the ground they will stand on to already
            // be there. A null payload (a save from before the floor existed) leaves
            // the scene's authored floor untouched.
            VRMP.Core.GameContext.Get<VRMP.Floor.FloorSystem>()?.ApplySave(data.floor);

            var lookup = BuildLookup();
            int spawned = 0;
            foreach (var b in data.blocks)
            {
                if (!lookup.TryGetValue(b.blockId, out var def) || def.Prefab == null)
                {
                    Debug.LogWarning($"[VRMP] Load: unknown block id '{b.blockId}', skipped.");
                    continue;
                }

                // Parent under the world pivot; poses were saved LOCAL to it.
                var parent = _blocksParent != null ? _blocksParent : VRMP.Build.WorldPivot.Root;
                var go = Instantiate(def.Prefab, parent);
                go.transform.localPosition = b.position;
                go.transform.localRotation = b.rotation;
                // Zero/absent scale would make the block invisible; old saves have no
                // scale field at all, so JsonUtility leaves it at the field default.
                if (b.scale.sqrMagnitude > 1e-8f)
                    go.transform.localScale = b.scale;

                // REBUILD THE WALL BEHAVIOUR FIRST.
                //
                // The wall prefab is the plain shared cube; WallTag / DraggableWall /
                // WallOpenings are all added at runtime by WallBuilder when a wall is
                // placed. Loading only instantiated the prefab, so a loaded wall stopped
                // being a wall: no height edit, no floor anchoring, cube UVs — and above
                // all no joint propagation, since the solver rides DraggableWall.UpdateDrag.
                // That is why a restored chain did nothing even with JointA/JointB intact.
                //
                // Driven by the CATALOG flag, not by the saved parameters: a wall with no
                // openings and no joints writes no parameters at all, and it still has to
                // come back as a wall.
                bool isWall = def.IsWall;
                if (isWall) VRMP.Build.Parallelepiped.WallBuilder.MakeWall(go);

                // The same for the other runtime-built kinds, for the same reason: the
                // prefab is the plain cube, so floor anchoring (cabinets, tables, trunks)
                // and the generated shape (tables, cylinders) only exist if they are
                // rebuilt here. Catalog-driven, like walls. Shape before tag: the tag's
                // ApplyParameters writes the leg parameter into the ShapeMesh.
                if (def.IsColumn && !isWall)
                    DraggableGrounded.Ensure(go, DraggableGrounded.DefaultFloorMask);
                if (def.Shape != BlockShape.Box)
                    VRMP.Build.Shapes.ShapeMesh.Make(go, def.Shape, 0f, collider: true);
                bool isTable = VRMP.Build.Shapes.TableBuilder.IsTable(def.Shape);

                // Tables saved before BoxBuildState.Rotation kept local Y up came back
                // legs up. The root's pivot is the box centre and the box is symmetric, so
                // half a turn about its own forward axis rights it in place.
                if (isTable && go.transform.up.y < 0f)
                    go.transform.Rotate(0f, 0f, 180f, Space.Self);

                // UPGRADE THE TAG BEFORE RESTORING PARAMETERS.
                // The prefab already carries a plain PlacedBlockTag, so GetComponent
                // always finds one and the AddComponent below never ran — which meant
                // ApplyParameters landed on the empty base method and every saved opening
                // was silently thrown away on load. Anything whose parameters need a
                // richer tag has to get that tag first.
                //
                // Every wall gets the WallDataTag, not just one whose save mentions a
                // joint: it is the tag that HOLDS WallUid/JointA/JointB, so a wall left
                // with a plain PlacedBlockTag could never be joined to anything after the
                // load either.
                PlacedBlockTag tag =
                    isWall || VRMP.Build.Parallelepiped.WallDataTag.NeedsTag(b.parameters)
                        ? VRMP.Build.Parallelepiped.WallDataTag.Ensure(go)
                    : isTable
                        ? VRMP.Build.Shapes.ShapeDataTag.Ensure(go)
                        : go.GetComponent<PlacedBlockTag>();

                // Ensure's Destroy of the old tag is deferred to end of frame, so taking
                // the tag it returns (rather than re-querying) is what makes this correct.
                if (tag == null) tag = go.AddComponent<PlacedBlockTag>();
                tag.BlockId = b.blockId;
                tag.ApplyParameters(b.parameters);

                // A wall restored without a saved uid (built before uids existed, or never
                // joined) still needs one, or joining it after the load would key off 0.
                if (tag is VRMP.Build.Parallelepiped.WallDataTag wallData &&
                    wallData.WallUid == 0)
                    wallData.WallUid = VRMP.Build.Parallelepiped.WallJointRegistry.NewWallUid();

                spawned++;
            }

            // The floor's own collider must exist BEFORE the weld below, for the same
            // reason the sync does: WeldAll re-seats walls with downward raycasts, and
            // a floor that has not been rebuilt yet leaves every wall in the room
            // floating. FloorDataTag.ApplyParameters already does this, but block
            // iteration order is a scene-scan artifact and cannot be relied on to put
            // the floor before the walls — so state it here rather than leave it to
            // luck. EnsureLoaded is idempotent.
            VRMP.Core.GameContext.Get<VRMP.Floor.FloorSystem>()?.EnsureLoaded();

            // Push the freshly spawned colliders into the physics scene before welding.
            // StretchEndTo re-seats each wall on the floor via a downward raycast, and
            // colliders created this frame are not queryable until a sync — without this
            // the floor lookup could miss and the weld would seat walls off the ground.
            Physics.SyncTransforms();

            // A wall saved before walls remembered their floor comes back with none. Give it
            // the one it actually stands on, here, while it is still exactly where it was
            // saved: the weld below re-seats walls, and a wall with no floor would be seated
            // by guesswork (and could pick the storey above).
            var allWalls = VRMP.Build.Parallelepiped.WallTag.All;
            for (int i = 0; i < allWalls.Count; i++)
            {
                var wd = allWalls[i] != null
                    ? allWalls[i].GetComponent<VRMP.Build.Parallelepiped.WallDataTag>()
                    : null;
                if (wd != null && !wd.HasFloor) wd.BindFloorFromGeometry();
            }

            // Rooms saved before the magnet knew about storeys can hold joints between walls on
            // different floors. Cut them before the weld, or it pulls the two walls together.
            int cross = VRMP.Build.Parallelepiped.WallJointRegistry.DetachCrossStorey();
            if (cross > 0) Debug.Log($"[VRMP] Load: cut {cross} joint end(s) between walls on different floors.");

            // Close the sub-centimetre gaps the round trip opened between joined ends.
            //
            // MUST run after the whole loop: a joint's members are spawned at different
            // iterations, so welding earlier would weld a wall to partners that do not
            // exist yet. Endpoints are recomputed from saved floats and a rotation/scale
            // rounding error is amplified by half the wall's length, so ends that were
            // welded when saved come back slightly apart — and the first grab's
            // BreakSeparated reads that gap as the player having pulled the joint apart
            // and deletes the connection.
            VRMP.Build.Parallelepiped.WallJointRegistry.WeldAll();

            // Turn the restored membership back into a hierarchy. MUST run after the whole
            // loop, for the same reason the weld above does: a group's members are spawned
            // at different iterations, so a root built earlier would be missing everyone
            // spawned after it. The root itself was never saved — it has no prefab — so it
            // is synthesised here from the members that carry its id.
            VRMP.Build.Group.GroupRebuilder.RebuildAll();

            // Ceilings LAST, and specifically after WeldAll.
            //
            // This is the exact opposite of the floor, and the asymmetry is the point:
            // the floor goes FIRST because walls are seated ON it by downward raycasts,
            // while a ceiling hangs FROM the walls. A ceiling vertex names a wall by uid
            // and reads that wall's top face, so every wall must already exist — and must
            // already have been welded, because WeldAll MOVES wall ends by up to a few
            // centimetres to close the gaps the save round trip opened. Restoring
            // ceilings before the weld would hang them off the pre-weld positions and
            // leave a visible offset at every corner.
            VRMP.Core.GameContext.Get<VRMP.Ceiling.CeilingSystem>()?.ApplySave(data.ceiling);

            // Navigation LAST, after the ceiling.
            //
            // The file holds absolute world heights, so the data itself does not need the
            // room to exist — but passability is recomputed on load, and doing that while
            // walls and ceilings are still being seated would judge the grid against a
            // half-built room. Same reasoning as the ceiling's own placement, one step
            // further along.
            VRMP.Core.GameContext.Get<VRMP.Navigation.NavigationSystem>()?.ApplySave(data.nav);
            VRMP.Core.GameContext.Get<VRMP.Navigation.AirNavigationSystem>()?.ApplySave(data.air);

            Debug.Log($"[VRMP] Room loaded: {spawned}/{data.blocks.Count} blocks.");
            return true;
        }

        private void ClearExistingBlocks()
        {
            // INCLUDE INACTIVE: a block deleted with the cancel/delete button is only
            // deactivated (DeleteBlockCommand keeps it around so undo can restore it
            // intact). Those must be destroyed here too, or they would accumulate in the
            // scene invisibly across every load.
            foreach (var tag in FindObjectsByType<PlacedBlockTag>(
                         FindObjectsInactive.Include, FindObjectsSortMode.None))
                Destroy(tag.gameObject);

            // GROUP ROOTS ARE NOT CAUGHT BY THAT SWEEP. They carry no PlacedBlockTag (they
            // are not catalog blocks), so destroying the members above only takes the
            // CHILDREN — every root would be left behind childless and pile up invisibly
            // across every load, each one still holding a Selectable and a Draggable the
            // player could grab hold of.
            foreach (var root in FindObjectsByType<VRMP.Build.Group.GroupRootTag>(
                         FindObjectsInactive.Include, FindObjectsSortMode.None))
                Destroy(root.gameObject);

            // CEILING PANELS ARE NOT CAUGHT BY EITHER SWEEP EITHER. Like group roots they
            // carry no PlacedBlockTag (they are not catalog blocks), so without this every
            // panel would survive the load and pile up invisibly — still bound to walls
            // that have just been destroyed, which orphans every one of their vertices.
            VRMP.Core.GameContext.Get<VRMP.Ceiling.CeilingSystem>()?.Clear();
            VRMP.Core.GameContext.Get<VRMP.Navigation.NavigationSystem>()?.Clear();
            VRMP.Core.GameContext.Get<VRMP.Navigation.AirNavigationSystem>()?.Clear();

            // Undo history points at the destroyed objects — clear it so undo after a
            // load can't try to reverse actions on blocks that no longer exist.
            VRMP.Core.GameContext.Get<VRMP.Core.Undo.UndoManager>()?.Clear();

            // Same reasoning for wall joints: the members are gone, so stale ids must not
            // outlive them and collide with ids handed out after the load.
            VRMP.Build.Parallelepiped.WallJointRegistry.Clear();

            // And the same for groups: the roots have just been destroyed, so stale ids
            // must not outlive them and collide with ids handed out after the load.
            VRMP.Build.Group.GroupRegistry.Clear();
        }

        private Dictionary<string, BlockDefinition> BuildLookup()
        {
            var dict = new Dictionary<string, BlockDefinition>();
            if (_catalog == null) return dict;

            foreach (var def in _catalog.Blocks)
            {
                if (def == null) continue;

                // A definition with no id can never be saved or restored — say so rather
                // than skipping in silence.
                if (string.IsNullOrEmpty(def.Id))
                {
                    Debug.LogError($"[VRMP] BlockCatalog: '{def.name}' has an empty Id — " +
                                   "blocks placed from it cannot be saved or loaded.");
                    continue;
                }

                // DUPLICATE IDS ARE A SILENT DISASTER, so they are loud now.
                //
                // `dict[def.Id] = def` means last-one-wins, and every definition in this
                // catalog once shipped with Id "baseBlock". The whole catalog collapsed to
                // its LAST entry — a wall — so every block in every saved room came back
                // as a wall, with no error anywhere to point at the cause. An id is the
                // only link between a save and a prefab; two definitions sharing one makes
                // that link ambiguous by construction.
                if (dict.TryGetValue(def.Id, out var clash))
                {
                    Debug.LogError(
                        $"[VRMP] BlockCatalog: '{def.name}' and '{clash.name}' share the id " +
                        $"'{def.Id}'. Ids must be unique — every block saved with this id " +
                        $"will load back as '{def.name}'. Give each definition its own Id.");
                }

                dict[def.Id] = def;
            }

            return dict;
        }
    }
}
