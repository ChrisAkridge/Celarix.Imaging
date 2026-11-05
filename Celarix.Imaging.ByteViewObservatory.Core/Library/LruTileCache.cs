namespace Celarix.Imaging.ByteViewObservatory.Core.Library;

internal sealed class LruTileCache<TKey, TValue> where TKey : notnull
{
    private readonly int capacity;
    private readonly object syncRoot = new();
    private readonly Dictionary<TKey, LinkedListNode<(TKey Key, TValue Value)>> entries = new();
    private readonly LinkedList<(TKey Key, TValue Value)> recency = new();

    public LruTileCache(int capacity)
    {
        if (capacity <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity));
        }

        this.capacity = capacity;
    }

    public bool TryGet(TKey key, out TValue value)
    {
        lock (syncRoot)
        {
            if (!entries.TryGetValue(key, out LinkedListNode<(TKey Key, TValue Value)>? node))
            {
                value = default!;
                return false;
            }

            recency.Remove(node);
            recency.AddFirst(node);
            value = node.Value.Value;
            return true;
        }
    }

    public void Add(TKey key, TValue value)
    {
        lock (syncRoot)
        {
            if (entries.TryGetValue(key, out LinkedListNode<(TKey Key, TValue Value)>? existing))
            {
                existing.Value = (key, value);
                recency.Remove(existing);
                recency.AddFirst(existing);
                return;
            }

            var node = new LinkedListNode<(TKey Key, TValue Value)>((key, value));
            recency.AddFirst(node);
            entries.Add(key, node);

            if (entries.Count <= capacity)
            {
                return;
            }

            LinkedListNode<(TKey Key, TValue Value)> last = recency.Last!;
            recency.RemoveLast();
            entries.Remove(last.Value.Key);
        }
    }
}
