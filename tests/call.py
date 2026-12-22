"""Connect once, then call tools in the running game: click Connect and Allow in the game window.
call.py TOOL ['{"json":"args"}'] [--out image.jpg]"""
import base64, importlib.util, json, pathlib, sys, time
sys.dont_write_bytecode = True
spec = importlib.util.spec_from_file_location("b", pathlib.Path(__file__).parent.parent / "bridge/citymcp_bridge.py"); b = importlib.util.module_from_spec(spec); spec.loader.exec_module(b)
game = None
def connect():
    import os
    if os.environ.get("CITYMCP_SESSION"): return  # tests/session.py holds the connection
    global game
    b.harden(); p = b.config_path(); game = b.Game(json.loads(p.read_text())["port"] if p else 8642); game.wait_for_player(b.Tell(), first=True)
def via_session(name, args, out):
    """With CITYMCP_SESSION set to the folder of a running tests/session.py: its one connection, no new pairing."""
    import os
    folder = pathlib.Path(os.environ["CITYMCP_SESSION"]); n = f"{os.getpid()}-{time.time_ns()}"; t = time.perf_counter()
    (folder / (n + ".tmp")).write_text(json.dumps({"tool": name, "args": args or {}, "out": str(pathlib.Path(out).resolve()) if out else None})); (folder / (n + ".tmp")).rename(folder / (n + ".req"))
    res = folder / (n + ".res")
    while not res.exists(): time.sleep(0.05)
    text = res.read_text(); res.unlink(); err = text.startswith("ERROR ")
    if err: text = text[6:]
    if text.startswith("["): text = text.split("] ", 1)[1]
    return err, (time.perf_counter() - t) * 1e3, text
def call(name, args=None, out=None):
    import os
    if os.environ.get("CITYMCP_SESSION"): return via_session(name, args, out)
    if not game: connect()
    t = time.perf_counter()
    r = game.call("/mcp", {"jsonrpc": "2.0", "id": 1, "method": "tools/call", "params": {"name": name, "arguments": args or {}}}, timeout=240)
    ms = (time.perf_counter() - t) * 1e3; res = r.get("result") or r
    for c in res.get("content", []):
        if c["type"] == "image": pathlib.Path(out or "shot.jpg").write_bytes(base64.b64decode(c["data"]))
    text = next((c["text"] for c in res.get("content", []) if c["type"] == "text"), json.dumps(res) if "content" not in res else "image")
    return bool(res.get("isError")), ms, text
if __name__ == "__main__":
    a = sys.argv[1:]; out = a[a.index("--out") + 1] if "--out" in a else None
    e, ms, t = call(a[0], json.loads(a[1]) if len(a) > 1 and a[1].startswith("{") else None, out); print(("ERROR " if e else "") + f"[{ms:.0f} ms] {t}")
