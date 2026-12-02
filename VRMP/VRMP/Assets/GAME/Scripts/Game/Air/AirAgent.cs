// AirAgent.cs
// A flying mob: follows the flying grid's field to the nearest nexus and attacks it.
// The air twin of NavAgent — transform-driven, no Rigidbody, gated on GameRuntime.
//
// WHERE IT FLIES, HORIZONTALLY: down the shared AirFlowField, aiming at the furthest node a
// few steps ahead that a sphere of its size can reach in a straight line. Same look-ahead
// idea as the ground agent, with a physics sphere cast instead of a grid walk, because air
// has no surface to walk.
//
// AT WHICH HEIGHT: a cruise height above the floor of the gap it is in, plus a slow drift so
// it never holds one altitude for long (the requested "constantly changes height"). That
// wish is CLAMPED by every constraint along the way:
//   - the gap itself, minus the flyer's radius at both ends;
//   - every LINK BAND between here and the look-ahead target. Crossing a window means the
//     band is sill-to-lintel, so the clamp is what makes the drone line up with the window
//     before it gets there. If two bands along the chain do not overlap, the look-ahead
//     stops before the second one and the drone takes them one at a time.
//
// NO PATH TO THE NEXUS (the room is sealed, or the grid around the nexus is missing): it
// flies to the reachable node CLOSEST to the nexus and hovers there, found once by a
// breadth-first search from where it is. That is where a ranged variant will later shoot
// from; a melee one at least presses against the nearest opening instead of idling.
//
// DODGING and ranged attacks are later stages; nothing here aims at them yet.

using System.Collections.Generic;
using UnityEngine;
using VRMP.Core;
using VRMP.Navigation;

namespace VRMP.Game
{
    [DisallowMultipleComponent]
    public class AirAgent : MonoBehaviour
    {
        [Header("Movement")]
        [Min(0.1f)] [SerializeField] private float _speed = 1.6f;
        [Min(10f)] [SerializeField] private float _turnSpeed = 300f;

        [Tooltip("Seconds for the altitude to catch up with its target. Higher = floatier.")]
        [Range(0.05f, 2f)] [SerializeField] private float _verticalSmoothing = 0.45f;

        [Header("Altitude")]
        [Tooltip("Preferred height above the floor of the gap it is flying in, metres.")]
        [Min(0.2f)] [SerializeField] private float _cruiseHeight = 1.4f;

        [Tooltip("How far the altitude wanders around the cruise height, metres.")]
        [Min(0f)] [SerializeField] private float _driftAmplitude = 0.4f;

        [Tooltip("Seconds for one slow altitude wander.")]
        [Min(0.5f)] [SerializeField] private float _driftPeriod = 5f;

        [Tooltip("Hover bob while attacking or waiting, metres.")]
        [Min(0f)] [SerializeField] private float _bobAmplitude = 0.05f;

        [Header("Path")]
        [Range(1, 24)] [SerializeField] private int _lookAheadNodes = 10;

        [Tooltip("How far to look for the grid around the drone, in cells.")]
        [Range(1, 80)] [SerializeField] private int _snapRadiusCells = 20;

        [Header("Crowd")]
        [Tooltip("Drones closer than this push apart, metres.")]
        [Min(0f)] [SerializeField] private float _separation = 0.45f;

        private static readonly List<AirAgent> _all = new();

        private AirMeleeAttack _attack;
        private float _verticalVelocity;
        private float _driftSeed;

        // AirNavigationSystem.GroundClearance, refreshed every Update.
        private float _floorLift = AirSampler.DefaultGroundClearance;
        private Vector3 _lastPos;

        // Fallback route when the field does not reach this drone.
        private readonly List<int> _fallback = new();
        private int _fallbackVersion = -1;
        private Nexus _fallbackFor;

        private readonly int[] _farScratch = new int[AirGrid.MaxNeighbours];
        private readonly Vector2[] _bandScratch = new Vector2[AirGrid.MaxNeighbours];
        private static readonly RaycastHit[] _castHits = new RaycastHit[16];

        private string _lastWarning;

        /// <summary>World velocity this frame — DroneVisual tilts by it.</summary>
        public Vector3 Velocity { get; private set; }

        /// <summary>The flyer's radius — the grid was baked for this size.</summary>
        public float Radius
        {
            get
            {
                var air = GameContext.Get<AirNavigationSystem>();
                return air != null ? air.AgentSize * 0.5f : 0.15f;
            }
        }

        private void Awake()
        {
            _attack = GetComponent<AirMeleeAttack>();
            _driftSeed = Random.value * 100f;
            ClampSettings();
        }

        private void OnValidate() => ClampSettings();

        // Same serialized-zero trap as every other component here: a prefab saved before a
        // field existed loads it as 0, not as the initialiser.
        private void ClampSettings()
        {
            if (_speed < 0.1f) _speed = 1.6f;
            if (_turnSpeed < 10f) _turnSpeed = 300f;
            if (_verticalSmoothing < 0.05f) _verticalSmoothing = 0.45f;
            if (_cruiseHeight < 0.2f) _cruiseHeight = 1.4f;
            if (_driftPeriod < 0.5f) _driftPeriod = 5f;
            if (_lookAheadNodes < 1) _lookAheadNodes = 10;
            if (_snapRadiusCells < 1) _snapRadiusCells = 20;
        }

        private void OnEnable()
        {
            _all.Add(this);
            _lastPos = transform.position;
        }

        private void OnDisable() => _all.Remove(this);

        private void Update()
        {
            if (!GameRuntime.IsPlaying) return;

            var air = GameContext.Get<AirNavigationSystem>();
            var grid = air != null ? air.Grid : null;
            var nexus = GameRegistry.NearestNexus(transform.position);
            var pos = transform.position;

            if (grid == null || grid.Count == 0 || nexus == null)
            {
                Hover(pos, pos.y);
                Warn(grid == null || grid.Count == 0 ? "no flying grid" : null);
                return;
            }

            float r = air.AgentSize * 0.5f;

            // The body stays GroundClearance above any floor — the same margin the grid's
            // links were probed with, so the drone never dips below the band it was given.
            _floorLift = air.GroundClearance;

            // In reach: strike, face it, hover.
            if (_attack != null && _attack.InRange(nexus))
            {
                _attack.Tick(nexus);
                Face(nexus.AimPoint - pos);
                Hover(pos, pos.y);
                return;
            }

            // ⚠ STEERING IS IN PIVOT SPACE, MOVEMENT IN WORLD. The grid lives in the room's
            // frame (NavSpace) so it follows Room Setup; the drone is a world transform. All
            // grid reasoning below uses posL, and the target goes back to world at the end.
            var posL = NavSpace.ToLocal(pos);

            if (!grid.TryFindNearest(posL, _snapRadiusCells, out int here))
            {
                Hover(pos, pos.y);
                Warn($"off the flying grid at {pos:F2}");
                return;
            }

            float reach = _attack != null ? _attack.Range : 0.35f;
            var field = AirFields.For(nexus, grid, reach, r);

            Vector3 targetL;
            if (field != null && field.TryGetDistance(here, out int d) && d > 0)
            {
                targetL = LookAhead(grid, field, here, posL, r, air.SourceMask);
                _lastWarning = null;
            }
            else if (field != null && field.TryGetDistance(here, out d) && d == 0)
            {
                // On a goal node but not yet in reach — close the last gap directly.
                var aimL = NavSpace.ToLocal(nexus.AimPoint);
                float y = Mathf.Clamp(aimL.y, grid.GetFloor(here) + _floorLift + r, grid.GetCeil(here) - r);
                targetL = Vector3.MoveTowards(new Vector3(posL.x, y, posL.z), aimL, reach * 0.5f);
            }
            else
            {
                targetL = FallbackTarget(grid, nexus, here, posL, r);
            }

            MoveTowards(pos, NavSpace.ToWorld(targetL));
        }

        // --- Steering -------------------------------------------------------------------

        /// <summary>
        /// Follow the field a few nodes ahead, keeping a running intersection of the link
        /// bands crossed, and aim at the furthest node that is both height-compatible and in
        /// straight-line reach. Pivot space in and out (NavSpace); the line test runs in world.
        /// </summary>
        private Vector3 LookAhead(AirGrid grid, AirFlowField field, int here, Vector3 pos, float r, LayerMask mask)
        {
            var posWorld = NavSpace.ToWorld(pos);

            float lo = grid.GetFloor(here) + _floorLift + r;
            float hi = grid.GetCeil(here) - r;
            float desired = DesiredAltitude(grid, here);

            var best = new Vector3(pos.x, Mathf.Clamp(desired, lo, hi), pos.z);
            int slot = here;

            for (int i = 0; i < _lookAheadNodes; i++)
            {
                if (!field.TryGetNext(grid, slot, out int next, out var band)) break;

                // Everything between here and `next` must fit every band crossed so far.
                float nlo = Mathf.Max(lo, Mathf.Max(band.x, grid.GetFloor(next) + _floorLift) + r);
                float nhi = Mathf.Min(hi, Mathf.Min(band.y, grid.GetCeil(next)) - r);
                if (nhi < nlo) break;

                float y = Mathf.Clamp(DesiredAltitude(grid, next), nlo, nhi);
                var candidate = grid.WorldOf(next, y);

                // The very first step is always taken — the field says it is a link — but
                // further ones only when the straight line to them is open.
                if (i > 0 && !LineIsClear(posWorld, NavSpace.ToWorld(candidate), r * NavSpace.Scale, mask)) break;

                best = candidate;
                lo = nlo;
                hi = nhi;
                slot = next;
            }

            return best;
        }

        private float DesiredAltitude(AirGrid grid, int slot)
        {
            float t = (Time.time + _driftSeed) * (2f * Mathf.PI / _driftPeriod);
            // Two incommensurate sines: a wander that does not visibly repeat.
            float drift = (Mathf.Sin(t) * 0.7f + Mathf.Sin(t * 0.37f + _driftSeed) * 0.3f) * _driftAmplitude;
            return grid.GetFloor(slot) + _cruiseHeight + drift;
        }

        private bool LineIsClear(Vector3 from, Vector3 to, float r, LayerMask mask)
        {
            var dir = to - from;
            float dist = dir.magnitude;
            if (dist < 1e-3f) return true;

            int n = Physics.SphereCastNonAlloc(from, r * 0.8f, dir / dist, _castHits, dist, mask,
                                               QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++)
            {
                var c = _castHits[i].collider;
                if (c == null || NavSampler.IsIgnored(c)) continue;

                // Other mobs are not walls; the crowd push sorts them out.
                if (c.GetComponentInParent<AirAgent>() != null) continue;
                if (c.GetComponentInParent<NavAgent>() != null) continue;
                return false;
            }

            return true;
        }

        private void MoveTowards(Vector3 pos, Vector3 target)
        {
            float dt = Time.deltaTime;

            var flat = new Vector3(target.x - pos.x, 0f, target.z - pos.z);

            // Climb or sink BEFORE pressing on when far off the target height: the target was
            // clamped into a link band (a window), and arriving at the wall at the wrong height
            // would fly the model through the masonry while the altitude caught up.
            float climb = Mathf.Abs(target.y - pos.y);
            float pace = Mathf.Clamp(1.2f - climb / 0.5f, 0.15f, 1f);

            var step = Vector3.ClampMagnitude(flat, _speed * pace * dt);
            step += Separation(pos) * dt;

            float y = Mathf.SmoothDamp(pos.y, target.y, ref _verticalVelocity, _verticalSmoothing,
                                       _speed, dt);

            var next = new Vector3(pos.x + step.x, y, pos.z + step.z);
            Apply(next, flat);
        }

        private void Hover(Vector3 pos, float baseY)
        {
            float bob = Mathf.Sin((Time.time + _driftSeed) * 2.2f) * _bobAmplitude;
            float y = Mathf.SmoothDamp(pos.y, baseY + bob * 0.5f, ref _verticalVelocity, 0.3f,
                                       _speed, Time.deltaTime);
            var next = new Vector3(pos.x, y, pos.z) + Separation(pos) * Time.deltaTime;
            Apply(next, Vector3.zero);
        }

        private void Apply(Vector3 next, Vector3 faceDir)
        {
            float dt = Mathf.Max(Time.deltaTime, 1e-4f);
            Velocity = (next - _lastPos) / dt;
            transform.position = next;
            _lastPos = next;

            if (faceDir.sqrMagnitude > 1e-4f) Face(faceDir);
        }

        private void Face(Vector3 dir)
        {
            dir.y = 0f;
            if (dir.sqrMagnitude < 1e-6f) return;

            var want = Quaternion.LookRotation(dir.normalized, Vector3.up);
            transform.rotation = Quaternion.RotateTowards(transform.rotation, want, _turnSpeed * Time.deltaTime);
        }

        private Vector3 Separation(Vector3 pos)
        {
            if (_separation <= 0f) return Vector3.zero;

            var push = Vector3.zero;
            for (int i = 0; i < _all.Count; i++)
            {
                var other = _all[i];
                if (other == null || other == this) continue;

                var away = pos - other.transform.position;
                float d = away.magnitude;
                if (d >= _separation || d < 1e-4f) continue;

                push += away / d * (_separation - d) * 2f;
            }

            return push;
        }

        // --- Fallback -------------------------------------------------------------------

        /// <summary>
        /// The field does not reach this drone: route to the reachable node closest to the
        /// nexus. Computed once per grid version and nexus, then followed node by node.
        /// Pivot space in and out (NavSpace): <paramref name="pos"/> is local.
        /// </summary>
        private Vector3 FallbackTarget(AirGrid grid, Nexus nexus, int here, Vector3 pos, float r)
        {
            if (_fallbackVersion != grid.Version || _fallbackFor != nexus || _fallback.Count == 0)
            {
                BuildFallback(grid, nexus, here);
                _fallbackVersion = grid.Version;
                _fallbackFor = nexus;

                Warn($"no flying route to nexus '{nexus.name}' — holding at the closest reachable " +
                     "point. Check that the air grid reaches the nexus (windows, doors, open sky).");
            }

            // Drop the nodes already reached.
            while (_fallback.Count > 1)
            {
                var w = grid.WorldOf(_fallback[0], pos.y);
                if (new Vector2(w.x - pos.x, w.z - pos.z).sqrMagnitude > grid.CellSize * grid.CellSize) break;
                _fallback.RemoveAt(0);
            }

            int slot = _fallback.Count > 0 ? _fallback[0] : here;
            float y = Mathf.Clamp(DesiredAltitude(grid, slot), grid.GetFloor(slot) + _floorLift + r, grid.GetCeil(slot) - r);
            return grid.WorldOf(slot, y);
        }

        private void BuildFallback(AirGrid grid, Nexus nexus, int start)
        {
            _fallback.Clear();

            var parent = new Dictionary<int, int> { [start] = -1 };
            var queue = new Queue<int>();
            queue.Enqueue(start);

            // Grid in pivot space (NavSpace), nexus distances in world.
            float aimY = NavSpace.ToLocal(nexus.AimPoint).y;

            int best = start;
            float bestD = nexus.SurfaceDistance3D(NavSpace.ToWorld(grid.WorldOf(start, aimY)));
            const int Limit = 60_000;

            while (queue.Count > 0 && parent.Count < Limit)
            {
                int s = queue.Dequeue();
                int k = grid.GetNeighbours(s, _farScratch, _bandScratch);
                for (int i = 0; i < k; i++)
                {
                    int f = _farScratch[i];
                    if (parent.ContainsKey(f)) continue;
                    parent[f] = s;
                    queue.Enqueue(f);

                    float y = Mathf.Clamp(aimY, grid.GetFloor(f), grid.GetCeil(f));
                    float d = nexus.SurfaceDistance3D(NavSpace.ToWorld(grid.WorldOf(f, y)));
                    if (d < bestD)
                    {
                        bestD = d;
                        best = f;
                    }
                }
            }

            for (int s = best; s >= 0; s = parent[s]) _fallback.Add(s);
            _fallback.Reverse();
        }

        private void Warn(string message)
        {
            if (message == null || message == _lastWarning) return;
            _lastWarning = message;
            Debug.LogWarning($"[VRMP] AirAgent '{name}': {message}");
        }
    }
}
