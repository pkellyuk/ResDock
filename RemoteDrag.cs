namespace ResDock;

// Windows drag data contains only a one-use identifier. The source paths and
// peer identity must come from the dock's authenticated Files channel.
internal sealed class RemoteDrag
{
    ComponentMessage? source;
    long until;

    internal void Clear() => source = null;

    internal void Begin(ComponentMessage message)
    {
        source = message;
        until = long.MaxValue;
    }

    internal void End(Guid id)
    {
        // The two child pipes can deliver the drop and drag-end out of order.
        if (source?.Id == id) until = Environment.TickCount64 + 2000;
    }

    internal ComponentMessage? Take(ComponentMessage drop)
    {
        if (source is not { Source: not null, Paths.Length: > 0 } item ||
            drop.Id == Guid.Empty || item.Id != drop.Id || Environment.TickCount64 > until ||
            (drop.Path == null && drop.Target == null)) return null;
        Clear();
        return new("copy", Path: drop.Path, Source: item.Source, Target: drop.Target, Paths: item.Paths, Id: drop.Id);
    }
}
