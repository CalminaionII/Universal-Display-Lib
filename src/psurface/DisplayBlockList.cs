using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Vintagestory.API.Common;
using Vintagestory.API.Util;

namespace UniversalDisplayLib;

/// <summary>
/// Blocks that cannot be PLACED on a display: working blocks the lib does not rebuild (forge, bellows, mechanical
/// power, beehives, troughs, teleporters...) and display / storage furniture (shelves, display cases, cabinets,
/// bookshelves, racks, every block with the lib's own display surfaces - shelves, cases, windows). The list starts
/// wide and things are taken off it.
///
/// Only placing is stopped (TryPut, the ghost, the outline, ground / wall piles). Anything already on a display
/// stays, is drawn and can be taken off.
///
/// Matched by block class (the class and every class it derives from, so other mods' subclasses count), by
/// behaviour name, by the JSON list config/displayblocklist.json (whole mods, single codes, codes let through - other
/// mods' patches add to it), and by the JSON attribute <c>"displayBlocked"</c>: true blocks anything, false lets a listed block
/// on again - for patches and other mods.
/// </summary>
public static class DisplayBlockList
{
    public const string Attribute = "displayBlocked";

    /// <summary>Block classes (C# type names) - the class or any it derives from.</summary>
    static readonly HashSet<string> Classes = new(StringComparer.Ordinal)
    {
        // smithing and other crafting stations
        "BlockForge", "BlockAnvil", "BlockAnvilPart", "BlockHelveHammer", "BlockBellows", "BlockMechanicalBellows",
        "BlockBloomery", "BlockKnappingSurface", "BlockClayForm", "BlockPitkiln", "BlockFruitPress",
        "BlockFruitPressTop", "BlockGrindingWheel", "BlockGrindingWheelAssembly", "BlockBoiler", "BlockCondenser",
        "BlockGasifier", "BlockCokeOvenDoor", "BlockBeeHiveKilnDoor",
        // mechanical power (the quern is let through below)
        "BlockMPBase", "BlockMPMultiblockBase", "BlockMPMultiblockBellows", "BlockMPMultiblockGear",
        "BlockMPMultiblockPulverizer", "BlockWindmillRotor", "BlockWaterwheel", "BlockAxle", "BlockAxleArm",
        "BlockAxleAttachmentAssembly", "BlockAngledGears", "BlockAngledGearMulti", "BlockSpurGear",
        "BlockTransmission", "BlockClutch", "BlockBrake", "BlockBrakeFrame", "BlockPulverizer", "BlockChute",
        "BlockHopper", "BlockArchimedesScrew", "BlockCreativeRotor", "BlockToggle",
        // animals
        "BlockBeehive", "BlockSkep", "BlockTrough", "BlockTroughDoubleBlock", "BlockHenbox", "BlockBasketTrap",
        // display and storage furniture
        "BlockShelf", "BlockDisplayCase", "BlockToolRack", "BlockScrollRack", "BlockMoldRack", "BlockBookshelf",
        "BlockClutterBookshelf", "BlockClutterBookshelfWithLore", "BlockTorchHolder",
        "BlockUniversalDisplay",
        // doors, trapdoors, fences and gates (other mods' ones derive from these or carry the Door behaviour)
        "BlockBaseDoor", "BlockDoor", "BlockTrapdoor", "BlockFence", "BlockFenceStackAware", "BlockWattleFence",
        "BlockFenceGate", "BlockFenceGateRoughHewn",
        // special blocks
        "BlockTeleporter", "BlockTobiasTeleporter", "BlockBaseReturnTeleporter", "BlockCorpseReturnTeleporter",
        "BlockRiftWard", "BlockResonator", "BlockLightningRod", "BlockOmokTable", "BlockBed", "BlockSign",
        "BlockSignPost", "BlockCanvas", "BlockStoneCoffinSection", "BlockStoneCoffinLid", "BlockRails",
        "BlockCommand", "BlockTicker", "BlockRandomizer", "BlockWorldgenHook", "BlockLocustNest",
        // support beams are NOT listed - they go on displays so piles of them can be made
    };

    /// <summary>
    /// Other mods' block classes by FULL name (namespace + type), where the short name is too common to list:
    /// Taxidermy's mount, assembled mount and skinned head (the mount's head turns, drawn from the placed block) -
    /// and the mount ITEM (taxidermy:mount, what the player holds; it places the mount block). Checked for items too.
    /// </summary>
    static readonly HashSet<string> FullClasses = new(StringComparer.Ordinal)
    {
        "Taxidermy.BlockMount", "Taxidermy.BlockAssembly", "Taxidermy.BlockSkinnedHead", "Taxidermy.ItemMount",
    };

    /// <summary>Block or block entity behaviours by their JSON name (vanilla 1.23 cabinets and shelves carry "Display").</summary>
    static readonly HashSet<string> BehaviourNames = new(StringComparer.Ordinal)
    {
        "Display", "CabinetDoors", "Mannequin", "ClutterBookshelf", "ClutterBookshelfWithLore", "DisplaySurfaces",
        "Door", "TrapDoor", "DoorBarLock", "Ladder",
        // 1.23 machinery: elevator, linkages, steam engine control points and lamps
        "ElevatorControl", "LinkageEndpoint", "ControlPointAnimatable", "ControlPointLampNode",
    };

    /// <summary>
    /// Kept off the list whatever they derive from or carry: the quern (not decided yet), chiselled blocks
    /// (they show on displays - they carry the SupportBeam behaviour) and the antler mount (it goes on
    /// ground display walls; Singing Fish patches it, and may make its fish sing there through the display hooks).
    /// </summary>
    static readonly HashSet<string> LetThrough = new(StringComparer.Ordinal)
        { "BlockQuern", "BlockMicroBlock", "BlockChisel", "BlockAntlerMount" };

    /// <summary>The JSON list (assets/universaldisplaylib/config/displayblocklist.json) - other mods' patches add to
    /// it, so blocking a whole mod needs no lib update.</summary>
    public static readonly AssetLocation ListFile = new("universaldisplaylib", "config/displayblocklist.json");

    /// <summary>From the JSON list: whole mods by domain ("blockedMods").</summary>
    static HashSet<string> Domains = new(StringComparer.Ordinal);
    /// <summary>From the JSON list: codes blocked one by one, wildcards allowed ("blocked").</summary>
    static AssetLocation[] BlockedCodes = Array.Empty<AssetLocation>();
    /// <summary>From the JSON list: codes let on whatever else says, wildcards allowed ("letThrough").</summary>
    static AssetLocation[] LetThroughCodes = Array.Empty<AssetLocation>();

    class ListJson
    {
        public string[] blockedMods { get; set; }
        public string[] blocked { get; set; }
        public string[] letThrough { get; set; }
    }

    /// <summary>
    /// Reads the JSON list once the assets and every mod's patches to them are loaded (AssetsFinalize, both sides).
    /// A missing or broken file logs a warning and leaves the JSON part empty; the lists in this file still apply.
    /// </summary>
    public static void Load(ICoreAPI api)
    {
        ListJson read = null;
        try { read = api.Assets.TryGet(ListFile)?.ToObject<ListJson>(); }
        catch (Exception e) { api.Logger.Warning("[UniversalDisplayLib] Could not read {0}: {1}", ListFile, e.Message); }
        if (read == null) api.Logger.Warning("[UniversalDisplayLib] {0} not found - no mods blocked from displays by it.", ListFile);

        Domains = new HashSet<string>((read?.blockedMods ?? Array.Empty<string>())
            .Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim().ToLowerInvariant()), StringComparer.Ordinal);
        BlockedCodes = Codes(read?.blocked);
        LetThroughCodes = Codes(read?.letThrough);
        cache.Clear();
        api.Logger.Notification("[UniversalDisplayLib] Display block list: {0} mod(s), {1} code(s) blocked, {2} let through.",
            Domains.Count, BlockedCodes.Length, LetThroughCodes.Length);
    }

    static AssetLocation[] Codes(string[] list)
        => (list ?? Array.Empty<string>()).Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => new AssetLocation(s.Trim())).ToArray();

    static bool Matches(AssetLocation[] patterns, AssetLocation code)
    {
        foreach (var p in patterns)
            if (WildcardUtil.Match(p, code)) return true;
        return false;
    }

    static readonly ConditionalWeakTable<CollectibleObject, object> cache = new();
    static readonly object Yes = true, No = false;

    /// <summary>Is the held stack one that cannot be placed on a display?</summary>
    public static bool IsBlocked(ItemSlot slot) => IsBlocked(slot?.Itemstack?.Collectible);

    public static bool IsBlocked(CollectibleObject collectible)
    {
        if (collectible == null) return false;
        if (cache.TryGetValue(collectible, out object known)) return (bool)known;
        bool blocked;
        try { blocked = Work(collectible); }
        catch { blocked = false; }
        cache.AddOrUpdate(collectible, blocked ? Yes : No);
        return blocked;
    }

    static bool Work(CollectibleObject collectible)
    {
        var said = collectible.Attributes?[Attribute];
        if (said != null && said.Exists) return said.AsBool(false);
        if (collectible.Code is { } code)
        {
            if (Matches(LetThroughCodes, code)) return false;
            if (Domains.Contains(code.Domain) || Matches(BlockedCodes, code)) return true;
        }
        for (Type t = collectible.GetType(); t != null && t != typeof(CollectibleObject); t = t.BaseType)
            if (FullClasses.Contains(t.FullName ?? "")) return true;
        if (collectible is not Block block) return false;
        // the levitating display base is meant to go on displays
        if (BEUniversalDisplay.IsLevitatingDisplay(block)) return false;

        for (Type t = block.GetType(); t != null && t != typeof(Block); t = t.BaseType)
        {
            if (LetThrough.Contains(t.Name)) return false;
            if (Classes.Contains(t.Name)) return true;
        }
        if (block.BlockBehaviors != null)
            foreach (var bh in block.BlockBehaviors)
            {
                if (bh is BlockBehaviorDisplaySurfaces) return true;
                if (bh != null && NameBlocked(BehaviourCode(bh))) return true;
            }
        if (block.BlockEntityBehaviors != null)
            foreach (var bt in block.BlockEntityBehaviors)
            {
                if (NameBlocked(bt?.Name)) return true;
            }
        return false;
    }

    /// <summary>
    /// A listed behaviour name, or a mechanical power part (MPAxle, MPConsumer, ...) or one of the steam engine's
    /// parts (Jonas...).
    /// </summary>
    static bool NameBlocked(string name)
        => name != null && (BehaviourNames.Contains(name)
            || name.StartsWith("MP", StringComparison.Ordinal) || name.StartsWith("Jonas", StringComparison.Ordinal));

    /// <summary>A block behaviour's JSON name: the game names it by its registered code, the type name without "BlockBehavior".</summary>
    static string BehaviourCode(BlockBehavior bh)
    {
        string n = bh.GetType().Name;
        return n.StartsWith("BlockBehavior", StringComparison.Ordinal) ? n.Substring("BlockBehavior".Length) : n;
    }
}
