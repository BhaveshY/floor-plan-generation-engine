using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;

namespace FloorPlan.Studio.Tests;

/// <summary>The studio HTTP API end to end through the real pipeline (middleware, routing, JSON options).</summary>
public sealed class StudioApiTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;

    public StudioApiTests(WebApplicationFactory<Program> factory) => _factory = factory;

    private HttpClient Client() => _factory.CreateClient();

    private static async Task<JsonElement> Json(HttpResponseMessage response)
    {
        using JsonDocument doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return doc.RootElement.Clone();
    }

    private async Task<JsonElement> Post(string path, object body, HttpStatusCode expected = HttpStatusCode.OK)
    {
        HttpResponseMessage response = await Client().PostAsJsonAsync(path, body);
        Assert.True(response.StatusCode == expected, $"{path}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return await Json(response);
    }

    private static async Task AssertProblem(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        JsonElement problem = await Json(response);
        Assert.Equal(code, problem.GetProperty("code").GetString());
        Assert.Equal(code, problem.GetProperty("title").GetString());
        Assert.Equal((int)status, problem.GetProperty("status").GetInt32());
        Assert.False(string.IsNullOrEmpty(problem.GetProperty("detail").GetString()));
    }

    /// <summary>Generates the narrow-strip sample (small and fast) and returns the response.</summary>
    private Task<JsonElement> GenerateSample(string name = "narrow-strip") => Post("/api/generate", new { sampleName = name });

    [Fact]
    public async Task HealthReportsTheEngineVersion()
    {
        HttpResponseMessage response = await Client().GetAsync("/api/health");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        JsonElement health = await Json(response);
        Assert.True(health.GetProperty("ok").GetBoolean());
        Assert.Equal("3.0.0", health.GetProperty("version").GetString());
        Assert.Equal("eba-floor-plan-engine/3.0.0", health.GetProperty("engine").GetString());
        Assert.Equal("3.0", health.GetProperty("schemaVersion").GetString());
    }

    [Fact]
    public async Task SamplesAreListedAndServed()
    {
        JsonElement list = await Json(await Client().GetAsync("/api/samples"));
        string[] names = list.EnumerateArray().Select(s => s.GetProperty("name").GetString()!).ToArray();
        Assert.Equal(new[] { "rectangular-core", "l-shaped-core", "moderately-irregular-core", "narrow-strip" }, names);
        Assert.All(list.EnumerateArray(), s => Assert.False(string.IsNullOrEmpty(s.GetProperty("description").GetString())));

        HttpResponseMessage sample = await Client().GetAsync("/api/samples/l-shaped-core");
        Assert.Equal(HttpStatusCode.OK, sample.StatusCode);
        Assert.Equal("application/json", sample.Content.Headers.ContentType?.MediaType);
        JsonElement input = await Json(sample);
        Assert.Equal("l-shaped-core-sample", input.GetProperty("project").GetProperty("id").GetString());
    }

    [Fact]
    public async Task UnknownSampleIs404() =>
        await AssertProblem(await Client().GetAsync("/api/samples/no-such-sample"), HttpStatusCode.NotFound, "unknown_sample");

    [Theory]
    [InlineData("input")]
    [InlineData("output")]
    public async Task SchemasAreServed(string kind)
    {
        HttpResponseMessage response = await Client().GetAsync("/api/schemas/" + kind);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/schema+json", response.Content.Headers.ContentType?.MediaType);
        JsonElement schema = await Json(response);
        Assert.Equal($"https://bhaveshy.github.io/floor-plan-generation-engine/schemas/3.0/floor-plan-engine-{kind}.schema.json", schema.GetProperty("$id").GetString());
    }

    [Fact]
    public async Task UnknownSchemaIs404() =>
        await AssertProblem(await Client().GetAsync("/api/schemas/bogus"), HttpStatusCode.NotFound, "unknown_schema");

    [Fact]
    public async Task BriefTextBecomesAnInput()
    {
        JsonElement result = await Post("/api/brief", new { text = "2 BHK apartment with a study" });
        Assert.True(result.GetProperty("dwelling").GetBoolean());
        Assert.True(result.GetProperty("seed").GetInt32() > 0);
        Assert.Equal(new[] { "single dwelling · 2 bedrooms", "study" }, result.GetProperty("understood").EnumerateArray().Select(u => u.GetString()));
        JsonElement input = result.GetProperty("input");
        Assert.Equal("single_dwelling", input.GetProperty("generationSettings").GetProperty("layoutMode").GetString());
        JsonElement dwelling = input.GetProperty("program").GetProperty("dwelling");
        Assert.Equal(2, dwelling.GetProperty("bedrooms").GetInt32());
        Assert.Equal(1, dwelling.GetProperty("study").GetInt32());

        // Nulls are omitted, so the returned input passes the engine's strict reader as is.
        Assert.False(input.GetProperty("project").TryGetProperty("tolerance", out _));
        JsonElement generated = await Post("/api/generate", new { input });
        Assert.Equal("succeeded", generated.GetProperty("status").GetString());
    }

    [Fact]
    public async Task GenerateFromASample()
    {
        JsonElement result = await Post("/api/generate", new { sampleName = "narrow-strip", seed = 7, variants = 2 });
        Assert.Equal("succeeded", result.GetProperty("status").GetString());
        Assert.Equal("multi_unit", result.GetProperty("mode").GetString());
        Assert.Equal("narrow-strip-sample", result.GetProperty("projectId").GetString());
        Assert.Equal("3.0", result.GetProperty("schemaVersion").GetString());
        Assert.Equal(2, result.GetProperty("variantCount").GetInt32());
        Assert.Equal(2, result.GetProperty("validVariantCount").GetInt32());
        Assert.Equal("variant-01", result.GetProperty("bestVariantId").GetString());
        Assert.True(result.GetProperty("bestScore").GetDouble() > 0);
        Assert.Empty(result.GetProperty("understood").EnumerateArray());

        JsonElement output = result.GetProperty("output");
        Assert.Equal(7, output.GetProperty("metadata").GetProperty("seed").GetInt32());
        Assert.Equal(2, output.GetProperty("variants").GetArrayLength());
        Assert.Equal("narrow-strip-sample", result.GetProperty("input").GetProperty("project").GetProperty("id").GetString());
    }

    [Fact]
    public async Task GenerateFromABrief()
    {
        JsonElement result = await Post("/api/generate", new { brief = "2 BHK apartment with a study" });
        Assert.Equal("succeeded", result.GetProperty("status").GetString());
        Assert.Equal("single_dwelling", result.GetProperty("mode").GetString());
        Assert.Contains("study", result.GetProperty("understood").EnumerateArray().Select(u => u.GetString()));
        JsonElement best = result.GetProperty("output").GetProperty("variants")[0];
        string[] rooms = best.GetProperty("rooms").EnumerateArray().Select(r => r.GetProperty("roomType").GetString()!).ToArray();
        Assert.Equal(2, rooms.Count(r => r == "bedroom"));
        Assert.Contains("study", rooms);
    }

    [Fact]
    public async Task GenerateFromAnInputDocument()
    {
        JsonElement sample = await Json(await Client().GetAsync("/api/samples/narrow-strip"));
        JsonElement result = await Post("/api/generate", new { input = sample, variants = 1 });
        Assert.Equal("succeeded", result.GetProperty("status").GetString());
        Assert.Equal(1, result.GetProperty("variantCount").GetInt32());
    }

    [Fact]
    public async Task InvalidInputIsAProblem()
    {
        object body = new { input = new { floorplate = new { outer = new { points = Array.Empty<object>() } }, bogus = 1 } };
        HttpResponseMessage response = await Client().PostAsJsonAsync("/api/generate", body);
        await AssertProblem(response, HttpStatusCode.BadRequest, "invalid_input");
    }

    [Fact]
    public async Task InputThatParsesButIsInvalidReturnsInvalidInputStatus()
    {
        // Strict JSON passes; the geometry check reports the failure in the engine result.
        object body = new { input = new { floorplate = new { outer = new { points = new[] { new { x = 0, y = 0 }, new { x = 10, y = 0 }, new { x = 4, y = 6 } } } } } };
        JsonElement result = await Post("/api/generate", body);
        Assert.Equal("invalid_input", result.GetProperty("status").GetString());
        Assert.Contains(result.GetProperty("output").GetProperty("diagnostics").EnumerateArray(), d => d.GetProperty("code").GetString() == "input.polygon_invalid");
    }

    [Fact]
    public async Task GenerateNeedsSomethingToGenerate()
    {
        await AssertProblem(await Client().PostAsJsonAsync("/api/generate", new { }), HttpStatusCode.BadRequest, "missing_input");
        await AssertProblem(await Client().PostAsJsonAsync("/api/generate", new { sampleName = "nope" }), HttpStatusCode.NotFound, "unknown_sample");
    }

    [Fact]
    public async Task RevalidateEditKeepsThePlan()
    {
        JsonElement generated = await GenerateSample();
        JsonElement variant = generated.GetProperty("output").GetProperty("variants")[0];
        JsonElement result = await Post("/api/edit", new { input = generated.GetProperty("input"), variant, command = new { op = "revalidate" } });
        Assert.True(result.GetProperty("accepted").GetBoolean());
        Assert.Equal("Plan checked.", result.GetProperty("message").GetString());
        Assert.Empty(result.GetProperty("newErrors").EnumerateArray());
        Assert.Equal(variant.GetProperty("rooms").GetRawText(), result.GetProperty("variant").GetProperty("rooms").GetRawText());
        Assert.False(result.TryGetProperty("range", out _));
    }

    [Fact]
    public async Task FlippingADoorChangesItsSwing()
    {
        JsonElement generated = await GenerateSample();
        JsonElement variant = generated.GetProperty("output").GetProperty("variants")[0];
        JsonElement door = variant.GetProperty("doorsOpenings").EnumerateArray().First(d => d.GetProperty("kind").GetString() == "door");
        string id = door.GetProperty("id").GetString()!;
        string[] spaces = door.GetProperty("connectsSpaces").EnumerateArray().Select(s => s.GetString()!).ToArray();

        JsonElement result = await Post("/api/edit", new { input = generated.GetProperty("input"), variant, command = new { op = "flip_door", doorId = id, flip = "swing" } });
        Assert.True(result.GetProperty("accepted").GetBoolean(), result.GetProperty("message").GetString());
        JsonElement flipped = result.GetProperty("variant").GetProperty("doorsOpenings").EnumerateArray().Single(d => d.GetProperty("id").GetString() == id);
        Assert.Equal(spaces.Single(s => s != door.GetProperty("swingInto").GetString()), flipped.GetProperty("swingInto").GetString());
        Assert.Equal(door.GetProperty("hinge").GetString(), flipped.GetProperty("hinge").GetString());
    }

    [Fact]
    public async Task AnUnknownEditIsRejectedNotFailed()
    {
        JsonElement generated = await GenerateSample();
        JsonElement variant = generated.GetProperty("output").GetProperty("variants")[0];
        JsonElement result = await Post("/api/edit", new { input = generated.GetProperty("input"), variant, command = new { op = "teleport" } });
        Assert.False(result.GetProperty("accepted").GetBoolean());
        Assert.Contains("teleport", result.GetProperty("message").GetString());
    }

    [Fact]
    public async Task EditNeedsInputVariantAndCommand()
    {
        JsonElement generated = await GenerateSample();
        await AssertProblem(await Client().PostAsJsonAsync("/api/edit", new { input = generated.GetProperty("input") }), HttpStatusCode.BadRequest, "invalid_edit");
        object badVariant = new { input = generated.GetProperty("input"), variant = new { rooms = 5 }, command = new { op = "revalidate" } };
        await AssertProblem(await Client().PostAsJsonAsync("/api/edit", badVariant), HttpStatusCode.BadRequest, "invalid_variant");
    }

    [Fact]
    public async Task ValidateReturnsTheCheckedVariant()
    {
        JsonElement generated = await GenerateSample();
        JsonElement variant = generated.GetProperty("output").GetProperty("variants")[0];
        JsonElement result = await Post("/api/validate", new { input = generated.GetProperty("input"), variant });
        Assert.True(result.GetProperty("accepted").GetBoolean());
        JsonElement validation = result.GetProperty("variant").GetProperty("validation");
        Assert.True(validation.GetProperty("passed").GetBoolean());
        Assert.Equal(0, validation.GetProperty("errorCount").GetInt32());
        Assert.Equal("valid", result.GetProperty("variant").GetProperty("status").GetString());

        await AssertProblem(await Client().PostAsJsonAsync("/api/validate", new { variant }), HttpStatusCode.BadRequest, "invalid_request");
    }

    [Theory]
    [InlineData("/api/health")]
    [InlineData("/")]
    public async Task SecurityHeadersAreSet(string path)
    {
        HttpResponseMessage response = await Client().GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
        Assert.Equal("no-referrer", Assert.Single(response.Headers.GetValues("Referrer-Policy")));
        string csp = Assert.Single(response.Headers.GetValues("Content-Security-Policy"));
        Assert.Contains("default-src 'self'", csp);
        Assert.Contains("script-src 'self'", csp);
        Assert.Contains("frame-ancestors 'none'", csp);
    }

    [Fact]
    public async Task ForeignHostHeadersAreRejected()
    {
        using HttpRequestMessage request = new(HttpMethod.Get, "/api/health");
        request.Headers.Host = "evil.example";
        HttpResponseMessage response = await Client().SendAsync(request);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);

        using HttpRequestMessage local = new(HttpMethod.Get, "/api/health");
        local.Headers.Host = "127.0.0.1:5127";
        Assert.Equal(HttpStatusCode.OK, (await Client().SendAsync(local)).StatusCode);
    }
}
