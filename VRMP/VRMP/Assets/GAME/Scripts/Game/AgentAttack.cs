// AgentAttack.cs
// "Close enough — hit it." Separate from NavAgent on purpose.
//
// Movement and combat change for different reasons and get tuned at different times: range
// and damage are balance numbers the designer wants to try in the headset, speed and
// repath interval are navigation numbers. Keeping them apart means retuning a fight does
// not risk the pathfinding, and an agent type with no attack at all is just this component
// left off.
//
// NavAgent drives this rather than it running its own Update: the agent already decides
// each frame whether it is walking or fighting, and two independent Updates would let an
// agent swing while still walking away.

using UnityEngine;

namespace VRMP.Game
{
    [DisallowMultipleComponent]
    public class AgentAttack : MonoBehaviour
    {
        [Header("Reach")]
        [Tooltip("Metres from the nexus's SURFACE (its collider) at which the agent can " +
                 "strike. Measured to the surface so it keeps working when the nexus block " +
                 "is scaled up.")]
        [Min(0.05f)]
        [SerializeField] private float _range = 0.6f;

        [Header("Damage")]
        [Min(0f)]
        [SerializeField] private float _damage = 5f;

        [Tooltip("Seconds between blows.")]
        [Min(0.05f)]
        [SerializeField] private float _interval = 1f;

        [Tooltip("Wait one full interval before the FIRST blow after arriving. Off means " +
                 "the agent strikes the instant it is in range, which reads as the nexus " +
                 "taking damage before the mob visibly arrives.")]
        [SerializeField] private bool _windUpFirstHit = true;

        private float _nextHitAt = -1f;
        private bool _wasInRange;

        public float Range => _range;

        /// <summary>Is this agent close enough to strike?</summary>
        public bool InRange(Nexus nexus)
        {
            if (nexus == null || !nexus.IsAlive) return false;

            // To the nexus's SURFACE, horizontally. The centre was wrong for any nexus
            // bigger than a small cube: its faces sit further out than the range, so a mob
            // pressed against it was "out of range" and never struck. Horizontal because an
            // agent on the floor beside a tall nexus is in range of it.
            return nexus.SurfaceDistance(transform.position) <= _range;
        }

        /// <summary>
        /// One frame of attacking. Called by NavAgent only while InRange.
        /// </summary>
        public void Tick(Nexus nexus)
        {
            if (nexus == null || !nexus.IsAlive)
            {
                _wasInRange = false;
                return;
            }

            // Arm the cooldown on ARRIVAL rather than in OnEnable, so an agent that spawns
            // already next to a nexus still winds up, and one that walks away and comes
            // back does not get a free instant hit from a cooldown that expired in transit.
            if (!_wasInRange)
            {
                _wasInRange = true;
                _nextHitAt = Time.time + (_windUpFirstHit ? _interval : 0f);
            }

            if (Time.time < _nextHitAt) return;

            _nextHitAt = Time.time + _interval;
            nexus.Damage(_damage);
        }

        /// <summary>Forget the arrival state — used when the agent is recycled.</summary>
        public void ResetState()
        {
            _wasInRange = false;
            _nextHitAt = -1f;
        }
    }
}
