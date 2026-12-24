"""Live test in the running game. Changes the loaded city, so use a throwaway one.
Run it, click Connect in the game, compare the digits and click Allow. It asks for a Box selection on empty, dry, flat land, and says what is wrong with the one you draw.
Writes every call and result to tests/live-<time>.log. Removes what it built."""
import json, pathlib, sys, threading, time
sys.path.insert(0, str(pathlib.Path(__file__).parent))
import call as c
log = open(pathlib.Path(__file__).parent / time.strftime("live-%Y%m%d-%H%M.log"), "w"); bad = 0
def ok(name, good, extra=""):
    global bad; bad += not good
    line = ("ok   " if good else "FAIL ") + name + (f"  {str(extra)[:300]}" if extra != "" and not good else ""); print(line, flush=True); print(line, file=log, flush=True)
def t(name, **a):
    err, ms, text = c.call(name, a)
    while not err and text.startswith('{"pending":true'):
        p = json.loads(text); print(f"     still working on {name}" + (f", waiting for {p['waiting_for']}" if p.get("waiting_for") else ""), flush=True)
        err, more, text = c.call("wait_for_work", {"work_id": p["work_id"]}); ms += more
    print(f"[{ms:.0f} ms] {name} {json.dumps(a)} -> {'ERROR ' if err else ''}{text[:3000]}", file=log, flush=True)
    try: r = json.loads(text)
    except ValueError: r = text
    return {"ok": False, "errors": [text]} if err else r
def rows(x):
    if x and "by_prefab" in x: return [{"prefab": p, **dict.fromkeys(x["cols"]), **dict(zip(x["cols"], r))} for p, l in x["by_prefab"].items() for r in l]
    return [dict(zip(x["cols"], r)) for r in x["rows"]] if x else []
def refused(r): return not r.get("ok") and "OutsideSelectedArea" in json.dumps(r)
def made(r): return r.get("created") or []
def roads():
    q = t("query_area", selection=True, include=["roads"], limit=500); at = q.get("nodes") or {}; l = rows(q["roads"])
    for r in l: r["start"], r["end"] = at[r["start_node"]], at[r["end_node"]]; r["length"] = r["length_if_curved"] or L((r["start"][0] - r["end"][0], r["start"][1] - r["end"][1]))
    return {r["id"]: r for r in l}
def ask(text): print("\n>> " + text, flush=True); input("   Press Enter here when done. ")

print("This is the live test, not the Subcontractor app. It connects by itself, so the app can stay closed.", flush=True)
c.connect()
print("Connected. That part is done, do not click Connect again. The box below is only for this test: normal use does not need one.", flush=True)
L = lambda v: (v[0] ** 2 + v[1] ** 2) ** .5
def area():
    """What is wrong with the selected area, or None."""
    global sel, out, cx, cz, d, e
    sel = t("get_selection")
    if "bounds" not in sel: return "No area is selected."
    if sel["shape"] != "box": return "Use Box, not another shape."
    out = sel["outline"]; cx = sum(p[0] for p in out) / len(out); cz = sum(p[1] for p in out) / len(out)
    # Work along the sides of the box, which follow the camera.
    d = ((out[1][0] - out[0][0]), (out[1][1] - out[0][1])); e = ((out[3][0] - out[0][0]), (out[3][1] - out[0][1]))
    if min(L(d), L(e)) < 350: return f"The box is {L(d):.0f} x {L(e):.0f} m. It must be at least 350 x 350 m."
    q = t("query_area", selection=True, limit=500); n, m = len(rows(q["roads"])), len(rows(q["buildings"]))
    if n or m: return f"The box has {n} road segments and {m} buildings in it. It must be empty."
    g = t("get_terrain", x=cx, z=cz, radius=max(L(d), L(e)) / 2, steps=15); h = [v for r in g["heights"] for v in r]
    if g.get("water_depth"): return "There is water in or next to the box."
    if max(h) - min(h) > 40: return f"The ground rises {max(h) - min(h):.0f} m across the box. Choose flatter land."
while True:
    wrong = area()
    if not wrong: break
    ask(wrong + " Draw a new Box on empty, dry, flat land: at least 350 x 350 m, inside your tiles.")
ok("the selected area is usable", True)
u = (d[0] / L(d), d[1] / L(d)); v = (e[0] / L(e), e[1] / L(e))
P = lambda a, b, **k: {"x": cx + u[0] * a + v[0] * b, "z": cz + u[1] * a + v[1] * b, **k}
ok("stay inside is on for a new area", sel.get("changes_outside_allowed") is False)
types = [r["prefab"] for r in rows(t("search_prefabs", category="road", limit=200))]
small = "Small Road" if "Small Road" in types else next((x for x in types if "Small" in x), types[0])
other = next((x for x in ("Small Road Oneway - 1 lane", "Alley", "Medium Road", "Gravel Road") if x in types and x != small), None) or next((x for x in types if x != small), small)
mine = []
try:
    r = t("build_road", prefab=small, points=[P(-120, 0), P(0, 0)], dry_run=True); ok("dry run of a road", r["ok"] and r["cost"] > 0, r); ok("a dry run changes nothing", not roads())
    r = t("build_road", prefab=small, points=[P(-120, 0), P(0, 0), P(120, 0)]); mine += made(r); ok("road of two segments", r["ok"] and r["segments_done"] == 2, r)
    r = t("build_road", prefab=small, points=[P(0, 0), P(80, 90, **{"cx": P(0, 90)["x"], "cz": P(0, 90)["z"]})]); mine += made(r); ok("curve from the junction", r["ok"], r)
    now = roads(); ok("the roads exist", len(now) >= 3, len(now))
    straight = max(now, key=lambda i: now[i]["length"])
    r = t("set_zoning", prefab=next((x["prefab"] for x in rows(t("search_prefabs", category="zone", limit=50))), "none"), selection=True); ok("zone the selection", r["ok"], r)
    z = t("query_area", selection=True, include=["zones"])["zone_cells_total_and_occupied"]; ok("zoned cells exist", any(k != "none" and n[0] for k, n in z.items()), z)
    ok("no gaps in the zoned selection", z.get("none", [0])[0] <= 0.02 * sum(n[0] for n in z.values()), z)
    r = t("set_zoning", prefab="none", selection=True); ok("clear the zoning", r["ok"], r)
    trees = rows(t("search_prefabs", category="tree", limit=3))
    if trees: r = t("place_building", prefab=trees[0]["prefab"], **P(-60, 90)); mine += made(r); ok("place a tree", r["ok"], r)
    homes = sorted((b for b in rows(t("search_prefabs", category="building", limit=200)) if b["lot"] and max(map(int, b["lot"].split("x"))) <= 8), key=lambda b: b["cost"])
    house = None
    for b in homes[:8]:
        r = t("place_building", prefab=b["prefab"], road_id=straight, t=.5)
        if r.get("ok"): house = made(r)[0] if made(r) else None; mine += made(r); break
    ok("place a service building beside the road", house is not None, r)
    road2 = next(i for i in roads() if i != straight)
    if road2 not in mine: r0 = t("replace_road", prefab=other, ids=[road2]); ok("a road from before the agent's work is changed only with player_agreed, and the agent is told to ask", "Ask the player first" in str(r0) and "player_agreed" in str(r0), r0)
    r = t("replace_road", prefab=other, ids=[road2], player_agreed=True); ok(f"replace a segment with {other}", r["ok"], r)
    # Road services. The names come from the game, and locked ones are skipped.
    svc = [r["prefab"] for r in rows(t("search_prefabs", category="road_service", limit=100))]; print("road services unlocked:", ", ".join(svc) or "none"); ok("road services are listed", svc)
    info = lambda i: t("get_entity", id=i).get("road_services") or {}
    ends = [n for r in roads().values() for n in (r["start_node"], r["end_node"])]; hub = max(set(ends), key=ends.count)
    arms = [(i, "at_start_node" if r["start_node"] == hub else "at_end_node") for i, r in roads().items() if hub in (r["start_node"], r["end_node"])]
    walks = lambda: [info(i)[k]["crosswalk"] for i, k in arms]
    cross = next((s for s in svc if "crosswalk" in s.lower()), None)
    if cross and arms:
        i, k = arms[0]; other_end = "at_end_node" if k == "at_start_node" else "at_start_node"
        before, far_before = walks(), info(i)[other_end]
        r = t("set_road_service", service=cross, ids=[i], at_node=hub, remove=True, dry_run=True); ok("dry run of a crossing removal changes nothing", r["ok"] and walks() == before, r)
        r = t("set_road_service", service=cross, ids=[i], at_node=hub, remove=True); now = walks(); ok("a crossing is removed at one end", r["ok"] and not now[0], (r, before, now)); ok("  and the other crossings stay", now[1:] == before[1:] and info(i)[other_end] == far_before, (before, now))
        r = t("set_road_service", service=cross, ids=[hub], remove=True); ok("all crossings at a junction are removed", r["ok"] and not any(walks()), (r, walks()))
        r = t("set_road_service", service=cross, ids=[hub], remove=True); ok("a second time there is nothing to change", r["ok"] and r["done"] == 0 and r.get("unchanged"), r)
        r = t("set_road_service", service=cross, ids=[hub]); ok("the crossings come back", r["ok"] and all(walks()), (r, walks()))
    for s in svc: # each other service: add it, then take it away, on the long segment or on the junction
        if s == cross: continue
        at = straight; r = t("set_road_service", service=s, ids=[at], dry_run=True)
        if "goes on a junction" in json.dumps(r): at = hub; r = t("set_road_service", service=s, ids=[at], dry_run=True)
        if "does not support" in json.dumps(r) or "only in the middle" in json.dumps(r) or "no middle strip" in json.dumps(r): print(f"     {s}: not for this road"); continue
        if not r["ok"]: print(f"     {s}: refused by the game: {json.dumps(r)[:200]}"); continue
        was = info(at); r = t("set_road_service", service=s, ids=[at]); on = info(at); q = t("set_road_service", service=s, ids=[at], remove=True); off = info(at)
        ok(f"{s}: added and removed", r["ok"] and q["ok"] and (on != was or r["done"] == 0), (r, q, was, on, off))
        if was == on and r["done"]: print(f"     {s}: get_entity shows no change")
    ring = next((p["prefab"] for p in rows(t("search_prefabs", query="roundabout", limit=50)) if p["category"] == "prop"), None)
    if ring: r = t("place_building", prefab=ring, node_id=hub); mine += made(r); ok("a roundabout on the junction", r["ok"] and info(hub).get("roundabout"), (r, info(hub)))
    # Undo
    before = roads(); r = t("build_road", prefab=small, points=[P(-120, -60), P(-40, -60)]); ok("a road to undo", r["ok"] and len(roads()) > len(before), r)
    u0 = t("undo_last"); ok("undo removes the road", u0["ok"] and set(roads()) == set(before), (u0, sorted(set(roads()) ^ set(before))))
    far2 = P(0, L(e) / 2 + 60); r = t("build_road", prefab=small, points=[P(-120, -60), P(-40, -60), {"x": far2["x"], "z": far2["z"]}]); ok("a road with a bad end builds nothing", not r["ok"] and set(roads()) == set(before), r)
    was = roads()[straight]["prefab"]; r = t("replace_road", prefab=other if was != other else small, ids=[straight], player_agreed=True); now = t("get_entity", id=straight).get("prefab"); r2 = t("undo_last"); ok("undo brings the road type back", r["ok"] and now != was and r2["ok"] and was in [x["prefab"] for x in roads().values()], (was, now, r2)); straight = max(roads(), key=lambda i: roads()[i]["length"])
    zone = next((x["prefab"] for x in rows(t("search_prefabs", category="zone", limit=50))), None); cells = lambda: t("query_area", selection=True, include=["zones"])["zone_cells_total_and_occupied"]
    if zone: z0 = cells(); r = t("set_zoning", prefab=zone, selection=True); z1 = cells(); r2 = t("undo_last"); time.sleep(1); z2 = cells(); ok("undo brings the zoning back", r["ok"] and z1 != z0 and r2["ok"] and z2 == z0, (z0, z1, z2, r2))
    tax = t("get_budget")["tax_rates"]["Residential"]; t("set_tax", area="Residential", rate=tax - 1 if tax > 0 else tax + 1); r = t("undo_last"); ok("undo brings the tax back", t("get_budget")["tax_rates"]["Residential"] == tax, r)
    # Undo must never take what is not the agent's. "forget" makes a change count as the player's.
    r = t("build_road", prefab=small, points=[P(-150, -130), P(-70, -130)]); his = made(r); mine += his; t("undo_last", forget=True); keep = roads()
    r = t("build_road", prefab=small, points=[P(-70, -130), P(10, -130)]); ok("extend a straight road of the player", r["ok"] and set(keep) < set(roads()), r); u1 = t("undo_last"); now = roads(); ok("undo leaves the player's part as it was", u1["ok"] and set(now) == set(keep) and all(abs(now[i]["length"] - keep[i]["length"]) < 1 for i in keep), (u1, keep, now))
    far = t("build_road", prefab=small, points=[P(-70, -130), P(10, -130), P(10, 9999)]); ok("a road that fails leaves it too", not far["ok"] and set(roads()) == set(keep), far)
    r = t("build_road", prefab=small, points=[P(-110, -130), P(-110, -170)]); u1 = t("undo_last"); ok("a side road is undone, and the player's road is whole", r["ok"] and u1["ok"] and abs(sum(x["length"] for x in roads().values()) - sum(x["length"] for x in keep.values())) < 2, (r, u1, roads()))
    r1 = t("build_road", prefab=small, points=[P(-70, -130), P(10, -130)]); r2 = t("build_road", prefab=small, points=[P(-70, -130), P(-70, -90)]); a1 = t("undo_last"); a2 = t("undo_last"); ok("a street and its side street are undone one after the other", r1["ok"] and r2["ok"] and a1["ok"] and a2["ok"] and abs(sum(x["length"] for x in roads().values()) - sum(x["length"] for x in keep.values())) < 2, (a1, a2))
    r1 = t("replace_road", prefab=other, ids=[next(iter(set(keep) & set(made({"created": his}))), next(iter(roads())))], player_agreed=True); r2 = t("undo_last"); ok("undo of a road type with neighbours", r1["ok"] and r2["ok"], (r1, r2))
    tax = t("get_budget")["tax_rates"]["Commercial"]; t("set_tax", area="Commercial", rate=tax + 1); t("set_tax", area="Commercial", rate=tax + 2); t("undo_last", forget=True); r = t("undo_last"); ok("a tax that the player changed later stays", t("get_budget")["tax_rates"]["Commercial"] == tax + 2 and "changed again" in json.dumps(r), r); t("set_tax", area="Commercial", rate=tax); t("undo_last", forget=True)
    before = roads(); r = t("build_road", prefab=small, points=[P(30, -130), P(110, -130)], dryRun=True); ok("a misspelt dry run builds nothing", not r["ok"] and set(roads()) == set(before), r)
    # Districts
    xy = lambda a, b: [P(a, b)["x"], P(a, b)["z"]]; box = lambda a, b, w, h: [xy(a, b), xy(a + w, b), xy(a + w, b + h), xy(a, b + h)]
    dist = lambda: {x["id"]: x for x in rows(t("get_districts"))}; d0 = dist()
    r = t("set_district", points=box(-150, 40, 100, 80), name="Test district", dry_run=True); ok("dry run of a district", r["ok"] and dist() == d0, r)
    r = t("set_district", points=box(-150, 40, 100, 80), name="Test district"); did = r.get("id"); x = dist().get(did, {}); ok("a district is made", r["ok"] and x.get("untrusted_name") == "Test district" and abs(x["area_m2"] - 8000) < 400, (r, x))
    if did:
        r = t("set_district", id=did, points=box(-150, 40, 60, 80)); x = dist().get(did, {}); ok("its outline changes", r["ok"] and abs(x["area_m2"] - 4800) < 400, (r, x))
        pol = next((p["policy"] for p in rows(t("get_policies", district_id=did)) if not p["locked"] and not p["range"]), None)
        if pol: r = t("set_policy", policy=pol, active=True, district_id=did); time.sleep(2); ok("a district policy", pol in (dist()[did]["active_policies"] or []), (pol, r, dist()[did]))
        r = t("rename", id=did, name="Second name"); ok("a new name", dist()[did]["untrusted_name"] == "Second name", r); t("undo_last"); ok("undo of the name", dist()[did]["untrusted_name"] == "Test district")
        r = t("set_district", id=did, remove=True); ok("a district is removed", r["ok"] and did not in dist(), r); r = t("undo_last"); time.sleep(2); back = [i for i, v in dist().items() if i not in d0]; ok("undo brings it back with name and policy", len(back) == 1 and dist()[back[0]]["untrusted_name"] == "Test district" and (not pol or pol in dist()[back[0]]["active_policies"]), (r, dist()))
        r = t("undo_last", count=3 if pol else 2); ok("older steps still find it, and it goes away", r["ok"] and dist().keys() == d0.keys(), (r, dist()))
        r = t("set_district", points=box(-50, L(e) / 2 - 40, 100, 100)); ok("a district over the border is refused", refused(r), r)
    # Lanes, with the Traffic and Traffic Manager mods
    lanes = lambda i: t("get_lanes", id=i); mods = lanes(straight).get("mods", {}); print("     mods:", mods)
    ends = [n for r in roads().values() for n in (r["start_node"], r["end_node"])]; cross = max(set(ends), key=ends.count); arm = lambda x, seg: next(r for r in x["roads"] if r["segment"] == seg)
    clean = lambda x: json.dumps({k: v for k, v in x.items() if k != "traffic_lights"}, sort_keys=True)
    x0 = lanes(cross); src = next(((r["segment"], l) for r in x0["roads"] for l in r["lanes"] if len([w for w in l["leads_to"] if "segment" in w and not w.get("track")]) > 1), None)
    if mods.get("traffic") == "on" and src:
        seg, l = src; to = next(w for w in l["leads_to"] if "segment" in w and w["segment"] != seg); one = [{"segment": seg, "lane": l["lane"], "to": [{"segment": to["segment"], "lane": to["lane"]}]}]
        mine_now = lambda: next(m for m in arm(lanes(cross), seg)["lanes"] if m["lane"] == l["lane"])
        r = t("set_lane_connections", node_id=cross, lanes=one, dry_run=True); ok("dry run of lane connections changes nothing", r["ok"] and clean(lanes(cross)) == clean(x0), r)
        r = t("set_lane_connections", node_id=cross, lanes=one); time.sleep(2); m = mine_now(); ok("a lane leads to one place only", r["ok"] and len(m["leads_to"]) == 1 and m["leads_to"][0]["segment"] == to["segment"] and m.get("connections_set_by_traffic"), (r, m))
        r = t("undo_last"); time.sleep(2); ok("undo of the lane connections", r["ok"] and clean(lanes(cross)) == clean(x0), (r, lanes(cross)))
        if not x0.get("traffic_lights") and len(x0["roads"]) > 2:
            r = t("set_lane_priority", node_id=cross, segments=[seg], priority="stop"); time.sleep(2); m = arm(lanes(cross), seg)["lanes"]; ok("a road gets stop signs", r["ok"] and all(q.get("priority_set_by_traffic") == "Stop" for q in m), (r, m))
            r = t("undo_last"); time.sleep(2); ok("undo of the priority", r["ok"] and clean(lanes(cross)) == clean(x0), (r, lanes(cross)))
    else: print("     Traffic is off, or no junction with a choice; lane connections and priorities not tested")
    if mods.get("traffic_manager") == "on":
        s0 = lanes(straight); r = t("set_lane_rules", ids=[straight], speed_limit=30, vehicles={"DeliveryTruck": "forbidden"}); time.sleep(2); m = lanes(straight); ok("speed limit and vehicle rule", r["ok"] and all(q["speed_limit"] == 30 for a in m["roads"] for q in a["lanes"] if "speed_limit" in q) and "DeliveryTruck" in json.dumps(m), (r, m))
        r = t("undo_last"); time.sleep(2); ok("undo of the lane rules", r["ok"] and clean(lanes(straight)) == clean(s0), (r, lanes(straight)))
        had = bool(x0.get("traffic_lights")); lamp = next((q for q in svc if "light" in q.lower() and "traffic" in q.lower()), None)
        if not had and lamp and len(x0["roads"]) > 2: t("set_road_service", service=lamp, ids=[x0["roads"][0]["segment"]], at_node=cross); time.sleep(2)
        x1 = lanes(cross); segs = [q["segment"] for q in x1["roads"]]
        if x1.get("traffic_lights"):
            prog = [{"name": f"Arm {i + 1}", "green": [{"segment": q}], "max": 20} for i, q in enumerate(segs)] + [{"name": "Walk", "all_crossings": True}]
            r = t("set_light_phases", node_ids=[cross], phases=prog, dry_run=True); ok("dry run of light phases", r["ok"] and lanes(cross)["traffic_lights"]["phases"] == x1["traffic_lights"]["phases"] and not r.get("never_green"), r)
            r = t("set_light_phases", node_ids=[cross], phases=prog); time.sleep(3); m = lanes(cross); ok("one phase for each road and one for walkers", r["ok"] and m["traffic_lights"]["phases"] == len(prog) and all(w.get("green_in") == [i + 1] for i, q in enumerate(segs) for n in arm(m, q)["lanes"] for w in n["leads_to"]), (r, m))
            r = t("undo_last"); time.sleep(3); m = lanes(cross); ok("undo of the light phases", r["ok"] and m["traffic_lights"]["phases"] == x1["traffic_lights"]["phases"] and "phases_set_by_traffic_manager" not in m["traffic_lights"], (r, m))
            if not had: t("undo_last")
        else: print("     no junction with traffic lights; light phases not tested")
    else: print("     Traffic Manager is off; lane rules and light phases not tested")
    # Stops and a line
    stop = next((x["prefab"] for x in rows(t("search_prefabs", category="stop", query="bus", limit=20))), None); line = next((x["prefab"] for x in rows(t("search_prefabs", category="line", query="bus", limit=20)) if "Bus" in x["prefab"]), None)
    if stop and line:
        ids = []
        for at, side in ((.25, "right"), (.75, "right"), (.75, "left"), (.25, "left")):
            r = t("place_building", prefab=stop, road_id=straight, t=at, side=side); ids += made(r)[:1]; mine += made(r)
        ok("four bus stops beside a road", len(ids) == 4, r); q = rows(t("query_area", selection=True, include=["stops"])["stops"]); ok("the stops are listed", len(q) == 4, q)
        if len(ids) == 4:
            l0 = {x["id"] for x in rows(t("get_lines"))}
            r = t("set_line", prefab=line, stops=ids, dry_run=True); ok("dry run of a line", r["ok"] and {x["id"] for x in rows(t("get_lines"))} == l0, r)
            r = t("set_line", prefab=line, stops=ids, name="Test line", color="#3366CC"); lid = r.get("id"); ok("a bus line is made", r.get("id") and not r.get("errors"), r)
            if lid:
                x = t("get_lines", id=lid); ok("  with four stops, name and colour", len(x["stops"]["rows"]) == 4 and x["untrusted_name"] == "Test line" and x["color"] == "#3366CC", x); ok("  and a way between all of them", "no way found" not in json.dumps(x), x)
                r = t("set_line", id=lid, schedule="day", ticket_price=5, vehicles=3, color="#CC3333"); time.sleep(2); x = t("get_lines", id=lid); ok("line settings", r["ok"] and x["schedule"] == "day" and x["ticket_price"] == 5 and x["vehicles_wanted"] == 3 and x["color"] == "#CC3333", (r, x))
                t("undo_last"); time.sleep(2); x = t("get_lines", id=lid); ok("undo of the settings", x["schedule"] == "both" and x["color"] == "#3366CC", x)
                r = t("set_line", id=lid, stops=ids[:3]); ok("a stop is taken out", r["ok"] and len(t("get_lines", id=lid)["stops"]["rows"]) == 3, r); r = t("undo_last"); ok("undo puts it back", r["ok"] and len(t("get_lines", id=lid)["stops"]["rows"]) == 4, r)
                r = t("set_line", id=lid, remove=True); r2 = t("undo_last"); ls = [x for x in rows(t("get_lines")) if x["id"] not in l0]; ok("a removed line comes back", r["ok"] and r2["ok"] and len(ls) == 1 and ls[0]["untrusted_name"] == "Test line", (r, r2, ls))
                for x in ls: t("set_line", id=x["id"], remove=True)
            r = t("set_line", prefab=line, stops=[ids[0], straight]); ok("a road is not a stop", not r["ok"] and "not a transit stop" in json.dumps(r), r)
    else: print("     no unlocked bus stop or bus line; not tested")
    # Work areas
    farm = None
    for b in [x for q in ("agricult", "farm", "forest", "ore", "oil", "landfill") for x in rows(t("search_prefabs", category="building", query=q, limit=10))][:8]:
        r = t("place_building", prefab=b["prefab"], **P(90, -90), rotation=0)
        if r.get("ok"): mine += made(r); farm = (r.get("work_areas") or [None])[0]
        if farm: break
        if r.get("ok"): t("undo_last")
    if farm:
        size = lambda: next(w["area_m2"] for m in made(r) for w in t("get_entity", id=m).get("work_areas", []) if w["id"] == farm); a0 = size()
        r3 = t("set_work_area", id=farm, points=box(100, -150, 50, 100)); a1 = size(); ok("a work area is drawn", r3["ok"] and abs(a1 - 5000) < 400, (r3, a0, a1)); r3 = t("undo_last"); ok("undo of the work area", r3["ok"] and abs(size() - a0) < 50, (r3, a0, size()))
    else: print("     no building with a work area could be placed; not tested")
    # Terrain and water
    spot = P(-L(d) / 2 + 45, -L(e) / 2 + 45); high = lambda: t("get_terrain", **spot, radius=2, steps=2)["heights"][0][0]; h0 = high()
    r = t("terraform", mode="raise", **spot, radius=30, amount=5, dry_run=True); ok("dry run of terraforming", r["ok"] and abs(high() - h0) < .2, r)
    r = t("terraform", mode="raise", **spot, radius=30, amount=5); ok("raise the ground by 5 m", r["ok"] and abs(high() - h0 - 5) < .8, (r, h0, high()))
    r = t("terraform", mode="level", **spot, radius=30, height=h0); ok("level it again", r["ok"] and abs(high() - h0) < .8, (r, h0, high()))
    r = t("terraform", mode="smooth", **spot, radius=30); ok("smooth it", r["ok"], r)
    q = P(-L(d) / 2 + 45, -L(e) / 2 + 120); r = t("terraform", mode="slope", **spot, x2=q["x"], z2=q["z"], radius=15, height=h0, height2=h0 + 4); ok("a slope", r["ok"], r); t("terraform", mode="level", **q, radius=30, height=h0)
    r = t("terraform", mode="slope", **spot, x2=q["x"], z2=q["z"], radius=15, height=h0, height2=h0 + 150); ok("a slope of more than 100 m is refused", not r["ok"] and "100 m" in json.dumps(r) and abs(high() - h0) < .8, r)
    r = t("terraform", mode="raise", **P(0, 0), radius=20, amount=1); ok("not under a road", not r["ok"] and "near_buildings" in json.dumps(r), r)
    r = t("terraform", mode="raise", **P(0, L(e) / 2), radius=20, amount=1); ok("terraforming over the border is refused", refused(r), r)
    r = t("terraform", mode="lower", **spot, radius=30, amount=6); w0 = len(rows(t("get_water_sources")["sources"])) if "sources" in t("get_water_sources") else 0
    r = t("set_water_source", **spot, height=2, radius=8, dry_run=True); ok("dry run of a water source in a pit", r["ok"], r)
    if r["ok"]: r = t("set_water_source", **spot, height=2, radius=8); n1 = len(rows(t("get_water_sources")["sources"])); r2 = t("undo_last"); time.sleep(1); ok("a water source is made and undone", r["ok"] and n1 == w0 + 1 and r2["ok"] and len(rows(t("get_water_sources")["sources"])) == w0, (r, r2, w0, n1))
    t("terraform", mode="level", **spot, radius=30, height=h0)
    r = t("set_water_source", **P(0, 30), height=25, radius=20); ok("flooding the roads is refused", not r["ok"] and "allow_flooding" in json.dumps(r), r)
    # The limit
    far = P(0, L(e) / 2 + 60)
    r = t("build_road", prefab=small, points=[P(0, 0), P(0, L(e) / 2 + 60)]); ok("a road that leaves the area is refused", refused(r), r); mine += made(r)
    r = t("build_road", prefab=small, points=[P(-100, L(e) / 2 + 60), P(100, L(e) / 2 + 60)]); ok("a road outside the area is refused", refused(r), r); mine += made(r)
    r = t("build_road", prefab=small, points=[P(-100, L(e) / 2 - 20), P(100, L(e) / 2 - 20, cx=P(0, L(e) / 2 + 180)["x"], cz=P(0, L(e) / 2 + 180)["z"])]); ok("a curve with both ends inside that goes out is refused", refused(r), r); mine += made(r)
    if trees: r = t("place_building", prefab=trees[0]["prefab"], **far); ok("a tree outside is refused", refused(r), r); mine += made(r)
    if house: r = t("move_building", id=house, **P(0, L(e) / 2)); ok("a building over the border is refused", not r.get("ok"), r); ok("  for that reason", refused(r), r)
    ask("In the mod window, switch 'Stay inside' to OFF.")
    ok("the switch is seen", t("get_selection").get("changes_outside_allowed") is True)
    r = t("build_road", prefab=small, points=[P(60, L(e) / 2 - 80), P(60, L(e) / 2 + 60)]); x = made(r); ok("a road out of the area is built", r["ok"], r)
    ask("Now switch 'Stay inside' back to ON.")
    if x: r = t("bulldoze", ids=x); ok("demolishing a road over the border is refused", refused(r), r)
    ask("Switch it OFF one more time.")
    if x: r = t("bulldoze", ids=x); ok("demolishing it is allowed again", r["ok"], r)
    # Taking turns with the player's own tool. 'Stay inside' is OFF here; the roads stay in the box anyway.
    line = L(e) / 2 - 30
    ask("Open the road tool with any two-lane road. Do NOT place a point. Keep it open, and move the mouse over the map.")
    a0 = time.time(); r = t("build_road", prefab=small, points=[P(-140, -line), P(-60, -line), P(20, -line)]); ok("builds while the road tool is open", r["ok"], r); print(f"     took {time.time() - a0:.1f} s for two segments")
    ask("Is the road tool still open, with the same road? Place ONE point of a road now, and leave the road unfinished.")
    box = []; w = threading.Thread(target=lambda: box.append(t("build_road", prefab=small, points=[P(60, -line), P(140, -line)])), daemon=True); w.start(); w.join(6); ok("waits while your road is unfinished", not box, box)
    print("\n>> Look: your first point must still be there, and the mod window must not show an error. Now finish or cancel that road.", flush=True); w.join(120); ok("and goes on after it", box and box[0].get("ok"), box)
    for other_tool in ("the zoning tool", "the bulldozer", "a service building to place, not placed yet"):
        ask(f"Open {other_tool}. Do not click on the map.")
        r = t("place_building", prefab=trees[0]["prefab"], **P(-100 + 12 * len(mine), -line + 60)) if trees else t("set_zoning", prefab="none", selection=True); mine += made(r); ok(f"builds while you have {other_tool} open", r["ok"], r)
    answer = input("\n>> Did your tools stay open with the same settings, and were no clicks lost? (y/n, or say what went wrong) ").strip(); ok("the player's tools are not disturbed", answer.lower().startswith("y"), answer)
    ask("Close all tools.")
    # Overlaps: only with Anarchy, and no other check is lifted
    if house:
        info = t("get_entity", id=house); spot = dict(x=info["position"][0], z=info["position"][2], rotation=info.get("rotation", 0)); edge = dict(prefab=small, points=[{"x": 7050, "z": 7050}, {"x": 7050, "z": 7130}], dry_run=True)
        ask("Make sure the Anarchy mod is OFF. 'Stay inside' stays OFF.")
        r = t("place_building", prefab=info["prefab"], **spot, dry_run=True); ok("an overlap is refused without Anarchy", not r["ok"] and "OverlapExisting" in json.dumps(r), r)
        limit = t("build_road", **edge); ok("a road outside the city limits is refused", not limit["ok"] and "ExceedsCityLimits" in json.dumps(limit), limit)
        ask("Turn Anarchy ON.")
        r = t("place_building", prefab=info["prefab"], **spot); mine += made(r); ok("an overlap is built with Anarchy", r["ok"] and r.get("overlap_allowed") is True, r)
        r = t("build_road", **edge); ok("Anarchy does not lift the city limits for the agent", not r["ok"] and "ExceedsCityLimits" in json.dumps(r), r)
        ask("Turn Anarchy OFF.")
        r = t("place_building", prefab=info["prefab"], **spot, dry_run=True); ok("overlaps are refused again", not r["ok"], r)
    # Disconnect during work. The tail of the job must not be built.
    ids = [i for i in roads()]; print("\n>> Starting a long job. Click 'Disconnect' in the mod window now.", flush=True)
    box = []
    def work():
        try:
            for k in range(400): box.append(t("replace_road", prefab=small if k % 2 else other, ids=ids, player_agreed=True))
        except BaseException as ex: box.append(ex)
    w = threading.Thread(target=work, daemon=True); w.start(); w.join(90); ok("Disconnect ends the session", box and isinstance(box[-1], c.b.Unauthorized), box[-1:] )
    print("\n>> Connect again, for the clean-up.", flush=True); c.connect()
finally:
    try:
        for _ in range(3):
            left = [b["id"] for b in rows(t("query_area", selection=True, include=["buildings"], limit=200)["buildings"])] + list(roads())
            if not left: break
            t("bulldoze", ids=left[:200], player_agreed=True)
        for i in mine:
            if t("get_entity", id=i).get("prefab"): t("bulldoze", ids=[i], player_agreed=True)
        ok("everything is removed", not roads())
        s = t("get_mod_stats"); ok("stats read", "worst_frame_ms" in s); print("main thread:", s)
    except Exception as ex: ok("clean-up", False, repr(ex))
ask("Last test: press 'Restore backup' in the mod window, then 'Yes, load'. Wait until the city is loaded.")
ok("the backup is loaded", input(">> Is it the city as it was before this test? (y/n) ").strip().lower().startswith("y"))
print("\nfailures:", bad); print("failures:", bad, file=log); sys.exit(bool(bad))
