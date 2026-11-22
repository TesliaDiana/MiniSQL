namespace MiniSQL.Core.Storage;

internal sealed class LruReplacer
{
    private readonly LinkedList<uint> _lruList = new();
    private readonly Dictionary<uint, LinkedListNode<uint>> _nodes = new();

    public int Count => _nodes.Count;

    /// <summary>
    /// Позначає сторінку як доступну для витіснення (PinCount == 0) та ставить її в кінець черги (MRU).
    /// </summary>
    public void Unpin(uint pageId)
    {
        if (_nodes.TryGetValue(pageId, out var existingNode))
        {
            _lruList.Remove(existingNode);
            _lruList.AddLast(existingNode);
            return;
        }

        var node = _lruList.AddLast(pageId);
        _nodes[pageId] = node;
    }

    /// <summary>
    /// Видаляє сторінку зі списку кандидатів на витіснення, оскільки вона знову закріплена (PinCount > 0).
    /// </summary>
    public void Pin(uint pageId)
    {
        if (_nodes.Remove(pageId, out var node))
        {
            _lruList.Remove(node);
        }
    }

    /// <summary>
    /// Обирає та видаляє найдавніше використану сторінку (голову списку LRU).
    /// </summary>
    public bool TryEvict(out uint pageId)
    {
        if (_lruList.First is null)
        {
            pageId = EngineConstants.InvalidPageId;
            return false;
        }

        var victimNode = _lruList.First;
        pageId = victimNode.Value;
        _lruList.RemoveFirst();
        _nodes.Remove(pageId);
        return true;
    }
}
