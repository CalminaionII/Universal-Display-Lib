using System.Collections.Generic;
using System.Linq;
using System;
using System.Collections.Concurrent;
using System.Reflection;
using HarmonyLib;
using Vintagestory.API.MathTools;
using Vintagestory.API.Common;

namespace UniversalDisplayLib.OptionalDisplays;

// A carved stone cell still absorbs like its material. Vanilla subtracts that absorption at the source before
// propagating block light, extinguishing a lamp inside it. Exempt just that source sample in the block-light routines:
// sunlight and every neighbouring wall keep their normal absorption.
//
// HOW, WITHOUT TOUCHING THE SHARED CODE: the block-light routines (ChunkIlluminator.CollectLightValuesForLightSource and
// RemoveBlockLight) get only a prefix and a finalizer, which say "a lamp at this source is being lit" for the duration
// of the call; the answer itself is changed in the chunk's own absorption lookup (WorldChunk.GetLightAbsorptionAt, a
// postfix: 0 for that one source block while the scope is open). Until 2026-11-30 a TRANSPILER rewrote the lighting
// routine's code to filter the sample, and another mod rewriting the same routine (Chisel Unbound) broke whichever of
// the two went second - one found the other's changes instead of the game's code. Nothing here reads or changes that
// routine's code now, so both work in any order.
internal static class EmbeddedLightPropagation
{
    static readonly ConcurrentDictionary<(int, int, int), byte> sources = new();
    internal readonly record struct SourceScope(bool Active, int X, int Y, int Z);
    [ThreadStatic] static SourceScope current;

    static readonly string[] TargetNames = { "CollectLightValuesForLightSource", "RemoveBlockLight" };
    const string AbsorptionName = "GetLightAbsorptionAt";

    /// <summary>True while the engine's block-light routines carry the patch.</summary>
    internal static bool Applied { get; private set; }

    // Keep source history until world disposal so queued removals still use the same propagation radius after the item
    // or its entire host has gone.
    internal static void Register(BlockPos position)
    {
        if (Applied) sources[(position.X, position.InternalY, position.Z)] = 0;
    }
    internal static void Clear() { sources.Clear(); current = default; Applied = false; }

    internal static bool Apply(Harmony harmony, ILogger logger)
        => Apply(harmony, logger,
            AccessTools.TypeByName("Vintagestory.Common.ChunkIlluminator")
                ?? Type.GetType("Vintagestory.Common.ChunkIlluminator, VintagestoryLib", false),
            AccessTools.TypeByName("Vintagestory.Common.WorldChunk")
                ?? Type.GetType("Vintagestory.Common.WorldChunk, VintagestoryLib", false));

    /// <summary>
    /// Patches the engine's block-light routines and the chunk's absorption lookup. They live in VintagestoryLib, which
    /// is not public and can change in any game update, so nothing here may stop the game loading: every target is found
    /// and checked before anything is patched, a patch that fails takes the ones before it back off, and the result is
    /// one warning in the log. Without the patch a lamp carved into a block is dimmed by the block's own material, as
    /// without this mod - everything else in Chiseled Block Display still works. True = applied.
    /// </summary>
    internal static bool Apply(Harmony harmony, ILogger logger, Type engine, Type chunk)
    {
        var patched = new List<MethodBase>();
        try
        {
            if (engine == null) throw new TypeLoadException("Vintagestory.Common.ChunkIlluminator not found");
            if (chunk == null) throw new TypeLoadException("Vintagestory.Common.WorldChunk not found");
            var targets = TargetNames.Select(name => AccessTools.Method(engine, name)
                ?? throw new MissingMethodException(engine.FullName, name)).ToArray();
            // each routine must take the source position first, as the scope reads it
            foreach (var target in targets)
            {
                var p = target.GetParameters();
                bool hasSource = new[] { "posX", "posY", "posZ" }.All(n => p.Any(q => q.Name == n && q.ParameterType == typeof(int)));
                if (!hasSource) throw new MissingMethodException(engine.FullName, target.Name + "(posX, posY, posZ)");
            }
            // the absorption lookup: (int index3d, BlockPos blockPos, ...) returning int - the position is the second
            var absorption = AccessTools.Method(chunk, AbsorptionName)
                ?? throw new MissingMethodException(chunk.FullName, AbsorptionName);
            var ap = absorption.GetParameters();
            if (absorption.ReturnType != typeof(int) || ap.Length < 2 || ap[1].ParameterType != typeof(BlockPos))
                throw new MissingMethodException(chunk.FullName, AbsorptionName + "(int, BlockPos, ...) -> int");

            foreach (var target in targets)
            {
                patched.Add(target);
                harmony.Patch(target,
                    prefix: new HarmonyMethod(typeof(EmbeddedLightPropagation), nameof(Enter)),
                    finalizer: new HarmonyMethod(typeof(EmbeddedLightPropagation), nameof(Leave)));
            }
            patched.Add(absorption);
            harmony.Patch(absorption, postfix: new HarmonyMethod(typeof(EmbeddedLightPropagation), nameof(SourceAbsorption)));
            Applied = true;
            return true;
        }
        catch (Exception e)
        {
            foreach (var target in patched)
                try { harmony.Unpatch(target, HarmonyPatchType.All, harmony.Id); } catch { }
            Applied = false;
            sources.Clear();
            logger?.Warning("[Chiseled Block Display light] Could not hook the game's lighting, so lamps inside chiselled "
                + "blocks are dimmed by the block's material as in vanilla. Everything else works. ({0}: {1})",
                e.GetType().Name, e.Message);
            return false;
        }
    }

    static void Enter(int posX, int posY, int posZ, out SourceScope __state)
    {
        __state = current;
        current = new(sources.ContainsKey((posX, posY, posZ)), posX, posY, posZ);
    }

    static Exception Leave(Exception __exception, SourceScope __state)
    {
        current = __state;
        return __exception;
    }

    /// <summary>
    /// Postfix on the chunk's absorption lookup: inside a block-light routine for a carved-in lamp, its own block
    /// absorbs nothing; every other lookup - other blocks, sunlight, other routines - is the game's answer. Runs for
    /// every absorption lookup in the game, so the common case (no lamp scope open) is one thread-static read.
    /// </summary>
    static void SourceAbsorption(BlockPos __1, ref int __result)
    {
        if (!current.Active) return;
        if (__1 == null || __1.X != current.X || __1.InternalY != current.Y || __1.Z != current.Z) return;
        __result = 0;
    }
}
