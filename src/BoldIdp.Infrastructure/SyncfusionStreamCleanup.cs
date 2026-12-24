using System.Reflection;

namespace BoldIdp.Infrastructure;

/// <summary>
/// WORKAROUND for a leak in Syncfusion.PdfToImageConverter (seen in 35.1.43): the data extractor leaves a stream in the static
/// <c>StreamManager._files</c> for every image it reads, so memory grew by about 0.5 MB per uploaded image.
/// <para>
/// Every call that can use the converter is wrapped in <see cref="Track"/>. The class numbers its streams in increasing order, so a stream
/// numbered before the oldest call still running belongs to a call that has ended, and is removed. Streams of running calls are never touched.
/// All of it happens under the lock the class itself uses. If the class changes in another version, this does nothing. Remove it once Syncfusion
/// has fixed the leak.
/// </para>
/// </summary>
public static class SyncfusionStreamCleanup
{
    private const string ManagerType = "Syncfusion.PdfToImageConverter.StreamManager, Syncfusion.PdfToImageConverter.Portable";

    private static readonly Lazy<Registry?> Syncfusion = new(() => Registry.Find(Type.GetType(ManagerType, throwOnError: false)));

    /// <summary>False when the class was not found or looks different: the workaround is then inactive.</summary>
    public static bool IsActive => Syncfusion.Value is not null;

    /// <summary>Marks a Syncfusion call as running until disposed; the streams that finished calls left behind are removed then.</summary>
    public static IDisposable? Track() => Syncfusion.Value?.Start();

    /// <summary>Removes streams that are already closed and returns how many there were.</summary>
    public static int RemoveClosedStreams() => Syncfusion.Value?.RemoveClosed() ?? 0;

    public sealed class Registry
    {
        private readonly object _lock;
        private readonly Dictionary<int, Stream> _streams;
        private readonly FieldInfo _nextId;
        private readonly List<Call> _running = [];

        private Registry(object syncRoot, Dictionary<int, Stream> streams, FieldInfo nextId)
        {
            _lock = syncRoot;
            _streams = streams;
            _nextId = nextId;
        }

        /// <summary>Null unless the stream list, its lock and its counter are all there: without them nothing may be changed.</summary>
        public static Registry? Find(Type? manager)
        {
            try
            {
                const BindingFlags Statics = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
                return manager?.GetField("_files", Statics)?.GetValue(null) is Dictionary<int, Stream> streams
                    && manager.GetField("_syncRoot", Statics)?.GetValue(null) is { } syncRoot
                    && manager.GetField("_nextId", Statics) is { } nextId && nextId.FieldType == typeof(int)
                        ? new Registry(syncRoot, streams, nextId)
                        : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        public IDisposable Start()
        {
            lock (_lock)
            {
                var call = new Call(this, (int)_nextId.GetValue(null)!);
                _running.Add(call);
                return call;
            }
        }

        public int RemoveClosed()
        {
            lock (_lock)
            {
                return Remove(entry => entry.Value is { CanRead: false, CanWrite: false });
            }
        }

        private void End(Call call)
        {
            lock (_lock)
            {
                if (!_running.Remove(call)) return;
                var oldest = _running.Count == 0 ? int.MaxValue : _running.Min(running => running.FirstId);
                Remove(entry => entry.Key < oldest);
            }
        }

        private int Remove(Func<KeyValuePair<int, Stream>, bool> leftBehind)
        {
            var ids = _streams.Where(leftBehind).Select(entry => entry.Key).ToList();
            foreach (var id in ids)
            {
                _streams.Remove(id);
            }

            return ids.Count;
        }

        private sealed class Call(Registry owner, int firstId) : IDisposable
        {
            public int FirstId { get; } = firstId;

            public void Dispose() => owner.End(this);
        }
    }
}
