using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

internal static class Setup
{
    private const string HostName = "com.streamdock.browser";
    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\StreamDock";

    [STAThread]
    public static int Main(string[] args)
    {
        string stage = Option(args, "--stage");
        try
        {
            if (stage == null && MessageBox.Show("Install StreamDock for your Windows account?",
                "StreamDock Setup", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
                return 0;

            string python = FindPython(Option(args, "--python"));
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
                MessageBox.Show(error.Message, "StreamDock Setup", MessageBoxButtons.OK, MessageBoxIcon.Error);
            else
                Console.Error.WriteLine(error.Message);
            return 1;
        }
    }

    private static string Option(string[] args, string name)
    {
        int index = Array.IndexOf(args, name);
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
    }

    internal static string FindPython(string requested)
    {
        IEnumerable<string> candidates = requested == null ? PythonCandidates() : new[] { requested };
        foreach (string path in candidates)
        {
            if (!File.Exists(path)) continue;
            try
            {
                using (var check = Process.Start(new ProcessStartInfo
                {
                    FileName = Path.GetFullPath(path),
                    Arguments = "-I -B -c \"import sys; assert sys.version_info >= (3, 10)\"",
                    UseShellExecute = false,
                    CreateNoWindow = true
                }))
                {
                    if (!check.WaitForExit(6000)) check.Kill();
                    else if (check.ExitCode == 0) return Path.GetFullPath(path);
                }
            }
            catch (System.ComponentModel.Win32Exception) { }
        }
        throw new InvalidOperationException("StreamDock needs Python 3.10 or newer. Install Python, "
            + "then run this installer again. If Python is already installed, use --python followed by the full path to python.exe.");
    }

    private static IEnumerable<string> PythonCandidates()
    {
        foreach (string path in RegisteredPythonCandidates())
            yield return path;
        foreach (string directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
        {
            string candidate = directory.Trim().Trim('"');
            if (candidate.Length != 0 && !candidate.EndsWith("\\WindowsApps", StringComparison.OrdinalIgnoreCase))
                yield return Path.Combine(candidate, "python.exe");
        }
    }

    private static List<string> RegisteredPythonCandidates()
    {
        var candidates = new List<string>();
        foreach (RegistryHive hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
        foreach (RegistryView view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using (RegistryKey baseKey = RegistryKey.OpenBaseKey(hive, view))
                using (RegistryKey core = baseKey.OpenSubKey(@"Software\Python\PythonCore"))
                {
                    if (core == null) continue;
                    foreach (string name in core.GetSubKeyNames())
                    using (RegistryKey path = core.OpenSubKey(name + "\\InstallPath"))
                    {
                        if (path == null) continue;
                        string executable = path.GetValue("ExecutablePath") as string;
                        string directory = path.GetValue("") as string;
                        if (!String.IsNullOrEmpty(executable)) candidates.Add(executable);
                        else if (!String.IsNullOrEmpty(directory)) candidates.Add(Path.Combine(directory, "python.exe"));
                    }
                }
            }
            catch (System.Security.SecurityException) { }
            catch (UnauthorizedAccessException) { }
        }
        return candidates;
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
        File.WriteAllText(Path.Combine(root, "python-path.txt"), python, new UTF8Encoding(false));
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
