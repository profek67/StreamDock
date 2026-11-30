using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

internal sealed class PartRow : DisplayItem
{
    public string Name { get; private set; }
    public double Progress { get; private set; }
    public string Percent { get { return (int)(Progress * 100) + "%"; } }

    public PartRow(int index) { Name = "Part " + (index + 1); }

    public void Update(long[] bytes)
    {
        double before = Progress;
        string previousLabel = Percent;
        Progress = bytes[1] <= 0 ? 0 : Math.Min(1, (double)bytes[0] / bytes[1]);
        Changed(before, Progress, "Progress");
        Changed(previousLabel, Percent, "Percent");
    }
}

internal sealed class TransferInspector
{
    private const int PageSize = 4;
    private readonly Window window;
    private readonly ScrollViewer body;
    private readonly Border panel;
    private readonly StackPanel parts, paging;
    private readonly ItemsControl list;
    private readonly Button action, folder, previous, next;
    private readonly ProgressBar progress;
    private readonly TextBlock stages;
    private Transfer selected;
    private PartRow[] displayed = new PartRow[0];
    private int page, displayedPage = -1, phase = -1;
    private bool manuallyPaged, multiStage;

    public TransferInspector(Window window)
    {
        this.window = window;
        body = window.Find<ScrollViewer>("DetailBody");
        panel = window.Find<Border>("InspectorPanel");
        parts = window.Find<StackPanel>("PartsPanel");
        paging = window.Find<StackPanel>("PartPaging");
        list = window.Find<ItemsControl>("PartList");
        action = window.Find<Button>("TransferAction");
        folder = window.Find<Button>("OpenFolder");
        previous = window.Find<Button>("PreviousPart");
        next = window.Find<Button>("NextPart");
        progress = window.Find<ProgressBar>("DetailProgress");
        stages = window.Find<TextBlock>("Stages");
        previous.Click += delegate { page--; manuallyPaged = true; ShowParts(); };
        next.Click += delegate { page++; manuallyPaged = true; ShowParts(); };
    }

    internal static string ActionLabel(Transfer job)
    {
        switch (job.state)
        {
            case "Completed": return "Open file";
            case "Failed": return "Retry";
            case "Canceled": return "Restart";
            case "Paused": return "Resume";
            case "Pausing": return "Pausing…";
            case "Canceling": return "Canceling…";
            default: return "Pause";
        }
    }

    public void Update(Transfer job, bool allowActions, bool shown)
    {
        bool changed = job == null || selected == null || selected.id != job.id;
        int oldParts = selected == null || selected.parts == null ? 0 : selected.parts.Length;
        selected = job;
        panel.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
        if (!shown)
        {
            selected = null;
            return;
        }

        if (changed)
        {
            body.ScrollToTop();
            Motion.Reveal(body);
        }

        TextBlock title = window.Find<TextBlock>("DetailFile");
        title.Text = job.filename;
        title.ToolTip = job.filename;
        SetText("DetailStatus", job.DisplayState + "  ·  " + job.MethodLabel);
        TextBlock location = window.Find<TextBlock>("DetailLocation");
        location.Text = job.folder;
        location.ToolTip = job.folder;
        string amount = Readout.Bytes(job.downloaded) + (job.total.HasValue ? " of " + Readout.Bytes(job.total.Value) : "");
        string percent = job.total.HasValue || job.state == "Completed" ? (int)(job.Progress * 100) + "%" : "";
        SetText("DetailBytes", amount + (percent.Length > 0 ? "  ·  " + percent : ""));
        Motion.SetProgress(progress, job.id, job.Progress);
        AutomationProperties.SetName(progress, percent.Length > 0 ? "Transfer progress " + percent : "Transfer progress");
        var notes = new System.Collections.Generic.List<string>();
        if (job.state == "Downloading" && job.speed > 0) notes.Add(Readout.Bytes(job.speed) + "/s");
        if (job.scheduled_at.HasValue)
            notes.Add("Scheduled for " + Readout.LocalDate(job.scheduled_at.Value).ToString("dd MMM yyyy, HH:mm"));
        if (job.eta_seconds.HasValue) notes.Add("Time remaining  " + Readout.Remaining(job.eta_seconds.Value));
        else if (job.state == "Downloading" && job.mode == "Single stream")
            notes.Add("Time remaining  " + Readout.TimeLeft(job, Readout.UnixNow));
        if (job.FallsBack)
            notes.Add("Segmented requested. " + (String.IsNullOrEmpty(job.fallback_reason)
                ? "The transfer used one connection." : job.fallback_reason));
        else if (job.method == "auto" && job.mode == "Single stream" && !String.IsNullOrEmpty(job.fallback_reason))
            notes.Add(job.fallback_reason);
        if (job.state == "Completed")
        {
            if (job.elapsed_seconds.HasValue) notes.Add("Time taken  " + Readout.Duration(job.elapsed_seconds));
            double? when = job.completed_at ?? job.history_saved_at;
            if (when.HasValue)
                notes.Add((job.completed_at.HasValue ? "Finished  " : "History saved  ") + Readout.LocalDate(when.Value).ToString("dd MMM yyyy, HH:mm:ss"));
        }
        else
        {
            if (!String.IsNullOrEmpty(job.mode) && job.mode != "Single stream" && !job.scheduled_at.HasValue) notes.Add(job.mode);
            if (job.state == "Paused" && job.mode == "Single stream")
                notes.Add("Resume can reuse saved bytes when the server confirms the file is unchanged.");
            if (!String.IsNullOrEmpty(job.error)) notes.Add(job.error);
        }
        SetText("DetailNote", String.Join(Environment.NewLine, notes));
        window.Find<TextBlock>("DetailNote").Visibility = notes.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        action.Content = ActionLabel(job);
        action.IsEnabled = allowActions && !job.IsStopping;
        folder.IsEnabled = allowActions && !String.IsNullOrEmpty(job.folder);
        stages.Visibility = job.state == "Downloading" || job.state == "Pausing" || job.state == "Completed"
            ? Visibility.Visible : Visibility.Collapsed;
        if (stages.Visibility == Visibility.Visible) ShowStages(job);

        int count = job.parts == null ? 0 : job.parts.Length;
        parts.Visibility = count == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (count == 0) return;
        if (changed || count != oldParts) { page = 0; manuallyPaged = false; displayedPage = -1; }
        if (!manuallyPaged)
        {
            int incomplete = Array.FindIndex(job.parts, part => part[0] < part[1]);
            if (incomplete >= 0) page = incomplete / PageSize;
        }
        ShowParts();
    }

    private void SetText(string name, string text) { window.Find<TextBlock>(name).Text = text; }

    private void ShowStages(Transfer job)
    {
        bool parallel = job.method == "segmented" && job.mode != "Single stream";
        string[] labels = parallel ? new[] { "Connect", "Download", "Assemble", "Done" } : new[] { "Connect", "Download", "Done" };
        int current = job.state == "Completed" ? labels.Length - 1 : parallel && job.mode == "Assembling file" ? 2
            : String.IsNullOrEmpty(job.mode) || job.mode == "Connecting" ? 0 : 1;
        if (multiStage == parallel && phase == current) return;
        multiStage = parallel;
        phase = current;
        stages.Inlines.Clear();
        for (int i = 0; i < labels.Length; i++)
        {
            if (i > 0) stages.Inlines.Add(new Run("  ›  ") { Foreground = (Brush)window.FindResource("Muted") });
            stages.Inlines.Add(new Run(labels[i])
            {
                FontWeight = i == current ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = (Brush)window.FindResource(i == current ? "Accent" : "Muted")
            });
        }
        AutomationProperties.SetName(stages, "Transfer stage " + labels[current]);
    }

    private void ShowParts()
    {
        long[][] bytes = selected.parts;
        int start = page * PageSize;
        int count = Math.Min(PageSize, bytes.Length - start);
        if (displayedPage != page || displayed.Length != count)
        {
            displayed = Enumerable.Range(start, count).Select(index => new PartRow(index)).ToArray();
            list.ItemsSource = displayed;
            displayedPage = page;
        }
        for (int i = 0; i < count; i++) displayed[i].Update(bytes[start + i]);
        SetText("PartSummary", "Parts  " + bytes.Count(part => part[0] == part[1]) + " / " + bytes.Length + " complete");
        paging.Visibility = bytes.Length > PageSize ? Visibility.Visible : Visibility.Collapsed;
        previous.IsEnabled = page > 0;
        next.IsEnabled = start + PageSize < bytes.Length;
    }
}
