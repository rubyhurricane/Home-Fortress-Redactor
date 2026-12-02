// FloorSystem.cs
// Owns the storeys and says which one is being edited. Resolved through
// GameContext, like every other service here.
//
// Levels live under WorldPivot.Root — mandatory, not tidiness. A floor outside
// the pivot slides out from under the walls the moment the player repositions
// the room.
//
// Exactly one level is editable at a time. The rest stay visible but dimmed and
// unresponsive to the brush disc, because otherwise a global shader highlight
// lights up every storey at once and the player sculpts the wrong one.

using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;   // CullMode
using VRMP.Core;
using VRMP.Floor.Geometry;
using VRMP.Net;

namespace VRMP.Floor
{
    [DisallowMultipleComponent]
    public class FloorSystem : MonoBehaviour
    {
        [Tooltip("Material for every level. Expected to be the VRMP/FloorBrush " +
                 "shader — Surface Type MUST be Transparent or the brush disc " +
                 "never appears.")]
        [SerializeField] private Material _levelMaterial;

        [Tooltip("Layer every level is placed on. Must be the Floor layer (7): the " +
                 "wall and column builders raycast down against it, and a level on " +
                 "any other layer is invisible to them.")]
        [SerializeField] private int _floorLayer = 7;

        // NO GROUND-FLOOR SIZE FIELD. The ground floor used to start at 60x60, which
        // at the sculpting density players actually need (0.5 m) is ~14.6k vertices
        // of floor nobody asked for. Every level — the ground included — now starts
        // as a small slab (New Storey Size) and is grown outward with the Void
        // tool's grip, so the vertex count follows the space actually being used.

        [Tooltip("Edge length of the sculpting grid for every level this system seeds " +
                 "or grows, in metres. THE resolution dial: the brush can only move " +
                 "vertices that exist, and nothing subdivides at runtime. Halving it " +
                 "quadruples vertices per square metre — affordable only because " +
                 "floors now start small and are grown. A loaded room keeps the grid " +
                 "it was saved with.")]
        [SerializeField] private float _gridCell = 0.5f;

        /// <summary>
        /// The grid density for new geometry, guarded against a serialized zero.
        ///
        /// ⚠ This field was added after the scene was saved, so the scene's
        /// FloorSystem deserializes it as 0, not 0.5 — the C# initialiser only
        /// applies to a new instance. 0 would mean "one flat quad per level", a floor
        /// the brush cannot sculpt at all, so it is treated as unset.
        /// </summary>
        public float GridCell => _gridCell > 0.05f ? _gridCell : 0.5f;

        // NO STOREY-HEIGHT FIELD. A new storey spawns at the player's feet, so its
        // height is MEASURED, not configured. The old "tallest wall + 0.2 m" guess
        // existed only to place a slab the player could not see being placed.

        [Tooltip("Edge length of EVERY level's starting slab, in metres — the ground " +
                 "floor included. A new storey is centred on the player; the ground " +
                 "floor on the world origin. Small on purpose: floors are grown " +
                 "outward with the Void tool's grip, not cut down from a 60x60 slab.")]
        [SerializeField] private float _newStoreySize = 5f;

        // NO "STAND TOLERANCE" OR OFF-SLAB PENALTY ANY MORE. Both existed to rank
        // storeys by where the PLAYER was standing, which is the wrong question: the
        // grab is made by the hands, and they are routinely reaching at a floor the
        // player is not standing on. LevelNearest measures plain distance from the
        // grab point to each surface, and plain distance needs no tuning dials.

        [Tooltip("How much FURTHER a floor above the hands counts than one the same " +
                 "distance below. Hands sit at chest height, so the floor being " +
                 "stood on is ~1.5 m below them while a storey overhead can be " +
                 "closer in raw distance — at 1 the grab takes the ceiling. " +
                 "MEASURED WINDOW IS 1.2 to 2.0. Below that, standing on the ground " +
                 "with a storey 3 m up grabs the storey; above it, slabs the player " +
                 "has RAISED above their hands lose to the distant ground floor — " +
                 "which is how 3 broke the case it was meant to fix. 1.5 is the " +
                 "middle, with margin either side.")]
        [Min(1f)]
        [SerializeField] private float _aboveBias = 1.5f;


        [Tooltip("How visible the ACTIVE storey's surface is away from the brush disc, " +
                 "0..1. THE dial for 'the highlight is too bright'. " +
                 "The floor is alpha-blended over passthrough, so this fades it toward " +
                 "invisible without tinting the room — unlike darkening its colour, " +
                 "which blends black over everything behind it. " +
                 "⚠ Written through a MaterialPropertyBlock every time the visuals " +
                 "refresh, so it OVERRIDES 'Alpha Outside Disc' in the material: change " +
                 "it here, not there.")]
        [Range(0f, 1f)]
        [SerializeField] private float _activeAlpha = 0.08f;

        [Tooltip("Alpha of levels that are not being edited. Kept below Active Alpha " +
                 "so the storey being worked on is the brighter one.")]
        [Range(0f, 1f)]
        [SerializeField] private float _inactiveAlpha = 0.04f;

        [Tooltip("Alpha of the storey being carried with both hands, 0..1. Well above " +
                 "Active Alpha so the slab in the player's hands is unmistakable, and " +
                 "drawn without the distance fade, so its far edge — the part being " +
                 "lined up against the room — stays visible too.")]
        [Range(0f, 1f)]
        [SerializeField] private float _grabbedAlpha = 0.35f;

        // Guarded: the field was added after the scene was saved, so it can arrive
        // as 0 there, and a zero would make the carried storey vanish rather than
        // light up.
        private float GrabbedAlpha => _grabbedAlpha > 0.001f ? _grabbedAlpha : 0.35f;

        // The storey FloorPlaceTool is carrying, or null. See SetGrabbedLevel.
        private FloorLevel _grabbed;

        [Header("Fade around the player")]
        [Tooltip("How far the floor stays fully visible around the player, in metres. " +
                 "The fade is measured from the player's feet, not the camera.")]
        [Min(0f)]
        [SerializeField] private float _fadeNear = 0.8f;

        [Tooltip("Distance at which the floor has faded out completely, in metres. " +
                 "This is the WIDTH of the lit pool — lower it when the highlight " +
                 "reaches too far across the room.")]
        [Min(0.1f)]
        [SerializeField] private float _fadeFar = 3.5f;

        private readonly List<FloorLevel> _levels = new();

        // Storeys removed by the player, kept alive (inactive) so undo can return them.
        private readonly List<FloorLevel> _detached = new();

        public IReadOnlyList<FloorLevel> Levels => _levels;

        /// <summary>Index of the storey currently being edited.</summary>
        public int ActiveIndex { get; private set; }

        public FloorLevel ActiveLevel => FindLevel(ActiveIndex);

        private static readonly int CullId = Shader.PropertyToID("_Cull");
        private static readonly int MinAlphaId = Shader.PropertyToID("_MinAlpha");
        private static readonly int RespondId = Shader.PropertyToID("_RespondToBrush");
        private static readonly int FadeEnabledId = Shader.PropertyToID("_DistanceFadeEnabled");
        private static readonly int FadeNearId = Shader.PropertyToID("_FadeNearDistance");
        private static readonly int FadeFarId = Shader.PropertyToID("_FadeFarDistance");
        private static readonly int HandRadiusScaleId = Shader.PropertyToID("_HandRadiusScale");
        private static readonly int PlayerRadiusScaleId = Shader.PropertyToID("_PlayerRadiusScale");
        private MaterialPropertyBlock _mpb;

        // Dollhouse view: every storey drawn at one loud alpha, no distance fade. Kept
        // out of the serialized fields on purpose — MigrateLoudAlphas() would "fix" a
        // loud value written there back to the quiet defaults.
        private bool _viewOverride;
        private float _viewOverrideAlpha;

        private void OnEnable() => GameContext.Register(this);
        private void OnDisable() => GameContext.Unregister(this);

        private void Start()
        {
            MigrateLoudAlphas();
            EnforceDoubleSided();
            ApplyFadeRange();
            CollectExistingLevels();
            if (_levels.Count == 0) CreateGroundLevel();
            else ReplaceScenePlaceholders();
            EnsureBase();
            ApplyLevelVisuals();
        }

        /// <summary>
        /// Make sure exactly one storey is the base floor — the room's own floor, which
        /// the room alignment sets and which cannot be removed.
        ///
        /// A scene authored before the flag, or a save written before it, has none, so
        /// the LOWEST storey takes it: that is the ground the room was aligned on in
        /// every room built so far. A stray second flag (not reachable through the game,
        /// but cheap to guard) keeps only the lowest.
        /// </summary>
        public void EnsureBase()
        {
            FloorLevel lowest = null;
            FloorLevel flagged = null;

            for (int i = 0; i < _levels.Count; i++)
            {
                var lvl = _levels[i];
                if (lvl == null) continue;
                if (lowest == null || lvl.LevelIndex < lowest.LevelIndex) lowest = lvl;
                if (lvl.IsBase && (flagged == null || lvl.LevelIndex < flagged.LevelIndex)) flagged = lvl;
            }

            var keep = flagged ?? lowest;
            for (int i = 0; i < _levels.Count; i++)
                if (_levels[i] != null) _levels[i].IsBase = _levels[i] == keep;
        }

        /// <summary>
        /// Reseed any level still holding the placeholder it built for itself in
        /// Awake from the scene's baked mesh.
        ///
        /// The scene's ground level was authored at 60x60 on a 1 m grid and both
        /// values are serialized into 1_Game.unity, so changing code defaults alone
        /// would never reach it — it would keep coming up huge and coarse. It is
        /// replaced here, at the current density and at starting size, centred on
        /// the old footprint (the world origin, where the room is built).
        ///
        /// Only placeholders: a level decoded from a save, or seeded by this system,
        /// has HoldsScenePlaceholder cleared and is left exactly as it is.
        /// </summary>
        private void ReplaceScenePlaceholders()
        {
            for (int i = 0; i < _levels.Count; i++)
            {
                var lvl = _levels[i];
                if (lvl == null || !lvl.HoldsScenePlaceholder || lvl.Data == null) continue;

                float cx = 0f, cz = 0f;
                if (lvl.Data.TryGetBoundsXZ(out float x0, out float z0,
                                            out float x1, out float z1))
                {
                    cx = (x0 + x1) * 0.5f;
                    cz = (z0 + z1) * 0.5f;
                }

                lvl.GridCell = GridCell;
                SeedStartingSlab(lvl, cx, cz);
            }
        }

        /// <summary>A starting slab of New Storey Size centred on (cx, cz), snapped
        /// outward to the grid lattice by SeedFlat so growth can join it cleanly.</summary>
        private void SeedStartingSlab(FloorLevel lvl, float cx, float cz)
        {
            float half = Mathf.Max(_newStoreySize, 0.5f) * 0.5f;
            lvl.SeedFlat(cx - half, cz - half, cx + half, cz + half);
        }

        /// <summary>
        /// Force the floor material to render both faces.
        ///
        /// A floor is the one surface a player is guaranteed to see from both sides:
        /// standing on it, and looking up at it from the storey below or from a
        /// basement cut into it. Either single-sided setting hides it exactly half
        /// the time.
        ///
        /// Enforced in code rather than left to the material, because the value is
        /// easy to set wrong and the failure is baffling: with Render Face = Front
        /// the floor under your feet simply is not there, while the storey above
        /// renders fine — you are seeing each from its one visible side. The
        /// material shipped as Front (_Cull: 1) from when the mesh winding was
        /// inverted, and correcting the winding turned that into an invisible floor.
        ///
        /// Writing to sharedMaterial deliberately: every level shares this one
        /// material, so a single assignment fixes them all, and .material would
        /// instantiate a copy per renderer.
        /// </summary>
        private void EnforceDoubleSided()
        {
            if (_levelMaterial == null) return;
            if (!_levelMaterial.HasProperty(CullId)) return;

            if (Mathf.Approximately(_levelMaterial.GetFloat(CullId), (float)CullMode.Off))
                return;

            _levelMaterial.SetFloat(CullId, (float)CullMode.Off);

            // In the Editor this writes the shared ASSET, which is what makes the fix
            // stick rather than resetting on the next play. Say so, so the change is
            // never a surprise in version control.
            Debug.Log("[Floor] set the floor material's Render Face to Both — a floor " +
                      "is seen from above and from below, and either single-sided " +
                      "setting hides it half the time.");
        }

        /// <summary>
        /// Pull down alpha values left over from when the floor was deliberately
        /// opaque everywhere.
        ///
        /// 1_Game.unity has _activeAlpha 0.85 and _inactiveAlpha 0.25 serialised into
        /// it — the old defaults, captured the moment the component was first
        /// inspected. A serialised value beats the default in this file, so lowering
        /// the default achieved nothing at all and the floor kept glowing through
        /// three separate attempts to dim it.
        ///
        /// Rather than ask for a manual edit of a GUID-dependent scene, anything at or
        /// above the old loud values is treated as "never tuned" and replaced. A value
        /// deliberately set below them is left alone, so real tuning still wins.
        /// </summary>
        private void MigrateLoudAlphas()
        {
            const float LoudActive = 0.85f;
            const float LoudInactive = 0.25f;

            if (_activeAlpha >= LoudActive - 1e-3f)
            {
                _activeAlpha = 0.08f;
                Debug.Log($"[Floor] active alpha was {LoudActive} (the old opaque " +
                          $"default saved into the scene); using {_activeAlpha} so the " +
                          "floor reads as a hint rather than a lit surface. Set it " +
                          "explicitly on FloorSystem to override.");
            }

            if (_inactiveAlpha >= LoudInactive - 1e-3f)
                _inactiveAlpha = 0.04f;
        }

        /// <summary>
        /// Push the fade range onto the shared floor material.
        ///
        /// These are MATERIAL properties, not globals, so unlike the alpha they cannot
        /// go through a MaterialPropertyBlock keyed per renderer — every level shares
        /// one material and one range. Written here rather than left in the .mat for
        /// the same reason as EnforceDoubleSided: a GUID-dependent asset cannot be
        /// edited from a text diff, and the shipped values (1.5 / 8 m) lit a pool wide
        /// enough to read as "the whole floor is glowing".
        ///
        /// The fade itself is always ON. With it off the floor draws at Active Alpha
        /// right out to the domain edge — the 60x60 slab visible to the horizon.
        /// </summary>
        /// <summary>
        /// Dollhouse view on/off: draw every storey at <paramref name="minAlpha"/> with the
        /// distance fade off, or go back to the normal active/inactive look.
        /// </summary>
        public void SetViewOverride(bool on, float minAlpha)
        {
            _viewOverride = on;
            _viewOverrideAlpha = minAlpha;
            ApplyFadeRange();
            ApplyLevelVisuals();
        }

        private void ApplyFadeRange()
        {
            if (_levelMaterial == null) return;
            if (!_levelMaterial.HasProperty(FadeEnabledId)) return;

            float far = Mathf.Max(_fadeFar, _fadeNear + 0.01f);

            // Off only while the house is a hand-held model: the fade is measured from the
            // player's feet, and the model floats at hand height in front of them.
            _levelMaterial.SetFloat(FadeEnabledId, _viewOverride ? 0f : 1f);
            _levelMaterial.SetFloat(FadeNearId, _fadeNear);
            _levelMaterial.SetFloat(FadeFarId, far);
        }

#if UNITY_EDITOR
        // Re-apply while dragging the sliders, so brightness and reach can be tuned
        // by eye instead of by entering and leaving Play mode.
        private void OnValidate()
        {
            if (!Application.isPlaying) return;
            ApplyFadeRange();
            if (_levels.Count == 0) return;
            ApplyLevelVisuals();
        }
#endif

        private void CollectExistingLevels()
        {
            _levels.Clear();
            foreach (var lvl in GetComponentsInChildren<FloorLevel>(true))
                if (!_levels.Contains(lvl)) _levels.Add(lvl);
            SortLevels();
        }

        private void SortLevels() =>
            _levels.Sort((a, b) => a.LevelIndex.CompareTo(b.LevelIndex));

        public FloorLevel FindLevel(int index)
        {
            for (int i = 0; i < _levels.Count; i++)
                if (_levels[i].LevelIndex == index) return _levels[i];
            return null;
        }

        // --- Creation ------------------------------------------------------------

        /// <summary>Author the ground floor. Also exposed as a context menu so the
        /// scene can be set up without entering Play mode.</summary>
        [ContextMenu("Create Ground Level")]
        public void CreateGroundLevel()
        {
            var lvl = CreateLevelObject(0, 0f);
            lvl.IsBase = true;
            SeedStartingSlab(lvl, 0f, 0f);
            ActiveIndex = 0;
            ApplyLevelVisuals();
        }

        /// <summary>
        /// Add a storey AT THE PLAYER: a small flat slab centred on where they are
        /// standing, at the height of their feet.
        ///
        /// ONE BUTTON, NOT "ABOVE" AND "BELOW". Above and below are statements about
        /// the STACK, and the player cannot see the stack — they can see themselves.
        /// Having walked up onto something and wanting a floor there, they had to
        /// work out whether that counted as above or below the topmost existing
        /// level, and the two buttons disagreed with each other whenever the answer
        /// was "neither" (standing on storey 0 with storey 3 already built: "above"
        /// put the slab at 4, nowhere near them). Spawning where they stand needs no
        /// such reasoning and cannot be wrong about their intent.
        ///
        /// The slab is FLAT, not a copy of any neighbour: a copy inherits every
        /// stair, pit and mound, which is almost never wanted and is tedious to undo
        /// by hand.
        ///
        /// It is also SMALL (New Storey Size, 5 m by default) rather than matching
        /// the ground floor. Upper storeys are grown outward with the Void tool's
        /// grip; starting them at 60x60 would mean beginning every one by cutting
        /// away the 3575 m2 you did not ask for — and paying for all of it in
        /// vertices.
        /// </summary>
        public FloorLevel AddStoreyAtPlayer()
        {
            Vector3 p = PlayerFeet();

            // NOT WHERE A FLOOR ALREADY IS. Pressing the button while standing on a
            // storey used to stack another one into it, and every press made one more —
            // a pile of identical slabs nobody could tell apart. Any floor within
            // Add Clearance of the spot refuses the press, and that floor flashes so the
            // press visibly registered.
            var blocking = FloorNear(p, AddClearance);
            if (blocking != null)
            {
                blocking.Wire.FlashRefused();
                Debug.Log($"[Floor] add storey refused: storey {blocking.LevelIndex} is " +
                          $"within {AddClearance:F2} m of {p:F2}.");
                return null;
            }

            // INDEX IS DERIVED FROM HEIGHT, not from a direction argument.
            //
            // The index only has to order the stack and stay unique; the height is
            // the real statement. Sitting the new level between its neighbours in
            // index order is what makes the up/down storey buttons step through the
            // stack in the order the player sees it.
            //
            // IN THE LEVEL'S OWN SPACE. The feet are a world point; BaseHeight and the
            // slab's vertices live under WorldPivot, which Room Setup moves. Feeding
            // world coordinates in directly put the slab off by however far the room
            // had been shifted, raised or lowered.
            Transform space = VRMP.Build.WorldPivot.Root != null
                ? VRMP.Build.WorldPivot.Root
                : transform;
            Vector3 lp = space.InverseTransformPoint(p);

            int newIndex = NextIndexForHeight(lp.y);

            var lvl = CreateLevelObject(newIndex, lp.y);

            // Centred on the player in XZ.
            SeedStartingSlab(lvl, lp.x, lp.z);

            ActiveIndex = newIndex;
            ApplyLevelVisuals();
            return lvl;
        }

        [Tooltip("A new storey is refused when any floor lies within this many metres " +
                 "of the spot under the player — a sphere, so a slab beside them counts " +
                 "as much as one under their feet.")]
        [SerializeField] private float _addClearance = 0.5f;

        // Guarded: added after the scene was saved, so it arrives as 0 there.
        private float AddClearance => _addClearance > 0.01f ? _addClearance : 0.5f;

        /// <summary>
        /// A storey with surface within <paramref name="radius"/> of a world point, or
        /// null. Asks the levels' own colliders, which are cooked from the LIVE
        /// triangles only — so a hole cut through a floor leaves room for a new storey,
        /// exactly as the player sees it.
        /// </summary>
        public FloorLevel FloorNear(Vector3 worldPoint, float radius)
        {
            int count = Physics.OverlapSphereNonAlloc(worldPoint, radius, _overlap,
                                                      1 << _floorLayer,
                                                      QueryTriggerInteraction.Ignore);
            for (int i = 0; i < count; i++)
            {
                var lvl = _overlap[i] != null ? _overlap[i].GetComponent<FloorLevel>() : null;
                if (lvl != null && _levels.Contains(lvl)) return lvl;
            }
            return null;
        }

        private readonly Collider[] _overlap = new Collider[16];

        // --- What stands on a storey ---------------------------------------------

        // How far a block's foot may sit BELOW a surface and still count as standing
        // on it (seating error, a wall sunk into a mound), and how far above the floor
        // a block may be and still belong to it — a cup on a table, a box on a box.
        private const float FootSink = 0.35f;
        private const float StoreyReach = 4f;

        /// <summary>
        /// Every placed object standing in <paramref name="level"/>'s space — walls,
        /// columns, furniture, and whatever is stacked on them — as the transforms to
        /// move when the storey is lifted. A grouped object is represented by its group
        /// root, once, so the group moves as one.
        ///
        /// "Standing in its space" = of all storeys under the object's foot, this is the
        /// highest one at or below it, within Storey Reach. A wall on the storey above
        /// belongs to that storey; a wall on the ground belongs to the ground.
        ///
        /// Blocks do not record their storey anywhere, so this is answered from the
        /// geometry, at the moment the lift starts.
        /// </summary>
        public void CollectObjectsOn(FloorLevel level, List<Transform> movers)
        {
            movers.Clear();
            if (level == null) return;

            _seenMovers.Clear();
            foreach (var tag in FindObjectsByType<VRMP.Build.PlacedBlockTag>(FindObjectsSortMode.None))
            {
                // A wall remembers its floor — trust that over the geometry, which would
                // misplace a wall sunk into a mound or lifted off its floor.
                var ownFloor = VRMP.Build.Parallelepiped.WallDataTag.FloorOf(tag.gameObject);
                if (ownFloor != null)
                {
                    if (ownFloor != level) continue;
                }
                else
                {
                    if (!TryFoot(tag.gameObject, out Vector3 foot)) continue;
                    if (StoreyUnder(foot) != level) continue;
                }

                Transform mover = VRMP.Build.Group.GroupRoot.Resolve(tag.transform);
                if (_seenMovers.Add(mover)) movers.Add(mover);
            }
        }

        private readonly HashSet<Transform> _seenMovers = new();

        // The bottom-centre of everything the object draws.
        private static bool TryFoot(GameObject go, out Vector3 foot)
        {
            foot = default;
            bool any = false;
            Bounds b = default;
            foreach (var r in go.GetComponentsInChildren<Renderer>())
            {
                if (any) b.Encapsulate(r.bounds);
                else { b = r.bounds; any = true; }
            }
            if (!any) return false;
            foot = new Vector3(b.center.x, b.min.y, b.center.z);
            return true;
        }

        /// <summary>The storey a point at <paramref name="foot"/> stands in, or null.</summary>
        private FloorLevel StoreyUnder(Vector3 foot)
        {
            FloorLevel best = null;
            float bestY = float.MinValue;

            for (int i = 0; i < _levels.Count; i++)
            {
                var lvl = _levels[i];
                if (lvl == null || lvl.Data == null) continue;

                Vector3 p = lvl.transform.InverseTransformPoint(foot);
                int tri = Geometry.PointLocation.Locate(lvl.Data, p.x, p.z, -1);
                if (tri == Geometry.PointLocation.Outside || !lvl.Data.IsLive(tri)) continue;

                float surfaceY = Geometry.PointLocation.HeightIn(lvl.Data, tri, p.x, p.z);
                float above = p.y - surfaceY;
                if (above < -FootSink || above > StoreyReach) continue;

                if (surfaceY > bestY)
                {
                    bestY = surfaceY;
                    best = lvl;
                }
            }

            return best;
        }

        // --- Removal -------------------------------------------------------------

        /// <summary>
        /// Remove the storey being edited, as one undoable step.
        ///
        /// The last storey may go too: with none left the tools simply have nothing
        /// to act on, and the add button builds a fresh one.
        /// </summary>
        public bool RemoveActiveStorey()
        {
            var lvl = ActiveLevel;
            if (lvl == null) return false;

            // The room's own floor stays. Refused visibly, like an add over a floor.
            if (lvl.IsBase)
            {
                lvl.Wire.FlashRefused();
                Debug.Log("[Floor] remove refused: the base floor cannot be removed.");
                return false;
            }

            // THE WALLS BUILT ON THIS STOREY GO WITH IT, as part of the same undo step.
            // Each wall remembers the floor it stands on (WallDataTag.Floor); with that floor
            // gone it would hang in the air, so it is removed the way a deleted wall is
            // (deactivated, kept for undo) and returns with the storey.
            var parts = new List<VRMP.Core.Undo.IUndoableCommand>
            {
                new FloorStoreyRemoveCommand(this, lvl),
            };

            var walls = VRMP.Build.Parallelepiped.WallTag.All;
            for (int i = 0; i < walls.Count; i++)
            {
                var wall = walls[i];
                if (wall == null) continue;
                if (VRMP.Build.Parallelepiped.WallDataTag.FloorOf(wall.gameObject) != lvl) continue;
                parts.Add(new VRMP.Build.Commands.DeleteBlockCommand(wall.gameObject));
            }

            // WallTag.All shrinks as walls deactivate, so every wall was collected BEFORE the
            // command runs; the composite then executes them in order.
            var cmd = new VRMP.Core.Undo.CompositeCommand(parts);
            var undo = GameContext.Get<VRMP.Core.Undo.UndoManager>();
            if (undo != null) undo.Execute(cmd); else cmd.Execute();

            Debug.Log($"[Floor] removed storey {lvl.LevelIndex} and {parts.Count - 1} wall(s) " +
                      "standing on it (undoable).");
            return true;
        }

        /// <summary>
        /// Take a storey out of the stack WITHOUT destroying it.
        ///
        /// DETACHED, NOT DESTROYED, so undo can hand back the very same FloorLevel.
        /// Every earlier floor command (height, void, place) holds a reference to its
        /// level; a destroyed-and-rebuilt level would invalidate that whole history,
        /// while a deactivated one keeps it intact. Deactivating also takes the
        /// collider out of physics and the mesh off screen at once.
        ///
        /// If it was the active storey, the one below it in the stack takes over
        /// (else the one above), so the highlight lands somewhere sensible.
        /// </summary>
        public void DetachLevel(FloorLevel lvl)
        {
            if (lvl == null) return;

            SortLevels();
            int at = _levels.IndexOf(lvl);
            if (at < 0) return;

            bool wasActive = lvl.LevelIndex == ActiveIndex;
            _levels.RemoveAt(at);

            lvl.gameObject.SetActive(false);
            if (!_detached.Contains(lvl)) _detached.Add(lvl);

            if (wasActive && _levels.Count > 0)
                ActiveIndex = _levels[Mathf.Clamp(at - 1, 0, _levels.Count - 1)].LevelIndex;

            ApplyLevelVisuals();
        }

        /// <summary>
        /// Put a detached storey back (undo of a removal).
        ///
        /// ITS INDEX IS RE-DERIVED from its height rather than restored: while it was
        /// out, AddStoreyAtPlayer may have renumbered the stack, and the old number
        /// could now belong to someone else or sit out of height order — which would
        /// make the up/down buttons jump the wrong way.
        /// </summary>
        public void ReattachLevel(FloorLevel lvl, bool makeActive)
        {
            if (lvl == null || _levels.Contains(lvl)) return;

            _detached.Remove(lvl);

            lvl.LevelIndex = NextIndexForHeight(lvl.BaseHeight);
            lvl.gameObject.name = $"FloorLevel {lvl.LevelIndex}";
            lvl.gameObject.SetActive(true);

            _levels.Add(lvl);
            SortLevels();

            if (makeActive || _levels.Count == 1) ActiveIndex = lvl.LevelIndex;
            ApplyLevelVisuals();
        }

        /// <summary>
        /// A free storey index that keeps the stack ordered by height.
        ///
        /// Levels below the new height keep their indices; the first level at or
        /// above it, and everything above that, is pushed up by one to open a gap.
        /// Renumbering rather than appending matters because StepActive walks the
        /// list in index order — an index that contradicted the heights would make
        /// the up button jump down.
        ///
        /// Existing indices are RENUMBERED IN PLACE, which is safe because nothing
        /// outside this class stores a LevelIndex across frames: a wall holds the
        /// FloorLevel OBJECT it stands on (WallDataTag.Floor) and writes the index only
        /// into a save file, where it is resolved again on load. Save files store the
        /// levels in order with their indices, so a renumber round-trips.
        /// </summary>
        private int NextIndexForHeight(float baseHeight)
        {
            if (_levels.Count == 0) return 0;

            SortLevels();

            int slot = 0;
            for (int i = 0; i < _levels.Count; i++)
            {
                var lvl = _levels[i];
                if (lvl == null) continue;

                // HEIGHT_EPS: two levels within a millimetre are the same height, and
                // the newcomer goes above so it is the one the player edits.
                if (lvl.BaseHeight > baseHeight - 0.001f) break;
                slot = lvl.LevelIndex + 1;
            }

            for (int i = 0; i < _levels.Count; i++)
            {
                var lvl = _levels[i];
                if (lvl == null || lvl.LevelIndex < slot) continue;

                lvl.LevelIndex++;

                // Rename too. The object name is the ONLY way to tell levels apart in
                // the Hierarchy, and a "FloorLevel 1" holding index 2 sends whoever
                // debugs this next after the wrong object.
                lvl.gameObject.name = $"FloorLevel {lvl.LevelIndex}";
            }

            return slot;
        }

        /// <summary>
        /// Where the player is STANDING — head position dropped to floor level.
        ///
        /// HEIGHT IS NOW PART OF THE ANSWER, unlike the XZ-only version this replaces.
        /// A single "spawn a floor here" button has to know which height "here" is,
        /// and the only honest source is the player themselves.
        ///
        /// The head is the one tracked point that is always present, so the feet are
        /// inferred by subtracting the same Player Height Offset the radial highlight
        /// centres its glow with. Sharing that number is deliberate: if the two
        /// disagreed, the slab would appear at a different height from the pool of
        /// light marking where the player is.
        ///
        /// Falls back to the world origin when the rig is not up yet (the first frames
        /// of a session, or a call from the editor context menu with no player at all),
        /// which puts the slab at the middle of the ground floor rather than throwing.
        /// </summary>
        private Vector3 PlayerFeet()
        {
            var rig = XRRigReference.Instance;
            var head = rig != null ? rig.Head : null;
            if (head == null) return Vector3.zero;

            Vector3 p = head.position;
            return new Vector3(p.x, p.y - PlayerHeightOffset(), p.z);
        }

        /// <summary>
        /// Metres from the head down to the floor, taken from the shared highlight
        /// settings so the slab and the player's glow agree on where "the floor" is.
        /// </summary>
        private static float PlayerHeightOffset()
        {
            var s = VRMP.Build.RadialHighlightSettings.Instance;
            return s != null ? s.HeightOffset : 1.6f;
        }

        private FloorLevel CreateLevelObject(int index, float baseHeight)
        {
            var go = new GameObject($"FloorLevel {index}");
            go.layer = _floorLayer;

            // Under the world pivot, and at identity: all height is in the vertices.
            Transform parent = VRMP.Build.WorldPivot.Root != null
                ? VRMP.Build.WorldPivot.Root
                : transform;
            go.transform.SetParent(parent, false);
            go.transform.localPosition = Vector3.zero;
            go.transform.localRotation = Quaternion.identity;
            go.transform.localScale = Vector3.one;

            go.AddComponent<MeshFilter>();
            var mr = go.AddComponent<MeshRenderer>();
            if (_levelMaterial != null) mr.sharedMaterial = _levelMaterial;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;

            go.AddComponent<MeshCollider>();

            var lvl = go.AddComponent<FloorLevel>();
            lvl.LevelIndex = index;
            lvl.BaseHeight = baseHeight;
            lvl.GridCell = GridCell;

            _levels.Add(lvl);
            SortLevels();
            return lvl;
        }

        // --- Which storey a gesture means ----------------------------------------

        /// <summary>
        /// The storey whose SURFACE is closest to <paramref name="from"/> in 3D.
        ///
        /// ⚠ MEASURED FROM THE GIVEN POINT, NOT FROM THE PLAYER. For the two-handed
        /// grab that point is the hand midpoint, which is the whole fix: the previous
        /// version measured from the player's feet and so kept choosing a storey the
        /// player happened to be standing near while their hands were reaching for a
        /// completely different one, metres away. "Which floor am I grabbing" is a
        /// question about the hands.
        ///
        /// ⚠ DISTANCE IS TO THE SURFACE, NOT TO BaseHeight. BaseHeight is a nominal
        /// plane that sculpting never moves, so a storey raised into a hill still
        /// reports the height it was seeded at. Sampling the real triangulation under
        /// the point means a mound the player is reaching into wins over the flat
        /// slab it was sculpted from.
        ///
        /// Outside a slab's footprint there is no surface to sample, so the distance
        /// falls back to the XZ gap to its bounding box combined with the height gap
        /// to BaseHeight. That keeps a storey reachable when the hands are just off
        /// its edge, while still ranking it behind one directly under them.
        ///
        /// This replaced a footprint-SIZE tie-break, which was solving the wrong
        /// problem: sizes only had to be compared because feet-based distance could
        /// not tell two storeys at the same height apart. Measuring from the hands
        /// makes them genuinely different distances, so the heuristic is gone.
        /// </summary>
        public FloorLevel LevelNearest(Vector3 from)
        {
            if (_levels.Count == 0) return null;

            FloorLevel best = null;
            float bestDistance = float.MaxValue;
            float bestArea = float.MaxValue;

            for (int i = 0; i < _levels.Count; i++)
            {
                var lvl = _levels[i];
                if (lvl == null) continue;

                float d = DistanceToSurface(lvl, from);

                // STRICTLY CLOSER WINS; an exact tie goes to the SMALLER slab.
                //
                // Ties still happen: stand on the ground floor, spawn a storey at
                // your feet, and both are flat at the same height, so a hand over
                // both is equidistant to the millimetre. Index order then always
                // returned the ground floor — the original "only the first floor can
                // be grabbed" bug — so size settles it the way the player means: the
                // 60x60 floor covering everything is the background, the small slab
                // they deliberately placed is what they are reaching for.
                //
                // ONLY a tie-break. Any real difference in distance outranks it,
                // which is what stops a distant small slab stealing the grab.
                float area = FootprintArea(lvl);
                bool better = d < bestDistance - 1e-4f
                           || (d < bestDistance + 1e-4f && area < bestArea);

                if (best == null || better)
                {
                    bestDistance = d;
                    bestArea = area;
                    best = lvl;
                }
            }

            return best;
        }

        /// <summary>
        /// Distance from a point to a storey's surface, in metres.
        ///
        /// Inside the footprint this is the true vertical gap to the sculpted
        /// triangulation, sampled barycentrically — so a hill the hands are inside of
        /// measures near zero even though its BaseHeight is metres below.
        ///
        /// Outside it, the surface does not exist to be measured, so the horizontal
        /// gap to the bounding box is combined with the vertical gap to BaseHeight.
        /// That is deliberately a WORSE score than being over the slab: reaching past
        /// a floor's edge should not beat reaching straight down onto it.
        /// </summary>
        /// <summary>
        /// Vertical gap, with a floor BELOW the hands counted as much closer than one
        /// the same distance ABOVE them.
        ///
        /// ⚠ THIS IS THE FIX FOR "IT GRABS THE FLOOR ABOVE/BELOW ME". Raw distance
        /// looked obviously right and was obviously wrong in play: hands are held at
        /// chest height, roughly 1.2-1.6 m, so the floor being STOOD ON is about
        /// 1.5 m below them, while a storey 3 m up is only 1.4 m above. By plain
        /// distance the ceiling wins. Measured on the real geometry: at hand height
        /// 1.6 m the upper storey scored 1.40 against the ground floor's 1.60, so the
        /// grab took the floor overhead — and it flips back the moment the player
        /// lowers their hands, which is exactly the maddening intermittency reported.
        ///
        /// A floor is something you stand ON. Reaching down at the ground you are
        /// standing on is the ordinary case; reaching UP at a floor means the one
        /// over your head, which is a far rarer thing to want and is unambiguous when
        /// you do — you are directly beneath it.
        ///
        /// Expressed as a multiplier rather than a hard rule so it degrades sensibly:
        /// a ceiling still wins when it is genuinely much closer than the ground, as
        /// when the player is up a stairwell between two storeys.
        /// </summary>
        private float BiasedVerticalGap(float signedGap)
        {
            // signedGap > 0: the surface is BELOW the point (the normal case).
            return signedGap >= 0f ? signedGap : -signedGap * AboveBias;
        }

        /// <summary>
        /// The above-bias, guarded against a serialized zero.
        ///
        /// ⚠ THE SCENE'S FloorSystem PREDATES THIS FIELD, so Unity deserializes it as
        /// 0, NOT as the 1.5 in the declaration — a C# initialiser only applies to a
        /// new instance, and the saved component simply has no line for it. This has
        /// silently broken things in this project twice before.
        ///
        /// Zero here is the worst possible value rather than a harmless one: it
        /// multiplies the vertical distance to anything ABOVE the hands by nothing,
        /// so every ceiling scores as if it were at the player's own height and
        /// always wins. A field that was added to stop the grab taking the floor
        /// overhead would, unset, guarantee exactly that.
        ///
        /// Anything below 1 is treated as unset. A bias under 1 would mean "prefer
        /// floors above you", which nothing wants.
        /// </summary>
        private float AboveBias => _aboveBias >= 1f ? _aboveBias : 1.5f;

        /// <summary>Footprint of the storey's XZ bounding box in m2. Only used to
        /// break an exact distance tie, never to outrank a real difference.</summary>
        private static float FootprintArea(FloorLevel level)
        {
            var data = level != null ? level.Data : null;
            if (data == null) return float.MaxValue;

            if (!data.TryGetBoundsXZ(out float minX, out float minZ,
                                     out float maxX, out float maxZ))
                return float.MaxValue;

            return Mathf.Max(maxX - minX, 0f) * Mathf.Max(maxZ - minZ, 0f);
        }

        private float DistanceToSurface(FloorLevel level, Vector3 worldPoint)
        {
            if (level == null || level.Data == null) return float.MaxValue;

            // ⚠ INTO THE LEVEL'S OWN SPACE FIRST.
            //
            // FloorMeshData holds vertices in the level's LOCAL space, and levels are
            // parented under WorldPivot — which RoomPositioning translates and YAWS.
            // The hands report world space. Comparing the two directly is only
            // correct while the pivot happens to sit at identity, and it silently
            // stops being correct the moment the player repositions the room: every
            // distance is then measured between two different coordinate systems, so
            // the grab picks an essentially arbitrary storey.
            //
            // The level's transform is itself kept at identity (all height lives in
            // the vertices), so this is really the pivot's transform — but going
            // through the level is what stays correct if that ever changes.
            Vector3 point = level.transform.InverseTransformPoint(worldPoint);

            // DIRECTLY OVER LIVE SURFACE: the vertical gap, which is the most
            // precise answer available and the common case.
            //
            // Guarded by IsLive, because point location deliberately walks THROUGH
            // holes — its own header says so — and without the check a hand over a
            // hole gets handed the height the floor would have had if it were still
            // there.
            int tri = Geometry.PointLocation.Locate(level.Data, point.x, point.z, -1);
            if (tri != Geometry.PointLocation.Outside &&
                level.Data.IsLive(tri))
            {
                float surfaceY =
                    Geometry.PointLocation.HeightIn(level.Data, tri, point.x, point.z);

                return BiasedVerticalGap(point.y - surfaceY);
            }

            // OTHERWISE: distance to the nearest LIVE VERTEX.
            //
            // ⚠ NOT the bounding box, which was the bug. The box spans every vertex
            // including those left behind by triangles the Void tool killed, so a
            // storey whose visible part is across the room reported a box edge right
            // next to the player and won a grab it was nowhere near. Measuring to
            // real vertices means the distance matches what the player can see —
            // which is the only thing they can aim at.
            // THE BIAS IS PASSED IN so the search minimises the SAME metric that is
            // reported. Biasing the winner afterwards instead returns the vertex
            // that was nearest in the unbiased sense, scored in the biased one —
            // the minimum of neither, and it shifts unpredictably as the hands move.
            if (level.Data.TryNearestLiveVertex(point.x, point.y, point.z,
                                                out float bestSqr, out _, AboveBias))
                return Mathf.Sqrt(bestSqr);

            // No live geometry at all: this storey cannot be grabbed.
            return float.MaxValue;
        }

        // --- Active level --------------------------------------------------------

        public void SetActiveIndex(int index)
        {
            if (FindLevel(index) == null) return;
            ActiveIndex = index;
            ApplyLevelVisuals();
        }

        /// <summary>
        /// Light up the storey being carried by the two-handed grab, or none (null).
        /// Called by FloorPlaceTool when a grab starts and ends. The carried storey
        /// need not be the active one — the grab picks the surface nearest the hands.
        /// </summary>
        public void SetGrabbedLevel(FloorLevel level)
        {
            if (_grabbed == level) return;
            _grabbed = level;
            ApplyLevelVisuals();
        }

        /// <summary>
        /// Select the storey above (direction &gt; 0) or below the active one, by
        /// where the storeys REALLY are, clamped to what exists.
        ///
        /// ⚠ NOT BY LevelIndex. The index is assigned once, from BaseHeight, when a
        /// storey is created — and BaseHeight is only a nominal plane. Lifting a storey
        /// with both hands moved its vertices without touching either, so after a few
        /// lifts "up" stepped through creation order (1-2-3) rather than height. The
        /// order here is the mean height of each storey's live surface, measured now;
        /// equal heights fall back to the index so the order is total and stable.
        /// </summary>
        public void StepActive(int direction)
        {
            if (_levels.Count == 0) return;

            _byHeight.Clear();
            for (int i = 0; i < _levels.Count; i++)
                if (_levels[i] != null) _byHeight.Add(_levels[i]);

            _heightCache.Clear();
            foreach (var lvl in _byHeight) _heightCache[lvl] = SurfaceHeight(lvl);

            _byHeight.Sort((a, b) =>
            {
                int byHeight = _heightCache[a].CompareTo(_heightCache[b]);
                return byHeight != 0 ? byHeight : a.LevelIndex.CompareTo(b.LevelIndex);
            });

            int cur = _byHeight.FindIndex(l => l.LevelIndex == ActiveIndex);
            if (cur < 0) cur = 0;

            int next = Mathf.Clamp(cur + (direction > 0 ? 1 : -1), 0, _byHeight.Count - 1);
            ActiveIndex = _byHeight[next].LevelIndex;
            ApplyLevelVisuals();
        }

        private readonly List<FloorLevel> _byHeight = new();
        private readonly Dictionary<FloorLevel, float> _heightCache = new();

        /// <summary>
        /// Where a storey really is: the mean height of its live surface, in the
        /// level's own space (every level shares the pivot, so these compare directly).
        /// Falls back to BaseHeight for a level with no live geometry.
        /// </summary>
        public static float SurfaceHeight(FloorLevel level)
        {
            var data = level != null ? level.Data : null;
            if (data == null) return level != null ? level.BaseHeight : 0f;

            double sum = 0;
            int count = 0;
            for (int t = 0; t < data.TriangleCapacity; t++)
            {
                if (!data.IsLive(t)) continue;
                sum += data.VY(data.TV(t, 0)) + data.VY(data.TV(t, 1)) + data.VY(data.TV(t, 2));
                count += 3;
            }

            return count > 0 ? (float)(sum / count) : level.BaseHeight;
        }

        /// <summary>
        /// Show or hide every storey's SURFACE while the floor mode is open. The mode
        /// works on the wireframe — a lit surface under the grid was two pictures of the
        /// same floor. Colliders are untouched: the tools still aim at them.
        ///
        /// ⚠ "Hidden" keeps the ACTIVE storey's renderer on, transparent everywhere
        /// except the tool's disc (see ApplyLevelVisuals). The disc is drawn only by the
        /// surface shader; switching the renderer off left the grid's crosses as the sole
        /// trace of it, and those are binary per lattice node — the disc flickered as the
        /// hand moved and vanished entirely below ~0.35 m radius.
        /// </summary>
        public void SetSurfaceHidden(bool hidden)
        {
            if (_surfaceHidden == hidden) return;
            _surfaceHidden = hidden;
            ApplyLevelVisuals();
        }

        private bool _surfaceHidden;

        /// <summary>
        /// Dim inactive storeys and stop them responding to the brush disc.
        ///
        /// Via MaterialPropertyBlock, never renderer.material: the latter
        /// instantiates and leaks one material per level, and breaks batching.
        /// </summary>
        /// <summary>The level material's own value, or the shader default without one.</summary>
        private float MaterialFloat(int id, float fallback) =>
            _levelMaterial != null && _levelMaterial.HasProperty(id) ? _levelMaterial.GetFloat(id) : fallback;

        private void ApplyLevelVisuals()
        {
            _mpb ??= new MaterialPropertyBlock();

            for (int i = 0; i < _levels.Count; i++)
            {
                var lvl = _levels[i];
                if (lvl == null) continue;

                var mr = lvl.GetComponent<MeshRenderer>();
                if (mr == null) continue;

                bool active = lvl.LevelIndex == ActiveIndex;
                bool grabbed = lvl == _grabbed && !_viewOverride;

                // Floor mode: only the tool's disc on the active storey. The dollhouse
                // model shows its storeys whatever the mode was.
                bool discOnly = _surfaceHidden && !_viewOverride;
                mr.enabled = !discOnly || active;

                mr.GetPropertyBlock(_mpb);
                _mpb.SetFloat(MinAlphaId, discOnly ? 0f
                                          : _viewOverride ? _viewOverrideAlpha
                                          : grabbed ? GrabbedAlpha
                                          : active ? _activeAlpha : _inactiveAlpha);
                _mpb.SetFloat(RespondId, active ? 1f : 0f);

                // The hand-ray spot (0.9 m) would ring the 0.5 m tool disc, and the
                // player's pool would light the floor under the feet — neither belongs
                // on a disc-only surface. Written back from the material otherwise: a
                // value set in a property block stays set, as with the fade below.
                _mpb.SetFloat(HandRadiusScaleId, discOnly ? 0f : MaterialFloat(HandRadiusScaleId, 5f));
                _mpb.SetFloat(PlayerRadiusScaleId, discOnly ? 0f : MaterialFloat(PlayerRadiusScaleId, 1f));

                // The carried storey drops the distance fade, so the whole slab shows
                // at Grabbed Alpha rather than only the patch near the player's feet.
                // Written for EVERY level, mirroring ApplyFadeRange: a value set in a
                // property block stays set, so the release must write the normal one
                // back, and the block would otherwise hide the material's own toggle.
                _mpb.SetFloat(FadeEnabledId, _viewOverride || grabbed ? 0f : 1f);

                mr.SetPropertyBlock(_mpb);

                // DIAGNOSTIC, remove once the brightness question is settled.
                //
                // Reads the values BACK rather than printing what was just written:
                // the point is to catch the case where the write does not stick or is
                // overridden, which printing the intent cannot show. Also reports the
                // material's own fade range and whether this renderer really uses the
                // material FloorSystem thinks it does.
                if (active)
                {
                    var read = new MaterialPropertyBlock();
                    mr.GetPropertyBlock(read);

                    Debug.Log($"[FloorVis] '{mr.name}' mat='{mr.sharedMaterial?.name}' " +
                              $"shader='{mr.sharedMaterial?.shader?.name}' | " +
                              $"MPB _MinAlpha={read.GetFloat(MinAlphaId):F2} " +
                              $"(wrote {_activeAlpha:F2}) | " +
                              $"material _MinAlpha=" +
                              (mr.sharedMaterial != null && mr.sharedMaterial.HasProperty(MinAlphaId)
                                   ? mr.sharedMaterial.GetFloat(MinAlphaId).ToString("F2") : "n/a") +
                              $" | fade on=" +
                              (mr.sharedMaterial != null && mr.sharedMaterial.HasProperty(FadeEnabledId)
                                   ? mr.sharedMaterial.GetFloat(FadeEnabledId).ToString("F0") : "n/a") +
                              $" near=" +
                              (mr.sharedMaterial != null && mr.sharedMaterial.HasProperty(FadeNearId)
                                   ? mr.sharedMaterial.GetFloat(FadeNearId).ToString("F1") : "n/a") +
                              $" far=" +
                              (mr.sharedMaterial != null && mr.sharedMaterial.HasProperty(FadeFarId)
                                   ? mr.sharedMaterial.GetFloat(FadeFarId).ToString("F1") : "n/a"));
                }
            }
        }

        // --- Load ----------------------------------------------------------------

        /// <summary>
        /// Idempotent: make sure every level's mesh and collider are built and in
        /// the physics scene.
        ///
        /// Called from FloorDataTag.ApplyParameters AND defensively from
        /// RoomSaveManager.Load before WallJointRegistry.WeldAll(), because welding
        /// re-seats walls with downward raycasts against the floor. If the floor's
        /// collider is not cooked by then, every wall in the room ends up floating.
        /// </summary>
        public void EnsureLoaded()
        {
            for (int i = 0; i < _levels.Count; i++)
                _levels[i]?.Rebuild(withCollider: true);
        }

        /// <summary>Capture every storey for a room file.</summary>
        public VRMP.Floor.Save.FloorSaveData CaptureSave()
        {
            SortLevels();

            var save = new VRMP.Floor.Save.FloorSaveData { activeIndex = ActiveIndex };

            for (int i = 0; i < _levels.Count; i++)
            {
                string encoded = VRMP.Floor.Save.FloorCodec.Encode(_levels[i]);
                if (!string.IsNullOrEmpty(encoded)) save.levels.Add(encoded);
            }

            return save;
        }

        /// <summary>
        /// Restore every storey from a room file. A null or empty payload leaves the
        /// scene's authored floor exactly as it is, which is what a save written
        /// before the floor existed must do.
        /// </summary>
        public void ApplySave(VRMP.Floor.Save.FloorSaveData save)
        {
            if (save?.levels == null || save.levels.Count == 0) return;

            // Take the existing levels apart first. Reusing them would leave any
            // storey the save does not mention still standing.
            for (int i = 0; i < _levels.Count; i++)
                if (_levels[i] != null) Destroy(_levels[i].gameObject);
            _levels.Clear();

            // Removed storeys only lived on for undo, and a load clears the undo stack.
            for (int i = 0; i < _detached.Count; i++)
                if (_detached[i] != null) Destroy(_detached[i].gameObject);
            _detached.Clear();

            for (int i = 0; i < save.levels.Count; i++)
            {
                // The index and base height are inside the blob; these are only
                // placeholders until FloorCodec.Decode overwrites them.
                var lvl = CreateLevelObject(i, 0f);

                if (!VRMP.Floor.Save.FloorCodec.Decode(save.levels[i], lvl))
                {
                    // Decode already logged why. Drop the empty level rather than
                    // leaving an invisible collider-less object in the scene.
                    _levels.Remove(lvl);
                    Destroy(lvl.gameObject);
                    continue;
                }

                lvl.gameObject.name = $"FloorLevel {lvl.LevelIndex}";
            }

            SortLevels();

            ActiveIndex = FindLevel(save.activeIndex) != null
                ? save.activeIndex
                : (_levels.Count > 0 ? _levels[0].LevelIndex : 0);

            // Saves from before the base flag carry none: the lowest storey takes it.
            EnsureBase();

            EnsureLoaded();
            ApplyLevelVisuals();
        }

        /// <summary>
        /// WORLD height of the active level at a WORLD XZ, for tools.
        ///
        /// ⚠ The level's vertices are in its OWN space, and the level sits under
        /// WorldPivot, which Room Setup moves up, down and around. Passing world XZ
        /// straight into the mesh and handing its local Y back as world — what this
        /// used to do — was right only until the room was first repositioned.
        /// </summary>
        public bool TrySampleActiveHeight(float x, float z, out float y)
        {
            y = 0f;
            var lvl = ActiveLevel;
            if (lvl == null) return false;

            Transform tf = lvl.transform;
            Vector3 lp = tf.InverseTransformPoint(new Vector3(x, 0f, z));
            if (!lvl.TrySampleHeight(lp.x, lp.z, out float ly)) return false;

            y = tf.TransformPoint(new Vector3(lp.x, ly, lp.z)).y;
            return true;
        }

        /// <summary>
        /// Where a world ray that MISSED the floor meets the active storey's level,
        /// for growing floor past its edge. False when the ray never gets there
        /// within <paramref name="maxDistance"/> (world metres).
        /// </summary>
        public bool TryAimPastEdge(Ray worldRay, float maxDistance, out Vector3 worldPoint)
        {
            worldPoint = default;
            var lvl = ActiveLevel;
            return lvl != null && TryAimPastEdge(lvl, worldRay, maxDistance, out worldPoint);
        }

        /// <summary>
        /// The ray against a horizontal plane at the height of the REAL FLOOR NEAREST
        /// to where it is pointing — not against BaseHeight, and not in world space.
        ///
        /// TWO BUGS LIVED HERE. The plane was at world Y = BaseHeight, but BaseHeight
        /// is in the level's own space: once Room Setup lowered the room (it moves
        /// WorldPivot), the plane sat that much above the floor, and every cell grown
        /// past the edge came out raised by the same amount. And BaseHeight is only
        /// the storey's nominal plane: pointing past the edge of a raised patch, the
        /// player means that patch's height, not the plane's.
        ///
        /// So the ray is taken into level space, meets BaseHeight once to find roughly
        /// where it points, and is then re-intersected at the height of the nearest
        /// live vertex there. Moving the plane moves the point, so that repeats until
        /// the nearest vertex stops changing — two or three rounds.
        /// </summary>
        public static bool TryAimPastEdge(FloorLevel lvl, Ray worldRay, float maxDistance,
                                          out Vector3 worldPoint)
        {
            worldPoint = default;
            if (lvl == null) return false;

            Transform tf = lvl.transform;
            Vector3 o = tf.InverseTransformPoint(worldRay.origin);
            Vector3 d = tf.InverseTransformDirection(worldRay.direction);

            // Parallel to the floor: no intersection worth reporting.
            if (Mathf.Abs(d.y) < 1e-4f) return false;

            float h = lvl.BaseHeight;
            bool found = false;
            Vector3 best = default;

            for (int round = 0; round < 4; round++)
            {
                float t = (h - o.y) / d.y;
                if (t <= 0f) break;          // floor at this height is behind the hand

                Vector3 p = o + d * t;
                found = true;
                best = p;

                if (!NearestLiveHeight(lvl.Data, p.x, p.z, out float y)) break;
                if (Mathf.Abs(y - h) < 1e-4f) break;
                h = y;
            }

            if (!found) return false;

            worldPoint = tf.TransformPoint(best);
            return (worldPoint - worldRay.origin).sqrMagnitude <= maxDistance * maxDistance;
        }

        /// <summary>Height of the live vertex nearest to (x,z) in plan, level space.
        /// Only vertices of live triangles: a cut-out or undone patch keeps its
        /// vertices, at whatever height they had, and must not steer the aim.</summary>
        private static bool NearestLiveHeight(FloorMeshData data, float x, float z, out float y)
        {
            y = 0f;
            if (data == null) return false;

            float bestD2 = float.MaxValue;
            for (int t = 0; t < data.TriangleCapacity; t++)
            {
                if (!data.IsLive(t)) continue;
                for (int k = 0; k < 3; k++)
                {
                    int v = data.TV(t, k);
                    float dx = data.VX(v) - x, dz = data.VZ(v) - z;
                    float d2 = dx * dx + dz * dz;
                    if (d2 < bestD2) { bestD2 = d2; y = data.VY(v); }
                }
            }
            return bestD2 < float.MaxValue;
        }
    }
}
