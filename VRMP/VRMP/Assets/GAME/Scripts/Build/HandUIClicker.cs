// HandUIClicker.cs
// Clicks World-Space UI with a hand ray, independent of the XRI UI stack and
// without needing an Event Camera on the canvas.
//
// Each frame it shoots a ray from the hand and tests every interactable UI
// Selectable (Button etc.): it projects the ray onto the element's plane and
// checks if the hit lies inside the RectTransform. On hit it drives pointer
// enter/exit (hover) and, on trigger, the element's pointer-click (Button.onClick).
//
// Put one per hand. Hand pose comes from XRRigReference; trigger from a
// ControllerInputListener (auto-found by hand).

using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using VRMP.Net;
using VRMP.DebugTools;

namespace VRMP.Build
{
    public class HandUIClicker : MonoBehaviour
    {
        [SerializeField] private HandSide _hand = HandSide.Right;
        [SerializeField] private ControllerInputListener _listener;
        [SerializeField] private float _triggerThreshold = 0.5f;
        [SerializeField] private float _maxDistance = 20f;

        private Transform _handTransform;
        private GameObject _hovered;
        private bool _triggerWasPressed;

        private void Update()
        {
            ResolveRefs();
            if (_handTransform == null || EventSystem.current == null) return;

            GameObject target = RaycastUI(out float targetDist);

            UpdateHover(target);

            // Tell the rest of the game this hand is busy with the menu, so its world ray
            // stands down and the trigger doesn't also build through the panel.
            // Reported for any UI graphic under the ray, not just the clickable target:
            // the gap between two buttons is still panel, and building through it is the
            // same bug as building through the button.
            //
            // The point goes along so the visible ray ends on the panel. The nearer of the
            // two hits: a button sits on its panel, and a background graphic can be the
            // nearer surface where panels overlap.
            bool overGraphic = RaycastBlockingGraphic(out float graphicDist);
            if (target != null || overGraphic)
            {
                float dist = Mathf.Min(target != null ? targetDist : float.MaxValue,
                                       overGraphic ? graphicDist : float.MaxValue);
                HandUI.ReportOverUI(_hand,
                    _handTransform.position + _handTransform.forward * dist);
            }

            bool pressed = _listener != null && _listener.Trigger >= _triggerThreshold;
            if (pressed && !_triggerWasPressed)
            {
                if (target != null) Click(target);
                else if (RaycastDisabledUI(out Vector3 at))
                    VRMP.Build.Fx.ActionSfx.Invalid(at);   // a gated button: say "no"
            }
            _triggerWasPressed = pressed;
        }

        // A visible but non-interactable Selectable under the ray (ToolModeButtonGate turns
        // buttons off this way). Only asked on a press that found nothing clickable, so the
        // "refused" sound marks a button the player can see but cannot use right now.
        private bool RaycastDisabledUI(out Vector3 point)
        {
            var ray = new Ray(_handTransform.position, _handTransform.forward);
            point = default;
            float bestDist = float.MaxValue;

            foreach (var sel in FindObjectsByType<Selectable>(FindObjectsSortMode.None))
            {
                if (sel.interactable || !sel.gameObject.activeInHierarchy) continue;

                var g = sel.targetGraphic;
                if (g == null || g.canvas == null || g.canvas.renderMode != RenderMode.WorldSpace ||
                    !DrawsSomething(g, g.canvas))
                    continue;

                var rt = sel.transform as RectTransform;
                if (rt == null) continue;

                // Same negative-distance rule as RaycastUI.
                var plane = new Plane(-rt.forward, rt.position);
                if (!plane.Raycast(ray, out float enter) || enter < 0f ||
                    enter > _maxDistance || enter >= bestDist)
                    continue;

                Vector3 p = ray.GetPoint(enter);
                if (rt.rect.Contains((Vector2)rt.InverseTransformPoint(p)))
                {
                    bestDist = enter;
                    point = p;
                }
            }
            return bestDist < float.MaxValue;
        }

        // Find the UI object the hand ray points at, across all World-Space canvases.
        private GameObject RaycastUI(out float distance)
        {
            var ray = new Ray(_handTransform.position, _handTransform.forward);
            GameObject best = null;
            float bestDist = float.MaxValue;

            // Test every interactable UI Selectable (Button etc.) on World-Space canvases.
            // We project the ray onto the element's plane and check if the hit point is
            // inside its RectTransform — no Event Camera needed.
            foreach (var sel in FindObjectsByType<Selectable>(FindObjectsSortMode.None))
            {
                if (!sel.interactable || !sel.gameObject.activeInHierarchy) continue;

                var rt = sel.transform as RectTransform;
                if (rt == null) continue;

                // Plane of this UI element (its forward is the canvas normal).
                var plane = new Plane(-rt.forward, rt.position);
                // ⚠ enter < 0 MEANS THE PANEL IS BEHIND THE HAND.
                //
                // Plane.Raycast returns true for a plane the ray is travelling AWAY from,
                // handing back a negative distance. Testing only the upper bound accepted
                // those, so a panel behind the hand counted as pointed-at: the hand menu
                // rides on the other hand, and reaching down to paint regularly puts it
                // behind the painting hand. That muted the world ray — and the brush ring
                // with it — for a panel the player was not pointing at at all.
                if (!plane.Raycast(ray, out float enter) || enter < 0f ||
                    enter > _maxDistance || enter >= bestDist)
                    continue;

                Vector3 worldPoint = ray.GetPoint(enter);

                // Is the hit point inside this rect? Convert to the rect's local space.
                Vector2 local = rt.InverseTransformPoint(worldPoint);
                if (rt.rect.Contains(local))
                {
                    bestDist = enter;
                    best = sel.gameObject;
                }
            }
            distance = bestDist;
            return best;
        }

        // Does the ray land on ANY raycast-target graphic (panel background, icon,
        // label) on a World-Space canvas? Used only to mute the world ray — a hit here
        // is not clickable, it just means the menu is in the way.
        // Keeps scanning after the first hit, for the nearest distance: the visible ray
        // ends there.
        private bool RaycastBlockingGraphic(out float distance)
        {
            var ray = new Ray(_handTransform.position, _handTransform.forward);
            distance = float.MaxValue;

            foreach (var g in FindObjectsByType<Graphic>(FindObjectsSortMode.None))
            {
                if (!g.raycastTarget || !g.gameObject.activeInHierarchy) continue;

                var canvas = g.canvas;
                if (canvas == null || canvas.renderMode != RenderMode.WorldSpace) continue;

                // ⚠ WHAT THE PLAYER CANNOT SEE MUST NOT MUTE THE RAY.
                //
                // This test mutes the world ray, and with it the floor and navigation
                // brush rings. A graphic that draws nothing — near-zero alpha (the
                // hint panel's joystickArey sits at 0.02), a culled renderer, a hidden
                // canvas or CanvasGroup, an empty label whose rect is far larger than
                // any text — made the ring vanish over empty air, with no visible
                // reason the player could find. Clickable buttons are unaffected:
                // RaycastUI finds those on its own.
                if (!DrawsSomething(g, canvas)) continue;

                var rt = g.transform as RectTransform;
                if (rt == null) continue;

                // Same negative-distance rule as RaycastUI above: a graphic behind the
                // hand is not in the way. This method is the one that mutes the world ray,
                // so a false positive here is exactly the disappearing-ring bug.
                var plane = new Plane(-rt.forward, rt.position);
                if (!plane.Raycast(ray, out float enter) || enter < 0f ||
                    enter > _maxDistance || enter >= distance)
                    continue;

                Vector2 local = rt.InverseTransformPoint(ray.GetPoint(enter));
                if (rt.rect.Contains(local))
                    distance = enter;
            }
            return distance < float.MaxValue;
        }

        /// <summary>
        /// True when the graphic actually puts pixels on screen. See the warning in
        /// RaycastBlockingGraphic for why invisible graphics must not mute the ray.
        /// </summary>
        private static bool DrawsSomething(Graphic g, Canvas canvas)
        {
            if (!g.enabled || !canvas.isActiveAndEnabled) return false;

            var cr = g.canvasRenderer;
            if (cr == null || cr.cull) return false;

            // Inherited alpha folds in every CanvasGroup above the graphic.
            if (g.color.a * cr.GetInheritedAlpha() < MinVisibleAlpha) return false;

            if (g is TMPro.TMP_Text text && string.IsNullOrWhiteSpace(text.text)) return false;

            return true;
        }

        private const float MinVisibleAlpha = 0.05f;

        private void UpdateHover(GameObject target)
        {
            if (_hovered == target) return;

            if (_hovered != null)
                ExecuteEvents.Execute(_hovered, NewPointer(), ExecuteEvents.pointerExitHandler);

            _hovered = target;

            if (_hovered != null)
                ExecuteEvents.Execute(_hovered, NewPointer(), ExecuteEvents.pointerEnterHandler);
        }

        private void Click(GameObject target)
        {
            Debug.Log($"[VRMP] HandUIClicker click -> {target.name}");
            var data = NewPointer();
            ExecuteEvents.Execute(target, data, ExecuteEvents.pointerDownHandler);
            ExecuteEvents.Execute(target, data, ExecuteEvents.pointerUpHandler);
            ExecuteEvents.Execute(target, data, ExecuteEvents.pointerClickHandler);
        }

        private PointerEventData NewPointer() => new(EventSystem.current);

        private IEnumerable<Canvas> FindWorldCanvases()
        {
            foreach (var c in FindObjectsByType<Canvas>(FindObjectsSortMode.None))
                if (c.renderMode == RenderMode.WorldSpace && c.isActiveAndEnabled)
                    yield return c;
        }

        private void ResolveRefs()
        {
            if (_handTransform == null && XRRigReference.Instance != null)
                _handTransform = _hand == HandSide.Left
                    ? XRRigReference.Instance.LeftHand
                    : XRRigReference.Instance.RightHand;

            if (_listener == null)
                _listener = ControllerInputListener.For(_hand);
        }
    }
}
