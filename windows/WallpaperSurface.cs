using System;
using System.Drawing;
using System.Collections.Generic;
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

    internal bool IsMediaReady { get; private set; }
    internal string Path { get; }
    internal Rectangle Bounds { get; }
    internal bool IsAlive { get { return !host.IsDisposed && IsWindow(parent) && IsWindow(host.Handle); } }

    internal WallpaperSurface(IntPtr parent, IntPtr iconLayer, Rectangle bounds, string path, Action onFailure)
    {
        this.parent = parent;
        Path = path;
        Bounds = bounds;
        var corner = new PointNative { X = bounds.X, Y = bounds.Y };
        ScreenToClient(parent, ref corner);
        host = new HwndSource(new HwndSourceParameters(Wallpaper.Name + " Wallpaper") {
            ParentWindow = parent, WindowStyle = 0x40000000, ExtendedWindowStyle = 0x08000020,
            UsesPerPixelTransparency = iconLayer != IntPtr.Zero,
            PositionX = corner.X, PositionY = corner.Y, Width = bounds.Width, Height = bounds.Height
        });

        video = new MediaElement {
            LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Close,
            IsMuted = true, Stretch = Media.Stretch.UniformToFill, Source = new Uri(path)
        };
        video.MediaOpened += (sender, args) => IsMediaReady = true;
        video.MediaEnded += (sender, args) => {
            video.Position = TimeSpan.Zero;
            if (playing) video.Play();
        };
        video.MediaFailed += (sender, args) => video.Dispatcher.BeginInvoke(new Action(() => {
            if (!disposed) onFailure();
        }));
        var root = new Grid { Background = Media.Brushes.Black, IsHitTestVisible = false, ClipToBounds = true };
        root.Children.Add(video);
        host.RootVisual = root;

        // In raised-desktop mode, position our layered child below the shell icons.
        // In classic mode it is already a child of the background WorkerW.
        const uint showWithoutActivation = 0x0040 | 0x0010 | 0x0002 | 0x0001;
        if (!SetWindowPos(host.Handle, iconLayer, 0, 0, 0, 0, showWithoutActivation))
        {
            var error = new System.ComponentModel.Win32Exception();
            Dispose();
            throw error;
        }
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

    internal static List<Rectangle> GetCoveringWindows()
    {
        var rectangles = new List<Rectangle>();
        var className = new StringBuilder(128);
        EnumWindows((window, parameter) => {
            if (!IsWindowVisible(window) || IsIconic(window) || !GetWindowRect(window, out var frame))
                return true;
            if (DwmGetWindowAttribute(window, 14, out var cloaked, sizeof(int)) == 0 && cloaked != 0)
                return true;
            className.Clear();
            GetClassName(window, className, className.Capacity);
            switch (className.ToString())
            {
                case "Progman":
                case "WorkerW":
                case "Shell_TrayWnd":
                case "Shell_SecondaryTrayWnd":
                case "SHELLDLL_DefView":
                    return true;
            }
            if (frame.Right > frame.Left && frame.Bottom > frame.Top)
                rectangles.Add(Rectangle.FromLTRB(frame.Left, frame.Top, frame.Right, frame.Bottom));
            return true;
        }, IntPtr.Zero);
        return rectangles;
    }

    internal static bool IsCovered(Rectangle area, IEnumerable<Rectangle> windows)
    {
        // Subtract each window's overlap so two tiled windows can cover a display together.
        var remaining = new List<Rectangle> { area };
        foreach (var window in windows)
        {
            for (int i = remaining.Count - 1; i >= 0; i--)
            {
                var part = remaining[i];
                var overlap = Rectangle.Intersect(part, window);
                if (overlap.Width <= 0 || overlap.Height <= 0) continue;
                remaining.RemoveAt(i);
                if (part.Top < overlap.Top)
                    remaining.Add(Rectangle.FromLTRB(part.Left, part.Top, part.Right, overlap.Top));
                if (overlap.Bottom < part.Bottom)
                    remaining.Add(Rectangle.FromLTRB(part.Left, overlap.Bottom, part.Right, part.Bottom));
                if (part.Left < overlap.Left)
                    remaining.Add(Rectangle.FromLTRB(part.Left, overlap.Top, overlap.Left, overlap.Bottom));
                if (overlap.Right < part.Right)
                    remaining.Add(Rectangle.FromLTRB(overlap.Right, overlap.Top, part.Right, overlap.Bottom));
            }
            if (remaining.Count == 0) return true;
        }
        return false;
    }

    internal static IntPtr FindDesktop(out IntPtr iconLayer)
    {
        iconLayer = IntPtr.Zero;
        IntPtr progman = FindWindow("Progman", null);
        if (progman == IntPtr.Zero) return IntPtr.Zero;
        SendMessageTimeout(progman, 0x052C, new IntPtr(0xD), new IntPtr(1), 2, 500, out _);

        // Explorer uses a WorkerW child on recent versions and a sibling on older versions.
        IntPtr child = FindWindowEx(progman, IntPtr.Zero, "WorkerW", null);
        if (child != IntPtr.Zero)
        {
            iconLayer = FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
            return iconLayer == IntPtr.Zero ? child : progman;
        }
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
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out NativeRect rectangle);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out int value, int length);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder name, int count);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern bool ScreenToClient(IntPtr window, ref PointNative point);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr w, IntPtr l, uint flags, uint timeout, out IntPtr result);
}
