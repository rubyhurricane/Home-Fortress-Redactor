// WorldPivot.cs
// Marks the scene's world pivot and registers it in GameContext so any system that
// spawns placed objects can parent them under it — then they move/rotate together
// with the room in RoomPositioning mode.
//
// Put this on the "- World Pivot -" object.

using UnityEngine;
using VRMP.Core;

namespace VRMP.Build
{
    public class WorldPivot : MonoBehaviour
    {
        private void OnEnable()  => GameContext.Register(this);
        private void OnDisable() => GameContext.Unregister(this);

        /// <summary>The pivot transform, or null if none is registered.</summary>
        public static Transform Root
        {
            get
            {
                var wp = GameContext.Get<WorldPivot>();
                return wp != null ? wp.transform : null;
            }
        }

        /// <summary>Instantiate a prefab already parented under the world pivot.</summary>
        public static GameObject Spawn(GameObject prefab, Vector3 pos, Quaternion rot)
            => Object.Instantiate(prefab, pos, rot, Root);

        /// <summary>Parent an existing object under the world pivot (keeps world pose).</summary>
        public static void Parent(GameObject go)
        {
            var root = Root;
            if (root != null && go != null) go.transform.SetParent(root, true);
        }
    }
}
