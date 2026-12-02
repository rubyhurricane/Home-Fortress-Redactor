// AvatarBoneFollow.cs
// Drives avatar bones directly from tracked transforms. No IK.
//
// WHY DIRECT INSTEAD OF IK
// Three-point IK has to invent everything it is not told: where the elbow goes, where the
// hips sit, what happens when the player reaches past the avatar's arm length. Every one
// of those guesses has degenerate cases — a target too close to the shoulder, a bend axis
// that collapses, a triangle with no solution — and they surface as arms that sag, snap or
// vanish. Bones pinned straight to tracked transforms have no such cases: what you see is
// what tracking reported, and when it looks wrong the fix is a number in the inspector
// rather than a geometry bug.
//
// WHAT THIS DOES
// Each entry pins one bone to one tracked transform, with a position and rotation offset
// and a per-axis choice of what to copy. That covers the honest part of the problem —
// hands on controllers, head on the HMD — and simply does not attempt the part that needs
// inference. Arms between shoulder and hand stay in their rest pose unless bound.
//
// Finger curl is unaffected: HandPoseAnimator runs on the same bones afterwards, and this
// never touches finger joints.

using System;
using UnityEngine;
using VRMP.Net;

namespace VRMP.Avatar
{
    public class AvatarBoneFollow : MonoBehaviour
    {
        public enum Space { World, Parent }

        [Serializable]
        public class Binding
        {
            [Tooltip("Bone on the avatar to drive.")]
            public Transform Bone;

            [Tooltip("Tracked transform to follow. Leave empty to use the Source below.")]
            public Transform Target;

            [Tooltip("Which tracked transform to use when Target is empty.")]
            public RigSource Source = RigSource.None;

            [Header("What to copy")]
            public bool FollowPosition = true;
            public bool FollowRotation = true;

            [Header("Offsets")]
            [Tooltip("Added in the TARGET's local space, so it stays put as the target turns.")]
            public Vector3 PositionOffset;

            [Tooltip("Applied after the target's rotation. This is where a controller-to-bone " +
                     "axis difference gets corrected.")]
            public Vector3 RotationOffset;

            [Tooltip("Mirror the offsets' X (position) and Y/Z (rotation) — for the left " +
                     "side of a mirrored rig.")]
            public bool Mirror;

            [HideInInspector] public Quaternion RestLocalRotation;
            [HideInInspector] public Vector3 RestLocalPosition;
            [HideInInspector] public bool RestCached;
        }

        public enum RigSource { None, Head, LeftHand, RightHand }

        [Header("Auto-bind")]
        [Tooltip("Find the head and wrist bones by name on start, so the list below does " +
                 "not have to be filled in by hand. Bindings you add yourself are kept — " +
                 "auto-bind only fills in bones it has no entry for.")]
        [SerializeField] private bool _autoBind = true;

        [Tooltip("Rotation offset applied to auto-bound wrists. Controllers point forward " +
                 "along Z while this rig's bones run along their local Y, so the hand needs " +
                 "turning to match. (0,90,90) is right for the Bamiko rig.")]
        [SerializeField] private Vector3 _wristRotationOffset = new Vector3(0f, 90f, 90f);

        [Tooltip("Position offset from controller to wrist, in the controller's own space. " +
                 "The controller is tracked inside your closed fist, not at the wrist joint, " +
                 "so the wrist sits back and slightly out from the tracked point.\n\n" +
                 "(0.05, -0.01, -0.1) is right for the Bamiko rig, found in-headset. X is " +
                 "mirrored automatically on the left hand.")]
        [SerializeField] private Vector3 _wristPositionOffset = new Vector3(0.05f, -0.01f, -0.1f);

        [Tooltip("Also drive the head bone from the HMD. Off by default: with the camera " +
                 "inside the head, the player sees the inside of their own skull.")]
        [SerializeField] private bool _bindHead;

        [Tooltip("Bone bindings, applied in order. Parents should come before children so a " +
                 "child is not moved and then dragged by its parent in the same frame.")]
        [SerializeField] private Binding[] _bindings = Array.Empty<Binding>();

        [Header("Rig")]
        [Tooltip("Leave empty to use XRRigReference.Instance.")]
        [SerializeField] private XRRigReference _rig;

        public Vector3 WristRotationOffset => _wristRotationOffset;
        public Vector3 WristPositionOffset => _wristPositionOffset;

        private void Start()
        {
            if (_rig == null) _rig = XRRigReference.Instance;

            if (_rig == null)
                Debug.LogWarning("[VRMP] AvatarBoneFollow: no XRRigReference; bindings using " +
                                 "Source will not follow.", this);

            if (_autoBind) AutoBind();
            CacheRest();
        }

        /// <summary>
        /// Fill in the standard bindings by bone name. The rig follows the VRChat/VRM
        /// convention (Wrist.L, Wrist.R, Head), which is what this matches — separators are
        /// ignored so exporter differences do not matter.
        /// </summary>
        public void AutoBind()
        {
            var all = GetComponentsInChildren<Transform>(true);
            var list = new System.Collections.Generic.List<Binding>(_bindings);

            AddIfMissing(list, all, "wrist", "r", RigSource.RightHand, false);
            AddIfMissing(list, all, "wrist", "l", RigSource.LeftHand, true);

            if (_bindHead)
                AddIfMissing(list, all, "head", null, RigSource.Head, false);

            _bindings = list.ToArray();

            int live = 0;
            foreach (var b in _bindings)
                if (b.Bone != null) live++;

            if (live == 0)
                Debug.LogWarning("[VRMP] AvatarBoneFollow: auto-bind found no bones under " +
                                 $"'{name}'. Check that the model is a child of this object " +
                                 "and that the FBX has Optimize Game Objects off.", this);
        }

        private void AddIfMissing(System.Collections.Generic.List<Binding> list,
                                  Transform[] all, string part, string side,
                                  RigSource source, bool mirror)
        {
            // An entry already pointing at this source is the author's, and overwriting it
            // would silently discard hand-tuned offsets.
            foreach (var b in list)
                if (b != null && b.Source == source && b.Bone != null) return;

            var bone = FindBone(all, part, side);
            if (bone == null) return;

            // Offsets are left at zero: hand bindings take theirs from the shared Wrist
            // fields at apply time, so copying them here would just create a second,
            // stale copy that silently wins if the shared value is ever changed.
            list.Add(new Binding
            {
                Bone = bone,
                Source = source,
                FollowPosition = true,
                FollowRotation = true,
                Mirror = mirror,
            });
        }

        /// <summary>
        /// Name match with separators stripped, so "Wrist.L", "Wrist_L" and "wrist l" all
        /// resolve. The side marker is checked as the LAST character rather than searched
        /// for anywhere — several bone names contain an 'l', and a substring test would
        /// match the wrong hand.
        /// </summary>
        private static Transform FindBone(Transform[] all, string part, string side)
        {
            foreach (var t in all)
            {
                string n = t.name.ToLowerInvariant()
                            .Replace("_", "").Replace(".", "").Replace(" ", "").Replace("-", "");

                if (!n.Contains(part)) continue;

                // Blender exports leaf bones as "..._end"; they carry no skinning and
                // driving one does nothing visible. "twist" bones sit between real joints
                // to spread deformation and are not the joint itself.
                if (n.EndsWith("end") || n.Contains("twist")) continue;

                if (side != null)
                {
                    if (n.Length == 0 || n[n.Length - 1].ToString() != side) continue;
                }

                return t;
            }
            return null;
        }

        // LateUpdate so tracked poses for this frame have already been written, and so the
        // finger curl in HandPoseAnimator (also LateUpdate) sees bones already placed.
        private void LateUpdate()
        {
            foreach (var b in _bindings)
                Apply(b);
        }

        private void Apply(Binding b)
        {
            if (b == null || b.Bone == null) return;

            // Physical hand of the bone's side, whichever role it plays (Core/Handedness).
            Transform target = b.Target != null ? b.Target : Resolve(b.Source);
            if (_rig != null) target = _rig.Physical(target);
            if (target == null) return;

            // Hand bindings read the shared wrist offsets rather than their own copy, so
            // there is exactly one place to set them. A binding keeps its own values only
            // when it is for something other than a hand.
            bool isHand = b.Source == RigSource.LeftHand || b.Source == RigSource.RightHand;

            if (b.FollowRotation)
            {
                Vector3 e = isHand ? _wristRotationOffset : b.RotationOffset;
                if (b.Mirror) e = new Vector3(e.x, -e.y, -e.z);
                b.Bone.rotation = target.rotation * Quaternion.Euler(e);
            }

            if (b.FollowPosition)
            {
                Vector3 o = isHand ? _wristPositionOffset : b.PositionOffset;
                if (b.Mirror) o = new Vector3(-o.x, o.y, o.z);

                // Offset in the target's frame, so a correction for "the controller is held
                // in the fist, not at the wrist" keeps pointing the same way as the hand
                // turns. A world-space offset would swing around instead.
                b.Bone.position = target.position + target.rotation * o;
            }
        }

        private Transform Resolve(RigSource source)
        {
            if (_rig == null) return null;

            return source switch
            {
                RigSource.Head      => _rig.Head,
                RigSource.LeftHand  => _rig.LeftHand,
                RigSource.RightHand => _rig.RightHand,
                _ => null,
            };
        }

        private void CacheRest()
        {
            foreach (var b in _bindings)
            {
                if (b?.Bone == null || b.RestCached) continue;

                b.RestLocalRotation = b.Bone.localRotation;
                b.RestLocalPosition = b.Bone.localPosition;
                b.RestCached = true;
            }
        }

        /// <summary>Put every bound bone back to the pose the rig shipped with.</summary>
        public void RestoreRest()
        {
            foreach (var b in _bindings)
            {
                if (b?.Bone == null || !b.RestCached) continue;

                b.Bone.localRotation = b.RestLocalRotation;
                b.Bone.localPosition = b.RestLocalPosition;
            }
        }

        // --- Editor preview --------------------------------------------------------

        /// <summary>Bind and apply once, for the preview window. Safe outside Play Mode.</summary>
        public void PreviewApply(XRRigReference rig)
        {
            if (rig != null) _rig = rig;

            if (_autoBind) AutoBind();
            CacheRest();
            LateUpdate();

#if UNITY_EDITOR
            if (!Application.isPlaying)
            {
                foreach (var smr in GetComponentsInChildren<SkinnedMeshRenderer>(true))
                    UnityEditor.EditorUtility.SetDirty(smr);
            }
#endif
        }

        /// <summary>
        /// What the bindings currently amount to. Reports bones and targets separately:
        /// outside Play Mode the rig usually is not resolvable yet, and that is expected —
        /// a missing BONE is the real problem, a missing target at edit time is not.
        /// </summary>
        public string Report()
        {
            int bones = 0, targets = 0;
            var names = new System.Text.StringBuilder();

            foreach (var b in _bindings)
            {
                if (b?.Bone == null) continue;

                bones++;
                if (names.Length > 0) names.Append(", ");
                names.Append(b.Bone.name);

                if (b.Target != null || Resolve(b.Source) != null) targets++;
            }

            if (bones == 0)
                return "No bones bound. Press Auto-bind now.";

            return $"{bones} bones bound: {names}\n" +
                   $"{targets}/{bones} targets resolvable" +
                   (targets < bones && !Application.isPlaying
                       ? " (the rig resolves at runtime)" : "");
        }
    }
}
