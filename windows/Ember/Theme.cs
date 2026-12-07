using System.Reflection;

namespace Ember;

public static class Theme
{
    public static readonly Color Background = Color.FromArgb(20, 20, 22);
    public static readonly Color Surface = Color.FromArgb(30, 30, 34);
    public static readonly Color Border = Color.FromArgb(52, 52, 58);
    public static readonly Color Text = Color.FromArgb(236, 236, 239);
    public static readonly Color Muted = Color.FromArgb(154, 154, 163);
    public static readonly Color Accent = Color.FromArgb(242, 107, 29);
    public static readonly Color OnAccent = Color.FromArgb(17, 17, 17);

    public static readonly Font Body = new("Segoe UI", 9.75f);
    public static readonly Font Heading = new("Segoe UI Semibold", 12f);
    public static readonly Font Title = new("Segoe UI", 20f, FontStyle.Bold);

    static Icon? icon;

    public static Icon AppIcon
    {
        get
        {
            if (icon != null) return icon;
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Ember.ico");
            icon = stream != null ? new Icon(stream) : SystemIcons.Application;
            return icon;
        }
    }

    public static void Apply(Form form)
    {
        form.BackColor = Background;
        form.ForeColor = Text;
        form.Font = Body;
        form.Icon = AppIcon;
    }

    public static Button AccentButton(string text)
    {
        var button = QuietButton(text);
        button.BackColor = Accent;
        button.ForeColor = OnAccent;
        button.FlatAppearance.BorderColor = Accent;
        button.Font = new Font(Body, FontStyle.Bold);
        return button;
    }

    public static Button QuietButton(string text) => new()
    {
        Text = text,
        AutoSize = true,
        FlatStyle = FlatStyle.Flat,
        BackColor = Surface,
        ForeColor = Text,
        Padding = new Padding(8, 3, 8, 3),
        Margin = new Padding(0, 0, 8, 0),
        Cursor = Cursors.Hand,
        FlatAppearance = { BorderColor = Border },
    };

    public static Label Caption(string text) => new()
    {
        Text = text,
        AutoSize = true,
        ForeColor = Muted,
        Margin = new Padding(0, 2, 0, 8),
    };
}
