"""Keeps one paired connection to the running game, so that the player clicks Connect and Allow once, and serves tool calls to
other scripts on this machine through a folder: write <dir>/<name>.req as {"tool": ..., "args": {...}}, read <dir>/<name>.res.
Only for tests; the folder is the caller's own (default: a new one under the system temp folder, printed at start).
Run: python3 tests/session.py [folder]     Call: python3 tests/session.py --call TOOL '{"json":"args"}' [--out shot.jpg] [folder]"""
import base64, json, os, pathlib, sys, tempfile, time
sys.path.insert(0, str(pathlib.Path(__file__).parent))

args = [a for a in sys.argv[1:]]
out = args[args.index("--out") + 1] if "--out" in args else None
if out: i = args.index("--out"); del args[i:i + 2]

if args and args[0] == "--call":
    tool = args[1]; a = json.loads(args[2]) if len(args) > 2 and args[2].startswith("{") else {}
    rest = [x for x in args[2:] if not x.startswith("{")]
    folder = pathlib.Path(rest[0] if rest else os.environ.get("CITYMCP_SESSION", ""))
    name = f"{os.getpid()}-{time.time_ns()}"
    (folder / (name + ".tmp")).write_text(json.dumps({"tool": tool, "args": a, "out": out}))
    (folder / (name + ".tmp")).rename(folder / (name + ".req"))
    res = folder / (name + ".res")
    for _ in range(3000):
        if res.exists():
            print(res.read_text()); res.unlink(); sys.exit(0)
        time.sleep(0.1)
    print("no answer from the session"); sys.exit(1)

import call as c
folder = pathlib.Path(args[0]) if args else pathlib.Path(tempfile.mkdtemp(prefix="citymcp-session-"))
folder.mkdir(parents=True, exist_ok=True); os.chmod(folder, 0o700)
print("folder", folder, flush=True)
c.connect()
print("connected", flush=True)
while True:
    for req in sorted(folder.glob("*.req")):
        try:
            r = json.loads(req.read_text()); req.unlink()
            err, ms, text = c.call(r["tool"], r.get("args") or {}, r.get("out"))
            while not err and text.startswith('{"pending":true'):
                p = json.loads(text); err, more, text = c.call("wait_for_work", {"work_id": p["work_id"]}); ms += more
            (folder / (req.stem + ".res")).write_text(("ERROR " if err else "") + f"[{ms:.0f} ms] {text}")
        except Exception as ex:
            (folder / (req.stem + ".res")).write_text(f"ERROR {type(ex).__name__}: {ex}")
            if isinstance(ex, getattr(c.b, "Unauthorized", ())): print("disconnected", flush=True); c.connect(); print("connected", flush=True)
    time.sleep(0.05)
