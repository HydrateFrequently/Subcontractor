using System; using System.Collections.Generic; using System.Linq; using Unity.Mathematics; using Colossal.Mathematics; using CityMcp;
static class S { static int bad; static void Ok(string n, bool c, string x="") { Console.WriteLine((c?"ok   ":"FAIL ")+n+" "+x); if(!c) bad++; }
 static int Main() {
  var r = new System.Random(7); int fail=0, miss=0;
  for (int k=0;k<2000;k++) { // random star-shaped outlines, both windings
    int n=r.Next(5,64); var p=Enumerable.Range(0,n).Select(i=>{ double t=2*Math.PI*i/n, d=50+r.NextDouble()*400; return new float2((float)(d*Math.Cos(t))+1000,(float)(d*Math.Sin(t))-3000); }).ToList();
    if (k%2==0) p.Reverse();
    var t3=Shape.Triangles(p); if (t3==null) { fail++; continue; }
    for (int j=0;j<20;j++) { var q=new float2(1000+(float)(r.NextDouble()*900-450),-3000+(float)(r.NextDouble()*900-450)); if (Shape.Contains(p,q)!=t3.Any(t=>Shape.Contains(t,q))) miss++; } }
  Ok("2000 outlines triangulate", fail==0, "failed "+fail); Ok("triangles cover the same points", miss<=2, "mismatch "+miss+" of 40000");
  Ok("crossing outline refused", Shape.Triangles(new[]{new float2(0,0),new float2(100,100),new float2(100,0),new float2(0,60)})==null);
  var b=Shape.Box(new float2(0,0),new float2(100,40),new float2(0,1)); Ok("box area", Math.Abs(Math.Abs(Shape.Area(b))-4000)<1);
  var b2=Shape.Box(new float2(0,0),new float2(100,0),math.normalize(new float2(1,1))); Ok("rotated box reaches the cursor", math.distance(b2[2],new float2(100,0))<0.01f);
  Ok("circle area", Math.Abs(Shape.Area(Shape.Circle(new float2(5,5),100))/(Math.PI*10000)-1)<0.01);
  var c=Shape.Circle(new float2(0,0),300,2000); var s=Shape.Simplify(c,2f,64); Ok("freeform simplify", s.Count<=64 && Math.Abs(Shape.Area(s)/Shape.Area(c)-1)<0.02, s.Count+" points");
  var noisy=Enumerable.Range(0,3000).Select(i=>new float2((float)(r.NextDouble()*500),(float)(r.NextDouble()*500))).ToList(); Ok("scribble terminates", Shape.Simplify(noisy,2f,64).Count<=64);
  var u=new[]{new float2(0,0),new float2(100,0),new float2(100,100),new float2(60,100),new float2(60,20),new float2(40,20),new float2(40,100),new float2(0,100)}; // U shape
  Ok("line inside", Shape.Leaves(u,new float2(5,10),new float2(95,10),0.1f)==null); Ok("line across a notch, both ends inside", Shape.Leaves(u,new float2(20,60),new float2(80,60),1f)!=null);
  Ok("line that goes out", Shape.Leaves(u,new float2(50,10),new float2(50,-30),1f)!=null); Ok("line on the edge", Shape.Leaves(u,new float2(0,0),new float2(100,0),1f)==null);
  Ok("slack", Shape.Within(u,new float2(50,-0.9f),1f) && !Shape.Within(u,new float2(50,-1.1f),1f)); Ok("far outside", !Shape.Within(u,new float2(5000,50),1f));
  // Zoning by selection: every zone block whose centre is in the outline must pass the game's own overlap test for the quad that holds it.
  int skipped=0, blocks=0; foreach (var o in new[]{ Shape.Box(new float2(-325,-827),new float2(-545,-254),math.normalize(new float2(0.32f,0.95f))), Shape.Circle(new float2(0,0),200) }) {
    Shape.Bounds(o,out var lo,out var hi); var qs=Shape.Triangles(o).SelectMany(Shape.Quads).Select(q=>new Quad2(q[0],q[1],q[2],q[3])).ToList();
    Ok("quads cover the outline", Math.Abs(Shape.Triangles(o).SelectMany(Shape.Quads).Sum(q=>Math.Abs(Shape.Area(q)))/Math.Abs(Shape.Area(o))-1)<0.001);
    for (int i=0;i<5000;i++) { var p=lo+(hi-lo)*new float2((float)r.NextDouble(),(float)r.NextDouble()); if (!Shape.Contains(o,p)) continue; blocks++;
      double w=r.NextDouble()*6.28; var x=new float2((float)Math.Cos(w),(float)Math.Sin(w))*24; var y=new float2(-x.y,x.x); var b4=new Quad2(p-x-y,p+x-y,p+x+y,p-x+y);
      if (!qs.Any(q=>MathUtils.Intersect(q,b4)&&MathUtils.Intersect(q,p))) skipped++; } }
  Ok("zoning skips no block", skipped==0 && blocks>3000, skipped+" of "+blocks);
  var sp=Shape.Spread(Shape.Circle(new float2(0,0),100,400),9f); Ok("outline points keep their distance", sp.Count>50 && Enumerable.Range(0,sp.Count).All(i=>math.distance(sp[i],sp[(i+1)%sp.Count])>=8.99f) && Math.Abs(Shape.Area(sp)/Shape.Area(Shape.Circle(new float2(0,0),100,400))-1)<0.02, sp.Count+" points"); Ok("a tiny outline collapses", Shape.Spread(Shape.Circle(new float2(0,0),3),9f).Count<3);
  { var them=new List<List<float2>>{ new List<float2>{new float2(1000,1000),new float2(3000,1000),new float2(3000,3000),new float2(1000,3000)} }; // a tile the city does not own
    Ok("a water source on a tile the city does not own cannot be removed", Shape.WaterSource(them,(new float2(2000,2000),50f),null)!=null);
    Ok("nor one whose circle reaches it", Shape.WaterSource(them,(new float2(900,2000),150f),null)!=null);
    Ok("nor moved off it, onto the city's land", Shape.WaterSource(them,(new float2(2000,2000),50f),(new float2(0,0),20f))!=null);
    Ok("nor one at the map's edge, such as a sea", Shape.WaterSource(them,(new float2(7150,0),80f),null)!=null);
    Ok("one on the city's own land can be removed and changed", Shape.WaterSource(them,(new float2(0,0),50f),null)==null && Shape.WaterSource(them,(new float2(0,0),50f),(new float2(100,0),30f))==null);
    Ok("a new one only on the city's land", Shape.WaterSource(them,null,(new float2(0,0),20f))==null && Shape.WaterSource(them,null,(new float2(2000,2000),20f))!=null); }
  Func<int2,Shape.Cell> bowl=q=>Math.Abs(q.x)>9||Math.Abs(q.y)>9?Shape.Cell.Dry:Shape.Cell.Wet; bool op; var fl=Shape.Flood(bowl,20000,out op); Ok("flood fills a bowl and stops", fl.Count==19*19 && !op);
  fl=Shape.Flood(q=>q.y==0&&q.x>9?(q.x>50?Shape.Cell.Edge:Shape.Cell.Wet):bowl(q),20000,out op); Ok("flood finds the gap in the wall", op); fl=Shape.Flood(q=>Shape.Cell.Wet,5000,out op); Ok("flood on flat land gives up", op && fl.Count==5000);
  fl=Shape.Flood(q=>q.x==3?Shape.Cell.Stop:bowl(q),20000,out op); Ok("flood ends at other water", !op && fl.All(q=>q.x<3)); Ok("a source on high ground floods nothing", Shape.Flood(q=>Shape.Cell.Dry,9,out op).Count==0 && !op);
  var sq=new List<float2>{new float2(0,0),new float2(10,0),new float2(10,10),new float2(0,10)}; Ok("distance to the border", Math.Abs(Shape.ToBorder(sq,new float2(5,2))-2)<1e-4 && Math.Abs(Shape.ToBorder(sq,new float2(13,14))-5)<1e-4); Ok("distance to a line", Math.Abs(Shape.ToLine(new float2(0,0),new float2(0,0),new float2(3,4))-5)<1e-4 && Math.Abs(Shape.ToLine(new float2(0,0),new float2(10,0),new float2(20,0))-10)<1e-4);
  Console.WriteLine("shape failures: "+bad); return bad; } }
