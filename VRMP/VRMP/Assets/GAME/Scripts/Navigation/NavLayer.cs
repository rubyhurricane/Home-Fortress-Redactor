// NavLayer.cs
// Which grid navigation mode is editing: the ground one walkers use, or the flying one.
// Serialized as an int into button prefabs, so APPEND ONLY.

namespace VRMP.Navigation
{
    public enum NavLayer
    {
        Ground = 0,
        Air = 1,
    }
}
