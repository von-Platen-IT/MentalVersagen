using System.Collections.Concurrent;

namespace BlogCms.Infrastructure.Activity;

/// <summary>
/// In-memory buffer for article page views. A page request only increments a
/// counter; the actual database write happens later in
/// <see cref="ViewCountFlushService"/>. This keeps the hot read path free of
/// write queries during traffic spikes.
/// </summary>
public interface IViewCounter
{
    /// <summary>Records a single view for the given article.</summary>
    void Add(Guid articleId);

    /// <summary>Adds a number of views (used to re-queue a failed flush).</summary>
    void Add(Guid articleId, long delta);

    /// <summary>
    /// Atomically removes and returns all buffered counts. The returned
    /// dictionary is a snapshot; concurrent <see cref="Add(Guid)"/> calls
    /// after the drain start a fresh buffer.
    /// </summary>
    IReadOnlyDictionary<Guid, long> Drain();
}

/// <summary>Thread-safe, process-local implementation of <see cref="IViewCounter"/>.</summary>
public sealed class ViewCounter : IViewCounter
{
    private readonly ConcurrentDictionary<Guid, long> _counts = new();

    public void Add(Guid articleId) => Add(articleId, 1);

    public void Add(Guid articleId, long delta)
    {
        if (delta <= 0)
        {
            return;
        }

        _counts.AddOrUpdate(articleId, delta, (_, current) => current + delta);
    }

    public IReadOnlyDictionary<Guid, long> Drain()
    {
        var drained = new Dictionary<Guid, long>();
        foreach (var articleId in _counts.Keys)
        {
            if (_counts.TryRemove(articleId, out var delta))
            {
                drained[articleId] = delta;
            }
        }

        return drained;
    }
}
