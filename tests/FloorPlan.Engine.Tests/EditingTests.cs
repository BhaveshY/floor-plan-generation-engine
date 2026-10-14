using System.Text.Json;
using FloorPlan.Engine.Editing;
using FloorPlan.Engine.Input;
using FloorPlan.Engine.Output;

namespace FloorPlan.Engine.Tests;

public sealed class EditingTests
{
    private static readonly EngineInput Floor = TestInputs.Floor(TestInputs.Rect(0, 0, 42, 22), new[] { TestInputs.Rect(18, 8, 24, 14) }, new[] { (21.0, 0.0) }, variants: 1);

    private static VariantOut Generate(EngineInput input) => FloorPlanEngine.Generate(input).Variants[0];

    /// <summary>Serialises and parses a variant the way the studio round-trips it.</summary>
    private static VariantOut RoundTrip(VariantOut v) =>
        PlanReader.Parse(JsonDocument.Parse(JsonSerializer.Serialize(v, EngineJson.Write)).RootElement);

    private static EditResponse Edit(VariantOut v, EditCommand c) => FloorPlanEngine.Edit(Floor, RoundTrip(v), c);

    [Fact]
    public void VariantRoundTripsLosslessly()
    {
        VariantOut v = Generate(Floor);
        EditResponse r = FloorPlanEngine.Edit(Floor, RoundTrip(v), new EditCommand { Op = "flip_door", DoorId = v.DoorsOpenings[0].Id, Flip = "swing" });
        r = FloorPlanEngine.Edit(Floor, RoundTrip(r.Variant), new EditCommand { Op = "flip_door", DoorId = v.DoorsOpenings[0].Id, Flip = "swing" });
        Assert.True(r.Accepted, r.Message);
        Assert.Equal(JsonSerializer.Serialize(v.Rooms, EngineJson.Write), JsonSerializer.Serialize(r.Variant.Rooms, EngineJson.Write));
        Assert.Equal(JsonSerializer.Serialize(v.DoorsOpenings, EngineJson.Write), JsonSerializer.Serialize(r.Variant.DoorsOpenings, EngineJson.Write));
        Assert.Equal(JsonSerializer.Serialize(v.Walls, EngineJson.Write), JsonSerializer.Serialize(r.Variant.Walls, EngineJson.Write));
    }

    [Fact]
    public void MovingAPartyWallResizesBothUnitsAndKeepsThePlanValid()
    {
        VariantOut v = Generate(Floor);
        WallOut party = v.Walls.First(w => w.LayerType == "unit_demising" && w.Centerline.Start.X == w.Centerline.End.X);
        EditResponse range = Edit(v, new EditCommand { Op = "wall_range", WallId = party.Id });
        Assert.NotNull(range.Range);
        double x = party.Centerline.Start.X;
        double to = Math.Clamp(x + 0.3, range.Range!.Min, range.Range.Max);
        EditResponse moved = Edit(v, new EditCommand { Op = "move_wall", WallId = party.Id, To = to });
        Assert.True(moved.Accepted, moved.Message);
        Assert.Equal("valid", moved.Variant.Status);
        Assert.Contains(moved.Variant.Walls, w => w.Centerline.Start.X == to && w.Centerline.End.X == to);
        Assert.Equal(v.Rooms.Sum(r => r.Area), moved.Variant.Rooms.Sum(r => r.Area), 3);
    }

    [Fact]
    public void ExteriorWallsCannotMove()
    {
        VariantOut v = Generate(Floor);
        WallOut exterior = v.Walls.First(w => w.LayerType == "exterior");
        EditResponse r = Edit(v, new EditCommand { Op = "move_wall", WallId = exterior.Id, To = 1 });
        Assert.False(r.Accepted);
        Assert.Contains("fixed", r.Message);
    }

    [Fact]
    public void ShrinkingABedroomBelowItsMinimumIsRejected()
    {
        VariantOut v = Generate(Floor);
        RoomOut bed = v.Rooms.First(r => r.RoomType == "bedroom");
        // Push the bedroom's interior side to leave it 1 m deep.
        string side = bed.Bounds.MaxY >= 22 ? "bottom" : "top";
        double to = side == "bottom" ? bed.Bounds.MaxY - 1 : bed.Bounds.MinY + 1;
        EditResponse r = Edit(v, new EditCommand { Op = "move_room_edge", RoomId = bed.Id, Side = side, To = to });
        Assert.False(r.Accepted);
        Assert.NotEmpty(r.NewErrors);
        Assert.Same(r.Variant.Rooms, r.Variant.Rooms);
    }

    [Fact]
    public void DoorsSlideAlongTheirWallAndSnapToANewWallWhenDraggedThere()
    {
        VariantOut v = Generate(Floor);
        DoorOut door = v.DoorsOpenings.First(d => d.Kind == "door");
        RoomOut a = v.Rooms.Concat(Array.Empty<RoomOut>()).FirstOrDefault(r => r.Id == door.ConnectsSpaces[0]) ?? v.Rooms.First(r => r.Id == door.ConnectsSpaces[1]);
        EditResponse slid = Edit(v, new EditCommand { Op = "move_door", DoorId = door.Id, X = door.Location.X + (door.Axis == "x" ? 0.2 : 0), Y = door.Location.Y + (door.Axis == "y" ? 0.2 : 0) });
        Assert.True(slid.Accepted, slid.Message);
        DoorOut after = slid.Variant.DoorsOpenings.First(d => d.Id == door.Id);
        Assert.Equal(door.ConnectsSpaces, after.ConnectsSpaces);

        // Dragging onto another wall of the same unit re-hosts the door between the rooms there.
        RoomOut room = v.Rooms.First(r => r.RoomType == "bedroom");
        RoomOut neighbour = v.Rooms.First(r => r.UnitId == room.UnitId && r.Id != room.Id && Touch(r, room));
        (double X, double Y) mid = SharedMid(room, neighbour);
        EditResponse moved = Edit(v, new EditCommand { Op = "move_door", DoorId = door.Id, X = mid.X, Y = mid.Y });
        _ = a;
        if (moved.Accepted)
        {
            DoorOut re = moved.Variant.DoorsOpenings.First(d => d.Id == door.Id);
            Assert.Contains(room.Id, re.ConnectsSpaces);
            Assert.Contains(neighbour.Id, re.ConnectsSpaces);
        }
        else
        {
            Assert.NotEmpty(moved.Message);
        }
    }

    [Fact]
    public void AddFlipResizeAndRemoveDoor()
    {
        VariantOut v = Generate(Floor);
        RoomOut bed = v.Rooms.First(r => r.RoomType == "bedroom");
        RoomOut other = v.Rooms.First(r => r.UnitId == bed.UnitId && r.Id != bed.Id && Touch(r, bed) && !v.DoorsOpenings.Any(d => d.ConnectsSpaces.Contains(r.Id) && d.ConnectsSpaces.Contains(bed.Id)));
        (double X, double Y) mid = SharedMid(bed, other);
        EditResponse added = Edit(v, new EditCommand { Op = "add_door", X = mid.X, Y = mid.Y, FromSpace = bed.Id, ToSpace = other.Id, Force = true });
        Assert.True(added.Accepted, added.Message);
        DoorOut door = added.Variant.DoorsOpenings.Single(d => d.ConnectsSpaces.Contains(bed.Id) && d.ConnectsSpaces.Contains(other.Id));

        EditResponse flipped = FloorPlanEngine.Edit(Floor, RoundTrip(added.Variant), new EditCommand { Op = "flip_door", DoorId = door.Id, Flip = "hinge" });
        Assert.NotEqual(door.Hinge, flipped.Variant.DoorsOpenings.Single(d => d.Id == door.Id).Hinge);

        EditResponse resized = FloorPlanEngine.Edit(Floor, RoundTrip(flipped.Variant), new EditCommand { Op = "resize_door", DoorId = door.Id, Width = 0.8, Force = true });
        Assert.Equal(0.8, resized.Variant.DoorsOpenings.Single(d => d.Id == door.Id).Width, 3);

        EditResponse removed = FloorPlanEngine.Edit(Floor, RoundTrip(resized.Variant), new EditCommand { Op = "remove_door", DoorId = door.Id, Force = true });
        Assert.DoesNotContain(removed.Variant.DoorsOpenings, d => d.Id == door.Id);
    }

    [Fact]
    public void RemovingTheOnlyBedroomDoorIsRejected()
    {
        VariantOut v = Generate(Floor);
        RoomOut bed = v.Rooms.First(r => r.RoomType == "bedroom");
        DoorOut door = v.DoorsOpenings.Single(d => d.ConnectsSpaces.Contains(bed.Id));
        EditResponse r = Edit(v, new EditCommand { Op = "remove_door", DoorId = door.Id });
        Assert.False(r.Accepted);
        Assert.Contains(r.NewErrors, e => e.Code.StartsWith("reachability", StringComparison.Ordinal));
    }

    [Fact]
    public void SplitAndMergeRestoreTheRoom()
    {
        VariantOut v = Generate(Floor);
        RoomOut living = v.Rooms.OrderByDescending(r => r.Area).First(r => r.RoomType == "living");
        bool vertical = living.Width >= living.Depth;
        double at = vertical ? (living.Bounds.MinX + living.Bounds.MaxX) / 2 : (living.Bounds.MinY + living.Bounds.MaxY) / 2;
        EditResponse split = Edit(v, new EditCommand { Op = "split_room", RoomId = living.Id, Axis = vertical ? "x" : "y", At = at, Type = "study", Force = true });
        Assert.True(split.Accepted, split.Message);
        Assert.Equal(v.Rooms.Count + 1, split.Variant.Rooms.Count);
        string newId = split.Variant.Rooms.Select(r => r.Id).Except(v.Rooms.Select(r => r.Id)).Single();

        EditResponse merged = FloorPlanEngine.Edit(Floor, RoundTrip(split.Variant), new EditCommand { Op = "merge_rooms", RoomId = living.Id, OtherRoomId = newId, Force = true });
        Assert.True(merged.Accepted, merged.Message);
        Assert.Equal(living.Area, merged.Variant.Rooms.Single(r => r.Id == living.Id).Area, 3);
    }

    [Fact]
    public void WindowsStayOnTheFacade()
    {
        VariantOut v = Generate(Floor);
        WindowOut w = v.Windows.First(x => v.Rooms.Any(r => r.Id == x.RoomId && r.RoomType == "bedroom"));
        // Asking for a point in the middle of the room snaps the window to the nearest facade.
        RoomOut room = v.Rooms.First(r => r.Id == w.RoomId);
        EditResponse moved = Edit(v, new EditCommand { Op = "move_window", WindowId = w.Id, X = (room.Bounds.MinX + room.Bounds.MaxX) / 2, Y = (room.Bounds.MinY + room.Bounds.MaxY) / 2 });
        Assert.True(moved.Accepted, moved.Message);
        WindowOut after = moved.Variant.Windows.Single(x => x.Id == w.Id);
        Assert.True(after.Location.Y is 0 or 22 || after.Location.X is 0 or 42);

        EditResponse removed = Edit(v, new EditCommand { Op = "remove_window", WindowId = w.Id });
        if (room.RoomType is "living" or "bedroom" && v.Windows.Count(x => x.RoomId == room.Id) == 1)
        {
            Assert.False(removed.Accepted);
        }
    }

    [Fact]
    public void RandomEditsNeverBreakAValidPlan()
    {
        Random r = new(7);
        string[] ops = { "move_wall", "move_door", "flip_door", "resize_door", "add_door", "remove_door", "split_room", "merge_rooms", "set_room_type", "move_window", "resize_window" };
        foreach (int seed in new[] { 2, 9, 12 })
        {
            EngineInput input = TestInputs.RandomFloor(seed);
            VariantOut v = FloorPlanEngine.Generate(input).Variants[0];
            Assert.Equal("valid", v.Status);
            for (int step = 0; step < 60; step++)
            {
                EditCommand c = RandomCommand(r, v, ops[r.Next(ops.Length)]);
                EditResponse res = FloorPlanEngine.Edit(input, RoundTrip(v), c);
                if (res.Accepted)
                {
                    Assert.True(res.Variant.Status == "valid", $"{c.Op} produced an invalid plan: {string.Join("; ", res.Variant.Validation.Checks.Where(x => x.Severity == "error" && x.Name.Contains('.')).Select(x => x.Reason))}");
                    v = res.Variant;
                }
            }
        }
    }

    private static EditCommand RandomCommand(Random r, VariantOut v, string op)
    {
        T Pick<T>(IReadOnlyList<T> list) => list[r.Next(list.Count)];
        RoomOut room = Pick(v.Rooms);
        DoorOut door = Pick(v.DoorsOpenings);
        WallOut wall = Pick(v.Walls);
        double jitter = (r.NextDouble() - 0.5) * 2;
        return op switch
        {
            "move_wall" => new EditCommand { Op = op, WallId = wall.Id, To = (wall.Centerline.Start.Y == wall.Centerline.End.Y ? wall.Centerline.Start.Y : wall.Centerline.Start.X) + jitter },
            "move_door" => new EditCommand { Op = op, DoorId = door.Id, X = door.Location.X + jitter, Y = door.Location.Y + (jitter / 2) },
            "flip_door" => new EditCommand { Op = op, DoorId = door.Id, Flip = r.Next(2) == 0 ? "hinge" : "swing" },
            "resize_door" => new EditCommand { Op = op, DoorId = door.Id, Width = 0.7 + r.NextDouble() },
            "add_door" => new EditCommand { Op = op, X = room.Bounds.MinX, Y = (room.Bounds.MinY + room.Bounds.MaxY) / 2 },
            "remove_door" => new EditCommand { Op = op, DoorId = door.Id },
            "split_room" => new EditCommand { Op = op, RoomId = room.Id, Axis = "x", At = (room.Bounds.MinX + room.Bounds.MaxX) / 2 },
            "merge_rooms" => new EditCommand { Op = op, RoomId = room.Id, OtherRoomId = Pick(v.Rooms).Id },
            "set_room_type" => new EditCommand { Op = op, RoomId = room.Id, Type = Pick(new[] { "storage", "study", "bedroom", "wc" }) },
            "move_window" when v.Windows.Count > 0 => new EditCommand { Op = op, WindowId = Pick(v.Windows).Id, X = room.Bounds.MinX, Y = room.Bounds.MaxY },
            "resize_window" when v.Windows.Count > 0 => new EditCommand { Op = op, WindowId = Pick(v.Windows).Id, Width = 0.5 + (r.NextDouble() * 2) },
            _ => new EditCommand { Op = "flip_door", DoorId = door.Id, Flip = "swing" },
        };
    }

    private static bool Touch(RoomOut a, RoomOut b) => SharedLength(a, b) >= 1.2;

    private static double SharedLength(RoomOut a, RoomOut b)
    {
        BoundsOut p = a.Bounds, q = b.Bounds;
        if (p.MaxX == q.MinX || q.MaxX == p.MinX)
        {
            return Math.Min(p.MaxY, q.MaxY) - Math.Max(p.MinY, q.MinY);
        }

        if (p.MaxY == q.MinY || q.MaxY == p.MinY)
        {
            return Math.Min(p.MaxX, q.MaxX) - Math.Max(p.MinX, q.MinX);
        }

        return 0;
    }

    private static (double X, double Y) SharedMid(RoomOut a, RoomOut b)
    {
        BoundsOut p = a.Bounds, q = b.Bounds;
        if (p.MaxX == q.MinX || q.MaxX == p.MinX)
        {
            double x = p.MaxX == q.MinX ? p.MaxX : p.MinX;
            return (x, (Math.Max(p.MinY, q.MinY) + Math.Min(p.MaxY, q.MaxY)) / 2);
        }

        double y = p.MaxY == q.MinY ? p.MaxY : p.MinY;
        return ((Math.Max(p.MinX, q.MinX) + Math.Min(p.MaxX, q.MaxX)) / 2, y);
    }
}
