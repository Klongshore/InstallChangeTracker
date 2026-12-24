namespace InstallChangeTracker.App.Ui;

/// <summary>Asks for one line of text, such as a snapshot's name.</summary>
internal sealed class PromptForm : Form
{
    private readonly TextBox _text = new() { Dock = DockStyle.Top };

    private PromptForm(string title, string question, string initial)
    {
        Text = title;
        Icon = AppServices.AppIcon;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = MaximizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(420, 120);
        Padding = new Padding(12);

        _text.Text = initial;
        var label = new Label { Text = question, Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(0, 0, 0, 6) };
        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, AutoSize = true };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, AutoSize = true };
        buttons.Controls.AddRange([cancel, ok]);
        Controls.Add(_text);
        Controls.Add(label);
        Controls.Add(buttons);
        AcceptButton = ok;
        CancelButton = cancel;
        Shown += (_, _) => _text.SelectAll();
    }

    public static string? Ask(IWin32Window owner, string title, string question, string initial)
    {
        using var form = new PromptForm(title, question, initial);
        return form.ShowDialog(owner) == DialogResult.OK && form._text.Text.Trim().Length > 0 ? form._text.Text.Trim() : null;
    }
}
