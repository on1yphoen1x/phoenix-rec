using System.Drawing.Imaging;
using System.Media;
using System.Text.Json.Nodes;

namespace Ember;

public sealed class TrayApp : ApplicationContext
{
    readonly NotifyIcon tray;
    readonly ContextMenuStrip menu = new();
    readonly ToolStripMenuItem toggleItem = new("Start clipping");
    readonly ToolStripMenuItem saveItem = new("Save clip    Alt+Shift+C");
    readonly ToolStripMenuItem updateItem = new() { Visible = false };
    readonly ToolStripLabel statusItem = new("Not clipping");
    readonly ReplayBuffer buffer = new();
    readonly Updater updater = new();
    readonly HotKeys hotKeys = new();
    readonly Bridge bridge;
    readonly System.Windows.Forms.Timer updateTimer = new() { Interval = 6 * 60 * 60 * 1000 };
    readonly SynchronizationContext ui;
    ClipsWindow? clipsWindow;
    SettingsWindow? settingsWindow;
    ResultPopup? popup;

    public TrayApp(bool launchedAtLogin)
    {
        ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();

        statusItem.ForeColor = SystemColors.GrayText;
        toggleItem.Click += async (_, _) => await ToggleAsync();
        saveItem.Click += async (_, _) => await SaveClipAsync();
        updateItem.Click += async (_, _) => await InstallUpdateAsync();

        menu.Items.AddRange([
            statusItem,
            new ToolStripSeparator(),
            toggleItem,
            saveItem,
            new ToolStripMenuItem("Take screenshot    Alt+Shift+S", null, (_, _) => TakeScreenshot()),
            new ToolStripSeparator(),
            new ToolStripMenuItem("Clips", null, (_, _) => ShowClips()),
            new ToolStripMenuItem("Open clips folder", null, (_, _) => Actions.OpenFolder(Settings.Current.SaveFolder)),
            new ToolStripMenuItem("Settings", null, (_, _) => ShowSettings()),
            new ToolStripSeparator(),
            updateItem,
            new ToolStripMenuItem("Check for updates", null, async (_, _) => await CheckForUpdatesAsync(true)),
            new ToolStripMenuItem("Quit Ember", null, (_, _) => Quit()),
        ]);

        tray = new NotifyIcon
        {
            Icon = Theme.AppIcon,
            Text = "Ember",
            ContextMenuStrip = menu,
            Visible = true,
        };
        tray.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) ShowClips();
        };

        var failedKeys = new List<string>();
        if (!hotKeys.RegisterAltShift(Keys.C, () => _ = SaveClipAsync())) failedKeys.Add("Alt+Shift+C");
        if (!hotKeys.RegisterAltShift(Keys.S, TakeScreenshot)) failedKeys.Add("Alt+Shift+S");

        buffer.StateChanged += () => ui.Post(_ => RefreshState(), null);
        buffer.Failed += message => ui.Post(_ => Notify("Clipping stopped", message, ToolTipIcon.Warning), null);

        bridge = new Bridge(BridgeState, OnBridgeCommand);

        updateTimer.Tick += async (_, _) => await CheckForUpdatesAsync(false);
        updateTimer.Start();

        var settings = Settings.Current;
        if (!settings.FirstRunDone)
        {
            settings.FirstRunDone = true;
            settings.Save();
            Settings.StartsWithWindows = true;
            Notify("Ember is running", "It lives in the tray by the clock. Press Alt+Shift+C to save the last "
                + $"{settings.ClipSeconds} seconds.", ToolTipIcon.Info);
        }
        if (failedKeys.Count > 0)
        {
            Notify("Hotkey taken", $"Another app is using {string.Join(" and ", failedKeys)}. Use the tray menu instead.", ToolTipIcon.Warning);
        }

        RefreshState();
        if (settings.StartsBufferOnLaunch) _ = StartBufferAsync();
        _ = CheckForUpdatesAsync(false);
        if (!launchedAtLogin) ShowClips();
    }

    async Task ToggleAsync()
    {
        if (buffer.IsRunning)
        {
            buffer.Stop();
        }
        else
        {
            await StartBufferAsync();
        }
    }

    async Task StartBufferAsync()
    {
        try
        {
            await buffer.StartAsync();
        }
        catch (Exception ex)
        {
            Notify("Couldn't start clipping", ex.Message, ToolTipIcon.Error);
        }
        RefreshState();
    }

    async Task RestartBufferAsync()
    {
        if (!buffer.IsRunning) return;
        buffer.Stop();
        await StartBufferAsync();
    }

    void RefreshState()
    {
        var running = buffer.IsRunning;
        var settings = Settings.Current;
        toggleItem.Text = running ? "Stop clipping" : "Start clipping";
        saveItem.Enabled = running;
        statusItem.Text = running
            ? $"Clipping the last {settings.ClipSeconds}s at {settings.Quality.Label()}"
            : "Not clipping";
        tray.Text = running ? "Ember: clipping" : "Ember";
        bridge?.Broadcast(BridgeState());
    }

    async Task SaveClipAsync()
    {
        try
        {
            var path = await buffer.SaveClipAsync();
            if (Settings.Current.PlaysSaveSound) SystemSounds.Asterisk.Play();
            ShowResult(path);
            bridge.Broadcast(new JsonObject { ["type"] = "clipSaved" });
        }
        catch (Exception ex)
        {
            Notify("Clip not saved", ex.Message, ToolTipIcon.Warning);
        }
    }

    void TakeScreenshot()
    {
        try
        {
            var screens = Screen.AllScreens;
            var screen = screens[Math.Clamp(Settings.Current.DisplayIndex, 0, screens.Length - 1)];
            using var image = new Bitmap(screen.Bounds.Width, screen.Bounds.Height, PixelFormat.Format32bppArgb);
            using (var graphics = Graphics.FromImage(image))
            {
                graphics.CopyFromScreen(screen.Bounds.Location, Point.Empty, screen.Bounds.Size);
            }
            var folder = Settings.Current.EnsureSaveFolder();
            var path = Path.Combine(folder, $"Ember {DateTime.Now:yyyy-MM-dd HH-mm-ss}.png");
            image.Save(path, ImageFormat.Png);
            ShowResult(path);
        }
        catch (Exception ex)
        {
            Notify("Screenshot not saved", ex.Message, ToolTipIcon.Warning);
        }
    }

    void ShowResult(string path)
    {
        var copied = false;
        if (Settings.Current.CopiesAfterCapture)
        {
            try
            {
                Actions.CopyFile(path);
                copied = true;
            }
            catch (Exception)
            {
            }
        }
        popup?.Close();
        popup = new ResultPopup(path, copied);
        popup.FormClosed += (_, _) => popup = null;
        popup.Show();
    }

    void ShowClips()
    {
        if (clipsWindow is { IsDisposed: false })
        {
            clipsWindow.Reload();
            clipsWindow.WindowState = FormWindowState.Normal;
            clipsWindow.Activate();
            return;
        }
        clipsWindow = new ClipsWindow();
        clipsWindow.Show();
    }

    void ShowSettings()
    {
        if (settingsWindow is { IsDisposed: false })
        {
            settingsWindow.Activate();
            return;
        }
        var before = (Settings.Current.Quality, Settings.Current.DisplayIndex, Settings.Current.RecordsMicrophone, Settings.Current.MicrophoneId);
        settingsWindow = new SettingsWindow(buffer.Encoder);
        settingsWindow.Saved += async () =>
        {
            var after = (Settings.Current.Quality, Settings.Current.DisplayIndex, Settings.Current.RecordsMicrophone, Settings.Current.MicrophoneId);
            if (after != before) await RestartBufferAsync();
            RefreshState();
            clipsWindow?.Reload();
        };
        settingsWindow.Show();
    }

    async Task CheckForUpdatesAsync(bool userAsked)
    {
        var update = await updater.CheckAsync();
        updateItem.Visible = update != null;
        if (update != null)
        {
            updateItem.Text = $"Install update (build {update.Build})";
            if (userAsked) Notify("Update available", $"Build {update.Build} is ready. Choose Install update in the tray menu.", ToolTipIcon.Info);
        }
        else if (userAsked)
        {
            Notify("Ember is up to date", $"You have build {Updater.CurrentBuild}.", ToolTipIcon.Info);
        }
    }

    async Task InstallUpdateAsync()
    {
        updateItem.Enabled = false;
        updateItem.Text = "Downloading update...";
        try
        {
            await updater.InstallAsync();
            Quit();
        }
        catch (Exception ex)
        {
            Notify("Update failed", ex.Message, ToolTipIcon.Error);
            updateItem.Enabled = true;
            updateItem.Text = $"Install update (build {updater.Update?.Build})";
        }
    }

    JsonObject BridgeState() => new()
    {
        ["type"] = "state",
        ["state"] = "idle",
        ["elapsed"] = 0,
        ["sentAt"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0,
        ["clipping"] = buffer.IsRunning,
        ["clippingSince"] = buffer.IsRunning ? new DateTimeOffset(buffer.StartedAt).ToUnixTimeMilliseconds() / 1000.0 : 0,
    };

    async void OnBridgeCommand(string command)
    {
        switch (command)
        {
            case "clip":
                await SaveClipAsync();
                break;
            case "startClipping":
                if (!buffer.IsRunning) await StartBufferAsync();
                break;
            case "stopClipping":
                if (buffer.IsRunning) buffer.Stop();
                break;
            case "status":
                bridge.Broadcast(BridgeState());
                break;
        }
    }

    void Notify(string title, string text, ToolTipIcon icon)
    {
        tray.ShowBalloonTip(5000, title, string.IsNullOrWhiteSpace(text) ? title : text, icon);
    }

    void Quit()
    {
        tray.Visible = false;
        ExitThread();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            bridge.Dispose();
            hotKeys.Dispose();
            buffer.Dispose();
            updateTimer.Dispose();
            tray.Dispose();
            menu.Dispose();
        }
        base.Dispose(disposing);
    }
}
