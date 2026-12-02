// OpeningCatalog.cs
// All available openings. Mirrors BlockCatalog, and additionally resolves an
// OpeningRect's stored DefId back to its definition when a room is loaded — that is how
// a saved hole finds its frame prefab again.
// Create via Assets > Create > VRMP > Opening Catalog.

using System.Collections.Generic;
using UnityEngine;

namespace VRMP.Build.Openings
{
    [CreateAssetMenu(menuName = "VRMP/Opening Catalog", fileName = "OpeningCatalog")]
    public class OpeningCatalog : ScriptableObject
    {
        public List<OpeningDefinition> Openings = new();

        private Dictionary<string, OpeningDefinition> _byId;

        /// <summary>Find a definition by its stable Id, or null.</summary>
        public OpeningDefinition Find(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;

            if (_byId == null)
            {
                _byId = new Dictionary<string, OpeningDefinition>();
                foreach (var def in Openings)
                    if (def != null && !string.IsNullOrEmpty(def.Id))
                        _byId[def.Id] = def;
            }

            return _byId.TryGetValue(id, out var found) ? found : null;
        }

        // Editing the list in the inspector while playing would otherwise keep serving a
        // stale lookup.
        private void OnValidate() => _byId = null;
    }
}
