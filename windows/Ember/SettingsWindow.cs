namespace Ember;

public sealed class SettingsWindow : Form
{
    readonly ComboBox clipLength = DropDown();
    readonly ComboBox quality = DropDown();
    readonly ComboBox display = DropDown();
    readonly CheckBox microphone = Check("Record my microphone as a second audio track");
    readonly ComboBox microphoneDevice = DropDown();
    readonly CheckBox startBuffer = Check("Start clipping when Ember opens");
    readonly TextBox saveFolder = Field();
    readonly CheckBox copyAfter = Check("Copy clips to the clipboard after saving");
    readonly CheckBox playSound = Check("Play a sound when a clip is saved");
    readonly TextBox token = Field();
    readonly TextBox endpoint = Field();
    readonly CheckBox shrink = Check("Shrink shared clips to 1080p (saved clips stay full quality)");
    readonly CheckBox startWithWindows = Check("Open Ember when I sign in to Windows");
    readonly List<(string Id, string Name)> microphones = [];

    public event Action? Saved;

    public SettingsWindow(string encoderName)
    {
        Theme.Apply(this);
        Text = "Ember Settings";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(20);

        var settings = Settings.Current;
        token.UseSystemPasswordChar = true;

        clipLength.Items.AddRange([.. Settings.ClipLengths.Select(s => (object)$"{s} seconds")]);
        clipLength.SelectedIndex = Math.Max(0, Array.IndexOf(Settings.ClipLengths, settings.ClipSeconds));

        quality.Items.AddRange([.. Enum.GetValues<ClipQuality>().Select(q => (object)$"{q.Label()} at 60 fps")]);
        quality.SelectedIndex = (int)settings.Quality;

        var screens = Screen.AllScreens;
        for (var i = 0; i < screens.Length; i++)
        {
            var bounds = screens[i].Bounds;
            display.Items.Add($"Display {i + 1}: {bounds.Width} x {bounds.Height}{(screens[i].Primary ? " (main)" : "")}");
        }
        display.SelectedIndex = Math.Clamp(settings.DisplayIndex, 0, Math.Max(0, display.Items.Count - 1));

        microphoneDevice.Items.Add("Windows default microphone");
        try
        {
            microphones.AddRange(AudioPipe.Microphones());
        }
        catch (Exception)
        {
        }
        foreach (var mic in microphones) microphoneDevice.Items.Add(mic.Name);
        var micIndex = microphones.FindIndex(m => m.Id == settings.MicrophoneId);
        microphoneDevice.SelectedIndex = micIndex + 1;
        microphone.Checked = settings.RecordsMicrophone;
        microphoneDevice.Enabled = microphone.Checked;
        microphone.CheckedChanged += (_, _) => microphoneDevice.Enabled = microphone.Checked;

        startBuffer.Checked = settings.StartsBufferOnLaunch;
        saveFolder.Text = settings.SaveFolder;
        copyAfter.Checked = settings.CopiesAfterCapture;
        playSound.Checked = settings.PlaysSaveSound;
        token.Text = settings.UploadToken;
        endpoint.Text = settings.UploadEndpoint;
        shrink.Checked = settings.ShrinksSharedClips;
        startWithWindows.Checked = Settings.StartsWithWindows;

        var browse = Theme.QuietButton("Browse");
        browse.Click += (_, _) =>
        {
            using var picker = new FolderBrowserDialog { SelectedPath = saveFolder.Text, UseDescriptionForTitle = true, Description = "Where Ember saves clips" };
            if (picker.ShowDialog(this) == DialogResult.OK) saveFolder.Text = picker.SelectedPath;
        };

        var layout = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Dock = DockStyle.Fill };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 380));

        Section(layout, "Clipping");
        Row(layout, "Clip length", clipLength);
        Row(layout, "Quality", quality);
        Row(layout, "Display", display);
        Row(layout, "", microphone);
        Row(layout, "Microphone", microphoneDevice);
        Row(layout, "", startBuffer);
        Row(layout, "", Theme.Caption($"Hotkeys: Alt+Shift+C saves a clip, Alt+Shift+S takes a screenshot. Encoder: {Ffmpeg.FriendlyName(encoderName)}."));

        Section(layout, "Saving");
        var folderRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        saveFolder.Width = 290;
        folderRow.Controls.AddRange([saveFolder, browse]);
        Row(layout, "Save clips to", folderRow);
        Row(layout, "", copyAfter);
        Row(layout, "", playSound);

        Section(layout, "Sharing");
        Row(layout, "Upload token", token);
        Row(layout, "Upload URL", endpoint);
        Row(layout, "", shrink);
        Row(layout, "", Theme.Caption("Nothing leaves this PC unless you press Copy Link."));

        Section(layout, "General");
        Row(layout, "", startWithWindows);
        Row(layout, "", Theme.Caption($"Ember for Windows, build {Updater.CurrentBuild}"));

        var save = Theme.AccentButton("Save");
        var cancel = Theme.QuietButton("Cancel");
        save.Click += (_, _) => SaveAndClose();
        cancel.Click += (_, _) => Close();
        var actions = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill, Margin = new Padding(0, 16, 0, 0) };
        actions.Controls.AddRange([cancel, save]);
        layout.Controls.Add(actions);
        layout.SetColumnSpan(actions, 2);

        AcceptButton = save;
        CancelButton = cancel;
        Controls.Add(layout);
    }

    void SaveAndClose()
    {
        var settings = Settings.Current;
        settings.ClipSeconds = Settings.ClipLengths[Math.Max(0, clipLength.SelectedIndex)];
        settings.Quality = (ClipQuality)Math.Max(0, quality.SelectedIndex);
        settings.DisplayIndex = Math.Max(0, display.SelectedIndex);
        settings.RecordsMicrophone = microphone.Checked;
        settings.MicrophoneId = microphoneDevice.SelectedIndex > 0 ? microphones[microphoneDevice.SelectedIndex - 1].Id : "";
        settings.StartsBufferOnLaunch = startBuffer.Checked;
        settings.SaveFolder = string.IsNullOrWhiteSpace(saveFolder.Text) ? settings.SaveFolder : saveFolder.Text.Trim();
        settings.CopiesAfterCapture = copyAfter.Checked;
        settings.PlaysSaveSound = playSound.Checked;
        settings.UploadToken = token.Text;
        settings.UploadEndpoint = string.IsNullOrWhiteSpace(endpoint.Text) ? Settings.DefaultUploadEndpoint : endpoint.Text.Trim();
        settings.ShrinksSharedClips = shrink.Checked;
        settings.Save();
        Settings.StartsWithWindows = startWithWindows.Checked;
        Saved?.Invoke();
        Close();
    }

    static void Section(TableLayoutPanel layout, string title)
    {
        var label = new Label
        {
            Text = title,
            Font = Theme.Heading,
            ForeColor = Theme.Accent,
            AutoSize = true,
            Margin = new Padding(0, layout.Controls.Count == 0 ? 0 : 14, 0, 6),
        };
        layout.Controls.Add(label);
        layout.SetColumnSpan(label, 2);
    }

    static void Row(TableLayoutPanel layout, string title, Control control)
    {
        layout.Controls.Add(new Label { Text = title, AutoSize = true, ForeColor = Theme.Muted, Margin = new Padding(0, 6, 8, 6) });
        control.Margin = new Padding(0, 3, 0, 3);
        if (control is Label caption) caption.MaximumSize = new Size(370, 0);
        layout.Controls.Add(control);
    }

    static ComboBox DropDown() => new()
    {
        DropDownStyle = ComboBoxStyle.DropDownList,
        Width = 300,
        FlatStyle = FlatStyle.Flat,
        BackColor = Theme.Surface,
        ForeColor = Theme.Text,
    };

    static CheckBox Check(string text) => new() { Text = text, AutoSize = true, ForeColor = Theme.Text };

    static TextBox Field() => new()
    {
        Width = 360,
        BorderStyle = BorderStyle.FixedSingle,
        BackColor = Theme.Surface,
        ForeColor = Theme.Text,
    };
}
