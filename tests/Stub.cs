// Runs the real HTTP, MCP, login, chat and work-queue code outside the game with stub tools.
using System; using System.Collections.Generic; using System.Diagnostics; using System.Linq; using System.Threading; using System.Threading.Tasks; using Newtonsoft.Json.Linq;
namespace CityMcp {
  public sealed class Config { public int port; public bool hardmode, codex; public int hardmodeRate=10000; public string model="claude-opus-5-6", appModel="", agent="", agentTitle="", codexModel="", openAiModel="gpt-6.2-sol", localModel="", localUrl=""; public double spendLimitUsd=2; public static string Dir => Environment.GetEnvironmentVariable("MOD_DIR") ?? "."; public void Save(){} }
  public class Log { public static int lines; public void Info(object o){} public void Warn(object o){ lines++; Console.Error.WriteLine(o); } public void Error(object o){ Warn(o); } public void Error(Exception e, object o){ Warn(o+" "+e.Message); } }
  public static class Mod { public static Log log = new Log(); public static Config config = new Config(); }
  public static class Tools {
    public static string stuck=""; public static readonly List<string> done=new List<string>(), order=new List<string>();
    public static readonly List<string> job=new List<string>();
    public static int steps, restored; public static long fee;
    static Tool T(string n, Func<JObject, Task<object>> f) => new Tool { name=n, description=n, schema=JObject.Parse("{\"type\":\"object\",\"properties\":{},\"additionalProperties\":true}"), run=f };
    static Task<object> Throw(Exception e) { throw e; }
    // Same shape as build_road and run_simulation: main-thread steps with waiting between them, and something to put back.
    static async Task<object> Steps(JObject a) {
      try { for (int i=0;i<20;i++) { await Work.Run<object>(() => { steps++; return null; }); await Task.Delay(100); } }
      finally { await Work.Run<object>(() => { restored++; return null; }, true); }
      return "all"; }
    public static IEnumerable<Tool> All() => new[] {
      T("get_city", a => Work.Run<object>(() => new { name="Testville", population=1234, nothing=(string)null })),
      T("numbers", a => Work.Run<object>(() => new { list=new object[]{240.0,0.5,-3f,0.1f,1e300}, o=new JObject{["x"]=12.0} })),
      T("fail", a => Throw(new ToolError("expected failure"))),
      T("crash", a => Throw(new NullReferenceException())),
      T("steps", Steps), new Tool { name="build", description="build", queued=true, schema=JObject.Parse("{\"type\":\"object\",\"properties\":{},\"additionalProperties\":true}"), run=Steps },
      T("change", a => Undo.Track("change", async () => { string n=(string)a["n"]; var u=Undo.Current; if ((bool?)a["lost"]==true) Undo.Lost(u, "demolished buildings", 2); for (int i=1;i<=((int?)a["parts"]??0);i++) { string k=n+i; done.Add(k); Undo.Add(u, k+" removed", () => Work.Run(() => { if (stuck==k) return new UndoResult { done=false, why="OverlapExisting" }; if (stuck=="halt") throw Work.Stopped; order.Add(k); done.Remove(k); return new UndoResult { cost=-1 }; })); }
        if ((bool?)a["back"]==true) { var r=await Undo.Revert(u); return new { r.undone, r.failed, still=Undo.Current==u }; } if ((bool?)a["slow"]==true) await Task.Delay(1500); return "ok"; })),
      T("undo_last", a => (bool?)a["list"]==true ? Task.FromResult(Undo.Show()) : Undo.Last((int?)a["count"]??1, (bool?)a["forget"]==true)),
      new Tool { name="strict", description="strict", schema=JObject.Parse("{\"type\":\"object\",\"properties\":{\"dry_run\":{\"type\":\"boolean\"},\"ids\":{\"type\":\"array\"},\"points\":{\"type\":\"array\",\"items\":{\"type\":\"object\",\"properties\":{\"x\":{\"type\":\"number\"},\"elevation\":{\"type\":\"number\"}}}},\"x\":{\"type\":\"number\"},\"name\":{\"type\":\"string\"}}}"), run=a => Task.FromResult<object>("ran") },
      T("late", a => Undo.Track("late", async () => { await Task.Delay(700); return "ok"; })),
      new Tool { name="paint", description="paint", writes=true, schema=JObject.Parse("{\"type\":\"object\",\"properties\":{\"dry_run\":{\"type\":\"boolean\"}}}"), run=a => Task.FromResult<object>("painted") },
      T("image", a => Task.FromResult<object>(new ImageResult { jpeg=Environment.GetEnvironmentVariable("STUB_JPEG") is string pic ? System.IO.File.ReadAllBytes(pic) : new byte[]{1,2,3} })) };
  }
  static class P { static void Main(string[] a) {
    Jobs.Patience = 700;
    Chat.Started = o => { lock (Tools.job) Tools.job.Add("start:"+o["text"]); }; Chat.Ended = (how,r) => { lock (Tools.job) Tools.job.Add("end:"+how+":"+r); }; Mcp.Called = (t,x,r,ms) => { lock (Tools.job) Tools.job.Add("tool:"+t+":"+(r["isError"]!=null)); };
    new HttpServer(new Config { port=int.Parse(a[0]) }).Start();
    new Thread(() => { var w=new Stopwatch(); for (;;) { w.Restart(); Work.Step(2, w); Thread.Sleep(2); } }) { IsBackground=true }.Start();
    ChatLog.Dir = Environment.GetEnvironmentVariable("CHAT_LOGS"); Chat.FindOld();
    { string u=Environment.GetEnvironmentVariable("CLAUDE_API"); if (u!=null) { Direct.Claude=u; Direct.OpenAi=u; Direct.Ports=(Environment.GetEnvironmentVariable("LOCAL_PORTS") ?? "1").Split(',').Select(int.Parse).ToArray(); { string x=Environment.GetEnvironmentVariable("SPARE"); if (x!=null) LocalWire.Spare=long.Parse(x); } Direct.Second=20; Direct.SilenceMs=int.Parse(Environment.GetEnvironmentVariable("SILENCE") ?? "1500"); Direct.Load(); } }
    Console.WriteLine("ready");
    for (string l; (l=Console.ReadLine())!=null;) {
      if (l.StartsWith("prefabs ")) { var list=l.Substring(8); if (list=="broken") Chat.Catalog=() => throw new InvalidOperationException("x"); else Chat.Catalog=() => list=="none" ? null : JObject.Parse(list); } else if (l=="hard") Mod.config.hardmode=true; else if (l=="pair") Pairing.Begin(); else if (l=="cancel") Pairing.Cancel(); else if (l.StartsWith("allow ")) Pairing.Allow(l.Substring(6)); else if (l=="revoke") Pairing.RevokeAll(); else if (l.StartsWith("skip ")) Pairing.TestOffset+=double.Parse(l.Substring(5)); else if (l.StartsWith("send ")) Chat.Send(l.Substring(5)); else if (l=="sel") Chat.SetSelection(new JObject{["shape"]="box"}, "box, 1.0 ha", true); else if (l=="open") Chat.SetSelection(new JObject{["shape"]="box"}, "box, 1.0 ha", false); else if (l=="unsel") Chat.SetSelection(null, "", true); else if (l=="stop") Chat.Stop(); else if (l.StartsWith("wait ")) Work.Waiting=l.Substring(5); else if (l=="nowait") Work.Waiting=null; else if (l.StartsWith("stuck")) Tools.stuck=l.Substring(5).Trim(); else if (l=="newcity") Undo.Clear(); else if (l=="clear") Chat.Clear(); else if (l=="history") Chat.LoadOld(); else if (l=="continue") Chat.Continue(); else if (l.StartsWith("unqueue ")) Chat.Unqueue(l.Substring(8)); else if (l.StartsWith("key ")) Direct.SetKey(l.Substring(4)); else if (l=="api") Direct.Connect("claude"); else if (l=="forget") Direct.Forget("claude"); else if (l.StartsWith("api ")) Direct.Connect(l.Substring(4)); else if (l.StartsWith("forget ")) Direct.Forget(l.Substring(7)); else if (l.StartsWith("local")) Direct.Local(l.Substring(5).Trim()); else if (l.StartsWith("model")) Models.Choose(l.Substring(5).Trim()); else if (l.StartsWith("saved ")) Mod.config.model=l.Substring(6); else if (l=="agents") Agents.Look(); else if (l=="agent" || l.StartsWith("agent ")) Agents.Choose(l.Substring(5).Trim()); else if (l=="more") Direct.More(); else if (l=="rules") Rules.Refresh(); else if (l.StartsWith("saverule ")) Rules.Save(l.Substring(9)); else if (l.StartsWith("removerule ")) Rules.Remove(l.Substring(11)); else if (l.StartsWith("limit ")) Mod.config.spendLimitUsd=double.Parse(l.Substring(6), System.Globalization.CultureInfo.InvariantCulture); else if (l=="flush") ChatLog.Flush(3000); else if (l=="office free") { Contract.Required=false; Contract.Office="none"; Chat.Touch(); } else if (l=="office broken") { Contract.Required=false; Contract.Office="locked"; Chat.Touch(); } else if (l.StartsWith("office ")) { Contract.Required=true; Contract.Office=l.Substring(7); Chat.Touch(); }
      { string q=Chat.NextQueued(); if (q!=null) Chat.Send(q); } Pairing.Tick(); var s=JObject.Parse(Chat.Snapshot(Chat.Connected)); s["steps"]=Tools.steps; s["rules"]=JObject.Parse(Rules.Snapshot()); Tools.fee+=Fee.Take(); s["fee"]=Tools.fee; s["restored"]=Tools.restored; s["log"]=Log.lines; lock (Tools.job) s["job"]=new JArray(Tools.job); s["built"]=string.Join(",",Tools.done); s["order"]=string.Join(",",Tools.order); Console.WriteLine(s.ToString(Newtonsoft.Json.Formatting.None)); } } }
}
