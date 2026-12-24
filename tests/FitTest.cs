using System; using System.Collections.Generic; using System.Linq; using Unity.Mathematics; using Colossal.Mathematics; using CityMcp;
// The road calculator: whether a road fits between two places, and the one solution when it does not.
static class F { static int bad; static void Ok(string n, bool c, object x=null) { Console.WriteLine((c?"ok   ":"FAIL ")+n+" "+x); if(!c) bad++; }
 static Fit.Land Flat(float h=100f) => new Fit.Land { ground=_=>h, water=_=>null };
 static Fit.Ask Q(float2 a,float2 da,float ya,float2 b,float2 db,float yb,float slope=0.04f) => new Fit.Ask { points=new List<float2>{a,b}, first=da, last=db, ya=ya, yb=yb, slope=slope, floor=350f, reach=16f, above=5f, below=-1f };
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
  // Impossible in every way.
  l=Flat(); l.water=q=>q.y>300&&q.y<1200?300f:(float?)null; p=Solve(l,Q(new float2(0,0),N,100,new float2(0,1500),N,100),true,true,out k); Ok("when nothing realistic fits it says so", p==null, k);
  var w=System.Diagnostics.Stopwatch.StartNew(); l=Flat(); for (int i=0;i<300;i++) l.roads.Add(R(new float3(i*13%900-450,100,i*31%1500),new float3(i*13%900-400,100,i*31%1500+40))); a=Q(new float2(0,0),N,100,new float2(0,1500),N,100); for (int i=0;i<20;i++) Fit.Try(l,a,out m); Console.WriteLine("     one try among 300 roads: "+w.ElapsedMilliseconds/20f+" ms"); w.Restart(); for (int i=0;i<20;i++) new Layout.Route(a.points,a.first,a.last,350f,a.later); Console.WriteLine("     of that the line: "+w.ElapsedMilliseconds/20f+" ms");
  Console.WriteLine(bad==0?"all ok":bad+" bad"); return bad==0?0:1; } }
