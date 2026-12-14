using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using MindWheel.Platform.Windows;
using MindWheel.ViewModels.Infrastructure;

namespace MindWheel.App.Services;

public sealed class WinUiDispatcher(DispatcherQueue queue) : IUiDispatcher
{
    public void Post(Action action)
    {
        if (queue.HasThreadAccess) action();
        else queue.TryEnqueue(() => action());
    }
}

public sealed class WindowHost(Window window) : IWindowHost
{
    public IntPtr WindowHandle => WinRT.Interop.WindowNative.GetWindowHandle(window);

    public Task<T> RunOnUiAsync<T>(Func<Task<T>> work)
    {
        if (window.DispatcherQueue.HasThreadAccess) return work();
        var tcs = new TaskCompletionSource<T>();
        window.DispatcherQueue.TryEnqueue(async () =>
        {
            try
            {
                tcs.SetResult(await work());
            }
            catch (Exception e)
            {
                tcs.SetException(e);
            }
        });
        return tcs.Task;
    }
}

/// <summary>Questions as content dialogs (modal, in the window), folders with the Windows picker.</summary>
public sealed class ContentDialogs(Window window) : IDialogs
{
    private readonly WindowHost _host = new(window);

    public Task<bool> ConfirmAsync(string question, string confirm = "Yes", string cancel = "Cancel", string? detail = null) => _host.RunOnUiAsync(async () =>
    {
        var dialog = new ContentDialog
        {
            XamlRoot = window.Content.XamlRoot,
            Title = detail is null ? "MindWheel" : question,
            Content = new TextBlock { Text = detail ?? question, TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = confirm,
            CloseButtonText = cancel,
            DefaultButton = ContentDialogButton.Close,
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    });

    public Task<string?> PickFolderAsync(string title) => _host.RunOnUiAsync(async () =>
    {
        var picker = new Windows.Storage.Pickers.FolderPicker { CommitButtonText = "Choose" };
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, _host.WindowHandle);
        var folder = await picker.PickSingleFolderAsync();
        return folder?.Path;
    });

    public Task<string?> PromptAsync(string title, string label, string initial = "", bool multiline = false) => _host.RunOnUiAsync(async () =>
    {
        var box = new TextBox { Header = label, Text = initial, AcceptsReturn = multiline, TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap, MinHeight = multiline ? 96 : 0 };
        var dialog = new ContentDialog
        {
            XamlRoot = window.Content.XamlRoot,
            Title = title,
            Content = box,
            PrimaryButtonText = "OK",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary ? box.Text : null;
    });
}

/// <summary>Opens a command in a new Windows Terminal tab window, or a console window where Windows Terminal isn't installed.</summary>
public sealed class WindowsTerminal : ITerminal
{
    public void Run(string command, string? directory = null)
    {
        var dir = string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory)
            ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
            : directory;
        try
        {
            var wt = new System.Diagnostics.ProcessStartInfo("wt.exe") { UseShellExecute = false, WorkingDirectory = dir };
            foreach (var a in new[] { "-w", "new", "-d", dir, "cmd", "/k", command }) wt.ArgumentList.Add(a);
            System.Diagnostics.Process.Start(wt)?.Dispose();
        }
        catch (System.ComponentModel.Win32Exception)
        {
            var cmd = new System.Diagnostics.ProcessStartInfo("cmd.exe") { UseShellExecute = true, WorkingDirectory = dir };
            cmd.ArgumentList.Add("/k");
            cmd.ArgumentList.Add(command);
            System.Diagnostics.Process.Start(cmd)?.Dispose();
        }
    }
}
