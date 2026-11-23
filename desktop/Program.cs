using System;
using System.IO;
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
                    if (error.Code == "already_running" && (handoff || TrayIcon.ActivateExisting(data))) return 0;
                    throw;
                }
                var app = new Application();
                using (Stream icon = typeof(Program).Assembly.GetManifestResourceStream("StreamDock.Icon"))
                    app.Resources.Add("StreamDockIcon", BitmapFrame.Create(icon, BitmapCreateOptions.None, BitmapCacheOption.OnLoad));
                app.Resources.MergedDictionaries.Add(Views.Load<ResourceDictionary>("Theme"));
                return app.Run(new Workspace(backend, data).Window);
            }
        }
        catch (Exception error)
        {
            MessageBox.Show(error.Message, "StreamDock", MessageBoxButton.OK, MessageBoxImage.Error);
            return 1;
        }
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
