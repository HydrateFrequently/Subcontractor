"""The agent inside the mod with a real model server that you started. No game and no city: the tools are the ones of the stub.
python3 tests/real_local.py stub.exe [http://127.0.0.1:8000]   Without an address it looks for one, like the button in the window."""
import json, os, socket, subprocess, sys, tempfile, time
with socket.socket() as f: f.bind(("127.0.0.1", 0)); port = f.getsockname()[1]
d = tempfile.mkdtemp(); bad = 0
game = subprocess.Popen(["mono", sys.argv[1], str(port)], stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True, env={**os.environ, "MOD_DIR": d, "CLAUDE_API": "http://127.0.0.1:1", "LOCAL_PORTS": "8000,9931,8080,11434", "SILENCE": "120000"})
assert game.stdout.readline().strip() == "ready"
def cmd(s="show"): game.stdin.write(s + "\n"); game.stdin.flush(); return json.loads(game.stdout.readline())
def until(f, sec):
    end = time.time() + sec
    while time.time() < end:
        s = cmd()
        if f(s): return s
        time.sleep(0.2)
    return cmd()
def ok(name, cond, extra=""):
    global bad
    print(("ok   " if cond else "FAIL ") + name, "" if cond else extra); bad += not cond
try:
    cmd("local " + (sys.argv[2] if len(sys.argv) > 2 else "")); s = until(lambda s: s["connected"] or s["messages"], 30); print(s["api"], [m["name"] for m in s["model"]["list"]], [m["text"] for m in s["messages"]]); ok("connected", s["connected"]); assert s["connected"]
    if len(sys.argv) > 3: cmd("model " + sys.argv[3])
    for prompt, tools, words in (("What is the city called and how many people live there? Use get_city.", ["get city"], ["Testville", "1"]), ("Now call the tools fail and image together, in one answer, then tell me in one sentence which one failed.", ["fail", "image"], ["fail"]), ("What was the city's name again? Do not use a tool.", [], ["Testville"])):
        n, t = len(cmd()["messages"]), time.time(); cmd("send " + prompt); s = until(lambda s: not s["busy"], 1800); new = s["messages"][n:]
        for m in new: print("    ", m["role"] + ":", m["text"][:300])
        print(f"     {time.time() - t:.0f} s,", s["usage"]); said = " ".join(m["text"] for m in new if m["role"] == "agent"); used = [m["text"] for m in new if m["role"] == "tool"]
        ok(prompt[:40], all(any(u.startswith(x) for u in used) for x in tools) and all(w in said for w in words) and not any(m["role"] == "error" for m in new), new)
    cmd("send Count from 1 to 500, one number per line."); until(lambda s: s["messages"][-1]["role"] == "agent" and s["busy"], 600); t = time.time(); cmd("stop"); s = until(lambda s: not s["busy"], 20); ok("Stop ends it at once", time.time() - t < 3 and s["messages"][-1]["text"] == "Stopped.", s["messages"][-1])
finally: game.kill()
print("failures:", bad); sys.exit(bool(bad))
