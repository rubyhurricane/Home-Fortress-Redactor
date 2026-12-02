// WallDataTag.cs
// The ONE save-tag a wall carries. It holds every piece of per-wall data that has to
// survive save/load and undo:
//   - the openings cut into it (was WallOpeningsTag);
//   - its identity and joint membership (walls joined end-to-end).
//
// Why one tag and not one per feature: a GameObject can only usefully carry a single
// PlacedBlockTag — RoomSaveManager finds blocks with GetComponent<PlacedBlockTag>() and
// each tag owns the BlockId. A wall with both openings and joints would need two, and
// chaining subclasses (JointTag : OpeningsTag : PlacedBlockTag) grows a new link every
// time a wall gains a feature. New per-wall data belongs in here.
//
// Added lazily via Ensure(), replacing the plain PlacedBlockTag — the wall prefab is
// shared with every other block, so it must not carry this itself.

using System;
using System.Collections.Generic;
using UnityEngine;
using VRMP.Build.Openings;
using VRMP.Build.Save;

namespace VRMP.Build.Parallelepiped
{
    public class WallDataTag : PlacedBlockTag
    {
        // --- Joints ---------------------------------------------------------------------
        // Ends are identified the same way WallTag exposes them: 0 = EndA, 1 = EndB.
        // Zero means "unset" for both ids, matching OpeningRect.Uid's convention.

        [Tooltip("Stable identity of this wall. Assigned once; survives save/load so joints " +
                 "can refer to walls without object references.")]
        public int WallUid;

        [Tooltip("Joint id at EndA (0 = free).")]
        public int JointA;

        [Tooltip("Joint id at EndB (0 = free).")]
        public int JointB;

        // --- Storey -----------------------------------------------------------------------
        // The floor this wall stands on, remembered as an OBJECT. Without it a wall had to
        // guess its floor every frame (the highest one in reach), so a floor above it was
        // enough to make it jump up a storey. A reference, not an index: LevelIndex is
        // renumbered when a storey is added, and exists only in the save file.

        [NonSerialized] public VRMP.Floor.FloorLevel Floor;

        /// <summary>Does this wall have a live floor to stand on?</summary>
        public bool HasFloor => Floor != null && Floor.isActiveAndEnabled;

        /// <summary>
        /// Work the floor out from where the wall actually IS, once. For walls that were
        /// never told (rooms saved before this existed, walls spawned by other paths).
        /// Judged from the wall's own base, not from where a hand wants it: a wall being
        /// dragged upward must not adopt the storey above.
        /// </summary>
        public bool BindFloorFromGeometry()
        {
            if (HasFloor) return true;

            var wall = Wall;
            if (wall == null) return false;

            Vector3 centre = (wall.EndA + wall.EndB) * 0.5f;
            if (VRMP.Floor.FloorProbe.TryPick(centre, wall.BottomY + BindReach,
                                              out VRMP.Floor.FloorLevel level, out _))
            {
                Floor = level;
                return true;
            }
            return false;
        }

        // How far above its base a surface may be and still be the one this wall stands on:
        // the base follows the floor under the wall's centre, so over a slope the surface
        // is a little higher or lower than the base elsewhere.
        private const float BindReach = 0.5f;

        /// <summary>
        /// Are these two walls known to stand on DIFFERENT floors? Walls on different storeys
        /// never join, however well their ends line up in plan: one directly above the other
        /// is not its neighbour. Unknown counts as "not different" — a wall that was never
        /// told its floor falls back to the vertical-overlap test the callers already apply.
        /// </summary>
        public static bool OnDifferentFloors(WallTag a, WallTag b)
        {
            if (a == null || b == null) return false;
            var fa = FloorOf(a.gameObject);
            var fb = FloorOf(b.gameObject);
            return fa != null && fb != null && fa != fb;
        }

        /// <summary>The floor a placed object stands on, if it is a wall that knows it.</summary>
        public static VRMP.Floor.FloorLevel FloorOf(GameObject go)
        {
            var tag = go != null ? go.GetComponent<WallDataTag>() : null;
            return tag != null ? tag.Floor : null;
        }

        private WallTag _wallTag;

        /// <summary>The WallTag this data belongs to (endpoints, bounds).</summary>
        public WallTag Wall
        {
            get
            {
                if (_wallTag == null) _wallTag = GetComponent<WallTag>();
                return _wallTag;
            }
        }

        /// <summary>Joint id at the given end (0 = A, 1 = B), or 0 if free.</summary>
        public int JointFor(int end) => end == 0 ? JointA : JointB;

        public void SetJoint(int end, int jointId)
        {
            if (end == 0) JointA = jointId; else JointB = jointId;
        }

        /// <summary>Which of this wall's ends sits at the given joint, or -1.</summary>
        public int EndAtJoint(int jointId)
        {
            if (jointId == 0) return -1;
            if (JointA == jointId) return 0;
            if (JointB == jointId) return 1;
            return -1;
        }

        // Membership is suspended, not destroyed, while the wall is deactivated —
        // DeleteBlockCommand deactivates rather than destroys so undo can restore the wall
        // whole, and its joints have to come back with it. The registry maps id -> members
        // precisely so this can be a registry edit rather than a data edit.
        private void OnEnable()
        {
            if (JointA != 0) WallJointRegistry.AddMember(JointA, this);
            if (JointB != 0) WallJointRegistry.AddMember(JointB, this);
        }

        private void OnDisable()
        {
            if (JointA != 0) WallJointRegistry.RemoveMember(JointA, this);
            if (JointB != 0) WallJointRegistry.RemoveMember(JointB, this);
        }

        // --- Save / load ------------------------------------------------------------------

        // JsonUtility refuses to serialize a bare List<T>, but a List<T> inside a class is
        // fine — hence the wrapper. It is also why OpeningRect sticks to
        // float/int/string/bool fields.
        [Serializable]
        private class OpeningsPayload
        {
            public List<OpeningRect> items = new();
        }

        private const string KeyOpenings = "openings";
        private const string KeyWallUid  = "wallUid";
        private const string KeyJointA   = "jointA";
        private const string KeyJointB   = "jointB";
        private const string KeyStorey   = "storey";

        /// <summary>Do these saved parameters need a WallDataTag to be restored?</summary>
        public static bool NeedsTag(List<BlockParam> parameters)
        {
            if (parameters == null) return false;
            for (int i = 0; i < parameters.Count; i++)
            {
                string k = parameters[i].key;
                if (k == KeyOpenings || k == KeyWallUid || k == KeyJointA || k == KeyJointB ||
                    k == KeyStorey)
                    return true;
            }
            return false;
        }

        public override void CollectParameters(List<BlockParam> into)
        {
            // Group membership lives on the base class and this override would otherwise
            // shadow it entirely — a grouped wall would save with no group at all.
            base.CollectParameters(into);

            var wo = GetComponent<WallOpenings>();
            if (wo != null && wo.Openings.Count > 0)
            {
                var payload = new OpeningsPayload();
                payload.items.AddRange(wo.Openings);
                into.Add(new BlockParam { key = KeyOpenings, value = JsonUtility.ToJson(payload) });
            }

            // Only write what there is to say — mirrors the openings key being omitted
            // when the wall has no holes.
            if (WallUid != 0) into.Add(new BlockParam { key = KeyWallUid, value = WallUid.ToString() });
            if (JointA  != 0) into.Add(new BlockParam { key = KeyJointA,  value = JointA.ToString() });
            if (JointB  != 0) into.Add(new BlockParam { key = KeyJointB,  value = JointB.ToString() });

            // The storey is written as its INDEX: that is the only name a floor has in a
            // file, and the floor is restored before the blocks, so it resolves on load.
            if (Floor != null) into.Add(new BlockParam { key = KeyStorey, value = Floor.LevelIndex.ToString() });
        }

        public override void ApplyParameters(List<BlockParam> from)
        {
            if (from == null) return;

            // Restores GroupId/GroupOrder and reserves the group id. Without this a wall
            // would come back ungrouped no matter what the save says.
            base.ApplyParameters(from);

            for (int i = 0; i < from.Count; i++)
            {
                switch (from[i].key)
                {
                    case KeyOpenings: ApplyOpenings(from[i].value); break;
                    case KeyWallUid:  WallUid = ParseInt(from[i].value); break;
                    case KeyJointA:   JointA  = ParseInt(from[i].value); break;
                    case KeyJointB:   JointB  = ParseInt(from[i].value); break;
                    case KeyStorey:
                        Floor = VRMP.Core.GameContext.Get<VRMP.Floor.FloorSystem>()
                                    ?.FindLevel(ParseInt(from[i].value));
                        break;
                }
            }

            // Keep the id counters ahead of everything restored, or a wall built after a
            // load would collide with one that came out of the save.
            WallJointRegistry.ReserveIds(WallUid, Mathf.Max(JointA, JointB));

            // Joint membership is order-independent: a wall registering for joint 7 before
            // its partner exists is fine, because the registry is keyed by id and the
            // partner simply appends to the same list later. That is what makes a
            // single-pass load work.
            if (isActiveAndEnabled)
            {
                if (JointA != 0) WallJointRegistry.AddMember(JointA, this);
                if (JointB != 0) WallJointRegistry.AddMember(JointB, this);
            }
        }

        private void ApplyOpenings(string json)
        {
            OpeningsPayload payload;
            try
            {
                payload = JsonUtility.FromJson<OpeningsPayload>(json);
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[VRMP] WallDataTag on '{name}': bad openings data ({e.Message}).");
                return;
            }

            if (payload?.items == null) return;

            var wo = GetComponent<WallOpenings>();
            if (wo == null) wo = gameObject.AddComponent<WallOpenings>();

            // SetAll clamps each rect to the wall's restored size, then rebuilds.
            wo.SetAll(payload.items);
        }

        /// <summary>
        /// Make sure this wall carries a WallDataTag rather than a plain PlacedBlockTag,
        /// preserving everything the base tag held. Returns the tag.
        /// </summary>
        public static WallDataTag Ensure(GameObject wall)
        {
            var existing = wall.GetComponent<WallDataTag>();
            if (existing != null) return existing;

            string id = "";
            int groupId = 0, groupOrder = 0;

            var plain = wall.GetComponent<PlacedBlockTag>();
            if (plain != null)
            {
                // EVERY base field has to be carried across, not just the id: this
                // replaces the component the data lived on, so anything left behind is
                // gone for good. Group membership is the current example.
                id = plain.BlockId;
                groupId = plain.GroupId;
                groupOrder = plain.GroupOrder;

                // Destroy is deferred to end of frame, so for one frame the wall has both
                // components and FindObjectsByType<PlacedBlockTag> sees two. Only a save
                // landing in that exact frame would notice, and DestroyImmediate is not
                // allowed at runtime.
                Destroy(plain);
            }

            var tag = wall.AddComponent<WallDataTag>();
            tag.BlockId = id;
            tag.GroupId = groupId;
            tag.GroupOrder = groupOrder;
            return tag;
        }
    }
}
