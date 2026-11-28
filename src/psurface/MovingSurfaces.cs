using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace UniversalDisplayLib;

// ─────────────────────────────────────────────────────────────────────────────────────────────
// SURFACES ON MOVING PARTS - a psurface inside a drawer moves with the drawer.
//
// The shape: the psurface element sits INSIDE the part a pane's open animation moves
// (BlockBehaviorDisplaySurfaces.FindNestedSurfaces finds it, Reach.PaneBoxes.NestedSurface works out its rest place and
// its open pose from the shape file - the same on the server and every client, no animator needed).
//
// Drawing: the drawer's items are put INTO the drawer's own animated model (RebuildDrawerModel), placed where they sit
// at rest, so the game's own renderer draws them with the drawer - the same light and shadows, moving with it frame for
// frame, nothing handed over when it starts or stops. The block's mesh leaves them out. Until that model exists (or if
// it cannot be made) they are in the block's mesh at the drawer's still pose (BuildSlotMatrix -> PlacedFrame).
//
// Placing and taking only while the pane is open: shut, the surface's pads and item boxes are left as zero-size boxes
// (the box COUNT stays the same on both sides - the server matches clicks by box index).
// ─────────────────────────────────────────────────────────────────────────────────────────────

public partial class BEUniversalDisplay
{
    bool PaneOpen(int pane) => pane >= 0 && paneStates != null && pane < paneStates.Length && paneStates[pane];

    /// <summary>
    /// Where the surface rests now: its tilt (a surface turned in the shape), then its open pose while its pane is
    /// open; null for a level surface that is not moved (as in the shape).
    /// </summary>
    float[] StillPose(DisplaySurface surface)
    {
        if (surface == null) return null;
        float[] open = surface.IsMoving && PaneOpen(surface.MovingPane) ? surface.OpenPose : null;
        float[] rest = surface.RestPose;
        if (open == null) return rest;
        if (rest == null) return open;
        // both are fixed for the surface, so the open-and-tilted pose is worked out once (a race only does it twice)
        return surface.OpenRestPose ??= MulColumnMajor(open, rest);
    }

    /// <summary>a x b for column-major 4x4 matrices (b applied first).</summary>
    static float[] MulColumnMajor(float[] a, float[] b)
    {
        var r = new float[16];
        for (int c = 0; c < 4; c++)
            for (int row = 0; row < 4; row++)
            {
                float s = 0f;
                for (int k = 0; k < 4; k++) s += a[k * 4 + row] * b[c * 4 + k];
                r[c * 4 + row] = s;
            }
        return r;
    }

    /// <summary>A pose that turns (not only moves): its pads and boxes cannot be flattened to one height.</summary>
    static bool PoseTurns(float[] p) =>
        p != null && (Math.Abs(p[1]) > 1e-4f || Math.Abs(p[2]) > 1e-4f || Math.Abs(p[4]) > 1e-4f
                      || Math.Abs(p[6]) > 1e-4f || Math.Abs(p[8]) > 1e-4f || Math.Abs(p[9]) > 1e-4f);

    /// <summary>Whether this surface sits turned right now (tilted in the shape, or opened at an angle).</summary>
    internal bool SurfaceTurnedNow(DisplaySurface surface) => PoseTurns(StillPose(surface));

    /// <summary>A surface in a part that is shut away: nothing placed or taken there.</summary>
    internal bool SurfaceShut(DisplaySurface surface) =>
        surface != null && ((surface.IsMoving && !PaneOpen(surface.MovingPane) && !SurfacesUsableShut(surface.MovingPane)) || SurfaceCovered(surface.Index));

    /// <summary>
    /// frameBoxGroups[pane].surfacesUsableShut: the surfaces on that pane's moving part take items with it shut as
    /// well as open - a window leaf's glass, where a drawer's floor is shut away.
    /// </summary>
    internal bool SurfacesUsableShut(int pane)
    {
        FrameBoxGroup[] groups = SurfaceBehavior?.FrameBoxGroups;
        return groups != null && pane >= 0 && pane < groups.Length && groups[pane].SurfacesUsableShut;
    }

    /// <summary>A surface under a shut lid: a pane whose coversSurfaces lists it is shut.</summary>
    bool SurfaceCovered(int surfaceIndex)
    {
        FrameBoxGroup[] groups = SurfaceBehavior?.FrameBoxGroups;
        if (groups == null) return false;
        for (int g = 0; g < groups.Length; g++)
            if (groups[g].CoversSurfaces is { Length: > 0 } covers && Array.IndexOf(covers, surfaceIndex) >= 0 && !PaneOpen(g)) return true;
        return false;
    }

    bool SlotSurfaceShut(string slotId)
    {
        DisplaySlotId loc = DisplaySlotId.Decode(slotId);
        return SurfaceShut(SurfaceBehavior?.GetSurface(loc?.SurfaceIndex ?? -1));
    }

    /// <summary>
    /// The frame an item's matrix starts from: the block's turn, and on a surface in a moving part, where that part
    /// rests. <paramref name="localOnly"/>: neither (the drawer's animated model - its animation moves them), only a
    /// tilt the surface has in the shape.
    /// </summary>
    Matrixf PlacedFrame(DisplaySurface surface, bool localOnly)
    {
        var m = new Matrixf().Translate(0.5f, 0f, 0.5f);
        if (localOnly)
        {
            if (surface?.RestPose != null) m.Translate(-0.5f, 0f, -0.5f).Mul(surface.RestPose).Translate(0.5f, 0f, 0.5f);
            return m;
        }
        m.RotateYDeg(Block.Shape?.rotateY ?? 0f).RotateY(MeshAngleRad);
        float[] pose = StillPose(surface);
        if (pose != null) m.Translate(-0.5f, 0f, -0.5f).Mul(pose).Translate(0.5f, 0f, 0.5f);
        return m;
    }

    /// <summary>
    /// A point in the block's unturned frame (blocks) taken back to where it would be with the surface's part at rest
    /// in the shape file - the inverse of the still pose (a turn and a move: its transposed turn).
    /// </summary>
    (double x, double y, double z) Unposed(DisplaySurface surface, double x, double y, double z)
    {
        float[] p = StillPose(surface);
        if (p == null) return (x, y, z);
        double dx = x - p[12], dy = y - p[13], dz = z - p[14];
        return (p[0] * dx + p[1] * dy + p[2] * dz, p[4] * dx + p[5] * dy + p[6] * dz, p[8] * dx + p[9] * dy + p[10] * dz);
    }

    /// <summary>
    /// A box on a surface (block units, unturned) where its part rests now - the bounds of its moved corners.
    /// </summary>
    internal Cuboidf PosedBox(Cuboidf box, DisplaySurface surface)
    {
        float[] pose = StillPose(surface);
        if (pose == null) return box;
        float x1 = float.MaxValue, y1 = float.MaxValue, z1 = float.MaxValue, x2 = float.MinValue, y2 = float.MinValue, z2 = float.MinValue;
        foreach (float x in new[] { box.X1, box.X2 })
        foreach (float y in new[] { box.Y1, box.Y2 })
        foreach (float z in new[] { box.Z1, box.Z2 })
        {
            float px = pose[0] * x + pose[4] * y + pose[8] * z + pose[12];
            float py = pose[1] * x + pose[5] * y + pose[9] * z + pose[13];
            float pz = pose[2] * x + pose[6] * y + pose[10] * z + pose[14];
            x1 = Math.Min(x1, px); y1 = Math.Min(y1, py); z1 = Math.Min(z1, pz);
            x2 = Math.Max(x2, px); y2 = Math.Max(y2, py); z2 = Math.Max(z2, pz);
        }
        return new Cuboidf(x1, y1, z1, x2, y2, z2);
    }

    /// <summary>
    /// A box that cannot be aimed at, standing in for one on a shut surface so the box count does not change.
    /// </summary>
    static CuboidfWithId HiddenBox(string id) => new CuboidfWithId(0.5f, 0.5f, 0.5f, 0.5f, 0.5f, 0.5f) { Id = id };

    /// <summary>
    /// The other spaces the block's own boxes reach (an open drawer pulled into the space in front), in a fixed order
    /// so the server and every client list the same boxes in the same order.
    /// </summary>
    List<(int, int, int)> DrawerCells() =>
        autoLayout.Selection.Keys.Where(c => c != (0, 0, 0)).OrderBy(c => c.Item1).ThenBy(c => c.Item2).ThenBy(c => c.Item3).ToList();

    /// <summary>
    /// A pane with outlineParts: EACH name its own outlined box (round that element and everything inside it - two
    /// handles named Handle1 and Handle2 are two boxes, each opening the pane), in the list's order; every other piece
    /// of the pane a box of its own with no outline. A piece inside two named elements goes with the innermost. False
    /// when the pane has no outlineParts (or the model could not be measured).
    /// </summary>
    static bool OutlinedPieces(int pane, bool open, Reach.PaneBoxes panes, FrameBoxGroup group, out List<Cuboidf> outlined, out List<Cuboidf> unoutlined)
    {
        outlined = new List<Cuboidf>();
        unoutlined = new List<Cuboidf>();
        if (group?.OutlineParts is not { Length: > 0 } names || panes == null) return false;
        var parts = open ? panes.OpenNamed : panes.ShutNamed;
        if (pane >= parts.Length || parts[pane].Length == 0) return false;
        var boxes = new Cuboidf[names.Length];
        foreach (var (chain, box) in parts[pane])
        {
            int named = -1;
            for (int c = chain.Length - 1; c >= 0 && named < 0; c--)
                named = Array.FindIndex(names, n => string.Equals(n, chain[c], StringComparison.OrdinalIgnoreCase));
            if (named < 0) { unoutlined.Add(box); continue; }
            Cuboidf b = boxes[named];
            boxes[named] = b == null ? box : new Cuboidf(Math.Min(b.X1, box.X1), Math.Min(b.Y1, box.Y1), Math.Min(b.Z1, box.Z1),
                                                         Math.Max(b.X2, box.X2), Math.Max(b.Y2, box.Y2), Math.Max(b.Z2, box.Z2));
        }
        foreach (Cuboidf b in boxes) if (b != null) outlined.Add(b);
        return true;
    }

    // ── Panes in order (needsOpen) ───────────────────────────────────────────────────────

    /// <summary>Whether this pane can be used now: it has no needsOpen, or the pane it needs is open.</summary>
    bool PaneUsable(int pane)
    {
        FrameBoxGroup[] groups = SurfaceBehavior?.FrameBoxGroups;
        if (groups == null || pane < 0 || pane >= groups.Length) return true;
        int need = groups[pane].NeedsOpen;
        return need < 0 || need == pane || PaneOpen(need);
    }

    /// <summary>Whether a pane that needs this one open is open now.</summary>
    bool HasOpenDependents(int pane)
    {
        FrameBoxGroup[] groups = SurfaceBehavior?.FrameBoxGroups;
        if (groups == null) return false;
        for (int d = 0; d < groups.Length; d++)
            if (d != pane && groups[d].NeedsOpen == pane && PaneOpen(d)) return true;
        return false;
    }

    /// <summary>
    /// Server: shut this pane, after shutting everything that needs it open (and what needs those), each only once the
    /// ones inside it have finished. Returns about how long until this one has finished shutting, in milliseconds.
    /// Every step checks again when it comes round: a pane opened again meanwhile stops the ones it sits in shutting.
    /// </summary>
    int CloseInOrder(int pane, IPlayer byPlayer, int depth = 0)
    {
        FrameBoxGroup[] groups = SurfaceBehavior?.FrameBoxGroups;
        if (groups == null || depth > groups.Length) return 0;
        int wait = 0;
        for (int d = 0; d < groups.Length; d++)
            if (d != pane && groups[d].NeedsOpen == pane && PaneOpen(d)) wait = Math.Max(wait, CloseInOrder(d, byPlayer, depth + 1));
        if (wait <= 0) ShutPaneNow(pane, byPlayer);
        else RegisterDelayedCallback(_ =>
        {
            if (_removed || !PaneOpen(pane) || HasOpenDependents(pane)) return;
            ShutPaneNow(pane, byPlayer);
        }, wait);
        return wait + PaneCloseMs(pane);
    }

    /// <summary>
    /// Server: shut one pane through the ordinary toggle (its own checks), once nothing needs it open.
    /// </summary>
    void ShutPaneNow(int pane, IPlayer byPlayer)
    {
        if (!PaneOpen(pane) || HasOpenDependents(pane)) return;
        TogglePane(pane, byPlayer);
    }

    /// <summary>
    /// About how long a pane's close animation runs, in milliseconds (30 frames a second, its own speed and this side's
    /// setting), plus a little.
    /// </summary>
    int PaneCloseMs(int pane)
    {
        FrameBoxGroup[] groups = SurfaceBehavior?.FrameBoxGroups;
        if (groups == null || pane < 0 || pane >= groups.Length) return 0;
        int frames = Reach.PaneBoxes.AnimationFrames(Api, MeasuredBlock()?.Shape, CloseAnimFor(pane));
        float speed = (UniversalDisplayLibConfig.Current?.AnimationSpeedValue ?? 1f) * (groups[pane].AnimSpeed > 0f ? groups[pane].AnimSpeed : 1f);
        return (int)(frames / 30f / Math.Max(0.05f, speed) * 1000f) + 100;
    }

    /// <summary>
    /// Whether a pane carries a moving surface (its open box is then one box per part, so the pads inside can be
    /// reached).
    /// </summary>
    bool PaneCarriesSurface(int pane)
    {
        DisplaySurface[] surfaces = SurfaceBehavior?.Surfaces;
        if (surfaces == null) return false;
        foreach (DisplaySurface s in surfaces) if (s.IsMoving && s.MovingPane == pane) return true;
        return false;
    }

    // ── Items in the drawer's own animated model ─────────────────────────────────────────────

    /// <summary>
    /// The animated model as the game built it (no items) - the drawer's items are added to a copy of it.
    /// </summary>
    MeshData _animBaseMesh;
    /// <summary>
    /// Client: the drawer's items are in the animated model now, so the block's mesh leaves them out.
    /// </summary>
    volatile bool _drawerItemsInAnim;
    int _drawerMeshQueued;
    bool _drawerMeshWarned;

    /// <summary>Tesselation thread: whether this slot's item is drawn in the drawer's animated model instead.</summary>
    bool SlotInDrawerModel(string slotId)
    {
        if (!_drawerItemsInAnim) return false;
        DisplaySlotId loc = DisplaySlotId.Decode(slotId);
        return SurfaceBehavior?.GetSurface(loc?.SurfaceIndex ?? -1) is { IsMoving: true };
    }

    /// <summary>Any thread: rebuild the drawer's model with its items, on the main thread, once.</summary>
    void QueueDrawerModel()
    {
        if (capi == null || IsEmbedded || SurfaceBehavior is not { HasMovingSurfaces: true }) return;
        if (System.Threading.Interlocked.Exchange(ref _drawerMeshQueued, 1) == 1) return;
        capi.Event.EnqueueMainThreadTask(() =>
        {
            System.Threading.Interlocked.Exchange(ref _drawerMeshQueued, 0);
            RebuildDrawerModel();
        }, "universaldisplaylib-drawer");
    }

    /// <summary>
    /// The animator is gone or about to be replaced: the items go back into the block's mesh until it is rebuilt.
    /// </summary>
    void ForgetDrawerModel()
    {
        _animBaseMesh = null;
        if (_drawerItemsInAnim)
        {
            _drawerItemsInAnim = false;
            if (capi != null && !_removed) MarkMeshesDirty();
        }
    }

    /// <summary>
    /// Client, main thread: the drawer's items put into the drawer's own animated model, so the game draws them with
    /// the drawer - the same light, the same shadows, moving with it frame for frame, and nothing handed between two
    /// drawings when it starts or stops. Each item is placed where it sits on the surface at rest; the animation does
    /// the rest.
    /// </summary>
    void RebuildDrawerModel()
    {
        AnimatableRenderer renderer = animUtil?.renderer;
        MeshData baseMesh = _animBaseMesh;
        DisplaySurface[] surfaces = SurfaceBehavior?.Surfaces;
        if (_removed || renderer == null || baseMesh == null || surfaces == null || renderer.mtmeshrefOpaque == null) return;
        if (!(SurfaceBehavior?.HasMovingSurfaces ?? false)) return;

        try
        {
            int baseVerts = baseMesh.VerticesCount;
            int vpf = Math.Max(1, baseMesh.VerticesPerFace);
            short[] passes = baseMesh.RenderPassesAndExtraBits;
            int tpPass = (int)EnumChunkRenderPass.Transparent;
            // as AnimatableRenderer splits it: its opaque model is every face that is not Transparent
            bool KeepFace(int f) => passes == null || f >= passes.Length || passes[f] != tpPass;

            // geometry first, with the per-vertex extras (joint ids and the like) left out - they are put together
            // below
            MeshData plainBase = WithoutExtras(baseMesh);
            if (ReferenceEquals(plainBase, baseMesh)) plainBase = baseMesh.Clone();
            OneTexturePerFace(plainBase);
            MeshData combined = plainBase.EmptyClone();
            combined.AddMeshData(plainBase, KeepFace);

            var extras = new Extras(baseMesh);
            for (int f = 0; f < baseVerts / vpf; f++)
                if (KeepFace(f)) for (int k = 0; k < vpf; k++) extras.CopyVertex(f * vpf + k);

            bool any = false;
            int items = 0, jointUsed = 0, vertexUsed = -1;
            foreach (var kv in SlotsSnapshot())
            {
                ItemSlot slot = kv.Value;
                if (slot == null || slot.Empty || slot.Itemstack.Collectible?.Code == null) continue;
                if (_floatingSlots.ContainsKey(kv.Key)) continue;
                DisplaySlotId loc = DisplaySlotId.Decode(kv.Key);
                DisplaySurface surface = SurfaceBehavior.GetSurface(loc?.SurfaceIndex ?? -1);
                if (surface == null || !surface.IsMoving) continue;

                int vertex = extras.VertexOfJoint(SurfaceJoint(surface));
                if (vertex < 0)
                {
                    if (!_drawerMeshWarned) Api.Logger.Warning("[UniversalDisplayLib] {0}: no joint found for the moving part around '{1}'; its items are drawn still.", Block.Code, surface.ElementName);
                    _drawerMeshWarned = true;
                    return;
                }

                DisplayableAttributes dattr = BlockBehaviorDisplaySurfaces.GetDisplayableAttributes(slot, DisplayCategoryFor(kv.Key));
                MeshData mesh = GetCachedItemMesh(slot) ?? (dattr == null ? null : GetOrCreateItemMesh(slot, dattr));
                float[] local = BuildSlotMatrix(kv.Key, slot, out _, null, null, null, localOnly: true);
                if (mesh == null || local == null) continue;

                MeshData item = WithoutExtras(mesh);
                if (ReferenceEquals(item, mesh)) item = mesh.Clone();
                item.MatrixTransform(local);
                OneTexturePerFace(item);
                combined.AddMeshData(item);
                for (int v = 0; v < item.VerticesCount; v++) extras.CopyVertex(vertex);
                any = true;
                items++; jointUsed = SurfaceJoint(surface); vertexUsed = vertex;
            }

            extras.PutOn(combined);
            MultiTextureMeshRef made = capi.Render.UploadMultiTextureMesh(combined);
            MultiTextureMeshRef old = renderer.mtmeshrefOpaque;
            renderer.mtmeshrefOpaque = made;
            old?.Dispose();

            bool before = _drawerItemsInAnim;
            _drawerItemsInAnim = true;
            // the block's mesh drops them now that the drawer draws them
            if (!before && any) MarkMeshesDirty();
        }
        catch (Exception e)
        {
            if (!_drawerMeshWarned) Api.Logger.Warning("[UniversalDisplayLib] {0}: could not put the drawer's items into its animated model, they are drawn still: {1}", Block?.Code, e);
            _drawerMeshWarned = true;
        }
    }

    /// <summary>
    /// The joint of the nearest part around the surface that has one (the animator's numbering); 0 when none.
    /// </summary>
    int SurfaceJoint(DisplaySurface surface)
    {
        var animator = animUtil?.animator;
        if (animator == null || surface == null) return 0;
        for (int i = surface.ParentNames.Length - 1; i >= 0; i--)
        {
            int joint = animator.GetPosebyName(surface.ParentNames[i], StringComparison.InvariantCultureIgnoreCase)?.ForElement?.JointId ?? 0;
            if (joint > 0) return joint;
        }
        return 0;
    }

    /// <summary>
    /// A copy without the per-vertex extras (CustomInts / Floats / Shorts / Bytes), or the mesh itself when it has
    /// none.
    /// </summary>
    static MeshData WithoutExtras(MeshData mesh)
    {
        if (mesh.CustomInts == null && mesh.CustomFloats == null && mesh.CustomShorts == null && mesh.CustomBytes == null) return mesh;
        MeshData copy = mesh.Clone();
        copy.CustomInts = null; copy.CustomFloats = null; copy.CustomShorts = null; copy.CustomBytes = null;
        return copy;
    }

    /// <summary>
    /// Every face names its texture page, as merging needs. A liquid container comes with no per-face pages: the whole
    /// item goes on its first page, as the placing ghost does it.
    /// </summary>
    void OneTexturePerFace(MeshData mesh)
    {
        int faces = mesh.VerticesCount / Math.Max(1, mesh.VerticesPerFace);
        if (mesh.TextureIds is { Length: > 0 } && mesh.TextureIndices != null && mesh.TextureIndices.Length >= faces) return;
        int id = mesh.TextureIds is { Length: > 0 } ? mesh.TextureIds[0] : capi.BlockTextureAtlas.AtlasTextures[0].TextureId;
        mesh.TextureIds = new[] { id };
        mesh.TextureIndices = new byte[faces];
    }

    /// <summary>
    /// The animated model's per-vertex extras (the joint each vertex follows, and whatever else the game keeps there),
    /// rebuilt vertex by vertex: the game's own mesh merge does not line them up. An item's vertices copy the extras of
    /// one of the drawer's own vertices, so they follow the drawer's joint.
    /// </summary>
    sealed class Extras
    {
        readonly MeshData source;
        readonly int nInts, nFloats, nShorts, nBytes;
        readonly List<int> ints = new();
        readonly List<float> floats = new();
        readonly List<short> shorts = new();
        readonly List<byte> bytes = new();

        public int IntsPerVertex => nInts;
        public int FloatsPerVertex => nFloats;
        public int ShortsPerVertex => nShorts;
        public int BytesPerVertex => nBytes;

        public Extras(MeshData source)
        {
            this.source = source;
            int v = Math.Max(1, source.VerticesCount);
            nInts = source.CustomInts == null ? 0 : source.CustomInts.Count / v;
            nFloats = source.CustomFloats == null ? 0 : source.CustomFloats.Count / v;
            nShorts = source.CustomShorts == null ? 0 : source.CustomShorts.Count / v;
            nBytes = source.CustomBytes == null ? 0 : source.CustomBytes.Count / v;
        }

        public void CopyVertex(int v)
        {
            for (int j = 0; j < nInts; j++) ints.Add(source.CustomInts.Values[v * nInts + j]);
            for (int j = 0; j < nFloats; j++) floats.Add(source.CustomFloats.Values[v * nFloats + j]);
            for (int j = 0; j < nShorts; j++) shorts.Add(source.CustomShorts.Values[v * nShorts + j]);
            for (int j = 0; j < nBytes; j++) bytes.Add(source.CustomBytes.Values[v * nBytes + j]);
        }

        /// <summary>A vertex of the source whose ints include this joint, or -1.</summary>
        public int VertexOfJoint(int joint)
        {
            if (joint <= 0 || nInts == 0) return -1;
            for (int v = 0; v < source.VerticesCount; v++)
                for (int j = 0; j < nInts; j++)
                    if (source.CustomInts.Values[v * nInts + j] == joint) return v;
            return -1;
        }

        public void PutOn(MeshData mesh)
        {
            if (nInts > 0) { var p = source.CustomInts.EmptyClone(); foreach (int x in ints) p.Add(x); mesh.CustomInts = p; }
            if (nFloats > 0) { var p = source.CustomFloats.EmptyClone(); foreach (float x in floats) p.Add(x); mesh.CustomFloats = p; }
            if (nShorts > 0) { var p = source.CustomShorts.EmptyClone(); foreach (short x in shorts) p.Add(x); mesh.CustomShorts = p; }
            if (nBytes > 0) { var p = source.CustomBytes.EmptyClone(); foreach (byte x in bytes) p.Add(x); mesh.CustomBytes = p; }
        }
    }
}
