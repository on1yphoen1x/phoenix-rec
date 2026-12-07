using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace Ember;

public enum ClipQuality
{
    Hd1080,
    Qhd1440,
    Uhd4K,
}

public static class ClipQualityInfo
{
    public static int Height(this ClipQuality quality) => quality switch
    {
        ClipQuality.Qhd1440 => 1440,
        ClipQuality.Uhd4K => 2160,
        _ => 1080,
    };

    public static int Bitrate(this ClipQuality quality) => quality switch
    {
        ClipQuality.Qhd1440 => 20_000_000,
        ClipQuality.Uhd4K => 40_000_000,
        _ => 12_000_000,
    };

    public static string Label(this ClipQuality quality) => quality switch
    {
        ClipQuality.Qhd1440 => "1440p",
        ClipQuality.Uhd4K => "4K",
        _ => "1080p",
    };
}

public sealed class Settings
{
    public static readonly string DataFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Ember");

    static readonly string FilePath = Path.Combine(DataFolder, "settings.json");
    static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public const string DefaultUploadEndpoint = "https://flint.men/clip";
    public static readonly int[] ClipLengths = [15, 30, 60, 90, 120];

    public string SaveFolder { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "Ember");
    public int ClipSeconds { get; set; } = 30;
    public ClipQuality Quality { get; set; } = ClipQuality.Hd1080;
    public int DisplayIndex { get; set; }
    public bool RecordsMicrophone { get; set; }
    public string MicrophoneId { get; set; } = "";
    public bool StartsBufferOnLaunch { get; set; } = true;
    public bool CopiesAfterCapture { get; set; } = true;
    public bool PlaysSaveSound { get; set; } = true;
    public bool ShrinksSharedClips { get; set; } = true;
    public string UploadEndpoint { get; set; } = DefaultUploadEndpoint;
    public string ProtectedUploadToken { get; set; } = "";
    public bool FirstRunDone { get; set; }

    public static Settings Current { get; private set; } = Load();

    static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings();
            }
        }
        catch (JsonException)
        {
        }
        return new Settings();
    }

    public void Save()
    {
        Directory.CreateDirectory(DataFolder);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, JsonOptions));
    }

    // The token is encrypted with DPAPI so it only decrypts for this Windows account.
    public string UploadToken
    {
        get
        {
            if (string.IsNullOrEmpty(ProtectedUploadToken)) return "";
            try
            {
                var bytes = ProtectedData.Unprotect(Convert.FromBase64String(ProtectedUploadToken), null, DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(bytes);
            }
            catch (Exception ex) when (ex is CryptographicException or FormatException)
            {
                return "";
            }
        }
        set
        {
            ProtectedUploadToken = string.IsNullOrWhiteSpace(value)
                ? ""
                : Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(value.Trim()), null, DataProtectionScope.CurrentUser));
        }
    }

    public string EnsureSaveFolder()
    {
        Directory.CreateDirectory(SaveFolder);
        return SaveFolder;
    }

    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static bool StartsWithWindows
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue("Ember") is string;
        }
        set
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value)
            {
                key.SetValue("Ember", $"\"{Environment.ProcessPath}\" --background");
            }
            else
            {
                key.DeleteValue("Ember", false);
            }
        }
    }
}
