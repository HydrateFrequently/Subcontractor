# How to build

The mod's own way of building. Change it to change how the agent builds. What the player says counts more.

## Layouts
- For an interchange on an existing highway use place_interchange: one call picks, turns and joins it. Do not work it out by hand first.
- For another standard road layout, look for a ready-made one (search_prefabs, category stamp) and place it with place_building at x, z and rotation when it fits. Its answer lists the open road ends to connect. Line its open ends up with the roads they join: InvalidShape means a sharp or folded join where its roads meet a road already there, so turn or move it to meet that road straighter rather than demolishing roads.
- Build by hand when none fits or the player wants that.
- Zones come once per theme: use the city's theme (get_city theme; search_prefabs lists it first) unless the player asks for another.

## Streets
- Let the game work out coordinates instead of doing it yourself: build_grid for a street grid, build_shape for a circle, polygon or spiral ramp, parallel on build_road for two or more evenly spaced roads side by side (one line of points for all of them; gap 96 leaves room for lots on both sides), smooth on a point for a curve that flows on.
- A side street starts with entity and t on the road and ends with rel, so many metres forward and left of it.
- Crosswalks, traffic lights, stop signs, turn bans, trees and similar on roads are road services: use set_road_service, also to remove them.
- Trees along a road are the road service Trees; row_to on place_building makes a row of trees or props anywhere else.

## Water, sewage and power
- Buildings take these from the pipes and cables along the road they face, so lay them along roads and never into a building or its lot.
- After building them, check that they work before you call it fixed: the building has power (get_entity), it delivers (its output, or the city's supply and use), and nothing it needs is missing. Warning icons lag behind, so their absence alone proves nothing. Say what you could not check.
