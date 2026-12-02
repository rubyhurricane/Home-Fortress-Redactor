// CeilingAnchor.cs
// One vertex of a ceiling, and what it is attached to.
//
// A ceiling is not an independent surface that happens to sit at wall height — it HANGS
// FROM THE WALLS. So a vertex does not store a position; it stores which wall top point
// it belongs to, and resolves that to a world position every time it is asked. Move,
// rotate, stretch or raise the wall and the ceiling follows, with nothing subscribing to
// anything.
//
// WHY A UID AND NOT A WallTag REFERENCE
// The same reason WallJointRegistry keys joints by id: RoomSaveManager.Load destroys
// every block and instantiates fresh ones, so a reference saved to disk is meaningless by
// definition. WallDataTag.WallUid already survives that round trip and is already the
// wall's identity to the joint system, so a ceiling vertex and a joint name walls the
// same way.
//
// THE OFFSET IS THE PLAYER'S EDIT, kept separate from the wall's contribution rather than
// baked into a position. That separation is the whole feature: the anchor supplies "where
// this wall's top is now" and the offset supplies "and the player pulled it 40 cm higher",
// so a wall that later changes height moves the vertex WITHOUT discarding the slope the
// player built.
//
// AN ORPHANED VERTEX HOLDS STILL. When the wall is gone (deleted, or not yet spawned
// mid-load) TryResolve reports failure but hands back the last known position, and the
// surface keeps using it. Collapsing an orphan to the origin would fold the whole ceiling
// into a spike the moment one wall was deleted — the deletion should cost you that
// corner's tracking, not the room's roof.

using System;
using UnityEngine;
using VRMP.Build.Parallelepiped;

namespace VRMP.Ceiling
{
    [Serializable]
    public struct CeilingAnchor
    {
        [Tooltip("WallDataTag.WallUid of the wall this vertex hangs from. 0 = unbound.")]
        public int wallUid;

        [Tooltip("Which top point of that wall: 0 = above EndA (-Z), 1 = above EndB (+Z).")]
        public int corner;

        [Tooltip("The player's own edit, added on top of the wall's point. v1 moves Y only.")]
        public Vector3 offset;

        [Tooltip("Last resolved world position. The fallback when the wall is missing, and " +
                 "the whole position of an unbound vertex.")]
        public Vector3 lastWorld;

        public CeilingAnchor(int wallUid, int corner, Vector3 lastWorld)
        {
            this.wallUid = wallUid;
            this.corner = corner;
            this.offset = Vector3.zero;
            this.lastWorld = lastWorld;
        }

        /// <summary>Is this vertex still following a wall?</summary>
        public bool IsBound => wallUid != 0;

        /// <summary>
        /// Where this vertex is now.
        ///
        /// Returns false when the binding could not be honoured — the wall is deleted,
        /// deactivated, or has not spawned yet. <paramref name="world"/> is still filled,
        /// with the last position that WAS resolved, so a caller that ignores the bool
        /// gets a stable ceiling rather than a collapsed one.
        /// </summary>
        public bool TryResolve(out Vector3 world)
        {
            if (wallUid != 0)
            {
                var wall = FindWall(wallUid);
                if (wall != null && WallTopPoints.IsValidCorner(corner))
                {
                    world = WallTopPoints.TopWorld(wall, corner) + offset;
                    return true;
                }
            }

            // Unbound, or bound to a wall that is not here. Hold position.
            world = lastWorld + (wallUid != 0 ? Vector3.zero : offset);
            return wallUid == 0;   // an unbound vertex is not "failing", it just is where it is
        }

        /// <summary>
        /// The wall with this uid, or null.
        ///
        /// Walks WallTag.All — the registry walls enrol themselves in — rather than
        /// FindObjectsOfType, which is far too slow to run per vertex per frame. The list
        /// is a room's worth of walls (tens, not thousands) and a ceiling has a handful of
        /// vertices, so a linear scan is cheaper than the dictionary it would take to
        /// avoid it, and it cannot go stale.
        ///
        /// A DEACTIVATED WALL IS CORRECTLY NOT FOUND: WallTag.OnDisable removes it from
        /// the registry, and DeleteBlockCommand deletes by deactivating. So deleting a
        /// wall orphans its ceiling vertices, and undoing that re-enrols the wall and the
        /// vertices pick it up again on the next frame — with no bookkeeping either side.
        /// </summary>
        public static WallTag FindWall(int uid)
        {
            if (uid == 0) return null;

            var all = WallTag.All;
            for (int i = 0; i < all.Count; i++)
            {
                var w = all[i];
                if (w == null) continue;

                var data = w.GetComponent<WallDataTag>();
                if (data != null && data.WallUid == uid) return w;
            }
            return null;
        }

        /// <summary>
        /// The uid to bind a ceiling vertex to this wall, assigning one if the wall has
        /// never needed an identity before.
        ///
        /// WallBuilder only hands out a uid when a wall joins a chain, so a lone wall the
        /// player put down by itself carries uid 0 — and binding to 0 would mean binding
        /// to nothing. Ceiling vertices are a second reason a wall needs identity, so this
        /// mints one, through the same counter the joint system uses (which
        /// WallJointRegistry.ReserveIds keeps ahead of everything a save restores).
        /// </summary>
        public static int EnsureUid(WallTag wall)
        {
            if (wall == null) return 0;

            var data = WallDataTag.Ensure(wall.gameObject);
            if (data.WallUid == 0) data.WallUid = WallJointRegistry.NewWallUid();
            return data.WallUid;
        }
    }
}
