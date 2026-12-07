namespace Ember;

// The small panel that appears above the tray after a clip or screenshot is saved.
public sealed class ResultPopup : Form
{
    readonly string path;
    readonly Label status;
    readonly System.Windows.Forms.Timer hideTimer = new() { Interval = 8000 };

    public ResultPopup(string path, bool copied)
    {
        this.path = path;
        Theme.Apply(this);
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(16, 14, 16, 14);

        var isClip = path.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase);
        var layout = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            AutoSize = true,
            WrapContents = false,
        };

        layout.Controls.Add(new Label
        {
            Text = isClip ? "Clip saved" : "Screenshot saved",
            Font = Theme.Heading,
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 2),
        });
        status = Theme.Caption(copied ? $"{Path.GetFileName(path)} is on the clipboard" : Path.GetFileName(path));
        status.MaximumSize = new Size(340, 0);
        layout.Controls.Add(status);

        var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        var copy = Theme.QuietButton("Copy");
        var link = Theme.AccentButton("Copy Link");
        var show = Theme.QuietButton("Show in folder");
        copy.Click += (_, _) => Run(() =>
        {
            Actions.CopyFile(path);
            status.Text = "Copied to the clipboard";
        });
        link.Click += async (_, _) =>
        {
            link.Enabled = false;
            hideTimer.Stop();
            status.Text = "Uploading...";
            try
            {
                await Actions.CopyLinkAsync(path);
                status.Text = "Link copied";
            }
            catch (Exception ex)
            {
                status.Text = ex.Message;
            }
            link.Enabled = true;
            hideTimer.Start();
        };
        show.Click += (_, _) => Run(() => Actions.ShowInFolder(path));
        buttons.Controls.AddRange([copy, link, show]);
        layout.Controls.Add(buttons);
        Controls.Add(layout);

        hideTimer.Tick += (_, _) =>
        {
            if (!Bounds.Contains(Cursor.Position)) Close();
        };
    }

    void Run(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            status.Text = ex.Message;
        }
    }

    protected override bool ShowWithoutActivation => true;

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        var area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 720);
        Location = new Point(area.Right - Width - 16, area.Bottom - Height - 16);
        hideTimer.Start();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var pen = new Pen(Theme.Border);
        e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) hideTimer.Dispose();
        base.Dispose(disposing);
    }

    public string FilePath => path;
}
