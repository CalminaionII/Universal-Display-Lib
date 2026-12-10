using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace UniversalDisplayLib;

public partial class BEUniversalDisplay
{
    public BlockEntity EmbeddedHost { get; private set; }
    public bool IsEmbedded => EmbeddedHost != null;
    public float EmbeddedFloorVoxels { get; set; }
    public System.Func<Cuboidf, bool> EmbeddedRoomCheck { get; set; }
    public const string EmbeddedBoxPrefix = "embedded:";
    public static readonly List<System.Func<IBlockAccessor, BlockPos, BEUniversalDisplay>> DisplayResolvers = new();

    public static BEUniversalDisplay At(IBlockAccessor accessor, BlockPos pos)
    {
        if (pos == null) return null;
        if (accessor.GetBlockEntity(pos) is BEUniversalDisplay direct) return direct;
        foreach (var resolver in DisplayResolvers)
            if (resolver(accessor, pos) is { } display) return display;
        return null;
    }

    public static BEUniversalDisplay Embedded(BlockEntity host, Block displayBlock, ITreeAttribute saved = null)
    {
        var display = new BEUniversalDisplay { EmbeddedHost = host, Block = displayBlock, Pos = host.Pos.Copy() };
        if (saved != null) display.LoadEmbedded(saved, host.Api.World);
        display.Initialize(host.Api);
        return display;
    }

    /// <summary>
    /// Loads an embedded display's saved tree and keeps it at its HOST's position. The tree carries the position it was
    /// saved at (BlockEntity.FromTreeAttributes reads posx/y/z), which after a WorldEdit / schematic paste somewhere
    /// else is the ORIGINAL spot - the display was then drawn in the new block but every click and lookup missed it.
    /// </summary>
    public void LoadEmbedded(ITreeAttribute saved, IWorldAccessor world)
    {
        FromTreeAttributes(saved, world);
        if (EmbeddedHost?.Pos != null) Pos = EmbeddedHost.Pos.Copy();
    }

    public static BEUniversalDisplay EmbeddedPhantom(ICoreClientAPI api, BlockEntity host, Block displayBlock)
    {
        var display = Phantom(api, displayBlock, host.Pos);
        display.EmbeddedHost = host;
        return display;
    }

    // Surface 0 and embeddedFloor remain the exact legacy single-floor storage. New surfaces 1..16 represent voxel
    // floors 0..15; no old slot is renamed.
    public int EmbeddedSurfaceForFloor(float floorVoxels)
    {
        if (!float.IsFinite(floorVoxels)) return -1;
        int floor = (int)Math.Round(floorVoxels);
        if (floor < 0 || floor > 15 || Math.Abs(floorVoxels - floor) > .01f) return -1;
        if (Math.Abs(EmbeddedFloorVoxels - floorVoxels) < .01f
            && SlotsSnapshot().Any(kv => kv.Value is { Empty: false } && DisplaySlotId.Decode(kv.Key)?.SurfaceIndex == 0)) return 0;
        return floor + 1;
    }

    /// <summary>
    /// The surface for a carved face (OptionalDisplays.ChiselFaces): a floor as EmbeddedSurfaceForFloor, a wall or a
    /// ceiling at a whole-voxel depth. -1 when there is no such surface - an older Chiseled Block Display without walls
    /// and ceilings, or a depth between voxels.
    /// </summary>
    public int EmbeddedSurfaceFor(BlockFacing face, float depthVoxels)
    {
        if (face == BlockFacing.UP) return EmbeddedSurfaceForFloor(depthVoxels);
        if (!float.IsFinite(depthVoxels)) return -1;
        int depth = (int)Math.Round(depthVoxels);
        if (Math.Abs(depthVoxels - depth) > .01f) return -1;
        int surface = OptionalDisplays.ChiselFaces.SurfaceFor(face, depth);
        return surface >= 0 && SurfaceBehavior?.GetSurface(surface) is { IsPosed: true } ? surface : -1;
    }

    public bool EmbeddedPlacementFits(DisplaySlotId loc, DisplayableAttributes attr, float rotation, IPlayer player = null)
        => EmbeddedPlacementFitsCore(loc,attr,rotation,player,null,null);

    bool EmbeddedPlacementFitsCore(DisplaySlotId loc, DisplayableAttributes attr, float rotation, IPlayer player,
        string excludeSlot, float? nudgeOverride)
    {
        if (!IsEmbedded && !UnboundedStacking)
        {
            // nearly always nothing else is near enough to matter: answered without a snapshot or a single box
            if (!OtherItemsNearby()) return true;
            var own = SurfaceBehavior?.GetSurface(loc?.SurfaceIndex ?? -1);
            return own == null || attr?.Size == null || !NeighbourItemsInTheWay(loc, own, attr, rotation + SurfaceFacingDeg(own),
                SlotsSnapshot(), nudgeOverride ?? PlacementHeight.For(Api, player ?? (Api as ICoreClientAPI)?.World.Player));
        }
        var surface = SurfaceBehavior?.GetSurface(loc?.SurfaceIndex ?? -1);
        if (surface == null || attr?.Size == null) return false;
        // a pile's wall or ceiling with nothing behind it to hang on (SurfaceSupport)
        if (SurfaceUnheldSide(surface)) return false;
        var slots = SlotsSnapshot();
        if (NeighbourItemsInTheWay(loc, surface, attr, rotation + SurfaceFacingDeg(surface), slots,
                nudgeOverride ?? PlacementHeight.For(Api, player ?? (Api as ICoreClientAPI)?.World.Player))) return false;
        var box = EmbeddedBounds(loc, surface, attr, rotation + SurfaceFacingDeg(surface), slots,
            nudgeOverride ?? PlacementHeight.For(Api, player ?? (Api as ICoreClientAPI)?.World.Player));
        float floor = (surface.VoxelPosition.Y + SupportUnder(loc, surface, attr, slots)) / 16
            + (IsEmbedded && loc.SurfaceIndex == 0 ? EmbeddedFloorVoxels / 16 : 0);
        // a tilted item may go into the floor, as on a shelf (ItemTilt.AboveFloor); walls and other items still count
        var floorBox = ItemTilt.AboveFloor(box, attr, floor);
        // the room checks look where the item really is: on a carved wall or ceiling (or a pile's wall / ceiling) its
        // level box turned onto that surface
        var placed = BlockFrameBox(box, surface);
        var placedAboveFloor = BlockFrameBox(floorBox, surface);
        foreach (var check in PlacementRoomChecks) if (!check(this, placedAboveFloor)) return false;
        if (player != null && !ClaimsAllow(player, placed, surface)) return false;
        // a pile with a floor, walls and a ceiling: the floor's items and the walls' kept apart
        if (!IsEmbedded) return !SupportPerSurface || !OtherSurfaceItemsHit(placed, loc.SurfaceIndex, slots, excludeSlot);
        if (floorBox.Y1 < floor - FitSlack || !InBlockBesidesOutward(placed, surface)
            || EmbeddedRoomCheck?.Invoke(placedAboveFloor) != true) return false;
        if (!ServerRules.ItemOverlapAllowed)
            foreach (var kv in slots)
            {
                if (kv.Value is not { Empty: false } || kv.Key == excludeSlot) continue;
                var otherLoc = DisplaySlotId.Decode(kv.Key);
                if (otherLoc == null) continue;
                // A stack is also an intentional composition: a lowered candle may sit inside the hollow bowl below, as
                // it does on shelves. Item bounding boxes do not describe those hollow interiors.
                if (FreeData(loc.Encoded) != null)
                {
                    if (FreeDescendsFrom(loc.Encoded, kv.Key)) continue;
                }
                else if (otherLoc.Y < loc.Y && SameEmbeddedColumn(loc, otherLoc)) continue;
                var otherSurface = SurfaceBehavior.GetSurface(otherLoc.SurfaceIndex);
                if (otherSurface == null) continue;
                var otherAttr = BlockBehaviorDisplaySurfaces.GetDisplayableAttributes(kv.Value, otherSurface.DisplayCategory);
                if (otherAttr?.Size == null) continue;
                var otherBox = BlockFrameBox(EmbeddedBounds(otherLoc, otherSurface, otherAttr,
                    ItemRotationDeg(kv.Key, otherAttr, otherSurface), slots, null), otherSurface);
                if (EmbeddedItemsOverlap(placed, otherBox)) return false;
            }
        return true;
    }

    public bool UnboundedStacking => Block?.Attributes?["unboundedStacking"].AsBool(false) == true;

    public bool StackTargetFits(DisplaySlotId loc, DisplaySurface surface, DisplayableAttributes attr, float rotation, IPlayer player = null)
    {
        var size = BlockBehaviorDisplaySurfaces.RotatedFootprint(attr.Size, rotation + SurfaceFacingDeg(surface));
        if (loc.X < size.Width / 2 || loc.Z < size.Length / 2
            || loc.X + size.Width / 2 > surface.Size.Width || loc.Z + size.Length / 2 > surface.Size.Length) return false;
        // Preview reads resolved snapshots. Calling ContentCuboids here would resolve the entire inventory every frame
        // just to inspect one stack level.
        if (!ServerRules.ItemOverlapAllowed)
            foreach (var kv in SlotsSnapshot())
            {
                if (kv.Value is not { Empty: false }) continue;
                var other = DisplaySlotId.Decode(kv.Key);
                if (other == null || other.SurfaceIndex != loc.SurfaceIndex || other.Y != loc.Y) continue;
                var data = BlockBehaviorDisplaySurfaces.GetDisplayableAttributes(kv.Value, surface.DisplayCategory);
                if (data?.Size == null) continue;
                var occupied = BlockBehaviorDisplaySurfaces.RotatedFootprint(data.Size, ItemRotationDeg(kv.Key, data, surface));
                if (loc.X + size.Width / 2 > other.X - occupied.Width / 2
                    && loc.X - size.Width / 2 < other.X + occupied.Width / 2
                    && loc.Z + size.Length / 2 > other.Z - occupied.Length / 2
                    && loc.Z - size.Length / 2 < other.Z + occupied.Length / 2) return false;
            }
        return EmbeddedPlacementFits(loc, attr, rotation, player);
    }
    public static bool IsChisellingPair(ItemSlot main, ItemSlot off)
    {
        var first = main?.Itemstack?.Collectible?.GetTool(main);
        var second = off?.Itemstack?.Collectible?.GetTool(off);
        return first == EnumTool.Chisel && second == EnumTool.Hammer
            || first == EnumTool.Hammer && second == EnumTool.Chisel;
    }

    public static bool ChisellingToolsHeld(ItemSlot held, IPlayer player)
        => IsChisellingPair(held, player?.Entity?.LeftHandItemSlot);

    public bool SuppressPlacement(ItemSlot held)
        => SuppressPlacement(held, (Api as ICoreClientAPI)?.World.Player);

    // Also every block on the blocked list (DisplayBlockList): no ghost, no outline, the click is not a put.
    public bool SuppressPlacement(ItemSlot held, IPlayer player)
        => DisplayBlockList.IsBlocked(held) || (IsEmbedded || UnboundedStacking) && ChisellingToolsHeld(held, player);

    bool EmbeddedEditFits(string slotId, float? rotation, float? height, IPlayer player)
    {
        var slots = SlotsSnapshot();
        var slot = slots.FirstOrDefault(kv => kv.Key == slotId).Value;
        var loc = DisplaySlotId.Decode(slotId);
        var surface = SurfaceBehavior?.GetSurface(loc?.SurfaceIndex ?? -1);
        if (surface == null || slot is not { Empty: false }) return false;
        var attr = BlockBehaviorDisplaySurfaces.GetDisplayableAttributes(slot, surface.DisplayCategory);
        if (attr?.Size == null) return false;
        float angle = ItemRotationDeg(slotId, attr, surface);
        if (rotation.HasValue) angle += rotation.Value - ChosenRotationDeg(slotId);
        var box = EmbeddedBounds(loc, surface, attr, angle, slots, height ?? ChosenHeightVoxels(slotId));
        float floor = (surface.VoxelPosition.Y + (loc.SurfaceIndex == 0 ? EmbeddedFloorVoxels : 0)) / 16;
        var floorBox = ItemTilt.AboveFloor(box, attr, floor);
        var placed = BlockFrameBox(box, surface);
        if (floorBox.Y1 < floor || !InBlockBesidesOutward(placed, surface, 0)
            || EmbeddedRoomCheck?.Invoke(BlockFrameBox(floorBox, surface)) != true) return false;
        if (player != null && (!Api.World.Claims.TryAccess(player, Pos, EnumBlockAccessFlags.Use) || !ClaimsAllow(player, placed, surface))) return false;
        if (!ServerRules.ItemOverlapAllowed)
            foreach (var kv in slots)
            {
                if (kv.Key == slotId || kv.Value is not { Empty: false }) continue;
                var other = DisplaySlotId.Decode(kv.Key);
                if (other != null && SameEmbeddedColumn(loc, other)) continue;
                var plane = SurfaceBehavior.GetSurface(other?.SurfaceIndex ?? -1);
                if (plane == null) continue;
                var properties = BlockBehaviorDisplaySurfaces.GetDisplayableAttributes(kv.Value, plane.DisplayCategory);
                if (properties?.Size != null && EmbeddedItemsOverlap(placed, BlockFrameBox(EmbeddedBounds(other, plane, properties,
                    ItemRotationDeg(kv.Key, properties, plane), slots, null), plane))) return false;
            }
        return true;
    }
    public static readonly List<System.Func<BEUniversalDisplay, Cuboidf, bool>> PlacementRoomChecks = new();

    /// <summary>
    /// An item's box (block units) where it really is in this block's frame: on a turned surface - a carved wall or
    /// ceiling, a pile's wall or ceiling, a tilted shelf - its level box turned onto that surface, and with the block's
    /// own turn.
    /// </summary>
    internal Cuboidf BlockFrameBox(Cuboidf box, DisplaySurface surface)
        => box == null ? null : Rotated(surface?.IsPosed == true ? PosedBox(box, surface) : box, null);

    /// <summary>Which way the surface looks out, in the block's unturned frame: 0 x, 1 y, 2 z and the sign.</summary>
    internal (int Axis, int Sign) OutwardOf(DisplaySurface surface)
    {
        float[] pose = surface?.IsPosed == true ? StillPose(surface) : null;
        if (pose == null) return (1, 1);
        // the level surface's up (its y axis) turned by the pose: column 1 of the column-major matrix
        float x = pose[4], y = pose[5], z = pose[6];
        if (Math.Abs(x) >= Math.Abs(y) && Math.Abs(x) >= Math.Abs(z)) return (0, x > 0 ? 1 : -1);
        if (Math.Abs(y) >= Math.Abs(z)) return (1, y > 0 ? 1 : -1);
        return (2, z > 0 ? 1 : -1);
    }

    /// <summary>
    /// An embedded item stays inside its block, except out along the way its surface looks - up from a floor (stacked
    /// into the block above), out from a carved wall into the space in front, down from a ceiling - never back through
    /// the carving or out at the sides.
    /// </summary>
    bool InBlockBesidesOutward(Cuboidf box, DisplaySurface surface, float slack = FitSlack)
    {
        var (axis, sign) = OutwardOf(surface);
        for (int a = 0; a < 3; a++)
        {
            float lo = a == 0 ? box.X1 : a == 1 ? box.Y1 : box.Z1, hi = a == 0 ? box.X2 : a == 1 ? box.Y2 : box.Z2;
            bool loOk = lo >= -slack, hiOk = hi <= 1 + slack;
            if (a == axis ? (sign > 0 ? !loOk : !hiOk) : !(loOk && hiOk)) return false;
        }
        return true;
    }

    /// <summary>The player may use every OTHER space the item reaches out into (the display's own space is checked by
    /// the caller; the space behind the surface - an item sunk into its support - is not asked, as before).</summary>
    bool ClaimsAllow(IPlayer player, Cuboidf box, DisplaySurface surface)
    {
        var (axis, sign) = OutwardOf(surface);
        int x1 = (int)Math.Floor(box.X1 + .0001f), x2 = (int)Math.Ceiling(box.X2 - .0001f);
        int y1 = (int)Math.Floor(box.Y1 + .0001f), y2 = (int)Math.Ceiling(box.Y2 - .0001f);
        int z1 = (int)Math.Floor(box.Z1 + .0001f), z2 = (int)Math.Ceiling(box.Z2 - .0001f);
        for (int x = x1; x < x2; x++)
        for (int y = y1; y < y2; y++)
        for (int z = z1; z < z2; z++)
        {
            if (x == 0 && y == 0 && z == 0) continue;
            int along = axis == 0 ? x : axis == 1 ? y : z;
            if (along * sign < 0) continue;
            if (!Api.World.Claims.TryAccess(player, Pos.AddCopy(x, y, z), EnumBlockAccessFlags.Use)) return false;
        }
        return true;
    }

    internal bool Removed => _removed;

    /// <summary>Does this display's own model (not its stored items) take up part of that space?</summary>
    internal bool FramePartsIn(BlockPos cell)
    {
        var key = (cell.X - Pos.X, cell.Y - Pos.Y, cell.Z - Pos.Z);
        return autoLayout.Collision.TryGetValue(key, out var parts) && parts.Length > 0;
    }

    /// <summary>
    /// SHARED SPACES: would this item run into an item of ANOTHER display in any space it reaches? Two displays can put
    /// items into one space - a pile in the space above a stand carries the stand's spot for stacking on its top
    /// item (WallDisplay), so the stand's stacked items and the wall's items meet there. Both sides ask this, so whichever
    /// is placed second is refused. Boxes are the items' written footprints (as their outlines on the server), in each
    /// display's own block frame, turned and posed as drawn. Off when the server allows items to overlap.
    ///
    /// Asked by every fit check, the placing ghost's several times a frame: the spaces are walked with plain loops and the
    /// other displays' footprints are kept (ItemFootprints), so a check makes one position and the item's own box.
    /// </summary>
    bool NeighbourItemsInTheWay(DisplaySlotId loc, DisplaySurface surface, DisplayableAttributes attr, float rotationDeg,
        KeyValuePair<string, ItemSlot>[] slots, float? nudge)
    {
        if (ServerRules.ItemOverlapAllowed || Api?.World?.BlockAccessor is not { } ba || Pos == null || loc == null) return false;
        Cuboidf box = EmbeddedBounds(loc, surface, attr, rotationDeg, slots, nudge);
        Cuboidf mine = Rotated(surface.IsPosed ? PosedBox(box, surface) : box, null);
        // the spaces it reaches - a reach of less than the fit slack into a space does not count, as AutoBoxes.Cut
        int x1 = (int)Math.Floor(mine.X1 + FitSlack), x2 = (int)Math.Floor(mine.X2 - FitSlack);
        int y1 = (int)Math.Floor(mine.Y1 + FitSlack), y2 = (int)Math.Floor(mine.Y2 - FitSlack);
        int z1 = (int)Math.Floor(mine.Z1 + FitSlack), z2 = (int)Math.Floor(mine.Z2 - FitSlack);
        BlockPos at = Pos.Copy();
        for (int x = x1; x <= x2; x++)
        for (int y = y1; y <= y2; y++)
        for (int z = z1; z <= z2; z++)
        {
            at.Set(Pos.X + x, Pos.Y + y, Pos.Z + z);
            if (OtherItemsIn(ba, at, mine)) return true;
        }
        return false;
    }

    /// <summary>
    /// Is any other display with items close enough (the next spaces round, one below and up to three above - the tall
    /// stands reach two up) that a new item here could meet them? A cheap look before any box is made: false for nearly
    /// every shelf.
    /// </summary>
    bool OtherItemsNearby()
    {
        if (ServerRules.ItemOverlapAllowed || Api?.World?.BlockAccessor is not { } ba || Pos == null) return false;
        BlockPos at = Pos.Copy();
        for (int y = -1; y <= 3; y++)
        for (int x = -1; x <= 1; x++)
        for (int z = -1; z <= 1; z++)
        {
            at.Set(Pos.X + x, Pos.Y + y, Pos.Z + z);
            if (OtherItemsIn(ba, at, null)) return true;
        }
        return false;
    }

    /// <summary>
    /// Another display that may hold items in this space - the one there, the displays it carries boxes for, the owners
    /// of a filler there, those whose stored items reach in - with an item meeting <paramref name="mine"/> (block units,
    /// this block's frame), or with any item at all when it is null.
    /// </summary>
    bool OtherItemsIn(IBlockAccessor ba, BlockPos at, Cuboidf mine)
    {
        BlockEntity entity = ba.GetBlockEntity(at);
        if (entity is BEUniversalDisplay there)
        {
            if (OtherItemsHit(there, mine)) return true;
            foreach (BEUniversalDisplay guest in there.Guests()) if (OtherItemsHit(guest, mine)) return true;
        }
        else if (entity is BEAutoBoxesFiller filler)
        {
            if (filler.Owner != null && OtherItemsHit(At(ba, filler.Owner), mine)) return true;
            foreach (BlockPos who in filler.Sharers) if (OtherItemsHit(At(ba, who), mine)) return true;
        }
        foreach (BEUniversalDisplay reaching in StorageGuestsAt(ba, at)) if (OtherItemsHit(reaching, mine)) return true;
        return false;
    }

    bool OtherItemsHit(BEUniversalDisplay other, Cuboidf mine)
    {
        if (other == null || other == this || other._removed || other.Pos == null) return false;
        if (other.Pos.Equals(Pos) && other.IsEmbedded == IsEmbedded) return false;
        Cuboidf[] theirs = other.ItemFootprints();
        if (mine == null) return theirs.Length > 0;
        float dx = other.Pos.X - Pos.X, dy = other.Pos.Y - Pos.Y, dz = other.Pos.Z - Pos.Z;
        const float e = FitSlack;
        foreach (Cuboidf t in theirs)
            if (mine.X2 > t.X1 + dx + e && mine.X1 < t.X2 + dx - e
                && mine.Y2 > t.Y1 + dy + e && mine.Y1 < t.Y2 + dy - e
                && mine.Z2 > t.Z1 + dz + e && mine.Z1 < t.Z2 + dz - e) return true;
        return false;
    }

    /// <summary>
    /// Each stored item's written footprint, in this block's frame, turned and posed as drawn (none for an item in a shut
    /// drawer). KEPT until the boxes are invalidated (contents, turn, panes, sync - InvalidateBoxes), and remade when the
    /// turn or a pane changes without that; other displays read it every frame while a space is shared.
    /// </summary>
    internal Cuboidf[] ItemFootprints()
    {
        int panes = PaneMask();
        FootprintCache cache = _footprints;
        if (cache != null && cache.Angle == MeshAngleRad && cache.Panes == panes) return cache.Boxes;
        var slots = SlotsSnapshot();
        var list = new List<Cuboidf>();
        foreach (var kv in slots)
        {
            if (kv.Value is not { Empty: false }) continue;
            var loc = DisplaySlotId.Decode(kv.Key);
            var surface = SurfaceBehavior?.GetSurface(loc?.SurfaceIndex ?? -1);
            if (surface == null || SurfaceShut(surface)) continue;
            var attr = BlockBehaviorDisplaySurfaces.GetDisplayableAttributes(kv.Value, surface.DisplayCategory);
            if (attr?.Size == null) continue;
            Cuboidf box = EmbeddedBounds(loc, surface, attr, ItemRotationDeg(kv.Key, attr, surface), slots, null);
            list.Add(Rotated(surface.IsPosed ? PosedBox(box, surface) : box, null));
        }
        Cuboidf[] boxes = list.Count == 0 ? Array.Empty<Cuboidf>() : list.ToArray();
        _footprints = new FootprintCache(boxes, MeshAngleRad, panes);
        return boxes;
    }

    sealed record FootprintCache(Cuboidf[] Boxes, float Angle, int Panes);
    volatile FootprintCache _footprints;

    /// <summary>Which panes are open, as bits (the first 31).</summary>
    int PaneMask()
    {
        bool[] states = paneStates;
        int mask = 0;
        if (states != null) for (int i = 0; i < states.Length && i < 31; i++) if (states[i]) mask |= 1 << i;
        return mask;
    }

    // Index only the cells actually reached. Aiming never scans a tall vertical column or every loaded display. The
    // world accessor separates client/server.
    sealed class ReachedStorageCell
    {
        readonly HashSet<BEUniversalDisplay> owners = new();
        volatile BEUniversalDisplay[] snapshot = Array.Empty<BEUniversalDisplay>();

        void Publish() => snapshot = owners.OrderBy(be => be.Pos.Y)
            .ThenBy(be => be.Pos.X).ThenBy(be => be.Pos.Z).ToArray();

        /// <summary>Taken out of the index once empty: an Add to it then fails and the caller makes a fresh cell.</summary>
        bool dead;

        public bool Add(BEUniversalDisplay owner)
        {
            lock (owners)
            {
                if (dead) return false;
                if (owners.Add(owner)) Publish();
                return true;
            }
        }

        /// <summary>True when that left the cell empty - it is then dead and should leave the index.</summary>
        public bool Remove(BEUniversalDisplay owner)
        {
            lock (owners)
            {
                if (owners.Remove(owner)) Publish();
                if (owners.Count > 0) return false;
                dead = true;
                return true;
            }
        }

        public BEUniversalDisplay[] Read()
        {
            var current = snapshot;
            foreach (var owner in current)
                if (owner._removed)
                {
                    lock (owners)
                    {
                        if (owners.RemoveWhere(be => be._removed) != 0) Publish();
                        return snapshot;
                    }
                }
            return current;
        }
    }

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<IBlockAccessor,
        System.Collections.Concurrent.ConcurrentDictionary<BlockPos, ReachedStorageCell>> embeddedReach = new();

    // Published arrays are read-only, like cached selection boxes. Sorting and allocation happen when ownership
    // changes, rather than on every aim query.
    public static BEUniversalDisplay[] StorageGuestsAt(IBlockAccessor accessor, BlockPos cell)
    {
        if (embeddedReach.TryGetValue(accessor, out var index) && index.TryGetValue(cell, out var owners))
            return owners.Read();
        return Array.Empty<BEUniversalDisplay>();
    }

    void PublishStorageReach(IEnumerable<(int, int, int)> before, IEnumerable<(int, int, int)> after)
    {
        if ((!IsEmbedded && !UnboundedStacking) || Api?.World?.BlockAccessor is not { } accessor || Pos == null) return;
        var index = embeddedReach.GetOrCreateValue(accessor);
        var wanted = after.ToHashSet();
        foreach (var (x, y, z) in before)
            if (!wanted.Contains((x, y, z)) && index.TryGetValue(Pos.AddCopy(x, y, z), out var old))
            {
                // the last one out takes the cell out of the index, so it does not grow with every space ever reached
                if (old.Remove(this))
                    ((ICollection<KeyValuePair<BlockPos, ReachedStorageCell>>)index).Remove(
                        new KeyValuePair<BlockPos, ReachedStorageCell>(Pos.AddCopy(x, y, z), old));
                if (accessor.GetBlockEntity(Pos.AddCopy(x, y, z)) is BEUniversalDisplay host && host != this) host.GuestsChanged();
            }
        foreach (var (x, y, z) in wanted)
        {
            BlockPos cell = Pos.AddCopy(x, y, z);
            // a cell that just died (its last owner left on another thread): out of the index, then a fresh one
            for (int tries = 0; tries < 4; tries++)
            {
                ReachedStorageCell entry = index.GetOrAdd(cell, _ => new());
                if (entry.Add(this)) break;
                ((ICollection<KeyValuePair<BlockPos, ReachedStorageCell>>)index).Remove(
                    new KeyValuePair<BlockPos, ReachedStorageCell>(cell, entry));
            }
        }
    }

    Cuboidf EmbeddedBounds(DisplaySlotId loc, DisplaySurface surface, DisplayableAttributes attr, float rotation,
                          KeyValuePair<string, ItemSlot>[] slots, float? nudge)
    {
        var size = BlockBehaviorDisplaySurfaces.RotatedFootprint(attr.Size, rotation);
        float x = (surface.VoxelPosition.X + loc.X - size.Width / 2) / 16;
        float z = (surface.VoxelPosition.Z + loc.Z - size.Length / 2) / 16;
        float y = (surface.VoxelPosition.Y + SlotRestY(loc, surface, attr, slots, nudge)) / 16;
        return new Cuboidf(x, y, z, x + size.Width / 16, y + size.Height / 16, z + size.Length / 16);
    }

    // Fractional measured heights accumulate along the stack. Computing the next item's bottom and the previous item's
    // top can differ by a float rounding step (e.g. two 1.6-voxel bowls), which is contact rather than penetration. Use
    // the same small tolerance as the native-voxel fit check, in block units.
    internal static bool SameEmbeddedColumn(DisplaySlotId a, DisplaySlotId b)
        => a.SurfaceIndex == b.SurfaceIndex && a.X == b.X && a.Z == b.Z;

    /// <summary>
    /// FIT SLACK. Every fit check lets an item's box reach up to half a voxel into another item, a surface edge, a
    /// carved wall or a block above - measured boxes come out a little larger than what the eye sees. Only the CHECKS
    /// use it; the item is drawn and placed at its own size.
    /// </summary>
    internal const float FitSlackVoxels = .5f;
    internal const float FitSlack = FitSlackVoxels / 16f;

    /// <summary>A footprint as the fit checks see it: half a voxel smaller on every side (never below 0.1).</summary>
    internal static Size3f FitSize(Size3f size) => size == null ? null : new Size3f(
        Math.Max(.1f, size.Width - 2 * FitSlackVoxels), Math.Max(.1f, size.Height - 2 * FitSlackVoxels),
        Math.Max(.1f, size.Length - 2 * FitSlackVoxels));

    internal static bool EmbeddedItemsOverlap(Cuboidf a, Cuboidf b)
    {
        const float epsilon = FitSlack;
        return a.X2 > b.X1 + epsilon && a.X1 < b.X2 - epsilon
            && a.Y2 > b.Y1 + epsilon && a.Y1 < b.Y2 - epsilon
            && a.Z2 > b.Z1 + epsilon && a.Z1 < b.Z2 - epsilon;
    }

    /// <summary>
    /// CHISEL EDITING: every stored item's box in its host block (block units) and whether it stands on the carved
    /// floor itself - an item resting on another item (a stack or free stack) has nothing in the carving to lose.
    /// </summary>
    internal List<(Cuboidf Box, Cuboidf Support)> EmbeddedItemFootprints()
    {
        var result = new List<(Cuboidf, Cuboidf)>();
        var slots = SlotsSnapshot();
        foreach (var kv in slots)
        {
            if (kv.Value is not { Empty: false }) continue;
            var loc = DisplaySlotId.Decode(kv.Key);
            var surface = SurfaceBehavior?.GetSurface(loc?.SurfaceIndex ?? -1);
            if (surface == null) continue;
            var attr = BlockBehaviorDisplaySurfaces.GetDisplayableAttributes(kv.Value, surface.DisplayCategory);
            if (attr?.Size == null) continue;
            var box = EmbeddedBounds(loc, surface, attr, ItemRotationDeg(kv.Key, attr, surface), slots, null);
            // the voxel layer the item stands on (on a wall: the one behind it; on a ceiling: the one above it) - none
            // for an item resting on another
            const float s = FitSlack;
            Cuboidf support = loc.Y == 0 && FreeData(kv.Key) == null
                ? BlockFrameBox(new Cuboidf(box.X1 + s, box.Y1 - 1 / 16f, box.Z1 + s, box.X2 - s, box.Y1, box.Z2 - s), surface)
                : null;
            result.Add((BlockFrameBox(box, surface), support));
        }
        return result;
    }

    public bool EmbeddedItemsIntersect(Cuboidf box)
    {
        var slots = SlotsSnapshot();
        foreach (var kv in slots)
        {
            if (kv.Value is not { Empty: false }) continue;
            var loc = DisplaySlotId.Decode(kv.Key);
            var surface = SurfaceBehavior?.GetSurface(loc?.SurfaceIndex ?? -1);
            if (surface == null) continue;
            var attr = BlockBehaviorDisplaySurfaces.GetDisplayableAttributes(kv.Value, surface.DisplayCategory);
            if (attr?.Size != null && EmbeddedItemsOverlap(box, BlockFrameBox(EmbeddedBounds(loc, surface, attr,
                    ItemRotationDeg(kv.Key, attr, surface), slots, null), surface))) return true;
        }
        return false;
    }

    volatile EmbeddedMesh[] embeddedMeshes = Array.Empty<EmbeddedMesh>();
    bool embeddedDirty = true, embeddedQueued;
    sealed record EmbeddedMesh(MeshData Mesh, ColorMapData? ColorMap, int Lod);
    bool embeddedFailureLogged;

    void QueueEmbeddedMeshes()
    {
        embeddedDirty = true;
        if (capi == null || embeddedQueued || _removed) return;
        embeddedQueued = true;
        capi.Event.EnqueueMainThreadTask(() => { embeddedQueued = false; RefreshEmbeddedMeshes(); }, "udl-embedded-mesh");
    }

    // Host tesselation only consumes this immutable main-thread snapshot. It never resolves collectibles, enumerates
    // the inventory, or creates embedded displays.
    void RefreshEmbeddedMeshes()
    {
        if (!IsEmbedded || capi == null || _removed) return;
        // the levitating display (LevitatingDisplay.cs): start or stop the moving copies first, so the mesh below
        // leaves out the ones drawn moving. Here because this is the embedded display's client tick and runs after
        // every sync.
        UpdateHovers();
        if (!embeddedDirty && meshesGenerated) return;
        try
        {
            var sink = new EmbeddedMeshSink();
            OnTesselation(sink, capi.Tesselator);
            GetSelectionBoxes();
            embeddedMeshes = sink.Meshes.ToArray();
            embeddedDirty = false;
            EmbeddedHost.MarkDirty(true);
        }
        catch (Exception e)
        {
            if (!embeddedFailureLogged) capi.Logger.Warning("[UniversalDisplayLib] Embedded display mesh failed: {0}", e);
            embeddedFailureLogged = true;
        }
    }

    public void AddEmbeddedMeshes(ITerrainMeshPool pool)
    {
        foreach (var part in embeddedMeshes)
        {
            if (part.ColorMap == null) pool.AddMeshData(part.Mesh.Clone(), part.Lod);
            else pool.AddMeshData(part.Mesh.Clone(), part.ColorMap.Value, part.Lod);
        }
    }

    sealed class EmbeddedMeshSink : ITerrainMeshPool
    {
        public readonly List<EmbeddedMesh> Meshes = new();
        public void AddMeshData(MeshData mesh, int lodLevel = 1) => Meshes.Add(new(mesh.Clone(), null, lodLevel));
        public void AddMeshData(MeshData mesh, float[] matrix, int lodLevel = 1)
            => Meshes.Add(new(mesh.Clone().MatrixTransform(matrix), null, lodLevel));
        public void AddMeshData(MeshData mesh, ColorMapData map, int lodLevel = 1)
            => Meshes.Add(new(mesh.Clone(), map, lodLevel));
    }
}
