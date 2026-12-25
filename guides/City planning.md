# City planning guide

Use this when the player leaves a choice open. What the player says, and their own instructions, count more.

## Roads
- Every road has one job. Highway: through traffic, joined only by ramps. Arterial (large or medium road): links districts and interchanges. Collector (medium or small road): gathers local streets. Local street (small road, alley): homes and shops.
- Join each level only to the next: local to collector, collector to arterial, arterial to highway. No homes directly on an arterial, no local street on a ramp.
- Keep junctions on arterials few, about 200 m or more apart. At most four roads meet at one junction; never bring many roads together in one hub.
- Run arterials and collectors through to another road. No dead ends, except a short cul-de-sac the player would like. Give every district at least two ways out.
- Follow the land: long smooth curves along coasts and slopes, a grid where it is flat. No wobbles, kinks or sharp angles.
- Grades: highways up to about 4%, ramps and arterials 5 to 6%, local streets 10%.

## Highways and interchanges
A network, or any highway with a junction on it, goes through build_network in one call: name the places, say which joins which, and look at its picture. It chooses the interchanges and works out bends, heights and ramps.
When you build piece by piece instead, keep this order, because a road between two ends that both stand already often fits nowhere:
1. The through highway first (build_highway), with interchanges_at for every junction that comes on it.
2. Then the interchanges on it (place_interchange), which makes one to measure for the highway and the land.
3. Then the next highway, from an interchange's open ends outward to a place that is still free, and its own interchanges after that.
- Never join two interchanges that both stand already and are less than about 1.2 km apart: put the second one on the highway after it is built.
- Highways bend at 350 m or more on open stretches, and down to about 250 m close to an interchange.
- Leave room between interchanges: about 500 m from an on-ramp to the next off-ramp, never less than 250 m.
- Interchanges between highways are big: 400 to 700 m across made to measure, and the game's own stack is about 1250 m.
- Ramps that cross each other do so on a bridge, never at a shared node.
- A bridge needs its deck 9 to 10 m above the road below, measured where they cross and counted from that road, which may be raised itself. The game refuses about 8 m with NotEnoughClearance. Climbing 10 m at 5% takes 200 m, so start early. After a refusal, raise the crossing point by 2 m or more instead of trying small steps.
- A ramp that you build by hand gets its own lane: make the highway one lane wider for a segment or two, and let the ramp leave or join where it goes back to one lane less.

## Blocks and zoning
- Zones reach 48 m from a road. Parallel streets more than 96 m plus the road's width apart leave unused land in the middle; closer than that, lots get shallow.
- Highways have no zoning. Leave a strip of trees between them and homes, because traffic is noisy.
- Zone what get_city shows demand for. An empty city shows full demand for everything, so start with mostly low-density homes, add jobs in step with them, and zone high density in the centre once people have moved in and still ask for it.
- Put shops along collectors and in the centre, offices between homes and industry, and the best waterfront to homes or parks.

## Industry, power and water
- Keep industry, landfill and coal or gas power a few hundred metres from homes, with their own road to the highway so that trucks stay out of neighbourhoods.
- Wind carries air pollution. get_city says where it blows to, get_terrain the same for one place. Put big polluters on that side of the homes, never on the side it comes from.
- Ground pollution gets into groundwater, and pumps take in polluted water. Put pumps on clean ground or upstream, and sewage outlets downstream, away from them.
- A new district needs a road link to the highway, power, water and sewage before it can work. If your plan leaves one out, say so.

## Services
- Services reach homes along the roads. Put schools, clinics, fire and police on collectors near the middle of the homes they serve.
- Upkeep starts at once. In a new city, build the small versions first and add more as people move in.
