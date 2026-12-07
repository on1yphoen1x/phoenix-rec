using System.Runtime.InteropServices;

namespace Ember;

public sealed partial class HotKeys : NativeWindow, IDisposable
{
    const int WmHotKey = 0x0312;
    const uint ModAlt = 0x0001;
    const uint ModShift = 0x0004;
    const uint ModNoRepeat = 0x4000;

    readonly Dictionary<int, Action> actions = [];
    int nextId = 1;

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool RegisterHotKey(IntPtr hWnd, int id, uint modifiers, uint key);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UnregisterHotKey(IntPtr hWnd, int id);

    public HotKeys()
    {
        CreateHandle(new CreateParams());
    }

    public bool RegisterAltShift(Keys key, Action action)
    {
        var id = nextId++;
        if (!RegisterHotKey(Handle, id, ModAlt | ModShift | ModNoRepeat, (uint)key)) return false;
        actions[id] = action;
        return true;
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmHotKey && actions.TryGetValue((int)m.WParam, out var action))
        {
            action();
            return;
        }
        base.WndProc(ref m);
    }

    public void Dispose()
    {
        foreach (var id in actions.Keys) UnregisterHotKey(Handle, id);
        actions.Clear();
        DestroyHandle();
    }
}
