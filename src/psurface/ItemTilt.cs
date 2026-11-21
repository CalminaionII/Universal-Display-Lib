using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using ProtoBuf;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace UniversalDisplayLib
{
    /// <summary>
    /// TILT OF A DISPLAYED ITEM - forward / back and sideways, in the item's own frame, after its turn.
    ///
    /// Lives ON THE ITEM like its size (<see cref="ItemScale"/>), for the same reason: every fit and stacking check
    /// gets an item's size through BlockBehaviorDisplaySurfaces.GetDisplayableAttributes, which then hands out the box
    /// round the TILTED item (<see cref="Tilted"/>) - so fitting, stacking, collision, fillers and the server's
    /// outlines follow the tilt with no other change. The model is tilted in BEUniversalDisplay.BuildSlotMatrix round
    /// its own middle and lifted so its lowest point rests on the surface.
    ///
    /// Taken off a display the tilt is always removed (it belongs to how the item sits there), so items stack in an
    /// inventory as before. An item in a player's inventory shows the tilt its player has wound up for the next
    /// placement (<see cref="PlacementTilt"/>).
    /// </summary>
    public static class ItemTilt
    {
        public const string ForwardKey = "udTiltX", SidewaysKey = "udTiltZ";

        /// <summary>The tilt stored on a placed item (degrees), 0 / 0 when none.</summary>
        public static (float Forward, float Sideways) Of(ItemStack stack)
            => (stack?.Attributes?.GetFloat(ForwardKey, 0f) ?? 0f, stack?.Attributes?.GetFloat(SidewaysKey, 0f) ?? 0f);

        /// <summary>
        /// The tilt an item in this slot is shown at: in a player's inventory the pending tilt, else its own.
        /// </summary>
        public static (float Forward, float Sideways) For(ItemSlot slot)
        {
            ItemStack stack = slot?.Itemstack;
            if (stack == null) return (0f, 0f);
            if (slot.Inventory is InventoryBasePlayer owned && owned.Api != null) return PlacementTilt.For(owned.Api, owned.Player);
            return Of(stack);
        }

        public static void Set(ItemStack stack, (float Forward, float Sideways) tilt)
        {
            if (stack?.Attributes == null) return;
            float f = PlacementTilt.Normalise(tilt.Forward), s = PlacementTilt.Normalise(tilt.Sideways);
            if (f == 0f) stack.Attributes.RemoveAttribute(ForwardKey); else stack.Attributes.SetFloat(ForwardKey, f);
            if (s == 0f) stack.Attributes.RemoveAttribute(SidewaysKey); else stack.Attributes.SetFloat(SidewaysKey, s);
        }

        public static void Strip(ItemStack stack)
        {
            stack?.Attributes?.RemoveAttribute(ForwardKey);
            stack?.Attributes?.RemoveAttribute(SidewaysKey);
        }

        public static bool None((float Forward, float Sideways) tilt) => tilt.Forward == 0f && tilt.Sideways == 0f;

        /// <summary>
        /// The display entries whose Size is a tilted box (set by GetDisplayableAttributes, one fresh entry per call).
        /// </summary>
        private static readonly ConditionalWeakTable<DisplayableAttributes, object> tiltedEntries = new();
        private static readonly object Marker = new();

        internal static void MarkTilted(DisplayableAttributes entry)
        {
            if (entry != null) tiltedEntries.AddOrUpdate(entry, Marker);
        }

        /// <summary>This entry's size is the box round a tilted item.</summary>
        public static bool IsTilted(DisplayableAttributes entry) => entry != null && tiltedEntries.TryGetValue(entry, out _);

        /// <summary>
        /// The box the FLOOR checks see for a tilted item: cut off at <paramref name="floor"/> (blocks). The box round
        /// a tilted item reaches further down than the item itself, so a tilted item may be lowered into the floor as
        /// on a shelf - walls, other items and the height limit still hold. Untilted: the box as it is.
        /// </summary>
        public static Cuboidf AboveFloor(Cuboidf box, DisplayableAttributes entry, float floor)
        {
            if (box == null || !IsTilted(entry) || box.Y1 >= floor) return box;
            return new Cuboidf(box.X1, Math.Min(floor, box.Y2), box.Z1, box.X2, box.Y2, box.Z2);
        }

        /// <summary>
        /// The box round a <paramref name="size"/> box tilted forward (round X) and then sideways (round Z), as
        /// BuildSlotMatrix turns it (RotateX then RotateZ in the item's frame). The same one when not tilted.
        /// </summary>
        public static Size3f Tilted(Size3f size, (float Forward, float Sideways) tilt)
        {
            if (size == null || None(tilt)) return size;
            double a = tilt.Forward * GameMath.DEG2RAD, b = tilt.Sideways * GameMath.DEG2RAD;
            double c = Math.Cos(a), s = Math.Sin(a), cb = Math.Cos(b), sb = Math.Sin(b);
            double ex = size.Width / 2.0, ey = size.Height / 2.0, ez = size.Length / 2.0;
            // |RX(a) * RZ(b)| applied to the half extents
            double w = Math.Abs(cb) * ex + Math.Abs(sb) * ey;
            double h = Math.Abs(c * sb) * ex + Math.Abs(c * cb) * ey + Math.Abs(s) * ez;
            double l = Math.Abs(s * sb) * ex + Math.Abs(s * cb) * ey + Math.Abs(c) * ez;
            return new Size3f((float)(2 * w), (float)(2 * h), (float)(2 * l));
        }
    }

    /// <summary>
    /// The tilt a player wants their next placed item at - the tilt twin of <see cref="PlacementScale"/>: the client
    /// owns it and sends it whenever it changes, the server remembers the last one per player, both go back to none
    /// once an item is placed or the held item changes.
    /// </summary>
    public static class PlacementTilt
    {
        /// <summary>
        /// Degrees per wheel notch - the player's TiltStepDegrees (15 by default), clamped as the rotation step is.
        /// </summary>
        public static int Step => Math.Clamp(UniversalDisplayLibConfig.Current?.TiltStepDegrees ?? 15, 5, 90);

        /// <summary>Client side: this player's own pending tilt.</summary>
        public static float LocalForward, LocalSideways;

        private static readonly Dictionary<string, (float, float)> ByPlayer = new();

        /// <summary>Into -180 .. 180 (a full turn either way), rounded to a hundredth; NaN / infinity = 0.</summary>
        public static float Normalise(float deg)
        {
            if (!float.IsFinite(deg)) return 0f;
            float d = ((deg % 360f) + 360f) % 360f;
            if (d > 180f) d -= 360f;
            d = (float)Math.Round(d, 2);
            return d == -180f ? 180f : d;
        }

        public static void Remember(string playerUid, float forward, float sideways)
        {
            if (playerUid == null) return;
            forward = Normalise(forward); sideways = Normalise(sideways);
            if (forward == 0f && sideways == 0f) ByPlayer.Remove(playerUid);
            else ByPlayer[playerUid] = (forward, sideways);
        }

        public static (float Forward, float Sideways) For(ICoreAPI api, IPlayer player)
        {
            if (api?.Side == EnumAppSide.Client)
            {
                var local = (api as ICoreClientAPI)?.World?.Player;
                bool mine = player == null || local == null || player.PlayerUID == local.PlayerUID;
                return mine ? (LocalForward, LocalSideways) : (0f, 0f);
            }
            return player != null && ByPlayer.TryGetValue(player.PlayerUID, out var t) ? t : (0f, 0f);
        }

        /// <summary>
        /// Back to none once an item is placed - one wheel turn, one placement, as with the turn, height and size.
        /// </summary>
        public static void ResetAfterPlacing(ICoreAPI api, IPlayer player)
        {
            if (api?.Side == EnumAppSide.Client)
            {
                LocalForward = LocalSideways = 0f;
                return;
            }
            if (player == null) return;
            ByPlayer.Remove(player.PlayerUID);
            if (player is IServerPlayer sp)
                UniversalDisplayLibMod.ServerChannel?.SendPacket(new PlacementTiltPacket(), sp);
        }

        public static void Forget(string playerUid)
        {
            if (playerUid != null) ByPlayer.Remove(playerUid);
        }

        public static void ForgetAll() => ByPlayer.Clear();
    }

    /// <summary>The tilt this player wants their next placed item at (the tilt twin of PlacementScalePacket).</summary>
    [ProtoContract(ImplicitFields = ImplicitFields.AllPublic)]
    public class PlacementTiltPacket
    {
        public float Forward, Sideways;
    }

    /// <summary>
    /// Tilt an item ALREADY on a surface a step, from the mouse wheel (twin of AdjustStoredItemScalePacket).
    /// </summary>
    [ProtoContract(ImplicitFields = ImplicitFields.AllPublic)]
    public class AdjustStoredItemTiltPacket
    {
        public int X, Y, Z;
        public string SlotId;
        /// <summary>False = forward / back, true = sideways.</summary>
        public bool Sideways;
        public bool Down;
        /// <summary>This player's step, bounded server-side.</summary>
        public int StepDeg;
    }
}
