/*!
 * Cities: Skylines II UI Module
 *
 * Id: CityMcp
 * Author: CityMcp
 * Version: 0.3.0
 * Dependencies: 
 */
const React = window.React;
const { bindValue, useValue, trigger } = window["cs2/api"];
const h = React.createElement;
const G = "cityMcp";
const state$ = bindValue(G, "state", '{"messages":[]}');
const earlier$ = bindValue(G, "earlier", "[]"); // the chat but its last message: sent only when it changes, not with every piece of an answer
const rules$ = bindValue(G, "rules", '{"files":[],"city":"","cityName":"","error":"","saved":0,"max":8000}'); // the .md files with standing instructions

const { Scrollable, FloatingButton } = window["cs2/ui"] || {}; // the game's own: the scroll bar, and the round buttons at the top left

// The button and the window sit in different places of the game's screen, so whether the window is open is kept here.
let shown = false; const watchers = new Set();
const show = (v) => { shown = v; watchers.forEach((f) => f(v)); };
function useShown() {
  const [v, set] = React.useState(shown);
  React.useEffect(() => { watchers.add(set); set(shown); return () => { watchers.delete(set); }; }, []);
  return v;
}
// Text beside buttons. It wraps and gives way, so that the buttons stay inside the window: the game's browser does not shrink text by itself.
const say = (t) => h("div", { className: "citymcp-text" }, t);
const PLAN_STATE = { waiting: "waiting", working: "working", checking: "checking", mending: "being mended", done: "done", failed: "needs you", stopped: "needs you", removed: "removed", undone: "undone" };
/** A split build: its areas with purpose, cost and state, and its buttons. */
function Plan({ plan, act, busy }) {
  const idle = !busy && plan.state !== "roads" && plan.state !== "building";
  const head = plan.state === "proposed" ? "Plan: " + plan.areas.length + " areas, " + plan.roads + " main roads, about " + plan.total + (plan.demolish ? ", demolishes " + plan.demolish : "")
    : plan.state === "roads" ? "Plan: building the main roads" : plan.state === "building" ? "Plan: building, " + plan.spent + " of " + plan.approved + " spent"
    : plan.state === "done" ? "Plan built: " + plan.spent + " spent" : "Plan paused" + (plan.note ? ": " + plan.note : "");
  const left = plan.areas.some((a) => a.state === "waiting" || a.state === "stopped");
  const running = plan.state === "building" || plan.state === "roads";
  // Each area its own line: what its helper does now, and its own Stop, Remove or Undo.
  const button = (a) => running && a.state === "working" ? act("Stop", () => trigger(G, "plan", "stop:" + a.n))
    : idle && (a.state === "waiting" || a.state === "stopped") ? act("Remove", () => trigger(G, "plan", "remove:" + a.n))
    : idle && (a.state === "done" || a.state === "failed") ? act("Undo", () => trigger(G, "plan", "undo:" + a.n)) : null;
  return h("div", { className: "citymcp-plan" },
    h("div", { className: "citymcp-row citymcp-sel" }, say(head)),
    plan.areas.filter((a) => a.state !== "removed").map((a) => h("div", { key: a.n, className: "citymcp-row citymcp-next", onMouseEnter: () => trigger(G, "plan", "hover:" + a.n), onMouseLeave: () => trigger(G, "plan", "hover:0") },
      h("div", { className: "citymcp-cut" }, a.n + ". " + a.purpose + (a.cost ? ", about " + a.cost : "") + (PLAN_STATE[a.state] && (a.state !== "waiting" || plan.state !== "proposed") ? " (" + PLAN_STATE[a.state] + ")" : "")
        + (a.state === "working" && a.action ? ": " + a.action : a.note ? ": " + a.note : "")),
      button(a))),
    idle && plan.state !== "done" ? h("div", { className: "citymcp-row" },
      left ? act(plan.state === "proposed" ? "Build all" : "Continue", () => trigger(G, "plan", "all")) : null,
      left ? act("Build next", () => trigger(G, "plan", "next")) : null,
      act(plan.state === "proposed" ? "Drop plan" : "End", () => trigger(G, "plan", "end"))) : null,
    idle && plan.state === "done" ? h("div", { className: "citymcp-row" }, act("Close", () => trigger(G, "plan", "end"))) : null);
}
const pickedCount = (label) => { const m = /(\d+) picked/.exec(label || ""); return m ? m[1] : "0"; };

// The agent writes markdown; the window shows the plain kinds of it: **bold**, *italic*, `code`, lists and headings. Nothing else is read as markup.
function inline(t, key) {
  const out = []; const re = /\*\*([^*\n]+)\*\*|__([^_\n]+)__|`([^`\n]+)`|(^|[^\w*])\*([^*\s][^*\n]*?)\*(?!\w)|(^|[^\w_])_([^_\s][^_\n]*?)_(?!\w)/g;
  let at = 0, m, i = 0;
  while ((m = re.exec(t))) {
    const lead = m[4] || m[6] || "";
    if (m.index + lead.length > at) out.push(t.slice(at, m.index + lead.length));
    const k = key + "." + i++;
    if (m[1] || m[2]) out.push(h("span", { key: k, className: "citymcp-b" }, m[1] || m[2]));
    else if (m[3]) out.push(h("span", { key: k, className: "citymcp-code" }, m[3]));
    else out.push(h("span", { key: k, className: "citymcp-i" }, m[5] || m[7]));
    at = re.lastIndex;
  }
  if (at < t.length) out.push(t.slice(at));
  return out;
}
// Blank lines at the ends are dropped and runs of them become one: with pre-wrap each would be an empty line in the chat.
const md = (text) => text.replace(/^\s*\n|\s+$/g, "").replace(/\n[ \t]*(\n[ \t]*)+\n/g, "\n\n").split("\n").map((line, n) => {
  const head = /^\s{0,3}#{1,6}\s+(.*?)\s*#*\s*$/.exec(line);
  const item = /^(\s*)[-*+]\s+(.*)$/.exec(line);
  const body = head ? h("span", { className: "citymcp-b" }, inline(head[1], n)) : item ? [item[1] + "\u2022 ", inline(item[2], n)] : /^\s*([-*_])(\s*\1){2,}\s*$/.test(line) ? "" : inline(line, n);
  // A div per line and a small gap for a blank line: the game's browser drew the newlines of pre-wrap text as tall empty
  // lines, so a paragraph break became a big gap in the chat (seen in the game on 2026-12-22).
  return line.trim() === "" ? h("div", { key: n, className: "citymcp-gap" }) : h("div", { key: n, className: "citymcp-line-md" }, body);
});

// Token counts and the Claude plan's windows. 12345 -> "12.3k".
const short = (n) => n < 1000 ? String(n) : n < 1e6 ? (n / 1000).toFixed(n < 1e5 ? 1 : 0) + "k" : (n / 1e6).toFixed(1) + "M";
const two = (n) => (n < 10 ? "0" : "") + n;
const DAYS = ["Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat"];
// In the player's own time. Within a day the hour is enough, later also the weekday.
const when = (s) => { const d = new Date(s * 1000); return (s * 1000 - Date.now() > 86400000 ? DAYS[d.getDay()] + " " : "") + two(d.getHours()) + ":" + two(d.getMinutes()); };
function Usage({ u, plan }) {
  if (!u) return null;
  // A window whose reset has passed is old news: hidden, not guessed.
  const limits = plan ? (u.limits || []).filter((l) => l.resets * 1000 > Date.now()) : [];
  return h("div", { className: "citymcp-usage" },
    // In a row like the others: alone in the column, the text got no height in the game's browser and was drawn over the bar below.
    u.session ? h("div", { className: "citymcp-row citymcp-tokens" }, say((u.input || u.output ? "Prompt " + short(u.input) + " in" + (u.cached ? " (" + short(u.cached) + " cached)" : "") + " · " + short(u.output) + " out · " : "") + "session " + short(u.session))) : null,
    limits.map((l) => h("div", { key: l.name, className: "citymcp-row citymcp-limit" },
      h("div", { className: "citymcp-limit-name" }, l.name),
      h("div", { className: "citymcp-bar" }, h("div", { className: "citymcp-fill" + (l.used >= 90 ? " citymcp-high" : l.used >= 75 ? " citymcp-mid" : ""), style: { width: Math.min(100, l.used) + "%" } })),
      say(Math.round(l.used) + "% · resets " + when(l.resets)))));
}

// Where the player dragged the window by its title, in pixels; null is its own place. Kept while the game runs, also when it is closed.
// Other mods put their panels at the top left too (Traffic Manager's tools sat behind it), so the player can move it out of the way.
let place = null;
try { place = JSON.parse(localStorage.getItem("citymcp.place")) || null; } catch (e) { place = null; }
const fit = (x, y, el) => {
  const w = el ? el.offsetWidth : 0, hgt = el ? el.offsetHeight : 0;
  return { x: Math.round(Math.max(0, Math.min(x, window.innerWidth - Math.min(w, window.innerWidth)))), y: Math.round(Math.max(0, Math.min(y, window.innerHeight - 40))) };
};
function useDrag(box) {
  const [at, set] = React.useState(place);
  React.useEffect(() => { if (place && box.current) { const f = fit(place.x, place.y, box.current); if (f.x !== place.x || f.y !== place.y) { place = f; set(f); } } }, []);
  const down = (e) => {
    if (e.button !== 0 || (e.target.closest && e.target.closest(".citymcp-act")) || !box.current) return;
    const r = box.current.getBoundingClientRect(), dx = e.clientX - r.left, dy = e.clientY - r.top;
    const move = (m) => { place = fit(m.clientX - dx, m.clientY - dy, box.current); set(place); };
    const up = () => { document.removeEventListener("mousemove", move); document.removeEventListener("mouseup", up); try { localStorage.setItem("citymcp.place", JSON.stringify(place)); } catch (x) { } };
    document.addEventListener("mousemove", move); document.addEventListener("mouseup", up); e.preventDefault();
  };
  // A double click on the title puts it back in its own place.
  const reset = (e) => { if (e.target.closest && e.target.closest(".citymcp-act")) return; place = null; set(null); try { localStorage.removeItem("citymcp.place"); } catch (x) { } };
  return [at ? { left: at.x + "px", top: at.y + "px" } : null, down, reset];
}

// The window's size in rem, set by dragging its lower right corner; null is its own size (460 x 480). Kept like its place.
// Stored under a new name: a size saved by the first test build could be larger than the screen.
const W0 = 460, H0 = 480;
let size = null;
try { size = JSON.parse(localStorage.getItem("citymcp.size2")) || null; } catch (e) { size = null; }
if (!size || !(size.w >= 380 && size.w <= 1200 && size.h >= 320 && size.h <= 1200)) size = null;
const W = () => (size ? size.w : W0);
// Pixels per rem, measured on the window itself: the game scales rem with the screen, and its root font size is not that scale.
const pxPerRem = (el) => { const r = el.getBoundingClientRect(); return r.width > 0 ? r.width / W() : 1; };
// The largest size that keeps the whole window on the screen from where it is now.
const fitSize = (s, el) => {
  if (!s || !el) return s;
  const r = el.getBoundingClientRect(), px = pxPerRem(el);
  const w = Math.round(Math.max(380, Math.min(s.w, (window.innerWidth - r.left) / px, 1200)));
  const h = Math.round(Math.max(320, Math.min(s.h, (window.innerHeight - r.top) / px, 1200)));
  return w === s.w && h === s.h ? s : { w, h };
};
function useResize(box) {
  const [now, set] = React.useState(size);
  // A kept size that no longer fits (a smaller screen, another place) shrinks to fit.
  React.useEffect(() => { if (size && box.current) { const f = fitSize(size, box.current); if (f !== size) { size = f; set(f); } } }, []);
  const down = (e) => {
    if (e.button !== 0 || !box.current) return;
    e.stopPropagation(); e.preventDefault();
    const r = box.current.getBoundingClientRect(), px = pxPerRem(box.current), w0 = W(), h0 = size ? size.h : H0, x0 = e.clientX, y0 = e.clientY;
    const move = (m) => {
      // The corner follows the mouse: the change in pixels, turned into rem.
      const want = { w: w0 + (m.clientX - x0) / px, h: h0 + (m.clientY - y0) / px };
      const w = Math.round(Math.max(380, Math.min(want.w, (window.innerWidth - r.left) / px, 1200)));
      const h = Math.round(Math.max(320, Math.min(want.h, (window.innerHeight - r.top) / px, 1200)));
      size = { w, h }; set(size);
    };
    const up = () => { document.removeEventListener("mousemove", move); document.removeEventListener("mouseup", up); try { localStorage.setItem("citymcp.size2", JSON.stringify(size)); } catch (x) { } };
    document.addEventListener("mousemove", move); document.addEventListener("mouseup", up);
  };
  // A double click on the corner gives back the usual size.
  const reset = (e) => { e.stopPropagation(); size = null; set(null); try { localStorage.removeItem("citymcp.size2"); } catch (x) { } };
  return [now ? { width: now.w + "rem", height: now.h + "rem" } : null, down, reset];
}

// The player's standing instructions: a list of .md files, and one of them open to write in. The mod keeps them in one folder and gives them to the agent.
// One set is for all cities, one only for the loaded city.
// Kept here, so that closing the window does not lose the text: { name, text, was, city }, was null for a new file, city "" for all cities.
let writing = null, savedSeen = 0;
function Rules({ act }) {
  const raw = useValue(rules$);
  const r = React.useMemo(() => JSON.parse(raw), [raw]);
  const [file, setFile] = React.useState(writing);
  const [sure, setSure] = React.useState(""); // the file that the player was asked about
  const edit = (f) => { writing = f; setFile(f); setSure(""); };
  const open = (f) => { trigger(G, "openRules"); edit(f); }; // reads the folder again, and clears an old error
  React.useEffect(() => { trigger(G, "openRules"); }, []);
  React.useEffect(() => { if (r.saved !== savedSeen) { savedSeen = r.saved; edit(null); } }, [r.saved]);
  const error = r.error ? h("div", { className: "citymcp-row citymcp-sel citymcp-office" }, say(r.error)) : null;
  const quiet = (e) => e.stopPropagation(); // typing must not press the game's keys
  if (file) return h("div", { className: "citymcp-rules" },
    file.was === null
      ? h("input", { className: "citymcp-input citymcp-name", type: "text", value: file.name, maxLength: 60, placeholder: "Name, such as CLAUDE.md", onChange: (e) => edit({ ...file, name: e.target.value }), onKeyDown: quiet })
      : h("div", { className: "citymcp-row citymcp-sel" }, say(file.name)),
    h("textarea", { className: "citymcp-input citymcp-page", value: file.text, maxLength: r.max, placeholder: "For example: Use roundabouts, not traffic lights. Name new roads after trees. Ask me before you demolish a house.", onChange: (e) => edit({ ...file, text: e.target.value }), onKeyDown: quiet }),
    error,
    h("div", { className: "citymcp-row citymcp-sel" }, say((file.city ? "Only this city" : "All cities") + " \u00b7 " + file.text.length + " of " + r.max),
      h("div", { className: "citymcp-row" },
        act("Save", () => trigger(G, "saveRule", JSON.stringify({ name: file.name, text: file.text, was: file.was, city: file.city }))),
        act("Cancel", () => open(null)))));
  const id = (f) => f.city + "/" + f.name;
  const set = (city, title) => {
    const own = r.files.filter((f) => f.city === city), first = !own.some((f) => f.name.toLowerCase() === "claude.md");
    return h(React.Fragment, { key: city || "all" },
      h("div", { className: "citymcp-row citymcp-next citymcp-file citymcp-set", style: { width: W() - 20 + "rem" } }, say(title), act("New file", () => open({ name: first ? "CLAUDE.md" : "", text: "", was: null, city }))),
      own.length ? own.map((f) => h("div", { key: f.name, className: "citymcp-row citymcp-next citymcp-file", style: { width: W() - 20 + "rem" } },
        say(sure === id(f) ? "Remove " + f.name + "?" : f.name + (f.why ? " \u2013 " + f.why : "")),
        h("div", { className: "citymcp-row" },
          sure === id(f) ? act("Yes, remove", () => { setSure(""); trigger(G, "removeRule", JSON.stringify({ name: f.name, city })); }) : f.text !== null ? act("Edit", () => open({ name: f.name, text: f.text, was: f.text, city })) : null,
          sure === id(f) ? act("No", () => setSure("")) : act("Remove", () => setSure(id(f))))))
        : h("div", { className: "citymcp-msg citymcp-old" }, "No files yet."));
  };
  return h("div", { className: "citymcp-rules" },
    h("div", { className: "citymcp-row citymcp-sel" }, say("Standing instructions for the agent. It gets all files for all cities, and those for the loaded city. A change counts from the next prompt.")),
    error,
    h(Scrollable || "div", Scrollable ? { className: "citymcp-files", trackVisibility: "always" } : { className: "citymcp-files citymcp-plain" },
      set("", "All cities"),
      r.city ? set(r.city, "Only this city" + (r.cityName ? ": " + r.cityName : "")) : h("div", { className: "citymcp-msg citymcp-old" }, "Load a city to write files only for that city.")));
}
let pageOpen = ""; // what the window shows in place of the chat: "rules" for the files, "agents" for the choice of agent

// Who answers in the chat: a new agent, a copy of an earlier Claude Code conversation, or a session that is open and joins.
// Or OpenAI's Codex, when the app found it.
const REPORT = "github.com/HydrateFrequently/Subcontractor";
const day = (s) => { const d = new Date(s * 1000), now = new Date(); return (d.toDateString() === now.toDateString() ? "today" : d.getDate() + " " + MONTHS[d.getMonth()] + (d.getFullYear() === now.getFullYear() ? "" : " " + d.getFullYear())) + " " + two(d.getHours()) + ":" + two(d.getMinutes()); };
const MONTHS = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"];
function Agents({ a, act, busy, onDone }) {
  const [how, setHow] = React.useState(false), [copied, setCopied] = React.useState(false);
  React.useEffect(() => { trigger(G, "openAgents"); }, []);
  const now = a.now || (a.codex ? "codex" : ""), claude = a.claude !== false; // an older app has only Claude Code
  const choose = (id) => { trigger(G, "agent", id); onDone(); };
  const row = (id, name, more) => h("div", { key: id, className: "citymcp-row citymcp-next citymcp-file" + (id === now ? " citymcp-on" : ""), style: { width: W() - 20 + "rem" } },
    h("div", { className: "citymcp-text" }, name, h("div", { className: "citymcp-old" }, more)),
    id === now ? h("div", { className: "citymcp-act" }, "Chosen") : act("Choose", () => choose(id)));
  if (how) return h("div", { className: "citymcp-rules" },
    h("div", { className: "citymcp-row citymcp-sel" }, say("A Claude Code or Codex session that is open now can answer here, with all that it knows, its files and its tools.")),
    ["1. Exit the Subcontractor app: right-click its tray icon.", "2. Send this to the agent in that session:"].map((t) => h("div", { key: t, className: "citymcp-row citymcp-sel citymcp-step" }, say(t))),
    h("div", { className: "citymcp-row citymcp-sel" }, h("div", { className: "citymcp-text citymcp-quote" }, a.join), act(copied ? "Copied" : "Copy", () => { trigger(G, "copyJoin"); setCopied(true); })),
    ["3. Go back to the chat here, click Connect app, compare the digits and click Allow.", "Stop then ends its work in the city, but cannot interrupt its thinking. To get the usual agent back, close that session or ask it to leave, and open the app again."].map((t) => h("div", { key: t, className: "citymcp-row citymcp-sel citymcp-step" }, say(t))),
    h("div", { className: "citymcp-row citymcp-sel" }, say(""), act("Back", () => setHow(false))));
  return h("div", { className: "citymcp-rules" },
    h("div", { className: "citymcp-row citymcp-sel" }, say("Who answers in this chat?" + (busy ? " A change counts from the next prompt." : ""))),
    h(Scrollable || "div", Scrollable ? { className: "citymcp-files", trackVisibility: "always" } : { className: "citymcp-files citymcp-plain" },
      claude ? row("", a.hasCodex ? "New agent: Claude Code" : "New agent", "Knows this chat and your instructions.") : null,
      a.hasCodex ? row("codex", "New agent: Codex (experimental)", "OpenAI's agent, with your ChatGPT plan. It was never tested with OpenAI's real service. Please report problems at " + REPORT + ".")
        : h("div", { className: "citymcp-msg citymcp-old" }, "With a ChatGPT plan (experimental): install OpenAI's Codex, run codex login in a terminal, and open the Subcontractor app again."),
      a.now && !a.list.some((t) => t.id === a.now) ? row(a.now, a.name, "") : null,
      h("div", { className: "citymcp-msg citymcp-old citymcp-group", style: { width: W() - 44 + "rem" } }, "Or continue in a copy of an earlier " + [claude && "Claude Code", a.hasCodex && "Codex"].filter(Boolean).join(" or ") + " conversation. It knows what was said there, but has only the city tools. The original stays as it is. A long one uses more of your plan."),
      a.list.length ? a.list.map((t) => row(t.id, t.title, (t.codex ? "Codex, " : "") + (t.folder ? t.folder + ", " : "") + "last used " + day(t.at) + (t.last ? ". Last message: " + t.last : "")))
        : h("div", { className: "citymcp-msg citymcp-old" }, a.loading ? "Looking for your conversations..." : "No earlier conversations were found.")),
    a.join ? h("div", { className: "citymcp-row citymcp-sel" }, say("Or a Claude Code or Codex session that is open now: that one answers here itself."), act("How", () => setHow(true))) : null,
    h("div", { className: "citymcp-row citymcp-sel" }, say("Let in a test or Claude Code in a terminal as well, besides this chat. It does not answer here."), act("Connect another", () => trigger(G, "connect"))));
}

// Not in the window's state: closing the window or opening a menu must not lose the text.
let draft = "", pending = null, sentBefore = null;
const MAX = 4000; // characters in a prompt

function Window({ onClose }) {
  const raw = useValue(state$), rawEarlier = useValue(earlier$);
  const earlier = React.useMemo(() => JSON.parse(rawEarlier), [rawEarlier]);
  const s = React.useMemo(() => { const x = JSON.parse(raw); if (x.from > 0) x.messages = earlier.slice(0, x.from).concat(x.messages || []); return x; }, [raw, earlier]);
  const [text, setText] = React.useState(draft);
  const write = (t) => { draft = t = t.slice(0, MAX); setText(t); };
  const [sure, setSure] = React.useState(""); // the backup that the player was asked about
  React.useEffect(() => { setSure(""); }, [s.backup, s.busy]);
  const [page, setPage] = React.useState(pageOpen);
  const turn = (p) => { pageOpen = p; setPage(p); };
  const files = s.digits ? "" : page; // the digits must always be seen
  const log = React.useRef(null);
  const rows = Math.min(6, text.split("\n").reduce((n, l) => n + Math.max(1, Math.ceil(l.length / Math.floor(54 * W() / 460))), 0));
  // New text scrolls the log only when the player is at its end.
  const follow = React.useRef(true);
  // The game's browser does not stop at the end by itself: scrolling further pushes the text out of view. So every change is kept inside.
  const settle = () => {
    const e = log.current;
    if (!e) return;
    const max = Math.max(0, e.scrollHeight - e.offsetHeight);
    if (follow.current ? e.scrollTop !== max : e.scrollTop > max) e.scrollTop = max;
  };
  const look = () => { const e = log.current; if (e) { follow.current = e.scrollHeight - e.offsetHeight - e.scrollTop < 24; settle(); } };
  const scrolled = () => { look(); requestAnimationFrame(look); }; // at once, so that new text cannot pull the player back, and again after the layout
  React.useEffect(() => {
    settle();
    let f, n = 0;
    const again = () => { settle(); if (++n < 4) f = requestAnimationFrame(again); }; // the new text gets its height some frames later
    f = requestAnimationFrame(again);
    return () => cancelAnimationFrame(f);
  }, [raw, rows, files]);
  // The text goes away only when the game has taken it as a prompt.
  React.useEffect(() => {
    if (pending !== null && sentBefore !== null && s.sent > sentBefore) {
      if (draft.trim() === pending.trim()) write("");
      pending = null;
    }
    sentBefore = s.sent;
  }, [s.sent]);

  // Arrow up and down go through the earlier prompts. In a text of several lines that you typed, they move the cursor as usual.
  const old = React.useRef(null); // { at, draft, shown }
  const recall = (e) => {
    const list = (s.messages || []).filter((m) => m.role === "user").map((m) => m.text);
    const o = old.current && old.current.shown === text ? old.current : null;
    if (!o && (e.key === "ArrowDown" || text.includes("\n") || !list.length)) return;
    e.preventDefault();
    const at = o ? o.at + (e.key === "ArrowUp" ? -1 : 1) : list.length - 1;
    if (at < 0) return;
    const shown = at < list.length ? list[at] : o.draft;
    old.current = at < list.length ? { at, draft: o ? o.draft : text, shown } : null;
    write(shown);
  };
  const send = () => {
    if (!text.trim() || !s.connected) return;
    old.current = null;
    pending = text;
    follow.current = true;
    trigger(G, "send", text);
  };
  const key = (e) => {
    e.stopPropagation();
    if (e.key === "Enter" && !e.shiftKey) { e.preventDefault(); send(); }
    else if (e.key === "ArrowUp" || e.key === "ArrowDown") recall(e);
  };
  const box = React.useRef(null);
  const [placed, drag, unplace] = useDrag(box);
  const [sized, grow, ungrow] = useResize(box);
  const act = (label, fn) => h("div", { className: "citymcp-act", onClick: fn }, label);
  const pick = (mode, label) => h("div", { key: mode, className: "citymcp-act" + (s.picking === mode ? " citymcp-on" : ""), onClick: () => trigger(G, "select", mode) }, s.picking === mode ? "Done" : label);
  const api = s.api || {};
  const agent = s.agent || { who: "", now: "", name: "", list: [], join: "" };
  const joined = agent.who === "session" || agent.who === "codex"; // an open session answers
  const model = s.connected && !joined ? s.model : null, [models, setModels] = React.useState(false); // the choice of models is open
  const effort = s.connected && !joined ? s.effort : null, [efforts, setEfforts] = React.useState(false); // the same for the effort
  const helpers = s.connected && !joined ? s.helpers : null, [helping, setHelping] = React.useState(false); // the model of a split build's helpers
  const plan = s.plan;
  const [key_, setKey] = React.useState(null); // the API key while it is typed: only here, and gone when sent
  const [url, setUrl] = React.useState(null); // the address of a local model server while it is typed
  React.useEffect(() => { if (s.connected) { setKey(null); setUrl(null); } }, [s.connected]);
  const urlDone = () => { trigger(G, "local", url.trim()); setUrl(null); };
  const keys = api.keys || [], maker = { claude: "Claude", openai: "OpenAI" };
  const keyDone = () => { if (key_.trim()) trigger(G, "key", key_.trim()); setKey(null); };
  const status = !s.connected ? "" : s.waiting ? "Waiting: " + s.waiting : s.busy ? (s.status || "Working") + "..." : "";

  return h("div", { className: "citymcp-window", ref: box, style: placed || sized ? { ...placed, ...sized } : undefined },
    h("div", { className: "citymcp-grip", onMouseDown: grow, onDoubleClick: ungrow, title: "Drag to resize; double-click for the usual size" }),
    h("div", { className: "citymcp-head", onMouseDown: drag, onDoubleClick: unplace, title: "Drag to move" },
      h("div", { className: "citymcp-text" }, "Subcontractor"),
      h("div", { className: "citymcp-row" },
        act(files ? "Chat" : "Instructions", () => turn(files ? "" : "rules")),
        s.clients ? act("Disconnect", () => trigger(G, "disconnect")) : null,
        s.busy ? act("Stop", () => trigger(G, "stop")) : act("Clear", () => trigger(G, "clear")),
        act("Close", onClose))),
    files === "rules" ? h(Rules, { act }) : files ? h(Agents, { a: agent, act, busy: s.busy, onDone: () => turn("") }) : h(React.Fragment, null,
    h(Scrollable || "div", Scrollable ? { className: "citymcp-log", ref: log, trackVisibility: "always", onScroll: scrolled } : { className: "citymcp-log citymcp-plain", ref: log, onScroll: scrolled },
      s.trimmed ? h("div", { className: "citymcp-msg citymcp-old" }, "Older messages were removed.") : null,
      (s.messages || []).map((m, i) => h("div", { key: i, className: "citymcp-msg citymcp-" + m.role }, m.role === "tool" ? "> " + m.text : m.role === "agent" ? md(m.text) : m.text))),
    h("div", { className: "citymcp-row citymcp-tools" },
      pick("box", "Box"), pick("circle", "Circle"), pick("freeform", "Freeform"), pick("district", "District"), pick("pick", "Pick"),
      model ? h("div", { className: "citymcp-act citymcp-model" + (models ? " citymcp-on" : ""), onClick: () => { setModels(!models); setEfforts(false); } }, "Model: " + (model.list.find((m) => m.line === model.now) || {}).name) : null,
      effort ? h("div", { className: "citymcp-act citymcp-model" + (efforts ? " citymcp-on" : ""), onClick: () => { setEfforts(!efforts); setModels(false); setHelping(false); } }, "Effort: " + (effort.list.find((e) => e.level === effort.now) || {}).name) : null,
      helpers ? h("div", { className: "citymcp-act citymcp-model" + (helping ? " citymcp-on" : ""), onClick: () => { setHelping(!helping); setModels(false); setEfforts(false); } }, "Helpers: " + (helpers.off ? "Off" : (helpers.count || 3) + " x " + (helpers.list.find((m) => m.line === helpers.now) || {}).name)) : null),
    // Two short rows that never wrap: the game's browser made wrapped buttons twice as tall and cut the last one off.
    helpers && helping ? h("div", { className: "citymcp-row citymcp-tools citymcp-choice" }, say("Model"),
      helpers.list.map((m) => h("div", { key: m.line, className: "citymcp-act" + (m.line === helpers.now ? " citymcp-on" : ""), onClick: () => { trigger(G, "helpers", m.line); setHelping(false); } }, m.name))) : null,
    helpers && helping ? h("div", { className: "citymcp-row citymcp-tools citymcp-choice" }, say("At once"),
      [1, 2, 3, 4].map((n) => h("div", { key: n, className: "citymcp-act" + (!helpers.off && n === (helpers.count || 3) ? " citymcp-on" : ""), onClick: () => { trigger(G, "helpers", String(n)); setHelping(false); } }, String(n))),
      h("div", { className: "citymcp-act" + (helpers.off ? " citymcp-on" : ""), onClick: () => { trigger(G, "helpers", "off"); setHelping(false); } }, "Off")) : null,
    helpers && helping ? h("div", { className: "citymcp-row citymcp-sel" }, say("The helpers build the areas of a big plan, one area each, several at once. Areas side by side never build at the same time. Off: no plans and no split areas; the agent builds everything itself.")) : null,
    plan ? h(Plan, { plan, act, busy: s.busy }) : null,
    s.picking === "pick" ? h("div", { className: "citymcp-row citymcp-sel" }, say("Picking roads: " + pickedCount(s.selection) + " picked. Click roads and junctions to pick them; click again to drop one. The agent may also change roads joined to them. Press Esc or click Done to stop."), act("Done", () => trigger(G, "selectDone"))) : null,
    s.picking && s.picking !== "pick" ? h("div", { className: "citymcp-row citymcp-sel" }, say((s.picking === "district" ? "Choosing a district" : "Drawing an area") + ". Press Esc or click Done to stop."), act("Done", () => trigger(G, "selectDone"))) : null,
    model && models ? h("div", { className: "citymcp-row citymcp-tools citymcp-models" },
      model.list.map((m) => h("div", { key: m.line, className: "citymcp-act" + (m.line === model.now ? " citymcp-on" : ""), onClick: () => { trigger(G, "model", m.line); setModels(false); } }, m.name))) : null,
    effort && efforts ? h("div", { className: "citymcp-row citymcp-tools citymcp-models" },
      effort.list.map((e) => h("div", { key: e.level, className: "citymcp-act" + (e.level === effort.now ? " citymcp-on" : ""), onClick: () => { trigger(G, "effort", e.level); setEfforts(false); } }, e.name))) : null,
    effort && efforts ? h("div", { className: "citymcp-row citymcp-sel" }, say("Higher thinks and checks more, and uses more tokens." + (s.busy ? " A change counts from the next prompt." : ""))) : null,
    model && models && (s.busy || model.used) ? h("div", { className: "citymcp-row citymcp-sel" }, say([model.used ? "Now " + model.used + "." : "", s.busy ? "A change counts from the next prompt." : ""].filter(Boolean).join(" "))) : null,
    s.connected && agent.who ? h("div", { className: "citymcp-row citymcp-sel" }, h("div", { className: "citymcp-cut" }, "Agent: " + (joined ? "your open " + (agent.who === "codex" ? "Codex" : "Claude Code") + " session" : agent.now ? agent.name + (agent.codex ? " (Codex, experimental)" : "") : agent.codex ? "Codex (experimental)" : "New agent")),
      agent.who === "app" ? act("Change", () => turn("agents")) : null) : null,
    s.connected && agent.codex && agent.note ? h("div", { className: "citymcp-row citymcp-sel citymcp-note" }, say(agent.note)) : null,
    s.selection ? h("div", { className: "citymcp-row citymcp-sel" }, say("Area: " + s.selection),
      h("div", { className: "citymcp-row" },
        act("Stay inside: " + (s.stay ? "on" : "off"), () => trigger(G, "stay")),
        act("Remove", () => trigger(G, "deselect")))) : null,
    (s.queue || []).map((q) => h("div", { key: q.id, className: "citymcp-row citymcp-next" }, h("div", { className: "citymcp-cut" }, "Next: " + q.text),
      act("Edit", () => { trigger(G, "unqueue", q.id); write(text.trim() ? text + "\n" + q.text : q.text); }))),
    s.office ? h("div", { className: "citymcp-row citymcp-sel citymcp-office" }, say(s.office + (s.busy ? " The running prompt goes on; new ones wait." : " New prompts wait until it works."))) : null,
    s.hold && !s.busy ? h("div", { className: "citymcp-row citymcp-sel" }, say("The waiting prompts are paused."), act("Continue", () => trigger(G, "continue"))) : null,
    s.history ? h("div", { className: "citymcp-row citymcp-sel" }, say("Last chat: " + s.history), act("Load", () => trigger(G, "history"))) : null,
    s.digits ? h("div", { className: "citymcp-pair" },
        h("div", { className: "citymcp-line" }, "Does the Subcontractor app show these same digits?"),
        h("div", { className: "citymcp-code" }, s.digits),
        h("div", { className: "citymcp-row" },
          act("Allow", () => trigger(G, "allow", s.digits)),
          act("No", () => trigger(G, "cancel"))))
      : s.pairing ? h("div", { className: "citymcp-row citymcp-sel" }, say("Waiting for the Subcontractor app. Start it now if it is not open."), act("Cancel", () => trigger(G, "cancel")))
      : key_ !== null ? h("div", { className: "citymcp-pair" },
        h("div", { className: "citymcp-line" }, "Paste an API key of Claude (sk-ant-...) or OpenAI (sk-..., experimental: please report problems at " + REPORT + "). You pay for the use. It is saved in a file on this computer, where your other programs and mods can read it."),
        h("input", { className: "citymcp-input citymcp-key", style: { width: W() - 40 + "rem" }, type: "password", autoFocus: true, value: key_, maxLength: 400, placeholder: "sk-...", onChange: (e) => setKey(e.target.value), onKeyDown: (e) => { e.stopPropagation(); if (e.key === "Enter") keyDone(); } }),
        h("div", { className: "citymcp-row" }, act("Save and connect", keyDone), act("Cancel", () => setKey(null))))
      : url !== null ? h("div", { className: "citymcp-pair" },
        h("div", { className: "citymcp-line" }, "Start Colibri, llama.cpp or Ollama with a model first. Leave this empty to look for it on this computer, or enter its address. Your prompts and city data go there."),
        h("input", { className: "citymcp-input citymcp-key citymcp-url", style: { width: W() - 40 + "rem" }, autoFocus: true, value: url, maxLength: 200, placeholder: "http://127.0.0.1:11434", onChange: (e) => setUrl(e.target.value), onKeyDown: (e) => { e.stopPropagation(); if (e.key === "Enter") urlDone(); } }),
        h("div", { className: "citymcp-row" }, act("Connect", urlDone), act("Cancel", () => setUrl(null))))
      : !s.connected && api.checking ? h("div", { className: "citymcp-row citymcp-sel" }, say("Connecting..."))
      : !s.connected ? h("div", { className: "citymcp-row citymcp-sel" }, say(s.clients ? "A test or Claude Code in a terminal used the city in the last 10 minutes. To chat here, open the Subcontractor app and connect it too." : "Not connected. Open the Subcontractor app to use your Claude or ChatGPT plan, use an API key, or a model on your own computer."),
        h("div", { className: "citymcp-col" },
          act(s.clients ? "Connect chat" : "Connect app", () => trigger(G, "connect")),
          keys.map((k) => h("div", { key: k, className: "citymcp-row" }, act("Use " + maker[k] + " key" + (k === "openai" ? " (experimental)" : ""), () => trigger(G, "api", k)), act("Forget", () => trigger(G, "forget", k)))),
          keys.length < 2 ? act(keys.length ? "Add API key" : "Use API key", () => setKey("")) : null,
          act("Local model", () => setUrl(api.url || "")))) : null,
    api.on ? h("div", { className: "citymcp-row citymcp-sel" }, say(api.at ? api.model + " at " + api.at : api.full ? "Spending limit reached: " + api.spent : api.model + ", " + api.spent + (api.more === "$0.00" ? "" : " of " + api.limit)),
      h("div", { className: "citymcp-row" },
        api.full && !s.busy ? act("Allow " + api.more + " more", () => trigger(G, "more")) : null)) : null,
    // A second program (a test, Claude Code in a terminal) also needs Connect: without this row it could only pair while the chat was not connected.
    s.connected && s.clients > 1 && !s.digits && !s.pairing ? h("div", { className: "citymcp-row citymcp-sel" }, say("Other programs that used the city in the last 10 minutes: " + (s.clients - 1)), act("Connect another", () => trigger(G, "connect"))) : null,
    s.backup && !s.busy ? h("div", { className: "citymcp-row citymcp-sel" }, say(sure ? "Load it? Everything since " + s.backup.slice(-6, -4) + ":" + s.backup.slice(-4, -2) + " is lost." : "Backup " + s.backup.slice(-6, -4) + ":" + s.backup.slice(-4, -2)),
      h("div", { className: "citymcp-row" },
        sure ? act("Yes, load", () => { setSure(""); trigger(G, "restore", sure); }) : act("Restore backup", () => setSure(s.backup)),
        sure ? act("No", () => setSure("")) : null)) : null,
    s.connected ? h(Usage, { u: s.usage, plan: !api.on }) : null,
    status ? h("div", { className: "citymcp-status" }, status) : null,
    // A test or Claude Code in a terminal can use the city tools without the chat: say why a prompt here goes nowhere.
    !s.connected && text.trim() ? h("div", { className: "citymcp-status" }, say(s.clients ? "Not sent: a direct tools connection cannot chat. Open the Subcontractor app, then click Connect chat above." : "Not sent: connect first, above.")) : null,
    h("textarea", { className: "citymcp-input", rows, style: { height: rows * 16 + 18 + "rem", width: W() - 24 + "rem" }, value: text, maxLength: MAX, placeholder: !s.connected ? (s.clients ? "Chat needs the Subcontractor app: Connect chat above" : "Connect first, above") : s.busy ? "Type the next prompt" : "Ask or instruct, then Enter", onChange: (e) => write(e.target.value), onKeyDown: key })));
}

function Chat() {
  return useShown() ? h(Window, { onClose: () => show(false) }) : null;
}

// A round button among the game's own at the top left, like the info views. Not in the corner at the bottom right, where it covered the game's toolbar.
function Toggle() {
  const open = useShown();
  return FloatingButton
    ? h(FloatingButton, { className: "citymcp-button", src: "Media/Game/Icons/Workers.svg", selected: open, tooltipLabel: "Subcontractor", onSelect: () => show(!open) })
    : h("div", { className: "citymcp-button citymcp-plainbutton", onClick: () => show(!open) }, "Agent");
}

export const hasCSS = true;
export default (registry) => { registry.append("GameTopLeft", Toggle); registry.append("Game", Chat); };
