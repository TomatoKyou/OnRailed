using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using OnRailed.Api;
using OnRailed.Api.Events;

namespace OnRailed.Runtime.Events
{
    public sealed class ModEventBus
    {
        public const int DefaultMaxFaultsPerMod = 5;

        private readonly object _sync = new object();
        private readonly ConcurrentDictionary<Type, SubscriptionEntry[]> _subscriptions =
            new ConcurrentDictionary<Type, SubscriptionEntry[]>();
        private readonly Dictionary<string, ModCircuitState> _circuits =
            new Dictionary<string, ModCircuitState>(StringComparer.Ordinal);
        private readonly IModLogger _logger;
        private readonly int _maxFaultsPerMod;
        private long _nextSequence;

        public ModEventBus(IModLogger logger, int maxFaultsPerMod = DefaultMaxFaultsPerMod)
        {
            if (maxFaultsPerMod < 1)
            {
                throw new ArgumentOutOfRangeException(nameof(maxFaultsPerMod), "maxFaultsPerMod must be at least 1.");
            }

            _logger = logger;
            _maxFaultsPerMod = maxFaultsPerMod;
        }

        public IEventBus CreateScopedBus(string modId)
        {
            if (string.IsNullOrWhiteSpace(modId))
            {
                throw new ArgumentException("modId must be non-empty.", nameof(modId));
            }

            return new ScopedModEventBus(this, modId);
        }

        public bool HasSubscribers<TEvent>() where TEvent : class
        {
            return _subscriptions.TryGetValue(typeof(TEvent), out SubscriptionEntry[] entries) && entries.Length > 0;
        }

        public bool IsCircuitOpen(string modId)
        {
            if (string.IsNullOrEmpty(modId))
            {
                return false;
            }

            lock (_sync)
            {
                return _circuits.TryGetValue(modId, out ModCircuitState state) && state.IsOpen;
            }
        }

        public int GetFaultCount(string modId)
        {
            if (string.IsNullOrEmpty(modId))
            {
                return 0;
            }

            lock (_sync)
            {
                return _circuits.TryGetValue(modId, out ModCircuitState state) ? state.FaultCount : 0;
            }
        }

        public IDisposable Subscribe<TEvent>(string modId, Action<TEvent> handler, EventPriority priority)
            where TEvent : class
        {
            if (string.IsNullOrWhiteSpace(modId)) throw new ArgumentException("modId must be non-empty.", nameof(modId));
            if (handler == null) throw new ArgumentNullException(nameof(handler));
            if (!Enum.IsDefined(typeof(EventPriority), priority))
            {
                throw new ArgumentOutOfRangeException(nameof(priority), "Invalid EventPriority value.");
            }

            SubscriptionEntry entry;
            lock (_sync)
            {
                ModCircuitState circuitState = GetOrCreateCircuitStateLocked(modId);
                entry = new SubscriptionEntry(
                    typeof(TEvent),
                    modId,
                    priority,
                    Interlocked.Increment(ref _nextSequence),
                    handler,
                    evt => handler((TEvent)evt),
                    circuitState);

                SubscriptionEntry[] current = _subscriptions.TryGetValue(typeof(TEvent), out SubscriptionEntry[] existing)
                    ? existing
                    : new SubscriptionEntry[0];

                var next = new List<SubscriptionEntry>(current.Length + 1);
                next.AddRange(current);
                next.Add(entry);
                next.Sort(CompareEntries);
                _subscriptions[typeof(TEvent)] = next.ToArray();
            }

            return new SubscriptionToken(this, entry);
        }

        public bool Unsubscribe<TEvent>(string modId, Action<TEvent> handler)
            where TEvent : class
        {
            if (string.IsNullOrWhiteSpace(modId) || handler == null)
            {
                return false;
            }

            lock (_sync)
            {
                if (!_subscriptions.TryGetValue(typeof(TEvent), out SubscriptionEntry[] current) || current.Length == 0)
                {
                    return false;
                }

                int removeIdx = -1;
                for (int i = current.Length - 1; i >= 0; i--)
                {
                    if (string.Equals(current[i].ModId, modId, StringComparison.Ordinal) &&
                        Equals(current[i].OriginalDelegate, handler))
                    {
                        removeIdx = i;
                        break;
                    }
                }

                if (removeIdx < 0)
                {
                    return false;
                }

                current[removeIdx].MarkDisposed();
                _subscriptions[typeof(TEvent)] = RemoveAt(current, removeIdx);
                return true;
            }
        }

        public void UnsubscribeAllForMod(string modId)
        {
            if (string.IsNullOrEmpty(modId))
            {
                return;
            }

            lock (_sync)
            {
                var keys = new List<Type>(_subscriptions.Keys);
                for (int k = 0; k < keys.Count; k++)
                {
                    Type eventType = keys[k];
                    if (!_subscriptions.TryGetValue(eventType, out SubscriptionEntry[] current) || current.Length == 0)
                    {
                        continue;
                    }

                    var remaining = new List<SubscriptionEntry>(current.Length);
                    bool changed = false;
                    for (int i = 0; i < current.Length; i++)
                    {
                        if (string.Equals(current[i].ModId, modId, StringComparison.Ordinal))
                        {
                            current[i].MarkDisposed();
                            changed = true;
                        }
                        else
                        {
                            remaining.Add(current[i]);
                        }
                    }

                    if (changed)
                    {
                        _subscriptions[eventType] = remaining.ToArray();
                    }
                }
            }
        }

        public void Clear()
        {
            lock (_sync)
            {
                foreach (SubscriptionEntry[] entries in _subscriptions.Values)
                {
                    for (int i = 0; i < entries.Length; i++)
                    {
                        entries[i].MarkDisposed();
                    }
                }

                _subscriptions.Clear();
                _circuits.Clear();
            }
        }

        public void Publish<TEvent>(TEvent eventArgs) where TEvent : class
        {
            if (eventArgs == null)
            {
                throw new ArgumentNullException(nameof(eventArgs));
            }

            if (!_subscriptions.TryGetValue(typeof(TEvent), out SubscriptionEntry[] snapshot) || snapshot.Length == 0)
            {
                return;
            }

            ICancellableEvent cancellable = eventArgs as ICancellableEvent;

            for (int i = 0; i < snapshot.Length; i++)
            {
                SubscriptionEntry entry = snapshot[i];
                if (entry.IsDisposed || entry.CircuitState.IsOpen)
                {
                    continue;
                }

                bool isMonitor = entry.Priority == EventPriority.Monitor;
                bool priorCancelled = cancellable != null && cancellable.IsCancelled;

                try
                {
                    entry.Invoker(eventArgs);
                }
                catch (Exception ex)
                {
                    RecordFault(entry.ModId, typeof(TEvent), ex);
                }
                finally
                {
                    if (isMonitor && cancellable != null && cancellable.IsCancelled != priorCancelled)
                    {
                        cancellable.IsCancelled = priorCancelled;
                        if (entry.TryMarkMonitorWarningLogged())
                        {
                            _logger?.Warn(
                                "EventBus: Mod '" + entry.ModId + "' attempted to mutate IsCancelled inside a Monitor handler for '" +
                                typeof(TEvent).Name + "'; restored prior value (" + priorCancelled + ").");
                        }
                    }
                }
            }
        }

        private void RemoveEntry(SubscriptionEntry target)
        {
            lock (_sync)
            {
                target.MarkDisposed();

                if (!_subscriptions.TryGetValue(target.EventType, out SubscriptionEntry[] current) || current.Length == 0)
                {
                    return;
                }

                for (int i = 0; i < current.Length; i++)
                {
                    if (ReferenceEquals(current[i], target))
                    {
                        _subscriptions[target.EventType] = RemoveAt(current, i);
                        return;
                    }
                }
            }
        }

        private void RecordFault(string modId, Type eventType, Exception ex)
        {
            bool justOpened = false;
            int count;

            lock (_sync)
            {
                ModCircuitState state = GetOrCreateCircuitStateLocked(modId);
                state.FaultCount++;
                count = state.FaultCount;
                if (!state.IsOpen && state.FaultCount >= _maxFaultsPerMod)
                {
                    state.IsOpen = true;
                    justOpened = true;
                }
            }

            _logger?.Error(
                "EventBus: Mod '" + modId + "' threw an unhandled exception while handling '" +
                eventType.Name + "' (fault " + count + "/" + _maxFaultsPerMod + ").",
                ex);

            if (justOpened)
            {
                _logger?.Error(
                    "EventBus: Circuit breaker OPEN for mod '" + modId + "' after " + count +
                    " handler exception(s); disabling further event callbacks for this mod.");
            }
        }

        private static int CompareEntries(SubscriptionEntry a, SubscriptionEntry b)
        {
            int p = ((int)a.Priority).CompareTo((int)b.Priority);
            return p != 0 ? p : a.Sequence.CompareTo(b.Sequence);
        }

        private static SubscriptionEntry[] RemoveAt(SubscriptionEntry[] array, int index)
        {
            if (array.Length <= 1)
            {
                return new SubscriptionEntry[0];
            }

            var result = new SubscriptionEntry[array.Length - 1];
            if (index > 0)
            {
                Array.Copy(array, 0, result, 0, index);
            }
            if (index < array.Length - 1)
            {
                Array.Copy(array, index + 1, result, index, array.Length - index - 1);
            }
            return result;
        }

        private ModCircuitState GetOrCreateCircuitStateLocked(string modId)
        {
            if (!_circuits.TryGetValue(modId, out ModCircuitState state))
            {
                state = new ModCircuitState();
                _circuits[modId] = state;
            }
            return state;
        }

        private sealed class ModCircuitState
        {
            public int FaultCount;
            public volatile bool IsOpen;
        }

        private sealed class SubscriptionEntry
        {
            private volatile bool _disposed;
            private int _monitorWarned;

            public Type EventType { get; }
            public string ModId { get; }
            public EventPriority Priority { get; }
            public long Sequence { get; }
            public Delegate OriginalDelegate { get; }
            public Action<object> Invoker { get; }
            public ModCircuitState CircuitState { get; }
            public bool IsDisposed => _disposed;

            public SubscriptionEntry(
                Type eventType,
                string modId,
                EventPriority priority,
                long sequence,
                Delegate originalDelegate,
                Action<object> invoker,
                ModCircuitState circuitState)
            {
                EventType = eventType;
                ModId = modId;
                Priority = priority;
                Sequence = sequence;
                OriginalDelegate = originalDelegate;
                Invoker = invoker;
                CircuitState = circuitState;
            }

            public void MarkDisposed()
            {
                _disposed = true;
            }

            public bool TryMarkMonitorWarningLogged()
            {
                return Interlocked.Exchange(ref _monitorWarned, 1) == 0;
            }
        }

        private sealed class SubscriptionToken : IDisposable
        {
            private ModEventBus _bus;
            private SubscriptionEntry _entry;

            public SubscriptionToken(ModEventBus bus, SubscriptionEntry entry)
            {
                _bus = bus;
                _entry = entry;
            }

            public void Dispose()
            {
                ModEventBus bus = Interlocked.Exchange(ref _bus, null);
                SubscriptionEntry entry = Interlocked.Exchange(ref _entry, null);
                if (bus != null && entry != null)
                {
                    bus.RemoveEntry(entry);
                }
            }
        }

        private sealed class ScopedModEventBus : IEventBus
        {
            private readonly ModEventBus _root;
            private readonly string _modId;

            public ScopedModEventBus(ModEventBus root, string modId)
            {
                _root = root;
                _modId = modId;
            }

            public IDisposable Subscribe<TEvent>(Action<TEvent> handler, EventPriority priority = EventPriority.Normal)
                where TEvent : class
            {
                return _root.Subscribe(_modId, handler, priority);
            }

            public bool Unsubscribe<TEvent>(Action<TEvent> handler)
                where TEvent : class
            {
                return _root.Unsubscribe(_modId, handler);
            }
        }
    }
}
