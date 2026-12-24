using System; using System.Collections.Generic; using System.Linq; using Unity.Mathematics; using CityMcp;
// Which ends of a network reach which others by the direction of the roads, and where drivers have too little room.
static class W { static int bad; static void Ok(string n, bool c, object x=null) { Console.WriteLine((c?"ok   ":"FAIL ")+n+" "+x); if(!c) bad++; }
 static Ways.Link<string> L(string s, float length=100f) { var p=s.Split('>'); return new Ways.Link<string>(p[0],p[1],length); }
 static Ways.End<string> E(string name, string enter, string leave) => new Ways.End<string>{ name=name, enters=enter!=null, leaves=leave!=null, enter=enter, leave=leave };
 static Ways.Mouth<string> M(string n, float x, float z, float2 away, bool enters, bool leaves) => new Ways.Mouth<string>{ node=n, at=new float2(x,z), away=away, enters=enters, leaves=leaves, name=n };
 static int Main() {
  // A trumpet: the highway west to east (we..) and back (ew..), and one that ends on it from the south (S in, s out).
  var trumpet=new List<Ways.Link<string>>{ L("wi>a"),L("a>b"),L("b>eo"), L("ei>c"),L("c>d"),L("d>wo"), L("a>so"),L("c>so"), L("si>b"),L("si>d") };
  var ends=new List<Ways.End<string>>{ E("W","wi","wo"),E("E","ei","eo"),E("S","si","so") };
  Ok("a whole interchange has no gap", Ways.Missing(trumpet,ends).Count==0);
  var less=trumpet.Where(l=>!(l.from=="si"&&l.to=="d")).ToList(); var gaps=Ways.Missing(less,ends);
  Ok("a ramp less is one gap, by name", gaps.Count==1&&gaps[0].text=="S to W", string.Join(", ",gaps.Select(g=>g.text)));
  var cut=trumpet.Where(l=>l.to!="so").ToList(); gaps=Ways.Missing(cut,ends);
  Ok("nothing reaches S: one line, not one for each end", gaps.Count==2&&string.Join("|",Ways.Told(gaps,ends))=="anything to S", string.Join("|",Ways.Told(gaps,ends)));
  Ok("one gap stays as it is", string.Join("|",Ways.Told(Ways.Missing(less,ends),ends))=="S to W");
  Ok("a single carriageway only needs its own direction", Ways.Missing(new[]{L("i>o")},new[]{E("A","i",null),E("B",null,"o")}).Count==0 && Ways.Missing(new[]{L("o>i")},new[]{E("A","i",null),E("B",null,"o")}).Count==1);
  Ok("a two-way road is two links", Ways.Missing(new[]{L("a>b"),L("b>a")},new[]{E("A","a","a"),E("B","b","b")}).Count==0);
  Ok("what is reached", Ways.From(trumpet,new[]{"si"}).SetEquals(new[]{"si","b","eo","d","wo"}));
  // Pairs.
  var s=new float2(0,-1); var e=new float2(1,0);
  var pair=Ways.Pair(new[]{ M("si",13,-500,s,true,false), M("so",-13,-500,s,false,true), M("ro",500,0,e,false,true), M("two",900,0,e,true,true) });
  Ok("two carriageways are one end; a ramp and a two-way road stay by themselves", pair.Count==3&&pair[0].enter=="si"&&pair[0].leave=="so"&&!pair.Single(p=>p.name=="ro").enters&&pair.Single(p=>p.name=="two").enters);
  Ok("the nearest partner is taken", Ways.Pair(new[]{ M("i",0,0,s,true,false), M("far",60,0,s,false,true), M("o",25,0,s,false,true) }).Any(p=>p.enter=="i"&&p.leave=="o"&&p.enters&&p.leaves));
  Ok("ends that point different ways are no pair", Ways.Pair(new[]{ M("i",0,0,s,true,false), M("o",25,0,e,false,true) }).Count==2);
  // Weaving.
  var clover=new List<Ways.Link<string>>{ L("a>in"),L("loop>in"),L("in>m",70),L("m>out",50),L("out>b"),L("out>loop2") };
  var w=Ways.Short(clover); Ok("an entry 120 m before an exit weaves", w.Count==1&&w[0].weave&&w[0].from=="in"&&w[0].to=="out"&&Math.Abs(w[0].length-120)<0.1, w.Count+" "+(w.Count>0?w[0].length:0));
  Ok("with 420 m it does not", Ways.Short(new[]{ L("a>in"),L("r>in"),L("in>out",420),L("out>b"),L("out>c") }).Count==0);
  Ok("an exit before the entry does not", Ways.Short(new[]{ L("a>out"),L("out>in",200),L("out>x"),L("y>in"),L("in>b") }).Count==0);
  w=Ways.Short(new[]{ L("a>b",80),L("b>out",20),L("out>c"),L("out>d") }); Ok("a 20 m piece just before a split is told", w.Count==1&&!w[0].weave&&w[0].to=="out"&&w[0].length==20);
  Ok("a ring of one-way roads ends", Ways.Short(new[]{ L("a>b",10),L("b>c",10),L("c>a",10),L("x>a",10) },1e6f).Count==0);
  var big=Enumerable.Range(0,20000).Select(i=>new Ways.Link<int>(i,i+1,10)).ToList(); var clock=System.Diagnostics.Stopwatch.StartNew(); Ways.Short(big); Ways.Missing(big,new[]{new Ways.End<int>{name="a",enters=true,enter=0},new Ways.End<int>{name="b",leaves=true,leave=20000}}); Ok("20,000 roads are quick", clock.ElapsedMilliseconds<500, clock.ElapsedMilliseconds+" ms");
  Console.WriteLine("ways failures: "+bad); return bad; } }
