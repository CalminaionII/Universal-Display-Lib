using System;
using System.Collections.Generic;
using ProtoBuf;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

namespace UniversalDisplayLib
{
    /// <summary>
    /// SIZE OF A DISPLAYED ITEM.
    ///
    /// The size lives ON THE ITEM, as the stack attribute <see cref="AttributeKey"/>, not in a per-slot table like the
    /// turn and the height: every fit and stacking check gets an item's size through
    /// BlockBehaviorDisplaySurfaces.GetDisplayableAttributes, which sees the slot and its item but not the slot's id,
    /// so the one place that applies the scale there covers fitting, stacking, free-stack rests and embedded displays
    /// alike. The model is scaled in BEUniversalDisplay.BuildSlotMatrix (round the item's bottom centre), never in its
    /// mesh or transform, so the measured item sizes and the mesh cache keep describing the item at its own size.
    ///
    /// An item in a player's inventory is placed at the size its player has wound up for the next placement (<see
    /// cref="PlacementScale"/>); with none wound up, an item that does not stack (a box, a tool) keeps the size it had
    /// on its last display - taking it off leaves the attribute on it - and one that stacks takes the size its player
    /// last gave that kind of item (<see cref="RememberedKey"/> on the player, saved and synced by the game). Taking an
    /// item that stacks off (or breaking the block) removes the attribute, so it stacks in an inventory as before.
    /// </summary>
    public static class ItemScale
    {
        public const string AttributeKey = "udScale";

        /// <summary>The size stored on a placed item, 1 when none.</summary>
        public static float Of(ItemStack stack)
        {
            float s = stack?.Attributes?.GetFloat(AttributeKey, 1f) ?? 1f;
            return s > 0f ? s : 1f;
        }

        /// <summary>
        /// The size an item in this slot is shown at: in a player's inventory the size it would be placed at, else its
        /// own.
        /// </summary>
        public static float For(ItemSlot slot)
        {
            ItemStack stack = slot?.Itemstack;
            if (stack == null) return 1f;
            if (slot.Inventory is InventoryBasePlayer owned && owned.Api != null)
                return ForPlacing(owned.Api, owned.Player, stack);
            if (stack.Attributes?.HasAttribute(AttributeKey) == true) return Of(stack);
            return 1f;
        }

        /// <summary>
        /// The player's sizes per kind of stacking item (item code -> size), on the player entity's WatchedAttributes.
        /// </summary>
        public const string RememberedKey = "udItemSizes";

        /// <summary>
        /// An item that stacks in an inventory - its size cannot stay on it, so the kind's size is remembered instead.
        /// </summary>
        public static bool Stacks(ItemStack stack) => (stack?.Collectible?.MaxStackSize ?? 1) > 1;

        /// <summary>
        /// The size an item is placed at: the size its player wound up for this placement; else the item's own (an item
        /// that does not stack keeps it off the display); else the size its player last gave that kind of item; else 1.
        /// </summary>
        public static float ForPlacing(ICoreAPI api, IPlayer player, ItemStack stack)
        {
            float? pending = PlacementScale.Pending(api, player);
            return pending ?? BaseSize(player, stack);
        }

        /// <summary>The size an item is placed at with nothing wound up: its own, else its kind's remembered size, else
        /// 1. Winding the resize key starts from this.</summary>
        public static float BaseSize(IPlayer player, ItemStack stack)
        {
            if (stack?.Attributes?.HasAttribute(AttributeKey) == true) return Of(stack);
            return Remembered(player, stack) ?? 1f;
        }

        /// <summary>The size this player last gave this kind of (stacking) item, or null.</summary>
        public static float? Remembered(IPlayer player, ItemStack stack)
        {
            if (!Stacks(stack)) return null;
            string code = stack.Collectible.Code?.ToString();
            ITreeAttribute sizes = player?.Entity?.WatchedAttributes?.GetTreeAttribute(RememberedKey);
            if (code == null || sizes == null || !sizes.HasAttribute(code)) return null;
            float v = sizes.GetFloat(code, 1f);
            return v > 0f ? PlacementScale.Clamp(v) : null;
        }

        /// <summary>
        /// Server: remember the size a player gave a stacking item (placed at it, or resized on the display).
        /// </summary>
        public static void Remember(ICoreAPI api, IPlayer player, ItemStack stack, float scale)
        {
            if (api?.Side != EnumAppSide.Server || !Stacks(stack) || player?.Entity?.WatchedAttributes == null) return;
            string code = stack.Collectible.Code?.ToString();
            if (code == null) return;
            var watched = player.Entity.WatchedAttributes;
            ITreeAttribute sizes = watched.GetOrAddTreeAttribute(RememberedKey);
            if (Math.Abs(scale - 1f) < 0.0001f) sizes.RemoveAttribute(code);
            else sizes.SetFloat(code, PlacementScale.Clamp(scale));
            watched.MarkPathDirty(RememberedKey);
        }

        /// <summary>
        /// Taking an item off: one that stacks loses its display size (so it stacks in an inventory); one that does not
        /// keeps it.
        /// </summary>
        public static void StripIfStacks(ItemStack stack)
        {
            if (Stacks(stack)) Strip(stack);
        }

        public static void Set(ItemStack stack, float scale)
        {
            if (stack?.Attributes == null) return;
            if (Math.Abs(scale - 1f) < 0.0001f) stack.Attributes.RemoveAttribute(AttributeKey);
            else stack.Attributes.SetFloat(AttributeKey, scale);
        }

        public static void Strip(ItemStack stack) => stack?.Attributes?.RemoveAttribute(AttributeKey);

        /// <summary>A size scaled by <paramref name="scale"/>, or the same one when 1.</summary>
        public static Size3f Scaled(Size3f size, float scale)
            => size == null || Math.Abs(scale - 1f) < 0.0001f ? size
                : new Size3f(size.Width * scale, size.Height * scale, size.Length * scale);
    }

    /// <summary>
    /// The size a player wants their next placed item at - the scale twin of <see cref="PlacementHeight"/>, and the
    /// same shape for the same reasons: the client owns it and sends it whenever it changes, the server remembers the
    /// last one per player, both go back to 1 once an item is placed or the held item changes.
    /// </summary>
    public static class PlacementScale
    {
        /// <summary>
        /// Per wheel notch - the player's SizeStepPercent (5% by default), clamped as the rotation step is.
        /// </summary>
        public static float Step => Math.Clamp(UniversalDisplayLibConfig.Current?.SizeStepPercent ?? 5, 1, 50) / 100f;

        /// <summary>
        /// How small / big an item may be made. THE SERVER'S NUMBERS WIN, told on join (PlacementLimitsPacket) - the
        /// same reason as PlacementHeight.Limit: the size is stored on the block, so the ghost must not promise a size
        /// the server then pulls back. This side's own config until the server has said.
        /// </summary>
        public static float Min => (ServerMinPercent ?? Math.Clamp(UniversalDisplayLibConfig.Current?.SizeMinPercent ?? 25, 10, 100)) / 100f;
        public static float Max => (ServerMaxPercent ?? Math.Clamp(UniversalDisplayLibConfig.Current?.SizeMaxPercent ?? 200, 100, 400)) / 100f;

        /// <summary>The server's limits once it has told us. Client side only; cleared in StartClientSide.</summary>
        public static int? ServerMinPercent, ServerMaxPercent;

        /// <summary>
        /// Client side: this player's own pending size; 0 = none wound up (the item's own / remembered size is used).
        /// </summary>
        public static float Local = 0f;

        private static readonly Dictionary<string, float> ByPlayer = new();

        /// <summary>Held inside the limits and rounded to a thousandth, so stepping cannot gather float dust.</summary>
        public static float Clamp(float scale) => (float)Math.Round(Math.Clamp(float.IsFinite(scale) ? scale : 1f, Min, Max), 3);   // Math.Clamp lets NaN through

        /// <summary>The server is told a player's pending size; 0 (or less) = none wound up.</summary>
        public static void Remember(string playerUid, float scale)
        {
            if (playerUid == null) return;
            if (!(scale > 0f)) ByPlayer.Remove(playerUid);
            else ByPlayer[playerUid] = Clamp(scale);
        }

        /// <summary>
        /// The size a player has wound up for their next placement, or null when none (100% counts as wound up).
        /// </summary>
        public static float? Pending(ICoreAPI api, IPlayer player)
        {
            if (api?.Side == EnumAppSide.Client)
            {
                var local = (api as ICoreClientAPI)?.World?.Player;
                bool mine = player == null || local == null || player.PlayerUID == local.PlayerUID;
                return mine && Local > 0f ? Clamp(Local) : null;
            }
            return player != null && ByPlayer.TryGetValue(player.PlayerUID, out float v) ? v : null;
        }

        /// <summary>The size for a placement with nothing else to go by: the wound-up size, else 1.</summary>
        public static float For(ICoreAPI api, IPlayer player) => Pending(api, player) ?? 1f;

        /// <summary>
        /// Back to 1 once an item is placed - one wheel-up, one placement, as with the turn and the height.
        /// </summary>
        public static void ResetAfterPlacing(ICoreAPI api, IPlayer player)
        {
            if (api?.Side == EnumAppSide.Client)
            {
                Local = 0f;
                return;
            }
            if (player == null) return;
            ByPlayer.Remove(player.PlayerUID);
            if (player is IServerPlayer sp)
                UniversalDisplayLibMod.ServerChannel?.SendPacket(new PlacementScalePacket { Scale = 0f }, sp);
        }

        public static void ForgetAll() => ByPlayer.Clear();
    }

    /// <summary>
    /// The size this player wants their next placed item at (the scale twin of PlacementHeightPacket).
    /// </summary>
    [ProtoContract(ImplicitFields = ImplicitFields.AllPublic)]
    public class PlacementScalePacket
    {
        /// <summary>The wound-up size; 0 = none.</summary>
        public float Scale;
    }

    /// <summary>
    /// Size an item ALREADY on a surface up or down a step, from the mouse wheel (twin of
    /// AdjustStoredItemHeightPacket).
    /// </summary>
    [ProtoContract(ImplicitFields = ImplicitFields.AllPublic)]
    public class AdjustStoredItemScalePacket
    {
        public int X, Y, Z;
        public string SlotId;
        public bool Down;
    }
}
