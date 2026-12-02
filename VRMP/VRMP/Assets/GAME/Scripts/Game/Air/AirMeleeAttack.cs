// AirMeleeAttack.cs
// A drone ramming the nexus. AgentAttack with REACH MEASURED IN 3D — the ground version is
// deliberately flat (a walker beside a tall nexus is in reach), which would let a drone
// hovering two metres above the nexus "hit" it. Driven by AirAgent, no Update of its own.

using UnityEngine;

namespace VRMP.Game
{
    [DisallowMultipleComponent]
    public class AirMeleeAttack : MonoBehaviour
    {
        [Tooltip("Metres from the nexus's surface, in 3D, at which the drone can strike.")]
        [Min(0.05f)] [SerializeField] private float _range = 0.35f;

        [Min(0f)] [SerializeField] private float _damage = 3f;

        [Tooltip("Seconds between strikes.")]
        [Min(0.05f)] [SerializeField] private float _interval = 1f;

        private float _nextHitAt = -1f;
        private bool _wasInRange;

        public float Range => _range > 0.05f ? _range : 0.35f;

        public bool InRange(Nexus nexus) =>
            nexus != null && nexus.IsAlive && nexus.SurfaceDistance3D(transform.position) <= Range;

        public void Tick(Nexus nexus)
        {
            if (nexus == null || !nexus.IsAlive)
            {
                _wasInRange = false;
                return;
            }

            // Wind up on arrival, as AgentAttack does: no free hit the instant it gets there.
            if (!_wasInRange)
            {
                _wasInRange = true;
                _nextHitAt = Time.time + _interval;
            }

            if (Time.time < _nextHitAt) return;

            _nextHitAt = Time.time + Mathf.Max(0.05f, _interval);
            nexus.Damage(_damage);
        }
    }
}
