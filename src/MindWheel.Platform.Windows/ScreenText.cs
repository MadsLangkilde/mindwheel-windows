using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using MindWheel.Client.Platform;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace MindWheel.Platform.Windows;

/// <summary>
/// The text on the screen, for the meeting companion: a GDI copy of each chosen display read by <c>Windows.Media.Ocr</c>.
/// <c>display</c>: missing or "all" (every display, primary first, separated by a blank line), "primary", or "1"…"n".
/// </summary>
internal static partial class ScreenText
{
    public static async Task<string> ReadAsync(string? display)
    {
        var engine = OcrEngine.TryCreateFromUserProfileLanguages()
            ?? throw new PlatformUnavailableException("Windows has no text recognition for your languages. Add one in Settings → Time & language → Language.");
        var monitors = Monitors();
        var texts = new List<string>();
        foreach (var i in DisplaySelection.Parse(display).Indexes(monitors.Count))
        {
            using var bitmap = Capture(monitors[i]);
            var result = await engine.RecognizeAsync(bitmap);
            texts.Add(string.Join("\n", result.Lines.Select(l => l.Text)));
        }
        return string.Join("\n\n", texts);
    }

    /// <summary>Every display's rectangle on the virtual screen, the primary first.</summary>
    private static List<RECT> Monitors()
    {
        var found = new List<(RECT Rect, bool Primary)>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr monitor, IntPtr dc, ref RECT rect, IntPtr data) =>
        {
            var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            var primary = GetMonitorInfo(monitor, ref info) && (info.dwFlags & 1) != 0;
            found.Add((primary ? info.rcMonitor : rect, primary));
            return true;
        }, IntPtr.Zero);
        if (found.Count == 0) found.Add((new RECT { Right = GetSystemMetrics(0), Bottom = GetSystemMetrics(1) }, true));
        return found.OrderByDescending(m => m.Primary).Select(m => m.Rect).ToList();
    }

    private static SoftwareBitmap Capture(RECT area)
    {
        var width = area.Right - area.Left;
        var height = area.Bottom - area.Top;
        var scale = Math.Min(1.0, OcrEngine.MaxImageDimension / (double)Math.Max(width, height));
        var w = (int)(width * scale);
        var h = (int)(height * scale);
        var screen = GetDC(IntPtr.Zero);
        var memory = CreateCompatibleDC(screen);
        var bmp = CreateCompatibleBitmap(screen, w, h);
        var old = SelectObject(memory, bmp);
        try
        {
            SetStretchBltMode(memory, 4);
            if (!StretchBlt(memory, 0, 0, w, h, screen, area.Left, area.Top, width, height, 0x00CC0020))
                throw new PlatformUnavailableException("Couldn't copy the screen.");
            var info = new BITMAPINFOHEADER { biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(), biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 };
            var pixels = new byte[w * h * 4];
            if (GetDIBits(memory, bmp, 0, (uint)h, pixels, ref info, 0) == 0) throw new PlatformUnavailableException("Couldn't read the screen copy.");
            return SoftwareBitmap.CreateCopyFromBuffer(pixels.AsBuffer(), BitmapPixelFormat.Bgra8, w, h, BitmapAlphaMode.Premultiplied);
        }
        finally
        {
            SelectObject(memory, old);
            DeleteObject(bmp);
            DeleteDC(memory);
            ReleaseDC(IntPtr.Zero, screen);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    private delegate bool MonitorEnumProc(IntPtr monitor, IntPtr dc, ref RECT rect, IntPtr data);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorEnumProc callback, IntPtr data);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [LibraryImport("user32.dll")] private static partial int GetSystemMetrics(int index);
    [LibraryImport("user32.dll")] private static partial IntPtr GetDC(IntPtr hwnd);
    [LibraryImport("user32.dll")] private static partial int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [LibraryImport("gdi32.dll")] private static partial IntPtr CreateCompatibleDC(IntPtr dc);
    [LibraryImport("gdi32.dll")] private static partial IntPtr CreateCompatibleBitmap(IntPtr dc, int w, int h);
    [LibraryImport("gdi32.dll")] private static partial IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [LibraryImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DeleteObject(IntPtr obj);
    [LibraryImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DeleteDC(IntPtr dc);
    [LibraryImport("gdi32.dll")] private static partial int SetStretchBltMode(IntPtr dc, int mode);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool StretchBlt(IntPtr dest, int x, int y, int w, int h, IntPtr src, int sx, int sy, int sw, int sh, uint rop);

    [DllImport("gdi32.dll")]
    private static extern int GetDIBits(IntPtr dc, IntPtr bmp, uint start, uint lines, [Out] byte[] bits, ref BITMAPINFOHEADER info, uint usage);
}
