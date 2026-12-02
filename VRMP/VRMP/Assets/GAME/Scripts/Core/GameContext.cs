// GameContext.cs
// A lightweight service locator. Managers register themselves; consumers fetch
// them by type via Get<T>(). This decouples spawned UI (on the local player
// prefab) from scene managers — buttons ask the context instead of FindObjectOfType.
//
// Usage:
//   GameContext.Register(this);                 // in a manager's OnEnable
//   GameContext.Unregister(this);               // in OnDisable
//   var build = GameContext.Get<BuildManager>(); // in a consumer
//
// No GameObject needed — it's a static registry. Survives scene objects spawning
// in any order; registration just has to happen before use.

using System;
using System.Collections.Generic;
using UnityEngine;

namespace VRMP.Core
{
    public static class GameContext
    {
        private static readonly Dictionary<Type, object> _services = new();

        /// <summary>Register a service instance under its concrete type.</summary>
        public static void Register<T>(T service) where T : class
        {
            if (service == null) return;
            var type = typeof(T);
            if (_services.TryGetValue(type, out var existing) && !ReferenceEquals(existing, service))
                Debug.LogWarning($"[VRMP] GameContext: replacing existing {type.Name}.");
            _services[type] = service;
        }

        /// <summary>Remove a service (only if it's the one currently registered).</summary>
        public static void Unregister<T>(T service) where T : class
        {
            var type = typeof(T);
            if (_services.TryGetValue(type, out var existing) && ReferenceEquals(existing, service))
                _services.Remove(type);
        }

        /// <summary>Get a service, or null if not registered.</summary>
        public static T Get<T>() where T : class
        {
            return _services.TryGetValue(typeof(T), out var s) ? s as T : null;
        }

        public static bool TryGet<T>(out T service) where T : class
        {
            service = Get<T>();
            return service != null;
        }

        // Domain reload safety: clear stale references when entering Play in editor.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetOnLoad() => _services.Clear();
    }
}
