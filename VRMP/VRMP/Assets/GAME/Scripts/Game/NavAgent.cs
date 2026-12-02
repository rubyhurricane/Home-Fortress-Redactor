// NavAgent.cs
// Walks the custom navmesh to the nearest nexus and attacks it. Goes on
// [ B ] GAME - Bots.prefab.
//
// ⚠ IT DOES NOT RUN ITS OWN SEARCH. It reads a flow field shared by every mob heading to
// the same nexus (NexusField / NavFlowField), and each step is the neighbouring cell with
// the lowest distance — four dictionary lookups, no search at all.
//
// That is the performance fix. Per-agent A* costs 3-5 ms EACH on a 20x20 m room at 0.10 m
// cells, so three mobs cost 9-15 ms and nine cost 27-45 ms against a 13.9 ms frame at
// 72 Hz. Making repathing event-driven removed the timer but not this, because a spawn is
// itself an event and mobs keep spawning. One shared Dijkstra pass costs what ONE A* cost
// and then serves everybody; during play nothing invalidates it, so the steady-state cost
// is zero. This is the standard Dijkstra-map / flow-field trade: worse than A* when agents
// have DIFFERENT goals, far better when they share one, which is exactly this case.
//
// ⚠ MOBS CLAIM A SLOT RATHER THAN CROWDING ONE SPOT.
// A flow field sends every mob to the same cell, because nothing in it says "someone is
// standing here". So near the nexus a mob claims a cell from a ring around it, ranked by
// the field's own distance — it takes the FREE position nearest the target instead of
// pushing into one already occupied.
//
// ⚠ THE AGENT MOVES ITSELF AND NOTHING ELSE.
// This project has crashed the headset with reactive transform loops — systems that move
// objects in response to objects moving, where no single system can see the cycle. It
// reads the nexus position and writes only its own transform.

using UnityEngine;
using VRMP.Core;
using VRMP.Navigation;

namespace VRMP.Game
{
    [DisallowMultipleComponent]
    public class NavAgent : MonoBehaviour
    {
        [Header("Movement")]
        [Min(0.01f)]
        [SerializeField] private float _speed = 1.2f;

        [Tooltip("Degrees per second the agent turns to face where it is going. It turns " +
                 "toward its next step, not the nexus, or it would face through walls " +
                 "while walking around them.")]
        [Min(1f)]
        [SerializeField] private float _turnSpeed = 360f;

        [Tooltip("Metres the agent is lifted above the navmesh surface. The mesh records " +
                 "the SURFACE, so without this the model sinks into the floor.")]
        [SerializeField] private float _agentLift = 0.05f;

        [Header("Field")]
        [Tooltip("Metres the nexus may drift before the shared field is rebuilt.")]
        [Min(0.01f)]
        [SerializeField] private float _goalTolerance = 0.25f;

        [Tooltip("How far from a raw world position the snap may look for a mesh point, " +
                 "in GRID CELLS. At 0.1 m cells, 30 is 3 metres.")]
        [Min(1)]
        [SerializeField] private int _snapRadiusCells = 30;

        [Tooltip("Height window the snap accepts, in metres.")]
        [Min(0.05f)]
        [SerializeField] private float _snapHeightTolerance = 1.5f;

        [Header("Standing room")]
        [Tooltip("Closest a mob may stand to the nexus's SURFACE, in metres. Measured from " +
                 "the block's face, not its centre, so a small value is right: it only " +
                 "keeps mobs from pressing into the block.")]
        [Min(0f)]
        [SerializeField] private float _slotInner = 0.1f;

        [Tooltip("Outer radius of the ring, in metres. ⚠ CLAMPED TO THE ATTACK RANGE at " +
                 "runtime — a slot further out than the mob can hit is a slot it parks in " +
                 "and never fights from. Leave at 0 to derive it from the range.")]
        [Min(0f)]
        [SerializeField] private float _slotOuter;

        [Tooltip("Metres from the nexus at which the agent stops descending the field and " +
                 "walks to its claimed slot instead.")]
        [Min(0.1f)]
        [SerializeField] private float _slotApproachDistance = 2f;

        [Tooltip("Seconds a mob will keep trying to reach its attack slot before giving " +
                 "up and fighting from where it stands. Guards against a slot that is " +
                 "near in a straight line but walled off.")]
        [Min(0.5f)]
        [SerializeField] private float _slotPatience = 4f;

        [Tooltip("How many cells ahead the agent looks when straightening its route. " +
                 "⚠ The grid is 4-connected, so following the immediate neighbour walks " +
                 "visible staircases; this aims at the furthest cell still in a straight " +
                 "line. 1 disables it. Cost is bounded by this number.")]
        [Range(1, 32)]
        [SerializeField] private int _lookAheadCells = 8;

        [Tooltip("How much closer another nexus must be before the agent abandons the " +
                 "one it is walking to, as a fraction of squared distance. 0.7 means the " +
                 "new target must be ~16% nearer. ⚠ Without this a mob between two " +
                 "nexuses flips target at the midpoint every frame and wanders.")]
        [Range(0.1f, 1f)]
        [SerializeField] private float _targetSwitchAdvantage = 0.7f;

        [Header("Wandering (no living nexus)")]
        [Tooltip("Walking speed while wandering, as a fraction of normal speed. Mobs with " +
                 "nothing left to attack amble rather than march.")]
        [Range(0.05f, 1f)]
        [SerializeField] private float _wanderSpeedFactor = 0.35f;

        [Tooltip("Shortest wander leg, in metres.")]
        [Min(0.2f)]
        [SerializeField] private float _wanderMinDistance = 0.5f;

        [Tooltip("Longest wander leg, in metres.")]
        [Min(0.3f)]
        [SerializeField] private float _wanderMaxDistance = 2.5f;

        [Tooltip("Shortest pause between legs, in seconds.")]
        [Min(0f)]
        [SerializeField] private float _wanderPauseMin = 1.5f;

        [Tooltip("Longest pause between legs, in seconds. The random pause is what makes " +
                 "it read as idling rather than as a patrol.")]
        [Min(0.1f)]
        [SerializeField] private float _wanderPauseMax = 5f;

        [Header("Debug")]
        [Tooltip("Silence the movement trace. ⚠ INVERTED ON PURPOSE — see the note on " +
                 "Trace(). A bool that must default to TRUE cannot be expressed in a " +
                 "prefab that predates it, because an absent field loads as false.")]
        [SerializeField] private bool _muteTrace;

        private Nexus _target;
        private NexusField _field;
        private AgentAttack _attack;

        private NavCell _slot;
        private bool _hasSlot;
        private bool _atSlot;
        private float _slotSince;
        private bool _warned;
        private bool _reportedReady;

        private bool _wanderHas;
        private Vector3 _wanderTarget;
        private float _wanderPauseUntil;
        private float _wanderGiveUpAt;

        /// <summary>True while the agent has somewhere to go.</summary>
        public bool HasPath { get; private set; }

        public Nexus Target => _target;

        private void Awake()
        {
            // BEFORE ClampSettings: the slot ring is derived from the attack range, so the
            // component has to be resolved first or the fallback is used on every spawn.
            _attack = GetComponent<AgentAttack>();
            ClampSettings();
        }

        private void OnValidate()
        {
            if (_attack == null) _attack = GetComponent<AgentAttack>();
            ClampSettings();
        }

        /// <summary>
        /// Repair settings that cannot work at zero.
        ///
        /// ⚠ THIS IS NOT DEFENSIVE PADDING — IT FIXES A REAL, SHIPPED FAILURE.
        ///
        /// A prefab serialized BEFORE a field existed does not get the C# initialiser when
        /// it loads; Unity writes the type default instead, so every field added later
        /// arrives as 0. The enemy prefab was authored against the old A* version of this
        /// component, and after the move to a flow field it came back with
        /// _goalTolerance = 0, _slotInner = _slotOuter = 0 and _slotApproachDistance = 0.
        ///
        /// What each zero does:
        ///   _goalTolerance 0  — IsValidFor then demands EXACT float equality on the goal,
        ///     which a transform-derived point almost never satisfies, so the shared field
        ///     rebuilt from scratch EVERY FRAME, for every agent. That is a full Dijkstra
        ///     pass per frame: far worse than the per-agent A* it replaced, and it reads
        ///     as the mob being frozen.
        ///   _slotOuter 0      — the slot ring scans a single cell and demands distance
        ///     exactly 0, so there are never any slots to claim.
        ///   _slotApproachDistance 0 — "near the nexus" is never true.
        ///
        /// Clamping here means an out-of-date prefab degrades to sane behaviour instead of
        /// silently destroying the frame rate. The inspector values still win whenever
        /// they are meaningful.
        /// </summary>
        private void ClampSettings()
        {
            if (_goalTolerance < 0.01f) _goalTolerance = 0.25f;
            // ⚠ THE RING MUST FIT INSIDE THE ATTACK RANGE, AND THIS COST A DEVICE BUILD.
            //
            // I had it backwards, in the tooltip and in the default: _slotOuter was 0.9 m
            // while AgentAttack's range is 0.6 m. A mob that claimed a slot at 0.80 m
            // settled there (_atSlot = true, so it stops moving) and was then out of range
            // (0.80 > 0.60, so InRange is false and it never attacks). Parked forever in a
            // slot it could not fight from — the device log shows one frozen at exactly
            // that distance for eight seconds.
            //
            // Only the INNER edge is a free choice. The outer edge is a consequence of how
            // far the mob can reach, so it is derived here rather than trusted.
            float reach = _attack != null ? _attack.Range : 0.6f;

            if (_slotOuter < 0.1f || _slotOuter > reach) _slotOuter = reach;
            // ⚠ A FRACTION OF THE OUTER EDGE, NOT A COMPARISON AGAINST ZERO. The prefab
            // has no _slotInner either, so it loads as 0 — and "0 >= outer" is false, so a
            // naive guard leaves it at 0 and mobs stand ON the nexus instead of around it.
            if (_slotInner <= 0f || _slotInner >= _slotOuter)
                _slotInner = Mathf.Min(0.1f, _slotOuter * 0.5f);
            if (_slotApproachDistance < 0.1f) _slotApproachDistance = 2f;
            if (_targetSwitchAdvantage < 0.1f) _targetSwitchAdvantage = 0.7f;
            if (_lookAheadCells < 1) _lookAheadCells = 8;

            // New fields: the enemy prefab predates them, so they load as 0.
            if (_wanderSpeedFactor < 0.05f) _wanderSpeedFactor = 0.35f;
            if (_wanderMinDistance < 0.2f) _wanderMinDistance = 0.5f;
            if (_wanderMaxDistance <= _wanderMinDistance) _wanderMaxDistance = _wanderMinDistance + 2f;
            if (_wanderPauseMax <= 0f) { _wanderPauseMin = 1.5f; _wanderPauseMax = 5f; }
            if (_wanderPauseMin > _wanderPauseMax) _wanderPauseMin = _wanderPauseMax;
            if (_slotPatience < 0.5f) _slotPatience = 4f;
            if (_snapRadiusCells < 1) _snapRadiusCells = 30;
            if (_snapHeightTolerance < 0.05f) _snapHeightTolerance = 1.5f;
            if (_speed <= 0f) _speed = 1.2f;
            if (_turnSpeed <= 0f) _turnSpeed = 360f;
        }

        private void OnDisable()
        {
            // Covers death, despawn and mode changes in one place, so a slot can never
            // stay claimed by something that no longer exists.
            if (_hasSlot && _field != null) _field.Release(this, _slot);
            _hasSlot = false;
            _atSlot = false;
            _slotSince = 0f;
            _wanderHas = false;
            _wanderPauseUntil = 0f;
        }

        private void Update()
        {
            // Despawning in edit modes is the SPAWNER's job — an agent that destroyed
            // itself would take its owner's live count with it behind its back.
            if (!GameRuntime.IsPlaying) return;

            var system = GameContext.Get<NavigationSystem>();
            if (system == null || system.Grid == null) return;

            var nexus = GameRegistry.NearestNexus(transform.position);

            // ⚠ EVERY NEXUS IS DEAD. This is the end of the round, not a navigation
            // failure — and it was reported as "mobs freeze at some point", because that
            // is exactly what it looks like: the mobs that killed the nexus stop where
            // they stand and never move again.
            //
            // Releasing the slot and saying so once turns a silent freeze into a stated
            // outcome. The spawner heals the nexuses on the next play transition, so
            // leaving and re-entering a build mode restarts the round.
            if (nexus == null)
            {
                if (_hasSlot && _field != null) _field.Release(this, _slot);
                _hasSlot = false;
                _atSlot = false;
                _slotSince = 0f;

                WarnOnce("no living nexus left — round over, wandering");
                Wander(system);
                return;
            }

            // A nexus is back (placed, or healed on the next round): drop whatever leg the
            // agent was idling along, or it would finish a stroll before turning to fight.
            _wanderHas = false;
            _wanderPauseUntil = 0f;

            // ⚠ STICK TO THE CURRENT TARGET UNLESS THE NEW ONE IS CLEARLY BETTER.
            //
            // NearestNexus picks by straight-line distance, so a mob walking between two
            // nexuses crosses the midpoint and flips target — then flips back a step
            // later. Each flip releases its attack slot and re-picks in the other field,
            // and because slots are ranked by distance THROUGH that field, it gets a
            // different cell every time. The mob chases a target that moves every frame
            // and wanders instead of walking a line. Seen in the device log as a slot
            // that changed three frames running: (-1.05, 6.75), (-0.85, 6.95),
            // (-0.75, 7.05).
            //
            // A switch now has to beat the current target by a clear margin, so the
            // midpoint is a band rather than a knife edge and a mob commits to a target.
            // The hysteresis only applies to a target still worth keeping: a DEAD one must
            // be abandoned at once, or the agent clings to a corpse while a live nexus
            // stands nearby.
            if (_target != null && nexus != _target && _target.IsAlive)
            {
                float toNew = (nexus.AimPoint - transform.position).sqrMagnitude;
                float toOld = (_target.AimPoint - transform.position).sqrMagnitude;

                if (toNew > toOld * _targetSwitchAdvantage) nexus = _target;
            }

            // Switching targets releases the old slot, or it would stay claimed forever in
            // a field this agent no longer reads.
            if (nexus != _target)
            {
                if (_hasSlot && _field != null) _field.Release(this, _slot);
                _hasSlot = false;
                _atSlot = false;
                _slotSince = 0f;
                _target = nexus;
                _field = GameRegistry.FieldFor(nexus);
            }

            if (_field == null) return;

            var goal = _target.AimPoint;

            // Rebuilds only when the grid version moved or the nexus was dragged. Both are
            // exact invalidations, and during play neither happens.
            // The field is built in the grid's frame — pivot space (NavSpace).
            if (!_field.EnsureBuilt(system.Grid, NavSpace.ToLocal(goal), system.MaxStep, _snapRadiusCells,
                                    _snapHeightTolerance, _goalTolerance,
                                    _slotInner, _slotOuter))
            {
                HasPath = false;
                WarnOnce($"nexus '{_target.name}' is not reachable from the navmesh");
                return;
            }

            if (!_reportedReady)
            {
                _reportedReady = true;
                Debug.Log($"[VRMP] Agent '{name}' ready: field has " +
                          $"{_field.Field.Count} cells, {_field.SlotCount} attack slots.");
            }

            _warned = false;

            // ⚠ ATTACK ONLY FROM THE CLAIMED SLOT, NOT WHEREVER RANGE HAPPENS TO BEGIN.
            //
            // Checking InRange first defeated the whole slot mechanism: range is 0.6 m and
            // the slot ring spans 0.36-0.9 m, so a mob crossed into range BEFORE reaching
            // its slot, stopped there and attacked. The device log showed three different
            // mobs parked at 0.59-0.60 m — bunched on the range circle, which is precisely
            // the "they all stand in one place" this feature exists to prevent.
            //
            // So a mob that has a slot must stand in it first. Once settled, _atSlot lets
            // it attack from there and stay put.
            // ⚠ WITH A TIMEOUT, OR AN UNREACHABLE SLOT IS A DEADLOCK. A slot behind a wall
            // (the ring is measured in straight-line metres, the walk is not) would leave
            // a mob shuffling toward it forever, in range and never attacking. After
            // _slotPatience seconds of not arriving it gives up and fights where it stands
            // — worse positioning beats a mob that does nothing.
            if (_hasSlot && !_atSlot && _slotSince > 0f &&
                Time.time - _slotSince > _slotPatience)
            {
                _atSlot = true;
                WarnOnce("could not reach its attack slot — attacking from here instead");
            }

            bool mayAttack = !_hasSlot || _atSlot;

            if (mayAttack && _attack != null && _attack.InRange(_target))
            {
                // The last unlogged exit. If the mob never moves and never damages the
                // nexus, this branch firing on the spawn point is the explanation, and
                // the numbers below say so outright.
                Trace($"IN RANGE: at {transform.position}, nexus {goal}, " +
                      $"surface distance {_target.SurfaceDistance(transform.position):F2} m, " +
                      $"attack range {_attack.Range} m");

                _attack.Tick(_target);
                FaceTowards(goal);
                HasPath = false;
                return;
            }

            Advance(system, goal);
        }

        /// <summary>
        /// Take one step: towards the claimed slot when close, down the field when far.
        /// </summary>
        private void Advance(NavigationSystem system, Vector3 goal)
        {
            var grid = system.Grid;
            var here = transform.position;

            // The agent moves in world; the grid is in pivot space (NavSpace). Queries take
            // hereL, and every grid point is taken back to world before walking at it.
            var hereL = NavSpace.ToLocal(here);

            // Near the nexus the field alone would pack every mob onto the same cell, so
            // from here the agent heads for a slot it owns. Far away that does not matter,
            // and the field is both cheaper and better at going around walls.
            bool nearNexus = (goal - here).sqrMagnitude <
                             _slotApproachDistance * _slotApproachDistance;

            if (nearNexus && _field.TryClaim(this, ref _slot, ref _hasSlot) &&
                grid.TryGetSlot(_slot, out int claimed))
            {
                var slotPoint = NavSpace.ToWorld(grid.WorldOf(_slot, grid.GetY(claimed)));

                Trace($"slot mode: at {here} -> slot {slotPoint} " +
                      $"(nexus {goal}, approach {_slotApproachDistance})");

                // ⚠ THE SLOT IS THE ONE PLACE AN ARRIVAL TEST BELONGS, and it is why the
                // field path must NOT have one. A slot is a final destination, so stopping
                // on it is correct; a flow-field step is the next cell on the way, so
                // stopping on that is the freeze this file documents in StepTowards.
                //
                // Compared against a fraction of the CELL rather than a fixed distance:
                // the slot is a cell centre, so "close enough" only means anything
                // relative to how big a cell is.
                var toSlot = slotPoint - here;
                toSlot.y = 0f;

                float settle = grid.CellSize * 0.5f;

                if (toSlot.sqrMagnitude <= settle * settle)
                {
                    // Settled: from now on this agent is allowed to attack, and the next
                    // Update takes the InRange branch above rather than coming back here.
                    _atSlot = true;
                    _slotSince = 0f;
                    FaceTowards(goal);
                    HasPath = false;

                    // The ring is built so a settled mob is always in range. If one is
                    // not, the numbers below say which assumption broke.
                    if (_attack != null && _target != null && !_attack.InRange(_target))
                        WarnOnce($"settled in slot but OUT OF RANGE: surface distance " +
                                 $"{_target.SurfaceDistance(here):F2} m, range {_attack.Range} m");
                    return;
                }

                if (_slotSince <= 0f) _slotSince = Time.time;

                // ⚠ ONLY WALK STRAIGHT AT THE SLOT IF THE STRAIGHT LINE IS WALKABLE.
                //
                // The slot can be up to _slotApproachDistance away and is chosen by
                // straight-line distance to the nexus, not by how one gets there. Walking
                // at it unconditionally is how mobs crossed walls and empty space — the
                // one path in this file that skipped the check field mode always does.
                //
                // When the line is blocked the agent falls through to the field below,
                // which routes around properly and brings it closer; the slot branch then
                // succeeds from a spot that can see it.
                if (grid.TryFindNearest(hereL, _snapRadiusCells, _snapHeightTolerance,
                                        out var fromCell, out _) &&
                    _field.Field.IsLineWalkable(grid, fromCell, _slot, system.MaxStep))
                {
                    _atSlot = false;
                    StepTowards(slotPoint);
                    HasPath = true;
                    return;
                }
            }

            // Descend the field: find the agent's own cell, then the cheapest neighbour.
            if (!grid.TryFindNearest(hereL, _snapRadiusCells, _snapHeightTolerance,
                                     out var at, out _))
            {
                HasPath = false;
                WarnOnce("standing off the navmesh");
                return;
            }

            if (!_field.Field.TryGetLookAheadTarget(grid, at, system.MaxStep,
                                                   _lookAheadCells, out var next) ||
                !grid.TryGetSlot(next, out int nextSlot))
            {
                // At the goal cell already, or in a pocket the field never reached — which
                // is the "no route" case, and standing still marks where the mesh breaks.
                //
                // Distinguished in the log, because "standing on the goal" and "the field
                // never got here" look identical from outside and need opposite fixes.
                // Off the field entirely: walk to the nearest cell that IS on it rather
                // than standing still forever. The field never rebuilds during play, so
                // without this recovery the state is permanent.
                if (!_field.Field.TryGetDistance(at, out int d))
                {
                    if (_field.Field.TryFindNearestOnField(grid, at, hereL.y,
                                                           _snapRadiusCells,
                                                           _snapHeightTolerance,
                                                           system.MaxStep,
                                                           out var rescue) &&
                        grid.TryGetSlot(rescue, out int rescueSlot))
                    {
                        Trace($"off-field recovery: at {here} -> {rescue}");
                        StepTowards(NavSpace.ToWorld(grid.WorldOf(rescue, grid.GetY(rescueSlot))));
                        HasPath = true;
                        return;
                    }

                    WarnOnce("outside the flow field and no reachable cell nearby");
                    HasPath = false;
                    return;
                }

                WarnOnce(d == 0
                    ? "standing on the goal cell"
                    : $"no downhill neighbour at distance {d} — field is broken here");

                HasPath = false;
                return;
            }

            var step = NavSpace.ToWorld(grid.WorldOf(next, grid.GetY(nextSlot)));

            // One line, once per second, saying what the agent is actually doing. The
            // previous round proved the healthy path is as unreadable as the broken one:
            // every diagnostic reported "fine" while the mob stood still.
            Trace($"field mode: at {here} -> step {step} " +
                  $"(speed {_speed}, dt {Time.deltaTime:F3})");

            StepTowards(step);
            HasPath = true;
        }

        private float _nextTraceAt;

        /// <summary>
        /// Once-per-second trace of what the agent is doing, and why.
        ///
        /// ⚠ GATED ON A "MUTE" FLAG, NOT AN "ENABLE" FLAG, AND THAT INVERSION IS THE
        /// POINT. The previous version used `_logStuck = true` as a C# initialiser — but
        /// the enemy prefab predates that field, and an absent serialized field loads as
        /// the TYPE DEFAULT (false), never the initialiser. So the flag meant to make a
        /// frozen mob explain itself was itself switched off by the very same
        /// serialization trap it was added to diagnose, and three device builds reported
        /// "ready" and nothing else.
        ///
        /// Default-false means "not muted", so a stale prefab gets the diagnostics rather
        /// than losing them.
        /// </summary>
        private void Trace(string what)
        {
            if (_muteTrace || Time.time < _nextTraceAt) return;

            _nextTraceAt = Time.time + 1f;
            Debug.Log($"[VRMP] Agent '{name}' {what}");
        }

        private void StepTowards(Vector3 point) => StepTowards(point, _speed);

        private void StepTowards(Vector3 point, float speed)
        {
            var goal = point + Vector3.up * _agentLift;
            var here = transform.position;

            // ⚠ NO "ARRIVED" EARLY-OUT. IT FROZE EVERY MOB, AND THE LOG PROVED IT.
            //
            // The old version returned without moving when the target was within
            // _waypointTolerance, snapping only Y. That is wrong for a flow field, where
            // the target is ALWAYS the adjacent cell: at a 0.10 m grid the next cell
            // centre is at most 0.10 m away, and the prefab's tolerance was 0.08 m. So
            // "arrived" fired on the very cell the agent was trying to walk to, it kept
            // its X and Z, and the next frame produced the identical step.
            //
            // Device log, six seconds, unchanged every line:
            //   at (-3.02, 0.05, -4.55) -> step (-2.95, 0.00, -4.55)
            // 0.07 m away, under a 0.08 m tolerance. Frozen forever.
            //
            // A flow field needs no arrival test at all: reaching a cell simply makes the
            // NEXT cell the new target. MoveTowards cannot overshoot, so walking straight
            // at the target is both correct and simpler — and a step smaller than the
            // remaining distance is exactly what "keep going" means.
            FaceTowards(goal);

            transform.position = Vector3.MoveTowards(here, goal, speed * Time.deltaTime);
        }

        // --- Wandering ------------------------------------------------------------------

        /// <summary>
        /// Idle about the navmesh while there is nothing left to attack.
        ///
        /// ⚠ REQUESTED BEHAVIOUR, AND IT REPLACES A FREEZE. With every nexus destroyed the
        /// agent used to stand exactly where it struck the last blow, which reads as the
        /// game hanging. Now it picks a short random leg, strolls it slowly, pauses a
        /// random while, and repeats.
        ///
        /// ⚠ EVERY LEG IS A VERIFIED STRAIGHT WALK ON THE MESH. The destination is not a
        /// random point but the cell the line walk ARRIVES on, so the agent can only be
        /// sent somewhere it can reach in a straight line over passable surface — never
        /// across a gap, through a wall, or up onto a bridge deck above it. No flow field
        /// is involved: there is no goal left to build one towards.
        /// </summary>
        private void Wander(NavigationSystem system)
        {
            var grid = system.Grid;
            var here = transform.position;

            if (Time.time < _wanderPauseUntil)
            {
                HasPath = false;
                return;
            }

            if (_wanderHas)
            {
                var to = _wanderTarget - here;
                to.y = 0f;

                float settle = grid.CellSize * 0.5f;

                // Arrived, or taking far longer than the leg should — either way the leg is
                // over. The give-up keeps an agent nudged off course from marching at an
                // unreachable point forever.
                if (to.sqrMagnitude <= settle * settle || Time.time > _wanderGiveUpAt)
                {
                    _wanderHas = false;
                    _wanderPauseUntil = Time.time + Random.Range(_wanderPauseMin, _wanderPauseMax);
                    HasPath = false;
                    return;
                }

                StepTowards(_wanderTarget, _speed * _wanderSpeedFactor);
                HasPath = true;
                return;
            }

            if (!TryPickWanderTarget(grid, system.MaxStep, here, out _wanderTarget))
            {
                // Hemmed in (a one-cell ledge, or every direction tried hit an edge). Wait
                // and try again rather than spinning attempts every frame.
                _wanderPauseUntil = Time.time + _wanderPauseMin;
                HasPath = false;
                return;
            }

            var leg = _wanderTarget - here;
            leg.y = 0f;
            float wanderSpeed = Mathf.Max(0.01f, _speed * _wanderSpeedFactor);

            _wanderHas = true;
            _wanderGiveUpAt = Time.time + leg.magnitude / wanderSpeed * 2f + 1f;

            Trace($"wander: at {here} -> {_wanderTarget}");
        }

        /// <summary>
        /// A random nearby point the agent can walk to in a straight line.
        ///
        /// A handful of random directions, each checked with a real grid traversal. Most
        /// rooms accept the first try; the attempt cap bounds the worst case (standing in a
        /// corner) to a fixed number of short walks.
        /// </summary>
        private bool TryPickWanderTarget(NavGrid grid, float maxStep, Vector3 here,
                                         out Vector3 target)
        {
            target = here;

            // Grid queries in pivot space (NavSpace); the target goes back to world.
            var hereL = NavSpace.ToLocal(here);

            if (!grid.TryFindNearest(hereL, _snapRadiusCells, _snapHeightTolerance,
                                     out var at, out _))
                return false;

            const int Attempts = 8;

            for (int i = 0; i < Attempts; i++)
            {
                float angle = Random.value * Mathf.PI * 2f;
                float dist = Random.Range(_wanderMinDistance, _wanderMaxDistance);

                int tx = Mathf.FloorToInt((hereL.x + Mathf.Cos(angle) * dist) / grid.CellSize);
                int tz = Mathf.FloorToInt((hereL.z + Mathf.Sin(angle) * dist) / grid.CellSize);

                if (!NavFlowField.TryWalkLine(grid, at, tx, tz, maxStep, out var reached))
                    continue;

                if (!grid.TryGetSlot(reached, out int slot)) continue;

                target = NavSpace.ToWorld(grid.WorldOf(reached, grid.GetY(slot)));
                return true;
            }

            return false;
        }

        /// <summary>Turn to face a point, yaw only — agents do not tip over on ramps.</summary>
        private void FaceTowards(Vector3 point)
        {
            var dir = point - transform.position;
            dir.y = 0f;

            if (dir.sqrMagnitude < 1e-6f) return;

            transform.rotation = Quaternion.RotateTowards(
                transform.rotation,
                Quaternion.LookRotation(dir, Vector3.up),
                _turnSpeed * Time.deltaTime);
        }

        /// <summary>Log a stuck reason once, not every frame.</summary>
        private void WarnOnce(string what)
        {
            // Keyed on the MESSAGE, not a single flag: two different stuck reasons in a
            // row would otherwise silence the second one, which is the one that changed.
            if (_muteTrace || _lastWarning == what) return;

            _lastWarning = what;
            Debug.LogWarning($"[VRMP] Agent '{name}': {what}.");
        }

        private string _lastWarning;
    }
}
