using System; using System.Collections.Generic; using System.IO; using System.Linq; using Unity.Mathematics; using Colossal.Mathematics; using CityMcp;
// Interchanges made to measure: every design of hundreds of specs is walked piece by piece.
// With a file name as argument it also writes the pieces of a few designs there, for a picture.
static class M { static int bad; static void Ok(string n, bool c, object x=null) { Console.WriteLine((c?"ok   ":"FAIL ")+n+" "+x); if(!c) bad++; }
 sealed class S { public float3 p; public float w; }
 static readonly Dictionary<string,int> s_Wrong=new Dictionary<string,int>(); static readonly Dictionary<string,string> s_First=new Dictionary<string,string>();
 static int designs;
 static void Bad(string what,string where) { int n; s_Wrong.TryGetValue(what,out n); s_Wrong[what]=n+1; if (n==0) s_First[what]=where; }
 static float2 Out(Layout.Piece p,bool start) => start?Layout.Tangent(p.curve,0f):-Layout.Tangent(p.curve,1f); // from the node into the piece
 static float Grade(Layout.Piece p) => (p.curve.d.y-p.curve.a.y)/p.Length;
 public static void Check(Design d,Made.Spec s,string joins,bool whole=true) {
  designs++; var l=d.layout; string at=d.name+$" lanes {s.lanes} angle {s.angle} hand {s.hand} radius {s.radius} over {s.over} rise {s.rise} gap {s.gap} wider {s.wider}: "; bool high=joins.StartsWith("highway"), cross=joins.EndsWith("crosses");
  if (l.loose.Count>0||l.arms.Count!=(cross?4:3)) Bad("arms",at+l.arms.Count+" loose "+l.loose.Count);
  if (whole&&(d.missing!=0||l.Missing().Count!=0)) Bad("missing directions",at+d.missing); if (d.weave!=null) Bad("weaves",at+d.weave);
  var ways=l.Throughs(true).Where(t=>t.others.Count>0&&t.others.All(o=>o.Fast==high)).ToList(); if (ways.Count==0) { Bad("no way through",at); return; }
  var through=ways.OrderBy(t=>math.abs(t.Axis.x)).First(); if (math.abs(through.Axis.x)>0.01f||math.abs(through.a.Y)>0.01f||math.abs(through.centre.x)>1f) Bad("the highway is not along z at height 0",at+through.Axis+" "+through.centre);
  foreach (var arm in l.arms.Where(a=>a.Fast)) if (math.dot(arm.leave.at.xz-arm.enter.at.xz,Layout.Right(arm.Dir))*s.hand<=0f) Bad("wrong side of the road",at);
  float hb,rb,st; l.Bends(through,out hb,out rb,out st); if (hb<1e4f||st>0.001f) Bad("the highway is not straight and level",at+hb+" "+st);
  foreach (var p in l.pieces) {
   string here=at+$"{p.role} {p.curve.a} to {p.curve.d}"; float len=p.Length, r=Layout.Radius(p.curve), g=0; var q=p.curve.a; for (int k=1;k<=12;k++) { var z=MathUtils.Position(p.curve,k/12f); g=Math.Max(g,Math.Abs(z.y-q.y)/math.distance(z.xz,q.xz)); q=z; }
   if (len<24.9f||len>(p.role==Role.None?0f:154f)) Bad("piece too short or long",here+" "+len);
   if (g>(p.role==Role.Ramp?s.rampSlope:p.role==Role.Crossing?0.05f:0f)+0.0015f) Bad("too steep",here+" "+g);
   if (p.role==Role.Ramp&&r<s.loop*0.985f) Bad("bend too tight",here+" "+r); if (p.role!=Role.Ramp&&r<1e4f) Bad("bend in a straight road",here+" "+r);
   if (p.role==Role.Crossing==p.highway||p.role==Role.Crossing==p.oneway||p.lanes<1||p.width<4f||p.role==Role.None) Bad("kind of road",here); }
  for (int n=0;n<l.nodes.Count;n++) {
   var there=new List<Tuple<Layout.Piece,bool>>(); foreach (var p in l.pieces) { if (p.nodes.x==n) there.Add(Tuple.Create(p,true)); if (p.nodes.y==n) there.Add(Tuple.Create(p,false)); }
   string here=at+"node "+l.nodes[n];
   foreach (var e in there) { var end=e.Item2?e.Item1.curve.a:e.Item1.curve.d; if (Math.Abs(end.y-l.nodes[n].y)>0.02f) Bad("height at a node",here); if (math.distance(end.xz,l.nodes[n].xz)>(there.Count==2?1.1f:7.5f+2*s.lanes)) Bad("end far from its node",here+" "+math.distance(end.xz,l.nodes[n].xz)); }
   if (there.Count==2) { if (math.dot(Out(there[0].Item1,there[0].Item2),Out(there[1].Item1,there[1].Item2))>-0.99995f) Bad("kink",here+" "+math.dot(Out(there[0].Item1,there[0].Item2),Out(there[1].Item1,there[1].Item2)));
    float g0=Grade(there[0].Item1)*(there[0].Item2?-1:1),g1=Grade(there[1].Item1)*(there[1].Item2?1:-1); if (Math.Abs(g0-g1)>0.061f) Bad("grade breaks",here+" "+g0+" "+g1);
    if (there[0].Item1.role!=there[1].Item1.role&&(there[0].Item1.role==Role.Ramp||there[1].Item1.role==Role.Ramp)) Bad("a highway turns into a ramp",here); }
   var two=there.Where(e=>!e.Item1.oneway).ToList(); var one=there.Where(e=>e.Item1.oneway).ToList();
   if (two.Count>0&&one.Count>0) { foreach (var e in one) foreach (var f in two) if (Math.Abs(math.dot(Out(e.Item1,e.Item2),Out(f.Item1,f.Item2)))>0.505f) Bad("ramp meets the road at a small angle",here); if (one.Any(e=>Math.Abs(Grade(e.Item1))>0.031f)) Bad("steep at the junction",here); if (one.Count>2) Bad("too many ramps at a junction",here); }
   if (two.Count==0&&there.Count>2) { if (there.Count!=3) Bad("node with "+there.Count,here); var along=Out(there[0].Item1,there[0].Item2); foreach (var e in there) if (math.abs(math.dot(along,Out(e.Item1,e.Item2)))<0.9999f) Bad("angle at a joint",here); if (there.Any(e=>Math.Abs(Grade(e.Item1))>0.015f)) Bad("steep at a joint",here+" "+string.Join(" ",there.Select(e=>Grade(e.Item1))));
    // Each lane goes straight on: the ramp and the highway begin beside each other, on the side of the traffic.
    var single=there.Single(e=>there.Count(f=>f.Item2==e.Item2)==1); var rest=there.Where(e=>e.Item1!=single.Item1).ToList(); if (single.Item1.lanes>1&&(s.wider||rest.All(e=>e.Item1.role==Role.Ramp))) { Func<Tuple<Layout.Piece,bool>,float> side=e=>math.dot((e.Item2?e.Item1.curve.a:e.Item1.curve.d).xz-l.nodes[n].xz,Layout.Right(Layout.Tangent(single.Item1.curve,0.5f)));
     Func<Tuple<Layout.Piece,bool>,IEnumerable<float>> lanes=e=>Enumerable.Range(0,e.Item1.lanes).Select(i=>side(e)+(i-(e.Item1.lanes-1)/2f)*4f); var a=lanes(single).ToArray(); var b=rest.SelectMany(lanes).OrderBy(x=>x).ToArray(); if (a.Length!=b.Length||a.Zip(b,(x,y)=>Math.Abs(x-y)).Max()>0.1f) Bad("lanes do not go straight on",here+" "+string.Join(",",a)+" / "+string.Join(",",b)); } } }
  // No two roads at the same height that share no node.
  var pts=l.pieces.Select(p=>{ int k=(int)(p.Length/6f)+1; return Enumerable.Range(0,k+1).Select(i=>MathUtils.Position(p.curve,i/(float)k)).ToArray(); }).ToArray(); var box=l.pieces.Select(p=>MathUtils.Bounds(p.curve.xz)).ToArray();
  for (int i=0;i<pts.Length;i++) for (int k=i+1;k<pts.Length;k++) { var p=l.pieces[i]; var q=l.pieces[k]; if (p.nodes.x==q.nodes.x||p.nodes.x==q.nodes.y||p.nodes.y==q.nodes.x||p.nodes.y==q.nodes.y) continue; float reach=(p.width+q.width)/2f+(p.role!=Role.Ramp&&q.role!=Role.Ramp?-0.2f:0.9f);
    if (!MathUtils.Intersect(MathUtils.Expand(box[i],reach),box[k])) continue; float worst=float.MaxValue; float3 w=default(float3); foreach (var x in pts[i]) { float t; if (MathUtils.Distance(q.curve.xz,x.xz,out t)<reach) { float h=Math.Abs(MathUtils.Position(q.curve,t).y-x.y); if (h<worst) { worst=h; w=x; } } }
    if (worst<s.rise-0.3f) Bad("two roads meet at the same height",at+$"{p.role} and {q.role} at {w}, {worst} m apart"); } }
 static void Dump(StreamWriter o,Design d) { o.WriteLine("design "+d.name+$" size {d.size:0}"); foreach (var p in d.layout.pieces) o.WriteLine(string.Join(" ",new object[]{ (int)p.role,p.width,p.lanes,p.curve.a.x,p.curve.a.y,p.curve.a.z,p.curve.b.x,p.curve.b.y,p.curve.b.z,p.curve.c.x,p.curve.c.y,p.curve.c.z,p.curve.d.x,p.curve.d.y,p.curve.d.z }.Select(x=>Convert.ToString(x,System.Globalization.CultureInfo.InvariantCulture)))); }
 static int Main(string[] a) {
  int none=0,specs=0; var least=new Dictionary<string,int>(); string gone=null;
  foreach (int lanes in new[]{2,3,4}) foreach (float hand in new[]{1f,-1f}) foreach (bool over in new[]{true,false}) foreach (float rise in new[]{8f,10f,12f}) foreach (float gap in new[]{0f,8f,20f}) foreach (bool wider in new[]{true,false}) foreach (float angle in new[]{90f,60f,75f,120f}) {
   if (!wider&&(rise!=10f||lanes==4)||rise!=10f&&gap!=8f||hand<0&&(gap==0f||rise==8f)) continue; float w=4+4*lanes;
   foreach (string joins in new[]{"road_crosses","road_ends","highway_ends","highway_crosses"}) { bool high=joins.StartsWith("highway"); if (high&&angle!=90f||joins=="highway_crosses"&&!wider) continue;
    foreach (float radius in new[]{250f,150f,90f}) { if (radius!=150f&&(rise!=10f||gap!=8f)) continue; specs++;
    var s=new Made.Spec{lanes=lanes,hand=hand,over=over,rise=rise,width=w,gap=w+gap,wider=wider,angle=angle,radius=radius,crossLanes=high?lanes:4,crossWidth=high?w:20f,crossGap=high?w+gap:0f};
    var l=Made.For(joins,s); if (l.Count==0) { none++; gone=gone??joins+" "+w+" "+gap+" "+angle; } foreach (var d in l) { Check(d,s,joins); int z; string k=d.name.Split(',')[0]; least.TryGetValue(k,out z); least[k]=z==0?(int)d.size:Math.Min(z,(int)d.size); } } } }
  foreach (var e in s_Wrong) Ok(e.Key,false,e.Value+" times, first: "+s_First[e.Key]); Ok($"{designs} designs of {specs} specs",designs>1000&&s_Wrong.Count==0); Ok("something for every spec",none==0,none+" without, first "+gone);
  Console.WriteLine("smallest: "+string.Join(", ",least.Select(e=>e.Key+" "+e.Value+" m")));
  { var by=new[]{90f,140f,200f,300f}; foreach (var t in new Func<Made.Spec,Design>[]{x=>Made.Diamond(x),x=>Made.PartialCloverleaf(x,'A'),x=>Made.Trumpet(x),x=>Made.Turbine(x)}) { var z=by.Select(r=>t(new Made.Spec{radius=r,crossGap=0f})).ToArray(); if (z[0]==null) z=by.Select(r=>t(new Made.Spec{radius=r,crossGap=24f,crossLanes=3,crossWidth=16f})).ToArray(); if (z.Any(x=>x==null)) { Ok("a design is missing",false); continue; } bool grows=true; for (int i=0;i+1<z.Length;i++) grows&=z[i].size<=z[i+1].size*1.01f; Ok("wider bends make it larger: "+z[0].name,grows,string.Join(" ",z.Select(x=>x.size.ToString("0")))); } }
  { var s=new Made.Spec(); foreach (int side in new[]{1,-1}) { var h=Made.HalfDiamond(s,side); Check(h,s,"road_crosses",false); var far=h.layout.arms.Single(x=>x.Fast&&x.Dir.y*side<-0.5f); Ok("half diamond: only the two directions to and from its open side are missing",h.missing==4&&h.layout.Missing().All(x=>x.Item1==far||x.Item2==far),h.missing); } }
  { var s=new Made.Spec{room=300f}; Ok("too little room: nothing instead of something tight",Made.For("road_crosses",s).Count==0); s=new Made.Spec{roomLeft=90f}; Ok("room on one side counts",Made.For("highway_ends",new Made.Spec{crossGap=24f,crossLanes=2,crossWidth=12f,roomLeft=90f}).Count==0); }
  Ok("nothing for an unknown word",Made.For("elephant",new Made.Spec()).Count==0);
  if (a.Length>0) using (var o=new StreamWriter(a[0])) { var s=new Made.Spec{lanes=3,gap=24f}; var h=new Made.Spec{lanes=3,gap=24f,crossGap=24f,crossLanes=3,crossWidth=16f}; var q=s.Copy(); q.angle=65f; q.radius=90f;
   foreach (var d in new[]{Made.Diamond(s),Made.Diamond(q),Made.Diamond(s,true),Made.PartialCloverleaf(s,'A'),Made.PartialCloverleaf(s,'B'),Made.PartialCloverleaf(s,'F'),Made.Trumpet(h),Made.Trumpet(h,true),Made.Turbine(h)}) if (d!=null) Dump(o,d); }
  Console.WriteLine(bad==0?"all ok":bad+" bad"); return bad==0?0:1; } }
