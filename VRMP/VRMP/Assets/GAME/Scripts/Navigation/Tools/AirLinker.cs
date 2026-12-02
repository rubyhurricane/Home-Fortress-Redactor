// AirLinker.cs
// Probes and writes the links from one air node to the gaps beside it.
//
// Lifted out of AirBrushTool so the support check (NavSupportValidator) can re-link a node
// it re-seats onto a moved surface with EXACTLY the rule the brush uses. Two copies of the
// probe would be two chances for the brush and the check to disagree about what a flyer
// can pass through.
//
// ⚠ THE CALLER OWNS THE UNDO RECORD. Writing a link changes BOTH ends, so before any link is
// set, beforeChange is called for the node and for its neighbour — the caller snapshots
// them there (the brush into its stroke, the check into its commit). Skipping it would
// leave Undo restoring the node but not the neighbour's half of the link.

using UnityEngine;

namespace VRMP.Navigation
{
    internal static class AirLinker
    {
        /// <summary>
        /// Link <paramref name="slot"/> to every overlapping gap next door that probes clear.
        /// Returns how many links were written.
        /// </summary>
        /// <param name="onlyMissing">Probe only the directions that have no link yet.</param>
        /// <param name="beforeChange">Called for each node whose links are about to change,
        /// before the change. May be null when nothing needs recording.</param>
        public static int ProbeLinks(AirGrid grid, in AirSampler.Settings settings, int slot,
                                     bool onlyMissing, System.Action<AirGrid, NavCell> beforeChange)
        {
            var c = grid.GetCell(slot);
            float floor = grid.GetFloor(slot), ceil = grid.GetCeil(slot);
            float ax = (c.X + 0.5f) * grid.CellSize, az = (c.Z + 0.5f) * grid.CellSize;
            int written = 0;

            for (int d = 0; d < 4; d++)
            {
                if (onlyMissing && grid.HasLink(slot, d)) continue;

                int nx = c.X + AirGrid.DirX[d], nz = c.Z + AirGrid.DirZ[d];

                // EVERY overlapping gap next door that probes clear gets a link — under a
                // bridge and over it, the room under a roof and the air above it. A node
                // holds as many links a side as it has ways through (see AirGrid's Links).
                for (int s = grid.ColumnHead(nx, nz); s >= 0; s = grid.NextInColumn(s))
                {
                    float nf = grid.GetFloor(s), nc = grid.GetCeil(s);
                    if (Mathf.Min(ceil, nc) - Mathf.Max(floor, nf) < settings.AgentSize) continue;
                    if (grid.HasLinkTo(slot, d, s)) continue;

                    if (!AirSampler.ProbeLink(ax, az, AirGrid.DirX[d], AirGrid.DirZ[d],
                                              floor, ceil, nf, nc, settings, out float lo, out float hi))
                    {
                        AirNavDiagnostics.ReportBlocked(new Vector3(ax, floor, az), AirSampler.LastBlocker);
                        continue;
                    }

                    // Both ends change, so both belong in the undo record.
                    beforeChange?.Invoke(grid, c);
                    beforeChange?.Invoke(grid, grid.GetCell(s));
                    if (grid.SetLink(slot, d, lo, hi)) written++;
                }
            }

            return written;
        }
    }
}
