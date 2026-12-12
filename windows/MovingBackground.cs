using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading.Tasks;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using Application = System.Windows.Application;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;
using Icon = System.Drawing.Icon;

internal sealed class Wallpaper : IDisposable
{
    internal const string Name = "Moving Background";
    private const string SettingsKey = @"Software\MovingBackground";
    private readonly Forms.NotifyIcon tray = new Forms.NotifyIcon();
    private readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1200) };
    private readonly Dictionary<string, PlaybackProcess> players = new Dictionary<string, PlaybackProcess>();
    private readonly Dictionary<string, (int Attempts, DateTime Due)> retries =
        new Dictionary<string, (int, DateTime)>();
    private readonly Dictionary<string, Task<string>> preparedVideos = new Dictionary<string, Task<string>>();
    private CancellationTokenSource preparation = new CancellationTokenSource();
    private readonly Dictionary<string, string> failures = new Dictionary<string, string>();
    private readonly Dictionary<string, int> desktopErrorCodes = new Dictionary<string, int>();
    private HashSet<string> coveredDisplays = new HashSet<string>();
    private Task<HashSet<string>> coverageScan;
    private readonly SettingsWindow window;
    private string defaultVideo;
    private readonly Dictionary<string, string> displayVideos = new Dictionary<string, string>();
    private bool locked;
    private string status = "No video selected";

    internal string Language { get; private set; }
    internal bool LowCpu { get; private set; }
    internal bool ResumeAtLaunch { get; private set; }
    internal bool Enabled { get; private set; }

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "--playback")
            return PlaybackProcess.RunWorker(args);
        using (var reopen = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\MovingBackground.Settings"))
        using (var mutex = new Mutex(false, @"Local\MovingBackground.Wallpaper"))
        {
            bool first;
            try { first = mutex.WaitOne(0); }
            catch (AbandonedMutexException) { first = true; }
            if (!first)
            {
                reopen.Set();
                return 0;
            }

            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            using (var wallpaper = new Wallpaper())
            {
                var registration = ThreadPool.RegisterWaitForSingleObject(reopen, (state, timedOut) => {
                    app.Dispatcher.BeginInvoke(new Action(wallpaper.ShowSettings));
                }, null, Timeout.Infinite, false);
                try { return app.Run(wallpaper.window); }
                finally { registration.Unregister(null); }
            }
        }
    }

    private Wallpaper()
    {
        using (var key = Registry.CurrentUser.CreateSubKey(SettingsKey))
        {
            Language = key.GetValue("Language", "system") as string;
            if (!SettingsWindow.Languages.Contains(Language)) Language = "system";
            LowCpu = Equals(key.GetValue("LowCpu", 1), 1);
            ResumeAtLaunch = Equals(key.GetValue("ResumeAtLaunch", 1), 1);
            defaultVideo = key.GetValue("Video") as string;
            using (var monitors = key.OpenSubKey("Displays"))
            {
                if (monitors != null)
                    foreach (var name in monitors.GetValueNames())
                        displayVideos[name] = monitors.GetValue(name) as string;
            }
        }
        Enabled = ResumeAtLaunch && HasVideo;
        window = new SettingsWindow(this);
        tray.Icon = Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location);
        tray.Text = Name;
        tray.ContextMenuStrip = new Forms.ContextMenuStrip();
        tray.ContextMenuStrip.Opening += (sender, args) => BuildTrayMenu();
        tray.DoubleClick += (sender, args) => ShowSettings();
        tray.Visible = true;
        SystemEvents.SessionSwitch += SessionChanged;
        SystemEvents.DisplaySettingsChanged += DisplaysChanged;
        timer.Tick += (sender, args) => Update();
        Update();
    }

    internal string Text(string key) { return AppText.Translate(Language, key); }
    internal string Status { get { return Text(status); } }
    internal bool HasVideo
    {
        get { return Forms.Screen.AllScreens.Any(screen => GetVideo(screen.DeviceName) != null); }
    }

    private void BuildTrayMenu()
    {
        var items = tray.ContextMenuStrip.Items;
        while (items.Count > 0) items[0].Dispose();
        items.Add(Text("Open Settings…"), null, (sender, args) => ShowSettings());
        var toggle = items.Add(Text(Enabled ? "Stop" : "Play"), null, (sender, args) => TogglePlayback());
        toggle.Enabled = HasVideo || Enabled;
        items.Add(Text("Quit"), null, (sender, args) => {
            window.PermitClose();
            Application.Current.Shutdown();
        });
    }

    private void ShowSettings()
    {
        if (!window.IsVisible) window.Show();
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Activate();
    }

    internal void SetLanguage(string language)
    {
        Language = language;
        using (var key = Registry.CurrentUser.CreateSubKey(SettingsKey))
            key.SetValue("Language", language);
        window.Refresh();
    }

    internal void SetResume(bool resume)
    {
        ResumeAtLaunch = resume;
        using (var key = Registry.CurrentUser.CreateSubKey(SettingsKey))
            key.SetValue("ResumeAtLaunch", resume ? 1 : 0);
    }

    internal void SetLowCpu(bool enabled)
    {
        LowCpu = enabled;
        using (var key = Registry.CurrentUser.CreateSubKey(SettingsKey))
            key.SetValue("LowCpu", enabled ? 1 : 0);
        ClosePlayers();
        CancelPreparation();
        failures.Clear();
        desktopErrorCodes.Clear();
        retries.Clear();
        Update();
    }

    private void CancelPreparation()
    {
        if (preparedVideos.Count == 0) return;
        preparedVideos.Clear();
        preparation.Cancel();
        preparation.Dispose();
        preparation = new CancellationTokenSource();
    }

    internal void TogglePlayback()
    {
        Enabled = !Enabled && HasVideo;
        failures.Clear();
        desktopErrorCodes.Clear();
        retries.Clear();
        Update();
    }

    internal string GetVideo(string display)
    {
        if (!displayVideos.TryGetValue(display, out var path)) return defaultVideo;
        return string.IsNullOrEmpty(path) ? null : path;
    }

    internal void SetVideo(string display, string path)
    {
        // An explicitly cleared display must not fall back to the legacy shared video.
        using (var key = Registry.CurrentUser.CreateSubKey(SettingsKey))
        using (var monitors = key.CreateSubKey("Displays"))
            monitors.SetValue(display, path ?? string.Empty);
        displayVideos[display] = path;
        if (players.ContainsKey(display)) RemovePlayer(display);
        Enabled = HasVideo && (path != null || Enabled);
        failures.Remove(display);
        desktopErrorCodes.Remove(display);
        retries.Remove(display);
        Update();
        window.Refresh();
    }

    private void SessionChanged(object sender, SessionSwitchEventArgs args)
    {
        Application.Current.Dispatcher.BeginInvoke(new Action(() => {
            if (args.Reason == SessionSwitchReason.SessionLock) locked = true;
            if (args.Reason == SessionSwitchReason.SessionUnlock) locked = false;
            Update();
        }));
    }

    private void DisplaysChanged(object sender, EventArgs args)
    {
        Application.Current.Dispatcher.BeginInvoke(new Action(() => {
            ClosePlayers();
            coveredDisplays.Clear();
            coverageScan = null;
            failures.Clear();
            desktopErrorCodes.Clear();
            retries.Clear();
            Update();
            window.Refresh();
        }));
    }

    private void Update()
    {
        if (!Enabled || locked)
        {
            timer.Stop();
            ClosePlayers();
            CancelPreparation();
            SetStatus(locked && Enabled ? "Paused while Windows is locked" :
                HasVideo ? "Stopped" : "No video selected");
            return;
        }

        if (!timer.IsEnabled) timer.Start();
        var targets = Forms.Screen.AllScreens.Select(screen => new {
            Screen = screen, Path = GetVideo(screen.DeviceName)
        }).Where(target => target.Path != null).ToArray();

        foreach (var name in players.Keys.ToArray())
        {
            var player = players[name];
            if (!targets.Any(target => target.Screen.DeviceName == name &&
                target.Path == player.Path && target.Screen.Bounds == player.Bounds))
            {
                RemovePlayer(name);
                continue;
            }
            string result = player.Poll();
            if (result == null)
            {
                if (player.IsReady && player.Age >= TimeSpan.FromMinutes(1)) retries.Remove(name);
                continue;
            }
            if (!player.CanRetry && preparedVideos.TryGetValue(player.Path, out var cached) &&
                cached.Status == TaskStatus.RanToCompletion && cached.Result != player.Path)
            {
                // Fall back once if Windows cannot play the optimized copy.
                preparedVideos[player.Path] = Task.FromResult(player.Path);
                retries[name] = (0, DateTime.UtcNow.AddSeconds(1));
            }
            else
            {
                retries.TryGetValue(name, out var retry);
                if (player.CanRetry && retry.Attempts < 4)
                    retries[name] = (retry.Attempts + 1, DateTime.UtcNow.AddSeconds(2 << retry.Attempts));
                else
                {
                    failures[name] = result;
                    if (player.DesktopErrorCode != 0) desktopErrorCodes[name] = player.DesktopErrorCode;
                }
            }
            RemovePlayer(name);
        }

        if (coverageScan != null && coverageScan.IsCompleted)
        {
            if (coverageScan.Status == TaskStatus.RanToCompletion)
                coveredDisplays = coverageScan.Result;
            else
                _ = coverageScan.Exception;
            coverageScan = null;
        }
        if (coverageScan == null && targets.Length != 0)
        {
            var areas = targets.ToDictionary(target => target.Screen.DeviceName, target => target.Screen.WorkingArea);
            coverageScan = Task.Run(() => FindCoveredDisplays(areas));
        }

        bool playing = false;
        bool preparing = false;
        bool recovering = false;
        foreach (var target in targets)
        {
            string name = target.Screen.DeviceName;
            bool visible = !coveredDisplays.Contains(name);
            if (players.TryGetValue(name, out var existing))
            {
                existing.SetPlaying(visible);
                playing |= visible && existing.IsReady;
            }
            else if (visible && !failures.ContainsKey(name))
            {
                if (retries.TryGetValue(name, out var retry) && DateTime.UtcNow < retry.Due)
                {
                    recovering = true;
                    continue;
                }
                string playbackPath = target.Path;
                if (LowCpu)
                {
                    if (!preparedVideos.TryGetValue(target.Path, out var pending))
                    {
                        pending = VideoCache.Prepare(target.Path, preparation.Token);
                        preparedVideos.Add(target.Path, pending);
                    }
                    if (!pending.IsCompleted)
                    {
                        preparing = true;
                        continue;
                    }
                    if (pending.Status == TaskStatus.RanToCompletion) playbackPath = pending.Result;
                    else _ = pending.Exception;
                }
                try { players.Add(name, new PlaybackProcess(target.Path, playbackPath, target.Screen.Bounds)); }
                catch (System.ComponentModel.Win32Exception) { failures[name] = "Playback could not start."; }
            }
        }

        var visibleDisplays = targets.Select(target => target.Screen.DeviceName)
            .Where(name => !coveredDisplays.Contains(name)).ToArray();
        SetStatus(playing ? "Playing wallpaper" :
            targets.Length == 0 ? "No video available on the connected displays" :
            visibleDisplays.Length == 0 ? "Paused while the desktop is hidden" :
            visibleDisplays.All(failures.ContainsKey) ? failures[visibleDisplays[0]] :
            preparing ? "Preparing low-CPU video" :
            recovering ? "Restoring wallpaper" : "Loading video");
    }

    private static HashSet<string> FindCoveredDisplays(Dictionary<string, Rectangle> areas)
    {
        var windows = WallpaperSurface.GetCoveringWindows();
        return new HashSet<string>(areas.Where(item => WallpaperSurface.IsCovered(item.Value, windows)).Select(item => item.Key));
    }

    internal void Retry(string display)
    {
        failures.Remove(display);
        desktopErrorCodes.Remove(display);
        retries.Remove(display);
        Enabled = HasVideo;
        Update();
    }

    internal string VideoError(string display)
    {
        if (!failures.TryGetValue(display, out var error)) return null;
        return desktopErrorCodes.TryGetValue(display, out var code) ? $"{Text(error)} (Win32 {code})" : Text(error);
    }

    private void SetStatus(string next)
    {
        status = next;
        window.RefreshStatus();
    }

    private void RemovePlayer(string name)
    {
        players[name].Dispose();
        players.Remove(name);
    }

    private void ClosePlayers()
    {
        foreach (var player in players.Values) player.Dispose();
        players.Clear();
    }

    public void Dispose()
    {
        SystemEvents.SessionSwitch -= SessionChanged;
        SystemEvents.DisplaySettingsChanged -= DisplaysChanged;
        timer.Stop();
        ClosePlayers();
        preparation.Cancel();
        preparation.Dispose();
        tray.Visible = false;
        var menu = tray.ContextMenuStrip;
        var icon = tray.Icon;
        tray.Dispose();
        menu.Dispose();
        if (icon != null) icon.Dispose();
    }
}
