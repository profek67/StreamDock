using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

internal sealed class ScheduleField
{
    private readonly CheckBox later;
    private readonly DatePicker date;
    private readonly TextBox time;

    public ScheduleField(Panel fields, bool allowed = true)
    {
        later = new CheckBox { Content = "Schedule for later", Margin = new Thickness(0, 14, 0, 0) };
        if (!allowed) return;
        fields.Children.Add(later);
        var options = new WrapPanel { Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };
        DateTime start = DateTime.Now.AddHours(1);
        date = new DatePicker { SelectedDate = start.Date, Width = 150, MinHeight = 32, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(date, "Start date");
        options.Children.Add(date);
        time = new TextBox { Text = start.ToString("HH:mm", CultureInfo.InvariantCulture), Width = 72, Margin = new Thickness(8, 0, 0, 0) };
        AutomationProperties.SetName(time, "Start time (24-hour clock)");
        options.Children.Add(time);
        options.Children.Add(new TextBlock { Text = "Local time (24-hour)", Style = (Style)fields.FindResource("Hint"),
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) });
        fields.Children.Add(options);
        later.Checked += delegate { options.Visibility = Visibility.Visible; };
        later.Unchecked += delegate { options.Visibility = Visibility.Collapsed; };
    }

    public double? Timestamp()
    {
        if (later.IsChecked != true) return null;
        DateTime hour;
        if (!date.SelectedDate.HasValue || !DateTime.TryParseExact(time.Text.Trim(), new[] { "H:mm", "HH:mm" },
            CultureInfo.InvariantCulture, DateTimeStyles.NoCurrentDateDefault, out hour))
            throw new ArgumentException("Choose a date and enter a local time in HH:mm format.");
        DateTime start = DateTime.SpecifyKind(date.SelectedDate.Value.Date + hour.TimeOfDay, DateTimeKind.Unspecified);
        if (TimeZoneInfo.Local.IsInvalidTime(start) || TimeZoneInfo.Local.IsAmbiguousTime(start))
            throw new ArgumentException("Choose a time outside the daylight-saving clock change.");
        DateTime utc = TimeZoneInfo.ConvertTimeToUtc(start);
        if (utc <= DateTime.UtcNow) throw new ArgumentException("Choose a start time in the future.");
        return (utc - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
    }
}

internal sealed class BatchSheet : Sheet
{
    private readonly Backend backend;
    private readonly TextBox urls, folder;
    private readonly Func<string> selectedMethod;
    private readonly CheckBox automaticFolders;
    private readonly ScheduleField schedule;
    private readonly ListBox results;
    private readonly Button preview, submit;
    private readonly TextBlock summary;
    private string previewedLinks, previewedDestination;
    private bool previewing, canClose, hasReady;

    public string Destination { get { return folder.Text.Trim(); } }
    public string TransferId { get; private set; }
    protected override bool CloseAfterSave { get { return canClose; } }
    protected override bool CanSubmit { get { return hasReady; } }

    public BatchSheet(Window owner, Backend backend, string destination, bool folderRules = false) : base(owner, "Batch download", "Queue links")
    {
        this.backend = backend;
        urls = Input("", "Download links");
        urls.AcceptsReturn = true;
        urls.Height = 82;
        urls.TextWrapping = TextWrapping.NoWrap;
        urls.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        urls.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
        urls.VerticalContentAlignment = VerticalAlignment.Top;
        Caption("Download links, one per line", urls);
        Fields.Children.Add(urls);
        folder = FolderField(destination);
        automaticFolders = FolderRulesField(folder, folderRules);
        Section();
        selectedMethod = MethodField();
        schedule = new ScheduleField(Fields);

        Section();
        summary = new TextBlock { Text = "Preview to check links for duplicates.", TextWrapping = TextWrapping.Wrap,
            Style = (Style)Window.FindResource("Hint"), Margin = new Thickness(0, 10, 0, 0) };
        Fields.Children.Add(summary);
        results = new ListBox { DisplayMemberPath = "Description", MaxHeight = 100, Visibility = Visibility.Collapsed,
            Margin = new Thickness(0, 6, 0, 0), BorderBrush = (Brush)Window.FindResource("Line") };
        AutomationProperties.SetName(results, "Batch preview results");
        Fields.Children.Add(results);
        preview = new Button { Content = "Preview links" };
        preview.Click += async delegate { await Preview(); };
        Window.Find<StackPanel>("SecondaryActions").Children.Add(preview);
        submit = Window.Find<Button>("SubmitButton");
        submit.IsEnabled = false;
        urls.TextChanged += delegate { ResetPreview(); };
        folder.TextChanged += delegate { ResetPreview(); };
        automaticFolders.Checked += delegate { ResetPreview(); };
        automaticFolders.Unchecked += delegate { ResetPreview(); };
        Window.Loaded += delegate { urls.Focus(); };
    }

    private void ResetPreview()
    {
        previewedLinks = null;
        hasReady = false;
        submit.IsEnabled = false;
        results.Visibility = Visibility.Collapsed;
        summary.Text = "Preview to check links for duplicates.";
    }

    private async Task Preview()
    {
        if (previewing) return;
        previewing = true;
        hasReady = false;
        preview.IsEnabled = submit.IsEnabled = false;
        string links = urls.Text, path = Destination;
        bool useRules = automaticFolders.IsChecked == true;
        try
        {
            BatchItem[] choices = await backend.Request<BatchItem[]>(new { action = "preview_batch", urls = links, folder = path, automatic_folders = useRules });
            if (links != urls.Text || path != Destination || useRules != (automaticFolders.IsChecked == true) || !Window.IsVisible) return;
            previewedLinks = links;
            previewedDestination = path;
            ShowResults(choices, "Ready");
            hasReady = choices.Any(item => item.status == "Ready");
            submit.IsEnabled = hasReady;
        }
        catch (Exception error) { if (Window.IsVisible) ShowError(error.Message); }
        finally { previewing = false; preview.IsEnabled = true; }
    }

    private void ShowResults(BatchItem[] items, string action)
    {
        int accepted = items.Count(item => item.status == action);
        int duplicates = items.Count(item => item.status == "Duplicate");
        int invalid = items.Count(item => item.status == "Invalid");
        int failed = items.Count(item => item.status == "Could not queue");
        summary.Text = accepted + " " + action.ToLowerInvariant() + " · " + duplicates + " duplicate · " + invalid + " invalid"
            + (failed == 0 ? "" : " · " + failed + " could not queue");
        results.ItemsSource = items;
        results.Visibility = items.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (items.Length > 0) results.BringIntoView();
    }

    protected override async Task Save()
    {
        if (previewedLinks != urls.Text || previewedDestination != Destination)
            throw new ArgumentException("Preview the current links and folder before queueing.");
        double? start = schedule.Timestamp();
        preview.IsEnabled = urls.IsEnabled = folder.IsEnabled = automaticFolders.IsEnabled = false;
        try
        {
            BatchItem[] items = await backend.Request<BatchItem[]>(new
            {
                action = "add_batch", urls = previewedLinks, folder = previewedDestination,
                method = selectedMethod(), scheduled_at = start, automatic_folders = automaticFolders.IsChecked == true
            });
            BatchItem first = items.FirstOrDefault(item => item.status == "Queued");
            if (first != null) TransferId = first.id;
            ShowResults(items, "Queued");
            hasReady = items.Any(item => item.status == "Could not queue");
            canClose = first != null && !hasReady;
        }
        finally { preview.IsEnabled = urls.IsEnabled = folder.IsEnabled = automaticFolders.IsEnabled = true; }
    }
}

internal static class FileVerification
{
    public static bool Matches(string path, string expected)
    {
        string value = expected.Trim();
        if (!Regex.IsMatch(value, "\\A[0-9a-fA-F]{64}\\z"))
            throw new ArgumentException("Enter the publisher’s 64-character SHA-256 checksum.");
        using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 128 * 1024, FileOptions.SequentialScan))
        using (SHA256 sha = SHA256.Create())
        {
            string actual = BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "");
            return String.Equals(actual, value, StringComparison.OrdinalIgnoreCase);
        }
    }
}

internal sealed class VerificationSheet : Sheet
{
    private readonly Transfer job;
    private readonly TextBox checksum;
    private readonly TextBlock result;
    protected override bool CloseAfterSave { get { return false; } }

    public VerificationSheet(Window owner, Transfer job) : base(owner, "Verify file", "Check SHA-256")
    {
        this.job = job;
        Caption("File to verify");
        Fields.Children.Add(new TextBlock { Text = job.filename, TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)Window.FindResource("Muted") });
        checksum = Input("", "Expected SHA-256 checksum");
        Caption("Expected SHA-256 checksum", checksum);
        Fields.Children.Add(checksum);
        result = new TextBlock { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };
        Fields.Children.Add(result);
        Window.Find<Button>("CancelButton").Content = "Close";
        checksum.TextChanged += delegate { result.Visibility = Visibility.Collapsed; };
        Window.Loaded += delegate { checksum.Focus(); };
    }

    protected override async Task Save()
    {
        string expected = checksum.Text;
        var ink = (Brush)Window.FindResource("Ink");
        checksum.IsEnabled = false;
        result.Text = "Checking the file…";
        result.Visibility = Visibility.Visible;
        result.Foreground = ink;
        try
        {
            bool matches = await Task.Run(() => FileVerification.Matches(job.final_path, expected));
            result.Foreground = (Brush)Window.FindResource(matches ? "Accent" : "Danger");
            result.Text = matches ? "Checksum matches." : "Checksum does not match.";
        }
        catch
        {
            result.Visibility = Visibility.Collapsed;
            throw;
        }
        finally { checksum.IsEnabled = true; }
    }
}
