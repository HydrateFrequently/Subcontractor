"""Tests the chat window in headless Chromium, with the game's own UI library. python3 tests/test_ui.py [picture.png]"""
import functools, http.server, os, pathlib, subprocess, sys, tempfile, threading
here = pathlib.Path(__file__).resolve().parent; d = pathlib.Path(tempfile.mkdtemp())
game = pathlib.Path(os.environ.get("CS2_UI") or pathlib.Path.home() / ".local/share/Steam/steamapps/common/Cities Skylines II/Cities2_Data/Content/Game/UI")
for name, to in (("game", game), ("mod", pathlib.Path(os.environ.get("CITYMCP_UI") or here.parent / "ui").resolve()), ("ui.html", here / "ui.html")): (d / name).symlink_to(to)
class Quiet(http.server.SimpleHTTPRequestHandler):
    extensions_map = {**http.server.SimpleHTTPRequestHandler.extensions_map, ".mjs": "text/javascript"}
    def log_message(self, *a): pass
    def do_GET(self):
        # The page counts as loaded, and the picture is taken, only when this last image has its answer.
        if self.path == "/hold": done.wait(60); self.send_error(404)
        else: super().do_GET()
    def do_POST(self):
        said.append(self.rfile.read(int(self.headers["Content-Length"])).decode()); self.send_response(204); self.end_headers(); done.set()
done, said = threading.Event(), []
srv = http.server.ThreadingHTTPServer(("127.0.0.1", 0), functools.partial(Quiet, directory=str(d))); threading.Thread(target=srv.serve_forever, daemon=True).start()
subprocess.run(["chromium", "--headless=new", "--disable-gpu", "--hide-scrollbars", "--window-size=900,700", f"--user-data-dir={d}/profile",
                "--screenshot=" + os.path.abspath(sys.argv[1] if len(sys.argv) > 1 else d / "picture.png"), f"http://127.0.0.1:{srv.server_port}/ui.html"], capture_output=True, timeout=90)
print(*said or ["FAIL the page did not finish"])
sys.exit(not said or "FAIL" in said[0])
