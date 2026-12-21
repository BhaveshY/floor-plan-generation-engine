using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FloorPlanGeneration.Cli;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record BrowserRequest(string Sample = null, string Document = null, ChangeRequest Change = null);

public sealed record BrowserResult(int Status, string Json, Stream Archive = null);

// The browser and the CLI solve the same project and use the exact same
// renderer. The caller supplies data, never local input or destination paths.
public static class BrowserWorkspace
{
    public static string Html => Review.Template();
    public static string Mark => Review.Asset("mark.svg");
    public static string Styles => Review.Asset("review.css");
    public static string Script => Review.Asset("review.js");

    private static BrowserResult Bad(string message) => new(400, JsonSerializer.Serialize(new { message }));

    public static BrowserResult Open(BrowserRequest request, bool download)
    {
        if (request == null || (request.Sample == null) == (request.Document == null) ||
            request.Sample != null && (request.Change != null || request.Sample.Length > 80 || request.Sample.StartsWith('-')))
            return Bad("Open one project or choose one example.");
        if (request.Document != null && Encoding.UTF8.GetByteCount(request.Document) > 16 * 1024 * 1024)
            return Bad("Choose a project up to 16 MB.");
        DirectoryInfo temp = Directory.CreateTempSubdirectory("studio-");
        try
        {
            string folder = Path.Combine(temp.FullName, "design");
            string[] args = request.Sample == null ? new[] { "--bundle", folder } : new[] { "--sample", request.Sample, "--bundle", folder };
            using StringReader input = new(request.Document ?? "");
            using StringWriter report = new(), errors = new();
            object data = null;
            int code = CliApplication.Run(args, input, report, errors, request.Change, download ? null : value => data = value);
            if (code != 0) return code == 64 || report.GetStringBuilder().Length == 0 ?
                Bad("Check the project or sample and try again.") : new BrowserResult(422, report.ToString());
            if (!download)
            {
                string document = File.ReadAllText(Path.Combine(folder, "design.plan.json"));
                return new BrowserResult(200, JsonSerializer.Serialize(new { data, document }, StudioProject.Json));
            }
            FileStream zip = new(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()),
                FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 65536, FileOptions.DeleteOnClose);
            try
            {
                ZipFile.CreateFromDirectory(folder, zip, CompressionLevel.Fastest, false);
                zip.Position = 0;
                return new BrowserResult(200, null, zip);
            }
            catch
            {
                zip.Dispose();
                throw;
            }
        }
        finally { temp.Delete(true); }
    }
}
