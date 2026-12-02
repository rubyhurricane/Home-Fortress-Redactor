// HandPoseAnimator.cs
// Curls the fingers of one hand from that controller's trigger and grip values.
//
// WHY NOT AN ANIMATOR CONTROLLER
// The pose here is a pure function of two analog axes — there is no state to sit in and
// no transition to blend between. An AnimatorController would add a state machine, a
// controller asset and two float parameters to express "rotate these fingers by t", and
// would then fight anything else that wants to drive the same bones (the body IK that is
// planned for remote avatars, for one). Rotating the joints directly in LateUpdate is
// less machinery and stays predictable.
//
// WHICH FINGERS FOLLOW WHAT
// Grip curls the three fingers you actually close around an object (middle, ring, little)
// plus the thumb. The index follows the TRIGGER, so pointing works: rest your finger off
// the trigger and the hand points, squeeze and it closes. This is the convention every
// VR title uses and it is what makes HandRaycaster's ray look intentional.
//
// BONE LOOKUP
// Humanoid rigs are asked through Animator.GetBoneTransform. The avatar FBX here imports
// as Generic today, so there is a by-name fallback matching the VRChat/VRM convention the
// model uses (Index_Proximal.L, Thumb_Distal.R, ...). Whichever resolves, the rest of the
// script is the same, so switching the FBX to Humanoid later changes nothing here.
//
// Put one per hand, on (or above) the hand model. It reads the analog values from a
// ControllerInputListener — the same source GrabHand uses — so it cannot disagree with
// what the grab system thinks the hand is doing.

using UnityEngine;
using VRMP.DebugTools;

namespace VRMP.Avatar
{
    public class HandPoseAnimator : MonoBehaviour
    {
        // Order matters: it is the order of HumanBodyBones' finger entries and the order
        // the by-name lookup builds its bone names in.
        private enum Finger { Thumb, Index, Middle, Ring, Little }

        [Header("Hand")]
        [SerializeField] private HandSide _hand = HandSide.Right;

        [Tooltip("Trigger/grip source. Leave empty to auto-find the listener for this hand.")]
        [SerializeField] private ControllerInputListener _listener;

        [Tooltip("Root of the hand rig. Leave empty to search from this object.")]
        [SerializeField] private Transform _rigRoot;

        [Header("Curl")]
        [Tooltip("Degrees each joint rotates at a full curl.")]
        [SerializeField] private float _curlDegrees = 80f;

        [Tooltip("The thumb folds across the palm rather than into it, so it curls less.")]
        [SerializeField] private float _thumbCurlScale = 0.55f;

        [Tooltip("Seconds to reach the target pose. 0 follows the input exactly; a little " +
                 "smoothing hides the controller's own jitter near the ends of its travel.")]
        [SerializeField] private float _smoothing = 0.06f;

        [Header("Axis")]
        [Tooltip("Local axis the four fingers bend around. Blender-authored rigs are " +
                 "usually X; flip the sign if the fingers bend backwards.\n\n" +
                 "The vector's LENGTH scales the angle: (-0.5,0,0) bends half as far as " +
                 "(-1,0,0), and a zero vector leaves the finger alone.")]
        [SerializeField] private Vector3 _curlAxis = new Vector3(-1f, 0f, 0f);

        [Tooltip("The thumb gets its own axis, because it folds ACROSS the palm rather " +
                 "than into it.\n\n" +
                 "Careful: in this rig every bone runs along its local Y (each joint's " +
                 "translation from its parent is ~(0,1,0)), so Y is the bone's own length " +
                 "— rotating around it spins the thumb like a drill instead of bending it. " +
                 "The bend axes are the two perpendicular to the bone: Z here, X for the " +
                 "other fingers.\n\n" +
                 "The vector's LENGTH scales the angle, stacking on top of Thumb Curl " +
                 "Scale: (0,0,0.1) bends a tenth as far as (0,0,1).")]
        [SerializeField] private Vector3 _thumbCurlAxis = new Vector3(0f, 0f, -1f);

        [Tooltip("Mirror the thumb axis on the left hand. A rig whose left thumb is a " +
                 "mirrored duplicate of the right needs this; one whose bones were built " +
                 "separately usually does not.")]
        [SerializeField] private bool _mirrorThumbOnLeft = true;

        [Header("Pointing")]
        [Tooltip("Hold a pointing finger out by itself while reaching for a physical " +
                 "button on the hand palette.\n\n" +
                 "The index follows the TRIGGER, so the finger only extends when the " +
                 "trigger is released — reaching for a button otherwise means remembering " +
                 "how to hold the controller. The buttons publish the zone; see " +
                 "Build/Physical/HandPointing.cs.")]
        [SerializeField] private bool _autoPointAtButtons = true;

        [Tooltip("Seconds to blend into and out of the pointing pose.\n\n" +
                 "Its own blend, separate from Smoothing: Smoothing only filters the two " +
                 "input axes, so swapping the target outright would snap the fingers.")]
        [SerializeField] private float _pointBlend = 0.08f;

        // [finger, joint] — joint 0 is proximal, 2 is distal. Nulls are tolerated: a rig
        // missing a joint simply does not animate it.
        private readonly Transform[,] _joints = new Transform[5, 3];
        private readonly Quaternion[,] _restPose = new Quaternion[5, 3];

        private float _grip, _trigger;      // smoothed
        private float _gripVel, _triggerVel;

        // How far into the pointing pose we are, 0..1, with its own velocity for
        // SmoothDamp. Blended rather than switched so the hand never snaps.
        private float _pointWeight, _pointVel;

        // NonSerialized deliberately. _joints is a readonly array Unity never serializes,
        // so it comes back empty after a domain reload (script recompile, entering Play
        // Mode) — while a plain private bool WOULD be restored as true, leaving this
        // claiming to be resolved while holding nothing. The two must reset together.
        [System.NonSerialized] private bool _resolved;

        private void Awake()
        {
            ResolveListener();
            if (_rigRoot == null) _rigRoot = transform;

            _resolved = ResolveBones();
            if (!_resolved)
            {
                Debug.LogWarning($"[VRMP] HandPoseAnimator ({_hand}): no finger bones found " +
                                 $"under '{_rigRoot.name}'. Fingers will not animate.", this);
                enabled = false;
                return;
            }

            CacheRestPose();
        }

        // Awake resolves the listener for the handedness in force at the time, but the
        // player can switch hands mid-session from the start menu. Without this the
        // fingers of each hand would keep reading the controller they were bound to at
        // load, so a left-handed switch left them following the wrong hand entirely.
        private void OnEnable() => VRMP.Core.Handedness.Changed += OnHandednessChanged;
        private void OnDisable() => VRMP.Core.Handedness.Changed -= OnHandednessChanged;

        private void OnHandednessChanged()
        {
            _listener = FindListener();
            _listenerLeftHanded = VRMP.Core.Handedness.LeftHanded;
        }

        // LateUpdate, so the curl is applied after anything that poses or moves the hand
        // this frame — otherwise a skeleton driver overwrites the fingers right after we
        // set them and nothing appears to happen.
        private void LateUpdate()
        {
            if (!_resolved) return;

            // Asked every frame, not just in Awake. The listeners live in another prefab
            // and only enrol with ControllerInputListener.For() in their OnEnable, so an
            // animator that wakes first gets null — and holding on to that null is what
            // froze one hand's fingers for a whole session while the other worked, purely
            // on wake-up order. Handedness is also only read from PlayerPrefs after the
            // scene has woken (it bootstraps AfterSceneLoad and fires no Changed for the
            // initial swap), so a left-handed start needs the re-check too.
            ResolveListener();

            float targetGrip   = _listener != null ? Mathf.Clamp01(_listener.Grip)    : 0f;
            float targetTrigger = _listener != null ? Mathf.Clamp01(_listener.Trigger) : 0f;

            if (_smoothing > 0f)
            {
                _grip    = Mathf.SmoothDamp(_grip,    targetGrip,    ref _gripVel,    _smoothing);
                _trigger = Mathf.SmoothDamp(_trigger, targetTrigger, ref _triggerVel, _smoothing);
            }
            else
            {
                _grip = targetGrip;
                _trigger = targetTrigger;
            }

            // Reaching for a physical button takes the pose over. The role is what the
            // buttons report against (_hand is the PHYSICAL side of this rig), so a
            // left-handed player — whose palette rides the other hand — needs no branch
            // here and no extra authoring.
            HandSide role = VRMP.Core.Handedness.Logical(_hand);
            float wantPoint = _autoPointAtButtons &&
                              VRMP.Build.Physical.HandPointing.ShouldPoint(role) ? 1f : 0f;

            _pointWeight = _pointBlend > 0f
                ? Mathf.SmoothDamp(_pointWeight, wantPoint, ref _pointVel, _pointBlend)
                : wantPoint;

            // Pointing is grip=1, trigger=0 — the same two numbers the Hand Pose Preview
            // window calls "Point". Blending the AXES rather than the finished curls
            // keeps the thumb scale and the per-finger axes applying exactly as before,
            // and at full weight the controller's own input is completely displaced:
            // that is the "whatever the trigger and grip are doing" part.
            float grip    = Mathf.Lerp(_grip,    1f, _pointWeight);
            float trigger = Mathf.Lerp(_trigger, 0f, _pointWeight);

            ApplyCurl(Finger.Thumb,  grip * _thumbCurlScale);
            ApplyCurl(Finger.Index,  trigger);
            ApplyCurl(Finger.Middle, grip);
            ApplyCurl(Finger.Ring,   grip);
            ApplyCurl(Finger.Little, grip);
        }

        /// <summary>
        /// Curl one finger to t (0 = open, 1 = closed). Every joint rotates from its cached
        /// rest pose, never from its current one — accumulating onto the live rotation
        /// would drift a little further closed every frame.
        /// </summary>
        private void ApplyCurl(Finger finger, float t)
        {
            int f = (int)finger;

            // The axis vector's LENGTH scales the angle, so (0,0,0.1) bends a tenth as far
            // as (0,0,1) about the same axis. A unit vector changes nothing, which keeps
            // every existing setting behaving exactly as before.
            Vector3 axis = CurlAxisFor(finger);
            float magnitude = axis.magnitude;
            if (magnitude < 1e-6f) return;      // a zero axis means "do not bend this finger"

            Quaternion delta = Quaternion.AngleAxis(_curlDegrees * t * magnitude,
                                                    axis / magnitude);

            for (int j = 0; j < 3; j++)
            {
                var joint = _joints[f, j];
                if (joint == null) continue;
                joint.localRotation = _restPose[f, j] * delta;
            }
        }

        /// <summary>
        /// The axis a finger rotates around. The thumb has its own, and on the left hand
        /// that axis may need mirroring: mirrored rigs put the left thumb's local axes in
        /// the opposite handedness, so the same rotation closes one thumb and opens the
        /// other. The four fingers are unaffected — their axis lies in the mirror plane.
        /// </summary>
        private Vector3 CurlAxisFor(Finger finger)
        {
            // Returned unnormalized on purpose: ApplyCurl reads the length as an angle
            // multiplier, so normalizing here would throw that away.
            if (finger != Finger.Thumb)
                return _curlAxis;

            var axis = _thumbCurlAxis;
            if (_mirrorThumbOnLeft && _hand == HandSide.Left)
                axis = -axis;

            return axis;
        }

        private void CacheRestPose()
        {
            for (int f = 0; f < 5; f++)
                for (int j = 0; j < 3; j++)
                    if (_joints[f, j] != null)
                        _restPose[f, j] = _joints[f, j].localRotation;
        }

        // --- Live tuning -----------------------------------------------------------
        // Writable at runtime for AvatarTuner. The curl is recomputed from the rest pose
        // every frame, so a change shows up immediately without re-caching anything.

        public Vector3 ThumbCurlAxis { get => _thumbCurlAxis; set => _thumbCurlAxis = value; }
        public Vector3 CurlAxis      { get => _curlAxis;      set => _curlAxis = value; }
        public float   CurlDegrees   { get => _curlDegrees;   set => _curlDegrees = value; }
        public float   ThumbCurlScale{ get => _thumbCurlScale;set => _thumbCurlScale = value; }

        // --- Editor preview --------------------------------------------------------
        // Used by the Hand Pose Preview window to dial in the curl axes without entering
        // Play Mode or building to a device. Runtime behaviour is untouched: these only
        // reuse the same bone lookup and curl maths the game uses.

        /// <summary>Which hand this animator drives. For editor tooling.</summary>
        public HandSide PreviewHand => _hand;

        /// <summary>How many of the 15 joints resolved. For editor tooling.</summary>
        public int PreviewBoneCount
        {
            get
            {
                int n = 0;
                for (int f = 0; f < 5; f++)
                    for (int j = 0; j < 3; j++)
                        if (_joints[f, j] != null) n++;
                return n;
            }
        }

        /// <summary>
        /// Resolve bones and remember the rest pose so preview can restore it. Safe to
        /// call outside Play Mode, where Awake has not run.
        /// </summary>
        public void BeginPreview()
        {
            // Always re-resolve. _resolved survives a domain reload with the array it
            // describes left empty, and the rig may have been assigned, moved or replaced
            // since the last preview — trusting the old answer is what made this report
            // 0/15 with the bones sitting right there in the scene.
            _resolved = ResolveBones();

            if (!_resolved)
            {
                string where = _rigRoot != null ? _rigRoot.name : name;
                Debug.LogWarning($"[VRMP] HandPoseAnimator ({_hand}): no finger bones " +
                                 $"found under '{where}' or anywhere in the open scene.", this);
                return;
            }

            CacheRestPose();
        }

        /// <summary>Pose the fingers as the given inputs would at runtime.</summary>
        public void PreviewPose(float grip, float trigger)
        {
            if (!_resolved) return;

            grip = Mathf.Clamp01(grip);
            trigger = Mathf.Clamp01(trigger);

            ApplyCurl(Finger.Thumb,  grip * _thumbCurlScale);
            ApplyCurl(Finger.Index,  trigger);
            ApplyCurl(Finger.Middle, grip);
            ApplyCurl(Finger.Ring,   grip);
            ApplyCurl(Finger.Little, grip);

            MarkBonesDirty();
        }

        /// <summary>
        /// Outside Play Mode nothing polls transforms, so a bone written directly keeps its
        /// old rendered pose until something tells the editor it changed. The skinned mesh
        /// is what actually needs re-skinning, so its renderer is flagged too — flagging
        /// only the bones leaves the mesh drawn at the previous pose.
        /// </summary>
        private void MarkBonesDirty()
        {
#if UNITY_EDITOR
            if (Application.isPlaying) return;

            for (int f = 0; f < 5; f++)
                for (int j = 0; j < 3; j++)
                    if (_joints[f, j] != null)
                        UnityEditor.EditorUtility.SetDirty(_joints[f, j]);

            if (_rigRoot != null)
                foreach (var smr in _rigRoot.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                    UnityEditor.EditorUtility.SetDirty(smr);
#endif
        }

        /// <summary>Put every joint back where preview found it.</summary>
        public void EndPreview()
        {
            if (!_resolved) return;

            for (int f = 0; f < 5; f++)
                for (int j = 0; j < 3; j++)
                    if (_joints[f, j] != null)
                        _joints[f, j].localRotation = _restPose[f, j];

            MarkBonesDirty();
        }

        // --- Bone resolution -------------------------------------------------------

        /// <summary>Fills _joints. True if at least one joint was found.</summary>
        private bool ResolveBones()
        {
            var animator = _rigRoot != null ? _rigRoot.GetComponentInParent<Animator>() : null;
            if (animator != null && animator.isHuman && ResolveFromHumanoid(animator))
                return true;

            if (ResolveByName(SearchRoots()))
                return true;

            // Nothing under the assigned root. Widen to the whole scene before giving up:
            // the rig is often somewhere else entirely (this animator lives on a controller,
            // the skeleton lives under the avatar), and an assigned Rig Root can also be a
            // nested prefab's stripped root, whose children are not reachable through it
            // outside Play Mode. Finding the bones matters more than where we were told
            // to look.
            var all = FindObjectsByType<Transform>(FindObjectsInactive.Include,
                                                   FindObjectsSortMode.None);
            return ResolveByName(all);
        }

        /// <summary>Transforms under the assigned root (or this object), in search order.</summary>
        private Transform[] SearchRoots()
        {
            var root = _rigRoot != null ? _rigRoot : transform;
            return root.GetComponentsInChildren<Transform>(true);
        }

        private bool ResolveFromHumanoid(Animator animator)
        {
            // HumanBodyBones lays the finger joints out contiguously, thumb first, in the
            // same finger order as our enum: LeftThumbProximal, LeftThumbIntermediate,
            // LeftThumbDistal, LeftIndexProximal, ... so the whole block is one offset.
            int start = _hand == HandSide.Left
                ? (int)HumanBodyBones.LeftThumbProximal
                : (int)HumanBodyBones.RightThumbProximal;

            bool any = false;
            for (int f = 0; f < 5; f++)
            {
                for (int j = 0; j < 3; j++)
                {
                    var bone = animator.GetBoneTransform((HumanBodyBones)(start + f * 3 + j));
                    _joints[f, j] = bone;
                    if (bone != null) any = true;
                }
            }
            return any;
        }

        private bool ResolveByName(Transform[] all)
        {
            // The avatar model follows the VRChat/VRM convention: "Index_Proximal.L".
            // Matching is case-insensitive and ignores the separator, so "index proximal l"
            // and "Index_Proximal_L" resolve too — exporters disagree about the separator
            // and a rig that is right apart from a dot is not worth a silent failure.
            string[] fingers = { "thumb", "index", "middle", "ring", "little" };
            string[] joints  = { "proximal", "intermediate", "distal" };
            string side = _hand == HandSide.Left ? "l" : "r";

            if (all == null || all.Length == 0) return false;
            bool any = false;

            for (int f = 0; f < 5; f++)
            {
                for (int j = 0; j < 3; j++)
                {
                    var bone = FindBone(all, fingers[f], joints[j], side);
                    _joints[f, j] = bone;
                    if (bone != null) any = true;
                }
            }

            // "little" and "pinky" name the same finger; try again if the rig uses the
            // other word.
            if (_joints[(int)Finger.Little, 0] == null)
            {
                for (int j = 0; j < 3; j++)
                {
                    var bone = FindBone(all, "pinky", joints[j], side);
                    _joints[(int)Finger.Little, j] = bone;
                    if (bone != null) any = true;
                }
            }

            return any;
        }

        private static Transform FindBone(Transform[] all, string finger, string joint, string side)
        {
            foreach (var t in all)
            {
                string n = Normalize(t.name);
                if (!n.Contains(finger) || !n.Contains(joint)) continue;

                // Blender exports leaf bones as "..._end"; they carry no skinning and
                // rotating them does nothing visible, so skip them and keep looking.
                if (n.EndsWith("end")) continue;

                if (!MatchesSide(n, side)) continue;
                return t;
            }
            return null;
        }

        /// <summary>Lowercase, separators removed: "Index_Proximal.L" -> "indexproximall".</summary>
        private static string Normalize(string name) =>
            name.ToLowerInvariant().Replace("_", "").Replace(".", "").Replace(" ", "").Replace("-", "");

        /// <summary>
        /// The side marker is the last character once separators are gone. Checking the
        /// tail rather than searching anywhere matters: "little" contains an l, so a
        /// substring test would match every left-hand finger against the right hand too.
        /// </summary>
        private static bool MatchesSide(string normalized, string side) =>
            normalized.Length > 0 && normalized[normalized.Length - 1].ToString() == side;

        /// <summary>
        /// The fingers of this hand follow its PHYSICAL controller, which a left-handed
        /// player reads through the other role's listener (Core/Handedness). Cheap enough
        /// for every frame: once resolved it returns at the first check, and For() walks a
        /// list of two.
        /// </summary>
        private void ResolveListener()
        {
            if (_listener != null && _listenerLeftHanded == VRMP.Core.Handedness.LeftHanded) return;
            _listener = FindListener();
            _listenerLeftHanded = VRMP.Core.Handedness.LeftHanded;
        }

        private ControllerInputListener FindListener() =>
            ControllerInputListener.For(VRMP.Core.Handedness.Logical(_hand));

        private bool _listenerLeftHanded;
    }
}
