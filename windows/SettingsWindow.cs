using System;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

internal sealed class SettingsWindow : Window
{
    internal static readonly string[] Languages = { "system", "ja", "en", "zh-Hant" };
    private readonly Wallpaper wallpaper;
    private TextBlock status;
    private Button play;

    internal SettingsWindow(Wallpaper wallpaper)
    {
        this.wallpaper = wallpaper;
        Title = Wallpaper.Name;
        Width = 680;
        Height = 505;
        MinWidth = 450;
        MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        UseLayoutRounding = true;
        using (var icon = System.Drawing.Icon.ExtractAssociatedIcon(Forms.Application.ExecutablePath))
        {
            Icon = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty,
                System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
            Icon.Freeze();
        }
        Refresh();
    }

    internal void Refresh()
    {
        var panel = new DockPanel { Margin = new Thickness(24) };
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 20) };
        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        play = ActionButton(string.Empty, wallpaper.TogglePlayback);
        actions.Children.Add(play);
        actions.Children.Add(ActionButton(wallpaper.Text("Hide to tray"), Hide));
        DockPanel.SetDock(actions, Dock.Right);
        header.Children.Add(actions);
        var heading = new StackPanel();
        heading.Children.Add(Heading(wallpaper.Text("Video Wallpaper"), 26));
        status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 8, 0) };
        heading.Children.Add(status);
        header.Children.Add(heading);
        DockPanel.SetDock(header, Dock.Top);
        panel.Children.Add(header);

        var footer = new DockPanel { Margin = new Thickness(0, 16, 0, 0) };
        var languageLabel = new Label { Content = wallpaper.Text("Language"), VerticalContentAlignment = VerticalAlignment.Center };
        var languages = new ComboBox { MinWidth = 112, VerticalAlignment = VerticalAlignment.Center };
        var labels = new[] { wallpaper.Text("System default"), "日本語", "English", "繁體中文" };
        foreach (var label in labels) languages.Items.Add(label);
        languages.SelectedIndex = Array.IndexOf(Languages, wallpaper.Language);
        languages.SelectionChanged += (sender, args) => {
            if (languages.SelectedIndex >= 0) wallpaper.SetLanguage(Languages[languages.SelectedIndex]);
        };
        languageLabel.Target = languages;
        var languagePicker = new StackPanel { Orientation = Orientation.Horizontal };
        languagePicker.Children.Add(languageLabel);
        languagePicker.Children.Add(languages);
        DockPanel.SetDock(languagePicker, Dock.Right);
        footer.Children.Add(languagePicker);
        var resume = new CheckBox {
            Content = new TextBlock { Text = wallpaper.Text("Resume wallpaper on launch"), TextWrapping = TextWrapping.Wrap },
            IsChecked = wallpaper.ResumeAtLaunch, VerticalAlignment = VerticalAlignment.Center
        };
        resume.Checked += (sender, args) => wallpaper.SetResume(true);
        resume.Unchecked += (sender, args) => wallpaper.SetResume(false);
        footer.Children.Add(resume);
        DockPanel.SetDock(footer, Dock.Bottom);
        panel.Children.Add(footer);

        var rows = new StackPanel();
        rows.Children.Add(Heading(wallpaper.Text("Default video"), 16));
        rows.Children.Add(VideoRow(null, wallpaper.Text("Default wallpaper")));
        rows.Children.Add(Heading(wallpaper.Text("Display settings"), 16));
        foreach (var screen in Forms.Screen.AllScreens)
        {
            string name = screen.DeviceName.Replace(@"\\.\", "");
            string suffix = screen.Primary ? " · " + wallpaper.Text("Primary") : "";
            rows.Children.Add(VideoRow(screen.DeviceName, $"{name} · {screen.Bounds.Width} × {screen.Bounds.Height}{suffix}"));
        }
        panel.Children.Add(new ScrollViewer { Content = rows, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Content = panel;
        RefreshStatus();
    }

    internal void RefreshStatus()
    {
        status.Text = wallpaper.Status;
        play.Content = wallpaper.Text(wallpaper.Enabled ? "Stop" : "Play");
        play.IsEnabled = wallpaper.Enabled || wallpaper.HasVideo;
    }

    private FrameworkElement VideoRow(string display, string title)
    {
        var path = wallpaper.GetVideo(display);
        var effective = path ?? wallpaper.GetVideo(null);
        var row = new DockPanel { Margin = new Thickness(0, 4, 0, 14) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        if (path != null)
            buttons.Children.Add(ActionButton(wallpaper.Text(display == null ? "Clear" : "Use default"), () => wallpaper.SetVideo(display, null)));
        buttons.Children.Add(ActionButton(wallpaper.Text(path == null ? "Choose…" : "Change…"), () => ChooseVideo(display)));
        DockPanel.SetDock(buttons, Dock.Right);
        row.Children.Add(buttons);
        var text = new StackPanel { Margin = new Thickness(8, 4, 8, 4) };
        text.Children.Add(Heading(title, 13));
        string summary = effective == null ? wallpaper.Text("No video selected") :
            (display != null && path == null ? wallpaper.Text("Default wallpaper") + " · " : "") + Path.GetFileName(effective);
        text.Children.Add(new TextBlock { Text = summary, ToolTip = effective, TextTrimming = TextTrimming.CharacterEllipsis });
        row.Children.Add(text);
        return row;
    }

    private void ChooseVideo(string display)
    {
        var dialog = new OpenFileDialog { Filter = wallpaper.Text("MP4 video (*.mp4)|*.mp4"), CheckFileExists = true };
        if (dialog.ShowDialog(this) == true) wallpaper.SetVideo(display, dialog.FileName);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!Dispatcher.HasShutdownStarted && !quitting)
        {
            e.Cancel = true;
            Hide();
        }
        base.OnClosing(e);
    }

    private bool quitting;
    internal void PermitClose() { quitting = true; }

    private static TextBlock Heading(string text, int size)
    {
        return new TextBlock { Text = text, FontSize = size, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
    }

    private static Button ActionButton(string text, Action action)
    {
        var button = new Button {
            Content = text, MinWidth = 55, Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(5, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        button.Click += (sender, args) => action();
        return button;
    }
}
