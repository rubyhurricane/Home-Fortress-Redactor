// NavigationStatusView.cs
// Writes what the navigation system is doing into a TMP_Text in the panel. Optional: the
// mode works without it, and the same numbers go to the log.
//
// IT EXISTS BECAUSE THE LOG IS NOT READABLE IN A HEADSET, and the previous iteration
// proved how expensive that is — "генерується…" was the only feedback, which is the one
// thing the player could already see, and three device builds were spent guessing which
// stage had failed. Every number here earns its place by distinguishing two failures that
// otherwise look identical.

using TMPro;
using UnityEngine;
using VRMP.Core;

namespace VRMP.Navigation
{
    public class NavigationStatusView : MonoBehaviour
    {
        [SerializeField] private TMP_Text _text;

        [Tooltip("Hide the label entirely when not in navigation mode.")]
        [SerializeField] private bool _hideOutsideMode = true;

        private string _last;

        private void Reset() => _text = GetComponent<TMP_Text>();

        private void Update()
        {
            if (_text == null) return;

            var system = GameContext.Get<NavigationSystem>();
            var ctrl = GameContext.Get<NavigationController>();

            if (system == null)
            {
                Write("Навігація: система не знайдена");
                return;
            }

            if (_hideOutsideMode && ctrl != null && !ctrl.ModeActive)
            {
                if (_text.enabled) _text.enabled = false;
                return;
            }

            if (!_text.enabled) _text.enabled = true;

            // The support check runs on every entry and covers both grids, so it takes the
            // line whichever layer is shown — otherwise red points would appear and vanish
            // with no word on why.
            if (ctrl != null && ctrl.SupportCheck.IsBusy)
            {
                Write(ComposeSupportCheck(ctrl.SupportCheck));
                return;
            }

            var air = GameContext.Get<AirNavigationSystem>();
            Write(ctrl != null && ctrl.CurrentLayer == NavLayer.Air && air != null
                ? ComposeAir(air, ctrl)
                : Compose(system, ctrl));
        }

        private static string ComposeSupportCheck(NavSupportValidator check)
        {
            if (check.State == NavSupportValidator.Phase.Scanning)
            {
                int tick = Mathf.Abs((int)(Time.unscaledTime * 3f)) % 4;
                string spin = tick == 0 ? "|" : tick == 1 ? "/" : tick == 2 ? "—" : "\\";

                return $"Перевірка опори {spin}\n" +
                       $"{check.Checked:N0} / {check.Total:N0} точок, " +
                       $"без опори: {check.DoomedCount:N0}";
            }

            return $"Прибираю {check.DoomedCount:N0} точок без опори\n" +
                   "об'єкт під ними було видалено";
        }

        /// <summary>The same three states as Compose, for the flying grid.</summary>
        private static string ComposeAir(AirNavigationSystem air, NavigationController ctrl)
        {
            var grid = air.Grid;

            if (air.IsFilling)
            {
                int tick = Mathf.Abs((int)(Time.unscaledTime * 3f)) % 4;
                string spin = tick == 0 ? "|" : tick == 1 ? "/" : tick == 2 ? "—" : "\\";

                return $"ПОВІТРЯ {spin} заповнення\n" +
                       $"{air.QueriesCast:N0} запитів, {grid.Count:N0} стовпчиків\n" +
                       $"{air.FillSeconds:F0} с — кнопка скасовує";
            }

            if (grid.Count == 0)
                return "ПОВІТРЯ: сітка порожня\nнатисніть «запекти» або малюйте пензликом";

            var line = $"ПОВІТРЯ: {grid.Count:N0} стовпчиків, крок {grid.CellSize:F2} м, " +
                       $"моб {air.AgentSize:F2} м";

            line += ctrl.CurrentTool == NavTool.PaintDifficult
                ? "\nпензлик: важкопрохідна"
                : "\nпензлик: звичайна";
            line += $", радіус {ctrl.BrushRadius:F2} м";

            if (air.LastFillQueries > 0)
                line += $"\nостаннє заповнення: {air.LastFillQueries:N0} запитів " +
                        $"за {air.LastFillSeconds:F1} с";

            return line;
        }

        /// <summary>
        /// Build the line.
        ///
        /// Composed EVERY frame rather than on change: the fill carries a live ray counter
        /// and a spinner, and the gate that used to suppress identical rewrites would
        /// freeze exactly the thing that proves the app is alive. The string is short and
        /// this runs once per frame — it is not the allocation worth optimising.
        /// </summary>
        private static string Compose(NavigationSystem system, NavigationController ctrl)
        {
            var grid = system.Grid;

            // Working: the fill is the long operation and the only one with progress.
            if (system.IsFilling)
            {
                // Four frames at ~3 Hz, driven by time rather than frame count so it turns
                // at the same rate whatever the headset is managing.
                int tick = Mathf.Abs((int)(Time.unscaledTime * 3f)) % 4;
                string spin = tick == 0 ? "|" : tick == 1 ? "/" : tick == 2 ? "—" : "\\";

                return $"Навігація {spin} заповнення\n" +
                       $"{system.RaysCast:N0} променів, {grid.Count:N0} точок\n" +
                       $"{system.FillSeconds:F0} с — кнопка скасовує";
            }

            if (grid.Count == 0)
                return "Навігація: сітка порожня\nнатисніть «запекти» або малюйте пензликом";

            // Idle with data: what is there, and what the brush would write.
            var line = $"ЗЕМЛЯ: {grid.Count:N0} точок, крок {grid.CellSize:F2} м";

            if (ctrl != null)
            {
                line += ctrl.CurrentTool == NavTool.PaintDifficult
                    ? "\nпензлик: важкопрохідна"
                    : "\nпензлик: звичайна";

                line += $", радіус {ctrl.BrushRadius:F2} м";
            }

            if (system.LastFillRays > 0)
                line += $"\nостаннє заповнення: {system.LastFillRays:N0} променів " +
                        $"за {system.LastFillSeconds:F1} с";

            return line;
        }

        private void Write(string s)
        {
            if (_last == s) return;

            _last = s;
            _text.text = s;
        }
    }
}
