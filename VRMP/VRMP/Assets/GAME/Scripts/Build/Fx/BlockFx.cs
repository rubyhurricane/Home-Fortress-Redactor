// BlockFx.cs
// Short feedback for "an object was cloned" and "an object was deleted": a brief puff of
// particles over the object's surface, sized to the object, plus an optional sound.
//
// Fired from the player's own action only (GrabHand.StartDuplicateDrag,
// CancelOrDeleteController.TryDeleteHovered) — not from undo/redo, which would replay it
// for steps the player is merely walking back through.
//
// NO SCENE WIRING. Everything is built from code: a throwaway GameObject per puff with a
// ParticleSystem configured here and an AudioSource, destroyed when both are done. The
// look lives in BlockFxSettings (Resources), the material in a Resources shader so the
// build keeps it.
//
// SIZE
// The puff covers the object's ORIENTED box: every enabled mesh renderer's local bounds,
// taken into the root's frame. A world AABB would spray a rotated wall's puff across a
// square of floor. For a delete it must be measured BEFORE the object is deactivated —
// a disabled renderer reports nothing.

using UnityEngine;

namespace VRMP.Build.Fx
{
    public static class BlockFx
    {
        private const string ShaderResource = "BlockFxParticle";
        private const string ShaderName = "VRMP/BlockFxParticle";

        private static Material _material;
        private static bool _materialFailed;

        /// <summary>Puff for a fresh clone. Call while the copy is at its spawn pose.</summary>
        public static void PlayClone(GameObject obj) => Play(obj, BlockFxSettings.Instance.Clone);

        /// <summary>Puff for a deletion. Call BEFORE the object is deactivated.</summary>
        public static void PlayDelete(GameObject obj) => Play(obj, BlockFxSettings.Instance.Delete);

        /// <summary>
        /// A small puff at each of many points at once, in the deletion look. For navigation
        /// points removed because the surface under them was deleted (NavSupportValidator).
        ///
        /// ONE ParticleSystem for the whole set, particles placed with Emit — not one
        /// GameObject per point. A removed table can take a few hundred points with it, and
        /// Play's object-per-call would be a few hundred GameObjects in one frame.
        /// Above MaxPoints, an even sample of the points is used: the puff only has to read
        /// as "these went", and beyond a few hundred it is a cloud either way.
        /// </summary>
        public static void PlayPoints(System.Collections.Generic.IReadOnlyList<Vector3> worldPoints)
        {
            const int MaxPoints = 400;
            const int PerPoint = 3;

            if (worldPoints == null || worldPoints.Count == 0) return;

            var look = BlockFxSettings.Instance.Delete;
            var mat = GetMaterial();
            if (look == null || mat == null) return;

            int stride = Mathf.Max(1, Mathf.CeilToInt(worldPoints.Count / (float)MaxPoints));
            int used = (worldPoints.Count + stride - 1) / stride;

            var go = new GameObject("BlockFx points (runtime)");
            go.SetActive(false);

            var ps = go.AddComponent<ParticleSystem>();
            Configure(ps, look, Vector3.one * 0.05f);

            // Placed by hand below, so the burst and the box shape Configure set up are off.
            var main = ps.main;
            main.maxParticles = used * PerPoint;
            var emission = ps.emission;
            emission.enabled = false;
            var shape = ps.shape;
            shape.enabled = false;

            var psr = go.GetComponent<ParticleSystemRenderer>();
            psr.sharedMaterial = mat;
            psr.renderMode = ParticleSystemRenderMode.Billboard;
            psr.sortingOrder = -1;
            psr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            psr.receiveShadows = false;

            go.SetActive(true);
            ps.Play();   // nothing emits by itself; Play only lets Emit'd particles simulate

            var p = new ParticleSystem.EmitParams { applyShapeToPosition = false };
            float size = look.SizeRange.x;

            for (int i = 0; i < worldPoints.Count; i += stride)
            {
                for (int k = 0; k < PerPoint; k++)
                {
                    p.position = worldPoints[i] + Random.insideUnitSphere * 0.02f;
                    var dir = Random.insideUnitSphere;
                    dir.y = Mathf.Abs(dir.y) + 0.5f;   // mostly up and out, like a release
                    p.velocity = dir.normalized * Random.Range(look.Speed.x, look.Speed.y);
                    p.startSize = size * Random.Range(0.7f, 1.3f);
                    p.startLifetime = Random.Range(look.Lifetime.x, look.Lifetime.y);
                    p.startColor = look.StartColor;
                    ps.Emit(p, 1);
                }
            }

            Object.Destroy(go, look.Lifetime.y + 0.2f);
        }

        private static void Play(GameObject obj, BlockFxSettings.Look look)
        {
            if (obj == null || look == null) return;
            if (!TryOrientedBounds(obj.transform, out Vector3 center, out Quaternion rotation, out Vector3 size))
                return;

            var mat = GetMaterial();
            if (mat == null) return;

            var settings = BlockFxSettings.Instance;

            // Inactive while configuring: a ParticleSystem refuses some settings (duration)
            // once playing, and AddComponent on an active object starts it immediately.
            var go = new GameObject("BlockFx (runtime)");
            go.SetActive(false);
            go.transform.SetPositionAndRotation(center, rotation);

            var ps = go.AddComponent<ParticleSystem>();
            Configure(ps, look, size);

            var psr = go.GetComponent<ParticleSystemRenderer>();
            psr.sharedMaterial = mat;
            psr.renderMode = ParticleSystemRenderMode.Billboard;
            psr.sortingOrder = -1;   // under the menus, like the other world overlays
            psr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            psr.receiveShadows = false;

            float life = ps.main.duration + look.Lifetime.y;

            if (look.Clip != null)
            {
                var src = go.AddComponent<AudioSource>();
                src.playOnAwake = false;
                src.clip = look.Clip;
                src.volume = look.Volume;
                src.pitch = 1f + Random.Range(-settings.PitchJitter, settings.PitchJitter);
                src.spatialBlend = 1f;
                src.dopplerLevel = 0f;
                src.rolloffMode = AudioRolloffMode.Linear;
                src.minDistance = settings.AudioMinDistance;
                src.maxDistance = settings.AudioMaxDistance;
                life = Mathf.Max(life, look.Clip.length / Mathf.Max(0.01f, src.pitch));
            }

            go.SetActive(true);
            ps.Play();
            var audio = go.GetComponent<AudioSource>();
            if (audio != null) audio.Play();

            Object.Destroy(go, life + 0.1f);
        }

        private static void Configure(ParticleSystem ps, BlockFxSettings.Look look, Vector3 size)
        {
            float maxDim = Mathf.Max(size.x, Mathf.Max(size.y, size.z));
            float area = 2f * (size.x * size.y + size.y * size.z + size.z * size.x);
            int count = Mathf.Clamp(Mathf.RoundToInt(area * look.Density), look.MinCount, look.MaxCount);

            // Small object -> small dots, a wall -> the larger end. 2 m and up is "large".
            float particle = Mathf.Lerp(look.SizeRange.x, look.SizeRange.y, Mathf.InverseLerp(0.1f, 2f, maxDim));

            var main = ps.main;
            main.playOnAwake = false;
            main.loop = false;
            main.duration = 0.05f;
            main.startLifetime = new ParticleSystem.MinMaxCurve(look.Lifetime.x, look.Lifetime.y);
            main.startSpeed = new ParticleSystem.MinMaxCurve(look.Speed.x, look.Speed.y);
            main.startSize = new ParticleSystem.MinMaxCurve(particle * 0.7f, particle * 1.3f);
            main.startColor = look.StartColor;
            main.gravityModifier = look.Gravity;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.scalingMode = ParticleSystemScalingMode.Shape;
            main.maxParticles = Mathf.Max(count, 1);
            main.stopAction = ParticleSystemStopAction.None;   // the GameObject is timed out instead

            var emission = ps.emission;
            emission.enabled = true;
            emission.rateOverTime = 0f;
            emission.SetBursts(new[] { new ParticleSystem.Burst(0f, (short)count) });

            // Spawn on the box's SURFACE and fly straight out of it.
            var shape = ps.shape;
            shape.enabled = true;
            shape.shapeType = ParticleSystemShapeType.Box;
            shape.scale = new Vector3(Mathf.Max(size.x, 0.01f), Mathf.Max(size.y, 0.01f), Mathf.Max(size.z, 0.01f));
            shape.boxThickness = Vector3.zero;
            shape.sphericalDirectionAmount = 1f;

            // Fade out while shrinking, towards the end colour.
            var col = ps.colorOverLifetime;
            col.enabled = true;
            var g = new Gradient();
            g.SetKeys(
                new[] { new GradientColorKey(look.StartColor, 0f), new GradientColorKey(look.EndColor, 1f) },
                new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(0.8f, 0.4f), new GradientAlphaKey(0f, 1f) });
            col.color = g;

            var sol = ps.sizeOverLifetime;
            sol.enabled = true;
            sol.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0f, 1f, 1f, 0.2f));
        }

        /// <summary>
        /// The object's box in its ROOT's frame: centre and rotation in world space, size in
        /// world metres along the root's axes. False when nothing visible was found.
        /// </summary>
        private static bool TryOrientedBounds(Transform root, out Vector3 center, out Quaternion rotation, out Vector3 size)
        {
            center = root.position;
            rotation = root.rotation;
            size = Vector3.zero;

            var min = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
            var max = new Vector3(float.MinValue, float.MinValue, float.MinValue);
            bool any = false;

            foreach (var r in root.GetComponentsInChildren<Renderer>())
            {
                // Mesh surfaces only: lines (guides, rays), trails and particles are not the
                // object, and a disabled renderer (hidden decoration) is not seen either.
                if (r == null || !r.enabled) continue;
                if (!(r is MeshRenderer) && !(r is SkinnedMeshRenderer)) continue;

                Bounds lb = r.localBounds;
                Vector3 c = lb.center, e = lb.extents;
                for (int i = 0; i < 8; i++)
                {
                    var corner = c + new Vector3(
                        (i & 1) == 0 ? -e.x : e.x,
                        (i & 2) == 0 ? -e.y : e.y,
                        (i & 4) == 0 ? -e.z : e.z);
                    Vector3 p = root.InverseTransformPoint(r.transform.TransformPoint(corner));
                    min = Vector3.Min(min, p);
                    max = Vector3.Max(max, p);
                }
                any = true;
            }

            if (!any) return false;

            Vector3 localCenter = (min + max) * 0.5f;
            Vector3 localSize = max - min;
            Vector3 s = root.lossyScale;

            center = root.TransformPoint(localCenter);
            size = new Vector3(
                Mathf.Abs(localSize.x * s.x),
                Mathf.Abs(localSize.y * s.y),
                Mathf.Abs(localSize.z * s.z));
            return true;
        }

        private static Material GetMaterial()
        {
            if (_material != null) return _material;
            if (_materialFailed) return null;

            // Resources, like the ORTHO guide: no scene references this shader, so a player
            // build would otherwise strip it.
            var sh = Resources.Load<Shader>(ShaderResource);
            if (sh == null) sh = Shader.Find(ShaderName);
            if (sh == null)
            {
                _materialFailed = true;
                Debug.LogError($"[BlockFx] Shader '{ShaderName}' not found " +
                               $"(expected at a Resources/{ShaderResource}.shader). " +
                               "Clone/delete particles will not be drawn.");
                return null;
            }

            _material = new Material(sh) { name = "BlockFx (runtime)" };
            _material.hideFlags = HideFlags.HideAndDontSave;
            return _material;
        }
    }
}
