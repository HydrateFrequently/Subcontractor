"""The real Codex with a real model on this computer: STUB_JPEG=<a jpg> python3 -u tests/real_codex.py stub.exe http://127.0.0.1:9931/v1 [model]
The server must speak OpenAI's Responses API, as llama-server does. Uses no login and does not touch your own Codex settings."""
import json, os, pathlib, shutil, socket, subprocess, sys, tempfile, time
here = pathlib.Path(__file__).parent; exe, url = sys.argv[1:3]; model = sys.argv[3] if len(sys.argv) > 3 else "local"
codex = os.environ.get("CODEX") or str(next((p for p in [here.parent / "local/tools/codex/codex", here.parent.parent / ".tools/codex/codex"] if p.is_file()), here.parent / "local/tools/codex/codex"))
d = pathlib.Path(tempfile.mkdtemp()); (d / "home").mkdir(); (d / "run").mkdir(); n = 0
(d / "home/config.toml").write_text(f'model = "{model}"\nmodel_provider = "here"\n[model_providers.here]\nname = "here"\nbase_url = "{url}"\nwire_api = "responses"\n')
s = socket.socket(); s.bind(("127.0.0.1", 0)); port = s.getsockname()[1]; s.close(); (d / "config.json").write_text(json.dumps({"port": port}))
srv = subprocess.Popen(["mono", exe, str(port), "Cities2.exe"], stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True); srv.stdout.readline()
def cmd(s): srv.stdin.write(s + "\n"); srv.stdin.flush(); return json.loads(srv.stdout.readline())
def until(f, sec):
    end = time.time() + sec
    while time.time() < end:
        s = cmd("show")
        if f(s): return s
        time.sleep(0.1)
    return cmd("show")
def ask(name, text, good):
    global n
    t = time.time(); k = len(cmd("show")["messages"]); cmd("send " + text); s = until(lambda s: not s["busy"], 300); new = s["messages"][k + 1:]; fine = not s["busy"] and good(new, " ".join(m["text"] for m in new)); n += not fine
    print("ok  " if fine else "FAIL", name, f"{time.time() - t:.0f} s", json.dumps(new, ensure_ascii=False)[:700])
br = subprocess.Popen([sys.executable, str(here.parent / "bridge/citymcp_bridge.py"), "--config", str(d / "config.json"), "--codex", codex], stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, env={**os.environ, "CODEX_HOME": str(d / "home"), "XDG_RUNTIME_DIR": str(d / "run")})
try:
    cmd("pair"); s = until(lambda s: s["digits"], 10); cmd("skip 1.1"); cmd("allow " + s["digits"]); until(lambda s: s["connected"] and s["agent"]["hasCodex"], 10); cmd("agent codex")
    used = lambda m, name: any(x["role"] == "tool" and x["text"].startswith(name) for x in m)
    ask("a tool", "What is the name and the population of my city? Look it up.", lambda m, t: used(m, "get city") and "Testville" in t and "1234" in t.replace(",", "").replace(".", ""))
    ask("it remembers", "Without looking again: what is twice that population?", lambda m, t: "2468" in t.replace(",", "").replace(" ", "").replace(".", ""))
    ask("a tool that fails", "Call the tool named fail once and tell me its error message.", lambda m, t: used(m, "fail") and "expected failure" in t)
    ask("a picture", "Call the tool named image once. What colours and shapes do you see in the picture?", lambda m, t: used(m, "image") and m[-1]["role"] == "agent")
    n0 = cmd("send Call the tool named steps.")["steps"]; until(lambda s: s["steps"] > n0, 60); t = time.time(); cmd("stop"); s = until(lambda s: not s["busy"], 10); fine = s["messages"][-1]["text"] == "Stopped."; n += not fine; print("ok  " if fine else "FAIL", "stop", f"{time.time() - t:.1f} s")
    ask("after stop", "What is my city called?", lambda m, t: "Testville" in t)
finally:
    br.terminate(); br.wait(); srv.kill(); shutil.rmtree(d, ignore_errors=True)
print("failures:", n)
