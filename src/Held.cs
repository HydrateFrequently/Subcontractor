using System;
using System.Collections.Generic;
using System.Linq;
using Colossal.IO.AssetDatabase;
using Colossal.Mathematics;
using Game.Common;
using Game.Creatures;
using Game.Prefabs;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;
using CAnim = Colossal.Animations;
using Transform = Game.Objects.Transform;

namespace CityMcp
{
    /// <summary>
    /// Signs in the protesters' hands, made the way the game makes its held props (a phone, a book, a broom). Traced in the game's code:
    /// <list type="bullet">
    /// <item>A held prop is an ActivityPropPrefab: its own skinned mesh (its CharacterProperties name the prop), its own bones, and its own
    /// animations, one per body animation, made to match. AnimatedPrefabSystem registers them (AnimatedSystem.AddPropClip).</item>
    /// <item>A cim's body animation is picked by its activity (TransformFrame.m_Activity, which HumanMoveSystem takes from
    /// HumanNavigation.m_TargetActivity). A body animation whose target is the prop's mesh carries that prop's id.</item>
    /// <item>When a cim's activity changes, HumanMoveSystem asks SubObjectSystem to update its sub-objects; that picks the ActivityPropPrefab
    /// whose prop id matches the body animation, among the variants of the human's prop placeholder (SpawnableObject), and puts it on the
    /// cim (Relative). RelativeObjectSystem then plays the prop's animation of the same activity and state, in step with the body.</item>
    /// </list>
    /// So the sign is an ActivityPropPrefab copied from the game's phone (Cell_Phone01: one bone, standing, a raised hand), with our
    /// sign as its mesh. The pose is the game's selfie animation held still at the frame where the phone is highest; the sign's handle
    /// sits exactly where the game's phone is in that frame (read from the game's own animation data). Both are given an activity of
    /// their own (31; the game uses 1 to 29), which only this mod sets, on held protesters standing still: no other cim is touched.
    /// Nothing of it is saved: before every save the activity is taken off and the held signs are removed (the game's own
    /// SubObjectReferencesSystem then drops them from the cim), and a check in the save itself logs PASS or FAIL.
    /// If any startup check fails, or the first protesters show no sign in the game, the standing signs are used instead.
    /// </summary>
    public static partial class Signs
    {
        public const byte HoldActivity = 31;
        private const string PropName = "Subcontractor_ProtestSign";
        private const string SourceProp = "Cell_Phone01";

        /// <summary>True while the held signs are in use: made at startup and not given up at run time.</summary>
        public static bool HeldWorks => s_HeldOk && !s_HeldFailed;
        private static bool s_HeldOk, s_HeldFailed;
        private static readonly List<ActivityPropPrefab> s_HeldProps = new List<ActivityPropPrefab>();
        /// <summary>The cims in the sign pose: when it was given (simulation frame).</summary>
        private static readonly Dictionary<Entity, uint> s_Posed = new Dictionary<Entity, uint>();
        private static readonly List<Entity> s_PoseChecking = new List<Entity>();
        private static readonly Dictionary<Entity, bool> s_StyleHas = new Dictionary<Entity, bool>();
        private static int s_PoseChecked, s_PoseFails, s_HeldFrame;
        private static bool s_HeldWasSaving;

        // Where the handle is held: the hand. The sign in the bone's own space: y up, the board facing +z (the protester's front).
        private const float HeldPoleBottom = -0.12f, HeldPoleLength = 0.80f, HeldBoardW = 0.50f, HeldBoardH = 0.36f;

        private struct Grip { public int frame, frames, frameRate; public float3 at; public CAnim.AnimationType type; public CAnim.AnimationLayer layer; public int[] shapes; public ActivityPropPrefab.AnimationInfo info; }

        /// <summary>At startup, after the standing signs: makes the held signs, or logs why not (then the standing signs are used).</summary>
        private static void MakeHeld(PrefabSystem ps)
        {
            var log = new List<string>();
            try
            {
                var all = Office.AllPrefabs(ps);
                var src = all.OfType<ActivityPropPrefab>().FirstOrDefault(p => p.name == SourceProp) ?? throw new Exception($"the game has no {SourceProp}");
                var phone = (src.m_Meshes ?? new ObjectMeshInfo[0]).Select(m => m.m_Mesh).OfType<RenderPrefab>().FirstOrDefault(r => r.TryGet<CharacterProperties>(out _))
                    ?? throw new Exception($"{SourceProp} has no prop mesh");
                if (src.m_BoneCount != 1) throw new Exception($"{SourceProp} has {src.m_BoneCount} bones, not 1");
                var placeholders = src.GetComponent<SpawnableObject>()?.m_Placeholders;
                if (placeholders == null || placeholders.Length == 0) throw new Exception($"{SourceProp} belongs to no placeholder of the cims");
                log.Add($"PASS source {SourceProp}: 1 bone, mesh {phone.name}, placeholders {string.Join(",", placeholders.Select(p => p?.name))}");

                // The phone's rest pose: the bind pose of its mesh.
                int restIdx = Array.FindIndex(src.m_Animations, a => a != null && a.type == CAnim.AnimationType.RestPose);
                if (restIdx < 0) throw new Exception($"{SourceProp} has no rest pose");
                var restClip = Load(src.GetAnimation(restIdx), "rest pose of " + SourceProp);
                var rest = Bone(restClip.m_Animation, 0, CAnim.Animation.ElementRaw.Identity);
                var centre = (phone.bounds.min + phone.bounds.max) * 0.5f;
                bool restPlain = math.length(rest.position) < 0.01f && math.abs(rest.rotation.w) > 0.999f;
                log.Add($"PASS phone rest pose: at {rest.position}, rotation {rest.rotation} ({(restPlain ? "the origin, so the hand's place below needs no assumption" : "NOT the origin: the hand's place assumes the game skins from the rest pose")}); phone mesh centre {centre}");

                // Per gender: the frame of the selfie where the phone is highest, and where it is then.
                var grips = new Dictionary<GenderMask, Grip>();
                for (int i = 0; i < src.m_Animations.Length; i++)
                {
                    var a = src.m_Animations[i];
                    if (a == null || a.activity != ActivityType.Selfies || (a.gender != GenderMask.Male && a.gender != GenderMask.Female)) continue;
                    var clip = Load(src.GetAnimation(i), $"{a.name} ({a.gender})");
                    var an = clip.m_Animation;
                    int best = -1; float3 bestAt = default; var path = new List<string>();
                    for (int f = 0; f < an.frameCount; f++)
                    {
                        var b = Bone(an, f, rest);
                        // The mesh's centre, from its rest pose to this frame (skinning: frame transform times inverse rest transform).
                        var at = b.position + math.mul(new quaternion(b.rotation), math.mul(math.inverse(new quaternion(rest.rotation)), centre - rest.position));
                        if (f % math.max(1, an.frameCount / 8) == 0) path.Add($"{f}: {at.x:0.00},{at.y:0.00},{at.z:0.00}");
                        if (best < 0 || at.y > bestAt.y) { best = f; bestAt = at; }
                    }
                    bool plausible = bestAt.y > 1.3f && bestAt.y < 2.3f && math.length(bestAt.xz) < 0.9f;
                    log.Add($"{(plausible ? "PASS" : "FAIL")} {a.gender} hand: highest at frame {best} of {an.frameCount}, at {bestAt.x:0.00}, {bestAt.y:0.00}, {bestAt.z:0.00} m (x right, y up, z ahead); path {string.Join("; ", path)}");
                    if (!plausible) throw new Exception($"the {a.gender} hand is not where a raised hand would be");
                    grips[a.gender] = new Grip { frame = best, frames = an.frameCount, frameRate = a.frameRate, at = bestAt, type = an.type, layer = an.layer, shapes = an.shapeIndices ?? new int[0], info = a };
                }
                if (!grips.ContainsKey(GenderMask.Male) || !grips.ContainsKey(GenderMask.Female)) throw new Exception("the phone has no selfie for both men and women");

                // The prop's own animations: its rest pose (one bone, at the origin) and, per gender, the hand's place, held still.
                var restInfo = (ActivityPropPrefab.AnimationInfo)Copy(src.m_Animations[restIdx]);
                var restAn = restClip.m_Animation;
                restInfo.name = "Subcontractor_SignRest";
                restInfo.animationAsset = AnimAsset(restInfo.name, PropClip(restInfo.name, CAnim.AnimationType.RestPose, restAn.layer, restAn.shapeIndices ?? new int[0], restAn.frameRate, 1, float3.zero));
                restInfo.frameCount = 1; restInfo.rootMotion = null; restInfo.rootMotionBone = -1;
                var infos = new List<ActivityPropPrefab.AnimationInfo> { restInfo };
                foreach (var kv in grips)
                {
                    var g = kv.Value;
                    var info = (ActivityPropPrefab.AnimationInfo)Copy(g.info);
                    info.name = "Subcontractor_SignHeld_" + kv.Key;
                    info.animationAsset = AnimAsset(info.name, PropClip(info.name, g.type, g.layer, g.shapes, g.frameRate, 2, g.at));
                    info.frameCount = 2; info.rootMotion = null; info.rootMotionBone = -1;
                    info.activity = (ActivityType)HoldActivity; info.state = AnimationType.Idle; info.conditions = 0; info.playback = AnimationPlayback.RandomLoop;
                    info.gender = kv.Key;
                    infos.Add(info);
                }
                log.Add($"PASS prop animations written and read back: rest pose, held for {string.Join(", ", grips.Keys)}");

                // The body: the game's selfie held still at the same frame, for each style of cim that has the selfie.
                var bodies = new List<(CharacterStyle style, CharacterStyle.AnimationInfo info)>();
                foreach (var style in all.OfType<CharacterStyle>())
                {
                    if (style.m_Animations == null || !grips.TryGetValue(style.m_Gender, out var g)) continue;
                    int bi = Array.FindIndex(style.m_Animations, x => x != null && x.target == phone && x.activity == ActivityType.Selfies && x.layer == CAnim.AnimationLayer.BodyLayer);
                    if (bi < 0) continue;
                    if (style.m_Animations.Any(x => x != null && x.activity == (ActivityType)HoldActivity)) throw new Exception($"{style.name} already has an animation of activity {HoldActivity}");
                    var src2 = style.m_Animations[bi];
                    var body = Load(style.GetAnimation(bi), $"{src2.name} of {style.name}");
                    var an = body.m_Animation;
                    int frame = an.frameCount == g.frames ? g.frame : (int)math.round(g.frame * (an.frameCount - 1f) / math.max(1, g.frames - 1));
                    int per = an.boneIndices.Length * math.max(1, an.shapeIndices?.Length ?? 0);
                    if (an.elements == null || an.elements.Length != per * an.frameCount) throw new Exception($"{src2.name} of {style.name}: {an.elements?.Length} elements, not {per} x {an.frameCount}");
                    var still = new CAnim.Animation.Element[per * 2];
                    Array.Copy(an.elements, frame * per, still, 0, per);
                    Array.Copy(an.elements, frame * per, still, per, per);
                    an.elements = still; an.frameCount = 2; an.name = "Subcontractor_HoldSign_" + style.name.Replace(" ", "");
                    var info = (CharacterStyle.AnimationInfo)Copy(src2);
                    info.name = an.name;
                    info.animationAsset = AnimAsset(an.name, new CAnim.AnimationClip { m_BoneHierarchy = body.m_BoneHierarchy, m_Animation = an });
                    info.frameCount = 2; info.rootMotion = null; info.rootMotionBone = -1;
                    info.activity = (ActivityType)HoldActivity; info.state = AnimationType.Idle; info.conditions = 0; info.playback = AnimationPlayback.RandomLoop;
                    bodies.Add((style, info));
                    log.Add($"PASS body {style.name} ({style.m_Gender}): {src2.name} held at frame {frame} of {body.m_Animation.frameCount}, {per} bone values");
                }
                if (bodies.Count == 0) throw new Exception("no style of cim has the selfie");

                // The sign meshes, skinned to the prop's one bone the way the game's phone is (its vertex formats), one per design.
                var meshes = phone.ObtainMeshes();
                VertexAttributeDescriptor? weight = null, index = null;
                try
                {
                    var m0 = meshes?.FirstOrDefault(m => m != null) ?? throw new Exception("the phone's mesh could not be read");
                    foreach (var d in m0.GetVertexAttributes())
                    {
                        if (d.attribute == VertexAttribute.BlendWeight) weight = d;
                        if (d.attribute == VertexAttribute.BlendIndices) index = d;
                    }
                }
                finally { phone.ReleaseMeshes(); }
                if (index == null) throw new Exception("the phone's mesh has no bone indices");
                log.Add($"PASS phone skin: indices {index.Value.format} x{index.Value.dimension}, weights {(weight == null ? "none" : $"{weight.Value.format} x{weight.Value.dimension}")}");
                var phoneSurface = phone.GetSurfaceAsset(0) ?? throw new Exception("the phone has no material");
                phoneSurface.LoadProperties(false);
                RenderPrefab first = null;
                var made = new List<(RenderPrefab r, ActivityPropPrefab p)>();
                foreach (var (name, colour) in s_Colours)
                {
                    var surface = Surface(name + "_Held", colour, s_Normal, phoneSurface);
                    var mesh = Skin(SignMesh(0f, 0f, HeldPoleBottom, HeldPoleLength, HeldBoardW, HeldBoardH), weight, index.Value);
                    mesh.name = name + "_HeldMesh";
                    var b = mesh.bounds;
                    int vertices = mesh.vertexCount, indices = (int)mesh.GetIndexCount(0);
                    float area = Area(mesh);
                    var geo = s_Db.AddAsset(AssetDataPath.Create("Subcontractor", mesh.name), new[] { mesh });
                    geo.Save();
                    Unloaded(geo, vertices);
                    SkinReadBack(geo, index.Value);
                    var r = PrefabBase.Create<RenderPrefab>("Subcontractor." + name + "Held Mesh");
                    r.geometryAsset = geo; r.surfaceAssets = new[] { surface };
                    r.bounds = new Bounds3(b.min, b.max); r.vertexCount = vertices; r.indexCount = indices; r.meshCount = 1; r.surfaceArea = area;
                    r.AddComponent<CharacterProperties>().m_AnimatedPropName = PropName;
                    var p = (ActivityPropPrefab)src.Clone("Subcontractor." + name + "Held");
                    p.m_BoneCount = 1;
                    p.m_Meshes = new[] { new ObjectMeshInfo { m_Mesh = r, m_Position = float3.zero, m_Rotation = quaternion.identity } };
                    p.m_Animations = infos.ToArray();
                    if (p.GetComponent<SpawnableObject>()?.m_Placeholders?.Length != placeholders.Length) throw new Exception("the copy lost the phone's placeholders");
                    made.Add((r, p));
                    first = first ?? r;
                }
                log.Add($"PASS {made.Count} held sign meshes written, read back skinned to one bone ({Tris(SignMesh(0f, 0f, HeldPoleBottom, HeldPoleLength, HeldBoardW, HeldBoardH))} triangles each)");

                // Only now the game is told: the props, then the body animations that point at them.
                foreach (var (r, p) in made)
                {
                    if (!ps.AddPrefab(r) || !ps.AddPrefab(p)) throw new Exception("the game did not take " + p.name);
                    s_HeldProps.Add(p);
                }
                foreach (var (style, info) in bodies)
                {
                    info.target = first;
                    style.m_Animations = style.m_Animations.Concat(new[] { info }).ToArray();
                    ps.UpdatePrefab(style);
                }
                s_HeldOk = true;
                log.Add($"PASS {made.Count} held sign props added, {bodies.Count} styles of cim given the pose ({string.Join(", ", bodies.Select(x => x.style.name))})");
                Mod.log.Info("Held signs, startup check: all PASS, so protesters hold their signs:\n  " + string.Join("\n  ", log));
            }
            catch (Exception e)
            {
                s_HeldOk = false;
                Mod.log.Warn("Held signs, startup check: FAIL, so protesters get the standing signs instead: " + e.Message + "\n  " + string.Join("\n  ", log));
            }
        }

        private static object Copy(object o) => typeof(object).GetMethod("MemberwiseClone", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).Invoke(o, null);

        /// <summary>Reads one of the game's animations from its file, and lets it go again (the game reads it itself when it plays it).</summary>
        private static CAnim.AnimationClip Load(AnimationAsset a, string what)
        {
            if (a == null) throw new Exception(what + ": no animation asset");
            bool had = a.state != LoadState.NotLoaded;
            var c = a.Load();
            if (!had) a.Unload();
            if (c == null || c.m_Animation.elements == null || c.m_BoneHierarchy == null) throw new Exception(what + ": could not be read");
            return c;
        }

        /// <summary>The first bone's own transform in a frame (the rest pose when the animation leaves the bone out).</summary>
        private static CAnim.Animation.ElementRaw Bone(CAnim.Animation an, int frame, CAnim.Animation.ElementRaw otherwise)
        {
            int slot = Array.IndexOf(an.boneIndices, 0);
            if (slot < 0) return otherwise;
            int shapes = math.max(1, an.shapeIndices?.Length ?? 0);
            return an.DecodeElement((frame * an.boneIndices.Length + slot) * shapes);
        }

        /// <summary>A one-bone animation that holds the bone at a place, facing ahead, upright.</summary>
        private static CAnim.AnimationClip PropClip(string name, CAnim.AnimationType type, CAnim.AnimationLayer layer, int[] shapes, int frameRate, int frames, float3 at)
        {
            var an = new CAnim.Animation
            {
                name = name, type = type, layer = layer, shapeIndices = shapes, boneIndices = new[] { 0 }, frameCount = frames, frameRate = math.max(1, frameRate),
                positionMin = at - 0.5f, positionRange = new float3(1f)
            };
            var raw = new CAnim.Animation.ElementRaw { position = at, rotation = new float4(0, 0, 0, 1) };
            an.elements = Enumerable.Range(0, frames * math.max(1, shapes.Length)).Select(_ => CAnim.AnimationEncoding.EncodeElement(raw, an.positionMin, an.positionRange)).ToArray();
            var back = an.DecodeElement(0);
            if (math.distance(back.position, at) > 0.002f || math.abs(back.rotation.w) < 0.999f) throw new Exception($"{name}: stored as {back.position} {back.rotation}, not {at}");
            return new CAnim.AnimationClip { m_BoneHierarchy = new[] { -1 }, m_Animation = an };
        }

        /// <summary>Writes an animation as the game's own asset file, and reads it back once the way the game does.</summary>
        private static AnimationAsset AnimAsset(string name, CAnim.AnimationClip clip)
        {
            int n = clip.m_Animation.elements.Length, frames = clip.m_Animation.frameCount;
            var a = s_Db.AddAsset<AnimationAsset, CAnim.AnimationClip>(AssetDataPath.Create("Subcontractor", name), clip);
            a.Save(true);
            a.Unload();
            var back = a.Load();
            try
            {
                if (back == null || back.m_Animation.elements == null || back.m_Animation.elements.Length != n || back.m_Animation.frameCount != frames || back.m_BoneHierarchy.Length != clip.m_BoneHierarchy.Length)
                    throw new Exception($"{name}: read back it is not what was written");
            }
            finally { a.Unload(); }
            return a;
        }

        private static int Size(VertexAttributeFormat f)
        {
            switch (f)
            {
                case VertexAttributeFormat.Float32: case VertexAttributeFormat.UInt32: case VertexAttributeFormat.SInt32: return 4;
                case VertexAttributeFormat.Float16: case VertexAttributeFormat.UNorm16: case VertexAttributeFormat.SNorm16: case VertexAttributeFormat.UInt16: case VertexAttributeFormat.SInt16: return 2;
                default: return 1;
            }
        }

        /// <summary>The value 1 in a vertex format, for a full weight on the first bone.</summary>
        private static byte[] One(VertexAttributeFormat f)
        {
            switch (f)
            {
                case VertexAttributeFormat.Float32: return BitConverter.GetBytes(1f);
                case VertexAttributeFormat.Float16: return new byte[] { 0x00, 0x3C };
                case VertexAttributeFormat.UNorm8: return new byte[] { 255 };
                case VertexAttributeFormat.UNorm16: return new byte[] { 255, 255 };
                default: throw new Exception("bone weights in a format not known here: " + f);
            }
        }

        /// <summary>The same mesh with every vertex on bone 0 with full weight, its bone data in the phone's formats.</summary>
        private static Mesh Skin(Mesh m, VertexAttributeDescriptor? weight, VertexAttributeDescriptor index)
        {
            var v = m.vertices; var n = m.normals; var t = m.tangents; var uv = m.uv; var tris = m.triangles;
            int count = v.Length;
            var desc = new List<VertexAttributeDescriptor>
            {
                new VertexAttributeDescriptor(VertexAttribute.Position, VertexAttributeFormat.Float32, 3, 0),
                new VertexAttributeDescriptor(VertexAttribute.Normal, VertexAttributeFormat.Float32, 3, 0),
                new VertexAttributeDescriptor(VertexAttribute.Tangent, VertexAttributeFormat.Float32, 4, 0),
                new VertexAttributeDescriptor(VertexAttribute.TexCoord0, VertexAttributeFormat.Float32, 2, 0),
            };
            if (weight != null) desc.Add(new VertexAttributeDescriptor(VertexAttribute.BlendWeight, weight.Value.format, weight.Value.dimension, 1));
            desc.Add(new VertexAttributeDescriptor(VertexAttribute.BlendIndices, index.format, index.dimension, 2));
            var s = new Mesh { name = m.name };
            s.SetVertexBufferParams(count, desc.ToArray());
            var f = new float[count * 12];
            for (int i = 0; i < count; i++)
            {
                int k = i * 12;
                f[k] = v[i].x; f[k + 1] = v[i].y; f[k + 2] = v[i].z;
                f[k + 3] = n[i].x; f[k + 4] = n[i].y; f[k + 5] = n[i].z;
                f[k + 6] = t[i].x; f[k + 7] = t[i].y; f[k + 8] = t[i].z; f[k + 9] = t[i].w;
                f[k + 10] = uv[i].x; f[k + 11] = uv[i].y;
            }
            s.SetVertexBufferData(f, 0, 0, f.Length, 0);
            if (weight != null)
            {
                int size = Size(weight.Value.format) * weight.Value.dimension;
                var one = One(weight.Value.format);
                var w = new byte[count * size];
                for (int i = 0; i < count; i++) Array.Copy(one, 0, w, i * size, one.Length);
                s.SetVertexBufferData(w, 0, 0, w.Length, 1);
            }
            s.SetVertexBufferData(new byte[count * Size(index.format) * index.dimension], 0, 0, count * Size(index.format) * index.dimension, 2); // all bone 0
            s.SetIndexBufferParams(tris.Length, IndexFormat.UInt16);
            s.SetIndexBufferData(tris.Select(x => (ushort)x).ToArray(), 0, 0, tris.Length);
            s.subMeshCount = 1;
            s.SetSubMesh(0, new SubMeshDescriptor(0, tris.Length));
            s.bounds = m.bounds;
            UnityEngine.Object.Destroy(m);
            return s;
        }

        /// <summary>Reads a written sign mesh back the way the game does and checks its skin: every vertex on bone 0, in the phone's format.</summary>
        private static void SkinReadBack(GeometryAsset g, VertexAttributeDescriptor index)
        {
            var back = g.ObtainMeshes();
            try
            {
                var m = back?.FirstOrDefault() ?? throw new Exception($"{g.name}: not read back");
                if (!m.HasVertexAttribute(VertexAttribute.BlendIndices) || m.GetVertexAttributeFormat(VertexAttribute.BlendIndices) != index.format)
                    throw new Exception($"{g.name}: read back without bone indices in {index.format}");
                if (m.isReadable && m.HasVertexAttribute(VertexAttribute.BlendWeight) && m.boneWeights.Any(w => w.boneIndex0 != 0 || w.weight0 < 0.99f)) throw new Exception($"{g.name}: read back not all on bone 0");
            }
            finally { g.ReleaseMeshes(); }
            if (g.data.meshCount != 0 || g.data.meshInfos.IsCreated || g.loading.m_HeaderLoaded || g.loading.m_AsyncLoadingStarted)
                throw new Exception($"{g.name}: its data stayed in memory after the check");
        }

        // ---------- at run time ----------

        private static HashSet<Entity> HeldPrefabEntities()
        {
            var ps = City.Sys<PrefabSystem>();
            var set = new HashSet<Entity>();
            foreach (var p in s_HeldProps) if (ps.TryGetEntity(p, out var e)) set.Add(e);
            return set;
        }

        private static void ForgetHeld() { s_Posed.Clear(); s_PoseChecking.Clear(); s_StyleHas.Clear(); }

        /// <summary>Whether the cim's style of animations has the sign pose (only the styles with the game's selfie do).</summary>
        private static bool HasPose(EntityManager em, Entity cim)
        {
            var prefab = em.GetComponentData<PrefabRef>(cim).m_Prefab;
            if (!em.HasBuffer<CharacterElement>(prefab)) return false;
            var chars = em.GetBuffer<CharacterElement>(prefab, true);
            int group = em.HasBuffer<Game.Rendering.MeshGroup>(cim) && em.GetBuffer<Game.Rendering.MeshGroup>(cim, true).Length > 0 ? em.GetBuffer<Game.Rendering.MeshGroup>(cim, true)[0].m_SubMeshGroup : 0;
            if (group < 0 || group >= chars.Length) return false;
            var style = chars[group].m_Style;
            if (s_StyleHas.TryGetValue(style, out var has)) return has;
            has = em.HasBuffer<Game.Prefabs.AnimationClip>(style) && Enumerable.Range(0, em.GetBuffer<Game.Prefabs.AnimationClip>(style, true).Length).Any(i => em.GetBuffer<Game.Prefabs.AnimationClip>(style, true)[i].m_Activity == (ActivityType)HoldActivity);
            s_StyleHas[style] = has;
            return has;
        }

        /// <summary>SignSystem, Modification1, every frame: the held protesters who stand still get the sign pose; others lose it; before a save, all do.</summary>
        private static void ApplyHeld(EntityManager em, bool saving)
        {
            if (saving)
            {
                if (!s_HeldWasSaving)
                {
                    var props = HeldPrefabEntities();
                    int cims = 0, removed = 0;
                    foreach (var cim in s_Posed.Keys) { cims++; removed += Unpose(em, cim, true, props); }
                    if (cims > 0) Mod.log.Info($"Held signs: a save is coming, so {cims} protesters left the sign pose and {removed} held signs were removed first; they come back after it");
                    s_Posed.Clear(); s_PoseChecking.Clear();
                }
                s_HeldWasSaving = true;
                return;
            }
            s_HeldWasSaving = false;
            if (++s_HeldFrame % 8 != 0) return;
            uint frame = City.Sys<Game.Simulation.SimulationSystem>().frameIndex;
            var wanted = new HashSet<Entity>(s_Want.Values);
            HashSet<Entity> heldProps = null;
            foreach (var cim in s_Posed.Keys.ToList())
                if (!wanted.Contains(cim)) { Unpose(em, cim, false, heldProps ?? (heldProps = HeldPrefabEntities())); s_Posed.Remove(cim); }
            foreach (var cim in wanted)
            {
                if (!em.Exists(cim) || !em.HasComponent<HumanNavigation>(cim) || !em.HasComponent<HumanCurrentLane>(cim)) continue;
                var nav = em.GetComponentData<HumanNavigation>(cim);
                if (nav.m_TargetActivity == HoldActivity || nav.m_TargetActivity != 0) continue;
                // Standing where it was going: the end of its path, in the protest area.
                if ((em.GetComponentData<HumanCurrentLane>(cim).m_Flags & CreatureLaneFlags.EndReached) == 0) continue;
                if (!HasPose(em, cim)) continue;
                nav.m_TargetActivity = HoldActivity;
                if (s_Site.TryGetValue(cim, out var site) && em.Exists(site) && em.HasComponent<Transform>(site))
                {
                    var ahead = math.mul(em.GetComponentData<Transform>(site).m_Rotation, new float3(0, 0, 1));
                    nav.m_TargetDirection = math.normalizesafe(ahead.xz); // away from the building, to the street
                }
                em.SetComponentData(cim, nav);
                if (!s_Posed.ContainsKey(cim))
                {
                    s_Posed[cim] = frame;
                    if (s_PoseChecked + s_PoseChecking.Count < 3) s_PoseChecking.Add(cim);
                }
            }
            CheckHeld(em, frame);
        }

        /// <summary>Takes a cim out of the sign pose. Before a save also everything the save would hold of it: its frames and its held sign.</summary>
        private static int Unpose(EntityManager em, Entity cim, bool forSave, HashSet<Entity> props)
        {
            if (!em.Exists(cim)) return 0;
            int removed = 0;
            if (em.HasComponent<HumanNavigation>(cim))
            {
                var nav = em.GetComponentData<HumanNavigation>(cim);
                bool change = false;
                if (nav.m_TargetActivity == HoldActivity) { nav.m_TargetActivity = 0; change = true; }
                if (forSave && nav.m_LastActivity == HoldActivity) { nav.m_LastActivity = 0; change = true; }
                if (change) em.SetComponentData(cim, nav);
            }
            if (!forSave) return 0; // otherwise the game takes the sign away itself when the activity ends
            if (em.HasBuffer<Game.Objects.TransformFrame>(cim))
            {
                var frames = em.GetBuffer<Game.Objects.TransformFrame>(cim);
                for (int i = 0; i < frames.Length; i++) if (frames[i].m_Activity == HoldActivity) { var f = frames[i]; f.m_Activity = 0; frames[i] = f; }
            }
            if (em.HasBuffer<Game.Objects.SubObject>(cim))
            {
                var subs = em.GetBuffer<Game.Objects.SubObject>(cim, true);
                var ours = new List<Entity>();
                for (int i = 0; i < subs.Length; i++)
                {
                    var s = subs[i].m_SubObject;
                    if (em.Exists(s) && em.HasComponent<PrefabRef>(s) && props.Contains(em.GetComponentData<PrefabRef>(s).m_Prefab) && !em.HasComponent<Deleted>(s)) ours.Add(s);
                }
                foreach (var s in ours) { em.AddComponent<Deleted>(s); removed++; }
            }
            return removed;
        }

        /// <summary>
        /// The first three protesters in the pose, about 4 seconds of game time later: PASS when the game gave them the pose (their frames),
        /// the held sign (a sub-object of ours) and, when near the camera, the sign's own animation. Two FAILs: the standing signs are used.
        /// </summary>
        private static void CheckHeld(EntityManager em, uint frame)
        {
            for (int i = s_PoseChecking.Count - 1; i >= 0; i--)
            {
                var cim = s_PoseChecking[i];
                if (!em.Exists(cim) || !s_Posed.TryGetValue(cim, out var since)) { s_PoseChecking.RemoveAt(i); Mod.log.Info("Held signs check: a protester left before it was checked"); continue; }
                if (frame - since < 256) continue;
                s_PoseChecking.RemoveAt(i);
                s_PoseChecked++;
                var nav = em.GetComponentData<HumanNavigation>(cim);
                bool pose = nav.m_TargetActivity == HoldActivity;
                bool frames = false;
                if (em.HasBuffer<Game.Objects.TransformFrame>(cim)) { var b = em.GetBuffer<Game.Objects.TransformFrame>(cim, true); for (int k = 0; k < b.Length; k++) frames |= b[k].m_Activity == HoldActivity; }
                var props = HeldPrefabEntities();
                Entity sign = Entity.Null;
                if (em.HasBuffer<Game.Objects.SubObject>(cim))
                {
                    var subs = em.GetBuffer<Game.Objects.SubObject>(cim, true);
                    for (int k = 0; k < subs.Length; k++) { var s = subs[k].m_SubObject; if (em.Exists(s) && em.HasComponent<PrefabRef>(s) && props.Contains(em.GetComponentData<PrefabRef>(s).m_Prefab)) sign = s; }
                }
                string anim = "no sign";
                int culling = -1;
                if (sign != Entity.Null)
                {
                    culling = em.HasComponent<Game.Rendering.CullingInfo>(sign) ? em.GetComponentData<Game.Rendering.CullingInfo>(sign).m_CullingIndex : -1;
                    anim = "not animated yet (not near the camera)";
                    if (em.HasBuffer<Game.Rendering.Animated>(sign) && em.GetBuffer<Game.Rendering.Animated>(sign, true).Length > 0)
                    {
                        int ci = em.GetBuffer<Game.Rendering.Animated>(sign, true)[0].m_ClipIndexBody0;
                        var pe = em.GetComponentData<PrefabRef>(sign).m_Prefab;
                        if (ci >= 0 && em.HasBuffer<Game.Prefabs.AnimationClip>(pe) && ci < em.GetBuffer<Game.Prefabs.AnimationClip>(pe, true).Length)
                        {
                            var c = em.GetBuffer<Game.Prefabs.AnimationClip>(pe, true)[ci];
                            anim = c.m_Activity == (ActivityType)HoldActivity ? "PASS, its held animation plays" : $"FAIL, it plays activity {(int)c.m_Activity}";
                        }
                    }
                }
                bool ok = pose && frames && sign != Entity.Null;
                var lane = em.GetComponentData<HumanCurrentLane>(cim).m_Flags;
                Mod.log.Info($"Held signs check {s_PoseChecked}: {(ok ? "PASS" : "FAIL")}: pose given {(pose ? "yes" : "NO")}, the game plays it {(frames ? "yes" : "NO")}, " +
                    $"sign in hand {(sign != Entity.Null ? "yes" : "NO")}, sign animation: {anim}, culling index {culling}{(culling == 0 ? " (not drawn now: far from the camera)" : "")}, lane {lane}");
                if (!ok && ++s_PoseFails >= 2) GiveUpHeld(em, "two of the first protesters got no sign in hand");
            }
        }

        private static void GiveUpHeld(EntityManager em, string why)
        {
            if (s_HeldFailed) return;
            s_HeldFailed = true;
            var props = HeldPrefabEntities();
            foreach (var cim in s_Posed.Keys) Unpose(em, cim, false, props);
            s_Posed.Clear(); s_PoseChecking.Clear();
            Mod.log.Warn($"Held signs: FAIL at run time ({why}), so from now on protesters get the standing signs instead");
        }

        private static EntityQuery s_SaveHumans, s_SaveProps;
        private static World s_SaveWorld;

        /// <summary>
        /// In the save itself (first in the Serialize phase): no held sign of ours and no cim in the sign pose may be written. Should one
        /// be there, it is taken out here, and the log says FAIL; otherwise PASS.
        /// </summary>
        public static void SaveCheck(EntityManager em)
        {
            if (!s_HeldOk) return;
            if (s_SaveWorld != em.World)
            {
                s_SaveWorld = em.World;
                s_SaveHumans = em.CreateEntityQuery(new EntityQueryDesc { All = new[] { ComponentType.ReadWrite<HumanNavigation>() }, None = new[] { ComponentType.ReadOnly<Deleted>() } });
                s_SaveProps = em.CreateEntityQuery(new EntityQueryDesc { All = new[] { ComponentType.ReadOnly<ActivityProp>(), ComponentType.ReadOnly<PrefabRef>() }, None = new[] { ComponentType.ReadOnly<Deleted>() } });
            }
            var props = HeldPrefabEntities();
            int posed = 0, signs = 0, humans = 0;
            using (var es = s_SaveHumans.ToEntityArray(Allocator.Temp))
                foreach (var e in es)
                {
                    humans++;
                    var nav = em.GetComponentData<HumanNavigation>(e);
                    bool bad = nav.m_TargetActivity == HoldActivity || nav.m_LastActivity == HoldActivity;
                    if (!bad && em.HasBuffer<Game.Objects.TransformFrame>(e)) { var b = em.GetBuffer<Game.Objects.TransformFrame>(e, true); for (int k = 0; k < b.Length; k++) bad |= b[k].m_Activity == HoldActivity; }
                    if (!bad) continue;
                    posed++;
                    Unpose(em, e, true, props);
                }
            using (var es = s_SaveProps.ToEntityArray(Allocator.Temp))
                foreach (var e in es)
                    if (props.Contains(em.GetComponentData<PrefabRef>(e).m_Prefab)) { em.AddComponent<Deleted>(e); signs++; }
            if (posed == 0 && signs == 0) Mod.log.Info($"Held signs, save check: PASS, none of {humans} cims is in the sign pose and no held sign goes into the save");
            else Mod.log.Warn($"Held signs, save check: FAIL, {posed} cims in the sign pose and {signs} held signs were still there; taken out now, before the save is written");
        }
    }
}
