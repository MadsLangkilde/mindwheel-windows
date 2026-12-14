using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MindWheel.Client.Protocol;
using MindWheel.Client.Structure;
using MindWheel.ViewModels.Infrastructure;

namespace MindWheel.ViewModels.Sessions;

/// <summary>One pane: a session's chat, or nothing (the start page).</summary>
public sealed partial class PaneItemViewModel(SessionPanesViewModel owner, Guid id, ChatViewModel? chat) : ObservableObject
{
    public Guid Id { get; } = id;
    public ChatViewModel? Chat { get; } = chat;
    public bool IsEmpty => Chat is null;
    public bool CanClose => owner.IsSplit;
    public const string CloseTooltip = "Close this pane. A session goes on; find it in the list.";

    [ObservableProperty] private bool _isActive;
    /// <summary>Set for a moment when the list picks what this pane already shows, so it can be found.</summary>
    [ObservableProperty] private bool _isPulsing;

    [RelayCommand] private void Activate() => owner.Activate(this);
    [RelayCommand] private void Close() => owner.Close(this);
}

public sealed class PaneRowViewModel(IReadOnlyList<PaneItemViewModel> panes)
{
    public IReadOnlyList<PaneItemViewModel> Panes { get; } = panes;
}

/// <summary>
/// The panes a session list shows its sessions in (KBCore-free port of the Mac's PaneLayout): rows top to bottom,
/// panes side by side in a row. The list's pick goes to the main pane; a session already on show pulses there.
/// </summary>
public sealed class SessionPanesViewModel : ObservableObject, IDisposable
{
    private readonly AppServices _services;
    private readonly Action<ChatViewModel?, string?> _activeChanged;
    private readonly Dictionary<string, ChatViewModel> _chats = [];
    private readonly Dictionary<string, SessionInfo> _sessions = [];
    private readonly Func<string, string?>? _titleOf;

    public SessionPanesViewModel(AppServices services, Action<ChatViewModel?, string?> activeChanged, PaneLayout? layout = null, Func<string, string?>? titleOf = null)
    {
        _services = services;
        _activeChanged = activeChanged;
        _titleOf = titleOf;
        Layout = layout ?? new PaneLayout();
    }

    public PaneLayout Layout { get; }
    public ObservableCollection<PaneRowViewModel> Rows { get; } = [];
    /// <summary>Every pane in order, for one layout that places them by <see cref="RowCounts"/>.</summary>
    public ObservableCollection<PaneItemViewModel> All { get; } = [];
    public IReadOnlyList<int> RowCounts => Rows.Select(r => r.Panes.Count).ToList();
    public bool IsSplit => Layout.IsSplit;
    public ChatViewModel? ActiveChat => Layout.ActiveItem is { } id && _chats.TryGetValue(id, out var c) ? c : null;

    /// <summary>The list picked a session (or nothing).</summary>
    public void Picked(SessionInfo? s)
    {
        if (s is not null) _sessions[s.Id] = s;
        Layout.Picked(s?.Id);
        Rebuild();
    }

    public void Open(SessionInfo s, PaneEdge where)
    {
        _sessions[s.Id] = s;
        Layout.Open(s.Id, where);
        Rebuild();
    }

    public void Activate(PaneItemViewModel pane)
    {
        if (!Layout.Activate(pane.Id)) return;
        Rebuild();
    }

    public void Close(PaneItemViewModel pane)
    {
        Layout.Close(pane.Id);
        Rebuild();
    }

    /// <summary>A session that is gone (deleted, archived) leaves its pane.</summary>
    public void Forget(string id)
    {
        Layout.Forget(id);
        Rebuild();
    }

    private void Rebuild()
    {
        var shown = Layout.Panes.Select(p => p.Item).OfType<string>().ToHashSet();
        foreach (var gone in _chats.Keys.Where(k => !shown.Contains(k)).ToList())
        {
            _chats[gone].Dispose();
            _chats.Remove(gone);
        }
        var rows = Layout.Rows.Select(r => new PaneRowViewModel(r.Select(p => new PaneItemViewModel(this, p.Id, ChatFor(p.Item))
        {
            IsActive = Layout.IsSplit && p.Id == Layout.Active,
            IsPulsing = p.Item is not null && p.Item == Layout.Pulse,
        }).ToList())).ToList();
        Rows.Clear();
        foreach (var r in rows) Rows.Add(r);
        All.Clear();
        foreach (var p in rows.SelectMany(r => r.Panes)) All.Add(p);
        OnPropertyChanged(nameof(RowCounts));
        OnPropertyChanged(nameof(IsSplit));
        OnPropertyChanged(nameof(ActiveChat));
        _activeChanged(ActiveChat, Layout.ActiveItem);
    }

    private ChatViewModel? ChatFor(string? id)
    {
        if (id is null) return null;
        if (_chats.TryGetValue(id, out var c)) return c;
        var s = _sessions.GetValueOrDefault(id);
        c = new ChatViewModel(_services, id, s?.Title ?? "Session", s?.Space ?? "plan") { SessionTitle = _titleOf };
        _chats[id] = c;
        _ = c.LoadAsync();
        return c;
    }

    public void Dispose()
    {
        foreach (var c in _chats.Values) c.Dispose();
        _chats.Clear();
    }
}
