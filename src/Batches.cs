using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace CityMcp
{
    /// <summary>Several calls of a tool in one. Each step of the agent rereads the whole chat, so fewer steps save many tokens.</summary>
    public static class Batches
    {
        /// <summary>A list of further calls in one: every step of the agent rereads the whole chat, so one call for a row of buildings is much cheaper than twenty.</summary>
        public static string More(string what) => "'more':{'type':'array','maxItems':30,'items':{'type':'object'},'description':'further " + what + " in the same call, each with the same fields as this one (prefab and dry_run may be left out: then they are this one\\u0027s). Done in order; stops at the first that fails.'},";

        public static Func<JObject, Task<object>> Wrap(string name, Func<JObject, Task<object>> run) => !Tools.Batched.Contains(name) ? run : async a =>
        {
            if (!(a["more"] is JArray more) || more.Count == 0) { a.Remove("more"); return await run(a); }
            if (more.Count > 30) throw new ToolError("\"more\" takes at most 30. Nothing was done.");
            var first = (JObject)a.DeepClone(); first.Remove("more");
            var calls = new List<JObject> { first };
            foreach (var m in more)
            {
                if (!(m is JObject o)) throw new ToolError("Each item of \"more\" must be an object. Nothing was done.");
                o = (JObject)o.DeepClone();
                if (o["more"] != null) throw new ToolError("An item of \"more\" cannot have its own \"more\". Nothing was done.");
                if (o["prefab"] == null && first["prefab"] != null) o["prefab"] = first["prefab"];
                if (o["dry_run"] == null && first["dry_run"] != null) o["dry_run"] = first["dry_run"];
                else if (o["dry_run"] != null && !JToken.DeepEquals(o["dry_run"], first["dry_run"] ?? false)) throw new ToolError("All items need the same dry_run. Nothing was done.");
                calls.Add(o);
            }
            var done = new JArray();
            foreach (var c in calls)
            {
                Work.Check();
                try { done.Add(JToken.FromObject(await run(c) ?? "done")); }
                catch (ToolError e) { return new JObject { ["done"] = done, ["failed"] = done.Count, ["error"] = e.Message, ["not_tried"] = calls.Count - done.Count - 1 }; }
                // A refused build is an answer with ok false and no error: the list stops there too, as it says.
                if (Refused(done[done.Count - 1])) return new JObject { ["done"] = done, ["failed"] = done.Count - 1, ["error"] = "the last item in done was refused, see there", ["not_tried"] = calls.Count - done.Count };
            }
            return new JObject { ["done"] = done };
        };

        /// <summary>Tools that do_steps may run. Building only: what undo takes back, and nothing that only looks.</summary>
        public static readonly string[] Steppable = { "build_road", "build_grid", "replace_road", "place_building", "set_zoning", "set_road_service", "add_upgrade" };

        /// <summary>do_steps: several tools in one call. All steps are checked before the first runs; one undo step for all (Tools wraps it).</summary>
        public static async Task<object> Steps(JObject a, Func<string, Tool> find, Action<Tool, JObject> known)
        {
            if (!(a["steps"] is JArray steps) || steps.Count == 0) throw new ToolError("\"steps\" needs 1 to 40 steps. Nothing was done.");
            if (steps.Count > 40) throw new ToolError("\"steps\" takes at most 40. Nothing was done.");
            var dry = a["dry_run"];
            var calls = new List<(Tool tool, JObject args)>();
            int n = 0;
            foreach (var x in steps)
            {
                n++;
                string name = (string)(x as JObject)?["tool"];
                var tool = find(name);
                if (tool == null || tool.step == null || Array.IndexOf(Steppable, name) < 0) throw new ToolError($"Step {n}: \"tool\" must be one of {string.Join(", ", Steppable)}. Nothing was done.");
                var args = ((x as JObject)?["args"] as JObject)?.DeepClone() as JObject ?? new JObject();
                if (args["dry_run"] != null && !JToken.DeepEquals(args["dry_run"], dry ?? false)) throw new ToolError($"Step {n}: dry_run is given once, for all steps. Nothing was done.");
                if (dry != null) args["dry_run"] = dry;
                try { known(tool, args); }
                catch (ToolError e) { throw new ToolError($"Step {n} ({name}): {e.Message}"); }
                calls.Add((tool, args));
            }
            var done = new JArray();
            foreach (var c in calls)
            {
                Work.Check();
                try { done.Add(new JObject { ["tool"] = c.tool.name, ["result"] = JToken.FromObject(await c.tool.step(c.args) ?? "done") }); }
                catch (ToolError e) { return new JObject { ["done"] = done, ["failed"] = done.Count, ["error"] = e.Message, ["not_tried"] = calls.Count - done.Count - 1 }; }
                if (Refused(done[done.Count - 1]["result"])) return new JObject { ["done"] = done, ["failed"] = done.Count - 1, ["error"] = "the last step in done was refused, see there", ["not_tried"] = calls.Count - done.Count };
            }
            return new JObject { ["done"] = done };
        }

        private static bool Refused(JToken result) => result is JObject o && o["ok"] != null && o["ok"].Type == JTokenType.Boolean && !(bool)o["ok"];

        public static JArray Several(JArray ids, Func<JObject, object> detail)
        {
            if (ids.Count == 0 || ids.Count > 20) throw new ToolError("\"ids\" takes 1 to 20 ids.");
            var all = new JArray();
            foreach (var id in ids)
            {
                try { all.Add(JToken.FromObject(detail(new JObject { ["id"] = id }))); }
                catch (ToolError e) { all.Add(new JObject { ["id"] = id, ["error"] = e.Message }); }
            }
            return all;
        }

    }
}
