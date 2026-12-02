// AirSpawner.cs
// The "air portal": produces FLYING mobs on a timer and owns their lifetime. Goes on
// [ B ] GAME - Air Portal.prefab. A deliberate copy of Spawner's lifecycle — read its header
// for why the spawner (not the agent) despawns, and why it refuses to spawn without a grid —
// with two differences:
//
//   It snaps to the FLYING grid, and spawns at the portal's height clamped into the gap
//   found there, so a portal placed on a shelf releases its drones at the shelf.
//
//   It takes a LIST of prefabs and picks one per spawn. Today that is the melee drone; a
//   ranged one goes in the same list without a second portal type.

using System.Collections.Generic;
using UnityEngine;
using VRMP.Core;
using VRMP.Navigation;

namespace VRMP.Game
{
    [DisallowMultipleComponent]
    public class AirSpawner : MonoBehaviour
    {
        [Header("What to spawn")]
        [Tooltip("Flying mob prefabs; one is picked at random per spawn. Each needs AirAgent.")]
        [SerializeField] private GameObject[] _agentPrefabs = new GameObject[0];

        [Header("Rate")]
        [Min(0.1f)] [SerializeField] private float _interval = 6f;
        [Min(0f)] [SerializeField] private float _firstDelay = 2f;
        [Min(1)] [SerializeField] private int _maxAlive = 3;

        [Header("Placement")]
        [Tooltip("Metres above the portal the drone appears, before clamping into the gap.")]
        [SerializeField] private float _spawnHeight = 0.6f;

        [Tooltip("How far from the portal to look for the flying grid, in cells.")]
        [Min(1)] [SerializeField] private int _snapRadiusCells = 30;

        private readonly List<GameObject> _alive = new();
        private float _nextSpawnAt = -1f;
        private bool _wasPlaying;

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

        private void ClampSettings()
        {
            if (_interval < 0.1f) _interval = 6f;
            if (_maxAlive < 1) _maxAlive = 3;
            if (_snapRadiusCells < 1) _snapRadiusCells = 30;
        }

        private void OnDisable() => DespawnAll();

        private void Update()
        {
            string notPlaying = GameRuntime.Reason();

            if (notPlaying != null)
            {
                if (_wasPlaying)
                {
                    _wasPlaying = false;
                    Debug.Log($"[VRMP] AirSpawner '{name}' stopped: {notPlaying}.");
                    DespawnAll();
                }
                return;
            }

            if (!_wasPlaying)
            {
                _wasPlaying = true;
                _nextSpawnAt = Time.time + _firstDelay;
                Debug.Log($"[VRMP] AirSpawner '{name}' started; first drone in {_firstDelay}s.");

                // Same clean restart as the ground spawner — a room with only an air portal
                // must heal its nexus too.
                for (int i = 0; i < GameRegistry.Nexuses.Count; i++)
                    GameRegistry.Nexuses[i]?.ResetHealth();
            }

            bool anyNexus = false;
            for (int i = 0; i < GameRegistry.Nexuses.Count; i++)
            {
                var n = GameRegistry.Nexuses[i];
                if (n != null && n.IsAlive) { anyNexus = true; break; }
            }
            if (!anyNexus) return;

            Prune();

            if (_alive.Count >= _maxAlive) return;
            if (Time.time < _nextSpawnAt) return;

            TrySpawn();
        }

        private void TrySpawn()
        {
            _nextSpawnAt = Time.time + _interval;

            var prefab = Pick();
            if (prefab == null)
            {
                Debug.LogWarning($"[VRMP] AirSpawner '{name}' has no drone prefab — run " +
                                 "Tools ▸ VRMP ▸ Setup Air Drones, or assign one in the inspector.");
                return;
            }

            var air = GameContext.Get<AirNavigationSystem>();
            var grid = air != null ? air.Grid : null;
            if (grid == null || grid.Count == 0)
            {
                Debug.LogWarning($"[VRMP] AirSpawner '{name}': the flying grid is empty — open " +
                                 "navigation mode, switch to Air and bake or paint it.");
                return;
            }

            // The grid is in pivot space (NavSpace); the portal is a world transform.
            var want = NavSpace.ToLocal(transform.position + Vector3.up * _spawnHeight);
            if (!grid.TryFindNearest(want, _snapRadiusCells, out int slot))
            {
                Debug.LogWarning($"[VRMP] AirSpawner '{name}': no passable flying node within " +
                                 $"{_snapRadiusCells} cells of {want:F2} (grid has {grid.Count}). " +
                                 "Paint air around the portal.");
                return;
            }

            float r = air.AgentSize * 0.5f;
            float y = Mathf.Clamp(want.y, grid.GetFloor(slot) + r, grid.GetCeil(slot) - r);
            var at = NavSpace.ToWorld(grid.WorldOf(slot, y));

            var go = Instantiate(prefab, at, transform.rotation);
            go.name = $"{prefab.name} (from {name})";

            if (go.GetComponent<AirAgent>() == null)
                Debug.LogError($"[VRMP] Spawned '{go.name}' has NO AirAgent — it will never fly.");

            // Not part of the room, not furniture — see Spawner.TrySpawn.
            var tag = go.GetComponent<VRMP.Build.PlacedBlockTag>();
            if (tag != null) Destroy(tag);
            var drag = go.GetComponent<VRMP.Build.Draggable>();
            if (drag != null) Destroy(drag);
            var selectable = go.GetComponent<VRMP.Modes.Selectable>();
            if (selectable != null) Destroy(selectable);

            Physics.SyncTransforms();

            _alive.Add(go);
            Debug.Log($"[VRMP] AirSpawner '{name}' spawned '{go.name}' at {at:F2} " +
                      $"(alive {_alive.Count}/{_maxAlive}).");
        }

        private GameObject Pick()
        {
            if (_agentPrefabs == null || _agentPrefabs.Length == 0) return null;

            int start = Random.Range(0, _agentPrefabs.Length);
            for (int i = 0; i < _agentPrefabs.Length; i++)
            {
                var p = _agentPrefabs[(start + i) % _agentPrefabs.Length];
                if (p != null) return p;
            }
            return null;
        }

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
