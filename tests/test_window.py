"""Tests the app's window and tray icon on a real Linux desktop, with the stand-in game. Opens windows for some seconds; does not touch a real game.
python3 tests/test_window.py stub.exe [folder for pictures]      (stub.exe is built by run.sh)"""
import json, os, pathlib, socket, subprocess, sys, tempfile, time
from gi.repository import Gio, GLib
here = pathlib.Path(__file__).resolve().parent; d = pathlib.Path(tempfile.mkdtemp()); shots = pathlib.Path(sys.argv[2]) if len(sys.argv) > 2 else None
env = {**os.environ, "XDG_RUNTIME_DIR": str(d)}; bad = 0  # not the locks of an app that runs here
env.setdefault("DBUS_SESSION_BUS_ADDRESS", f"unix:path=/run/user/{os.getuid()}/bus")
h = socket.socket(); h.bind(("127.0.0.1", 0)); port = h.getsockname()[1]; h.close()
(d / "config.json").write_text(json.dumps({"port": port}))
fake = d / "claude"; fake.write_text('''#!/usr/bin/env python3
import sys, json, time
out = lambda o: print(json.dumps(o), flush=True)
sys.stdin.readline(); sys.stdin.readline()
out({"type": "system", "subtype": "init", "session_id": "S1"})
out({"type": "stream_event", "event": {"type": "content_block_start", "content_block": {"type": "tool_use", "name": "mcp__city__build_road"}}})
for line in sys.stdin:
    if json.loads(line).get("request", {}).get("subtype") == "interrupt": out({"type": "result", "session_id": "S1", "is_error": True, "subtype": "stopped"}); break
'''); fake.chmod(0o755)
srv = subprocess.Popen(["mono", sys.argv[1], str(port), "Cities2.exe"], stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True); srv.stdout.readline()
bus = Gio.bus_get_sync(Gio.BusType.SESSION, None); W = "org.kde.StatusNotifierWatcher"
def ok(name, good, extra=""):
    global bad; bad += not good; print(("ok   " if good else "FAIL ") + name, "" if good else extra, flush=True)
def cmd(s): srv.stdin.write(s + "\n"); srv.stdin.flush(); return json.loads(srv.stdout.readline())
def until(f, sec=10):
    end = time.time() + sec
    while not (x := f()) and time.time() < end: time.sleep(0.05)
    return x
def call(name, path, interface, method, args=None): return bus.call_sync(name, path, interface, method, args, None, 0, 5000, None).unpack()
def start(*more, claude=fake): return subprocess.Popen([sys.executable, "-I", str(here.parent / "bridge/citymcp_bridge.py"), "--app", "--config", str(d / "config.json"), "--claude", str(claude), *more], env=env, stdout=open(d / "said", "a"), stderr=subprocess.STDOUT)
def windows(visible=True):
    r = subprocess.run(["xdotool", "search", *(["--onlyvisible"] if visible else []), "--class", "^Subcontractor$"], capture_output=True, text=True).stdout.split()
    return [w for w in r if subprocess.run(["xdotool", "getwindowname", w], capture_output=True, text=True).stdout.strip() == "Subcontractor"]
def tray(p):
    for item in call(W, "/StatusNotifierWatcher", "org.freedesktop.DBus.Properties", "Get", GLib.Variant("(ss)", (W, "RegisteredStatusNotifierItems")))[0]:
        name = item.split("/")[0]
        try:
            if call("org.freedesktop.DBus", "/", "org.freedesktop.DBus", "GetConnectionUnixProcessID", GLib.Variant("(s)", (name,)))[0] == p.pid: return name
        except GLib.Error: pass
def choose(p, n): call(tray(p), "/Menu", "com.canonical.dbusmenu", "Event", GLib.Variant("(isvu)", (n, "clicked", GLib.Variant("s", ""), 0)))
def shot(name):
    if shots: time.sleep(0.5); subprocess.run(["import", "-window", windows()[0], str(shots / (name + ".png"))])
def close(): subprocess.run(["xdotool", "windowquit", windows()[0]])
p = None
try:
    p = start()
    ok("the window opens", until(windows)); ok("the tray icon is there", until(lambda: tray(p))); shot("1-waiting")
    menu = call(tray(p), "/Menu", "com.canonical.dbusmenu", "GetLayout", GLib.Variant("(iias)", (0, -1, [])))[1]
    ok("its menu has Open and Exit", [e[1]["label"] for e in menu[2]] == ["Open", "Exit"], menu)
    close(); ok("closing hides the window and the app goes on", until(lambda: not windows()) and p.poll() is None and tray(p))
    call(tray(p), "/StatusNotifierItem", "org.kde.StatusNotifierItem", "Activate", GLib.Variant("(ii)", (0, 0))); ok("a click on the tray icon opens it", until(windows))
    close(); until(lambda: not windows()); two = start(); ok("opening the app again shows the window, with no second app", two.wait(10) == 0 and until(windows) and p.poll() is None)
    close(); until(lambda: not windows()); cmd("pair"); x = until(lambda: cmd("show")["digits"], 20); ok("the digits bring the window back", x and until(windows)); shot("2-digits")
    cmd("skip 1.1"); cmd("allow " + x); ok("it connects", until(lambda: cmd("show")["connected"])); shot("3-connected")
    cmd("send Build a small roundabout where the two highways meet, and connect it to the old town with a quiet road."); ok("a prompt runs", until(lambda: cmd("show")["status"] == "build road")); shot("4-working")
    choose(p, 2); time.sleep(1); ok("Exit asks first while the agent works", p.poll() is None); 
    q = subprocess.run(["xdotool", "search", "--onlyvisible", "--name", "^Subcontractor$"], capture_output=True, text=True).stdout.split()
    ok("the question is open", len(q) > 1, q); p.terminate(); ok("the system can still end it then", p.wait(10) == 0); ok("its work has ended", until(lambda: not cmd("show")["busy"]))
    p = start("--hidden"); ok("a start at login shows only the tray icon", until(lambda: tray(p)) and not until(windows, 2))
    t = time.time(); choose(p, 2); ok("Exit ends the app", p.wait(10) == 0, p.returncode); ok("the tray icon is gone", until(lambda: not tray(p)))
    p = start(claude="/nonexistent/claude"); ok("a start that fails says why in the window", until(windows)); time.sleep(0.5); shot("5-failed"); close(); ok("closing ends it then", p.wait(10) == 1, p.returncode)
finally:
    if p and p.poll() is None: p.kill()
    srv.kill()
print((d / "said").read_text()[-1500:] if bad else "all good"); sys.exit(bool(bad))
