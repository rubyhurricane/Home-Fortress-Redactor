// OpeningFrameTag.cs
// Marks a window/door frame instance spawned into an opening.
//
// Two jobs:
//
// 1. Be findable by GetComponentInParent, so the geometry walkers that ask "what shape
//    is this object?" can skip frames. Without it, a frame's MeshFilter would be swept
//    up by ResizeGeometry.LocalBounds — enlarging the wall's computed bounds and
//    thereby corrupting WallTag.EndA/EndB (which MagnetSnap uses to find wall ends) and
//    the placement of ResizeController's arrows.
//
// 2. Show/hide its own renderers. Once the hole is cut the frame's box has served its
//    purpose and just clutters the opening, so it is hidden by default and only shown
//    while the wall it belongs to is hovered. Renderers are toggled rather than the
//    GameObject, so the collider stays live and the frame keeps its place in the
//    hierarchy (deactivating it would also stop it being found on the next rebuild).

using UnityEngine;

namespace VRMP.Build.Openings
{
    public class OpeningFrameTag : MonoBehaviour
    {
        [Tooltip("Index of the opening this frame fills, for rebuild bookkeeping.")]
        public int OpeningIndex = -1;

        private Renderer[] _renderers;

        // No cached "current" flag: the renderers themselves are the truth. A frame can
        // be created by Instantiate or by AddComponent on a prefab whose renderers are
        // already off, and guessing the starting state would leave the two out of step.
        private void Awake() => _renderers = GetComponentsInChildren<Renderer>(true);

        /// <summary>Show or hide the frame's geometry (colliders are left alone).</summary>
        public void SetVisible(bool visible)
        {
            if (_renderers == null) _renderers = GetComponentsInChildren<Renderer>(true);

            for (int i = 0; i < _renderers.Length; i++)
                if (_renderers[i] != null && _renderers[i].enabled != visible)
                    _renderers[i].enabled = visible;
        }
    }
}
