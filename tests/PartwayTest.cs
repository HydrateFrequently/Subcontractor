using System; using System.Collections.Generic; using System.Linq; using Unity.Mathematics; using Colossal.Mathematics; using CityMcp;
// A ramp that leaves or joins a highway partway, with a lane more on the highway before or after it.
static class W { static int bad; static void Ok(string n, bool c, object x=null) { Console.WriteLine((c?"ok   ":"FAIL ")+n+" "+x); if(!c) bad++; }
 static Partway.Strip Line(params float3[] p) { var s=new Partway.Strip(); for (int i=0;i+1<p.Length;i++) s.Add(new Bezier4x3(p[i],math.lerp(p[i],p[i+1],1/3f),math.lerp(p[i],p[i+1],2/3f),p[i+1])); return s; }
 static float2 Dir(Bezier4x3 c,bool end) => Layout.Tangent(c,end?1f:0f);
 // Where the middle of each lane is at an end, measured to the right of a point.
 static float[] Lanes(Partway.Piece p,bool end,int n,float2 o,float2 d) { var q=(end?p.curve.d:p.curve.a).xz; float m=math.dot(q-o,Layout.Right(d)); return Enumerable.Range(0,n).Select(i=>m+(i-(n-1)/2f)*4f).ToArray(); }
 // The game's own check (ValidationHelpers.CheckSegmentShape): no part of the surface folds over itself.
 static bool Folds(Bezier4x3 c,float w) { float2 a0=default,b0=default; for (int i=0;i<=40;i++) { float t=i/40f; var p=MathUtils.Position(c,t).xz; var r=Layout.Right(Layout.Tangent(c,t))*w/2; var a=p-r; var b=p+r; if (i>0) { var y=b-a; Func<float2,float2,float> x=(u,v)=>u.y*v.x-u.x*v.y; if (x(a-a0,y)<-1e-3f||x(b-b0,y)<-1e-3f) return true; } a0=a; b0=b; } return false; }
 static void Check(string n,Partway.Strip s,float at,bool leaves,int lanes,int ramp,bool more,float hand) {
  var j=Partway.Make(s,at,leaves,lanes,ramp,more,hand,4+4*lanes,4+4*ramp); if (j.why!=null) { Ok(n,false,j.why); return; }
  var main=j.pieces.Where(p=>p.lanes>0).ToList(); var r=j.pieces.Single(p=>p.lanes==0); float2 d,z; var o=s.At(at,out d).xz; string wrong="";
  if (!main[0].first||!main[main.Count-1].last||math.distance(main[0].curve.a,s.At(0,out z))>0.1f||math.distance(main[main.Count-1].curve.d,s.At(s.Length,out z))>0.1f) wrong+=" ends";
  for (int i=0;i+1<main.Count;i++) if (math.distance(main[i].b,main[i+1].a)>1e-4f||math.dot(Dir(main[i].curve,true),Dir(main[i+1].curve,false))<0.9999f) wrong+=" gap";
  var q=main.First(p=>math.distance((leaves?p.b:p.a).xz,o)<6f&&(!more||p.lanes==lanes+ramp));
  if (math.distance(leaves?r.a:r.b,leaves?q.b:q.a)>1e-4f) wrong+=" node";
  if (more) { // each lane of the wide piece goes on in one of the two others, at the same place
   var wide=Lanes(q,leaves,lanes+ramp,o,d); var rest=main.Single(p=>p!=q&&math.distance((leaves?p.a:p.b).xz,o)<6f); if (rest.lanes!=lanes) wrong+=" count";
   var on=Lanes(rest,!leaves,lanes,o,d).Concat(Lanes(r,!leaves,ramp,o,d)).OrderBy(x=>x).ToArray(); if (on.Length!=wide.Length||on.Zip(wide,(x,y)=>Math.Abs(x-y)).Max()>0.05f) wrong+=" lanes "+string.Join(",",on)+" / "+string.Join(",",wide);
   if (math.dot(Dir(r.curve,!leaves),d)<0.9999f) wrong+=" angle"; if (j.extra<80f||j.extra>180f) wrong+=" extra "+j.extra;
   if (Lanes(r,!leaves,1,o,d)[0]*hand<0) wrong+=" side"; }
  foreach (var p in j.pieces) if (Folds(p.curve,4+4*(p.lanes==0?ramp:p.lanes))) wrong+=" folds";
  if (Layout.Radius(r.curve)<120f) wrong+=" radius "+Layout.Radius(r.curve);
  float2 e; var near=s.At(leaves?at+100:at-100,out e); if (math.distance(near.xz,j.at.xz)<(8+4*lanes+4*ramp)/2f+1.5f) wrong+=" not clear"; if (Math.Abs(near.y-j.at.y)>0.1f) wrong+=" height";
  foreach (var p in main) if (MathUtils.Length(p.curve.xz)<25f||MathUtils.Length(p.curve.xz)>160f) wrong+=" length "+MathUtils.Length(p.curve.xz);
  var after=main.Single(p=>p!=q&&math.distance((leaves?p.a:p.b).xz,o)<6f); if (MathUtils.Length(after.curve.xz)<74f) wrong+=" short piece at the joint "+MathUtils.Length(after.curve.xz);
  Ok(n,wrong=="",wrong+" radius "+Layout.Radius(r.curve).ToString("0")); }
 static int Main() {
  Func<float3[]> bend=()=>Enumerable.Range(0,13).Select(i=>{ double a=i*0.1; return new float3((float)(600-600*Math.Cos(a)),100+i,(float)(600*Math.Sin(a))); }).ToArray();
  foreach (bool leaves in new[]{true,false}) foreach (float hand in new[]{1f,-1f}) { string t=(leaves?"off":"on")+"-ramp, traffic keeps "+(hand>0?"right":"left");
   Check(t+": 2 lanes become 3, then 2 and the ramp",Line(new float3(0,100,0),new float3(0,104,200),new float3(0,108,420)),210,leaves,2,1,true,hand);
   Check(t+": 3 lanes, uneven segments",Line(new float3(0,100,0),new float3(35,100,0),new float3(180,103,0),new float3(300,103,0),new float3(460,104,0)),220,leaves,3,1,true,hand);
   Check(t+": a ramp of 2 lanes",Line(new float3(0,100,0),new float3(0,100,420)),210,leaves,2,2,true,hand);
   Check(t+": no wider road type, small angle",Line(new float3(0,100,0),new float3(0,100,420)),210,leaves,3,1,false,hand);
   var arc=new Partway.Strip(); var b=bend(); for (int i=0;i+1<b.Length;i++) { double a=i*0.1,c=a+0.1; arc.Add(Layout.Join(b[i],new float2((float)Math.Sin(a),(float)Math.Cos(a)),b[i+1],new float2((float)Math.Sin(c),(float)Math.Cos(c)))); }
   Check(t+": in a bend of 600 m, uphill",arc,330,leaves,2,1,true,hand); }
  // The standard test: segments of 80 m, the joint in the middle of one. The 40 m left of it were refused with InvalidShape.
  foreach (bool leaves in new[]{true,false}) Check((leaves?"off":"on")+"-ramp in the middle of a segment of 80 m",Line(Enumerable.Range(0,7).Select(i=>new float3(i*80,100,0)).ToArray()),leaves?280:200,leaves,2,1,true,1);
  var j=Partway.Make(Line(new float3(0,0,0),new float3(0,0,150)),75,true,2,1,true,1,12,8); Ok("too little highway is said",j.why!=null,j.why);
  j=Partway.Make(Line(new float3(0,0,0),new float3(0,0,400)),150,true,2,1,true,1,12,8); Ok("near a node the extra lane begins at the node",j.why==null&&j.pieces[0].lanes==3&&j.pieces[0].first,j.extra);
  Ok("other places for a joint: the nearest first, both ways, in steps of 20 m",Partway.Shifts.Select(Math.Abs).Zip(Partway.Shifts.Select(Math.Abs).Skip(1),(x,y)=>x<=y).All(x=>x)&&Math.Abs(Partway.Shifts.Sum())<0.01f&&Partway.Shifts.Take(Partway.kAsk).Contains(-140f),Partway.Shifts.Length);
  // The game's kinds of height (lift 4 m): +2 and +4 m up, -2, -4 and -12 m down.
  Ok("kinds of height as the game counts them",Partway.HeightKind(1.9f,4)==0&&Partway.HeightKind(2f,4)==1&&Partway.HeightKind(4f,4)==2&&Partway.HeightKind(17f,4)==2&&Partway.HeightKind(-2f,4)==-1&&Partway.HeightKind(-4f,4)==-2&&Partway.HeightKind(-12f,4)==-3);
  var flat=Line(new float3(0,100,0),new float3(1000,100,0));
  Ok("a highway 1 m above flat land is not cut",Partway.Cut(flat,300,400,20,4,p=>99f)==null);
  Ok("a highway 6 m above flat land is not cut",Partway.Cut(flat,300,400,20,4,p=>94f)==null);
  var cutAt=Partway.Cut(flat,300,400,20,4,p=>p.x<350?99f:94f); Ok("land that falls away 5 m beside the joint cuts it, and says where",cutAt!=null&&cutAt.Contains("352,0"),cutAt);
  Ok("so does it the other way along",Partway.Cut(flat,400,300,20,4,p=>p.x<350?99f:94f)!=null);
  Ok("a cut beyond the stretch does not count",Partway.Cut(flat,300,400,20,4,p=>p.x<450?99f:94f)==null);
  Ok("a bump narrower than the road does not count",Partway.Cut(flat,300,400,20,4,p=>p.x>348&&p.x<356?94f:99f)==null);
  Ok("one side alone is enough",Partway.Cut(flat,300,400,20,4,p=>p.y>0&&p.x>350?94f:99f)!=null);
  Console.WriteLine(bad==0?"all ok":bad+" bad"); return bad==0?0:1; } }
