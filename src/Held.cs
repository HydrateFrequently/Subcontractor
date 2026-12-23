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
    /// <item>RelativeObjectSystem plays a held prop's own animation of the same activity and state as its owner's body, in step with it
    /// (UpdateActivityPropAnimations). It needs no placeholder: the game picks props from placeholders, but any ActivityPropPrefab entity
    /// owned by the cim (Owner, Relative) is animated this way.</item>
    /// </list>
    /// So the sign is an ActivityPropPrefab copied from the game's phone (Cell_Phone01: one bone, standing, a raised hand), with our
    /// sign as its mesh. The pose is the game's selfie animation held still at the frame where the phone is highest; the sign's handle
    /// sits exactly where the game's phone is in that frame (read from the game's own animation data). Both are given an activity of
    /// their own (31; the game uses 1 to 29), which only this mod sets, and only on its fake protesters (FakeCims): no real cim is touched.
    /// If any startup check fails, there are no fake protesters; the log says why.
    /// </summary>
    public static partial class Signs
    {
        public const byte HoldActivity = 31;
        private const string PropName = "Subcontractor_ProtestSign";
        private const string SourceProp = "Cell_Phone01";

        /// <summary>True when the held signs and the pose were made at startup.</summary>
        public static bool HeldWorks => s_HeldOk;
        private static bool s_HeldOk, s_PoseOk;
        /// <summary>Where the hand is in the pose (in the cim's own space), by gender, as the startup check measured it.</summary>
        private static readonly Dictionary<GenderMask, float3> s_Hand = new Dictionary<GenderMask, float3>();
        private static readonly List<ActivityPropPrefab> s_HeldProps = new List<ActivityPropPrefab>();

        // Where the handle is held: the hand. The sign in the bone's own space: y up, the board facing +z (the protester's front).
        private const float HeldPoleBottom = -0.12f, HeldPoleLength = 0.80f, HeldBoardW = 0.50f, HeldBoardH = 0.36f;

        private struct Grip { public int frame, frames, frameRate; public float3 at; public int[] seq; public float3[] path; public CAnim.AnimationType type; public CAnim.AnimationLayer layer; public int[] shapes; public ActivityPropPrefab.AnimationInfo info; }

        /// <summary>At startup: makes the held signs and the pose, or logs every step that failed (then there are no fake protesters).</summary>
        private static void MakeHeld(PrefabSystem ps)
        {
            var log = new List<string>();
            // A check that fails is logged and the check goes on, so that one start shows every step; nothing is given to the game then.
            var fails = new List<string>();
            void Fail(string why) { fails.Add(why); log.Add("FAIL " + why); }
            try
            {
                var all = Office.AllPrefabs(ps);
                var src = all.OfType<ActivityPropPrefab>().FirstOrDefault(p => p.name == SourceProp) ?? throw new Exception($"the game has no {SourceProp}");
                var phone = (src.m_Meshes ?? new ObjectMeshInfo[0]).Select(m => m.m_Mesh).OfType<RenderPrefab>().FirstOrDefault(r => r.TryGet<CharacterProperties>(out _))
                    ?? throw new Exception($"{SourceProp} has no prop mesh");
                if (src.m_BoneCount != 1) Fail($"{SourceProp} has {src.m_BoneCount} bones, not 1");
                // No placeholder is needed: the fake protesters' signs are put on them by this mod (FakeCims), not picked by the game.
                // The phone has a SpawnableObject with an empty placeholder list (seen in the game, 2026-12-22): that is in no placeholder.
                var srcPlaceholders = src.GetComponent<SpawnableObject>()?.m_Placeholders;
                if (srcPlaceholders != null && srcPlaceholders.Any(x => x != null)) Fail($"{SourceProp} is a variant of a placeholder now ({string.Join(",", srcPlaceholders.Where(x => x != null).Select(x => x.name))}): a copy would be given to real cims");
                else log.Add($"PASS source {SourceProp}: {src.m_BoneCount} bone(s), mesh {phone.name}, in no placeholder ({(srcPlaceholders == null ? "no SpawnableObject" : $"SpawnableObject with {srcPlaceholders.Length} placeholders")}), so no real cim is given a copy");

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
                    var ats = new float3[an.frameCount];
                    for (int f = 0; f < an.frameCount; f++)
                    {
                        var b = Bone(an, f, rest);
                        // The mesh's centre, from its rest pose to this frame (skinning: frame transform times inverse rest transform).
                        var at = b.position + math.mul(new quaternion(b.rotation), math.mul(math.inverse(new quaternion(rest.rotation)), centre - rest.position));
                        ats[f] = at;
                        if (f % math.max(1, an.frameCount / 8) == 0) path.Add($"{f}: {at.x:0.00},{at.y:0.00},{at.z:0.00}");
                        if (best < 0 || at.y > bestAt.y) { best = f; bestAt = at; }
                    }
                    var seq = Waving(ats, best);
                    // The wave must store and read back like the still pose; if not, the still pose it is.
                    try { if (seq.Length > 2) PropClip("check", an.type, an.layer, an.shapeIndices ?? new int[0], a.frameRate, seq.Select(f => ats[f]).ToArray()); }
                    catch (Exception e) { log.Add("INFO the wave did not store right, so the sign is held still: " + e.Message); seq = new[] { best, best }; }
                    bool plausible = bestAt.y > 1.3f && bestAt.y < 2.3f && math.length(bestAt.xz) < 0.9f;
                    if (!plausible) fails.Add($"the {a.gender} hand is not where a raised hand would be");
                    log.Add($"{(plausible ? "PASS" : "FAIL")} {a.gender} hand: highest at frame {best} of {an.frameCount}, at {bestAt.x:0.00}, {bestAt.y:0.00}, {bestAt.z:0.00} m (x right, y up, z ahead); path {string.Join("; ", path)}");
                    if (seq.Length > 2) log.Add($"PASS {a.gender} waving: frames {seq.Min()}..{seq.Max()} of the selfie there and back ({seq.Length} frames), hand {seq.Min(f => ats[f].y):0.00}..{seq.Max(f => ats[f].y):0.00} m high");
                    else log.Add($"INFO {a.gender}: no waving (animatedProtesters is off, or the hand hardly moves near its highest point), the sign is held still");
                    grips[a.gender] = new Grip { frame = best, frames = an.frameCount, frameRate = a.frameRate, at = bestAt, seq = seq, path = seq.Select(f => ats[f]).ToArray(), type = an.type, layer = an.layer, shapes = an.shapeIndices ?? new int[0], info = a };
                }
                if (!grips.ContainsKey(GenderMask.Male) || !grips.ContainsKey(GenderMask.Female)) Fail($"the phone has a selfie only for {string.Join(", ", grips.Keys)}, not for both men and women");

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
                    info.animationAsset = AnimAsset(info.name, PropClip(info.name, g.type, g.layer, g.shapes, g.frameRate, g.path));
                    info.frameCount = g.path.Length; info.rootMotion = null; info.rootMotionBone = -1;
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
                    if (style.m_Animations.Any(x => x != null && x.activity == (ActivityType)HoldActivity)) { Fail($"{style.name} already has an animation of activity {HoldActivity}"); continue; }
                    var src2 = style.m_Animations[bi];
                    var body = Load(style.GetAnimation(bi), $"{src2.name} of {style.name}");
                    var an = body.m_Animation;
                    // The selfie's frames as the body has them (a body animation can have another frame count than the phone's).
                    int Map(int f) => an.frameCount == g.frames ? f : (int)math.round(f * (an.frameCount - 1f) / math.max(1, g.frames - 1));
                    int frame = Map(g.frame);
                    int per = an.boneIndices.Length * math.max(1, an.shapeIndices?.Length ?? 0);
                    int kept = Stored(an.type, an.frameCount);
                    if (an.elements == null || an.elements.Length != per * kept) { Fail($"{src2.name} of {style.name}: {an.elements?.Length} values, not {per} x {kept} ({an.frameCount} frames and the closing one)"); continue; }
                    var frames = g.seq.Select(Map).ToArray();
                    if (frames.Any(f => f < 0 || f >= kept)) { Fail($"{src2.name} of {style.name}: frames {frames.Min()}..{frames.Max()} are not all among its {kept}"); continue; }
                    // The selfie's frames in the order of the wave, then the closing one (the first again): a loop that the sign follows.
                    // With two frames that are the same, the pose is held still.
                    var moving = new CAnim.Animation.Element[per * Stored(an.type, frames.Length)];
                    for (int k = 0; k < Stored(an.type, frames.Length); k++) Array.Copy(an.elements, frames[k % frames.Length] * per, moving, k * per, per);
                    an.elements = moving; an.frameCount = frames.Length; an.name = "Subcontractor_HoldSign_" + style.name.Replace(" ", "");
                    var info = (CharacterStyle.AnimationInfo)Copy(src2);
                    info.name = an.name;
                    info.animationAsset = AnimAsset(an.name, new CAnim.AnimationClip { m_BoneHierarchy = body.m_BoneHierarchy, m_Animation = an });
                    info.frameCount = frames.Length; info.rootMotion = null; info.rootMotionBone = -1;
                    info.activity = (ActivityType)HoldActivity; info.state = AnimationType.Idle; info.conditions = 0; info.playback = AnimationPlayback.RandomLoop;
                    bodies.Add((style, info));
                    log.Add($"PASS body {style.name} ({style.m_Gender}): {src2.name} {(frames.Length > 2 ? $"frames {frames.Min()}..{frames.Max()} there and back" : $"held at frame {frame}")} of {body.m_Animation.frameCount} ({kept} kept), {per} bone values a frame");
                }
                if (bodies.Count == 0) Fail("no style of cim has the selfie");
                if (fails.Count > 0) throw new Exception(fails.Count + " step(s) failed: " + string.Join("; ", fails));
                foreach (var kv in grips) s_Hand[kv.Key] = kv.Value.at;

                // The held sign: its own step, so that the pose is given to the game even when the sign cannot be made (then the protesters
                // get the hand sign, Signs.Hand, placed at the measured hand).
                RenderPrefab first = null;
                try { first = MakeHeldSigns(ps, src, phone, infos, log); }
                catch (Exception e) { log.Add("FAIL held sign: " + e.Message + " (the protesters get the hand sign at the measured hand instead)"); }

                foreach (var (style, info) in bodies)
                {
                    info.target = first; // null without held signs: the pose is then a plain body animation
                    style.m_Animations = style.m_Animations.Concat(new[] { info }).ToArray();
                    ps.UpdatePrefab(style);
                }
                s_PoseOk = true;
                s_HeldOk = first != null && s_HeldProps.Count > 0;
                log.Add($"PASS {bodies.Count} styles of cim given the pose ({string.Join(", ", bodies.Select(x => x.style.name))}); held signs {(s_HeldOk ? s_HeldProps.Count + " added" : "none")}");
                Mod.log.Info($"Held signs, startup check: the pose is in{(s_HeldOk ? " and the signs are held" : ", the held sign is not (see FAIL), so the hand sign is used")}:\n  " + string.Join("\n  ", log));
            }
            catch (Exception e)
            {
                s_HeldOk = false; s_PoseOk = false;
                Mod.log.Warn("Held signs, startup check: FAIL, so no pose and no held sign (protesters stand plainly with the hand sign at their side): " + e.Message + "\n  " + string.Join("\n  ", log));
            }
        }

        /// <summary>The held signs: skinned to the prop's one bone in the phone's own mesh layout, one per design, given to the game.
        /// Returns the first sign mesh (the pose's target), or throws.</summary>
        private static RenderPrefab MakeHeldSigns(PrefabSystem ps, ActivityPropPrefab src, RenderPrefab phone, List<ActivityPropPrefab.AnimationInfo> infos, List<string> log)
        {
            {
                // The sign meshes, skinned to the prop's one bone the way the game's phone is (its vertex formats), one per design.
                var meshes = phone.ObtainMeshes();
                VertexAttributeDescriptor? weight = null, index = null;
                try
                {
                    var m0 = meshes?.FirstOrDefault(m => m != null) ?? throw new Exception("the phone's mesh could not be read");
                    // The phone's whole layout, for the log: every attribute with its stream, format and size; sub-meshes; bounds.
                    if (Mod.Diagnostics) log.Add($"INFO phone mesh: {m0.vertexCount} vertices, {m0.subMeshCount} sub-mesh(es), index format {m0.indexFormat}, bounds {m0.bounds.min}..{m0.bounds.max}, readable {m0.isReadable}; " +
                        string.Join(", ", m0.GetVertexAttributes().Select(d => $"{d.attribute} {d.format} x{d.dimension} stream {d.stream}")));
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
                    if (p.GetComponent<SpawnableObject>() != null) p.Remove<SpawnableObject>(); // never in any placeholder: only FakeCims puts it on a cim
                    p.m_BoneCount = 1;
                    p.m_Meshes = new[] { new ObjectMeshInfo { m_Mesh = r, m_Position = float3.zero, m_Rotation = quaternion.identity } };
                    p.m_Animations = infos.ToArray();
                    made.Add((r, p));
                    first = first ?? r;
                }
                log.Add($"PASS {made.Count} held sign meshes written, read back skinned to one bone ({Tris(SignMesh(0f, 0f, HeldPoleBottom, HeldPoleLength, HeldBoardW, HeldBoardH))} triangles each)");

                // Only now the game is told: the props.
                foreach (var (r, p) in made)
                {
                    if (!ps.AddPrefab(r) || !ps.AddPrefab(p)) throw new Exception("the game did not take " + p.name);
                    s_HeldProps.Add(p);
                }
                log.Add($"PASS {made.Count} held sign props added");
                return first;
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

        /// <summary>
        /// How many frames the game keeps of an animation: one for a rest pose, otherwise one more than its frame count (the frame that closes
        /// the loop). Seen in the game's own selfie (176 frames, 177 kept) and in its code (GlobalBufferRenderer, AssetImportPipeline).
        /// </summary>
        private static int Stored(CAnim.AnimationType type, int frames) => type == CAnim.AnimationType.RestPose ? 1 : frames + 1;

        /// <summary>A one-bone animation that holds the bone at a place, facing ahead, upright.</summary>
        private static CAnim.AnimationClip PropClip(string name, CAnim.AnimationType type, CAnim.AnimationLayer layer, int[] shapes, int frameRate, int frames, float3 at) =>
            PropClip(name, type, layer, shapes, frameRate, Enumerable.Repeat(at, frames).ToArray());

        /// <summary>A one-bone animation that moves the bone along a path, one place a frame, facing ahead and upright; the closing frame is the first again.</summary>
        private static CAnim.AnimationClip PropClip(string name, CAnim.AnimationType type, CAnim.AnimationLayer layer, int[] shapes, int frameRate, float3[] path)
        {
            float3 lo = path[0], hi = path[0];
            foreach (var p in path) { lo = math.min(lo, p); hi = math.max(hi, p); }
            var an = new CAnim.Animation
            {
                name = name, type = type, layer = layer, shapeIndices = shapes, boneIndices = new[] { 0 }, frameCount = path.Length, frameRate = math.max(1, frameRate),
                positionMin = lo - 0.5f, positionRange = hi - lo + 1f
            };
            int each = math.max(1, shapes.Length), stored = Stored(type, path.Length);
            an.elements = new CAnim.Animation.Element[stored * each];
            for (int k = 0; k < stored; k++)
            {
                var raw = new CAnim.Animation.ElementRaw { position = path[k % path.Length], rotation = new float4(0, 0, 0, 1) };
                for (int s = 0; s < each; s++) an.elements[k * each + s] = CAnim.AnimationEncoding.EncodeElement(raw, an.positionMin, an.positionRange);
            }
            for (int k = 0; k < stored; k++)
            {
                var back = an.DecodeElement(k * each);
                if (math.distance(back.position, path[k % path.Length]) > 0.003f || math.abs(back.rotation.w) < 0.999f) throw new Exception($"{name}: frame {k} stored as {back.position} {back.rotation}, not {path[k % path.Length]}");
            }
            return new CAnim.AnimationClip { m_BoneHierarchy = new[] { -1 }, m_Animation = an };
        }

        /// <summary>
        /// The selfie's frames for a wave of the sign: the stretch around the highest point where the hand stays up (within 0.25 m of
        /// its highest), there and back. Two frames of the highest point (held still) when Config.animatedProtesters is off or that stretch is too short.
        /// </summary>
        private static float top0(float3[] ats, int a, int b) { float lo = float.MaxValue; for (int f = a; f <= b; f++) lo = math.min(lo, ats[f].y); return lo; }

        internal static int[] Waving(float3[] ats, int best)
        {
            int a = best, b = best;
            if (Mod.config?.animatedProtesters != false)
            {
                // Up and down by at most 0.25 m, and sideways or forwards by at most 0.2 m, so the sign stays clear of the neighbours in the crowd.
                float top = ats[best].y;
                bool Near(int f) => ats[f].y >= top - 0.25f && math.distance(ats[f].xz, ats[best].xz) <= 0.2f;
                while (a > 0 && Near(a - 1)) a--;
                while (b < ats.Length - 1 && Near(b + 1)) b++;
            }
            float low = top0(ats, a, b);
            // Too short or too small to be seen from a normal zoom: held still, as before.
            if (b - a < 4 || ats[best].y - low < 0.08f) return new[] { best, best };
            var seq = new List<int>();
            for (int f = a; f <= b; f++) seq.Add(f);
            for (int f = b - 1; f > a; f--) seq.Add(f); // and back, without the ends twice: the closing frame is a again
            return seq.ToArray();
        }

        /// <summary>Writes an animation as the game's own asset file, and reads it back once the way the game does.</summary>
        private static AnimationAsset AnimAsset(string name, CAnim.AnimationClip clip)
        {
            int n = clip.m_Animation.elements.Length, frames = clip.m_Animation.frameCount;
            int per = clip.m_Animation.boneIndices.Length * math.max(1, clip.m_Animation.shapeIndices?.Length ?? 0);
            if (n != per * Stored(clip.m_Animation.type, frames)) throw new Exception($"{name}: {n} values, not {per} x {Stored(clip.m_Animation.type, frames)} as the game keeps them");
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
            // Unity wants the streams without gaps: the bone indices come right after the weights, or after the rest when there are none
            // (the game's phone has bone indices and no weights, seen in the game on 2026-12-22).
            int indexStream = weight != null ? 2 : 1;
            desc.Add(new VertexAttributeDescriptor(VertexAttribute.BlendIndices, index.format, index.dimension, indexStream));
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
            s.SetVertexBufferData(new byte[count * Size(index.format) * index.dimension], 0, 0, count * Size(index.format) * index.dimension, indexStream); // all bone 0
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
            // Only about memory: logged, it stops nothing.
            if (g.data.meshCount != 0 || g.data.meshInfos.IsCreated || g.loading.m_HeaderLoaded || g.loading.m_AsyncLoadingStarted)
                Mod.log.Info($"Held signs: {g.name}: some of its data stayed in memory after the read-back (meshes {g.data.meshCount}, header {g.loading.m_HeaderLoaded}, loading {g.loading.m_AsyncLoadingStarted})");
        }

        // ---------- at run time: FakeCims.cs ----------

        private static HashSet<Entity> HeldPrefabEntities()
        {
            var ps = City.Sys<PrefabSystem>();
            var set = new HashSet<Entity>();
            foreach (var p in s_HeldProps) if (ps.TryGetEntity(p, out var e)) set.Add(e);
            return set;
        }
    }
}
