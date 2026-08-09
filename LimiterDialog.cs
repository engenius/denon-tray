namespace DenonTray;

// Configure the volume limiter. Disabling it requires accepting a disclaimer.
sealed class LimiterDialog : Form
{
    public bool LimiterEnabled => _enabled.Checked;
    public double VolumeLimit => (double)_limit.Value;

    readonly CheckBox _enabled;
    readonly NumericUpDown _limit;
    readonly Label _db;
    readonly bool _wasEnabled;

    public LimiterDialog(bool enabled, double limit)
    {
        _wasEnabled = enabled;
        Text = "Volume Limiter";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        TopMost = true;
        ClientSize = new Size(330, 150);
        Font = new Font("Segoe UI", 9f);

        _enabled = new CheckBox
        {
            Text = "Limit maximum volume",
            Checked = enabled,
            Bounds = new Rectangle(12, 12, 300, 24),
        };
        _enabled.CheckedChanged += (_, _) => _limit.Enabled = _enabled.Checked;

        var capLabel = new Label
        {
            Text = "Cap (absolute scale):",
            Bounds = new Rectangle(12, 49, 150, 20),
        };

        _limit = new NumericUpDown
        {
            Bounds = new Rectangle(162, 46, 70, 25),
            Minimum = 0,
            Maximum = 98,
            DecimalPlaces = 1,
            Increment = 0.5M,
            Value = (decimal)Math.Clamp(limit, 0, 98),
            Enabled = enabled,
        };
        _db = new Label { Bounds = new Rectangle(240, 49, 80, 20), ForeColor = SystemColors.GrayText };
        _limit.ValueChanged += (_, _) => UpdateDb();
        UpdateDb();

        var ok = new Button { Text = "OK", Bounds = new Rectangle(150, 110, 80, 28) };
        ok.Click += (_, _) => Accept();
        var cancel = new Button
        {
            Text = "Cancel",
            Bounds = new Rectangle(238, 110, 80, 28),
            DialogResult = DialogResult.Cancel,
        };

        AcceptButton = ok;
        CancelButton = cancel;
        Controls.AddRange([_enabled, capLabel, _limit, _db, ok, cancel]);
    }

    void UpdateDb() => _db.Text = $"{(double)_limit.Value - 80:+0.#;-0.#;0} dB";

    void Accept()
    {
        if (_wasEnabled && !_enabled.Checked)
        {
            var answer = MessageBox.Show(this,
                "With the limiter off, DenonTray will happily drive the receiver to its " +
                "maximum volume. Blown speakers, blown eardrums, and startled household " +
                "members are entirely your responsibility.\n\nDisable the limiter?",
                "Disable volume limiter?",
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (answer != DialogResult.Yes) return;
        }
        DialogResult = DialogResult.OK;
        Close();
    }
}
