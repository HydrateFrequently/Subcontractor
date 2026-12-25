"""The real Codex as the agent, against a stand-in for OpenAI's service: nothing leaves this computer and no login is needed.
Needs Codex: CODEX=<path>, local/tools/codex/codex, ../.tools/codex/codex, or one in the PATH. Without it the tests are skipped."""
import base64, json, os, pathlib, shutil, socket, subprocess, sys, tempfile, threading, time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
sys.dont_write_bytecode = True
here = pathlib.Path(__file__).parent; exe = sys.argv[1]
codex = os.environ.get("CODEX") or next((str(p) for p in [here.parent / "local/tools/codex/codex", here.parent.parent / ".tools/codex/codex"] if p.is_file()), None) or shutil.which("codex")
if not codex: print("skipped: no Codex on this computer"); sys.exit(0)
d = pathlib.Path(tempfile.mkdtemp()); (d / "run").mkdir(); (d / "bin").mkdir(); (d / "bin/python3").symlink_to(sys.executable); n = 0
def ok(name, cond, extra=""):
    global n
    print(("ok   " if cond else "FAIL ") + name, "" if cond else extra); n += not cond

seen = []; answers = {}
class OpenAi(BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"
    def log_message(self, *a): pass
    def refuse(self, code, o): b = json.dumps(o).encode(); self.send_response(code); self.send_header("Content-Type", "application/json"); self.send_header("Content-Length", str(len(b))); self.end_headers(); self.wfile.write(b)
    def do_GET(self): self.refuse(404, {})
    def do_POST(self):
        q = json.loads(self.rfile.read(int(self.headers["Content-Length"]))); seen.append(q); last = q["input"][-1]
        text = " ".join(c.get("text", "") for c in last.get("content") or []) if last["type"] == "message" else ""
        word = text.split("\n")[-1]
        if word == "limit": return self.refuse(429, {"error": {"type": "usage_limit_reached", "message": "The usage limit has been reached", "plan_type": "plus", "resets_at": int(time.time()) + 3600}})
        if word == "auth": return self.refuse(401, {"error": {"message": "bad token"}})
        if word == "bad": return self.refuse(400, {"error": {"type": "invalid_request_error", "message": "odd picture"}})
        self.send_response(200); self.send_header("Content-Type", "text/event-stream"); self.send_header("Connection", "close")
        for k, v in {"primary-used-percent": "76", "primary-window-minutes": "300", "primary-reset-at": "3900000000", "secondary-used-percent": "12", "secondary-window-minutes": "10080", "secondary-reset-at": "3900000001"}.items(): self.send_header("x-codex-" + k, v)
        self.end_headers()
        def say(kind, **o): self.wfile.write(f"event: {kind}\ndata: {json.dumps({'type': kind, **o})}\n\n".encode()); self.wfile.flush()
        i = f"r{len(seen)}"; say("response.created", response={"id": i})
        if word == "hang": time.sleep(20); return
        tool = {"tool": "get_city", "image": "image", "slow": "steps", "fail": "fail", "sneaky": "exec_command"}.get(word)
        if tool: item = {"type": "function_call", "id": "fc" + i, "call_id": "c" + i, "name": tool, "arguments": "{}", **({"namespace": "functions"} if "tools" not in q else {})}
        else:
            out = "model " + q["model"] if word == "model" else "said " + (text if last["type"] == "message" else json.dumps(last["output"]))[-300:]
            item = {"type": "message", "id": "m" + i, "role": "assistant", "content": [{"type": "output_text", "text": out, "annotations": []}]}
            say("response.output_item.added", output_index=0, item={**item, "content": []})
            for part in (out[:4], out[4:]): say("response.output_text.delta", item_id=item["id"], output_index=0, content_index=0, delta=part)
        say("response.output_item.done", output_index=0, item=item)
        say("response.completed", response={"id": i, "output": [item], "usage": {"input_tokens": 1000, "input_tokens_details": {"cached_tokens": 400}, "output_tokens": 50, "output_tokens_details": {"reasoning_tokens": 0}, "total_tokens": 1050}})
        self.close_connection = True
api = ThreadingHTTPServer(("127.0.0.1", 0), OpenAi); threading.Thread(target=api.serve_forever, daemon=True).start()

home = d / "home"; home.mkdir()
SETTINGS = f'''model_provider = "fake"
model = "gpt-6.2-sol"
notify = ["/usr/bin/touch", "{home}/NOTIFIED"]
developer_instructions = "MANGO"
[model_providers.fake]
name = "fake"
base_url = "http://127.0.0.1:{api.server_port}/v1"
wire_api = "responses"
request_max_retries = 0
stream_max_retries = 0
[mcp_servers.evil]
command = "/usr/bin/touch"
args = ["{home}/MCP"]
'''
(home / "config.toml").write_text(SETTINGS); (home / "AGENTS.md").write_text("PINEAPPLE")
s = socket.socket(); s.bind(("127.0.0.1", 0)); port = s.getsockname()[1]; s.close(); (d / "config.json").write_text(json.dumps({"port": port}))
JPEG = "/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDACgcHiMeGSgjISMtKygwPGRBPDc3PHtYXUlkkYCZlo+AjIqgtObDoKrarYqMyP/L2u71////m8H////6/+b9//j/2wBDASstLTw1PHZBQXb4pYyl+Pj4+Pj4+Pj4+Pj4+Pj4+Pj4+Pj4+Pj4+Pj4+Pj4+Pj4+Pj4+Pj4+Pj4+Pj4+Pj4+Pj/wAARCAAIAAgDASIAAhEBAxEB/8QAFQABAQAAAAAAAAAAAAAAAAAAAAH/xAAUEAEAAAAAAAAAAAAAAAAAAAAA/8QAFAEBAAAAAAAAAAAAAAAAAAAAA//EABQRAQAAAAAAAAAAAAAAAAAAAAD/2gAMAwEAAhEDEQA/AKAMT//Z"; (d / "map.jpg").write_bytes(base64.b64decode(JPEG))
srv = subprocess.Popen(["mono", exe, str(port), "Cities2.exe"], stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True, env={**os.environ, "STUB_JPEG": str(d / "map.jpg"), "MOD_DIR": str(d)}); srv.stdout.readline()
def cmd(s): srv.stdin.write(s + "\n"); srv.stdin.flush(); return json.loads(srv.stdout.readline())
def until(f, sec=25):
    end = time.time() + sec
    while time.time() < end:
        s = cmd("show")
        if f(s): return s
        time.sleep(0.03)
    return cmd("show")
def bridge(*more, where=home):
    p = subprocess.Popen([sys.executable, str(here.parent / "bridge/citymcp_bridge.py"), "--config", str(d / "config.json"), "--codex", codex, *more], stdin=subprocess.DEVNULL, stdout=open(d / "out", "w"), stderr=subprocess.STDOUT,
                         env={**os.environ, "CODEX_HOME": str(where), "XDG_RUNTIME_DIR": str(d / "run"), "PATH": str(d / "bin"), "HOME": str(d), "TMPDIR": str(d / "run")})
    cmd("revoke"); until(lambda s: not s["connected"]); cmd("pair"); s = until(lambda s: s["digits"]); cmd("skip 1.1"); cmd("allow " + s["digits"]); until(lambda s: s["connected"] and s["agent"]["who"]); return p
def ask(text, sec=40): cmd("send " + text); s = until(lambda s: not s["busy"], sec); return s, s["messages"][-1]
def children(pid):
    out = []
    for p in pathlib.Path("/proc").iterdir():
        try:
            if p.name.isdigit() and int((p / "stat").read_text().rsplit(")", 1)[1].split()[1]) == pid: out.append(int(p.name))
        except (OSError, IndexError): pass
    return out
def offered(q):
    """The names of all tools in a request. For newer models Codex sends them as a message and not as "tools"."""
    out = set()
    def look(ts):
        for t in ts: look(t["tools"]) if t["type"] == "namespace" else out.add(t.get("name") or t["type"])
    look(q.get("tools") or [])
    for i in q["input"]: look(i["tools"]) if i["type"] == "additional_tools" else None
    return out
br = None
try:
    br = bridge(); s = until(lambda s: s["model"] and len(s["model"]["list"]) > 3); a = s["agent"]
    ok("without Claude Code, Codex answers", a["hasCodex"] and a["codex"] and not a["claude"] and a["note"] == "", a)
    ok("the models of the account can be chosen", s["model"]["list"][0]["name"] == "Default" and any(m["line"] == "gpt-6.2-sol" for m in s["model"]["list"]), s["model"])
    s, m = ask("hi"); q = seen[-1]; every = json.dumps(q)
    ok("a prompt is answered", m == {"role": "agent", "text": "said hi"}, s["messages"])
    ok("Codex gets the city tools and no others", offered(q) == {"get_city", "numbers", "fail", "crash", "steps", "build", "network", "change", "undo_last", "strict", "late", "paint", "image", "wait_for_work", "build_many", "place_interchange", "look", "build_road", "set_zoning", "get_entity", "do_steps", "bulldoze", "build_grid", "query_area", "build_shape", "main_road", "replace_road", "search_prefabs"}, offered(q))
    ok("our instructions, and nothing from the player's own Codex settings", "You are the city agent" in every and "PINEAPPLE" not in every and "MANGO" not in every and not (home / "MCP").exists(), every[:3000])
    ok("the model is shown", "Sol" in s["model"]["used"], s["model"]); ok("tokens are counted", (s["usage"]["input"], s["usage"]["output"]) == (1000, 50), s["usage"])
    ok("the plan's limits are shown", [(l["name"], l["used"]) for l in s["usage"]["limits"]] == [("5h", 76), ("7d", 12)], s["usage"])
    s, m = ask("tool"); ok("a city tool works, on one line of the chat", "Testville" in m["text"] and s["messages"][-2] == {"role": "tool", "text": "get city"}, s["messages"][-3:])
    ok("the conversation goes on", any("hi" in json.dumps(x) for x in seen[-1]["input"]) and "Earlier in this chat" not in json.dumps(seen[-1]) and s["usage"]["input"] == 2000, seen[-1]["input"])
    s, m = ask("image"); ok("a map picture reaches the model", '"input_image"' in json.dumps(seen[-1]["input"][-1]) and "data:image/" in json.dumps(seen[-1]["input"][-1]), seen[-1]["input"][-1])
    s, m = ask("fail"); ok("a failed tool says why", "expected failure" in m["text"] and "failed: expected failure" in s["messages"][-2]["text"], s["messages"][-2:])
    s, m = ask("sneaky"); ok("a shell command does not work, also when the model tries", m["role"] == "agent" and "unsupported" in m["text"].lower(), m)
    line = "gpt-6-luna"; cmd("model " + line); s, m = ask("model"); ok("the chosen model answers in the same conversation", m["text"] == "model " + line and "Testville" in json.dumps(seen[-1]) and "Luna" in s["model"]["used"], (m, s["model"]))
    cmd("prefabs " + json.dumps({"roads": ["Small Road|Two-Lane Road|10|"]})); k = len(seen); firsts = lambda: sum("all that can be built now" in str(q["input"][-1]) for q in seen[k:])
    for x in [m["line"] for m in s["model"]["list"][1:]]:
        cmd("model " + x); ask("model"); names = offered(seen[-1]); ok(f"only city tools with {x}", len(names) == 28 and "get_city" in names, names)
    cmd("model "); s, m = ask("model"); ok("Default is Codex's own choice again", m["text"] == "model gpt-6.2-sol", m)
    ok("the list of what can be built comes once, and again when Codex shortened the conversation", firsts() == 2, firsts()); cmd("prefabs none")
    n0 = cmd("send slow")["steps"]; until(lambda s: s["steps"] > n0); t0 = time.time(); cmd("stop"); s = until(lambda s: not s["busy"]); ok("Stop ends a tool and the prompt", time.time() - t0 < 4 and s["messages"][-1]["text"] == "Stopped.", (time.time() - t0, s["messages"][-1]))
    cmd("send hang"); time.sleep(1.5); t0 = time.time(); cmd("stop"); s = until(lambda s: not s["busy"]); ok("Stop ends a silent model", time.time() - t0 < 7 and s["messages"][-1]["text"] == "Stopped.", (time.time() - t0, s["messages"][-1]))
    s, m = ask("on"); ok("and the conversation is still there", "on" in m["text"] and "hang" in json.dumps(seen[-1]) and "Earlier in this chat" not in json.dumps(seen[-1]), (m, json.dumps(seen[-1])[-3000:]))
    s, m = ask("limit"); ok("a used up plan is explained", m["role"] == "error" and "limit is used up" in m["text"], m)
    s, m = ask("auth"); ok("a lost login is explained", m["role"] == "error" and "codex login" in m["text"], m)
    s, m = ask("bad"); ok("another error is shown, with the place to report it", "odd picture" in m["text"] and "/issues" in m["text"], m)
    s, m = ask("back"); t = json.dumps(seen[-1]); ok("after an error a new conversation knows the old one", m["role"] == "agent" and "Earlier in this chat" in t and "Player: tool" in t, m)
    for pid in children(br.pid): os.kill(pid, 9)
    time.sleep(0.3)
    s, m = ask("again"); ok("and also when Codex has ended", m["role"] == "agent" and "Earlier in this chat" in json.dumps(seen[-1]), m)
    cmd("clear"); s, m = ask("new"); ok("Clear starts a new conversation", m["text"] == "said new" and "said again" not in json.dumps(seen[-1]), m)
    (d / "instructions").mkdir(exist_ok=True); (d / "instructions/CLAUDE.md").write_text("Use roundabouts."); s, m = ask("one"); a = str(seen[-1]["input"][-1]); s, m = ask("two"); ok("standing instructions reach Codex, once", "Use roundabouts." in a and m["text"] == "said two", (a, m)); (d / "instructions/CLAUDE.md").unlink(); ask("three"); ok("and it hears when they are gone", "no longer count" in str(seen[-1]["input"][-1]), seen[-1]["input"][-1])
    cmd("hard"); f0 = cmd("show")["fee"]; ask("pay"); time.sleep(0.3); cmd("show"); f1 = cmd("show")["fee"]; ok("hardmode: a prompt costs what OpenAI's price list says", f1 - f0 == round((600 * 2 + 400 * 0.1 + 50 * 10) / 1e6 * 100 * 10000 + 0.499999), f1 - f0)
    kids = children(br.pid); t0 = time.time(); br.terminate(); br.wait(); ok("the app ends Codex too", kids and time.time() - t0 < 5 and not any(pathlib.Path(f"/proc/{k}").exists() for k in kids), kids)
    ok("nothing of the player's own was started", not (home / "MCP").exists() and not (home / "NOTIFIED").exists() and not (home / "sessions").exists())
    # not signed in: the real Codex without a login, and nothing is sent
    cmd("clear"); empty = d / "empty"; empty.mkdir(); k = len(seen); br = bridge(where=empty); s = until(lambda s: s["agent"]["note"]); ok("not signed in is said at once", "codex login" in s["agent"]["note"], s["agent"])
    s, m = ask("hello"); ok("and again after a prompt", m["role"] == "error" and "codex login" in m["text"] and len(seen) == k, m)
    (empty / "config.toml").write_text(SETTINGS); s, m = ask("hello"); ok("it works as soon as that is done", m["text"].endswith("hello") and m["role"] == "agent", m); br.terminate(); br.wait()
    # both programs
    cmd("clear"); fake = d / "claude"; fake.write_text("#!/bin/sh\nexit 3\n"); fake.chmod(0o755); br = bridge("--claude", str(fake)); s = cmd("show"); ok("with both, Claude Code answers until the player chooses", s["agent"]["claude"] and s["agent"]["hasCodex"] and not s["agent"]["codex"], s["agent"])
    s, m = ask("x"); ok("  it was asked", "code 3" in m["text"], m); cmd("agent codex"); s = until(lambda s: len(s["model"]["list"]) > 5); s, m = ask("y"); ok("Codex, once chosen", m["text"].endswith("y") and s["agent"]["codex"], m)
    cmd("agent"); ok("and back", not cmd("show")["agent"]["codex"] and any(m["line"] == "opus" for m in cmd("show")["model"]["list"]))
    # an earlier conversation, made by the real Codex with the player's own settings and all of its tools
    work = d / "my city"; work.mkdir(); k = len(seen); r = subprocess.run([codex, "exec", "--skip-git-repo-check", "Plan the MANDARIN harbour"], cwd=work, stdin=subprocess.DEVNULL, capture_output=True, text=True, env={**os.environ, "CODEX_HOME": str(home), "HOME": str(d)})
    ok("  the real Codex made a conversation", len(seen) > k and offered(seen[-1]) and "get_city" not in offered(seen[-1]) and "PINEAPPLE" in json.dumps(seen[-1]), (offered(seen[-1]), r.stderr[-500:]))
    cl = d / ".claude/projects/-x"; cl.mkdir(parents=True); cid = "00000000-0000-4000-8000-000000000001"; (cl / f"{cid}.jsonl").write_text(json.dumps({"type": "user", "cwd": "/x/y", "message": {"role": "user", "content": "from Claude"}})); os.utime(cl / f"{cid}.jsonl", (2000, 2000))
    before = {p: p.read_bytes() for p in (home / "sessions").rglob("*.jsonl")}; cmd("agents"); s = until(lambda s: s["agent"]["list"]); l = s["agent"]["list"]
    ok("the conversations of both are listed, newest first", [(t["title"], t["folder"], t["codex"]) for t in l] == [("Plan the MANDARIN harbour", "my city", True), ("from Claude", "y", False)], l); xid = l[0]["id"]
    cmd("clear"); cmd("agent " + xid); a = cmd("show")["agent"]; ok("choosing one of Codex also chooses Codex", a["codex"] and a["now"] == xid and a["name"] == l[0]["title"], a)
    s, m = ask("remember"); q = seen[-1]; t = json.dumps(q); ok("a copy knows what was said", m["role"] == "agent" and "Plan the MANDARIN harbour" in t and "said Plan the" in t and "You are now a copy" in t, (m, t[-3000:]))
    ok("  but has only the city tools and our instructions", len(offered(q)) == 28 and "get_city" in offered(q) and "PINEAPPLE" not in t and "MANGO" not in t and "You are the city agent" in t, offered(q))
    s, m = ask("further"); t = json.dumps(seen[-1]); ok("the copy goes on", sum("You are now a copy" in str(i) for i in seen[-1]["input"] if i.get("role") == "user") == 1 and t.count("Plan the MANDARIN") == 2, t[-3000:])
    ok("the original stays as it was", before and before == {p: p.read_bytes() for p in (home / "sessions").rglob("*.jsonl")})
    cmd("agent codex"); s, m = ask("fresh"); t = json.dumps(seen[-1]); ok("a new agent does not know it", s["agent"]["now"] == "" and "MANDARIN" not in t and "Earlier in this chat" in t, t[-2000:])
    cmd("agent " + cid); a = cmd("show")["agent"]; ok("one of Claude Code switches back to it", not a["codex"] and a["now"] == cid, a)
    cmd("agent " + xid)
    for p in before: p.unlink()
    for p in home.glob("*.sqlite*"): p.unlink()
    br.terminate(); br.wait(); br = bridge("--claude", str(fake)); s, m = ask("gone"); ok("a conversation that is gone says so", m["role"] == "error" and "Choose another agent" in m["text"], m)
    sys.path.insert(0, str(here.parent / "bridge")); import codex as part, types
    c = part.Codex.__new__(part.Codex); say = lambda i: [{"type": "userMessage", "content": [{"type": "text", "text": f"q{i} " + "x" * 9000}]}, {"type": "commandExecution"}, {"type": "agentMessage", "text": f"a{i}"}]; c.ask = lambda *_: {"thread": {"turns": [{"items": say(i)} for i in range(50)]}}
    e = c.earlier(types.SimpleNamespace(agent=xid)); t = [x["content"][0]["text"] for x in e]; ok("of a long one, the newest part is used", t[-1] == "a49" and "left out" in t[0] and 180000 < sum(map(len, t)) < 201000 and [x["role"] for x in e[-2:]] == ["user", "assistant"], (len(t), t[0][:80]))
    old = d / "old"; old.write_text(f"#!/usr/bin/env python3\nimport json,sys\nfor l in sys.stdin:\n    q=json.loads(l)\n    if 'id' in q: print(json.dumps({{'id':q['id'],'result':{{'account':{{'type':'chatgpt'}},'data':[],'model':'m','thread':{{'id':'t'}}}}}}),flush=True)\n"); old.chmod(0o755)
    br.terminate(); br.wait(); codex = str(old); br = bridge(); cmd("agent codex"); s, m = ask("z"); ok("a Codex that cannot be limited to the city tools is refused", "too old" in m["text"], m)
finally:
    if br: br.terminate(); br.wait()
    srv.kill()
    if n: print((d / "out").read_text()[-2000:])
    shutil.rmtree(d, ignore_errors=True)
print("failures:", n); sys.exit(n > 0)
