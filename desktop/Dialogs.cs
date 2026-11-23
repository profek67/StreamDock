using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

internal class DockDialog : Form
{
    protected readonly TableLayoutPanel Fields;
    protected readonly Label ErrorLabel;

    protected DockDialog(string name, int width, int height)
    {
        Text = name; ClientSize = new Size(width, height); StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog; MinimizeBox = false; MaximizeBox = false;
        ShowInTaskbar = false; BackColor = Theme.Panel; ForeColor = Theme.Ink; Font = Theme.Body;
        Fields = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(20, 16, 20, 14) };
        Fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        Controls.Add(Fields);
        AddRow(Theme.Label(name, Theme.Title, Theme.Ink), 0);
        ErrorLabel = Theme.Label("", Theme.Small, Theme.Error);
        ErrorLabel.MaximumSize = new Size(width - 44, 0);
    }

    protected static TextBox Field(string text, string name)
    {
        return new TextBox { Text = text, AccessibleName = name, Font = Theme.Body, BorderStyle = BorderStyle.FixedSingle,
            BackColor = Theme.Background, ForeColor = Theme.Ink, Dock = DockStyle.Fill, Margin = Padding.Empty };
    }

    protected void AddRow(Control control, int gap)
    {
        control.Margin = new Padding(0, gap, 0, 0);
        Fields.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        Fields.Controls.Add(control, 0, Fields.RowCount++);
    }

    protected void AddActions(DockButton primary)
    {
        AddRow(ErrorLabel, 8);
        Fields.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        Fields.RowCount++;
        var actions = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
        var cancel = new DockButton("Cancel") { DialogResult = DialogResult.Cancel };
        actions.Controls.AddRange(new Control[] { primary, cancel });
        AddRow(actions, 9);
        AcceptButton = primary; CancelButton = cancel;
    }
}

internal sealed class AddDownloadDialog : DockDialog
{
    private readonly Backend backend;
    private readonly BrowserLink handoff;
    private readonly TextBox url;
    private readonly TextBox folder;
    private readonly TextBox filename;
    private readonly DockButton normal;
    private readonly DockButton segmented;
    private readonly Label methodHint;
    private readonly DockButton submit;
    private string method = "normal";
    private bool submitting;
    public string AddedId { get; private set; }
    public string Destination { get { return folder.Text.Trim(); } }

    public AddDownloadDialog(Backend backend, string destination, BrowserLink handoff)
        : base(handoff == null ? "New download" : "Download from browser", 550, 435)
    {
        this.backend = backend; this.handoff = handoff;
        url = Field(handoff == null ? ClipboardLink() : handoff.url, "Download link");
        folder = Field(destination, "Save in");
        filename = Field("", "File name (optional)");
        Labeled("Download link", url);
        var location = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Top, ColumnCount = 2 };
        location.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        location.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var browse = new DockButton("Browse…") { Margin = new Padding(8, 0, 0, 0) };
        browse.Click += delegate {
            using (var picker = new FolderBrowserDialog { SelectedPath = folder.Text })
                if (picker.ShowDialog(this) == DialogResult.OK) folder.Text = picker.SelectedPath;
        };
        folder.Dock = DockStyle.None; folder.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        location.Controls.Add(folder, 0, 0); location.Controls.Add(browse, 1, 0);
        Labeled("Save in", location);
        Labeled("File name (optional)", filename);

        normal = new DockButton("Normal") { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 5, 0) };
        segmented = new DockButton("Segmented") { Dock = DockStyle.Fill, Margin = new Padding(5, 0, 0, 0) };
        normal.Click += delegate { SetMethod("normal"); };
        segmented.Click += delegate { SetMethod("segmented"); };
        var methods = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Top, ColumnCount = 2 };
        methods.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50)); methods.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        methods.Controls.Add(normal, 0, 0); methods.Controls.Add(segmented, 1, 0);
        Labeled("Download method", methods);
        methodHint = Theme.Label("", Theme.Small, Theme.Muted);
        methodHint.MaximumSize = new Size(504, 0);
        AddRow(methodHint, 6); SetMethod("normal");
        submit = new DockButton("Start download", true);
        submit.Click += Submit;
        AddActions(submit);
        Shown += delegate { url.Focus(); if (handoff == null) url.SelectAll(); };
        FormClosing += delegate(object sender, FormClosingEventArgs e) { if (submitting) e.Cancel = true; };
    }

    private void Labeled(string label, Control input)
    {
        AddRow(Theme.Label(label, Theme.Bold, Theme.Ink), 11);
        AddRow(input, 4);
    }

    private void SetMethod(string value)
    {
        method = value; normal.Selected = value == "normal"; segmented.Selected = !normal.Selected;
        normal.Invalidate(); segmented.Invalidate();
        methodHint.Text = normal.Selected ? "Downloads the whole file over one connection."
            : "Downloads separate parts in parallel. Falls back to one connection when needed.";
    }

    private async void Submit(object sender, EventArgs e)
    {
        if (submitting) return;
        submitting = true; submit.Enabled = false; ErrorLabel.Text = "";
        try
        {
            AddedId = await backend.Request<string>(new
            {
                action = "add", url = url.Text, folder = Destination, filename = filename.Text, method,
                request_id = handoff == null ? null : handoff.id
            });
        }
        catch (Exception error) { ErrorLabel.Text = error.Message; }
        finally { submitting = false; submit.Enabled = true; }
        if (AddedId != null) { DialogResult = DialogResult.OK; Close(); }
    }

    private static string ClipboardLink()
    {
        try
        {
            if (!Clipboard.ContainsText()) return "";
            string text = Clipboard.GetText().Trim();
            Uri uri;
            if (!text.Any(Char.IsWhiteSpace) && Uri.TryCreate(text, UriKind.Absolute, out uri)
                && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)) return text;
        }
        catch (System.Runtime.InteropServices.ExternalException) { }
        return "";
    }
}

internal sealed class SettingsDialog : DockDialog
{
    private readonly Backend backend;
    private readonly TextBox[] inputs;
    private readonly Label connections;
    private readonly DockButton save;
    private bool saving;

    public SettingsDialog(Backend backend, DashboardState state) : base("Transfer settings", 510, 345)
    {
        this.backend = backend;
        Preferences current = state.settings;
        string[] names = { "Active downloads", "Connections per segmented download", "Connections per host", "Total speed limit (KiB/s, 0 for unlimited)" };
        int[] values = { current.active, current.workers, current.per_host, current.speed_kib };
        inputs = new TextBox[names.Length];
        for (int i = 0; i < names.Length; i++)
        {
            var row = new TableLayoutPanel { ColumnCount = 2, Dock = DockStyle.Top, AutoSize = true };
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 84));
            var name = Theme.Label(names[i], Theme.Body, Theme.Ink);
            name.Anchor = AnchorStyles.Left;
            inputs[i] = Field(values[i].ToString(), names[i]);
            row.Controls.Add(name, 0, 0); row.Controls.Add(inputs[i], 1, 0);
            AddRow(row, 10);
        }
        AddRow(Theme.Label("Open connections by host", Theme.Bold, Theme.Ink), 15);
        connections = Theme.Label("", Theme.Small, Theme.Muted);
        connections.AutoSize = false; connections.Dock = DockStyle.Top; connections.AutoEllipsis = true; connections.Height = 30;
        AddRow(connections, 4); UpdateConnections(state.connections);
        save = new DockButton("Save settings", true);
        save.Click += Save;
        AddActions(save);
        FormClosing += delegate(object sender, FormClosingEventArgs e) { if (saving) e.Cancel = true; };
    }

    public void UpdateConnections(Dictionary<string, int> hosts)
    {
        connections.Text = hosts.Count == 0 ? "No open connections."
            : String.Join("  ·  ", hosts.OrderBy(host => host.Key).Select(host => host.Key + " (" + host.Value + ")"));
    }

    private async void Save(object sender, EventArgs e)
    {
        if (saving) return;
        var values = new int[inputs.Length];
        for (int i = 0; i < inputs.Length; i++)
            if (!Int32.TryParse(inputs[i].Text, out values[i]))
            {
                ErrorLabel.Text = "Enter a whole number for each setting."; inputs[i].Focus(); return;
            }
        saving = true; save.Enabled = false; ErrorLabel.Text = "";
        bool saved = false;
        try
        {
            await backend.Request<object>(new { action = "settings", settings = new Preferences
                { active = values[0], workers = values[1], per_host = values[2], speed_kib = values[3] } });
            saved = true;
        }
        catch (Exception error) { ErrorLabel.Text = error.Message; }
        finally { saving = false; save.Enabled = true; }
        if (saved) { DialogResult = DialogResult.OK; Close(); }
    }
}
