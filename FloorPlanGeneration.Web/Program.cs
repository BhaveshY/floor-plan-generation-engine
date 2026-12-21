using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using FloorPlanGeneration.Cli;
using FloorPlanGeneration;
using FloorPlanGeneration.Schema;
using FloorPlanGeneration.Exchange;
using FloorPlanGeneration.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

const int MaxGenerateRequestBodyKilobytes = 256;
const long MaxGenerateRequestBodyBytes = MaxGenerateRequestBodyKilobytes * 1024L;
const int MaxVariantValidationRequestBodyMegabytes = 4;
const long MaxVariantValidationRequestBodyBytes = MaxVariantValidationRequestBodyMegabytes * 1024L * 1024L;
const int MaxPromptRequestBodyKilobytes = 16;
const long MaxPromptRequestBodyBytes = MaxPromptRequestBodyKilobytes * 1024L;
const int RequestReadBufferBytes = 16 * 1024;

Dictionary<string, string> samples = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
{
    { "apartment-120", "apartment-120-input.json" },
    { "rectangular-core", "rectangular-core-input.json" },
    { "l-shaped-core", "l-shaped-core-input.json" },
    { "moderately-irregular-core", "moderately-irregular-core-input.json" },
    { "infeasible-narrow", "infeasible-narrow-input.json" },
    { "staedtebau-v2", "staedtebau-v2-input.json" }
};

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
builder.Services.AddResponseCompression(options => options.MimeTypes = new[] { "application/json" });
builder.Services.Configure<Microsoft.AspNetCore.Http.Json.JsonOptions>(options =>
{
    ConfigureJson(options.SerializerOptions);
});

WebApplication app = builder.Build();
app.UseStatusCodePages(async statusCodeContext =>
{
    HttpResponse response = statusCodeContext.HttpContext.Response;
    if (response.StatusCode == StatusCodes.Status400BadRequest && !response.HasStarted)
    {
        response.ContentType = "application/json";
        await response.WriteAsJsonAsync(new
        {
            error = "invalid_request",
            message = "Request JSON could not be bound. Check property names and the expected body shape."
        });
    }
});
app.Use(async (context, next) =>
{
    context.Response.OnStarting(() =>
    {
        ApplyBrowserSecurityHeaders(context.Response);
        ApplyResponseCachePolicy(context.Request.Path, context.Response);

        return System.Threading.Tasks.Task.CompletedTask;
    });

    HttpRequest request = context.Request;
    if (request.Path.StartsWithSegments("/api/prompt") || request.Path.StartsWithSegments("/api/studio"))
    {
        IPAddress remote = context.Connection.RemoteIpAddress;
        string host = request.Host.Host;
        bool loopback = string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase) ||
            IPAddress.TryParse(host.Trim('[', ']'), out IPAddress parsed) && IPAddress.IsLoopback(parsed);
        string origin = request.Headers.Origin.ToString();
        if (!loopback || remote != null && !IPAddress.IsLoopback(remote) ||
            origin.Length > 0 && !string.Equals(origin, request.Scheme + "://" + request.Host, StringComparison.OrdinalIgnoreCase))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsJsonAsync(new { error = "local_only", message = "Use Plan Studio on this computer." });
            return;
        }
    }
    await next();
});

app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = context =>
    {
        ApplyResponseCachePolicy(context.Context.Request.Path, context.Context.Response);
    }
});

// A site review embeds vector plans and evidence for each option. Compress that response only.
app.UseWhen(c => c.Request.Path == "/api/studio/review", branch => branch.UseResponseCompression());
app.MapGet("/", () => Results.Content(BrowserWorkspace.Html, "text/html"));
app.MapGet("/api/studio/mark.svg", () => Results.Content(BrowserWorkspace.Mark, "image/svg+xml"));
app.MapGet("/api/studio/review.js", () => Results.Content(BrowserWorkspace.Script, "text/javascript"));
app.MapGet("/api/studio/review.css", () => Results.Content(BrowserWorkspace.Styles, "text/css"));
SemaphoreSlim studio = new(1, 1);
app.MapPost("/api/studio/{operation}", async (string operation, HttpRequest httpRequest, CancellationToken cancelled) =>
{
    if (operation is not ("review" or "bundle")) return Results.NotFound();
    if (!IsJsonRequest(httpRequest)) return Results.StatusCode(415);
    try
    {
        BrowserRequest request = await ReadBoundedJsonBodyAsync<BrowserRequest>(httpRequest, 32 * 1024 * 1024);
        await studio.WaitAsync(cancelled);
        BrowserResult result;
        try { result = BrowserWorkspace.Open(request, operation == "bundle"); }
        finally { studio.Release(); }
        return result.Archive == null
            ? Results.Content(result.Json, "application/json", statusCode: result.Status)
            : Results.Stream(result.Archive, "application/zip", "plan-studio.zip");
    }
    catch (PayloadTooLargeException) { return Results.StatusCode(413); }
    catch (JsonException) { return Results.BadRequest(new { message = "Check the project and revision format." }); }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
    {
        return Results.Problem("Check local storage for space to prepare the drawing.");
    }
});

// Health probes the bundled artifacts instead of hardcoding ok=true, so
// automation notices a broken deployment before the first real request.
app.MapGet("/api/health", async () =>
{
    bool samplesOk = true;
    foreach (string fileName in samples.Values)
    {
        string samplePath = Path.Combine("samples", "floor-plan-generation", fileName);
        samplesOk = samplesOk && await ReadArtifactOrNullAsync(samplePath) != null;
    }

    bool schemasOk =
        await ReadArtifactOrNullAsync(Path.Combine("schemas", "floor-plan-engine-input.schema.json")) != null &&
        await ReadArtifactOrNullAsync(Path.Combine("schemas", "floor-plan-engine-output.schema.json")) != null &&
        await ReadArtifactOrNullAsync(Path.Combine("schemas", "studio-edited-plan.schema.json")) != null &&
        await ReadArtifactOrNullAsync(Path.Combine("schemas", "building-model.schema.json")) != null;

    return Results.Json(new
    {
        ok = samplesOk && schemasOk,
        engine = "FloorPlanGeneration",
        schemaVersion = EngineMetadata.CurrentSchemaVersion,
        samples = samples.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase),
        artifacts = new
        {
            samples = samplesOk ? "ok" : "missing",
            schemas = schemasOk ? "ok" : "missing"
        }
    });
});

app.MapGet("/api/manifest", () => Results.Json(new
{
    name = "floor-plan-engine-web-api",
    product = EngineMetadata.ProductName,
    version = EngineMetadata.ProductVersion,
    contract = "Local JSON API for validating and generating floor plan variants.",
    endpoints = new object[]
    {
        new
        {
            method = "POST",
            path = "/api/studio/review or /api/studio/bundle",
            body = "{ sample } or { document, change? }",
            result = "Local checked drawing and exact project text, or complete ZIP with CAD exports."
        },
        new
        {
            method = "GET",
            path = "/api/health",
            result = "Engine status, schema version, and bundled sample names."
        },
        new
        {
            method = "GET",
            path = "/api/samples",
            result = "Bundled sample names, file names, and descriptions."
        },
        new
        {
            method = "GET",
            path = "/api/samples/{name}",
            result = "EngineInput JSON for a bundled sample."
        },
        new
        {
            method = "GET",
            path = "/api/schemas/{floor|site|office|request|input|output|model|studio-edit}",
            result = "Packaged JSON Schema artifact."
        },
        new
        {
            method = "POST",
            path = "/api/generate",
            body = "{ input, sampleName, seed, variants, validateOnly }",
            result = "Response summary plus full EngineOutput JSON."
        },
        new
        {
            method = "POST",
            path = "/api/export/{format}",
            body = "{ input, variant }",
            result = "Checked IFC2X3, DXF, model JSON or SVG attachment. Use ifc, dxf, model or svg."
        },
        new
        {
            method = "POST",
            path = "/api/validate-variant",
            body = "{ input, variant }",
            result = "Authoritative validation and refreshed metrics for generated or studio-edited geometry."
        },
        new
        {
            method = "GET",
            path = "/api/prompt/status",
            result = "Sign-in status of Codex and Claude Code. The local reader needs neither."
        },
        new
        {
            method = "POST",
            path = "/api/prompt/parse",
            body = "{ brief, provider }",
            result = "Sanitized brief intent parsed by the local AI CLI, or an error reason."
        }
    },
    limits = new
    {
        variantsMin = 1,
        variantsMax = 20,
        requestBodyMaxKb = MaxGenerateRequestBodyKilobytes,
        promptBodyMaxKb = MaxPromptRequestBodyKilobytes
    },
    automationNotes = new[]
    {
        "Provide either input or sampleName, not both.",
        "Set validateOnly to true for fast contract and feasibility checks.",
        "The output property contains the complete EngineOutput contract."
    }
}));

app.MapGet("/api/samples", () =>
{
    var result = samples.Keys
        .OrderBy(k => k, StringComparer.OrdinalIgnoreCase)
        .Select(name => new
        {
            name,
            fileName = samples[name],
            description = SampleDescription(name)
        });

    return Results.Json(result);
});

app.MapGet("/api/samples/{name}", async (string name) =>
{
    string json = await ReadSampleOrNullAsync(name, samples);
    if (json == null)
    {
        return SampleNotFoundResult();
    }

    return Results.Content(json, "application/json");
});

// The licensed Akkurat faces are drop-in assets that may be absent (see
// wwwroot/fonts/README.md); this manifest lets the client register only the
// files that exist, so a machine without them never requests a missing font.
app.MapGet("/api/fonts", () =>
{
    string fontsRoot = Path.Combine(app.Environment.WebRootPath ?? string.Empty, "fonts");
    string[] fontExtensions = { ".otf", ".ttf", ".woff", ".woff2" };
    List<string> files = Directory.Exists(fontsRoot)
        ? Directory.EnumerateFiles(fontsRoot)
            .Where(path => fontExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
            .Select(Path.GetFileName)
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .ToList()
        : new List<string>();

    return Results.Json(new { files });
});

app.MapGet("/api/schemas/{kind}", async (string kind) =>
{
    string fileName = CliApplication.SchemaFile(kind);
    if (fileName == null) return Results.BadRequest(new
    {
        error = "invalid_schema_kind", message = "Use floor, site, office, request, input, output, model or studio-edit."
    });
    string json = await ReadArtifactOrNullAsync(Path.Combine("schemas", fileName));
    if (json == null)
    {
        return Results.NotFound(new { error = "schema_not_found", message = fileName + " was not found." });
    }

    return Results.Content(json, "application/json");
});

BriefIntentService briefIntentService = new BriefIntentService(
    message => app.Logger.LogWarning("{BriefCliDiagnostic}", message));

app.MapGet("/api/prompt/status", async (HttpRequest request) =>
    Results.Json(await briefIntentService.StatusAsync(request.HttpContext.RequestAborted)));

app.MapPost("/api/prompt/parse", async (HttpRequest httpRequest) =>
{
    string correlationId = httpRequest.HttpContext.TraceIdentifier;
    if (!IsJsonRequest(httpRequest))
    {
        return UnsupportedMediaTypeResult(correlationId);
    }

    BriefParseRequest request;
    try
    {
        request = await ReadBoundedJsonBodyAsync<BriefParseRequest>(httpRequest, MaxPromptRequestBodyBytes);
    }
    catch (PayloadTooLargeException)
    {
        return PayloadTooLargeResult(
            correlationId,
            "Brief parse requests must be " + MaxPromptRequestBodyKilobytes + " KB or smaller.");
    }
    catch (Exception ex) when (ex is ArgumentException || ex is JsonException || ex is IOException)
    {
        return InvalidRequestResult(correlationId);
    }

    if (request == null || string.IsNullOrWhiteSpace(request.Brief))
    {
        return Results.BadRequest(new
        {
            error = "empty_brief",
            message = "Provide a non-empty brief string.",
            correlationId
        });
    }

    BriefParseOutcome outcome = await briefIntentService.ParseAsync(
        request.Brief,
        httpRequest.HttpContext.RequestAborted,
        request.Provider);
    return Results.Json(outcome);
});

app.MapPost("/api/generate", async (HttpRequest httpRequest) =>
{
    string correlationId = httpRequest.HttpContext.TraceIdentifier;
    if (!IsJsonRequest(httpRequest))
    {
        return UnsupportedMediaTypeResult(correlationId);
    }

    GenerationRequest request;
    try
    {
        request = await ReadBoundedJsonBodyAsync<GenerationRequest>(httpRequest, MaxGenerateRequestBodyBytes);
        if (request == null)
        {
            throw new ArgumentException("Request body is required.");
        }
    }
    catch (PayloadTooLargeException)
    {
        return PayloadTooLargeResult(
            correlationId,
            "Generation requests must be " + MaxGenerateRequestBodyKilobytes + " KB or smaller.");
    }
    catch (Exception ex) when (ex is ArgumentException || ex is JsonException || ex is IOException)
    {
        return InvalidRequestResult(correlationId);
    }

    EngineInput input;
    try
    {
        input = await ResolveInputAsync(request, samples);
        ApplyOverrides(input, request);
    }
    catch (Exception ex) when (ex is ArgumentException || ex is JsonException || ex is FileNotFoundException)
    {
        return InvalidInputResult(correlationId);
    }

    EngineOutput output;
    try
    {
        FloorPlanEngine engine = new FloorPlanEngine();
        // The engine swallows unexpected exceptions by contract; this hook is
        // the only place the full stack trace survives, keyed to the id the
        // client received so a report can be matched to the log line.
        engine.OnUnexpectedException = ex => app.Logger.LogError(
            ex, "Engine failure [{CorrelationId}]", correlationId);
        output = request.ValidateOnly
            ? engine.Validate(input)
            : engine.Generate(input);
        if (request.AllowDrawingOnly && output.Diagnostics.Any(d => d.Code == "generation.graph_budget"))
        {
            output = engine.GenerateForDrawing(input);
            output.Diagnostics.Add(Diagnostic.Info("generation.drawing_only", "Large floor. Dense graph export is unavailable."));
        }
    }
    catch (Exception ex)
    {
        app.Logger.LogError(ex, "Generation failed outside the engine [{CorrelationId}]", correlationId);
        return GenerationFailedResult(correlationId);
    }

    return Results.Json(BuildResponse(output, request.ValidateOnly));
});

app.MapPost("/api/validate-variant", (HttpRequest request) => ReviewOrExport(request, null));
app.MapPost("/api/export/{format}", (HttpRequest request, string format) => ReviewOrExport(request, format));

async Task<IResult> ReviewOrExport(HttpRequest httpRequest, string format)
{
    if (format != null && !PlanExchange.Supports(format))
    {
        return Results.BadRequest(new { error = "invalid_format", message = "Choose ifc, dxf, model or svg." });
    }
    string correlationId = httpRequest.HttpContext.TraceIdentifier;
    if (!IsJsonRequest(httpRequest))
    {
        return UnsupportedMediaTypeResult(correlationId);
    }

    VariantValidationRequest request;
    try
    {
        request = await ReadBoundedJsonBodyAsync<VariantValidationRequest>(
            httpRequest,
            MaxVariantValidationRequestBodyBytes);
        if (request == null || request.Input == null || request.Variant == null)
        {
            throw new ArgumentException("Input and variant are required.");
        }
    }
    catch (PayloadTooLargeException)
    {
        return PayloadTooLargeResult(correlationId, "Variant validation requests exceed the maximum request size.");
    }
    catch (Exception ex) when (ex is ArgumentException || ex is JsonException || ex is IOException)
    {
        app.Logger.LogWarning(ex, "Invalid variant validation request [{CorrelationId}]", correlationId);
        return InvalidRequestResult(correlationId);
    }

    if (format != null)
    {
        try
        {
            ExchangeFile file = PlanExchange.Export(request.Input, request.Variant, format);
            return Results.File(System.Text.Encoding.UTF8.GetBytes(file.Text), file.MediaType, "floor-plan." + file.Extension);
        }
        catch (ExchangeException ex)
        {
            return Results.UnprocessableEntity(new { error = "invalid_plan", message = ex.UserMessage });
        }
        catch (Exception ex)
        {
            app.Logger.LogError(ex, "Drawing export failed [{CorrelationId}]", correlationId);
            return GenerationFailedResult(correlationId);
        }
    }

    FloorPlanEngine engine = new FloorPlanEngine();
    engine.OnUnexpectedException = ex => app.Logger.LogError(ex, "Variant validation failure [{CorrelationId}]", correlationId);
    EngineOutput output = engine.ValidateVariant(request.Input, request.Variant, false);
    return Results.Json(BuildResponse(output, true));
}

// Unknown API paths return a JSON 404 instead of the HTML shell, so automation
// gets a parseable error rather than a 200 full of markup.
app.Map("/api/{**rest}", () => Results.Json(new
{
    error = "unknown_endpoint",
    message = "No API endpoint matches this path. GET /api/manifest lists the available endpoints."
}, statusCode: StatusCodes.Status404NotFound));

app.MapFallbackToFile("index.html");

app.Run();

static bool ShouldDisableResponseCache(PathString path)
{
    string value = path.Value ?? string.Empty;
    return value.Length == 0
        || value == "/"
        || value.StartsWith("/api/", StringComparison.OrdinalIgnoreCase)
        || value.EndsWith(".html", StringComparison.OrdinalIgnoreCase);
}

static void ApplyResponseCachePolicy(PathString path, HttpResponse response)
{
    string value = path.Value ?? string.Empty;
    if (value.StartsWith("/vendor/", StringComparison.OrdinalIgnoreCase))
    {
        // Vendor libraries only ever change via a file swap; let them cache hard.
        response.Headers.CacheControl = "public, max-age=31536000, immutable";
        return;
    }

    if (ShouldDisableResponseCache(path))
    {
        DisableResponseCache(response);
        return;
    }

    // App assets are version-busted with ?v= query strings, so a day of
    // caching keeps reloads fast without ever pinning a stale bundle.
    response.Headers.CacheControl = "public, max-age=86400";
}

static void DisableResponseCache(HttpResponse response)
{
    response.Headers.CacheControl = "no-store, no-cache, must-revalidate";
    response.Headers.Pragma = "no-cache";
    response.Headers.Expires = "0";
}

static void ApplyBrowserSecurityHeaders(HttpResponse response)
{
    const string contentSecurityPolicy =
        "default-src 'self'; " +
        "script-src 'self'; " +
        "style-src 'self'; " +
        "img-src 'self' data: blob:; " +
        "connect-src 'self'; " +
        "object-src 'none'; " +
        "base-uri 'self'; " +
        "form-action 'self'; " +
        "frame-ancestors 'none'";

    response.Headers["Content-Security-Policy"] = contentSecurityPolicy;
    response.Headers["Cross-Origin-Opener-Policy"] = "same-origin";
    response.Headers["Cross-Origin-Resource-Policy"] = "same-origin";
    response.Headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=(), clipboard-write=(self)";
    response.Headers["Referrer-Policy"] = "no-referrer";
    response.Headers["X-Content-Type-Options"] = "nosniff";
    response.Headers["X-DNS-Prefetch-Control"] = "off";
    response.Headers["X-Download-Options"] = "noopen";
    response.Headers["X-Frame-Options"] = "DENY";
    response.Headers["X-Permitted-Cross-Domain-Policies"] = "none";
}

static bool IsJsonRequest(HttpRequest httpRequest)
{
    string contentType = httpRequest.ContentType ?? string.Empty;
    int parameterStart = contentType.IndexOf(';');
    string mediaType = parameterStart >= 0
        ? contentType.Substring(0, parameterStart).Trim()
        : contentType.Trim();

    return string.Equals(mediaType, "application/json", StringComparison.OrdinalIgnoreCase)
        || mediaType.EndsWith("+json", StringComparison.OrdinalIgnoreCase);
}

static async Task<T> ReadBoundedJsonBodyAsync<T>(HttpRequest httpRequest, long maxBytes)
{
    if (httpRequest.ContentLength.HasValue
        && httpRequest.ContentLength.Value > maxBytes)
    {
        throw new PayloadTooLargeException();
    }

    using MemoryStream body = new MemoryStream();
    byte[] buffer = new byte[RequestReadBufferBytes];
    while (true)
    {
        int bytesRead = await httpRequest.Body.ReadAsync(buffer, 0, buffer.Length);
        if (bytesRead == 0)
        {
            break;
        }

        if (body.Length + bytesRead > maxBytes)
        {
            throw new PayloadTooLargeException();
        }

        body.Write(buffer, 0, bytesRead);
    }

    body.Position = 0;
    return await JsonSerializer.DeserializeAsync<T>(body, EngineJsonOptions());
}

static IResult PayloadTooLargeResult(string correlationId, string message)
{
    return Results.Json(new
    {
        error = "payload_too_large",
        message,
        correlationId
    }, statusCode: StatusCodes.Status413PayloadTooLarge);
}

static IResult UnsupportedMediaTypeResult(string correlationId)
{
    return Results.Json(new
    {
        error = "unsupported_media_type",
        message = "Requests must use Content-Type: application/json.",
        correlationId
    }, statusCode: StatusCodes.Status415UnsupportedMediaType);
}

static IResult InvalidRequestResult(string correlationId)
{
    return Results.BadRequest(new
    {
        error = "invalid_request",
        message = "Request JSON could not be bound. Check property names and the expected body shape.",
        correlationId
    });
}

static IResult InvalidInputResult(string correlationId)
{
    return Results.BadRequest(new
    {
        error = "invalid_input",
        message = "Input could not be resolved. Use a known sample or provide a valid input object.",
        correlationId
    });
}

static IResult SampleNotFoundResult()
{
    return Results.NotFound(new
    {
        error = "sample_not_found",
        message = "Sample could not be found. Use a known bundled sample name."
    });
}

static IResult GenerationFailedResult(string correlationId)
{
    return Results.Json(new
    {
        error = "generation_failed",
        message = "The engine could not complete this request. Review diagnostics or adjust the input.",
        correlationId
    }, statusCode: StatusCodes.Status500InternalServerError);
}

static async Task<EngineInput> ResolveInputAsync(GenerationRequest request, Dictionary<string, string> samples)
{
    if (request == null)
    {
        throw new ArgumentException("Request body is required.");
    }

    bool hasInput = request.Input.HasValue && request.Input.Value.ValueKind == JsonValueKind.Object;
    bool hasSample = !string.IsNullOrWhiteSpace(request.SampleName);
    if (hasInput && hasSample)
    {
        throw new ArgumentException("Provide either input or sampleName, not both.");
    }

    JsonSerializerOptions options = EngineJsonOptions();
    if (hasSample)
    {
        string sampleJson = await ReadSampleOrNullAsync(request.SampleName, samples);
        if (sampleJson == null)
        {
            throw new ArgumentException("Unknown sample '" + request.SampleName + "'.");
        }

        return JsonSerializer.Deserialize<EngineInput>(sampleJson, options);
    }

    if (!hasInput)
    {
        throw new ArgumentException("Provide an EngineInput object.");
    }

    return request.Input.Value.Deserialize<EngineInput>(options);
}

static void ApplyOverrides(EngineInput input, GenerationRequest request)
{
    if (input == null || request == null)
    {
        return;
    }

    if (request.Seed.HasValue)
    {
        if (input.Project == null) input.Project = new ProjectInfo();
        input.Project.Seed = request.Seed.Value;
    }

    if (request.Variants.HasValue)
    {
        if (request.Variants.Value < 1 || request.Variants.Value > 20)
        {
            throw new ArgumentException("variants must be between 1 and 20.");
        }

        if (input.GenerationSettings == null) input.GenerationSettings = new GenerationSettings();
        input.GenerationSettings.VariantCount = request.Variants.Value;
    }
}

static object BuildResponse(EngineOutput output, bool validateOnly)
{
    LayoutVariant best = output.Variants == null
        ? null
        : output.Variants
            .Where(v => v.Validation != null && v.Validation.Passed)
            .FirstOrDefault() ?? output.Variants.FirstOrDefault();

    return new
    {
        status = output.Status,
        mode = validateOnly ? "validate" : "generate",
        projectId = output.ProjectId,
        schemaVersion = output.Metadata != null ? output.Metadata.SchemaVersion : EngineMetadata.CurrentSchemaVersion,
        variantCount = output.Variants != null ? output.Variants.Count : 0,
        validVariantCount = output.Variants != null
            ? output.Variants.Count(v => v.Validation != null && v.Validation.Passed)
            : 0,
        diagnosticCount = output.Diagnostics != null ? output.Diagnostics.Count : 0,
        bestVariantId = best != null ? best.VariantId : string.Empty,
        bestScore = best != null && best.Metrics != null ? best.Metrics.Score : 0.0,
        output
    };
}

static async Task<string> ReadSampleOrNullAsync(string sampleName, Dictionary<string, string> samples)
{
    if (!samples.TryGetValue(sampleName ?? string.Empty, out string fileName))
    {
        return null;
    }

    return await ReadArtifactOrNullAsync(Path.Combine("samples", "floor-plan-generation", fileName));
}

static async Task<string> ReadArtifactOrNullAsync(string relativePath)
{
    foreach (string root in ArtifactSearchRoots())
    {
        string candidate = Path.Combine(root, relativePath);
        try
        {
            if (File.Exists(candidate))
            {
                return await File.ReadAllTextAsync(candidate);
            }
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            // A locked or unreadable copy in one search root must not 500 the
            // request when a later root still holds a readable artifact.
        }
    }

    return null;
}

static IEnumerable<string> ArtifactSearchRoots()
{
    HashSet<string> roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    foreach (string root in SearchRootChain(AppContext.BaseDirectory, roots))
    {
        yield return root;
    }

    foreach (string root in SearchRootChain(Directory.GetCurrentDirectory(), roots))
    {
        yield return root;
    }
}

static IEnumerable<string> SearchRootChain(string start, HashSet<string> roots)
{
    if (string.IsNullOrWhiteSpace(start))
    {
        yield break;
    }

    DirectoryInfo directory = new DirectoryInfo(Path.GetFullPath(start));
    while (directory != null)
    {
        if (roots.Add(directory.FullName))
        {
            yield return directory.FullName;
        }

        directory = directory.Parent;
    }
}

static string SampleDescription(string sampleName)
{
    switch (sampleName)
    {
        case "apartment-120":
            return "120 m² apartment with three bedrooms, two bathrooms and a south-facing living room.";
        case "rectangular-core":
            return "Simple rectangular floorplate with one core. Best for first runs.";
        case "l-shaped-core":
            return "L-shaped orthogonal floorplate with a blocking core.";
        case "moderately-irregular-core":
            return "Stepped orthogonal floorplate with a blocking core and richer layout.";
        case "infeasible-narrow":
            return "Intentionally infeasible sample for checking diagnostics.";
        case "staedtebau-v2":
            return "Architectural apartment divider with area caps, paired wet zones, extras, and a spatial graph.";
        default:
            return "Bundled floor plan engine sample.";
    }
}

static JsonSerializerOptions EngineJsonOptions()
{
    return Program.SharedEngineJsonOptions;
}

static void ConfigureJson(JsonSerializerOptions options)
{
    options.PropertyNameCaseInsensitive = true;
    options.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
    options.DictionaryKeyPolicy = JsonNamingPolicy.CamelCase;
    options.UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow;
    options.WriteIndented = true;
}

public sealed class GenerationRequest
{
    public bool AllowDrawingOnly { get; set; }
    public string SampleName { get; set; }
    public JsonElement? Input { get; set; }
    public int? Seed { get; set; }
    public int? Variants { get; set; }
    public bool ValidateOnly { get; set; }
}

public sealed class VariantValidationRequest
{
    public EngineInput Input { get; set; }
    public LayoutVariant Variant { get; set; }
}

public sealed class PayloadTooLargeException : Exception
{
}

public partial class Program
{
    // One shared instance: JsonSerializerOptions caches its type metadata, so a
    // fresh allocation per call would rebuild that cache on every request.
    internal static readonly JsonSerializerOptions SharedEngineJsonOptions = CreateEngineJsonOptions();

    private static JsonSerializerOptions CreateEngineJsonOptions()
    {
        JsonSerializerOptions options = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DictionaryKeyPolicy = JsonNamingPolicy.CamelCase,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            WriteIndented = true
        };
        return options;
    }
}
