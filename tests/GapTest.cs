using System; using System.Collections.Generic; using System.Linq; using Unity.Mathematics; using CityMcp;
static class T { static int bad; static void Ok(string n, bool c, string x="") { Console.WriteLine((c?"ok   ":"FAIL ")+n+" "+x); if(!c) bad++; }
 static float2 P(double x, double z) => new float2((float)x, (float)z);
 static float2[] Line(params float2[] p) { var o=new List<float2>(); for (int i=0;i+1<p.Length;i++) { float l=math.distance(p[i],p[i+1]); int n=Math.Max(1,(int)(l/4)); for (int k=0;k<n;k++) o.Add(math.lerp(p[i],p[i+1],k/(float)n)); } o.Add(p[p.Length-1]); return o.ToArray(); }
 static int Main() {
  // The game test of 2026-12-23, as logged: parts 3 and 5 of the selection.
  var area3 = new List<float2>{P(-420.1,-22.5),P(-701.4,-314.1),P(-365.1,-638.6),P(-83.7,-346.9)};
  var area5 = new List<float2>{P(-138.7,269.2),P(-420.1,-22.5),P(-83.7,-346.9),P(197.7,-55.2)};
  // Area 3 (built first): its street along the border, 17 to 44 m inside, with junctions where its cross streets meet it.
  var street3 = new Gaps.Road{ id="3:street", mine=false, pts=Line(P(-411.2,-54.7),P(-354.4,-116.6),P(-297.6,-178.5),P(-238.2,-243.4),P(-178.7,-308.2),P(-119.2,-373.1)) };
  // Area 5: its side streets, refused past 8 m, ended on the border.
  var s5 = new[]{ (P(-293.6,53.6),P(-399,-43.1)), (P(-236.8,-8.3),P(-338.5,-101.6)), (P(-120.5,-135.1),P(-214.1,-221)), (P(-61,-200),P(-150.9,-282.4)) };
  var roads = new List<Gaps.Road>{ street3 }; var ends = new List<Gaps.End>();
  for (int i=0;i<s5.Length;i++) { roads.Add(new Gaps.Road{ id="5:"+i, mine=true, pts=Line(s5[i].Item1,s5[i].Item2) }); ends.Add(new Gaps.End{ id="5:end"+i, road="5:"+i, at=s5[i].Item2, dir=s5[i].Item2-s5[i].Item1, mine=true }); }
  var g = Gaps.Find(area5, ends, roads);
  Ok("game test, areas 5 and 3: area 5's check finds all four streets that stop short of area 3's street", g.Count==4 && g.All(x=>x.road=="3:street" && x.dist>15 && x.dist<45), string.Join(", ", g.Select(x=>x.end+" "+x.dist.ToString("0"))));
  Ok("  and says where", Gaps.Text(g).Contains("-399,-43") && Gaps.Text(g).Contains("3:street"), Gaps.Text(g));
  var g3 = Gaps.Find(area3, ends.Select(e=>{ e.mine=false; return e; }).ToList(), roads.Select(r=>{ r.mine = r.id=="3:street"; return r; }).ToList());
  Ok("  area 3's check finds them too, from the other side of the border", g3.Count==4, g3.Count+"");
  // Joined as it should have been: the streets end on area 3's street.
  var joinedRoads = new List<Gaps.Road>{ street3 }; var joinedEnds = new List<Gaps.End>();
  var to = new[]{P(-411.2,-54.7),P(-354.4,-116.6),P(-238.2,-243.4),P(-178.7,-308.2)};
  for (int i=0;i<s5.Length;i++) joinedRoads.Add(new Gaps.Road{ id="5:"+i, mine=true, pts=Line(s5[i].Item1,to[i]) });
  Ok("  once they end on it, nothing is found", Gaps.Find(area5, joinedEnds, joinedRoads).Count==0);
  // A cul-de-sac facing open land, and a street end beside a road that runs away from it, are fine.
  var cul = new List<Gaps.End>{ new Gaps.End{ id="c", road="5:0", at=P(-100,100), dir=P(1,1), mine=true } };
  Ok("a cul-de-sac facing open land is not a gap", Gaps.Find(area5, cul, roads).Count==0);
  var side = new List<Gaps.End>{ new Gaps.End{ id="s", road="5:0", at=P(-399,-43.1), dir=P(105.4,96.7), mine=true } };
  Ok("an end pointing away from the road behind it is not a gap", Gaps.Find(area5, side, roads).Count==0);
  // Two areas built at once whose street ends face each other across the border, 30 m apart (areas 5 and 7 in the game test did not meet).
  var a7 = new List<float2>{P(142.7,560.9),P(-138.7,269.2),P(197.7,-55.2),P(479.0,236.5)};
  var e5 = new Gaps.End{ id="5:e", road="5:x", at=P(15,85), dir=P(0.7,0.7), mine=false }; var e7 = new Gaps.End{ id="7:e", road="7:x", at=P(36,106), dir=P(-0.7,-0.7), mine=true };
  var rr = new List<Gaps.Road>{ new Gaps.Road{ id="5:x", pts=Line(P(-40,30),P(15,85)) }, new Gaps.Road{ id="7:x", mine=true, pts=Line(P(36,106),P(90,160)) } };
  var g7 = Gaps.Find(a7, new List<Gaps.End>{ e5, e7 }, rr);
  Ok("two street ends facing each other across a border are found", g7.Count==2 && g7.All(x=>x.dist<31), string.Join(", ", g7.Select(x=>x.end+" "+x.dist.ToString("0"))));
  Ok("an end that only other areas built is not this area's gap", Gaps.Find(a7, new List<Gaps.End>{ e5 }, new List<Gaps.Road>{ rr[0], new Gaps.Road{ id="9:x", mine=false, pts=rr[1].pts } }).Count==0);
  // Main roads: Harborview Street stopped in the middle of a block of area 3.
  var outer = new List<float2>{P(-310.1,-1254.7),P(-982.8,-605.8),P(705.4,1144.3),P(1378.1,495.4)};
  Ok("a main road that stops inside the plan, not at a junction, is loose", Gaps.LooseMainEnd(outer, P(-450,-300), 2));
  Ok("  at a junction it is not", !Gaps.LooseMainEnd(outer, P(-450,-300), 3));
  Ok("  nor at the outer edge", !Gaps.LooseMainEnd(outer, P(-950,-600), 1));
  // The island plan: main road 2 (the outer ring) as planned, and the city with and without it. A road that goes around a ruin stays near its line.
  var ring = new[]{ new float2(-684,-452), new float2(-932,-361), new float2(-1127,-182), new float2(-1238,56), new float2(-1250,320), new float2(-1205,405), new float2(-1120,465), new float2(-1030,465), new float2(-946,440) };
  var other = new List<float2[]>{ new[]{ new float2(-645,-205), new float2(-684,-452) }, new[]{ new float2(-1003,283), new float2(-578,220) } };
  Ok("island: a main road that was never built is found missing, at its first point", Gaps.MainRoadGap(ring, other) is float2 m1 && m1.x == -932, Gaps.MainRoadGap(ring, other)+"");
  var built = new List<float2[]>(other){ ring.Select(q => q + new float2(6, 4)).ToArray() };
  Ok("  once it is there, it is not", Gaps.MainRoadGap(ring, built) == null);
  var around = ring.Select(q => q).ToArray(); around[4] = new float2(-1210, 300); // around the mill at -1263,312, about 45 m off its line
  Ok("  a road that goes around something in its way counts", Gaps.MainRoadGap(ring, new List<float2[]>(other){ around }) == null);
  var half = new List<float2[]>(other){ ring.Take(5).ToArray() };
  Ok("  half of it is not enough: the gap is where it stops", Gaps.MainRoadGap(ring, half) is float2 g5 && g5.x == -1205, Gaps.MainRoadGap(ring, half)+"");
  var endOff = new List<float2[]>(other){ ring.Select((q, i) => i == ring.Length - 1 ? new float2(-1000, 457) : q).ToArray() }; // stops about 55 m short of where it joins the crescent
  Ok("  a road that stops short of its planned end does not count", Gaps.MainRoadGap(ring, endOff) is float2 ge && ge.x == -946, Gaps.MainRoadGap(ring, endOff)+"");
  Console.WriteLine("failures: "+bad); return bad>0?1:0; } }
