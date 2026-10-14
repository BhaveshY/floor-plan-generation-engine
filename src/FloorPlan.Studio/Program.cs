using System.Text.Json;
using System.Text.Json.Serialization;
using FloorPlan.Engine;
using FloorPlan.Engine.Editing;
using FloorPlan.Engine.Input;
using FloorPlan.Engine.Output;
using Microsoft.AspNetCore.Http.Json;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

// Loopback only unless the operator explicitly configures other URLs.
if (string.IsNullOrEmpty(builder.Configuration["urls"]) && string.IsNullOrEmpty(builder.Configuration["ASPNETCORE_URLS"]))
{
    builder.WebHost.UseUrls("http://127.0.0.1:5127");
}

builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = Api.MaxBodyBytes);
builder.Services.Configure<JsonOptions>(options =>
{
    options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
    options.SerializerOptions.PropertyNameCaseInsensitive = true;
    options.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower));
});
builder.Services.AddProblemDetails();

WebApplication app = builder.Build();
app.UseExceptionHandler();
app.Use(async (context, next) =>
{
    // The studio only ever talks to its own origin.
    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    context.Response.Headers["Referrer-Policy"] = "no-referrer";
    context.Response.Headers["Content-Security-Policy"] =
        "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data: blob:; connect-src 'self'; font-src 'self'; frame-ancestors 'none'; base-uri 'none'";
    await next();
});
app.UseDefaultFiles();
app.UseStaticFiles(new StaticFileOptions
{
    // Always revalidate so a rebuilt studio never runs stale scripts.
    OnPrepareResponse = ctx => ctx.Context.Response.Headers.CacheControl = "no-cache",
});

Api.Map(app);
app.Run();

/// <summary>The studio's HTTP API.</summary>
public static class Api
{
    public const long MaxBodyBytes = 8 * 1024 * 1024;

    public static void Map(WebApplication app)
    {
        RouteGroupBuilder api = app.MapGroup("/api");

        api.MapGet("/health", () => Results.Ok(new { ok = true, engine = FloorPlanEngine.EngineName, version = FloorPlanEngine.Version, schemaVersion = PlanWriter.SchemaVersion }));

        api.MapGet("/samples", () => Results.Ok(Samples.Names.Select(n => new { name = n, description = Samples.Descriptions.GetValueOrDefault(n, string.Empty) })));

        api.MapGet("/samples/{name}", (string name) => Samples.Json(name) is string json
            ? Results.Content(json, "application/json")
            : Problem(404, "unknown_sample", $"There is no sample named '{name}'."));

        api.MapGet("/schemas/{kind}", (string kind) => Samples.Schema(kind) is string json
            ? Results.Content(json, "application/schema+json")
            : Problem(404, "unknown_schema", "Use 'input' or 'output'."));

        api.MapPost("/brief", (BriefRequest request) =>
        {
            BriefIntent intent = BriefParser.Parse(request.Text);
            EngineInput input = BriefBuilder.Build(intent);
            return Results.Ok(new { understood = intent.Understood, dwelling = intent.Dwelling, seed = intent.Seed, input });
        });

        api.MapPost("/generate", (GenerateRequest request) =>
        {
            EngineInput? input;
            IReadOnlyList<string> understood = Array.Empty<string>();
            if (request.Input is JsonElement element)
            {
                input = ParseInput(element, out string? error);
                if (input is null)
                {
                    return Problem(400, "invalid_input", error!);
                }
            }
            else if (!string.IsNullOrWhiteSpace(request.Brief))
            {
                BriefIntent intent = BriefParser.Parse(request.Brief);
                input = BriefBuilder.Build(intent);
                understood = intent.Understood;
            }
            else if (!string.IsNullOrWhiteSpace(request.SampleName))
            {
                input = Samples.Input(request.SampleName!);
                if (input is null)
                {
                    return Problem(404, "unknown_sample", $"There is no sample named '{request.SampleName}'.");
                }
            }
            else
            {
                return Problem(400, "missing_input", "Send 'input' (an engine input document), 'brief' (text) or 'sampleName'.");
            }

            EngineOutput output = FloorPlanEngine.Generate(input, request.Seed, request.Variants);
            VariantOut? best = output.Variants.FirstOrDefault(v => v.VariantId == output.BestVariantId);
            return Results.Ok(new GenerateResponse(
                output.Status,
                output.Metadata.Mode,
                output.ProjectId,
                output.SchemaVersion,
                output.VariantCount,
                output.ValidVariantCount,
                output.BestVariantId,
                best?.Score,
                understood,
                input,
                output));
        });

        api.MapPost("/edit", (EditRequest request) =>
        {
            EngineInput? input = request.Input is JsonElement i ? ParseInput(i, out string? error) : null;
            if (input is null || request.Variant is not JsonElement v || request.Command is null)
            {
                return Problem(400, "invalid_edit", "Send 'input', 'variant' and 'command'.");
            }

            VariantOut variant;
            try
            {
                variant = PlanReader.Parse(v);
            }
            catch (Exception ex) when (ex is JsonException or FormatException)
            {
                return Problem(400, "invalid_variant", ex.Message);
            }

            return Results.Ok(FloorPlanEngine.Edit(input, variant, request.Command));
        });

        api.MapPost("/validate", (EditRequest request) =>
        {
            EngineInput? input = request.Input is JsonElement i ? ParseInput(i, out string? _) : null;
            if (input is null || request.Variant is not JsonElement v)
            {
                return Problem(400, "invalid_request", "Send 'input' and 'variant'.");
            }

            try
            {
                // An edit that changes nothing re-derives and re-validates the plan.
                EditResponse result = FloorPlanEngine.Edit(input, PlanReader.Parse(v), new EditCommand { Op = "revalidate" });
                return Results.Ok(result);
            }
            catch (Exception ex) when (ex is JsonException or FormatException)
            {
                return Problem(400, "invalid_variant", ex.Message);
            }
        });
    }

    private static EngineInput? ParseInput(JsonElement element, out string? error) =>
        EngineJson.ParseInput(element.GetRawText(), out error);

    private static IResult Problem(int status, string code, string detail) =>
        Results.Problem(detail: detail, statusCode: status, title: code, extensions: new Dictionary<string, object?> { ["code"] = code });
}

public sealed record BriefRequest(string? Text);

public sealed record GenerateRequest(JsonElement? Input, string? SampleName, string? Brief, int? Seed, int? Variants);

public sealed record GenerateResponse(
    string Status,
    string Mode,
    string ProjectId,
    string SchemaVersion,
    int VariantCount,
    int ValidVariantCount,
    string? BestVariantId,
    double? BestScore,
    IReadOnlyList<string> Understood,
    EngineInput Input,
    EngineOutput Output);

public sealed record EditRequest(JsonElement? Input, JsonElement? Variant, EditCommand? Command);

public partial class Program
{
}
