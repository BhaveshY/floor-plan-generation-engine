using System.Text.Json;
using FloorPlan.Engine.Input;
using FloorPlan.Engine.Output;
using Xunit.Abstractions;

namespace FloorPlan.Engine.Tests;

/// <summary>
/// Random rectangular, L, U and T plates with cores: generation never throws, is deterministic, and the best
/// variant of every plate is valid. FP_FUZZ=n runs n plates instead of the CI default.
/// </summary>
public sealed class FuzzTests
{
    private readonly ITestOutputHelper _output;

    public FuzzTests(ITestOutputHelper output) => _output = output;

    private static int Count => int.TryParse(Environment.GetEnvironmentVariable("FP_FUZZ"), out int n) ? n : 24;

    [Fact]
    public void RandomPlatesProduceValidPlans()
    {
        List<string> failures = new();
        Dictionary<string, int> errorCodes = new();
        for (int seed = 1; seed <= Count; seed++)
        {
            EngineInput input = TestInputs.RandomFloor(seed);
            EngineOutput output = FloorPlanEngine.Generate(input);
            VariantOut? best = output.Variants.FirstOrDefault();
            string shape = $"{input.Floorplate!.Outer!.Points!.Count}pts {input.FixedElements!.Count} cores";
            if (best is null || best.Status != "valid")
            {
                IEnumerable<string> codes = best?.Validation.Checks.Where(c => c.Name.Contains('.') && c.Severity == "error").Select(c => c.Name) ?? output.Diagnostics.Select(d => d.Code);
                foreach (string c in codes)
                {
                    errorCodes[c] = errorCodes.GetValueOrDefault(c) + 1;
                }

                failures.Add($"seed {seed} ({shape}): {output.Status} {string.Join(", ", codes.Distinct())}");
                foreach (CheckOut c in best?.Validation.Checks.Where(c => c.Name.Contains('.') && c.Severity == "error").Take(3) ?? Enumerable.Empty<CheckOut>())
                {
                    failures.Add("    " + c.Reason);
                }

                if (Environment.GetEnvironmentVariable("FP_DUMP") is { Length: > 0 } dir)
                {
                    Directory.CreateDirectory(dir);
                    File.WriteAllText(Path.Combine(dir, $"seed-{seed}.json"), JsonSerializer.Serialize(input, EngineJson.Write));
                }
            }

            _output.WriteLine($"seed {seed,3} {shape,-18} {output.Status,-9} valid {output.ValidVariantCount}/{output.VariantCount} units {best?.Metrics.UnitCount} eff {best?.Metrics.Efficiency:0.00} score {best?.Score:0.000}");
        }

        foreach (KeyValuePair<string, int> e in errorCodes.OrderByDescending(e => e.Value))
        {
            _output.WriteLine($"  {e.Value,3} x {e.Key}");
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Fact]
    public void GenerationIsDeterministic()
    {
        foreach (int seed in new[] { 3, 7, 11 })
        {
            string a = JsonSerializer.Serialize(FloorPlanEngine.Generate(TestInputs.RandomFloor(seed)), EngineJson.Write);
            string b = JsonSerializer.Serialize(FloorPlanEngine.Generate(TestInputs.RandomFloor(seed)), EngineJson.Write);
            Assert.Equal(a, b);
        }
    }
}
