using System.Collections.Specialized;
using System.Diagnostics;

namespace Ember;

public static class Actions
{
    public static void CopyFile(string path)
    {
        var files = new StringCollection { path };
        var data = new DataObject();
        data.SetFileDropList(files);
        if (path.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
        {
            using var image = Image.FromFile(path);
            data.SetImage(new Bitmap(image));
        }
        Clipboard.SetDataObject(data, true);
    }

    public static async Task<string> CopyLinkAsync(string path)
    {
        var link = await Uploader.UploadAsync(path);
        Clipboard.SetText(link);
        return link;
    }

    public static void Open(string path) =>
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });

    public static void ShowInFolder(string path) =>
        Process.Start("explorer.exe", $"/select,\"{path}\"");

    public static void OpenFolder(string folder)
    {
        Directory.CreateDirectory(folder);
        Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
    }
}
