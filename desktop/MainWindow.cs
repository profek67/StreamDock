using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed class TransferGrid : DataGridView
{
    public TransferGrid() { DoubleBuffered = true; }
}

internal sealed class MainWindow : Form
{
    private readonly Backend backend;
    private readonly TransferGrid table = new TransferGrid();
    private readonly TransferDetails details = new TransferDetails();
    private readonly MetricCard speed = new MetricCard("Download speed", Theme.Amber, true);
    private readonly MetricCard active = new MetricCard("Downloading", Theme.Violet, false);
    private readonly MetricCard complete = new MetricCard("Completed", Theme.Violet, false);
    private readonly DockButton add = new DockButton("+ New download", true, true);
    private readonly DockButton settings = new DockButton("Settings");
    private readonly Label footer = Theme.Label("", Theme.Small, Theme.Muted);
    private readonly Label empty = Theme.Label("Add a download link to get started.", Theme.Body, Theme.Muted);
    private readonly Dictionary<string, DockButton> filters = new Dictionary<string, DockButton>();
    private readonly Dictionary<string, DateTime> reveals = new Dictionary<string, DateTime>();
    private readonly Queue<double> speeds = new Queue<double>();
    private readonly Timer poll = new Timer { Interval = 250 };
    private readonly Timer motion = new Timer { Interval = 30 };
    private readonly HashSet<string> shown = new HashSet<string>();
    private HashSet<string> completed = new HashSet<string>();
    private DashboardState state;
    private string filter = "All downloads";
    private string destination = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    private string pendingSelection;
    private DialogResult closeResult;
    private bool polling, rendering, closing;
    private Form dialog;
    private DateTime lastSample;

    public MainWindow(Backend backend)
    {
        this.backend = backend;
        Text = "StreamDock"; ClientSize = new Size(1200, 700); MinimumSize = new Size(950, 615);
        StartPosition = FormStartPosition.CenterScreen; BackColor = Theme.Background; ForeColor = Theme.Ink;
        KeyPreview = true; Font = Theme.Body; AutoScaleMode = AutoScaleMode.Dpi;
        Build();
        add.Click += delegate { OpenAdd(null); };
        settings.Click += delegate { OpenSettings(); };
        details.ActionRequested += TransferAction;
        poll.Tick += async delegate { await Poll(); };
        motion.Tick += delegate { Animate(DateTime.UtcNow); };
        Shown += async delegate {
            poll.Start();
            if (Theme.Motion) motion.Start();
            await Poll();
        };
        KeyDown += delegate(object sender, KeyEventArgs e) {
            if (e.Control && e.KeyCode == Keys.N) { e.SuppressKeyPress = true; OpenAdd(null); }
        };
        FormClosing += CloseWindow;
        FormClosed += delegate { poll.Dispose(); motion.Dispose(); };
    }

    private void Build()
    {
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(20, 12, 20, 9), ColumnCount = 1, RowCount = 3 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 60));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
        Controls.Add(layout);
        var header = new TableLayoutPanel { ColumnCount = 3, Dock = DockStyle.Fill, Margin = Padding.Empty };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var brand = Theme.Label("↓  StreamDock", Theme.Title, Theme.Ink);
        brand.Anchor = AnchorStyles.Left;
        add.Anchor = settings.Anchor = AnchorStyles.Right;
        add.Height = settings.Height = 40;
        settings.Enabled = false;
        header.Controls.Add(brand, 0, 0); header.Controls.Add(settings, 1, 0); header.Controls.Add(add, 2, 0);
        layout.Controls.Add(header, 0, 0);

        var split = new TableLayoutPanel { ColumnCount = 2, Dock = DockStyle.Fill, Margin = Padding.Empty };
        split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        split.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 311));
        split.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var workspace = new TableLayoutPanel { ColumnCount = 1, RowCount = 3, Dock = DockStyle.Fill, Margin = new Padding(0, 0, 11, 0) };
        workspace.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        workspace.RowStyles.Add(new RowStyle(SizeType.Absolute, 103));
        workspace.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
        workspace.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        split.Controls.Add(workspace, 0, 0);
        details.Margin = Padding.Empty; split.Controls.Add(details, 1, 0);

        var metrics = new TableLayoutPanel { ColumnCount = 3, Dock = DockStyle.Fill, Margin = Padding.Empty };
        metrics.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        metrics.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
        metrics.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
        foreach (MetricCard metric in new[] { speed, active, complete })
        {
            metric.Dock = DockStyle.Fill;
            metric.Margin = new Padding(0, 0, metric == complete ? 0 : 8, 5);
            metrics.Controls.Add(metric);
        }
        workspace.Controls.Add(metrics, 0, 0);
        var navigation = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Padding = new Padding(0, 3, 0, 0), Margin = Padding.Empty };
        foreach (string key in new[] { "All downloads", "In progress", "Paused", "Completed", "Failed" })
        {
            string choice = key;
            var button = new DockButton(choice + "  0") { Margin = new Padding(0, 0, 3, 0), Padding = new Padding(5, 1, 5, 1) };
            button.Selected = choice == filter;
            button.Click += delegate { filter = choice; if (state != null) Render(true); };
            filters[choice] = button;
            navigation.Controls.Add(button);
        }
        workspace.Controls.Add(navigation, 0, 1);

        BuildTable();
        var queue = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Panel, Margin = Padding.Empty };
        queue.Controls.Add(table); queue.Controls.Add(empty); empty.BringToFront();
        queue.Resize += delegate { empty.Location = new Point(Math.Max(8, (queue.Width - empty.Width) / 2), Math.Max(50, (queue.Height - empty.Height) / 2)); };
        workspace.Controls.Add(queue, 0, 2);
        layout.Controls.Add(split, 0, 1);
        footer.Anchor = AnchorStyles.Left;
        layout.Controls.Add(footer, 0, 2);
    }

    private void BuildTable()
    {
        table.Dock = DockStyle.Fill; table.BackgroundColor = Theme.Panel; table.BorderStyle = BorderStyle.FixedSingle; table.GridColor = Theme.Border;
        table.AllowUserToAddRows = table.AllowUserToDeleteRows = table.AllowUserToResizeRows = false;
        table.ReadOnly = true; table.MultiSelect = false; table.RowHeadersVisible = false;
        table.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        table.RowTemplate.Height = 40; table.ColumnHeadersHeight = 33; table.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        table.EnableHeadersVisualStyles = false;
        table.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle { BackColor = Theme.Raised, ForeColor = Theme.Muted, Font = Theme.Bold,
            SelectionBackColor = Theme.Raised, SelectionForeColor = Theme.Ink };
        table.DefaultCellStyle = new DataGridViewCellStyle { BackColor = Theme.Panel, ForeColor = Theme.Ink,
            SelectionBackColor = Theme.Selection, SelectionForeColor = Theme.Ink, Font = Theme.Small, Padding = new Padding(3, 0, 3, 0) };
        AddColumn("file", "File", 112, false, fill: true);
        AddColumn("status", "Status", 98, false);
        AddColumn("method", "Method", 80, false);
        AddColumn("size", "Size", 65, true);
        AddColumn("progress", "Progress", 80, true);
        AddColumn("speed", "Speed", 78, true);
        AddColumn("duration", "Time taken", 96, true);
        table.CellPainting += PaintCell;
        table.SelectionChanged += delegate { if (!rendering) details.UpdateTransfer(Selected(), closing); };
        table.CellDoubleClick += delegate(object sender, DataGridViewCellEventArgs e) {
            if (e.RowIndex >= 0) OpenTransfer(table.Rows[e.RowIndex].Tag as Transfer, true);
        };
        table.KeyDown += delegate(object sender, KeyEventArgs e) {
            if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; OpenTransfer(Selected(), true); }
        };
        table.Resize += delegate { table.Columns["size"].Visible = table.Width >= 635; };
    }

    private void AddColumn(string name, string title, int width, bool number, bool fill = false)
    {
        var column = new DataGridViewTextBoxColumn { Name = name, HeaderText = title, MinimumWidth = width, Width = width,
            AutoSizeMode = fill ? DataGridViewAutoSizeColumnMode.Fill : DataGridViewAutoSizeColumnMode.None,
            SortMode = DataGridViewColumnSortMode.NotSortable };
        if (number) column.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
        table.Columns.Add(column);
    }

    private void PaintCell(object sender, DataGridViewCellPaintingEventArgs e)
    {
        if (e.RowIndex < 0 || e.ColumnIndex < 0) return;
        var job = table.Rows[e.RowIndex].Tag as Transfer;
        if (job == null) return;
        string column = table.Columns[e.ColumnIndex].Name;
        if (column == "status")
        {
            e.PaintBackground(e.ClipBounds, true);
            var area = Rectangle.Inflate(e.CellBounds, -7, 0);
            TextRenderer.DrawText(e.Graphics, job.state, Theme.Small, area, Theme.Status(job.state),
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
            e.Handled = true;
        }
        else if (column == "progress" && job.total.HasValue)
        {
            e.Paint(e.ClipBounds, e.PaintParts);
            var box = new Rectangle(e.CellBounds.Left + 8, e.CellBounds.Bottom - 8, e.CellBounds.Width - 16, 3);
            Gauge.Draw(e.Graphics, box, job.Progress, Theme.Amber);
            e.Handled = true;
        }
        else if (column == "file" && (e.State & DataGridViewElementStates.Selected) != 0)
        {
            e.Paint(e.ClipBounds, e.PaintParts);
            double fade = 0;
            DateTime until;
            if (reveals.TryGetValue(job.id, out until)) fade = Math.Max(0, Math.Min(1, (until - DateTime.UtcNow).TotalMilliseconds / 240));
            using (var mark = new SolidBrush(Theme.Mix(Theme.Selection, Theme.Amber, 0.7 + 0.3 * fade)))
                e.Graphics.FillRectangle(mark, e.CellBounds.Left, e.CellBounds.Top, 2 + (int)(3 * fade), e.CellBounds.Height - 1);
            e.Handled = true;
        }
    }

    private async Task Poll()
    {
        if (polling || closing) return;
        polling = true;
        try
        {
            DashboardState snapshot = await backend.Request<DashboardState>(new { action = "snapshot" });
            if (closing || IsDisposed) return;
            bool initialized = state != null;
            state = snapshot;
            var terminal = new HashSet<string>(state.jobs.Where(job => job.state == "Completed").Select(job => job.id));
            if (initialized && terminal.Except(completed).Any()) FlashOnCompletion();
            completed = terminal;
            Render(false);
            var settingsDialog = dialog as SettingsDialog;
            if (settingsDialog != null) settingsDialog.UpdateConnections(state.connections);
            if (dialog == null && state.inbox != null)
            {
                BrowserLink notice = state.inbox;
                BeginInvoke(new Action(delegate { if (dialog == null && !closing) OpenAdd(notice); }));
            }
        }
        catch (Exception error)
        {
            if (closing || IsDisposed) return;
            poll.Stop(); add.Enabled = settings.Enabled = false;
            details.UpdateTransfer(Selected(), true);
            footer.Text = "Download service disconnected. Reopen StreamDock to recover.";
            ShowError(error);
        }
        finally { polling = false; }
    }

    private bool Matches(Transfer job, string choice)
    {
        if (choice == "All downloads") return true;
        if (choice == "In progress") return job.state == "Queued" || job.state == "Downloading" || job.state == "Pausing";
        return job.state == choice;
    }

    private void Render(bool selectFirst)
    {
        Transfer[] jobs = state.jobs;
        foreach (var entry in filters)
        {
            string caption = entry.Key + "  " + jobs.Count(job => Matches(job, entry.Key));
            if (entry.Value.Text != caption) entry.Value.Text = caption;
            bool selected = entry.Key == filter;
            if (entry.Value.Selected != selected) { entry.Value.Selected = selected; entry.Value.Invalidate(); }
        }
        double rate = jobs.Where(job => job.state == "Downloading").Sum(job => job.speed);
        DateTime now = DateTime.UtcNow;
        if ((now - lastSample).TotalMilliseconds >= 500)
        {
            if (speeds.Count >= 32) speeds.Dequeue();
            speeds.Enqueue(rate); lastSample = now;
        }
        speed.SetSpeed(rate, speeds.ToArray());
        active.SetReading(jobs.Count(job => job.state == "Downloading").ToString());
        complete.SetReading(completed.Count.ToString());
        settings.Enabled = !closing;
        RenderRows(jobs.Reverse().Where(job => Matches(job, filter)).ToArray(), selectFirst);
        shown.UnionWith(jobs.Select(job => job.id));
    }

    private void RenderRows(Transfer[] rows, bool selectFirst)
    {
        bool finished = filter == "Completed";
        table.Columns["speed"].HeaderText = finished ? "Finished" : "Speed";
        var current = Selected();
        string target = pendingSelection ?? (current == null ? null : current.id);
        bool same = table.Rows.Count == rows.Length && table.Rows.Cast<DataGridViewRow>()
            .Select(row => ((Transfer)row.Tag).id).SequenceEqual(rows.Select(job => job.id));
        rendering = true;
        table.SuspendLayout();
        try
        {
            int top = table.FirstDisplayedScrollingRowIndex;
            if (!same) table.Rows.Clear();
            for (int i = 0; i < rows.Length; i++)
            {
                Transfer job = rows[i];
                if (!same) table.Rows.Add();
                DataGridViewRow row = table.Rows[i];
                row.Tag = job;
                string speedValue = finished && job.completed_at.HasValue ? Theme.LocalDate(job.completed_at.Value).ToString("HH:mm:ss")
                    : job.state == "Downloading" && job.speed > 0 ? Theme.Size(job.speed) + "/s" : "—";
                string progress = job.total.HasValue ? (int)(job.Progress * 100) + "%" : Theme.Size(job.downloaded);
                string[] values = { job.filename, job.state, job.MethodLabel, job.total.HasValue ? Theme.Size(job.total.Value) : "—",
                    progress, speedValue, job.state == "Completed" ? Theme.Elapsed(job.elapsed_seconds) : "—" };
                for (int j = 0; j < values.Length; j++)
                    if (!Object.Equals(row.Cells[j].Value, values[j])) row.Cells[j].Value = values[j];
                row.Cells[0].ToolTipText = job.filename;
                if (Theme.Motion && shown.Count != 0 && !shown.Contains(job.id)) reveals[job.id] = DateTime.UtcNow.AddMilliseconds(240);
            }
            if (!same)
            {
                table.ClearSelection();
                if (top >= 0 && top < rows.Length) table.FirstDisplayedScrollingRowIndex = top;
            }
            int index = Array.FindIndex(rows, job => job.id == target);
            if (index < 0 && selectFirst && rows.Length > 0) index = 0;
            if (index >= 0 && (!same || pendingSelection != null || selectFirst))
            {
                table.CurrentCell = table.Rows[index].Cells[0];
                table.Rows[index].Selected = true;
            }
            if (pendingSelection != null && index >= 0 && rows[index].id == pendingSelection) pendingSelection = null;
            empty.Visible = rows.Length == 0;
            empty.Text = state.jobs.Length == 0 ? "Add a download link to get started." : "No downloads in this view.";
            empty.Location = new Point(Math.Max(8, (table.Width - empty.Width) / 2), Math.Max(50, (table.Height - empty.Height) / 2));
            int queued = state.jobs.Count(job => job.state == "Queued");
            footer.Text = rows.Length + " shown" + (queued > 0 ? "  ·  " + queued + " queued" : "")
                + (state.load_warnings > 0 ? "  ·  " + state.load_warnings + " saved records could not be fully restored" : "");
        }
        finally { table.ResumeLayout(); rendering = false; }
        details.UpdateTransfer(Selected(), closing);
    }

    private Transfer Selected()
    {
        return table.SelectedRows.Count == 0 ? null : table.SelectedRows[0].Tag as Transfer;
    }

    private void Animate(DateTime now)
    {
        speed.Animate(now);
        details.Animate(now);
        if (reveals.Count == 0) return;
        var current = Selected();
        if (current != null && reveals.ContainsKey(current.id)) table.InvalidateRow(table.SelectedRows[0].Index);
        foreach (string key in reveals.Where(pair => pair.Value <= now).Select(pair => pair.Key).ToList()) reveals.Remove(key);
    }

    private async void OpenAdd(BrowserLink notice)
    {
        if (closing || dialog != null || !add.Enabled) return;
        if (notice != null)
        {
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate();
        }
        using (var form = new AddDownloadDialog(backend, destination, notice))
        {
            dialog = form;
            try
            {
                if (form.ShowDialog(this) == DialogResult.OK)
                {
                    destination = form.Destination;
                    pendingSelection = form.AddedId;
                    filter = "All downloads";
                    if (Theme.Motion) reveals[form.AddedId] = DateTime.UtcNow.AddMilliseconds(400);
                }
                if (notice != null) await backend.Request<object>(new { action = "dismiss", id = notice.id });
            }
            catch (Exception error) { ShowError(error); }
            finally { dialog = null; }
        }
        await Poll();
    }

    private void OpenSettings()
    {
        if (closing || dialog != null || state == null) return;
        using (var form = new SettingsDialog(backend, state))
        {
            dialog = form;
            try { form.ShowDialog(this); }
            finally { dialog = null; }
        }
    }

    private async void TransferAction(string action, Transfer job)
    {
        if (closing) return;
        if (action == "open" || action == "folder") { OpenTransfer(job, action == "open"); return; }
        try { await backend.Request<object>(new { action, id = job.id }); }
        catch (Exception error) { ShowError(error); }
        await Poll();
    }

    private void OpenTransfer(Transfer job, bool file)
    {
        if (job == null || closing || (file && job.state != "Completed")) return;
        try { Process.Start(new ProcessStartInfo { FileName = file ? job.final_path : job.folder, UseShellExecute = true }); }
        catch (Exception error) { ShowError(error); }
    }

    private void ShowError(Exception error)
    {
        MessageBox.Show(this, error.Message, "StreamDock", MessageBoxButtons.OK, MessageBoxIcon.Error);
    }

    private async void CloseWindow(object sender, FormClosingEventArgs e)
    {
        if (closeResult == DialogResult.OK) return;
        e.Cancel = true;
        if (closing) return;
        closing = true; poll.Stop(); motion.Stop(); add.Enabled = settings.Enabled = false;
        details.UpdateTransfer(Selected(), true);
        footer.Text = "Saving download progress before closing…";
        try { await backend.Request<object>(new { action = "close" }); }
        catch (Exception error) { ShowError(error); }
        closeResult = DialogResult.OK;
        Close();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FlashInfo { public uint size; public IntPtr handle; public uint flags, count, timeout; }
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool FlashWindowEx(ref FlashInfo info);
    private void FlashOnCompletion()
    {
        IntPtr foreground = GetForegroundWindow();
        if (foreground == Handle || (dialog != null && foreground == dialog.Handle)) return;
        var info = new FlashInfo { size = (uint)Marshal.SizeOf(typeof(FlashInfo)), handle = Handle, flags = 2, count = 3 };
        FlashWindowEx(ref info);
    }
}
