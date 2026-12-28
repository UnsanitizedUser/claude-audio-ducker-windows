namespace ClaudeAudioDucker;

internal sealed class SettingsDialog : Form
{
    private readonly Options original;
    private readonly CheckBox speech;
    private readonly CheckBox startup;
    private readonly CheckBox updates;
    private readonly NumericUpDown reduction;
    private readonly NumericUpDown maximumVolume;
    private readonly NumericUpDown fade;

    public SettingsDialog(Options options, bool startWithWindows)
    {
        original = options;
        Text = "Claude Audio Ducker";
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Font;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        AutoSize = true;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;

        speech = new CheckBox { Text = "Lower volume while Claude &speaks (read aloud)", AutoSize = true,
            Checked = options.DuckForSpeech };
        startup = new CheckBox { Text = "Start with &Windows", AutoSize = true, Checked = startWithWindows };
        updates = new CheckBox { Text = "Check GitHub for &updates automatically", AutoSize = true,
            Checked = options.CheckForUpdates };
        reduction = new NumericUpDown { Maximum = 100, Increment = 5, Value = options.Reduction, Width = 90,
            AccessibleName = "Volume reduction in percent" };
        maximumVolume = new NumericUpDown { Maximum = 100, Increment = 5, Value = options.MaximumVolume,
            Width = 90, AccessibleName = "Maximum volume for other apps in percent" };
        fade = new NumericUpDown { Minimum = 100, Maximum = 2000, Increment = 50, Value = options.FadeMilliseconds,
            Width = 90, AccessibleName = "Transition duration in milliseconds" };
        var content = new TableLayoutPanel
        {
            AutoSize = true,
            ColumnCount = 2,
            Dock = DockStyle.Fill,
            Padding = new Padding(16)
        };

        // Rows are filled from top to bottom; a control without a partner spans both columns.
        int row = 0;
        void AddRow(Control control, Control? value = null)
        {
            content.Controls.Add(control, 0, row);
            if (value is null)
                content.SetColumnSpan(control, 2);
            else
                content.Controls.Add(value, 1, row);
            row++;
        }
        Label Caption(string text) => new() { Text = text, AutoSize = true, Anchor = AnchorStyles.Left };
        Label Heading(string text) => new() { Text = text, AutoSize = true, Font = new Font(Font, FontStyle.Bold),
            Margin = new Padding(3, row == 0 ? 0 : 12, 3, 3) };

        AddRow(Heading("Volume"));
        AddRow(Caption("&Reduction (%)"), reduction);
        AddRow(Caption("&Maximum volume (%)"), maximumVolume);
        AddRow(Caption("100% leaves the volume limit unrestricted."));
        AddRow(Caption("&Transition (ms)"), fade);
        AddRow(Heading("Beta"));
        AddRow(speech);
        AddRow(Heading("General"));
        AddRow(startup);
        AddRow(updates);

        var ok = new Button { Text = "Save", AutoSize = true, DialogResult = DialogResult.OK };
        var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        var buttons = new FlowLayoutPanel { AutoSize = true, Anchor = AnchorStyles.Right, WrapContents = false };
        buttons.Controls.AddRange([ok, cancel]);
        AddRow(buttons);
        Controls.Add(content);

        AcceptButton = ok;
        CancelButton = cancel;
    }

    public bool StartWithWindows => startup.Checked;

    public Options Selection => original with
    {
        DuckForSpeech = speech.Checked,
        CheckForUpdates = updates.Checked,
        Reduction = (int)reduction.Value,
        MaximumVolume = (int)maximumVolume.Value,
        FadeMilliseconds = (int)fade.Value
    };
}
