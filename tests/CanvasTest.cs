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
  Console.WriteLine("canvas failures: "+bad); return bad; } }
