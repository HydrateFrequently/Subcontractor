using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace CityMcp
{
    internal sealed class Call
    {
        public string id, name;
        /// <summary>Null when the model wrote something that is not JSON.</summary>
        public JObject args;
    }

    /// <summary>A finished answer. content: in the form of its API, as it goes back with the next request.</summary>
    internal sealed class Answer { public JArray content = new JArray(); public List<Call> calls = new List<Call>(); public string stop; }

    /// <summary>An answer while it comes in. The token counts are running totals; input is without the cached ones.</summary>
    internal sealed class Reading
    {
        public readonly Answer got = new Answer();
        public readonly SortedDictionary<int, JObject> blocks = new SortedDictionary<int, JObject>();
        public readonly Dictionary<int, StringBuilder> json = new Dictionary<int, StringBuilder>();
        public long input, write, read, output, seen;
        /// <summary>over: the API said that this is all. gap: the next text is a new paragraph.</summary>
        public bool over, gap;
        public Action<string> Show, Status;
        public Action Flush, Counted;
        public Func<bool> Any;
        public long All => input + write + read;
    }

    internal sealed class ApiError : Exception
    {
        public readonly bool again, tooLong;
        /// <summary>The API does not take this chat as it is. It would refuse every later prompt too.</summary>
        public bool refused;
        public readonly double wait;
        public ApiError(string m, bool again = false, double wait = 0, bool tooLong = false) : base(m) { this.again = again; this.wait = wait; this.tooLong = tooLong; }
    }

    /// <summary>
    /// How one kind of API is spoken: its requests, its stream and its errors. The agent itself is in Direct and is the same for all.
    /// No game types, so it can be tested outside the game.
    /// </summary>
    internal abstract class Wire
    {
        /// <summary>by: claude, openai or local. api and who: for messages to the player.</summary>
        public string by, api, who, root;
        /// <summary>Costs the player money, so the spending limit counts.</summary>
        public bool paid = true;
        /// <summary>No sign of life for so long means that the connection is dead.</summary>
        public virtual int SilenceMs => Direct.SilenceMs;
        /// <summary>A chat with more tokens than this goes on from its text alone: every step reads the whole chat again, so a long one is dear.</summary>
        public virtual long LongChat(Models.Model m) => 60000;
        public virtual bool Sees(Models.Model m) => true;
        /// <summary>Another model cannot read this chat's items, so it goes on from the text.</summary>
        public virtual bool OwnItems => false;
        /// <summary>Before each prompt. Returns why the model cannot work, or null.</summary>
        public virtual Task<string> Prepare(Models.Model m, string key, Action<string> status, CancellationToken stop) => Task.FromResult<string>(null);

        public abstract string Path { get; }
        public abstract void Sign(HttpRequestMessage q, string key, Models.Model m);
        public abstract JObject Body(Models.Model m, JArray messages);
        public abstract JObject User(string text);
        public abstract void Keep(JArray messages, Answer a);
        public abstract void Results(JArray messages, List<KeyValuePair<Call, JObject>> done, bool pictures);
        public abstract void Event(JObject e, Reading r);
        public abstract void Finish(Reading r);

        public HttpRequestMessage Request(HttpMethod method, string path, string key, string body, Models.Model m)
        {
            var q = new HttpRequestMessage(method, root + path);
            Sign(q, key, m);
            if (body != null) q.Content = new StringContent(body, new UTF8Encoding(false), "application/json");
            return q;
        }

        private static readonly Regex s_TooLong = new Regex("context_length_exceeded|exceed_context_size");

        public virtual ApiError Failed(int status, string body, HttpResponseHeaders h)
        {
            double wait = h.RetryAfter?.Delta?.TotalSeconds ?? 0;
            return new ApiError(Why(status, body), status == 429 || status == 408 || status >= 500, wait, s_TooLong.IsMatch(body ?? "")) { refused = status == 400 };
        }

        public string Why(int status, string body)
        {
            string text = null; bool known = false;
            try { var e = Json.Parse(body)["error"]; text = Json.Str(e?["message"]); known = text != null || Json.Str(e?["type"]) != null; } catch (Exception) { } // not from the API, for example a proxy
            if (status == 401) return paid ? "The API key was not accepted. It may be deleted or expired." : "This server asks for an API key. That is not supported for local models.";
            return known ? $"{api}: {Direct.Cut(text ?? "no reason given", 400)} (HTTP {status})" : $"Unexpected answer from the network, HTTP {status}.";
        }

        public static JObject Text(string s) => new JObject { ["type"] = "text", ["text"] = s };
        protected const string Blind = "(This model cannot look at pictures. Read the data with query_area, get_entity and get_terrain instead.)";
        protected const string NotJson = "The arguments were not valid JSON. Nothing was done.";
        /// <summary>For a call without readable arguments.</summary>
        public static JObject Unread() => new JObject { ["content"] = new JArray(Text(NotJson)), ["isError"] = true };
    }

    /// <summary>The Claude API: POST /v1/messages.</summary>
    internal class ClaudeWire : Wire
    {
        private const string Version = "2026-10-21", Beta = "thinking-display-updates-2026-08-18";
        protected const int MaxTokens = 32000;

        public ClaudeWire(string root) { by = "claude"; api = "Claude API"; who = "Claude"; this.root = root; }

        public override string Path => "/v1/messages";
        public override void Sign(HttpRequestMessage q, string key, Models.Model m)
        {
            q.Headers.Add("x-api-key", key);
            q.Headers.Add("anthropic-version", Version);
            if (m.notes && q.Method == HttpMethod.Post) q.Headers.Add("anthropic-beta", Beta);
        }

        public override JObject Body(Models.Model m, JArray messages) => new JObject
        {
            ["model"] = m.id,
            ["max_tokens"] = Models.ApiEffort == "xhigh" || Models.ApiEffort == "max" ? 64000 : MaxTokens, // the docs: leave room for thinking at those levels
            ["stream"] = true,
            ["thinking"] = m.notes ? new JObject { ["type"] = "adaptive", ["display"] = "updates" } : new JObject { ["type"] = "adaptive" },
            ["output_config"] = new JObject { ["effort"] = Models.ApiEffort },
            ["cache_control"] = Direct.CacheControl(), // moves along with the end of the chat
            ["tools"] = Mcp.ApiTools(),
            ["system"] = new JArray(new JObject { ["type"] = "text", ["text"] = Direct.Brief, ["cache_control"] = Direct.CacheControl() }),
            ["messages"] = messages
        };

        private static JObject Turn(string role, JArray content) => new JObject { ["role"] = role, ["content"] = content };
        public override JObject User(string text) => Turn("user", new JArray(Text(text)));
        public override void Keep(JArray messages, Answer a) => messages.Add(Turn("assistant", a.content));

        public override void Results(JArray messages, List<KeyValuePair<Call, JObject>> done, bool pictures) =>
            messages.Add(Turn("user", new JArray(done.Select(d =>
            {
                var content = new JArray(((JArray)d.Value["content"]).Select(x => Json.Str(x["type"]) == "image"
                    ? pictures ? new JObject { ["type"] = "image", ["source"] = new JObject { ["type"] = "base64", ["media_type"] = x["mimeType"], ["data"] = x["data"] } } : Text(Blind)
                    : Text(Json.Str(x["text"]) is string t && t != "" ? t : "(empty)")));
                var o = new JObject { ["type"] = "tool_result", ["tool_use_id"] = d.Key.id, ["content"] = content };
                if ((bool?)d.Value["isError"] == true) o["is_error"] = true;
                return o;
            }))));

        /// <summary>Claude's thinking comes as short notes for the player. Other models think aloud and at length.</summary>
        protected virtual bool ShowThinking => true;

        public override void Event(JObject e, Reading r)
        {
            int i = (int?)e["index"] ?? 0;
            switch (Json.Str(e["type"]))
            {
                case "message_start": Count(e["message"]?["usage"], r); break;
                case "content_block_start":
                    var start = (JObject)e["content_block"].DeepClone();
                    r.blocks[i] = start;
                    if (Json.Str(start["type"]) != "thinking" || ShowThinking) r.gap = r.Any(); // notes and answer are separate blocks
                    if (Json.Str(start["type"]) == "tool_use") { r.Flush(); r.json[i] = new StringBuilder(); r.Status((Json.Str(start["name"]) ?? "").Replace('_', ' ')); }
                    break;
                case "content_block_delta":
                    var b = r.blocks[i];
                    var d = e["delta"];
                    string piece;
                    switch (Json.Str(d["type"]))
                    {
                        case "text_delta": piece = Json.Str(d["text"]); b["text"] = Json.Str(b["text"]) + piece; r.Show(piece); break;
                        case "thinking_delta":
                            piece = Json.Str(d["thinking"]); b["thinking"] = Json.Str(b["thinking"]) + piece;
                            if (ShowThinking) r.Show(piece); else r.seen += piece?.Length ?? 0;
                            break;
                        case "signature_delta": b["signature"] = Json.Str(b["signature"]) + Json.Str(d["signature"]); break;
                        case "input_json_delta": piece = Json.Str(d["partial_json"]); r.json[i].Append(piece); r.seen += piece.Length; break;
                    }
                    break;
                case "content_block_stop": r.Flush(); break;
                case "message_delta": r.got.stop = Json.Str(e["delta"]?["stop_reason"]) ?? r.got.stop; Count(e["usage"], r); break;
                case "message_stop": r.over = true; break;
                case "error":
                    string kind = Json.Str(e["error"]?["type"]), text = Json.Str(e["error"]?["message"]);
                    throw new ApiError(api + ": " + Direct.Cut(text ?? "error", 400), kind == "overloaded_error" || kind == "api_error" || kind == "rate_limit_error");
            }
        }

        private static void Count(JToken u, Reading r) // running totals, not additions
        {
            if (u == null) return;
            r.input = (long?)u["input_tokens"] ?? r.input; r.write = (long?)u["cache_creation_input_tokens"] ?? r.write;
            r.read = (long?)u["cache_read_input_tokens"] ?? r.read; r.output = (long?)u["output_tokens"] ?? r.output;
            r.Counted();
        }

        /// <summary>The arguments of a tool call. A real API never sends broken ones, so there they count as a broken answer.</summary>
        protected virtual JObject Arguments(string json) => json == "" ? new JObject() : Json.Parse(json);

        public override void Finish(Reading r)
        {
            foreach (var p in r.blocks)
            {
                var b = p.Value;
                string type = Json.Str(b["type"]);
                if (type == "tool_use")
                {
                    var args = r.got.stop == "tool_use" && r.json.TryGetValue(p.Key, out var s) ? Arguments(s.ToString()) : null;
                    if (r.got.stop == "tool_use") b["input"] = args ?? new JObject();
                    r.got.calls.Add(new Call { id = Json.Str(b["id"]), name = Json.Str(b["name"]) ?? "", args = args });
                }
                if (type != "text" || Json.Str(b["text"]) != "") r.got.content.Add(b); // the API refuses empty text
            }
        }
    }

    /// <summary>
    /// A model on the player's own computer or network. Colibri, llama.cpp and Ollama all speak the Claude API's /v1/messages,
    /// each a part of it: no caching marks, no effort, and thinking as the model likes. Tested with all three, see README.
    /// </summary>
    internal sealed class LocalWire : ClaudeWire
    {
        public sealed class Served { public string id; public long context; public bool? sees; public bool ready; }

        public readonly List<Served> models;
        private readonly HttpClient m_Http;

        public LocalWire(string root, List<Served> models, HttpClient http) : base(root)
        {
            by = "local"; api = "Local model"; who = "The local model"; paid = false; this.models = models; m_Http = http;
        }

        /// <summary>Reading a long prompt can take many minutes on a normal computer. Stop ends it at any time.</summary>
        public override int SilenceMs => Math.Max(Direct.SilenceMs, Direct.SilenceMs * 15);
        private Served Of(Models.Model m) => models.FirstOrDefault(x => x.id == m.id);
        public override long LongChat(Models.Model m) => Of(m)?.context > 0 ? Of(m).context * 6 / 10 : base.LongChat(m);
        public override bool Sees(Models.Model m) => Of(m)?.sees == true;
        protected override bool ShowThinking => false;
        public override void Sign(HttpRequestMessage q, string key, Models.Model m) => q.Headers.Add("anthropic-version", "2023-06-01");

        public override JObject Body(Models.Model m, JArray messages) => new JObject
        {
            ["model"] = m.id,
            ["max_tokens"] = Of(m)?.context > 0 ? Math.Min(16000, Of(m).context / 4) : 16000,
            ["stream"] = true,
            ["tools"] = Mcp.ApiTools(),
            ["system"] = Direct.Brief,
            ["messages"] = messages
        };

        protected override JObject Arguments(string json) { try { return base.Arguments(json); } catch (JsonException) { return null; } }

        public override void Finish(Reading r)
        {
            base.Finish(r);
            foreach (var b in r.got.content.Where(b => Json.Str(b["type"]) == "thinking")) b["signature"] = Json.Str(b["signature"]) ?? ""; // Colibri wants one, llama.cpp may leave it out
        }

        /// <summary>The address as the player may type it: with or without http:// and /v1. Null when it is none.</summary>
        public static string Address(string typed)
        {
            typed = (typed ?? "").Trim();
            if (!typed.Contains("://")) typed = "http://" + typed;
            if (!Uri.TryCreate(typed, UriKind.Absolute, out var u) || (u.Scheme != "http" && u.Scheme != "https") || u.UserInfo != "" || u.Host == "" || u.Query != "" || u.Fragment != "") return null;
            return Regex.Replace(u.GetLeftPart(UriPartial.Path), "/+(v1/*)?$", "");
        }

        /// <summary>Asks for the models of a server. Null when there is none that chats.</summary>
        public static async Task<List<Served>> List(HttpClient http, string root, CancellationToken stop)
        {
            using (var r = await http.GetAsync(root + "/v1/models", stop).ConfigureAwait(false))
            {
                if ((int)r.StatusCode == 401) throw new ApiError("This server asks for an API key. That is not supported for local models.");
                if (!r.IsSuccessStatusCode) return null;
                JArray data;
                try { data = Json.Parse(await r.Content.ReadAsStringAsync().ConfigureAwait(false))["data"] as JArray; } catch (JsonException) { return null; } // some other program
                var list = (data ?? new JArray()).OfType<JObject>().Where(m => !string.IsNullOrEmpty(Json.Str(m["id"])) && !Json.Str(m["id"]).Contains("embed")
                    && (!(m["capabilities"] is JArray can) || can.Any(c => Json.Str(c) == "chat"))).Select(m => new Served
                    {
                        id = Json.Str(m["id"]),
                        context = Number(m["context_length"]) ?? Number((m["meta"] as JObject)?["n_ctx"]) ?? 0, // Colibri, llama.cpp
                        sees = (m["input_modalities"] as JArray ?? (m["architecture"] as JObject)?["input_modalities"] as JArray)?.Any(x => Json.Str(x) == "image")
                    }).ToList();
                return list.Count > 0 ? list : null;
            }
        }

        private static long? Number(JToken t) => t?.Type == JTokenType.Integer ? (long?)t : null;

        private async Task<JObject> Ask(string path, JObject body, CancellationToken stop)
        {
            using (var q = new HttpRequestMessage(body == null ? HttpMethod.Get : HttpMethod.Post, root + path) { Content = body == null ? null : new StringContent(body.ToString(Formatting.None), new UTF8Encoding(false), "application/json") })
            using (var r = await m_Http.SendAsync(q, stop).ConfigureAwait(false))
            {
                if (!r.IsSuccessStatusCode) return null;
                try { return Json.Parse(await r.Content.ReadAsStringAsync().ConfigureAwait(false)); } catch (JsonException) { return null; }
            }
        }

        /// <summary>
        /// Ollama gives a model only 4,096 tokens on most computers and cuts off the rest without a word, so the agent would not know its tools.
        /// Its list does not say so: the model has to be loaded first.
        /// </summary>
        public override async Task<string> Prepare(Models.Model m, string key, Action<string> status, CancellationToken stop)
        {
            var s = Of(m);
            if (s == null) return "Choose a model first.";
            if (s.ready) return null;
            bool ollama = false;
            if (s.context == 0 && Json.Str((await Ask("/api/version", null, stop).ConfigureAwait(false))?["version"]) != null)
            {
                ollama = true;
                var about = await Ask("/api/show", new JObject { ["model"] = m.id }, stop).ConfigureAwait(false);
                if (about?["capabilities"] is JArray can)
                {
                    s.sees = can.Any(c => Json.Str(c) == "vision");
                    if (!can.Any(c => Json.Str(c) == "tools")) return m.name + " cannot use tools, so it cannot work in the city. Choose another model.";
                }
                status("Loading " + m.name);
                await Ask("/api/generate", new JObject { ["model"] = m.id, ["stream"] = false }, stop).ConfigureAwait(false);
                var run = ((await Ask("/api/ps", null, stop).ConfigureAwait(false))?["models"] as JArray)?.FirstOrDefault(x => Json.Str(x["model"]) == m.id || Json.Str(x["name"]) == m.id);
                s.context = Number(run?["context_length"]) ?? 0; // a cloud model is not in this list
            }
            long need = (Direct.Brief.Length + Mcp.ApiTools().ToString(Formatting.None).Length) / 3 + Spare;
            if (s.context > 0 && s.context < need)
            {
                string why = $"{m.name} has room for {s.context:N0} tokens, but the city tools and a short chat need about {need:N0}. ";
                if (ollama) s.context = 0; // look again next time
                return why + (ollama ? "Set the context length to 64000 in Ollama's settings, or start it with OLLAMA_CONTEXT_LENGTH=64000." : "Start the server with a larger context, best 64000 or more.");
            }
            s.ready = true;
            return null;
        }

        /// <summary>Tokens for the chat itself and the answer. Changed only by tests.</summary>
        internal static long Spare = 8000;
    }

    /// <summary>OpenAI: POST /v1/responses. Its newest models use tools only there, not in the older chat completions. Nothing is stored at OpenAI: the whole chat goes along each time.</summary>
    internal sealed class OpenAiWire : Wire
    {
        public OpenAiWire(string root) { by = "openai"; api = "OpenAI"; who = "OpenAI"; this.root = root; }

        public override string Path => "/v1/responses";
        public override bool OwnItems => true; // the encrypted reasoning is for the model that wrote it
        public override void Sign(HttpRequestMessage q, string key, Models.Model m) => q.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);

        public override JObject Body(Models.Model m, JArray messages)
        {
            // As the first message and not as "instructions": those are not cached with the newest models.
            var input = new JArray(new JObject { ["role"] = "developer", ["content"] = new JArray(new JObject { ["type"] = "input_text", ["text"] = Direct.Brief }) });
            foreach (var x in messages) input.Add(x);
            return new JObject
            {
                ["model"] = m.id,
                ["max_output_tokens"] = 32000,
                ["stream"] = true,
                ["store"] = false,
                ["include"] = new JArray("reasoning.encrypted_content"),
                ["reasoning"] = new JObject { ["effort"] = "medium" },
                ["tools"] = new JArray(Mcp.ApiTools().Select(t => new JObject { ["type"] = "function", ["name"] = t["name"], ["description"] = t["description"], ["parameters"] = t["input_schema"], ["strict"] = false })),
                ["input"] = input
            };
        }

        public override JObject User(string text) => new JObject { ["role"] = "user", ["content"] = new JArray(new JObject { ["type"] = "input_text", ["text"] = text }) };
        public override void Keep(JArray messages, Answer a) { foreach (var x in a.content) messages.Add(x); }

        public override void Results(JArray messages, List<KeyValuePair<Call, JObject>> done, bool pictures)
        {
            foreach (var d in done)
            {
                bool bad = (bool?)d.Value["isError"] == true; // there is no field for it
                messages.Add(new JObject
                {
                    ["type"] = "function_call_output",
                    ["call_id"] = d.Key.id,
                    ["output"] = new JArray(((JArray)d.Value["content"]).Select(x => Json.Str(x["type"]) == "image"
                        ? new JObject { ["type"] = "input_image", ["image_url"] = "data:" + Json.Str(x["mimeType"]) + ";base64," + Json.Str(x["data"]) }
                        : new JObject { ["type"] = "input_text", ["text"] = (bad ? "Error: " : "") + (Json.Str(x["text"]) is string t && t != "" ? t : "(empty)") }))
                });
            }
        }

        public override void Event(JObject e, Reading r)
        {
            switch (Json.Str(e["type"]))
            {
                case "response.output_item.added":
                    if (Json.Str(e["item"]?["type"]) == "message") r.gap = r.Any();
                    if (Json.Str(e["item"]?["type"]) == "function_call") { r.Flush(); r.Status((Json.Str(e["item"]["name"]) ?? "").Replace('_', ' ')); }
                    break;
                case "response.output_text.delta": case "response.refusal.delta": r.Show(Json.Str(e["delta"])); break;
                case "response.function_call_arguments.delta": r.seen += Json.Str(e["delta"])?.Length ?? 0; break;
                case "response.output_item.done": r.Flush(); r.blocks[(int?)e["output_index"] ?? r.blocks.Count] = (JObject)e["item"].DeepClone(); break;
                case "response.completed": Count(e["response"]?["usage"], r); r.got.stop = "end_turn"; r.over = true; break;
                case "response.incomplete":
                    Count(e["response"]?["usage"], r);
                    string reason = Json.Str(e["response"]?["incomplete_details"]?["reason"]);
                    r.got.stop = reason == "max_output_tokens" ? "max_tokens" : reason == "content_filter" ? "refusal" : reason;
                    r.over = true;
                    break;
                case "response.failed": Count(e["response"]?["usage"] as JObject, r); throw Error(e["response"]?["error"]);
                case "error": throw Error(e["error"] as JObject ?? e);
            }
        }

        private ApiError Error(JToken e)
        {
            string code = Json.Str(e?["code"]);
            return new ApiError("OpenAI: " + Direct.Cut(Json.Str(e?["message"]) ?? code ?? "error", 400), code == "server_error" || code == "rate_limit_exceeded" || code == "slow_down" || code == "server_is_overloaded", 0, code == "context_length_exceeded");
        }

        private static void Count(JToken u, Reading r)
        {
            if (!(u is JObject)) return;
            var more = u["input_tokens_details"] as JObject;
            r.read = (long?)more?["cached_tokens"] ?? 0;
            r.write = (long?)more?["cache_write_tokens"] ?? 0;
            r.input = Math.Max(0, ((long?)u["input_tokens"] ?? 0) - r.read - r.write); // here the total has the cached ones in it
            r.output = (long?)u["output_tokens"] ?? 0;
            r.Counted();
        }

        public override void Finish(Reading r)
        {
            foreach (var item in r.blocks.Values)
            {
                r.got.content.Add(item);
                if (Json.Str(item["type"]) != "function_call") continue;
                JObject args = null;
                try { string s = Json.Str(item["arguments"]) ?? ""; args = s == "" ? new JObject() : Json.Parse(s); } catch (JsonException) { }
                r.got.calls.Add(new Call { id = Json.Str(item["call_id"]), name = Json.Str(item["name"]) ?? "", args = args });
            }
            if (r.got.stop == "end_turn" && r.got.calls.Count > 0) r.got.stop = "tool_use";
            // Reasoning without what it led to is refused in the next request.
            while (r.got.content.Count > 0 && Json.Str(r.got.content.Last["type"]) == "reasoning") r.got.content.Last.Remove();
        }

        /// <summary>OpenAI also answers 429 when there is no credit left. Trying again does not help then.</summary>
        public override ApiError Failed(int status, string body, HttpResponseHeaders h)
        {
            var f = base.Failed(status, body, h);
            string code = null;
            try { code = Json.Str(Json.Parse(body)["error"]?["code"]); } catch (Exception) { }
            double wait = h.TryGetValues("retry-after-ms", out var ms) && double.TryParse(ms.First(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double n) && n >= 0 ? n / 1000 : f.wait;
            bool no = h.TryGetValues("x-should-retry", out var v) && v.First() == "false" || status == 429 && wait == 0 && code != "rate_limit_exceeded" && code != "slow_down";
            return new ApiError(f.Message, f.again && !no, wait, f.tooLong) { refused = f.refused };
        }
    }
}
