using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

internal static class PythonRuntime
{
    internal static string Find(string requested, string root = null)
    {
        IEnumerable<string> candidates = requested == null ? PythonCandidates(root) : new[] { requested };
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
            + "then reopen StreamDock. If Python is already installed, use --python followed by the full path to python.exe.");
    }

    private static IEnumerable<string> PythonCandidates(string root)
    {
        if (root != null) yield return Path.Combine(root, "runtime", "python.exe");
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
}
