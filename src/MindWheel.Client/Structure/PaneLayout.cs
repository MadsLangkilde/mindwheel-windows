namespace MindWheel.Client.Structure;

/// <summary>Where a session goes on a pane: beside it, above or below it, or in its place.</summary>
public enum PaneEdge { Leading, Trailing, Top, Bottom, Replace }

public static class PaneDrop
{
    /// <summary>The zone under a point in a pane: a band along each edge (28 %), the middle replaces.</summary>
    public static PaneEdge At(double x, double y, double width, double height)
    {
        if (width <= 0 || height <= 0) return PaneEdge.Replace;
        var fx = x / width;
        var fy = y / height;
        var edges = new[] { (PaneEdge.Leading, fx), (PaneEdge.Trailing, 1 - fx), (PaneEdge.Top, fy), (PaneEdge.Bottom, 1 - fy) };
        var nearest = edges.MinBy(e => e.Item2);
        return nearest.Item2 < 0.28 ? nearest.Item1 : PaneEdge.Replace;
    }
}

/// <summary>
/// How Build or Plan shows its sessions (the Mac's PaneLayout): panes in rows, top to bottom, each row's panes side
/// by side. One pane is the main one: picking in the list shows there, and clicking another pane makes that one the
/// main one. A pane's item is a session id; null is the overview in Build and the start page in Plan.
/// </summary>
public sealed class PaneLayout
{
    public sealed record Pane(Guid Id, string? Item);

    private List<List<Pane>> _rows;

    public PaneLayout(IEnumerable<IEnumerable<string?>>? saved = null, int activeIndex = 0)
    {
        _rows = (saved ?? []).Select(r => r.Select(i => new Pane(Guid.NewGuid(), string.IsNullOrEmpty(i) ? null : i)).ToList()).Where(r => r.Count > 0).ToList();
        if (_rows.Count == 0) _rows = [[new Pane(Guid.NewGuid(), null)]];
        var all = Panes;
        Active = all[Math.Clamp(activeIndex, 0, all.Count - 1)].Id;
    }

    public IReadOnlyList<IReadOnlyList<Pane>> Rows => _rows;
    public IReadOnlyList<Pane> Panes => _rows.SelectMany(r => r).ToList();
    public Guid Active { get; private set; }
    public bool IsSplit => Panes.Count > 1;
    public string? ActiveItem => Panes.FirstOrDefault(p => p.Id == Active)?.Item;
    public int ActiveIndex => Math.Max(0, Panes.ToList().FindIndex(p => p.Id == Active));

    /// <summary>Set when a pick lands on a session another pane shows: that pane pulses so it can be found.</summary>
    public string? Pulse { get; private set; }

    /// <summary>A session no pane shows any more.</summary>
    public event Action<string>? Left;

    public Pane? PaneShowing(string item) => Panes.FirstOrDefault(p => p.Item == item);

    /// <summary>The list's pick: a pane showing it already becomes the main one (and pulses); else it replaces the main pane's item.</summary>
    public void Picked(string? item)
    {
        Pulse = null;
        if (item is not null && PaneShowing(item) is { } p)
        {
            if (p.Id != Active)
            {
                Active = p.Id;
                Pulse = item;
            }
            return;
        }
        if (item is null && Panes.FirstOrDefault(x => x.Item is null) is { } empty)
        {
            Active = empty.Id;
            return;
        }
        Set(Active, item);
    }

    /// <summary>A click in a pane: it becomes the main one.</summary>
    public bool Activate(Guid id)
    {
        if (id == Active || Panes.All(p => p.Id != id)) return false;
        Active = id;
        return true;
    }

    /// <summary>
    /// A session placed on a pane: beside, above or below it, or in its place. One already in a pane moves. Placed
    /// beside, the pane it was placed on stays the main one, so the next pick goes there; placed on the edge of its own
    /// pane, it moves to that side and an empty pane takes the other, as the main one, for the next pick.
    /// </summary>
    public void Drop(string item, Guid target, PaneEdge where)
    {
        if (PaneShowing(item) is { } from)
        {
            if (from.Id == target)
            {
                if (where == PaneEdge.Replace || Position(target) is not var (fr, fc)) return;
                var fresh = new Pane(Guid.NewGuid(), null);
                switch (where)
                {
                    case PaneEdge.Leading: _rows[fr].Insert(fc + 1, fresh); break;
                    case PaneEdge.Trailing: _rows[fr].Insert(fc, fresh); break;
                    case PaneEdge.Top: _rows.Insert(fr + 1, [fresh]); break;
                    case PaneEdge.Bottom: _rows.Insert(fr, [fresh]); break;
                }
                Active = fresh.Id;
                return;
            }
            if (where == PaneEdge.Replace)
            {
                var old = Panes.FirstOrDefault(p => p.Id == target)?.Item;
                Remove(from.Id);
                Set(target, item, old);
                return;
            }
            Remove(from.Id);
        }
        if (Position(target) is not var (r, c)) return;
        var pane = new Pane(Guid.NewGuid(), item);
        switch (where)
        {
            case PaneEdge.Replace:
                Set(target, item);
                return;
            case PaneEdge.Leading: _rows[r].Insert(c, pane); break;
            case PaneEdge.Trailing: _rows[r].Insert(c + 1, pane); break;
            case PaneEdge.Top: _rows.Insert(r, [pane]); break;
            case PaneEdge.Bottom: _rows.Insert(r + 1, [pane]); break;
        }
        Active = target;
    }

    /// <summary>Opens a session beside or below the main pane, which stays the main one.</summary>
    public void Open(string item, PaneEdge where) => Drop(item, Active, where);

    /// <summary>Closes a pane; what it showed goes on in the list.</summary>
    public void Close(Guid id)
    {
        if (!IsSplit) return;
        var item = Panes.FirstOrDefault(p => p.Id == id)?.Item;
        Remove(id);
        if (item is not null) Leave(item);
    }

    /// <summary>A session that is gone (deleted, archived, never saved) leaves its pane.</summary>
    public void Forget(string item)
    {
        if (PaneShowing(item) is not { } p) return;
        if (IsSplit) Remove(p.Id);
        else Replace(p.Id, null);
    }

    public void Prune(Func<string, bool> valid)
    {
        foreach (var p in Panes)
            if (p.Item is { } item && !valid(item)) Forget(item);
    }

    /// <summary>The layout to keep: rows of items ("" for none).</summary>
    public IReadOnlyList<IReadOnlyList<string>> Saved => _rows.Select(r => (IReadOnlyList<string>)r.Select(p => p.Item ?? "").ToList()).ToList();

    private void Set(Guid id, string? item, string? leaving = null)
    {
        var was = leaving ?? Panes.FirstOrDefault(p => p.Id == id)?.Item;
        Replace(id, item);
        Active = id;
        if (was is not null && was != item) Leave(was);
    }

    private void Replace(Guid id, string? item)
    {
        if (Position(id) is not var (r, c)) return;
        _rows[r][c] = _rows[r][c] with { Item = item };
    }

    private void Remove(Guid id)
    {
        if (Position(id) is not var (r, c)) return;
        _rows[r].RemoveAt(c);
        if (_rows[r].Count == 0) _rows.RemoveAt(r);
        if (_rows.Count == 0) _rows = [[new Pane(Guid.NewGuid(), null)]];
        if (Panes.All(p => p.Id != Active)) Active = Panes[0].Id;
    }

    private (int, int)? Position(Guid id)
    {
        for (var r = 0; r < _rows.Count; r++)
        {
            var c = _rows[r].FindIndex(p => p.Id == id);
            if (c >= 0) return (r, c);
        }
        return null;
    }

    private void Leave(string item)
    {
        if (PaneShowing(item) is null) Left?.Invoke(item);
    }
}
