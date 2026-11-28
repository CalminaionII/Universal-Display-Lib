using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace UniversalDisplayLib;

public partial class BEUniversalDisplay
{
    // IDs retain the legacy format; physical height and support are independent of the ID's level. Immutable published
    // maps are safe for mesh/selection readers.
    public static bool FreeStackingEnabled = true;
    sealed record FreeStackData(string Parent, float RestY);
    sealed record FreeProposal(string Slot, FreeStackData Data);
    volatile Dictionary<string, FreeStackData> freeStacks = new();
    volatile FreeProposal freeProposal;

    FreeStackData FreeData(string id)
    {
        if (id == null) return null;
        var map = freeStacks;
        if (map.TryGetValue(id, out var data)) return data;
        var preview = freeProposal;
        return preview?.Slot == id ? preview.Data : null;
    }

    bool FreeDescendsFrom(string child, string ancestor)
    {
        var seen = new HashSet<string>();
        while (child != null && seen.Add(child))
        {
            var record = FreeData(child);
            if (record == null) return false;
            if (record.Parent == ancestor) return true;
            child = record.Parent;
        }
        return false;
    }

    bool HasFreeChildren(string id) => freeStacks.Values.Any(row => row.Parent == id);

    /// <summary>
    /// TOP ITEM FIRST: an item with anything resting on it cannot be taken or raised/lowered until what is on top is
    /// off - free-stacked children, and in older stacks the items above it in its column. Turning it is allowed. Every
    /// display: shelves, windows, ground, carved floors.
    /// </summary>
    bool RefuseFreeSupportEdit(string id)
    {
        var loc = DisplaySlotId.Decode(id);
        bool occupied = HasFreeChildren(id);
        if (!occupied && loc != null)
            foreach (var kv in SlotsSnapshot())
            {
                if (kv.Key == id || kv.Value is not { Empty: false }) continue;
                var other = DisplaySlotId.Decode(kv.Key);
                if (other != null && other.Y > loc.Y && SameEmbeddedColumn(loc, other)) { occupied = true; break; }
            }
        if (occupied) (Api as ICoreClientAPI)?.TriggerIngameError(this, "freestackoccupied",
            Lang.Get("universaldisplaylib:stack-take-top-first"));
        return occupied;
    }

    /// <summary>Ray hit in block coordinates -> display-local voxel coordinates.</summary>
    public Vec3f FreeStackPoint(Vec3d hit, DisplaySurface surface)
    {
        double x = hit.X - .5, z = hit.Z - .5;
        double c = Math.Cos(MeshAngleRad), s = Math.Sin(MeshAngleRad);
        // Same inverse as Rotated(), which publishes selection/collision boxes - then back out of an open drawer
        // (MovingSurfaces.cs)
        var (ux, _, uz) = Unposed(surface, c*x-s*z+.5, hit.Y, s*x+c*z+.5);
        return new Vec3f((float)(ux*16)-surface.VoxelPosition.X, 0,
            (float)(uz*16)-surface.VoxelPosition.Z);
    }

    public bool TryResolveFreeStack(DisplaySlotId aimed, DisplayableAttributes held,
        BlockSelection selection, IPlayer player, out DisplaySlotId target, out float rotation, out bool fits)
    {
        target = null; rotation = 0; fits = false;
        var surface = SurfaceBehavior?.GetSurface(aimed?.SurfaceIndex ?? -1);
        if (surface == null || selection?.HitPosition == null || held?.Size == null
            || !inv.SlotsByslotId.TryGetValue(aimed.Encoded, out var supportSlot) || supportSlot is not { Empty: false }) return false;
        var support = BlockBehaviorDisplaySurfaces.GetDisplayableAttributes(supportSlot, surface.DisplayCategory);
        if (support?.Size == null) return false;
        // Starts FACING THE PLAYER like a first placement, not at the angle of the item below. A turn chosen with
        // Sprint + wheel before placing still wins (ForSurface returns it).
        rotation = PlacementRotation.ForSurface(Api, player, this, surface);
        var point = FreeStackPoint(selection.HitPosition, surface);
        // The fine placement grid (server precise-placement rule); no forced centre snap - unless the player has STACK
        // SNAPPING on (its hotkey): then the centre of the item below. Only the spot changes; turn, tilt, height and
        // size stay the player's.
        float grid = ServerRules.PrecisePlacementOn ? 2f : 1f;
        float x = (float)Math.Round(point.X*grid)/grid, z = (float)Math.Round(point.Z*grid)/grid;
        bool snap = StackSnap.IsOn(Api?.World, player);
        if (snap)
        {
            // SNAPPING ADDS TO THE STACK: aimed at any item of a stack, the new one goes on the centre of its top item.
            // (Without snapping the spot aimed at is the spot - an item already there refuses it, below.)
            var slots = SlotsSnapshot();
            for (int up = 0; up < 64; up++)
            {
                var above = ItemOn(aimed, aimed.X, aimed.Z, slots);
                if (above.Key == null || DisplaySlotId.Decode(above.Key) is not { } aboveLoc) break;
                var aboveAttr = BlockBehaviorDisplaySurfaces.GetDisplayableAttributes(above.Value, surface.DisplayCategory);
                if (aboveAttr?.Size == null) break;
                aimed = aboveLoc;
                support = aboveAttr;
            }
            x = aimed.X; z = aimed.Z;
        }
        // OVERHANG ALLOWED: the item goes where it is aimed on the item below, even if it hangs over its edges - it
        // only has to stay on the display surface and clear of other items (FreePlacementFits). IDs must not contain
        // negative coordinates (legacy decoder uses '-').
        x = Math.Max(0, x); z = Math.Max(0, z);
        target = new DisplaySlotId { SurfaceIndex=aimed.SurfaceIndex, X=x, Z=z, Y=aimed.Y+1, IsPlacedItem=true };
        while (inv.SlotsByslotId.TryGetValue(target.Encoded, out var occupied) && occupied is { Empty: false }) target=target.UpCopy();
        float rest = SlotRestY(aimed, surface, support) + support.Size.Height;
        freeProposal = new FreeProposal(target.Encoded, new FreeStackData(aimed.Encoded, rest));
        fits = FreePlacementFits(target, held, rotation, PlacementHeight.For(Api, player), player);
        // SAME SPOT AS AN ITEM ALREADY ON IT: refused even when items may overlap - the new one would be inside it,
        // where it could never be clicked again and nothing under it could be taken off. (With snapping the walk above
        // has already gone to the top, so this is the aim-where-you-place case.)
        if (fits && ItemOn(aimed, x, z, SlotsSnapshot()).Key != null) fits = false;
        return true;
    }

    /// <summary>
    /// The item already resting on <paramref name="support"/> at this spot (its surface's voxels), or a default pair: a
    /// free-stacked one with that support, or in an older stack the item straight above it in its column.
    /// <paramref name="slots"/>: a snapshot - the ghost asks this off the main thread, where the live SlotsByslotId must
    /// not be walked.
    /// </summary>
    KeyValuePair<string, ItemSlot> ItemOn(DisplaySlotId support, float x, float z, KeyValuePair<string, ItemSlot>[] slots)
    {
        var map = freeStacks;
        foreach (var kv in slots)
        {
            if (kv.Value is not { Empty: false }) continue;
            var other = DisplaySlotId.Decode(kv.Key);
            if (other == null || other.SurfaceIndex != support.SurfaceIndex
                || Math.Abs(other.X - x) > .01f || Math.Abs(other.Z - z) > .01f) continue;
            if (map.TryGetValue(kv.Key, out var row) ? row.Parent == support.Encoded : other.Y == support.Y + 1) return kv;
        }
        return default;
    }

    bool FreePlacementFits(DisplaySlotId loc, DisplayableAttributes attr, float rotation, float nudge, IPlayer player)
    {
        var record = FreeData(loc?.Encoded);
        var surface = SurfaceBehavior?.GetSurface(loc?.SurfaceIndex ?? -1);
        if (record == null || surface == null || attr?.Size == null
            || !inv.SlotsByslotId.TryGetValue(record.Parent, out var parentSlot) || parentSlot is not { Empty:false }) return false;
        var parent = BlockBehaviorDisplaySurfaces.GetDisplayableAttributes(parentSlot, surface.DisplayCategory);
        if (parent?.Size == null) return false;
        var size = BlockBehaviorDisplaySurfaces.RotatedFootprint(attr.Size, rotation + SurfaceFacingDeg(surface));
        if (loc.X-size.Width/2 < -FitSlackVoxels || loc.Z-size.Length/2 < -FitSlackVoxels
            || loc.X+size.Width/2 > surface.Size.Width+FitSlackVoxels || loc.Z+size.Length/2 > surface.Size.Length+FitSlackVoxels
            || (!UnboundedStacking && record.RestY >= surface.Size.Height)) return false;
        var slots = SlotsSnapshot();
        var candidate = EmbeddedBounds(loc, surface, attr, rotation+SurfaceFacingDeg(surface), slots, nudge);
        if (ItemTilt.AboveFloor(candidate, attr, surface.VoxelPosition.Y/16f).Y1 < surface.VoxelPosition.Y/16f-.0001f) return false;
        if (!ServerRules.ItemOverlapAllowed)
            foreach (var kv in slots)
            {
                if (kv.Value is not { Empty:false } || kv.Key==loc.Encoded || FreeDescendsFrom(loc.Encoded, kv.Key)) continue;
                var other=DisplaySlotId.Decode(kv.Key);
                var plane=SurfaceBehavior.GetSurface(other?.SurfaceIndex ?? -1);
                if (plane==null) continue;
                var properties=BlockBehaviorDisplaySurfaces.GetDisplayableAttributes(kv.Value, plane.DisplayCategory);
                if (properties?.Size!=null && EmbeddedItemsOverlap(candidate, EmbeddedBounds(other,plane,properties,
                    ItemRotationDeg(kv.Key,properties,plane),slots,null))) return false;
            }
        // Native carved voxels, shared-space room checks and claims stay authoritative.
        return EmbeddedPlacementFitsCore(loc,attr,rotation,player,loc.Encoded,nudge);
    }

    bool TryPutFreeStack(IPlayer player, BlockSelection selection, DisplaySlotId aimed, DisplayableAttributes held)
    {
        if (!TryResolveFreeStack(aimed,held,selection,player,out var target,out float rotation,out bool fits)) return false;
        if (!fits)
        {
            (Api as ICoreClientAPI)?.TriggerIngameError(this,"freestackfit",Lang.Get("universaldisplaylib:stack-needs-space"));
            return true;
        }
        var proposal=freeProposal;
        // Publish metadata BEFORE PlaceItem publishes meshes/save/light state.
        var before=freeStacks;
        freeStacks=new Dictionary<string,FreeStackData>(before) { [target.Encoded]=proposal.Data };
        bool placed=PlaceItem(player,player.InventoryManager.ActiveHotbarSlot,target.Encoded,(int)Math.Round(rotation));
        if (!placed) freeStacks=before;
        freeProposal=null;
        return placed;
    }

    void ForgetFreeStack(string id)
    {
        var next=new Dictionary<string,FreeStackData>(freeStacks); next.Remove(id); freeStacks=next; freeProposal=null;
    }

    void WriteFreeStacks(ITreeAttribute tree)
    {
        if (freeStacks.Count==0) { tree.RemoveAttribute("freeStacking"); return; }
        var saved=new TreeAttribute();
        foreach(var row in freeStacks)
        {
            var entry=new TreeAttribute(); entry.SetString("support",row.Value.Parent); entry.SetFloat("restY",row.Value.RestY); saved[row.Key]=entry;
        }
        tree["freeStacking"]=saved;
    }

    void ReadFreeStacks(ITreeAttribute tree)
    {
        var next=new Dictionary<string,FreeStackData>();
        if (tree.GetTreeAttribute("freeStacking") is { } saved)
            foreach(var row in saved)
                if (row.Value is ITreeAttribute entry)
                {
                    string parent=entry.GetString("support"); float y=entry.GetFloat("restY",float.NaN);
                    if (DisplaySlotId.Decode(row.Key)!=null && DisplaySlotId.Decode(parent)!=null && row.Key!=parent && float.IsFinite(y) && y>=0)
                        next[row.Key]=new FreeStackData(parent,y);
                }
        freeStacks=next; freeProposal=null;
    }
}
