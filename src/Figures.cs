using System;
using System.Collections.Generic;
using System.Linq;
using Colossal.IO.AssetDatabase;
using Colossal.Mathematics;
using Game.Prefabs;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using CAnim = Colossal.Animations;

namespace CityMcp
{
    /// <summary>
    /// Protesters as part of the buildings (owner, 2026-12-22: "can you make the protestors part of the buildings instead?", "doesn't matter
    /// if they aren't real", still figures chosen). The game draws reliably what a building's prefab lists as its sub-objects (our office's roof
    /// boards are drawn that way); people that move are always simulated citizens, which the owner does not want.
    /// So a figure is a still prop: at game start, on the player's computer, a cim of the game is posed the way the game poses it for a selfie
    /// (its own body animation, held at the frame where the hand is highest), its vertices moved by its own bones on the CPU, and our sign is put
    /// through that hand. Nothing of the game's models is in the mod: it is made anew from the loaded game at each start, in ModsData.
    /// This first step is the proof: one figure at the office, with the checks in the log (PASS/FAIL), in two materials side by side:
    /// A, the cim's own material, and B, the plain material of our signs with the cim's own pictures.
    /// </summary>
    public static partial class Signs
    {
        public static readonly List<(StaticObjectPrefab prefab, string what)> Figures = new List<(StaticObjectPrefab, string)>();

        /// <summary>At startup, after the signs. Fills Figures, or logs why not.</summary>
        private static void MakeFigures(PrefabSystem ps)
        {
            var log = new List<string>();
            try
            {
                var all = Office.AllPrefabs(ps);
                // The hand: where the game's phone is in the selfie, per gender (the phone's own one-bone animation, in the cim's space).
                var src = all.OfType<ActivityPropPrefab>().FirstOrDefault(p => p.name == SourceProp) ?? throw new Exception($"the game has no {SourceProp}");
                var phone = (src.m_Meshes ?? new ObjectMeshInfo[0]).Select(m => m.m_Mesh).OfType<RenderPrefab>().FirstOrDefault(r => r.TryGet<CharacterProperties>(out _))
                    ?? throw new Exception($"{SourceProp} has no prop mesh");
                int restIdx = Array.FindIndex(src.m_Animations, a => a != null && a.type == CAnim.AnimationType.RestPose);
                if (restIdx < 0) throw new Exception($"{SourceProp} has no rest pose");
                var phoneRest = Bone(Load(src.GetAnimation(restIdx), "rest pose of " + SourceProp).m_Animation, 0, CAnim.Animation.ElementRaw.Identity);
                var centre = (phone.bounds.min + phone.bounds.max) * 0.5f;
                var grips = new Dictionary<GenderMask, (int frame, int frames, float3 at)>();
                for (int i = 0; i < src.m_Animations.Length; i++)
                {
                    var a = src.m_Animations[i];
                    if (a == null || a.activity != ActivityType.Selfies || (a.gender != GenderMask.Male && a.gender != GenderMask.Female)) continue;
                    var an = Load(src.GetAnimation(i), $"{a.name} ({a.gender})").m_Animation;
                    int best = -1; float3 bestAt = default;
                    for (int f = 0; f < an.frameCount; f++)
                    {
                        var b = Bone(an, f, phoneRest);
                        var at = b.position + math.mul(new quaternion(b.rotation), math.mul(math.inverse(new quaternion(phoneRest.rotation)), centre - phoneRest.position));
                        if (best < 0 || at.y > bestAt.y) { best = f; bestAt = at; }
                    }
                    bool ok = bestAt.y > 1.3f && bestAt.y < 2.3f && math.length(bestAt.xz) < 0.9f;
                    log.Add($"{(ok ? "PASS" : "FAIL")} {a.gender} hand from the phone: frame {best} of {an.frameCount}, at {bestAt.x:0.00}, {bestAt.y:0.00}, {bestAt.z:0.00} m");
                    if (ok) grips[a.gender] = (best, an.frameCount, bestAt);
                }
                if (grips.Count == 0) throw new Exception("no raised hand found in the game's selfie");

                // The cims of the game: their groups, to choose one grown-up and to see what they are made of.
                var groups = all.OfType<CharacterGroup>().Where(g => g.m_Characters != null && g.m_Characters.Length > 0).ToList();
                log.Add($"INFO {groups.Count} groups of cims: {string.Join(", ", groups.Take(40).Select(g => $"{g.name} ({g.m_Characters.Length})"))}");
                CharacterGroup.Character ch = null; CharacterGroup group = null;
                foreach (var g in groups.OrderBy(g => g.name.IndexOf("Adult", StringComparison.OrdinalIgnoreCase) >= 0 ? 0 : 1).ThenBy(g => g.name.IndexOf("Male", StringComparison.OrdinalIgnoreCase) >= 0 && g.name.IndexOf("Female", StringComparison.OrdinalIgnoreCase) < 0 ? 0 : 1))
                {
                    var c = g.m_Characters.FirstOrDefault(x => x?.m_Style != null && x.m_MeshPrefabs != null && x.m_MeshPrefabs.Length > 0 && grips.ContainsKey(x.m_Style.m_Gender));
                    if (c != null) { ch = c; group = g; break; }
                }
                if (ch == null) throw new Exception("no cim of the game with a style and meshes");
                var style = ch.m_Style;
                log.Add($"INFO cim chosen: group {group.name}, style {style.name} ({style.m_Gender}, {style.m_BoneCount} bones, {style.m_ShapeCount} shapes), meshes {string.Join(", ", ch.m_MeshPrefabs.Select(r => r == null ? "-" : $"{r.name} ({r.vertexCount} vertices, {r.materialCount} materials)"))}");

                // The style's rest pose (the bind pose: the meshes are made in it) and its selfie, held at the hand's frame.
                int ri = Array.FindIndex(style.m_Animations, x => x != null && x.type == CAnim.AnimationType.RestPose);
                if (ri < 0) throw new Exception($"{style.name} has no rest pose");
                var restClip = Load(style.GetAnimation(ri), "rest pose of " + style.name);
                int si = Array.FindIndex(style.m_Animations, x => x != null && x.target == phone && x.activity == ActivityType.Selfies && x.layer == CAnim.AnimationLayer.BodyLayer);
                if (si < 0) throw new Exception($"{style.name} has no selfie");
                var body = Load(style.GetAnimation(si), "selfie of " + style.name).m_Animation;
                var grip = grips[style.m_Gender];
                int frame = body.frameCount == grip.frames ? grip.frame : (int)math.round(grip.frame * (body.frameCount - 1f) / math.max(1, grip.frames - 1));
                int[] parents = restClip.m_BoneHierarchy;
                int n = parents.Length;
                var restLocal = Locals(restClip.m_Animation, 0, null, n);
                var poseLocal = Locals(body, frame, restLocal, n);
                var restWorld = Worlds(restLocal, parents);
                var poseWorld = Worlds(poseLocal, parents);
                log.Add($"INFO pose: {style.m_Animations[si].name} ({body.type}), frame {frame} of {body.frameCount}, {body.boneIndices.Length} of {n} bones animated, {body.shapeIndices?.Length ?? 0} shapes; rest pose {restClip.m_Animation.type} with {restClip.m_Animation.boneIndices.Length} bones");

                // Each mesh of the cim, posed: per material a mesh of its own.
                var partsB = new List<(Mesh mesh, SurfaceAsset surface)>();
                float3 lo = float.MaxValue, hi = float.MinValue, loR = float.MaxValue, hiR = float.MinValue;
                float nearHand = float.MaxValue;
                var dump = new System.Text.StringBuilder(); int dumpBase = 1; var raw = new System.Text.StringBuilder();
                raw.AppendLine($"bones {n}");
                for (int bi = 0; bi < n; bi++) raw.AppendLine($"bone {bi} {parents[bi]} rest {F(restWorld[bi].pos)} {F(restWorld[bi].rot.value)} pose {F(poseWorld[bi].pos)} {F(poseWorld[bi].rot.value)}");
                foreach (var full in ch.m_MeshPrefabs)
                {
                    if (full == null) continue;
                    // As few polygons as the game itself uses a little further away: its first lower level of detail, when it has one.
                    var r = full.TryGet<LodProperties>(out var lp) && lp.m_LodMeshes != null && lp.m_LodMeshes.Length > 0 && lp.m_LodMeshes[0] != null ? lp.m_LodMeshes[0] : full;
                    log.Add($"INFO {full.name}: {full.vertexCount} vertices; levels of detail {(lp?.m_LodMeshes == null ? "none" : string.Join(", ", lp.m_LodMeshes.Select(x => x == null ? "-" : $"{x.name} {x.vertexCount}")))}; used {r.name}");
                    var meshes = r.ObtainMeshes();
                    try
                    {
                        if (meshes == null || meshes.Length == 0) throw new Exception($"{r.name}: its mesh could not be read");
                        int material = 0;
                        for (int mi = 0; mi < meshes.Length; mi++)
                        {
                            var m = meshes[mi];
                            if (m == null) continue;
                            log.Add($"INFO mesh {r.name} [{mi}]: {m.vertexCount} vertices, {m.subMeshCount} parts, readable {m.isReadable}, attributes {string.Join(" ", m.GetVertexAttributes().Select(d => $"{d.attribute}:{d.format}x{d.dimension}"))}");
                            if (!m.isReadable) throw new Exception($"{r.name}: its mesh cannot be read on the CPU");
                            var v = m.vertices; var uv = new List<Vector2>(); m.GetUVs(0, uv);
                            // The game's own packing, read from the raw vertex data: normals in two numbers (octahedral, _TANGENTSPACE_OCTO),
                            // four bone numbers in one 32-bit value (a byte each), four weights.
                            var nr = new float3[v.Length]; var bones = new int4[v.Length]; var weights = new float4[v.Length];
                            ReadSkin(m, nr, bones, weights);
                            var pv = new Vector3[v.Length]; var pn = new Vector3[v.Length];
                            int bad = 0;
                            for (int i = 0; i < v.Length; i++)
                            {
                                float3 p = v[i], q = nr[i], op = 0, on = 0; float tw = 0;
                                for (int j = 0; j < 4; j++)
                                {
                                    float wt = weights[i][j]; int bix = bones[i][j];
                                    if (wt <= 0f) continue;
                                    if (bix < 0 || bix >= n) { bad++; continue; }
                                    var rw = restWorld[bix]; var pw = poseWorld[bix];
                                    var rot = math.mul(pw.rot, math.inverse(rw.rot));
                                    op += wt * (pw.pos + math.mul(rot, p - rw.pos));
                                    on += wt * math.mul(rot, q);
                                    tw += wt;
                                }
                                if (tw < 1e-4f) { op = p; on = q; } else { op /= tw; on = math.normalizesafe(on, q); }
                                pv[i] = op; pn[i] = on;
                                lo = math.min(lo, op); hi = math.max(hi, op); loR = math.min(loR, p); hiR = math.max(hiR, p);
                                nearHand = math.min(nearHand, math.distance(op, grip.at));
                                raw.AppendLine($"v {r.name}[{mi}] {F(p)} n {F(q)} b {bones[i].x} {bones[i].y} {bones[i].z} {bones[i].w} w {F(weights[i])}");
                            }
                            log.Add($"{(bad == 0 ? "PASS" : "FAIL")} mesh {r.name} [{mi}]: {(bad == 0 ? "every bone number is one of the" : bad + " bone numbers outside the")} {n} bones");
                            for (int s = 0; s < m.subMeshCount; s++, material++)
                            {
                                var tris = m.GetTriangles(s);
                                var surface = material < r.materialCount ? r.GetSurfaceAsset(material) : null;
                                var made = new Mesh { indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
                                made.SetVertices(pv); made.SetNormals(pn);
                                if (uv.Count == v.Length) made.SetUVs(0, uv);
                                made.SetTriangles(tris, 0, true);
                                made.RecalculateTangents();
                                made.RecalculateBounds();
                                Compact(ref made);
                                string sname = surface?.name ?? "none", shader = "";
                                if (surface != null)
                                {
                                    surface.LoadProperties(false);
                                    Material tm = null; try { tm = surface.GetTemplateMaterial(); } catch { }
                                    shader = tm?.shader?.name ?? "";
                                }
                                var colour = PartColour(r.name + " " + sname + " " + shader);
                                log.Add($"INFO part {r.name} [{mi}] #{s}: {tris.Length / 3} triangles, material {sname} ({shader}), colour {colour.r},{colour.g},{colour.b}");
                                partsB.Add((made, PlainSurface(r.name + "_" + mi + "_" + s, colour)));
                                // For the check on this computer (ModsData only, never shipped): the posed part as OBJ.
                                var mv = made.vertices; var mt = made.triangles;
                                dump.AppendLine($"o {r.name.Replace(' ', '_')}_{mi}_{s}");
                                dump.AppendLine($"# colour {colour.r} {colour.g} {colour.b}");
                                foreach (var x in mv) dump.AppendLine($"v {F(x)}");
                                for (int t = 0; t < mt.Length; t += 3) dump.AppendLine($"f {mt[t] + dumpBase} {mt[t + 1] + dumpBase} {mt[t + 2] + dumpBase}");
                                dumpBase += mv.Length;
                            }
                        }
                    }
                    finally { r.ReleaseMeshes(); }
                }
                try
                {
                    var dir = System.IO.Path.Combine(Config.Dir, "figure-check");
                    System.IO.Directory.CreateDirectory(dir);
                    dump.AppendLine("o sign"); dump.AppendLine($"# grip {F(grip.at)}");
                    System.IO.File.WriteAllText(System.IO.Path.Combine(dir, "figure.obj"), dump.ToString());
                    System.IO.File.WriteAllText(System.IO.Path.Combine(dir, "skin.txt"), raw.ToString());
                    log.Add("INFO the posed figure is written for a check to " + dir);
                }
                catch (Exception e) { log.Add("INFO figure check file not written: " + e.Message); }
                float tall = hi.y - lo.y, tallR = hiR.y - loR.y;
                bool shape = tall > 1.2f && tall < 2.3f && hi.x - lo.x < 1.6f && hi.z - lo.z < 1.6f && lo.y > -0.3f;
                log.Add($"{(shape ? "PASS" : "FAIL")} posed cim: {hi.x - lo.x:0.00} x {tall:0.00} x {hi.z - lo.z:0.00} m, from y {lo.y:0.00} (unposed {tallR:0.00} m tall)");
                bool hand = nearHand < 0.15f;
                log.Add($"{(hand ? "PASS" : "FAIL")} the hand is at the sign's handle: nearest point of the cim {nearHand:0.00} m from it");
                if (!shape) throw new Exception("the posed cim is not the shape of a person, so its bones were read wrongly");

                // The sign through the hand: the pole upright through the grip, the board above the head, facing ahead.
                var (signName, signColour) = s_Colours[0];
                var signMesh = SignMesh(grip.at.x, grip.at.z - PoleR, grip.at.y - 0.30f, 1.0f, 0.50f, 0.36f);
                var signSurface = Surface(signName + "_Figure", signColour, s_Normal);
                partsB.Add((signMesh, signSurface));

                Figures.Add((Figure(ps, "Subcontractor.ProtestFigure", partsB.Where(p => p.surface != null).ToList()), "a game cim, posed, in plain colours"));
                Mod.log.Info("Figures, startup: made, " + string.Join("; ", log));
            }
            catch (Exception e)
            {
                Figures.Clear();
                Mod.log.Warn($"Figures, startup: FAIL, no figures: {e.Message}. Steps: {string.Join("; ", log)}");
            }
        }

        private static string F(float3 v) => FormattableString.Invariant($"{v.x:0.#####} {v.y:0.#####} {v.z:0.#####}");
        private static string F(float4 v) => FormattableString.Invariant($"{v.x:0.#####} {v.y:0.#####} {v.z:0.#####} {v.w:0.#####}");

        /// <summary>Normals, bone numbers and weights from the mesh's raw vertex data, in the game's packing (logged per mesh).</summary>
        private static void ReadSkin(Mesh m, float3[] normals, int4[] bones, float4[] weights)
        {
            using (var all = Mesh.AcquireReadOnlyMeshData(m))
            {
                var d = all[0];
                NativeArray<byte> Stream(UnityEngine.Rendering.VertexAttribute a, out int offset, out int stride)
                {
                    int st = m.GetVertexAttributeStream(a);
                    offset = m.GetVertexAttributeOffset(a); stride = m.GetVertexBufferStride(st);
                    return d.GetVertexData<byte>(st);
                }
                int count = m.vertexCount;
                var nf = m.GetVertexAttributeFormat(UnityEngine.Rendering.VertexAttribute.Normal); int nd = m.GetVertexAttributeDimension(UnityEngine.Rendering.VertexAttribute.Normal);
                var ns = Stream(UnityEngine.Rendering.VertexAttribute.Normal, out int no, out int nst);
                for (int i = 0; i < count; i++)
                {
                    int at = i * nst + no;
                    if (nf == UnityEngine.Rendering.VertexAttributeFormat.SNorm16 && nd == 2)
                    {
                        float x = math.max(-1f, BitConverter.ToInt16(new[] { ns[at], ns[at + 1] }, 0) / 32767f), y = math.max(-1f, BitConverter.ToInt16(new[] { ns[at + 2], ns[at + 3] }, 0) / 32767f);
                        normals[i] = Octa(x, y);
                    }
                    else if (nf == UnityEngine.Rendering.VertexAttributeFormat.Float32 && nd == 3)
                        normals[i] = new float3(BitConverter.ToSingle(new[] { ns[at], ns[at + 1], ns[at + 2], ns[at + 3] }, 0), BitConverter.ToSingle(new[] { ns[at + 4], ns[at + 5], ns[at + 6], ns[at + 7] }, 0), BitConverter.ToSingle(new[] { ns[at + 8], ns[at + 9], ns[at + 10], ns[at + 11] }, 0));
                    else throw new Exception($"normals in {nf} x{nd}, not known");
                }
                var bf = m.GetVertexAttributeFormat(UnityEngine.Rendering.VertexAttribute.BlendIndices); int bd = m.GetVertexAttributeDimension(UnityEngine.Rendering.VertexAttribute.BlendIndices);
                var wf = m.GetVertexAttributeFormat(UnityEngine.Rendering.VertexAttribute.BlendWeight); int wd = m.GetVertexAttributeDimension(UnityEngine.Rendering.VertexAttribute.BlendWeight);
                if (!(bf == UnityEngine.Rendering.VertexAttributeFormat.UInt32 && bd == 1)) throw new Exception($"bone numbers in {bf} x{bd}, not known");
                if (!(wf == UnityEngine.Rendering.VertexAttributeFormat.Float32 && wd == 4)) throw new Exception($"bone weights in {wf} x{wd}, not known");
                var bs = Stream(UnityEngine.Rendering.VertexAttribute.BlendIndices, out int bo, out int bst);
                var ws = Stream(UnityEngine.Rendering.VertexAttribute.BlendWeight, out int wo, out int wst);
                for (int i = 0; i < count; i++)
                {
                    int at = i * bst + bo;
                    bones[i] = new int4(bs[at], bs[at + 1], bs[at + 2], bs[at + 3]);
                    int w0 = i * wst + wo;
                    var w = new float4();
                    for (int j = 0; j < 4; j++) w[j] = BitConverter.ToSingle(new[] { ws[w0 + 4 * j], ws[w0 + 4 * j + 1], ws[w0 + 4 * j + 2], ws[w0 + 4 * j + 3] }, 0);
                    weights[i] = w;
                }
            }
        }

        /// <summary>A normal packed in two numbers (octahedral).</summary>
        private static float3 Octa(float x, float y)
        {
            var n = new float3(x, y, 1f - math.abs(x) - math.abs(y));
            float t = math.max(-n.z, 0f);
            n.x += n.x >= 0f ? -t : t;
            n.y += n.y >= 0f ? -t : t;
            return math.normalizesafe(n, new float3(0, 1, 0));
        }

        /// <summary>A plain colour per piece: skin, hair, eyes, or a muted colour for clothes, from the name.</summary>
        private static Color32 PartColour(string what)
        {
            string w = what.ToLowerInvariant();
            if (w.Contains("hair") || w.Contains("beard")) return new Color32(62, 44, 32, 255);
            if (w.Contains("eye")) return new Color32(40, 40, 45, 255);
            if (w.Contains("skin") || w.Contains("body") || w.Contains("head")) return new Color32(214, 170, 140, 255);
            var cloth = new[] { new Color32(70, 80, 100, 255), new Color32(110, 60, 55, 255), new Color32(80, 95, 70, 255), new Color32(60, 60, 64, 255), new Color32(150, 130, 100, 255), new Color32(40, 50, 75, 255) };
            uint h = 2166136261; foreach (char c in w) h = (h ^ c) * 16777619;
            return cloth[h % (uint)cloth.Length];
        }

        private static readonly Dictionary<uint, SurfaceAsset> s_PlainSurfaces = new Dictionary<uint, SurfaceAsset>();

        /// <summary>Our plain material in one colour (sRGB, like a picture), one per colour.</summary>
        private static SurfaceAsset PlainSurface(string name, Color32 c)
        {
            uint key = (uint)(c.r << 16 | c.g << 8 | c.b);
            if (s_PlainSurfaces.TryGetValue(key, out var had)) return had;
            var t = new Texture2D(4, 4, TextureFormat.RGBA32, true, false) { name = $"Figure_{c.r}_{c.g}_{c.b}" };
            t.SetPixels32(Enumerable.Repeat(c, 16).ToArray());
            t.Apply(true, false);
            var s = Surface($"Figure_{c.r}_{c.g}_{c.b}", Asset(t), s_Flat);
            s_PlainSurfaces[key] = s;
            return s;
        }

        private struct Pose { public float3 pos; public quaternion rot; }

        /// <summary>Each bone's own place in a frame; bones the animation leaves out keep the rest pose. Additive: on top of the rest pose, as the game's own model viewer (RenderPrefabRenderer) does.</summary>
        private static Pose[] Locals(CAnim.Animation an, int frame, Pose[] rest, int n)
        {
            var o = new Pose[n];
            for (int b = 0; b < n; b++) o[b] = rest != null ? rest[b] : new Pose { pos = 0, rot = quaternion.identity };
            int shapes = math.max(1, an.shapeIndices?.Length ?? 0);
            for (int slot = 0; slot < an.boneIndices.Length; slot++)
            {
                int b = an.boneIndices[slot];
                if (b < 0 || b >= n) continue;
                var e = an.DecodeElement((frame * an.boneIndices.Length + slot) * shapes);
                if (rest != null && an.type == CAnim.AnimationType.Additive)
                    o[b] = new Pose { pos = rest[b].pos + e.position, rot = math.mul(rest[b].rot, new quaternion(e.rotation)) };
                else o[b] = new Pose { pos = e.position, rot = new quaternion(e.rotation) };
            }
            return o;
        }

        /// <summary>Each bone's place in the cim's own space, its parents' places composed down the hierarchy.</summary>
        private static Pose[] Worlds(Pose[] local, int[] parents)
        {
            var w = new Pose[local.Length]; var done = new bool[local.Length];
            Pose Get(int b, int depth)
            {
                if (done[b]) return w[b];
                int p = parents[b];
                if (p < 0 || p >= local.Length || p == b || depth > 256) w[b] = local[b];
                else { var pw = Get(p, depth + 1); w[b] = new Pose { pos = pw.pos + math.mul(pw.rot, local[b].pos), rot = math.mul(pw.rot, local[b].rot) }; }
                done[b] = true; return w[b];
            }
            for (int b = 0; b < local.Length; b++) Get(b, 0);
            return w;
        }

        /// <summary>Drops the vertices no triangle of this part uses, so that each part holds only its own.</summary>
        private static void Compact(ref Mesh m)
        {
            var tris = m.triangles; var v = m.vertices; var nr = m.normals; var t = m.tangents; var uv = new List<Vector2>(); m.GetUVs(0, uv);
            var map = new Dictionary<int, int>(); var nv = new List<Vector3>(); var nn = new List<Vector3>(); var nt = new List<Vector4>(); var nu = new List<Vector2>();
            for (int i = 0; i < tris.Length; i++)
            {
                if (!map.TryGetValue(tris[i], out var j)) { j = nv.Count; map[tris[i]] = j; nv.Add(v[tris[i]]); nn.Add(nr[tris[i]]); nt.Add(t[tris[i]]); if (uv.Count == v.Length) nu.Add(uv[tris[i]]); }
                tris[i] = j;
            }
            var c = new Mesh { indexFormat = nv.Count > 65000 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16 };
            c.SetVertices(nv); c.SetNormals(nn); c.SetTangents(nt); if (nu.Count == nv.Count) c.SetUVs(0, nu);
            c.SetTriangles(tris, 0, true);
            UnityEngine.Object.Destroy(m);
            m = c;
        }

        /// <summary>One still prop of several meshes (the cim's parts and the sign), each with its material.</summary>
        private static StaticObjectPrefab Figure(PrefabSystem ps, string name, List<(Mesh mesh, SurfaceAsset surface)> parts)
        {
            var infos = new List<ObjectMeshInfo>();
            int i = 0;
            foreach (var (mesh, surface) in parts)
            {
                mesh.name = name.Replace("Subcontractor.", "") + "_Part" + (i++) + "_" + (s_Meshes++);
                var b = mesh.bounds;
                int vertices = mesh.vertexCount, indices = (int)mesh.GetIndexCount(0);
                float area = Area(mesh);
                var g = s_Db.AddAsset(AssetDataPath.Create("Subcontractor", mesh.name), new[] { mesh });
                g.Save();
                Unloaded(g, vertices);
                var r = PrefabBase.Create<RenderPrefab>(mesh.name + " Mesh");
                r.geometryAsset = g;
                r.surfaceAssets = new[] { surface };
                r.bounds = new Bounds3(b.min, b.max);
                r.vertexCount = vertices;
                r.indexCount = indices;
                r.meshCount = 1;
                r.surfaceArea = area;
                if (!ps.AddPrefab(r)) throw new Exception("the game did not take " + r.name);
                infos.Add(new ObjectMeshInfo { m_Mesh = r, m_Position = float3.zero, m_Rotation = quaternion.identity });
            }
            var o = PrefabBase.Create<StaticObjectPrefab>(name);
            o.m_Meshes = infos.ToArray();
            if (!ps.AddPrefab(o)) throw new Exception("the game did not take " + name);
            return o;
        }
    }
}
