using System;
using System.Collections.Generic;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;

namespace UniversalDisplayLib
{
    /// <summary>
    /// TURNED WORLDEDIT / SCHEMATIC PASTES. The game turns a block entity's saved tree only when its class is
    /// IRotatable (vsapi BlockSchematic.TransformWhilePacked), the way vanilla turns its own: angle -= degreeRotation
    /// (ground storage).
    /// </summary>
    public partial class BEUniversalDisplay : IRotatable
    {
        public void OnTransformed(IWorldAccessor worldAccessor, ITreeAttribute tree, int degreeRotation,
            Dictionary<int, AssetLocation> oldBlockIdMapping, Dictionary<int, AssetLocation> oldItemIdMapping, EnumAxis? flipAxis)
        {
            // everything else the display keeps (items, their turns, heights, stacks) is in its own frame and turns
            // with it
            float angle = tree.GetFloat("meshAngleRad") - degreeRotation * GameMath.DEG2RAD;
            tree.SetFloat("meshAngleRad", GameMath.Mod(angle, GameMath.TWOPI));
        }
    }

    /// <summary>
    /// A chiselled display (embedded in a vanilla chiselled block) keeps its items in the BLOCK's frame, which the game
    /// turns voxel by voxel: every saved spot is turned round the block centre (8, 8) and every item's own turn with
    /// it.
    /// </summary>
    public static class DisplayTurn
    {
        /// <summary>
        /// A copy of a chiselled display's saved tree, turned. Every key or string value that is a slot id (inventory,
        /// turns, heights, locks, free stacks, haunting) gets its turned spot; the per-slot turns ("rotation") are
        /// added to. Only quarter turns (all a paste does); anything else is left as it is.
        /// </summary>
        public static TreeAttribute TurnEmbedded(TreeAttribute saved, int degreeRotation)
        {
            int quarters = (((-degreeRotation / 90) % 4) + 4) % 4;
            if (degreeRotation % 90 != 0 || quarters == 0) return saved;
            var turned = Remap(saved, id => TurnSlotId(id, quarters));
            // every stored item turns with the block, including items never turned by hand (no entry = 0)
            var old = turned.GetTreeAttribute("rotation");
            var turns = new TreeAttribute();
            foreach (string id in SlotIdsIn(turned))
            {
                float before = old?[id] is FloatAttribute f ? f.value : 0f;
                // in the surface's own frame: a floor's turn, none on a carved wall, the other way on a ceiling
                int surface = DisplaySlotId.Decode(id)?.SurfaceIndex ?? 0;
                int own = OptionalDisplays.ChiselFaces.SpotQuarters(surface, quarters);
                turns[id] = new FloatAttribute((float)GameMath.Mod(before + own * 90f, 360f));
            }
            if (turns.Count > 0) turned["rotation"] = turns;
            return turned;
        }

        /// <summary>The slot ids of the stored items (the inventory's keys that are slot ids).</summary>
        static IEnumerable<string> SlotIdsIn(TreeAttribute tree)
        {
            var found = new HashSet<string>();
            void Walk(ITreeAttribute t)
            {
                foreach (var kv in t)
                {
                    if (DisplaySlotId.Decode(kv.Key) != null && kv.Value is ItemstackAttribute) found.Add(kv.Key);
                    if (kv.Value is ITreeAttribute child) Walk(child);
                }
            }
            Walk(tree);
            return found;
        }

        static TreeAttribute Remap(ITreeAttribute tree, System.Func<string, string> map)
        {
            var copy = new TreeAttribute();
            foreach (var kv in tree)
            {
                string key = DisplaySlotId.Decode(kv.Key) != null ? map(kv.Key) : kv.Key;
                IAttribute value = kv.Value switch
                {
                    ITreeAttribute child => Remap(child, map),
                    StringAttribute s when DisplaySlotId.Decode(s.value) != null => new StringAttribute(map(s.value)),
                    _ => kv.Value
                };
                copy[key] = value;
            }
            return copy;
        }

        /// <summary>
        /// A slot id turned by <paramref name="quarters"/> quarter turns round (8, 8) - the same way RotateY turns the
        /// model (x' = x cos + z sin, z' = -x sin + z cos) with the angle -degreeRotation, as the display's own angle.
        /// </summary>
        public static string TurnSlotId(string id, int quarters)
        {
            var loc = DisplaySlotId.Decode(id);
            if (loc == null) return id;
            // a chiselled block's carved wall goes to the next wall round (same spot on it); a ceiling's spot turns the
            // other way in its own upside-down frame (OptionalDisplays.ChiselFaces)
            int surface = OptionalDisplays.ChiselFaces.TurnedSurface(loc.SurfaceIndex, quarters);
            quarters = OptionalDisplays.ChiselFaces.SpotQuarters(loc.SurfaceIndex, quarters);
            float dx = loc.X - 8f, dz = loc.Z - 8f;
            (float x, float z) = quarters switch
            {
                1 => (8f + dz, 8f - dx),
                2 => (8f - dx, 8f - dz),
                3 => (8f - dz, 8f + dx),
                _ => (loc.X, loc.Z)
            };
            string turned = DisplaySlotId.Encode(surface, (float)Math.Round(x, 3), (float)Math.Round(z, 3), loc.Y);
            return loc.IsPlacedItem ? DisplaySlotId.PlacedPrefix + turned : turned;
        }
    }
}
