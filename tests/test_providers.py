"""The agent inside the mod with OpenAI and with local model servers, all of them fakes. No network, no key, no cost. python3 tests/test_providers.py stub.exe
The fakes answer like the real ones: OpenAI as in its documentation, the local ones as Colibri, llama.cpp and Ollama did on 2026-12-22."""
import json, os, pathlib, socket, subprocess, sys, tempfile, threading, time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
KEY = "sk-proj-" + "x" * 40; CLAUDE = "sk-ant-api03-" + "y" * 40; bad = 0
def ok(name, cond, extra=""):
    global bad
    print(("ok   " if cond else "FAIL ") + name, "" if cond else extra); bad += not cond

class Fake(BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"
    def log_message(self, *a): pass
    def send(self, code, o, **h):
        d = json.dumps(o).encode(); self.send_response(code); self.send_header("Content-Length", str(len(d)))
        for k, v in h.items(): self.send_header(k.replace("_", "-"), v)
        self.end_headers(); self.wfile.write(d)
    def do_GET(self):
        s = self.server; s.gets.append((self.path, dict(self.headers)))
        r = s.answers.get(self.path); self.send(*(r(self) if callable(r) else r or (404, {"error": {"message": "no such path"}})))
    def do_POST(self):
        s = self.server; body = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
        if self.path in s.answers: s.gets.append((self.path, body)); r = s.answers[self.path]; return self.send(*(r(body) if callable(r) else r))
        s.seen.append((self.path, dict(self.headers), body)); step = s.plan.pop(0) if s.plan else []
        if isinstance(step, tuple): return self.send(*step[:2], **(step[2] if len(step) > 2 else {}))
        self.send_response(200); self.send_header("Content-Type", "text/event-stream"); self.send_header("Connection", "close"); self.end_headers(); self.close_connection = True
        try:
            for e in step:
                if callable(e): e(); continue
                self.wfile.write(f"event: {e['type']}\ndata: {json.dumps(e)}\n\n".encode()); self.wfile.flush()
        except OSError: pass
def fake(**answers):
    s = ThreadingHTTPServer(("127.0.0.1", 0), Fake); s.daemon_threads = True; s.gets, s.seen, s.plan, s.answers = [], [], [], {}; threading.Thread(target=s.serve_forever, daemon=True).start(); return s
def port(s): return s.server_port

# ---- OpenAI's stream ----
def say(i, t, phase="final_answer"):
    it = {"type": "message", "id": f"msg_{i}", "role": "assistant", "status": "completed", "phase": phase, "content": [{"type": "output_text", "text": t, "annotations": []}]}
    return [{"type": "response.output_item.added", "output_index": i, "item": {**it, "content": []}}] + [{"type": "response.output_text.delta", "output_index": i, "item_id": it["id"], "content_index": 0, "delta": p} for p in (t[:3], t[3:])] + [{"type": "response.output_item.done", "output_index": i, "item": it}]
def reason(i): return [{"type": "response.output_item.added", "output_index": i, "item": {"type": "reasoning", "id": f"rs_{i}", "summary": [], "encrypted_content": "par"}}, {"type": "response.output_item.done", "output_index": i, "item": {"type": "reasoning", "id": f"rs_{i}", "summary": [], "encrypted_content": "SECRET"}}]
def call(i, name, args, id):
    it = {"type": "function_call", "id": f"fc_{i}", "call_id": id, "name": name, "arguments": args if isinstance(args, str) else json.dumps(args), "status": "completed"}
    return [{"type": "response.output_item.added", "output_index": i, "item": {**it, "arguments": ""}}, {"type": "response.function_call_arguments.delta", "output_index": i, "item_id": it["id"], "delta": it["arguments"]}, {"type": "response.output_item.done", "output_index": i, "item": it}]
def oa(*items, end="response.completed", inp=1000, cached=0, write=0, out=100, **more):
    return [{"type": "response.created", "response": {}}] + sum(items, []) + [{"type": end, "response": {"usage": {"input_tokens": inp, "input_tokens_details": {"cached_tokens": cached, "cache_write_tokens": write}, "output_tokens": out}, **more}}]
# ---- the local servers' stream ----
def text(i, t): return [{"type": "content_block_start", "index": i, "content_block": {"type": "text", "text": ""}}, {"type": "content_block_delta", "index": i, "delta": {"type": "text_delta", "text": t}}, {"type": "content_block_stop", "index": i}]
def think(i, t): return [{"type": "content_block_start", "index": i, "content_block": {"type": "thinking", "thinking": ""}}, {"type": "content_block_delta", "index": i, "delta": {"type": "thinking_delta", "thinking": t}}, {"type": "content_block_stop", "index": i}]
def tool(i, name, args, id): return [{"type": "content_block_start", "index": i, "content_block": {"type": "tool_use", "id": id, "name": name}}, {"type": "content_block_delta", "index": i, "delta": {"type": "input_json_delta", "partial_json": args}}, {"type": "content_block_stop", "index": i}]
def lo(*b, stop="end_turn", inp=1000, out=50): return [{"type": "message_start", "message": {"usage": {"input_tokens": 0, "output_tokens": 0}}}, {"type": "ping"}] + sum(b, []) + [{"type": "message_delta", "delta": {"stop_reason": stop}, "usage": {"input_tokens": inp, "output_tokens": out}}, {"type": "message_stop"}]

offered = ["gpt-6.3-astra", "gpt-6.2-sol", "gpt-6.1-terra", "gpt-6-luna", "gpt-image-3", "gpt-9-sol"]
ai = fake(); ai.answers = {"/v1/models": lambda q: (200, {"object": "list", "data": [{"id": m, "object": "model"} for m in offered]}) if q.headers.get("Authorization") == "Bearer " + KEY else (401, {"error": {"message": "Incorrect API key", "type": "invalid_request_error", "code": "invalid_api_key"}})}
ai.answers["/v1/models/claude-opus-5-6"] = lambda q: (200, {}) if q.headers.get("x-api-key") == CLAUDE else (401, {})
coli, llama, olla, other = fake(), fake(), fake(), fake()
coli.answers["/v1/models"] = (200, {"object": "list", "data": [{"id": "qwen4-35b", "object": "model", "input_modalities": ["text"], "capabilities": ["chat", "systemone"], "context_length": 65536, "max_model_len": 65536}]})
GGUF = "/home/x/models/Qwen4-35B-Q4_K_XL-00001-of-00002.gguf"
llama.answers["/v1/models"] = (200, {"models": [], "object": "list", "data": [{"id": GGUF, "architecture": {"input_modalities": ["text", "image"]}, "meta": {"n_ctx": 65536}}]})
ctx = {"n": 4096}; olla.answers = {"/v1/models": (200, {"object": "list", "data": [{"id": "nomic-embed-text:latest"}, {"id": "gemma4:latest"}, {"id": "old:7b"}]}), "/api/version": (200, {"version": "0.40.24"}), "/api/generate": (200, {"done": True}),
    "/api/show": lambda b: (200, {"capabilities": ["completion", "vision", "tools"] if b["model"] == "gemma4:latest" else ["completion"]}), "/api/ps": lambda q: (200, {"models": [{"name": "gemma4:latest", "model": "gemma4:latest", "context_length": ctx["n"]}]})}
other.answers["/v1/models"] = (200, {"hello": "I am another program"})
with socket.socket() as f: f.bind(("127.0.0.1", 0)); mine = f.getsockname()[1]
with socket.socket() as f: f.bind(("127.0.0.1", 0)); nobody = f.getsockname()[1]
d = pathlib.Path(tempfile.mkdtemp()); errs = open(d / "err", "w+")
game = subprocess.Popen(["mono", sys.argv[1], str(mine)], stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=errs, text=True, env={**os.environ, "MOD_DIR": str(d), "CHAT_LOGS": str(d / "chats"), "CLAUDE_API": f"http://127.0.0.1:{port(ai)}", "LOCAL_PORTS": f"{nobody},{port(other)},{port(coli)},{port(llama)}"})
assert game.stdout.readline().strip() == "ready"
def cmd(s="show"): game.stdin.write(s + "\n"); game.stdin.flush(); return json.loads(game.stdout.readline())
def until(f, sec=10):
    end = time.time() + sec
    while time.time() < end:
        s = cmd()
        if f(s): return s
        time.sleep(0.02)
    return cmd()
def run(srv, prompt, *steps):
    srv.plan[:] = steps; n, q = len(cmd()["messages"]), len(srv.seen); cmd("send " + prompt); s = until(lambda s: not s["busy"])
    return [(m["role"], m["text"]) for m in s["messages"][n:]], [x[2] for x in srv.seen[q:]], s
def roles(ms, r): return [t for k, t in ms if k == r]
def off(): cmd("revoke"); return until(lambda s: not s["connected"] and not s["api"]["on"])
try:
    # ---- OpenAI ----
    cmd("key sk-admin-" + "a" * 40); ok("OpenAI: an Admin key is refused", "Admin key" in cmd()["messages"][-1]["text"] and not ai.gets)
    cmd("key sk-proj-" + "wrong" * 8); s = until(lambda s: "not accepted" in s["messages"][-1]["text"]); ok("OpenAI: a wrong key is not saved", not s["connected"] and not (d / "openai-key.txt").exists(), s["messages"][-1])
    keep = offered[:]; offered[:] = ["gpt-image-3"]; cmd("key " + KEY); s = until(lambda s: "cannot use any model" in s["messages"][-1]["text"]); ok("OpenAI: a key without a model that we know is refused", not s["connected"] and not (d / "openai-key.txt").exists(), s["messages"][-1])
    offered[:] = ["gpt-6-luna", "gpt-6.1-terra"]; cmd("key " + KEY); s = until(lambda s: s["connected"]); ok("OpenAI: only the models that this key can use are offered", [m["line"] for m in s["model"]["list"]] == ["terra", "luna"] and s["model"]["now"] == "terra", s["model"]); cmd("forget openai"); until(lambda s: not s["connected"]); offered[:] = keep
    cmd("key " + KEY); s = until(lambda s: s["connected"]); ok("OpenAI: its key is known by its start, connects and is saved apart", s["api"]["by"] == "openai" and s["api"]["keys"] == ["openai"] and (d / "openai-key.txt").read_text() == KEY and not (d / "api-key.txt").exists() and KEY not in json.dumps(s), s["api"])
    ok("OpenAI: the model button has its models", [m["line"] for m in s["model"]["list"]] == ["astra", "sol", "terra", "luna"] and s["model"]["now"] == "sol" and s["api"]["model"] == "GPT-6.2 Sol", s["model"])
    ms, rq, s = run(ai, "Look", oa(reason(0), say(1, "Looking first.", "commentary"), call(2, "get_city", {}, "c1"), call(3, "fail", {"x": 1}, "c2"), write=900), oa(say(0, "It is Testville."), inp=2000, cached=1000, out=200))
    ok("OpenAI: it answers with tools", roles(ms, "agent") == ["Looking first.", "It is Testville."] and sorted(roles(ms, "tool")) == ["fail: x 1 - failed: expected failure", "get city"] and not roles(ms, "error"), ms)
    a, b = rq; path, heads, _ = ai.seen[0]
    ok("OpenAI: the request is right", path == "/v1/responses" and heads.get("Authorization") == "Bearer " + KEY and "x-api-key" not in heads and a["model"] == "gpt-6.2-sol" and a["store"] is False and a["stream"] and "instructions" not in a and a["input"][0]["role"] == "developer" and a["input"][1] == {"role": "user", "content": [{"type": "input_text", "text": "Look"}]} and all(t["type"] == "function" and t["strict"] is False and t["parameters"]["type"] == "object" for t in a["tools"]), {k: v for k, v in a.items() if k != "tools"})
    ok("OpenAI: reasoning, notes and calls go back unchanged, with an answer for each call", [x.get("type") for x in b["input"][2:]] == ["reasoning", "message", "function_call", "function_call", "function_call_output", "function_call_output"] and b["input"][2]["encrypted_content"] == "SECRET" and b["input"][3]["phase"] == "commentary" and [x["call_id"] for x in b["input"][6:]] == ["c1", "c2"] and "Testville" in b["input"][6]["output"][0]["text"] and b["input"][7]["output"][0]["text"] == "Error: expected failure", b["input"][2:])
    ok("OpenAI: tokens and cost are right", roles(ms, "cost") == ["3k tokens in, 300 out, about $0.01. This session: $0.01"] and s["usage"]["input"] == 3000, (roles(ms, "cost"), s["usage"]))  # .1k*2+.9k*2.5+.1k*10 + 1k*2+1k*.1+.2k*10 = 7550/1M
    ms, rq, s = run(ai, "picture", oa(call(0, "image", {}, "c3")), oa(say(0, "Nice."))); ok("OpenAI: a picture goes back as one, and the earlier chat is never changed", rq[1]["input"][-1]["output"][0] == {"type": "input_image", "image_url": "data:image/jpeg;base64,AQID"} and rq[0]["input"][:len(b["input"])] == b["input"], rq[1]["input"][-1])
    ms, rq, s = run(ai, "odd", oa(call(0, "steps", "{\"a\":", "c4")), oa(say(0, "Oh."))); ok("OpenAI: a call with broken arguments is not run", "not valid JSON" in rq[1]["input"][-1]["output"][0]["text"] and roles(ms, "agent") == ["Oh."] and s["steps"] == 0, ms)
    ms, rq, s = run(ai, "busy", (429, {"error": {"code": "rate_limit_exceeded", "message": "slow"}}, {"retry_after_ms": "1500"}), (503, {"error": {"code": "server_is_overloaded", "message": "x"}}), oa(say(0, "Here."))); ok("OpenAI: a busy API is asked again", len(rq) == 3 and roles(ms, "agent") == ["Here."], ms)
    ms, rq, s = run(ai, "poor", (429, {"error": {"code": "credit_balance_exhausted", "type": "insufficient_quota", "message": "You have no credit left"}})); ok("OpenAI: no credit is said once", len(rq) == 1 and "no credit left" in roles(ms, "error")[0], (len(rq), ms))
    ms, rq, s = run(ai, "long", oa(reason(0), end="response.incomplete", incomplete_details={"reason": "max_output_tokens"})); ok("OpenAI: a cut off answer is said", "cut off" in roles(ms, "error")[0], ms)
    ms, rq, s = run(ai, "next", oa(say(0, "Fine."))); ok("OpenAI: and its lone reasoning is not sent", rq[0]["input"][-2].get("type") != "reasoning" and roles(ms, "agent") == ["Fine."], rq[0]["input"][-2:])
    ms, rq, s = run(ai, "failed", [{"type": "response.failed", "response": {"error": {"code": "invalid_prompt", "message": "Not this"}, "usage": None}}]); ok("OpenAI: a failure in the stream is said", len(rq) == 1 and roles(ms, "error") == ["OpenAI: Not this"], ms)
    ms, rq, s = run(ai, "error", [{"type": "error", "code": "server_error", "message": "Oops"}], oa(say(0, "Again."))); ok("OpenAI: a server error is tried again", len(rq) == 2 and roles(ms, "agent") == ["Again."], ms)
    ms, rq, s = run(ai, "huge", (400, {"error": {"code": "context_length_exceeded", "message": "too long"}})); ms2, rq, s = run(ai, "after", oa(say(0, "Small."))); ok("OpenAI: a chat that is too long goes on from its text", "too long" in roles(ms, "error")[0] and len(rq[0]["input"]) == 2 and rq[0]["input"][1]["content"][0]["text"].startswith("[Earlier in this chat:]"), rq[0]["input"][1:])
    cmd("model luna"); ms, rq, s = run(ai, "cheap", oa(say(0, "Hi."), inp=300000, out=1000000)); ok("OpenAI: another model goes on from the text, with its own price for long requests", rq[0]["model"] == "gpt-6-luna" and len(rq[0]["input"]) == 2 and "about $0.81" in roles(ms, "cost")[0], (len(rq[0]["input"]), ms))
    cmd("limit 0.5"); ms, rq, s = run(ai, "dear"); ok("OpenAI: the spending limit counts", not rq and "spending limit" in roles(ms, "error")[0], ms)
    n = len(ai.seen); cmd("send my key is " + KEY); s = cmd(); ok("OpenAI: a key in the chat is not sent", len(ai.seen) == n and "holds an API key" in s["messages"][-1]["text"] and KEY not in json.dumps(s))
    cmd("send ask-anything-about-this-long-hyphenated-road-name"); s = until(lambda s: not s["busy"]); ok("but normal text with a sk- in it is", "holds an API key" not in s["messages"][-1]["text"], s["messages"][-1]); off()
    cmd("key " + CLAUDE); s = until(lambda s: s["connected"]); ok("both keys are kept", s["api"]["by"] == "claude" and s["api"]["keys"] == ["claude", "openai"] and s["model"]["now"] == "opus", s["api"])
    cmd("limit 100"); ms, rq, s = run(ai, "hello", lo(text(0, "I am Claude."))); ok("another maker goes on from the text", len(rq[0]["messages"]) == 1 and "Agent: Hi." in rq[0]["messages"][0]["content"][0]["text"] and "function_call" not in json.dumps(rq[0]["messages"]), rq[0]["messages"])
    cmd("forget openai"); s = cmd(); ok("forgetting the other key keeps the connection", s["api"]["keys"] == ["claude"] and s["api"]["on"] and not (d / "openai-key.txt").exists() and (d / "api-key.txt").exists(), s["api"]); off()

    # ---- local servers ----
    cmd("limit 0.01"); cmd("local"); s = until(lambda s: s["connected"]); ok("local: servers on this computer are found, other programs are not taken for one", s["api"]["by"] == "local" and s["api"]["at"] == f"127.0.0.1:{port(coli)}" and s["api"]["model"] == "qwen4-35b" and f"Also found: http://127.0.0.1:{port(llama)}." in s["messages"][-1]["text"], (s["api"], s["messages"][-1]))
    ms, rq, s = run(coli, "Look", lo(think(0, "The user wants... " * 50), tool(1, "get_city", "", "t1"), tool(2, "image", "{}", "t2"), tool(3, "steps", "{\"a\": tru", "t3"), stop="tool_use"), lo(think(0, "Now I know."), text(1, "It is Testville.")))
    ok("local: it answers with tools, thinks in silence, costs nothing, and the spending limit does not count", roles(ms, "agent") == ["It is Testville."] and len(roles(ms, "tool")) == 3 and not roles(ms, "error") and not roles(ms, "cost") and s["usage"]["input"] == 2000, (ms, s["usage"]))
    a, b = rq; _, heads, _ = coli.seen[0]; ok("local: the request has only what these servers know, and no key", set(a) == {"model", "max_tokens", "stream", "tools", "system", "messages"} and isinstance(a["system"], str) and a["max_tokens"] <= 16384 and "x-api-key" not in heads and "Authorization" not in heads and "anthropic-beta" not in heads, (list(a), heads))
    x = b["messages"]; ok("local: its thinking goes back with a signature, and a call always has arguments", x[1]["content"][0]["signature"] == "" and x[1]["content"][1]["input"] == {} and x[1]["content"][3]["input"] == {}, x[1])
    res = x[2]["content"]; ok("local: a model without eyes gets words for a picture, and broken arguments are not run", res[1]["content"][0]["type"] == "text" and "cannot look at pictures" in res[1]["content"][0]["text"] and res[2]["is_error"] and "not valid JSON" in res[2]["content"][0]["text"], res)
    ms, rq, s = run(coli, "slow", [lambda: time.sleep(3)] + lo(text(0, "Slow."))); ok("local: a slow model gets much more time", len(rq) == 1 and roles(ms, "agent") == ["Slow."], (len(rq), ms))
    ms, rq, s = run(coli, "big", lo(text(0, "Big."), inp=45000)); ms, rq, s = run(coli, "after", lo(text(0, "Small."))); ok("local: a chat that fills the model's room goes on from its text", len(rq[0]["messages"]) == 1, len(rq[0]["messages"]))
    ms, rq, s = run(coli, "over", (400, {"type": "error", "error": {"type": "invalid_request_error", "message": "prompt does not fit: context_length_exceeded"}})); ok("local: too long is said", "too long" in roles(ms, "error")[0], ms); off()
    cmd(f"local 127.0.0.1:{port(llama)}/v1/"); s = until(lambda s: s["connected"]); ok("local: an address can be typed, and a file name is shown short", s["api"]["at"] == f"127.0.0.1:{port(llama)}" and s["api"]["model"] == "Qwen4-35B-Q4_K_XL" and s["api"]["url"] == f"http://127.0.0.1:{port(llama)}" and s["model"]["now"] == GGUF, s["api"])
    ms, rq, s = run(llama, "picture", lo(tool(0, "image", "{}", "t4"), stop="tool_use"), lo(text(0, "Seen."))); ok("local: a model with eyes gets the picture", rq[0]["model"] == GGUF and rq[1]["messages"][-1]["content"][0]["content"][0]["type"] == "image", rq[1]["messages"][-1]); off()
    cmd(f"local http://localhost:{port(olla)}"); s = until(lambda s: s["connected"]); ok("Ollama: all chat models can be chosen", [m["line"] for m in s["model"]["list"]] == ["gemma4:latest", "old:7b"] and s["api"]["model"] == "gemma4:latest", s["model"])
    ms, rq, s = run(olla, "hi"); ok("Ollama: too little room is said, before anything is cut off in silence", not rq and "4,096 tokens" in roles(ms, "error")[0] and "OLLAMA_CONTEXT_LENGTH" in roles(ms, "error")[0], ms)
    ctx["n"] = 65536; ms, rq, s = run(olla, "hi again", lo(tool(0, "image", "{}", "t5"), stop="tool_use"), lo(text(0, "Hello."))); ok("Ollama: with enough room it works, and sees", roles(ms, "agent") == ["Hello."] and rq[1]["messages"][-1]["content"][0]["content"][0]["type"] == "image", ms)
    cmd("model old:7b"); ms, rq, s = run(olla, "hi"); ok("Ollama: a model without tools is refused", not rq and "cannot use tools" in roles(ms, "error")[0], ms); cmd("model nonsense"); ok("a model that is not served cannot be chosen", cmd()["model"]["now"] == "old:7b"); cmd("model gemma4:latest")
    gate = threading.Event(); olla.plan[:] = [[lambda: gate.wait(20)]]; cmd("send talk"); until(lambda s: len(olla.seen) and any(isinstance(c, dict) and c.get("text", "").endswith("talk") for c in olla.seen[-1][2]["messages"][-1]["content"])); t = time.time(); cmd("stop"); s = until(lambda s: not s["busy"], 5); ok("local: Stop ends the wait at once", time.time() - t < 1 and s["messages"][-1]["text"] == "Stopped.", s["messages"][-1]); gate.set(); off()
    for typed, want in ((f"http://127.0.0.1:{nobody}", "No models at"), (f"127.0.0.1:{port(other)}", "Nothing there lists"), ("ftp://x", "not an address"), ("http://a:b@127.0.0.1", "not an address")):
        n = len(cmd()["messages"]); cmd("local " + typed); s = until(lambda s: len(s["messages"]) > n and not s["api"]["checking"]); ok("local: a wrong address is explained: " + typed.replace(str(nobody), "N").replace(str(port(other)), "O"), want in s["messages"][-1]["text"] and not s["connected"], s["messages"][-1])
    cmd("flush"); errs.flush(); everything = "".join(p.read_text() for p in d.rglob("*") if p.is_file() and p.name != "api-key.txt"); ok("no key is in a log or a chat", KEY not in everything and CLAUDE not in everything); e = (d / "err").read_text(); ok("no unexpected errors", "Exception" not in e, e[-800:])
finally: game.kill()
print("failures:", bad); sys.exit(bool(bad))
