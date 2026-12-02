// OpeningFrameVisibility.cs
// Shows a wall's opening frames only while the ray is pointed at that wall.
//
// Once a hole is cut, the frame box has served its purpose — leaving it visible fills
// every window and doorway with a solid block. So frames are hidden by default and
// revealed on hover, which keeps them reachable for editing without cluttering the room.
//
// Hovering the WALL reveals all of its frames (not just the one under the cursor): the
// frames sit inside the holes, so requiring the ray to land exactly on one would make
// them hard to find — and the ray is deliberately kept off the Frames layer anyway
// (see OpeningController._wallMask).
//
// One of these in the scene drives every wall. Put it next to OpeningController.

using System.Collections.Generic;
using UnityEngine;
using VRMP.Core;
using VRMP.DebugTools;
using VRMP.Net;

namespace VRMP.Build.Openings
{
    public class OpeningFrameVisibility : MonoBehaviour
    {
        [Header("Ray")]
        [Tooltip("Hand whose ray reveals frames. Match OpeningController's hand.")]
        [SerializeField] private HandSide _hand = HandSide.Right;
        [Tooltip("Layers the ray may hit. Match OpeningController's Wall Mask.")]
        [SerializeField] private LayerMask _wallMask = ~0;
        [SerializeField] private float _maxDistance = 20f;

        [Tooltip("Also reveal frames on the wall currently selected for editing.")]
        [SerializeField] private bool _revealSelected = true;

        // The wall shown last frame, so exactly one wall is lit at a time.
        private WallOpenings _shown;

        private void OnEnable() => GameContext.Register(this);

        private void OnDisable()
        {
            GameContext.Unregister(this);
            if (_shown != null) _shown.SetFramesVisible(false);
            _shown = null;
        }

        private void Update()
        {
            // Frames belong to the opening-display mode. While it is off a cut opening is
            // just a hole: nothing to see and nothing to hit, so hover reveals nothing.
            // Checked before the raycast so the whole probe is skipped when it can't act.
            WallOpenings target = DisplayEnabled ? RaycastWall() : null;

            // A selected wall stays lit even when the ray wanders off, so you can look
            // away while editing it.
            if (target == null && _revealSelected && DisplayEnabled)
                target = SelectedWall();

            if (target == _shown) return;

            if (_shown != null) _shown.SetFramesVisible(false);
            _shown = target;
            if (_shown != null) _shown.SetFramesVisible(true);
        }

        /// <summary>
        /// Is the opening-display mode on? Missing service means off — a wall must not
        /// start showing frames just because the toggle failed to register.
        /// </summary>
        private static bool DisplayEnabled =>
            GameContext.Get<OpeningEditMode>()?.EditEnabled ?? false;

        // HandRay applies every muting rule (touch reach, menu UI) before casting, so a
        // wall only lights up when this hand is genuinely indicating it.
        private WallOpenings RaycastWall() =>
            VRMP.Build.HandRay.Cast(_hand, _wallMask, _maxDistance).Get<WallOpenings>();

        private WallOpenings SelectedWall()
        {
            var sel = GameContext.Get<VRMP.Modes.SelectionController>();
            if (sel == null || sel.Primary == null) return null;
            return sel.Primary.GetComponentInParent<WallOpenings>();
        }

    }
}
