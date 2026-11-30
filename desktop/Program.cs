using System;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media.Imaging;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        try
        {
            string root = AppDomain.CurrentDomain.BaseDirectory;
            string python = Argument(args, "--python");
            string data = Argument(args, "--data-dir");
#if PORTABLE
            if (!HasDownloadEngine(root)) root = Path.GetFullPath(Path.Combine(root, ".."));
            if (!HasDownloadEngine(root))
                throw new InvalidOperationException("Open StreamDock.exe from the StreamDock project folder.");
            if (python == null) python = PythonRuntime.Find(null, root);
            if (data == null) data = Path.Combine(root, ".streamdock-data");
#else
            if (python == null)
            {
                string preference = Path.Combine(root, "python-path.txt");
                python = File.Exists(preference) ? File.ReadAllText(preference).Trim() : Path.Combine(root, "runtime", "python.exe");
                if (!File.Exists(python))
                    throw new InvalidOperationException("The configured Python runtime is missing. Reinstall StreamDock or supply --python.");
            }
#endif
            bool handoff = Array.IndexOf(args, "--handoff") >= 0;
            using (var backend = new Backend(python, root, data))
            {
                try { backend.Connect().GetAwaiter().GetResult(); }
                catch (BackendException error)
                {
                    if (error.Code == "already_running")
                    {
                        bool activated = TrayIcon.ActivateExisting(data);
                        if (handoff || activated) return 0;
                    }
                    throw;
                }
                return RunFrontend(backend, root, data);
            }
        }
        catch (Exception error)
        {
            MessageBox.Show(error.Message, "StreamDock", MessageBoxButton.OK, MessageBoxImage.Error);
            return 1;
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadLibrary(string fileName);

    private static int RunFrontend(Backend backend, string root, string data)
    {
        string library = Path.Combine(root, "desktop", "webview2");
        string loader = Path.Combine(library, Environment.Is64BitProcess ? "x64" : "x86", "WebView2Loader.dll");
        if (LoadLibrary(loader) == IntPtr.Zero)
            throw new InvalidOperationException("StreamDock’s WebView2 files are missing or incompatible. Rebuild or reinstall StreamDock.");
        AppDomain.CurrentDomain.AssemblyResolve += delegate(object sender, ResolveEventArgs args)
        {
            string name = new AssemblyName(args.Name).Name;
            if (name != "Microsoft.Web.WebView2.Core" && name != "Microsoft.Web.WebView2.Wpf") return null;
            return Assembly.LoadFrom(Path.Combine(library, name + ".dll"));
        };
        return RunWindow(backend, root, data);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int RunWindow(Backend backend, string root, string data)
    {
        var app = new Application();
        using (Stream icon = typeof(Program).Assembly.GetManifestResourceStream("StreamDock.Icon"))
            app.Resources.Add("StreamDockIcon", BitmapFrame.Create(icon, BitmapCreateOptions.None, BitmapCacheOption.OnLoad));
        return app.Run(new WebWorkspace(backend, root, data).Window);
    }

#if PORTABLE
    private static bool HasDownloadEngine(string folder)
    {
        return File.Exists(Path.Combine(folder, "streamdock", "desktop_service.py"));
    }
#endif

    private static string Argument(string[] args, string name)
    {
        int index = Array.IndexOf(args, name);
        if (index < 0) return null;
        if (index == args.Length - 1) throw new ArgumentException("Missing value for " + name + ".");
        return args[index + 1];
    }
}
