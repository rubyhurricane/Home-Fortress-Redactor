// Nexus.cs
// The thing agents walk to and hit. Goes on [ B ] GAME - Nexus.prefab.
//
// It is an ordinary placed block: it can be dragged, deleted and saved like any other, and
// this component adds only "it is a target with health". Nothing here assumes there is
// exactly one — GameRegistry keeps a list, and agents pick the nearest.
//
// HEALTH IS NOT SAVED. RoomData stores what the room IS, not the state of a fight in
// progress, and a half-damaged nexus reloading at half health would be a surprise rather
// than a feature. Placing a nexus, saving, and loading gives a fresh one — which is also
// what makes "leave the mode and come back" a clean reset.

using UnityEngine;

namespace VRMP.Game
{
    [DisallowMultipleComponent]
    public class Nexus : MonoBehaviour, IHealthSource
    {
        [Header("Health")]
        [Min(1f)]
        [Tooltip("Starting health. Restored whenever the game becomes live again, so " +
                 "editing and returning gives a clean fight rather than resuming a " +
                 "half-finished one.")]
        [SerializeField] private float _maxHealth = 100f;

        [Header("Targeting")]
        [Tooltip("Metres above the block's origin that agents aim at and attack from. " +
                 "The origin sits at the block's centre, so aiming there is usually right; " +
                 "raise it if the model's body is offset.")]
        [SerializeField] private float _aimHeight = 0f;

        [Header("Health bar")]
        [Tooltip("Do NOT add a HealthBar automatically. \u26a0 Inverted on purpose: the nexus " +
                 "prefab predates this field, so it loads as false \u2014 which here means " +
                 "\"yes, show the bar\". Add a HealthBar by hand to configure it; this only " +
                 "adds one when none is present.")]
        [SerializeField] private bool _noAutoHealthBar;

        public float Health { get; private set; }
        public float MaxHealth => _maxHealth;
        public bool IsAlive => Health > 0f;

        /// <summary>Where agents path to and strike. Read fresh — the block can be dragged.</summary>
        public Vector3 AimPoint => transform.position + Vector3.up * _aimHeight;

        // --- Shape ----------------------------------------------------------------------
        //
        // ⚠ REACH IS MEASURED TO THE NEXUS'S SURFACE, NOT ITS CENTRE.
        //
        // Measuring to the centre silently assumed a small nexus. It is a placed block the
        // player can scale: at 1 m wide its faces are already 0.5 m from the centre, so
        // with a 0.6 m attack range almost all "standing room within range of the centre"
        // is INSIDE the block. Mobs walked up to the face, stopped, and could never hit.
        //
        // Computed from the BoxColliders' own geometry rather than Collider.bounds or
        // ClosestPoint: both read the physics copy of the pose, and with
        // AutoSyncTransforms off that copy lags a dragged block by a physics step.

        private BoxCollider[] _boxes;

        private BoxCollider[] Boxes
        {
            get
            {
                if (_boxes == null || _boxes.Length == 0)
                    _boxes = GetComponentsInChildren<BoxCollider>(true);
                return _boxes;
            }
        }

        /// <summary>
        /// Horizontal distance from <paramref name="point"/> to the nearest face of the
        /// nexus. Zero when the point is over or inside the block.
        /// </summary>
        public float SurfaceDistance(Vector3 point)
        {
            float best = float.MaxValue;
            bool any = false;

            foreach (var box in Boxes)
            {
                if (box == null || box.isTrigger) continue;

                // Clamp the point into the box in the box's own space, bring it back,
                // and measure flat. Exact for any rotation or scale.
                var t = box.transform;
                var local = t.InverseTransformPoint(point) - box.center;
                var half = box.size * 0.5f;

                var clamped = new Vector3(
                    Mathf.Clamp(local.x, -half.x, half.x),
                    Mathf.Clamp(local.y, -half.y, half.y),
                    Mathf.Clamp(local.z, -half.z, half.z));

                var nearest = t.TransformPoint(clamped + box.center);
                float dx = nearest.x - point.x, dz = nearest.z - point.z;
                float d = Mathf.Sqrt(dx * dx + dz * dz);

                if (d < best) best = d;
                any = true;
            }

            if (any) return best;

            // No box collider at all: fall back to the centre, the old behaviour.
            var c = AimPoint - point;
            c.y = 0f;
            return c.magnitude;
        }

        /// <summary>
        /// TRUE 3D distance from <paramref name="point"/> to the nearest face. For flyers:
        /// SurfaceDistance is flat on purpose (a walker beside a tall nexus is in reach),
        /// but a drone hovering two metres above the nexus is not.
        /// </summary>
        public float SurfaceDistance3D(Vector3 point)
        {
            float best = float.MaxValue;

            foreach (var box in Boxes)
            {
                if (box == null || box.isTrigger) continue;

                var t = box.transform;
                var local = t.InverseTransformPoint(point) - box.center;
                var half = box.size * 0.5f;

                var clamped = new Vector3(
                    Mathf.Clamp(local.x, -half.x, half.x),
                    Mathf.Clamp(local.y, -half.y, half.y),
                    Mathf.Clamp(local.z, -half.z, half.z));

                float d = Vector3.Distance(t.TransformPoint(clamped + box.center), point);
                if (d < best) best = d;
            }

            return best < float.MaxValue ? best : Vector3.Distance(AimPoint, point);
        }

        /// <summary>Largest horizontal distance from the centre to the block's edge.</summary>
        public float FootprintRadius
        {
            get
            {
                float r = 0f;
                var centre = transform.position;

                foreach (var box in Boxes)
                {
                    if (box == null || box.isTrigger) continue;

                    var t = box.transform;
                    var h = box.size * 0.5f;

                    for (int sx = -1; sx <= 1; sx += 2)
                    for (int sz = -1; sz <= 1; sz += 2)
                    {
                        var corner = t.TransformPoint(box.center + new Vector3(h.x * sx, 0f, h.z * sz));
                        float dx = corner.x - centre.x, dz = corner.z - centre.z;
                        r = Mathf.Max(r, Mathf.Sqrt(dx * dx + dz * dz));
                    }
                }

                return r;
            }
        }

        /// <summary>
        /// Height of the ground the nexus stands on. Standing room is searched around THIS,
        /// not the aim point: the navmesh also covers the nexus's own roof, and a search
        /// centred higher up picks the roof over the floor beside it.
        /// </summary>
        public float BaseHeight
        {
            get
            {
                float y = float.MaxValue;

                foreach (var box in Boxes)
                {
                    if (box == null || box.isTrigger) continue;
                    var t = box.transform;
                    var bottom = t.TransformPoint(box.center - new Vector3(0f, box.size.y * 0.5f, 0f));
                    y = Mathf.Min(y, bottom.y);
                }

                return y < float.MaxValue ? y : transform.position.y;
            }
        }

        private void Awake()
        {
            // The bar is a separate class that works for anything with health; the nexus
            // just makes sure it has one. Attached from code rather than on the prefab
            // because prefabs are edited in the Editor, and a bar that only appears after
            // a manual step is a bar that silently does not appear.
            if (!_noAutoHealthBar && GetComponent<HealthBar>() == null)
                gameObject.AddComponent<HealthBar>();
        }

        private void OnEnable()
        {
            Health = _maxHealth;
            GameRegistry.Register(this);
        }

        // Covers deletion too: destroying the block runs OnDisable, so the registry needs
        // no separate cleanup pass and can never hand out a destroyed nexus.
        private void OnDisable() => GameRegistry.Unregister(this);

        /// <summary>Take a hit. Returns true when this blow was the one that killed it.</summary>
        public bool Damage(float amount)
        {
            if (!IsAlive || amount <= 0f) return false;

            Health = Mathf.Max(0f, Health - amount);

            if (Health > 0f) return false;

            Debug.Log($"[VRMP] Nexus '{name}' destroyed.");
            return true;
        }

        /// <summary>Back to full. Called by the spawner side when play resumes.</summary>
        public void ResetHealth() => Health = _maxHealth;
    }
}
