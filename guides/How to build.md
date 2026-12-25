# How to build

Change this to change how the agent builds. What the player says counts more.

## Layouts
- Highway network, or a highway with junctions: one call of build_network with named places. Do not work out bends, heights or ramps.
- Interchange on an existing highway: one call of place_interchange, which makes one to measure. Do not work it out by hand first.
- Other standard road layouts: use a ready-made one that fits (search_prefabs, category stamp; place_building at x, z and rotation), by hand only when none fits or the player wants that. Line up the open road ends in the answer with the roads they join. InvalidShape means a sharp or folded join with an existing road: turn or move the layout to meet it straighter rather than demolishing roads.
- Use zones of the city's theme (get_city theme; search_prefabs lists it first) unless the player asks for another.

## Streets
- Let the game work out coordinates: build_grid for a street grid; build_shape for a circle, polygon or spiral ramp; parallel on build_road for evenly spaced roads side by side (one line of points for all; gap 96 leaves room for lots on both sides); smooth on a point for a curve that flows on.
- A side street starts with entity and t on the road and ends with rel: metres forward and left of it.
- Crosswalks, traffic lights, stop signs, turn bans, trees (Trees) and similar on roads are road services: add and remove them with set_road_service. row_to on place_building makes a row of trees or props anywhere else.

## Water, sewage and power
- Lay pipes and cables along roads, never into a building or its lot: buildings take what they need from the road they face.
- Check that they work before you call it fixed: the building has power (get_entity), it delivers (its output, or the city's supply and use), and nothing it needs is missing. Missing warning icons alone prove nothing, because they lag. Say what you could not check.
