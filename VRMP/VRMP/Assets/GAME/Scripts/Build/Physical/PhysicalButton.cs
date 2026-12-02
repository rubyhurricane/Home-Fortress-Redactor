// PhysicalButton.cs
// A button you press with your finger: the cap physically sinks under the fingertip and
// fires when it has travelled far enough.
//
// WHY NOT A RIGIDBODY AND A CONFIGURABLE JOINT
// The obvious "physical" answer is a spring joint and let PhysX push the cap. It is the
// wrong tool here. The fingertip is a tracked, teleporting transform, not a force —
// it moves several centimeters between frames and can be INSIDE the cap on the very
// first frame it exists, which a solver resolves by launching the cap across the room.
// (This project has already been bitten by exactly that class of bug — see the note on
// reactive transform loops in CLAUDE.md.) Driving the cap kinematically from the finger's
// depth is deterministic, frame-rate independent, and cannot explode.
//
// HOW THE PRESS IS MEASURED
// The button has a local press axis (-Z by default: the cap sinks INTO the panel, away
// from the player). Each frame it takes the deepest fingertip that is within the cap's
// footprint, projects it onto that axis, and that projection — minus the tip's radius,
// so contact is at the surface of the finger, not its center — is the press depth.
// The cap is then placed at that depth, clamped to _travel. No finger, no depth: the
// cap returns to rest at _returnSpeed rather than snapping, which is what makes it read
// as a spring instead of a teleport.
//
// PRESS AND RELEASE ARE DIFFERENT DEPTHS (hysteresis)
// Firing and un-firing at the same depth makes a button chatter: tracking jitter of a
// millimeter around the threshold produces a burst of presses. So it fires at
// _actuationPoint and only re-arms once the finger backs out to _releasePoint, which is
// shallower. This is how a real switch behaves and it is the single most important thing
// for the button to feel solid.
//
// LATCHING (toggle buttons)
// A button can be held down — SetLatched(true) — and it stays sunk until something calls
// SetLatched(false). The button NEVER latches itself on press, on purpose: whether a press
// should stick is a fact about the state the button represents, not about the press, and
// only the owner of that state knows it. Subscribe to Pressed, do the work, then latch the
// result. A self-latching button desynchronises from the thing it controls the moment
// anything else changes that thing.
//
// A latch is a floor on the depth, not a fixed position. To un-press a latched button you
// simply press it again — but note that a LATCHED button fires on the finger arriving, not
// on a depth threshold. A latched cap sits proud at 85% of travel, so depth thresholds are
// unusable: a finger merely resting on it already reads past actuation, while "releasing"
// would mean pulling below the surface of a cap that is physically in the way. See
// UpdateActuation.
//
// ARBITRATION
// A press is attributed to the hand that made it, and routed through the same gates as
// every other intent: InputGate.Blocked (a menu click just happened), and the button's
// own re-arm. It also reports HandUI.ReportOverUI for the pressing hand while a finger
// is inside it, so the world ray of that hand stands down — otherwise reaching through
// a floating button to press it also builds a block on the wall behind it. Same bug,
// same fix as the flat menu; see HandUI.cs.

using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;
using VRMP.Core;
using VRMP.DebugTools;

namespace VRMP.Build.Physical
{
    public class PhysicalButton : MonoBehaviour
    {
        [Header("Cap")]
        [Tooltip("The part that visibly sinks. Leave empty to use this object's first child.")]
        [SerializeField] private Transform _cap;

        [Tooltip("Local axis the cap travels along, in THIS object's space. -Z means the " +
                 "cap sinks away from a player facing the button's front face.")]
        [SerializeField] private Vector3 _pressAxis = new Vector3(0f, 0f, -1f);

        [Tooltip("How far the cap can sink, in meters. Real buttons are 3-6 mm; in VR a " +
                 "little more reads better because tracking noise is ~1 mm.")]
        [SerializeField] private float _travel = 0.012f;

        [Tooltip("Half-extents of the pressable face (meters, local X/Y). A fingertip " +
                 "outside this box is ignored, so you cannot press a button by reaching " +
                 "past its edge.")]
        [SerializeField] private Vector2 _faceHalfSize = new Vector2(0.03f, 0.03f);

        [Header("Actuation")]
        [Tooltip("Fraction of travel at which the button fires (0..1).")]
        [Range(0.1f, 1f)]
        [SerializeField] private float _actuationPoint = 0.7f;

        [Tooltip("Fraction of travel the finger must back out to before the button can " +
                 "fire again. MUST be below the actuation point — the gap is what stops " +
                 "tracking jitter from firing a burst of presses.")]
        [Range(0f, 0.9f)]
        [SerializeField] private float _releasePoint = 0.4f;

        [Tooltip("Cap return speed in meters per second when no finger is on it.")]
        [SerializeField] private float _returnSpeed = 0.25f;

        [Header("Latch")]
        [Tooltip("How deep the cap sits while latched, as a fraction of travel. Must be " +
                 "at or above the actuation point, or the latched cap would sit at a depth " +
                 "that reads as 'not pressed'.\n\n" +
                 "This is purely how the latched button LOOKS — it does not affect whether " +
                 "it can be pressed again, because a latched button is re-pressed by the " +
                 "finger's own depth, not the cap's. 1 is fine.")]
        [Range(0.1f, 1f)]
        [SerializeField] private float _latchDepth = 0.5f;

        [Tooltip("Smallest travel left below the latch, in meters. Un-latching means " +
                 "pushing the cap through that remaining travel, so if it is thinner than " +
                 "tracking noise (~1 mm) the button becomes physically impossible to " +
                 "un-press — the target is smaller than the hand's precision. Latch Depth " +
                 "is lowered at startup to keep at least this much.")]
        [SerializeField] private float _minTravelBelowLatch = 0.004f;

        [Tooltip("How far past the cap face the finger must withdraw before a latched " +
                 "button counts as released, in meters. A latched press is decided by " +
                 "contact, so this is the hysteresis that stops a resting finger from " +
                 "chattering on and off. Roughly a few times tracking noise.")]
        [SerializeField] private float _releaseSlack = 0.005f;

        [Tooltip("Let the button flip its own latch on every press, so it behaves as a " +
                 "self-contained toggle.\n\n" +
                 "Leave OFF when something else owns the state the button represents " +
                 "(PhysicalButtonToolLatch, or your own SetLatched call) — the cap then " +
                 "follows that state and cannot drift out of sync with it.\n\n" +
                 "Turn ON for a button that IS its own state, or while wiring one up: " +
                 "without an owner answering, a latched button has nothing to release it " +
                 "and stays stuck down.")]
        [SerializeField] private bool _selfToggle;

        [Tooltip("Ignore presses while InputGate is blocking — i.e. right after a menu " +
                 "click. Leave on unless this button must be pressable mid-gesture.")]
        [SerializeField] private bool _respectInputGate = true;

        [Tooltip("Log the press state every frame the finger is in the button. Turn on to " +
                 "find out why a button will not fire; it is noisy, so turn it back off.")]
        [SerializeField] private bool _logPressState;

        [Header("Pointing")]
        [Tooltip("Ask the hand to hold a pointing finger out while a fingertip is near " +
                 "this button.\n\n" +
                 "The index finger only extends when the trigger is RELEASED, so without " +
                 "this, reaching for a button means remembering how to hold the " +
                 "controller. See HandPointing.cs.")]
        [SerializeField] private bool _requestPointingPose = true;

        [Tooltip("Distance from the cap at which the hand starts pointing, in meters. " +
                 "Generous on purpose: it has to trip before the finger arrives, or the " +
                 "pose would land after the press it was meant to help.")]
        [SerializeField] private float _pointingEnterRadius = 0.12f;

        [Tooltip("Distance at which pointing stops, in meters. MUST be larger than the " +
                 "enter radius.\n\n" +
                 "One radius for both would chatter: a hand held at the boundary crosses " +
                 "it several times a second on tracking noise alone, and the fingers " +
                 "would buzz open and shut. Same reason Actuation and Release Point are " +
                 "two numbers. Corrected in Awake if set below enter.")]
        [SerializeField] private float _pointingExitRadius = 0.16f;

        [Header("Feedback")]
        [Tooltip("Renderer tinted on hover/press. Leave empty to use the cap's renderer.")]
        [SerializeField] private Renderer _capRenderer;
        [SerializeField] private Color _hoverColor = new(0.25f, 0.65f, 1f, 1f);
        [SerializeField] private Color _pressedColor = new(1f, 0.85f, 0.15f, 1f);

        [Tooltip("Controller haptics on press, 0 to disable.")]
        [Range(0f, 1f)]
        [SerializeField] private float _hapticAmplitude = 0.4f;
        [SerializeField] private float _hapticDuration = 0.05f;

        [Header("Events")]
        [Tooltip("Fired once when the cap passes the actuation point.")]
        [SerializeField] private UnityEvent _onPressed;

        [Tooltip("Fired once when the finger backs out past the release point.")]
        [SerializeField] private UnityEvent _onReleased;

        [Tooltip("Fired the moment a press frees the latch — the cap stops standing proud " +
                 "and starts following the finger again.\n\n" +
                 "This is where a click sound belongs. On a latched button On Pressed comes " +
                 "later, when the finger lifts and the state flips; by then the snap the " +
                 "player felt has already passed.")]
        [SerializeField] private UnityEvent _onLatchReleased;

        /// <summary>Fired on press, with the hand that pressed. For code subscribers.</summary>
        public event System.Action<HandSide> Pressed;

        /// <summary>
        /// Fired the instant a press frees the latch — when the cap stops standing proud
        /// and starts following the finger again.
        ///
        /// This is a moment Pressed cannot express. On a latched button Pressed comes
        /// LATER, once the finger lifts and the state actually flips; that is the right
        /// time for logic, but the wrong time for a click, because by then the physical
        /// event the player felt is already a moment past. Feedback belongs on the release
        /// of the catch, which is what the hand feels.
        /// </summary>
        public event System.Action<HandSide> LatchReleased;

        /// <summary>
        /// Whether the button may fire at all. False = greyed out: the cap still moves
        /// under the finger (a button that ignores the hand feels broken, not disabled),
        /// but no press, latch-release or event comes out of it.
        ///
        /// This is the physical counterpart of Selectable.interactable, which is what
        /// gates a flat UI button — a PhysicalButton wired straight to a UnityEvent has
        /// no Selectable, so nothing else could disable it. Driven by
        /// ToolModeButtonGate; see ToolModeButtonGate.cs.
        /// </summary>
        public bool Interactable
        {
            get => _interactable;
            set
            {
                if (_interactable == value) return;
                _interactable = value;

                // Going dead mid-press must not strand the press: a listener that paired
                // Pressed with Released would wait for a Released that never comes.
                if (!_interactable && _isPressed)
                {
                    _isPressed = false;
                    _releasingLatch = false;
                    _onReleased?.Invoke();
                }
            }
        }
        private bool _interactable = true;

        // Gated-off pushes: armed until the finger crosses the actuation point (one refusal
        // sound), re-armed when it backs out. See UpdateActuation.
        private bool _deniedArmed = true;

        [Tooltip("Tint used while the button is gated off (see Interactable).")]
        [SerializeField] private Color _disabledColor = new(0.35f, 0.35f, 0.35f, 1f);

        /// <summary>0..1 — how far the cap is currently sunk.</summary>
        public float Depth01 => _travel > 0f ? _depth / _travel : 0f;

        /// <summary>True while the button is held past its actuation point.</summary>
        public bool IsPressed => _isPressed;

        /// <summary>True while the cap is latched down.</summary>
        public bool IsLatched => _latched;

        /// <summary>
        /// Hold the cap down, or let it go — the toggle/switch behaviour.
        ///
        /// DELIBERATELY NOT SELF-SERVING: the button never latches itself on press. Whether
        /// a press should stick is a question about the STATE THE BUTTON REPRESENTS, and
        /// only the owner of that state can answer it. "Magnet on" latches because the
        /// magnet turned on; if the magnet refuses, or something else turns it off later,
        /// the cap must follow the magnet, not its own memory of being poked. A button that
        /// latched itself would drift out of sync with the thing it controls the first time
        /// anything else changed that thing — which is exactly the bug this design avoids.
        ///
        /// So: subscribe to Pressed, do the work, then call SetLatched(result).
        ///
        /// Safe to call every frame with the same value; it only acts on a change.
        /// </summary>
        /// <param name="on">true = stay pressed down, false = release.</param>
        public void SetLatched(bool on)
        {
            // An un-latch gesture is in progress: the finger pressed the latch free and the
            // cap is on its way back up, but the state has not flipped yet. Re-latching now
            // would abort that mid-gesture — and it is exactly what an owner polling its
            // tool every frame does, because the tool is still ON until the gesture lands.
            //
            // Without this, PhysicalButtonToolLatch's Update re-latched the button one
            // frame after LateUpdate freed it, every single time: the cap visibly moved,
            // but the release could never complete and the state never changed. Let the
            // gesture finish; the owner's next poll will agree with the result.
            if (_releasingLatch && on) return;

            if (_latched == on) return;
            _latched = on;

            if (_logPressState)
            {
                // Who moved the latch? A latch that is set but never cleared means the
                // owner of the state stopped answering — the usual cause of a button
                // that will not un-press. The stack trace names the caller.
                Debug.Log($"[VRMP] '{name}' SetLatched({on})\n{System.Environment.StackTrace}");
            }

            // Start disarmed: the finger that triggered this is usually still on the cap,
            // and must not count as a press against the latch it just created.
            _unlatchArmed = false;
            _releasingLatch = false;

            // Latching counts as being held for anything asking IsPressed, and lifting it
            // has to raise OnReleased — otherwise a listener that paired the two events
            // stays stuck believing the button is still held.
            //
            // Deliberately NOT firing Pressed here. The usual caller is a listener already
            // handling Pressed, and re-raising it would either recurse or deliver the same
            // press twice. SetLatched reports a state change, not a new press.
            if (_latched)
            {
                _isPressed = true;
            }
            else if (_isPressed)
            {
                // Nothing is holding the cap down any more. The old code only cleared this
                // when the CAP had sprung back past the release point, but a latched cap
                // sits at 85% and never gets there — so IsPressed stayed true forever once
                // a button had been latched. Clear it unless a finger is genuinely still
                // pressing the (now free) cap.
                if (Depth01 <= _releasePoint || _fingerDepth01 <= _releasePoint)
                {
                    _isPressed = false;
                    _onReleased?.Invoke();
                }
            }
        }

        /// <summary>Flip the latch. Convenience for a plain toggle.</summary>
        public void ToggleLatched() => SetLatched(!_latched);

        private Vector3 _capRestLocalPos;
        private float _depth;               // meters, 0..-_travel along the axis
        private bool _isPressed;
        private bool _latched;

        // Latch re-press bookkeeping. Both exist because the finger that caused a latch is
        // still inside the button when the latch is applied, and a still-present finger
        // must not read as a new press.
        // The finger has left the cap at least once since the latch was set, so a new
        // press on it is a real press and not the same still-present finger.
        private bool _unlatchArmed;

        // The latch has been freed by a press and the cap is following the finger again,
        // but the state has not flipped yet — it flips when the cap rises back past the
        // latch depth. This is what makes "press, then lift" one gesture.
        private bool _releasingLatch;

        // How far the FINGER has come in, 0..1 of travel, before the latch floor is applied.
        // Diagnostic only — the latched press is decided by contact edges, not depth.
        private float _fingerDepth01;

        private HandSide _pressingHand;

        // Which hands are currently inside the pointing zone, by role. Keyed per hand
        // rather than one flag for the button: both hands can be near at once, and each
        // needs its own hysteresis state or one would reset the other's.
        private readonly Dictionary<HandSide, bool> _pointingNear = new();

        // The hand role this button is mounted on, if any (ResolveMount). That hand is
        // never asked to point at it.
        private bool _mountResolved, _hasMount;
        private HandSide _mountHand;

        private MaterialPropertyBlock _mpb;
        private Color _restColor;
        private bool _hasRestColor;
        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");

        private void Awake()
        {
            if (_cap == null && transform.childCount > 0) _cap = transform.GetChild(0);
            if (_cap == null)
            {
                Debug.LogWarning($"[VRMP] PhysicalButton '{name}': no cap assigned and no " +
                                 "child to use. The button will fire but nothing will move.", this);
            }
            else
            {
                _capRestLocalPos = _cap.localPosition;
            }

            if (_capRenderer == null && _cap != null)
                _capRenderer = _cap.GetComponentInChildren<Renderer>();

            if (_capRenderer != null)
            {
                _mpb = new MaterialPropertyBlock();
                // sharedMaterial, not material: reading .material instantiates a copy of
                // the material for every button in the scene.
                var mat = _capRenderer.sharedMaterial;
                if (mat != null && mat.HasProperty(BaseColorId))
                {
                    _restColor = mat.GetColor(BaseColorId);
                    _hasRestColor = true;
                }
            }

            // A release point at or above actuation is the chatter bug, and it is easy to
            // misconfigure in the inspector. Clamp rather than trust it.
            if (_releasePoint >= _actuationPoint)
                _releasePoint = Mathf.Max(0f, _actuationPoint - 0.2f);

            // A latch shallower than actuation would hold the cap at a depth that reads as
            // "not pressed" — the button would look released while claiming to be latched.
            if (_latchDepth < _actuationPoint)
                _latchDepth = _actuationPoint;

            ClampLatchDepthToUsableTravel();

            // An exit radius at or below enter is the chatter bug (see the tooltip), and
            // it is easy to misconfigure. Clamp rather than trust it.
            if (_pointingExitRadius <= _pointingEnterRadius)
                _pointingExitRadius = _pointingEnterRadius * 1.33f;
        }

        /// <summary>
        /// Keep enough travel below the latch that a hand can actually press through it.
        ///
        /// Un-latching means pushing the cap the distance LEFT below Latch Depth. At 0.85
        /// of a 10 mm button that is 1.5 mm, and the useful part of it — between re-arm
        /// and actuation — is half a millimetre. Tracking noise is about a millimetre, so
        /// the button becomes impossible to un-press: the target is finer than the hand
        /// can aim. That is a configuration that cannot work rather than a preference, so
        /// it is corrected instead of obeyed.
        /// </summary>
        private void ClampLatchDepthToUsableTravel()
        {
            if (_travel <= 0f || _minTravelBelowLatch <= 0f) return;

            float maxDepth = 1f - (_minTravelBelowLatch / _travel);
            if (maxDepth < 0.1f) maxDepth = 0.1f;   // very short button: keep it pressable

            if (_latchDepth > maxDepth)
            {
                Debug.LogWarning(
                    $"[VRMP] PhysicalButton '{name}': Latch Depth {_latchDepth:F2} left only " +
                    $"{(1f - _latchDepth) * _travel * 1000f:F1} mm below the latch — thinner " +
                    $"than tracking noise, so the button could be pressed but never " +
                    $"un-pressed. Lowered to {maxDepth:F2} " +
                    $"({_minTravelBelowLatch * 1000f:F0} mm below). Raise Travel if you " +
                    $"want the cap to sit deeper.", this);
                _latchDepth = maxDepth;
            }
        }

        // LateUpdate: the fingertip is a bone of a rig posed in LateUpdate by
        // HandPoseAnimator. Reading it in Update would use last frame's finger position,
        // which at speed is a centimeter of lag — enough to press a button visibly late.
        private void LateUpdate()
        {
            ReportPointingZone();

            float target = DeepestFingerDepth(out HandSide hand, out bool touching);

            // Remember the raw finger depth before the latch floor clamps it away. A
            // latched cap stops moving, so this is the only signal left that says how far
            // in the hand actually is — and it is what un-presses a latched button.
            // Decays toward 0 when nothing is touching, so a hand that leaves the button
            // (rather than backing out through it) still re-arms the press.
            // NOT clamped to 1. A finger pressing a latched cap goes PAST full travel —
            // the cap is held at Latch Depth and the finger keeps coming — and clamping
            // here threw away exactly the part of the motion that un-latches it. With
            // Latch Depth 0.85 the unlatch threshold lands at 0.947 of travel, leaving a
            // 0.5 mm window before the clamp: too fine to hit by hand, which is why the
            // button pressed but would not un-press.
            _fingerDepth01 = touching && _travel > 0f
                ? Mathf.Max(0f, target / _travel)
                : 0f;

            // A latch is a FLOOR on the depth, not a fixed position. The cap rests at the
            // latch depth, and a finger can still push it deeper — which is what makes
            // pressing a latched button feel like pressing something, instead of pressing
            // a wall. It just cannot come back up past the latch until the latch is lifted.
            float floor = _latched ? _travel * _latchDepth : 0f;

            if (touching)
            {
                // Follow the finger exactly. This is the whole illusion: the cap does not
                // animate toward the finger, it IS where the finger put it.
                _depth = Mathf.Max(target, floor);

                // The hand is busy with this button — mute its world ray, exactly as the
                // flat menu does. Reported every frame of contact, not just on press,
                // because reaching toward the button already means "I want this button".
                HandUI.ReportOverUI(hand);
            }
            else
            {
                // Spring back at a fixed rate — to the latch depth if latched, else to rest.
                _depth = Mathf.MoveTowards(_depth, floor, _returnSpeed * Time.deltaTime);
            }

            _depth = Mathf.Clamp(_depth, 0f, _travel);

            ApplyCap();
            UpdateActuation(hand, touching);
            ApplyTint(touching);
        }

        /// <summary>
        /// Report every fingertip close enough that its hand should point.
        ///
        /// Deliberately NOT the press test: that one is a narrow box on the cap face, and
        /// a hand still on its way in fails it — the pose has to be ready BEFORE the
        /// finger arrives, so this is a plain sphere around the cap, much wider.
        ///
        /// Reported for every hand EXCEPT the one this button is mounted on. That hand
        /// closed a feedback loop: squeezing its trigger curls the index back toward its
        /// own wrist palette, to ~13 cm from the nearest cap — just past the 12.5 cm enter
        /// radius with a little wrist bend. The pointing pose then forced the index
        /// straight, which threw the tip ~25 cm out, past the exit radius; pointing
        /// ended, the finger curled back in, and round again at blend speed. The hand
        /// shook. A hand cannot press buttons strapped to its own wrist anyway.
        /// </summary>
        private void ReportPointingZone()
        {
            if (!_requestPointingPose) return;

            ResolveMount();

            Vector3 restPoint = _cap != null
                ? transform.TransformPoint(_capRestLocalPos)
                : transform.position;

            var tips = FingerTip.All;
            for (int i = 0; i < tips.Count; i++)
            {
                var tip = tips[i];
                if (tip == null) continue;

                HandSide hand = tip.Hand;

                // The hand this button rides on — see the summary for the loop it caused.
                if (_hasMount && hand == _mountHand)
                {
                    _pointingNear[hand] = false;
                    continue;
                }

                _pointingNear.TryGetValue(hand, out bool wasNear);

                // Hysteresis: a hand already pointing keeps pointing until it is well
                // clear, so the boundary cannot flicker.
                float radius = wasNear ? _pointingExitRadius : _pointingEnterRadius;
                float slack = radius + tip.Radius;

                bool near = (tip.Position - restPoint).sqrMagnitude <= slack * slack;
                _pointingNear[hand] = near;

                if (near) HandPointing.ReportNearButton(hand);
            }
        }

        /// <summary>
        /// Which hand ROLE this button is mounted on, from where it sits in the rig: under
        /// XRRigReference.LeftHand ("Left Controller") it rides the menu hand. A role, not a
        /// side, so it holds for a left-handed player too — the controller objects swap
        /// what they track, never their role, and FingerTip.Hand is a role as well.
        /// Retried until the rig exists; a button outside the rig has no mount.
        /// </summary>
        private void ResolveMount()
        {
            if (_mountResolved) return;

            var rig = VRMP.Net.XRRigReference.Instance;
            if (rig == null) return;

            _mountResolved = true;
            if (rig.LeftHand != null && transform.IsChildOf(rig.LeftHand))
            {
                _hasMount = true;
                _mountHand = HandSide.Left;
            }
            else if (rig.RightHand != null && transform.IsChildOf(rig.RightHand))
            {
                _hasMount = true;
                _mountHand = HandSide.Right;
            }
        }

        /// <summary>
        /// How deep the deepest qualifying fingertip has pushed, in meters along the press
        /// axis. Returns 0 and touching=false when no tip is on the face.
        /// </summary>
        private float DeepestFingerDepth(out HandSide hand, out bool touching)
        {
            hand = _pressingHand;
            touching = false;
            float deepest = 0f;

            Vector3 axis = transform.TransformDirection(_pressAxis.normalized);
            Vector3 restPoint = _cap != null
                ? transform.TransformPoint(_capRestLocalPos)
                : transform.position;

            var tips = FingerTip.All;
            for (int i = 0; i < tips.Count; i++)
            {
                var tip = tips[i];
                if (tip == null) continue;

                Vector3 toTip = tip.Position - restPoint;

                // Depth along the axis, measured to the SURFACE of the fingertip sphere,
                // not its center — otherwise the button only starts moving once the finger
                // is already half-buried in the cap.
                float depth = Vector3.Dot(toTip, axis) + tip.Radius;

                // Behind the face (not yet touching), or through the back of the button
                // (a hand that swept past it) — either way, not a press.
                //
                // The near edge gets a small dead zone while latched. Contact is what
                // decides a latched press, so contact must not flicker: the finger rests
                // against a cap standing 85% proud, and the last millimeter of pulling
                // away is exactly where tracking noise lives. Without the dead zone a
                // still finger chatters between touching and not, which reads as a burst
                // of arrivals — the same chatter the depth hysteresis prevents elsewhere.
                float nearEdge = _latched ? -_releaseSlack : 0f;
                if (depth <= nearEdge || depth > _travel + 0.05f) continue;

                // Inside the pressable face? Measured in the button's local X/Y, so a
                // finger reaching around the side cannot actuate it.
                Vector3 local = transform.InverseTransformPoint(tip.Position);
                if (Mathf.Abs(local.x) > _faceHalfSize.x + tip.Radius) continue;
                if (Mathf.Abs(local.y) > _faceHalfSize.y + tip.Radius) continue;

                if (depth > deepest)
                {
                    deepest = depth;
                    hand = tip.Hand;
                    touching = true;
                }
            }

            // Returned UNCLAMPED on purpose. A finger pressing a latched button goes past
            // full travel — the cap is pinned and cannot get out of the way — and clamping
            // here would erase exactly the part of the motion that re-presses it. The two
            // callers clamp for their own use: the cap to _travel, the finger reading to 1.
            return deepest;
        }

        private void ApplyCap()
        {
            if (_cap == null) return;
            _cap.localPosition = _capRestLocalPos + _pressAxis.normalized * _depth;
        }

        // A latched button is re-pressed at the SAME thresholds as a free one, measured
        // against the finger rather than the cap.
        //
        // The obvious model — "press the already-down button even deeper to release it",
        // the way a latching switch works in hardware — does not survive contact with a
        // hand that isn't really there. The cap is already sunk 85% of its travel, so
        // "deeper" is the last millimeter or two of a 12 mm button: less than tracking
        // noise, and the player's real finger has nothing to push against, so nothing
        // tells them how far in they are. The button became impossible to un-press.
        //
        // So while latched, the press is measured by how far the FINGER has come in
        // (_fingerDepth), not by how far the cap moved (_depth) — the cap cannot move,
        // it is held by the latch. The finger crossing the same actuation point it would
        // need for a free button fires the press; backing out past the release point
        // re-arms it. To the player it is simply "press it again to turn it off".
        private void UpdateActuation(HandSide hand, bool touching)
        {
            // Gated off: the cap still follows the finger above, so the button feels
            // present rather than frozen, but nothing fires. Checked before the re-arm
            // bookkeeping so a finger held on a button that becomes available again does
            // not count as a press already in progress.
            if (!_interactable)
            {
                _unlatchArmed = false;

                // A push that would have fired says "no" instead, once per push: the
                // finger crossing the actuation point plays the refusal, backing out past
                // the release point re-arms it. Finger depth, so a latched cap counts too.
                if (touching && _deniedArmed && _fingerDepth01 >= _actuationPoint)
                {
                    _deniedArmed = false;
                    VRMP.Build.Fx.ActionSfx.Invalid(transform.position);
                }
                else if (!touching || _fingerDepth01 <= _releasePoint)
                {
                    _deniedArmed = true;
                }
                return;
            }

            // Free button: the cap tracks the finger, so cap depth IS finger depth.
            // Latched: the cap is pinned, so only the finger's own depth means anything.
            float d01 = _latched ? _fingerDepth01 : Depth01;

            if (_logPressState && (touching || _latched || _releasingLatch))
            {
                // pressedIn is the number that decides an unlatch: how far the finger has
                // pushed the cap PAST the latch, as a fraction of the travel left below it.
                float rem = Mathf.Max(1f - _latchDepth, 0.01f);
                float pin = Mathf.Max(0f, (_fingerDepth01 - _latchDepth) / rem);

                Debug.Log($"[VRMP] '{name}' d01={d01:F2} pressedIn={pin:F2} " +
                          $"finger={_fingerDepth01:F2} cap={Depth01:F2} touch={touching} " +
                          $"latched={_latched} armed={_unlatchArmed} rel={_releasingLatch} " +
                          $"pressed={_isPressed} gate={InputGate.Blocked} " +
                          $"act={_actuationPoint:F2} relPt={_releasePoint:F2} " +
                          $"latchD={_latchDepth:F2}");
            }

            if (_latched)
            {
                // Pressing a LATCHED cap is measured from where the cap now sits, not from
                // the button's rest position.
                //
                // Measuring from rest cannot work: the cap stands proud at Latch Depth, so
                // a finger merely RESTING on its surface already reads 0.85 — past any
                // actuation point. The press would trip the instant the finger touched
                // down, and re-arming would require pulling the finger BELOW the surface of
                // a cap that is physically in the way. The button ended up either firing on
                // contact or never re-arming at all — both of which read as "stuck".
                //
                // So the travel that counts is what is LEFT below the latch: the finger has
                // to push the cap that extra distance, exactly as it would push a free
                // button through its own travel.
                // Deliberately NOT clamped to 1: the finger may push well past the bottom
                // of the remaining travel, and that overshoot is what gives the gesture
                // room to be hit at all. Clamping would flatten it back onto the threshold.
                float remaining = Mathf.Max(1f - _latchDepth, 0.01f);
                float pressedIn = Mathf.Max(0f, (_fingerDepth01 - _latchDepth) / remaining);

                // Re-arm once the finger backs off the cap face — by depth, not by losing
                // contact, because a finger resting on a proud cap never stops touching it.
                if (!touching || pressedIn <= _releasePoint) _unlatchArmed = true;

                if (!_unlatchArmed) return;
                if (pressedIn < _actuationPoint) return;
                if (_respectInputGate && InputGate.Blocked) return;

                // Free the cap NOW, so it stops standing proud and starts following the
                // finger again — that free travel is the physical cue that the latch let
                // go. The state itself does not change yet; see _releasingLatch below.
                _unlatchArmed = false;
                _releasingLatch = true;
                _pressingHand = hand;
                _latched = false;            // direct, not SetLatched: mid-gesture, no event
                _isPressed = true;

                Haptics(hand);
                _onLatchReleased?.Invoke();
                LatchReleased?.Invoke(hand);

                if (_logPressState)
                    Debug.Log($"[VRMP] '{name}' latch freed by {hand}, awaiting finger lift");
                return;
            }

            // --- Coming out of a latch: the state flips as the cap rises past the latch --
            //
            // Deciding it on the way OUT rather than the way in is what makes the gesture
            // cancellable: press, feel the cap let go, and if you change your mind just
            // keep the finger down — nothing switches until you actually let the cap up.
            if (_releasingLatch)
            {
                // Wait until the cap is clearly ABOVE where the latch held it. The margin
                // matters: firing exactly at Latch Depth would trip on the first millimeter
                // of lift, before the cap has visibly popped out, and tracking noise around
                // that line would make it fire while the finger is still resting there.
                if (d01 > _latchDepth - _releasePoint * 0.5f) return;

                _releasingLatch = false;
                _isPressed = false;

                Debug.Log($"[VRMP] PhysicalButton '{name}' pressed by {_pressingHand} (unlatching)");
                _onPressed?.Invoke();
                Pressed?.Invoke(_pressingHand);
                _onReleased?.Invoke();
                return;
            }

            if (!_isPressed)
            {
                if (!touching || d01 < _actuationPoint) return;
                if (_respectInputGate && InputGate.Blocked) return;

                _isPressed = true;
                _pressingHand = hand;

                Debug.Log($"[VRMP] PhysicalButton '{name}' pressed by {hand}");
                Haptics(hand);
                _onPressed?.Invoke();
                Pressed?.Invoke(hand);

                // Latch on a full press, unless a listener already decided during the event.
                if (_selfToggle && !_latched)
                {
                    _latched = true;
                    _unlatchArmed = false;   // the pressing finger is still on the cap
                }
            }
            else if (d01 <= _releasePoint)
            {
                _isPressed = false;
                _onReleased?.Invoke();
            }
        }

        private void ApplyTint(bool touching)
        {
            if (_capRenderer == null || _mpb == null || !_hasRestColor) return;

            // Disabled outranks everything — including latched. A gated button showing its
            // ON colour would invite a press that cannot happen, which reads as the button
            // being broken rather than unavailable.
            //
            // Latched then outranks hover: a latched button must read as ON even while a
            // finger rests on it, otherwise "is the magnet on?" becomes unanswerable at a
            // glance exactly when the player is reaching for it.
            Color c = !_interactable          ? _disabledColor
                    : _latched || _isPressed  ? _pressedColor
                    : touching                ? _hoverColor
                    : _restColor;

            _capRenderer.GetPropertyBlock(_mpb);
            _mpb.SetColor(BaseColorId, c);
            _capRenderer.SetPropertyBlock(_mpb);
        }

        private void Haptics(HandSide hand) =>
            HandHaptics.Play(hand, _hapticAmplitude, _hapticDuration);

        private void OnValidate()
        {
            if (_travel < 0.001f) _travel = 0.001f;
            if (_releasePoint >= _actuationPoint)
                _releasePoint = Mathf.Max(0f, _actuationPoint - 0.2f);

            // A latch shallower than actuation would hold the cap at a depth that reads as
            // "not pressed" — the button would look released while claiming to be latched.
            if (_latchDepth < _actuationPoint)
                _latchDepth = _actuationPoint;

            // Silent here: OnValidate runs on every inspector keystroke, and warning on
            // each one would bury the log while someone is simply typing a number.
            if (_travel > 0f && _minTravelBelowLatch > 0f)
            {
                float maxDepth = Mathf.Max(0.1f, 1f - (_minTravelBelowLatch / _travel));
                if (_latchDepth > maxDepth) _latchDepth = maxDepth;
            }
        }

        // Draws the pressable face and the cap's travel, so the button can be aimed in the
        // Scene view without entering Play Mode.
        private void OnDrawGizmosSelected()
        {
            Gizmos.matrix = transform.localToWorldMatrix;

            Gizmos.color = new Color(0.25f, 0.65f, 1f, 0.8f);
            Gizmos.DrawWireCube(Vector3.zero, new Vector3(_faceHalfSize.x * 2f,
                                                          _faceHalfSize.y * 2f, 0.001f));

            Vector3 axis = _pressAxis.normalized;
            Gizmos.color = new Color(1f, 0.85f, 0.15f, 0.9f);
            Gizmos.DrawLine(Vector3.zero, axis * _travel);
            Gizmos.DrawWireCube(axis * _travel * _actuationPoint,
                                new Vector3(_faceHalfSize.x * 2f, _faceHalfSize.y * 2f, 0.001f));
        }
    }
}
