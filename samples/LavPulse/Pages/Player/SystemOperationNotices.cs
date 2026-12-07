namespace Laveyana.LavPulse;

// Keep native notifications addressable while the application is in the background.
internal sealed class SystemOperationNotices
{
    internal const int MaximumCompleted = 8;
    private readonly Dictionary<Guid, long> _published = [];
    private readonly Queue<Guid> _completed = new(MaximumCompleted);

    internal IEnumerable<Guid> PublishedIds => _published.Keys;

    internal bool TryGetLastPublication(Guid id, out long timestamp) => _published.TryGetValue(id, out timestamp);

    internal bool Remove(Guid id) => _published.Remove(id);

    internal Guid? MarkPublished(Guid id, long timestamp, bool completed)
    {
        _published[id] = timestamp;
        if (!completed) return null;

        Guid? evicted = null;
        if (_completed.Count == MaximumCompleted)
        {
            evicted = _completed.Dequeue();
            _published.Remove(evicted.Value);
        }
        _completed.Enqueue(id);
        return evicted;
    }

    internal void Clear()
    {
        _published.Clear();
        _completed.Clear();
    }
}
