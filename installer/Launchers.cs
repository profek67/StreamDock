using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

internal static class BrowserHost
{
    private const int MaxMessage = 32768;
    private const int WaitSeconds = 120;
    private static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = 131072, RecursionLimit = 12 };

    public static int Main(string[] args)
    {
        using (Stream output = Console.OpenStandardOutput())
        {
            try
            {
                if (args.Length == 0 || args[0].TrimEnd('/') != BrowserIdentity.Origin.TrimEnd('/'))
                    throw new ArgumentException("This extension is not authorized for StreamDock.");

                var message = ReadMessage();
                bool offer = message.ContainsKey("requestId");
                // A legacy native host rejects downloadUrl, so it cannot stage an untracked offer.
                string link = Text(message, offer ? "downloadUrl" : "url");
                Uri url;
                if (link == null || Array.Exists(link.ToCharArray(), c => Char.IsControl(c) || Char.IsWhiteSpace(c))
                    || !Uri.TryCreate(link, UriKind.Absolute, out url) || String.IsNullOrEmpty(url.Host)
                    || (url.Scheme != "http" && url.Scheme != "https") || url.UserInfo.Length != 0)
                    throw new ArgumentException("Send a direct HTTP or HTTPS link.");

                string id = offer ? Text(message, "requestId") : Guid.NewGuid().ToString("N");
                Guid parsed;
                if (!Guid.TryParseExact(id, "N", out parsed) || id != parsed.ToString("N"))
                    throw new ArgumentException("Invalid browser handoff.");
                string appData = Environment.GetEnvironmentVariable("LOCALAPPDATA")
                    ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                string data = Path.Combine(appData, "StreamDock");
                string inbox = Path.Combine(data, "inbox");
                string request = Path.Combine(inbox, id);
                long expectedBytes = PositiveBytes(message, "expectedBytes");
                string expectedMime = Mime(message, "expectedMime");
                if (offer && (expectedBytes == 0 || !expectedMime.Contains("/")))
                    throw new ArgumentException("The browser did not supply a known file size and content type.");
                object watch;
                if (!(offer && message.TryGetValue("watchOnly", out watch) && Object.Equals(watch, true)))
                {
                    Directory.CreateDirectory(inbox);
                    Stage(request, link, offer, expectedBytes, expectedMime);
                }
                if (offer)
                {
                    string result = WaitForTransfer(data, request, id, link, expectedBytes, expectedMime);
                    bool transferred = result == null;
                    Reply(output, new { ok = transferred, transferred, requestId = id,
                        message = result ?? "StreamDock accepted the transfer." });
                }
                else
                    Reply(output, new { ok = true, message = "Link sent to StreamDock. Confirm the download in the desktop app." });
                return 0;
            }
            catch (ArgumentException error)
            {
                Reply(output, new { ok = false, message = error.Message });
            }
            catch (Exception)
            {
                Reply(output, new { ok = false, message = "StreamDock could not accept the browser request." });
            }
            return 1;
        }
    }

    private static Dictionary<string, object> ReadMessage()
    {
        using (var reader = new BinaryReader(Console.OpenStandardInput()))
        {
            int size = reader.ReadInt32();
            if (size < 1 || size > MaxMessage) throw new ArgumentException("The browser request is too large or empty.");
            byte[] bytes = reader.ReadBytes(size);
            if (bytes.Length != size) throw new ArgumentException("The browser request was incomplete.");
            var message = Json.DeserializeObject(new UTF8Encoding(false, true).GetString(bytes)) as Dictionary<string, object>;
            if (message == null) throw new ArgumentException("Invalid browser handoff.");
            return message;
        }
    }

    private static void Stage(string request, string link, bool offer, long expectedBytes, string expectedMime)
    {
        var ticket = new Dictionary<string, object> { { "url", link } };
        if (offer)
        {
            var epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            ticket["expires_at"] = (DateTime.UtcNow - epoch).TotalSeconds + WaitSeconds;
            ticket["expectedBytes"] = expectedBytes;
            ticket["expectedMime"] = expectedMime;
        }
        string pending = request + ".json";
        string temporary = request + ".tmp";
        bool published = false;
        using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
            writer.Write(Json.Serialize(ticket));
        try
        {
            File.Move(temporary, pending);
            published = true;
            using (Process.Start(new ProcessStartInfo {
                FileName = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "StreamDock.exe"),
                Arguments = "--handoff", UseShellExecute = false, CreateNoWindow = true
            })) { }
        }
        catch
        {
            if (published) File.Delete(pending);
            File.Delete(temporary);
            throw;
        }
    }

    private static string WaitForTransfer(string data, string request, string id, string link,
                                          long expectedBytes, string expectedMime)
    {
        string history = Path.Combine(data, id + ".json");
        var timer = Stopwatch.StartNew();
        while (true)
        {
            bool expired = timer.Elapsed.TotalSeconds >= WaitSeconds;
            if (expired) File.Delete(request + ".json");
            // Snapshot the inbox first: accepting a ticket publishes its job before releasing the claim.
            bool pending = File.Exists(request + ".json");
            bool accepting = File.Exists(request + ".accepting");
            if (File.Exists(history))
            {
                var job = ReadJob(history);
                if (Text(job, "id") != id || Text(job, "url") != link)
                    return "The confirmed desktop link differs from this download.";
                string state = Text(job, "state");
                if (state == "Failed" || state == "Paused" || state == "Pausing" || state == "Canceled" || state == "Canceling")
                    return "The desktop transfer stopped.";
                if (state == "Completed" || (state == "Downloading" && HasReceivedBytes(job, id)))
                {
                    if (PositiveBytes(job, "total") != expectedBytes || Mime(job, "response_mime") != expectedMime)
                        return "The desktop response did not match the browser's file size and content type.";
                    if (state == "Completed")
                    {
                        string finalPath = Text(job, "final_path");
                        if (!File.Exists(finalPath) || new FileInfo(finalPath).Length != expectedBytes)
                            return "StreamDock could not verify the completed file.";
                    }
                    return null;
                }
            }
            else if (!pending && !accepting)
                return "The desktop request was dismissed or expired.";

            if (expired && (!accepting || timer.Elapsed.TotalSeconds >= WaitSeconds + 10))
                return "Timed out waiting for the desktop transfer.";
            Thread.Sleep(250);
        }
    }

    private static Dictionary<string, object> ReadJob(string path)
    {
        // The engine atomically replaces history files; let it publish while this snapshot is open.
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var reader = new StreamReader(stream, Encoding.UTF8))
            return Json.Deserialize<Dictionary<string, object>>(reader.ReadToEnd());
    }

    private static bool HasReceivedBytes(Dictionary<string, object> job, string id)
    {
        string folder = Text(job, "folder");
        if (String.IsNullOrEmpty(folder)) return false;
        string stage = Path.Combine(folder, ".streamdock-" + id);
        try
        {
            foreach (var file in new DirectoryInfo(stage).EnumerateFiles("*.part"))
                if ((file.Name == "assembled.part" || file.Name.StartsWith("block-", StringComparison.Ordinal))
                    && file.Length > 0) return true;
        }
        catch (DirectoryNotFoundException) { }
        catch (FileNotFoundException) { }
        return false;
    }

    private static string Text(Dictionary<string, object> values, string name)
    {
        object value;
        return values != null && values.TryGetValue(name, out value) ? value as string : null;
    }

    private static long PositiveBytes(Dictionary<string, object> record, string key)
    {
        object value;
        if (!record.TryGetValue(key, out value) || !(value is int || value is long)) return 0;
        return Math.Max(0L, Convert.ToInt64(value));
    }

    private static string Mime(Dictionary<string, object> record, string key)
    {
        return (Text(record, key) ?? "").Split(';')[0].Trim().ToLowerInvariant();
    }

    private static void Reply(Stream output, object reply)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(Json.Serialize(reply));
        using (var writer = new BinaryWriter(output, Encoding.UTF8, true))
        {
            writer.Write(bytes.Length);
            writer.Write(bytes);
        }
    }
}
