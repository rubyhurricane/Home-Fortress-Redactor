// ResizeProfile.cs
// Per-object settings for the resize arrows: which shape the object is, and which
// faces get a handle.
//
// The component is OPTIONAL. ResizeController resolves the profile with a fallback
// chain, so existing prefabs need no editing:
//
//   1. ResizeProfile present  -> use it
//   2. else WallTag present   -> Wall
//   3. else cylinder ShapeMesh -> Cylinder
//   4. else                   -> Box with all six faces
//
// Axis convention matches BoxBuildState: local X = width/thickness,
// local Y = height, local Z = length.

using UnityEngine;

namespace VRMP.Build.Resize
{
    public enum ResizeShape
    {
        /// <summary>Up to 6 handles, one per enabled face.</summary>
        Box,

        /// <summary>2 handles along local Z (length) only. Thickness and height stay
        /// stick-driven — a wall's thickness is fixed and its height is WallTag's job.</summary>
        Wall,

        /// <summary>2 handles on the local Y axis ends, plus radius handles on ±X/±Z
        /// that scale X and Z together. Used by generated cylinders (trunk, cup) —
        /// see ShapeFor.</summary>
        Cylinder,
    }

    public class ResizeProfile : MonoBehaviour
    {
        public ResizeShape Shape = ResizeShape.Box;

        [Header("Faces (Box only)")]
        public bool PlusX = true;
        public bool MinusX = true;
        public bool PlusY = true;
        public bool MinusY = true;
        public bool PlusZ = true;
        public bool MinusZ = true;

        /// <summary>Smallest size an object can be resized to when it has no profile of
        /// its own, metres. Small on purpose: a 20 mm pipe or a cup must be reachable, and
        /// building already allows any size.</summary>
        public const float DefaultMinSize = 0.005f;

        [Header("Limits — world size along the dragged axis, in metres")]
        public float MinSize = DefaultMinSize;
        public float MaxSize = 10f;

        [Tooltip("Allow the resize drag to rotate the object as well. Off for things whose " +
                 "orientation is not the player's to choose — an opening is a hole in a " +
                 "wall, so it can only ever face the way the wall does.")]
        public bool AllowRotation = true;

        /// <summary>Is the face on <paramref name="axis"/> (0=X,1=Y,2=Z) in direction
        /// <paramref name="sign"/> (+1/-1) enabled? Box only; other shapes pick their
        /// own fixed handle sets.</summary>
        public bool FaceEnabled(int axis, float sign)
        {
            bool plus = sign > 0f;
            return axis switch
            {
                0 => plus ? PlusX : MinusX,
                1 => plus ? PlusY : MinusY,
                2 => plus ? PlusZ : MinusZ,
                _ => false,
            };
        }

        /// <summary>Default profile values for an object that has no ResizeProfile
        /// component. Never added to the object — used read-only.</summary>
        public static ResizeShape ShapeFor(Transform target)
        {
            if (target.GetComponent<VRMP.Build.Parallelepiped.WallTag>() != null)
                return ResizeShape.Wall;

            // Cylinders are generated on the plain cube prefab at runtime, so they carry
            // no ResizeProfile; the shape component is what says "round".
            var shape = target.GetComponent<VRMP.Build.Shapes.ShapeMesh>();
            if (shape != null && shape.Shape == BlockShape.Cylinder)
                return ResizeShape.Cylinder;
            return ResizeShape.Box;
        }
    }
}
