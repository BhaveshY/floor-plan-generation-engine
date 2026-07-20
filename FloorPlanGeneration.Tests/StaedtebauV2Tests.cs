using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using FloorPlanGeneration.Schema;
using Xunit;

namespace FloorPlanGeneration.Tests
{
    public sealed class StaedtebauV2Tests
    {
        [Fact]
        public void GeneratesDeterministicReconciledVariants()
        {
            EngineInput firstInput = ReadInput();
            EngineInput secondInput = ReadInput();
            EngineOutput first = new FloorPlanEngine().Generate(firstInput);
            EngineOutput second = new FloorPlanEngine().Generate(secondInput);

            Assert.Equal("succeeded", first.Status);
            Assert.Equal(JsonSerializer.Serialize(first.Variants), JsonSerializer.Serialize(second.Variants));
            Assert.All(first.Variants, variant => Assert.True(variant.Summary.Reconciliation.Passed));
            Assert.All(first.Variants, variant => Assert.NotEmpty(variant.Units));
            Assert.All(first.Variants, variant => Assert.NotEmpty(variant.Rooms));
        }

        [Fact]
        public void UserMixIsReadFromTheExternalCornerAndCanBeTruncated()
        {
            EngineInput input = ReadInput();
            input.GenerationSettings.VariantCount = 1;
            input.Staedtebau.NorthMix = "3,2,1,3,2,1,3,2,1";
            EngineOutput output = new FloorPlanEngine().Generate(input);

            Assert.Contains(
                output.Variants.SelectMany(variant => variant.Diagnostics),
                diagnostic => diagnostic.Code == "staedtebau.mix_truncated");
        }

        [Fact]
        public void AreaSummaryAccountsForCoreCorridorUnitsAndRemainder()
        {
            EngineOutput output = new FloorPlanEngine().Generate(ReadInput());
            FloorAreaSummary summary = output.Variants[0].Summary;

            Assert.True(summary.ExternalGrossArea > 0.0);
            Assert.True(summary.CoreAndCorridorArea > 0.0);
            Assert.True(summary.UnitTypes.Sum(item => item.GrossArea) > 0.0);
            Assert.InRange(summary.Reconciliation.Difference, 0.0, summary.Reconciliation.Tolerance);
        }

        [Fact]
        public void ResidualAlwaysBelongsToTheExternalCornerApartment()
        {
            EngineInput input = ReadInput();
            input.GenerationSettings.VariantCount = 1;
            input.Staedtebau.NorthMix = "1";
            input.Staedtebau.SouthMix = "1";

            LayoutVariant variant = new FloorPlanEngine().Generate(input).Variants[0];
            UnitLayout corner = variant.Units.Single(unit => unit.Id == "unit-north-a-01");

            Assert.Equal(3.85, corner.Bounds.Width, 3);
            Assert.Contains(corner.Extras, extra => extra.Kind == "core_back");
            Assert.DoesNotContain(
                variant.Unoccupied,
                region => region.Reason == "extra_unassigned" && region.WingId == "north");
        }

        [Fact]
        public void CustomTypeLimitsDriveBothPlanningAndReviewNotes()
        {
            EngineInput input = ReadInput();
            input.GenerationSettings.VariantCount = 1;
            input.Program.TargetUnitTypes = new List<UnitTypeTarget>
            {
                TypeTarget("1z", 3.5),
                TypeTarget("2z", 5.0),
                TypeTarget("3z", 6.25)
            };

            LayoutVariant variant = new FloorPlanEngine().Generate(input).Variants[0];

            Assert.DoesNotContain(
                variant.Diagnostics,
                diagnostic => diagnostic.Code == "staedtebau.area_below_minimum" ||
                    diagnostic.Code == "staedtebau.area_above_maximum");
            Assert.All(variant.Summary.UnitTypes, type =>
            {
                Assert.Equal(1.0, type.MinArea);
                Assert.Equal(500.0, type.MaxArea);
                Assert.True(type.MinFacadeWidth > 0.0);
            });
        }

        [Fact]
        public void RoomZoningProducesUsableNonFragmentedSpaces()
        {
            LayoutVariant variant = new FloorPlanEngine().Generate(ReadInput()).Variants[0];

            Assert.All(variant.Rooms, room =>
            {
                Assert.True(room.Area >= 2.0, room.Id + " should not be a residual sliver.");
                Assert.True(room.Dimensions.Width >= 1.2, room.Id + " should have usable width.");
                Assert.True(room.Dimensions.Depth >= 1.6, room.Id + " should have usable depth.");
            });
            Assert.All(variant.Units, unit => Assert.InRange(unit.Rooms.Count, 3, 6));
        }

        [Fact]
        public void ConfiguredDoorWidthAndGeometryReconciliationApplyToStaedtebau()
        {
            EngineInput input = ReadInput();
            input.Rules.DoorWidth = 1.2;
            input.GenerationSettings.VariantCount = 2;

            EngineOutput output = new FloorPlanEngine().Generate(input);

            Assert.Equal("succeeded", output.Status);
            Assert.All(output.Variants.SelectMany(variant => variant.DoorsOpenings), door =>
                Assert.Equal(1.2, door.Width, 3));
            Assert.All(output.Variants, variant =>
            {
                Assert.Contains(variant.Validation.Checks, check =>
                    check.Name == "unit_area_matches_polygon" && check.Passed);
                Assert.Contains(variant.Validation.Checks, check =>
                    check.Name == "staedtebau_summary_reconciles" && check.Passed);
            });
        }

        [Fact]
        public void AutomaticMixRanksAConstraintCleanVariantFirst()
        {
            EngineOutput output = new FloorPlanEngine().Generate(ReadInput());
            LayoutVariant preferred = output.Variants[0];

            Assert.Empty(preferred.Validation.Checks.Where(check => !check.Passed));
            Assert.DoesNotContain(preferred.Diagnostics, diagnostic => diagnostic.Severity == "warning");
            Assert.DoesNotContain(preferred.Units, unit => unit.Type == "1z");
            Assert.Contains(preferred.Units, unit => unit.Type == "2z");
            Assert.Contains(preferred.Units, unit => unit.Type == "3z");
        }

        private static UnitTypeTarget TypeTarget(string type, double minimumWidth)
        {
            return new UnitTypeTarget
            {
                Type = type,
                MinArea = 1.0,
                TargetArea = 100.0,
                MaxArea = 500.0,
                MinFacadeWidth = minimumWidth,
                Weight = 1.0
            };
        }

        private static EngineInput ReadInput()
        {
            string root = Directory.GetCurrentDirectory();
            while (!File.Exists(Path.Combine(root, "FloorPlanGeneration.sln")))
            {
                root = Directory.GetParent(root).FullName;
            }
            string path = Path.Combine(root, "samples", "floor-plan-generation", "staedtebau-v2-input.json");
            return JsonSerializer.Deserialize<EngineInput>(
                File.ReadAllText(path),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        }
    }
}
