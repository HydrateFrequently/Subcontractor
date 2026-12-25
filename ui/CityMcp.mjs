/*!
 * Cities: Skylines II UI Module
 *
 * Id: CityMcp
 * Author: CityMcp
 * Version: 0.5.0
 * Dependencies: 
 */
const React = window.React;
const { bindValue, useValue, trigger } = window["cs2/api"];
const h = React.createElement;
const G = "cityMcp";
const state$ = bindValue(G, "state", '{"messages":[]}');
const earlier$ = bindValue(G, "earlier", "[]"); // the chat but its last message: sent only when it changes, not with every piece of an answer
const rules$ = bindValue(G, "rules", '{"files":[],"guides":[],"city":"","cityName":"","error":"","saved":0,"max":8000}'); // the .md files with standing instructions

const heading$ = bindValue(G, "heading", -1); // where the camera looks, in degrees clockwise from north; -1: no city

const shift$ = bindValue(G, "shift", false); // Shift is down, in a city
const point$ = bindValue(G, "point", ""); // the last place clicked with Shift: "number:x, z"

const marked$ = bindValue(G, "marked", 0); // how many points are marked on the map, also off the screen
const marks$ = bindValue(G, "marks", "[]"); // the points on the map, on the screen: [["Point A", left %, top %, sent], ...]

const { Scrollable, FloatingButton, Tooltip } = window["cs2/ui"] || {}; // the game's own: the scroll bar, the round buttons at the top left, and the hint at the mouse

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
const icon = (name) => h("div", { className: "citymcp-ic citymcp-ic-" + name });
/** A button. kind: "main" for the one to press, else other class names. */
const act = (label, fn, kind) => h("div", { className: "citymcp-act" + (kind ? " citymcp-" + kind : ""), onClick: fn }, label);
/** A button with a picture. Its name shows at the mouse. */
const hint = (tip, el) => (Tooltip ? h(Tooltip, { key: el.key, tooltip: tip }, el) : el);
const iconAct = (name, tip, fn, kind = "bare") => hint(tip, h("div", { key: tip, className: "citymcp-act citymcp-" + kind, title: tip, onClick: fn }, icon(name)));
/** A card between the chat and the text box: something to know, and what to do about it. */
const note = (text, buttons, kind) => h("div", { className: "citymcp-note" + (kind ? " citymcp-note-" + kind : "") }, say(text), buttons ? h("div", { className: "citymcp-row" }, buttons) : null);
const money = (n) => String(n).replace(/\B(?=(\d{3})+(?!\d))/g, ",");

// The text size in rem, chosen in Settings. The whole window follows it: every size in the style sheet is in em.
const TEXT = 12, TEXT_MIN = 10, TEXT_MAX = 20;
let F = TEXT;
try { const n = parseInt(localStorage.getItem("citymcp.text"), 10); if (n >= TEXT_MIN && n <= TEXT_MAX) F = n; } catch (e) { }
const setTextSize = (n) => { F = Math.max(TEXT_MIN, Math.min(TEXT_MAX, n)); try { localStorage.setItem("citymcp.text", String(F)); } catch (e) { } };
// Exact widths, for what stands in a scroll box or is a text field: the window without its frame, less so many em.
const wide = (less) => ({ width: W() - 2 - less * F + "rem" });

const PLAN_STATE = { waiting: "waiting", working: "working", checking: "checking", mending: "being mended", done: "done", failed: "needs you", stopped: "needs you", removed: "removed", undone: "undone" };
const PLAN_DOT = { working: "busy", checking: "busy", mending: "busy", done: "done", failed: "bad", stopped: "bad" };
let folded = false; // the list of areas is closed; kept when the window closes
/** A split build: its areas with purpose, cost and state, and its buttons. */
function Plan({ plan, busy, most, beside }) { // most: how high its list may be, in em; beside: the scroll bar next to the card, if there is one
  const [fold, setFold] = React.useState(folded);
  const idle = !busy && plan.state !== "roads" && plan.state !== "building";
  const areas = plan.areas.filter((a) => a.state !== "removed"), done = areas.filter((a) => a.state === "done").length;
  const title = plan.state === "proposed" ? "Plan: " + (plan.areas.some((a) => a.highway) ? plan.areas.filter((a) => a.highway).length + " highway pieces, " : "") + plan.areas.filter((a) => !a.highway).length + " areas, " + plan.roads + " main roads" + (plan.demolish ? ", demolishes " + plan.demolish : "")
    : plan.state === "roads" ? "Building the main roads" : plan.state === "building" ? "Building, " + done + " of " + areas.length + (areas.some((a) => a.highway) ? " parts done" : " areas done")
    : plan.state === "done" ? "Plan built" : "Plan paused" + (plan.note ? ": " + plan.note : "");
  const cost = plan.state === "proposed" ? "about " + money(plan.total) : plan.state === "building" ? money(plan.spent) + " of " + money(plan.approved) : plan.spent ? money(plan.spent) + " spent" : "";
  const left = plan.areas.some((a) => a.state === "waiting" || a.state === "stopped");
  const running = plan.state === "building" || plan.state === "roads";
  // Each area its own line: what its helper does now, and its own Stop, Remove or Undo.
  const button = (a) => running && a.state === "working" ? act("Stop", () => trigger(G, "plan", "stop:" + a.n))
    : idle && (a.state === "waiting" || a.state === "stopped") ? act("Remove", () => trigger(G, "plan", "remove:" + a.n))
    : idle && (a.state === "done" || a.state === "failed") ? act("Undo", () => trigger(G, "plan", "undo:" + a.n)) : null;
  // The second line of an area: only where there is something to tell. A finished one says it with its colour.
  const more = (a) => [a.state === "done" || (a.state === "waiting" && plan.state === "proposed") ? "" : PLAN_STATE[a.state], a.state === "working" && a.action ? a.action : a.note && a.note !== PLAN_STATE[a.state] ? a.note : ""].filter(Boolean).join(": ");
  const high = (a) => (more(a) ? 3.1 : 2.1), total = areas.reduce((n, a) => n + high(a), 0), room = Math.min(total, most);
  const long = total > room;
  const list = areas.map((a) => h("div", { key: a.n, className: "citymcp-row citymcp-area", style: { ...wide((long ? 3.2 : 2) + beside), height: high(a) * F + "rem" }, onMouseEnter: () => trigger(G, "plan", "hover:" + a.n), onMouseLeave: () => trigger(G, "plan", "hover:0") },
    h("div", { className: "citymcp-n" + (PLAN_DOT[a.state] ? " citymcp-n-" + PLAN_DOT[a.state] : "") }, a.n),
    h("div", { className: "citymcp-area-lines" }, h("div", { className: "citymcp-cut" }, a.purpose), more(a) ? h("div", { className: "citymcp-cut citymcp-area-note" }, more(a)) : null),
    a.cost ? h("div", { className: "citymcp-money" }, money(a.cost)) : null,
    button(a)));
  return h("div", { className: "citymcp-plan" },
    h("div", { className: "citymcp-row citymcp-plan-head" }, h("div", { className: "citymcp-text citymcp-b" }, title), cost ? h("div", { className: "citymcp-money" }, cost) : null,
      act(fold ? "Show" : "Hide", () => { folded = !fold; setFold(!fold); }),
      idle && plan.state === "done" ? act("Close", () => trigger(G, "plan", "end")) : null),
    fold ? null : h(long && Scrollable ? Scrollable : "div", { className: "citymcp-areas", style: { height: room * F + "rem", ...(long && !Scrollable ? { overflowY: "scroll" } : null) }, ...(long && Scrollable ? { trackVisibility: "always" } : null) }, list),
    idle && plan.state !== "done" ? h("div", { className: "citymcp-row citymcp-plan-foot" },
      act(plan.state === "proposed" ? "Drop plan" : "End", () => trigger(G, "plan", "end")),
      left ? act("Build next", () => trigger(G, "plan", "next")) : null,
      left ? act(plan.state === "proposed" ? "Build all" : "Continue", () => trigger(G, "plan", "all"), "main") : null) : null);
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
  if (!u) return h("div", { className: "citymcp-usage" });
  // A window whose reset has passed is old news: hidden, not guessed.
  const limits = plan ? (u.limits || []).filter((l) => l.resets * 1000 > Date.now()) : [];
  return h("div", { className: "citymcp-usage" },
    // In a row like the others: alone in the column, the text got no height in the game's browser and was drawn over the bar below.
    // Since the player's last message, the helpers of a plan included: a plan built after one message counts on that message.
    u.session ? h("div", { className: "citymcp-row citymcp-tokens" }, say((u.input || u.output ? "Since your message " + short(u.input) + " in" + (u.cached ? " (" + short(u.cached) + " cached)" : "") + " · " + short(u.output) + " out · " : "") + "session " + short(u.session))) : null,
    limits.map((l) => h("div", { key: l.name, className: "citymcp-row citymcp-limit" },
      h("div", { className: "citymcp-limit-name" }, l.name),
      h("div", { className: "citymcp-meter" }, h("div", { className: "citymcp-fill" + (l.used >= 90 ? " citymcp-high" : l.used >= 75 ? " citymcp-mid" : ""), style: { width: Math.min(100, l.used) + "%" } })),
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

// The window's size in rem, set by dragging its lower right corner; null is its own size, which grows with the text. Kept like its place.
// Stored under a new name: a size saved by the first test build could be larger than the screen.
const W0 = 460, H0 = 560;
let size = null;
try { size = JSON.parse(localStorage.getItem("citymcp.size2")) || null; } catch (e) { size = null; }
if (!size || !(size.w >= 300 && size.w <= 1200 && size.h >= 250 && size.h <= 1200)) size = null;
// Larger text needs a larger window: below this its buttons would not fit side by side.
const MIN_W = () => Math.round(380 * F / TEXT), MIN_H = () => Math.round(320 * F / TEXT);
const own = (n) => Math.round(n * (1 + (F / TEXT - 1) * 0.6));
const W = () => Math.max(size ? size.w : own(W0), MIN_W());
const H = () => Math.max(size ? size.h : own(H0), MIN_H());
// Pixels per rem, measured on the window itself: the game scales rem with the screen, and its root font size is not that scale.
const pxPerRem = (el) => { const r = el.getBoundingClientRect(); return r.width > 0 ? r.width / W() : 1; };
// The largest size that keeps the whole window on the screen from where it is now.
const fitSize = (s, el) => {
  if (!s || !el) return s;
  const r = el.getBoundingClientRect(), px = pxPerRem(el);
  const w = Math.round(Math.max(MIN_W(), Math.min(s.w, (window.innerWidth - r.left) / px, 1200)));
  const h = Math.round(Math.max(MIN_H(), Math.min(s.h, (window.innerHeight - r.top) / px, 1200)));
  return w === s.w && h === s.h ? s : { w, h };
};
function useResize(box) {
  const [, set] = React.useState(size);
  // A kept size that no longer fits (a smaller screen, another place) shrinks to fit.
  React.useEffect(() => { if (size && box.current) { const f = fitSize(size, box.current); if (f !== size) { size = f; set(f); } } }, []);
  const down = (e) => {
    if (e.button !== 0 || !box.current) return;
    e.stopPropagation(); e.preventDefault();
    const r = box.current.getBoundingClientRect(), px = pxPerRem(box.current), w0 = W(), h0 = H(), x0 = e.clientX, y0 = e.clientY;
    const move = (m) => {
      // The corner follows the mouse: the change in pixels, turned into rem.
      const want = { w: w0 + (m.clientX - x0) / px, h: h0 + (m.clientY - y0) / px };
      const w = Math.round(Math.max(MIN_W(), Math.min(want.w, (window.innerWidth - r.left) / px, 1200)));
      const h = Math.round(Math.max(MIN_H(), Math.min(want.h, (window.innerHeight - r.top) / px, 1200)));
      size = { w, h }; set(size);
    };
    const up = () => { document.removeEventListener("mousemove", move); document.removeEventListener("mouseup", up); try { localStorage.setItem("citymcp.size2", JSON.stringify(size)); } catch (x) { } };
    document.addEventListener("mousemove", move); document.addEventListener("mouseup", up);
  };
  // A double click on the corner gives back the usual size.
  const reset = (e) => { e.stopPropagation(); size = null; set(null); try { localStorage.removeItem("citymcp.size2"); } catch (x) { } };
  return [{ width: W() + "rem", height: H() + "rem" }, down, reset];
}

// The player's standing instructions: a list of .md files, and one of them open to write in. The mod keeps them in one folder and gives them to the agent.
// One set is for all cities, one only for the loaded city.
// Kept here, so that closing the window does not lose the text: { name, text, was, city }, was null for a new file, city "" for all cities.
let writing = null, savedSeen = 0;
/** The top of a page: back to the chat, or to the page before it. */
const pageHead = (title, back, tip = "Back to the chat") => h("div", { className: "citymcp-row citymcp-page-head" }, iconAct("back", tip, back), h("div", { className: "citymcp-text citymcp-page-title" }, title));
const files = (...rows) => h(Scrollable || "div", Scrollable ? { className: "citymcp-files", trackVisibility: "always" } : { className: "citymcp-files citymcp-plain" }, ...rows);
const IN_LIST = 3.4; // em beside a row of a list: its margin, and the scroll bar
function Rules({ onBack }) {
  const raw = useValue(rules$);
  const r = React.useMemo(() => JSON.parse(raw), [raw]);
  const [file, setFile] = React.useState(writing);
  const [sure, setSure] = React.useState(""); // the file that the player was asked about
  const edit = (f) => { writing = f; setFile(f); setSure(""); };
  const open = (f) => { trigger(G, "openRules"); edit(f); }; // reads the folder again, and clears an old error
  React.useEffect(() => { trigger(G, "openRules"); }, []);
  React.useEffect(() => { if (r.saved !== savedSeen) { savedSeen = r.saved; edit(null); } }, [r.saved]);
  const error = r.error ? note(r.error, null, "bad") : null;
  const quiet = (e) => e.stopPropagation(); // typing must not press the game's keys
  if (file && file.read) return h("div", { className: "citymcp-page citymcp-rules" },
    pageHead(file.name, () => open(null), "Back to the files"),
    h("textarea", { className: "citymcp-input citymcp-field citymcp-write", style: wide(2), value: file.text, readOnly: true, onKeyDown: quiet }),
    h("div", { className: "citymcp-row citymcp-says" }, h("div", { className: "citymcp-text citymcp-dim" }, file.fixed ? "This part cannot be changed. How the agent builds is in How to build.md." : "The mod's text. You use your own copy.")));
  if (file) return h("div", { className: "citymcp-page citymcp-rules" },
    pageHead(file.was === null && !file.guide ? "New file" : file.name, () => open(null), "Back to the files"),
    file.was === null && !file.guide ? h("input", { className: "citymcp-input citymcp-field citymcp-name", style: wide(2), type: "text", value: file.name, maxLength: 60, placeholder: "Name, such as CLAUDE.md", onChange: (e) => edit({ ...file, name: e.target.value }), onKeyDown: quiet }) : null,
    h("textarea", { className: "citymcp-input citymcp-field citymcp-write", style: wide(2), value: file.text, maxLength: r.max, placeholder: "For example: Use roundabouts, not traffic lights. Name new roads after trees. Ask me before you demolish a house.", onChange: (e) => edit({ ...file, text: e.target.value }), onKeyDown: quiet }),
    error,
    h("div", { className: "citymcp-row citymcp-says" }, h("div", { className: "citymcp-text citymcp-dim" }, (file.guide ? "Saved as your own copy" : file.city ? "Only this city" : "All cities") + " \u00b7 " + file.text.length + " of " + r.max),
      h("div", { className: "citymcp-row" },
        act("Cancel", () => open(null)),
        act("Save", () => trigger(G, "saveRule", JSON.stringify({ name: file.name, text: file.text, was: file.was, city: file.city })), "main"))));
  const id = (f) => f.city + "/" + f.name;
  const set = (city, title) => {
    const own = r.files.filter((f) => f.city === city), first = !own.some((f) => f.name.toLowerCase() === "claude.md");
    return h(React.Fragment, { key: city || "all" },
      h("div", { className: "citymcp-row citymcp-set", style: wide(IN_LIST) }, say(title), act("New file", () => open({ name: first ? "CLAUDE.md" : "", text: "", was: null, city }))),
      own.length ? own.map((f) => h("div", { key: f.name, className: "citymcp-row citymcp-item", style: wide(IN_LIST) },
        h("div", { className: "citymcp-text" }, sure === id(f) ? "Remove " + f.name + "?" : f.name, sure !== id(f) && f.why ? h("div", { className: "citymcp-dim" }, f.why) : null),
        h("div", { className: "citymcp-row" },
          sure === id(f) ? act("Yes, remove", () => { setSure(""); trigger(G, "removeRule", JSON.stringify({ name: f.name, city })); }) : f.text !== null ? act("Edit", () => open({ name: f.name, text: f.text, was: f.text, city })) : null,
          sure === id(f) ? act("No", () => setSure("")) : act("Remove", () => setSure(id(f))))))
        : h("div", { className: "citymcp-none", style: wide(IN_LIST) }, "No files yet."));
  };
  // The guides that come with the mod. Edit makes the player's own copy, which takes the guide's place and which updates leave alone.
  const guides = (r.guides || []).map((g) => h("div", { key: "guide/" + g.name, className: "citymcp-row citymcp-item", style: wide(IN_LIST) },
    h("div", { className: "citymcp-text" }, g.name, h("div", { className: "citymcp-dim" },
      g.own ? "You use your own copy, below." + (g.newer ? " The mod has a newer text: read it here, or remove your copy to use it." : "")
        : !g.on ? "Off" : g.later ? "On, sent when the agent looks for interchanges" : g.name === "How to build.md" ? "On. The agent's building style: edit it to change how it builds." : "On")),
    h("div", { className: "citymcp-row" }, g.own ? act("Read", () => open({ name: g.name, text: g.text, read: true }))
      : [h(React.Fragment, { key: "edit" }, act("Edit", () => open({ name: g.name, text: g.text, was: null, city: "", guide: true }))),
        h(React.Fragment, { key: "switch" }, act(g.on ? "Turn off" : "Turn on", () => trigger(G, "switchGuide", JSON.stringify({ name: g.name, on: !g.on }))))])));
  const fixed = (r.fixed || []).map((t) => h("div", { key: "fixed/" + t.name, className: "citymcp-row citymcp-item", style: wide(IN_LIST) },
    h("div", { className: "citymcp-text" }, t.name), act("Read", () => open({ name: t.name, text: t.text, read: true, fixed: true }))));
  return h("div", { className: "citymcp-page citymcp-rules" },
    pageHead("Instructions", onBack),
    h("div", { className: "citymcp-row citymcp-says" }, say("What the agent should always do. It gets all files for all cities, and those for the loaded city. A change counts from the next prompt.")),
    error,
    files(guides.length ? h(React.Fragment, { key: "guides" }, h("div", { className: "citymcp-row citymcp-set", style: wide(IN_LIST) }, say("Guides from the mod. Your own files count more.")), guides) : null,
      set("", "All cities"),
      r.city ? set(r.city, "Only this city" + (r.cityName ? ": " + r.cityName : "")) : h("div", { key: "none", className: "citymcp-none", style: wide(IN_LIST) }, "Load a city to write files only for that city."),
      fixed.length ? h(React.Fragment, { key: "fixed" }, h("div", { className: "citymcp-row citymcp-set", style: wide(IN_LIST) }, say("Fixed parts, to read. The mod needs them, or they protect your city.")), fixed) : null));
}
let pageOpen = ""; // what the window shows in place of the chat: "settings", "rules" for the files, "agents" for the choice of agent

// Who answers in the chat: a new agent, a copy of an earlier Claude Code conversation, or a session that is open and joins.
// Or OpenAI's Codex, when the app found it.
const REPORT = "github.com/HydrateFrequently/Subcontractor";
const day = (s) => { const d = new Date(s * 1000), now = new Date(); return (d.toDateString() === now.toDateString() ? "today" : d.getDate() + " " + MONTHS[d.getMonth()] + (d.getFullYear() === now.getFullYear() ? "" : " " + d.getFullYear())) + " " + two(d.getHours()) + ":" + two(d.getMinutes()); };
const MONTHS = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"];
function Agents({ a, busy, onDone }) {
  const [how, setHow] = React.useState(false), [copied, setCopied] = React.useState(false);
  React.useEffect(() => { trigger(G, "openAgents"); }, []);
  const now = a.now || (a.codex ? "codex" : ""), claude = a.claude !== false; // an older app has only Claude Code
  const choose = (id) => { trigger(G, "agent", id); onDone(); };
  const row = (id, name, more) => h("div", { key: id, className: "citymcp-row citymcp-item" + (id === now ? " citymcp-on" : ""), style: wide(IN_LIST) },
    h("div", { className: "citymcp-text" }, name, h("div", { className: "citymcp-dim" }, more)),
    id === now ? h("div", { className: "citymcp-act citymcp-on" }, "Chosen") : act("Choose", () => choose(id)));
  if (how) return h("div", { className: "citymcp-page citymcp-agents" },
    pageHead("Use an open session", () => setHow(false), "Back to the agents"),
    h("div", { className: "citymcp-row citymcp-says" }, say("A Claude Code or Codex session that is open now can answer here, with all that it knows, its files and its tools.")),
    ["1. Exit the Subcontractor app: right-click its tray icon.", "2. Send this to the agent in that session:"].map((t) => h("div", { key: t, className: "citymcp-row citymcp-says" }, say(t))),
    note(a.join, act(copied ? "Copied" : "Copy", () => { trigger(G, "copyJoin"); setCopied(true); }, copied ? "" : "main")),
    ["3. Go back to the chat here, click Connect app, compare the digits and click Allow.", "Stop then ends its work in the city, but cannot interrupt its thinking. To get the usual agent back, close that session or ask it to leave, and open the app again."].map((t) => h("div", { key: t, className: "citymcp-row citymcp-says" }, say(t))));
  return h("div", { className: "citymcp-page citymcp-agents" },
    pageHead("Who answers in this chat?", onDone),
    busy ? h("div", { className: "citymcp-row citymcp-says" }, say("A change counts from the next prompt.")) : null,
    files(
      claude ? row("", a.hasCodex ? "New agent: Claude Code" : "New agent", "Knows this chat and your instructions.") : null,
      a.hasCodex ? row("codex", "New agent: Codex (experimental)", "OpenAI's agent, with your ChatGPT plan. It was never tested with OpenAI's real service. Please report problems at " + REPORT + ".")
        : h("div", { key: "nocodex", className: "citymcp-group", style: wide(IN_LIST) }, "With a ChatGPT plan (experimental): install OpenAI's Codex, run codex login in a terminal, and open the Subcontractor app again."),
      a.now && !a.list.some((t) => t.id === a.now) ? row(a.now, a.name, "") : null,
      h("div", { key: "or", className: "citymcp-group", style: wide(IN_LIST) }, "Or continue in a copy of an earlier " + [claude && "Claude Code", a.hasCodex && "Codex"].filter(Boolean).join(" or ") + " conversation. It knows what was said there, but has only the city tools. The original stays as it is. A long one uses more of your plan."),
      a.list.length ? a.list.map((t) => row(t.id, t.title, (t.codex ? "Codex, " : "") + (t.folder ? t.folder + ", " : "") + "last used " + day(t.at) + (t.last ? ". Last message: " + t.last : "")))
        : h("div", { key: "nolist", className: "citymcp-none", style: wide(IN_LIST) }, a.loading ? "Looking for your conversations..." : "No earlier conversations were found.")),
    a.join ? note("Or let a Claude Code or Codex session that is open now answer here itself.", act("How", () => setHow(true))) : null);
}

/** Settings: the text size, and what is needed only now and then. */
function Settings({ s, agent, who, turn, redraw, usual }) {
  const text = (n) => { setTextSize(n); redraw(); };
  const [sure, setSure] = React.useState("");
  const row = (name, more, ...buttons) => h("div", { key: name, className: "citymcp-row citymcp-set-row" }, h("div", { className: "citymcp-text" }, name, more ? h("div", { className: "citymcp-dim" }, more) : null), h("div", { className: "citymcp-row" }, ...buttons));
  return h("div", { className: "citymcp-page citymcp-settings" },
    pageHead("Settings", () => turn("")),
    row("Text size", F === TEXT ? "Usual size" : "Usual size is " + TEXT,
      F === TEXT ? null : act("Reset", () => text(TEXT)),
      iconAct("minus", "Smaller text", () => text(F - 1)), h("div", { className: "citymcp-size" }, F), iconAct("plus", "Larger text", () => text(F + 1))),
    row("Window", "Drag the title to move it, the corner to resize it", act("Usual size and place", usual)),
    row("Instructions", "What the agent should always do", act("Open", () => turn("rules"))),
    s.connected && agent.who ? row("Agent", who, agent.who === "app" ? act("Change", () => turn("agents")) : null) : null,
    // A second program (a test, Claude Code in a terminal) also needs Connect: without this row it could only pair while the chat was not connected.
    s.connected ? row("Other programs", s.clients > 1 ? s.clients - 1 + " used the city in the last 10 minutes" : "Let in a test or Claude Code in a terminal as well. It does not answer in the chat.", act("Connect another", () => { trigger(G, "connect"); turn(""); })) : null,
    s.clients ? row("Connection", s.connected ? "Ends it for the chat and all other programs" : "Ends it for all programs", act("Disconnect", () => trigger(G, "disconnect"))) : null,
    s.bench ? benchRow(row, s.bench, sure, setSure) : null);
}

/** Only with diagnostics on in config.json: the standard test (Bench.cs). It loads another city, so it asks first. */
function benchRow(row, b, sure, setSure) {
  const run = () => { setSure(""); trigger(G, "bench", sure); };
  const city = b.in_city ? "Saves your city under a new name, then leaves it and loads a test city. " : "Loads a new test city. What is open now is not saved. ";
  if (b.running) return row("Standard test", (b.held ? "Held. " : b.hold ? "Holding after this one. " : "") + (b.status || "Running"), !b.holds ? null : b.held ? act("Go on", () => trigger(G, "bench", "go")) : b.hold ? null : act("Hold", () => trigger(G, "bench", "hold")), act("Stop", () => trigger(G, "bench", "stop")));
  if (sure) return row("Standard test", city + (sure === "agent" ? "Starts a new chat with Sonnet, for about $0.10 of your Claude plan, more if it needs many tries. It stops by itself after 60 tool calls or 15 minutes. " : sure === "solver" ? "Tries several hundred interchanges, the most important first, without AI. Stop it whenever you like: the results so far are kept. " : "") + "Don't build anything yourself while it runs. Start?", act("Start", run), act("Cancel", () => setSure("")));
  return row("Standard test", b.last || "Tries the building tools in a test city, without AI. Takes some minutes.", act("Run", () => setSure("run")), act("Interchanges", () => setSure("solver")), b.agent ? act("With agent", () => setSure("agent")) : null);
}

// Not in the window's state: closing the window or opening a menu must not lose the text.
let draft = "", pending = null, sentBefore = null;
const MAX = 4000; // characters in a prompt

// Shift+click on the map writes a line like "Point A 120, -340" into the prompt. The letters go on from the last one in the text: A to Z, then AA.
let pointSeen = null; // the last click that was written, so that opening the window again does not write it twice
const letters = (n) => (n > 26 ? letters(Math.floor((n - 1) / 26)) : "") + String.fromCharCode(65 + (n - 1) % 26);
const POINT = /\bPoint ([A-Z]{1,2}) -?\d{1,5}, -?\d{1,5}\b/g; // as in MapMarks.cs
let pointsTold = null; // the points of the text box, as the mod knows them: it marks them on the map
const withPoint = (text, at) => {
  const last = [...text.matchAll(POINT)].reduce((n, m) => Math.max(n, [...m[1]].reduce((v, c) => v * 26 + c.charCodeAt(0) - 64, 0)), 0);
  const t = text + (text && !text.endsWith("\n") ? "\n" : "") + "Point " + letters(last + 1) + " " + at + "\n";
  return t.length > MAX ? text : t; // never half a point
};

// Clear markers: a line that is only a point goes; inside a sentence just the numbers go, so that the sentence stays.
const withoutPoints = (text) => text.split("\n").filter((l) => !l.trim() || l.replace(POINT, "").trim()).join("\n").replace(POINT, "Point $1");

/** Where the camera looks, in the agent's words: north is z, east is x, as in its map images. What is ahead of the camera is at the top. */
const COMPASS = ["N", "NE", "E", "SE", "S", "SW", "W", "NW"], WORDS = ["north", "northeast", "east", "southeast", "south", "southwest", "west", "northwest"];
function Compass() {
  const at = useValue(heading$);
  if (!(at >= 0)) return null;
  const n = Math.round(at / 45) % 8;
  return hint("You are looking " + WORDS[n] + ". The letters show where each direction is on your screen.", h("div", { className: "citymcp-compass" },
    ["N", "E", "S", "W"].map((l, i) => { const a = (i * 90 - at) * Math.PI / 180; return h("div", { key: l, className: "citymcp-point" + (i ? "" : " citymcp-north"), style: { left: 50 + 38 * Math.sin(a) + "%", top: 50 - 38 * Math.cos(a) + "%" } }, l); }),
    h("div", { className: "citymcp-facing" }, COMPASS[n])));
}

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
  const open = s.digits ? "" : page; // the digits must always be seen
  const log = React.useRef(null);
  const fits = Math.max(10, Math.floor((W() - 4 - 4.2 * F) / (0.61 * F))); // letters on a line of the text box: each is 0.602 em wide
  const rows = Math.min(6, text.split("\n").reduce((n, l) => n + Math.max(1, Math.ceil(l.length / fits)), 0));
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
  }, [raw, rows, open, F]);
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
    setPanel(false);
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
  const [, count] = React.useState(0), redraw = () => count((n) => n + 1);
  const [focus, setFocus] = React.useState(false);
  React.useEffect(() => { const p = (text.match(POINT) || []).join("\n"); if (p !== pointsTold) { pointsTold = p; trigger(G, "draftPoints", p); } }, [text]);
  // While Shift is down and the text box is in use, an invisible sheet takes the clicks on the map, so that the game's own tool does not.
  const marked = useValue(marked$);
  const shift = useValue(shift$), point = useValue(point$), field_ = React.useRef(null);
  const [held, setHeld] = React.useState(false); // after the first click until Shift is up, also if that click took the focus from the text box
  React.useEffect(() => { if (!shift) setHeld(false); }, [shift]);
  React.useEffect(() => { setFocus(false); setHeld(false); }, [open]); // a page takes the text box away without a blur
  React.useEffect(() => {
    const seen = pointSeen; pointSeen = point;
    if (seen === null || seen === point || !point) return;
    write(withPoint(draft, point.slice(point.indexOf(":") + 1)));
    // Back into the text box, with the cursor behind the new line.
    requestAnimationFrame(() => { const f = field_.current; if (f) { f.focus(); try { f.setSelectionRange(f.value.length, f.value.length); } catch (e) { } } });
  }, [point]);
  const sheet = !open && !s.picking && shift && (focus || held) ? // never while a Pick or drawing tool is open: its clicks stay its own
     h("div", { className: "citymcp-sheet", onMouseDown: (e) => { e.preventDefault(); e.stopPropagation(); if (e.button === 0) { setHeld(true); trigger(G, "mapPoint"); } } }) : null;
  const pick = (mode, label) => h("div", { key: mode, className: "citymcp-act" + (s.picking === mode ? " citymcp-on" : ""), onClick: () => trigger(G, "select", mode) }, icon(mode), s.picking === mode ? "Done" : label);
  const api = s.api || {};
  const agent = s.agent || { who: "", now: "", name: "", list: [], join: "" };
  const joined = agent.who === "session" || agent.who === "codex"; // an open session answers
  const who = joined ? "Your open " + (agent.who === "codex" ? "Codex" : "Claude Code") + " session" : agent.now ? agent.name + (agent.codex ? " (Codex, experimental)" : "") : agent.codex ? "Codex (experimental)" : "New agent";
  const model = s.connected && !joined ? s.model : null, effort = s.connected && !joined ? s.effort : null;
  const helpers = s.connected && !joined ? s.helpers : null; // the model of a split build's helpers
  const [panel, setPanel] = React.useState(false); // the choice of model, effort and helpers is open
  const named = (list, k, v) => (list.find((x) => x[k] === v) || {}).name;
  /** One choice of a few, side by side; of many or with long names (local models), a list. */
  const choice = (name, list, now, choose) => h("div", { className: "citymcp-row citymcp-choice" }, h("div", { className: "citymcp-choice-name" }, name),
    h("div", { className: list.length > 6 || list.some((x) => x[1].length > 12) ? "citymcp-list" : "citymcp-seg" }, list.map(([id, label]) => h("div", { key: id, className: "citymcp-act" + (id === now ? " citymcp-on" : ""), onClick: () => choose(id) }, label))));
  const plan = s.plan;
  const [key_, setKey] = React.useState(null); // the API key while it is typed: only here, and gone when sent
  const [url, setUrl] = React.useState(null); // the address of a local model server while it is typed
  React.useEffect(() => { if (s.connected) { setKey(null); setUrl(null); } else setPanel(false); }, [s.connected]);
  const urlDone = () => { trigger(G, "local", url.trim()); setUrl(null); };
  const keys = api.keys || [], maker = { claude: "Claude", openai: "OpenAI" };
  const keyDone = () => { if (key_.trim()) trigger(G, "key", key_.trim()); setKey(null); };
  const status = !s.connected ? "" : s.waiting ? "Waiting: " + s.waiting : s.busy ? (s.status || "Working") + "..." : "";
  const clock = s.backup ? s.backup.slice(-6, -4) + ":" + s.backup.slice(-4, -2) : "";
  const ready = s.connected && text.trim();
  const under = s.connected ? (agent.who ? who : api.on ? "API key" : "Connected") : s.pairing ? "Waiting for the app" : "Not connected";
  const card = (title, words, ...rest) => h("div", { className: "citymcp-note citymcp-note-tall" }, title ? h("div", { className: "citymcp-text citymcp-note-title" }, title) : null, h("div", { className: "citymcp-text" }, words), ...rest);
  const field = (o, value, set, done) => h("input", { className: "citymcp-input citymcp-key" + (o.type ? "" : " citymcp-url"), style: { ...wide(3.8), marginTop: 0.6 * F + "rem" }, autoFocus: true, value, onChange: (e) => set(e.target.value), onKeyDown: (e) => { e.stopPropagation(); if (e.key === "Enter") done(); }, ...o });
  const messages = s.messages || [];
  // The cards between the chat and the text box, in em. Counted, because the game's browser shrinks nothing by itself: when they are too many for the
  // window, the list of areas gets lower first, and then the cards scroll. So the text box is always inside the window, and the chat keeps some lines.
  const limits = s.connected && !api.on && s.usage ? (s.usage.limits || []).length : 0, asks = s.digits || !s.connected;
  const need = [[s.office, 4.2], [s.connected && agent.codex && agent.note, 4.2], [s.connected && api.on && api.full, 3.5], [s.history, 3.5], [s.hold && !s.busy, 3.5], [sure && !s.busy, 4.2], [s.picking, s.picking === "pick" ? 7.5 : 3.5], [s.selection, 2.9], [marked, 2.9],
    [!s.connected && text.trim(), 4.2], [status, 2.2], [s.pairing && !s.digits, 4.2], [asks && !s.pairing, 10 + (s.digits || key_ !== null || url !== null ? 1.5 : 2.5 * (api.keys || []).length)]].reduce((n, [on, em]) => n + (on ? em : 0), 3.5 * (s.queue || []).length);
  const space = H() / F - 13.4 - 1.4 * rows - (s.connected ? 2.4 + 1.2 * limits : clock ? 2 : 0) - (asks ? 0 : 4);
  const most = Math.max(4.2, Math.min(13, space - need - 6.5)), high = need + (plan ? (folded ? 6.5 : 6.5 + Math.min(most, 2.1 * plan.areas.length)) : 0);
  const cards = (...list) => high > space && Scrollable ? h(Scrollable, { className: "citymcp-cards", style: { height: Math.max(3, space) * F + "rem" }, trackVisibility: "always" }, h("div", { className: "citymcp-stack", style: wide(1.2) }, ...list)) : h("div", { className: "citymcp-stack citymcp-all" }, ...list);

  return h(React.Fragment, null, sheet, h("div", { className: "citymcp-window", ref: box, style: { ...placed, ...sized, fontSize: F + "rem" } },
    h("div", { className: "citymcp-grip", onMouseDown: grow, onDoubleClick: ungrow }),
    h("div", { className: "citymcp-head", onMouseDown: drag, onDoubleClick: unplace },
      h("img", { className: "citymcp-logo", src: "Media/Game/Icons/Workers.svg" }),
      h("div", { className: "citymcp-text" },
        h("div", { className: "citymcp-title" }, "Subcontractor"),
        h("div", { className: "citymcp-who" + (s.connected && agent.who === "app" ? " citymcp-act" : ""), onClick: s.connected && agent.who === "app" ? () => turn(open === "agents" ? "" : "agents") : undefined },
          h("div", { className: "citymcp-dot" + (!s.connected ? "" : s.busy ? " citymcp-dot-busy" : " citymcp-dot-good") }), h("div", { className: "citymcp-cut" }, under), s.connected && agent.who === "app" ? icon("down") : null)),
      h(Compass),
      h("div", { className: "citymcp-row" },
        s.busy ? null : iconAct("trash", "Clear the chat", () => trigger(G, "clear")),
        iconAct("doc", "Instructions", () => turn(open === "rules" ? "" : "rules"), "bare" + (open === "rules" ? " citymcp-on" : "")),
        iconAct("sliders", "Settings", () => turn(open === "settings" ? "" : "settings"), "bare" + (open === "settings" ? " citymcp-on" : "")),
        iconAct("close", "Close", onClose))),
    open === "rules" ? h(Rules, { onBack: () => turn("") })
    : open === "settings" ? h(Settings, { s, agent, who, turn, redraw, usual: () => { unplace({ target: {} }); ungrow({ stopPropagation() { } }); } })
    : open ? h(Agents, { a: agent, busy: s.busy, onDone: () => turn("") }) : h(React.Fragment, null,
    messages.length || s.trimmed ? h("div", { className: "citymcp-chat", onMouseDown: () => setPanel(false) }, h(Scrollable || "div", Scrollable ? { className: "citymcp-log", style: { "--contentPadding": F + "rem", "--scrollbarPadding": 1.5 * F + "rem" }, ref: log, trackVisibility: "always", onScroll: scrolled } : { className: "citymcp-log citymcp-plain", ref: log, onScroll: scrolled },
      s.trimmed ? h("div", { className: "citymcp-msg citymcp-old" }, "Older messages were removed.") : null,
      messages.map((m, i) => h("div", { key: i, className: "citymcp-msg citymcp-" + m.role }, m.role === "agent" ? md(m.text) : m.text))))
    : h("div", { className: "citymcp-empty", onMouseDown: () => setPanel(false) }, s.connected ? [h("div", { key: 1, className: "citymcp-line citymcp-empty-title" }, "What should we build?"), h("div", { key: 2, className: "citymcp-line citymcp-dim" }, "Mark a place on the map with the buttons below, Shift+click the map while you type to add a point, or just ask.")] : null),
    cards(
    status ? h("div", { className: "citymcp-status" }, h("div", { className: "citymcp-dot citymcp-dot-busy" }), say(status)) : null,
    plan ? h(Plan, { plan, busy: s.busy, most, beside: high > space ? 1.6 : 0 }) : null,
    s.office ? h("div", { className: "citymcp-note citymcp-note-warn citymcp-office" }, say(s.office + (s.missing ? "" : s.busy ? " The running prompt goes on; new ones wait." : " New prompts wait until it works."))) : null,
    s.connected && agent.codex && agent.note ? note(agent.note, null, "warn") : null,
    s.connected && api.on && api.full ? note("Spending limit reached: " + api.spent, s.busy ? null : act("Allow " + api.more + " more", () => trigger(G, "more"), "main"), "warn") : null,
    s.history ? note("Last chat: " + s.history, act("Load", () => trigger(G, "history"))) : null,
    s.hold && !s.busy ? note("The waiting prompts are paused.", act("Continue", () => trigger(G, "continue"), "main")) : null,
    (s.queue || []).map((q) => h("div", { key: q.id, className: "citymcp-note citymcp-next" }, h("div", { className: "citymcp-cut" }, "Next: " + q.text),
      act("Edit", () => { trigger(G, "unqueue", q.id); write(text.trim() ? text + "\n" + q.text : q.text); }))),
    sure && !s.busy ? note("Load the backup? Everything since " + clock + " is lost.", [act("No", () => setSure("")), act("Yes, load", () => { setSure(""); trigger(G, "restore", sure); })], "warn") : null,
    s.digits ? card("Do the digits match?", "The Subcontractor app must show these same ones.",
        h("div", { className: "citymcp-digits" }, s.digits),
        h("div", { className: "citymcp-buttons" }, act("No", () => trigger(G, "cancel")), act("Allow", () => trigger(G, "allow", s.digits), "main")))
      : s.pairing ? note("Waiting for the Subcontractor app. Start it now if it is not open.", act("Cancel", () => trigger(G, "cancel")))
      : key_ !== null ? card("Use an API key", "Paste a key of Claude (sk-ant-...) or OpenAI (sk-..., experimental: please report problems at " + REPORT + "). You pay for the use. It is saved in a file on this computer, where your other programs and mods can read it.",
        field({ type: "password", maxLength: 400, placeholder: "sk-..." }, key_, setKey, keyDone),
        h("div", { className: "citymcp-buttons" }, act("Cancel", () => setKey(null)), act("Save and connect", keyDone, "main")))
      : url !== null ? card("Use a local model", "Start Colibri, llama.cpp or Ollama with a model first. Leave this empty to look for it on this computer, or enter its address. Your prompts and city data go there.",
        field({ maxLength: 200, placeholder: "http://127.0.0.1:11434" }, url, setUrl, urlDone),
        h("div", { className: "citymcp-buttons" }, act("Cancel", () => setUrl(null)), act("Connect", urlDone, "main")))
      : !s.connected && api.checking ? note("Connecting...")
      : !s.connected ? card(s.clients ? "Connect the chat" : "Connect an agent", s.clients ? "A test or Claude Code in a terminal used the city in the last 10 minutes. To chat here, open the Subcontractor app and connect it too." : "Open the Subcontractor app to use your Claude or ChatGPT plan. Or use an API key, or a model on your own computer.",
        h("div", { className: "citymcp-buttons" }, act(s.clients ? "Connect chat" : "Connect app", () => trigger(G, "connect"), "main")),
        keys.map((k) => h("div", { key: k, className: "citymcp-buttons" }, act("Use " + maker[k] + " key" + (k === "openai" ? " (experimental)" : ""), () => trigger(G, "api", k)), act("Forget", () => trigger(G, "forget", k), "small"))),
        h("div", { className: "citymcp-buttons" },
          keys.length < 2 ? act(keys.length ? "Add API key" : "Use API key", () => setKey("")) : null,
          act("Local model", () => setUrl(api.url || "")))) : null,
    // A test or Claude Code in a terminal can use the city tools without the chat: say why a prompt here goes nowhere.
    !s.connected && text.trim() ? note(s.clients ? "Not sent: a direct tools connection cannot chat. Open the Subcontractor app, then click Connect chat above." : "Not sent: connect first, above.", null, "warn") : null,
    s.picking ? note(s.picking === "pick" ? "Picking roads: " + pickedCount(s.selection) + " picked. Click roads and junctions to pick them; click again to drop one. The agent may also change roads joined to them. Press Esc or click Done to stop."
      : (s.picking === "district" ? "Choosing a district" : "Drawing an area") + ". Press Esc or click Done to stop.", act("Done", () => trigger(G, "selectDone"), "main")) : null,
    s.selection ? h("div", { className: "citymcp-note citymcp-chip" }, icon("box"), h("div", { className: "citymcp-cut" }, s.selection[0].toUpperCase() + s.selection.slice(1)),
      h("div", { className: "citymcp-act citymcp-stay", onClick: () => trigger(G, "stay") }, "Stay inside", h("div", { className: "citymcp-switch" + (s.stay ? " citymcp-switch-on" : "") }, h("div", { className: "citymcp-knob" }))),
      iconAct("close", "Remove the area", () => trigger(G, "deselect"))) : null,
    marked ? h("div", { className: "citymcp-note citymcp-chip" }, icon("pick"), h("div", { className: "citymcp-cut" }, marked === 1 ? "1 point marked" : marked + " points marked"),
      act("Clear markers", () => { trigger(G, "clearMarks"); write(withoutPoints(draft)); })) : null),
    h("div", { className: "citymcp-tools" }, pick("box", "Box"), pick("circle", "Circle"), pick("freeform", "Freeform"), pick("district", "District"), pick("pick", "Pick")),
    h("div", { className: "citymcp-composer" + (focus ? " citymcp-focus" : "") },
      panel && (model || effort || helpers) ? h("div", { className: "citymcp-panel" },
        model ? choice("Model", model.list.map((m) => [m.line, m.name]), model.now, (id) => trigger(G, "model", id)) : null,
        effort ? choice("Effort", effort.list.map((e) => [e.level, e.name]), effort.now, (id) => trigger(G, "effort", id)) : null,
        model || effort ? h("div", { className: "citymcp-hint" }, [model && model.used ? "Now " + model.used + "." : "", effort ? "Higher effort thinks and checks more, and uses more tokens." : "", s.busy ? "A change counts from the next prompt." : ""].filter(Boolean).join(" ")) : null,
        helpers ? choice("Helpers", [["off", "Off"]].concat([1, 2, 3, 4].map((n) => [String(n), String(n)])), helpers.off ? "off" : String(helpers.count || 3), (id) => trigger(G, "helpers", id)) : null,
        helpers && !helpers.off ? choice("Model", helpers.list.map((m) => [m.line, m.name]), helpers.now, (id) => trigger(G, "helpers", id)) : null,
        helpers ? h("div", { className: "citymcp-hint citymcp-hint-last" }, helpers.off ? "No plans and no split areas: the agent builds everything itself." : "They build the areas of a big plan, one each, this many at once. Areas side by side never build at the same time.") : null) : null,
      h("textarea", { className: "citymcp-input", ref: field_, rows, style: { height: (rows * 1.4 + 1.5) * F + "rem", width: W() - 4 - 2 * F + "rem" }, value: text, maxLength: MAX, placeholder: !s.connected ? (s.clients ? "Chat needs the Subcontractor app: Connect chat above" : "Connect first, above") : s.busy ? "Type the next prompt" : "Ask or instruct, then Enter", onChange: (e) => write(e.target.value), onKeyDown: key, onFocus: () => setFocus(true), onBlur: () => setFocus(false) }),
      h("div", { className: "citymcp-row citymcp-bar" },
        model || effort ? h("div", { className: "citymcp-act citymcp-pill citymcp-model" + (panel ? " citymcp-on" : ""), onClick: () => setPanel(!panel) }, h("div", { className: "citymcp-cut" }, [model && named(model.list, "line", model.now), effort && named(effort.list, "level", effort.now)].filter(Boolean).join(" \u00b7 ")), icon("down")) : null,
        helpers ? h("div", { className: "citymcp-act citymcp-pill citymcp-helpers" + (panel ? " citymcp-on" : ""), onClick: () => setPanel(!panel) }, icon("team"), h("div", { className: "citymcp-cut" }, helpers.off ? "Helpers off" : (helpers.count || 3) + " \u00d7 " + named(helpers.list, "line", helpers.now)), icon("down")) : null,
        h("div", { className: "citymcp-space" }),
        s.busy ? iconAct("stop", "Stop", () => trigger(G, "stop"), "round citymcp-stop") : null,
        iconAct("send", "Send", send, "round" + (ready ? " citymcp-main" : " citymcp-off")))),
    s.connected || clock ? h("div", { className: "citymcp-row citymcp-foot" },
      s.connected && api.on && !api.full ? h("div", { className: "citymcp-usage" }, h("div", { className: "citymcp-row" }, say(api.at ? api.model + " at " + api.at : api.model + ", " + api.spent + (api.more === "$0.00" ? "" : " of " + api.limit))), h(Usage, { u: s.usage, plan: false })) : s.connected ? h(Usage, { u: s.usage, plan: !api.on }) : h("div", { className: "citymcp-space" }),
      clock && !s.busy && !sure ? hint("Load the backup of " + clock, h("div", { className: "citymcp-act citymcp-backup", onClick: () => setSure(s.backup) }, icon("undo"), "Backup " + clock)) : null) : null)));
}

/** The names beside the points on the map. The rings are drawn by the game; this text stays readable from every distance. */
function Marks() {
  const raw = useValue(marks$), list = React.useMemo(() => JSON.parse(raw), [raw]);
  return list.length ? h("div", { className: "citymcp-marks" }, list.map(([name, x, y, sent], i) => h("div", { key: i, className: "citymcp-mark" + (sent ? " citymcp-mark-sent" : ""), style: { left: x + "%", top: y + "%" } }, name))) : null;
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
export default (registry) => { registry.append("GameTopLeft", Toggle); registry.append("Game", Marks); registry.append("Game", Chat); };
