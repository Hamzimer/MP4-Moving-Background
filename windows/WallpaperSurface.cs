using System;
using System.Drawing;
using System.ComponentModel;
using System.Threading;
using System.Diagnostics;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Controls;
using System.Windows.Interop;
using Media = System.Windows.Media;

internal sealed class WallpaperSurface : IDisposable
{
    private readonly IntPtr parent;
    private readonly IntPtr iconLayer;
    private readonly HwndSource host;
    private readonly IntPtr container;
    private readonly MediaElement video;
    private bool playing;
    private TimeSpan lastPosition;
    private readonly Stopwatch progress = new Stopwatch();
    private bool disposed;

    internal bool IsMediaReady { get; private set; }
    internal string Path { get; }
    internal Rectangle Bounds { get; }
    internal bool IsStalled
    {
        get
        {
            if (!playing || !IsMediaReady) return false;
            var position = video.Position;
            if (position != lastPosition)
            {
                lastPosition = position;
                progress.Restart();
            }
            return progress.ElapsedMilliseconds >= 10000;
        }
    }
    internal bool IsAlive { get { return !host.IsDisposed && IsWindow(parent) && IsWindowVisible(container) && IsWindow(host.Handle); } }

    internal WallpaperSurface(IntPtr parent, IntPtr iconLayer, Rectangle bounds, string path, Action onFailure)
    {
        this.parent = parent;
        this.iconLayer = iconLayer;
        Path = path;
        Bounds = bounds;
        var corner = new PointNative { X = bounds.X, Y = bounds.Y };
        if (!ScreenToClient(parent, ref corner)) throw new Win32Exception();

        const uint childWindow = 0x40000000;
        const uint noActivate = 0x08000000;
        const uint layered = 0x00080000;
        uint shellStyle = noActivate | (iconLayer == IntPtr.Zero ? 0u : layered);
        IntPtr dpiContext = MatchParentDpi(parent);
        try
        {
            container = CreateWindowEx(shellStyle, "STATIC", string.Empty, childWindow,
                corner.X, corner.Y, bounds.Width, bounds.Height, parent, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            if (container == IntPtr.Zero) throw new Win32Exception();
            if (iconLayer != IntPtr.Zero && !SetLayeredWindowAttributes(container, 0, 255, 2))
                throw new Win32Exception();

            host = new HwndSource(new HwndSourceParameters(Wallpaper.Name + " Wallpaper") {
                ParentWindow = container, WindowStyle = unchecked((int)(childWindow | 0x10000000)),
                ExtendedWindowStyle = (int)noActivate, PositionX = 0, PositionY = 0, Width = bounds.Width, Height = bounds.Height
            });
            const uint showWithoutActivation = 0x0040 | 0x0010 | 0x0002 | 0x0001;
            if (!SetWindowPos(container, iconLayer, 0, 0, 0, 0, showWithoutActivation))
                throw new Win32Exception();
        }
        catch
        {
            if (host != null) host.Dispose();
            if (container != IntPtr.Zero) DestroyWindow(container);
            throw;
        }
        finally
        {
            if (dpiContext != IntPtr.Zero) SetThreadDpiAwarenessContext(dpiContext);
        }

        video = new MediaElement {
            LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Close,
            IsMuted = true, Stretch = Media.Stretch.UniformToFill, Source = new Uri(path)
        };
        video.MediaOpened += (sender, args) => IsMediaReady = true;
        video.MediaEnded += (sender, args) => {
            video.Stop();
            video.Position = TimeSpan.Zero;
            if (playing)
            {
                progress.Restart();
                video.Play();
            }
        };
        video.MediaFailed += (sender, args) => video.Dispatcher.BeginInvoke(new Action(() => {
            if (!disposed) onFailure();
        }));
        var root = new Grid { Background = Media.Brushes.Black, IsHitTestVisible = false, ClipToBounds = true };
        root.Children.Add(video);
        host.RootVisual = root;

    }

    private static IntPtr MatchParentDpi(IntPtr parent)
    {
        try
        {
            var context = GetWindowDpiAwarenessContext(parent);
            return context == IntPtr.Zero ? IntPtr.Zero : SetThreadDpiAwarenessContext(context);
        }
        catch (EntryPointNotFoundException) { return IntPtr.Zero; }
    }

    internal bool EnsureDesktopPlacement()
    {
        if (!IsAlive) return false;
        if (iconLayer == IntPtr.Zero) return true;
        if (!IsWindow(iconLayer)) return false;

        const uint nextSibling = 2;
        var worker = FindWindowEx(parent, IntPtr.Zero, "WorkerW", null);
        for (var sibling = GetWindow(iconLayer, nextSibling); sibling != IntPtr.Zero && sibling != worker;
            sibling = GetWindow(sibling, nextSibling))
            if (sibling == container) return true;

        const uint moveInZOrder = 0x0010 | 0x0002 | 0x0001;
        return SetWindowPos(container, iconLayer, 0, 0, 0, 0, moveInZOrder);
    }

    internal void SetPlaying(bool shouldPlay)
    {
        if (playing == shouldPlay) return;
        if (shouldPlay)
        {
            progress.Restart();
            video.Play();
        }
        else
        {
            progress.Reset();
            video.Pause();
        }
        playing = shouldPlay;
    }

    public void Dispose()
    {
        disposed = true;
        video.Close();
        try { host.Dispose(); }
        finally { DestroyWindow(container); }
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

    internal static WallpaperSurface Attach(Rectangle bounds, string path, Action onFailure)
    {
        IntPtr progman = FindWindow("Progman", null);
        if (progman == IntPtr.Zero) throw new DesktopConnectionException(3);

        var elapsed = Stopwatch.StartNew();
        var targets = FindDesktopTargets(progman);
        // Ask Explorer to expose the wallpaper layer only when it is not already available.
        if (targets.Count == 0)
        {
            SendMessageTimeout(progman, 0x052C, new IntPtr(0xD), IntPtr.Zero, 2, 350, out _);
            SendMessageTimeout(progman, 0x052C, new IntPtr(0xD), new IntPtr(1), 2, 350, out _);
            while (targets.Count == 0 && elapsed.ElapsedMilliseconds < 2200 && IsWindow(progman))
            {
                targets = FindDesktopTargets(progman);
                if (targets.Count == 0) Thread.Sleep(100);
            }
        }
        if (targets.Count == 0) throw new DesktopConnectionException(4);

        int error = 0;
        foreach (var target in targets)
        {
            try { return new WallpaperSurface(target.Parent, target.Icons, bounds, path, onFailure); }
            catch (Win32Exception exception) { error = exception.NativeErrorCode; }
            catch (InvalidOperationException) { error = 0; }
        }
        throw new DesktopConnectionException(error > 0 && error < 65536 ? 10000 + error : 5);
    }

    private static List<(IntPtr Parent, IntPtr Icons)> FindDesktopTargets(IntPtr progman)
    {
        var targets = new List<(IntPtr, IntPtr)>();
        var icons = FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
        var child = FindWindowEx(progman, IntPtr.Zero, "WorkerW", null);
        const int noRedirectionBitmap = 0x00200000;
        bool raised = (GetWindowLong(progman, -20) & noRedirectionBitmap) != 0;
        if (icons != IntPtr.Zero && (raised || child != IntPtr.Zero))
            targets.Add((progman, icons));
        if (child != IntPtr.Zero && FindWindowEx(child, IntPtr.Zero, "SHELLDLL_DefView", null) == IntPtr.Zero)
            targets.Add((child, IntPtr.Zero));

        EnumWindows((window, parameter) => {
            if (FindWindowEx(window, IntPtr.Zero, "SHELLDLL_DefView", null) == IntPtr.Zero)
                return true;
            var worker = FindWindowEx(IntPtr.Zero, window, "WorkerW", null);
            if (worker == IntPtr.Zero || FindWindowEx(worker, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero)
                return true;
            targets.Add((worker, IntPtr.Zero));
            return false;
        }, IntPtr.Zero);
        return targets;
    }

    private struct PointNative { public int X, Y; }
    private delegate bool EnumCallback(IntPtr window, IntPtr parameter);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string cls, string text);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string text);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumCallback callback, IntPtr parameter);
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll", EntryPoint = "CreateWindowExW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowEx(uint style, string className, string title, uint windowStyle,
        int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr data);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetLayeredWindowAttributes(IntPtr window, uint color, byte alpha, uint flags);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr window);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll")] private static extern IntPtr GetWindowDpiAwarenessContext(IntPtr window);
    [DllImport("user32.dll")] private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr window, uint command);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out NativeRect rectangle);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out int value, int length);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder name, int count);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr window);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool ScreenToClient(IntPtr window, ref PointNative point);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr w, IntPtr l, uint flags, uint timeout, out IntPtr result);
}


internal sealed class DesktopConnectionException : Exception
{
    internal int ExitCode { get; }
    internal DesktopConnectionException(int exitCode) { ExitCode = exitCode; }
}
