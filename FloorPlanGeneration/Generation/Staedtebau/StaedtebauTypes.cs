using System.Collections.Generic;
using FloorPlanGeneration.Geometry;

namespace FloorPlanGeneration.Generation.Staedtebau
{
    internal sealed class StaedtebauParameters
    {
        public StaedtebauParameters()
        {
            NorthMix = string.Empty;
            SouthMix = string.Empty;
            Types = new List<TypeConstraint>();
        }

        public double FacadeGrid { get; set; }
        public double FacadeThickness { get; set; }
        public double AxisX { get; set; }
        public string NorthMix { get; set; }
        public string SouthMix { get; set; }
        public double CorridorWidth { get; set; }
        public double DoorWidth { get; set; }
        public double CorridorAfterBathroom { get; set; }
        public double? CorridorEndOverride { get; set; }
        public double CorridorWall { get; set; }
        public double PartyWall { get; set; }
        public double BathWidth { get; set; }
        public double BathDepth { get; set; }
        public double BathOffset { get; set; }
        public double AccessibleBathWidth { get; set; }
        public double AccessibleBathDepth { get; set; }
        public double AccessibleMovement { get; set; }
        public double KitchenWidth { get; set; }
        public double KitchenDepth { get; set; }
        public double MinBandDepth { get; set; }
        public double Tolerance { get; set; }
        public List<TypeConstraint> Types { get; set; }
    }

    internal sealed class TypeConstraint
    {
        public string Type { get; set; }
        public double MinFacadeWidth { get; set; }
        public double MinArea { get; set; }
        public double TargetArea { get; set; }
        public double MaxArea { get; set; }
    }

    internal sealed class BaseGeometry
    {
        public Bounds2 External { get; set; }
        public Bounds2 Internal { get; set; }
        public Bounds2 Core { get; set; }
        public double AxisX { get; set; }
    }

    internal sealed class CorridorPlan
    {
        public double MinX { get; set; }
        public double MaxX { get; set; }
        public double MinY { get; set; }
        public double MaxY { get; set; }
        public string Source { get; set; }
    }

    internal sealed class BandPlan
    {
        public BandPlan()
        {
            Side = string.Empty;
            Wings = new List<WingPlan>();
        }

        public string Side { get; set; }
        public double MinY { get; set; }
        public double MaxY { get; set; }
        public bool CoreIntersects { get; set; }
        public List<WingPlan> Wings { get; set; }
        public double Depth { get { return MaxY - MinY; } }
    }

    internal sealed class WingPlan
    {
        public WingPlan()
        {
            Id = string.Empty;
            Side = string.Empty;
        }

        public string Id { get; set; }
        public string Side { get; set; }
        public char Wing { get; set; }
        public int Direction { get; set; }
        public double MinX { get; set; }
        public double MaxX { get; set; }
        public double MinY { get; set; }
        public double MaxY { get; set; }
        public int TotalModules { get; set; }
        public double Residual { get; set; }
        public double Depth { get { return MaxY - MinY; } }
    }

    internal sealed class ModuleBounds
    {
        public string Type { get; set; }
        public int Minimum { get; set; }
        public int Target { get; set; }
        public int Maximum { get; set; }
        public bool MaximumClamped { get; set; }
    }

    internal sealed class MixCandidate
    {
        public MixCandidate()
        {
            Sequence = new List<string>();
        }

        public List<string> Sequence { get; set; }
        public double Score { get; set; }
    }

    internal sealed class ApartmentAllocation
    {
        public string Type { get; set; }
        public int Modules { get; set; }
        public double Width { get; set; }
    }

    internal sealed class AllocationResult
    {
        public AllocationResult()
        {
            Apartments = new List<ApartmentAllocation>();
        }

        public List<ApartmentAllocation> Apartments { get; set; }
        public int UnusedModules { get; set; }
    }

    internal sealed class ApartmentPlan
    {
        public ApartmentPlan()
        {
            Id = string.Empty;
            Type = string.Empty;
            WingId = string.Empty;
            Side = string.Empty;
            Extras = new List<ExtraPlan>();
            ClearRects = new List<Bounds2>();
        }

        public string Id { get; set; }
        public string Type { get; set; }
        public string WingId { get; set; }
        public string Side { get; set; }
        public char Wing { get; set; }
        public int Direction { get; set; }
        public int Index { get; set; }
        public Bounds2 Rect { get; set; }
        public List<ExtraPlan> Extras { get; set; }
        public List<Bounds2> ClearRects { get; set; }
        public double ClearArea { get; set; }
    }

    internal sealed class ExtraPlan
    {
        public string Id { get; set; }
        public string Kind { get; set; }
        public string Label { get; set; }
        public Bounds2 Rect { get; set; }
    }

    internal sealed class BathroomPlan
    {
        public Bounds2 Rect { get; set; }
        public bool Accessible { get; set; }
        public bool Clamped { get; set; }
    }
}
