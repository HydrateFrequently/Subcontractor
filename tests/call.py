"""Connect once, then call tools in the running game: click Connect and Allow in the game window.
call.py TOOL ['{"json":"args"}'] [--out image.jpg]"""
import base64, importlib.util, json, pathlib, sys, time
sys.dont_write_bytecode = True
spec = importlib.util.spec_from_file_location("b", pathlib.Path(__file__).parent.parent / "bridge/citymcp_bridge.py"); b = importlib.util.module_from_spec(spec); spec.loader.exec_module(b)
game = None
def connect():
    global game
    b.harden(); p = b.config_path(); game = b.Game(json.loads(p.read_text())["port"] if p else 8642); game.wait_for_player(b.Tell(), first=True)
def call(name, args=None, out=None):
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
