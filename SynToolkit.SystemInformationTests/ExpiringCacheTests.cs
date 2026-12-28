using SynToolkit.Utils;

namespace SynToolkit.SystemInformationTests;

// Regression tests for the visit cache behind instant page revisits
// (uninstaller app scan, GPU driver catalog).
internal static class ExpiringCacheTests
{
    internal static void RunAll()
    {
        CacheWithoutTtlHoldsUntilInvalidated();
        TtlCacheExpires();
        InvalidatedCacheHidesTheValue();
        ConcurrentStoreAndPeekStaySafe();
    }

    private static void CacheWithoutTtlHoldsUntilInvalidated()
    {
        ExpiringCache<string> cache = new();
        True(cache.Peek() is null, "A fresh cache must be empty.");

        cache.Store("scan-result");
        Equal("scan-result", cache.Peek(), "A cache without a TTL must keep its value until invalidated.");
    }

    private static void TtlCacheExpires()
    {
        ExpiringCache<string> cache = new(TimeSpan.FromMinutes(2));
        cache.Store("fresh");
        Equal("fresh", cache.Peek(), "A value inside its TTL must be served.");

        ExpiringCache<string> expired = new(TimeSpan.Zero);
        expired.Store("already-old");
        True(expired.Peek() is null, "A value at or past its TTL must be treated as absent.");
    }

    private static void InvalidatedCacheHidesTheValue()
    {
        ExpiringCache<string> cache = new();
        cache.Store("scan-result");
        cache.Invalidate();
        True(cache.Peek() is null, "Invalidation must hide the value so the next visit rescans.");
    }

    private static void ConcurrentStoreAndPeekStaySafe()
    {
        ExpiringCache<string> cache = new();
        Parallel.For(0, 300, i =>
        {
            if (i % 3 == 0)
            {
                cache.Invalidate();
            }
            else
            {
                cache.Store($"value-{i}");
                _ = cache.Peek();
            }
        });

        cache.Store("final");
        Equal("final", cache.Peek(), "The cache must stay usable after concurrent stores and invalidations.");
    }

    private static void Equal<T>(T expected, T actual, string message)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException($"{message} Expected '{expected}', got '{actual}'.");
        }
    }

    private static void True(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
