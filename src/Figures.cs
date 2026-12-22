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
                var partsA = new List<(Mesh mesh, SurfaceAsset surface)>();
                var partsB = new List<(Mesh mesh, SurfaceAsset surface)>();
                float3 lo = float.MaxValue, hi = float.MinValue, loR = float.MaxValue, hiR = float.MinValue;
                float nearHand = float.MaxValue; int aLeftOut = 0;
                foreach (var r in ch.m_MeshPrefabs)
                {
                    if (r == null) continue;
                    var meshes = r.ObtainMeshes();
                    try
                    {
                        if (meshes == null || meshes.Length == 0 || meshes[0] == null) throw new Exception($"{r.name}: its mesh could not be read");
                        var m = meshes[0];
                        log.Add($"INFO mesh {r.name}: {meshes.Length} meshes, {m.vertexCount} vertices, {m.subMeshCount} parts, readable {m.isReadable}, attributes {string.Join(" ", m.GetVertexAttributes().Select(d => $"{d.attribute}:{d.format}x{d.dimension}"))}, blend shapes {m.blendShapeCount}");
                        if (!m.isReadable) throw new Exception($"{r.name}: its mesh cannot be read on the CPU");
                        var v = m.vertices; var nr = m.normals; var uv = new List<Vector2>(); m.GetUVs(0, uv);
                        var per = m.GetBonesPerVertex(); var w = m.GetAllBoneWeights();
                        if (per.Length != v.Length) throw new Exception($"{r.name}: {per.Length} vertices with bone weights of {v.Length}");
                        var pv = new Vector3[v.Length]; var pn = new Vector3[v.Length];
                        int k = 0, bad = 0;
                        for (int i = 0; i < v.Length; i++)
                        {
                            float3 p = v[i], q = nr.Length == v.Length ? (float3)nr[i] : new float3(0, 1, 0), op = 0, on = 0; float tw = 0;
                            for (int j = 0; j < per[i]; j++, k++)
                            {
                                var bw = w[k];
                                if (bw.boneIndex < 0 || bw.boneIndex >= n) { bad++; continue; }
                                var rw = restWorld[bw.boneIndex]; var pw = poseWorld[bw.boneIndex];
                                var rot = math.mul(pw.rot, math.inverse(rw.rot));
                                op += bw.weight * (pw.pos + math.mul(rot, p - rw.pos));
                                on += bw.weight * math.mul(rot, q);
                                tw += bw.weight;
                            }
                            if (tw < 1e-4f) { op = p; on = q; } else { op /= tw; on = math.normalizesafe(on, q); }
                            pv[i] = op; pn[i] = on;
                            lo = math.min(lo, op); hi = math.max(hi, op); loR = math.min(loR, p); hiR = math.max(hiR, p);
                            nearHand = math.min(nearHand, math.distance(op, grip.at));
                        }
                        if (bad > 0) log.Add($"FAIL mesh {r.name}: {bad} bone indices outside the {n} bones");
                        for (int s = 0; s < m.subMeshCount && s < r.materialCount; s++)
                        {
                            var tris = m.GetTriangles(s);
                            var surface = r.GetSurfaceAsset(s);
                            var made = new Mesh { indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
                            made.SetVertices(pv); made.SetNormals(pn);
                            if (uv.Count == v.Length) made.SetUVs(0, uv);
                            made.SetTriangles(tris, 0, true);
                            made.RecalculateTangents();
                            made.RecalculateBounds();
                            Compact(ref made);
                            string sinfo = "none";
                            if (surface != null)
                            {
                                surface.LoadProperties(false);
                                Material tm = null; try { tm = surface.GetTemplateMaterial(); } catch { }
                                sinfo = $"{surface.name}: shader {tm?.shader?.name}, VT {surface.isVTMaterial}, textures {string.Join(" ", surface.textures.Select(t => $"{t.Key}={t.Value?.name}"))}, keywords {string.Join(",", surface.keywords)}";
                            }
                            log.Add($"INFO part {r.name} #{s}: {tris.Length / 3} triangles, material {sinfo}");
                            bool plainA = surface != null && !surface.isVTMaterial && !(sinfo.IndexOf("Character", StringComparison.OrdinalIgnoreCase) >= 0 || sinfo.IndexOf("Skin", StringComparison.OrdinalIgnoreCase) >= 0);
                            if (plainA) partsA.Add((made, surface));
                            else { aLeftOut++; log.Add($"INFO figure A leaves out part {r.name} #{s}: its material is virtual-textured or made for animated cims, not safe on a still prop"); }
                            partsB.Add((made, OwnSurface(r.name + "_" + s, surface, log)));
                        }
                    }
                    finally { r.ReleaseMeshes(); }
                }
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
                partsA.Add((signMesh, signSurface));
                partsB.Add((signMesh, signSurface));

                if (aLeftOut == 0) Figures.Add((Figure(ps, "Subcontractor.ProtestFigureA", partsA.Where(p => p.surface != null).ToList()), "A, the cim's own material"));
                Figures.Add((Figure(ps, "Subcontractor.ProtestFigureB", partsB.Where(p => p.surface != null).ToList()), "B, our plain material with the cim's pictures"));
                Mod.log.Info("Figures, startup: made, " + string.Join("; ", log));
            }
            catch (Exception e)
            {
                Figures.Clear();
                Mod.log.Warn($"Figures, startup: FAIL, no figures: {e.Message}. Steps: {string.Join("; ", log)}");
            }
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

        /// <summary>Our plain material (the one of our signs) with the cim's own colour and normal pictures, referred to, not copied. Null when it has none we can use.</summary>
        private static SurfaceAsset OwnSurface(string name, SurfaceAsset cim, List<string> log)
        {
            if (cim == null) return null;
            TextureAsset colour = null, normal = null;
            foreach (var kv in cim.textures)
            {
                string k = kv.Key.ToLowerInvariant();
                if (colour == null && (k.Contains("basecolor") || k.Contains("albedo") || k.Contains("maintex") || k.Contains("diffuse"))) colour = kv.Value;
                else if (normal == null && k.Contains("normal")) normal = kv.Value;
            }
            string ext = colour?.ToString() ?? "";
            if (colour == null || ext.EndsWith("Texture2DArray", StringComparison.OrdinalIgnoreCase))
            {
                log.Add($"INFO material B for {name}: no plain colour picture ({(colour == null ? "none" : ext)}), so a plain colour");
                colour = Solid(name + "_Colour", new Color32(120, 110, 100, 255));
            }
            var s = s_Db.AddAsset<SurfaceAsset>(AssetDataPath.Create("Subcontractor", name + "_FigureSurface"));
            s.CopyFrom(s_Template);
            s.ClearVT();
            var tex = new Dictionary<string, TextureAsset>();
            foreach (var key in s_Template.textures.Keys)
            {
                string k = key.ToLowerInvariant();
                tex[key] = k.Contains("basecolor") || k.Contains("albedo") || k.Contains("maintex") ? colour
                    : k.Contains("normal") ? (normal ?? s_Flat)
                    : k.Contains("mask") && !k.Contains("control") ? s_Mask
                    : s_Black;
            }
            if (!tex.Values.Contains(colour)) tex["_BaseColorMap"] = colour;
            s.UpdateTextures(tex);
            s.Save(0, true, false, false);
            s.UnloadProperties(true);
            return s;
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
