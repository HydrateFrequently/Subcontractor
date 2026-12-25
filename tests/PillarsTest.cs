using System; using System.Collections.Generic; using System.Linq; using Unity.Mathematics; using Colossal.Mathematics; using CityMcp;
// Where a road over others gets its nodes, so that no pillar stands on a road below (R's run on 2026-12-24).
static class P { static int bad; static void Ok(string n, bool c, object x=null) { Console.WriteLine((c?"ok   ":"FAIL ")+n+" "+x); if(!c) bad++; }
 const float Pillar=2.5f, Span=76f, Most=79f, Short=8f;
 static Fit.Road R(float2 a, float2 b, float w, string id) => new Fit.Road { curve=new Bezier4x3(new float3(a.x,0,a.y),new float3(math.lerp(a,b,1/3f).x,0,math.lerp(a,b,1/3f).y),new float3(math.lerp(a,b,2/3f).x,0,math.lerp(a,b,2/3f).y),new float3(b.x,0,b.y)), width=w, name="Highway", id=id };
 static Layout.Route Line(params float2[] p) => new Layout.Route(p, null, null, 300f);
 // The nearest that a pillar under a node comes to the edge of a road: should be at least kMargin.
 static float Room(Layout.Route route, float[] along, IList<Fit.Road> roads, float side) {
  float worst=float.MaxValue; foreach (var s in along) { if (s<=0.01f||s>=route.Length-0.01f) continue; float2 d; var c=route.At(s,out d);
   foreach (var o in side>0?new[]{-side,side}:new[]{0f}) { var p=c+Layout.Right(d)*o; foreach (var r in roads) { float t; worst=math.min(worst,MathUtils.Distance(r.curve.xz,p,out t)-r.width/2f-Pillar); } } }
  return worst; }
 static float Longest(float[] a) { float m=0; for (int i=0;i+1<a.Length;i++) m=math.max(m,a[i+1]-a[i]); return m; }
 static float[] Do(Layout.Route route, List<Fit.Road> roads, float side, out Pillars.Zone failed, out List<Pillars.Zone> crossed, bool middle=false) {
  var zones=Pillars.Zones(route,roads,side,Pillar); return Pillars.Place(route.Nodes(Most),route.Length,zones,Most,Span,Short,out failed,out crossed,middle); }
 static int Main() {
  Pillars.Zone f; List<Pillars.Zone> x;
  // At right angles over one carriageway 16 m wide.
  var line=Line(new float2(0,0),new float2(0,600)); var roads=new List<Fit.Road>{ R(new float2(-300,300),new float2(300,300),16,"1") };
  var usual=line.Nodes(Most); Ok("evenly spaced nodes do put a pillar on the road below", Room(line,usual,roads,0)<Pillars.kMargin-0.01f, Room(line,usual,roads,0));
  var a=Do(line,roads,0,out f,out x); Ok("right angle: every pillar clear of the road", a!=null&&Room(line,a,roads,0)>=Pillars.kMargin-0.3f, a==null?f?.what:Room(line,a,roads,0).ToString("0.0"));
  Ok("right angle: spans within the game's limit", a!=null&&Longest(a)<=Most+0.01f, a==null?"":Longest(a).ToString("0"));
  Ok("right angle: one crossing told", x.Count==1&&Pillars.Told(line,a,x)[0].length<=Span&&Pillars.Told(line,a,x)[0].length>=23f, x.Count==0?"":Pillars.Told(line,a,x)[0].length.ToString("0"));
  Ok("right angle: the ends stay", a[0]==0f&&Math.Abs(a[a.Length-1]-line.Length)<0.01f);
  // Shallow: at 10 degrees the road is under the line for far longer than a bridge piece reaches.
  float2 dir=new float2(math.sin(math.radians(10f)),math.cos(math.radians(10f)));
  var shallow=new List<Fit.Road>{ R(new float2(0,300)-dir*400,new float2(0,300)+dir*400,16,"2") };
  roads=shallow;
  a=Do(line,roads,0,out f,out x); Ok("shallow (10 degrees): refused with the place", a==null&&f!=null&&f.to-f.from>Span&&math.distance(f.at,new float2(0,300))<120f, f==null?"none":$"{f.to-f.from:0} m at {f.at.x:0},{f.at.y:0}");
  dir=new float2(math.cos(math.radians(30f)),math.sin(math.radians(30f)));
  roads=new List<Fit.Road>{ R(new float2(0,300)-dir*400,new float2(0,300)+dir*400,16,"3") };
  a=Do(line,roads,0,out f,out x); Ok("30 degrees: built, pillars clear", a!=null&&Room(line,a,roads,0)>=Pillars.kMargin-0.3f&&Longest(a)<=Most+0.01f, a==null?f.what:Room(line,a,roads,0).ToString("0.0"));
  // Curved: a quarter circle over a road.
  var arc=Line(Enumerable.Range(0,10).Select(i=>{ float t=i/9f*math.PI/2f; return new float2(400-400*math.cos(t),400*math.sin(t)); }).ToArray());
  roads=new List<Fit.Road>{ R(new float2(-100,250),new float2(500,250),16,"4"), R(new float2(250,-100),new float2(250,500),12,"5") };
  a=Do(arc,roads,0,out f,out x); Ok("curved over two roads: pillars clear", a!=null&&Room(arc,a,roads,0)>=Pillars.kMargin-0.3f&&Longest(a)<=Most+0.01f&&x.Count==2, a==null?f.what:$"{Room(arc,a,roads,0):0.0} m, {x.Count} crossings");
  // Over the two carriageways of a highway: a pillar between them where there is room.
  roads=new List<Fit.Road>{ R(new float2(-300,290),new float2(300,290),8,"6"), R(new float2(-300,310),new float2(300,310),8,"7") };
  a=Do(line,roads,0,out f,out x); Ok("wide gap between carriageways: a pillar in it", a!=null&&a.Any(s=>Math.Abs(s-300f)<1f)&&Room(line,a,roads,0)>=Pillars.kMargin-0.3f, a==null?f.what:string.Join(",",a.Select(s=>s.ToString("0"))));
  roads=new List<Fit.Road>{ R(new float2(-300,295),new float2(300,295),8,"8"), R(new float2(-300,305),new float2(300,305),8,"9") };
  a=Do(line,roads,0,out f,out x); Ok("narrow gap: one span over both", a!=null&&!a.Any(s=>s>288f&&s<312f)&&Room(line,a,roads,0)>=Pillars.kMargin-0.3f&&x.Count==1, a==null?f.what:string.Join(",",a.Select(s=>s.ToString("0"))));
  // A road of two carriageways itself (12 m to each side of the middle) over one road.
  roads=new List<Fit.Road>{ R(new float2(-300,300),new float2(300,300),16,"10") };
  a=Do(line,roads,12f,out f,out x); Ok("two carriageways over a road: both rows of pillars clear", a!=null&&Room(line,a,roads,12f)>=Pillars.kMargin-0.3f, a==null?f.what:Room(line,a,roads,12f).ToString("0.0"));
  // Stacked: a highway on the ground and an earlier elevated ramp beside it, crossed one after the other.
  roads=new List<Fit.Road>{ R(new float2(-300,300),new float2(300,300),16,"11"), R(new float2(-300,250),new float2(300,380),8,"12") };
  a=Do(line,roads,0,out f,out x); Ok("stacked: the highway and an earlier ramp, pillars clear of both", a!=null&&Room(line,a,roads,0)>=Pillars.kMargin-0.3f&&Longest(a)<=Most+0.01f, a==null?f.what:$"{Room(line,a,roads,0):0.0} m, {x.Count} crossings");
  // A long run beside a road at the end of the line is where it joins, not a crossing.
  roads=new List<Fit.Road>{ R(new float2(4,450),new float2(4,700),16,"13") };
  a=Do(line,roads,0,out f,out x); Ok("beside the road it joins at its end: not refused", a!=null, f?.what);
  // Pillars in the middle of each piece: a node in the middle of the crossing instead.
  roads=new List<Fit.Road>{ R(new float2(-300,300),new float2(300,300),16,"14") };
  a=Do(line,roads,0,out f,out x,true); bool mids=a!=null; if (a!=null) for (int i=0;i+1<a.Length;i++) { float m=(a[i]+a[i+1])/2f; if (Math.Abs(m-300f)<12f) mids=false; }
  Ok("middle pillars: a node over the road, the middles clear", mids&&a.Any(s=>Math.Abs(s-300f)<1f), a==null?f?.what:string.Join(",",a.Select(s=>s.ToString("0"))));
  // The island of R's run (job 21:32): every ramp that build_highway reported, over the highway and the ramps built before it.
  Func<float[][],float,float,List<Fit.Road>> roadsOf=(pts,off,w)=>{ var r=new List<Fit.Road>(); for (int i=0;i+1<pts.Length;i++) { var a0=new float2(pts[i][0],pts[i][1]); var b0=new float2(pts[i+1][0],pts[i+1][1]); var n=Layout.Right(math.normalizesafe(b0-a0))*off; r.Add(R(a0+n,b0+n,w,"line")); } return r; };
  foreach (var kv in Island.Lines) {
   if (kv.Key==55) continue;
   var pts=kv.Value.Select(q=>new float2(q[0],q[1])).ToList(); var route=new Layout.Route(pts,null,null,50f);
   // What stood when it was built, from the log: 288 was bulldozed at 21:37:31, 298 undone at 21:41:02 and built again as 566.
   var stood=new Dictionary<int,int[]>{ {98,new[]{55}}, {208,new[]{55,98}}, {288,new[]{55,98,208}}, {298,new[]{55,98,208}}, {517,new[]{55,98,208}}, {566,new[]{55,98,208,517}} };
   var below=new List<Fit.Road>(); foreach (var o in Island.Lines) { if (o.Key==kv.Key||!stood[kv.Key].Contains(o.Key)) continue; if (o.Key==55) { below.AddRange(roadsOf(o.Value,-12f,12f)); below.AddRange(roadsOf(o.Value,12f,12f)); } else below.AddRange(roadsOf(o.Value,0f,8f)); }
   // Near its own ends it joins roads, on the ground: those places do not count.
   float2 e0=pts[0], e1=pts[pts.Count-1]; var far=below.Where(r=>math.distance(r.curve.a.xz,e0)>60f&&math.distance(r.curve.d.xz,e0)>60f&&math.distance(r.curve.a.xz,e1)>60f&&math.distance(r.curve.d.xz,e1)>60f).ToList();
   Func<float[],float> room=al=>Room(route,al.Where(u=>u>40f&&u<route.Length-40f).ToArray(),far,0);
   var even=route.Nodes(Most); var got=Pillars.Place(even,route.Length,Pillars.Zones(route,far,0,Pillar),Most,Span,Short,out f,out x);
   Ok($"island ramp {kv.Key}: no pillar on a road below (evenly spaced: {room(even):0.0} m)", got!=null&&room(got)>=Pillars.kMargin-0.3f&&Longest(got)<=Most+0.01f, got==null?"refused: "+f.what+" "+(f.to-f.from).ToString("0")+" m":$"{room(got):0.0} m clear, {x.Count} crossings, longest piece {Longest(got):0} m");
  }
  Console.WriteLine(bad==0?"all ok":bad+" failed"); return bad; } }
