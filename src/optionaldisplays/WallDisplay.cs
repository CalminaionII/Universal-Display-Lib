using System;
using System.Collections.Generic;
using UniversalDisplayLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace UniversalDisplayLib.OptionalDisplays
{
    /// <summary>
    /// Ground Display on the side and the underside of a block (the place key's toggle click): the item goes onto the
    /// ground pile in the space in front of that face - the one already there, or a new one - on its surface looking
    /// out of that face, so the floor, the walls and the ceiling of one space hold items together (as a chiselled
    /// block's carving). Needs Ground Display content whose pile has walls and a ceiling ("supportPerSurface"); with
    /// older content nothing happens here.
    /// </summary>
    public static class WallDisplay
    {
        /// <summary>The faces a pile's wall or ceiling can be put on: the four sides and the underside.</summary>
        public static bool Handles(BlockFacing face) => face != null && (face.IsHorizontal || face == BlockFacing.DOWN);

        /// <summary>The ground pile, when it carries walls and a ceiling of its own; else null.</summary>
        static Block CombinedPile(IWorldAccessor world)
        {
            Block ground = world.GetBlock(DisplayPlacementSystem.PileCode);
            return ground?.Attributes?["supportPerSurface"].AsBool(false) == true ? ground : null;
        }

        /// <summary>A ground pile with walls and a ceiling in the space in front of this face, if any.</summary>
        static BEUniversalDisplay CombinedPileOn(IBlockAccessor ba, BlockPos wall, BlockFacing face)
        {
            BlockPos at = wall.AddCopy(face);
            Block there = ba.GetBlock(at);
            if (!DisplayPlacementSystem.IsPile(there.Code)) return null;
            return ba.GetBlockEntity(at) is BEUniversalDisplay be && be.SupportPerSurface ? be : null;
        }

        /// <summary>A point on a block's face (that block's own 0-1 units) in the space in front of it.</summary>
        static Vec3d InFront(Vec3d hit, BlockFacing face)
            => new Vec3d(hit.X - face.Normali.X, hit.Y - face.Normali.Y, hit.Z - face.Normali.Z);

        /// <summary>Can a new pile go in the space in front of this face of the block at <paramref name="wall"/>?</summary>
        static bool CanStart(IBlockAccessor ba, Block pile, BlockPos wall, BlockFacing face)
        {
            if (!Handles(face)) return false;
            BlockPos at = wall.AddCopy(face);
            if (ba.GetBlockEntity(wall) is BEUniversalDisplay || ba.GetBlockEntity(at) is BEUniversalDisplay) return false;
            if (ba.GetBlockEntity(wall) is BlockEntityGroundStorage || ba.GetBlockEntity(at) is BlockEntityGroundStorage) return false;
            if (!ba.GetBlock(wall).CanAttachBlockAt(ba, pile, wall, face)) return false;
            return ba.GetBlock(at).Replaceable >= 6000 || DisplayHelpersOnly(ba, at) != null;
        }

        /// <summary>
        /// The displays whose filler is in this space, when that filler is there ONLY for their placing spots and the
        /// outlines of their items (a stand's top item reaching up: the spot to stack on it is in the space above) -
        /// nothing solid and none of their own parts. A pile may take such a space: it then carries their spots
        /// and outlines as guests (as an External Shutter's block carries an open leaf), and the fit checks keep the two
        /// displays' items apart (BEUniversalDisplay.NeighbourItemsInTheWay). Null when the space is not like that.
        /// </summary>
        internal static BEUniversalDisplay[] DisplayHelpersOnly(IBlockAccessor ba, BlockPos at)
        {
            if (ba.GetBlockEntity(at) is not BEAutoBoxesFiller filler) return null;
            if (ba.GetBlock(at, BlockLayersAccess.Fluid).Id != 0) return null;
            var owners = new List<BEUniversalDisplay>();
            foreach (BlockPos who in filler.AllOwners())
            {
                if (BEUniversalDisplay.At(ba, who) is not { } owner || owner.IsEmbedded) return null;
                // its own parts there (a tall window's upper block, an open leaf) keep the space; its items do not -
                // they become the pile's guests, and NeighbourItemsInTheWay keeps the two displays' items apart
                if (owner.FramePartsIn(at)) return null;
                foreach (Cuboidf box in owner.AutoBoxesAt(at))
                    if (DisplaySlotId.Decode((box as CuboidfWithId)?.Id) == null) return null;
                owners.Add(owner);
            }
            return owners.Count > 0 ? owners.ToArray() : null;
        }

        /// <summary>Server: the displays that had a filler here measure again (their filler is gone - the pile
        /// carries their boxes now - or back, when the pile went again).</summary>
        internal static void Remeasure(BEUniversalDisplay[] owners)
        {
            if (owners == null) return;
            foreach (BEUniversalDisplay owner in owners) if (!owner.Removed) owner.AutoBoxesAngleChanged();
        }

        /// <summary>
        /// Server and client: the place key's click on the side of a block. True = handled (the client only says so; the
        /// server makes the pile and places).
        /// </summary>
        public static bool Place(IWorldAccessor world, IPlayer player, ItemSlot slot, BlockSelection sel, bool anyDisplayable)
        {
            if (sel?.Face == null || !Handles(sel.Face) || sel.HitPosition == null) return false;
            if (!DisplayFeatures.Ground(world.Api)) return false;
            Block pile = CombinedPile(world);
            if (pile == null) return false;
            IBlockAccessor ba = world.BlockAccessor;

            // a ground pile with walls already in the space in front: on its surface looking out of this face
            if (CombinedPileOn(ba, sel.Position, sel.Face) is { } shared)
            {
                int side = shared.SurfaceLookingOut(sel.Face);
                return side >= 0 && shared.TryPutAt(player, InFront(sel.HitPosition, sel.Face), side);
            }

            if (!GroundStorageHook.TakesOver(slot, anyDisplayable)) return false;
            if (!CanStart(ba, pile, sel.Position, sel.Face)) return false;
            BlockPos at = sel.Position.AddCopy(sel.Face);
            if (!world.Claims.TryAccess(player, at, EnumBlockAccessFlags.BuildOrBreak)) return false;
            if (world.Side != EnumAppSide.Server) return true;

            // a display's placing spots in this space (a stand's item reaching up): the pile carries them from now on
            BEUniversalDisplay[] sharing = DisplayHelpersOnly(ba, at);
            ba.SetBlock(pile.Id, at);
            if (ba.GetBlockEntity(at) is BEUniversalDisplay made)
            {
                made.MeshAngleRad = 0f;
                made.AutoBoxesAngleChanged();
                made.MarkMeshesDirty();
                made.InvalidateBoxes();
                made.MarkDirty(true);
                Remeasure(sharing);
                int side = made.SurfaceLookingOut(sel.Face);
                if (side >= 0 && made.TryPutAt(player, InFront(sel.HitPosition, sel.Face), side) && !made.Inventory.Empty) return true;
            }
            // nothing went down: no empty pile left behind, and the displays get their filler back
            ba.SetBlock(0, at);
            Remeasure(sharing);
            return true;
        }

        static BEUniversalDisplay phantom;
        static BlockFacing phantomFace;
        static long phantomMade;

        /// <summary>Client: the ghost's target for an aim at the side of a block (GroundGhost.Target).</summary>
        public static bool Target(ICoreClientAPI capi, ItemSlot held, BlockSelection aimed, bool anyDisplayable,
                                  out BEUniversalDisplay target, out BlockSelection onTarget)
        {
            target = null; onTarget = null;
            if (aimed?.Face == null || !Handles(aimed.Face) || aimed.HitPosition == null) return false;
            if (!DisplayFeatures.Ground(capi)) return false;
            Block pile = CombinedPile(capi.World);
            if (pile == null) return false;
            IBlockAccessor ba = capi.World.BlockAccessor;
            Vec3d hit = InFront(aimed.HitPosition, aimed.Face);

            if (CombinedPileOn(ba, aimed.Position, aimed.Face) is { } shared)
            {
                int side = shared.SurfaceLookingOut(aimed.Face);
                if (side < 0 || !GroundStorageHook.TakesOver(held, anyDisplayable)) return false;
                target = shared;
                onTarget = shared.PadSelectionAt(hit, side);
                return onTarget != null;
            }

            if (!GroundStorageHook.TakesOver(held, anyDisplayable)) return false;
            if (!CanStart(ba, pile, aimed.Position, aimed.Face)) return false;

            BlockPos at = aimed.Position.AddCopy(aimed.Face);
            long now = capi.World.ElapsedMilliseconds;
            if (phantom == null || !phantom.Pos.Equals(at) || phantomFace != aimed.Face || now - phantomMade > 1000)
            {
                phantom = BEUniversalDisplay.Phantom(capi, pile, at);
                phantomFace = aimed.Face;
                phantomMade = now;
            }
            target = phantom;
            int newSide = phantom.SurfaceLookingOut(aimed.Face);
            onTarget = newSide >= 0 ? phantom.PadSelectionAt(hit, newSide) : null;
            return onTarget != null;
        }

        public static void Forget() { phantom = null; phantomFace = null; }
    }
}
