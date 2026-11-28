using Vintagestory.API.MathTools;

namespace UniversalDisplayLib.OptionalDisplays
{
    /// <summary>
    /// The Chiseled Block Display's surfaces by number (its shape, made by Chiseled Block Display/tools/make_surfaces.py).
    /// Every surface fills the block and lies at one voxel depth; saved items name their surface by number, so the
    /// numbers never change:
    ///   0 the first floor (old worlds), 1..16 floors at depth 0..15,
    ///   17..80 walls - 16 per side, in the order SOUTH, EAST, NORTH, WEST (the way the carved face looks out),
    ///   81..96 ceilings.
    /// A depth is how many voxels the face is in from the block's edge behind it (a floor: up from the bottom; a ceiling:
    /// down from the top; a wall looking south: in from the north edge). Each wall is the south one turned a quarter
    /// turn further about Y, so a turned paste moves a wall's items to the next wall without changing their spots on it.
    /// </summary>
    public static class ChiselFaces
    {
        public const int Depths = 16;
        public const int FloorBase = 1, WallBase = 17, CeilingBase = 81, Count = 97;
        static readonly BlockFacing[] WallOrder = { BlockFacing.SOUTH, BlockFacing.EAST, BlockFacing.NORTH, BlockFacing.WEST };

        /// <summary>The faces a carved surface can look out of besides a floor: the four sides and the underside.</summary>
        public static bool Handles(BlockFacing face) => face != null && (face.IsHorizontal || face == BlockFacing.DOWN);

        /// <summary>0 x, 1 y, 2 z - the axis the face looks along.</summary>
        public static int Axis(BlockFacing face) => face.Axis == EnumAxis.X ? 0 : face.Axis == EnumAxis.Y ? 1 : 2;

        /// <summary>Does the face look along the positive axis (east, up, south)?</summary>
        public static bool Positive(BlockFacing face) => face.Normali.X + face.Normali.Y + face.Normali.Z > 0;

        public static double Comp(Vec3d v, int axis) => axis == 0 ? v.X : axis == 1 ? v.Y : v.Z;
        public static float Lo(Cuboidf b, int axis) => axis == 0 ? b.X1 : axis == 1 ? b.Y1 : b.Z1;
        public static float Hi(Cuboidf b, int axis) => axis == 0 ? b.X2 : axis == 1 ? b.Y2 : b.Z2;

        /// <summary>The surface number for a face at a whole-voxel depth (0..15), or -1.</summary>
        public static int SurfaceFor(BlockFacing face, int depth)
        {
            if (face == null || depth < 0 || depth >= Depths) return -1;
            if (face == BlockFacing.UP) return FloorBase + depth;
            if (face == BlockFacing.DOWN) return CeilingBase + depth;
            int wall = System.Array.IndexOf(WallOrder, face);
            return wall < 0 ? -1 : WallBase + Depths * wall + depth;
        }

        public static bool IsWall(int surface) => surface >= WallBase && surface < CeilingBase;
        public static bool IsCeiling(int surface) => surface >= CeilingBase && surface < Count;

        /// <summary>The way the surface looks out (UP for the floors and anything not numbered here).</summary>
        public static BlockFacing FaceOf(int surface)
            => IsCeiling(surface) ? BlockFacing.DOWN
             : IsWall(surface) ? WallOrder[(surface - WallBase) / Depths]
             : BlockFacing.UP;

        /// <summary>
        /// The surface a turned paste moves this one to, <paramref name="quarters"/> quarter turns (the turn of
        /// DisplayTurn.TurnSlotId: north goes to west): a wall's items go to the next wall, everything else stays.
        /// </summary>
        public static int TurnedSurface(int surface, int quarters)
        {
            if (!IsWall(surface)) return surface;
            int wall = (surface - WallBase) / Depths, depth = (surface - WallBase) % Depths;
            return WallBase + Depths * (((wall + quarters) % 4 + 4) % 4) + depth;
        }

        /// <summary>
        /// The quarter turns a spot on this surface takes in its own frame for a turned paste: a floor's turn as it is,
        /// none on a wall (its frame turns with the wall), the other way round on a ceiling (it is a floor turned upside
        /// down, so seen from below a turn goes the other way).
        /// </summary>
        public static int SpotQuarters(int surface, int quarters)
            => IsWall(surface) ? 0 : IsCeiling(surface) ? (4 - quarters % 4) % 4 : quarters;
    }
}
