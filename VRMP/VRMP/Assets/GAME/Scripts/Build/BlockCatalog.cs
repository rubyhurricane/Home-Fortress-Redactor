// BlockCatalog.cs
// A list of all buildable blocks. The build menu reads from this to show options.
// Create via Assets > Create > VRMP > Block Catalog.

using System.Collections.Generic;
using UnityEngine;

namespace VRMP.Build
{
    [CreateAssetMenu(menuName = "VRMP/Block Catalog", fileName = "BlockCatalog")]
    public class BlockCatalog : ScriptableObject
    {
        public List<BlockDefinition> Blocks = new();
    }
}
