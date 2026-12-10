using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using Mindmill.Client.Api;
using Mindmill.Client.Structure;

namespace Mindmill.App.Views;

/// <summary>
/// Windows of their own for things to look at: a session's previews (the options it offers, as pages the engine
/// serves through <c>preview.get</c>) and an architecture diagram, larger, to zoom and move around.
/// </summary>
public static class WebWindows
{
    private const string PreviewHost = "preview.mindmill.invalid";

    /// <summary>A delivery's pages: every request under the preview host is answered from <c>preview.get</c>.</summary>
    public static void OpenPreview(MindmillApi api, string delivery, string path, string title)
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

    private static (Window Window, WebView2 Web) Create(string title, int width, int height)
    {
        var web = new WebView2 { HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch };
        var window = new Window { Title = title, Content = web };
        window.AppWindow.Resize(new Windows.Graphics.SizeInt32(width, height));
        var icon = Path.Combine(AppContext.BaseDirectory, "Assets", "Mindmill.ico");
        if (File.Exists(icon)) window.AppWindow.SetIcon(icon);
        window.Closed += (_, _) => web.Close();
        return (window, web);
    }
}
