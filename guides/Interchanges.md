# Interchanges

Use this when the player leaves the choice open. Where it differs from the city planning guide, this file counts.

New highways with junctions go through build_network in one call, which also makes the interchanges. On a highway that stands already, use place_interchange and let it choose the type. Both make them to measure for the place with the Instachange mod, also slanted and on bends, and take a ready-made one only where that finds none. Name a type only when the player asks for one. The tables are for deciding what should meet where, and for interchanges that you build by hand.
solve_interchange does the same with every size and angle open to you: use it for two new highways that cross, or when the player asks for a certain size, angle or look. With existing_road it takes the place of a crossing that is there already, and with star that of a junction.

## Rules
- Avoid weaving. It happens when traffic joining a road and traffic leaving it must cross lanes over a short stretch, usually an on-ramp followed closely by an off-ramp. Prefer types without it.
- Along each side of a highway, the exit comes before the entry. Aim for 500 m from an on-ramp to the next off-ramp, and never go below 250 m. If there is no room, let one ramp cross the other on a bridge, or leave one out.
- Roads that cross a highway go over or under it, never through it at the same level. Not every crossing needs ramps: a plain bridge is often enough.
- No signals, stops or crossings on a highway or where two highways meet. A junction is fine only where ramps meet the smaller road.
- Every direction should be possible, unless the player wants less. If a movement is missing, say so.
- Ramps leave and join on the outer side, not in the fast lane.

## Highway meets a smaller road
| Type | Choose it when | Drawback |
|---|---|---|
| Diamond | Default by hand for light to normal traffic. Cheap, one bridge | Jams when busy |
| SPUI | Busy road, little space. All ramps meet at one junction | Wider, dearer bridge |
| Dumbbell, teardrop | Light traffic, no signals wanted | Longer ramps, jams when busy |
| Partial cloverleaf | One left turn is much busier, or a river or building blocks a corner | More land |

With a partial cloverleaf, never put two loops one after the other on the same side of the highway.

## A highway ends at another highway
| Type | Choose it when | Drawback |
|---|---|---|
| Trumpet | Default. Little bridge work, no weaving | One slow loop: give it to the quieter turn |
| Directional T or Y | Heavy traffic in all directions | More bridges, more money |

## Two highways cross
| Type | Choose it when | Drawback |
|---|---|---|
| Stack | Heavy traffic, limited land | Very expensive, up to four levels |
| Turbine | Heavy traffic, plenty of land. Cheaper than a stack | Many short bridges |
| Loops and flyovers mixed | Only some turns are busy: flyovers for those, loops for the rest | Never two loops in a row |
| Cloverleaf | Only if the player asks for it, or nothing else fits or is affordable. Say that it weaves | Weaves between its loops, takes much land |

## Sizes when you build by hand
Starting values. Give curves more room where there is space.

| Speed | Used for | Smallest curve radius |
|---|---|---|
| 100 km/h | Highway | 600 m, at least 350 m; about 250 m close to an interchange |
| 80 km/h | Fast ramp | 350 m |
| 60 km/h | Tight ramp | 190 m |
| 50 km/h | Roomy loop | 135 m |
| 35 km/h | Tight loop | 65 m |

- Go from straight to tight in steps: put a wider curve before and after the tightest part.
- Keep slopes at about 6% or less. To rise 9 m, a ramp then needs about 150 m.
- No trees in the median or close to the inside of a curve.

## Ramps on a highway, by hand
Give every ramp its own lane. Ready-made interchanges have their ramps already.
- Exit: make the last segment or two before it one lane wider (replace_road with the next wider highway type), at least about 110 m. The ramp leaves at the node where the highway goes back to its old width.
- Entry, the same in reverse: the ramp joins at the node where the wider part begins, and the extra lane ends a segment or two further on.
- End the extra lane of an entry before that of the next exit begins, or traffic weaves between them.
- No very shallow angle between ramp and highway: the game draws such a join badly. Let the ramp turn away clearly, in a smooth curve. Only when a build's answer says anarchy is on may it join flatter; you cannot switch Anarchy on yourself.

## How to build one
For when build_network, place_interchange and solve_interchange find none that fits. The through highway is built before its interchange, never the other way round.
1. Decide which roads meet and which turns are busy, then pick the type above.
2. Look through the stamps (search_prefabs, category stamp) and compare sizes. The game has no ready-made turbine or diamond, only what the player downloaded. For two crossing highways without weaving it has just the stack, about 1250 m across. Take the smallest that suits the traffic and the highway's lanes.
3. Check that the space is free and fairly flat, place it, and read its open ends before you connect anything.
4. Run the other road from the interchange's open ends outward, so that it flows on without a kink.
5. Build by hand only when none of these tools finds one that fits.
6. Check at the end: every ramp joined, each one running the right way, no weaving, no dead ends.
