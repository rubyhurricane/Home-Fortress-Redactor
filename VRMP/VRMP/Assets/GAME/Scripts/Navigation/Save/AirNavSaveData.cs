// AirNavSaveData.cs
// The flying grid in the room file. One base64 blob plus the volume it was filled in —
// the volume's top is "the sky", and a brush stroke after loading has to agree with it.

using System;

namespace VRMP.Navigation.Save
{
    [Serializable]
    public class AirNavSaveData
    {
        public string grid;
        public float volumeTop;
        public float volumeBottom;

        /// <summary>Frame of grid and volume — see NavSaveData.space.</summary>
        public int space;
    }
}
