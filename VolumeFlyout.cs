namespace DenonTray;

// Borderless popup with a vertical slider, styled after the classic Windows
// volume flyout. Hides itself when it loses focus.
sealed class VolumeFlyout : Form
{
    public event Action<double>? VolumeRequested;
    public event Action? MuteToggleRequested;

    public long LastHiddenTick { get; private set; }
    public bool KeepVisible { get; set; }

    readonly TrackBar _bar;
    readonly Label _volLabel;
    readonly Label _dbLabel;
    readonly Button _muteButton;
    bool _updating;
    bool _dragging;

    public VolumeFlyout()
    {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        BackColor = Color.FromArgb(32, 32, 32);
        ClientSize = new Size(80, 290);
        // Without an explicit MinimumSize, DefWindowProc clamps the width up to
        // SM_CXMINTRACK (~136px), leaving dead space right of the slider.
        MinimumSize = Size;
        MaximumSize = Size;

        _volLabel = new Label
        {
            Text = "--",
            ForeColor = Color.White,
            Font = new Font("Segoe UI", 16f, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleCenter,
            Bounds = new Rectangle(0, 8, 80, 32),
        };

        _dbLabel = new Label
        {
            Text = "",
            ForeColor = Color.Gray,
            Font = new Font("Segoe UI", 8.5f),
            TextAlign = ContentAlignment.MiddleCenter,
            Bounds = new Rectangle(0, 40, 80, 18),
        };

        _bar = new FocuslessTrackBar
        {
            Orientation = Orientation.Vertical,
            TickStyle = TickStyle.None,
            Minimum = 0,
            Maximum = 196,   // half-dB units, replaced by MVMAX once known
            SmallChange = 1,
            LargeChange = 10,
            // x offsets the channel, which the control draws left-of-center
            // (it reserves tick space on the right even with TickStyle.None)
            Bounds = new Rectangle(30, 62, 45, 180),
        };
        _bar.ValueChanged += (_, _) =>
        {
            if (_updating) return;
            VolumeRequested?.Invoke(_bar.Value / 2.0);
        };
        // While the user is holding the thumb, incoming receiver echoes must not
        // be written back into the slider or it fights the drag.
        _bar.MouseDown += (_, _) => _dragging = true;
        _bar.MouseUp += (_, _) =>
        {
            _dragging = false;
            VolumeRequested?.Invoke(_bar.Value / 2.0);
        };
        _bar.MouseCaptureChanged += (_, _) => _dragging = false;

        _muteButton = new Button
        {
            FlatStyle = FlatStyle.Flat,
            ForeColor = Color.White,
            Font = new Font("Segoe MDL2 Assets", 12f),
            Text = "",
            Bounds = new Rectangle(24, 250, 32, 32),
            TabStop = false,
        };
        _muteButton.FlatAppearance.BorderSize = 0;
        _muteButton.FlatAppearance.MouseOverBackColor = Color.FromArgb(55, 55, 55);
        _muteButton.Click += (_, _) => MuteToggleRequested?.Invoke();

        Controls.AddRange([_volLabel, _dbLabel, _bar, _muteButton]);
    }

    public void UpdateState(double volume, double maxVolume, bool muted, bool connected)
    {
        _updating = true;
        try
        {
            int max = (int)Math.Round(maxVolume * 2);
            if (_bar.Maximum != max) _bar.Maximum = max;
            if (!_dragging)
                _bar.Value = Math.Clamp((int)Math.Round(volume * 2), 0, max);
            _bar.Enabled = connected;

            _volLabel.Text = connected ? volume.ToString("0.#") : "--";
            _volLabel.ForeColor = muted ? Color.Orange : Color.White;
            _dbLabel.Text = connected ? $"{volume - 80:+0.#;-0.#;0} dB" : "offline";
            _muteButton.Text = muted ? "" : "";
            _muteButton.ForeColor = muted ? Color.Orange : Color.White;
        }
        finally
        {
            _updating = false;
        }
    }

    public void ShowNear(Point anchor)
    {
        var area = Screen.FromPoint(anchor).WorkingArea;
        int x = Math.Clamp(anchor.X - Width / 2, area.Left + 8, area.Right - Width - 8);
        int y = area.Bottom - Height - 8;
        Location = new Point(x, y);
        Show();
        Activate();
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        if (KeepVisible) return;
        LastHiddenTick = Environment.TickCount64;
        Hide();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape)
        {
            Hide();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
        }
        base.OnFormClosing(e);
    }
}

sealed class FocuslessTrackBar : TrackBar
{
    const int WmSetFocus = 0x0007;

    public FocuslessTrackBar()
    {
        SetStyle(ControlStyles.Selectable, false);
        TabStop = false;
    }

    protected override bool ShowFocusCues => false;

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmSetFocus) return;
        base.WndProc(ref m);
    }
}
