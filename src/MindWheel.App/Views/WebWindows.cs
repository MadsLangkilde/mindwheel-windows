using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using MindWheel.Client.Api;
using MindWheel.Client.Protocol;
using MindWheel.Client.Structure;
using MindWheel.ViewModels.Infrastructure;

namespace MindWheel.App.Views;

/// <summary>
/// Windows of their own for things to look at: a session's previews (the options it offers, as pages the engine
/// serves through <c>preview.get</c>) and an architecture diagram, larger, to zoom and move around.
/// </summary>
public static class WebWindows
{
    private const string PreviewHost = "preview.mindwheel.invalid";

    /// <summary>A delivery's pages: every request under the preview host is answered from <c>preview.get</c>.</summary>
    public static void OpenPreview(MindWheelApi api, string delivery, string path, string title)
    {
        var (window, web) = Create(title, 1100, 800);
        web.CoreWebView2Initialized += (_, _) =>
        {
            var core = web.CoreWebView2;
            core.AddWebResourceRequestedFilter($"https://{PreviewHost}/*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += async (_, e) =>
            {
                var deferral = e.GetDeferral();
                try
                {
                    var requested = Uri.UnescapeDataString(new Uri(e.Request.Uri).AbsolutePath.TrimStart('/'));
                    var (mime, bytes) = await api.PreviewAsync(delivery, requested.Length == 0 ? "index.html" : requested);
                    var stream = new MemoryStream(bytes).AsRandomAccessStream();
                    e.Response = core.Environment.CreateWebResourceResponse(stream, 200, "OK", $"Content-Type: {mime}");
                }
                catch (Exception ex)
                {
                    e.Response = core.Environment.CreateWebResourceResponse(null, 404, "Not Found", "");
                    App.Shell?.Notices.Problem(ex);
                }
                finally
                {
                    deferral.Complete();
                }
            };
            core.Navigate($"https://{PreviewHost}/{Uri.EscapeDataString(path).Replace("%2F", "/")}");
        };
        _ = web.EnsureCoreWebView2Async();
        window.Activate();
    }

    /// <summary>A Mermaid diagram drawn by the same page the Mac uses, in the app's light or dark look.</summary>
    public static void OpenDiagram(string source, string title, bool dark)
    {
        var (window, web) = Create(title, 1000, 760);
        web.CoreWebView2Initialized += (_, _) => web.NavigateToString(DiagramViewer.Page(source, dark ? "dark" : "light"));
        _ = web.EnsureCoreWebView2Async();
        window.Activate();
    }

    /// <summary>
    /// A page a reply's capture block asks for, in the app's own browser where the user can sign in. Share with
    /// MindWheel sends the page's title and visible text to the session (<c>session.capture</c>); the bar above the
    /// page says what happened.
    /// </summary>
    public static void OpenCapture(MindWheelApi api, string session, string url)
    {
        var web = new WebView2 { HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch };
        var share = new Button { Content = "Share with MindWheel", IsEnabled = false };
        if (Application.Current.Resources.TryGetValue("AccentButtonStyle", out var accent)) share.Style = accent as Style;
        var status = new TextBlock
        {
            Text = "Sign in if the page asks, then share what it shows.",
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var bar = new MindWheel.App.Controls.WrapPanel { Margin = new Thickness(12, 8, 12, 8) };
        bar.Children.Add(share);
        bar.Children.Add(status);
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(web, 1);
        root.Children.Add(bar);
        root.Children.Add(web);
        var (window, _) = Create(url, 1100, 820, root, web);

        share.Click += async (_, _) =>
        {
            if (web.CoreWebView2 is not { } core) return;
            share.IsEnabled = false;
            status.Text = "Sharing…";
            try
            {
                var title = ScriptText(await core.ExecuteScriptAsync("document.title")).Trim();
                var text = ScriptText(await core.ExecuteScriptAsync("document.body ? document.body.innerText : ''"));
                if (text.Trim().Length == 0)
                {
                    status.Text = "The page shows no text yet. Wait for it to load, then share it again.";
                    return;
                }
                var page = core.Source is { Length: > 0 } source ? source : url;
                var words = await api.SessionCaptureAsync(session, page, title, text);
                var name = title.Length > 0 ? title : Uri.TryCreate(page, UriKind.Absolute, out var u) && u.Host.Length > 0 ? u.Host : "the page";
                status.Text = $"Shared “{name}” ({words} words).";
                App.Shell?.Notices.Show($"Shared “{name}” with {App.Shell?.Services.Brain ?? "Claude"}.", NoticeKind.Success);
            }
            catch (RemoteException ex) when (ex.IsUnknownMethod)
            {
                status.Text = "This MindWheel can't take pages yet.";
            }
            catch (Exception ex)
            {
                status.Text = "Couldn't share the page: " + ex.UserMessage();
            }
            finally
            {
                share.IsEnabled = true;
            }
        };
        web.CoreWebView2Initialized += (_, _) =>
        {
            var core = web.CoreWebView2;
            core.DocumentTitleChanged += (_, _) => window.Title = core.DocumentTitle is { Length: > 0 } t ? t : url;
            core.NavigationCompleted += (_, _) => share.IsEnabled = true;
            core.Navigate(url);
        };
        _ = web.EnsureCoreWebView2Async();
        window.Activate();
    }

    /// <summary>The string an ExecuteScriptAsync result holds (it comes JSON-encoded); empty for anything else.</summary>
    private static string ScriptText(string json)
    {
        try
        {
            return System.Text.Json.JsonSerializer.Deserialize<string>(json) ?? "";
        }
        catch (System.Text.Json.JsonException)
        {
            return "";
        }
    }

    private static (Window Window, WebView2 Web) Create(string title, int width, int height)
    {
        var web = new WebView2 { HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch };
        return Create(title, width, height, web, web);
    }

    private static (Window Window, WebView2 Web) Create(string title, int width, int height, UIElement content, WebView2 web)
    {
        var window = new Window { Title = title, Content = content };
        window.AppWindow.Resize(new Windows.Graphics.SizeInt32(width, height));
        var icon = Path.Combine(AppContext.BaseDirectory, "Assets", "MindWheel.ico");
        if (File.Exists(icon)) window.AppWindow.SetIcon(icon);
        window.Closed += (_, _) => web.Close();
        return (window, web);
    }
}
