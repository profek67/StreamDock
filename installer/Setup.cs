using System;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows;
using Microsoft.Win32;

internal static class Setup
{
    private const string HostName = "com.streamdock.browser";
    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\StreamDock";

    [STAThread]
    public static int Main(string[] args)
    {
        string stage = null;
        try
        {
            stage = Option(args, "--stage");
            if (stage == null && MessageBox.Show("Install StreamDock for your Windows account?",
                "StreamDock Setup", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
                return 0;

            string requested = Option(args, "--python");
            string python = requested == null ? null : PythonRuntime.Find(requested);
            if (python == null && !Environment.Is64BitOperatingSystem)
                throw new InvalidOperationException("The bundled Python runtime requires 64-bit Windows. "
                    + "On 32-bit Windows, use --python followed by the full path to Python 3.10 or newer.");
            string data = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string root = Path.GetFullPath(stage ?? Path.Combine(data, "Programs", "StreamDock"));
            if (stage == null)
            {
                Directory.CreateDirectory(Path.Combine(data, "StreamDock"));
                using (var guard = new FileStream(Path.Combine(data, "StreamDock", "session.lock"),
                    FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite))
                {
                    try { guard.Lock(0, 1); }
                    catch (IOException) { throw new InvalidOperationException("Close StreamDock before installing an update."); }
                    Stage(root, python);
                    Register(root);
                }
                MessageBox.Show("StreamDock is available in the Start menu.\n\nTo add browser handoff, load this folder "
                    + "as an unpacked extension in Chrome or Edge:\n" + Path.Combine(root, "browser"), "StreamDock Setup");
            }
            else
            {
                Stage(root, python);
            }
            return 0;
        }
        catch (Exception error)
        {
            if (stage == null)
                MessageBox.Show(error.Message, "StreamDock Setup", MessageBoxButton.OK, MessageBoxImage.Error);
            else
                Console.Error.WriteLine(error.Message);
            return 1;
        }
    }

    private static string Option(string[] args, string name)
    {
        int index = Array.IndexOf(args, name);
        if (index < 0) return null;
        if (index == args.Length - 1) throw new ArgumentException("Missing value for " + name + ".");
        return args[index + 1];
    }

    private static void Stage(string root, string python)
    {
        Directory.CreateDirectory(root);
        string retiredPreview = Path.Combine(root, "appearance");
        if (Directory.Exists(retiredPreview) && (File.GetAttributes(retiredPreview) & FileAttributes.ReparsePoint) == 0)
        {
            foreach (string file in new[] { "index.html", "preview.css", "preview.js" })
                File.Delete(Path.Combine(retiredPreview, file));
            if (Directory.GetFileSystemEntries(retiredPreview).Length == 0)
                Directory.Delete(retiredPreview);
        }
        string prefix = root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        using (Stream source = Assembly.GetExecutingAssembly().GetManifestResourceStream("StreamDockPayload"))
        using (var archive = new ZipArchive(source, ZipArchiveMode.Read))
        {
            foreach (ZipArchiveEntry entry in archive.Entries)
            {
                string file = Path.GetFullPath(Path.Combine(root, entry.FullName));
                if (!file.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("The installer package contains an invalid path.");
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                using (Stream from = entry.Open())
                using (Stream to = File.Create(file))
                    from.CopyTo(to);
            }
        }
        string runtimeSetting = Path.Combine(root, "python-path.txt");
        if (python == null)
        {
            try { PythonRuntime.Find(Path.Combine(root, "runtime", "python.exe")); }
            catch (InvalidOperationException error)
            {
                throw new InvalidOperationException("The bundled x64 Python runtime could not start. "
                    + "Run setup again, or use --python with a compatible Python 3.10 or newer executable.", error);
            }
            File.Delete(runtimeSetting); // Upgrades should use the bundled runtime by default.
        }
        else
            File.WriteAllText(runtimeSetting, python, new UTF8Encoding(false));
        File.Delete(Path.Combine(root, "streamdock", "ui.py")); // Retire the Tkinter frontend during upgrades.
        var json = new JavaScriptSerializer();
        File.WriteAllText(Path.Combine(root, HostName + ".json"), json.Serialize(new
        {
            name = HostName,
            description = "StreamDock browser handoff",
            path = Path.Combine(root, "StreamDockBrowserHost.exe"),
            type = "stdio",
            allowed_origins = new[] { BrowserIdentity.Origin }
        }), new UTF8Encoding(false));
    }

    private static void Register(string root)
    {
        foreach (string browser in new[] { @"Google\Chrome", @"Microsoft\Edge" })
        using (RegistryKey key = Registry.CurrentUser.CreateSubKey(@"Software\" + browser + @"\NativeMessagingHosts\" + HostName))
            key.SetValue("", Path.Combine(root, HostName + ".json"));

        string executable = Path.Combine(root, "StreamDock.exe");
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
        dynamic shortcut = shell.CreateShortcut(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.Programs), "StreamDock.lnk"));
        shortcut.TargetPath = executable;
        shortcut.WorkingDirectory = root;
        shortcut.Description = "StreamDock download manager";
        shortcut.Save();

        string powershell = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
        using (RegistryKey uninstall = Registry.CurrentUser.CreateSubKey(UninstallKey))
        {
            uninstall.SetValue("DisplayName", "StreamDock");
            uninstall.SetValue("DisplayVersion", BrowserIdentity.Version);
            uninstall.SetValue("DisplayIcon", executable);
            uninstall.SetValue("InstallLocation", root);
            uninstall.SetValue("UninstallString", "\"" + powershell + "\" -NoProfile -ExecutionPolicy Bypass -File \""
                + Path.Combine(root, "Uninstall.ps1") + "\"");
            uninstall.SetValue("NoModify", 1, RegistryValueKind.DWord);
            uninstall.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        }
    }
}
