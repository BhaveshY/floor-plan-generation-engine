using System.Text.Json;
using FloorPlan.Engine;
using FloorPlan.Engine.Input;
using FloorPlan.Engine.Output;

string json = File.ReadAllText(args[0]);
EngineOutput output = FloorPlanEngine.Generate(json);
File.WriteAllText(args[1], JsonSerializer.Serialize(output, EngineJson.WriteIndented));
Console.WriteLine($"{output.Status} {output.ValidVariantCount}/{output.VariantCount}");
