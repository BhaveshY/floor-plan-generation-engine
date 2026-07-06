using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using FloorPlanGeneration;
using FloorPlanGeneration.Generation;
using FloorPlanGeneration.Geometry;
using FloorPlanGeneration.Schema;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace FloorPlanGeneration.Tests
{
    // WS-2 (diagnosability & robustness): a malformed input degrades into a named
    // contract error instead of a crash, every failure is reproducible from what
    // the host logged, and no endpoint can be wedged by an oversized or unknown
    // request.
    public sealed class RobustnessTests
    {
        [Fact]
        public void DuplicateFixedElementIds_FailAsNamedContractError()
        {
            EngineInput input = LoadRectangularSample();
            input.FixedElements.Add(new FixedElementInput
            {
                Id = "core-01",
                Type = "core",
                BlocksGeneration = true,
                Polygon = new PolygonInput
                {
                    Id = "core-01-duplicate",
                    Points = new List<Point2>
                    {
                        new Point2(30.0, 8.0),
                        new Point2(34.0, 8.0),
                        new Point2(34.0, 12.0),
                        new Point2(30.0, 12.0),
                        new Point2(30.0, 8.0)
                    }
                }
            });

            EngineOutput output = new FloorPlanEngine().Generate(input);

            Assert.Equal("failed", output.Status);
            Diagnostic duplicate = Assert.Single(output.Diagnostics, d => d.Code == "input.duplicate_element_id");
            Assert.Equal("error", duplicate.Severity);
            Assert.Equal("core-01", duplicate.SourceId);
            Assert.Contains("core-01", duplicate.Message);
            Assert.DoesNotContain(output.Diagnostics, d => d.Code == "engine.exception");
        }

        [Theory]
        [InlineData("outside")]
        [InlineData("floorplate")]
        [InlineData("corridor-1")]
        public void FixedElementIdMatchingReservedNodeId_DoesNotCrashTheEngine(string reservedId)
        {
            EngineInput input = LoadRectangularSample();
            input.FixedElements[0].Id = reservedId;
            input.FixedElements[0].Polygon.Id = reservedId;

            EngineOutput output = new FloorPlanEngine().Generate(input);

            Assert.DoesNotContain(output.Diagnostics, d => d.Code == "engine.exception");
        }

        // Seed 653637408 is crafted so the very first LCG transition lands on
        // uint.MaxValue: NextDouble() returns exactly 1.0 there, which used to
        // push Next() onto its exclusive upper bound (an index-out-of-range time
        // bomb for any caller indexing an array).
        [Fact]
        public void SeededRandomNext_StaysBelowTheExclusiveBoundEvenOnAMaxStateDraw()
        {
            SeededRandom probe = new SeededRandom(653637408);
            Assert.Equal(1.0, probe.NextDouble());

            SeededRandom rng = new SeededRandom(653637408);
            int value = rng.Next(0, 10);
            Assert.InRange(value, 0, 9);
        }

        [Fact]
        public void UnexpectedExceptionDescriptions_AreTypedBoundedAndSingleLine()
        {
            string multiLine = FloorPlanEngine.DescribeUnexpectedException(
                new InvalidOperationException("boom happened\r\nsecond line stays out of the contract"));
            Assert.Equal("System.InvalidOperationException: boom happened", multiLine);

            string longMessage = FloorPlanEngine.DescribeUnexpectedException(
                new ArgumentException(new string('x', 400)));
            Assert.Equal("System.ArgumentException: " + new string('x', 160), longMessage);

            Assert.Equal(
                "System.NullReferenceException",
                FloorPlanEngine.DescribeUnexpectedException(new NullReferenceException(string.Empty)));
        }

        // The brief CLI pipeline must start draining stdout/stderr before writing
        // the prompt (a full pipe otherwise deadlocks both processes), the write
        // itself must honor the timeout, a broken stdin pipe must degrade into a
        // failed parse, and a non-zero exit must leave its code and stderr in the
        // host log.
        [Fact]
        public void BriefCliPipeline_StartsReadersBeforeWritingAndSurvivesBrokenPipes()
        {
            string source = File.ReadAllText(
                Path.Combine(RepositoryRoot(), "FloorPlanGeneration.Web", "BriefIntentService.cs"));

            int readersIndex = source.IndexOf("ReadToEndAsync", StringComparison.Ordinal);
            int writeIndex = source.IndexOf("StandardInput.WriteAsync", StringComparison.Ordinal);
            Assert.True(readersIndex >= 0, "stdout/stderr readers are missing");
            Assert.True(writeIndex >= 0, "the prompt write is missing");
            Assert.True(readersIndex < writeIndex, "readers must start before the prompt write");

            Assert.Contains("WriteAsync(prompt.AsMemory(), timeout.Token)", source, StringComparison.Ordinal);
            Assert.Contains("timeout.Token.Register", source, StringComparison.Ordinal);
            Assert.Contains("catch (IOException", source, StringComparison.Ordinal);
            Assert.Contains("exited with code", source, StringComparison.Ordinal);
        }

        [Fact]
        public async Task UnknownApiRoute_ReturnsJson404NotTheHtmlShell()
        {
            using (WebApplicationFactory<global::Program> factory = new WebApplicationFactory<global::Program>())
            using (HttpClient client = factory.CreateClient())
            using (HttpResponseMessage response = await client.GetAsync("/api/definitely-not-here"))
            {
                Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
                Assert.Equal("application/json", response.Content.Headers.ContentType.MediaType);

                using (JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()))
                {
                    Assert.Equal("unknown_endpoint", body.RootElement.GetProperty("error").GetString());
                }
            }
        }

        [Fact]
        public async Task ApiHealth_ProbesBundledArtifactsSoAutomationCanTrustIt()
        {
            using (WebApplicationFactory<global::Program> factory = new WebApplicationFactory<global::Program>())
            using (HttpClient client = factory.CreateClient())
            using (JsonDocument health = JsonDocument.Parse(await client.GetStringAsync("/api/health")))
            {
                Assert.True(health.RootElement.GetProperty("ok").GetBoolean());
                Assert.Equal("1.2", health.RootElement.GetProperty("schemaVersion").GetString());

                JsonElement artifacts = health.RootElement.GetProperty("artifacts");
                Assert.Equal("ok", artifacts.GetProperty("samples").GetString());
                Assert.Equal("ok", artifacts.GetProperty("schemas").GetString());
            }
        }

        [Fact]
        public async Task PromptParse_RejectsOversizedBriefBodies()
        {
            string previousProvider = Environment.GetEnvironmentVariable("FLOORPLAN_AI_PROVIDER");
            Environment.SetEnvironmentVariable("FLOORPLAN_AI_PROVIDER", "off");
            try
            {
                using (WebApplicationFactory<global::Program> factory = new WebApplicationFactory<global::Program>())
                using (HttpClient client = factory.CreateClient())
                {
                    string oversized = JsonSerializer.Serialize(new { brief = new string('a', 20000) });
                    using (StringContent content = new StringContent(oversized, Encoding.UTF8, "application/json"))
                    using (HttpResponseMessage response = await client.PostAsync("/api/prompt/parse", content))
                    {
                        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
                    }

                    using (JsonDocument manifest = JsonDocument.Parse(await client.GetStringAsync("/api/manifest")))
                    {
                        int promptCap = manifest.RootElement.GetProperty("limits").GetProperty("promptBodyMaxKb").GetInt32();
                        Assert.Equal(16, promptCap);
                    }
                }
            }
            finally
            {
                Environment.SetEnvironmentVariable("FLOORPLAN_AI_PROVIDER", previousProvider);
            }
        }

        // Vendor libraries never change without a file swap, so they may cache
        // hard; app assets are version-busted via ?v= and get a day; the HTML
        // shell and every API response stay uncacheable.
        [Fact]
        public async Task StaticAssetCaching_ScopesByAssetClass()
        {
            using (WebApplicationFactory<global::Program> factory = new WebApplicationFactory<global::Program>())
            using (HttpClient client = factory.CreateClient())
            {
                using (HttpResponseMessage vendor = await client.GetAsync("/vendor/three.module.js"))
                {
                    Assert.Equal(HttpStatusCode.OK, vendor.StatusCode);
                    string cacheControl = vendor.Headers.CacheControl?.ToString() ?? string.Empty;
                    Assert.Contains("immutable", cacheControl);
                    Assert.Contains("max-age=31536000", cacheControl);
                }

                using (HttpResponseMessage appJs = await client.GetAsync("/app.js"))
                {
                    Assert.Equal(HttpStatusCode.OK, appJs.StatusCode);
                    Assert.Contains("max-age=86400", appJs.Headers.CacheControl?.ToString() ?? string.Empty);
                }

                using (HttpResponseMessage shell = await client.GetAsync("/"))
                {
                    Assert.Equal(HttpStatusCode.OK, shell.StatusCode);
                    Assert.Contains("no-store", shell.Headers.CacheControl?.ToString() ?? string.Empty);
                }
            }
        }

        [Fact]
        public async Task GenerateErrors_CarryACorrelationIdForLogLookup()
        {
            using (WebApplicationFactory<global::Program> factory = new WebApplicationFactory<global::Program>())
            using (HttpClient client = factory.CreateClient())
            using (HttpResponseMessage response = await client.PostAsJsonAsync("/api/generate", new { sampleName = "nope" }))
            {
                Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);

                using (JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()))
                {
                    Assert.Equal("invalid_input", body.RootElement.GetProperty("error").GetString());
                    string correlationId = body.RootElement.GetProperty("correlationId").GetString();
                    Assert.False(string.IsNullOrWhiteSpace(correlationId));
                }
            }
        }

        // Request handling must not block threads on disk reads, and the JSON
        // options object is shared instead of being rebuilt per call.
        [Fact]
        public void WebProgram_ReadsArtifactsAsyncAndSharesJsonOptions()
        {
            string source = File.ReadAllText(
                Path.Combine(RepositoryRoot(), "FloorPlanGeneration.Web", "Program.cs"));

            Assert.Contains("File.ReadAllTextAsync", source, StringComparison.Ordinal);
            Assert.DoesNotContain("File.ReadAllText(candidate)", source, StringComparison.Ordinal);
            Assert.Contains("static readonly JsonSerializerOptions", source, StringComparison.Ordinal);
        }

        private static EngineInput LoadRectangularSample()
        {
            string path = Path.Combine(RepositoryRoot(), "samples", "floor-plan-generation", "rectangular-core-input.json");
            EngineInput input = JsonSerializer.Deserialize<EngineInput>(File.ReadAllText(path), JsonOptions());
            input.Project.Seed = 20260703;
            input.GenerationSettings.VariantCount = 2;
            input.GenerationSettings.TimeLimitMilliseconds = 100000;
            return input;
        }

        private static JsonSerializerOptions JsonOptions()
        {
            return new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true,
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                DictionaryKeyPolicy = JsonNamingPolicy.CamelCase
            };
        }

        private static string RepositoryRoot()
        {
            return Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
        }
    }
}
