using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

internal abstract class Sheet
{
    public Window Window { get; private set; }
    protected StackPanel Fields { get; private set; }
    private readonly TextBlock errorMessage;
    private bool saving;

    protected Sheet(Window owner, string title, string submit)
    {
        Window = Views.Load<Window>("Sheet");
        Window.Owner = owner;
        Window.Title = title;
        Window.MaxHeight = Math.Min(Window.MaxHeight, SystemParameters.WorkArea.Height);
        Window.MaxWidth = SystemParameters.WorkArea.Width;
        Window.Find<TextBlock>("SheetTitle").Text = title;
        Fields = Window.Find<StackPanel>("Fields");
        errorMessage = Window.Find<TextBlock>("ErrorMessage");
        var primary = Window.Find<Button>("SubmitButton");
        var cancel = Window.Find<Button>("CancelButton");
        primary.Content = submit;
        Window.Closing += delegate(object sender, System.ComponentModel.CancelEventArgs args) { if (saving) args.Cancel = true; };
        primary.Click += async delegate
        {
            if (saving) return;
            saving = true;
            primary.IsEnabled = cancel.IsEnabled = false;
            errorMessage.Visibility = Visibility.Collapsed;
            bool accepted = false;
            try { await Save(); accepted = true; }
            catch (Exception error) { ShowError(error.Message); }
            finally { saving = false; primary.IsEnabled = CanSubmit; cancel.IsEnabled = true; }
            if (accepted && CloseAfterSave) Window.DialogResult = true;
        };
    }

    protected abstract Task Save();
    protected virtual bool CloseAfterSave { get { return true; } }
    protected virtual bool CanSubmit { get { return true; } }

    protected void ShowError(string message)
    {
        errorMessage.Text = message;
        errorMessage.Visibility = Visibility.Visible;
    }

    protected void Caption(string value, UIElement target = null)
    {
        Fields.Children.Add(new Label { Content = value, Target = target, Padding = new Thickness(0),
            FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, Fields.Children.Count == 0 ? 0 : 12, 0, 5),
            Foreground = (Brush)Window.FindResource("Ink") });
    }

    protected void Section(string heading = null)
    {
        if (Fields.Children.Count > 0)
            Fields.Children.Add(new Border { Height = 1, Background = (Brush)Window.FindResource("Line"),
                Margin = new Thickness(0, 17, 0, heading == null ? 0 : 12) });
        if (heading != null)
            Fields.Children.Add(new TextBlock { Text = heading, FontSize = 16, FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 0, 6), Foreground = (Brush)Window.FindResource("Ink") });
    }

    protected static TextBox Input(string value, string label)
    {
        var result = new TextBox { Text = value, MinHeight = 34 };
        AutomationProperties.SetName(result, label);
        return result;
    }

    protected TextBox FolderField(string destination, string label = "Save to")
    {
        var folder = Input(destination, label);
        Caption(label, folder);
        var row = new DockPanel();
        var browse = new Button { Content = "Browse…", MinWidth = 78, Margin = new Thickness(8, 0, 0, 0) };
        AutomationProperties.SetName(browse, "Browse for " + label.ToLowerInvariant() + " folder");
        DockPanel.SetDock(browse, Dock.Right);
        row.Children.Add(browse);
        row.Children.Add(folder);
        Fields.Children.Add(row);
        browse.Click += delegate
        {
            try
            {
                dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
                dynamic target = shell.BrowseForFolder(new WindowInteropHelper(Window).Handle.ToInt32(), "Choose the download folder", 0x41, 0);
                if (target != null) folder.Text = target.Self.Path;
            }
            catch (Exception error) { ShowError(error.Message); }
        };
        return folder;
    }

    protected CheckBox FolderRulesField(TextBox folder, bool configured)
    {
        var rules = new CheckBox { Content = "Use automatic folders", Margin = new Thickness(0, 7, 0, 0), IsChecked = configured };
        if (configured)
        {
            Fields.Children.Add(rules);
            folder.TextChanged += delegate { rules.IsChecked = false; };
        }
        return rules;
    }

    protected Func<string> MethodField()
    {
        Caption("Download method");
        var methods = new WrapPanel { Margin = new Thickness(0, 2, 0, 5) };
        var normal = new RadioButton { Content = "Normal", GroupName = "Method", IsChecked = true, Margin = new Thickness(0, 0, 21, 0) };
        var segmented = new RadioButton { Content = "Segmented", GroupName = "Method", Margin = new Thickness(0, 0, 21, 0) };
        var automatic = new RadioButton { Content = "Auto", GroupName = "Method" };
        methods.Children.Add(normal);
        methods.Children.Add(segmented);
        methods.Children.Add(automatic);
        Fields.Children.Add(methods);
        var explanation = new TextBlock { Text = "Downloads the file over one connection.", TextWrapping = TextWrapping.Wrap,
            Style = (Style)Window.FindResource("Hint"), Margin = new Thickness(0, 1, 0, 0) };
        normal.Checked += delegate { explanation.Text = "Downloads the file over one connection."; };
        segmented.Checked += delegate { explanation.Text = "Requests parts in parallel when the server supports safe byte ranges."; };
        automatic.Checked += delegate { explanation.Text = "Chooses Segmented for large files when the server supports safe byte ranges."; };
        Fields.Children.Add(explanation);
        return () => automatic.IsChecked == true ? "auto" : segmented.IsChecked == true ? "segmented" : "normal";
    }
}

internal sealed class DownloadSheet : Sheet
{
    private readonly Backend backend;
    private readonly BrowserLink link;
    private readonly TextBox url, folder, fileName;
    private readonly Func<string> selectedMethod;
    private readonly CheckBox automaticFolders;
    private readonly ScheduleField schedule;
    public string Destination { get { return folder.Text.Trim(); } }
    public string TransferId { get; private set; }

    public DownloadSheet(Window owner, Backend backend, string destination, BrowserLink handoff,
                         bool folderRules = false, string droppedUrl = null)
        : base(owner, handoff == null ? "New download" : "Download from browser", "Start download")
    {
        this.backend = backend;
        link = handoff;
        url = Input(handoff == null ? droppedUrl ?? ClipboardUrl() : handoff.url, "Download link");
        Caption("Download link", url);
        Fields.Children.Add(url);

        fileName = Input("", "File name (optional)");
        Caption("File name (optional)", fileName);
        Fields.Children.Add(fileName);

        folder = FolderField(destination);
        automaticFolders = FolderRulesField(folder, folderRules);

        Section();
        selectedMethod = MethodField();
        schedule = new ScheduleField(Fields, handoff == null || !handoff.automatic);
        Window.Loaded += delegate { (handoff == null ? url : folder).Focus(); };
    }

    protected override async Task Save()
    {
        string address = url.Text.Trim();
        TransferId = await backend.Request<string>(new
        {
            action = "add", url = address, folder = Destination, filename = fileName.Text.Trim(),
            method = selectedMethod(), automatic_folders = automaticFolders.IsChecked == true,
            request_id = link != null && String.Equals(address, link.url, StringComparison.Ordinal) ? link.id : null,
            scheduled_at = schedule.Timestamp()
        });
    }

    private static string ClipboardUrl()
    {
        try
        {
            if (!Clipboard.ContainsText()) return "";
            return DownloadUrl(Clipboard.GetText()) ?? "";
        }
        catch (ExternalException) { }
        return "";
    }

    internal static string DownloadUrl(string text)
    {
        if (String.IsNullOrWhiteSpace(text)) return null;
        string value = text.Trim();
        Uri parsed;
        return !value.Any(Char.IsWhiteSpace) && Uri.TryCreate(value, UriKind.Absolute, out parsed)
            && (parsed.Scheme == Uri.UriSchemeHttp || parsed.Scheme == Uri.UriSchemeHttps) ? value : null;
    }
}

internal sealed class SettingsSheet : Sheet
{
    private readonly Backend backend;
    private readonly TextBox[] inputs;
    private readonly Dictionary<string, TextBox> categoryInputs = new Dictionary<string, TextBox>();
    private readonly TextBlock liveConnections;

    public SettingsSheet(Window owner, Backend backend, DashboardState snapshot) : base(owner, "Transfer settings", "Save settings")
    {
        this.backend = backend;
        Preferences initial = snapshot.settings;
        Section("Transfer limits");
        string[] labels = { "Active downloads", "Connections per segmented download", "Connections per host", "Speed limit (KiB/s, 0 for unlimited)" };
        int[] values = { initial.active, initial.workers, initial.per_host, initial.speed_kib };
        inputs = new TextBox[labels.Length];
        for (int i = 0; i < inputs.Length; i++)
        {
            var field = Input(values[i].ToString(), labels[i]);
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            field.Width = 80;
            field.TextAlignment = TextAlignment.Right;
            field.Margin = new Thickness(8, 0, 0, 0);
            DockPanel.SetDock(field, Dock.Right);
            row.Children.Add(field);
            row.Children.Add(new Label { Content = labels[i], Target = field, Padding = new Thickness(0, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)Window.FindResource("Ink") });
            Fields.Children.Add(row);
            inputs[i] = field;
        }
        Caption("Open connections by host");
        liveConnections = new TextBlock { TextWrapping = TextWrapping.Wrap, Style = (Style)Window.FindResource("Hint") };
        Fields.Children.Add(liveConnections);
        ShowConnections(snapshot.connections);
        Section("Automatic download folders");
        Fields.Children.Add(new TextBlock
        {
            Text = "Rules use the file extension from the name you enter or the download link.",
            Style = (Style)Window.FindResource("Hint"), TextWrapping = TextWrapping.Wrap
        });
        foreach (string category in new[] { "archives", "videos", "documents", "installers" })
        {
            string current;
            if (initial.category_folders == null || !initial.category_folders.TryGetValue(category, out current)) current = "";
            categoryInputs.Add(category, FolderField(current, Char.ToUpperInvariant(category[0]) + category.Substring(1)));
        }
    }

    public void ShowConnections(Dictionary<string, int> hosts)
    {
        liveConnections.Text = hosts.Count == 0 ? "No open connections."
            : String.Join("  ·  ", hosts.OrderBy(host => host.Key).Select(host => host.Key + " (" + host.Value + ")"));
    }

    protected override async Task Save()
    {
        var values = new int[inputs.Length];
        for (int i = 0; i < inputs.Length; i++)
        {
            if (Int32.TryParse(inputs[i].Text, out values[i])) continue;
            inputs[i].Focus();
            throw new ArgumentException("Enter a whole number for each setting.");
        }
        await backend.Request<object>(new
        {
            action = "settings",
            settings = new
            {
                active = values[0], workers = values[1], per_host = values[2], speed_kib = values[3],
                category_folders = categoryInputs.ToDictionary(entry => entry.Key, entry => entry.Value.Text.Trim())
            }
        });
    }
}
