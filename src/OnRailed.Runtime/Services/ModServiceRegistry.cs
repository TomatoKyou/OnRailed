using System;
using System.Collections.Generic;
using OnRailed.Api;
using OnRailed.Api.Services;

namespace OnRailed.Runtime.Services
{
    public sealed class ModServiceRegistry
    {
        private readonly object _sync = new object();
        private readonly Dictionary<Type, ServiceEntry> _services = new Dictionary<Type, ServiceEntry>();
        private readonly IModLogger _logger;

        public ModServiceRegistry(IModLogger logger)
        {
            _logger = logger;
        }

        public IModServiceRegistry CreateScopedRegistry(string modId)
        {
            if (string.IsNullOrWhiteSpace(modId))
            {
                throw new ArgumentException("modId must be non-empty.", nameof(modId));
            }

            return new ScopedServiceRegistry(this, modId);
        }

        public void Publish<TApi>(string modId, TApi instance) where TApi : class
        {
            if (string.IsNullOrWhiteSpace(modId)) throw new ArgumentException("modId must be non-empty.", nameof(modId));
            if (instance == null) throw new ArgumentNullException(nameof(instance));

            Type key = typeof(TApi);
            lock (_sync)
            {
                if (_services.TryGetValue(key, out ServiceEntry existing))
                {
                    throw new InvalidOperationException(
                        "Service '" + key.FullName + "' is already published by mod '" + existing.ProviderModId + "'.");
                }

                _services[key] = new ServiceEntry(modId, instance);
            }

            _logger?.Info("Services: Mod '" + modId + "' published service '" + key.FullName + "'.");
        }

        public bool TryGet<TApi>(out TApi api) where TApi : class
        {
            lock (_sync)
            {
                if (_services.TryGetValue(typeof(TApi), out ServiceEntry entry))
                {
                    api = entry.Instance as TApi;
                    return api != null;
                }
            }

            api = null;
            return false;
        }

        public bool Contains<TApi>() where TApi : class
        {
            lock (_sync)
            {
                return _services.ContainsKey(typeof(TApi));
            }
        }

        public void UnpublishAllForMod(string modId)
        {
            if (string.IsNullOrEmpty(modId))
            {
                return;
            }

            lock (_sync)
            {
                var toRemove = new List<Type>();
                foreach (KeyValuePair<Type, ServiceEntry> kvp in _services)
                {
                    if (string.Equals(kvp.Value.ProviderModId, modId, StringComparison.Ordinal))
                    {
                        toRemove.Add(kvp.Key);
                    }
                }

                for (int i = 0; i < toRemove.Count; i++)
                {
                    _services.Remove(toRemove[i]);
                }
            }
        }

        public void Clear()
        {
            lock (_sync)
            {
                _services.Clear();
            }
        }

        private sealed class ServiceEntry
        {
            public string ProviderModId { get; }
            public object Instance { get; }

            public ServiceEntry(string providerModId, object instance)
            {
                ProviderModId = providerModId;
                Instance = instance;
            }
        }

        private sealed class ScopedServiceRegistry : IModServiceRegistry
        {
            private readonly ModServiceRegistry _root;
            private readonly string _modId;

            public ScopedServiceRegistry(ModServiceRegistry root, string modId)
            {
                _root = root;
                _modId = modId;
            }

            public void Publish<TApi>(TApi instance) where TApi : class
            {
                _root.Publish(_modId, instance);
            }

            public bool TryGet<TApi>(out TApi api) where TApi : class
            {
                return _root.TryGet(out api);
            }

            public bool Contains<TApi>() where TApi : class
            {
                return _root.Contains<TApi>();
            }
        }
    }
}
