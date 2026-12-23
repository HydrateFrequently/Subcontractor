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
 static int Main() {
  var d=Diamond(); Ok("diamond: arms", d.arms.Count==4&&d.loose.Count==0, d.arms.Count); Ok("diamond: two highway arms with two carriageways", d.arms.Count(a=>a.highway&&a.Pair&&Math.Abs(a.Gap-20)<0.1)==2);
  Ok("diamond: no weaving", d.Weave()==null); Ok("diamond: every direction", d.Missing().Count==0, d.Missing().Count);
  var t=d.Throughs(true); Ok("diamond: one way through", t.Count==1&&t[0].others.Count==2, t.Count); Ok("diamond: centre", math.length(t[0].centre)<0.5f, t[0].centre); Ok("diamond: not for a two-way highway", d.Throughs(false).Count==0);
  var c=Cross(true); Ok("cloverleaf weaves", c.Weave()!=null&&Math.Abs(c.Weave().Value-120)<1, c.Weave()); Ok("cloverleaf: every direction", c.Missing().Count==0, c.Missing().Count); Ok("cloverleaf: two ways through", c.Throughs(true).Count==2);
  var s=Cross(false); Ok("exits before entries: no weaving", s.Weave()==null, s.Weave()); Ok("exits before entries: every direction", s.Missing().Count==0, s.Missing().Count);
  P=Diamond().pieces.Where((_,i)=>i!=6).ToList(); Ok("a ramp less: missing directions", new Layout(P).Missing().Count>0);
  P=Diamond().pieces.Where((_,i)=>i>2).ToList(); Ok("one carriageway only: loose ends", new Layout(P).loose.Count>0);
  d.Bends(t[0],out float bh,out float br); Ok("diamond: the last ramp piece before the road does not count", bh>1e5&&br>1e5, bh+" "+br); c.Bends(c.Throughs(true)[0],out bh,out br); Ok("cloverleaf: its loops are its tightest bends", bh>1e5&&br<200, bh+" "+br);
  { P=new List<Layout.Piece>(); Hw(V(10,-300),V(10,300)); Hw(V(-10,300),V(-10,-300)); for (int k=0;k<6;k++) { Func<int,float3> q=i=>V(200+30*(float)Math.Cos(i*Math.PI/3),30*(float)Math.Sin(i*Math.PI/3)); Add(q(k),q(k+1),true,true,2); } var o=new Layout(P); Ok("a ring is seen as a roundabout, a highway is not", o.pieces.Count(p=>p.ring)==6&&o.Weave()==null, o.pieces.Count(p=>p.ring)); }
  // Placing: all angles, both ways round, on a slope.
  int wrong=0; for (int k=0;k<72;k++) { double w=k*Math.PI/36+0.01; var dir=new float2((float)Math.Sin(w),(float)Math.Cos(w)); var at=new float2(1234,-987); var pose=new Layout.Pose(t[0],at,dir,512,500);
   var a=pose.At(V(t[0].a.At.x,t[0].a.At.y,t[0].a.Y)); var b=pose.At(V(t[0].b.At.x,t[0].b.At.y,t[0].b.Y));
   if (math.distance(a.xz,at+dir*300)>0.1f||Math.Abs(a.y-512)>0.01||math.distance(b.xz,at-dir*300)>0.1f||Math.Abs(b.y-500)>0.01) wrong++;
   if (math.dot(pose.Dir(t[0].a.Dir),dir)<0.999f) wrong++;
   var side=math.dot(pose.At(t[0].a.leave.at).xz-pose.At(t[0].a.enter.at).xz,Layout.Right(dir)); if (side<19.9f) wrong++; // traffic keeps right after turning
   foreach (var p in d.pieces) { var q=d.Placed(p,pose); if (math.distance(q.a,pose.At(d.nodes[p.nodes.x]))>0.001f) wrong++; } }
  Ok("placed at 72 angles", wrong==0, wrong);
  // Joins.
  var j=Layout.Join(V(0,0,10),new float2(0,1),V(100,100,20),new float2(1,0)); Ok("quarter turn is an arc", Math.Abs(Layout.Radius(j)-100)<4, Layout.Radius(j)); Ok("join keeps an even slope", Math.Abs(MathUtils.Position(j,0.5f).y-15)<0.01);
  Ok("straight join", Layout.Radius(Layout.Join(V(0,0),new float2(0,1),V(0,100),new float2(0,1)))>1e5);
  // Routes.
  var r=new Layout.Route(new[]{new float2(0,0),new float2(0,1000)},null,null); Ok("straight route", Math.Abs(r.Length-1000)<0.5&&r.radius>1e5);
  var circle=Enumerable.Range(0,7).Select(i=>new float2(500*(float)Math.Cos(i*Math.PI/6),500*(float)Math.Sin(i*Math.PI/6))).ToArray(); r=new Layout.Route(circle,null,null); Ok("points on a circle give the circle", Math.Abs(r.radius-500)<15&&Math.Abs(r.Length-Math.PI*500)<10, r.radius+" "+r.Length);
  r=new Layout.Route(new[]{new float2(0,0),new float2(600,600)},new float2(0,1),null); r.At(0,out var d0); Ok("starts in the given direction", d0.y>0.99f, d0); var mid=r.At(r.Length/2,out _); Ok("route stays between its ends", mid.x>0&&mid.y>0&&mid.x<600);
  // Grades.
  var rnd=new System.Random(3); int bads=0; for (int k=0;k<500;k++) { int n=30; var al=Enumerable.Range(0,n).Select(i=>i*80f).ToArray(); var g=al.Select(x=>(float)(500+60*Math.Sin(x/300+k)+rnd.NextDouble()*10)).ToArray();
   var lo=al.Select(_=>float.MinValue).ToArray(); var hi=al.Select(_=>float.MaxValue).ToArray(); lo[15]=g[15]+8; var y=Layout.Grade(al,g,lo,hi,0.04f,null,null,out int b); if (b>=0) { bads++; continue; }
   for (int i=0;i+1<n;i++) if (Math.Abs(y[i+1]-y[i])>0.04*80+0.01) bads++; if (y[15]<lo[15]-0.05) bads++; }
  Ok("500 grades: never too steep, always over the road", bads==0, bads);
  { var al=new float[]{0,80,160,240,320}; var g=new float[]{100,60,60,60,100}; var lo=al.Select(_=>float.MinValue).ToArray(); var hi=al.Select(_=>float.MaxValue).ToArray();
    var y=Layout.Grade(al,g,lo,hi,0.04f,100,100,out int b); Ok("valley: bridge between its two ends", b<0&&Math.Abs(y[0]-100)<0.01&&Math.Abs(y[4]-100)<0.01&&y[2]>90, string.Join(" ",y));
    lo[1]=130; Layout.Grade(al,g,lo,hi,0.04f,100,100,out b); Ok("impossible height is said", b==1, b); Layout.Grade(al,g,al.Select(_=>float.MinValue).ToArray(),hi,0.04f,100,140,out b); Ok("ends too far apart in height are said", b>=0, b); }
  // Clearance.
  Layout.Clearance(20,new Bounds1(-3,5),12,new Bounds1(-1,6),out float need,out float has,out bool above); Ok("clearance over", above&&need==9&&has==8); Layout.Clearance(5,new Bounds1(-3,5),12,new Bounds1(-1,6),out need,out has,out above); Ok("clearance under", !above&&need==6&&has==7);
  Console.WriteLine(bad==0?"all ok":bad+" bad"); return bad==0?0:1; } }
