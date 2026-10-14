# How generation works

A floor is generated in five stages. Each stage is deterministic, so the same input and seed always give the same
plans.

## 1. Read the brief

`BriefReader` turns the input document into a `Brief`: the floor plate and cores as integer-millimetre regions, the
entrance, blind facades, the unit mix (or the room programme of a single apartment) and the rules. Units in `m`,
`cm` or `mm` are converted; out-of-range rules are clamped and reported. A plate that is not a valid orthogonal
polygon, or a core outside the plate, is an `invalid_input` error with the reason.

Written briefs go through `BriefParser` first, a deterministic reader for phrases such as
`2 BHK apartment with a study`, `42 x 22 m floor, mostly one-beds` or `60% one-bed units and studios`.
`BriefBuilder` turns what it understood into an input document (sized plate for an apartment, scaled template for a
floor).

## 2. Circulation

`CirculationPlanner` proposes corridor networks: spines offset from the facades by a habitable depth, along core
faces and through the middle of the plate, plus branches, parallel pairs with connectors and extensions. Networks
are rejected when they leave corridor slivers or do not connect to the core and entrance. Each network leaves bays
(`Bays`): the floor between corridor and facade, partitioned so every bay is 5 to 12.5 m deep (7 to 10 m ideal,
14 m hard limit) and at least 3.6 m wide. Waste, slivers and floor no unit can reach count against a network.

## 3. Units

Each bay is cut into units by dynamic programming over 100 mm steps. Unit widths are valued by how close they come
to their type's target area; the mix is balanced across all bays by adjusting per-type weights until the counts
match the brief. Floor no unit can use becomes tenant storage off the corridor (split so every room has a door),
widens a neighbour, or, if nothing else works, is marked as a shaft.

## 4. Unit layouts

`UnitLayoutEngine` lays out each unit from zoned templates: the living zone (living, kitchen, optional dining) on
the facade; a private zone of bedrooms reached from a hall; bathroom, WC and storage grouped in a service row; studios
and one-beds have compact variants. Template parameters are searched coarse to fine and every candidate is scored
on room sizes, proportions, daylight, adjacency and circulation. Hard limits reject rooms narrower than their
minimum, more elongated than their maximum aspect, or more than twice their preferred area.

Single apartments (`layoutMode: single_dwelling`) use the same layout engine on the whole plate.

## 5. Openings, validation and scoring

Walls are derived from the room tiling (exterior 300, core 250, party and corridor 200, interior 100 mm). Doors are
placed on shared walls with corner clearance and swing direction; windows on daylight facades per room. Then
`PlanValidator` checks the plan without trusting the generator:

| Group | Checks |
|---|---|
| geometry | unique ids, rooms inside the plate, no overlaps |
| coverage | the plate minus cores is fully assigned |
| room_dimensions | corridor width, minimum width and area, proportions, oversized rooms, unreachable voids |
| doors | on a real shared wall, wide enough, no overlaps, never between two units |
| windows | on a facade wall of their room, wide enough, clear of doors |
| reachability | a main entrance, an entrance to every unit, every room reachable through doors |
| daylight | bedrooms and living rooms on a facade when the rules require it |
| units | area range and minimum, bedroom count, required rooms present |

`PlanScorer` combines efficiency, net-to-gross ratio, mix match, room quality and daylight with the brief's
weights. Variants are ranked valid first, then by score.

## Editing

`PlanEditor` applies one command to a plan read back from its output JSON, re-derives walls and openings, and
re-validates. Wall moves are limited to the range in which every touching room stays valid (`wall_range` reports
it). Doors dropped on an occupied wall slide to the nearest free spot. Splitting a room adds windows to a half that
lost its daylight. An edit that adds a validation error is rejected with the reason.
