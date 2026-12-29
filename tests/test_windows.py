"""Tests the app with Python for Windows in Wine, or on a real Windows (.github/workflows/windows.yml), with the stand-in game. A first check only: it does not replace a real Windows PC.
tests/test_windows.sh runs it on an invisible screen.    python3 tests/test_windows.py stub.exe python-folder [folder for pictures]"""
import json, os, pathlib, shutil, socket, subprocess, sys, time
# NATIVE: on a real Windows (GitHub's windows-latest), with the Python that runs this file and no Wine.
NATIVE = sys.platform == "win32"
here = pathlib.Path(__file__).resolve().parent; py = pathlib.Path(sys.argv[2]).resolve(); shots = pathlib.Path(sys.argv[3]) if len(sys.argv) > 3 else None
# It empties ModsData/CityMcp below, so only where that is a test's own: GitHub's machine, or a Wine folder that test_windows.sh made and marked. Never a player's.
if NATIVE and os.environ.get("GITHUB_ACTIONS") != "true": sys.exit("refused: on Windows this runs only on GitHub's machine, because it empties ModsData/CityMcp")
if not NATIVE and not (pathlib.Path(os.environ.get("WINEPREFIX", "/nonexistent")) / ".subcontractor-test-prefix").is_file(): sys.exit("refused: WINEPREFIX is not a Wine folder that tests/test_windows.sh made; this test empties ModsData/CityMcp there")
home = pathlib.Path(os.environ["USERPROFILE"]) if NATIVE else next(p for p in (pathlib.Path(os.environ["WINEPREFIX"]) / "drive_c/users").iterdir() if p.name != "Public"); bad = 0
data = home / "AppData/LocalLow/Colossal Order/Cities Skylines II/ModsData/CityMcp"; shutil.rmtree(data, ignore_errors=True); app = data / "app"; app.mkdir(parents=True)
for f in ("citymcp_bridge.py", "codex.py", "conversations.py", "join.py", "window.py", "Subcontractor.pyw", "subcontractor.svg"): shutil.copy(here.parent / "bridge" / f, app)
h = socket.socket(); h.bind(("127.0.0.1", 0)); port = h.getsockname()[1]; h.close(); (data / "config.json").write_text(json.dumps({"port": port}))
npm = home / "AppData/Roaming/npm"; npm.mkdir(parents=True, exist_ok=True); log = npm / "log"; log.unlink(missing_ok=True); beat = npm / "beat"
win = (lambda p: str(p)) if NATIVE else (lambda p: "Z:" + str(p).replace("/", "\\"))
(npm / "claude.cmd").write_bytes(f'@ECHO off\r\n"{win(py / "python.exe")}" -I "%~dp0\\fake.py" %*\r\n'.encode())
(npm / "fake.py").write_text(encoding="utf-8", data='''import sys, json, time, ctypes, threading, pathlib
d = pathlib.Path(__file__).parent; out = lambda o: print(json.dumps(o), flush=True)
def beat():
    while True: (d / "beat").write_text(str(time.time())); time.sleep(0.1)
threading.Thread(target=beat, daemon=True).start()
sys.stdin.readline(); text = json.loads(sys.stdin.readline())["message"]["content"]
with open(d / "log", "a", encoding="utf-8") as f: f.write(json.dumps({"argv": sys.argv[1:], "text": text, "console": bool(ctypes.windll.kernel32.GetConsoleWindow() and ctypes.windll.user32.IsWindowVisible(ctypes.windll.kernel32.GetConsoleWindow()))}) + "\\n")
out({"type": "system", "subtype": "init", "session_id": "S1"})
if "hello" in text:
    out({"type": "control_request", "request_id": "r1", "request": {"subtype": "mcp_message", "server_name": "city", "message": {"jsonrpc": "2.0", "id": 1, "method": "tools/call", "params": {"name": "get_city", "arguments": {}}}}})
    while '"r1"' not in (a := sys.stdin.readline()): pass
    out({"type": "stream_event", "event": {"type": "content_block_delta", "delta": {"type": "text_delta", "text": "Grüezi " + ("Testville" if "Testville" in a else "?")}}}); out({"type": "result", "session_id": "S1", "total_cost_usd": 0.1})
else:
    out({"type": "stream_event", "event": {"type": "content_block_start", "content_block": {"type": "tool_use", "name": "mcp__city__build_road"}}})
    for line in sys.stdin:
        if "stubborn" not in text and json.loads(line).get("request", {}).get("subtype") == "interrupt": out({"type": "result", "session_id": "S1", "is_error": True, "subtype": "stopped"}); break
    while "stubborn" in text: time.sleep(1)
''')
(npm / "look.py").write_text(encoding="utf-8", data='''import ctypes as c, json, sys, time
from ctypes import wintypes as w
u = c.windll.user32; PROC = c.WINFUNCTYPE(w.BOOL, w.HWND, w.LPARAM); u.PostMessageW.argtypes = w.HWND, w.UINT, w.WPARAM, w.LPARAM; u.EnumChildWindows.argtypes = w.HWND, PROC, w.LPARAM; u.IsWindowVisible.argtypes = [w.HWND]; u.GetWindowRect.argtypes = w.HWND, c.POINTER(w.RECT); u.FindWindowW.restype = w.HWND
u.GetClassNameW.argtypes = u.GetWindowTextW.argtypes = w.HWND, w.LPWSTR, c.c_int
def info(h):
    a, b, r = c.create_unicode_buffer(99), c.create_unicode_buffer(99), w.RECT(); u.GetClassNameW(h, a, 99); u.GetWindowTextW(h, b, 99); u.GetWindowRect(h, c.byref(r)); return {"h": h, "class": a.value, "text": b.value, "visible": bool(u.IsWindowVisible(h)), "rect": [r.left, r.top, r.right, r.bottom]}
def children(parent):
    got = []; f = PROC(lambda h, _: got.append(info(h)) or True); (u.EnumChildWindows(parent, f, 0) if parent else u.EnumWindows(f, 0)); return got
for line in sys.stdin:
    q = json.loads(line); tray = u.FindWindowW("SubcontractorTray", None); tops = [x for x in children(None) if x["text"] == "Subcontractor" and x["class"] == "TkTopLevel"]
    if q == "close": [u.PostMessageW(x["h"], 0x10, 0, 0) for x in tops if x["visible"]]
    if q == "left": u.PostMessageW(tray, 0x8001, 0, 0x202)
    if q == "right": u.PostMessageW(tray, 0x8001, 0, 0x205)
    if isinstance(q, list): u.SetCursorPos(*q); time.sleep(0.1); u.mouse_event(2, 0, 0, 0, 0); time.sleep(0.05); u.mouse_event(4, 0, 0, 0, 0)
    if q == "exit": [u.PostMessageW(tray, 0x100, k, 0) for k in (0x28, 0x28, 0x0D)]
    print(json.dumps({"tray": bool(tray), "menu": any(x["class"] == "#32768" and x["visible"] for x in children(None)), "open": [x for x in tops if x["visible"]], "buttons": sorted((b["rect"] for x in tops if x["visible"] for b in children(x["h"]) if b["class"] == "Button" and b["visible"]), key=lambda r: r[0])}), flush=True)
''')
srv = subprocess.Popen(([] if NATIVE else ["mono"]) + [sys.argv[1], str(port), "Cities2.exe"], stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True, encoding="utf-8"); srv.stdout.readline()
eyes = subprocess.Popen(([] if NATIVE else ["wine"]) + [str(py / "python.exe"), "-I", win(npm / "look.py")], stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True)
def ok(name, good, extra=""):
    global bad; bad += not good; print(("ok   " if good else "FAIL ") + name, "" if good else extra, flush=True)
def ask(p, s): p.stdin.write(s + "\n"); p.stdin.flush(); return json.loads(p.stdout.readline())
cmd = lambda s="show": ask(srv, s); look = lambda s="look": ask(eyes, json.dumps(s))
def until(f, sec=15):
    end = time.time() + sec
    while not (x := f()) and time.time() < end: time.sleep(0.05)
    return x
def start(*args, exe="pythonw.exe", file="Subcontractor.pyw"): return subprocess.Popen(([] if NATIVE else ["wine"]) + [str(py / exe), win(app / file), *args], stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True)
def shot(name):
    if not shots or NATIVE: return
    time.sleep(0.5); w = subprocess.run(["xdotool", "search", "--onlyvisible", "--name", "^Subcontractor$"], capture_output=True, text=True).stdout.split()
    if w: subprocess.run(["import", "-silent", "-window", w[-1], str(shots / (name + ".png"))], timeout=10)
def press(n):
    def still():  # the window redraws every 0.2 s and moves its buttons when its text changes: a click between two layouts would miss
        x = look()["buttons"]; time.sleep(0.3); return len(x) > n and x == look()["buttons"] and x
    b = until(still)
    if b: l, t, r, o = b[n]; look([(l + r) // 2, (t + o) // 2])  # from inside Wine: the invisible screen takes no clicks from other programs
alive = lambda: beat.exists() and time.time() - beat.stat().st_mtime < 1
def pair(answer, name):
    x = until(lambda: cmd("pair") and until(lambda: cmd()["digits"], 12), 60); ok(name + ": digits in the game and the window to the front", x and until(lambda: look()["open"])); shot(name + "-1")
    cmd("skip 1.1"); cmd("allow " + str(x)); ok(name + ": the app asks too", until(lambda: len(look()["buttons"]) == 2)); shot(name + "-2"); press(answer)
p = None
try:
    p = start(); ok("a double-click opens the window", until(lambda: look()["open"], 40), look()); ok("the tray icon is there", until(lambda: look()["tray"]))
    look("close"); ok("closing hides it and the app goes on", until(lambda: not look()["open"]) and p.poll() is None)
    look("left"); ok("a click on the tray icon opens it", until(lambda: look()["open"]))
    look("close"); until(lambda: not look()["open"]); two = start(); ok("a second double-click shows the window, with no second app", two.wait(20) == 0 and until(lambda: look()["open"]) and p.poll() is None)
    pair(1, "no"); ok("No does not connect", until(lambda: not look()["buttons"]) and not cmd()["connected"])
    cmd("revoke"); pair(0, "yes"); ok("Yes connects", until(lambda: cmd()["connected"]), cmd())
    cmd('send hello "quoted" & 100% <b> Zürich'); s = until(lambda: not (x := cmd())["busy"] and x, 30) or cmd(); ok("a prompt runs, uses a tool and answers", [m["text"] for m in s["messages"] if m["role"] == "agent"] == ["Grüezi Testville"], s["messages"])
    r = json.loads(log.read_text("utf-8").splitlines()[-1]) if log.exists() else {"argv": [], "text": "", "console": None}; a = r["argv"]
    import importlib.util; spec = importlib.util.spec_from_file_location("b", here.parent / "bridge/citymcp_bridge.py"); sys.dont_write_bytecode = True; b = importlib.util.module_from_spec(spec); spec.loader.exec_module(b)
    ok("Claude Code gets its options unchanged, also from npm's claude.cmd", "--system-prompt" in a and a[a.index("--system-prompt") + 1] == b.SYSTEM and json.loads(a[a.index("--mcp-config") + 1]) == {"mcpServers": {"city": {"type": "sdk", "name": "city"}}} and a[a.index("--tools") + 1] == "ToolSearch" and a[a.index("--allowedTools") + 1] == "mcp__city,ToolSearch", a)
    ok("and the prompt", r["text"] == 'hello "quoted" & 100% <b> Zürich', r["text"]); ok("no console window", r["console"] is False, r["console"])
    cmd("send build"); until(lambda: cmd()["status"] == "build road"); shot("working"); cmd("stop"); ok("Stop in the game", until(lambda: not cmd()["busy"], 10)); ok("Claude Code has ended", until(lambda: not alive()))
    cmd("send stubborn"); until(lambda: cmd()["status"] == "build road"); press(0); ok("Stop in the app ends one that does not listen", until(lambda: not cmd()["busy"], 15) and until(lambda: not alive()), cmd()["messages"][-2:])
    look("close"); until(lambda: not look()["open"]); look("right"); ok("a right-click shows the menu", until(lambda: look()["menu"])); look("exit"); ok("Exit ends the app", until(lambda: p.poll() is not None) and p.returncode == 0, p.returncode); ok("the tray icon is gone", until(lambda: not look()["tray"]))
    cmd("revoke"); cmd("clear"); p = start(); until(lambda: look()["open"], 40); pair(0, "again"); until(lambda: cmd()["connected"]); cmd("send stubborn"); ok("it works again after a new start", until(lambda: cmd()["status"] == "build road") and until(alive))
    q = start("--quit", exe="python.exe", file="citymcp_bridge.py"); q.wait(30); ok("--quit ends the app and Claude Code", until(lambda: p.poll() is not None) and until(lambda: not alive()), q.stdout.read())
finally:
    for x in (p, eyes, srv):
        if x and x.poll() is None: x.kill()
    if not NATIVE: subprocess.run(["wineserver", "-k"])
print("failures:", bad); sys.exit(bool(bad))
