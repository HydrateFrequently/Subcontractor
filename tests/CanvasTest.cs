using System; using System.IO; using System.Linq; using Unity.Mathematics; using CityMcp;
static class C { static int bad; static void Ok(string n, bool c, string x="") { Console.WriteLine((c?"ok   ":"FAIL ")+n+" "+x); if(!c) bad++; }
 static int Main() {
  Func<Canvas,int,int,int> at=(v,x,y)=>v.px[(y*v.size+x)*4]<<16|v.px[(y*v.size+x)*4+1]<<8|v.px[(y*v.size+x)*4+2];
  Func<Canvas,int,int> count=(v,rgb)=>{int n=0; for(int y=0;y<v.size;y++) for(int x=0;x<v.size;x++) if(at(v,x,y)==rgb) n++; return n;};
  var c=new Canvas(200,new float2(1000,-500),100); // 1 m per pixel
  c.Polygon(new[]{new float2(950,-550),new float2(1000,-550),new float2(1000,-530),new float2(950,-530)},0xFF0000);
  Ok("rectangle covers 50 x 20",count(c,0xFF0000)==1000,count(c,0xFF0000)+" px"); Ok("south is the first row",at(c,60,55)==0xFF0000&&at(c,60,145)==0); Ok("east is right",at(c,140,55)==0);
  var l=new Canvas(200,new float2(0,0),100); l.Line(new[]{new float2(-80,0),new float2(80,0)},10,0x00FF00); int n2=count(l,0x00FF00); Ok("line width in metres",n2>=1600&&n2<=1660,n2+" px");
  l.Line(new[]{new float2(0,-90),new float2(0,90)},0,0x0000FF,1f); Ok("thin line still visible",count(l,0x0000FF)>=170);
  var r=new System.Random(3); for(int i=0;i<3000;i++){ var p=Enumerable.Range(0,r.Next(2,6)).Select(_=>new float2((float)(r.NextDouble()*2000-1000),(float)(r.NextDouble()*2000-1000))).ToArray(); l.Polygon(p,0x123456,0.5f); l.Line(p,20,0x654321); } Ok("shapes outside the picture are safe",true);
  Plan(); Console.WriteLine("canvas failures: "+bad); return bad; }

 // A made-up network with crowded names. With CANVAS_OUT set, the pictures are written there to look at.
 static Overlay Sample() {
  var o=new Overlay(); Action<string,float,float[]> line=(kind,off,xz)=>{ var p=new float2[xz.Length/2]; for(int i=0;i<p.Length;i++) p[i]=new float2(xz[2*i]+off,xz[2*i+1]+off); o.lines.Add(new Overlay.Line{points=p,kind=kind,width=11}); };
  Action<string,float,float,bool> mark=(n,x,z,bad)=>o.marks.Add(new Overlay.Mark{at=new float2(x,z),label=n,problem=bad});
  foreach (float off in new[]{0f,26f}) { line("road",off,new float[]{-2100,0,-1500,60,-600,0}); line("road",off,new float[]{-600,0,300,-20}); line("bridge",off,new float[]{300,-20,700,0}); line("road",off,new float[]{700,0,2000,0});
   line("road",off,new float[]{-600,1400,-600,0}); line("tunnel",off,new float[]{-600,0,-620,-700}); line("road",off,new float[]{-620,-700,-600,-1400}); line("road",off,new float[]{800,0,850,-600,800,-1500}); }
  Action<float,float,float> ring=(x,z,r)=>{ var p=new float2[24]; for(int i=0;i<24;i++) p[i]=new float2(x+r*(float)Math.Cos(i*Math.PI/12),z+r*(float)Math.Sin(i*Math.PI/12)); o.outlines.Add(p); };
  ring(-600,0,300); ring(800,0,220); ring(-600,750,160);
  mark("W",-2100,0,false); mark("X",-600,0,false); mark("T",800,0,true); mark("E",2000,0,false); mark("N",-600,1400,false); mark("S",-600,-1400,false); mark("city1",-600,750,false); mark("Point A",-590,820,false); mark("Point B",-520,760,false); mark("P\u00e5skberga norra",-680,700,false); mark("Point AB",-560,690,false); mark("end of the road",800,-1500,false); mark("g y p q j (3/4), 12:30",820,-120,true); return o; }
 static void Save(Canvas v, string name) { string dir=Environment.GetEnvironmentVariable("CANVAS_OUT"); if (dir==null) return; using (var f=File.Create(Path.Combine(dir,name))) { var h=System.Text.Encoding.ASCII.GetBytes("P6 "+v.size+" "+v.size+" 255\n"); f.Write(h,0,h.Length); for(int y=v.size-1;y>=0;y--) for(int x=0;x<v.size;x++) f.Write(v.px,(y*v.size+x)*4,3); } }
 static Canvas Paint(Overlay o, out float2 c, out float r) { Canvas.Frame(o,out c,out r); var v=new Canvas(640,c,r); for(int y=0;y<640;y++) for(int x=0;x<640;x++) v.Set(x,y,x>350&&x<420?0x4A90C8:0xB0C8A5); v.Line(new[]{new float2(-2100,-1600),new float2(-2100,1600)},30,0xE08A2E); v.Line(new[]{new float2(-600,780),new float2(2000,900)},16,0x3C3F45); v.Plan(o); return v; }
 static void Plan() {
  float2 c; float r; var o=Sample(); var v=Paint(o,out c,out r); Save(v,"plan.ppm");
  Ok("all of the plan is in the picture, with room around it", o.marks.All(m=>math.all(math.abs(m.at-c)<r*0.95f))&&r<2700, c+" "+r);
  var labels=o.marks.Select(m=>new Canvas.Label{at=m.at,text=Canvas.Plain(m.label)}).ToList(); var b=v.Spread(labels,o.lines.Select(l=>l.points).ToList(),2);
  Ok("every name has a place", b.All(x=>x.z>0)); bool apart=true, inside=true, free=true;
  for(int i=0;i<b.Length;i++) { inside&=b[i].x>=0&&b[i].y>=0&&b[i].z<=640&&b[i].w<=640; for(int j=0;j<i;j++) apart&=!(b[i].x<b[j].z&&b[i].z>b[j].x&&b[i].y<b[j].w&&b[i].w>b[j].y); foreach(var m in o.marks) { var q=v.Pixel(m.at); free&=!(q.x>b[i].x&&q.x<b[i].z&&q.y>b[i].y&&q.y<b[i].w); } }
  Ok("names do not cover each other", apart); Ok("names are inside the picture", inside); Ok("names do not cover a mark", free);
  Ok("the colours of the plan are there", count1(v,Canvas.kPlanned)>1000&&count1(v,Canvas.kBridge)>100&&count1(v,Canvas.kTunnel)>50&&count1(v,Canvas.kProblem)>100);
  Ok("accents go, other letters become ?", Canvas.Plain("P\u00e5sk \u4e2d")=="Pask ?"); Ok("a long name is cut", Canvas.Plain(new string('a',60)).Length==28);
  Ok("letters stand upright: L has its foot at the south", ((Func<bool>)(()=>{ var t=new Canvas(20,default(float2),10); t.Text(2,2,"L",1,0xFF0000); return at1(t,6,4)==0xFF0000&&at1(t,2,10)==0xFF0000&&at1(t,6,10)==0; }))());
  Canvas.Frame(new Overlay(),out c,out r); Ok("an empty plan is not an error", r>0);
  var far=new Overlay(); far.marks.Add(new Overlay.Mark{at=new float2(-9000,0),label="A"}); far.marks.Add(new Overlay.Mark{at=new float2(9000,0),label="B"}); Canvas.Frame(far,out c,out r); Ok("never wider than the map",r==7168f); Paint(far,out c,out r);
  var many=new Overlay(); for(int i=0;i<60;i++) many.marks.Add(new Overlay.Mark{at=new float2(i%8*60,i/8*60),label="node "+i}); var clock=System.Diagnostics.Stopwatch.StartNew(); v=Paint(many,out c,out r); Save(v,"many.ppm"); Ok("60 names in a small place take under a second", clock.ElapsedMilliseconds<1000, clock.ElapsedMilliseconds+" ms");
 }
 static int at1(Canvas v,int x,int y) => v.px[(y*v.size+x)*4]<<16|v.px[(y*v.size+x)*4+1]<<8|v.px[(y*v.size+x)*4+2];
 static int count1(Canvas v,int rgb) { int n=0; for(int y=0;y<v.size;y++) for(int x=0;x<v.size;x++) if(at1(v,x,y)==rgb) n++; return n; } }
