using System; using System.Collections.Generic; using System.Linq; using Unity.Mathematics; using CityMcp;
static class T { static int bad; static void Ok(string n, bool c, string x="") { Console.WriteLine((c?"ok   ":"FAIL ")+n+" "+x); if(!c) bad++; }
 static float A(IList<float2> p) => Math.Abs(Shape.Area(p));
 static float Side(List<float2> p) { Shape.Bounds(p, out var lo, out var hi); return Math.Max(hi.x-lo.x, hi.y-lo.y); }
 // The parts cover the outline once: random points are in exactly one part when inside, in none outside.
 static string Cover(List<float2> o, List<List<float2>> parts, System.Random r) {
  Shape.Bounds(o, out var lo, out var hi); int miss=0, n=0;
  for (int i=0;i<4000;i++) { var q=lo+(hi-lo)*new float2((float)r.NextDouble(),(float)r.NextDouble()); if (Shape.ToBorder(o,q)<1f) continue; bool inside=Shape.Contains(o,q); int k=parts.Count(p=>Shape.Contains(p,q)); n++; if (k!=(inside?1:0)) miss++; }
  return miss==0 ? null : miss+" of "+n; }
 static int Main() {
  var r=new System.Random(3);
  var small=Split.Divide(Shape.Box(new float2(0,0),new float2(550,300),new float2(0,1)),"box"); Ok("under 600 m it is not split", small.parts.Count==0 && small.tooBig==null);
  var b=Shape.Box(new float2(100,100),new float2(1300,900),new float2(0,1)); var s=Split.Divide(b,"box");
  Ok("1200 x 800 m: 3 x 2 parts of 400 m", s.parts.Count==6 && s.parts.All(p=>Math.Abs(A(p)-160000)<50), string.Join(",", s.parts.Select(p=>A(p).ToString("0"))));
  Ok("  they cover the box once", Cover(b,s.parts,r)==null, Cover(b,s.parts,r));
  Ok("  numbered row by row", s.parts.Select(p=>p.Average(q=>q.y)).Zip(s.parts.Skip(1).Select(p=>p.Average(q=>q.y)),(x,y)=>y>=x-1).All(x=>x));
  var dir=math.normalize(new float2(0.6f,0.8f)); var rb=Shape.Box(new float2(-500,300),new float2(-500,300)+dir*1600+new float2(-dir.y,dir.x)*700,dir); var rs=Split.Divide(rb,"box");
  Ok("a turned box is split along its own sides into near squares", rs.parts.Count==8 && rs.parts.All(p=>p.Count==4 && Math.Abs(A(p)-140000)<100), string.Join(",", rs.parts.Select(p=>p.Count+":"+A(p).ToString("0"))));
  var big=Split.Divide(Shape.Box(new float2(0,0),new float2(2400,2000),new float2(0,1)),"box");
  Ok("2400 x 2000: too many 400 m parts, so they grow", big.parts.Count>0 && big.parts.Count<=12 && big.parts.All(p=>Side(p)<=801f), big.parts.Count+" parts, "+string.Join(",", big.parts.Select(p=>Side(p).ToString("0"))));
  var huge=Split.Divide(Shape.Box(new float2(0,0),new float2(4000,3000),new float2(0,1)),"box");
  Ok("4 x 3 km is too big: not split, and says how big it may be", huge.parts.Count==0 && huge.tooBig!=null && huge.tooBig.Contains("4 km by 3 km") && huge.tooBig.Contains("2.8 km") && huge.tooBig.Contains("up to 800 m") && huge.tooBig.Contains("1200 m across"), huge.tooBig);
  var c=Shape.Circle(new float2(200,-300),500); var cs=Split.Divide(c,"circle");
  Ok("a circle of 1 km: clipped parts, no slivers", cs.parts.Count>=4 && cs.parts.Count<=12 && cs.parts.All(p=>A(p)>=400*400/3f-1), cs.parts.Count+" parts, "+string.Join(",", cs.parts.Select(p=>A(p).ToString("0"))));
  Ok("  they cover the circle once", Cover(c,cs.parts,r)==null, Cover(c,cs.parts,r));
  Ok("  and add up to it", Math.Abs(cs.parts.Sum(A)/A(c)-1)<0.001);
  int odd=0, bads=0, slivers=0, split=0; string why="";
  for (int k=0;k<300;k++) { int n=r.Next(5,64); var p=Enumerable.Range(0,n).Select(i=>{ double t=2*Math.PI*i/n, d=200+r.NextDouble()*600; return new float2((float)(d*Math.Cos(t)),(float)(d*Math.Sin(t))); }).ToList(); if (k%2==1) p.Reverse();
    var x=Split.Divide(p,"freeform"); if (x.parts.Count==0) continue; if (x.parts.Count>12 || Math.Abs(x.parts.Sum(A)/A(p)-1)>0.002) { bads++; why=x.parts.Count+" "+x.parts.Sum(A)/A(p); }
    if (Cover(p,x.parts,r)!=null) odd++; split++; if (x.parts.Any(q=>A(q)<36000)) slivers++; }
  Ok("300 drawn outlines: at most 12 parts that add up to the outline", bads==0, why); Ok("  each point in exactly one part", odd<=3, odd+" outlines with a miss"); Ok("  few slivers are left where a merge would break the outline", slivers*10<=split, slivers+" of "+split);
  var j=Split.Join(new List<List<float2>>{s.parts[0],s.parts[1]}); Ok("two neighbours join into one rectangle", j!=null && j.Count==4 && Math.Abs(A(j)-320000)<50, j==null?"null":j.Count+" "+A(j));
  var l=Split.Join(new List<List<float2>>{s.parts[0],s.parts[1],s.parts[3]}); Ok("three make an L", l!=null && l.Count==6 && Math.Abs(A(l)-480000)<50, l==null?"null":l.Count+"");
  Ok("parts that do not touch do not join", Split.Join(new List<List<float2>>{s.parts[0],s.parts[2]})==null);
  var cj=Split.Join(cs.parts); Ok("all parts of the circle join back into the circle", cj!=null && Math.Abs(A(cj)/A(c)-1)<0.001, cj==null?"null":(A(cj)/A(c)).ToString());
  Console.WriteLine("failures: "+bad); return bad>0?1:0; } }
