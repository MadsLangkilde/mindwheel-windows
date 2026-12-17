using System.Collections.ObjectModel;
using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MindWheel.Client.Actions;
using MindWheel.Client.Api;
using MindWheel.Client.Protocol;
using MindWheel.Client.Rpc;

namespace MindWheel.ViewModels.Infrastructure;

/// <summary>Runs work on the UI thread. The WinUI shell posts to its DispatcherQueue; tests run inline.</summary>
public interface IUiDispatcher
{
    void Post(Action action);
}

public sealed class InlineDispatcher : IUiDispatcher
{
    public void Post(Action action) => action();
}

/// <summary>Questions only the user can answer. Dialogs are modal content dialogs, never toasts over content.</summary>
public interface IDialogs
{
    Task<bool> ConfirmAsync(string question, string confirm = "Yes", string cancel = "Cancel", string? detail = null);
    Task<string?> PickFolderAsync(string title);
    Task<string?> PromptAsync(string title, string label, string initial = "", bool multiline = false);
}

/// <summary>Where a page sends the user next.</summary>
public interface INavigator
{
    void OpenSection(string sectionId);
    void OpenEntry(string id);
    void OpenSession(string id);
    void OpenFactoryEditor(string? id);
    /// <summary>The New Tasks form (<c>work.create</c>), with a factory to queue them in already picked.</summary>
    void OpenNewTasks(string? factoryId = null);
    /// <summary>Back to the screen the user came from (a list, a factory's board), as it was.</summary>
    void GoBack();
    void OpenProjectsEditor(string? projectId);
    void OpenMeeting(string? meetingId);
    void OpenWorkItem(int id);
    void OpenUrl(string url);
    /// <summary>A preview page in a window of its own, every file fetched with <c>preview.get</c> (option previews, test previews).</summary>
    void OpenPreview(string delivery, string path, string title);
    /// <summary>A diagram (Mermaid source) larger, in a window of its own to zoom and move around.</summary>
    void OpenDiagram(string source, string title);
    /// <summary>A page a reply asks to see, in the app's own browser where the user can sign in, with Share with MindWheel (<c>session.capture</c>).</summary>
    void OpenCapture(string session, string url);
}

/// <summary>
/// Where voice API keys go: generic credentials in the Windows Credential Manager, target
/// <c>MindWheel/voice-api/&lt;provider&gt;</c>, UTF-8, user name <c>MindWheel</c>, persisted on the machine
/// (engine-host.md, Secrets). The shell writes and deletes them itself so a key never crosses the socket; it only
/// checks whether one exists. The engine reads it when a conversation starts. <c>name</c> is the whole target.
/// </summary>
public interface ISecretStore
{
    void Write(string name, string secret);
    bool Exists(string name);
    void Delete(string name);
}

/// <summary>What the desktop settings change on this PC itself: the sign-in start entry, closing to the notification area, toasts.</summary>
public interface IDesktopIntegration
{
    void Apply(bool keepWorkingInBackground, bool startAtLogin, bool toasts);

    /// <summary>Settings → Notifications' "only when MindWheel isn't in front": the engine on Windows can't tell, so the shell holds toasts back while its window is in front.</summary>
    void NotificationRulesChanged(bool onlyInBackground) { }

    /// <summary>"Send a Test Notification": the next toast shows even while the window is in front.</summary>
    void ExpectTestNotification() { }
}

/// <summary>Runs a command in a terminal window of its own, where the user can type to it.</summary>
public interface ITerminal
{
    /// <summary>Opens a new terminal window in <paramref name="directory"/> (the user's folder when null) running <paramref name="command"/>.</summary>
    void Run(string command, string? directory = null);
}

/// <summary>Everything a page view model needs, made once by the shell.</summary>
public sealed class AppServices
{
    public AppServices(IRpc rpc, IEventSource events, IUiDispatcher ui, IDialogs dialogs, INavigator navigator, TimeProvider? time = null,
        IBinaryChannel? frames = null, ISecretStore? secrets = null, MindWheel.Client.Platform.MicrophoneOwner? microphone = null)
    {
        Microphone = microphone ?? new MindWheel.Client.Platform.MicrophoneOwner();
        Rpc = rpc;
        Frames = frames;
        Secrets = secrets;
        Events = events;
        Ui = ui;
        Dialogs = dialogs;
        Navigator = navigator;
        Time = time ?? TimeProvider.System;
        Api = new MindWheelApi(rpc, new ActionRunner(rpc, q => dialogs.ConfirmAsync(q)));
    }

    public IRpc Rpc { get; }
    public IBinaryChannel? Frames { get; }
    public ISecretStore? Secrets { get; }

    /// <summary>Shared with the platform dispatcher: while the Voice screen talks, the engine can't start speech.</summary>
    public MindWheel.Client.Platform.MicrophoneOwner Microphone { get; }

    /// <summary>Set by the Windows app; null in tests and on other platforms.</summary>
    public IDesktopIntegration? Desktop { get; set; }
    /// <summary>Set by the Windows app; null in tests and on other platforms.</summary>
    public ITerminal? Terminal { get; set; }
    /// <summary>Panel places and sizes. The Windows app sets a file of its own; otherwise kept while the app runs.</summary>
    public ILayoutStore Layout { get; set; } = new MemoryLayoutStore();
    public MindWheelApi Api { get; }
    public IEventSource Events { get; }
    public IUiDispatcher Ui { get; }
    public IDialogs Dialogs { get; }
    public INavigator Navigator { get; }
    public TimeProvider Time { get; }
    public NoticeBarViewModel Notices { get; } = new();

    /// <summary>The last data each screen showed, so a screen opened again shows it at once while it refreshes.</summary>
    public PageMemory Memory { get; } = new();

    /// <summary>Claude's usage and a limit that holds, for every screen (<c>usage.get</c>, <c>usage.changed</c>).</summary>
    public UsageState Usage { get; } = new();

    /// <summary>The last <c>hello</c>: features, instance.</summary>
    public MindWheel.Client.Protocol.HelloInfo? Hello { get; set; }

    public bool Has(string feature) => Hello?.Has(feature) == true;

    /// <summary>The scope the window works in; the shell keeps it current.</summary>
    public string? Scope { get; set; }

    public string Brain { get; set; } = "Claude";

    /// <summary>The knowledge base's sections, from <c>hello</c>.</summary>
    public IReadOnlyList<string> KbSections { get; set; } = [];
}

public enum NoticeKind { Info, Success, Problem }

/// <summary>
/// The one place for messages: a bar in the layout above the page (never a toast or overlay). Shows the latest; the
/// user dismisses it, and info goes away by itself on the next navigation.
/// </summary>
public sealed partial class NoticeBarViewModel : ObservableObject
{
    [ObservableProperty] private string? _text;
    [ObservableProperty] private NoticeKind _kind;
    [ObservableProperty] private string? _actionTitle;
    private Action? _action;

    public bool IsVisible => !string.IsNullOrWhiteSpace(Text);

    partial void OnTextChanged(string? value) => OnPropertyChanged(nameof(IsVisible));

    public void Show(string text, NoticeKind kind = NoticeKind.Info, string? actionTitle = null, Action? action = null)
    {
        Kind = kind;
        ActionTitle = actionTitle;
        _action = action;
        Text = text;
    }

    public void Problem(Exception e) => Show(e.UserMessage(), NoticeKind.Problem);

    [RelayCommand]
    public void Dismiss()
    {
        Text = null;
        ActionTitle = null;
        _action = null;
    }

    [RelayCommand]
    private void RunAction()
    {
        var a = _action;
        Dismiss();
        a?.Invoke();
    }

    /// <summary>On navigation: info and success notices go, problems stay until dismissed.</summary>
    public void PageChanged()
    {
        if (Kind != NoticeKind.Problem) Dismiss();
    }
}

/// <summary>
/// A screen's view model. Loads on <see cref="LoadAsync"/>, reloads on its events, shows failures in its own error
/// line (top of the page) and outcomes in the notice bar. Lists start empty and top-aligned with
/// <see cref="EmptyText"/>.
/// </summary>
public abstract partial class PageViewModel : ObservableObject, IDisposable
{
    private readonly List<IDisposable> _subscriptions = [];
    private int _loads;

    protected PageViewModel(AppServices services, string title)
    {
        Services = services;
        _title = title;
    }

    protected AppServices Services { get; }
    protected MindWheelApi Api => Services.Api;
    protected string? Scope => Services.Scope;

    [ObservableProperty] private string _title;
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private string? _error;
    [ObservableProperty] private bool _hasLoaded;

    /// <summary>The page shows what it showed last time (<see cref="AppServices.Memory"/>) while it loads again.</summary>
    protected void ShowRemembered()
    {
        HasLoaded = true;
        OnPropertyChanged(nameof(IsEmpty));
    }

    public virtual string EmptyText => "Nothing here yet.";
    public virtual bool IsEmpty => false;

    [RelayCommand]
    public async Task LoadAsync()
    {
        var n = Interlocked.Increment(ref _loads);
        IsLoading = true;
        try
        {
            await LoadCoreAsync();
            if (n == _loads) Error = null;
        }
        catch (Exception e)
        {
            if (n == _loads) Error = e.UserMessage();
        }
        finally
        {
            if (n == _loads)
            {
                IsLoading = false;
                HasLoaded = true;
                OnPropertyChanged(nameof(IsEmpty));
            }
        }
    }

    protected abstract Task LoadCoreAsync();

    /// <summary>Reloads on an event, on the UI thread.</summary>
    protected void ReloadOn(params string[] patterns)
    {
        foreach (var p in patterns) _subscriptions.Add(Services.Events.Subscribe(p, ev => Services.Ui.Post(() => _ = LoadAsync())));
    }

    protected void On(string pattern, Action<RemoteEvent> handler) =>
        _subscriptions.Add(Services.Events.Subscribe(pattern, e => Services.Ui.Post(() => handler(e))));

    /// <summary>Runs an action; says what happened in the notice bar and reloads when it changed something.</summary>
    protected async Task<ActionOutcome?> RunActionAsync(string name, JsonObject? p = null, bool reload = true, bool announce = true)
    {
        try
        {
            var outcome = await Api.RunAsync(name, p);
            switch (outcome.Status)
            {
                case ActionStatus.Done:
                    if (announce && !string.IsNullOrWhiteSpace(outcome.Speech)) Services.Notices.Show(outcome.Speech, NoticeKind.Success);
                    if (reload) await LoadAsync();
                    break;
                case ActionStatus.Failed:
                    Services.Notices.Show(string.IsNullOrWhiteSpace(outcome.Speech) ? "That didn't work." : outcome.Speech, NoticeKind.Problem);
                    break;
            }
            return outcome;
        }
        catch (Exception e)
        {
            Services.Notices.Problem(e);
            return null;
        }
    }

    protected async Task<bool> Try(Func<Task> work, string? success = null)
    {
        try
        {
            await work();
            if (success is not null) Services.Notices.Show(success, NoticeKind.Success);
            return true;
        }
        catch (Exception e)
        {
            Services.Notices.Problem(e);
            return false;
        }
    }

    protected static void Replace<T>(ObservableCollection<T> target, IEnumerable<T> items)
    {
        target.Clear();
        foreach (var i in items) target.Add(i);
    }

    public virtual void Dispose()
    {
        foreach (var s in _subscriptions) s.Dispose();
        _subscriptions.Clear();
        GC.SuppressFinalize(this);
    }
}
