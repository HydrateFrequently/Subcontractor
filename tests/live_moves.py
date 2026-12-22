"""Live test in the running game: moving roads where people live, with traffic running; moving trees and props; and the
Subcontracting Office as a gate. Changes the loaded city and takes every change back, but use a copy of a save or do not save.
Needs: a city with residents, traffic, zoning and buildings; a working (powered, switched on) Subcontracting Office;
Connect and Allow in the game (once per game start); a Box selection over a lived-in part of the city with junctions,
houses and trees in it. The office part needs the player to switch the office off and on in its info panel.
Writes every call and result to tests/live-moves-<time>.log, and the mod's own log lines (Protest, Probe) at the end.
Run: python3 tests/live_moves.py [--no-moves] [--no-office] [--no-protest]   (no keyboard needed: it waits for the game to show each step)"""
import json, math, pathlib, sys, time
sys.path.insert(0, str(pathlib.Path(__file__).parent))
import call as c

HERE = pathlib.Path(__file__).parent
log = open(HERE / time.strftime("live-moves-%Y%m%d-%H%M.log"), "w"); bad = 0
GAME_LOG = pathlib.Path.home() / ".local/share/Steam/steamapps/compatdata/949230/pfx/drive_c/users/steamuser/AppData/LocalLow/Colossal Order/Cities Skylines II/Logs/CityMcp.log"


def say(text): print(text, flush=True); print(text, file=log, flush=True)
def ok(name, good, extra=""):
    global bad; bad += not good
    say(("ok   " if good else "FAIL ") + name + (f"  {str(extra)[:400]}" if extra != "" and not good else ""))
    return good
def t(name, **a):
    err, ms, text = c.call(name, a)
    while not err and text.startswith('{"pending":true'):
        p = json.loads(text); err, more, text = c.call("wait_for_work", {"work_id": p["work_id"]}); ms += more
    print(f"[{ms:.0f} ms] {name} {json.dumps(a)} -> {'ERROR ' if err else ''}{text[:3000]}", file=log, flush=True)
    try: r = json.loads(text)
    except ValueError: r = text
    return {"ok": False, "errors": [text]} if err else r
def rows(x):
    if not isinstance(x, dict): return []
    if "by_prefab" in x: return [{"prefab": p, **dict(zip(x["cols"], r))} for p, l in x["by_prefab"].items() for r in l]
    return [dict(zip(x["cols"], r)) for r in x.get("rows", [])]
def wait(what, test, seconds=300):
    """Waits until the game shows what the player was asked to do."""
    say(">> " + what); end = time.time() + seconds
    while time.time() < end:
        try:
            if test(): return True
        except Exception as ex: print("     (still waiting:", ex, ")", flush=True)
        time.sleep(3)
    return False
L = lambda a, b: math.hypot(a[0] - b[0], a[1] - b[1])


def area():
    q = t("query_area", selection=True, include=["roads", "buildings", "zones"], limit=500)
    return q, {r["id"]: r for r in rows(q.get("roads"))}, rows(q.get("buildings")), q.get("nodes") or {}


def problems():
    p = t("find_problems", samples=1)
    return {g["type"]: g["count"] for g in p} if isinstance(p, list) else {}


def write_probe():
    """A write that changes nothing: the residential tax set to what it is. Refused while the office does not work."""
    rate = t("get_budget").get("tax_rates", {}).get("Residential")
    return t("set_tax", area="Residential", percent=rate if isinstance(rate, int) else 10)


c.connect()
say("Connected.")
# 1. The area.
wait("Draw a Box over a lived-in part of the city: junctions, houses, zoning and trees in it, 200 to 600 m wide.",
     lambda: (lambda q: len(q[1]) >= 4 and len(q[2]) >= 4)(area()))
q, segs, houses, nodes = area()
ok("the box has roads and buildings", len(segs) >= 4 and len(houses) >= 4, (len(segs), len(houses)))
zones0 = q.get("zone_cells_total_and_occupied") or {}; n_houses0 = len(houses); probs0 = problems()
traffic0 = t("get_traffic", limit=20)
ok("traffic is read", isinstance(traffic0, dict) and not traffic0.get("errors"), traffic0)

# A junction with three or more roads and buildings near it: the hardest place to move.
ends = {}
for s in segs.values():
    for k in ("start_node", "end_node"): ends.setdefault(s[k], []).append(s["id"])
def near(nid): p = nodes[nid]; return sum(1 for h in houses if L((h["x"], h["z"]), p) < 60)
hubs = sorted((n for n, l in ends.items() if len(l) >= 3 and n in nodes), key=near, reverse=True)
ok("a junction with houses near it", bool(hubs), ends)
mine = 0  # changes to take back at the end
try:
    if hubs and "--no-moves" not in sys.argv:
        hub = hubs[0]; p0 = nodes[hub]; say(f"     junction {hub} at {p0}, {near(hub)} buildings within 60 m")
        r = t("move_node", id=hub, x=p0[0] + 4, z=p0[1] + 3, dry_run=True)
        ok("dry run of a junction move", r.get("ok"), r); ok("  changes nothing", area()[3].get(hub) == p0)
        r = t("move_node", id=hub, x=p0[0] + 4, z=p0[1] + 3); mine += bool(r.get("ok"))
        ok("the junction moves 5 m", r.get("ok") and L(area()[3][hub], (p0[0] + 4, p0[1] + 3)) < 0.5, r)
        q1, segs1, houses1, _ = area()
        ok("  its roads keep their ids", set(segs1) == set(segs), sorted(set(segs1) ^ set(segs)))
        # As in the game, the zoning along a moved road is laid out again and houses on it can go (the owner's call, 2026-12-22):
        # then the move must have said so beforehand.
        warned = any("zoned" in w for w in (r.get("warnings") or []))
        say(f"     houses in the box {n_houses0} -> {len(houses1)}")
        ok("  houses lost only with a warning", len(houses1) >= n_houses0 - 1 or warned, (n_houses0, len(houses1), r.get("warnings")))
        r = t("run_simulation", minutes=10, speed=3); ok("traffic runs over the moved junction for 10 game minutes", r.get("ok", True) and not r.get("errors"), r)
        new = {k: v for k, v in problems().items() if v > probs0.get(k, 0) and not (warned and k == "Condemned")}
        ok("  no new problems", not new, new)
        r = t("undo_last"); mine -= bool(r.get("ok"))
        ok("undo puts the junction back", r.get("ok") and L(area()[3][hub], p0) < 0.2, (r, area()[3].get(hub), p0))

        # A road between two junctions: bend it, straighten it, shift it.
        seg = next((s for s in segs.values() if s["start_node"] in hubs[:4] or s["end_node"] in hubs[:4]), next(iter(segs.values())))
        a, b = nodes[seg["start_node"]], nodes[seg["end_node"]]; mid = ((a[0] + b[0]) / 2, (a[1] + b[1]) / 2)
        dx, dz = b[0] - a[0], b[1] - a[1]; n = math.hypot(dx, dz) or 1; side = (-dz / n * 3, dx / n * 3)
        r = t("move_segment", id=seg["id"], through=[mid[0] + side[0], mid[1] + side[1]]); mine += bool(r.get("ok"))
        ok("a street with houses beside it bends 3 m", r.get("ok"), r)
        r = t("move_segment", id=seg["id"], straight=True); mine += bool(r.get("ok")); ok("  and is straight again", r.get("ok"), r)
        r = t("move_segment", id=seg["id"], shift=[2, 0]); mine += bool(r.get("ok")); ok("  and shifts 2 m with its junctions", r.get("ok"), r)
        r = t("run_simulation", minutes=5, speed=3); ok("traffic runs for 5 more game minutes", not r.get("errors"), r)
        h2 = len(area()[2]); say(f"     houses in the box {n_houses0} -> {h2}")
        r = t("undo_last", count=3); mine -= 3 if r.get("ok") else 0
        back = area()[3]; ok("undo puts the street and its junctions back", r.get("ok") and L(back[seg["start_node"]], a) < 0.2 and L(back[seg["end_node"]], b) < 0.2, (r, back.get(seg["start_node"]), a))

    # Trees and props: query_area does not list them, so the test plants one beside a house, moves it, and takes both back.
    pos = lambda e: (e["position"][0], e["position"][2]) if isinstance(e, dict) and e.get("position") else (1e9, 1e9)
    trees = rows(t("search_prefabs", category="tree", limit=3))
    h = houses[0] if houses else None
    spot, r = None, {"ok": False, "errors": ["no tree prefab or house"]}
    for hh in (houses[:8] if trees else []):  # the first free place beside a house
        for dx, dz in ((12, 12), (-12, 12), (12, -12), (-12, -12), (20, 0), (0, 20)):
            p2 = (hh["x"] + dx, hh["z"] + dz); d = t("place_building", prefab=trees[0]["prefab"], x=p2[0], z=p2[1], dry_run=True)
            if d.get("ok"): spot = p2; break
        if spot: break
    if spot: r = t("place_building", prefab=trees[0]["prefab"], x=spot[0], z=spot[1])
    tree = (r.get("created") or [None])[0]; mine += bool(r.get("ok"))
    if ok("a tree is planted beside a house", tree is not None, r):
        r = t("move_object", id=tree, x=spot[0] + 3, z=spot[1], rotation=45); mine += bool(r.get("ok"))
        ok("the tree moves 3 m", r.get("ok") and L(pos(t("get_entity", id=tree)), (spot[0] + 3, spot[1])) < 0.5, r)
        r = t("undo_last"); mine -= bool(r.get("ok"))
        ok("  and undo moves it back", r.get("ok") and L(pos(t("get_entity", id=tree)), spot) < 0.2, r)
        r = t("undo_last"); mine -= bool(r.get("ok")); ok("  and the tree is gone again", r.get("ok"), r)

    # Pipes and cables leave the ground as it is (2026-12-22: a pipe to a pump raised the ground beside it, a cable dammed a river).
    def ground_along(a, b, n=9):
        hs = []
        for i in range(n):
            x, z = a[0] + (b[0] - a[0]) * i / (n - 1), a[1] + (b[1] - a[1]) * i / (n - 1)
            g = t("get_terrain", x=x, z=z, radius=4, steps=3); hs.append((g.get("heights") or [[0, 0, 0]] * 3)[1][1])
        return hs
    for kind in ("Combined Small Pipe", "Low-voltage Ground Cable", "High-voltage Ground Cable"):
        found = rows(t("search_prefabs", query=kind, limit=3)); pf = next((f["prefab"] for f in found if f["prefab"] == kind), found[0]["prefab"] if found else None)
        if not pf: ok(f"{kind}: in the game", False); continue
        a = b = None  # the first line beside a house where the game lets it go (other pipes cross many places)
        for hh in houses[:10]:
            for dz in (25, -25, 40, -40):
                a2, b2 = (hh["x"] - 30, hh["z"] + dz), (hh["x"] + 50, hh["z"] + dz)
                if t("build_road", prefab=pf, points=[{"x": a2[0], "z": a2[1]}, {"x": b2[0], "z": b2[1]}], snap=0, dry_run=True).get("ok"): a, b = a2, b2; break
            if a: break
        if not ok(f"{pf}: a free line found", a is not None): continue
        before = ground_along(a, b)
        r = t("build_road", prefab=pf, points=[{"x": a[0], "z": a[1]}, {"x": b[0], "z": b[1]}], snap=0)
        if not ok(f"{pf}: built across the box", r.get("ok"), r): continue
        mine += 1; t("run_simulation", minutes=1)
        after = ground_along(a, b); worst = max(abs(x - y) for x, y in zip(before, after))
        ok(f"  the ground under it stays (moved at most {worst:.2f} m)", worst < 0.3, list(zip(before, after)))
        r = t("undo_last"); mine -= bool(r.get("ok")); t("run_simulation", minutes=1)
        worst = max(abs(x - y) for x, y in zip(before, ground_along(a, b)))
        ok(f"  and after undo too ({worst:.2f} m)", r.get("ok") and worst < 0.3, r)

    # The office as a gate. Only the player can switch it.
    if "--no-office" not in sys.argv:
        r = write_probe(); ok("with a working office the agent may change the city", r.get("ok"), r)
        off = lambda: "switched off" in json.dumps(write_probe())
        ok("switching the office off stops changes", wait("Switch the Subcontracting Office off in its info panel (the power button).", off), write_probe())
        r = t("move_node", id=hubs[0], x=0, z=0, dry_run=True) if hubs else {"ok": True}; ok("  dry runs still work", r.get("ok"), r)
        ok("switching it on again lets changes through", wait("Switch the office on again.", lambda: write_probe().get("ok")), write_probe())
        unpowered = lambda: "electricity" in json.dumps(write_probe()).lower() or "power" in json.dumps(write_probe()).lower()
        ok("without power it stops changes", wait("Cut the office's power: bulldoze the power line or switch off the power plant. (5 minutes)", unpowered), write_probe())
        ok("with power again it lets changes through", wait("Give it power again.", lambda: write_probe().get("ok")), write_probe())
    # Protesters: at the office and at each data centre (ServerFarm01), once at least one prompt was sent in this game.
    import re
    def standing(where):
        try: lines = [l for l in GAME_LOG.read_text(errors="replace").splitlines() if "Protest at " + where in l]
        except OSError: return 0
        m = re.search(r"fake protesters there (\d+)", lines[-1]) if lines else None
        return int(m.group(1)) if m else 0
    if "--no-protest" not in sys.argv:
        t("run_simulation", minutes=60, speed=3)
        ok("protesters stand at the office", wait("Protesters: a prompt must have been sent in this game. Waiting for them at the office.", lambda: standing("the office") > 0, 240))
        t("screenshot", width=1280)
        ok("protesters stand at a data centre", wait("And at a data centre, if the city has one.", lambda: standing("data centre") > 0, 240))
finally:
    if mine > 0: r = t("undo_last", count=min(20, mine)); ok("left-over changes taken back", r.get("ok"), r)
    s = t("get_mod_stats"); say(f"main thread: {s}")

# The mod's own lines: the protesters and the hand-prop probe.
try:
    lines = GAME_LOG.read_text(errors="replace").splitlines()
    say("\nmod log, protesters and probe:")
    for l in lines:
        if "Protest" in l or "Probe" in l or "forecourt" in l: say("  " + l[:400])
except OSError as ex: say(f"no mod log: {ex}")
say(f"\nfailures: {bad}"); sys.exit(bool(bad))
