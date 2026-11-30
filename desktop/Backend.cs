using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

internal sealed class Transfer
{
    public string id { get; set; }
    public string filename { get; set; }
    public string source_host { get; set; }
    public string category { get; set; }
    public string folder { get; set; }
    public string state { get; set; }
    public string method { get; set; }
    public string mode { get; set; }
    public string error { get; set; }
    public string final_path { get; set; }
    public long downloaded { get; set; }
    public long? total { get; set; }
    public double speed { get; set; }
    public double? elapsed_seconds { get; set; }
    public double? completed_at { get; set; }
    public double? history_saved_at { get; set; }
    public long[][] parts { get; set; }
    public double? eta_seconds { get; set; }
    public double? scheduled_at { get; set; }
    public int priority { get; set; }
    public long queue_order { get; set; }
    public string fallback_reason { get; set; }

    public double Progress
    {
        get { return state == "Completed" ? 1 : total.GetValueOrDefault() > 0 ? Math.Min(1, (double)downloaded / total.Value) : 0; }
    }

    public string MethodLabel
    {
        get
        {
            if (FallsBack) return "Single connection";
            if (method != "auto") return method == "segmented" ? "Segmented" : "Normal";
            if (mode == "Single stream") return "Normal (Auto)";
            if (mode == "Parallel ranges" || mode == "Assembling file" || mode == "Resumable stream") return "Segmented (Auto)";
            return "Auto";
        }
    }
    public string DisplayState { get { return state == "Queued" && scheduled_at.HasValue ? "Scheduled" : state; } }
    public bool IsStopping { get { return state == "Pausing" || state == "Canceling"; } }
    public bool IsInProgress { get { return state == "Queued" || state == "Downloading" || IsStopping; } }
    public bool CanCancel { get { return state == "Queued" || state == "Downloading" || state == "Pausing" || state == "Paused"; } }
    public bool FallsBack { get { return method == "segmented" && mode == "Single stream"; } }
}

internal sealed class BatchItem
{
    public string url { get; set; }
    public string status { get; set; }
    public string id { get; set; }
    public string folder { get; set; }
    public string error { get; set; }
    public string Description { get { return status + "   " + url + (String.IsNullOrEmpty(folder) ? "" : "  →  " + folder)
        + (String.IsNullOrEmpty(error) ? "" : "   " + error); } }
}

internal sealed class Preferences
{
    public int active { get; set; }
    public int workers { get; set; }
    public int per_host { get; set; }
    public int speed_kib { get; set; }
    public Dictionary<string, string> category_folders { get; set; }
    public bool HasAutomaticFolders { get { return category_folders != null && category_folders.Count > 0; } }
}

internal sealed class BrowserLink
{
    public string id { get; set; }
    public string url { get; set; }
    public bool automatic { get; set; }
}

internal sealed class DashboardState
{
    public Transfer[] jobs { get; set; }
    public Preferences settings { get; set; }
    public Dictionary<string, int> connections { get; set; }
    public int load_warnings { get; set; }
    public BrowserLink inbox { get; set; }
}

internal sealed class BackendReply<T>
{
    public bool ok { get; set; }
    public T value { get; set; }
    public string error { get; set; }
    public string code { get; set; }
}

internal sealed class BackendException : Exception
{
    public readonly string Code;
    public BackendException(string message, string code = null) : base(message) { Code = code; }
}

internal sealed class Backend : IDisposable
{
    private readonly Process process;
    private readonly SemaphoreSlim requests = new SemaphoreSlim(1);
    private readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = Int32.MaxValue };

    public Backend(string python, string root, string data)
    {
        string arguments = "-E -s -B -X utf8 -m streamdock.desktop_service";
        if (data != null)
            arguments += " --data-dir " + Quote(Path.GetFullPath(data));
        process = Process.Start(new ProcessStartInfo
        {
            FileName = python, Arguments = arguments, WorkingDirectory = root,
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true
        });
    }

    private static string Quote(string path)
    {
        if (path.Contains("\"")) throw new ArgumentException("The history path is invalid.");
        string withoutSlash = path.TrimEnd('\\');
        return "\"" + withoutSlash + new string('\\', 2 * (path.Length - withoutSlash.Length)) + "\"";
    }

    public async Task Connect()
    {
        await Read<object>().ConfigureAwait(false);
    }

    public async Task<T> Request<T>(object payload)
    {
        await requests.WaitAsync();
        try
        {
            // ASCII JSON avoids relying on the current Windows console code page for pipe input.
            string line = Regex.Replace(json.Serialize(payload), @"[^\x00-\x7F]", value => "\\u" + ((int)value.Value[0]).ToString("x4"));
            await process.StandardInput.WriteLineAsync(line);
            await process.StandardInput.FlushAsync();
            return await Read<T>();
        }
        finally
        {
            requests.Release();
        }
    }

    private async Task<T> Read<T>()
    {
        string response = await process.StandardOutput.ReadLineAsync().ConfigureAwait(false);
        if (response == null) throw new BackendException("The download service closed unexpectedly.", "disconnected");
        BackendReply<T> reply = json.Deserialize<BackendReply<T>>(response);
        if (!reply.ok) throw new BackendException(reply.error, reply.code);
        return reply.value;
    }

    public void Dispose()
    {
        process.StandardInput.Close();
        process.Dispose();
    }
}
