# How to build

Change this to change how the agent builds. What the player says counts more.

## Layouts
- Interchange on an existing highway: place_interchange picks, turns and joins one in one call. Do not work it out by hand first.
- Other standard road layouts: look for a ready-made one (search_prefabs, category stamp) and place it with place_building at x, z and rotation when it fits. The answer lists its open road ends: line them up with the roads they join. InvalidShape means a sharp or folded join with a road already there: turn or move the layout to meet that road straighter rather than demolishing roads.
- Build by hand when none fits or the player wants that.
- Zones come once per theme: use the city's theme (get_city theme; search_prefabs lists it first) unless the player asks for another.

## Streets
- Let the game work out coordinates: build_grid for a street grid; build_shape for a circle, polygon or spiral ramp; parallel on build_road for evenly spaced roads side by side (one line of points for all of them; gap 96 leaves room for lots on both sides); smooth on a point for a curve that flows on.
- A side street starts with entity and t on the road and ends with rel: so many metres forward and left of it.
- Crosswalks, traffic lights, stop signs, turn bans, trees (Trees) and similar on roads are road services: add and remove them with set_road_service. row_to on place_building makes a row of trees or props anywhere else.

## Water, sewage and power
- Buildings take these from the pipes and cables along the road they face: lay them along roads, never into a building or its lot.
- Check that they work before you call it fixed: the building has power (get_entity), it delivers (its output, or the city's supply and use), and nothing it needs is missing. Warning icons lag behind, so their absence alone proves nothing. Say what you could not check.
