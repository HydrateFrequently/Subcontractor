"""OpenAI's Codex as the agent in the game, for players with a ChatGPT plan. EXPERIMENTAL: tried with the real Codex, but never with OpenAI's own service.

Codex runs without a window ("codex app-server") and stays open between prompts. It signs in by itself: this file never sees the login.
The city tools go through the same pipe, so Codex gets no address and no token. Each conversation is one of Codex's isolated threads:
no shell, no files, no web search, and nothing from the player's own Codex settings but the login, the model and the provider.
Such a thread cannot be opened again after Codex has ended. The conversation then goes on from the text that the game sends.
"""
import json, math, queue, re, secrets, subprocess, tempfile, threading, time
from pathlib import Path

MODEL = re.compile(r"[\w.:/@-]{1,100}")
REPORT = "Codex support is experimental. Please report this at github.com/HydrateFrequently/Subcontractor/issues"
SIGN_IN = "Codex is not signed in. Open a terminal, run: codex login - and sign in with your ChatGPT account. Then try again."
EARLIER = 200_000  # characters of an earlier conversation that a new one gets, the newest first: about 50,000 tokens
OLD = "This Codex is too old to be limited to the city tools, so it was not used. Update Codex and try again."
WHY = {  # Codex's names for what went wrong
    "usageLimitExceeded": "Your ChatGPT plan's Codex limit is used up for now.",
    "rateLimitExceeded": "OpenAI wants fewer requests at the moment. Wait a little and try again.",
    "serverOverloaded": "OpenAI is overloaded at the moment. Try again later.",
    "unauthorized": SIGN_IN,
    "modelNotFound": "Your account cannot use this model. Choose another one.",
    "contextWindowExceeded": "This conversation became too long for the model. The next prompt goes on with a shorter version of it.",
}


class Failed(Exception):
    """Codex refused a request, or ended."""


def plan_limits(r):
    """The plan's 5-hour and 7-day windows, as the game takes them, or None. Nothing is guessed: windows of another length are left out."""
    if type(r) is not dict or r.get("limitId") not in (None, "codex"):  # some models have a limit of their own
        return None
    out = {}
    for w in (r.get("primary"), r.get("secondary")):
        if type(w) is dict:
            name, used, resets = {300: "five_hour", 10080: "seven_day"}.get(w.get("windowDurationMins")), w.get("usedPercent"), w.get("resetsAt")
            if name and type(used) in (int, float) and math.isfinite(used) and 0 <= used <= 1000 and type(resets) is int:
                out[name] = {"used": used / 100, "resets": resets}
    return out or None


def counts(u):
    """[new, written to the cache, read from the cache, answer] of one request. OpenAI counts the cached tokens in the input too."""
    def n(k):
        return u[k] if type(u.get(k)) is int and 0 <= u[k] < 10 ** 10 else 0
    cached, written = n("cachedInputTokens"), n("cacheWriteInputTokens")
    return [max(0, n("inputTokens") - cached - written), written, cached, n("outputTokens")]


def reply(got):
    """The game's answer to a tool call, as Codex takes it."""
    if "error" in got:
        return {"success": False, "contentItems": [{"type": "inputText", "text": str((got["error"] or {}).get("message"))}]}
    r, items = got.get("result") or {}, []
    for c in r.get("content") or []:
        if c.get("type") == "text":
            items.append({"type": "inputText", "text": c.get("text", "")})
        elif c.get("type") == "image":
            items.append({"type": "inputImage", "imageUrl": f"data:{c.get('mimeType')};base64,{c.get('data')}"})
    return {"success": r.get("isError") is not True, "contentItems": items or [{"type": "inputText", "text": "(empty)"}]}


class Codex:
    def __init__(self, b, path, agent):
        self.b, self.path, self.agent, self.game = b, path, agent, agent.game
        self.proc, self.err = None, None
        self.usual = None  # the model that Codex takes when the player chose none
        self.number, self.waiting = 0, {}
        self.gate, self.making = threading.Lock(), threading.RLock()
        self.job, self.news, self.reply = None, queue.Queue(), None  # the running prompt
        self.thread, self.turn = None, None
        self.slots = threading.Semaphore(4)

    # ---- the program

    def start(self):
        with self.making:
            if self.proc and self.proc.poll() is None:
                return
            self.close()
            self.err = tempfile.TemporaryFile("w+", encoding="utf-8", errors="replace")
            # Without quotes in the arguments: on Windows codex can be a .cmd file.
            p = subprocess.Popen([self.path, "app-server", "-c", "web_search=disabled"], stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=self.err, text=True,
                                 encoding="utf-8", errors="replace", cwd=self.agent.home.name, start_new_session=True, **self.b.HIDDEN)
            self.proc = p
            threading.Thread(target=self.read, args=(p,), daemon=True).start()
            try:
                self.ask("initialize", {"clientInfo": {"name": "subcontractor", "title": "Subcontractor", "version": "1"}, "capabilities": {"experimentalApi": True}})
            except Failed:
                self.close()
                raise
            self.send({"method": "initialized"})

    def close(self):
        """Codex cannot go on with an isolated thread after this."""
        p, self.proc, self.thread = self.proc, None, None
        if p:
            self.b.Agent.kill(p)
            try:
                p.wait(2)
            except subprocess.TimeoutExpired:
                self.b.Agent.kill(p, True)
                p.wait()

    def send(self, o):
        p = self.proc
        with self.gate:
            try:
                p.stdin.write(json.dumps(o) + "\n")
                p.stdin.flush()
            except (OSError, ValueError, AttributeError):
                pass  # it ended; read() tells everyone who waits

    def ask(self, method, params, timeout=60):
        box = queue.Queue()
        with self.gate:
            self.number += 1
            n = self.number
            self.waiting[n] = box
        self.send({"id": n, "method": method, "params": params})
        p, end = self.proc, time.monotonic() + timeout
        try:
            while True:
                try:
                    m = box.get(timeout=0.5)
                    break
                except queue.Empty:
                    if not p or p.poll() is not None or time.monotonic() > end:
                        raise Failed(self.last_words() or f"Codex did not answer ({method}).") from None
        finally:
            self.waiting.pop(n, None)
        if type(m.get("result")) is not dict:
            raise Failed(str((m.get("error") or {}).get("message") or f"Codex refused {method}."))
        return m["result"]

    def last_words(self):
        try:
            self.err.seek(0)
            return re.sub(r"\x1b\[[\d;]*m", "", self.err.read())[-300:].strip()
        except (OSError, ValueError, AttributeError):
            return ""

    def read(self, p):
        for line in p.stdout:
            try:
                m = json.loads(line)
            except (ValueError, RecursionError):
                continue
            if type(m) is not dict:
                continue
            if "method" not in m:
                box = self.waiting.get(m["id"]) if type(m.get("id")) in (int, str) else None  # a list or an object as id would end this thread
                if box:
                    box.put(m)
            elif "id" in m:
                threading.Thread(target=self.answer, args=(m,), daemon=True).start()
            else:
                self.news.put((p, m["method"], m["params"] if type(m.get("params")) is dict else {}))
        self.news.put((p, "ended", {}))

    def answer(self, m):
        """Codex asks for something. Only the city tools are answered; every other question, such as for more rights, is refused."""
        q, job, out = m["params"] if type(m.get("params")) is dict else {}, self.job, self.reply
        if m["method"] != "item/tool/call" or type(q.get("tool")) is not str:
            return self.send({"id": m["id"], "error": {"code": -32601, "message": "not supported"}})
        with self.slots:
            if not job or job.over or job.stopped or q.get("threadId") != self.thread:
                got = {"error": {"message": "The player stopped this."}}
            else:
                call = {"jsonrpc": "2.0", "id": 1, "method": "tools/call", "params": {"name": q["tool"], "arguments": q["arguments"] if type(q.get("arguments")) is dict else {}}}
                got = self.b.forward(self.game, call) or {}
                line = self.b.tool_line(call, got)
                if line and not job.over:
                    out.post("tool", line)
        self.send({"id": m["id"], "result": reply(got)})

    # ---- what the player should know

    def account(self):
        """Raises Failed when the player has to sign in. A new login is only noticed by a new Codex, so this one is ended then."""
        a = self.ask("account/read", {})
        if a.get("account") is None and a.get("requiresOpenaiAuth"):
            if not self.job:
                self.close()
            raise Failed(SIGN_IN)
        return a.get("account") or {}

    def look(self):
        """For the game's window when Codex is chosen: the models of this account, the plan's limits, and what is missing."""
        note, models = "", []
        try:
            self.start()
            a = self.account()
            if a.get("type") == "apiKey":
                note = "Codex is signed in with an API key: you pay OpenAI for the use, on top of any plan."
            for m in self.ask("model/list", {}).get("data") or []:
                if type(m.get("model")) is str and MODEL.fullmatch(m["model"]) and not m.get("hidden"):
                    models.append({"id": m["model"], "name": str(m.get("displayName") or m["model"])})
            if a.get("type") == "chatgpt":
                self.limits(self.ask("account/rateLimits/read", {}).get("rateLimits"))
        except (Failed, OSError) as e:
            note = str(e)
        self.game.event("codex", note, models=models)

    def limits(self, r):
        lim = plan_limits(r)
        if lim and lim != self.agent.limits:
            self.agent.limits = lim
            self.game.event("limits", windows=lim)

    # ---- one prompt

    def tools(self):
        def get(method):
            a = self.b.forward(self.game, {"jsonrpc": "2.0", "id": 1, "method": method, "params": {}}) or {}
            if type(a.get("result")) is not dict:
                raise Failed("The game did not give its list of tools.")
            return a["result"]
        return [{"type": "function", "name": t["name"], "description": t.get("description", ""), "inputSchema": t["inputSchema"]} for t in get("tools/list")["tools"]], get("initialize").get("instructions") or "-"

    def talks(self):
        """The player's earlier Codex conversations, newest first: {id, title, folder, at, by}. Codex lists them itself; no login is needed."""
        self.start()
        past, out = self.b.part("conversations"), []
        for t in self.ask("thread/list", {"limit": 100, "sortKey": "updated_at", "sortDirection": "desc", "modelProviders": [], "sourceKinds": ["cli", "vscode", "exec", "appServer"]}).get("data") or []:
            if type(t) is not dict or type(t.get("id")) is not str or not past.ID.fullmatch(t["id"]) or t.get("ephemeral") or type(t.get("updatedAt")) is not int:
                continue
            cwd = t["cwd"] if type(t.get("cwd")) is str else ""
            title = past.words(str(t.get("name") or "")) or past.words(str(t.get("preview") or ""))
            if title and Path(tempfile.gettempdir()) not in Path(cwd).parents:  # else a program's own
                out.append({"id": t["id"], "title": title[:120], "folder": past.words(re.split(r"[\\/]", cwd.rstrip("\\/"))[-1])[:60], "at": t["updatedAt"], "by": "codex"})
        return out[:past.MOST]

    def earlier(self, job):
        """What a new conversation knows from the earlier one that the player chose, as items of OpenAI's Responses API.
        Codex's own copy of a conversation (thread/fork) would keep the shell and the files, so only the messages go into an isolated one."""
        if not job.agent:
            return []
        try:
            turns = self.ask("thread/read", {"threadId": job.agent, "includeTurns": True})["thread"]["turns"]
        except Failed as e:
            raise Failed(f"The chosen conversation could not be opened. Choose another agent. Codex said: {e}") from None
        said = []
        for item in (i for t in turns for i in t.get("items") or []):
            if item.get("type") == "userMessage":
                said.append(("user", "\n".join(c["text"] for c in item.get("content") or [] if c.get("type") == "text" and type(c.get("text")) is str)))
            elif item.get("type") == "agentMessage" and type(item.get("text")) is str:
                said.append(("assistant", item["text"]))
        out, room = [], EARLIER
        for who, text in reversed(said):
            if not text.strip():
                continue
            if room <= 0:
                out.append(("user", "[The start of this conversation was left out: it is too long.]"))
                break
            out.append((who, text if len(text) <= room else "[...] " + text[-room:]))
            room -= len(text)
        if not out:
            raise Failed("The chosen conversation has no messages that could be read. Choose another agent.")
        return [{"type": "message", "role": who, "content": [{"type": "input_text" if who == "user" else "output_text", "text": text}]} for who, text in reversed(out)]

    def open(self, items):
        """A new conversation with nothing but the city tools."""
        tools, how = self.tools()
        r = self.ask("thread/start", {"isolatedDynamicTools": True, "ephemeral": True, "environments": [], "approvalPolicy": "never", "sandbox": "read-only", "cwd": self.agent.home.name,
                                      "baseInstructions": self.b.SYSTEM, "developerInstructions": how, "dynamicTools": tools})
        if r.get("isolatedDynamicTools") is not True:
            self.close()  # an older Codex does not know the word and would offer a shell
            raise Failed(OLD)
        self.usual, self.thread = r.get("model"), r["thread"]["id"]
        if items:
            self.ask("thread/inject_items", {"threadId": self.thread, "items": items})

    def run(self, job):
        agent, game = self.agent, self.game
        agent.doing, agent.limits = "", None
        while True:
            job.over, resumed = False, self.resume(job)
            try:
                why = self.once(job)
            except (Failed, OSError, KeyError, TypeError) as e:
                why = str(e) if isinstance(e, (Failed, OSError)) else f"Codex answered in a way that this app does not know ({type(e).__name__}: {e}). {REPORT}"
            finally:
                job.over, self.job = True, None
            if why is None or job.stopped:
                break
            agent.session = None  # what made it fail could be in the conversation, so the next one starts from the text
            if not resumed or job.started:
                break  # else Codex had ended while nobody looked
        agent.pay()
        if job.stopped:
            game.event("error", "Stopped.")
        elif why is None:
            game.event("done")
        else:
            game.event("error", why)

    def resume(self, job):
        """True when the conversation of this chat is still open in Codex."""
        agent, key = self.agent, (job.chat, "codex", job.agent)
        if agent.chat == key and self.thread and agent.session == self.thread and self.proc and self.proc.poll() is None:
            return True
        if self.thread:
            self.send({"id": 0, "method": "thread/unsubscribe", "params": {"threadId": self.thread}})
        agent.chat, agent.session, self.thread, agent.known, agent.rules = key, None, None, None, ""
        agent.game.event("fresh")  # the mod gives its planning guides again
        return False

    def once(self, job):
        """Returns None when Codex finished, else the reason."""
        agent, past, first = self.agent, "", ""
        self.start()
        if not self.thread:
            self.account()
            self.open(self.earlier(job))
            agent.session = self.thread
            past = f"[Earlier in this chat:]\n{job.past}\n" if job.past else ""
            first = self.b.COPY if job.agent else ""
        if job.stopped:
            return None
        before = first + self.b.standing(agent.rules, job.rules) + self.b.listing(agent.known, job.prefabs) + past
        why = self.talk(job, f"{before}[New message:]\n{job.text}" if before else job.text)
        if job.started and not job.forgot:
            agent.known, agent.rules = job.prefabs or agent.known, job.rules
        return why

    def halt(self, p):
        if self.turn:
            self.send({"id": 0, "method": "turn/interrupt", "params": {"threadId": self.thread, "turnId": self.turn}})

        def hard():
            if self.job and self.job.stopped and self.proc is p:
                self.close()
        t = threading.Timer(5, hard)
        t.daemon = True
        t.start()

    def talk(self, job, text):
        """Returns None when Codex finished, else the reason."""
        agent, game, p, out = self.agent, self.game, self.proc, self.b.Reply(self.agent)
        while not self.news.empty():
            self.news.get()
        self.turn, self.reply, self.job = None, out, job
        used, sent, total, calls, said, model = [0, 0], 0.0, None, [], False, job.model or self.usual
        job.interrupt = lambda: self.halt(p)
        try:
            self.turn = self.ask("turn/start", {"threadId": self.thread, "model": model, "input": [{"type": "text", "text": text}]})["turn"]["id"]
            job.started = True
            game.event("model", model or "", choice=job.model or "", by="codex")
            if job.stopped:
                job.interrupt()
            why = "Codex ended."
            while True:
                try:
                    who, kind, m = self.news.get(timeout=0.2)
                except queue.Empty:
                    out.flush()
                    continue
                if who is not p:
                    continue
                if kind == "ended":
                    why = self.last_words() or f"Codex ended with code {p.poll()}. {REPORT}"
                    break
                if kind == "account/rateLimits/updated":
                    self.limits(m.get("rateLimits"))
                if m.get("threadId") != self.thread:
                    continue
                item = m["item"] if type(m.get("item")) is dict else {}
                if kind == "item/agentMessage/delta" and type(m.get("delta")) is str:
                    out.add(m["delta"])
                    said = True
                elif kind == "item/started" and item.get("type") == "agentMessage" and said:
                    out.add("\n")  # Codex can say several things in a row
                    said = False
                elif kind == "item/started" and item.get("type") == "dynamicToolCall":
                    out.flush()
                    said, agent.doing = False, str(item.get("tool")).replace("_", " ")
                    game.event("status", agent.doing)
                elif kind == "thread/compacted" or kind == "item/completed" and item.get("type") == "contextCompaction":
                    job.forgot, agent.known, agent.rules = True, None, ""
                elif kind == "thread/tokenUsage/updated":
                    u = m["tokenUsage"]
                    if u["total"] != total:
                        total = u["total"]
                        calls.append(counts(u["last"]))
                        used = [used[0] + sum(calls[-1][:3]), used[1] + calls[-1][3]]
                        if time.monotonic() - sent > 0.5:
                            sent = time.monotonic()
                            game.event("tokens", input=used[0], output=used[1])
                elif kind == "error" and m.get("willRetry"):
                    game.event("status", "Lost OpenAI, trying again")
                elif kind == "turn/completed":
                    why = self.reason(m["turn"])
                    break
        finally:
            job.over = True
            out.finish()
            if used != [0, 0]:
                game.event("tokens", input=used[0], output=used[1])  # the last numbers, also when they came quickly
            if calls:
                with agent.paying:
                    agent.bills.append({"calls": calls[-200:], "model": model or "", "id": secrets.token_hex(8)})
        return why

    @staticmethod
    def reason(turn):
        if turn.get("status") == "completed":
            return None
        e = turn.get("error") or {}
        kind, said = e.get("codexErrorInfo"), " ".join(str(e.get("message") or turn.get("status")).split())[:500]
        if type(kind) is dict and any(type(x) is dict and x.get("httpStatusCode") == 401 for x in kind.values()) or "401 Unauthorized" in said:
            kind = "unauthorized"
        return f"{WHY[kind]} OpenAI said: {said}" if type(kind) is str and kind in WHY else f"Codex could not finish: {said} {REPORT}"
