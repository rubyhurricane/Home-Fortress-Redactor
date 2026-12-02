// PhysicalButtonSound.cs
// Clicks when a physical button lets go of its latch.
//
// WHY THE LATCH RELEASE AND NOT THE PRESS
// On a latching button the press event lands LATE: the state only flips once the finger
// lifts and the cap rises back past the latch depth. That timing is right for logic and
// wrong for sound — by then the snap the hand felt is already a moment in the past, and
// a click there reads as lag rather than as feedback.
//
// The latch coming free is the moment the player physically feels, so that is where the
// click goes. The button raises LatchReleased exactly then; see PhysicalButton.
//
// Engaging is the other way round: there the press and the catch happen together, so the
// press itself is the moment to click. Which of the two a press is gets decided by what
// came before it, never by reading IsLatched — the latch is set AFTER Pressed is raised
// (and a frame later still when an owner like PhysicalButtonToolLatch drives it), so at
// that instant the flag always reads false and would swallow every engage click.
//
// SETUP
// Drop this on the same object as a PhysicalButton and assign a clip. An AudioSource is
// added automatically and configured for 3D, because a button that clicks in both ears at
// equal volume does not sound like it is where you are reaching.

using UnityEngine;
using VRMP.DebugTools;

namespace VRMP.Build.Physical
{
    [RequireComponent(typeof(PhysicalButton))]
    [RequireComponent(typeof(AudioSource))]
    public class PhysicalButtonSound : MonoBehaviour
    {
        [Tooltip("Played when a press frees the latch. This is the click the hand feels.")]
        [SerializeField] private AudioClip _unlatchClip;

        [Tooltip("Optional, for the press that ENGAGES the latch. Leave empty to use the " +
                 "same clip for both, or assign a different one so switching on and off " +
                 "sound distinct.")]
        [SerializeField] private AudioClip _latchClip;

        [Range(0f, 1f)]
        [SerializeField] private float _volume = 1f;

        [Tooltip("Random pitch spread. A button clicked several times in a row with the " +
                 "exact same sample starts to read as a machine gun; a few percent of " +
                 "variation is enough to break that up.")]
        [Range(0f, 0.3f)]
        [SerializeField] private float _pitchJitter = 0.06f;

        private PhysicalButton _button;
        private AudioSource _source;

        // Whether the button was latched when a press arrived. The press event itself does
        // not say which direction the toggle went, and by the time it fires the latch has
        // already changed — so the direction is captured when the latch is freed.
        private bool _pendingUnlatch;

        private void Awake()
        {
            _button = GetComponent<PhysicalButton>();
            _source = GetComponent<AudioSource>();

            // A button is a small object in the room: it should sound like it is there.
            _source.playOnAwake = false;
            _source.spatialBlend = 1f;      // fully 3D
            _source.dopplerLevel = 0f;      // a click has no meaningful pitch shift
            _source.rolloffMode = AudioRolloffMode.Linear;
            _source.minDistance = 0.2f;
            _source.maxDistance = 6f;

            _button.LatchReleased += OnLatchReleased;
            _button.Pressed += OnPressed;
        }

        // Unsubscribe on destroy: PhysicalButton holds these delegates, and a button
        // destroyed with its panel would otherwise keep a dead component reachable.
        private void OnDestroy()
        {
            if (_button == null) return;
            _button.LatchReleased -= OnLatchReleased;
            _button.Pressed -= OnPressed;
        }

        private void OnLatchReleased(HandSide hand)
        {
            // The catch has just let go — the moment the hand feels. Click now, and
            // remember that the press which follows is the "off" half of the toggle so it
            // does not click a second time.
            _pendingUnlatch = true;
            Play(_unlatchClip);
        }

        private void OnPressed(HandSide hand)
        {
            if (_pendingUnlatch)
            {
                // Already clicked when the latch came free; this is the same gesture
                // landing, not a new one.
                _pendingUnlatch = false;
                return;
            }

            // Everything else is a press that engages — the press and the catch happen
            // together, so the press IS the moment to click.
            //
            // Deliberately NOT checking IsLatched here. The button raises Pressed BEFORE
            // it sets the latch, and an owner like PhysicalButtonToolLatch sets it a whole
            // frame later still — so at this instant IsLatched is always false and the
            // check silently swallowed every engage click. Which presses are "engaging" is
            // decided by elimination instead: an un-latch already returned above, so
            // whatever reaches here engages.
            Play(_latchClip != null ? _latchClip : _unlatchClip);
        }

        private void Play(AudioClip clip)
        {
            if (clip == null || _source == null) return;

            _source.pitch = 1f + Random.Range(-_pitchJitter, _pitchJitter);

            // PlayOneShot rather than Play: presses can overlap (two hands, or a fast
            // double tap), and Play would cut the previous click off mid-sample.
            _source.PlayOneShot(clip, _volume);
        }
    }
}
