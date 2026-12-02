// DraggableGrounded.cs
// Drag behaviour for anything that stands on the floor: walls, cabinets, tables, trunks.
// The hand/stick moves the object freely in the horizontal (X/Z) plane; the Y is derived
// by raycasting down onto the floor so the object's base sits on it (works on uneven
// floors). It never tilts (KeepsUpright) and is never held rigidly in-hand.
//
// It still turns with the hand, about the vertical only (TurnsWithHandYaw): grab a table
// by its edge, turn the hand, and the table turns around it. Stick yaw and reeling work
// via the base Draggable. Walls opt out of the hand turn (DraggableWall).
//
// Split out of DraggableWall, which keeps only the wall-specific part (joints).

using UnityEngine;

namespace VRMP.Build
{
    public class DraggableGrounded : Draggable
    {
        [Header("Floor snapping")]
        [Tooltip("Layers considered floor for the downward raycast. Frames and other " +
                 "decoration must NOT be in here.")]
        [SerializeField] private LayerMask _floorMask = ~0;

        [Tooltip("Layers that can never be 'floor', whatever Floor Mask says. This " +
                 "component is added at runtime, so Floor Mask keeps its ~0 default unless " +
                 "code sets it — this is the safety net.")]
        [SerializeField] private LayerMask _neverFloorMask = 0;
        [Tooltip("How far up to start the down-ray, and how far it reaches.")]
        [SerializeField] private float _rayUp = 2f;
        [SerializeField] private float _rayDown = 20f;

        /// <summary>
        /// Make <paramref name="go"/> floor-anchored: its plain Draggable (from the prefab)
        /// is replaced by a DraggableGrounded on <paramref name="floorMask"/>.
        ///
        /// The mask is set from code because the component is added at runtime and an
        /// inspector value can never reach it — left at ~0 the down-ray would seat a
        /// cabinet on top of whatever furniture it passes over.
        /// </summary>
        public static DraggableGrounded Ensure(GameObject go, LayerMask floorMask)
        {
            if (go == null) return null;

            var existing = go.GetComponent<DraggableGrounded>();
            if (existing != null) { existing._floorMask = floorMask; return existing; }

            var plain = go.GetComponent<Draggable>();
            if (plain != null) Destroy(plain);

            var grounded = go.AddComponent<DraggableGrounded>();
            grounded._floorMask = floorMask;
            return grounded;
        }

        /// <summary>The project's Floor layer as a mask, or everything if it is missing.</summary>
        public static LayerMask DefaultFloorMask
        {
            get
            {
                int m = LayerMask.GetMask("Floor");
                return m != 0 ? m : ~0;
            }
        }

        // Floor-anchored: never grab rigidly in-hand.
        public override bool SupportsAttachedGrab => false;

        // Must stay vertical — resize arrows may only yaw it, never tilt it.
        public override bool KeepsUpright => true;

        // ...but turns with the hand about the vertical, like a cup does in the hand.
        protected override bool TurnsWithHandYaw => true;

        private static readonly RaycastHit[] _hits = new RaycastHit[16];
        private bool _hasLastFloorY;
        private float _lastFloorY;

        // Constrain the desired position: keep X/Z, put the base on the floor below.
        protected override Vector3 ConstrainTarget(Vector3 desired)
        {
            float floorY;
            if (TryFindFloorY(desired, out float found)) { floorY = found; _lastFloorY = found; _hasLastFloorY = true; }
            else if (_hasLastFloorY) floorY = _lastFloorY; // keep last known floor
            else floorY = desired.y;                       // fallback

            float halfHeight = transform.localScale.y * 0.5f;
            return new Vector3(desired.x, floorY + halfHeight, desired.z);
        }

        /// <summary>How far above the desired centre the floor search starts, in metres.</summary>
        protected float RayUp => _rayUp;

        /// <summary>
        /// World Y of the floor under <paramref name="desired"/> (the wanted CENTRE of the
        /// object), or false if there is none.
        ///
        /// Furniture raycasts down and takes the highest thing it hits — a cabinet may
        /// stand on a table. Walls override this and ask the floor itself (DraggableWall),
        /// so nothing but floor can ever be ground for them.
        /// </summary>
        protected virtual bool TryFindFloorY(Vector3 desired, out float floorY)
        {
            Vector3 start = new Vector3(desired.x, desired.y + _rayUp, desired.z);
            float maxDist = _rayUp + _rayDown;

            // Raycast down, skipping our OWN colliders (self-hit caused the jitter).
            int count = Physics.RaycastNonAlloc(start, Vector3.down, _hits, maxDist,
                _floorMask, QueryTriggerInteraction.Ignore);

            float bestY = float.NegativeInfinity;
            bool found = false;
            for (int i = 0; i < count; i++)
            {
                var c = _hits[i].collider;
                if (IsOwnCollider(c)) continue;   // ignore self (and our own frames)
                if (IsNeverFloor(c)) continue;    // ignore decoration on other walls too
                if (_hits[i].point.y > bestY) { bestY = _hits[i].point.y; found = true; }
            }

            floorY = bestY;
            return found;
        }

        /// <summary>
        /// Is this collider part of THIS object (including anything spawned into it later,
        /// such as window/door frames)?
        ///
        /// Tested by walking the hierarchy rather than against a list captured in Awake:
        /// frames are created when an opening is cut, long after Awake, so a cached list
        /// would not contain them. The down-ray would then hit the wall's own frame,
        /// treat it as the floor, and shove the wall upward — once per cut opening.
        /// </summary>
        private bool IsOwnCollider(Collider c)
        {
            if (c == null) return false;
            return c.transform == transform || c.transform.IsChildOf(transform);
        }

        /// <summary>
        /// Things that are never ground: the configured layers, plus any window/door frame
        /// anywhere. A frame is decoration sitting inside a wall — landing a wall on top of
        /// another wall's frame is never what the player meant.
        ///
        /// A CEILING IS NEVER GROUND EITHER, and this is not hypothetical. The down-ray
        /// starts _rayUp (2 m) above the object's CENTRE — about 3.15 m up for a standard
        /// 2.3 m wall — so it starts ABOVE the ceiling that wall is holding and takes the
        /// HIGHEST hit it finds. With _floorMask at its ~0 default (walls still run that
        /// way), a ceiling panel would be read as the floor and the wall would be seated
        /// on its own roof, climbing every frame of a drag.
        ///
        /// Tested by COMPONENT rather than by layer, so it holds whatever layer the
        /// ceiling system is configured to use — the same reasoning that makes
        /// IsDecoration a component check.
        /// </summary>
        private bool IsNeverFloor(Collider c)
        {
            if (c == null) return true;
            if ((_neverFloorMask.value & (1 << c.gameObject.layer)) != 0) return true;
            if (c.GetComponentInParent<VRMP.Ceiling.CeilingSurface>() != null) return true;
            return VRMP.Build.Openings.OpeningDecoration.IsDecoration(c);
        }
    }
}
