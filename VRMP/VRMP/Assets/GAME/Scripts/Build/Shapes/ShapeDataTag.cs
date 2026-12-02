// ShapeDataTag.cs
// The save tag for shaped blocks (tables): carries the shape parameter — leg diameter or
// leg inset, in metres — through RoomData's generic key/value parameters.
//
// One PlacedBlockTag per object (see PlacedBlockTag's header), so this REPLACES the
// prefab's plain tag rather than sitting beside it — the WallDataTag pattern.
//
// The value itself lives on ShapeMesh, which owns the geometry; this tag only moves it
// in and out of the save. That keeps a single source of truth: nothing has to remember
// to update the tag when the mesh changes.

using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using VRMP.Build.Save;

namespace VRMP.Build.Shapes
{
    public class ShapeDataTag : PlacedBlockTag
    {
        public const string KeyShapeParam = "shapeParam";

        public override void CollectParameters(List<BlockParam> into)
        {
            // Group membership lives on the base — skipping it would ungroup on save.
            base.CollectParameters(into);

            var sm = GetComponent<ShapeMesh>();
            if (sm != null && sm.Param > 0f)
                into.Add(new BlockParam
                {
                    key = KeyShapeParam,
                    value = sm.Param.ToString("R", CultureInfo.InvariantCulture),
                });
        }

        public override void ApplyParameters(List<BlockParam> from)
        {
            if (from == null) return;
            base.ApplyParameters(from);

            var sm = GetComponent<ShapeMesh>();
            if (sm == null) return;

            for (int i = 0; i < from.Count; i++)
            {
                if (from[i].key != KeyShapeParam) continue;
                if (float.TryParse(from[i].value, NumberStyles.Float,
                                   CultureInfo.InvariantCulture, out float v))
                    sm.SetParam(v);
            }
        }

        /// <summary>
        /// Swap the plain prefab tag for this one, carrying every base field across.
        /// Returns the tag to use — the old one's Destroy is deferred to end of frame.
        /// </summary>
        public static ShapeDataTag Ensure(GameObject go)
        {
            var existing = go.GetComponent<ShapeDataTag>();
            if (existing != null) return existing;

            string id = "";
            int groupId = 0, groupOrder = 0;

            var plain = go.GetComponent<PlacedBlockTag>();
            if (plain != null)
            {
                id = plain.BlockId;
                groupId = plain.GroupId;
                groupOrder = plain.GroupOrder;
                Destroy(plain);
            }

            var tag = go.AddComponent<ShapeDataTag>();
            tag.BlockId = id;
            tag.GroupId = groupId;
            tag.GroupOrder = groupOrder;
            return tag;
        }
    }
}
