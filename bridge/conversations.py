"""The Claude Code conversations on this computer, for the player to choose from in the game. Read only when the player opens that list.
Claude Code has no command that lists them, so this reads the start and the end of its own files. A file that looks different is left out."""
import html, json, os, re, tempfile
from pathlib import Path

ID = re.compile(r"[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}")
OURS = re.compile(r"-citymcp-.{8}$")  # the in-game agent's own folders
MOST, HEAD, TAIL = 40, 512 * 1024, 64 * 1024


def root():
    return Path(os.environ.get("CLAUDE_CONFIG_DIR") or Path.home() / ".claude") / "projects"


def words(text):
    """What the person typed, on one line, without the markup that programs put around it."""
    said = re.search(r'<message [^>]*trigger="true"[^>]*>(.*?)</message>', text, re.S)  # a thread of a claude.ai project
    text = said.group(1) if said else re.sub(r"<(system-reminder|local-command-[a-z]+|command-[a-z]+)>.*?</\1>", " ", text, flags=re.S)
    text = html.unescape(re.sub(r"</?[a-zA-Z][^<>]*>", " ", text))
    return " ".join("".join(c if c.isprintable() else " " for c in text).split())


def entries(data):
    for line in data.split(b"\n"):
        try:
            o = json.loads(line)
        except (ValueError, RecursionError):
            continue
        if type(o) is dict:
            yield o


def about(path):
    """(title, folder, last) of one conversation, or None when nobody typed anything in it. The title is the one Claude Code gave it, or
    its summary, or else the first message; last is the latest message the person typed (from the end of the file)."""
    size = path.stat().st_size
    with open(path, "rb") as f:
        head = f.read(HEAD)
        f.seek(max(0, size - TAIL))
        tail = f.read() if size > HEAD else b""
    title = first = folder = last = summary = ""
    for o in entries(head + b"\n" + tail):
        for k in ("customTitle", "aiTitle"):
            if type(o.get(k)) is str and (k == "customTitle" or not title):
                title = words(o[k]) or title
        if o.get("type") == "summary" and type(o.get("summary")) is str:
            summary = words(o["summary"]) or summary
        if o.get("type") == "user" and not o.get("isMeta") and not o.get("isSidechain") and type(o.get("message")) is dict:
            m = o["message"].get("content")
            if type(m) is list:
                m = " ".join(x["text"] for x in m if type(x) is dict and x.get("type") == "text" and type(x.get("text")) is str)
            if type(m) is str and words(m):
                last = words(m)
        if o.get("type") != "user" or first or o.get("isMeta") or o.get("isSidechain") or type(o.get("message")) is not dict:
            continue
        c = o["message"].get("content")
        if type(c) is list:
            c = " ".join(x["text"] for x in c if type(x) is dict and x.get("type") == "text" and type(x.get("text")) is str)
        if type(c) is str:
            first = words(c)
            if first and type(o.get("cwd")) is str:
                if Path(tempfile.gettempdir()) in Path(o["cwd"]).parents:
                    return None  # a program's own, not one that the player would look for
                folder = words(re.split(r"[\\/]", o["cwd"].rstrip("\\/"))[-1])
    return ((title or summary or first)[:120], folder[:60], last[:160] if last != first or title or summary else "") if first else None


def newest():
    """The last used conversations: {id, title, folder, at}, at in seconds since 1970."""
    files = []
    for d in root().glob("*"):
        if OURS.search(d.name):
            continue
        for f in d.glob("*.jsonl"):
            if ID.fullmatch(f.stem):
                try:
                    files.append((f.stat().st_mtime, f))
                except OSError:
                    pass
    out = []
    for at, f in sorted(files, key=lambda x: x[0], reverse=True):
        try:
            a = about(f)
        except OSError:
            a = None
        if a:
            out.append({"id": f.stem, "title": a[0], "folder": a[1], "last": a[2], "at": int(at)})
        if len(out) == MOST:
            break
    return out


def spent(name):
    """What the conversation has cost already, in US dollars. Claude Code counts it again in a copy."""
    cost = 0.0
    for f in root().glob(f"*/{name}.jsonl"):
        try:
            with open(f, "rb") as lines:
                for line in lines:
                    if line.startswith(b'{"type":"cost-state"'):
                        cost = float(json.loads(line)["totalCostUSD"])
        except (OSError, ValueError, KeyError, TypeError):
            pass
    return cost
