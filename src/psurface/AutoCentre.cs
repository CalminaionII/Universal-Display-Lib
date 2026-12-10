using System;
using System.Runtime.CompilerServices;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace UniversalDisplayLib
{
    /// <summary>
    /// AUTO-CENTRING - an item is drawn round the middle of its own model, its lowest point on the surface, unless its
    /// display transform MOVES it.
    ///
    /// The rule: a transform's rotation and scale always apply; its TRANSLATION decides the
    /// position. No translation (none, or 0 / 0 / 0) - the item is centred on its spot from its measured model, so
    /// a patch only needs a rotation (and a scale). A translation - the author placed it (helmets at head height,
    /// flowers sunk into their pots, any patch made before this) - and that wins, exactly as before. Items with no
    /// display data at all (the "any item" entry) have no transform and are always centred.
    ///
    /// Whichever, the tilts turn round the model's own measured middle (BEUniversalDisplay.ItemMiddle), so a tilt never
    /// swings an item in a wide arc.
    ///
    /// The middle is the measured, VISIBLE extent of the drawn mesh (MeasuredItemSizes, VisibleExtent), kept per item
    /// and category for the session on the client only. Nothing is saved or sent: the server never draws, and the
    /// box it uses is centred on the spot anyway. Applied in BEUniversalDisplay.BuildSlotMatrix before the size, tilt
    /// and turn, so all three go round the item's real middle.
    /// </summary>
    public static class AutoCentre
    {
        /// <summary>Whether a display transform moves the model (a translation other than 0 / 0 / 0).</summary>
        public static bool MovesModel(ModelTransform transform)
        {
            if (transform?.Translation is not { } t) return false;
            const float Tiny = 0.0001f;
            return Math.Abs(t.X) > Tiny || Math.Abs(t.Y) > Tiny || Math.Abs(t.Z) > Tiny;
        }

        static readonly ConditionalWeakTable<DisplayableAttributes, object> marked = new();
        static readonly object Marker = new();

        /// <summary>This entry's model is drawn centred (the "any item" entry, or an entry whose transform does not move it).</summary>
        internal static void Mark(DisplayableAttributes entry)
        {
            if (entry != null) marked.AddOrUpdate(entry, Marker);
        }

        /// <summary>Whether this entry's model is drawn centred (see the class notes).</summary>
        public static bool IsCentred(DisplayableAttributes entry) => entry != null && marked.TryGetValue(entry, out _);
    }
}
