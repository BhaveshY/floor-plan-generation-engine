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
        private static readonly string Usage =
            $"{EngineMetadata.ProductName} {EngineMetadata.ProductVersion}\nUsage: floorplan-gen [--input path|--sample name] [--output path] [--seed n] " +
            "[--variants n] [--validate-only] [--summary] [--fail-on-partial] " +
            "[--bundle new-folder|--export ifc|dxf|model|svg] [--variant-id id] [--level B/03] [--move room.side=metres|--apply-floor path] " +
            "[--priority access|family-access|daylight|usable-area|furniture|privacy|services|simplicity|circulation|balanced] " +
            "[--survey model.ifc|floor.dxf --bundle new-folder [--storey name] [--units mm] [--layer outline=layer]] " +
            "[--request request.json] [--keep id] [--release id] [--office rules.json] " +
            "[--mix type=count] [--convert unit=type] [--approve unit=name] [--use unit=name] [--preview] " +
            "[--list-samples|--write-sample name] [--print-input-schema|--print-floor-schema|--print-site-schema|--print-office-schema|" +
            "--print-request-schema|--print-output-schema|--print-model-schema|--ai-manifest]";

        private static readonly Dictionary<string, string> Samples = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "landing", "landing-floor.json" },
            { "terrace", "terrace-floor.json" },
            { "gallery", "gallery-floor.json" },
            { "bent", "bent-floor.json" },
            { "court", "court-floor.json" },
            { "campus", "campus-site.json" },
            { "riverside", "riverside-site.json" },
            { "apartment-120", "apartment-120-input.json" },
            { "courtyard", "courtyard-site.json" },
            { "garden-district", "garden-district-site.json" },
            { "rectangular-core", "rectangular-core-input.json" },
            { "l-shaped-core", "l-shaped-core-input.json" },
            { "moderately-irregular-core", "moderately-irregular-core-input.json" },
            { "infeasible-narrow", "infeasible-narrow-input.json" },
            { "staedtebau-v2", "staedtebau-v2-input.json" }
        };

        public static int Run(string[] args, TextReader inputReader, TextWriter outputWriter, TextWriter errorWriter) =>
            Run(args, inputReader, outputWriter, errorWriter, null, null);

        internal static int Run(string[] args, TextReader inputReader, TextWriter outputWriter, TextWriter errorWriter,
            ChangeRequest change, Action<object> browser)
        {
            CliOptions options;
            if (!TryParseArgs(args, out options))
            {
                errorWriter.WriteLine(Usage);
                return 64;
            }

            void Report(string json)
            {
                if (!string.IsNullOrWhiteSpace(change?.Comment))
                {
                    System.Text.Json.Nodes.JsonNode node = System.Text.Json.Nodes.JsonNode.Parse(json);
                    node["agentNotePending"] = true;
                    json = node.ToJsonString();
                }
                outputWriter.WriteLine(json);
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

            if (options.SchemaFile != null)
            {
                try
                {
                    string schema = ReadSchemaArtifact(options.SchemaFile);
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
            BuildingModel baseline = null;
            try
            {
                if (options.SurveyPath != null)
                {
                    SurveyOptions survey = new(options.SurveyPath, options.Units, options.Storey, options.Layers);
                    outputWriter.WriteLine(Survey.Read(survey, options.Bundle));
                    return 0;
                }
                if (options.OfficePath != null) options.Study.Office = StudyRequest.Read<OfficeProfile>(options.OfficePath);
                options.Study.VariantId = options.VariantId;
                string json = ReadInput(options, inputReader);
                if (options.RequestPath != null) change = StudyRequest.Read<ChangeRequest>(options.RequestPath);
                if (change != null)
                {
                    string level = options.Level;
                    change.Apply(json, options.Study, options.Moves, ref level);
                    options.VariantId = options.Study.VariantId;
                    options.Level = level;
                }
                if (string.IsNullOrWhiteSpace(json))
                {
                    output = FailedOutput("cli.empty_input", "No JSON input was provided.");
                }
                else
                {
                    if (options.Bundle != null || options.Export != null)
                    {
                        if (options.Study.Preview && options.Level == null)
                            throw new PlanProblem("site.required", "Preview a site scope with --level.");
                        using JsonDocument document = JsonDocument.Parse(json);
                        if (document.RootElement.ValueKind == JsonValueKind.Object &&
                            document.RootElement.TryGetProperty("schemaVersion", out JsonElement version))
                        {
                            if (version.ValueKind == JsonValueKind.String && version.GetString() == SitePlan.Version)
                            {
                                if (options.Bundle == null || options.SeedOverride != null)
                                    throw new PlanProblem("site.options", "Use --bundle for a site. Choose seed, count and variant on each floor type.");
                                SitePlan site = document.RootElement.Deserialize<SitePlan>(StudioProject.Json);
                                options.Study.Count = options.VariantCountOverride;
                                string report = site.Save(options.Bundle, options.Level, options.Moves, options.ApplyFloor,
                                    options.FailOnPartial, options.Study, browser);
                                Report(report);
                                return 0;
                            }
                            if (System.Text.Encoding.UTF8.GetByteCount(json) > StudioProject.MaxBytes)
                                throw new PlanProblem("project.size", "Choose a project under 4 MB.");
                            if (options.Study.Preview) throw new PlanProblem("site.required", "Preview a site scope with --level.");
                            if (options.Level != null) throw new PlanProblem("site.required", "Use --level with a multi-building site project.");
                            project = StudioProject.Open(document.RootElement);
                            if (project.Blueprint != null)
                            {
                                if (options.SeedOverride.HasValue)
                                {
                                    if (project.SelectedVariantId != null) throw new PlanProblem("project.overrides", "Keep the original design seed.");
                                    project.Blueprint.Seed = options.SeedOverride.Value;
                                }
                                options.Study.Count = options.VariantCountOverride;
                                FloorDrawing solved = project.SolvePolygon(options.Study, options.Moves, options.FailOnPartial);
                                if (options.Bundle != null) Report(project.SavePolygon(options.Bundle, solved, browser));
                                else
                                {
                                    ExchangeFile file = PlanExchange.Render(solved.Model, options.Export);
                                    if (!TryWriteOutput(options.OutputPath, file.Text, outputWriter, errorWriter, false)) return 2;
                                }
                                return 0;
                            }
                            if (options.SeedOverride != null || options.VariantCountOverride < project.Input.GenerationSettings?.VariantCount)
                                throw new PlanProblem("project.overrides", "Keep the original seed and at least the original alternative count.");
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
                    if (options.Study.Mix.Count > 0 && output.Variants.Count > 0)
                    {
                        project ??= StudioProject.Create(input, input.Project.Name);
                        (output, baseline) = project.Replan(output, options.Study);
                    }
                }
            }
            catch (PlanProblem problem)
            {
                if (options.Bundle != null && problem.Evidence != null)
                {
                    BundleFailure(outputWriter, new[] { Diagnostic.Error(problem.Code, problem.Message, problem.SourceId) }, problem.Evidence);
                    return 2;
                }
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
                        choice = project.Decide(output, choice, options.Study, options.Moves, baseline);
                        Report(project.SaveBundle(options.Bundle, choice, output, browser));
                        return 0;
                    }
                    if (project != null) choice = project.Decide(output, choice, options.Study, options.Moves);
                    ExchangeFile artifact = project == null ? PlanExchange.Export(input, choice, options.Export) :
                        PlanExchange.Render(project.Study.Choice, options.Export);
                    if (!TryWriteOutput(options.OutputPath, artifact.Text, outputWriter, errorWriter, false)) return 2;
                }
                catch (PlanProblem problem)
                {
                    BundleFailure(outputWriter, new[] { Diagnostic.Error(problem.Code, problem.Message, problem.SourceId) }, problem.Evidence);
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

        private static void BundleFailure(TextWriter writer, IEnumerable<Diagnostic> diagnostics, object evidence = null) =>
            writer.WriteLine(JsonSerializer.Serialize(new { status = "failed", diagnostics, evidence }, StudioProject.Json));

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
            if (sampleName == "practice-office") fileName = "practice-office.json";
            else if (!Samples.TryGetValue(sampleName ?? string.Empty, out fileName))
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

        public static string SchemaFile(string kind) => kind?.ToLowerInvariant() switch
        {
            "input" => "floor-plan-engine-input.schema.json",
            "output" => "floor-plan-engine-output.schema.json",
            "model" => "building-model.schema.json",
            "studio-edit" => "studio-edited-plan.schema.json",
            "floor" or "site" or "office" or "request" => "plan-studio-" + kind.ToLowerInvariant() + ".schema.json",
            _ => null
        };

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

                if (arg is "--survey" or "--units" or "--storey" or "--layer")
                {
                    if (++i >= args.Length || string.IsNullOrWhiteSpace(args[i]) || args[i].StartsWith("--", StringComparison.Ordinal)) return false;
                    if (arg == "--survey" && options.SurveyPath == null) options.SurveyPath = args[i];
                    else if (arg == "--units" && options.Units == null) options.Units = args[i];
                    else if (arg == "--storey" && options.Storey == null) options.Storey = args[i];
                    else if (arg == "--layer" && options.Layers.Count < 128) options.Layers.Add(args[i]);
                    else return false;
                    continue;
                }

                if (arg == "--request")
                {
                    if (++i >= args.Length || string.IsNullOrWhiteSpace(args[i]) || options.RequestPath != null) return false;
                    options.RequestPath = args[i];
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

                if (arg is "--keep" or "--release" or "--priority" or "--office")
                {
                    if (++i >= args.Length || string.IsNullOrWhiteSpace(args[i]) || args[i].StartsWith("--", StringComparison.Ordinal)) return false;
                    if (arg == "--keep") options.Study.Keep.Add(args[i]);
                    if (arg == "--release") options.Study.Release.Add(args[i]);
                    if (arg == "--priority") options.Study.Priority = args[i];
                    if (arg == "--office") options.OfficePath = args[i];
                    continue;
                }

                if (arg is "--use" or "--approve" or "--mix" or "--convert")
                {
                    if (++i >= args.Length || string.IsNullOrWhiteSpace(args[i])) return false;
                    if (arg == "--use") options.Study.Use.Add(args[i]);
                    if (arg == "--approve") options.Study.Approve.Add(args[i]);
                    if (arg == "--convert") options.Study.Convert.Add(args[i]);
                    if (arg == "--mix") options.Study.Mix.Add(args[i]);
                    continue;
                }

                if (arg == "--preview")
                {
                    options.Study.Preview = true;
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

                if (arg.Length > 15 && arg.StartsWith("--print-", StringComparison.Ordinal) && arg.EndsWith("-schema", StringComparison.Ordinal))
                {
                    if (options.SchemaFile != null) return false;
                    options.SchemaFile = SchemaFile(arg[8..^7]);
                    if (options.SchemaFile == null) return false;
                    continue;
                }

                return false;
            }

            if (!string.IsNullOrWhiteSpace(options.InputPath) && !string.IsNullOrWhiteSpace(options.SampleName))
            {
                return false;
            }

            int metadataCommands =
                (options.SchemaFile != null ? 1 : 0) +
                (options.AiManifest ? 1 : 0);
            if (options.SurveyPath == null && (options.Storey != null || options.Units != null || options.Layers.Count > 0)) return false;
            if (options.SurveyPath != null && (options.Bundle == null || options.InputPath != null || options.SampleName != null ||
                options.Moves.Count > 0 || options.Level != null || options.OfficePath != null || options.Study.ChangesScope ||
                options.VariantId != null || options.SeedOverride != null || options.VariantCountOverride != null || options.FailOnPartial)) return false;
            if (options.Study.Preview)
            {
                if (options.Bundle != null || options.Level == null && options.RequestPath == null) return false;
                options.Bundle = "preview";
            }
            if (options.RequestPath != null && (options.Bundle == null || options.SurveyPath != null ||
                options.ApplyFloor != null || options.SampleName != null)) return false;
            if (options.VariantId != null && options.Export == null && options.Bundle == null) return false;
            if (options.ApplyFloor != null && (options.Level == null || options.Moves.Count > 0 || options.Study.Mix.Count > 0)) return false;
            if ((options.Moves.Count > 0 || options.Level != null || options.Study.ChangesScope || options.OfficePath != null) &&
                options.Bundle == null) return false;
            if (options.Study.Priority != null && options.VariantId != null) return false;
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
                product = EngineMetadata.ProductName,
                version = EngineMetadata.ProductVersion,
                contract = "JSON-in/JSON-out floor plan generation CLI for AI agents and scripts.",
                stdout = "JSON by default. --bundle returns one JSON report. --export emits the selected file. --summary uses stderr.",
                stdin = "Omit --input and --sample to read an EngineInput, plan-studio-floor-2.0, saved design or plan-studio-site-1.0.",
                units = "Local metres, X right and Y up. Angles in degrees. Building rotations are counterclockwise.",
                priorities = DesignStudy.Goals,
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
                        name = "survey",
                        args = "--survey <file.ifc|floor.dxf> [--storey B/03] [--units mm] [--layer outline=BOUNDARY] --bundle survey",
                        result = "Review survey.json and survey.svg. Resolve warnings, confirm the outline and add the mix to brief.json when present."
                    },
                    new
                    {
                        name = "study",
                        args = "--input floor.json --variants 6 --priority family-access [--office rules.json] --bundle draft",
                        result = "Read assessment.json for feasible options, trade-offs, walk paths, glazing, fit and room sizes. Inspect print.json."
                    },
                    new
                    {
                        name = "protect",
                        args = "--input draft/design.plan.json --keep cores --keep unit-01 --keep facade --bundle fixed",
                        result = "Persist a room, home, wall, opening, outline, facade, grid, circulation or core lock. Use --release only by request."
                    },
                    new
                    {
                        name = "preview",
                        args = "--input site/design.plan.json --level B/03-07 --priority access --preview",
                        result = "No files written. Check scope, changes, options and totals. Replace --preview with --bundle next to apply."
                    },
                    new
                    {
                        name = "request",
                        args = "--input draft/design.plan.json --request request.json [--move object=0.15] --bundle next",
                        result = "Only typed operations apply. Interpret comment separately. agentNotePending flags prose. Stale requests fail."
                    },
                    new
                    {
                        name = "programme",
                        args = "--input draft/design.plan.json [--mix one_bed=3 --mix two_bed=2 | --convert unit-02=two_bed] --bundle next",
                        result = "Set absolute counts, or convert an individual polygon bay. Read diagnostics before relaxing a count."
                    },
                    new
                    {
                        name = "library",
                        args = "--input draft/design.plan.json --approve unit-01=type-a --bundle library",
                        result = "Use office.json with --office and --use unit-01=type-a or type-a~ for a mirror. A mismatched shell is refused."
                    },
                    new
                    {
                        name = "revise",
                        args = "--input design.plan.json --move \"Bedroom 1.east=0.30\" --bundle next",
                        result = "Read moves.json for targets by room. Positive grows a room side, follows a host or moves a polygon wall to its left."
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
                        result = "A floor or site input. --write-sample practice-office writes optional standards for --office."
                    },
                    new
                    {
                        name = "schemas",
                        args = "--print-{floor|site|office|request|input|output|model}-schema",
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
                    floor = "--print-floor-schema", site = "--print-site-schema", office = "--print-office-schema", request = "--print-request-schema",
                    input = "https://bhaveshy.github.io/plan-studio-by-eba/schemas/1.3/floor-plan-engine-input.schema.json",
                    output = "https://bhaveshy.github.io/plan-studio-by-eba/schemas/1.3/floor-plan-engine-output.schema.json",
                    model = "https://bhaveshy.github.io/plan-studio-by-eba/schemas/1.3/building-model.schema.json"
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
                    "Use --bundle for polygon floors, sites and saved projects. Plain generation and --validate-only are for engine inputs.",
                    "Use --level B/03, B/03-07, B/* or type/typical for a site revision. Inspect scope before applying.",
                    "On conflict inspect diagnostics and evidence.feasibleFloorOptions. Never release a protected item automatically.",
                    "Check coordination.json for elevations, repeated floor pairs, wet rooms, exposure and unverified checks.",
                    "Start with --write-sample apartment-120. Configure program.dwelling and preserve connectedPlan for private hall access.",
                    "Use a rectangular apartment in metres. The positive Y axis points north. Target rooms in program.dwelling are mandatory.",
                    "Use --print-model-schema to read the building data contract for --export model.",
                    "Prefer --sample for smoke tests and --input for user files.",
                    "Write each revision to a fresh folder. Keep the approved design.plan.json for the next request.",
                    "Do not scrape human README text when --ai-manifest and schema commands are available."
                },
                examples = new[]
                {
                    "floorplan-gen --sample landing --bundle first-design",
                    "floorplan-gen --sample campus --bundle site",
                    "floorplan-gen --input site/design.plan.json --level B/03-07 --variant-id variant-02 --keep cores --preview",
                    "floorplan-gen --sample terrace --priority access --bundle options",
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
                case "landing": return "Three apartments around a stair, lift and shaft. Use --bundle.";
                case "gallery": return "Five apartments along an external gallery with an angled facade. Use --bundle.";
                case "bent": return "Six apartments on a bent corridor between two stairs. Use --bundle.";
                case "court": return "Eight homes on a loop around an internal courtyard. Use --bundle.";
                case "terrace": return "Sixteen apartments and two cores. Compare twenty options with --priority and --bundle.";
                case "campus": return "Four buildings, an offset wing and 31 storeys with mixed access types. Use --bundle.";
                case "riverside": return "12 buildings and 117 storeys with six coordinated floor types and a shared grid per block. Use --bundle.";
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
            public StudyRequest Study { get; } = new();
            public string RequestPath { get; set; }
            public string SurveyPath { get; set; }
            public string Storey { get; set; }
            public string Units { get; set; }
            public List<string> Layers { get; } = new();
            public string OfficePath { get; set; }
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
            public string SchemaFile { get; set; }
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
