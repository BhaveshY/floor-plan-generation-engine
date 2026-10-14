using System.IO;
using System.Net;
using System.Text;

namespace FloorPlan.AutoCad;

/// <summary>Synchronous client for the local studio server (blocking calls keep AutoCAD's command context simple).</summary>
internal sealed class EngineClient
{
    public EngineClient(string? baseUrl = null)
    {
        BaseUrl = (string.IsNullOrWhiteSpace(baseUrl) ? DefaultUrl : baseUrl!).TrimEnd('/');
    }

    /// <summary>FP_URL overrides the default loopback address of scripts/run-web.</summary>
    public static string DefaultUrl =>
        Environment.GetEnvironmentVariable("FP_URL") is { Length: > 0 } url ? url : "http://127.0.0.1:5127";

    public string BaseUrl { get; }

    public Dictionary<string, object> Get(string path) => Send("GET", path, null);

    public Dictionary<string, object> Post(string path, object body) => Send("POST", path, Json.Write(body));

    private Dictionary<string, object> Send(string method, string path, string? body)
    {
        HttpWebRequest request = (HttpWebRequest)WebRequest.Create(BaseUrl + path);
        request.Method = method;
        request.Accept = "application/json";
        request.Timeout = 180_000;
        request.ReadWriteTimeout = 180_000;
        request.Proxy = null;
        if (body is not null)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(body);
            request.ContentType = "application/json";
            request.ContentLength = bytes.Length;
            using Stream stream = request.GetRequestStream();
            stream.Write(bytes, 0, bytes.Length);
        }

        try
        {
            using HttpWebResponse response = (HttpWebResponse)request.GetResponse();
            return Json.Parse(Read(response));
        }
        catch (WebException ex) when (ex.Response is HttpWebResponse error)
        {
            string text = Read(error);
            string detail = text;
            try
            {
                detail = Json.Parse(text).Str("detail") ?? text;
            }
            catch (Exception parse) when (parse is FormatException or ArgumentException or InvalidOperationException)
            {
            }

            throw new InvalidOperationException($"The engine refused the request ({(int)error.StatusCode}): {detail}");
        }
        catch (WebException ex)
        {
            throw new InvalidOperationException($"The engine at {BaseUrl} is not reachable ({ex.Status}). Start it with scripts\\run-web.ps1.");
        }
    }

    private static string Read(WebResponse response)
    {
        using StreamReader reader = new(response.GetResponseStream()!, Encoding.UTF8);
        return reader.ReadToEnd();
    }
}
