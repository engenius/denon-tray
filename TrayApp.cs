using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using Microsoft.Win32;

namespace DenonTray;

sealed class TrayApp : ApplicationContext
{
    enum FlyoutOpenReason { None, Icon, VolumeChange }

    const string RunKeyName = "DenonTray";

    readonly NotifyIcon _icon;
    readonly VolumeFlyout _flyout;
    readonly SynchronizationContext _ui;
    readonly System.Windows.Forms.Timer _sendTimer;
    readonly System.Windows.Forms.Timer _flyoutHideTimer;
    readonly System.Windows.Forms.Timer _rediscoverTimer;
    readonly ToolStripMenuItem _muteMenuItem;
    readonly Config _config;
    readonly GlobalHotkeys _globalHotkeys;
    DenonClient? _denon;
    IntPtr _currentIconHandle;
    double? _pendingVolume;
    bool _dialogOpen;
    bool _balloonIsLimiter;
    FlyoutOpenReason _flyoutOpenReason;
    int _trayWheelChangesPending;
    long _lastTrayWheelTick;
    long _disconnectedSinceTick = -1;
    long _lastAutoDiscoverTick;
    long _lastLimitNoticeTick;

    public TrayApp()
    {
        _flyout = new VolumeFlyout();
        _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        _config = Config.Load();

        _muteMenuItem = new ToolStripMenuItem("Mute", null, (_, _) => ToggleMute());
        var startupItem = new ToolStripMenuItem("Start with Windows", null, (_, _) => ToggleStartup());
        var menu = new ContextMenuStrip();
        menu.Items.Add(_muteMenuItem);
        menu.Items.Add(new ToolStripMenuItem("Volume Limiter…", null, (_, _) => ShowLimiterDialog()));
        menu.Items.Add(new ToolStripMenuItem("Select Receiver…", null, (_, _) => ShowPicker(null)));
        menu.Items.Add(new ToolStripMenuItem("Open Web UI", null, (_, _) => OpenWebUi()));
        menu.Items.Add(startupItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("Exit", null, (_, _) => ExitApp()));
        menu.Opening += (_, _) => startupItem.Checked = IsStartupEnabled();

        _icon = new NotifyIcon
        {
            ContextMenuStrip = menu,
            Visible = true,
        };
        _icon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) ToggleFlyout();
        };
        _icon.BalloonTipClicked += (_, _) =>
        {
            if (_balloonIsLimiter) ShowLimiterDialog();
        };

        // Throttles slider drags so the receiver isn't flooded with MV commands.
        _sendTimer = new System.Windows.Forms.Timer { Interval = 80 };
        _sendTimer.Tick += (_, _) =>
        {
            if (_pendingVolume is double v && _denon is not null)
            {
                _pendingVolume = null;
                _ = _denon.SetVolume(v);
            }
            else
            {
                _sendTimer.Stop();
            }
        };

        _flyoutHideTimer = new System.Windows.Forms.Timer { Interval = 2000 };
        _flyoutHideTimer.Tick += (_, _) =>
        {
            if (_flyoutOpenReason != FlyoutOpenReason.VolumeChange)
            {
                _flyoutHideTimer.Stop();
                return;
            }
            if (_flyout.Bounds.Contains(Cursor.Position))
            {
                _flyoutHideTimer.Stop();
                return;
            }
            _flyoutHideTimer.Stop();
            _flyout.KeepVisible = false;
            _flyout.Hide();
        };
        _flyout.MouseEnter += (_, _) => _flyoutHideTimer.Stop();
        _flyout.MouseLeave += (_, _) => ResumeFlyoutHideTimerWhenPointerLeaves();
        foreach (Control control in _flyout.Controls)
        {
            control.MouseEnter += (_, _) => _flyoutHideTimer.Stop();
            control.MouseLeave += (_, _) => ResumeFlyoutHideTimerWhenPointerLeaves();
        }

        // If the cached address stops working (e.g. DHCP gave the receiver a
        // new IP), quietly rediscover and follow the same device by its UDN.
        _rediscoverTimer = new System.Windows.Forms.Timer { Interval = 10_000 };
        _rediscoverTimer.Tick += (_, _) => MaybeAutoRediscover();
        _rediscoverTimer.Start();

        _flyout.VolumeRequested += v =>
        {
            KeepFlyoutVisibleAfterVolumeChange();
            if (_denon is null) return;
            if (_config.LimiterEnabled && v > _config.VolumeLimit)
            {
                v = _config.VolumeLimit;
                NotifyLimiterEngaged();
            }
            _pendingVolume = v;
            if (!_sendTimer.Enabled)
            {
                _sendTimer.Start();
                _pendingVolume = null;
                _ = _denon.SetVolume(v);
            }
        };
        _flyout.MuteToggleRequested += ToggleMute;

        WheelHook.Wheel += OnGlobalWheel;
        WheelHook.Install();
        _globalHotkeys = new GlobalHotkeys();
        _globalHotkeys.Pressed += OnGlobalHotkey;
        if (!_globalHotkeys.TryInstall(out int hotkeyError))
        {
            _globalHotkeys.Dispose();
            _icon.ShowBalloonTip(5000, "Global hotkeys unavailable",
                $"Could not register F13, F14, and F15: {new Win32Exception(hotkeyError).Message}",
                ToolTipIcon.Warning);
        }

        RefreshUi();

        if (_config.Host is { Length: > 0 } host) ConnectTo(host);
        else _ = StartupDiscoveryAsync();
    }

    void ConnectTo(string host)
    {
        _denon?.Dispose();
        _disconnectedSinceTick = Environment.TickCount64;
        _denon = new DenonClient(host);
        bool initialVolumeReceived = false;
        _denon.VolumeChanged += _ => _ui.Post(_ =>
        {
            if (!initialVolumeReceived)
            {
                initialVolumeReceived = true;
                RefreshUi();
                return;
            }
            if (ConsumeTrayWheelVolumeChange())
            {
                RefreshUi();
                return;
            }
            KeepFlyoutVisibleAfterVolumeChange();
            RefreshUi();
        }, null);
        _denon.MuteChanged += _ => _ui.Post(_ => RefreshUi(), null);
        _denon.ConnectionChanged += ok => _ui.Post(_ =>
        {
            _disconnectedSinceTick = ok ? -1 : Environment.TickCount64;
            RefreshUi();
        }, null);
        _denon.Start();
        RefreshUi();
    }

    void SetHost(SsdpDiscovery.Receiver receiver)
    {
        _config.Host = receiver.Host;
        _config.Name = receiver.Name;
        _config.Udn = receiver.Udn;
        _config.Save();
        ConnectTo(receiver.Host);
    }

    void SetHostManual(string host)
    {
        _config.Host = host;
        _config.Name = null;
        _config.Udn = null;
        _config.Save();
        ConnectTo(host);
    }

    // First run with no config: auto-connect if exactly one receiver answers,
    // otherwise let the user choose (or type a host).
    async Task StartupDiscoveryAsync()
    {
        List<SsdpDiscovery.Receiver> found;
        try { found = await SsdpDiscovery.FindAsync(TimeSpan.FromSeconds(3)); }
        catch { found = []; }

        _ui.Post(_ =>
        {
            if (found.Count == 1)
            {
                SetHost(found[0]);
                ShowInfoBalloon($"Connected to {found[0].Name} ({found[0].Host})");
            }
            else
            {
                ShowPicker(found);
            }
        }, null);
    }

    void MaybeAutoRediscover()
    {
        if (_denon is null || _denon.Connected || _disconnectedSinceTick < 0) return;
        long now = Environment.TickCount64;
        if (now - _disconnectedSinceTick < 20_000) return;
        if (now - _lastAutoDiscoverTick < 60_000) return;
        _lastAutoDiscoverTick = now;
        _ = AutoRediscoverAsync();
    }

    async Task AutoRediscoverAsync()
    {
        List<SsdpDiscovery.Receiver> found;
        try { found = await SsdpDiscovery.FindAsync(TimeSpan.FromSeconds(3)); }
        catch { return; }

        _ui.Post(_ =>
        {
            if (_denon is null || _denon.Connected) return;
            var match = (_config.Udn is { Length: > 0 } udn
                            ? found.Find(r => r.Udn == udn) : null)
                        ?? (found.Count == 1 ? found[0] : null);
            if (match is null ||
                string.Equals(match.Host, _config.Host, StringComparison.OrdinalIgnoreCase))
                return;
            SetHost(match);
            ShowInfoBalloon($"{match.Name} found at new address {match.Host}");
        }, null);
    }

    void ShowInfoBalloon(string message)
    {
        _balloonIsLimiter = false;
        _icon.ShowBalloonTip(3000, "DenonTray", message, ToolTipIcon.Info);
    }

    void NotifyLimiterEngaged()
    {
        if (Environment.TickCount64 - _lastLimitNoticeTick < 5000) return;
        _lastLimitNoticeTick = Environment.TickCount64;
        _balloonIsLimiter = true;
        _icon.ShowBalloonTip(4000, "Volume limiter engaged",
            $"Capped at {_config.VolumeLimit:0.#} ({_config.VolumeLimit - 80:+0.#;-0.#;0} dB). " +
            "Click here to adjust or disable the limiter.",
            ToolTipIcon.Warning);
    }

    void ShowLimiterDialog()
    {
        if (_dialogOpen) return;
        _dialogOpen = true;
        try
        {
            using var dlg = new LimiterDialog(_config.LimiterEnabled, _config.VolumeLimit);
            if (dlg.ShowDialog() == DialogResult.OK)
            {
                _config.LimiterEnabled = dlg.LimiterEnabled;
                _config.VolumeLimit = dlg.VolumeLimit;
                _config.Save();
                if (_config.LimiterEnabled && _denon is { Connected: true } d &&
                    d.Volume > _config.VolumeLimit)
                    _ = d.SetVolume(_config.VolumeLimit);
            }
        }
        finally
        {
            _dialogOpen = false;
        }
    }

    void ShowPicker(List<SsdpDiscovery.Receiver>? initial)
    {
        if (_dialogOpen) return;
        _dialogOpen = true;
        try
        {
            using var dlg = new ReceiverPicker(initial, _config.Host);
            if (dlg.ShowDialog() == DialogResult.OK && dlg.SelectedHost is { Length: > 0 } host)
            {
                if (dlg.SelectedReceiver is { } receiver) SetHost(receiver);
                else SetHostManual(host);
            }
        }
        finally
        {
            _dialogOpen = false;
        }
    }

    void OpenWebUi()
    {
        if (_config.Host is { Length: > 0 } host)
            Process.Start(new ProcessStartInfo($"http://{host}/") { UseShellExecute = true });
    }

    void ToggleMute()
    {
        if (_denon is not null) _ = _denon.SetMute(!_denon.Muted);
    }

    void ToggleFlyout()
    {
        if (_flyout.Visible)
        {
            _flyoutHideTimer.Stop();
            _flyout.KeepVisible = false;
            _flyoutOpenReason = FlyoutOpenReason.None;
            _flyout.Hide();
            return;
        }
        _flyout.KeepVisible = false;
        // Clicking the icon deactivates (hides) an open flyout just before this
        // click event arrives; don't instantly reopen it.
        if (Environment.TickCount64 - _flyout.LastHiddenTick < 300) return;
        RefreshUi();
        _flyout.ShowNear(Cursor.Position);
        _flyoutOpenReason = FlyoutOpenReason.Icon;
    }

    void KeepFlyoutVisibleAfterVolumeChange()
    {
        if (_flyout.Visible && _flyoutOpenReason == FlyoutOpenReason.Icon) return;
        _flyoutOpenReason = FlyoutOpenReason.VolumeChange;
        _flyout.KeepVisible = true;
        if (!_flyout.Visible)
        {
            Rectangle tray = GetTrayIconRect();
            Point anchor = tray.IsEmpty ? Cursor.Position
                : new Point(tray.Left + tray.Width / 2, tray.Top + tray.Height / 2);
            _flyout.ShowNear(anchor);
        }
        _flyoutHideTimer.Stop();
        if (!_flyout.Bounds.Contains(Cursor.Position)) _flyoutHideTimer.Start();
    }

    void ResumeFlyoutHideTimerWhenPointerLeaves()
    {
        if (_flyoutOpenReason != FlyoutOpenReason.VolumeChange ||
            !_flyout.KeepVisible || _flyout.Bounds.Contains(Cursor.Position)) return;
        _flyoutHideTimer.Stop();
        _flyoutHideTimer.Start();
    }

    bool OnGlobalWheel(Point screenPoint, int delta)
    {
        bool overTray = GetTrayIconRect().Contains(screenPoint);
        bool overFlyout = _flyout.Visible && _flyout.Bounds.Contains(screenPoint);
        if (!overTray && !overFlyout) return false;
        if (_denon is null) return true;
        if (overTray && !overFlyout)
        {
            Interlocked.Increment(ref _trayWheelChangesPending);
            Interlocked.Exchange(ref _lastTrayWheelTick, Environment.TickCount64);
        }

        int direction = delta > 0 ? 1 : -1;
        double current = _pendingVolume ?? _denon.Volume;
        double fraction = current - Math.Floor(current);
        double next = Math.Abs(fraction - 0.5) < 0.001
            ? direction > 0 ? Math.Ceiling(current) : Math.Floor(current)
            : current + direction;

        if (_config.LimiterEnabled && direction > 0 && next > _config.VolumeLimit)
        {
            next = _config.VolumeLimit;
            NotifyLimiterEngaged();
        }

        next = Math.Clamp(next, 0, _denon.MaxVolume);
        _pendingVolume = next;
        if (!_sendTimer.Enabled)
        {
            _sendTimer.Start();
            _pendingVolume = null;
            _ = _denon.SetVolume(next);
        }
        return true;
    }

    void OnGlobalHotkey(uint key)
    {
        if (key == GlobalHotkeys.F13)
        {
            ToggleMute();
            return;
        }

        if (_denon is null) return;
        double direction = key == GlobalHotkeys.F14 ? -1 : 1;
        double current = _pendingVolume ?? _denon.Volume;
        double fraction = current - Math.Floor(current);
        double next = Math.Abs(fraction - 0.5) < 0.001
            ? direction > 0 ? Math.Ceiling(current) : Math.Floor(current)
            : current + direction;
        next = Math.Clamp(next, 0, _denon.MaxVolume);
        if (_config.LimiterEnabled && direction > 0 && next > _config.VolumeLimit)
        {
            next = _config.VolumeLimit;
            NotifyLimiterEngaged();
        }

        KeepFlyoutVisibleAfterVolumeChange();
        _pendingVolume = next;
        if (!_sendTimer.Enabled)
        {
            _sendTimer.Start();
            _pendingVolume = null;
            _ = _denon.SetVolume(next);
        }
    }

    bool ConsumeTrayWheelVolumeChange()
    {
        if (Environment.TickCount64 - Interlocked.Read(ref _lastTrayWheelTick) > 1500)
        {
            Interlocked.Exchange(ref _trayWheelChangesPending, 0);
            return false;
        }

        while (true)
        {
            int pending = Volatile.Read(ref _trayWheelChangesPending);
            if (pending <= 0) return false;
            if (Interlocked.CompareExchange(ref _trayWheelChangesPending, pending - 1, pending) == pending)
                return true;
        }
    }

    void RefreshUi()
    {
        bool configured = _denon is not null;
        bool connected = _denon?.Connected ?? false;
        double vol = _denon?.Volume ?? 0;
        bool muted = _denon?.Muted ?? false;

        UpdateIcon(vol, _denon?.MaxVolume ?? 98, muted, connected);
        _icon.Text = !configured ? "Denon AVR — no receiver configured"
            : !connected ? "Denon AVR — offline"
            : $"Denon AVR — {vol:0.#} ({vol - 80:+0.#;-0.#;0} dB){(muted ? " muted" : "")}";
        _muteMenuItem.Checked = muted;
        _flyout.UpdateState(vol, _denon?.MaxVolume ?? 98, muted, connected);
    }

    void UpdateIcon(double volume, double maxVolume, bool muted, bool connected)
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.Transparent);
            Color color = connected ? Color.White : Color.Gray;
            string glyph = muted ? "\uE74F" : VolumeGlyph(volume, maxVolume, connected);
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.SingleBitPerPixel;
            // SystemDefault, SingleBitPerPixel, ClearTypeGridFit
            using var font = new Font("Segoe Fluent Icons", 32f, FontStyle.Regular, GraphicsUnit.Pixel);
            string disabledGlyph = muted ? "\uE74F" : "\uE995";
            DrawGlyph(g, disabledGlyph, font, Color.FromArgb(0x49, 0x49, 0x49));
            DrawGlyph(g, glyph, font, color);
        }

        IntPtr newHandle = bmp.GetHicon();
        _icon.Icon = Icon.FromHandle(newHandle);
        if (_currentIconHandle != IntPtr.Zero) Native.DestroyIcon(_currentIconHandle);
        _currentIconHandle = newHandle;
    }

    static void DrawGlyph(Graphics graphics, string glyph, Font font, Color color)
    {
        using var brush = new SolidBrush(color);
        var size = graphics.MeasureString(glyph, font);
        graphics.DrawString(glyph, font, brush,
            (32 - size.Width) / 2, (32 - size.Height) / 2 + 2);
    }

    static string VolumeGlyph(double volume, double maxVolume, bool connected)
    {
        if (!connected || maxVolume <= 0 || volume <= 0) return "\uE992";
        int waves = Math.Clamp((int)Math.Ceiling(volume / maxVolume * 3), 1, 3);
        return char.ConvertFromUtf32(0xE992 + waves);
    }

    Rectangle GetTrayIconRect()
    {
        try
        {
            var t = typeof(NotifyIcon);
            const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
            var idField = t.GetField("_id", flags) ?? t.GetField("id", flags);
            var windowField = t.GetField("_window", flags) ?? t.GetField("window", flags);
            if (idField is null || windowField is null) return Rectangle.Empty;
            var window = (NativeWindow)windowField.GetValue(_icon)!;
            var identifier = new Native.NOTIFYICONIDENTIFIER
            {
                cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Native.NOTIFYICONIDENTIFIER>(),
                hWnd = window.Handle,
                uID = (uint)Convert.ToInt32(idField.GetValue(_icon)!),
            };
            if (Native.Shell_NotifyIconGetRect(ref identifier, out var rc) != 0) return Rectangle.Empty;
            return Rectangle.FromLTRB(rc.Left, rc.Top, rc.Right, rc.Bottom);
        }
        catch
        {
            return Rectangle.Empty;
        }
    }

    static bool IsStartupEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
        return key?.GetValue(RunKeyName) is not null;
    }

    static void ToggleStartup()
    {
        using var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
        if (key.GetValue(RunKeyName) is null)
            key.SetValue(RunKeyName, $"\"{Application.ExecutablePath}\"");
        else
            key.DeleteValue(RunKeyName, throwOnMissingValue: false);
    }

    void ExitApp()
    {
        WheelHook.Uninstall();
        _globalHotkeys.Dispose();
        _rediscoverTimer.Stop();
        _flyoutHideTimer.Stop();
        _icon.Visible = false;
        _icon.Dispose();
        _denon?.Dispose();
        if (_currentIconHandle != IntPtr.Zero) Native.DestroyIcon(_currentIconHandle);
        ExitThread();
    }
}
