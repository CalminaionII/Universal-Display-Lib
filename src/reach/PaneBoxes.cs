using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace UniversalDisplayLib.Reach
{
    /// <summary>
    /// A window's boxes, measured from its model the way the AutoBoxes Kit measures (one box round the parts), split
    /// into what moves and what does not:
    ///   fixed parts - every part no pane's open animation moves (frame edges, sill, fixed glass), EACH ITS OWN BOX; a part wholly inside another part's box is left out;
    ///   each pane   - the parts its open animation moves as ONE box, shut (as in the file) and open (at the animation's end).
    /// The kit itself measures the model standing still; this is the window's own addition for leaves that swing out of
    /// the block (the External Shutter's fold into the blocks beside it). Measured once per block type. In the model's
    /// frame, in blocks, before the window's own turn.
    /// </summary>
    public sealed class PaneBoxes
    {
        public Cuboidf[] Fixed { get; private init; } = Array.Empty<Cuboidf>();

        /// <summary>
        /// Every part in no leaf and no Static group - the casing, the sill - gets collision and an unoutlined
        /// selection blocker. It stops movement and aiming through, with no click action.
        /// </summary>
        public Cuboidf[] Solid { get; private init; } = Array.Empty<Cuboidf>();
        public Cuboidf[] Shut { get; private init; } = Array.Empty<Cuboidf>();
        public Cuboidf[] Open { get; private init; } = Array.Empty<Cuboidf>();

        /// <summary>
        /// Per pane, the path it swings through: the leaf's parts, EACH ITS OWN BOX so a diagonal leaf is not one huge
        /// box, at <see cref="SweepSteps"/> points along its open animation, the end included. Only for room checks -
        /// boxes and fillers still follow <see cref="Open"/>.
        /// </summary>
        public Cuboidf[][] Sweep { get; private init; } = Array.Empty<Cuboidf[]>();

        /// <summary>
        /// Per pane, where it really is when open: the leaf's parts, each its own box, at the end of its open animation
        /// - also for a pane whose box stays shut (boxStaysShut: an edge awning reaches into the block in front with no
        /// box there). For the check before something ELSE shuts where it is
        /// (BEUniversalDisplay.OpenNeighbourInTheWay).
        /// </summary>
        public Cuboidf[][] OpenParts { get; private init; } = Array.Empty<Cuboidf[]>();

        /// <summary>
        /// Per pane, each of its parts with the names of itself and the elements it sits in, shut (as in the file) -
        /// for outlineParts.
        /// </summary>
        public (string[] chain, Cuboidf box)[][] ShutNamed { get; private init; } = Array.Empty<(string[], Cuboidf)[]>();

        /// <summary>
        /// Per pane, each of its parts with its names, at the end of its open animation - for outlineParts.
        /// </summary>
        public (string[] chain, Cuboidf box)[][] OpenNamed { get; private init; } = Array.Empty<(string[], Cuboidf)[]>();

        const int SweepSteps = 12;

        static readonly Dictionary<string, PaneBoxes> Cache = new();

        /// <summary>
        /// The boxes for a block whose shape is <paramref name="shape"/> (psurface markers already in its ignore list)
        /// and whose panes open with these animations. <paramref name="state"/>: which panes are open now (null = all
        /// shut) - it only matters when one pane's part sits inside another's (a lid on a drawer): each pane is then
        /// measured with the panes it sits in where they are now. Windows have no such nesting, so for them it changes
        /// nothing.
        /// </summary>
        public static PaneBoxes For(ICoreAPI api, CompositeShape shape, string[] animOpen, bool[] state = null)
        {
            if (shape?.Base == null) return null;
            AssetLocation loc = shape.Base.Clone().WithPathPrefixOnce("shapes/").WithPathAppendixOnce(".json");
            string mask = state == null ? "" : new string(state.Select(b => b ? '1' : '0').ToArray());
            string key = loc + "|" + string.Join(",", shape.IgnoreElements ?? Array.Empty<string>()) + "|" + string.Join(",", animOpen) + "|" + mask;
            lock (Cache)
            {
                if (Cache.TryGetValue(key, out var cached)) return cached;
                Shape model = Shape.TryGet(api, loc);
                PaneBoxes made = model == null ? null : Measure(model, animOpen, shape.IgnoreElements, state);
                Cache[key] = made;
                return made;
            }
        }

        static readonly Dictionary<string, int> FramesCache = new();

        /// <summary>
        /// How many frames the model's animation with this code runs (its quantityframes, else its last keyframe + 1);
        /// 0 if not found.
        /// </summary>
        public static int AnimationFrames(ICoreAPI api, CompositeShape shape, string code)
        {
            if (shape?.Base == null || string.IsNullOrEmpty(code)) return 0;
            AssetLocation loc = shape.Base.Clone().WithPathPrefixOnce("shapes/").WithPathAppendixOnce(".json");
            string key = loc + "|" + code;
            lock (FramesCache)
            {
                if (FramesCache.TryGetValue(key, out int known)) return known;
                Animation anim = Find(Shape.TryGet(api, loc), code);
                int frames = anim == null ? 0
                    : anim.QuantityFrames > 0 ? anim.QuantityFrames
                    : (int)anim.KeyFrames.Where(k => k != null).Select(k => (double)k.Frame).DefaultIfEmpty(0).Max() + 1;
                FramesCache[key] = frames;
                return frames;
            }
        }

        static PaneBoxes Measure(Shape model, string[] animOpen, string[] ignore, bool[] state = null)
        {
            var skip = new HashSet<string>(ignore ?? Array.Empty<string>());
            var still = Parts(model, (Animation)null, skip);
            var moving = new HashSet<string>[animOpen.Length];
            var open = new Cuboidf[animOpen.Length];
            var shut = new Cuboidf[animOpen.Length];
            var sweep = new Cuboidf[animOpen.Length][];
            var openParts = new Cuboidf[animOpen.Length][];
            var shutNamed = new (string[], Cuboidf)[animOpen.Length][];
            var openNamed = new (string[], Cuboidf)[animOpen.Length][];
            var anims = new Animation[animOpen.Length];
            var ends = new Dictionary<string, double[]>[animOpen.Length];
            for (int i = 0; i < animOpen.Length; i++)
            {
                anims[i] = Find(model, animOpen[i]);
                moving[i] = Moved(anims[i]);
                ends[i] = PoseAtEnd(anims[i]);
            }

            // the other panes where they are now (open ones at the end of their open animation), and this one as given
            Dictionary<string, double[]> PoseWith(int pane, Dictionary<string, double[]> own)
            {
                var pose = new Dictionary<string, double[]>();
                for (int j = 0; j < animOpen.Length; j++)
                    if (j != pane && state != null && j < state.Length && state[j])
                        foreach (var kv in ends[j]) pose[kv.Key] = kv.Value;
                if (own != null) foreach (var kv in own) pose[kv.Key] = kv.Value;
                return pose;
            }

            // a part belongs to the pane(s) moving the INNERMOST moved element it sits in: a lid on a drawer is the
            // lid's, not the drawer's as well. With no nesting (every window) that is exactly "any element it sits in".
            bool Owns(int pane, string[] chain)
            {
                for (int c = chain.Length - 1; c >= 0; c--)
                {
                    bool movedHere = false;
                    for (int j = 0; j < moving.Length && !movedHere; j++) movedHere = moving[j].Contains(chain[c]);
                    if (movedHere) return moving[pane].Contains(chain[c]);
                }
                return false;
            }

            for (int i = 0; i < animOpen.Length; i++)
            {
                Animation anim = anims[i];
                sweep[i] = Array.Empty<Cuboidf>();
                openParts[i] = Array.Empty<Cuboidf>();
                shutNamed[i] = Array.Empty<(string[], Cuboidf)>();
                openNamed[i] = Array.Empty<(string[], Cuboidf)>();
                if (moving[i].Count == 0) continue;
                int pane = i;
                var shutLeaf = Parts(model, PoseWith(pane, null), skip).Where(p => Owns(pane, p.chain)).ToList();
                shut[i] = Bounds(shutLeaf);
                var openLeaf = Parts(model, PoseWith(pane, ends[pane]), skip).Where(p => Owns(pane, p.chain)).ToList();
                open[i] = Bounds(openLeaf);
                openParts[i] = openLeaf.Select(p => Bounds(new[] { p })).Where(b => b != null).ToArray();
                shutNamed[i] = shutLeaf.Select(p => (p.chain, Bounds(new[] { p }))).Where(p => p.Item2 != null).ToArray();
                openNamed[i] = openLeaf.Select(p => (p.chain, Bounds(new[] { p }))).Where(p => p.Item2 != null).ToArray();

                double last = anim.KeyFrames.Where(k => k != null).Select(k => (double)k.Frame).DefaultIfEmpty(0).Max();
                var path = new List<Cuboidf>();
                for (int s = 1; s <= SweepSteps; s++)
                    foreach (var part in Parts(model, PoseWith(pane, PoseAt(anim, last * s / SweepSteps)), skip).Where(p => Owns(pane, p.chain)))
                        path.Add(Bounds(new[] { part }));
                sweep[i] = path.Where(b => b != null).ToArray();
            }
            var allMoving = new HashSet<string>(moving.SelectMany(m => m));
            var fixedParts = still.Where(p => !p.chain.Any(allMoving.Contains)).ToList();
            Cuboidf[] groups = StaticGroups(fixedParts);
            return new PaneBoxes
            {
                // No Static group: fixed parts become unoutlined selection blockers through Solid.
                Fixed = groups ?? Array.Empty<Cuboidf>(),
                Solid = Joined(Distinct(fixedParts.Where(p => !p.chain.Any(IsStatic)).Select(p => Bounds(new[] { p })))),
                Shut = shut,
                Open = open,
                Sweep = sweep,
                OpenParts = openParts,
                ShutNamed = shutNamed,
                OpenNamed = openNamed
            };
        }

        /// <summary>
        /// The model's animation with this code (or, with no code, this name in lower case), or null.
        /// </summary>
        static Animation Find(Shape model, string code)
        {
            // a shape that failed to load (null) has no animations - it must not throw on the server, where a pane
            // click runs (it kicked the player)
            if (string.IsNullOrEmpty(code) || model?.Animations == null) return null;
            return model.Animations.FirstOrDefault(a => a != null && string.Equals(a.Code ?? a.Name?.ToLowerInvariant(), code, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// The elements an animation turns or moves in any keyframe - with everything inside them, they are its leaf.
        /// </summary>
        static HashSet<string> Moved(Animation anim)
        {
            var names = new HashSet<string>();
            foreach (var frame in anim?.KeyFrames ?? Array.Empty<AnimationKeyFrame>())
            {
                if (frame?.Elements == null) continue;
                foreach (var (name, k) in frame.Elements)
                {
                    if (k == null) continue;
                    if ((k.RotationX ?? 0) != 0 || (k.RotationY ?? 0) != 0 || (k.RotationZ ?? 0) != 0
                        || (k.OffsetX ?? 0) != 0 || (k.OffsetY ?? 0) != 0 || (k.OffsetZ ?? 0) != 0) names.Add(name);
                }
            }
            return names;
        }

        /// <summary>
        /// Each element's turn and move at the animation's LAST keyframe: rotX, rotY, rotZ, offX, offY, offZ.
        /// </summary>
        static Dictionary<string, double[]> PoseAtEnd(Animation anim)
        {
            var pose = new Dictionary<string, double[]>();
            var last = anim?.KeyFrames?.Where(k => k != null).OrderBy(k => k.Frame).LastOrDefault();
            if (last?.Elements == null) return pose;
            foreach (var (name, k) in last.Elements)
            {
                if (k == null) continue;
                pose[name] = new[] { k.RotationX ?? 0, k.RotationY ?? 0, k.RotationZ ?? 0, k.OffsetX ?? 0, k.OffsetY ?? 0, k.OffsetZ ?? 0 };
            }
            return pose;
        }

        /// <summary>
        /// Each element's turn and move part way through the animation: straight lines between that element's own
        /// keyframes (the game blends keyframes the same way); before its first keyframe it starts from rest at frame
        /// 0.
        /// </summary>
        static Dictionary<string, double[]> PoseAt(Animation anim, double frame)
        {
            var keys = new Dictionary<string, List<(double frame, double[] v)>>();
            foreach (var k in anim?.KeyFrames ?? Array.Empty<AnimationKeyFrame>())
            {
                if (k?.Elements == null) continue;
                foreach (var (name, e) in k.Elements)
                {
                    if (e == null) continue;
                    if (!keys.TryGetValue(name, out var list)) keys[name] = list = new();
                    list.Add((k.Frame, new[] { e.RotationX ?? 0, e.RotationY ?? 0, e.RotationZ ?? 0, e.OffsetX ?? 0, e.OffsetY ?? 0, e.OffsetZ ?? 0 }));
                }
            }
            var pose = new Dictionary<string, double[]>();
            foreach (var (name, list) in keys)
            {
                list.Sort((a, b) => a.frame.CompareTo(b.frame));
                if (list[0].frame > 0) list.Insert(0, (0, new double[6]));
                var (f0, v0) = list[0];
                var (f1, v1) = list[0];
                foreach (var key in list)
                {
                    if (key.frame <= frame) { (f0, v0) = key; (f1, v1) = key; continue; }
                    (f1, v1) = key;
                    break;
                }
                double t = f1 > f0 ? Math.Clamp((frame - f0) / (f1 - f0), 0, 1) : 0;
                pose[name] = Enumerable.Range(0, 6).Select(i => v0[i] + (v1[i] - v0[i]) * t).ToArray();
            }
            return pose;
        }

        /// <summary>
        /// Every sized element's upright box (blocks), with the names of itself and every element it sits inside.
        /// </summary>
        static List<(string[] chain, double[] box)> Parts(Shape model, Animation anim, HashSet<string> skip) =>
            Parts(model, PoseAtEnd(anim), skip);

        static List<(string[] chain, double[] box)> Parts(Shape model, Dictionary<string, double[]> pose, HashSet<string> skip)
        {
            var parts = new List<(string[], double[])>();
            foreach (var e in model.Elements ?? Array.Empty<ShapeElement>()) Walk(e, Ident(), Array.Empty<string>(), pose, skip, parts);
            return parts;
        }

        // As the game places an element (as the kit's AutoBoxesMeasure), plus the animation's turn and move: T(origin)
        // * Rx * Ry * Rz * S * T(from + move - origin); a child's matrix is its parent's times its own.
        static void Walk(ShapeElement e, double[,] parent, string[] chain, Dictionary<string, double[]> pose, HashSet<string> skip, List<(string[], double[])> parts)
        {
            if (e == null || (e.Name != null && skip.Contains(e.Name))) return;
            string[] mine = chain.Append(e.Name ?? "").ToArray();
            double[] o = (e.RotationOrigin ?? new double[3]).Select(v => v / 16).ToArray();
            double[] f = (e.From ?? new double[3]).Select(v => v / 16).ToArray();
            double[] t = (e.To ?? new double[3]).Select(v => v / 16).ToArray();
            double[] p = pose.TryGetValue(e.Name ?? "", out var q) ? q : new double[6];
            var m = Mul(parent, Trans(o[0], o[1], o[2]));
            m = Mul(m, Rot('x', e.RotationX + p[0]));
            m = Mul(m, Rot('y', e.RotationY + p[1]));
            m = Mul(m, Rot('z', e.RotationZ + p[2]));
            m = Mul(m, Scale(e.ScaleX, e.ScaleY, e.ScaleZ));
            m = Mul(m, Trans(f[0] + p[3] / 16 - o[0], f[1] + p[4] / 16 - o[1], f[2] + p[5] / 16 - o[2]));
            double sx = t[0] - f[0], sy = t[1] - f[1], sz = t[2] - f[2];
            if (Math.Abs(sx) > 1e-6 && Math.Abs(sy) > 1e-6 && Math.Abs(sz) > 1e-6)   // a zero-size element is a pivot, not a part
            {
                double[] box = { double.MaxValue, double.MaxValue, double.MaxValue, double.MinValue, double.MinValue, double.MinValue };
                foreach (double dx in new[] { 0, sx }) foreach (double dy in new[] { 0, sy }) foreach (double dz in new[] { 0, sz })
                    for (int i = 0; i < 3; i++)
                    {
                        double v = m[i, 0] * dx + m[i, 1] * dy + m[i, 2] * dz + m[i, 3];
                        box[i] = Math.Min(box[i], v); box[i + 3] = Math.Max(box[i + 3], v);
                    }
                parts.Add((mine, box));
            }
            foreach (var c in e.Children ?? Array.Empty<ShapeElement>()) Walk(c, m, mine, pose, skip, parts);
        }

        static Cuboidf Bounds(IEnumerable<(string[] chain, double[] box)> parts)
        {
            double[] b = { double.MaxValue, double.MaxValue, double.MaxValue, double.MinValue, double.MinValue, double.MinValue };
            foreach (var (_, box) in parts)
                for (int i = 0; i < 3; i++) { b[i] = Math.Min(b[i], box[i]); b[i + 3] = Math.Max(b[i + 3], box[i + 3]); }
            if (b[0] > b[3]) return null;
            return new Cuboidf((float)b[0], (float)b[1], (float)b[2], (float)b[3], (float)b[4], (float)b[5]);
        }

        /// <summary>
        /// The shape decides: every element whose name starts with "Static" is a group - ONE box round everything
        /// inside it, as a leaf is one box round everything its animation moves. A Static group inside another is its
        /// own box (its parts not counted in the outer one); one inside a leaf is part of the leaf. A part in no Static
        /// group and no leaf gets collision and unoutlined selection (Solid). Null when the shape has no Static group
        /// at all.
        /// </summary>
        static bool IsStatic(string name) => name != null && name.StartsWith("static", StringComparison.OrdinalIgnoreCase);

        /// <param name="parts">The parts no animation moves.</param>
        static Cuboidf[] StaticGroups(List<(string[] chain, double[] box)> parts)
        {
            var groups = new Dictionary<string, List<(string[], double[])>>();
            var order = new List<string>();
            foreach (var part in parts)
            {
                string group = part.chain.LastOrDefault(IsStatic);   // the innermost Static group it sits in (or is)
                if (group == null) continue;
                if (!groups.TryGetValue(group, out var list)) { groups[group] = list = new(); order.Add(group); }
                list.Add(part);
            }
            if (order.Count == 0 && !parts.Any(p => p.chain.Any(IsStatic))) return null;
            return order.Select(g => Bounds(groups[g])).Where(b => b != null).ToArray();
        }

        /// <summary>
        /// The boxes, less any that sit wholly inside another (a frame's corner block inside its edge).
        /// </summary>
        static Cuboidf[] Distinct(IEnumerable<Cuboidf> boxes)
        {
            const float eps = 1e-4f;
            var list = boxes.Where(b => b != null).ToList();
            bool Inside(Cuboidf a, Cuboidf b) => a.X1 >= b.X1 - eps && a.Y1 >= b.Y1 - eps && a.Z1 >= b.Z1 - eps
                && a.X2 <= b.X2 + eps && a.Y2 <= b.Y2 + eps && a.Z2 <= b.Z2 + eps;
            var kept = new List<Cuboidf>();
            for (int i = 0; i < list.Count; i++)
            {
                // inside a later box, or inside an earlier KEPT one (two identical boxes keep the first)
                bool covered = list.Skip(i + 1).Any(b => Inside(list[i], b) && !Inside(b, list[i])) || kept.Any(k => Inside(list[i], k));
                if (!covered) kept.Add(list[i]);
            }
            return kept.ToArray();
        }

        /// <summary>
        /// Fixed parts that line up end to end - the same size across two directions, touching or overlapping along the
        /// third - become one box. A tall window's model is its old 1-block sections joined, so each frame edge is one
        /// piece per section; joined, the edge is one box the whole height, as the leaves are.
        /// </summary>
        static Cuboidf[] Joined(Cuboidf[] boxes)
        {
            const float eps = 1e-3f;
            var list = boxes.ToList();
            bool Same(float a, float b) => Math.Abs(a - b) <= eps;
            bool merged = true;
            while (merged)
            {
                merged = false;
                for (int i = 0; i < list.Count && !merged; i++)
                for (int j = i + 1; j < list.Count && !merged; j++)
                {
                    Cuboidf a = list[i], b = list[j];
                    bool x = Same(a.X1, b.X1) && Same(a.X2, b.X2), y = Same(a.Y1, b.Y1) && Same(a.Y2, b.Y2), z = Same(a.Z1, b.Z1) && Same(a.Z2, b.Z2);
                    bool touchX = a.X1 <= b.X2 + eps && b.X1 <= a.X2 + eps;
                    bool touchY = a.Y1 <= b.Y2 + eps && b.Y1 <= a.Y2 + eps;
                    bool touchZ = a.Z1 <= b.Z2 + eps && b.Z1 <= a.Z2 + eps;
                    if ((y && z && touchX) || (x && z && touchY) || (x && y && touchZ))
                    {
                        list[i] = new Cuboidf(Math.Min(a.X1, b.X1), Math.Min(a.Y1, b.Y1), Math.Min(a.Z1, b.Z1), Math.Max(a.X2, b.X2), Math.Max(a.Y2, b.Y2), Math.Max(a.Z2, b.Z2));
                        list.RemoveAt(j);
                        merged = true;
                    }
                }
            }
            return list.ToArray();
        }

        // ── Surfaces on moving parts (MovingSurfaces.cs) ──────────────────────────────

        /// <summary>
        /// A psurface element inside other elements (<paramref name="path"/>: the elements from the top level down, the
        /// psurface last). Gives where it is at rest, in voxels in the block's own frame; which pane's open animation
        /// moves it (-1: none - a nested surface that stays put); and how it moves from rest to fully open (the open
        /// animation's last keyframe), as a column-major matrix in blocks (Matrixf's layout; null when it does not
        /// move). A surface turned at rest (it or a part it sits in has a rotation in the shape) gets
        /// <paramref name="restPose"/>: its place is then given as if every turn were taken out, and the rest pose
        /// carries it from there to where it really sits (null when nothing is turned).
        /// </summary>
        public static bool NestedSurface(Shape model, ShapeElement[] path, string[] animOpen,
                                         out float[] restFrom, out float[] restTo, out int pane, out float[] openPose, out float[] restPose)
        {
            openPose = null;
            pane = -1;
            var none = new Dictionary<string, double[]>();
            double[,] rest = ChainMatrix(path, none);
            SurfacePlace(path, out restFrom, out restTo, out restPose);

            var names = new HashSet<string>(path.Select(e => e.Name ?? ""));
            for (int i = 0; i < (animOpen?.Length ?? 0); i++)
            {
                Animation anim = Find(model, animOpen[i]);
                if (anim == null || !Moved(anim).Overlaps(names)) continue;
                pane = i;
                double[,] open = ChainMatrix(path, PoseAtEnd(anim));
                double[,] move = Mul(open, Invert(rest));
                openPose = new float[16];
                for (int r = 0; r < 4; r++) for (int c = 0; c < 4; c++) openPose[c * 4 + r] = (float)move[r, c];
                break;
            }
            return true;
        }

        /// <summary>
        /// Where a psurface element (<paramref name="path"/>: the elements from the top level down, the psurface last)
        /// sits at rest. <paramref name="from"/> / <paramref name="to"/> in voxels in the block's own frame - with every
        /// turn in the path taken out, so the surface is level and its size is the one in its name. When something in
        /// the path is turned, <paramref name="restPose"/> (column-major, in blocks) carries that level surface to
        /// where it really sits - a tilted shelf, a sloped lectern, a surface on a wall. Null when nothing is turned.
        /// </summary>
        public static void SurfacePlace(ShapeElement[] path, out float[] from, out float[] to, out float[] restPose)
        {
            var none = new Dictionary<string, double[]>();
            double[,] level = ChainMatrix(path, none, turns: false);
            double[,] real = ChainMatrix(path, none);

            ShapeElement me = path[^1];
            double sx = ((me.To?[0] ?? 0) - (me.From?[0] ?? 0)) / 16, sy = ((me.To?[1] ?? 0) - (me.From?[1] ?? 0)) / 16, sz = ((me.To?[2] ?? 0) - (me.From?[2] ?? 0)) / 16;
            double[] lo = { double.MaxValue, double.MaxValue, double.MaxValue }, hi = { double.MinValue, double.MinValue, double.MinValue };
            foreach (double dx in new[] { 0, sx }) foreach (double dy in new[] { 0, sy }) foreach (double dz in new[] { 0, sz })
                for (int i = 0; i < 3; i++)
                {
                    double v = level[i, 0] * dx + level[i, 1] * dy + level[i, 2] * dz + level[i, 3];
                    lo[i] = Math.Min(lo[i], v); hi[i] = Math.Max(hi[i], v);
                }
            from = new[] { (float)(lo[0] * 16), (float)(lo[1] * 16), (float)(lo[2] * 16) };
            to = new[] { (float)(hi[0] * 16), (float)(hi[1] * 16), (float)(hi[2] * 16) };

            restPose = null;
            if (!path.Any(e => e.RotationX != 0 || e.RotationY != 0 || e.RotationZ != 0)) return;
            double[,] tilt = Mul(real, Invert(level));
            restPose = new float[16];
            for (int r = 0; r < 4; r++) for (int c = 0; c < 4; c++) restPose[c * 4 + r] = (float)tilt[r, c];
        }

        /// <summary>
        /// The path's elements placed one inside the next, as Walk places them, with the animation's turn and move.
        /// <paramref name="turns"/> false leaves every turn out (the shape's and the animation's).
        /// </summary>
        static double[,] ChainMatrix(ShapeElement[] path, Dictionary<string, double[]> pose, bool turns = true)
        {
            var m = Ident();
            foreach (ShapeElement e in path)
            {
                double[] o = (e.RotationOrigin ?? new double[3]).Select(v => v / 16).ToArray();
                double[] f = (e.From ?? new double[3]).Select(v => v / 16).ToArray();
                double[] p = pose.TryGetValue(e.Name ?? "", out var q) ? q : new double[6];
                m = Mul(m, Trans(o[0], o[1], o[2]));
                if (turns)
                {
                    m = Mul(m, Rot('x', e.RotationX + p[0]));
                    m = Mul(m, Rot('y', e.RotationY + p[1]));
                    m = Mul(m, Rot('z', e.RotationZ + p[2]));
                }
                m = Mul(m, Scale(e.ScaleX, e.ScaleY, e.ScaleZ));
                m = Mul(m, Trans(f[0] + p[3] / 16 - o[0], f[1] + p[4] / 16 - o[1], f[2] + p[5] / 16 - o[2]));
            }
            return m;
        }

        /// <summary>A 4x4 inverse (Gauss-Jordan); the identity if it cannot be inverted.</summary>
        static double[,] Invert(double[,] a)
        {
            var m = (double[,])a.Clone();
            var r = Ident();
            for (int c = 0; c < 4; c++)
            {
                int best = c;
                for (int i = c + 1; i < 4; i++) if (Math.Abs(m[i, c]) > Math.Abs(m[best, c])) best = i;
                if (Math.Abs(m[best, c]) < 1e-12) return Ident();
                for (int j = 0; j < 4; j++) { (m[c, j], m[best, j]) = (m[best, j], m[c, j]); (r[c, j], r[best, j]) = (r[best, j], r[c, j]); }
                double d = m[c, c];
                for (int j = 0; j < 4; j++) { m[c, j] /= d; r[c, j] /= d; }
                for (int i = 0; i < 4; i++)
                {
                    if (i == c) continue;
                    double k = m[i, c];
                    if (k == 0) continue;
                    for (int j = 0; j < 4; j++) { m[i, j] -= k * m[c, j]; r[i, j] -= k * r[c, j]; }
                }
            }
            return r;
        }

        static double[,] Ident() => new double[,] { { 1, 0, 0, 0 }, { 0, 1, 0, 0 }, { 0, 0, 1, 0 }, { 0, 0, 0, 1 } };
        static double[,] Trans(double x, double y, double z) { var m = Ident(); m[0, 3] = x; m[1, 3] = y; m[2, 3] = z; return m; }
        static double[,] Scale(double x, double y, double z) { var m = Ident(); m[0, 0] = x; m[1, 1] = y; m[2, 2] = z; return m; }

        static double[,] Rot(char axis, double deg)
        {
            double r = deg * Math.PI / 180, c = Math.Cos(r), s = Math.Sin(r);
            var m = Ident();
            if (axis == 'x') { m[1, 1] = c; m[1, 2] = -s; m[2, 1] = s; m[2, 2] = c; }
            if (axis == 'y') { m[0, 0] = c; m[0, 2] = s; m[2, 0] = -s; m[2, 2] = c; }
            if (axis == 'z') { m[0, 0] = c; m[0, 1] = -s; m[1, 0] = s; m[1, 1] = c; }
            return m;
        }

        static double[,] Mul(double[,] a, double[,] b)
        {
            var r = new double[4, 4];
            for (int i = 0; i < 4; i++) for (int j = 0; j < 4; j++)
                r[i, j] = a[i, 0] * b[0, j] + a[i, 1] * b[1, j] + a[i, 2] * b[2, j] + a[i, 3] * b[3, j];
            return r;
        }
    }
}
