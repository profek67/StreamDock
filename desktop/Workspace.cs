using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;

internal static class Views
{
    public static T Load<T>(string file)
    {
        using (Stream source = typeof(Views).Assembly.GetManifestResourceStream("StreamDock.Views." + file + ".xaml"))
            return (T)XamlReader.Load(source);
    }

    public static T Find<T>(this FrameworkElement root, string name) where T : FrameworkElement
    {
        return (T)root.FindName(name);
    }
}

internal abstract class DisplayItem : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler PropertyChanged;

    protected void Changed<T>(T before, T after, string name)
    {
        if (!EqualityComparer<T>.Default.Equals(before, after) && PropertyChanged != null)
            PropertyChanged(this, new PropertyChangedEventArgs(name));
    }
}

internal sealed class TransferRow : DisplayItem
{
    public Transfer Job { get; private set; }
    public string FileName { get { return Job.filename ?? ""; } }
    public string FileMark
    {
        get
        {
            int dot = FileName.LastIndexOf('.');
            int length = FileName.Length - dot - 1;
            return dot > 0 && length > 0 && length <= 4 ? FileName.Substring(dot + 1).ToUpperInvariant() : "FILE";
        }
    }
    public string State { get { return Job.DisplayState; } }
    public string FileMeta
    {
        get
        {
            string source = String.IsNullOrEmpty(Job.source_host) ? Job.MethodLabel : Job.source_host;
            return source + (Job.total.HasValue ? "  ·  " + Readout.Bytes(Job.total.Value) : "");
        }
    }
    public double Progress { get { return Job.Progress; } }
    public string ProgressText { get { return Job.total.HasValue || State == "Completed" ? (int)(100 * Progress) + "%" : Readout.Bytes(Job.downloaded); } }
    public string TimeText { get; private set; }
    public string Rate { get { return rate; } }

    private string rate;

    public TransferRow(Transfer job) { Job = job; }

    public void Update(Transfer next, bool history)
    {
        Transfer previous = Job;
        string oldFileMark = FileMark, oldFileMeta = FileMeta, oldProgress = ProgressText, oldTime = TimeText, oldRate = rate;
        Job = next;
        TimeText = State == "Completed" ? Readout.Duration(Job.elapsed_seconds) : Readout.TimeLeft(Job, Readout.UnixNow);
        rate = history && Job.completed_at.HasValue ? Readout.LocalDate(Job.completed_at.Value).ToString("HH:mm:ss")
            : State == "Downloading" && Job.speed > 0 ? Readout.Bytes(Job.speed) + "/s" : "—";
        Changed(previous.filename ?? "", FileName, "FileName");
        Changed(oldFileMark, FileMark, "FileMark");
        Changed(oldFileMeta, FileMeta, "FileMeta");
        Changed(previous.DisplayState, State, "State");
        Changed(previous.Progress, Progress, "Progress");
        Changed(oldProgress, ProgressText, "ProgressText");
        Changed(oldTime, TimeText, "TimeText");
        Changed(oldRate, Rate, "Rate");
    }
}

internal static class Readout
{
    private static readonly DateTime Epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    public static double UnixNow { get { return (DateTime.UtcNow - Epoch).TotalSeconds; } }

    public static string Bytes(double amount)
    {
        string[] units = { "B", "KiB", "MiB", "GiB", "TiB", "PiB" };
        int unit = 0;
        while (amount >= 1024 && unit < units.Length - 1) { amount /= 1024; unit++; }
        return amount.ToString(unit == 0 ? "0" : "0.0") + " " + units[unit];
    }

    public static DateTime LocalDate(double stamp)
    {
        return Epoch.AddSeconds(stamp).ToLocalTime();
    }

    public static string Duration(double? elapsed)
    {
        if (!elapsed.HasValue) return "—";
        if (elapsed.Value < 0.1) return "<0.1 s";
        if (elapsed.Value < 60) return elapsed.Value.ToString("0.0") + " s";
        TimeSpan time = TimeSpan.FromSeconds(elapsed.Value);
        return (int)time.TotalMinutes + "m " + time.Seconds.ToString("00") + "s";
    }

    public static string Remaining(double seconds)
    {
        if (seconds >= 86400) return Math.Ceiling(seconds / 86400).ToString("0") + " d";
        TimeSpan interval = TimeSpan.FromSeconds(Math.Ceiling(seconds));
        if (interval.TotalHours >= 1) return (int)interval.TotalHours + "h " + interval.Minutes + "m";
        if (interval.TotalMinutes >= 1) return (int)interval.TotalMinutes + "m " + interval.Seconds + "s";
        return Math.Max(1, interval.Seconds) + " s";
    }

    public static string TimeLeft(Transfer job, double now)
    {
        switch (job.state)
        {
            case "Queued":
                return job.scheduled_at.HasValue && job.scheduled_at.Value > now
                    ? "Starts in " + Remaining(job.scheduled_at.Value - now)
                    : "Waiting to start";
            case "Pausing":
                return "Pausing…";
            case "Paused":
                return "Paused";
            case "Downloading":
                if (String.IsNullOrEmpty(job.mode) || job.mode == "Connecting") return "Connecting…";
                if (job.mode == "Assembling file" || (job.total.HasValue && job.downloaded >= job.total.Value)) return "Finishing…";
                if (job.eta_seconds.HasValue) return Remaining(job.eta_seconds.Value) + " left";
                return job.total.HasValue ? "Estimating…" : "Size unknown";
            default:
                return "—";
        }
    }
}

internal sealed class Workspace
{
    internal Window Window { get; private set; }

    private readonly Backend backend;
    private readonly DataGrid grid;
    private readonly ObservableCollection<TransferRow> visible = new ObservableCollection<TransferRow>();
    private readonly Dictionary<string, TransferRow> rows = new Dictionary<string, TransferRow>();
    private readonly Queue<double> samples = new Queue<double>();
    private readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
    private readonly Button add, batch, settings, action, folder, queue;
    private readonly Button emptyAction, details;
    private readonly MenuItem pauseAll, resumeAll, moveToTop, cancelTransfer, copyLink, removeHistory, verify;
    private readonly MenuItem selectedAction, selectedFolder;
    private readonly TextBox search;
    private readonly ComboBox fileType, sortOrder;
    private readonly Border dropOverlay;
    private readonly RadioButton[] statusTabs;
    private readonly TransferInspector inspector;
    private readonly TrayIcon tray;
    private DashboardState snapshot;
    private HashSet<string> completed;
    private string filter = "All";
    private string requestedSelection;
    private string destination = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    private Window dialog;
    private SettingsSheet openSettings;
    private DateTime linkCopiedUntil;
    private bool? detailsPreference;
    private bool polling, updating, closing, decidingClose, allowClose, busy, disconnected, exitRequested;

    public Workspace(Backend backend, string dataDirectory = null)
    {
        Motion.Register();
        this.backend = backend;
        Window = Views.Load<Window>("Dashboard");
        grid = Window.Find<DataGrid>("TransferGrid");
        grid.ItemsSource = visible;
        add = Window.Find<Button>("AddButton");
        batch = Window.Find<Button>("BatchButton");
        queue = Window.Find<Button>("QueueButton");
        settings = Window.Find<Button>("SettingsButton");
        action = Window.Find<Button>("TransferAction");
        folder = Window.Find<Button>("OpenFolder");
        search = Window.Find<TextBox>("SearchInput");
        fileType = Window.Find<ComboBox>("TypeFilter");
        sortOrder = Window.Find<ComboBox>("SortOrder");
        emptyAction = Window.Find<Button>("EmptyAction");
        details = Window.Find<Button>("DetailsButton");
        dropOverlay = Window.Find<Border>("DropOverlay");
        inspector = new TransferInspector(Window);
        tray = new TrayIcon(Window, dataDirectory, RestoreWindow, Exit);
        var menu = new ContextMenu { PlacementTarget = queue, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        pauseAll = AddMenuItem(menu, "Pause all", async () => await RunQueueOperation("pause_all"));
        resumeAll = AddMenuItem(menu, "Resume all", async () => await RunQueueOperation("resume_all"));
        menu.Items.Add(new Separator());
        selectedAction = AddMenuItem(menu, "Pause", RunAction);
        selectedFolder = AddMenuItem(menu, "Open folder", () => OpenSelected(false));
        moveToTop = AddMenuItem(menu, "Move selected to top", async () => await RunSelected("prioritize"));
        cancelTransfer = AddMenuItem(menu, "Cancel download…", CancelSelected);
        copyLink = AddMenuItem(menu, "Copy download link", CopySelectedLink);
        removeHistory = AddMenuItem(menu, "Remove from history…", RemoveSelectedHistory);
        verify = AddMenuItem(menu, "Verify file…", VerifySelected);
        queue.ContextMenu = menu;
        queue.Click += delegate { UpdateQueueMenu(); menu.IsOpen = true; };

        statusTabs = new[] { "AllNav", "ActiveNav", "ScheduledNav", "PausedNav", "CompletedNav", "FailedNav", "CanceledNav" }
            .Select(name => Window.Find<RadioButton>(name)).ToArray();
        foreach (RadioButton tab in statusTabs)
        {
            tab.Checked += delegate
            {
                filter = (string)tab.Tag;
                Text("PageTitle", System.Windows.Automation.AutomationProperties.GetName(tab));
                UpdateRows(true);
                Motion.Reveal(grid);
            };
        }
        search.TextChanged += delegate { UpdateRows(true); };
        fileType.SelectionChanged += delegate { UpdateRows(true); };
        sortOrder.SelectionChanged += delegate { UpdateRows(false); };
        grid.SelectionChanged += delegate { if (!updating) UpdateInspector(); };
        grid.MouseDoubleClick += delegate(object sender, MouseButtonEventArgs eventArgs)
        {
            var element = eventArgs.OriginalSource as DependencyObject;
            if (element != null && ItemsControl.ContainerFromElement(grid, element) is DataGridRow)
                OpenSelected(true);
        };
        grid.KeyDown += delegate(object sender, KeyEventArgs eventArgs)
        {
            if (eventArgs.Key == Key.Enter) { eventArgs.Handled = true; OpenSelected(true); }
        };
        add.Click += delegate { AddLink(null); };
        batch.Click += delegate { OpenBatch(); };
        settings.Click += delegate { ShowSettings(); };
        action.Click += delegate { RunAction(); };
        folder.Click += delegate { OpenSelected(false); };
        emptyAction.Click += delegate
        {
            if (snapshot == null) return;
            if (snapshot.jobs.Length == 0) AddLink(null);
            else if (HasRefinements) ClearRefinements();
            else statusTabs[0].IsChecked = true;
        };
        details.Click += delegate { ToggleDetails(); };
        Window.SizeChanged += delegate { UpdateInspector(); };
        Window.AllowDrop = true;
        Window.PreviewDragOver += ShowDropTarget;
        Window.DragLeave += delegate { dropOverlay.Visibility = Visibility.Collapsed; };
        Window.PreviewDrop += DropLink;
        Window.InputBindings.Add(new KeyBinding(new UICommand(() => AddLink(null)), Key.N, ModifierKeys.Control));
        Window.InputBindings.Add(new KeyBinding(new UICommand(() => search.Focus()), Key.F, ModifierKeys.Control));
        Window.InputBindings.Add(new KeyBinding(new UICommand(ToggleDetails), Key.I, ModifierKeys.Control));
        Window.Closing += Close;
        Window.Closed += delegate { tray.Dispose(); };
        Application.Current.SessionEnding += delegate { exitRequested = true; };
        Window.Loaded += async delegate { timer.Start(); await Poll(); };
        timer.Tick += async delegate { await Poll(); };
    }

    private Transfer Selected
    {
        get { var row = grid.SelectedItem as TransferRow; return row == null ? null : row.Job; }
    }

    private void Text(string name, string value) { Window.Find<TextBlock>(name).Text = value; }
    private void Post(Action callback) { Window.Dispatcher.BeginInvoke(callback); }

    private bool CanDropLink { get { return add.IsEnabled && dialog == null && !closing; } }

    private static string DropUrl(IDataObject data)
    {
        try
        {
            string candidate = data.GetData(DataFormats.UnicodeText) as string;
            string url = DownloadSheet.DownloadUrl(candidate);
            if (url != null) return url;
            object native = data.GetData("UniformResourceLocatorW", false);
            var stream = native as MemoryStream;
            candidate = stream == null ? native as string : System.Text.Encoding.Unicode.GetString(stream.ToArray());
            return DownloadSheet.DownloadUrl(candidate == null ? null : candidate.TrimEnd('\0'));
        }
        catch (ExternalException) { return null; }
    }

    private void ShowDropTarget(object sender, DragEventArgs args)
    {
        bool offer = CanDropLink && (args.AllowedEffects & DragDropEffects.Copy) != 0 && DropUrl(args.Data) != null;
        args.Effects = offer ? DragDropEffects.Copy : DragDropEffects.None;
        args.Handled = true;
        dropOverlay.Visibility = offer ? Visibility.Visible : Visibility.Collapsed;
    }

    private void DropLink(object sender, DragEventArgs args)
    {
        dropOverlay.Visibility = Visibility.Collapsed;
        string url = CanDropLink ? DropUrl(args.Data) : null;
        bool accepted = url != null && (args.AllowedEffects & DragDropEffects.Copy) != 0;
        args.Effects = accepted ? DragDropEffects.Copy : DragDropEffects.None;
        args.Handled = true;
        if (accepted) Post(() => AddLink(null, url));
    }

    private async Task Poll()
    {
        if (closing || polling || disconnected) return;
        polling = true;
        try
        {
            DashboardState next = await backend.Request<DashboardState>(new { action = "snapshot" });
            if (closing) return;
            snapshot = next;
            var finished = new HashSet<string>(next.jobs.Where(job => job.state == "Completed").Select(job => job.id));
            if (completed != null && finished.Except(completed).Any()) Flash();
            completed = finished;
            UpdateMetrics();
            UpdateRows(false);
            add.IsEnabled = batch.IsEnabled = settings.IsEnabled = true;
            if (openSettings != null) openSettings.ShowConnections(next.connections);
            if (dialog == null && next.inbox != null)
            {
                BrowserLink link = next.inbox;
                Post(() => AddLink(link));
            }
        }
        catch (Exception error)
        {
            if (closing) return;
            disconnected = true;
            timer.Stop();
            RestoreWindow();
            add.IsEnabled = batch.IsEnabled = settings.IsEnabled = false;
            UpdateInspector();
            Text("HeaderSummary", "Engine offline");
            Window.Find<System.Windows.Shapes.Ellipse>("EngineIndicator").Fill = (Brush)Window.FindResource("SidebarMuted");
            Text("LiveRate", "—");
            Window.Find<System.Windows.Shapes.Path>("RateLine").Data = null;
            Window.Find<System.Windows.Shapes.Path>("RateFill").Data = null;
            if (snapshot == null)
            {
                Text("EmptyTitle", "Download engine is offline");
                Text("EmptyHint", "Reopen StreamDock to reconnect.");
            }
            Text("Footer", error.Message + " Reopen StreamDock to reconnect.");
        }
        finally { polling = false; }
    }

    private void UpdateMetrics()
    {
        Transfer[] current = snapshot.jobs;
        int active = current.Count(job => job.state == "Downloading");
        int queued = current.Count(job => job.DisplayState == "Queued");
        double rate = current.Where(job => job.state == "Downloading").Sum(job => job.speed);
        Text("HeaderSummary", "Engine online");
        Window.Find<System.Windows.Shapes.Ellipse>("EngineIndicator").Fill = (Brush)Window.FindResource("BrandTile");
        Text("LiveRate", Readout.Bytes(rate) + "/s");
        Text("ActiveCount", active.ToString());
        Text("QueuedCount", queued.ToString());
        Text("CompletedCount", completed.Count.ToString());
        foreach (RadioButton tab in statusTabs)
        {
            int count = current.Count(job => MatchesStatus(job, (string)tab.Tag));
            Text(tab.Name + "Count", count.ToString());
        }
        if (samples.Count == 32) samples.Dequeue();
        samples.Enqueue(rate);
        double peak = Math.Max(1, samples.Max());
        var line = new StreamGeometry();
        var fill = new StreamGeometry();
        var points = samples.Select((value, index) =>
            new Point((32 - samples.Count + index) * 120.0 / 31, 41 - value / peak * 39)).ToArray();
        using (StreamGeometryContext path = line.Open())
        {
            path.BeginFigure(points[0], false, false);
            path.PolyLineTo(points.Skip(1).ToList(), true, false);
        }
        using (StreamGeometryContext path = fill.Open())
        {
            path.BeginFigure(new Point(points[0].X, 41), true, true);
            path.PolyLineTo(points, true, false);
            path.LineTo(new Point(120, 41), true, false);
        }
        line.Freeze();
        fill.Freeze();
        Window.Find<System.Windows.Shapes.Path>("RateLine").Data = line;
        Window.Find<System.Windows.Shapes.Path>("RateFill").Data = fill;
    }

    private static bool MatchesStatus(Transfer job, string status)
    {
        if (status == "All") return true;
        if (status == "In progress") return job.IsInProgress && job.DisplayState != "Scheduled";
        return job.DisplayState == status;
    }

    private bool HasRefinements { get { return search.Text.Trim().Length > 0 || fileType.SelectedIndex > 0; } }

    private void ClearRefinements()
    {
        search.Clear();
        fileType.SelectedIndex = 0;
        search.Focus();
    }

    private void UpdateRows(bool userFilter)
    {
        if (snapshot == null) return;
        bool finished = filter == "Completed";
        grid.Columns[3].Header = finished ? "Finished" : "Speed";
        grid.Columns[4].Header = finished ? "Time taken" : "Time";
        var chosen = grid.SelectedItem as TransferRow;
        var wanted = new List<TransferRow>();
        var ids = new HashSet<string>();
        var newest = snapshot.jobs.OrderByDescending(job => job.queue_order);
        IEnumerable<Transfer> ordered = newest;
        switch (sortOrder.SelectedIndex)
        {
            case 0:
                ordered = newest.OrderBy(job => job.state == "Downloading" || job.IsStopping ? 0 :
                    job.DisplayState == "Queued" ? 1 : job.DisplayState == "Scheduled" ? 2 : 3)
                    .ThenByDescending(job => job.DisplayState == "Queued" ? job.priority : 0)
                    .ThenBy(job => job.DisplayState == "Queued" ? job.queue_order : 0)
                    .ThenBy(job => job.scheduled_at);
                break;
            case 2: ordered = newest.OrderBy(job => job.filename, StringComparer.OrdinalIgnoreCase); break;
            case 3: ordered = newest.OrderByDescending(job => job.total); break;
        }
        string query = search.Text.Trim();
        var typeChoice = fileType.SelectedItem as ComboBoxItem;
        string category = typeChoice == null ? null : typeChoice.Tag as string;
        foreach (Transfer job in ordered)
        {
            TransferRow row;
            ids.Add(job.id);
            if (!rows.TryGetValue(job.id, out row)) rows.Add(job.id, row = new TransferRow(job));
            row.Update(job, finished);
            if (MatchesStatus(job, filter) && (category == null || (job.category ?? "other") == category)
                && (row.FileName.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0
                    || (job.source_host ?? "").IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0))
                wanted.Add(row);
        }
        foreach (string key in rows.Keys.Where(key => !ids.Contains(key)).ToArray()) rows.Remove(key);
        updating = true;
        try
        {
            var keep = new HashSet<TransferRow>(wanted);
            for (int i = visible.Count - 1; i >= 0; i--)
                if (!keep.Contains(visible[i])) visible.RemoveAt(i);
            for (int i = 0; i < wanted.Count; i++)
            {
                if (i < visible.Count && visible[i] == wanted[i]) continue;
                int old = visible.IndexOf(wanted[i]);
                if (old >= 0) visible.Move(old, i);
                else visible.Insert(i, wanted[i]);
            }
            TransferRow pending = wanted.FirstOrDefault(row => row.Job.id == requestedSelection);
            if (pending != null)
            {
                requestedSelection = null;
                grid.SelectedItem = pending;
                grid.ScrollIntoView(pending);
            }
            else if (chosen != null && keep.Contains(chosen)) grid.SelectedItem = chosen;
            else if (wanted.Count > 0 && (userFilter || chosen == null)) grid.SelectedItem = wanted[0];
        }
        finally { updating = false; }
        bool emptyQueue = snapshot.jobs.Length == 0;
        grid.HeadersVisibility = wanted.Count == 0 ? DataGridHeadersVisibility.None : DataGridHeadersVisibility.Column;
        Window.Find<StackPanel>("EmptyList").Visibility = wanted.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Text("EmptyTitle", emptyQueue ? "No downloads yet" : HasRefinements ? "No matching downloads" :
            filter == "In progress" ? "No downloads in progress" : "No " + filter.ToLowerInvariant() + " downloads");
        Text("EmptyHint", emptyQueue ? "Drop a direct link here or add one to get started." :
            HasRefinements ? "Try a different search or file type." : "See all downloads to browse the rest of your queue.");
        emptyAction.Content = emptyQueue ? "New download" : HasRefinements ? "Clear filters" : "All downloads";
        emptyAction.Visibility = wanted.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (!disconnected)
            Text("Footer", DateTime.UtcNow < linkCopiedUntil ? "Download link copied." :
                wanted.Count + " of " + snapshot.jobs.Length + " downloads"
                + (snapshot.load_warnings == 0 ? "" : "  ·  " + snapshot.load_warnings + " saved records could not be fully restored"));
        UpdateInspector();
    }

    private void UpdateInspector()
    {
        Transfer job = Selected;
        bool allowActions = !closing && !busy && !disconnected;
        bool shown = job != null && (detailsPreference ?? Window.ActualWidth >= 1030);
        details.IsEnabled = job != null;
        details.ToolTip = (shown ? "Hide" : "Show") + " transfer details (Ctrl+I)";
        System.Windows.Automation.AutomationProperties.SetName(details, shown ? "Hide transfer details" : "Show transfer details");
        inspector.Update(job, allowActions, shown);
        UpdateQueueMenu();
    }

    private void ToggleDetails()
    {
        if (Selected == null) return;
        detailsPreference = !(detailsPreference ?? Window.ActualWidth >= 1030);
        UpdateInspector();
    }

    private static MenuItem AddMenuItem(ContextMenu menu, string caption, Action click)
    {
        var item = new MenuItem { Header = caption };
        item.Click += delegate { click(); };
        menu.Items.Add(item);
        return item;
    }

    private void UpdateQueueMenu()
    {
        bool enabled = snapshot != null && !closing && !busy && !disconnected;
        Transfer job = Selected;
        queue.IsEnabled = enabled;
        selectedAction.IsEnabled = enabled && job != null && !job.IsStopping;
        selectedAction.Header = job == null ? "Download action" : TransferInspector.ActionLabel(job);
        selectedFolder.IsEnabled = enabled && job != null && !String.IsNullOrEmpty(job.folder);
        pauseAll.IsEnabled = enabled && snapshot.jobs.Any(item => item.state == "Queued" || item.state == "Downloading");
        resumeAll.IsEnabled = enabled && snapshot.jobs.Any(item => item.state == "Paused")
            && !snapshot.jobs.Any(item => item.state == "Pausing");
        moveToTop.IsEnabled = enabled && job != null && job.DisplayState == "Queued";
        cancelTransfer.IsEnabled = enabled && job != null && job.CanCancel;
        copyLink.IsEnabled = enabled && job != null;
        removeHistory.IsEnabled = enabled && job != null && (job.state == "Completed" || job.state == "Failed" || job.state == "Canceled");
        verify.IsEnabled = enabled && job != null && job.state == "Completed" && !String.IsNullOrEmpty(job.final_path);
    }

    private async void AddLink(BrowserLink link, string droppedUrl = null)
    {
        if (closing || dialog != null || !add.IsEnabled) return;
        if (link != null)
            RestoreWindow();
        var sheet = new DownloadSheet(Window, backend, destination, link, snapshot.settings.HasAutomaticFolders, droppedUrl);
        dialog = sheet.Window;
        try
        {
            if (dialog.ShowDialog() == true)
            {
                SelectNew(sheet.Destination, sheet.TransferId);
            }
            if (link != null) await backend.Request<object>(new { action = "dismiss", id = link.id });
        }
        catch (Exception error) { Error(error); }
        finally { dialog = null; }
        await Poll();
    }

    private async void OpenBatch()
    {
        if (closing || dialog != null || !batch.IsEnabled) return;
        var sheet = new BatchSheet(Window, backend, destination, snapshot.settings.HasAutomaticFolders);
        dialog = sheet.Window;
        try
        {
            dialog.ShowDialog();
            if (sheet.TransferId != null) SelectNew(sheet.Destination, sheet.TransferId);
        }
        catch (Exception error) { Error(error); }
        finally { dialog = null; }
        await Poll();
    }

    private void SelectNew(string path, string id)
    {
        destination = path;
        requestedSelection = id;
        statusTabs[0].IsChecked = true;
        ClearRefinements();
    }

    private async void RemoveSelectedHistory()
    {
        Transfer job = Selected;
        if (job == null) return;
        var confirmation = MessageBox.Show(Window, "Remove this transfer record? Completed files are kept.",
            "Remove from history", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        if (confirmation == MessageBoxResult.Yes) await RunQueueOperation("remove_history", job.id);
    }

    private async void CancelSelected()
    {
        Transfer job = Selected;
        if (job == null || !job.CanCancel) return;
        var confirmation = MessageBox.Show(Window, "Cancel this download? Saved progress will be cleared.",
            "Cancel download", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        if (confirmation == MessageBoxResult.Yes) await RunQueueOperation("cancel", job.id);
    }

    private async void CopySelectedLink()
    {
        Transfer job = Selected;
        if (job == null || closing || busy || disconnected) return;
        try
        {
            string link = await backend.Request<string>(new { action = "source_url", id = job.id });
            if (closing) return;
            Clipboard.SetText(link);
            linkCopiedUntil = DateTime.UtcNow.AddSeconds(3);
            Text("Footer", "Download link copied.");
        }
        catch (Exception error) { if (!closing) Error(error); }
    }

    private void VerifySelected()
    {
        if (closing || dialog != null || !verify.IsEnabled) return;
        var sheet = new VerificationSheet(Window, Selected);
        dialog = sheet.Window;
        try { dialog.ShowDialog(); }
        finally { dialog = null; }
    }

    private async void ShowSettings()
    {
        if (closing || dialog != null || snapshot == null || !settings.IsEnabled) return;
        openSettings = new SettingsSheet(Window, backend, snapshot);
        dialog = openSettings.Window;
        try { dialog.ShowDialog(); }
        finally { openSettings = null; dialog = null; }
        await Poll();
    }

    private void OpenSelected(bool file)
    {
        Transfer job = Selected;
        if (job == null || closing || (file && job.state != "Completed")) return;
        try { Process.Start(new ProcessStartInfo { FileName = file ? job.final_path : job.folder, UseShellExecute = true }); }
        catch (Exception error) { Error(error); }
    }

    private async void RunAction()
    {
        Transfer job = Selected;
        if (job == null || closing || busy || disconnected) return;
        if (job.state == "Completed") { OpenSelected(true); return; }
        if (job.IsStopping) return;
        bool restart = job.state == "Paused" || job.state == "Failed" || job.state == "Canceled";
        await RunQueueOperation(restart ? "resume" : "pause", job.id);
    }

    private async Task RunSelected(string request)
    {
        Transfer job = Selected;
        if (job != null) await RunQueueOperation(request, job.id);
    }

    private async Task RunQueueOperation(string request, string id = null)
    {
        if (closing || busy || disconnected) return;
        busy = true;
        UpdateInspector();
        try
        {
            await backend.Request<object>(new { action = request, id });
        }
        catch (Exception error) { Error(error); }
        finally { busy = false; }
        await Poll();
        UpdateInspector();
    }

    private void Error(Exception error)
    {
        MessageBox.Show(Window, error.Message, "StreamDock", MessageBoxButton.OK, MessageBoxImage.Error);
    }

    private async void Close(object sender, CancelEventArgs args)
    {
        if (allowClose) return;
        args.Cancel = true;
        if (closing || decidingClose) return;
        if (!exitRequested && !disconnected)
        {
            decidingClose = true;
            try
            {
                DashboardState latest = await backend.Request<DashboardState>(new { action = "snapshot" });
                if (!exitRequested && latest.jobs.Any(job => job.IsInProgress)
                    && tray.Show())
                {
                    Post(Window.Hide);
                    return;
                }
            }
            catch (BackendException error)
            {
                if (error.Code == "disconnected") disconnected = true;
            }
            catch (IOException) { disconnected = true; }
            finally { decidingClose = false; }
        }
        closing = true;
        timer.Stop();
        tray.Hide();
        add.IsEnabled = batch.IsEnabled = settings.IsEnabled = false;
        UpdateInspector();
        Text("Footer", "Saving download progress…");
        try { if (!disconnected) await backend.Request<object>(new { action = "close" }); }
        catch (Exception error) { Error(error); }
        allowClose = true;
        // The first Closing event must unwind even when the service reply is immediate.
        Post(Window.Close);
    }

    private void RestoreWindow()
    {
        if (closing) return;
        tray.Hide();
        if (!Window.IsVisible) Window.Show();
        if (Window.WindowState == WindowState.Minimized) Window.WindowState = WindowState.Normal;
        Window.Activate();
    }

    private void Exit()
    {
        exitRequested = true;
        Window.Close();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FlashInfo { public uint size; public IntPtr window; public uint flags, count, timeout; }
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool FlashWindowEx(ref FlashInfo info);

    private void Flash()
    {
        IntPtr handle = new WindowInteropHelper(Window).Handle;
        IntPtr foreground = GetForegroundWindow();
        if (handle == foreground || (dialog != null && new WindowInteropHelper(dialog).Handle == foreground)) return;
        var info = new FlashInfo { size = (uint)Marshal.SizeOf(typeof(FlashInfo)), window = handle, flags = 2, count = 3 };
        FlashWindowEx(ref info);
    }
}

internal sealed class UICommand : ICommand
{
    private readonly Action run;
    public UICommand(Action run) { this.run = run; }
    public event EventHandler CanExecuteChanged { add { } remove { } }
    public bool CanExecute(object parameter) { return true; }
    public void Execute(object parameter) { run(); }
}
