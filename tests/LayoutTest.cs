using System; using System.Collections.Generic; using System.Linq; using Unity.Mathematics; using Colossal.Mathematics; using CityMcp;
// The reading and placing of ready-made interchanges, and roads through points. The interchanges are made here: the game's own cannot be read outside it.
static class L { static int bad; static void Ok(string n, bool c, object x=null) { Console.WriteLine((c?"ok   ":"FAIL ")+n+" "+x); if(!c) bad++; }
 static List<Layout.Piece> P; static float3 V(float x,float z,float y=0)=>new float3(x,y,z);
 static void Hw(params float3[] p) { for (int i=0;i+1<p.Length;i++) Add(p[i],p[i+1],true,true,3); }
 static void Add(float3 a,float3 b,bool hw,bool one,int lanes) => P.Add(new Layout.Piece{ curve=new Bezier4x3(a,math.lerp(a,b,1f/3f),math.lerp(a,b,2f/3f),b), highway=hw, oneway=one, lanes=lanes });
 static void Ramp(float3 a,float3 b,float3 via) => P.Add(new Layout.Piece{ curve=new Bezier4x3(a,via,via,b), highway=true, oneway=true, lanes=1 });
 // Highway along z. Right-hand traffic: northbound at x=+10, southbound at x=-10. The road crosses along x, 8 m up.
 static Layout Diamond() { P=new List<Layout.Piece>();
  Hw(V(10,-300),V(10,-200),V(10,200),V(10,300)); Hw(V(-10,300),V(-10,200),V(-10,-200),V(-10,-300));
  Ramp(V(10,-200),V(60,0,8),V(50,-100)); Ramp(V(60,0,8),V(10,200),V(50,100)); Ramp(V(-10,200),V(-60,0,8),V(-50,100)); Ramp(V(-60,0,8),V(-10,-200),V(-50,-100));
  Add(V(-160,0,8),V(-60,0,8),false,false,4); Add(V(-60,0,8),V(60,0,8),false,false,4); Add(V(60,0,8),V(160,0,8),false,false,4); return new Layout(P); }
 // Two highways that cross. loops: entry before exit on each carriageway (a cloverleaf). Otherwise all exits come before all entries.
 static Layout Cross(bool loops) { P=new List<Layout.Piece>(); float o=10; float2[] ds={new float2(0,1),new float2(1,0),new float2(0,-1),new float2(-1,0)};
  Func<int,float,float3> At=(k,s)=>{ var d=ds[k]; var q=d*s+Layout.Right(d)*o; return new float3(q.x,k%2*8f,q.y); };
  for (int k=0;k<4;k++) Hw(At(k,-500),At(k,-200),At(k,-60),At(k,60),At(k,200),At(k,500));
  for (int k=0;k<4;k++) { int r=(k+1)%4, l=(k+3)%4;
   Ramp(At(k,-200),At(r,200),At(k,-120)); // right turns
   if (loops) Ramp(At(k,60),At(l,-60),At(k,150)); else Ramp(At(k,-60),At(l,60),At(k,0)); }
  return new Layout(P); }
 static void Fixed() {
  // The 13 refused highways of Sonnet's run (2026-12-24): fixed ends of a Trumpet and two single-point interchanges, with the places it asked for.
  { var N=new float2(0,1); var E=new float2(1,0); var T=math.normalize(new float2(14.8f,13.5f)); var t0=new float2(870.45f,534.6f); var s0=new float2(-440,-36); var w0=new float2(6,330); var no=new float[0]; int k=0,bad350=0,bad250=0; string say="";
    Action<float2,float2,float2,float2?,float[]> go=(a,da,b,db,via)=>{ var p=new List<float2>{a}; for (int i=0;i<via.Length;i+=2) p.Add(new float2(via[i],via[i+1])); if (db!=null) p.Add(b); var near=new[]{ new Near{at=a,reach=400,floor=250}, new Near{at=b,reach=400,floor=250} }; k++;
      var q=new Layout.Route(p,da,db); var c=new Layout.Route(p,da,db,350,null,near); say+=$" {q.radius:0}"; if (!q.fits||q.radius<350||q.off>150) bad350++; if (!c.fits||c.radius<q.radius-1) bad250++; float2 d; if (math.distance(q.At(q.Length,out d),p[p.Count-1])>0.05f||db!=null&&math.dot(d,db.Value)<0.9999f) bad350++; };
    go(new float2(-431.8f,-996.3f),math.normalize(new float2(0.026f,1)),new float2(-440,-464),N,no); go(new float2(-440,-96),N,new float2(16,260),E,no); go(new float2(384,260),E,t0,T,no); go(s0,N,w0,E,new[]{-333f,233}); go(new float2(374,330),E,t0,T,no); go(s0,N,w0,E,no); go(new float2(374,330),E,t0,T,no); go(s0,N,w0,E,new[]{-391f,147,-257,281});
    go(s0,N,t0,T,no); go(s0,N,t0,T,new[]{-324f,244,-44,360,465,360}); go(s0,N,t0,T,new[]{-200f,330}); go(s0,N,t0,T,new[]{100f,380}); go(s0,N,t0,null,new[]{-393f,188,-250,320,-44,370,180,370});
    Ok("all 13 refused highways of Sonnet's run fit at 350 m", k==13&&bad350==0, say); Ok("and stay as wide where 250 m would be allowed", bad250==0, bad250); }
  // Tighter bends at compact places only.
  { var a=new float2(-440,30); var b=new float2(6,330); var N=new float2(0,1); var E=new float2(1,0); var q=new Layout.Route(new[]{a,b},N,E); Ok("66 m nearer nothing fits at 350 m, and the widest is said", !q.fits&&q.radius>300&&q.radius<350, q.radius);
    var c=new Layout.Route(new[]{a,b},N,E,350,null,new[]{ new Near{at=new float2(-200,200),reach=600,floor=250} }); Ok("a compact place there makes it fit", c.fits&&c.radius<350&&c.radius>=250, c.radius);
    c=new Layout.Route(new[]{a,b},N,E,350,null,new[]{ new Near{at=new float2(3000,200),reach=600,floor=250} }); Ok("a compact place elsewhere does not", !c.fits);
    int wrong=0,some=0,more=0; long slow=0; var rnd0=new System.Random(5); Func<double,float> R=x=>(float)((rnd0.NextDouble()*2-1)*x);
    for (int k=0;k<1500;k++) { var p=new List<float2>{ new float2(0,0) }; for (int i=k%3;i>0;i--) p.Add(new float2(R(1200),R(1200))); p.Add(new float2(R(1500),R(1500))); double w1=R(3),w2=R(3); var d1=new float2((float)Math.Sin(w1),(float)Math.Cos(w1)); var d2=new float2((float)Math.Sin(w2),(float)Math.Cos(w2));
      var near=new[]{ new Near{at=p[0],reach=500,floor=200}, new Near{at=p[p.Count-1],reach=500,floor=250} }; var sw=System.Diagnostics.Stopwatch.StartNew(); var x=new Layout.Route(p,d1,d2); var y=new Layout.Route(p,d1,d2,350,null,near); slow=Math.Max(slow,sw.ElapsedMilliseconds); if (x.fits&&!y.fits) wrong++; if (y.fits&&!x.fits) more++; if (!y.fits) continue; some++;
      // Every place on the line: no tighter than what is allowed there. The edge of a place counts within the 25 m that arcs are looked at.
      foreach (var g in y.legs) if (g.radius!=0) for (float s1=0;s1<=g.length;s1+=5) { float2 e0; var v=Dubins.At(g,s1,out e0); float need=near.Any(o=>math.distance(o.at,v)<=o.reach+13)?near.Where(o=>math.distance(o.at,v)<=o.reach+13).Min(o=>o.floor):350; if (Math.Abs(g.radius)<need-0.1f) { wrong++; break; } }
      float2 e; if (math.distance(y.At(y.Length,out e),p[p.Count-1])>0.05f||math.dot(e,d2)<0.999f) wrong++; y.At(0,out e); if (math.dot(e,d1)<0.999f) wrong++; if (Math.Abs(y.legs.Sum(g=>g.length)-y.Length)>1+y.Length*0.001f) wrong++; }
    Ok("1500 random ends: bends keep to the floor of their place, and both ends are met", wrong==0&&some>300, $"{wrong} wrong, {some} fit, {more} only with compact places, slowest {slow} ms"); }
  { var g=Dubins.Path(new float2(0,0),new float2(0,1),new float2(1500,700),new float2(0,1),350); var q=new Layout.Route(g,new[]{new float2(0,0),new float2(1500,700)}); Ok("a line from legs has the same data", q.fits&&Math.Abs(q.radius-350)<0.01f&&q.off<0.1f&&q.corners.Count==2&&q.breaks.Count==2&&Math.Abs(q.Length-g.Sum(x=>x.length))<0.5f, $"{q.radius} {q.off} {q.corners.Count} {q.breaks.Count}"); float2 e; var z=q.At(q.Length,out e); Ok("and ends where they do", math.distance(z,new float2(1500,700))<0.01f&&e.y>0.9999f);
    var ns=q.Nodes(80f); float worst=float.MaxValue; for (int i=0;i+1<ns.Length;i++) { float2 da,db; var a0=q.At(ns[i],out da); var b0=q.At(ns[i+1],out db); worst=Math.Min(worst,Layout.Radius(Layout.Join(V(a0.x,a0.y),da,V(b0.x,b0.y),db))); } Ok("its pieces keep the bend", worst>335, worst);
    q=new Layout.Route(g,new[]{new float2(0,0),new float2(1500,700)},400); Ok("too tight for the floor asked is seen", !q.fits&&q.radius<351); } }
 // The game's single-point interchange as the logs describe it: 368 m, ramps of 24 m that all meet at one place of the road above. none: lanes read as 0.
 static Layout Spui(bool none) { P=new List<Layout.Piece>(); int n=none?0:3; Action<float3,float2,float3,float2,int,float> bend=(a,u,b,v,l,w)=>P.Add(new Layout.Piece{ curve=Layout.Join(a,u,b,v), highway=true, oneway=true, lanes=l, width=w });
  foreach (int s in new[]{1,-1}) { float2 d=new float2(0,s); Func<float,float,float,float3> At=(x,z,y)=>V(x*s,z*s,y); float2 e=new float2(s,0);
   for (int i=0;i<4;i++) bend(At(12,-184+i*92,0),d,At(12,-92+i*92,0),d,n,16);
   // Off on the right, up, and round to both sides; on again from both sides.
   bend(At(12,-92,0),d,At(30,-24,8),d,none?0:1,8); bend(At(30,-24,8),d,At(54,0,8),e,none?0:1,8); bend(At(30,-24,8),d,At(6,0,8),-e,none?0:1,8);
   bend(At(54,0,8),-e,At(30,24,8),d,none?0:1,8); bend(At(6,0,8),e,At(30,24,8),d,none?0:1,8); bend(At(30,24,8),d,At(12,92,0),d,none?0:1,8); }
  foreach (var x in new[]{new[]{-154f,-54},new[]{-54f,-6},new[]{-6f,6},new[]{6f,54},new[]{54f,154}}) { Add(V(x[0],0,8),V(x[1],0,8),true,false,none?0:4); P[P.Count-1].width=20; } return new Layout(P); }
 // A roundabout over the highway, with its slip roads.
 static Layout Round(bool none) { P=new List<Layout.Piece>(); int n=none?0:3, one=none?0:1; Action<float3,float2,float3,float2,int,float> bend=(a,u,b,v,l,w)=>P.Add(new Layout.Piece{ curve=Layout.Join(a,u,b,v), highway=true, oneway=true, lanes=l, width=w });
  Func<int,float3> ring=i=>V(105*(float)Math.Cos(i*Math.PI/4),105*(float)Math.Sin(i*Math.PI/4),8); Func<int,float2> along=i=>new float2(-(float)Math.Sin(i*Math.PI/4),(float)Math.Cos(i*Math.PI/4));
  for (int i=0;i<8;i++) bend(ring(i),along(i),ring(i+1),along(i+1),one*2,12);
  foreach (int s in new[]{1,-1}) { var d=new float2(0,s); for (int i=0;i<4;i++) bend(V(12*s,(-300+i*150)*s),d,V(12*s,(-150+i*150)*s),d,n,16); int o=s>0?0:4; bend(V(12*s,-150*s),d,ring(7+o),along(7+o),one,8); bend(ring(1+o),along(1+o),V(12*s,150*s),d,one,8); }
  foreach (int s in new[]{1,-1}) Add(V(ring(0).x*s,ring(0).z,8),V(260*s,0,8),true,false,none?0:4); return new Layout(P); }
 static int Main() {
  foreach (bool none in new[]{false,true}) { string z=none?", no lanes read":""; var q=Spui(none); var way=q.Throughs(true); q.Bends(way[0],out float h,out float rr,out float st); Ok("SPUI: its highway is straight"+z,way.Count==1&&h>1e5&&st<1e-4&&Math.Abs(way[0].centre.x)<1&&q.loose.Count==0,h+" "+rr+" "+st); Ok("SPUI: its last ramp pieces do not count, no weaving"+z,rr>30&&q.Weave()==null&&q.Missing().Count==0,rr+" "+q.Missing().Count);
   q=Round(none); way=q.Throughs(true); q.Bends(way[0],out h,out rr,out st); Ok("roundabout interchange: its highway is straight"+z,way.Count==1&&h>1e5&&st<1e-4&&q.pieces.Count(p=>p.ring)==8,h+" "+rr+" "+st+" "+way.Count+" "+q.pieces.Count(p=>p.ring));
   var c0=Cross(true); foreach (var p in c0.pieces) if (none) p.lanes=0; c0.Bends(c0.Throughs(true)[0],out h,out rr,out st); Ok("cloverleaf: its highway is straight"+z,h>1e5&&rr<200,h+" "+rr);
   var pose0=new Layout.Pose(way[0],new float2(500,800),new float2(1,0),20,20); var mo=Layout.Mouths(way[0],pose0); Ok("mouths of a planned interchange: the highway's first"+z,mo.Count==4&&mo[0].pair&&math.distance(mo[0].At,new float2(800,800))<0.1f&&mo[0].dir.x>0.999f&&math.distance(mo[1].At,new float2(200,800))<0.1f&&Math.Abs(mo[0].Gap-24)<0.1f&&Math.Abs(mo[0].Y-20)<0.01f&&!mo[2].pair&&Math.Abs(mo[2].Y-28)<0.01f&&math.dot(mo[0].leave.xz-mo[0].enter.xz,Layout.Right(mo[0].dir))>0,string.Join(" ",mo.Select(m=>m.At))); }
  { P=new List<Layout.Piece>(); Hw(V(12,-300),V(12,0)); Hw(V(12,60),V(12,300)); Hw(V(-12,300),V(-12,-300)); Ok("a highway with a gap has no way through",new Layout(P).Highway(0,2,16)==null); }
  var d=Diamond(); Ok("diamond: arms", d.arms.Count==4&&d.loose.Count==0, d.arms.Count); Ok("diamond: two highway arms with two carriageways", d.arms.Count(a=>a.highway&&a.Pair&&Math.Abs(a.Gap-20)<0.1)==2);
  Ok("diamond: no weaving", d.Weave()==null); Ok("diamond: every direction", d.Missing().Count==0, d.Missing().Count);
  var t=d.Throughs(true); Ok("diamond: one way through", t.Count==1&&t[0].others.Count==2, t.Count); Ok("diamond: centre", math.length(t[0].centre)<0.5f, t[0].centre); Ok("diamond: not for a two-way highway", d.Throughs(false).Count==0);
  var c=Cross(true); Ok("cloverleaf weaves", c.Weave()!=null&&Math.Abs(c.Weave().Value-120)<1, c.Weave()); Ok("cloverleaf: every direction", c.Missing().Count==0, c.Missing().Count); Ok("cloverleaf: two ways through", c.Throughs(true).Count==2);
  var s=Cross(false); Ok("exits before entries: no weaving", s.Weave()==null, s.Weave()); Ok("exits before entries: every direction", s.Missing().Count==0, s.Missing().Count);
  P=Diamond().pieces.Where((_,i)=>i!=6).ToList(); Ok("a ramp less: missing directions", new Layout(P).Missing().Count>0);
  P=Diamond().pieces.Where((_,i)=>i>2).ToList(); Ok("one carriageway only: loose ends", new Layout(P).loose.Count>0);
  d.Bends(t[0],out float bh,out float br,out float bs); Ok("diamond: the last ramp piece before the road does not count", bh>1e5&&br>1e5, bh+" "+br); c.Bends(c.Throughs(true)[0],out bh,out br,out bs); Ok("cloverleaf: its loops are its tightest bends", bh>1e5&&br<200, bh+" "+br);
  { P=new List<Layout.Piece>(); Hw(V(10,-300),V(10,300)); Hw(V(-10,300),V(-10,-300)); for (int k=0;k<6;k++) { Func<int,float3> q=i=>V(200+30*(float)Math.Cos(i*Math.PI/3),30*(float)Math.Sin(i*Math.PI/3)); Add(q(k),q(k+1),true,true,2); } var o=new Layout(P); Ok("a ring is seen as a roundabout, a highway is not", o.pieces.Count(p=>p.ring)==6&&o.Weave()==null, o.pieces.Count(p=>p.ring)); }
  // Placing: all angles, both ways round, on a slope.
  int wrong=0; for (int k=0;k<72;k++) { double w=k*Math.PI/36+0.01; var dir=new float2((float)Math.Sin(w),(float)Math.Cos(w)); var at=new float2(1234,-987); var pose=new Layout.Pose(t[0],at,dir,512,500);
   var a=pose.At(V(t[0].a.At.x,t[0].a.At.y,t[0].a.Y)); var b=pose.At(V(t[0].b.At.x,t[0].b.At.y,t[0].b.Y));
   if (math.distance(a.xz,at+dir*300)>0.1f||Math.Abs(a.y-512)>0.01||math.distance(b.xz,at-dir*300)>0.1f||Math.Abs(b.y-500)>0.01) wrong++;
   if (math.dot(pose.Dir(t[0].a.Dir),dir)<0.999f) wrong++;
   var side=math.dot(pose.At(t[0].a.leave.at).xz-pose.At(t[0].a.enter.at).xz,Layout.Right(dir)); if (side<19.9f) wrong++; // traffic keeps right after turning
   foreach (var p in d.pieces) { var q=d.Placed(p,pose); if (math.distance(q.a,pose.At(d.nodes[p.nodes.x]))>0.001f) wrong++; } }
  Ok("placed at 72 angles", wrong==0, wrong);
  // Where a ramp parts, the game's own pieces share a node by its number, but start 2 m left and 4 m right of the road before: lanes run straight on.
  { P=new List<Layout.Piece>(); Add(V(0,-100),V(0,0),true,true,3); Add(V(-2,0),V(-2,100),true,true,2); Add(V(4,0),V(4,100),true,true,1); P[0].nodes=new int2(0,1); P[1].nodes=new int2(1,2); P[2].nodes=new int2(1,3);
   var part=new Layout(P); var pose=new Layout.Pose(t[0],default(float2),new float2(0,1),500,500); var q=part.pieces.Select(x=>part.Placed(x,pose)).ToArray(); var end=q[0].d.xz; var o=new[]{q[1].a.xz,q[2].a.xz};
   Ok("a ramp keeps its lane beside the node", Math.Abs(math.distance(o[0],end)-2)<0.01f&&Math.Abs(math.distance(o[1],end)-4)<0.01f&&Math.Abs(math.distance(o[0],o[1])-6)<0.01f, math.distance(o[0],o[1]));
   Ok("and shares the node exactly", part.NodeOf(P[0],pose,false).Equals(part.NodeOf(P[1],pose,true))&&part.NodeOf(P[1],pose,true).Equals(part.NodeOf(P[2],pose,true))); }
  // Joins.
  var j=Layout.Join(V(0,0,10),new float2(0,1),V(100,100,20),new float2(1,0)); Ok("quarter turn is an arc", Math.Abs(Layout.Radius(j)-100)<4, Layout.Radius(j)); Ok("join keeps an even slope", Math.Abs(MathUtils.Position(j,0.5f).y-15)<0.01);
  Ok("straight join", Layout.Radius(Layout.Join(V(0,0),new float2(0,1),V(0,100),new float2(0,1)))>1e5);
  // Arcs where one curve bends too much: every one joins on without a kink and keeps its radius.
  { int found=0,wrongs=0,wider=0; string say=""; var rn=new System.Random(5); for (int k=0;k<4000;k++) { var a=V((float)rn.NextDouble()*50,0,100); var b=V((float)(rn.NextDouble()-0.5)*160,150+(float)rn.NextDouble()*400,100+(float)rn.NextDouble()*10); double w=(rn.NextDouble()-0.5)*1.2; var u=new float2(0,1); var v=new float2((float)Math.Sin(w),(float)Math.Cos(w));
     float ra; var l=Layout.Arcs(a,u,b,v,250,out ra); if (l==null) continue; found++; if (ra>Layout.Radius(Layout.Join(a,u,b,v))) wider++; bool ok=math.distance(l[0].a,a)<1e-3f&&math.distance(l[l.Count-1].d,b)<1e-3f&&math.dot(Layout.Tangent(l[0],0),u)>0.99999f&&math.dot(Layout.Tangent(l[l.Count-1],1),v)>0.99999f;
     for (int i=0;i<l.Count;i++) { ok&=Layout.Radius(l[i])>ra*0.92f&&MathUtils.Length(l[i].xz)>23&&MathUtils.Length(l[i].xz)<153; if (i>0) ok&=l[i].a.Equals(l[i-1].d)&&math.dot(Layout.Tangent(l[i-1],1),Layout.Tangent(l[i],0))>0.99995f; } if (!ok) { wrongs++; if (say=="") say=a+" "+b+" "+v+" "+ra+": "+string.Join(" ",l.Select(x=>MathUtils.Length(x.xz)+"/"+Layout.Radius(x))); } }
    Ok("arcs keep their radius and join on",wrongs==0&&found>1500&&wider>300,$"{found} found, {wider} wider than one curve, {wrongs} wrong {say}"); }
  // Routes.
  var r=new Layout.Route(new[]{new float2(0,0),new float2(0,1000)},null,null); Ok("straight route", Math.Abs(r.Length-1000)<0.5&&r.radius>1e5&&r.off<0.1);
  var circle=Enumerable.Range(0,7).Select(i=>new float2(500*(float)Math.Cos(i*Math.PI/6),500*(float)Math.Sin(i*Math.PI/6))).ToArray(); r=new Layout.Route(circle,null,null); Ok("points on a circle give wide bends", r.radius>450&&r.off<20, r.radius+" "+r.off);
  r=new Layout.Route(new[]{new float2(0,0),new float2(600,600)},new float2(0,1),null); r.At(0,out var d0); Ok("starts in the given direction", d0.y>0.99f&&r.radius>=350, d0+" "+r.radius); var mid=r.At(r.Length/2,out _); Ok("route stays between its ends", mid.x>0&&mid.y>0&&mid.x<600);
  r=new Layout.Route(new[]{new float2(0,0),new float2(0,1000),new float2(1000,1000)},null,null); Ok("a corner gets a wide bend and stays near", r.radius>599&&r.off<260, r.radius+" "+r.off); { var ns=r.Nodes(80f); float worst=float.MaxValue; for (int i=0;i+1<ns.Length;i++) { var a0=r.At(ns[i],out var da); var b0=r.At(ns[i+1],out var db); worst=Math.Min(worst,Layout.Radius(Layout.Join(V(a0.x,a0.y),da,V(b0.x,b0.y),db))); } Ok("its pieces keep the bend", worst>560, worst); }
  // R's network run (2026-12-24): these were refused for bends of 107 to 306 m.
  { var A=new float2(-432,-996); var B=new float2(1000.3f,393.2f); var da=new float2(0,1); var db=math.normalize(new float2(0.735f,0.68f)); int k=0;
    foreach (var pts in new[]{ new[]{-432f,-120,-327,127,-80,230,550,230,800,340}, new[]{-432f,-120,-327,127,-80,230,550,230}, new[]{-432f,-120,-80,230,550,230,800,340}, new[]{-432f,-120,-80,230,550,230}, new[]{-432f,-120,-80,230,230,230,550,230}, new[]{-432f,-120,550,230}, new[]{-427f,-230,-324,17,-77,120,546,120,693,148,819,227}, new[]{-427f,-380,73,120,546,120,819,227}, new[]{-427f,-450,-220,0,300,130} })
    { var l=new List<float2>{A}; for (int i=0;i<pts.Length;i+=2) l.Add(new float2(pts[i],pts[i+1])); l.Add(B); var q=new Layout.Route(l,da,db); q.At(0,out var s0); q.At(q.Length,out var s1); k++; Ok("a refused line of R's run now fits "+k, q.radius>=350&&q.off<150&&math.dot(s0,da)>0.999f&&math.dot(s1,db)>0.999f, $"radius {q.radius:0} off {q.off:0} at {q.missed} length {q.Length:0}"); } }
  { var q=new Layout.Route(new[]{new float2(-432,-996),new float2(-432,-120),new float2(-327,127),new float2(-80,230),new float2(550,230),new float2(1000.3f,393.2f)},new float2(0,1),math.normalize(new float2(0.735f,0.68f)),350,new[]{new float2(-432,-310),new float2(230,230)}); Ok("R's run: straight parts for both later interchanges", q.cramped.Count==0&&q.radius>=350&&q.off<150, $"cramped {q.cramped.Count} radius {q.radius:0} off {q.off:0}"); }
  r=new Layout.Route(new[]{new float2(0,0),new float2(400,0),new float2(800,400)},null,null,350,new[]{new float2(400,0)}); Ok("no straight part is said", r.cramped.Count==1, r.cramped.Count);
  r=new Layout.Route(new[]{new float2(0,0),new float2(100,0)},new float2(-1,0),new float2(-1,0)); Ok("no room for a wide bend is seen", r.radius<350, r.radius);
  Fixed();
  // Grades.
  int bads=0,bi; float ms; var rnd=new System.Random(3); for (int k=0;k<500;k++) { int n=30; var al=Enumerable.Range(0,n).Select(i=>i*80f).ToArray(); var g=al.Select(x=>(float)(500+60*Math.Sin(x/300+k)+rnd.NextDouble()*10)).ToArray();
   var lo=al.Select(_=>float.MinValue).ToArray(); var hi=al.Select(_=>float.MaxValue).ToArray(); lo[15]=g[15]+8; if (k%2==0) for (int i=4;i<9;i++) { g[i]=float.NaN; lo[i]=460; } var y=Layout.Grade(al,g,lo,hi,0.04f,null,null,6f,12f,out bi,out ms); if (bi>=0) { bads++; continue; }
   for (int i=0;i+1<n;i++) if (Math.Abs(y[i+1]-y[i])>0.04*80+0.01) bads++; if (y[15]<lo[15]-0.05) bads++; }
  Ok("500 grades: never too steep, always over the road", bads==0, bads);
  { var al=new float[]{0,80,160,240,320}; var g=new float[]{100,60,60,60,100}; var lo=al.Select(_=>float.MinValue).ToArray(); var hi=al.Select(_=>float.MaxValue).ToArray();
    var y=Layout.Grade(al,g,lo,hi,0.04f,100,100,6f,12f,out bi,out ms); Ok("valley: a level bridge between its two ends", bi<0&&y.All(v=>Math.Abs(v-100)<0.01), string.Join(" ",y));
    y=Layout.Grade(al,new[]{100f,101,104,102,104},lo,hi,0.04f,100,104,6f,12f,out bi,out ms); Ok("small bumps do not bend it", bi<0&&Math.Abs(y[2]-102)<0.01, string.Join(" ",y));
    lo[1]=130; Layout.Grade(al,g,lo,hi,0.04f,100,100,6f,12f,out bi,out ms); Ok("impossible height is said", bi>=0&&ms>20, bi+" "+ms); Layout.Grade(al,g,al.Select(_=>float.MinValue).ToArray(),hi,0.04f,100,140,6f,12f,out bi,out ms); Ok("ends too far apart in height are said", bi>=0, bi);
    lo[1]=float.MinValue; hi[2]=97; y=Layout.Grade(al,new[]{100f,100,100,100,100},lo,hi,0.04f,100,100,6f,12f,out bi,out ms); Ok("goes under a bridge", bi<0&&Math.Abs(y[2]-97)<0.01, string.Join(" ",y)); }
  { // The profile of R's run: channel, land, channel. The old one went 106, 90, 103, 98, 107, 113.
    var al=Enumerable.Range(0,28).Select(i=>i*80f).ToArray(); var g=al.Select(x=>x>40&&x<350||x>1500&&x<1950?float.NaN:x<900?102f:110f).ToArray(); var lo=g.Select(v=>float.IsNaN(v)?84f:float.MinValue).ToArray(); var hi=al.Select(_=>float.MaxValue).ToArray();
    var y=Layout.Grade(al,g,lo,hi,0.04f,106,113,6f,12f,out bi,out ms); double steep=0; for (int i=0;i+1<y.Length;i++) steep=Math.Max(steep,Math.Abs(y[i+1]-y[i])/80); Ok("R's island highway runs nearly straight, with no dips beside the water", bi<0&&steep<0.006&&y.Min()>=105.9, string.Join(" ",y.Select(v=>v.ToString("0.0")))); }
  // Clearance.
  Layout.Clearance(20,new Bounds1(-3,5),12,new Bounds1(-1,6),out float need,out float has,out bool above); Ok("clearance over", above&&need==9&&has==8); Layout.Clearance(5,new Bounds1(-3,5),12,new Bounds1(-1,6),out need,out has,out above); Ok("clearance under", !above&&need==6&&has==7);
  Console.WriteLine(bad==0?"all ok":bad+" bad"); return bad==0?0:1; } }
