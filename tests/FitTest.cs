using System; using System.Collections.Generic; using System.Linq; using Unity.Mathematics; using Colossal.Mathematics; using CityMcp;
// The road calculator: whether a road fits between two places, and the one solution when it does not.
static class F { static int bad; static void Ok(string n, bool c, object x=null) { Console.WriteLine((c?"ok   ":"FAIL ")+n+" "+x); if(!c) bad++; }
 static Fit.Land Flat(float h=100f) => new Fit.Land { ground=_=>h, water=_=>null };
 static Fit.Ask Q(float2 a,float2 da,float ya,float2 b,float2 db,float? yb,float slope=0.04f) => new Fit.Ask { points=new List<float2>{a,b}, first=da, last=db, ya=ya, yb=yb, slope=slope, floor=350f, reach=16f, above=5f, below=-1f };
 static Fit.Road R(float3 a,float3 b,float w=20f) => new Fit.Road { curve=new Bezier4x3(a,math.lerp(a,b,1/3f),math.lerp(a,b,2/3f),b), body=new Bounds1(-1f,5f), width=w, name="road", id="1:1" };
 static Fit.Plan Solve(Fit.Land l,Fit.Ask a,bool ma,bool mb,out int tries) { tries=0; foreach (var o in Fit.Others(l,a,Fit.kSteep,ma,mb)) { tries++; Fit.Miss m; var p=Fit.Try(l,o,out m); if (p!=null) return p; } return null; }
 static bool Sound(Fit.Plan p) { for (int i=0;i+1<p.along.Length;i++) if (Math.Abs(p.y[i+1]-p.y[i])/(p.along[i+1]-p.along[i])>p.ask.slope+0.001f) return false; return p.route.radius>=p.ask.floor && p.crossings.All(c=>c.spare>=0.5f); }
 static int Main() { Fit.Miss m; int k; float2 N=new float2(0,1), E=new float2(1,0);
  var l=Flat(); var p=Fit.Try(l,Q(new float2(0,0),N,100,new float2(0,1500),N,100),out m); Ok("straight on over flat land fits", p!=null&&Sound(p)&&p.crossings.Count==0&&p.highest<0.1f, m?.text);
  // The end of an interchange: its own road goes on behind the end, and its ramps lie beside that.
  l.roads.Add(R(new float3(0,100,-300),new float3(0,100,0))); l.roads.Add(R(new float3(12,100,-200),new float3(12,100,0)));
  p=Fit.Try(l,Q(new float2(0,0),N,100,new float2(0,1500),N,100),out m); Ok("the interchange's own road at the joint is not a road to cross (3 refusals in R's second run)", p!=null&&p.crossings.Count==0, m?.text);
  l.roads.Add(R(new float3(0,100,1500),new float3(0,100,1800))); p=Fit.Try(l,Q(new float2(0,0),N,100,new float2(0,1500),N,100),out m); Ok("nor at the other end", p!=null&&p.crossings.Count==0, m?.text);
  l=Flat(); l.roads.Add(R(new float3(-300,100,700),new float3(300,100,700))); p=Fit.Try(l,Q(new float2(0,0),N,100,new float2(0,1500),N,100),out m); Ok("a road in the middle is crossed on a bridge, with the spare height", p!=null&&Sound(p)&&p.crossings.Count==1&&p.crossings[0].over&&p.crossings[0].spare>=0.9f, m?.text??p.crossings[0].spare.ToString());
  l=Flat(); l.roads.Add(R(new float3(-300,112,700),new float3(300,112,700))); p=Fit.Try(l,Q(new float2(0,0),N,100,new float2(0,1500),N,100),out m); Ok("it goes under a high bridge", p!=null&&p.crossings.Count==1&&!p.crossings[0].over, m?.text);
  // Too steep: a road to cross just after the end.
  l=Flat(); l.roads.Add(R(new float3(-3000,100,110),new float3(3000,100,110))); var a=Q(new float2(0,0),N,100,new float2(0,1500),N,100); p=Fit.Try(l,a,out m); Ok("a road too near the end: too steep is said", p==null&&m.kind=="steep"&&m.by>1f, m?.text);
  p=Solve(l,a,true,true,out k); Ok("and one solution fits: a little steeper or the end moved", p!=null&&Sound(p), p?.ask.change+", tries "+k);
  // R's second run: from the end at -440,-96 going north to 6,330 going east. Bends of 265 to 314 m were refused.
  l=Flat(); a=Q(new float2(-440,-36),N,102.7f,new float2(6,330),E,110); p=Fit.Try(l,a,out m); Ok("R's second run: the highway between the two interchanges fits where they first stood", p!=null&&Sound(p)&&p.route.radius>=350, m?.text??p.route.radius.ToString());
  p=Fit.Try(l,Q(new float2(-440,-96),N,102.7f,new float2(16,260),E,110),out m); Ok("and before they were moved too", p!=null&&Sound(p), m?.text??p.route.radius.ToString());
  a=Q(new float2(-440,30),N,102.7f,new float2(6,330),E,110); p=Fit.Try(l,a,out m); Ok("66 m nearer the bend is too tight", p==null&&m.kind=="bend", m?.text);
  p=Solve(l,a,true,true,out k); Ok("one solution: how far an interchange has to move", p!=null&&Sound(p)&&p.ask.Moved&&math.length(p.ask.movedA+p.ask.movedB)<=150f, p?.ask.change+", radius "+p?.route.radius+", tries "+k);
  if (p!=null) { var o=Fit.Others(l,a,Fit.kSteep,true,true).Where(x=>x.cost<p.ask.cost-0.01f).Count(x=>Fit.Try(l,x,out Fit.Miss _)!=null); Ok("nothing that differs less fits", o==0, o); }
  p=Solve(l,a,false,false,out k); Ok("with nothing allowed to move it does not invent a road", p==null||Sound(p)&&!p.ask.Moved, (p?.ask.change??"none")+", tries "+k);
  p=Solve(l,a,false,true,out k); Ok("only the end that may move moves", p!=null&&p.ask.Moved&&math.all(p.ask.movedA==0f), p?.ask.change);
  // A mountain that falls away faster than a road may: no bridge of 90 m unless it is asked for.
  l=Flat(); l.ground=q=>q.y<600?200:q.y<900?200-(q.y-600)*0.4f:80; a=new Fit.Ask { points=new List<float2>{new float2(0,0),new float2(0,2600)}, slope=0.04f, floor=350f, reach=16f, above=5f, below=-1f };
  p=Fit.Try(l,a,out m); Ok("a very high bridge is refused, with the place and the height", p==null&&m.kind=="high"&&m.by>40f, m?.text);
  a.tall=150f; p=Fit.Try(l,a,out m); Ok("and built when a high bridge is asked for", p!=null&&p.highest>80f&&Sound(p), m?.text??p.highest.ToString());
  l=Flat(); p=Fit.Try(l,Q(new float2(0,0),N,170,new float2(0,2600),N,100),out m); Ok("an open end that is 70 m up itself is not refused for its height", p!=null&&Sound(p), m?.text);
  // Buildings.
  Func<float2,bool,Fit.House> H=(q,placed)=>new Fit.House { at=q, front=N, half=new float2(16,16), bottom=100, top=130, placed=placed, name="House", id="2:2" };
  l=Flat(); l.houses.Add(H(new float2(5,600),false)); l.houses.Add(H(new float2(-20,900),false)); l.houses.Add(H(new float2(200,900),false)); a=Q(new float2(0,0),N,100,new float2(0,1500),N,100); p=Fit.Try(l,a,out m); Ok("zoned buildings are built over and counted, those beside it stay", p!=null&&p.gone.Count==2, m?.text??p.gone.Count.ToString());
  l.houses.Add(H(new float2(0,750),true)); p=Fit.Try(l,a,out m); Ok("a placed building stays and is named", p==null&&m.kind=="building"&&m.text.Contains("2:2"), m?.text);
  p=Solve(l,a,true,true,out k); Ok("the solution goes round it", p!=null&&Sound(p)&&!p.ask.Moved, p?.ask.change+", tries "+k);
  l=Flat(); l.houses.Add(H(new float2(0,750),true)); l.houses[0].top=92; l.houses[0].bottom=80; p=Fit.Try(l,a,out m); Ok("it passes over a building far below", p!=null, m?.text);
  // Water beside a fixed end: a low end at the shore is no reason to refuse.
  l=Flat(); l.water=q=>q.y>20&&q.y<500?97f:(float?)null; l.ground=q=>q.y>20&&q.y<500?80f:100f; p=Fit.Try(l,Q(new float2(0,0),N,100,new float2(0,1500),N,100),out m); Ok("an end at the shore: the bridge starts low and rises", p!=null&&Sound(p)&&p.At(260)>=103.9f, m?.text??p.At(260).ToString());
  // A ramp: tighter and steeper, one carriageway.
  l=Flat(); a=Q(new float2(0,0),N,100,new float2(400,400),E,108,0.06f); a.floor=135; a.reach=5; p=Fit.Try(l,a,out m); Ok("a ramp between two ends", p!=null&&Sound(p)&&p.route.radius>300, m?.text??p.route.radius.ToString());
  // A chosen line: no question of bends or of the points, only heights.
  l=Flat(); a=Q(new float2(0,0),N,100,new float2(300,300),E,100); p=Fit.Try(l,a,out m); bool tight=p==null; a.given=new Layout.Route(new[]{new float2(0,0),new float2(0,300),new float2(300,300)},N,E,200f); p=Fit.Try(l,a,out m); Ok("a chosen line is taken as it is, only its heights are worked out", tight&&p!=null&&p.route==a.given, m?.text); Ok("and its other ways are only steeper", Fit.Others(l,a,0.06f,true,true).All(x=>x.given==a.given&&!x.Moved));
  // Level where an interchange stands or comes.
  Func<Fit.Plan,float,float,float> most=(pl,from,to)=>{ float v=0; for (int i=0;i+1<pl.along.Length;i++) if (pl.along[i]<to-1&&pl.along[i+1]>from+1) v=Math.Max(v,Math.Abs(pl.y[i+1]-pl.y[i])/(pl.along[i+1]-pl.along[i])); return v; };
  l=Flat(); l.ground=q=>100+q.y*0.035f; a=new Fit.Ask{points=new List<float2>{new float2(0,0),new float2(0,3000)},slope=0.06f,floor=350,reach=16,above=5,below=-1}; p=Fit.Try(l,a,out m); bool climbs=p!=null&&most(p,1200,1800)>0.03f; a.flats=new List<Flat>{new Flat{at=new float2(20,1500),half=300,slope=0.01f}}; p=Fit.Try(l,a,out m); Ok("nearly level at an interchange on a slope", climbs&&p!=null&&Sound(p)&&most(p,1200,1800)<=0.0101f, m?.text??most(p,1200,1800).ToString());
  a.flats=null; a.later.Add(new float2(0,1500)); p=Fit.Try(l,a,out m); Ok("and where one comes later", p!=null&&!p.notLevel&&Fit.NotLevel(p)==null&&most(p,1150,1850)<=0.0201f, m?.text??most(p,1150,1850).ToString());
  l.ground=q=>100+q.y*0.035f; a=Q(new float2(0,0),N,100,new float2(0,1100),N,141,0.04f); a.later.Add(new float2(0,550)); p=Fit.Try(l,a,out m); Ok("but it is not refused for one that only comes later", p!=null&&p.notLevel&&Sound(p), m?.text); var told=p==null?null:Fit.NotLevel(p); Ok("and says how steep it is there", told!=null&&told.Count==1&&told[0].StartsWith("0,550: up to ")&&told[0].Contains("% steep"), told?[0]);
  // Tight bends only beside an interchange.
  l=Flat(); a=Q(new float2(-440,30),N,102.7f,new float2(6,330),E,110); a.compact=new List<Near>{new Near{at=new float2(-440,330),reach=400,floor=250}}; p=Fit.Try(l,a,out m); Ok("a tighter bend is fine beside an interchange", p!=null&&p.route.radius<350&&p.route.radius>=250, m?.text??p.route.radius.ToString());
  a.compact[0]=new Near{at=new float2(2000,2000),reach=400,floor=250}; p=Fit.Try(l,a,out m); Ok("and not far from it", p==null&&m.kind=="bend", m?.text); a.compact[0]=new Near{at=new float2(-440,330),reach=400,floor=340}; p=Fit.Try(l,a,out m); Ok("nor tighter than allowed there", p==null&&m.kind=="bend"&&m.by>10, m?.text);
  // Planned roads.
  Func<float3,float3,Fit.Road> Plan=(x,y)=>{ var o=R(x,y); o.planned=true; o.owner="A"; return o; };
  l=Flat(); l.roads.Add(Plan(new float3(-300,100,700),new float3(300,100,700))); a=Q(new float2(0,0),N,100,new float2(0,1500),N,100); p=Fit.Try(l,a,out m); Ok("a planned road is crossed like one that stands", p!=null&&Sound(p)&&p.crossings.Count==1, m?.text); a.owner="A"; p=Fit.Try(l,a,out m); Ok("its own pieces are not", p!=null&&p.crossings.Count==0, m?.text); a.owner=null;
  l=Flat(); l.roads.Add(Plan(new float3(0,100,0),new float3(40,100,300))); p=Fit.Try(l,a,out m); Ok("two planned roads part from the same place", p!=null&&p.crossings.Count==0, m?.text); l.roads[0]=Plan(new float3(-40,100,1200),new float3(0,100,1500)); p=Fit.Try(l,a,out m); Ok("and come together at the same place", p!=null&&p.crossings.Count==0, m?.text); l.roads[0]=Plan(new float3(0,100,0),new float3(40,100,300)); l.roads[0].planned=false; p=Fit.Try(l,a,out m); Ok("which one that stands may not", p==null||p.crossings.Count==1, m?.text);
  l=Flat(); l.roads.Add(new Fit.Road{curve=new Bezier4x3(new float3(0,100,0),new float3(300,100,200),new float3(300,100,600),new float3(-200,100,800)),body=new Bounds1(-1,5),width=20,planned=true,name="road",id="1:1"}); p=Fit.Try(l,a,out m); Ok("but where they meet again they cross", p!=null&&p.crossings.Count==1&&p.crossings[0].at.y>300, m?.text);
  // The grade goes on.
  l=Flat(); a=Q(new float2(0,0),N,100,new float2(0,1500),N,100); a.gradeA=-0.03f; p=Fit.Try(l,a,out m); Ok("it goes on from the grade of the old road", p!=null&&!p.sharp&&p.y[1]<99f, p?.y[1]); a.gradeA=0.15f; p=Fit.Try(l,a,out m); Ok("a kink at the joint is better than no road, and is said", p!=null&&p.sharp, m?.text);
  // Bends laid exactly between two ends.
  { int made=0,off=0,few=0; var rnd=new System.Random(4); for (int i=0;i<400;i++) { Func<float2> dir=()=>{ double t=rnd.NextDouble()*6.283; return new float2((float)Math.Sin(t),(float)Math.Cos(t)); }; var d0=dir(); var d1=dir(); var to=dir()*(900+(float)rnd.NextDouble()*2000); var ways=Fit.Exact(new float2(0,0),d0,to,d1,350); if (ways.Count==0) few++; foreach (var way in ways) { var q=new Layout.Route(way,d0,d1,350f); made++; float2 s0,s1; q.At(0,out s0); q.At(q.Length,out s1); if (q.radius<350||math.dot(s0,d0)<0.999f||math.dot(s1,d1)<0.999f||math.distance(q.At(q.Length,out s1),to)>0.5f) off++; } }
    Ok("exact bends: the radius asked for, both ends in place and in their direction", made>300&&off==0, off+" of "+made+" not, no line for "+few+" of 400"); }
  // A solver that skips what was refused.
  l=Flat(); a=Q(new float2(0,0),N,100,new float2(0,1500),N,100); p=Fit.Try(l,a,out m); a=a.Copy(); a.slope=0.05f; var p2=Fit.Try(l,a,out m); a=a.Copy(); a.points.Insert(1,new float2(120,750)); var p3=Fit.Try(l,a,out m); Ok("the same place and height as one that was refused is seen", Fit.Same(p,p2,new float2(5,750))&&!Fit.Same(p,p3,new float2(5,750)));
  // Impossible in every way.
  l=Flat(); l.water=q=>q.y>300&&q.y<1200?300f:(float?)null; p=Solve(l,Q(new float2(0,0),N,100,new float2(0,1500),N,100),true,true,out k); Ok("when nothing realistic fits it says so", p==null, k);
  var w=System.Diagnostics.Stopwatch.StartNew(); l=Flat(); for (int i=0;i<300;i++) l.roads.Add(R(new float3(i*13%900-450,100,i*31%1500),new float3(i*13%900-400,100,i*31%1500+40))); a=Q(new float2(0,0),N,100,new float2(0,1500),N,100); for (int i=0;i<20;i++) Fit.Try(l,a,out m); Console.WriteLine("     one try among 300 roads: "+w.ElapsedMilliseconds/20f+" ms"); w.Restart(); for (int i=0;i<20;i++) new Layout.Route(a.points,a.first,a.last,350f,a.later); Console.WriteLine("     of that the line: "+w.ElapsedMilliseconds/20f+" ms");
  // Targets and the last resort (R, 2026-12-24): a ramp aims at 6% and 135 m and goes past them only when nothing else fits, to 10% and 50 m at most.
  Func<float,Fit.Ask> ramp=dh=>{ var x=Q(new float2(0,0),N,100,new float2(0,500),N,100+dh,0.06f); x.floor=135f; x.goalSlope=0.06f; x.goalFloor=135f; x.lastSlope=0.10f; x.lastFloor=50f; x.given=new Layout.Route(x.points,N,N,135f); return x; };
  l=Flat(); a=ramp(12); p=Fit.Try(l,a,out m); Ok("targets fit: nothing changes, nothing past them", p!=null&&Fit.Past(p,"ramp")==null&&p.steepest<=0.0601f, m?.text);
  a=ramp(38); p=Fit.Try(l,a,out m); Ok("too steep for the target alone", p==null, p?.steepest);
  p=Solve(l,a,false,false,out k); var past=p==null?null:Fit.Past(p,"ramp");
  Ok("only a relaxed grade fits: it is found, within the last resort, and told", p!=null&&p.steepest<=0.1001f&&p.steepest>0.06f&&past!=null&&past[0].Contains("(target 6%)"), past==null?p?.ask.change:past[0]);
  bool gentle=true; foreach (var o in Fit.Others(l,a,Fit.kSteep,false,false)) { var q=Fit.Try(l,o,out m); if (q!=null) { gentle=o.slope<=p.ask.slope+0.0001f; break; } } Ok("  the gentlest step that fits comes first", gentle, p?.ask.slope);
  a=ramp(70); p=Solve(l,a,false,false,out k); Ok("past even the last resort: refused", p==null, p?.steepest);
  a=ramp(38); a.lastSlope=0.06f; a.lastFloor=135f; p=Solve(l,a,false,false,out k); Ok("a value the player gave is not gone past", p==null||p.steepest<=0.0601f, p?.steepest);
  // A bend: the ends point so that only a tighter bend than the target fits.
  a=Q(new float2(0,0),N,100,new float2(60,60),E,100,0.06f); a.floor=135f; a.goalSlope=0.06f; a.goalFloor=135f; a.lastSlope=0.10f; a.lastFloor=50f;
  // (On empty land a loop round keeps to the target and comes first; here only the steps past it are looked at.)
  p=Fit.Try(l,a,out m); Fit.Plan pb=null; foreach (var o in Fit.Others(l,a,Fit.kSteep,false,false).Where(o=>o.floor<135f)) { pb=Fit.Try(l,o,out Fit.Miss _); if (pb!=null) break; } past=pb==null?null:Fit.Past(pb,"ramp");
  Ok("a step past the bend target: found at 50 m or more, and told", pb!=null&&pb.route.radius>=49f&&past!=null&&past.Any(x=>x.Contains("bend")), past==null?(pb==null?m?.text:"radius "+pb.route.radius):string.Join("; ",past));
  // Tunnels (R's test on 2026-12-24: an open end 380 m under a mountain).
  Func<float2,float> ridge=q=>100f+math.max(0f,30f-math.abs(q.y-750f)*0.3f); // 30 m high, 200 m wide, across the line
  l=new Fit.Land{ground=ridge,water=_=>null}; a=Q(new float2(0,0),N,100,new float2(0,1500),N,100,0.04f); p=Fit.Try(l,a,out m);
  Ok("a narrow ridge: a short tunnel still works", p!=null&&p.tunnel>0f&&p.tunnel<300f&&p.deepest<=40.5f, p==null?m?.text:$"{p.tunnel:0} m, {p.deepest:0} m deep");
  Func<float2,float> mountain=q=>100f+math.max(0f,math.min(500f,(q.y-300f)*0.4f));
  l=new Fit.Land{ground=mountain,water=_=>null}; a=Q(new float2(0,0),N,100,new float2(0,2500),N,null,0.08f); a.yb=null; p=Fit.Try(l,a,out m);
  Ok("an open end high on a mountain: not built under it", p==null||p.y[p.y.Length-1]>=mountain(new float2(0,2500))-3.1f, p==null?m?.text:$"end {p.y[p.y.Length-1]:0}, ground {mountain(new float2(0,2500)):0}");
  Ok("  and the refusal says how much road the climb takes", p!=null||m.text.Contains("higher")&&m.text.Contains("km of road"), m?.text);
  Func<float2,float> massif=q=>100f+math.max(0f,200f-math.abs(q.y-1500f)*0.25f);
  l=new Fit.Land{ground=massif,water=_=>null}; a=Q(new float2(0,0),N,100,new float2(0,3000),N,100,0.04f); p=Fit.Try(l,a,out m);
  Ok("under a massif deeper than 40 m: refused, not dug", p==null||p.deepest<=40.5f, p==null?m?.text:$"{p.deepest:0} m deep");
  Console.WriteLine(bad==0?"all ok":bad+" bad"); return bad==0?0:1; } }
