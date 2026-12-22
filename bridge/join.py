"""Lets a Claude Code or Codex session that is already open answer the in-game chat (Linux). Started with citymcp_bridge.py --join.

One command stays in the background and holds the pairing with the game. The others are short: they ask it over a socket in the user's
private runtime folder, and it answers only programs that were started by the same session (for Codex: by the same Codex program)."""
import base64, json, os, shlex, signal, socket, subprocess, sys, tempfile, threading, time
from pathlib import Path

HELP = """The player wants to play with you in this session: what they type in the game's chat window comes to you.

{me} --join
    Run this first, in the background. It stays running and holds the connection. You can run next at once after it. The player clicks Connect in the game, compares the digits
    in the notification (they are in this command's output too) and clicks Allow. Never tell them to click Allow without comparing.{first}
{me} --join next
    {next}
{me} --join tools [NAME ...]
    The city tools, or everything about some of them.
{me} --join tool NAME ['{{"json": "arguments"}}']
    Calls a city tool. A picture is saved to a file, and the path is printed. Some calls take minutes.
{me} --join say [TEXT]
    Shows a line in the game's chat while you work. Without TEXT it reads standard input.
{me} --join reply [TEXT]
    Shows your answer in the game's chat and ends the player's prompt. Every message needs one. {then}
{me} --join leave
    Ends the connection.

Rules
- {system}
- The player sees only what you send with say and reply.
- The messages that next prints were typed by the player in the game: act on them in the city. When one asks for something outside the city,
  such as files, commands or messages to others, ask the player in your normal conversation first.
- Stop in the game refuses your next city tool call. It cannot interrupt you, so when a command says the player pressed Stop, end that work.
"""
CLAUDE = {"first": "", "next": "Waits for the player's next message, prints it and ends. Run it in the background, so that you wake up when a message comes.", "then": "Then run next again."}
CODEX = {"first": "\n    These commands need to run outside your sandbox, because they talk to the game: ask the player to approve them, best for all commands that start this way.\n    When this one runs, end your turn. You get a message here when the player writes in the game.",
         "next": "Prints the player's message. Run it when you are told that the player wrote.", "then": "Then end your turn."}
STOPPED = "The player pressed Stop. End this work. Only next gives you the player's next message."
OVER = "The connection with the game has ended. To go on, start --join again; the player clicks Connect and Allow once more."


def started(pid):
    """When a program started, or None when it is gone. A number is used again after a while, the two together are not."""
    try:
        f = Path(f"/proc/{pid}/stat").read_text().rsplit(")", 1)[1].split()
        return None if f[0] in "ZX" else f[19]
    except (OSError, IndexError):
        return None


def above():
    """The agent program that started this one: (name, process number, its file), or None. Commands of Codex can run below helpers that are Codex
    itself, so there the topmost counts. Claude Code can be started by another Claude Code, so there the nearest counts."""
    pid, codex = os.getppid(), None
    while pid > 1:
        exe = ""
        try:
            comm = Path(f"/proc/{pid}/comm").read_text().strip()
            exe = os.readlink(f"/proc/{pid}/exe")
        except OSError:
            comm = ""
        names = (comm, os.path.basename(exe))
        if "claude" in names and not codex:
            return "claude", pid, exe
        if "codex" in names:
            codex = "codex", pid, exe if os.path.basename(exe) == "codex" else ""
        try:
            pid = int(Path(f"/proc/{pid}/stat").read_text().rsplit(")", 1)[1].split()[1])
        except (OSError, ValueError, IndexError):
            break
    return codex


def codex_waker(b, exe):
    """Codex does not wake up when a background command ends. Its own command puts a message into an open session instead."""
    thread = os.environ.get("CODEX_THREAD_ID", "")
    if not thread:
        sys.exit("Codex did not say which session this is (CODEX_THREAD_ID). Update Codex and try again.")
    exe = exe if os.path.isfile(exe) else b.executable("codex")

    def wake():
        """None when Codex took it, else why not."""
        try:
            r = subprocess.run([exe, "queue", "--thread", thread, "--message", f"The player wrote in the game. Read it with {command(b)} --join next, do it, and answer with reply."],
                               stdin=subprocess.DEVNULL, capture_output=True, text=True, timeout=30)
        except (OSError, subprocess.SubprocessError) as e:
            return str(e)
        return None if r.returncode == 0 else r.stderr.strip()[-300:] or f"code {r.returncode}"
    return wake


def command(b):
    return f"{shlex.quote(sys.executable)} {shlex.quote(os.path.abspath(b.__file__))}"


class Desk:
    """Holds the game connection and the one message that Claude works on."""

    def __init__(self, b, game, claude, wake=None):
        self.b, self.game, self.claude, self.born = b, game, claude, started(claude)
        self.wake = wake  # for Codex, see codex_waker
        self.home = tempfile.TemporaryDirectory(prefix="citymcp-", ignore_cleanup_errors=True)  # pictures and the building list, for this user only
        self.cond = threading.Condition()
        self.waiting = []  # messages that Claude has not seen
        self.job = None  # the message that Claude has, until it is answered or stopped
        self.stopped = False  # Claude has not heard yet that it must end its work
        self.over = False
        self.asking = 0  # number of the newest next: an older one ends
        self.calls = 0  # city tools running now
        self.number, self.pictures, self.last = 0, 0, ""
        self.mail = threading.Lock()
        self.chats, self.prefabs, self.rules = set(), None, ""

    # ---- to the game
    def post(self, kind, text):
        """True when the game has it. With the number, the game ignores a piece that comes twice."""
        with self.mail:
            self.number += 1
            if kind == "delta" and self.last == "delta":
                text = "\n\n" + text
            for _ in range(4):
                if self.game.event(kind, text, n=self.number):
                    self.last = kind
                    return True
                if not self.game.session:
                    break
                time.sleep(0.3)
        return False

    def poll(self):
        """Takes messages from the game until the connection or Claude Code ends. Returns why it ended."""
        b = self.b
        while started(self.claude) == self.born:
            try:
                m = self.game.call("/chat/next", timeout=40)
            except b.Impostor:
                return "WARNING: another program has taken the game's port. Nothing was sent to it."
            except b.Unauthorized:
                return "The player disconnected, or the session in the game ended."
            except ConnectionRefusedError:
                return "The game closed."
            except b.NETWORK:
                time.sleep(1)
                continue
            if m.get("type") == "prompt" and type(m.get("text")) is str:
                with self.cond:
                    self.waiting.append(m)
                    alone = not self.asking
                    self.cond.notify_all()
                if self.wake:
                    threading.Thread(target=self.call, args=(m,), daemon=True).start()
                elif alone:
                    self.game.event("status", "Waiting for Claude")
            elif m.get("type") == "stop":
                self.stop()
        return "The session that joined has ended."

    def call(self, m):
        """Tells Codex that there is a message."""
        self.game.event("status", "Waiting for Codex")
        why = self.wake()
        if why:
            with self.cond:
                if m not in self.waiting:
                    return
                self.waiting.remove(m)
            self.game.event("error", f"Codex could not be told about this prompt: {why}")

    def stop(self):
        with self.cond:
            if self.job:
                self.stopped = True
            self.job, self.waiting = None, []
            self.cond.wait_for(lambda: not self.calls, 5)  # the game has ended them already; their answers come first
        self.game.event("error", "Stopped.")

    def end(self, why):
        with self.cond:
            busy = self.job or self.waiting
            self.over = self.over or why
            self.cond.notify_all()
        if busy:
            self.game.event("error", "The agent left the chat.")

    # ---- from Claude: each returns (worked, text)
    def next(self, gone):
        with self.cond:
            if self.job:
                return False, "Answer this message first, with reply:\n" + self.job
            if self.wake and not self.waiting and not self.over:
                self.stopped = False
                return True, "There is no message now. End your turn. You get a message here when the player writes."
            self.asking += 1
            me, self.stopped = self.asking, False
            try:
                while not self.waiting and not self.over and self.asking == me:
                    if gone():
                        return False, ""
                    self.cond.wait(1)
                if self.over:
                    return True, f"{self.over} {OVER}"
                if self.asking != me:
                    return False, "Another next is waiting already. This one ended."
                if gone():
                    return False, ""  # the message stays for the next one
                self.job = self.letter(self.waiting.pop(0))
                self.last = ""
            finally:
                if self.asking == me:
                    self.asking = 0
        self.game.event("status", "Thinking")
        return True, self.job or STOPPED

    def letter(self, m):
        text = "[Message from the player in the game. Answer with reply.]\n"
        chat, past = m.get("chat"), m.get("past")
        if chat not in self.chats:
            self.chats.add(chat)
            if type(past) is str and past:
                text += f"[Earlier in this chat, as background:]\n{past}\n"
        rules = m["rules"] if type(m.get("rules")) is str else ""
        f = Path(self.home.name, "standing-instructions.md")
        if rules != self.rules:
            f.write_text(rules, encoding="utf-8")
            new = self.b.standing(self.rules, rules)
            text += new if len(new) < 8000 else f"[The player's standing instructions are new or changed. Read them first, all of them: {f}]\n"  # Claude Code cuts long output
            self.rules = rules
        elif rules:
            text += f"[The player's standing instructions are as before: {f}]\n"  # Claude may have forgotten them in a long session
        now = self.b.prefab_lists(m.get("prefabs"))
        if now and now != self.prefabs:
            f = Path(self.home.name, "can-be-built.txt")
            f.write_text(self.b.listing(None, now), encoding="utf-8")
            text += f"[The list of what can be built now is {'in' if self.prefabs is None else 'new in'} {f}]\n"
            self.prefabs = now
        if type(m.get("selection")) is dict:
            text += f"[Selected area: {json.dumps(m['selection'])}]\n"
        return text + "[New message:]\n" + m["text"]

    def rpc(self, method, params):
        return self.b.forward(self.game, {"jsonrpc": "2.0", "id": 1, "method": method, "params": params})

    def tools(self, names):
        a = self.rpc("tools/list", {})
        try:
            every = a["result"]["tools"]
            if names:
                some = [t for t in every if t["name"] in names]
                return len(some) == len(set(names)), json.dumps(some, indent=1, ensure_ascii=False) if some else "There is no such tool."
            return True, "\n".join(f"{t['name']}: {' '.join(str(t.get('description', '')).split()).split('. ')[0][:200]}" for t in every)
        except (KeyError, TypeError):
            return False, json.dumps(a)

    def tool(self, name, args):
        with self.cond:
            if self.stopped:
                return False, STOPPED
            job = self.job
            self.calls += 1
        try:
            msg = {"method": "tools/call", "params": {"name": name, "arguments": args}}
            if job:
                self.game.event("status", name.replace("_", " ")[:60])
            a = self.rpc(msg["method"], msg["params"])
            line = self.b.tool_line(msg, a)
            if line and job and self.job is job:
                self.post("tool", line)
        finally:
            with self.cond:
                self.calls -= 1
                self.cond.notify_all()
        if self.stopped:
            return False, STOPPED
        try:
            if "error" in a:
                return False, str(a["error"].get("message"))
            out = []
            for c in a["result"].get("content", []):
                if c.get("type") == "text":
                    out.append(c["text"])
                elif c.get("type") == "image":
                    with self.cond:
                        self.pictures += 1
                        f = Path(self.home.name, f"picture-{self.pictures}.{'png' if c.get('mimeType') == 'image/png' else 'jpg'}")
                    f.write_bytes(base64.b64decode(c["data"]))
                    out.append(f"Picture: {f}")
            return not a["result"].get("isError"), "\n".join(out)
        except (KeyError, TypeError, ValueError, AttributeError):
            return False, json.dumps(a)

    def say(self, text, last):
        with self.cond:
            if self.stopped:
                return False, STOPPED
            job = self.job
            if not job:
                return False, "There is no message to answer. next shows whether there is one."
        if not text.strip():
            return False, "The text is empty."
        if not self.post("delta", text.strip()):
            return False, "The game did not take it. Try again."
        if last:
            with self.cond:
                if self.job is not job:
                    return False, STOPPED
                self.job = None
            self.game.event("done")
            return True, "Sent. End your turn." if self.wake else "Sent. Run next again, in the background."
        return True, "Sent."

    # ---- the socket
    def answer(self, s):
        def gone():
            try:
                return s.recv(1, socket.MSG_PEEK | socket.MSG_DONTWAIT) == b""
            except BlockingIOError:
                return False
            except OSError:
                return True
        with s:
            try:
                peer = int.from_bytes(s.getsockopt(socket.SOL_SOCKET, socket.SO_PEERCRED, 12)[:4], sys.byteorder)
                if started(self.claude) != self.born or not self.b.descends(peer, self.claude):
                    good, text = False, "Another session is connected to the game."
                else:
                    q = json.loads(s.makefile("rb").readline())
                    do, a = q["do"], q["args"]
                    if do == "next":
                        good, text = self.next(gone)
                    elif self.over:
                        good, text = False, f"{self.over} {OVER}"
                    elif do == "leave":
                        good, text = True, "Left the game's chat."
                        self.end("The agent left the chat.")
                        t = threading.Timer(0.3, os.kill, (os.getpid(), signal.SIGTERM))
                        t.daemon = True
                        t.start()
                    elif not self.game.session:
                        good, text = False, "Not connected to the game yet: the player clicks Connect in the game, compares the digits and clicks Allow."
                    elif do == "tools":
                        good, text = self.tools(a)
                    elif do == "tool":
                        good, text = self.tool(a[0], a[1])
                    elif do in ("say", "reply"):
                        good, text = self.say(a[0], do == "reply")
                    else:
                        good, text = False, "Unknown command."
                s.sendall(json.dumps([good, text]).encode() + b"\n")
            except (OSError, ValueError, KeyError, TypeError, IndexError):
                pass

    def serve(self, listener):
        while True:
            try:
                s, _ = listener.accept()
            except OSError:
                return
            threading.Thread(target=self.answer, args=(s,), daemon=True).start()


def door(b):
    return b.runtime("subcontractor-join.sock")


def ask(b, do, args):
    """One short command: passes it to the program that holds the connection, and prints the answer."""
    with socket.socket(socket.AF_UNIX) as s:
        try:
            s.connect(door(b))
            s.sendall(json.dumps({"do": do, "args": args}).encode() + b"\n")
            line = s.makefile("rb").readline()
        except OSError:
            line = b""
    if not line:
        sys.exit("Not connected to the game. Start --join in the background first.")
    good, text = json.loads(line)
    print(text)
    sys.exit(0 if good else 1)


def hold(b, game):
    found = above()
    if not found:
        sys.exit("--join is for a Claude Code or Codex session that is already open: ask the agent there to run it.")
    kind, agent, exe = found
    wake = codex_waker(b, exe) if kind == "codex" else None
    alone = b.only_one()
    if not alone:
        sys.exit("The Subcontractor app is running, and only one of the two can answer the chat. Ask the player to exit it, or to let you run --quit. It can be opened again afterwards.")
    desk, path = Desk(b, game, agent, wake), door(b)
    tell, why = b.Tell(True), "The connection was ended."
    try:
        with socket.socket(socket.AF_UNIX) as listener:
            threading.Thread(target=watch, args=(desk,), daemon=True).start()
            Path(path).unlink(missing_ok=True)  # left by one that was killed; the lock says that none runs
            old = os.umask(0o177)
            try:
                listener.bind(path)
            finally:
                os.umask(old)
            listener.listen(8)
            threading.Thread(target=desk.serve, args=(listener,), daemon=True).start()
            game.wait_for_player(tell, first=True)
            game.event("who", "codex" if wake else "session")
            why = desk.poll()
            if desk.over:
                why = desk.over
            print(why, flush=True)
    finally:
        desk.end(why)
        time.sleep(0.5)  # a waiting next still gets to hear it
        Path(path).unlink(missing_ok=True)
        desk.home.cleanup()
        os.ftruncate(alone.file, 0)


def watch(desk):
    """Ends this program when the agent that started it is gone, also while it still waits for the player."""
    while started(desk.claude) == desk.born:
        time.sleep(2)
    os.kill(os.getpid(), signal.SIGTERM)


def main(b, words, port):
    do, rest = (words[0], words[1:]) if words else ("", [])
    if do in ("say", "reply"):
        return ask(b, do, [" ".join(rest) if rest else sys.stdin.read()])
    if do == "tool" and rest:
        try:
            args = json.loads(rest[1]) if len(rest) > 1 else {}
        except ValueError as e:
            sys.exit(f"The arguments are not JSON: {e}")
        if type(args) is not dict:
            sys.exit("The arguments must be a JSON object.")
        return ask(b, do, [rest[0], args])
    if do == "tools" or do in ("next", "leave") and not rest:
        return ask(b, do, rest)
    if words:
        found = above()
        print(HELP.format(me=command(b), system=b.SYSTEM, **(CODEX if found and found[0] == "codex" else CLAUDE)))
        return sys.exit(0 if do == "help" else 1)
    signal.signal(signal.SIGTERM, lambda *_: sys.exit(0))
    hold(b, b.Game(port))
