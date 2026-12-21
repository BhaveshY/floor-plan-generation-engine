using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using FloorPlanGeneration;
using FloorPlanGeneration.Schema;
using FloorPlanGeneration.Exchange;

namespace FloorPlanGeneration.Cli
{
    public static class CliApplication
    {
        private const string Usage =
            "Usage: FloorPlanGeneration.Cli [--input path|--sample name] [--output path] [--seed n] " +
            "[--variants n] [--validate-only] [--summary] [--fail-on-partial] " +
            "[--bundle new-folder|--export ifc|dxf|model|svg] [--variant-id id] [--level B/03] [--move room.side=metres|--apply-floor path] " +
            "[--list-samples|--write-sample name] [--print-input-schema|--print-output-schema|--print-model-schema|--ai-manifest]";

        private static readonly Dictionary<string, string> Samples = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "apartment-120", "apartment-120-input.json" },
            { "courtyard", "courtyard-site.json" },
            { "garden-district", "garden-district-site.json" },
            { "rectangular-core", "rectangular-core-input.json" },
            { "l-shaped-core", "l-shaped-core-input.json" },
            { "moderately-irregular-core", "moderately-irregular-core-input.json" },
            { "infeasible-narrow", "infeasible-narrow-input.json" },
            { "staedtebau-v2", "staedtebau-v2-input.json" }
        };

        public static int Run(string[] args, TextReader inputReader, TextWriter outputWriter, TextWriter errorWriter)
        {
            CliOptions options;
            if (!TryParseArgs(args, out options))
            {
                errorWriter.WriteLine(Usage);
                return 64;
            }

            if (options.Help)
            {
                outputWriter.WriteLine(Usage);
                return 0;
            }

            if (options.ListSamples)
            {
                foreach (string sample in Samples.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase))
                {
                    outputWriter.WriteLine(sample);
                }

                return 0;
            }

            if (options.AiManifest)
            {
                outputWriter.WriteLine(JsonSerializer.Serialize(BuildAiManifest(), JsonOptions()));
                return 0;
            }

            if (!string.IsNullOrWhiteSpace(options.WriteSampleName))
            {
                string sampleJson;
                if (!TryReadSample(options.WriteSampleName, out sampleJson))
                {
                    errorWriter.WriteLine("Unknown sample '" + options.WriteSampleName + "'. Run --list-samples to see available samples.");
                    return 64;
                }

                if (!TryWriteOutput(options.OutputPath, sampleJson, outputWriter, errorWriter, false))
                {
                    return 2;
                }

                return 0;
            }

            if (options.PrintInputSchema || options.PrintOutputSchema || options.PrintModelSchema)
            {
                try
                {
                    string schema = ReadSchemaArtifact(options.PrintModelSchema ? "building-model.schema.json" :
                        options.PrintInputSchema ? "floor-plan-engine-input.schema.json" : "floor-plan-engine-output.schema.json");
                    if (!TryWriteOutput(options.OutputPath, schema, outputWriter, errorWriter, false))
                    {
                        return 2;
                    }

                    return 0;
                }
                catch (Exception)
                {
                    errorWriter.WriteLine("Schema artifact could not be read. Rebuild the project or verify published artifacts.");
                    return 2;
                }
            }

            EngineInput input = null;
            StudioProject project = null;
            EngineOutput output;
            try
            {
                string json = ReadInput(options, inputReader);
                if (string.IsNullOrWhiteSpace(json))
                {
                    output = FailedOutput("cli.empty_input", "No JSON input was provided.");
                }
                else
                {
                    if (options.Bundle != null || options.Export != null)
                    {
                        using JsonDocument document = JsonDocument.Parse(json);
                        if (document.RootElement.ValueKind == JsonValueKind.Object &&
                            document.RootElement.TryGetProperty("schemaVersion", out JsonElement version))
                        {
                            if (version.ValueKind == JsonValueKind.String && version.GetString() == SitePlan.Version)
                            {
                                if (options.Bundle == null || options.SeedOverride != null || options.VariantCountOverride != null || options.VariantId != null)
                                    throw new PlanProblem("site.options", "Use --bundle for a site. Choose seed, count and variant on each floor type.");
                                SitePlan site = document.RootElement.Deserialize<SitePlan>(StudioProject.Json);
                                outputWriter.WriteLine(site.Save(options.Bundle, options.Level, options.Moves, options.ApplyFloor, options.FailOnPartial));
                                return 0;
                            }
                            if (System.Text.Encoding.UTF8.GetByteCount(json) > StudioProject.MaxBytes)
                                throw new PlanProblem("project.size", "Choose a project under 4 MB.");
                            project = document.RootElement.Deserialize<StudioProject>(StudioProject.Json);
                            project.CheckFormat();
                            if (options.SeedOverride != null || options.VariantCountOverride != null)
                                throw new PlanProblem("project.overrides", "Change seed and count on the engine input before editing.");
                            input = project.Input;
                        }
                    }
                    if (options.Level != null) throw new PlanProblem("site.required", "Use --level with a multi-building site project.");
                    input ??= JsonSerializer.Deserialize<EngineInput>(json, options.Bundle != null ? StudioProject.Json : JsonOptions());
                    if (input == null)
                        throw new PlanProblem("cli.empty_input", "Provide a floor plan input object.");
                    ApplyOverrides(input, options);
                    if (options.Bundle != null && project == null && input?.GenerationSettings?.LayoutMode == "single_dwelling")
                    {
                        input.Program ??= new ProgramBrief();
                        input.Program.Dwelling ??= new DwellingProgram();
                        input.Program.Dwelling.ConnectedPlan = true;
                    }
                    FloorPlanEngine engine = new FloorPlanEngine();
                    bool drawing = options.Bundle != null || options.Export != null;
                    output = options.ValidateOnly ? engine.Validate(input) : drawing ? engine.GenerateForDrawing(input) : engine.Generate(input);
                    if (output.Variants.Count > 0) project?.Restore(output);
                }
            }
            catch (PlanProblem problem)
            {
                output = FailedOutput(problem.Code, problem.Message, problem.SourceId);
            }
            catch (JsonException error)
            {
                output = FailedOutput(
                    "cli.invalid_json",
                    "Input JSON could not be parsed. Check the floor plan input schema and try again." +
                    (options.Bundle != null && error.Path != null ? " Check " + error.Path + "." : ""));
            }
            catch (ExchangeException ex)
            {
                output = FailedOutput("bundle.failed", ex.UserMessage);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                output = FailedOutput("cli.unreadable", "Check that the requested input exists and is readable.");
            }
            catch (Exception)
            {
                output = FailedOutput(
                    "cli.exception",
                    "CLI execution failed unexpectedly. Review input and command options, then try again.");
            }

            if (options.Export != null || options.Bundle != null)
            {
                bool partial = options.FailOnPartial && (output.Status == "partial" || options.Bundle != null &&
                    output.Status == "succeeded" && output.Variants.Count < input.GenerationSettings.VariantCount);
                string id = options.VariantId ?? project?.SelectedVariantId;
                LayoutVariant choice = output.Variants.FirstOrDefault(v =>
                    v.Validation.Passed && (id == null || id == v.VariantId));
                if (choice == null || partial)
                {
                    List<Diagnostic> issues = output.Variants.Where(v => id == null || id == v.VariantId)
                        .SelectMany(v => v.Diagnostics).Concat(output.Diagnostics).Where(d => d.Severity == "error")
                        .OrderBy(d => d.Code.StartsWith("validation.", StringComparison.Ordinal)).DistinctBy(d => d.Code).Take(12).ToList();
                    if (issues.Count == 0) issues.Add(Diagnostic.Error("export.unavailable",
                        partial ? "Fewer valid alternatives than requested." : "No valid plan matches the requested alternative.", id));
                    if (options.Bundle != null) BundleFailure(outputWriter, issues);
                    else errorWriter.WriteLine("export.unavailable: " + issues[0].Message);
                    return partial || issues[0].Code == "site.partial" ? 3 : 2;
                }
                try
                {
                    if (options.Bundle != null)
                    {
                        project ??= StudioProject.Create(input, input.Project.Name);
                        if (options.Moves.Count > 0) project.Revise(choice, options.Moves);
                        outputWriter.WriteLine(project.SaveBundle(options.Bundle, choice, output));
                        return 0;
                    }
                    ExchangeFile artifact = PlanExchange.Export(input, choice, options.Export);
                    if (!TryWriteOutput(options.OutputPath, artifact.Text, outputWriter, errorWriter, false)) return 2;
                }
                catch (PlanProblem problem)
                {
                    BundleFailure(outputWriter, new[] { Diagnostic.Error(problem.Code, problem.Message, problem.SourceId) });
                    return 2;
                }
                catch (Exception ex) when (ex is ExchangeException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
                {
                    string message = ex is ExchangeException e ? e.UserMessage : "Use a new, writable directory for the design.";
                    if (options.Bundle != null) BundleFailure(outputWriter, new[] { Diagnostic.Error("bundle.failed", message) });
                    else errorWriter.WriteLine("export.invalid_plan: " + message);
                    return 2;
                }
            }
            else if (!TryWriteOutput(options.OutputPath, JsonSerializer.Serialize(output, JsonOptions()), outputWriter, errorWriter, true))
            {
                return 2;
            }

            if (options.Summary)
            {
                WriteSummary(output, options.OutputPath, errorWriter);
            }

            if (string.Equals(output.Status, "failed", StringComparison.OrdinalIgnoreCase))
            {
                return 2;
            }

            if (options.FailOnPartial && string.Equals(output.Status, "partial", StringComparison.OrdinalIgnoreCase))
            {
                return 3;
            }

            return 0;
        }

        private static void BundleFailure(TextWriter writer, IEnumerable<Diagnostic> diagnostics) =>
            writer.WriteLine(JsonSerializer.Serialize(new { status = "failed", diagnostics }, StudioProject.Json));

        private static JsonSerializerOptions JsonOptions()
        {
            return new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true,
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                DictionaryKeyPolicy = JsonNamingPolicy.CamelCase,
                UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
                WriteIndented = true
            };
        }

        private static string ReadInput(CliOptions options, TextReader inputReader)
        {
            if (!string.IsNullOrWhiteSpace(options.SampleName))
            {
                string sampleJson;
                if (!TryReadSample(options.SampleName, out sampleJson))
                {
                    throw new PlanProblem("cli.unknown_sample", "Choose an available sample with --list-samples.");
                }

                return sampleJson;
            }

            if (!string.IsNullOrWhiteSpace(options.InputPath))
            {
                return File.ReadAllText(options.InputPath);
            }

            return inputReader.ReadToEnd();
        }

        private static bool TryReadSample(string sampleName, out string json)
        {
            json = string.Empty;
            string fileName;
            if (!Samples.TryGetValue(sampleName ?? string.Empty, out fileName))
            {
                return false;
            }

            foreach (string root in SampleSearchRoots())
            {
                string candidate = Path.Combine(root, "samples", "floor-plan-generation", fileName);
                if (File.Exists(candidate))
                {
                    json = File.ReadAllText(candidate);
                    return true;
                }
            }

            throw new FileNotFoundException(fileName);
        }

        private static string ReadSchemaArtifact(string fileName)
        {
            foreach (string root in SchemaSearchRoots())
            {
                string candidate = Path.Combine(root, "schemas", fileName);
                if (File.Exists(candidate))
                {
                    return File.ReadAllText(candidate);
                }
            }

            throw new FileNotFoundException(fileName);
        }

        private static IEnumerable<string> SampleSearchRoots()
        {
            return ArtifactSearchRoots();
        }

        private static IEnumerable<string> SchemaSearchRoots()
        {
            return ArtifactSearchRoots();
        }

        private static IEnumerable<string> ArtifactSearchRoots()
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

        private static IEnumerable<string> SearchRootChain(string start, HashSet<string> roots)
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

        private static void WriteOutput(string outputPath, string json, TextWriter outputWriter)
        {
            string contents = json.EndsWith("\n", StringComparison.Ordinal) ? json : json + Environment.NewLine;
            if (string.IsNullOrWhiteSpace(outputPath))
            {
                outputWriter.Write(contents);
                return;
            }

            string directory = Path.GetDirectoryName(Path.GetFullPath(outputPath));
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllText(outputPath, contents);
        }

        private static bool TryWriteOutput(string outputPath, string json, TextWriter outputWriter, TextWriter errorWriter, bool writeFailureJson)
        {
            try
            {
                WriteOutput(outputPath, json, outputWriter);
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
            {
                string message = "Output could not be written. Check the destination path, parent directory, and permissions.";
                errorWriter.WriteLine("cli.output_write_failed: " + message);
                if (writeFailureJson)
                {
                    EngineOutput failed = FailedOutput("cli.output_write_failed", message);
                    outputWriter.WriteLine(JsonSerializer.Serialize(failed, JsonOptions()));
                }

                return false;
            }
        }

        private static void ApplyOverrides(EngineInput input, CliOptions options)
        {
            if (input == null)
            {
                return;
            }

            if (options.SeedOverride.HasValue)
            {
                if (input.Project == null) input.Project = new ProjectInfo();
                input.Project.Seed = options.SeedOverride.Value;
            }

            if (options.VariantCountOverride.HasValue)
            {
                if (input.GenerationSettings == null) input.GenerationSettings = new GenerationSettings();
                input.GenerationSettings.VariantCount = options.VariantCountOverride.Value;
            }
        }

        private static void WriteSummary(EngineOutput output, string outputPath, TextWriter errorWriter)
        {
            int variantCount = output.Variants != null ? output.Variants.Count : 0;
            int validCount = output.Variants != null ? output.Variants.Count(v => v.Validation != null && v.Validation.Passed) : 0;
            int diagnosticCount = output.Diagnostics != null ? output.Diagnostics.Count : 0;
            double bestScore = output.Variants != null && output.Variants.Count > 0 ? output.Variants.Max(v => v.Metrics != null ? v.Metrics.Score : 0.0) : 0.0;
            string target = string.IsNullOrWhiteSpace(outputPath) ? "stdout" : outputPath;

            errorWriter.WriteLine(string.Format(
                CultureInfo.InvariantCulture,
                "status={0} variants={1} valid={2} bestScore={3:0.####} diagnostics={4} output={5}",
                output.Status,
                variantCount,
                validCount,
                bestScore,
                diagnosticCount,
                target));
        }

        private static EngineOutput FailedOutput(string code, string message, string sourceId = "")
        {
            return new EngineOutput
            {
                ProjectId = "project",
                Status = "failed",
                Diagnostics = new List<Diagnostic>
                {
                    Diagnostic.Error(code, message, sourceId)
                }
            };
        }

        private static bool TryParseArgs(string[] args, out CliOptions options)
        {
            options = new CliOptions();
            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i];
                if (arg == "--help" || arg == "-h")
                {
                    options.Help = true;
                    continue;
                }

                if (arg == "--input")
                {
                    if (++i >= args.Length) return false;
                    options.InputPath = args[i];
                    continue;
                }

                if (arg == "--sample")
                {
                    if (++i >= args.Length) return false;
                    options.SampleName = args[i];
                    continue;
                }

                if (arg == "--write-sample")
                {
                    if (++i >= args.Length) return false;
                    options.WriteSampleName = args[i];
                    continue;
                }

                if (arg == "--list-samples")
                {
                    options.ListSamples = true;
                    continue;
                }

                if (arg == "--ai-manifest" || arg == "--describe")
                {
                    options.AiManifest = true;
                    continue;
                }

                if (arg == "--output")
                {
                    if (++i >= args.Length) return false;
                    options.OutputPath = args[i];
                    continue;
                }

                if (arg == "--seed")
                {
                    if (++i >= args.Length) return false;
                    int seed;
                    if (!int.TryParse(args[i], out seed)) return false;
                    options.SeedOverride = seed;
                    continue;
                }

                if (arg == "--level")
                {
                    if (++i >= args.Length || string.IsNullOrWhiteSpace(args[i])) return false;
                    options.Level = args[i];
                    continue;
                }

                if (arg == "--apply-floor")
                {
                    if (++i >= args.Length || string.IsNullOrWhiteSpace(args[i]) || options.ApplyFloor != null) return false;
                    options.ApplyFloor = args[i];
                    continue;
                }

                if (arg == "--move")
                {
                    if (++i >= args.Length || string.IsNullOrWhiteSpace(args[i]) || options.Moves.Count >= 32) return false;
                    options.Moves.Add(args[i]);
                    continue;
                }

                if (arg == "--bundle")
                {
                    if (++i >= args.Length || string.IsNullOrWhiteSpace(args[i]) || args[i].StartsWith("--", StringComparison.Ordinal)) return false;
                    options.Bundle = args[i];
                    continue;
                }

                if (arg == "--export")
                {
                    if (++i >= args.Length || !PlanExchange.Supports(args[i])) return false;
                    options.Export = args[i];
                    continue;
                }

                if (arg == "--variant-id")
                {
                    if (++i >= args.Length || string.IsNullOrWhiteSpace(args[i])) return false;
                    options.VariantId = args[i];
                    continue;
                }

                if (arg == "--variants")
                {
                    if (++i >= args.Length) return false;
                    int variantCount;
                    if (!int.TryParse(args[i], out variantCount) || variantCount <= 0 || variantCount > 20) return false;
                    options.VariantCountOverride = variantCount;
                    continue;
                }

                if (arg == "--summary")
                {
                    options.Summary = true;
                    continue;
                }

                if (arg == "--validate-only" || arg == "--validate")
                {
                    options.ValidateOnly = true;
                    continue;
                }

                if (arg == "--fail-on-partial")
                {
                    options.FailOnPartial = true;
                    continue;
                }

                if (arg == "--print-input-schema")
                {
                    options.PrintInputSchema = true;
                    continue;
                }

                if (arg == "--print-model-schema")
                {
                    options.PrintModelSchema = true;
                    continue;
                }

                if (arg == "--print-output-schema")
                {
                    options.PrintOutputSchema = true;
                    continue;
                }

                return false;
            }

            if (!string.IsNullOrWhiteSpace(options.InputPath) && !string.IsNullOrWhiteSpace(options.SampleName))
            {
                return false;
            }

            int metadataCommands =
                (options.PrintInputSchema ? 1 : 0) +
                (options.PrintOutputSchema ? 1 : 0) +
                (options.PrintModelSchema ? 1 : 0) +
                (options.AiManifest ? 1 : 0);
            if (options.VariantId != null && options.Export == null && options.Bundle == null) return false;
            if (options.ApplyFloor != null && (options.Level == null || options.Moves.Count > 0)) return false;
            if ((options.Moves.Count > 0 || options.Level != null) && options.Bundle == null) return false;
            if (options.Bundle != null && (options.Export != null || options.OutputPath != null)) return false;
            if ((options.Export != null || options.Bundle != null) &&
                (options.ValidateOnly || metadataCommands > 0 || options.ListSamples || options.WriteSampleName != null))
                return false;
            return metadataCommands <= 1;
        }

        private static object BuildAiManifest()
        {
            return new
            {
                name = "floorplan-gen",
                version = "0.1.0",
                contract = "JSON-in/JSON-out floor plan generation CLI for AI agents and scripts.",
                stdout = "JSON by default. --bundle returns one JSON report. --export emits the selected file. --summary uses stderr.",
                stdin = "Omit --input and --sample to read JSON. --bundle accepts an engine input, saved design or plan-studio-site-1.0.",
                commands = new object[]
                {
                    new
                    {
                        name = "bundle",
                        args = "--bundle <new-directory> [--input <engine.json or design.plan.json>|--sample <name>] [--variant-id <id>]",
                        result = "Open index.html to review. Keep design.plan.json to revise. Also writes plan.svg, plan.ifc, plan.dxf and plan.model.json."
                    },
                    new
                    {
                        name = "revise",
                        args = "--input design.plan.json --move \"Bedroom 1.east=0.30\" --bundle next",
                        result = "Shift a room edge outward (+) or inward (-) in metres. Repeat --move for related changes. Read delta.rooms and delta.doors."
                    },
                    new
                    {
                        name = "site",
                        args = "--input first/design.plan.json --level B/03 --move unit-north-08-bedroom-3.west=0.30 --bundle next",
                        result = "Checked site, one drawing per distinct floor, interactive index.html and a combined site.ifc. Floors are numbered from 01."
                    },
                    new
                    {
                        name = "apply-floor",
                        args = "--input first/design.plan.json --level B/03 --apply-floor edited.plan.json --bundle revised",
                        result = "Replace one occurrence with a rechecked Studio save from the same floor input and selected alternative."
                    },
                    new
                    {
                        name = "generate",
                        args = "--input <path>|--sample <name> [--output <path>] [--seed <int>] [--variants <1-20>] [--summary]",
                        result = "EngineOutput JSON with status succeeded, partial, or failed."
                    },
                    new
                    {
                        name = "export",
                        args = "--input <path>|--sample <name> --export ifc|dxf|model|svg [--variant-id <id>] [--output <path>]",
                        result = "Selected checked plan, defaulting to the highest-ranked valid option. Coordinates in metres."
                    },
                    new
                    {
                        name = "validate",
                        args = "--input <path>|--sample <name> --validate-only [--summary]",
                        result = "EngineOutput JSON with status validated or failed and no generated variants."
                    },
                    new
                    {
                        name = "write-sample",
                        args = "--write-sample <name> [--output <path>]",
                        result = "A floor input or a complete site with reusable floor definitions for courtyard and garden-district."
                    },
                    new
                    {
                        name = "schemas",
                        args = "--print-input-schema or --print-output-schema or --print-model-schema",
                        result = "Published JSON Schema artifact."
                    }
                },
                samples = Samples.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).Select(name => new
                {
                    name,
                    fileName = Samples[name],
                    description = SampleDescription(name)
                }).ToList(),
                schemas = new
                {
                    input = "https://bhaveshy.github.io/floor-plan-generation-engine/schemas/1.3/floor-plan-engine-input.schema.json",
                    output = "https://bhaveshy.github.io/floor-plan-generation-engine/schemas/1.3/floor-plan-engine-output.schema.json",
                    model = "https://bhaveshy.github.io/floor-plan-generation-engine/schemas/1.3/building-model.schema.json"
                },
                exitCodes = new[]
                {
                    new { code = 0, meaning = "Success, including validated outputs." },
                    new { code = 2, meaning = "Failed engine request or unavailable export. Export errors go to stderr." },
                    new { code = 3, meaning = "Partial output with --fail-on-partial." },
                    new { code = 64, meaning = "CLI usage error." }
                },
                automationNotes = new[]
                {
                    "Use --bundle with a fresh destination for drawings. It skips dense graph matrices and performs the geometry checks.",
                    "Start multi-building projects from --write-sample courtyard. Geometry uses local metre axes and placements rotate counterclockwise.",
                    "Only site bundles accept --level. A change targets one storey even when several share a floor definition.",
                    "Start with --write-sample apartment-120. Configure program.dwelling and preserve connectedPlan for private hall access.",
                    "Use a rectangular apartment in metres. The positive Y axis points north. Target rooms in program.dwelling are mandatory.",
                    "Use --print-model-schema to read the building data contract for --export model.",
                    "Prefer --sample for smoke tests and --input for user files.",
                    "Use --validate-only before generation when editing JSON programmatically.",
                    "Use --summary for logs; parse JSON from stdout or the --output file.",
                    "Do not scrape human README text when --ai-manifest and schema commands are available."
                },
                examples = new[]
                {
                    "floorplan-gen --sample apartment-120 --bundle first-design",
                    "floorplan-gen --sample courtyard --bundle first",
                    "floorplan-gen --input revised.plan.json --bundle revised-design",
                    "floorplan-gen --sample apartment-120 --export ifc --output plan.ifc",
                    "floorplan-gen --sample rectangular-core --variants 2",
                    "floorplan-gen --input input.json --output output.json --summary",
                    "floorplan-gen --input input.json --validate-only --summary",
                    "floorplan-gen --write-sample rectangular-core --output starter.json"
                }
            };
        }

        private static string SampleDescription(string sampleName)
        {
            switch (sampleName)
            {
                case "apartment-120":
                    return "120 m² apartment with three bedrooms, two bathrooms and a south-facing living room.";
                case "courtyard":
                    return "Multiple residential buildings with repeated floors and aligned cores. Use --bundle.";
                case "garden-district":
                    return "Twelve residential blocks with repeated floors and a mix from studios to four-bedroom homes. Use --bundle.";
                case "rectangular-core":
                    return "Simple rectangular floorplate with one core.";
                case "l-shaped-core":
                    return "L-shaped orthogonal floorplate with one blocking core.";
                case "moderately-irregular-core":
                    return "Stepped orthogonal floorplate with one blocking core.";
                case "infeasible-narrow":
                    return "Intentionally infeasible sample for diagnostics and failure handling.";
                default:
                    return "Bundled floor plan engine sample.";
            }
        }

        private sealed class CliOptions
        {
            public string InputPath { get; set; }
            public string Export { get; set; }
            public string Bundle { get; set; }
            public string Level { get; set; }
            public string ApplyFloor { get; set; }
            public List<string> Moves { get; } = new List<string>();
            public string VariantId { get; set; }
            public string OutputPath { get; set; }
            public string SampleName { get; set; }
            public string WriteSampleName { get; set; }
            public bool Help { get; set; }
            public int? SeedOverride { get; set; }
            public int? VariantCountOverride { get; set; }
            public bool Summary { get; set; }
            public bool FailOnPartial { get; set; }
            public bool ValidateOnly { get; set; }
            public bool ListSamples { get; set; }
            public bool AiManifest { get; set; }
            public bool PrintInputSchema { get; set; }
            public bool PrintOutputSchema { get; set; }
            public bool PrintModelSchema { get; set; }
        }
    }

    internal static class Program
    {
        private static int Main(string[] args)
        {
            return CliApplication.Run(args, Console.In, Console.Out, Console.Error);
        }
    }
}
