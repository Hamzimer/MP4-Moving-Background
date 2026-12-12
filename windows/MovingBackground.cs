using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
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
    private readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
    private readonly Dictionary<string, WallpaperSurface> surfaces = new Dictionary<string, WallpaperSurface>();
    private readonly HashSet<string> failedDisplays = new HashSet<string>();
    private readonly SettingsWindow window;
    private string defaultVideo;
    private readonly Dictionary<string, string> displayVideos = new Dictionary<string, string>();
    private bool locked;
    private string status = "No video selected";

    internal string Language { get; private set; }
    internal bool ResumeAtLaunch { get; private set; }
    internal bool Enabled { get; private set; }

    [STAThread]
    private static void Main()
    {
        using (var reopen = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\MovingBackground.Settings"))
        using (var mutex = new Mutex(false, @"Local\MovingBackground.Wallpaper"))
        {
            bool first;
            try { first = mutex.WaitOne(0); }
            catch (AbandonedMutexException) { first = true; }
            if (!first)
            {
                reopen.Set();
                return;
            }

            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            using (var wallpaper = new Wallpaper())
            {
                var registration = ThreadPool.RegisterWaitForSingleObject(reopen, (state, timedOut) => {
                    app.Dispatcher.BeginInvoke(new Action(wallpaper.ShowSettings));
                }, null, Timeout.Infinite, false);
                try { app.Run(wallpaper.window); }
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
        get { return Forms.Screen.AllScreens.Any(screen => File.Exists(GetVideo(screen.DeviceName))); }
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

    internal void TogglePlayback()
    {
        Enabled = !Enabled && HasVideo;
        failedDisplays.Clear();
        if (!Enabled) CloseSurfaces();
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
        Enabled = HasVideo && (path != null || Enabled);
        failedDisplays.Clear();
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
            CloseSurfaces();
            failedDisplays.Clear();
            Update();
            window.Refresh();
        }));
    }

    private void Update()
    {
        if (!Enabled)
        {
            timer.Stop();
            CloseSurfaces();
            SetStatus(HasVideo ? "Stopped" : "No video selected");
            return;
        }

        if (!timer.IsEnabled) timer.Start();
        var targets = Forms.Screen.AllScreens.Select(screen => new {
            Screen = screen, Path = GetVideo(screen.DeviceName)
        }).Where(target => File.Exists(target.Path)).ToArray();
        foreach (var name in surfaces.Keys.ToArray())
        {
            var surface = surfaces[name];
            if (!surface.IsAlive || !targets.Any(target => target.Screen.DeviceName == name &&
                target.Path == surface.Path && target.Screen.Bounds == surface.Bounds))
            {
                surface.Dispose();
                surfaces.Remove(name);
            }
        }

        var visible = new HashSet<string>();
        if (!locked && targets.Length != 0)
        {
            var windows = WallpaperSurface.GetCoveringWindows();
            foreach (var target in targets)
                if (!WallpaperSurface.IsCovered(target.Screen.WorkingArea, windows))
                    visible.Add(target.Screen.DeviceName);
        }

        var missing = targets.Where(target => visible.Contains(target.Screen.DeviceName) &&
            !surfaces.ContainsKey(target.Screen.DeviceName) && !failedDisplays.Contains(target.Screen.DeviceName)).ToArray();
        IntPtr iconLayer = IntPtr.Zero;
        var parent = missing.Length == 0 ? IntPtr.Zero : WallpaperSurface.FindDesktop(out iconLayer);
        if (parent != IntPtr.Zero)
        {
            foreach (var target in missing)
            {
                var name = target.Screen.DeviceName;
                try
                {
                    surfaces.Add(name, new WallpaperSurface(parent, iconLayer, target.Screen.Bounds, target.Path, () => {
                        failedDisplays.Add(name);
                        if (surfaces.TryGetValue(name, out var failed))
                        {
                            failed.Dispose();
                            surfaces.Remove(name);
                        }
                        Update();
                    }));
                }
                catch (System.ComponentModel.Win32Exception)
                {
                    // Explorer may have restarted between finding its window and creating the surface.
                }
            }
        }

        foreach (var surface in surfaces)
            surface.Value.SetPlaying(visible.Contains(surface.Key));

        bool playing = surfaces.Any(surface => visible.Contains(surface.Key) && surface.Value.IsMediaReady);
        SetStatus(locked ? "Paused while Windows is locked" :
            targets.Length == 0 ? "No video available on the connected displays" :
            visible.Count == 0 ? "Paused while the desktop is hidden" :
            playing ? "Playing wallpaper" :
            visible.All(failedDisplays.Contains) ? "Cannot play the video." :
            surfaces.Keys.Any(visible.Contains) ? "Loading video" : "Waiting for the desktop");
    }

    private void SetStatus(string next)
    {
        status = next;
        window.RefreshStatus();
    }

    private void CloseSurfaces()
    {
        foreach (var surface in surfaces.Values) surface.Dispose();
        surfaces.Clear();
    }

    public void Dispose()
    {
        SystemEvents.SessionSwitch -= SessionChanged;
        SystemEvents.DisplaySettingsChanged -= DisplaysChanged;
        timer.Stop();
        CloseSurfaces();
        tray.Visible = false;
        var menu = tray.ContextMenuStrip;
        var icon = tray.Icon;
        tray.Dispose();
        menu.Dispose();
        if (icon != null) icon.Dispose();
    }
}
