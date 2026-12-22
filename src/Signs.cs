using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Colossal.IO.AssetDatabase;
using Colossal.Mathematics;
using Game.Common;
using Game.Prefabs;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using Transform = Game.Objects.Transform;

namespace CityMcp
{
    /// <summary>
    /// The mod's own 3D signs, made when the game starts from the pictures in the mod's folder (signs/, drawn by art/make_signs.py and
    /// art/make_office_signs.py): the protest signs and the Subcontracting Office's own roof boards and round sign.
    /// The game has no way to load a model at run time other than its asset database, so the meshes, textures and materials are
    /// written as the game's own asset files to a database of the mod's own (ModsData/CityMcp/assets, made anew at each start) and
    /// the game draws them like its own props. The material is the one of a plain prop of the game (the log names it), with our textures.
    /// Few polygons: a protest sign is 24 triangles, a roof board 12, the round sign 48; the detail is in the textures.
    /// A protest sign stands with each held protester (Crowd.Hold), at the pole in front of them with the board over their head; it is
    /// removed when they go and before every save, so a save never holds one.
    /// </summary>
    public static partial class Signs
    {
        /// <summary>The mod's folder with the pictures; set at load. Null: no signs.</summary>
        public static string Folder;
        public static readonly List<StaticObjectPrefab> Protest = new List<StaticObjectPrefab>();
        /// <summary>The hand sign: the held sign's shape as a plain object, put on a protester at the hand (FakeCims) when the held sign is not in.</summary>
        public static readonly List<StaticObjectPrefab> Hand = new List<StaticObjectPrefab>();
        public static StaticObjectPrefab RoofBoardFor(float3 size) => Board(size, false);
        public static StaticObjectPrefab RoundSignFor(float3 size) => Board(size, true);

        private static ILocalAssetDatabase s_Db;
        private static SurfaceAsset s_Template;
        private static string s_TemplateName;
        private static readonly List<(string name, TextureAsset colour)> s_Colours = new List<(string, TextureAsset)>();
        private static TextureAsset s_Normal, s_Mask, s_Black, s_Flat, s_RoofTex, s_RoundTex;
        private static bool s_Tried, s_Ok;
        private static readonly Dictionary<string, StaticObjectPrefab> s_Boards = new Dictionary<string, StaticObjectPrefab>();

        // Where the sign is, in the protester's own space (y up, z forward): the pole stands at their right hand, a little in front,
        // from hip height up; the board is over the head, facing forward. A cim is about 1.75 m tall.
        private const float PoleX = 0.22f, PoleZ = 0.28f, PoleBottom = 0.95f, PoleLength = 1.2f, PoleR = 0.017f;
        private const float BoardW = 0.6f, BoardH = 0.45f, BoardT = 0.01f;

        /// <summary>Main thread, at Office.Install: once, before the office is made. False when the signs could not be made; the log says why.</summary>
        public static bool Make(PrefabSystem ps)
        {
            if (s_Tried) return s_Ok;
            s_Tried = true;
            try
            {
                if (Folder == null || !Directory.Exists(Folder)) { Mod.log.Warn("Signs: no folder with the pictures, so no signs"); return false; }
                if (!Template(ps)) return false;
                s_Db = Db();
                s_Normal = Texture("Normal", Path.Combine(Folder, "Normal.png"), true);
                s_Mask = Solid("Mask", new Color32(0, 0, 0, 40));     // game wiki: R metal, G coat, B blend, A gloss; so no metal, no coat, rough
                s_Black = Solid("None", new Color32(0, 0, 0, 0));
                s_Flat = Solid("Flat", new Color32(128, 128, 255, 255));
                foreach (var file in Directory.GetFiles(Folder, "ProtestSign*_BaseColor.png").OrderBy(f => f))
                {
                    string name = Path.GetFileName(file).Replace("_BaseColor.png", "");
                    var colour = Texture(name, file, false);
                    var surface = Surface(name, colour, s_Normal);
                    Protest.Add(Prop(ps, "Subcontractor." + name, ProtestMesh(), surface));
                    Hand.Add(Prop(ps, "Subcontractor." + name + "Hand", SignMesh(0f, 0f, HeldPoleBottom, HeldPoleLength, HeldBoardW, HeldBoardH), surface));
                    s_Colours.Add((name, colour));
                }
                s_RoofTex = Texture("RoofBoard", Path.Combine(Folder, "RoofBoard.png"), false);
                s_RoundTex = Texture("RoundSign", Path.Combine(Folder, "RoundSign.png"), false);
                s_Ok = Protest.Count > 0;
                if (!s_Ok) { Protest.Clear(); Hand.Clear(); }
                Mod.log.Info($"Signs: {Protest.Count} protest signs made ({Tris(ProtestMesh())} triangles each), with the material of {s_TemplateName}; assets in {s_Db.rootPath}");
                if (s_Ok) { MakeHeld(ps); FigureStandIn(ps); }
                Chirps.Make(ps);
                return s_Ok;
            }
            catch (Exception e) { Protest.Clear(); Hand.Clear(); Mod.log.Warn("Signs could not be made, so there are none, and the office keeps the game's own boards: " + e); return false; }
        }

        private static ILocalAssetDatabase Db()
        {
            string root = Path.Combine(Config.Dir, "assets");
            if (Directory.Exists(root)) Directory.Delete(root, true); // only ours, made anew each start
            Directory.CreateDirectory(root);
            var db = AssetDatabase.GetTransient(0L, root);
            AssetDatabase.global.RegisterDatabase(db).GetAwaiter().GetResult(); // so that the renderer finds our assets by their id
            return db;
        }

        /// <summary>A plain prop of the game whose material takes a colour, a normal and a mask texture: its material is the model for ours.</summary>
        private static bool Template(PrefabSystem ps)
        {
            RenderPrefab best = null;
            int bestScore = -1, looked = 0;
            foreach (var o in Office.AllPrefabs(ps).OfType<StaticObjectPrefab>())
            {
                if (looked > 3000) break; // each look reads a file header: enough to find a plain one

                if (o.m_Meshes == null || o.m_Meshes.Length != 1 || !(o.m_Meshes[0].m_Mesh is RenderPrefab r) || r.materialCount != 1) continue;
                if (r.TryGet<CharacterProperties>(out _)) continue;
                SurfaceAsset s;
                try { s = r.GetSurfaceAsset(0); } catch { continue; }
                if (s == null) continue;
                Material m;
                try { m = s.GetTemplateMaterial(); } catch { continue; }
                if (m == null || m.shader == null) continue;
                looked++;
                string shader = m.shader.name;
                if (shader.IndexOf("Decal", StringComparison.OrdinalIgnoreCase) >= 0 || shader.IndexOf("Glass", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    shader.IndexOf("Vegetation", StringComparison.OrdinalIgnoreCase) >= 0 || shader.IndexOf("Emissive", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                // Best a material that is not virtual-textured (ours cannot be), then the game's plain lit one.
                int score = (s.isVTMaterial ? 0 : 4) + (shader.IndexOf("Default", StringComparison.OrdinalIgnoreCase) >= 0 ? 2 : 0) + (shader.IndexOf("Lit", StringComparison.OrdinalIgnoreCase) >= 0 ? 1 : 0);
                if (score <= bestScore) continue;
                bestScore = score; best = r; s_Template = s; s_TemplateName = $"{o.name} (shader {shader}, VT {s.isVTMaterial})";
                if (score == 7) break;
            }
            if (s_Template == null) { Mod.log.Warn("Signs: no plain prop of the game to take the material from, so no signs"); return false; }
            s_Template.LoadProperties(false);
            Mod.log.Info($"Signs: material from {s_TemplateName}; textures {string.Join(",", s_Template.textures.Keys)}; keywords {string.Join(",", s_Template.keywords)}");
            return true;
        }

        /// <summary>
        /// A picture from the mod's folder as a texture asset of the game. Unity's PNG loader turns any texture into its ARGB order, which the
        /// game's renderer cannot make again from the file ("format 87 is not supported for Sample usage", seen 2026-12-22): so the pixels are
        /// copied into a plain RGBA texture with its mip chain first, the only kind written here.
        /// </summary>
        private static TextureAsset Texture(string name, string file, bool linear)
        {
            var loaded = new Texture2D(2, 2, TextureFormat.RGBA32, false, linear);
            if (!ImageConversion.LoadImage(loaded, File.ReadAllBytes(file), false)) throw new Exception("not a picture: " + file);
            var t = new Texture2D(loaded.width, loaded.height, TextureFormat.RGBA32, true, linear) { name = name, wrapMode = TextureWrapMode.Clamp };
            t.SetPixels32(loaded.GetPixels32());
            t.Apply(true, false);
            UnityEngine.Object.Destroy(loaded);
            return Asset(t);
        }

        private static TextureAsset Solid(string name, Color32 c)
        {
            var t = new Texture2D(4, 4, TextureFormat.RGBA32, false, true) { name = name };
            t.SetPixels32(Enumerable.Repeat(c, 16).ToArray());
            t.Apply();
            return Asset(t);
        }

        /// <summary>
        /// Writes the texture and leaves it the way the game's own are before they are drawn: on disk only. Then reads it back once the way
        /// the renderer does (TextureAsset.Load) and lets it go again, so that a fault shows here, where the sign is left out, and not in the game's renderer.
        /// </summary>
        private static TextureAsset Asset(Texture2D t)
        {
            var format = t.graphicsFormat;
            if (format != UnityEngine.Experimental.Rendering.GraphicsFormat.R8G8B8A8_SRGB && format != UnityEngine.Experimental.Rendering.GraphicsFormat.R8G8B8A8_UNorm)
                throw new Exception($"{t.name}: the texture came out as {(int)format}, not plain RGBA");
            if (!SystemInfo.IsFormatSupported(format, UnityEngine.Experimental.Rendering.FormatUsage.Sample)) throw new Exception($"{t.name}: this computer cannot draw {format}");
            int w = t.width, h = t.height;
            var a = s_Db.AddAsset("Subcontractor", t);
            a.Save();
            a.Unload(true); // our Texture2D goes with it
            var back = a.Load();
            try
            {
                if (back == null || back.width != w || back.height != h || back.graphicsFormat != format)
                    throw new Exception($"{a.name}: read back from its file it is {(back == null ? "nothing" : $"{back.width}x{back.height} {(int)back.graphicsFormat}")}, not {w}x{h} {(int)format}");
            }
            finally { a.Unload(true); }
            return a;
        }

        /// <summary>The template's material with our textures in it, not virtual-textured.</summary>
        private static SurfaceAsset Surface(string name, TextureAsset colour, TextureAsset normal, SurfaceAsset template = null)
        {
            template = template ?? s_Template;
            var s = s_Db.AddAsset<SurfaceAsset>(AssetDataPath.Create("Subcontractor", name + "_Surface"));
            s.CopyFrom(template);
            s.ClearVT();
            var tex = new Dictionary<string, TextureAsset>();
            foreach (var key in template.textures.Keys)
            {
                string k = key.ToLowerInvariant();
                tex[key] = k.Contains("basecolor") || k.Contains("albedo") || k.Contains("maintex") ? colour
                    : k.Contains("normal") ? normal
                    : k.Contains("mask") && !k.Contains("control") ? s_Mask
                    : s_Black;
            }
            if (!tex.Values.Contains(colour)) tex["_BaseColorMap"] = colour;
            s.UpdateTextures(tex);
            s.Save(0, true, false, false); // the textures are written already
            // Leave it on disk only, like the game's own, and make its material once the way the game does, as a check; then let it all go.
            s.UnloadProperties(true);
            var m = s.Load(-1, true, TextureAsset.KeepOnCPU.Dont, false);
            try
            {
                if (m == null || m.shader == null) throw new Exception($"{name}: no material came of it");
                var key = tex.First(kv => kv.Value == colour).Key;
                if (m.HasProperty(key) && m.GetTexture(key) == null) throw new Exception($"{name}: its material has no picture");
            }
            finally
            {
                s.UnloadTextures(s_Db, true);
                s.Unload(true);
                s.UnloadProperties(true);
            }
            return s;
        }

        private static int s_Meshes;

        private static StaticObjectPrefab Prop(PrefabSystem ps, string name, Mesh mesh, SurfaceAsset surface)
        {
            mesh.name = name.Replace("Subcontractor.", "") + "_Mesh" + (s_Meshes++);
            var b = mesh.bounds;
            int vertices = mesh.vertexCount, indices = (int)mesh.GetIndexCount(0);
            float area = Area(mesh);
            var g = s_Db.AddAsset(AssetDataPath.Create("Subcontractor", mesh.name), new[] { mesh });
            g.Save();
            Unloaded(g, vertices);
            var r = PrefabBase.Create<RenderPrefab>(name + " Mesh");
            r.geometryAsset = g;
            r.surfaceAssets = new[] { surface };
            r.bounds = new Bounds3(b.min, b.max);
            r.vertexCount = vertices;
            r.indexCount = indices;
            r.meshCount = 1;
            r.surfaceArea = area;
            var o = PrefabBase.Create<StaticObjectPrefab>(name);
            o.m_Meshes = new[] { new ObjectMeshInfo { m_Mesh = r, m_Position = float3.zero, m_Rotation = quaternion.identity } };
            if (!ps.AddPrefab(r) || !ps.AddPrefab(o)) throw new Exception("the game did not take " + name);
            return o;
        }

        /// <summary>
        /// Leaves a just-saved mesh the way the game's own are before they are drawn: on disk only, nothing in memory.
        /// The game's loader reads a mesh's file itself and stops with "GeometryData header should only have to be read once!" when
        /// the mesh still holds the data it was made from (it did: the game failed when the office, with our boards, was placed, 2026-12-22).
        /// So the data is let go, then the file is read back once here, the way the game reads it, and let go again. Any fault throws here,
        /// inside Make, so that the sign is left out and the game's own boards stay, rather than the game failing later.
        /// </summary>
        private static void Unloaded(GeometryAsset g, int vertices)
        {
            g.Unload(true);
            if (g.data.meshCount != 0 || g.data.meshInfos.IsCreated || g.loading.m_HeaderLoaded) throw new Exception($"{g.name}: its data stayed in memory after it was let go");
            var back = g.ObtainMeshes();
            try
            {
                if (back == null || back.Length != 1 || back[0] == null || back[0].vertexCount != vertices)
                    throw new Exception($"{g.name}: read back from its file, it is not the mesh that was written ({back?.Length} meshes, {(back != null && back.Length > 0 && back[0] != null ? back[0].vertexCount : -1)} of {vertices} vertices)");
            }
            finally { g.ReleaseMeshes(); }
            if (g.data.meshCount != 0 || g.data.meshInfos.IsCreated || g.loading.m_HeaderLoaded || g.loading.m_AsyncLoadingStarted)
                throw new Exception($"{g.name}: its data stayed in memory after the check");
        }

        /// <summary>A board or round sign of the given size (x wide, y high, z thin, or x thin), for the office: the size of the game's sign it replaces.</summary>
        private static StaticObjectPrefab Board(float3 size, bool round)
        {
            if (!s_Ok) return null;
            string key = $"{(round ? "Round" : "Roof")}{size.x:0.00}x{size.y:0.00}x{size.z:0.00}";
            if (s_Boards.TryGetValue(key, out var had)) return had;
            var ps = City.Sys<PrefabSystem>();
            var tex = round ? s_RoundTex : s_RoofTex;
            var surface = Surface("Office" + key, tex, s_Flat);
            var made = Prop(ps, "Subcontractor.Office" + key, round ? DiscMesh(size) : PlateMesh(size), surface);
            s_Boards[key] = made;
            Mod.log.Info($"Signs: office {(round ? "round sign" : "board")} {size.x:0.00} x {size.y:0.00} x {size.z:0.00} m");
            return made;
        }

        // ---------- meshes ----------

        private sealed class MeshBuilder
        {
            public readonly List<Vector3> V = new List<Vector3>();
            public readonly List<Vector3> N = new List<Vector3>();
            public readonly List<Vector2> U = new List<Vector2>();
            public readonly List<int> T = new List<int>();

            /// <summary>One triangle, wound so that its face looks along n (Unity: the face's normal is Cross(p1 - p0, p2 - p0)).</summary>
            private void Tri(int i, int j, int k, Vector3 n)
            {
                if (Vector3.Dot(Vector3.Cross(V[j] - V[i], V[k] - V[i]), n) >= 0) T.AddRange(new[] { i, j, k });
                else T.AddRange(new[] { i, k, j });
            }

            /// <summary>A quad a-b-c-d (around its edge, either way) whose face looks along n.</summary>
            public void Quad(Vector3 n, Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector2 ua, Vector2 ub, Vector2 uc, Vector2 ud)
            {
                n = n.normalized;
                int i = V.Count;
                V.AddRange(new[] { a, b, c, d });
                N.AddRange(new[] { n, n, n, n });
                U.AddRange(new[] { ua, ub, uc, ud });
                Tri(i, i + 1, i + 2, n);
                Tri(i, i + 2, i + 3, n);
            }

            /// <summary>A flat fan from the centre to a ring, looking along n.</summary>
            public void Fan(Vector3 n, Vector3 centre, Vector3[] ring, Vector2 uc, Vector2[] uring)
            {
                n = n.normalized;
                int c = V.Count;
                V.Add(centre); N.Add(n); U.Add(uc);
                for (int k = 0; k < ring.Length; k++) { V.Add(ring[k]); N.Add(n); U.Add(uring[k]); }
                for (int k = 0; k < ring.Length; k++) Tri(c, c + 1 + k, c + 1 + (k + 1) % ring.Length, n);
            }

            public Mesh Build()
            {
                var m = new Mesh();
                m.SetVertices(V);
                m.SetNormals(N);
                m.SetUVs(0, U);
                m.SetTriangles(T, 0);
                m.RecalculateTangents();
                m.RecalculateBounds();
                return m;
            }
        }

        /// <summary>The picket sign: a board (a box, 12 triangles) on a six-sided pole (12). UVs as art/make_signs.py lays out the texture.</summary>
        private static Mesh ProtestMesh() => SignMesh(PoleX, PoleZ, PoleBottom, PoleLength, BoardW, BoardH);

        /// <summary>A sign of this size with its pole at (poleX, poleZ) from poleBottom up, the board at the top of the pole, in front of it (+z).</summary>
        private static Mesh SignMesh(float PoleX, float PoleZ, float PoleBottom, float PoleLength, float BoardW, float BoardH)
        {
            var mb = new MeshBuilder();
            float x0 = PoleX - BoardW / 2, x1 = PoleX + BoardW / 2;
            float y1 = PoleBottom + PoleLength + 0.04f, y0 = y1 - BoardH;
            float zb = PoleZ + PoleR, zf = zb + BoardT; // the board in front of the pole
            // Seen from the front (+z, looking back at the protester), +x is on the viewer's left.
            Vector2 F(float x, float y) => new Vector2(0.5f - (x - PoleX) / BoardW, 0.5f + 0.5f * (y - y0) / BoardH);   // the slogan
            Vector2 B(float x, float y) => new Vector2(0.5f + (x - PoleX) / BoardW, 0.25f + 0.25f * (y - y0) / BoardH); // the back
            Vector2 E(float a, float b) => new Vector2(a, 0.25f + 0.02f * b);                                             // the edge
            Vector3 P(float x, float y, float z) => new Vector3(x, y, z);
            mb.Quad(Vector3.forward, P(x1, y0, zf), P(x0, y0, zf), P(x0, y1, zf), P(x1, y1, zf), F(x1, y0), F(x0, y0), F(x0, y1), F(x1, y1));
            mb.Quad(Vector3.back, P(x0, y0, zb), P(x1, y0, zb), P(x1, y1, zb), P(x0, y1, zb), B(x0, y0), B(x1, y0), B(x1, y1), B(x0, y1));
            mb.Quad(Vector3.up, P(x0, y1, zb), P(x1, y1, zb), P(x1, y1, zf), P(x0, y1, zf), E(0, 0), E(1, 0), E(1, 1), E(0, 1));
            mb.Quad(Vector3.down, P(x0, y0, zf), P(x1, y0, zf), P(x1, y0, zb), P(x0, y0, zb), E(0, 0), E(1, 0), E(1, 1), E(0, 1));
            mb.Quad(Vector3.left, P(x0, y0, zb), P(x0, y1, zb), P(x0, y1, zf), P(x0, y0, zf), E(0, 0), E(1, 0), E(1, 1), E(0, 1));
            mb.Quad(Vector3.right, P(x1, y0, zf), P(x1, y1, zf), P(x1, y1, zb), P(x1, y0, zb), E(0, 0), E(1, 0), E(1, 1), E(0, 1));
            var c = new Vector3(PoleX, PoleBottom, PoleZ);
            var up = new Vector3(0, PoleLength, 0);
            for (int k = 0; k < 6; k++) // the pole, open at both ends
            {
                float a0 = k * Mathf.PI / 3, a1 = (k + 1) * Mathf.PI / 3, am = (a0 + a1) / 2;
                Vector3 r0 = new Vector3(Mathf.Cos(a0) * PoleR, 0, Mathf.Sin(a0) * PoleR), r1 = new Vector3(Mathf.Cos(a1) * PoleR, 0, Mathf.Sin(a1) * PoleR);
                mb.Quad(new Vector3(Mathf.Cos(am), 0, Mathf.Sin(am)), c + r0, c + r1, c + r1 + up, c + r0 + up,
                    new Vector2(k / 6f, 0), new Vector2((k + 1) / 6f, 0), new Vector2((k + 1) / 6f, 0.25f), new Vector2(k / 6f, 0.25f));
            }
            return mb.Build();
        }

        /// <summary>Turns a shape made facing z into the prefab's own axes: unchanged when the sign is thin along z, a quarter turn about y when along x.</summary>
        private static Vector3 Axes(bool thinX, float a, float y, float n) => thinX ? new Vector3(n, y, -a) : new Vector3(a, y, n);

        /// <summary>A board of the given size, the picture on both big faces (each readable from its own side), 12 triangles.</summary>
        private static Mesh PlateMesh(float3 size)
        {
            var mb = new MeshBuilder();
            bool thinX = size.x < size.z;
            float w = thinX ? size.z : size.x, t = math.clamp(thinX ? size.x : size.z, 0.02f, 0.1f), h = size.y; // a board, however deep the game's sign with its stand is
            Vector3 A(float a, float y, float n) => Axes(thinX, a, y, n);
            float a0 = -w / 2, a1 = w / 2, y0 = -h / 2, y1 = h / 2, n0 = -t / 2, n1 = t / 2;
            var edge = new Vector2(0.004f, 0.5f);
            // From +n the viewer has +a on the left; from -n on the right.
            mb.Quad(A(0, 0, 1), A(a1, y0, n1), A(a0, y0, n1), A(a0, y1, n1), A(a1, y1, n1), new Vector2(0, 0), new Vector2(1, 0), new Vector2(1, 1), new Vector2(0, 1));
            mb.Quad(A(0, 0, -1), A(a0, y0, n0), A(a1, y0, n0), A(a1, y1, n0), A(a0, y1, n0), new Vector2(0, 0), new Vector2(1, 0), new Vector2(1, 1), new Vector2(0, 1));
            mb.Quad(A(0, 1, 0), A(a0, y1, n0), A(a1, y1, n0), A(a1, y1, n1), A(a0, y1, n1), edge, edge, edge, edge);
            mb.Quad(A(0, -1, 0), A(a0, y0, n1), A(a1, y0, n1), A(a1, y0, n0), A(a0, y0, n0), edge, edge, edge, edge);
            mb.Quad(A(-1, 0, 0), A(a0, y0, n0), A(a0, y1, n0), A(a0, y1, n1), A(a0, y0, n1), edge, edge, edge, edge);
            mb.Quad(A(1, 0, 0), A(a1, y0, n1), A(a1, y1, n1), A(a1, y1, n0), A(a1, y0, n0), edge, edge, edge, edge);
            return mb.Build();
        }

        /// <summary>A round sign: a disc of 12 sides, the picture on both faces, and a rim. 48 triangles.</summary>
        private static Mesh DiscMesh(float3 size)
        {
            var mb = new MeshBuilder();
            bool thinX = size.x < size.z;
            float d = math.min(thinX ? size.z : size.x, size.y), t = math.max(thinX ? size.x : size.z, 0.03f);
            const int n = 12;
            Vector3 A(float a, float y, float k) => Axes(thinX, a, y, k);
            var front = new Vector3[n]; var back = new Vector3[n]; var uf = new Vector2[n]; var ub = new Vector2[n];
            for (int i = 0; i < n; i++)
            {
                float ang = i * 2 * Mathf.PI / n, ca = Mathf.Cos(ang), sa = Mathf.Sin(ang);
                front[i] = A(ca * d / 2, sa * d / 2, t / 2);
                uf[i] = new Vector2(0.5f - 0.5f * ca, 0.5f + 0.5f * sa); // from the front, +a is on the left
                back[i] = A(ca * d / 2, sa * d / 2, -t / 2);
                ub[i] = new Vector2(0.5f + 0.5f * ca, 0.5f + 0.5f * sa);
            }
            mb.Fan(A(0, 0, 1), A(0, 0, t / 2), front, new Vector2(0.5f, 0.5f), uf);
            mb.Fan(A(0, 0, -1), A(0, 0, -t / 2), back, new Vector2(0.5f, 0.5f), ub);
            var rim = new Vector2(0.5f, 0.02f); // the navy ring of the picture
            for (int i = 0; i < n; i++)
            {
                int j = (i + 1) % n;
                float am = (i + 0.5f) * 2 * Mathf.PI / n;
                mb.Quad(A(Mathf.Cos(am), Mathf.Sin(am), 0), back[i], back[j], front[j], front[i], rim, rim, rim, rim);
            }
            return mb.Build();
        }

        private static int Tris(Mesh m) => (int)m.GetIndexCount(0) / 3;

        private static float Area(Mesh m)
        {
            var v = m.vertices; var t = m.triangles; float a = 0;
            for (int i = 0; i < t.Length; i += 3) a += Vector3.Cross(v[t[i + 1]] - v[t[i]], v[t[i + 2]] - v[t[i]]).magnitude / 2;
            return a;
        }

        // ---------- the signs at the protesters ----------
        //
        // The protest (Crowd, every 5 s in the UI phase) only says who holds a sign: Hold and Let fill s_Want. The sign objects are made,
        // moved and taken away by SignSystem, in the game's Modification1 phase, where the game's own tools make objects: the game's
        // Objects.SearchSystem (Modification5) then puts a new or Updated static object into its search tree, from which PreCullingSystem
        // picks what to draw, and the game's CleanUpSystem takes the Created and Updated marks off at the end of the frame. Made in the UI
        // phase, after Modification5, a sign lost its marks before the search tree saw it and was never drawn (seen in the game on 2026-12-22).

        private static readonly Dictionary<Entity, Entity> s_Want = new Dictionary<Entity, Entity>();
        /// <summary>For each held protester's cim, the building it protests at: it faces away from it, to the street.</summary>
        private static readonly Dictionary<Entity, Entity> s_Site = new Dictionary<Entity, Entity>();
        private static readonly Dictionary<Entity, (Entity sign, float3 at, float made)> s_At = new Dictionary<Entity, (Entity, float3, float)>();
        private static readonly List<Entity> s_Checking = new List<Entity>();
        private static int s_Shown, s_Checked;
        private static bool s_WasSaving;

        /// <summary>A held protester (the citizen, and its cim in the street) is to have a sign.</summary>
        public static void Hold(EntityManager em, Entity citizen, Entity cim, Entity site)
        {
            if (Protest.Count > 0) { s_Want[citizen] = cim; s_Site[cim] = site; }
        }

        /// <summary>The protester goes: its sign goes too, at the next frame's Modification1 phase.</summary>
        public static void Let(EntityManager em, Entity citizen) { if (s_Want.TryGetValue(citizen, out var cim)) s_Site.Remove(cim); s_Want.Remove(citizen); }

        /// <summary>A city is unloaded: its signs went with it.</summary>
        public static void Forget() { s_Want.Clear(); s_At.Clear(); s_Checking.Clear(); s_Site.Clear(); ForgetFakes(); Chirps.Forget(); s_FiguresCleared = false; }

        /// <summary>
        /// SignSystem, every frame in Modification1. While a save is about to be written (SaveGameSystem is enabled for the frame whose
        /// MainLoop writes it, after this phase) every sign is taken away, so the save holds none; they come back after it.
        /// </summary>
        public static void Apply(EntityManager em, bool saving)
        {
            if (!saving) ClearOldFigures(em);
            if (!Crowd.Citizens)
            {
                ApplyFakes(em, saving);
                // No signs for real citizens: the fake protesters have theirs.
                foreach (var kv in s_At) Remove(em, kv.Value.sign);
                s_At.Clear();
                return;
            }
            if (saving)
            {
                if (!s_WasSaving && s_At.Count > 0) Mod.log.Info($"Signs: a save is coming, so {s_At.Count} signs are taken away first; they come back after it");
                s_WasSaving = true;
                foreach (var kv in s_At) Remove(em, kv.Value.sign);
                s_At.Clear();
                return;
            }
            s_WasSaving = false;
            foreach (var c in s_At.Keys.ToList())
                if (!s_Want.TryGetValue(c, out var cim) || !em.Exists(cim) || !em.HasComponent<Transform>(cim)) { Remove(em, s_At[c].sign); s_At.Remove(c); }
            if (s_Want.Count == 0) return;
            var ps = City.Sys<PrefabSystem>();
            float now = UnityEngine.Time.realtimeSinceStartup;
            foreach (var kv in s_Want)
            {
                var (citizen, cim) = (kv.Key, kv.Value);
                if (!em.Exists(cim) || !em.HasComponent<Transform>(cim)) continue;
                var t = em.GetComponentData<Transform>(cim);
                if (s_At.TryGetValue(citizen, out var had) && em.Exists(had.sign) && !em.HasComponent<Deleted>(had.sign))
                {
                    if (math.distance(had.at, t.m_Position) < 0.3f) continue;
                    // The protester moved: the sign goes along, and Updated makes the search tree take its new place.
                    em.SetComponentData(had.sign, new Transform(t.m_Position, t.m_Rotation));
                    if (!em.HasComponent<Updated>(had.sign)) em.AddComponent<Updated>(had.sign);
                    s_At[citizen] = (had.sign, t.m_Position, had.made);
                    continue;
                }
                var prefab = Protest[(int)((uint)citizen.Index * 2654435761u % (uint)Protest.Count)];
                if (!ps.TryGetEntity(prefab, out var pe) || !em.HasComponent<ObjectData>(pe)) continue;
                var arch = em.GetComponentData<ObjectData>(pe).m_Archetype;
                if (!arch.Valid) continue;
                var e = em.CreateEntity(arch); // with Created and Updated, as the game's own GenerateObjectsSystem makes one
                em.SetComponentData(e, new PrefabRef { m_Prefab = pe });
                em.SetComponentData(e, new Transform(t.m_Position, t.m_Rotation));
                s_At[citizen] = (e, t.m_Position, now);
                if (s_Shown++ < 3)
                {
                    Mod.log.Info($"Signs: {prefab.name} made for a protester at {t.m_Position.x:0.0}, {t.m_Position.y:0.0}, {t.m_Position.z:0.0}, facing {math.degrees(math.atan2(math.mul(t.m_Rotation, new float3(0, 0, 1)).x, math.mul(t.m_Rotation, new float3(0, 0, 1)).z)):0} degrees");
                    s_Checking.Add(e);
                }
            }
            Check(em, now);
        }

        /// <summary>
        /// The first signs are checked a few seconds after they were made: PASS when the game's search tree holds the sign (what the game
        /// draws is picked from it) and it is in the game's culling list (a culling index), else FAIL with what is missing.
        /// </summary>
        private static void Check(EntityManager em, float now)
        {
            for (int i = s_Checking.Count - 1; i >= 0; i--)
            {
                var e = s_Checking[i];
                var entry = s_At.Values.FirstOrDefault(v => v.sign == e);
                if (!em.Exists(e) || em.HasComponent<Deleted>(e) || entry.sign != e) { s_Checking.RemoveAt(i); Mod.log.Info("Signs check: a sign went before it was checked (its protester left)"); continue; }
                if (now - entry.made < 3f) continue;
                s_Checking.RemoveAt(i);
                var tree = City.Sys<Game.Objects.SearchSystem>().GetStaticSearchTree(true, out var deps);
                deps.Complete();
                bool inTree = tree.TryGet(e, out var bounds);
                int culling = em.HasComponent<Game.Rendering.CullingInfo>(e) ? em.GetComponentData<Game.Rendering.CullingInfo>(e).m_CullingIndex : -1;
                bool ok = inTree && culling > 0;
                Mod.log.Info($"Signs check {++s_Checked}: {(ok ? "PASS" : "FAIL")}: in the game's search tree {(inTree ? $"yes, bounds y {bounds.m_Bounds.min.y:0.0}..{bounds.m_Bounds.max.y:0.0}" : "NO")}, " +
                    $"culling index {culling}{(culling == 0 ? " (none: not drawn, or far from the camera)" : "")}, position {em.GetComponentData<Transform>(e).m_Position}");
            }
        }

        /// <summary>
        /// Before a save, in the Serialize phase, should a sign still be there (the save came without the frame before it): it is marked
        /// Deleted, which the save leaves out, and taken out of the search tree at once, as the game's CleanUpSystem destroys it at the end of
        /// this frame before the search tree would see it.
        /// </summary>
        public static int RemoveAll(EntityManager em)
        {
            int n = 0;
            if (s_At.Count > 0)
            {
                var tree = City.Sys<Game.Objects.SearchSystem>().GetStaticSearchTree(false, out var deps);
                deps.Complete();
                foreach (var kv in s_At) { tree.TryRemove(kv.Value.sign); Remove(em, kv.Value.sign); n++; }
                Mod.log.Warn($"Signs: {n} signs were still there when the save began; taken away in the save itself");
            }
            s_At.Clear();
            return n;
        }

        private static void Remove(EntityManager em, Entity sign)
        {
            if (em.Exists(sign) && !em.HasComponent<Deleted>(sign)) em.AddComponent<Deleted>(sign);
        }
    }

    /// <summary>Makes, moves and takes away the protesters' signs where the game makes objects (see Signs).</summary>
    public partial class SignSystem : Game.GameSystemBase
    {
        private Game.Serialization.SaveGameSystem m_Save;

        protected override void OnCreate()
        {
            base.OnCreate();
            m_Save = World.GetOrCreateSystemManaged<Game.Serialization.SaveGameSystem>();
        }

        protected override void OnUpdate()
        {
            if (!MainThreadSystem.InCity) return;
            try { Signs.Apply(EntityManager, m_Save.Enabled); }
            catch (Exception e) { Mod.log.Warn("Signs: " + e.Message); }
        }
    }
}
