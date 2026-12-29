using System; using System.Threading; using System.Threading.Tasks;
// Stands in for the Instachange mod in tests: the same class with canned answers. What a question asks for is its "junction".
namespace Instachange {
 public static class Api {
#if OLD
  public static int Version => 2;
#else
  public static int Version => 1;
#endif
  public static string Asked;
  const string kPlan = "{\"type\":\"Trumpet\",\"about\":\"a loop\",\"size_m\":[417,605],\"highest_road_m\":11,\"tightest_ramp_m\":62.5,\"steeper\":false,\"weaves\":false,\"settings_used\":{\"loop_radius\":62.5},\"nodes\":[{\"at\":[102.25,511.5,-340.125],\"joins\":\"4711:3\"},{\"at\":[130.5,512.75,-260.0]}],\"roads\":[{\"prefab\":\"Highway Oneway - 3 lanes\",\"from\":0,\"to\":1,\"curve\":[[102.25,511.5,-340.125],[111,511.9,-313],[120,512.3,-287],[130.5,512.75,-260.0]],\"flags\":{\"general\":4,\"left\":0,\"right\":2147483648},\"name\":\"A+\\t1/5\"}],\"remove\":[\"4708:1\"],\"lights\":[1],\"new_in_a_later_version\":7}";
  public static string Describe(string type) => "{\"types\":[" + string.Join(",", Array.ConvertAll(new[]{"Diamond","Cloverstack","Trumpet","Stack","Single point (SPUI)","Pinavia"}, n => "{\"name\":\""+n+"\",\"junction\":\"" + (n=="Trumpet"?"highway_ends":n=="Diamond"?"road_crosses":"highway_crosses") + "\",\"about\":\"x\",\"least\":60,\"most\":120,\"weaves\":false,\"settings\":[{\"name\":\"loop_radius\",\"about\":\"m\",\"least\":35,\"from\":40,\"usual\":50,\"most\":90}]}")) + "],\"settings\":[]}";
  public static async Task<string> Solve(string question, Action<string> better, CancellationToken stop) {
   Asked = question; await Task.Delay(20);
   if (question.Contains("\"wait\"")) { try { await Task.Delay(5000, stop); } catch (OperationCanceledException) { } return "{\"ok\":false,\"stopped\":true,\"plans\":[],\"refused\":[],\"faults\":[]}"; }
   if (question.Contains("\"hangs\"")) await Task.Delay(-1);
   if (question.Contains("\"blocks\"")) Thread.Sleep(6000);
   if (question.Contains("\"cancels\"")) { await Task.Delay(5000, stop); }
   if (question.Contains("\"no id\"")) return "{\"ok\":true,\"plans\":[" + kPlan.Replace("4708:1", "4708") + "]}";
   if (question.Contains("\"no node\"")) return "{\"ok\":true,\"plans\":[" + kPlan.Replace("4711:3", "x:3") + "]}";
   if (question.Contains("\"wrong\"")) return "{\"ok\":false,\"plans\":[],\"problems\":[{\"code\":\"question\",\"text\":\"no such junction\"},{\"code\":\"place\",\"text\":\"no such highway\"}]}";
   if (question.Contains("\"none\"")) return "{\"ok\":false,\"plans\":[],\"refused\":[{\"type\":\"Full Y\",\"code\":\"too_short\",\"text\":\"A- is 26 m too short\",\"missing_m\":26}],\"faults\":[\"Pinavia\"]}";
   if (question.Contains("\"nowhere\"")) return "{\"ok\":true,\"plans\":[" + kPlan.Replace("\"to\":1", "\"to\":9") + "]}";
   if (question.Contains("\"dark\"") || question.Contains("\"dark nowhere\"")) return "{\"ok\":true,\"plans\":[" + kPlan.Replace("\"nodes\":", "\"no_lights\":[" + (question.Contains("nowhere") ? 9 : 0) + "],\"ends\":[{\"setting\":\"x\"}],\"extremes\":{\"loop\":1.5},\"nodes\":") + "]}";
   if (question.Contains("\"garbage\"")) return "no";
   if (question.Contains("\"breaks\"")) throw new InvalidOperationException("broken");
   better("garbage"); better("{\"ok\":true,\"plans\":[" + kPlan + "]}");
   return "{\"ok\":true,\"stopped\":false,\"plans\":[" + kPlan + "," + kPlan.Replace("Trumpet", "Full Y") + "],\"refused\":[],\"faults\":[]}"; } } }
