"""The agent inside the mod against a fake Claude API. No network, no key, no cost. python3 tests/test_direct.py stub.exe"""
import json, os, pathlib, socket, subprocess, sys, tempfile, threading, time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
KEY = "sk-ant-" + "api03-" + "x" * 40; bad = 0; seen, heads, plan, models = [], [], [], []; hits = {"redirect": 0}
def ok(name, cond, extra=""):
    global bad
    print(("ok   " if cond else "FAIL ") + name, "" if cond else extra); bad += not cond
def ev(t, **k): return {"type": t, **k}
def text(i, *parts): return [ev("content_block_start", index=i, content_block={"type": "text", "text": ""})] + [ev("content_block_delta", index=i, delta={"type": "text_delta", "text": p}) for p in parts] + [ev("content_block_stop", index=i)]
def think(i, note): return [ev("content_block_start", index=i, content_block={"type": "thinking", "thinking": "", "signature": ""}), ev("content_block_delta", index=i, delta={"type": "thinking_delta", "thinking": note}), ev("content_block_delta", index=i, delta={"type": "signature_delta", "signature": "SIG"}), ev("content_block_stop", index=i)]
def tool(i, name, args, id):
    j = json.dumps(args); h = len(j) // 2
    return [ev("content_block_start", index=i, content_block={"type": "tool_use", "id": id, "name": name, "input": {}})] + [ev("content_block_delta", index=i, delta={"type": "input_json_delta", "partial_json": p}) for p in (j[:h], j[h:])] + [ev("content_block_stop", index=i)]
def reply(*blocks, stop="end_turn", inp=1000, out=100, read=0, write=0):
    return [ev("message_start", message={"usage": {"input_tokens": inp, "cache_read_input_tokens": read, "cache_creation_input_tokens": write, "output_tokens": 1}}), ev("ping")] + sum(blocks, []) + [ev("message_delta", delta={"stop_reason": stop}, usage={"output_tokens": out}), ev("message_stop")]
class Api(BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"
    def log_message(self, *a): pass
    def send(self, code, o, **h):
        d = json.dumps(o).encode(); self.send_response(code); self.send_header("Content-Length", str(len(d)))
        for k, v in h.items(): self.send_header(k.replace("_", "-"), v)
        self.end_headers(); self.wfile.write(d)
    def do_GET(self):
        if self.path == "/elsewhere": hits["redirect"] += 1; return self.send(200, {})
        models.append(self.path)
        if self.headers.get("x-api-key") == KEY: self.send(200, {"id": "m"})
        elif "redirect" in (self.headers.get("x-api-key") or ""): self.send(302, {}, Location="/elsewhere")
        else: self.send(401, {"type": "error", "error": {"type": "authentication_error", "message": "invalid x-api-key"}})
    def do_POST(self):
        raw = self.rfile.read(int(self.headers["Content-Length"])); seen.append(json.loads(raw)); heads.append(dict(self.headers)); step = plan.pop(0) if plan else reply(text(0, "unplanned"))
        if isinstance(step, tuple): return self.send(*step[:2], **(step[2] if len(step) > 2 else {}))
        self.send_response(200); self.send_header("Content-Type", "text/event-stream"); self.send_header("Connection", "close"); self.end_headers(); self.close_connection = True
        try:
            for e in step:
                if callable(e): e(); continue
                self.wfile.write(f"event: {e['type']}\ndata: {json.dumps(e)}\n\n".encode()); self.wfile.flush()
        except OSError: pass
api = ThreadingHTTPServer(("127.0.0.1", 0), Api); api.daemon_threads = True; threading.Thread(target=api.serve_forever, daemon=True).start()
with socket.socket() as f: f.bind(("127.0.0.1", 0)); port = f.getsockname()[1]
d = pathlib.Path(tempfile.mkdtemp()); errs = open(d / "err", "w+")
game = subprocess.Popen(["mono", sys.argv[1], str(port)], stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=errs, text=True, env={**os.environ, "MOD_DIR": str(d), "CHAT_LOGS": str(d / "chats"), "CLAUDE_API": f"http://127.0.0.1:{api.server_port}"})
assert game.stdout.readline().strip() == "ready"
def cmd(s="show"): game.stdin.write(s + "\n"); game.stdin.flush(); return json.loads(game.stdout.readline())
def until(f, sec=10):
    end = time.time() + sec
    while time.time() < end:
        s = cmd()
        if f(s): return s
        time.sleep(0.02)
    return cmd()
def run(text, *steps):
    """Sends a prompt and waits for its end. Gives the new messages and the requests."""
    plan[:] = steps; n, q = len(cmd()["messages"]), len(seen); cmd("send " + text); s = until(lambda s: not s["busy"])
    return [(m["role"], m["text"]) for m in s["messages"][n:]], seen[q:], s
def roles(ms, r): return [t for k, t in ms if k == r]
try:
    s = cmd(); ok("no key at the start", not s["api"]["keys"] and not s["api"]["on"], s["api"])
    cmd("key hello"); ok("something else is not taken as a key", "not an API key of Claude or OpenAI" in cmd()["messages"][-1]["text"] and not models)
    cmd("key sk-ant-" + "admin01-" + "y" * 40); ok("an Admin key is refused", "Admin key" in cmd()["messages"][-1]["text"] and not models)
    cmd("key sk-ant-" + "wrong-" + "z" * 40); s = until(lambda s: "not accepted" in s["messages"][-1]["text"]); ok("a wrong key is refused and not saved", "not accepted" in s["messages"][-1]["text"] and not s["connected"] and not (d / "api-key.txt").exists(), s)
    cmd("key sk-ant-" + "redirect-" + "z" * 40); until(lambda s: "302" in s["messages"][-1]["text"]); ok("the key does not follow a redirect", hits["redirect"] == 0 and "302" in cmd()["messages"][-1]["text"])
    cmd("key " + KEY); s = until(lambda s: s["connected"]); ok("a good key connects and is saved", s["connected"] and s["api"]["on"] and (d / "api-key.txt").read_text() == KEY, s)
    ok("the window never gets the key", KEY not in json.dumps(s))
    cmd("sel"); ms, rq, s = run("Look at the city", reply(think(0, "Looking first."), tool(1, "get_city", {}, "t1"), tool(2, "fail", {"name": "Small Road", "lanes": 2, "x": 1, "z": 2.5, "dry_run": True}, "t2"), stop="tool_use", write=8000), reply(text(0, "It is ", "Testville."), read=9000))
    ok("it answers with tools", roles(ms, "agent") == ["Looking first.", "It is Testville."] and sorted(roles(ms, "tool")) == ["fail (dry run): Small Road, lanes 2, x 1 - failed: expected failure", "get city"] and not roles(ms, "error"), ms)
    u = cmd()["usage"]; ok("API key: tokens of the prompt, cached ones too, and no plan limits", u == {"input": 19000, "output": 200, "cached": 9000, "session": 19200, "limits": []}, u)
    a, b = rq; ok("the request is right", a["model"] == "claude-opus-5-6" and a["stream"] and a["thinking"] == {"type": "adaptive", "display": "updates"} and a["output_config"] == {"effort": "medium"} and a["system"][0]["cache_control"] and "tool_choice" not in a and all(set(t) == {"name", "description", "input_schema"} for t in a["tools"]), {k: v for k, v in a.items() if k != "tools"})
    ok("the headers are right", heads[0].get("x-api-key") == KEY and heads[0].get("anthropic-version") == "2026-10-21" and heads[0].get("anthropic-beta") == "thinking-display-updates-2026-08-18", list(heads[0]))
    ok("the selected area goes along", a["messages"][0]["content"][0]["text"].startswith("[Selected area: {"), a["messages"]); cmd("unsel")
    ok("its thinking goes back unchanged", b["messages"][1]["content"][0] == {"type": "thinking", "thinking": "Looking first.", "signature": "SIG"}, b["messages"][1])
    res = b["messages"][2]["content"]; ok("all results go back together", [r["tool_use_id"] for r in res] == ["t1", "t2"] and "Testville" in res[0]["content"][0]["text"] and res[1].get("is_error") and "is_error" not in res[0], res)
    ok("the cost is right", roles(ms, "cost") == ["19k tokens in, 200 out, about $0.05. This session: $0.05"], roles(ms, "cost"))  # 2000*4 + 8000*5 + 9000*.2 + 200*20 = 53,800 / 1M
    old = b["messages"]; ms, rq, s = run("And now a picture", reply(tool(0, "image", {}, "t3"), stop="tool_use"), reply(text(0, "Nice."))); pre = rq[0]["messages"]
    ok("the earlier chat is never changed", pre[:len(old)] == old and rq[0]["tools"] == a["tools"] and rq[0]["system"] == a["system"] and "past" not in json.dumps(pre[-1]), pre)
    ok("a picture goes back as one", rq[1]["messages"][-1]["content"][0]["content"][0] == {"type": "image", "source": {"type": "base64", "media_type": "image/jpeg", "data": "AQID"}}, rq[1]["messages"][-1])
    over = (529, {"type": "error", "error": {"type": "overloaded_error", "message": "Overloaded"}}); ms, rq, s = run("busy", over, (429, {"type": "error", "error": {"type": "rate_limit_error", "message": "slow"}}, {"Retry_After": "3"}), reply(text(0, "Here."))); ok("a busy API is asked again", len(rq) == 3 and roles(ms, "agent") == ["Here."] and not roles(ms, "error"), ms)
    ms, rq, s = run("still busy", *[over] * 6); ok("but not for ever", len(rq) == 4 and "Overloaded" in roles(ms, "error")[0], (len(rq), ms))
    ms, rq, s = run("poor", (400, {"type": "error", "error": {"type": "invalid_request_error", "message": "Your credit balance is too low"}})); ok("no credit is said once", len(rq) == 1 and "credit balance" in roles(ms, "error")[0], ms)
    ok("after a failure the next prompt says so", seen[-1]["messages"][-1]["content"][0]["text"].startswith("[The work on the message before"), seen[-1]["messages"][-1])
    cut = reply(text(0, "Half an ans"))[:-3]; ms, rq, s = run("cut", cut); ok("a broken answer is not shown twice", len(rq) == 1 and roles(ms, "agent") == ["Half an ans"] and "broke" in roles(ms, "error")[0], (len(rq), ms))
    ms, rq, s = run("silent", [lambda: time.sleep(2.5)], reply(text(0, "Back."))); ok("a silent API is asked again", len(rq) == 2 and roles(ms, "agent") == ["Back."], (len(rq), ms))
    ms, rq, s = run("long", reply(text(0, "a"), tool(1, "get_city", {}, "t9")[:-2], stop="max_tokens")); ok("a cut off tool call is not run", not roles(ms, "tool") and "cut off" in roles(ms, "error")[0], ms)
    ms, rq, s = run("next", reply(text(0, "Fine."))); ok("and not kept", "t9" not in json.dumps(rq[0]["messages"]) and roles(ms, "agent") == ["Fine."], ms)
    ms, rq, s = run("declined", reply(stop="refusal")); ok("a refusal is said", "declined" in roles(ms, "error")[0], ms)
    ms, rq, s = run("strange", [ev("content_block_delta", index=7, delta={"type": "text_delta", "text": "x"})], reply(text(0, "Good."))); ok("a strange answer does no harm", roles(ms, "agent") == ["Good."], ms)
    gate = threading.Event(); plan[:] = [reply(tool(0, "steps", {}, "t5"), stop="tool_use")]; before = cmd()["steps"]; cmd("send work"); until(lambda s: s["steps"] > before + 2); cmd("stop"); s = until(lambda s: not s["busy"], 5); done = s["steps"]; time.sleep(0.4)
    ok("Stop ends a running tool", not s["busy"] and s["messages"][-1]["text"] == "Stopped." and cmd()["steps"] <= done + 1 and s["connected"], s["messages"][-2:])
    ms, rq, s = run("go", reply(text(0, "Ok."))); last = rq[0]["messages"]; ok("a stopped call still has its answer", last[-2]["content"][0]["tool_use_id"] == "t5" and last[-2]["content"][0]["is_error"] and "ended early" in last[-1]["content"][0]["text"], last[-2:])
    plan[:] = [reply(text(0, "One "))[:4] + [lambda: gate.wait(20)]]; cmd("send talk"); until(lambda s: s["messages"][-1]["role"] == "agent"); t = time.time(); cmd("stop"); s = until(lambda s: not s["busy"], 5); ok("Stop ends an answer at once", time.time() - t < 1 and s["messages"][-1]["text"] == "Stopped.", (time.time() - t, s["messages"][-2:])); gate.set()
    n = len(seen); cmd("send my key is " + KEY); s = cmd(); ok("a key in the chat is not sent", len(seen) == n and not s["busy"] and "holds an API key" in s["messages"][-1]["text"] and KEY not in json.dumps(s), s["messages"][-1])
    import importlib.util; sys.dont_write_bytecode = True; sp = importlib.util.spec_from_file_location("bridge", pathlib.Path(__file__).resolve().parent.parent / "bridge/citymcp_bridge.py"); br = importlib.util.module_from_spec(sp); sp.loader.exec_module(br)
    A = {"road": ["Small Road|Two-Lane Road|32", "Alley|18"], "zone": ["Office Low"]}; B = {"road": ["Small Road|Two-Lane Road|32"], "zone": ["Office Low"], "building": ["Hospital01||1880000|23x10"]}; last = lambda rq: rq[0]["messages"][-1]["content"][0]["text"]
    cmd("clear"); cmd("prefabs " + json.dumps(A)); x = last(run("a1", reply(text(0, "x")))[1]); ok("a new chat starts with the prefab list, the same as in the app", x == br.listing(None, A) + "[New message:]\na1" and "Alley|18" in x, x)
    x = last(run("a2", reply(text(0, "x")))[1]); ok("it comes only once", x == "a2", x)
    cmd("prefabs " + json.dumps(B)); x = last(run("a3", reply(text(0, "x")))[1]); ok("then only what changed", x == br.listing(A, B) + "[New message:]\na3" and "no longer" in x and "Office" not in x, x)
    ms, rq, s = run("numbers", reply(tool(0, "numbers", {}, "n1"), stop="tool_use"), reply(text(0, "x"))); x = rq[1]["messages"][-1]["content"][0]["content"][0]["text"]; ok("numbers are short and right", x.startswith('{"list":[240,0.5,-3,0.1,1') and x.endswith('"o":{"x":12}}') and json.loads(x)["list"][4] == 1e300, x); cmd("prefabs none")
    # standing instructions: .md files
    R = d / "instructions"; rule = lambda name, text, was=None: cmd("saverule " + json.dumps({"name": name, "text": text, "was": was}))["rules"]
    cmd("clear"); run("e1", reply(text(0, "x"))); cmd("cachelife 300"); time.sleep(0.5); ms, rq, s = run("e2", reply(text(0, "y"))); cmd("cachelife 300000"); x = last(rq)
    ok("after the cache has run out the next prompt starts fresh from the chat's text, and says so", "run out" in " ".join(roles(ms, "cost")) and "[Earlier in this chat:]" in x and x.endswith("e2"), (roles(ms, "cost"), x[-200:]))
    cmd("clear"); run("k1", reply(text(0, "Two questions:\n1. Which way?\n2. How big?**"))); cmd("cachelife 300"); time.sleep(0.5); ms, rq, s = run("k2", reply(text(0, "Fine."))); time.sleep(0.5); ms2, rq2, s2 = run("k3", reply(text(0, "y"))); cmd("cachelife 300000")
    ok("no fresh start while the player answers the agent's questions; once answered, the cache rule holds again", "run out" not in " ".join(roles(ms, "cost")) and last(rq) == "k2" and "run out" in " ".join(roles(ms2, "cost")) and "[Earlier in this chat:]" in last(rq2), (roles(ms, "cost"), last(rq)[-80:], last(rq2)[-80:]))
    cmd("clear"); run("w" * 3990, reply(text(0, "w" * 3990))); [run("x" * 3990, reply(text(0, "x" * 3990))) for _ in range(2)]; run("q" * 3990, reply(text(0, "q" * 3990, "!" * 9000))); cmd("cachelife 300"); time.sleep(0.5); x = last(run("last", reply(text(0, "y")))[1]); cmd("cachelife 300000")
    ok("a fresh start carries the last exchange word for word, however long, and before it as much as fits", "Player: " + "q" * 3990 + "\nAgent: " + "q" * 3990 + "!" * 9000 + "\n" in x and "x" * 3990 in x and "w" * 3990 not in x and x.index("x" * 3990) < x.index("q" * 3990), (len(x), x[:60]))
    sel = {"shape": "box"}; cmd("clear"); cmd("contents"); cmd("sel"); a1 = last(run("s1", reply(text(0, "x")))[1]); a2 = last(run("s2", reply(text(0, "x")))[1]); cmd("cachelife 300"); time.sleep(0.5); a3 = last(run("s3", reply(text(0, "x")))[1]); cmd("cachelife 300000"); cmd("unsel")
    ok("a fresh start gets the selection's contents again", '"contents":{"roads":1}' in a1 and "contents" not in a2 and '"contents":{"roads":1}' in a3, (a1[:100], a2[:100], a3[:160]))
    cmd("clear"); x = last(run("r0", reply(text(0, "x")))[1]); ok("no files, nothing said about instructions", x == "r0" and not R.exists(), x)
    r = rule("CLAUDE", "Use roundabouts.\r\nÅäö 🚋"); ok("a file is made, with .md added", (R / "CLAUDE.md").read_text() == "Use roundabouts.\nÅäö 🚋" and r["saved"] == 1 and not r["error"], r); now = "## CLAUDE.md\nUse roundabouts.\nÅäö 🚋"
    x = last(run("r1", reply(text(0, "x")))[1]); ok("the running chat gets it with the next prompt, the same as in the app", x == br.standing("", now) + "[New message:]\nr1", x); x = last(run("r2", reply(text(0, "x")))[1]); ok("only once", x == "r2", x)
    ok("the same name is not written over", "already" in rule("claude.md", "other")["error"] and "Use" in (R / "CLAUDE.md").read_text()); r = rule("roads.md", "No bridges."); ok("CLAUDE.md comes first", [f["name"] for f in r["files"]] == ["CLAUDE.md", "roads.md"], r)
    (R / "roads.md").write_text("Changed by hand"); ok("a change outside the game is not lost", "outside the game" in rule("roads.md", "Mine.", "No bridges.")["error"] and (R / "roads.md").read_text() == "Changed by hand"); rule("roads.md", "Mine.", "Changed by hand"); new = now + "\n\n## roads.md\nMine."
    x = last(run("r3", reply(text(0, "x")))[1]); ok("a change replaces the earlier ones", x == br.standing(now, new) + "[New message:]\nr3" and "replace" in x, x)
    before = sorted(p.name for p in d.rglob("*")); bad_ = ["../evil", "a/b", "a\\b", "/tmp/evil", "C:evil", "..", ".hidden", "", "NUL", "com1.x", "a" * 80, "x\ny", "a:b"]; w = [n for n in bad_ if not rule(n, "x")["error"]]; ok("a name cannot leave the folder", not w and sorted(p.name for p in d.rglob("*")) == before and not (d.parent / "evil.md").exists(), w)
    ok("empty, long and secret texts are refused", all(rule("n", t)["error"] for t in ("  ", "x" * 8001, "my " + KEY)) and not (R / "n.md").exists())
    (R / "a1.md").write_text("y" * 8001); (R / "a2.md").write_text(KEY); (R / "a3.txt").write_text("text"); (R / "a4.md").symlink_to(d / "err"); [(R / f"b{i}.md").write_text(str(i) * 7990) for i in range(4)]; r = cmd("rules")["rules"]; w = {f["name"]: f["why"] for f in r["files"]}
    ok("files that do not fit say so", "longer than 8000" in w["a1.md"] and "API key" in w["a2.md"] and "together" in w["b3.md"] and w["b0.md"] is None and "a3.txt" not in w and "a4.md" not in w and KEY not in json.dumps(r), w)
    x = last(run("r4", reply(text(0, "x")))[1]); ok("and the agent does not get them", KEY not in x and "yyy" not in x and "3333" not in x and "0000" in x and "Mine." in x, x[:300]); [p.unlink() for p in R.glob("[ab]*")]
    cmd('removerule {"name":"CLAUDE.md"}'); cmd('removerule {"name":"../api-key.txt"}'); cmd('removerule {"name":"roads.md"}'); ok("Remove puts a file aside", sorted(p.name for p in R.iterdir()) == ["CLAUDE.md.old", "roads.md.old"] and (d / "api-key.txt").exists(), list(R.iterdir()))
    x = last(run("r5", reply(text(0, "x")))[1]); ok("the agent hears that they are gone", x == br.standing(new, "") + "[New message:]\nr5" and "no longer count" in x, x); x = last(run("r6", reply(text(0, "x")))[1]); ok("and that only once", x == "r6", x)
    # a set per city: the same name, two cities
    one, two = "11111111-1111-1111-1111-111111111111", "22222222-2222-2222-2222-222222222222"; put = lambda city, name, text, was=None: cmd("saverule " + json.dumps({"name": name, "text": text, "was": was, "city": city.replace("-", "")[:12]}))["rules"]
    r = cmd(f"city {one} Ny/stad: ../x")["rules"]; ok("the loaded city is known", r["city"] == "1" * 12 and r["cityName"] == "Ny/stad: ../x", r); r = put(one, "CLAUDE.md", "City one."); D = R / "cities" / "Nystad x (111111111111)"
    ok("its files are in its own folder", not r["error"] and (D / "CLAUDE.md").read_text() == "City one." and not (R / "CLAUDE.md").exists(), (r, list(R.rglob("*"))))
    x = last(run("c1", reply(text(0, "x")))[1]); ok("the agent gets them, without the city's name", "# Only for the city that is loaded now\n\n## CLAUDE.md\nCity one." in x and "stad" not in x, x)
    r = rule("CLAUDE.md", "All."); x = last(run("c2", reply(text(0, "x")))[1]); ok("both sets go along, all cities first", not r["error"] and "# For all cities\n\n## CLAUDE.md\nAll.\n\n# Only for the city that is loaded now (these count more" in x and x.index("All.") < x.index("City one."), x)
    cmd(f"city {two} Ny/stad: ../x"); x = last(run("c3", reply(text(0, "x")))[1]); ok("another city of the same name does not get them", "All." in x and "City one." not in x and "replace" in x, x)
    r = put(one, "CLAUDE.md", "Late.", "City one."); ok("text for the first city is not saved into the second", "Another city" in r["error"] and (D / "CLAUDE.md").read_text() == "City one." and len(list((R / "cities").iterdir())) == 1, r)
    r = cmd(f"city {one} Renamed")["rules"]; put(one, "b.md", "More."); ok("a renamed city keeps its folder", (D / "b.md").exists() and [(f["name"], f["city"]) for f in r["files"]] == [("CLAUDE.md", ""), ("CLAUDE.md", "1" * 12)], r)
    [(R / f"z{i}.md").write_text("z" * 7999) for i in range(3)]; w = {(f["name"], f["city"]): f["why"] for f in cmd("rules")["rules"]["files"]}; ok("with too much text the city's own files are kept", w["CLAUDE.md", "1" * 12] is None and "together" in w["z2.md", ""], w); [p.unlink() for p in R.glob("z*")]
    cmd("removerule " + json.dumps({"name": "CLAUDE.md", "city": "1" * 12})); ok("Remove takes the one of this city", (R / "CLAUDE.md").exists() and (D / "CLAUDE.md.old").exists() and not (D / "CLAUDE.md").exists())
    r = cmd("city none")["rules"]; ok("without a city there is only the set for all", [f["name"] for f in r["files"]] == ["CLAUDE.md"] and r["city"] == "", r); r = put("../../x", "e.md", "x"); ok("a made-up city is refused", "Another city" in r["error"], r)
    cmd('removerule {"name":"CLAUDE.md"}'); cmd("clear"); run("c4", reply(text(0, "x")))
    # the guides that come with the mod
    P, I = "City planning.md", "Interchanges.md"; shelf = lambda **g: cmd("guides " + json.dumps(g))["rules"]; g = lambda r: {x["name"]: x for x in r["guides"]}; flip = lambda n, on: cmd("switch " + json.dumps({"name": n, "on": on}))["rules"]; first = lambda t: (cmd("clear"), last(run(t, reply(text(0, "x")))[1]))[1]
    before = sorted(R.rglob("*")); r = shelf(**{P: "# Plan", I: "# Inter"}); x = first("g1"); ok("a guide of the mod goes along without a file, the interchange guide does not", x == br.standing("", "# Plan") + "[New message:]\ng1" and sorted(R.rglob("*")) == before and g(r)[P]["on"] and not g(r)[P]["own"], (x, r))
    rule("CLAUDE.md", "All."); x = first("g2"); ok("the player's files come after it", "# Plan\n\n# For all cities\n\n## CLAUDE.md\nAll." in x, x)
    ask = lambda t, *calls: [m["content"] for q in run(t, *[reply(tool(0, "search_prefabs", c, f"{t}{i}"), stop="tool_use") for i, c in enumerate(calls)], reply(text(0, "x")))[1][1:] for m in q["messages"][-1:]]
    got = lambda c: [y["text"] for y in c[0]["content"]]; cmd("clear"); a = ask("g3", {"category": "road", "query": "medium"}, {"category": "stamp"}, {"category": "stamp"}); ok("the interchange guide goes along with the search for them, once per prompt", len(got(a[0])) == 1 and len(got(a[1])) == 2 and got(a[1])[1].startswith("[The mod's guide") and got(a[1])[1].endswith("# Inter") and len(got(a[2])) == 1, a)
    a = ask("g4", {"query": "SPUI"}); ok("again with the next prompt, also without the category", len(got(a[0])) == 2, a)
    pl = lambda t, joins: [m["content"] for m in run(t, reply(tool(0, "place_interchange", {"highway": "1:1", "joins": joins}, t), stop="tool_use"), reply(text(0, "x")))[1][1]["messages"][-1:]]
    a = pl("g4a", "none"); b = pl("g4b", "road_ends"); ok("it goes along when no ready-made interchange fits, not when one was placed", len(got(a[0])) == 2 and got(a[0])[0].startswith("No ready-made") and got(a[0])[1].endswith("# Inter") and len(got(b[0])) == 1, (a, b))
    r = flip(P, False); x = first("g5"); ok("switched off it stays away", "# Plan" not in x and "All." in x and not g(r)[P]["on"] and g(r)[I]["on"], x); r = shelf(**{P: "# Plan 2", I: "# Inter"}); ok("also after an update", not g(r)[P]["on"]); flip(I, False); a = ask("g6", {"category": "stamp"}); ok("the interchange guide too", len(got(a[0])) == 1, a); flip(I, True); flip(P, True); x = first("g7"); ok("switched on, an update brings the new text", "# Plan 2" in x, x)
    r = rule(P, "# Plan 2"); ok("saving without a change makes no copy", not (R / P).exists() and not r["error"] and not g(r)[P]["own"], r)
    r = rule(P, "# Mine"); x = first("g8"); ok("a copy takes the guide's place", g(r)[P]["own"] and not g(r)[P]["newer"] and "# Mine" in x and "# Plan" not in x, (x, r))
    r = shelf(**{P: "# Plan 3", I: "# Inter"}); x = first("g9"); ok("an update leaves the copy alone and says that there is a newer text", (R / P).read_text() == "# Mine" and g(r)[P]["newer"] and "# Mine" in x and "# Plan" not in x, (x, r))
    (R / I).write_text("# My inter"); x = first("g10"); a = ask("g11", {"category": "stamp"}); ok("a copy of the interchange guide goes with the search too, also one put in by hand", "My inter" not in x and got(a[0])[1] == "[The player's own guide for interchanges:]\n# My inter" and not g(cmd("rules")["rules"])[I]["newer"], (x, a))
    cmd("removerule " + json.dumps({"name": P})); cmd("removerule " + json.dumps({"name": I})); x = first("g12"); ok("without the copy the mod's own is back", "# Plan 3" in x and "# Mine" not in x, x)
    (R / "guides.json").write_text("{broken"); x = first("g13"); ok("a broken guides.json costs only the choices in it", "# Plan 3" in x, x); r = cmd("switch " + json.dumps({"name": "../x", "on": False}))["rules"]; ok("only a guide can be switched", "no such guide" in r["error"], r)
    D2, L = "Road design.md", "City layout.md"; shelf(**{P: "# Plan", I: "# Inter", D2: "# Roads", L: "# Layout"}); x = first("p1"); ok("the planning guides are not in the prompt, and the page says so", "# Plan" in x and "# Roads" not in x and "# Layout" not in x and [n for n, y in g(cmd("rules")["rules"]).items() if y["later"]] == [L, I, D2], x)
    hint = lambda tool, args, who=None, new=True: (cmd("newtalk") if new else None, cmd("planning " + json.dumps({"tool": tool, "args": args, **({"who": who} if who else {})}))["pointer"])[1] or ""
    big = {"corner": [0, 0], "opposite": [400, 300]}; med = {"prefab": "Medium Road"}
    ok("the first big grid or batch of main roads brings both", all("# Layout" in h and "# Roads" in h for h in (hint("build_grid", big), hint("build_grid", {"selection": True}), hint("build_road", {**med, "more": [{}]}), hint("do_steps", {"steps": [{"tool": "build_road", "args": med}, {"tool": "build_road", "args": {"prefab": "Large Road"}}]}))))
    ok("  once per conversation", hint("build_grid", big) and not hint("build_grid", big, new=False) and not hint("survey_site", {}, new=False))
    ok("highway work brings only the road guide, at the look or the preview", all("# Roads" in h and "# Layout" not in h for h in (hint("survey_site", {}), hint("build_network", {"dry_run": True}))) and not hint("build_network", {"number": 1}))
    ok("a small job, a helper and the standard test bring none", not any((hint("build_grid", {"corner": [0, 0], "opposite": [200, 100]}), hint("build_grid", {"corner": ["a", 0], "opposite": [900, 100]}), hint("build_road", med), hint("build_road", {"prefab": "Small Road", "more": [{}, {}]}), hint("query_area", {}), hint("build_grid", big, "job"), hint("build_grid", big, "bench"))))
    ok("another program has its own count", hint("build_grid", big) and hint("build_grid", big, "other", False))
    (R / D2).write_text("# My roads"); x = first("p2"); ok("the player's copy takes its place, and is not in the prompt either", "My roads" not in x and "# My roads" in hint("survey_site", {}), x); (R / D2).unlink()
    for n in (D2, L, I): (R / n).write_text(n[0] * 7900)
    [(R / f"z{i}.md").write_text("z" * 7900) for i in range(3)]; w = {f["name"]: f["why"] for f in cmd("rules")["rules"]["files"]}; ok("copies of such guides take no room from the player's files", not any(w.values()), w); [(R / n).unlink() for n in (D2, L, I, "z0.md", "z1.md", "z2.md")]; cmd("rules")
    real = {p.name: p.read_text(encoding="utf-8") for p in (pathlib.Path(__file__).resolve().parent.parent / "guides").glob("*.md")}
    ok("the guides fit in a file of the player's, and one has the part for a helper's area", {P, I, D2, L, "How to build.md"} <= set(real) and all(len(t) <= 8000 for t in real.values()) and "\n## Inside one area\n" in real[L], {n: len(t) for n, t in real.items()})
    H = "How to build.md"; shelf(**{P: "# Plan", H: "# Build"}); x = first("h1"); ok("the building style goes along like the other guide, once", x.count("# Build") == 1 and "# Plan\n\n# Build" in x, x)
    rule(H, "# My way"); x = first("h2"); ok("the player's own building style takes its place", "# My way" in x and "# Build" not in x, x); cmd("removerule " + json.dumps({"name": H}))
    r = cmd("openrules")["rules"]["fixed"]; t = {f["name"]: f["text"] for f in r}; ok("the page shows the fixed texts, word for word", list(t) == ["Fixed rules", "What each tool says"] and br.SYSTEM in t["Fixed rules"] and "before you bulldoze roads" in t["Fixed rules"] and "You build one area" in t["Fixed rules"] and "search_prefabs" in t["What each tool says"], r)
    ok("  and they hold no building style twice", "gap 96" not in t["Fixed rules"] and "gap 96" in (pathlib.Path(__file__).resolve().parent.parent / "guides" / H).read_text(encoding="utf-8"))
    (R / "guides.json").unlink(); shelf(); cmd('removerule {"name":"CLAUDE.md"}'); cmd("clear"); run("g14", reply(text(0, "x")))
    rule("CLAUDE.md", "Again."); cmd("clear"); x = last(run("r7", reply(text(0, "x")))[1]); ok("a new chat gets them again", x.startswith("[The player's standing instructions") and "Again." in x, x); cmd('removerule {"name":"CLAUDE.md"}'); cmd("clear"); run("r8", reply(text(0, "x")))
    s = cmd("model "); ok("with an API key there is no Default", s["model"]["now"] == "opus" and [m["line"] for m in s["model"]["list"]] == ["fable", "opus", "sonnet", "haiku"], s["model"]); pre = seen[-1]["messages"]
    cmd("model sonnet"); ms, rq, s = run("cheap", reply(text(0, "Hi."), inp=0, out=50000)); ok("another model, with its own price and the same chat", rq[0]["model"] == "claude-sonnet-5-6" and "about $0.50" in roles(ms, "cost")[0] and s["api"]["model"] == "Sonnet 5.6" and rq[0]["messages"][:len(pre)] == pre, ms)
    cmd("model haiku"); ms, rq, s = run("small", reply(text(0, "Hi."), inp=100000, out=100000)); h = heads[-1]; ok("Haiku gets no setting that it does not know", rq[0]["model"] == "claude-haiku-5-5" and rq[0]["thinking"] == {"type": "adaptive"} and "anthropic-beta" not in h and "about $0.06" in roles(ms, "cost")[0], (rq[0]["thinking"], list(h), ms))
    ms, rq, s = run("large", reply(text(0, "Hi."), inp=100001, out=100000)); ok("a long request to Haiku costs more", "about $0.30" in roles(ms, "cost")[-1], ms)
    cmd("model opus"); plan[:] = [reply(tool(0, "get_city", {}, "m1"), [lambda: (cmd_later.set(), go_on.wait(10))], stop="tool_use"), reply(text(0, "Same."))]; cmd_later, go_on = threading.Event(), threading.Event(); n = len(seen); cmd("send switch"); cmd_later.wait(10); s = cmd("model sonnet"); go_on.set(); until(lambda s: not s["busy"]); ok("a change counts from the next prompt, not in the middle of one", s["busy"] and s["model"]["now"] == "sonnet" and [q["model"] for q in seen[n:]] == ["claude-opus-5-6"] * 2, [q["model"] for q in seen[n:]])
    ok("a model of an older version becomes the newest of its kind", cmd("saved claude-sonnet-5-5")["model"]["now"] == "sonnet" and cmd("saved claude-opus-5-5")["model"]["now"] == "opus" and cmd("saved what")["model"]["now"] == "sonnet"); cmd("model opus")
    ms, rq, s = run("dear", reply(tool(0, "get_city", {}, "t6"), stop="tool_use", out=60000), reply(text(0, "never"))); ok("the spending limit stops it", len(rq) == 1 and "spending limit of $2.00" in roles(ms, "error")[0] and s["api"]["full"], (len(rq), ms))
    ms, rq, s = run("again"); ok("and the next prompt", len(rq) == 0 and s["api"]["full"], (len(rq), ms))
    plan[:] = [reply(text(0, "Done."))]; n = len(seen); cmd("office none"); cmd("more"); s = until(lambda s: not s["busy"] and len(seen) > n); ok("Allow more goes on, also without a working office: it is the same contract", any(m["text"] == "Done." for m in s["messages"][-3:]) and not s["api"]["full"] and not s["queue"], s["messages"][-4:]); cmd("office free")
    cmd("clear"); ms, rq, s = run("fresh", reply(text(0, "New."))); ok("Clear starts over", len(rq[0]["messages"]) == 1 and rq[0]["messages"][0]["content"][0]["text"] == "fresh", rq[0]["messages"])
    cmd("limit 100"); run("big", reply(text(0, "Big."), inp=160000)); ms, rq, s = run("after", reply(text(0, "Small."))); t = rq[0]["messages"]; ok("a long chat goes on from its text", len(t) == 1 and t[0]["content"][0]["text"].startswith("[Earlier in this chat:]") and "Agent: Big." in t[0]["content"][0]["text"] and t[0]["content"][0]["text"].endswith("after"), t)
    plan[:] = [reply(tool(0, "steps", {}, "t7"), stop="tool_use")]; before = cmd()["steps"]; cmd("send work"); until(lambda s: s["steps"] > before + 1); cmd("revoke"); s = until(lambda s: not s["connected"] and not s["api"]["on"]); ok("Disconnect ends all", not s["connected"] and not s["busy"] and s["clients"] == 0 and not s["api"]["on"], s)
    cmd("api"); s = until(lambda s: s["connected"]); ms, rq, s = run("back", reply(text(0, "Here again."))); ok("the saved key connects again", s["api"]["on"] and roles(ms, "agent") == ["Here again."], ms)
    cmd("forget"); s = until(lambda s: not s["connected"]); ok("Forget key deletes it and disconnects", not (d / "api-key.txt").exists() and not s["api"]["keys"] and not s["connected"], s["api"])
    cmd("flush"); errs.flush(); everything = "".join(p.read_text() for p in d.rglob("*") if p.is_file()); ok("the key is in no log and no chat", KEY not in everything and len(list((d / "chats").iterdir())) > 0); e = (d / "err").read_text(); ok("no unexpected errors", "Exception" not in e, e[-800:])
finally: game.kill()
print("failures:", bad); sys.exit(bool(bad))
