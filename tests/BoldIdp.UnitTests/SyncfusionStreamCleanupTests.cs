using BoldIdp.Infrastructure;
using Xunit;

namespace BoldIdp.UnitTests;

/// <summary>Streams that finished Syncfusion calls leave in its static list are removed; those of running calls are not.</summary>
public sealed class SyncfusionStreamCleanupTests
{
    // Same fields as Syncfusion.PdfToImageConverter.StreamManager. Each test uses its own copy (T).
    private static class LeakyManager<T>
    {
        internal static readonly object _syncRoot = new();
        internal static readonly Dictionary<int, Stream> _files = new();
        internal static int _nextId = 1;

        internal static int Register()
        {
            lock (_syncRoot)
            {
                _files.Add(_nextId, new MemoryStream([1]));
                return _nextId++;
            }
        }

        internal static bool Has(int id)
        {
            lock (_syncRoot) return _files.ContainsKey(id);
        }

        internal static SyncfusionStreamCleanup.Registry Registry => SyncfusionStreamCleanup.Registry.Find(typeof(LeakyManager<T>))!;
    }

    private static class ManagerWithoutLock
    {
        internal static readonly Dictionary<int, Stream> _files = new();
        internal static int _nextId = 1;
    }

    [Fact]
    public void A_stream_left_open_is_removed_when_the_call_ends()
    {
        var registry = LeakyManager<int>.Registry;
        for (var i = 0; i < 20; i++)
        {
            using var call = registry.Start();
            LeakyManager<int>.Register();
        }

        Assert.Empty(LeakyManager<int>._files);
    }

    [Fact]
    public void Streams_of_a_call_still_running_stay()
    {
        var registry = LeakyManager<string>.Registry;
        var slow = registry.Start();
        var slowStream = LeakyManager<string>.Register();
        using (registry.Start()) LeakyManager<string>.Register();
        Assert.True(LeakyManager<string>.Has(slowStream));

        slow.Dispose();
        slow.Dispose();
        Assert.Empty(LeakyManager<string>._files);
    }

    [Fact]
    public async Task Parallel_calls_never_lose_their_streams_and_none_are_left()
    {
        var registry = LeakyManager<double>.Registry;
        var lost = 0;
        var most = 0;
        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() =>
        {
            for (var i = 0; i < 3000; i++)
            {
                using var call = registry.Start();
                var id = LeakyManager<double>.Register();
                Thread.Yield();
                if (!LeakyManager<double>.Has(id)) Interlocked.Increment(ref lost);
                lock (LeakyManager<double>._syncRoot) most = Math.Max(most, LeakyManager<double>._files.Count);
            }
        })));

        Assert.Equal(0, lost);
        Assert.Empty(LeakyManager<double>._files);
        Assert.True(most < 24_000 / 2, "streams are removed while other calls are running");
    }

    [Fact]
    public void A_missing_or_changed_class_is_left_alone()
    {
        Assert.Null(SyncfusionStreamCleanup.Registry.Find(null));
        Assert.Null(SyncfusionStreamCleanup.Registry.Find(typeof(ManagerWithoutLock)));
    }

    [Fact]
    public void The_workaround_matches_the_referenced_Syncfusion_version()
    {
        // Fails after a Syncfusion update that renames the class: check whether the leak is fixed, then remove or adapt the workaround.
        Assert.True(SyncfusionStreamCleanup.IsActive);
    }
}
