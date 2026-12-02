// OpeningKind.cs
// What kind of hole is being cut. The only behavioural difference today is that a
// DOOR has its bottom edge welded to the foot of the wall (see OpeningRect.Normalize),
// but the kind is stored per-opening so frames and future logic can branch on it.

namespace VRMP.Build.Openings
{
    public enum OpeningKind
    {
        Window = 0,
        Door = 1,
    }
}
