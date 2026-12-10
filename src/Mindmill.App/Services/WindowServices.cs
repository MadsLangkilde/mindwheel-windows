using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Mindmill.Platform.Windows;
using Mindmill.ViewModels.Infrastructure;

namespace Mindmill.App.Services;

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
            Title = detail is null ? "Mindmill" : question,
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
