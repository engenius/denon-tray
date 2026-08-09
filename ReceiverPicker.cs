namespace DenonTray;

// Modal dialog: pick a discovered receiver, rescan, or type a host manually.
sealed class ReceiverPicker : Form
{
    public string? SelectedHost { get; private set; }
    public SsdpDiscovery.Receiver? SelectedReceiver { get; private set; }

    readonly ListBox _list;
    readonly TextBox _manual;
    readonly Button _rescan;
    readonly Button _ok;
    readonly Label _status;
    List<SsdpDiscovery.Receiver> _receivers = [];
    readonly bool _scanOnShow;

    public ReceiverPicker(List<SsdpDiscovery.Receiver>? initial, string? currentHost)
    {
        Text = "Select Denon Receiver";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        TopMost = true;
        ClientSize = new Size(380, 330);
        Font = new Font("Segoe UI", 9f);

        var header = new Label
        {
            Text = "Receivers found on your network:",
            Bounds = new Rectangle(12, 12, 356, 18),
        };

        _list = new ListBox
        {
            Bounds = new Rectangle(12, 34, 356, 148),
            IntegralHeight = false,
        };
        _list.SelectedIndexChanged += (_, _) =>
        {
            if (_list.SelectedIndex >= 0)
                _manual.Text = _receivers[_list.SelectedIndex].Host;
        };
        _list.DoubleClick += (_, _) =>
        {
            if (_list.SelectedIndex >= 0) Accept();
        };

        _rescan = new Button { Text = "Rescan", Bounds = new Rectangle(12, 190, 90, 28) };
        _rescan.Click += async (_, _) => await RescanAsync();

        _status = new Label
        {
            Bounds = new Rectangle(110, 195, 258, 18),
            ForeColor = SystemColors.GrayText,
        };

        var manualLabel = new Label
        {
            Text = "Host or IP (editable):",
            Bounds = new Rectangle(12, 230, 356, 18),
        };

        _manual = new TextBox
        {
            Bounds = new Rectangle(12, 250, 356, 25),
            Text = currentHost ?? "",
        };
        _manual.TextChanged += (_, _) => _ok.Enabled = _manual.Text.Trim().Length > 0;

        _ok = new Button
        {
            Text = "OK",
            Bounds = new Rectangle(200, 290, 80, 28),
            Enabled = _manual.Text.Trim().Length > 0,
        };
        _ok.Click += (_, _) => Accept();

        var cancel = new Button
        {
            Text = "Cancel",
            Bounds = new Rectangle(288, 290, 80, 28),
            DialogResult = DialogResult.Cancel,
        };

        AcceptButton = _ok;
        CancelButton = cancel;
        Controls.AddRange([header, _list, _rescan, _status, manualLabel, _manual, _ok, cancel]);

        if (initial is not null) Populate(initial);
        else _scanOnShow = true;
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (_scanOnShow) _ = RescanAsync();
    }

    void Accept()
    {
        SelectedHost = _manual.Text.Trim();
        if (SelectedHost.Length == 0) return;
        SelectedReceiver = _receivers.Find(r =>
            string.Equals(r.Host, SelectedHost, StringComparison.OrdinalIgnoreCase));
        DialogResult = DialogResult.OK;
        Close();
    }

    async Task RescanAsync()
    {
        _rescan.Enabled = false;
        _status.Text = "Searching…";
        List<SsdpDiscovery.Receiver> found;
        try { found = await SsdpDiscovery.FindAsync(TimeSpan.FromSeconds(3)); }
        catch { found = []; }
        if (IsDisposed) return;
        Populate(found);
        _rescan.Enabled = true;
    }

    void Populate(List<SsdpDiscovery.Receiver> receivers)
    {
        _receivers = receivers;
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var r in receivers) _list.Items.Add(r.ToString());
        _list.EndUpdate();

        int current = receivers.FindIndex(r =>
            string.Equals(r.Host, _manual.Text.Trim(), StringComparison.OrdinalIgnoreCase));
        if (current >= 0) _list.SelectedIndex = current;
        else if (receivers.Count == 1) _list.SelectedIndex = 0;

        _status.Text = receivers.Count == 0
            ? "None found — enter a host manually."
            : $"{receivers.Count} receiver{(receivers.Count == 1 ? "" : "s")} found.";
    }
}
