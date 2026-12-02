// Spawner.cs
// Produces mobs on a timer and owns their lifetime. Goes on [ B ] GAME - Portal.prefab.
//
// It is an ordinary placed block, so there may be several, they can be dragged mid-wave,
// and deleting one must take its mobs with it — which is why this component OWNS the
// agents it made rather than letting them fend for themselves.
//
// ⚠ THE SPAWNER DESPAWNS, NOT THE AGENT.
// Agents disappear in edit modes by request. Doing that from the agent (self-destruct when
// not playing) would be simpler and is wrong: the spawner's live count would be decremented
// by objects destroying themselves behind its back, and for one frame the two would
// disagree about how many mobs exist. The owner destroys them and clears its own list in
// the same breath.
//
// ⚠ IT WILL NOT SPAWN WITHOUT A NAVMESH.
// A mob dropped into a room with no navigation data cannot path anywhere, so it would
// stand on the portal forever looking broken. Requiring mesh under the spawner turns that
// into a clear, loggable condition — and "paint some navigation first" is an instruction
// the player can act on.

using System.Collections.Generic;
using UnityEngine;
using VRMP.Core;
using VRMP.Navigation;

namespace VRMP.Game
{
    [DisallowMultipleComponent]
    public class Spawner : MonoBehaviour
    {
        [Header("What to spawn")]
        [Tooltip("The agent prefab. Assign [ B ] GAME - Bots.prefab.")]
        [SerializeField] private GameObject _agentPrefab;

        [Header("Rate")]
        [Tooltip("Seconds between spawns.")]
        [Min(0.1f)]
        [SerializeField] private float _interval = 5f;

        [Tooltip("Seconds to wait before the FIRST spawn after play begins. Gives the " +
                 "player a moment after leaving edit mode before a mob appears.")]
        [Min(0f)]
        [SerializeField] private float _firstDelay = 1f;

        [Tooltip("How many of THIS spawner's mobs may be alive at once. Each spawner " +
                 "counts its own, so three portals at 3 each is nine mobs.")]
        [Min(1)]
        [SerializeField] private int _maxAlive = 3;

        [Header("Placement")]
        [Tooltip("Metres above the spawner the mob appears. The navmesh point under the " +
                 "portal is used when one is found, so this is only the lift off that " +
                 "surface.")]
        [SerializeField] private float _spawnLift = 0.05f;

        [Tooltip("How far from the portal to look for a navmesh point, in GRID CELLS.")]
        [Min(1)]
        [SerializeField] private int _snapRadiusCells = 30;

        [Tooltip("Height window for that search, in metres.")]
        [Min(0.05f)]
        [SerializeField] private float _snapHeightTolerance = 2f;

        private readonly List<GameObject> _alive = new();
        private float _nextSpawnAt = -1f;
        private bool _wasPlaying;
        private bool _reportedNoNexus;

        /// <summary>How many of this spawner's mobs are alive. Read by the diagnostics.</summary>
        public int AliveCount
        {
            get
            {
                Prune();
                return _alive.Count;
            }
        }

        private void Awake() => ClampSettings();

        private void OnValidate() => ClampSettings();

        /// <summary>
        /// Repair settings that cannot work at zero.
        ///
        /// Same trap as NavAgent and NavigationSystem: a prefab serialized before a field
        /// existed loads that field as the TYPE DEFAULT, not the C# initialiser. Here
        /// _maxAlive = 0 would cap the wave at nothing and _snapRadiusCells = 0 would find
        /// no ground — both silent.
        /// </summary>
        private void ClampSettings()
        {
            if (_interval < 0.1f) _interval = 5f;
            if (_maxAlive < 1) _maxAlive = 3;
            if (_snapRadiusCells < 1) _snapRadiusCells = 30;
            if (_snapHeightTolerance < 0.05f) _snapHeightTolerance = 2f;
        }

        private void OnEnable() => GameRegistry.Register(this);

        private void OnDisable()
        {
            GameRegistry.Unregister(this);

            // Deleting the portal takes its mobs with it. Otherwise they would keep walking
            // to the nexus with nothing left that could ever clean them up.
            DespawnAll();
        }

        private void Update()
        {
            string notPlaying = GameRuntime.Reason();

            if (notPlaying != null)
            {
                // Logged on the TRANSITION only, never per frame. Without it a spawner
                // that is simply gated looks exactly like a broken one: it does nothing
                // and says nothing, because every other diagnostic it has lives further
                // down this method.
                if (_wasPlaying)
                {
                    _wasPlaying = false;
                    Debug.Log($"[VRMP] Spawner '{name}' stopped: {notPlaying}.");
                    DespawnAll();
                }
                return;
            }

            // Entering play: start the wave fresh rather than resuming a countdown from
            // before the player went off to build. Nexuses are healed here for the same
            // reason — editing and coming back is a clean restart, not a resumed fight.
            if (!_wasPlaying)
            {
                _wasPlaying = true;
                _nextSpawnAt = Time.time + _firstDelay;
                Debug.Log($"[VRMP] Spawner '{name}' started; first mob in {_firstDelay}s.");

                for (int i = 0; i < GameRegistry.Nexuses.Count; i++)
                    GameRegistry.Nexuses[i]?.ResetHealth();
            }

            // ⚠ NO LIVING NEXUS: THE ROUND IS OVER, SO STOP MAKING MOBS.
            //
            // Without this the spawner keeps producing mobs that immediately find no
            // target and stand still, which reads as "mobs spawn and freeze" — the mobs
            // are fine, there is simply nothing left to attack. Said once, on the
            // transition, and the wave resumes by itself if a nexus is placed or healed.
            bool anyNexus = false;
            for (int i = 0; i < GameRegistry.Nexuses.Count; i++)
            {
                var n = GameRegistry.Nexuses[i];
                if (n != null && n.IsAlive) { anyNexus = true; break; }
            }

            if (!anyNexus)
            {
                if (!_reportedNoNexus)
                {
                    _reportedNoNexus = true;
                    Debug.Log($"[VRMP] Spawner '{name}': no living nexus — wave halted. " +
                              "Place a nexus, or leave and re-enter play to restart.");
                }
                return;
            }

            _reportedNoNexus = false;

            Prune();

            if (_alive.Count >= _maxAlive) return;
            if (Time.time < _nextSpawnAt) return;

            TrySpawn();
        }

        private void TrySpawn()
        {
            if (_agentPrefab == null)
            {
                // Once per interval rather than per frame, and it names the fix.
                _nextSpawnAt = Time.time + _interval;
                Debug.LogWarning($"[VRMP] Spawner '{name}' has no agent prefab assigned — " +
                                 "assign [ B ] GAME - Bots.prefab in the inspector.");
                return;
            }

            var system = GameContext.Get<NavigationSystem>();
            if (system == null || system.Grid == null || system.Grid.Count == 0)
            {
                _nextSpawnAt = Time.time + _interval;

                // Was silent, which made "mobs stopped spawning" indistinguishable from
                // "the spawner is broken". Say which of the two it is.
                Debug.LogWarning($"[VRMP] Spawner '{name}': no navigation grid " +
                                 $"(system={(system == null ? "missing" : "present")}, " +
                                 $"points={(system?.Grid?.Count ?? 0)}). " +
                                 "Paint or bake navigation first.");
                return;
            }

            // Spawn ON the mesh, not at the portal's own origin. The portal is placed by
            // hand and may sit slightly above or inside the floor; starting the mob at a
            // real navmesh point means its very first path query already succeeds.
            // The grid is in pivot space (NavSpace); the portal is a world transform.
            if (!system.Grid.TryFindNearest(NavSpace.ToLocal(transform.position), _snapRadiusCells,
                                            _snapHeightTolerance, out var cell, out float y))
            {
                _nextSpawnAt = Time.time + _interval;

                // Names the numbers, because the usual cause is a PASSABLE point not
                // existing near the portal rather than the grid being empty: the bake
                // drops impassable points, so a portal standing on a one-cell spur can
                // lose its ground while the rest of the mesh is fine.
                Debug.LogWarning($"[VRMP] Spawner '{name}': no PASSABLE navigation point " +
                                 $"within {_snapRadiusCells} cells / " +
                                 $"{_snapHeightTolerance} m of {transform.position} " +
                                 $"(grid has {system.Grid.Count} points). " +
                                 "Paint navigation around the portal.");
                return;
            }

            var at = NavSpace.ToWorld(system.Grid.WorldOf(cell, y)) + Vector3.up * _spawnLift;

            var go = Instantiate(_agentPrefab, at, transform.rotation);
            go.name = $"{_agentPrefab.name} (from {name})";

            // ⚠ A MOB WITHOUT NavAgent SPAWNS AND THEN JUST STANDS THERE, which looks
            // exactly like broken pathfinding. The component has to be added in the editor
            // — prefabs cannot be edited from text — so the code cannot fix this, only
            // name it, and naming it is worth a GetComponent per spawn.
            if (go.GetComponent<NavAgent>() == null)
                Debug.LogError($"[VRMP] Spawned '{go.name}' has NO NavAgent component — " +
                               "it will never move. Add NavAgent (and AgentAttack) to " +
                               $"'{_agentPrefab.name}' in the editor.");
            else if (go.GetComponent<AgentAttack>() == null)
                Debug.LogWarning($"[VRMP] Spawned '{go.name}' has no AgentAttack — it will " +
                                 "walk to the nexus but never damage it.");

            // A mob is NOT part of the room. Stripping the block tag keeps it out of the
            // save file and out of anything that walks placed blocks; leaving it on would
            // write wandering mobs into the room's block list.
            var tag = go.GetComponent<VRMP.Build.PlacedBlockTag>();
            if (tag != null) Destroy(tag);

            // A mob is not furniture either. The prefab carries Draggable and Selectable
            // because it is authored as a placeable block, but a mob the player can grab
            // out of the air and drop somewhere else fights NavAgent for its own
            // transform, and one they can select shows edit handles on a moving target.
            var drag = go.GetComponent<VRMP.Build.Draggable>();
            if (drag != null) Destroy(drag);

            var selectable = go.GetComponent<VRMP.Modes.Selectable>();
            if (selectable != null) Destroy(selectable);

            // AutoSyncTransforms is off project-wide, so a freshly placed collider is not
            // visible to raycasts until this runs — including the navigation brush's.
            Physics.SyncTransforms();

            _alive.Add(go);
            _nextSpawnAt = Time.time + _interval;

            // The success path was the only one that said nothing, which made "did it
            // spawn at all?" unanswerable from the log — the exact question that mattered.
            Debug.Log($"[VRMP] Spawner '{name}' spawned '{go.name}' at {at} " +
                      $"(alive {_alive.Count}/{_maxAlive}).");
        }

        /// <summary>Drop references to mobs that no longer exist.</summary>
        private void Prune()
        {
            for (int i = _alive.Count - 1; i >= 0; i--)
                if (_alive[i] == null) _alive.RemoveAt(i);
        }

        private void DespawnAll()
        {
            for (int i = 0; i < _alive.Count; i++)
                if (_alive[i] != null) Destroy(_alive[i]);

            _alive.Clear();
        }
    }
}
