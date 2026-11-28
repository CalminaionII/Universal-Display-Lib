using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UniversalDisplayLib.OptionalDisplays;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.GameContent;

namespace UniversalDisplayLib
{
    /// <summary>
    /// Guards a crash in vanilla's own <c>BlockShapeFromAttributes.OnUnloaded</c> when leaving a world: it
    /// disposes every mesh in its shared per-class cache (clutter, paintings and the other blocks that
    /// take their look from their attributes) with <c>foreach (MeshData mesh in meshDictionary.Values)
    /// mesh.Dispose();</c>, and one entry was NULL - a NullReferenceException that takes the client down on the way
    /// out.
    ///
    /// The lib never writes that cache (it asks the block's GenMesh and draws a copy), but the cache is a plain
    /// Dictionary filled from the chunk tesselation threads and the main thread at once, and displays drawing those
    /// items add to the traffic. So before vanilla runs, this drops the empty entries; if the cache cannot even be read,
    /// vanilla is handed none (it then skips disposing - the world is closing anyway). Anything going wrong here leaves
    /// vanilla exactly as it was.
    ///
    /// Patched once and KEPT for the whole run (never unpatched in Dispose): the game unloads blocks while it closes the
    /// world, and the order against mod systems' Dispose is not ours to rely on.
    /// </summary>
    public static class ShapeCacheExitGuard
    {
        private const string HarmonyId = "universaldisplaylib.shapecacheexitguard";
        private static bool applied;

        public static readonly FieldInfo[] CacheFields =
        {
            AccessTools.Field(typeof(BlockShapeFromAttributes), "meshDictionary"),
            AccessTools.Field(typeof(BlockShapeFromAttributes), "meshDictionaryLOD2")
        };

        public static void Apply(ICoreClientAPI capi)
        {
            if (applied) return;
            applied = OptionalDisplays.SafePatch.Group(new Harmony(HarmonyId), capi.Logger, "the exit guard for clutter meshes",
                "leaving a world can still crash on an empty clutter mesh (a game fault)",
                OptionalDisplays.SafePatch.On(typeof(BlockShapeFromAttributes), nameof(Block.OnUnloaded))
                    .Before(typeof(ShapeCacheExitGuard), nameof(Prefix)));
        }

        static void Prefix(BlockShapeFromAttributes __instance)
        {
            if (__instance == null) return;
            foreach (FieldInfo field in CacheFields) Clean(__instance, field);
        }

        /// <summary>Drops the empty entries of one cache field (a fresh dictionary, so the shared one is not changed
        /// while another thread may hold it); none at all if it cannot be read.</summary>
        public static void Clean(BlockShapeFromAttributes block, FieldInfo field)
        {
            if (field == null) return;
            try
            {
                if (field.GetValue(block) is not Dictionary<string, MeshData> cache) return;
                Dictionary<string, MeshData> kept = null;
                try
                {
                    foreach (KeyValuePair<string, MeshData> entry in cache)
                    {
                        if (entry.Value != null) continue;
                        kept = new Dictionary<string, MeshData>();
                        foreach (KeyValuePair<string, MeshData> e in cache) if (e.Value != null) kept[e.Key] = e.Value;
                        break;
                    }
                }
                catch (Exception)
                {
                    // the cache itself is broken: vanilla gets none to dispose
                    field.SetValue(block, null);
                    return;
                }
                if (kept != null) field.SetValue(block, kept);
            }
            catch (Exception) { }
        }
    }
}
