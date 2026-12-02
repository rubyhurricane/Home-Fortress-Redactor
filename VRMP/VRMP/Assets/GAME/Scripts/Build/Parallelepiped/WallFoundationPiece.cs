// WallFoundationPiece.cs
// Marker on the child object WallFoundation hangs below a wall.
//
// Its only job is to be findable by OpeningDecoration.IsDecoration: the foundation is not
// part of the wall's shape, so it must not enlarge WallTag's bounds (which would move the
// wall ends, BottomY, joints and the magnet), be mistaken for the wall's own mesh, or be
// treated as ground by a down-ray.

using UnityEngine;

namespace VRMP.Build.Parallelepiped
{
    public class WallFoundationPiece : MonoBehaviour { }
}
