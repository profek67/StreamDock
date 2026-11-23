using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

internal sealed class StageTrack : Control
{
    private string[] stages = new string[0];
    private int phase = -1;
    private double line;
    private double start;
    private DateTime changed;

    public StageTrack()
    {
        Height = 44; Dock = DockStyle.Top; DoubleBuffered = true; ResizeRedraw = true;
    }

    public void UpdateStage(Transfer transfer, bool sameTransfer)
    {
        bool segmented = transfer.method == "segmented" && transfer.mode != "Single stream";
        string[] next = segmented ? new[] { "Connect", "Download", "Assemble", "Done" }
                                  : new[] { "Connect", "Download", "Done" };
        int nextPhase = transfer.state == "Completed" ? next.Length - 1
            : transfer.mode == "Assembling file" ? 2
            : String.IsNullOrEmpty(transfer.mode) || transfer.mode == "Connecting" ? 0 : 1;
        bool sameStages = stages.SequenceEqual(next);
        if (sameTransfer && sameStages && phase == nextPhase) return;
        if (!Theme.Motion || !sameTransfer || !sameStages || phase >= nextPhase || phase < 0) line = nextPhase;
        start = line;
        changed = DateTime.UtcNow;
        stages = next; phase = nextPhase;
        AccessibleName = "Transfer stage " + stages[phase];
        Invalidate();
    }

    public void Animate(DateTime now)
    {
        if (line >= phase) return;
        double fraction = Math.Max(0, Math.Min(1, (now - changed).TotalMilliseconds / 200));
        line = start + (phase - start) * fraction;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (stages.Length == 0) return;
        Graphics graphics = e.Graphics;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        float slot = (float)Width / stages.Length;
        float first = slot / 2;
        using (var baseline = new Pen(Theme.Border, 2))
        using (var active = new Pen(Theme.Amber, 2))
        using (var fill = new SolidBrush(Theme.Amber))
        using (var center = new SolidBrush(Theme.Panel))
        {
            graphics.DrawLine(baseline, first, 11, Width - first, 11);
            graphics.DrawLine(active, first, 11, first + slot * (float)line, 11);
            for (int i = 0; i < stages.Length; i++)
            {
                float x = first + slot * i;
                graphics.FillEllipse(i < phase ? fill : center, x - 5, 6, 10, 10);
                graphics.DrawEllipse(i <= phase ? active : baseline, x - 5, 6, 10, 10);
                if (i == phase) graphics.FillEllipse(fill, x - 2, 9, 4, 4);
                TextRenderer.DrawText(graphics, stages[i], Theme.Small,
                    new Rectangle((int)(i * slot), 22, (int)slot, 19), i <= phase ? Theme.Amber : Theme.Muted,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            }
        }
    }
}

internal sealed class TransferDetails : TableLayoutPanel
{
    private readonly Label filename;
    private readonly Label status;
    private readonly Label notes;
    private readonly Label progressText;
    private readonly Gauge progress;
    private readonly TableLayoutPanel segments;
    private readonly Label segmentSummary;
    private readonly DockButton previousPart;
    private readonly DockButton nextPart;
    private readonly Panel[] lanes = new Panel[4];
    private readonly Label[] names = new Label[4];
    private readonly Label[] percentages = new Label[4];
    private readonly Gauge[] bars = new Gauge[4];
    private readonly StageTrack stages;
    private readonly DockButton action;
    private readonly DockButton folder;
    private Transfer selected;
    private string actionName;
    private int page;
    private bool manualPage;

    public event Action<string, Transfer> ActionRequested;

    public TransferDetails()
    {
        Dock = DockStyle.Fill; BackColor = Theme.Panel; ColumnCount = 1; RowCount = 3;
        ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
        RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        RowStyles.Add(new RowStyle(SizeType.AutoSize));
        Padding = new Padding(1);
        var header = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Raised, Margin = Padding.Empty };
        var heading = Theme.Label("Transfer details", Theme.Section, Theme.Ink);
        heading.Location = new Point(13, 8); header.Controls.Add(heading); Controls.Add(header, 0, 0);

        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Theme.Panel, Margin = Padding.Empty };
        var body = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = Theme.Panel, ColumnCount = 1, Padding = new Padding(13, 12, 13, 3) };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        scroll.Controls.Add(body); Controls.Add(scroll, 0, 1);
        filename = Theme.Label("No download selected", Theme.Section, Theme.Ink);
        status = Theme.Label("", Theme.Bold, Theme.Amber);
        notes = Theme.Label("Select a download to view its details.", Theme.Small, Theme.Muted);
        progressText = Theme.Label("Progress", Theme.Small, Theme.Muted);
        progress = new Gauge(Theme.Amber, 9) { Dock = DockStyle.Top };
        Add(body, filename, 0);
        Add(body, status, 4);
        Add(body, notes, 6);
        Add(body, progressText, 9);
        Add(body, progress, 3);

        segments = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1, BackColor = Theme.Panel };
        segments.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var segmentHeading = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 3,
            BackColor = Theme.Panel, Margin = Padding.Empty };
        segmentHeading.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        segmentHeading.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        segmentHeading.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        segmentSummary = Theme.Label("Parts", Theme.Small, Theme.Muted);
        segmentSummary.Anchor = AnchorStyles.Left;
        previousPart = new DockButton("‹") { AccessibleName = "Previous parts", Margin = new Padding(2, 0, 2, 0) };
        nextPart = new DockButton("›") { AccessibleName = "Next parts", Margin = Padding.Empty };
        previousPart.Click += delegate { MovePage(-1); };
        nextPart.Click += delegate { MovePage(1); };
        segmentHeading.Controls.Add(segmentSummary, 0, 0);
        segmentHeading.Controls.Add(previousPart, 1, 0);
        segmentHeading.Controls.Add(nextPart, 2, 0);
        Add(segments, segmentHeading, 0);
        for (int i = 0; i < lanes.Length; i++)
        {
            var lane = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, BackColor = Theme.Panel };
            lane.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            lane.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            names[i] = Theme.Label("", Theme.Small, Theme.Muted);
            percentages[i] = Theme.Label("", Theme.Small, Theme.Ink);
            bars[i] = new Gauge(Theme.Violet, 5) { Dock = DockStyle.Top, Margin = new Padding(0, 2, 0, 0) };
            lane.Controls.Add(names[i], 0, 0); lane.Controls.Add(percentages[i], 1, 0);
            lane.Controls.Add(bars[i], 0, 1); lane.SetColumnSpan(bars[i], 2);
            lanes[i] = lane; Add(segments, lane, 5);
        }
        Add(body, segments, 8);
        stages = new StageTrack(); Add(body, stages, 8);

        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true,
            BackColor = Theme.Panel, Margin = Padding.Empty, Padding = new Padding(10, 6, 9, 10) };
        action = new DockButton("Pause", true);
        folder = new DockButton("Open folder");
        action.Click += delegate { RaiseAction(actionName); };
        folder.Click += delegate { RaiseAction("folder"); };
        actions.Controls.AddRange(new Control[] { action, folder });
        Controls.Add(actions, 0, 2);
        scroll.SizeChanged += delegate {
            var limit = new Size(Math.Max(80, scroll.ClientSize.Width - 42), 0);
            if (filename.MaximumSize != limit) filename.MaximumSize = notes.MaximumSize = limit;
        };
        UpdateTransfer(null, false);
    }

    private static void Add(TableLayoutPanel parent, Control child, int gap)
    {
        child.Margin = new Padding(0, gap, 0, 0);
        parent.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        parent.Controls.Add(child, 0, parent.RowCount++);
    }

    private void RaiseAction(string name)
    {
        if (selected != null && ActionRequested != null) ActionRequested(name, selected);
    }

    public void Animate(DateTime now) { if (stages.Visible) stages.Animate(now); }

    public void UpdateTransfer(Transfer job, bool closing)
    {
        SuspendLayout();
        try { SetTransfer(job, closing); }
        finally { ResumeLayout(); }
    }

    private void SetTransfer(Transfer job, bool closing)
    {
        bool same = job != null && selected != null && job.id == selected.id;
        int oldParts = selected == null || selected.parts == null ? 0 : selected.parts.Length;
        selected = job;
        status.Visible = progressText.Visible = progress.Visible = stages.Visible = job != null;
        segments.Visible = job != null && job.parts != null && job.parts.Length > 0;
        folder.Visible = job != null && !closing;
        if (job == null)
        {
            SetText(filename, "No download selected");
            SetText(notes, "Select a download to view its details.");
            action.Visible = false;
            return;
        }
        string state = job.state;
        actionName = state == "Completed" ? "open" : state == "Paused" || state == "Failed" ? "resume" : "pause";
        action.Visible = !closing && state != "Pausing";
        SetText(action, state == "Completed" ? "Open file" : state == "Failed" ? "Retry" : state == "Paused" ? "Resume" : "Pause");

        string name = job.filename;
        SetText(filename, name.Length > 51 ? name.Substring(0, 34) + "…" + name.Substring(name.Length - 16) : name);
        SetText(status, state + "  ·  " + job.MethodLabel);
        status.ForeColor = Theme.Status(state);
        string amount = Theme.Size(job.downloaded);
        if (job.total.HasValue && state != "Completed") amount += " of " + Theme.Size(job.total.Value);
        if (state == "Completed" && job.elapsed_seconds.HasValue) amount += "  ·  Time taken " + Theme.Elapsed(job.elapsed_seconds);
        string mode = job.method == "segmented" && job.mode == "Single stream" ? "Using one connection"
            : job.mode != "Single stream" && state != "Completed" ? job.mode : "";
        string restart = state == "Paused" && job.mode == "Single stream" ? "Resume restarts from the beginning." : "";
        double? stamp = job.completed_at ?? job.history_saved_at;
        string finished = state == "Completed" && stamp.HasValue
            ? (job.completed_at.HasValue ? "Finished  " : "History saved  ") + Theme.LocalDate(stamp.Value).ToString("dd MMM yyyy, HH:mm:ss") : "";
        SetText(notes, String.Join(Environment.NewLine, new[] { amount, mode, restart, job.error, finished }.Where(line => !String.IsNullOrEmpty(line))));
        string progressLabel = job.total.HasValue ? "Progress  " + (int)(100 * job.Progress) + "%" : "Progress";
        SetText(progressText, progressLabel);
        progress.AccessibleName = progressLabel;
        progress.Value = job.Progress;
        stages.UpdateStage(job, same);

        if (job.parts != null && job.parts.Length > 0)
        {
            if (!same || oldParts != job.parts.Length) { page = 0; manualPage = false; }
            if (!manualPage)
            {
                int next = Array.FindIndex(job.parts, item => item[0] < item[1]);
                if (next >= 0) page = next / lanes.Length;
            }
            DrawParts();
        }
    }

    private static void SetText(Control control, string value)
    {
        if (control.Text != value) control.Text = value;
    }

    private void MovePage(int direction)
    {
        int next = page + direction;
        if (selected == null || selected.parts == null || next < 0 || next * lanes.Length >= selected.parts.Length) return;
        page = next; manualPage = true; DrawParts();
    }

    private void DrawParts()
    {
        long[][] parts = selected.parts;
        int start = page * lanes.Length;
        SetText(segmentSummary, "Parts  " + parts.Count(item => item[0] == item[1]) + "/" + parts.Length + " complete");
        previousPart.Enabled = page > 0;
        nextPart.Enabled = start + lanes.Length < parts.Length;
        for (int lane = 0; lane < lanes.Length; lane++)
        {
            int index = start + lane;
            lanes[lane].Visible = index < parts.Length;
            if (index >= parts.Length) continue;
            double ratio = (double)parts[index][0] / parts[index][1];
            SetText(names[lane], "Part " + (index + 1));
            SetText(percentages[lane], (int)(ratio * 100) + "%");
            bars[lane].AccessibleName = names[lane].Text + " " + percentages[lane].Text;
            bars[lane].Value = ratio;
        }
    }
}
