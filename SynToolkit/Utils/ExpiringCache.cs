#nullable enable
using System;

namespace SynToolkit.Utils
{
    /// <summary>A thread-safe cache for expensive scans, so page revisits don't rescan. A null TTL caches until invalidated.</summary>
    internal sealed class ExpiringCache<T> where T : class
    {
        private readonly TimeSpan? _ttl;
        private readonly object _gate = new();
        private T? _value;
        private DateTimeOffset _storedAt;

        public ExpiringCache(TimeSpan? ttl = null)
        {
            _ttl = ttl;
        }

        /// <summary>Returns the cached value, or null when absent or expired.</summary>
        public T? Peek()
        {
            lock (_gate)
            {
                if (_value is null || (_ttl is TimeSpan ttl && DateTimeOffset.UtcNow - _storedAt >= ttl))
                {
                    return null;
                }

                return _value;
            }
        }

        public void Store(T value)
        {
            lock (_gate)
            {
                _value = value;
                _storedAt = DateTimeOffset.UtcNow;
            }
        }

        public void Invalidate()
        {
            lock (_gate)
            {
                _value = null;
            }
        }
    }
}
