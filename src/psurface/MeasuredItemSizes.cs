using System;
using System.Collections.Concurrent;
using ProtoBuf;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace UniversalDisplayLib
{
    /// <summary>A client's measurement of an item's drawn size on one display category, for the server.</summary>
    [ProtoContract(ImplicitFields = ImplicitFields.AllPublic)]
    public class MeasuredItemSizePacket
    {
        public string Key;
        public float Width, Height, Length;
        /// <summary>Measured from the ordinary model drawn while the item's own was still being built.</summary>
        public bool StandIn;
    }

    /// <summary>
    /// MEASURED FOOTPRINTS - an item's size for FITTING and STACKING is taken from what is drawn, so a patch no longer
    /// needs to write one.
    ///
    /// The client measures the item's mesh with its display transform applied (the exact mesh it draws on that
    /// category): width and length are its extent across, height is how high its top sits above the surface - the stack
    /// pitch. The server never draws items, so each client sends what it measured, once per item and category; the
    /// server keeps the first it is sent. Until the server has one, it uses the written size (or the default), as
    /// before.
    ///
    /// Not measured - the written size stays:
    ///   * an entry with "outline": "size" (crossed-plane plants, whose model is a whole block of see-through sheet),
    ///   * chiselled blocks, which already measure their own size from their voxels,
    ///   * a size being tuned in .udedit (that override is applied after this).
    /// An item still needs a displayable entry to be placeable at all; only the size can be left out of it.
    ///
    /// STAND-IN SIZES: an item that builds its own mesh (IContainedMeshSource) can return null while that mesh is not
    /// ready, and the display draws the item's ordinary model meanwhile. A size measured from that is kept as a
    /// STAND-IN: used until the real mesh is measured, which then replaces it on both sides, once. A real size is never
    /// replaced, and an item whose own mesh never comes keeps the stand-in, which is then simply what it looks like.
    /// </summary>
    public static class MeasuredItemSizes
    {
        static readonly ConcurrentDictionary<string, Size3f> sizes = new();
        static readonly ConcurrentDictionary<string, byte> sent = new();
        static readonly ConcurrentDictionary<string, byte> standIns = new();
        /// <summary>
        /// CLIENT: the drawn mesh's own extent (blocks, before it is placed), under the same key as its size - where its
        /// middle is, for auto-centring and for tilting round that middle (AutoCentre). Never sent: the server does not
        /// draw.
        /// </summary>
        static readonly ConcurrentDictionary<string, Cuboidf> extents = new();

        /// <summary>Clear on world start - a static outlives the world it describes.</summary>
        public static void ForgetAll()
        {
            sizes.Clear();
            extents.Clear();
            sent.Clear();
            standIns.Clear();
            lock (storeLock) budgets.Clear();
        }

        static string KeyOf(ItemSlot slot, string category)
        {
            CollectibleObject c = slot?.Itemstack?.Collectible;
            if (c?.Code == null) return null;
            // a worn-shape item's look (WornShapeMesh): a backpack with pouches gets its own footprint
            string look = WornShapeMesh.LookKey(slot.Itemstack);
            return c.Code + "|" + (BlockBehaviorDisplaySurfaces.TypedKeyOf(slot) ?? "") + (look != null ? "|" + look : "")
                   + "|" + (category ?? BlockBehaviorDisplaySurfaces.DefaultDisplayCategory);
        }

        /// <summary>Whether this item's size on this category comes from its model at all.</summary>
        public static bool Applies(ItemSlot slot, string category)
        {
            if (slot?.Itemstack?.Collectible == null) return false;
            if (slot.Itemstack.Block is BlockMicroBlock) return false;
            return !BlockBehaviorDisplaySurfaces.OutlineFromSize(slot, category);
        }

        /// <summary>Both sides: the measured size, if one is known.</summary>
        public static bool TryGet(ItemSlot slot, string category, out Size3f size)
        {
            size = null;
            if (sizes.IsEmpty || !Applies(slot, category)) return false;
            string key = KeyOf(slot, category);
            return key != null && sizes.TryGetValue(key, out size);
        }

        /// <summary>
        /// Client (transform editor): forget what was measured for every look and category of this item, so it is
        /// measured again as it is drawn now - a turn changes its size and middle. In single player the server shares
        /// these and takes the new size from the next report; a dedicated server keeps the first one it was sent.
        /// </summary>
        public static void ForgetItem(CollectibleObject collectible)
        {
            if (collectible?.Code == null) return;
            string prefix = collectible.Code + "|";
            lock (storeLock)
            {
                foreach (string key in sizes.Keys) if (key.StartsWith(prefix, StringComparison.Ordinal)) sizes.TryRemove(key, out _);
                foreach (string key in standIns.Keys) if (key.StartsWith(prefix, StringComparison.Ordinal)) standIns.TryRemove(key, out _);
            }
            foreach (string key in extents.Keys) if (key.StartsWith(prefix, StringComparison.Ordinal)) extents.TryRemove(key, out _);
            foreach (string key in sent.Keys) if (key.StartsWith(prefix, StringComparison.Ordinal)) sent.TryRemove(key, out _);
            BlockBehaviorDisplaySurfaces.BumpGeneration();
        }

        /// <summary>
        /// Client: the drawn mesh's own extent (blocks), if it has been measured - see <see cref="extents"/>.
        /// </summary>
        public static bool TryGetExtent(ItemSlot slot, string category, out Cuboidf extent)
        {
            extent = null;
            if (extents.IsEmpty || !Applies(slot, category)) return false;
            string key = KeyOf(slot, category);
            return key != null && extents.TryGetValue(key, out extent);
        }

        /// <summary>
        /// Client: measure <paramref name="mesh"/> - the item's display mesh for <paramref name="category"/>, transform
        /// applied, before it is placed in a slot - and remember it. Returns true when this is a NEW size (callers
        /// redraw). Any thread.
        /// <paramref name="standIn"/>: the mesh is the ordinary model drawn while the item's own is not built yet.
        /// </summary>
        public static bool Measure(ICoreClientAPI capi, ItemSlot slot, string category, MeshData mesh, bool standIn = false)
        {
            if (capi == null || mesh?.xyz == null || mesh.VerticesCount == 0 || !Applies(slot, category)) return false;
            string key = KeyOf(slot, category);
            if (key == null) return false;
            // known already - unless what is known is a stand-in and this is the real thing
            if (sizes.ContainsKey(key) && (standIn || !standIns.ContainsKey(key))) return false;

            Cuboidf b = BEUniversalDisplay.MeshBounds(mesh, Identity);
            if (b == null) return false;
            // An auto-centred item (AutoCentre) rests its lowest point on the surface, so its height is its whole
            // extent; any other is drawn where its model puts it, so its height is how high its top sits.
            bool centred = BlockBehaviorDisplaySurfaces.CentresModel(slot, category);
            float height = centred ? b.Y2 - b.Y1 : b.Y2;
            var size = new Size3f(Clean((b.X2 - b.X1) * 16f), Clean(height * 16f), Clean((b.Z2 - b.Z1) * 16f));
            if (!Store(key, size, standIn)) return false;
            extents[key] = b;   // after the size is kept: a stand-in's extent is replaced with its size

            if (sent.TryAdd(standIn ? key + "|standin" : key, 0))
            {
                var packet = new MeasuredItemSizePacket { Key = key, Width = size.Width, Height = size.Height, Length = size.Length, StandIn = standIn };
                capi.Event.EnqueueMainThreadTask(() =>
                {
                    UniversalDisplayLibMod.ClientChannel?.SendPacket(packet);
                    BlockBehaviorDisplaySurfaces.BumpGeneration();
                }, "universaldisplaylib-measuredsize");
            }
            return true;
        }

        /// <summary>
        /// Server: a client's measurement. The first one for an item and category stands - except a stand-in, which the
        /// first real one replaces.
        /// </summary>
        public static void Receive(IServerPlayer player, MeasuredItemSizePacket packet)
        {
            if (packet?.Key == null || packet.Key.Length > 400) return;
            if (!Sane(packet.Width) || !Sane(packet.Height) || !Sane(packet.Length)) return;
            // A key a client sends must name an item this server actually has, and there is a ceiling on how many are
            // kept: otherwise a buggy or hostile client could fill the server's memory with made-up keys, each one
            // making every loaded display rebuild its boxes.
            if (sizes.Count >= MaxServerSizes && !sizes.ContainsKey(packet.Key)) return;
            if (!NamesRealItem(player?.Entity?.World, packet.Key)) return;
            // a size already settled changes nothing, so it costs the player nothing either
            if (sizes.ContainsKey(packet.Key) && !standIns.ContainsKey(packet.Key)) return;
            if (!MayReport(player?.PlayerUID)) return;
            if (Store(packet.Key, new Size3f(packet.Width, packet.Height, packet.Length), packet.StandIn))
            {
                CountReport(player?.PlayerUID);
                BlockBehaviorDisplaySurfaces.BumpGeneration();
                BEUniversalDisplay.ItemSizesChanged();   // a taller stack may now reach the space above (fillers)
            }
        }

        /// <summary>
        /// Both sides: keep a size. A stand-in only fills an empty key; a real size fills one or replaces a stand-in.
        /// ONE LOCKED STEP: the size and its stand-in mark were two writes, so a real size arriving between them was
        /// lost.
        /// </summary>
        static bool Store(string key, Size3f size, bool standIn)
        {
            lock (storeLock)
            {
                if (standIn)
                {
                    if (!sizes.TryAdd(key, size)) return false;
                    standIns[key] = 0;
                    return true;
                }
                if (standIns.TryRemove(key, out _))
                {
                    sizes[key] = size;
                    return true;
                }
                return sizes.TryAdd(key, size);
            }
        }

        static readonly object storeLock = new();

        /// <summary>
        /// The most item sizes the server keeps from clients - far more than any modpack's displayable items.
        /// </summary>
        const int MaxServerSizes = 20000;

        /// <summary>
        /// The most new sizes one player may add in a session - a client only ever reports what it has drawn.
        /// </summary>
        const int MaxSizesPerPlayer = 5000;

        /// <summary>
        /// New reports a player may send at once (joining a world full of displays), and how fast that refills.
        /// </summary>
        const float ReportBurst = 1000f, ReportsPerSecond = 50f;

        sealed class ReportBudget { public float Tokens = ReportBurst; public long LastMs = Environment.TickCount64; public int Added; }

        static readonly System.Collections.Generic.Dictionary<string, ReportBudget> budgets = new();

        /// <summary>
        /// Whether this player may send one more new size: every report makes the server look at its displays again.
        /// </summary>
        static bool MayReport(string playerUid)
        {
            if (playerUid == null) return false;
            lock (storeLock)
            {
                if (!budgets.TryGetValue(playerUid, out ReportBudget budget)) budgets[playerUid] = budget = new ReportBudget();
                if (budget.Added >= MaxSizesPerPlayer) return false;
                long now = Environment.TickCount64;
                budget.Tokens = Math.Min(ReportBurst, budget.Tokens + (now - budget.LastMs) / 1000f * ReportsPerSecond);
                budget.LastMs = now;
                if (budget.Tokens < 1f) return false;
                budget.Tokens -= 1f;
                return true;
            }
        }

        static void CountReport(string playerUid)
        {
            lock (storeLock)
                if (playerUid != null && budgets.TryGetValue(playerUid, out ReportBudget budget)) budget.Added++;
        }

        /// <summary>
        /// Whether a key (KeyOf: "code|type|category", with a look before the category on some items) names a real item
        /// or block.
        /// </summary>
        static bool NamesRealItem(IWorldAccessor world, string key)
        {
            if (world == null) return false;
            int bar = key.IndexOf('|');
            if (bar <= 0 || key.IndexOf('|', bar + 1) < 0 || key.EndsWith("|", StringComparison.Ordinal)) return false;
            var code = new AssetLocation(key.Substring(0, bar));
            return world.GetItem(code) != null || world.GetBlock(code) != null;
        }

        static readonly float[] Identity = { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1 };

        // A tenth of a voxel is finer than anything a footprint can show; no zero or runaway sizes
        static float Clean(float voxels) => Math.Clamp(MathF.Round(voxels * 10f) / 10f, 0.5f, 48f);

        static bool Sane(float v) => !float.IsNaN(v) && v >= 0.5f && v <= 48f;
    }
}
