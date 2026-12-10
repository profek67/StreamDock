using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

internal sealed class WebWorkspace
{
    private const string Origin = "https://streamdock.local";
    private const int DwmCaptionColor = 35;
    private const int DwmTextColor = 36;
    // Match the first background stop in the WebView so the client joins the native caption.
    private static readonly Color CaptionColor = Color.FromRgb(244, 247, 246);
    private static readonly Color TitleColor = Color.FromRgb(24, 51, 47);
    private static readonly HashSet<string> EngineActions = new HashSet<string>
    {
        "add", "preview_batch", "add_batch", "pause", "resume", "cancel", "pause_all",
        "resume_all", "prioritize", "remove_history", "settings", "dismiss"
    };
    private readonly Backend backend;
    private readonly WebView2 browser = new WebView2();
    private readonly TrayIcon tray;
    private readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = Int32.MaxValue };
    private readonly string assets, profile, browserExecutableFolder = null;
    private HashSet<string> completed;
    private bool closing, allowClose, exitRequested, choosingFolder;
    public Window Window { get; private set; }

    public WebWorkspace(Backend backend, string root, string data)
    {
        this.backend = backend;
        assets = Path.Combine(root, "ui", "dist");
#if PORTABLE
        string runtimeRoot = Path.Combine(root, "dist", "webview2-runtime");
        string runtimeConfig = Path.Combine(runtimeRoot, "path.txt");
        if (Environment.Is64BitProcess && File.Exists(runtimeConfig))
        {
            string runtime = Path.Combine(runtimeRoot, File.ReadAllText(runtimeConfig).Trim());
            if (File.Exists(Path.Combine(runtime, "msedgewebview2.exe"))) browserExecutableFolder = runtime;
        }
#endif
        profile = Path.Combine(data ?? Path.Combine(Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData), "StreamDock"), "webview");
        if (!File.Exists(Path.Combine(assets, "index.html")))
            throw new InvalidOperationException("StreamDock’s interface is missing. Rebuild or reinstall StreamDock.");
        Window = new Window
        {
            Title = "StreamDock", Width = 1330, Height = 830, MinWidth = 740, MinHeight = 550,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Icon = (ImageSource)Application.Current.FindResource("StreamDockIcon"),
            Background = new SolidColorBrush(CaptionColor),
            Content = browser
        };
        tray = new TrayIcon(Window, data, Restore, delegate { exitRequested = true; Window.Close(); });
        Window.SourceInitialized += ApplyTitleBarColors;
        Window.Loaded += Start;
        Window.Closing += Close;
        Window.Closed += delegate { tray.Dispose(); browser.Dispose(); };
        Application.Current.SessionEnding += delegate { exitRequested = true; };
    }

    private void ApplyTitleBarColors(object sender, EventArgs args)
    {
        if (SystemParameters.HighContrast) return;
        IntPtr handle = new WindowInteropHelper(Window).Handle;
        uint caption = ColorRef(CaptionColor);
        uint text = ColorRef(TitleColor);
        DwmSetWindowAttribute(handle, DwmCaptionColor, ref caption, sizeof(uint));
        DwmSetWindowAttribute(handle, DwmTextColor, ref text, sizeof(uint));
    }

    private static uint ColorRef(Color color)
    {
        return (uint)(color.R | (color.G << 8) | (color.B << 16));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref uint value, int size);

    private async void Start(object sender, RoutedEventArgs args)
    {
        Window.Loaded -= Start;
        try
        {
            var environment = await CoreWebView2Environment.CreateAsync(browserExecutableFolder, profile);
            if (closing) return;
            await browser.EnsureCoreWebView2Async(environment);
            if (closing) return;
            CoreWebView2 core = browser.CoreWebView2;
            core.Settings.AreHostObjectsAllowed = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsBuiltInErrorPageEnabled = false;
            core.NavigationStarting += delegate(object source, CoreWebView2NavigationStartingEventArgs eventArgs)
            { eventArgs.Cancel = !IsAppPage(eventArgs.Uri); };
            core.NewWindowRequested += delegate(object source, CoreWebView2NewWindowRequestedEventArgs eventArgs)
            { eventArgs.Handled = true; };
            core.DownloadStarting += delegate(object source, CoreWebView2DownloadStartingEventArgs eventArgs)
            { eventArgs.Cancel = true; };
            core.SetVirtualHostNameToFolderMapping("streamdock.local", assets, CoreWebView2HostResourceAccessKind.Deny);
            core.WebMessageReceived += Receive;
            core.Navigate(Origin + "/index.html");
        }
        catch (Exception error)
        {
            if (closing) return;
            MessageBox.Show(Window, "StreamDock could not open its interface. Make sure the Microsoft Edge WebView2 Runtime is installed.\n\n" +
                error.Message, "StreamDock", MessageBoxButton.OK, MessageBoxImage.Error);
            exitRequested = true;
            Window.Close();
        }
    }

    private static bool IsAppPage(string url)
    {
        Uri uri;
        return Uri.TryCreate(url, UriKind.Absolute, out uri) && uri.GetLeftPart(UriPartial.Authority) == Origin
            && (uri.AbsolutePath == "/" || uri.AbsolutePath == "/index.html");
    }

    private async void Receive(object sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        if (closing || !IsAppPage(args.Source)) return;
        Dictionary<string, object> request;
        try { request = json.Deserialize<Dictionary<string, object>>(args.WebMessageAsJson); }
        catch (ArgumentException) { return; }
        object requestId;
        if (request == null || !request.TryGetValue("requestId", out requestId) || !(requestId is int)) return;
        request.Remove("requestId");
        try
        {
            object value = await Dispatch(Value(request, "action"), request);
            Send(new { requestId, ok = true, value });
        }
        catch (Exception error)
        {
            var serviceError = error as BackendException;
            Send(new { requestId, ok = false, error = error.Message, code = serviceError == null ? null : serviceError.Code });
        }
    }

    private async Task<object> Dispatch(string action, Dictionary<string, object> request)
    {
        if (EngineActions.Contains(action)) return await backend.Request<object>(request);
        switch (action)
        {
            case "snapshot":
                var snapshot = await backend.Request<DashboardState>(new { action = "snapshot" });
                var finished = new HashSet<string>(snapshot.jobs.Where(item => item.state == "Completed").Select(item => item.id));
                if (completed != null && finished.Except(completed).Any()) Flash();
                completed = finished;
                return snapshot;
            case "default_folder":
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            case "choose_folder":
                return ChooseFolder();
            case "clipboard_link":
                try { return DownloadSheet.DownloadUrl(Clipboard.ContainsText() ? Clipboard.GetText() : null); }
                catch (ExternalException) { return null; }
            case "copy_link":
                Clipboard.SetText(await backend.Request<string>(new { action = "source_url", id = Value(request, "id") }));
                return null;
            case "open_file":
            case "open_folder":
            case "verify_file":
                var job = await GetTransfer(Value(request, "id"));
                if (action == "open_folder")
                {
                    OpenPath(job.folder, true);
                    return null;
                }
                if (job.state != "Completed" || !File.Exists(job.final_path))
                    throw new FileNotFoundException("The completed file could not be found on disk.");
                if (action == "verify_file")
                    return await Task.Run(() => FileVerification.Matches(job.final_path, Value(request, "checksum")));
                OpenPath(job.final_path, false);
                return null;
            default: throw new ArgumentException("Unknown StreamDock action.");
        }
    }

    private async Task<Transfer> GetTransfer(string id)
    {
        var snapshot = await backend.Request<DashboardState>(new { action = "snapshot" });
        Transfer job = snapshot.jobs.FirstOrDefault(item => item.id == id);
        if (job == null) throw new ArgumentException("This download is no longer in the queue.");
        return job;
    }

    private static void OpenPath(string value, bool folder)
    {
        if (!(folder ? Directory.Exists(value) : File.Exists(value)))
            throw new FileNotFoundException(folder ? "The destination folder could not be found." : "The file could not be found.");
        Process.Start(new ProcessStartInfo { FileName = Path.GetFullPath(value), UseShellExecute = true });
    }

    private string ChooseFolder()
    {
        if (choosingFolder) return null;
        choosingFolder = true;
        try
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
            dynamic target = shell.BrowseForFolder(new WindowInteropHelper(Window).Handle.ToInt32(), "Choose the download folder", 0x41, 0);
            return target == null ? null : (string)target.Self.Path;
        }
        finally { choosingFolder = false; }
    }

    private static string Value(Dictionary<string, object> request, string key)
    {
        object value;
        return request.TryGetValue(key, out value) ? value as string : null;
    }

    private void Send(object payload)
    {
        if (!closing && browser.CoreWebView2 != null) browser.CoreWebView2.PostWebMessageAsJson(json.Serialize(payload));
    }

    private async void Close(object sender, CancelEventArgs args)
    {
        if (allowClose) return;
        args.Cancel = true;
        if (closing) return;
        closing = true;
        try
        {
            if (!exitRequested)
            {
                var snapshot = await backend.Request<DashboardState>(new { action = "snapshot" });
                if (!exitRequested && snapshot.jobs.Any(job => job.IsInProgress) && tray.Show())
                {
                    closing = false;
                    Window.Hide();
                    return;
                }
            }
            await backend.Request<object>(new { action = "close" });
        }
        catch (IOException) { }
        catch (BackendException) { }
        finally
        {
            if (closing)
            {
                allowClose = true;
                PostClose();
            }
        }
    }

    private void PostClose() { Window.Dispatcher.BeginInvoke(new Action(Window.Close)); }

    private void Restore()
    {
        if (closing) return;
        tray.Hide();
        if (!Window.IsVisible) Window.Show();
        if (Window.WindowState == WindowState.Minimized) Window.WindowState = WindowState.Normal;
        Window.Activate();
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]
    private static extern bool FlashWindow(IntPtr window, bool invert);

    private void Flash()
    {
        IntPtr handle = new WindowInteropHelper(Window).Handle;
        if (handle != GetForegroundWindow()) FlashWindow(handle, true);
    }
}
