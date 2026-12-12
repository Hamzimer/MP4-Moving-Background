using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Controls;
using System.Windows.Interop;
using Media = System.Windows.Media;

internal sealed class WallpaperSurface : IDisposable
{
    private readonly IntPtr parent;
    private readonly HwndSource host;
    private readonly MediaElement video;
    private bool playing;
    private bool disposed;

    internal string Path { get; }
    internal Rectangle Bounds { get; }
    internal bool IsAlive { get { return !host.IsDisposed && IsWindow(parent) && IsWindow(host.Handle); } }

    internal WallpaperSurface(IntPtr parent, Rectangle bounds, string path, Action onFailure)
    {
        this.parent = parent;
        Path = path;
        Bounds = bounds;
        var corner = new PointNative { X = bounds.X, Y = bounds.Y };
        ScreenToClient(parent, ref corner);
        host = new HwndSource(new HwndSourceParameters(Wallpaper.Name + " Wallpaper") {
            ParentWindow = parent, WindowStyle = 0x50000000, ExtendedWindowStyle = 0x08000020,
            PositionX = corner.X, PositionY = corner.Y, Width = bounds.Width, Height = bounds.Height
        });
        host.CompositionTarget.BackgroundColor = Media.Colors.Black;
        video = new MediaElement {
            LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Close,
            IsMuted = true, Stretch = Media.Stretch.UniformToFill, Source = new Uri(path)
        };
        video.MediaEnded += (sender, args) => {
            video.Position = TimeSpan.Zero;
            if (playing) video.Play();
        };
        video.MediaFailed += (sender, args) => video.Dispatcher.BeginInvoke(new Action(() => {
            if (!disposed) onFailure();
        }));
        host.RootVisual = video;
    }

    internal void SetPlaying(bool shouldPlay)
    {
        if (playing == shouldPlay) return;
        if (shouldPlay) video.Play();
        else video.Pause();
        playing = shouldPlay;
    }

    public void Dispose()
    {
        disposed = true;
        video.Close();
        host.Dispose();
    }

    internal static bool IsDesktopForeground()
    {
        var foreground = GetForegroundWindow();
        var name = new StringBuilder(64);
        GetClassName(foreground, name, name.Capacity);
        string active = name.ToString();
        return foreground == IntPtr.Zero || active == "Progman" || active == "WorkerW" || active == "SHELLDLL_DefView";
    }

    internal static IntPtr FindDesktop()
    {
        IntPtr progman = FindWindow("Progman", null);
        if (progman == IntPtr.Zero) return IntPtr.Zero;
        SendMessageTimeout(progman, 0x052C, new IntPtr(0xD), new IntPtr(1), 2, 500, out _);

        // Explorer uses a WorkerW child on recent versions and a sibling on older versions.
        IntPtr child = FindWindowEx(progman, IntPtr.Zero, "WorkerW", null);
        if (child != IntPtr.Zero) return child;
        IntPtr worker = IntPtr.Zero;
        EnumWindows((window, parameter) => {
            if (FindWindowEx(window, IntPtr.Zero, "SHELLDLL_DefView", null) == IntPtr.Zero)
                return true;
            worker = FindWindowEx(IntPtr.Zero, window, "WorkerW", null);
            return worker == IntPtr.Zero;
        }, IntPtr.Zero);
        return worker;
    }

    private struct PointNative { public int X, Y; }
    private delegate bool EnumCallback(IntPtr window, IntPtr parameter);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string cls, string text);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string text);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumCallback callback, IntPtr parameter);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder name, int count);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern bool ScreenToClient(IntPtr window, ref PointNative point);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr w, IntPtr l, uint flags, uint timeout, out IntPtr result);
}
