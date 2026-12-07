using Microsoft.VisualBasic.FileIO;

namespace Ember;

public sealed class ClipsWindow : Form
{
    readonly ListView list;
    readonly Label status;
    readonly FileSystemWatcher? watcher;

    public ClipsWindow()
    {
        Theme.Apply(this);
        Text = "Ember";
        Size = new Size(820, 540);
        MinimumSize = new Size(560, 360);
        StartPosition = FormStartPosition.CenterScreen;
        Padding = new Padding(20);

        var header = new Label
        {
            Text = "EMBER",
            Font = Theme.Title,
            ForeColor = Theme.Accent,
            AutoSize = true,
            Dock = DockStyle.Top,
            Padding = new Padding(0, 0, 0, 8),
        };

        list = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            BorderStyle = BorderStyle.None,
            BackColor = Theme.Surface,
            ForeColor = Theme.Text,
            HeaderStyle = ColumnHeaderStyle.Nonclickable,
        };
        list.Columns.Add("Name", 380);
        list.Columns.Add("Saved", 170);
        list.Columns.Add("Size", 100, HorizontalAlignment.Right);
        list.DoubleClick += (_, _) => WithSelected(Actions.Open);
        list.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Delete) DeleteSelected();
            if (e.KeyCode == Keys.C && e.Control) WithSelected(Actions.CopyFile);
        };

        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            AutoSize = true,
            Padding = new Padding(0, 12, 0, 0),
            WrapContents = false,
        };
        var open = Theme.QuietButton("Open");
        var copy = Theme.QuietButton("Copy");
        var link = Theme.AccentButton("Copy Link");
        var show = Theme.QuietButton("Show in folder");
        var delete = Theme.QuietButton("Delete");
        status = Theme.Caption("");
        status.Margin = new Padding(8, 8, 0, 0);

        open.Click += (_, _) => WithSelected(Actions.Open);
        copy.Click += (_, _) => WithSelected(path =>
        {
            Actions.CopyFile(path);
            status.Text = "Copied to the clipboard";
        });
        link.Click += async (_, _) =>
        {
            if (Selected() is not { } path) return;
            link.Enabled = false;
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
        };
        show.Click += (_, _) => WithSelected(Actions.ShowInFolder);
        delete.Click += (_, _) => DeleteSelected();
        buttons.Controls.AddRange([open, copy, link, show, delete, status]);

        Controls.Add(list);
        Controls.Add(buttons);
        Controls.Add(header);

        var folder = Settings.Current.EnsureSaveFolder();
        watcher = new FileSystemWatcher(folder) { EnableRaisingEvents = true, SynchronizingObject = this };
        watcher.Created += (_, _) => Reload();
        watcher.Deleted += (_, _) => Reload();
        watcher.Renamed += (_, _) => Reload();
        Reload();
    }

    public void Reload()
    {
        var folder = Settings.Current.SaveFolder;
        var files = Directory.Exists(folder)
            ? new DirectoryInfo(folder).EnumerateFiles()
                .Where(f => f.Extension.Equals(".mp4", StringComparison.OrdinalIgnoreCase) || f.Extension.Equals(".png", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(f => f.LastWriteTime)
                .ToList()
            : [];

        list.BeginUpdate();
        list.Items.Clear();
        foreach (var file in files)
        {
            var item = new ListViewItem(Path.GetFileNameWithoutExtension(file.Name)) { Tag = file.FullName };
            item.SubItems.Add(file.LastWriteTime.ToString("d MMM yyyy, HH:mm"));
            item.SubItems.Add(Uploader.FormatSize(file.Length));
            list.Items.Add(item);
        }
        list.EndUpdate();
        status.Text = files.Count == 0 ? "No clips yet. Press Alt+Shift+C while playing to save one." : "";
    }

    string? Selected() => list.SelectedItems.Count > 0 ? list.SelectedItems[0].Tag as string : null;

    void WithSelected(Action<string> action)
    {
        if (Selected() is not { } path) return;
        try
        {
            action(path);
        }
        catch (Exception ex)
        {
            status.Text = ex.Message;
        }
    }

    void DeleteSelected() => WithSelected(path =>
    {
        FileSystem.DeleteFile(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
        Reload();
    });

    protected override void Dispose(bool disposing)
    {
        if (disposing) watcher?.Dispose();
        base.Dispose(disposing);
    }
}
