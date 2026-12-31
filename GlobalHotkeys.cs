using System.Runtime.InteropServices;

namespace DenonTray;

// A hidden window receives these registrations even when another app has focus.
// F14 and F15 allow repeat messages; F13 does not repeat while held.
sealed class GlobalHotkeys : NativeWindow, IDisposable
{
    public const uint F13 = 0x7C;
    public const uint F14 = 0x7D;
    public const uint F15 = 0x7E;

    const int WM_HOTKEY = 0x0312;
    const uint MOD_NOREPEAT = 0x4000;
    const int MuteId = 1;
    const int VolumeDownId = 2;
    const int VolumeUpId = 3;

    static readonly (int Id, uint Modifiers, uint Key)[] Registrations =
    [
        (MuteId, MOD_NOREPEAT, F13),
        (VolumeDownId, 0, F14),
        (VolumeUpId, 0, F15),
    ];

    bool _installed;
    public event Action<uint>? Pressed;

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    public bool TryInstall(out int error)
    {
        error = 0;
        if (_installed) return true;

        CreateHandle(new CreateParams { Caption = "DenonTray.GlobalHotkeys" });
        foreach (var registration in Registrations)
        {
            if (RegisterHotKey(Handle, registration.Id, registration.Modifiers, registration.Key))
                continue;

            error = Marshal.GetLastWin32Error();
            UnregisterAll();
            DestroyHandle();
            return false;
        }

        _installed = true;
        return true;
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_HOTKEY)
        {
            uint key = m.WParam.ToInt32() switch
            {
                MuteId => F13,
                VolumeDownId => F14,
                VolumeUpId => F15,
                _ => 0,
            };
            if (key != 0) Pressed?.Invoke(key);
            return;
        }
        base.WndProc(ref m);
    }

    void UnregisterAll()
    {
        if (Handle == IntPtr.Zero) return;
        foreach (var registration in Registrations)
            UnregisterHotKey(Handle, registration.Id);
    }

    public void Dispose()
    {
        if (Handle != IntPtr.Zero)
        {
            UnregisterAll();
            DestroyHandle();
        }
        _installed = false;
    }
}
