using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Threading;

internal sealed class PlaybackProcess : IDisposable
{
    private const int TimeoutMilliseconds = 15000;
    private readonly EventWaitHandle play;
    private readonly EventWaitHandle ready;
    private readonly EventWaitHandle heartbeat;
    private readonly Process process;
    private readonly Stopwatch life = Stopwatch.StartNew();
    private readonly Stopwatch activity = Stopwatch.StartNew();
    private readonly Stopwatch opening = new Stopwatch();

    internal TimeSpan Age { get { return life.Elapsed; } }
    internal string Path { get; }
    internal Rectangle Bounds { get; }
    internal bool CanRetry { get; private set; }
    internal int DesktopErrorCode { get; private set; }
    internal bool IsReady { get { return ready.WaitOne(0); } }

    internal PlaybackProcess(string path, string playbackPath, Rectangle bounds)
    {
        Path = path;
        Bounds = bounds;
        string channel = @"Local\MovingBackground.Playback." + Guid.NewGuid().ToString("N");
        play = new EventWaitHandle(true, EventResetMode.ManualReset, channel + ".Play");
        ready = new EventWaitHandle(false, EventResetMode.ManualReset, channel + ".Ready");
        heartbeat = new EventWaitHandle(false, EventResetMode.AutoReset, channel + ".Heartbeat");
        string encodedPath = Convert.ToBase64String(Encoding.UTF8.GetBytes(playbackPath));
        using (var owner = Process.GetCurrentProcess())
        {
            string arguments = FormattableString.Invariant(
                $"--playback {channel} {owner.Id} {bounds.X} {bounds.Y} {bounds.Width} {bounds.Height} {encodedPath}");
            try
            {
                process = Process.Start(new ProcessStartInfo(System.Windows.Forms.Application.ExecutablePath, arguments) {
                    UseShellExecute = false, CreateNoWindow = true
                });
                opening.Start();
            }
            catch
            {
                play.Dispose();
                ready.Dispose();
                heartbeat.Dispose();
                throw;
            }
        }
    }

    internal string Poll()
    {
        if (process.HasExited)
        {
            int exitCode = process.ExitCode;
            CanRetry = exitCode != 2;
            switch (exitCode)
            {
                case 2: return "Cannot play the video.";
                case 3: return "Windows Explorer desktop was not found.";
                case 4: return "Windows Explorer did not provide a wallpaper layer.";
                case 5: return "Cannot create the wallpaper window.";
                case 6: return "Windows Explorer disconnected the wallpaper.";
                case 7: return "Playback timed out.";
                default:
                    if (exitCode < 10001 || exitCode > 75535) return "Playback stopped unexpectedly.";
                    DesktopErrorCode = exitCode - 10000;
                    return "Cannot create the wallpaper window.";
            }
        }
        if (heartbeat.WaitOne(0)) activity.Restart();
        if (IsReady) opening.Reset();
        CanRetry = activity.ElapsedMilliseconds >= TimeoutMilliseconds || opening.ElapsedMilliseconds >= TimeoutMilliseconds;
        return CanRetry ? "Playback timed out." : null;
    }

    internal void SetPlaying(bool enabled)
    {
        if (enabled)
        {
            play.Set();
            if (!IsReady) opening.Start();
        }
        else
        {
            play.Reset();
            opening.Reset();
        }
    }

    public void Dispose()
    {
        try
        {
            if (!process.HasExited) process.Kill();
        }
        catch (InvalidOperationException) { }
        catch (Win32Exception) { }
        finally
        {
            process.Dispose();
            play.Dispose();
            ready.Dispose();
            heartbeat.Dispose();
        }
    }

    internal static int RunWorker(string[] args)
    {
        if (args.Length != 8) return 1;
        try
        {
            using (var play = EventWaitHandle.OpenExisting(args[1] + ".Play"))
            using (var ready = EventWaitHandle.OpenExisting(args[1] + ".Ready"))
            using (var heartbeat = EventWaitHandle.OpenExisting(args[1] + ".Heartbeat"))
            using (var owner = Process.GetProcessById(Parse(args[2])))
            {
                if (owner.HasExited) return 1;
                string path = Encoding.UTF8.GetString(Convert.FromBase64String(args[7]));
                if (!File.Exists(path) || !string.Equals(System.IO.Path.GetExtension(path), ".mp4", StringComparison.OrdinalIgnoreCase))
                    return 2;

                var bounds = new Rectangle(Parse(args[3]), Parse(args[4]), Parse(args[5]), Parse(args[6]));
                var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                using (var surface = WallpaperSurface.Attach(bounds, path, () => app.Shutdown(2)))
                {
                    var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1000) };
                    timer.Tick += (sender, eventArgs) => {
                        if (owner.HasExited) app.Shutdown(1);
                        else if (!surface.EnsureDesktopPlacement()) app.Shutdown(6);
                        else if (surface.IsStalled) app.Shutdown(7);
                        else
                        {
                            if (surface.IsMediaReady) ready.Set();
                            heartbeat.Set();
                            surface.SetPlaying(play.WaitOne(0));
                        }
                    };
                    timer.Start();
                    try { return app.Run(); }
                    finally { timer.Stop(); }
                }
            }
        }
        catch (DesktopConnectionException exception) { return exception.ExitCode; }
        catch (WaitHandleCannotBeOpenedException) { return 1; }
        catch (ArgumentException) { return 1; }
        catch (FormatException) { return 1; }
    }

    private static int Parse(string value) { return int.Parse(value, CultureInfo.InvariantCulture); }
}
