using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

internal static class BrowserHost
{
    private const int MaxMessage = 32768;
    private static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = MaxMessage, RecursionLimit = 12 };

    public static int Main(string[] args)
    {
        using (Stream output = Console.OpenStandardOutput())
        {
            try
            {
                if (args.Length == 0 || args[0].TrimEnd('/') != BrowserIdentity.Origin.TrimEnd('/'))
                    throw new ArgumentException("This extension is not authorized for StreamDock.");

                string link;
                using (Stream input = Console.OpenStandardInput())
                using (var reader = new BinaryReader(input))
                {
                    int size = reader.ReadInt32();
                    if (size < 1 || size > MaxMessage)
                        throw new ArgumentException("The browser request is too large or empty.");
                    byte[] bytes = reader.ReadBytes(size);
                    if (bytes.Length != size)
                        throw new ArgumentException("The browser request was incomplete.");
                    var message = Json.DeserializeObject(new UTF8Encoding(false, true).GetString(bytes))
                        as Dictionary<string, object>;
                    object value;
                    link = message != null && message.TryGetValue("url", out value) ? value as string : null;
                    Uri url;
                    if (link == null || Array.Exists(link.ToCharArray(), character => Char.IsControl(character) || Char.IsWhiteSpace(character))
                        || !Uri.TryCreate(link, UriKind.Absolute, out url) || String.IsNullOrEmpty(url.Host)
                        || (url.Scheme != "http" && url.Scheme != "https") || url.UserInfo.Length != 0)
                        throw new ArgumentException("Send a direct HTTP or HTTPS link.");
                }

                string appData = Environment.GetEnvironmentVariable("LOCALAPPDATA")
                    ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                string inbox = Path.Combine(appData,
                    "StreamDock", "inbox");
                Directory.CreateDirectory(inbox);
                string request = Path.Combine(inbox, Guid.NewGuid().ToString("N"));
                File.WriteAllText(request + ".tmp", Json.Serialize(new { url = link }), new UTF8Encoding(false));
                try
                {
                    File.Move(request + ".tmp", request + ".json");
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "StreamDock.exe"),
                        Arguments = "--handoff",
                        UseShellExecute = false,
                        CreateNoWindow = true
                    });
                }
                catch
                {
                    File.Delete(request + ".json");
                    File.Delete(request + ".tmp");
                    throw;
                }
                Reply(output, true, "Link sent to StreamDock. Confirm the download in the desktop app.");
                return 0;
            }
            catch (ArgumentException error)
            {
                Reply(output, false, error.Message);
            }
            catch (Exception)
            {
                Reply(output, false, "StreamDock could not accept the browser request.");
            }
            return 1;
        }
    }

    private static void Reply(Stream output, bool ok, string message)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(Json.Serialize(new { ok, message }));
        using (var writer = new BinaryWriter(output, Encoding.UTF8, true))
        {
            writer.Write(bytes.Length);
            writer.Write(bytes);
        }
    }
}
