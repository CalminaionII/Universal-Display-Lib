using System;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace UniversalDisplayLib;

/// <summary>
/// SUPPORT PER SURFACE (block attribute "supportPerSurface": true - Ground Display's ground pile): one display in one
/// space with a floor, walls round its edges and a ceiling, each held up by its own neighbour - the floor by the block
/// below (as needsSupport always did), a wall by the block behind it, the ceiling by the block above. A wall or ceiling
/// with nothing to hold it takes nothing; when a neighbour stops holding, only that surface's
/// items drop, and the pile goes once it is empty (removeWhenEmpty).
/// </summary>
public partial class BEUniversalDisplay
{
    internal bool SupportPerSurface => Block?.Attributes?["supportPerSurface"].AsBool(false) == true;

    /// <summary>
    /// Placed as a chiselled display is: no placing spots of its own - the aim reaches the faces of the blocks round
    /// the space (the floor below, a wall, the ceiling) and GroundStorageHook / WallDisplay put the item on this pile
    /// at that point; only the items can be aimed at (stack, take), never hidden while placing.
    /// </summary>
    internal bool PlacedByBlockFaces => SupportPerSurface;

    /// <summary>The way the surface looks out in the world - its own turn and the block's.</summary>
    internal BlockFacing OutwardFacing(DisplaySurface surface)
    {
        var (axis, sign) = OutwardOf(surface);
        float ox = axis == 0 ? sign : 0, oy = axis == 1 ? sign : 0, oz = axis == 2 ? sign : 0;
        Cuboidf p = Rotated(new Cuboidf(.5f + .4f * ox, .5f + .4f * oy, .5f + .4f * oz, .5f + .4f * ox, .5f + .4f * oy, .5f + .4f * oz), null);
        double dx = p.X1 - .5, dy = p.Y1 - .5, dz = p.Z1 - .5;
        if (Math.Abs(dy) >= Math.Abs(dx) && Math.Abs(dy) >= Math.Abs(dz)) return dy > 0 ? BlockFacing.UP : BlockFacing.DOWN;
        if (Math.Abs(dx) >= Math.Abs(dz)) return dx > 0 ? BlockFacing.EAST : BlockFacing.WEST;
        return dz > 0 ? BlockFacing.SOUTH : BlockFacing.NORTH;
    }

    /// <summary>The surface of this display that looks out of <paramref name="face"/> (a wall or the ceiling), or -1.</summary>
    internal int SurfaceLookingOut(BlockFacing face)
    {
        var surfaces = SurfaceBehavior?.Surfaces;
        if (surfaces == null || face == null) return -1;
        foreach (DisplaySurface s in surfaces)
            if (s.IsPosed && OutwardFacing(s) == face) return s.Index;
        return -1;
    }

    /// <summary>
    /// Is this surface held up by its neighbour? Always true without supportPerSurface. The floor by the block below
    /// (with followSupport anything with a collision box, else a block whose top things attach to - as needsSupport);
    /// a wall or the ceiling by the block it lies against.
    /// </summary>
    internal bool SurfaceHeld(DisplaySurface surface)
    {
        if (!SupportPerSurface || surface == null || Api?.World?.BlockAccessor is not { } ba || Pos == null) return true;
        BlockFacing behind = surface.IsPosed ? OutwardFacing(surface).Opposite : BlockFacing.DOWN;
        BlockPos at = Pos.AddCopy(behind);
        Block block = ba.GetBlock(at);
        if (block == null) return false;
        if (behind == BlockFacing.DOWN && FollowSupport) return block.GetCollisionBoxes(ba, at)?.Length > 0;
        return block.CanAttachBlockAt(ba, Block, at, behind.Opposite);
    }

    /// <summary>A wall or ceiling with nothing to hold it takes nothing. The floor keeps its old
    /// rules (it may carry another display's spots - WallDisplay.DisplayHelpersOnly).</summary>
    internal bool SurfaceUnheldSide(DisplaySurface surface) => SupportPerSurface && surface?.IsPosed == true && !SurfaceHeld(surface);

    /// <summary>Server: <paramref name="changed"/> (a neighbour) changed - the items of the surfaces it held drop if it
    /// no longer holds them (only those: a floor carrying a stand's spots keeps the old rule, the block below); the pile
    /// goes if that left it empty.</summary>
    internal void DropUnheldSurfaces(BlockPos changed)
    {
        if (!SupportPerSurface || Api?.Side != EnumAppSide.Server || SurfaceBehavior?.Surfaces is not { } surfaces || changed == null) return;
        bool dropped = false;
        foreach (DisplaySurface s in surfaces)
        {
            BlockFacing behind = s.IsPosed ? OutwardFacing(s).Opposite : BlockFacing.DOWN;
            if (!Pos.AddCopy(behind).Equals(changed)) continue;
            if (!SurfaceHeld(s)) dropped |= DropSurfaceItems(s.Index);
        }
        if (!dropped) return;
        OnContentsChanged();
        MarkDirty(true);
        RemoveIfEmpty();
    }

    /// <summary>Server: every item on one surface dropped into the world (with its stacks), as breaking the block
    /// would.</summary>
    bool DropSurfaceItems(int surfaceIndex)
    {
        bool any = false;
        foreach (var kv in SlotsSnapshot())
        {
            if (kv.Value is not { Empty: false } || DisplaySlotId.Decode(kv.Key)?.SurfaceIndex != surfaceIndex) continue;
            ItemSlot slot = inv[kv.Key];
            ItemStack stack = slot?.Itemstack;
            if (stack == null) continue;
            slot.Itemstack = null;
            ItemScale.StripIfStacks(stack);
            ItemTilt.Strip(stack);
            Api.World.SpawnItemEntity(stack, Pos.ToVec3d().Add(.5, .5, .5));
            customRotationDegBySlot?.Remove(kv.Key);
            customHeightBySlot?.Remove(kv.Key);
            if (freeStacks.ContainsKey(kv.Key)) ForgetFreeStack(kv.Key);
            any = true;
        }
        return any;
    }

    /// <summary>
    /// Would an item (block-frame box) on one surface meet an item on ANOTHER surface of this display - the floor's
    /// pot and the wall's painting of one pile? Items on the same surface keep the checks they always had.
    /// </summary>
    bool OtherSurfaceItemsHit(Cuboidf placed, int surfaceIndex, System.Collections.Generic.KeyValuePair<string, ItemSlot>[] slots, string excludeSlot)
    {
        if (ServerRules.ItemOverlapAllowed || placed == null) return false;
        foreach (var kv in slots)
        {
            if (kv.Value is not { Empty: false } || kv.Key == excludeSlot) continue;
            var other = DisplaySlotId.Decode(kv.Key);
            if (other == null || other.SurfaceIndex == surfaceIndex) continue;
            var plane = SurfaceBehavior?.GetSurface(other.SurfaceIndex);
            if (plane == null) continue;
            var attr = BlockBehaviorDisplaySurfaces.GetDisplayableAttributes(kv.Value, plane.DisplayCategory);
            if (attr?.Size == null) continue;
            if (EmbeddedItemsOverlap(placed, BlockFrameBox(EmbeddedBounds(other, plane, attr,
                    ItemRotationDeg(kv.Key, attr, plane), slots, null), plane))) return true;
        }
        return false;
    }
}
