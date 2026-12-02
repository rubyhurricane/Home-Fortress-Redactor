// ISelectedState.cs
// A button that knows whether what it chooses is the current choice — the active mode,
// the brush in use, the block being built, the sub-menu on show. SelectedOutline reads
// it and draws the orange frame round the button.
//
// The question lives on the button scripts because each already knows exactly what it
// selects (_tool, _block, the mode it toggles). A central table mapping buttons to state
// would have to repeat all of that, and would drift the first time a button changed.

namespace VRMP.Core
{
    public interface ISelectedState
    {
        /// <summary>True while what this button selects is the current choice.</summary>
        bool IsSelected { get; }
    }
}
