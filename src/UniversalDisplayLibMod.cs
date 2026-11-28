using System;
using System.Globalization;
using System.Linq;
using ProtoBuf;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.Client.NoObf;

[assembly: ModInfo("Window Display", "universaldisplaylib",
    Description = "Adds functional window storage blocks with animations and environmental sounds",
    Authors = new[] { "Calminaion" })]

namespace UniversalDisplayLib
{
    /// <summary>
    /// EVERY PACKET TYPE NEEDS [ProtoContract]. On a dedicated server the first BroadcastPacket without it throws "Type
    /// is not expected, and no contract can be inferred", which the server treats as the player having thrown an
    /// exception and kicks them. Singleplayer never shows it: the integrated server does not put the packet through
    /// protobuf on that path.
    /// </summary>
    internal static class PacketContractNote { }


    /// <summary>
    /// Tells the server the angle this player wants their next item placed at.
    ///
    /// The ProtoContract is required; see PacketContractNote.
    /// </summary>
    [ProtoContract]
    public class PlacementRotationPacket
    {
        [ProtoMember(1)] public int Deg;
        [ProtoMember(2)] public int X;
        [ProtoMember(3)] public int Y;
        [ProtoMember(4)] public int Z;
        [ProtoMember(5)] public int Dimension;
        [ProtoMember(6)] public string PlacedSlot;
        [ProtoMember(7)] public bool Pending;
    }

    /// <summary>
    /// Turn an item that is ALREADY on a surface, from the mouse wheel.
    ///
    /// A packet because this is server state: the wrench path reaches the same code through OnBlockInteractStart, which
    /// the engine runs on both sides for us. A wheel notch is purely a client input, so it has to be sent.
    ///
    /// ProtoContract required; see PacketContractNote.
    /// </summary>
    [ProtoContract(ImplicitFields = ImplicitFields.AllPublic)]
    public class RotateStoredItemPacket
    {
        public int X, Y, Z;
        public string SlotId;
        public bool Reverse;

        /// <summary>
        /// The step this player wants, in degrees, from THEIR config.
        ///
        /// Sent rather than looked up, so turning an item already on a shelf uses the same step as turning the ghost
        /// before placing it. Bounded server-side; see TryRotateItem.
        /// </summary>
        public float StepDeg;
    }

    /// <summary>
    /// Server to client: "you may set up this floating spot - open the menu" (sneak + right-click on a levitating
    /// display). The server sends it after the claim check, because a client cannot check claims (vsapi: TryAccess
    /// always says yes on the client) - the same reason Taxidermy's adjust window waits for the server.
    /// </summary>
    [ProtoContract(ImplicitFields = ImplicitFields.AllPublic)]
    public class FloatMenuOpenPacket
    {
        public int X, Y, Z;
        public string SpotId;
    }

    /// <summary>
    /// Client to server: one floating spot's settings from the menu, or Reset for the base's own. Clamped server-side
    /// (FloatTuning.Clamped) - every value comes from a client.
    /// </summary>
    [ProtoContract(ImplicitFields = ImplicitFields.AllPublic)]
    public class FloatTunePacket
    {
        public int X, Y, Z;
        public string SpotId;
        public float Rise, Tilt, Rot, Spin, Bob, BobSeconds, TiltForward, OffsetX, OffsetZ;
        public bool Reset;
    }

    /// <summary>
    /// Tells the server the height nudge this player wants their next item placed with. The height twin of <see
    /// cref="PlacementRotationPacket"/>, and needed for the same reason: the placement interaction carries no room for
    /// extra data, so the value has to have been sent already.
    ///
    /// ProtoContract required; see PacketContractNote.
    /// </summary>
    [ProtoContract(ImplicitFields = ImplicitFields.AllPublic)]
    public class PlacementHeightPacket
    {
        public float Voxels;
    }

    /// <summary>
    /// Nudge an item that is ALREADY on a surface up or down, from the mouse wheel. The height twin of <see
    /// cref="RotateStoredItemPacket"/>.
    /// </summary>
    [ProtoContract(ImplicitFields = ImplicitFields.AllPublic)]
    public class AdjustStoredItemHeightPacket
    {
        public int X, Y, Z;
        public string SlotId;
        public bool Down;

        /// <summary>
        /// The step this player wants, in voxels, from THEIR config. Same reasoning as RotateStoredItemPacket.StepDeg,
        /// and bounded server-side the same way.
        /// </summary>
        public float StepVoxels;
    }

    /// <summary>
    /// Tells a joining client the limits the SERVER will enforce.
    ///
    /// WHY THIS EXISTS. The step is the player's preference, but the LIMIT is the server's rule - how far an item may
    /// be raised at all is shared, because the result is stored on the block and everyone sees it. If each side clamped
    /// with its own copy of the config, a client with a larger limit would draw a ghost at a height the server then
    /// pulls back.
    /// </summary>
    [ProtoContract(ImplicitFields = ImplicitFields.AllPublic)]
    public class PlacementLimitsPacket
    {
        public float HeightLimitVoxels;

        /// <summary>Whether items may share space. See ServerRules.</summary>
        public bool AllowItemOverlap;

        /// <summary>Whether opening a display block keeps a room sealed. See ServerRules.</summary>
        public bool RoomSafeOpening;

        /// <summary>Whether windows under cover get rain and snow. See ServerRules.</summary>
        public bool CoveredWindowsWeather;

        /// <summary>See ServerRules.PrecisePlacementOn - receiving this rebuilds the grid.</summary>
        public bool PrecisePlacement;

        /// <summary>How small / big an item may be made . See PlacementScale.Min.</summary>
        public int SizeMinPercent;
        public int SizeMaxPercent;
    }

    /// <summary>
    /// The settings the SERVER decides, as told to this client.
    ///
    /// Read as `UniversalDisplayLibConfig.Current`, these would be two copies that can disagree: a client could allow
    /// overlapping placements and never show the "shelf full" warning, because it was asking itself rather than the
    /// server.
    ///
    /// Null means the server has not said - singleplayer before the push, or an older server - and every property falls
    /// back to the local config.
    ///
    /// NOT merged into `Current`. Writing the server's answers into the local config object would put them in the
    /// player's own file the next time it is saved, so a player who visited a strict server would carry its rules home.
    /// </summary>
    public static class ServerRules
    {
        public static bool? AllowOverlap;
        public static bool? RoomSafe;
        public static bool? Precise;
        public static bool? CoveredWeather;

        public static bool ItemOverlapAllowed =>
            AllowOverlap ?? (UniversalDisplayLibConfig.Current?.AllowItemOverlap ?? false);

        public static bool RoomSafeOpening =>
            RoomSafe ?? (UniversalDisplayLibConfig.Current?.RoomSafeOpening ?? false);

        /// <summary>Windows under cover (an overhang, a block over the space outside) get rain drops, snow and the
        /// rain sound too - BEUniversalDisplay.ExposedToWeather. Wind, frost and grime reach them either way.</summary>
        public static bool CoveredWindowsWeather =>
            CoveredWeather ?? (UniversalDisplayLibConfig.Current?.CoveredWindowsWeather ?? false);

        /// <summary>
        /// Half-voxel placement spots. UNLIKE the other two this cannot simply be read at the moment it matters: the
        /// grid is built once per block type, so a change has to REBUILD it - see
        /// BlockBehaviorDisplaySurfaces.RebuildAll.
        /// </summary>
        public static bool PrecisePlacementOn =>
            Precise ?? (UniversalDisplayLibConfig.Current?.PrecisePlacement ?? true);

        /// <summary>Forgotten with the other per-world statics; the next server is not this one.</summary>
        public static void Forget()
        {
            AllowOverlap = null;
            RoomSafe = null;
            Precise = null;
            CoveredWeather = null;
        }
    }

    /// <summary>
    /// The height nudge a player wants their next placed item to sit at, in voxels away from where it would rest on its
    /// own.
    ///
    /// **A CORRECTION, NOT A POSITION.** `StackBaseY` already puts an item on top of whatever is under it, and this is
    /// only added to that — so zero means "wherever it naturally lands", which is what every item placed before this
    /// existed has stored. Deliberately a near-copy of <see cref="PlacementRotation"/>, including sending the value
    /// rather than deriving it on both sides.
    /// </summary>
    public static class PlacementHeight
    {
        /// <summary>
        /// Voxels per wheel notch, clamped rather than trusted — a zero step would make the gesture do nothing and look
        /// broken, which is the same trap the rotation step has.
        /// </summary>
        public static float Step =>
            Math.Clamp(UniversalDisplayLibConfig.Current?.HeightStepVoxels ?? 0.25f, 0.05f, 4f);

        /// <summary>
        /// How far either way a nudge may go.
        ///
        /// **THE SERVER'S NUMBER WINS, AND THE CLIENT IS TOLD IT ON JOIN.** The limit is a rule rather than a
        /// preference: the height ends up stored on the block and everyone sees it, so one player cannot be allowed a
        /// taller one.
        ///
        /// Falls back to this side's own config when the server has not said (singleplayer before the push, or an older
        /// server).
        /// </summary>
        public static float Limit =>
            ServerLimit ?? Math.Clamp(UniversalDisplayLibConfig.Current?.HeightLimitVoxels ?? 8f, 1f, 16f);

        /// <summary>
        /// The server's limit, once it has told us. Client-side only; null until then. Cleared in StartClientSide,
        /// because a static outlives a world and the next server may not be this one.
        /// </summary>
        public static float? ServerLimit;

        /// <summary>Client side: this player's own pending nudge.</summary>
        public static float Local;

        private static readonly System.Collections.Generic.Dictionary<string, float> ByPlayer =
            new System.Collections.Generic.Dictionary<string, float>();

        /// <summary>
        /// Held inside the configured limit, and rounded to a thousandth of a voxel so repeated stepping cannot
        /// accumulate float dust into the saved value.
        /// </summary>
        public static float Clamp(float voxels)
            => (float)Math.Round(Math.Clamp(float.IsFinite(voxels) ? voxels : 0f, -Limit, Limit), 3);   // Math.Clamp lets NaN through

        public static void Remember(string playerUid, float voxels)
        {
            if (playerUid != null) ByPlayer[playerUid] = Clamp(voxels);
        }

        /// <summary>
        /// Back to 0 once an item is placed, exactly as the angle is — one gesture, one placement, so a nudge cannot
        /// silently follow everything placed afterwards.
        ///
        /// UNLIKE the angle, a stacked item does NOT inherit this from the item below. The angle is inherited to keep a
        /// pile uniform; a nudge exists to correct a single awkward item, so copying it upward would spread the
        /// exception rather than the rule.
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

            // Pushed back for the same reason the angle is: the client's PlaceItem can bail out before this point, so
            // leaving each side to reset itself lets them disagree.
            if (player is IServerPlayer sp)
            {
                UniversalDisplayLibMod.ServerChannel?.SendPacket(new PlacementHeightPacket { Voxels = 0f }, sp);
            }
        }

        /// <summary>
        /// The nudge to use for a placement. A player who has never sent one gets 0, which is exactly the behaviour
        /// before this existed.
        /// </summary>
        public static float For(ICoreAPI api, IPlayer player)
        {
            if (api?.Side == EnumAppSide.Client) return Clamp(Local);
            return player != null && ByPlayer.TryGetValue(player.PlayerUID, out float v) ? v : 0f;
        }

        /// <summary>
        /// Drop every remembered nudge. Called from StartServerSide — a static outlives a world, so without this a
        /// player who nudged and then left without placing would have their first placement in the next world arrive
        /// silently offset.
        /// </summary>
        public static void ForgetAll() => ByPlayer.Clear();

        /// <summary>Drop one player's pending nudge (they left).</summary>
        public static void Forget(string playerUid)
        {
            if (playerUid != null) ByPlayer.Remove(playerUid);
        }
    }

    /// <summary>
    /// The angle a player wants their next placed item turned to, in quarter turns.
    ///
    /// It has to TRAVEL with the interaction rather than be worked out twice. The client previews from its own state
    /// while the server places from the BlockSelection it receives, and anything derived independently on the two sides
    /// drifts apart. So the client owns it, sends it whenever it changes, and the server remembers the last one per
    /// player.
    ///
    /// **Free rotation**, sharing `RotationStepDegrees` with the wrench so one setting governs turning an item before
    /// and after it is placed.
    ///
    /// A footprint is an axis-aligned box and `RotatedFootprint` swaps width and length only past 45°, so at any other
    /// angle the fit test measures the item square while the model sits turned. The ghost shows the player any
    /// overhang.
    /// </summary>
    public static class PlacementRotation
    {
        /// <summary>
        /// Degrees per wheel notch, from the config. Clamped rather than trusted: a zero would make the gesture do
        /// nothing at all and look broken.
        /// </summary>
        public static int Step =>
            Math.Clamp(UniversalDisplayLibConfig.Current?.RotationStepDegrees ?? 15, 5, 90);

        /// <summary>Client side: this player's own pending angle.</summary>
        public static int Local;
        public static bool LocalPending;

        private static readonly System.Collections.Generic.Dictionary<string, int> ByPlayer =
            new System.Collections.Generic.Dictionary<string, int>();

        public static int Normalise(int deg) => ((deg % 360) + 360) % 360;

        public static void Remember(string playerUid, int deg, bool pending = true)
        {
            if (playerUid == null) return;
            if (pending) ByPlayer[playerUid] = Normalise(deg);
            else ByPlayer.Remove(playerUid);
        }

        /// <summary>
        /// Back to 0 once an item has been placed, so a turn applies to ONE placement rather than silently to
        /// everything afterwards.
        ///
        /// Safe only because stacking inherits the angle of the item it is stacking onto: a pile still comes out
        /// uniform.
        ///
        /// Both sides run the placement, so each resets its own copy and they stay in step without another packet.
        /// </summary>
        public static void ResetAfterPlacing(ICoreAPI api, IPlayer player)
            => ResetAfterPlacing(api, player, null, null);

        public static void ResetAfterPlacing(ICoreAPI api, IPlayer player, BlockPos placedAt, string placedSlot)
        {
            if (api?.Side == EnumAppSide.Client)
            {
                PlacementGhostRenderer.PlacementCommitted(placedAt, placedSlot);
                Local = 0;
                LocalPending = false;
                return;
            }

            if (player == null) return;
            ByPlayer.Remove(player.PlayerUID);

            // TELL THE CLIENT. Both sides resetting themselves does not work: the client's PlaceItem can bail out
            // before this point (its TryPutInto returns 0 on a predicted placement), and it would keep the old angle
            // while the server cleared its copy.
            if (player is IServerPlayer sp)
            {
                UniversalDisplayLibMod.ServerChannel?.SendPacket(new PlacementRotationPacket { Deg = 0, X = placedAt?.X ?? 0, Y = placedAt?.Y ?? 0, Z = placedAt?.Z ?? 0, Dimension = placedAt?.dimension ?? 0, PlacedSlot = placedSlot }, sp);
            }
        }

        /// <summary>
        /// The angle to use for a placement. A player who has never sent one gets 0, which is the previous behaviour —
        /// nothing changes until someone actually uses the key.
        /// </summary>
        public static bool HasPending(ICoreAPI api, IPlayer player) => api?.Side == EnumAppSide.Client
            ? LocalPending || Local != 0 : player != null && ByPlayer.ContainsKey(player.PlayerUID);

        public static int For(ICoreAPI api, IPlayer player)
        {
            if (api?.Side == EnumAppSide.Client) return Normalise(Local);
            return player != null && ByPlayer.TryGetValue(player.PlayerUID, out int d) ? d : 0;
        }

        /// <summary>
        /// Drop every remembered angle. Called from <c>StartServerSide</c>, because a static outlives a world: a player
        /// who turned an item and then left WITHOUT placing it leaves an entry behind, and the same UID rejoining a
        /// different world would have its first placement silently arrive turned.
        ///
        /// Same trap as <c>PlacementRotation.Local</c> and <c>ForceFootprintBox</c> on the client, which are cleared in
        /// <c>StartClientSide</c> for exactly this reason. Server start is the honest point to do it: no player can
        /// have a pending angle yet.
        /// </summary>
        public static void ForgetAll() => ByPlayer.Clear();

        /// <summary>Face the player with the model's +Z front, relative to its host and surface.</summary>
        public static int FacingPlayer(double dx, double dz, float hostDegrees, float surfaceDegrees)
        {
            double worldDegrees = Math.Round(Math.Atan2(dx, dz) * 180 / Math.PI / 90) * 90;
            return Normalise((int)Math.Round(worldDegrees - hostDegrees - surfaceDegrees));
        }

        public static int ForSurface(ICoreAPI api, IPlayer player, BEUniversalDisplay display, DisplaySurface surface)
        {
            player ??= (api as ICoreClientAPI)?.World.Player;
            if (HasPending(api, player)) return For(api, player);
            if (player?.Entity?.Pos == null || display?.Pos == null || surface == null) return 0;
            float host = display.MeshAngleRad * GameMath.RAD2DEG + (display.Block?.Shape?.rotateY ?? 0f);
            // A surface on a WALL (a carved wall of a chiselled block, a pile's wall, anything turned to look sideways):
            // the player stands in front of it, so facing them is no use - every wall starts its items the same way
            // up, shown at 0 (a book's spine down), wherever the player stands. A surface on a CEILING (a carved
            // ceiling, a pile's ceiling) is a floor turned upside down, so seen from below a turn goes the other way:
            // 180 - the angle that would face the player on a floor.
            if (surface.IsPosed)
            {
                float own = display.SurfaceFacingDeg(surface);
                var (axis, sign) = display.OutwardOf(surface);
                if (axis != 1) return Normalise((int)Math.Round(-own));
                if (sign < 0)
                {
                    double world = Math.Round(Math.Atan2(player.Entity.Pos.X - display.Pos.X - .5,
                        player.Entity.Pos.Z - display.Pos.Z - .5) * 180 / Math.PI / 90) * 90;
                    return Normalise((int)Math.Round(180 - (world - host) - own));
                }
            }
            return FacingPlayer(player.Entity.Pos.X - display.Pos.X - .5,
                player.Entity.Pos.Z - display.Pos.Z - .5, host, display.SurfaceFacingDeg(surface));
        }
    }

    public class UniversalDisplayLibMod : ModSystem
    {
        public static IServerNetworkChannel ServerChannel;
        public static IClientNetworkChannel ClientChannel;

        private PlacementGhostRenderer ghostRenderer;
        private GuiDialogItemTuner tuner;
        private GuiDialogFloatTuner floatTuner;
        private AdjustModeHud modeHud;
        private long modeHudTick;
        private ICoreClientAPI capi;

        /// <summary>
        /// Sprint + wheel. "Sprint" and "ctrl" are the same physical key for most players — ClientSettings clones
        /// keyMapping["ctrl"] from keyMapping["sprint"] unless separateCtrlKeyForMouse is on — so this is the same
        /// modifier as ctrl+wrench and there is nothing new to learn. Read as the KEY rather than the ACTION, so it
        /// does not depend on the player's keybinds.
        /// </summary>
        /// <summary>Controls-menu entries for the wheel modifiers . Registered in StartClientSide.</summary>
        public const string TurnHotKey = "universaldisplaylib-turn";
        /// <summary>Held with the Turn key: cycles what the wheel adjusts (AdjustMode). Default R.</summary>
        public const string AdjustModeHotKey = "universaldisplaylib-adjustmode";

        /// <summary>
        /// Each adjustment's OWN key, held + wheel, whatever the cycle is on - so turning and resizing are two different
        /// keys again, with no switching between them. The adjust key + its cycle stays for those who like one key.
        /// </summary>
        public const string RotateHotKey = "universaldisplaylib-rotate";
        public const string HeightHotKey = "universaldisplaylib-height";
        public const string SizeHotKey = "universaldisplaylib-size";
        public const string TiltForwardHotKey = "universaldisplaylib-tiltforward";
        public const string TiltSidewaysHotKey = "universaldisplaylib-tiltsideways";

        /// <summary>Held with the Turn key: cycles what the wheel adjusts BACKWARDS. Default Shift + R.</summary>
        public const string AdjustModeBackHotKey = "universaldisplaylib-adjustmodeback";

        /// <summary>
        /// What the wheel adjusts right now: the adjust key held = the cycle's mode (so its cycle keys, Shift + R
        /// included, always show and change that); otherwise an adjustment's own key; null when none is held.
        /// </summary>
        public static AdjustMode? HeldAdjust(ICoreClientAPI capi)
        {
            // several held (one bound to Shift, another to Shift + A): the binding with the most keys wins, so a
            // combination is never taken over by its own modifier. A tie goes to the adjust key (its cycle keys, Shift + R
            // included, then show and change that).
            AdjustMode? best = null;
            int bestKeys = 0;
            if (HotKeyHeld(capi, TurnHotKey)) { best = Mode; bestKeys = KeysIn(capi, TurnHotKey); }
            foreach (var (code, mode) in OwnAdjustKeys)
            {
                if (!HotKeyHeld(capi, code)) continue;
                int keys = KeysIn(capi, code);
                if (keys > bestKeys) { best = mode; bestKeys = keys; }
            }
            return best;
        }

        static readonly (string code, AdjustMode mode)[] OwnAdjustKeys =
        {
            (RotateHotKey, AdjustMode.Turn), (SizeHotKey, AdjustMode.Size), (HeightHotKey, AdjustMode.Height),
            (TiltForwardHotKey, AdjustMode.TiltForward), (TiltSidewaysHotKey, AdjustMode.TiltSideways)
        };

        /// <summary>How many keys a Controls entry's binding needs held (its key, a second key, each modifier).</summary>
        static int KeysIn(ICoreClientAPI capi, string code)
        {
            KeyCombination map = capi?.Input?.GetHotKeyByCode(code)?.CurrentMapping;
            if (map == null) return 0;
            return 1 + (map.SecondKeyCode != null ? 1 : 0) + (map.Ctrl ? 1 : 0) + (map.Alt ? 1 : 0) + (map.Shift ? 1 : 0);
        }

        /// <summary>What Sprint (the Turn key) + wheel adjusts. Starts on Turn; kept for the session.</summary>
        public enum AdjustMode { Turn, TiltForward, TiltSideways, Height, Size }

        /// <summary>Client: the current adjust mode.</summary>
        public static AdjustMode Mode = AdjustMode.Turn;

        static readonly string[] ModeLangKeys = { "adjust-turn", "adjust-tilt-forward", "adjust-tilt-sideways", "adjust-height", "adjust-size" };

        public static string ModeName(AdjustMode mode) => Lang.Get("universaldisplaylib:" + ModeLangKeys[(int)mode]);

        /// <summary>
        /// Is the key bound to this Controls entry held right now? Read straight from the keyboard state rather than
        /// through IsHotKeyPressed, so a binding of the plain Ctrl / Shift / Alt key itself is seen while that key is
        /// down. A modifier written into the binding (Ctrl + X) must be held too. Mouse-button bindings are not
        /// supported here (false).
        /// </summary>
        internal static bool HotKeyHeld(ICoreClientAPI capi, string code)
        {
            KeyCombination map = capi?.Input?.GetHotKeyByCode(code)?.CurrentMapping;
            bool[] keys = capi?.Input?.KeyboardKeyState;
            if (map == null || keys == null) return false;
            bool Down(int key) => key >= 0 && key < keys.Length && keys[key];
            if (!Down(map.KeyCode)) return false;
            if (map.SecondKeyCode is int second && !Down(second)) return false;
            if (map.Ctrl && !(Down((int)GlKeys.ControlLeft) || Down((int)GlKeys.ControlRight))) return false;
            if (map.Alt && !(Down((int)GlKeys.AltLeft) || Down((int)GlKeys.AltRight))) return false;
            if (map.Shift && !(Down((int)GlKeys.ShiftLeft) || Down((int)GlKeys.ShiftRight))) return false;
            return true;
        }

        private void OnMouseWheel(MouseWheelEventArgs args)
        {
            if (args.delta == 0 || capi == null) return;

            EntityControls controls = capi.World.Player?.Entity?.Controls;
            if (controls == null) return;

            // Ctrl first. ShiftKey/CtrlKey are the modifier KEYS rather than the Sneak/Sprint ACTIONS, so nothing
            // depends on the player's keybinds. REMAPPABLE: the two keys are their own entries in the game's Controls
            // menu, read as KEYS (HotKeyHeld) - default Left Ctrl / Left Shift, the game's own Sprint / Sneak defaults
            // - so a player can move height off the key that crouches them. ONE MODIFIER, THE MODE DECIDES (Turn key +
            // the adjust-mode key cycles it). Each mode is split the same way by what is under the crosshair: a pad
            // adjusts the item you are ABOUT to place, an item already there THAT one. Reads as one gesture, and
            // neither can be reached while pointing at the other.
            AdjustMode? held = HeldAdjust(capi);
            if (held == null) return;
            bool up = args.delta > 0;
            bool handled = held.Value switch
            {
                AdjustMode.TiltForward => TryWheelTilt(capi, up, false),
                AdjustMode.TiltSideways => TryWheelTilt(capi, up, true),
                AdjustMode.Height => TryWheelHeight(capi, up),
                AdjustMode.Size => TryWheelScale(capi, up),
                _ => TryWheelRotate(capi, up),
            };

            if (!handled) return;

            // MUST be handled, or the wheel moves the item AND changes hotbar slot on every notch. Only reached with a
            // modifier down and the aim on one of our boxes, so the wheel is never taken globally.
            args.SetHandled(true);
        }

        /// <summary>
        /// Changing what you are holding drops the pending angle.
        ///
        /// Without this: turn a shirt to 90°, wheel across to a wrench, and the wrench is at 90° too — the angle
        /// belonged to the *player* rather than to the thing being placed. It is the same complaint that produced the
        /// reset-after-placing rule, which exists so a turn applies to ONE placement instead of silently to everything
        /// afterwards; picking up something else ends that placement just as surely as making it does. The angle was
        /// simply outliving the only event that was thought to end it.
        ///
        /// **The send is not optional and the guard on it is not either.** The server places from the last angle it was
        /// told, so clearing only the client's copy would leave the two disagreeing — the exact fault that made
        /// `ResetAfterPlacing` push a packet back. But players scroll the hotbar constantly, so this sends ONLY when
        /// there is something to clear.
        /// </summary>
        private void OnActiveSlotChanged(ActiveSlotChangeEventArgs args)
        {
            if (PlacementRotation.Local != 0 || PlacementRotation.LocalPending)
            {
                PlacementRotation.Local = 0;
                PlacementRotation.LocalPending = false;
                ClientChannel?.SendPacket(new PlacementRotationPacket { Deg = 0 });
            }

            // The nudge belongs to the thing being placed, not to the player, so picking up something else ends it —
            // the same reasoning, and the same send-only-when-there- is-something-to-clear guard, since players scroll
            // the hotbar constantly.
            if (PlacementHeight.Local != 0f)
            {
                PlacementHeight.Local = 0f;
                ClientChannel?.SendPacket(new PlacementHeightPacket { Voxels = 0f });
            }

            if (PlacementScale.Local != 0f)
            {
                PlacementScale.Local = 0f;
                ClientChannel?.SendPacket(new PlacementScalePacket { Scale = 0f });
            }

            if (PlacementTilt.LocalForward != 0f || PlacementTilt.LocalSideways != 0f)
            {
                PlacementTilt.LocalForward = PlacementTilt.LocalSideways = 0f;
                ClientChannel?.SendPacket(new PlacementTiltPacket());
            }
        }

        /// <summary>
        /// Re-read the config file and make the new values felt. Shared by the IMM and ConfigKit listeners in Start;
        /// see the comment there for why the server defers it.
        /// </summary>
        private static void ApplyConfigReload(ICoreAPI api, string savedBy)
        {
            var c0 = UniversalDisplayLibConfig.Current;
            var was = RulesOf(c0);

            if (!UniversalDisplayLibConfig.Reload(api)) return;

            if (api.Side == EnumAppSide.Server)
            {
                var now = RulesOf(UniversalDisplayLibConfig.Current);

                // NOTHING TO SAY IF NO SERVER RULE CHANGED. The managers forward a client's save to the server whenever
                // an ADMIN saves - their own client settings included - so without this the server would re-push the
                // rules and rebuild the grid for a file that has not moved.
                //
                // Compared with what the server last TOLD its players, not with the config a moment ago. In
                // singleplayer the client and the server share ONE config object, and the client reloads first - so "a
                // moment ago" is already the new file.
                if (now == (lastServerRules ?? was))
                {
                    api.Logger.VerboseDebug("[UniversalDisplayLib] Server: config re-read, no server rule changed.");
                    return;
                }
                lastServerRules = now;

                PlacementLimitsPacket rules = ServerRulesPacket();

                // The server reads these rules too, and in singleplayer it shares them with the client, which still
                // holds the ones it was told on joining. Set them now so the grid rebuilt below uses the new ones. On a
                // dedicated server they are simply the server's own config.
                ApplyRules(rules);

                foreach (IPlayer p in api.World.AllOnlinePlayers)
                {
                    ServerChannel?.SendPacket(rules, p as IServerPlayer);
                }

                // The server's own grid is built from the same config, so it needs the same rebuild - otherwise the two
                // sides swap places and the SERVER is the one on a stale grid.
                int rebuilt = BlockBehaviorDisplaySurfaces.RebuildAll(api);
                if (rebuilt >= 0)
                {
                    api.Logger.Notification(
                        "[UniversalDisplayLib] Placement grid changed; rebuilt {0} block type(s).", rebuilt);
                }
            }

            var c = UniversalDisplayLibConfig.Current;
            api.Logger.Notification(
                "[UniversalDisplayLib] {0}: settings reloaded{1}. Server rules now: HeightLimitVoxels={2} PrecisePlacement={3} AllowItemOverlap={4} RoomSafeOpening={5} Size={6}-{7}% CoveredWindowsWeather={8}",
                api.Side, savedBy == null ? "" : " (saved by " + savedBy + ")",
                c.HeightLimitVoxels, c.PrecisePlacement, c.AllowItemOverlap, c.RoomSafeOpening, c.SizeMinPercent, c.SizeMaxPercent, c.CoveredWindowsWeather);
        }

        public override void Start(ICoreAPI api)
        {
            base.Start(api);

            UniversalDisplayLibConfig.Load(api);
            StackSnap.RegisterChannel(api);

            // a display size on an item is not part of what the item IS, so stacks compare without it (see ItemScale)
            if (System.Array.IndexOf(GlobalConstants.IgnoredStackAttributes, ItemScale.AttributeKey) < 0)
                GlobalConstants.IgnoredStackAttributes = GlobalConstants.IgnoredStackAttributes.Append(ItemScale.AttributeKey).ToArray();

            // The materials come from the Materials Kit (src/Materials, installed by ../Tools/Materials
            // Kit/install-kit.py - do not edit those files, rerun the script). Its item models leave out our
            // display-surface markers too.
            Materials.BlockBehaviorMaterials.ExtraIgnoreElements = block => block.GetBehavior<BlockBehaviorDisplaySurfaces>()?.SurfaceElementNames;

            // PICK UP CONFIG CHANGES MADE IN GAME, without a restart. Integrated Mod Manager raises `imm.<modid>` after
            // it rewrites the file; ConfigKit and ConfigLib raise `configkit:<modid>:config-saved` /
            // `configlib:<modid>:config-saved`. All are vanilla event-bus API and an event nobody raises never fires,
            // so this costs nothing when none of them is installed.
            //
            // Registered on BOTH sides deliberately. Almost every setting here is read fresh at the moment it is used -
            // PlacementHeight.Step is a property, not a cached field - so a reload takes effect immediately on
            // whichever side reloaded, and the SERVER re-tells every client its height limit so no ghost is left
            // clamping against the old number.
            //
            // THE SERVER RELOAD IS DEFERRED A TICK. ConfigKit and ConfigLib forward the client's config-saved to the
            // server BEFORE the server has written its own file, then raises it again after the write. Reloading on the
            // first copy reads the old values. So every copy RE-ARMS the timer rather than being folded into a pending
            // one: the reload runs 50 ms after the LAST event, and the last event is the one raised after the write.
            //
            // WHO SAVED: a forwarded event carries the saving player's UID as "player" in its data tree (ConfigKit and
            // ConfigLib both set it; IMM does not), so the server's log can name them. Without it the line reads as if
            // the server changed something by itself.
            long pendingReload = 0;
            EventBusListenerDelegate onConfigChanged =
                delegate (string eventName, ref EnumHandling handling, IAttribute data)
                {
                    if (api.Side == EnumAppSide.Client) { ApplyConfigReload(api, null); return; }

                    string uid = (data as ITreeAttribute)?.GetString("player");
                    string savedBy = uid == null ? null : (api.World.PlayerByUid(uid)?.PlayerName ?? uid);

                    if (pendingReload != 0) api.Event.UnregisterCallback(pendingReload);
                    pendingReload = api.Event.RegisterCallback(dt => { pendingReload = 0; ApplyConfigReload(api, savedBy); }, 50);
                };
            api.Event.RegisterEventBusListener(onConfigChanged, 0.5, "imm.universaldisplaylib");
            api.Event.RegisterEventBusListener(onConfigChanged, 0.5, "configkit:universaldisplaylib:config-saved");
            api.Event.RegisterEventBusListener(onConfigChanged, 0.5, "configlib:universaldisplaylib:config-saved");

            api.Logger.Notification("[UniversalDisplayLib] Mod loaded successfully");
            api.Logger.Debug("[UniversalDisplayLib] Config values:");
            api.Logger.Debug("  Animation Speed: {0}", UniversalDisplayLibConfig.Current.AnimationSpeed);

            // The pre-psurface classes are deliberately not registered here. They still exist under src/legacy/ but are
            // excluded from the build: Window Storage Lib registers those same class names, and two mods claiming one
            // name collide if a player has both installed.
            api.RegisterBlockClass("BlockUniversalDisplay", typeof(BlockUniversalDisplay));
            // The old name FIRST: the game names a block entity type by the LAST name registered for it, and a
            // WorldEdit / schematic import refuses a block entity whose name differs from its block's entityClass
            // ("There is already ... BEUniversalDisplay, expected BEUniversalDisplay") - every display was pasted
            // empty. See LEGACY ALIASES.
            api.RegisterBlockEntityClass("BEWindowDisplay", typeof(BEUniversalDisplay));
            api.RegisterBlockEntityClass("BEUniversalDisplay", typeof(BEUniversalDisplay));

            // The name modders type into their own blocktype JSON, so it does not say "Window".
            api.RegisterBlockBehaviorClass("DisplaySurfaces", typeof(BlockBehaviorDisplaySurfaces));

            // The AutoBoxes Kit: the invisible filler (assets blocktypes/autoboxesfiller.json) in every space a window
            // reaches.
            api.RegisterBlockClass("UDAutoBoxesFiller", typeof(BlockAutoBoxesFiller));
            api.RegisterBlockEntityClass("UDAutoBoxesFiller", typeof(BEAutoBoxesFiller));

            // The window settings the kit does not have (src/reach/): for now, each pane's 90-degree fallback.
            api.RegisterBlockBehaviorClass("UDAutoBoxes", typeof(Reach.BlockBehaviorUDAutoBoxes));

            // ── LEGACY ALIASES ──────────
            //
            // A registered name is what a blocktype's JSON asks for by string, so renaming one without keeping the old
            // alive is an instant crash for anything already shipped: "Don't know how to instantiate block of class
            // 'BlockWindowDisplay'".
            //
            // Registering a second name against the SAME type costs nothing and means an old content zip and a new one
            // both work against this lib. Do not remove them.
            api.RegisterBlockClass("BlockWindowDisplay", typeof(BlockUniversalDisplay));
            // (the BEWindowDisplay alias is registered above, before BEUniversalDisplay - the order matters)
            api.RegisterBlockBehaviorClass("WindowSurfaces", typeof(BlockBehaviorDisplaySurfaces));
        }

        /// <summary>The server rules last pushed to players (server side); null before the first.</summary>
        private static (float, bool, bool, bool, int, int, bool)? lastServerRules;

        private static (float, bool, bool, bool, int, int, bool) RulesOf(UniversalDisplayLibConfig c)
            => (c.HeightLimitVoxels, c.PrecisePlacement, c.AllowItemOverlap, c.RoomSafeOpening, c.SizeMinPercent, c.SizeMaxPercent, c.CoveredWindowsWeather);

        /// <summary>
        /// Take the server's rules into the shared statics. The client does this when told; the server does it on a
        /// reload (see ApplyConfigReload). ONE copy of the assignments.
        /// </summary>
        private static void ApplyRules(PlacementLimitsPacket packet)
        {
            PlacementHeight.ServerLimit = Math.Clamp(packet.HeightLimitVoxels, 1f, 16f);
            ServerRules.AllowOverlap = packet.AllowItemOverlap;
            ServerRules.RoomSafe = packet.RoomSafeOpening;
            ServerRules.Precise = packet.PrecisePlacement;
            ServerRules.CoveredWeather = packet.CoveredWindowsWeather;
            // 0 = an older lib that does not send them: keep this side's own
            PlacementScale.ServerMinPercent = packet.SizeMinPercent > 0 ? Math.Clamp(packet.SizeMinPercent, 10, 100) : null;
            PlacementScale.ServerMaxPercent = packet.SizeMaxPercent > 0 ? Math.Clamp(packet.SizeMaxPercent, 100, 400) : null;
            if (PlacementScale.Local > 0f) PlacementScale.Local = PlacementScale.Clamp(PlacementScale.Local);
        }

        /// <summary>
        /// The server's rules as they stand right now. ONE builder, used by both the join push and the reload push, so
        /// the two cannot come to disagree.
        /// </summary>
        private static PlacementLimitsPacket ServerRulesPacket() => new PlacementLimitsPacket
        {
            HeightLimitVoxels = Math.Clamp(UniversalDisplayLibConfig.Current?.HeightLimitVoxels ?? 8f, 1f, 16f),
            AllowItemOverlap = UniversalDisplayLibConfig.Current?.AllowItemOverlap ?? false,
            RoomSafeOpening = UniversalDisplayLibConfig.Current?.RoomSafeOpening ?? false,
            PrecisePlacement = UniversalDisplayLibConfig.Current?.PrecisePlacement ?? true,
            CoveredWindowsWeather = UniversalDisplayLibConfig.Current?.CoveredWindowsWeather ?? false,
            SizeMinPercent = Math.Clamp(UniversalDisplayLibConfig.Current?.SizeMinPercent ?? 25, 10, 100),
            SizeMaxPercent = Math.Clamp(UniversalDisplayLibConfig.Current?.SizeMaxPercent ?? 200, 100, 400),
        };

        public const string ChannelName = "universaldisplaylib-linkedopen";

        public override void StartServerSide(ICoreServerAPI api)
        {
            // Server-side statics survive a world change just as the client ones do — see ForgetAll for what carries
            // over if this is skipped.
            PlacementRotation.ForgetAll();
            StackSnap.StartServer(api);
            PlacementHeight.ForgetAll();
            PlacementScale.ForgetAll();
            PlacementTilt.ForgetAll();
            MeasuredItemSizes.ForgetAll();
            WornShapeMesh.ForgetAll();
            BlockBehaviorDisplaySurfaces.ForgetDisplayData();
            BEUniversalDisplay.ForgetServerInstances();
            lastServerRules = UniversalDisplayLibConfig.Current == null ? null : RulesOf(UniversalDisplayLibConfig.Current);

            // TELL EACH PLAYER THE LIMIT AS THEY ARRIVE. The step is theirs; the limit is ours, because the height is
            // stored on the block and everyone sees it. Without this the client clamps its ghost with its own config
            // and draws a height the server then pulls back.
            api.Event.PlayerNowPlaying += byPlayer =>
                ServerChannel?.SendPacket(ServerRulesPacket(), byPlayer as IServerPlayer);

            ServerChannel = api.Network.RegisterChannel(ChannelName)
                .RegisterMessageType<PlacementRotationPacket>()
                .RegisterMessageType<RotateStoredItemPacket>()
                .RegisterMessageType<PlacementHeightPacket>()
                .RegisterMessageType<AdjustStoredItemHeightPacket>()
                .RegisterMessageType<PlacementLimitsPacket>()
                .RegisterMessageType<MeasuredItemSizePacket>()
                .RegisterMessageType<PlacementScalePacket>()
                .RegisterMessageType<AdjustStoredItemScalePacket>()
                .RegisterMessageType<FloatMenuOpenPacket>()
                .RegisterMessageType<FloatTunePacket>()
                .RegisterMessageType<WindSoundPacket>()
                .RegisterMessageType<PlacementTiltPacket>()
                .RegisterMessageType<AdjustStoredItemTiltPacket>()
                .SetMessageHandler<PlacementTiltPacket>((player, packet) =>
                    PlacementTilt.Remember(player?.PlayerUID, packet?.Forward ?? 0f, packet?.Sideways ?? 0f))
                .SetMessageHandler<AdjustStoredItemTiltPacket>((player, packet) =>
                {
                    if (packet?.SlotId == null) return;
                    var pos = new BlockPos(packet.X, packet.Y, packet.Z);
                    if (!MayEditStoredItem(api, player, pos, packet.SlotId)) return;
                    if (BEUniversalDisplay.At(api.World.BlockAccessor, pos) is { } be)
                        be.AdjustStoredItemTilt(packet.SlotId, packet.Sideways, packet.Down, packet.StepDeg, player);
                })
                .SetMessageHandler<MeasuredItemSizePacket>(MeasuredItemSizes.Receive)
                .SetMessageHandler<FloatTunePacket>((player, packet) =>
                {
                    if (packet?.SpotId == null) return;
                    var pos = new BlockPos(packet.X, packet.Y, packet.Z);
                    if (!MayEditStoredItem(api, player, pos, packet.SpotId)) return;
                    if (BEUniversalDisplay.At(api.World.BlockAccessor, pos) is { } be)
                        be.SetFloatTuning(packet.SpotId, packet.Reset ? null
                            : new FloatTuning(packet.Rise, packet.Tilt, packet.Rot, packet.Spin, packet.Bob, packet.BobSeconds,
                                              packet.TiltForward, packet.OffsetX, packet.OffsetZ));
                })
                .SetMessageHandler<PlacementScalePacket>((player, packet) =>
                    PlacementScale.Remember(player?.PlayerUID, packet?.Scale ?? 1f))
                .SetMessageHandler<AdjustStoredItemScalePacket>((player, packet) =>
                {
                    if (packet?.SlotId == null) return;
                    var pos = new BlockPos(packet.X, packet.Y, packet.Z);
                    if (!MayEditStoredItem(api, player, pos, packet.SlotId)) return;
                    if (BEUniversalDisplay.At(api.World.BlockAccessor, pos) is { } be)
                        be.AdjustStoredItemScale(packet.SlotId, packet.Down, player);
                })
                .SetMessageHandler<PlacementRotationPacket>((player, packet) =>
                    PlacementRotation.Remember(player?.PlayerUID, packet?.Deg ?? 0, packet?.Pending == true || (packet?.Deg ?? 0) != 0))
                .SetMessageHandler<PlacementHeightPacket>((player, packet) =>
                    PlacementHeight.Remember(player?.PlayerUID, packet?.Voxels ?? 0f))
                .SetMessageHandler<AdjustStoredItemHeightPacket>((player, packet) =>
                {
                    if (packet?.SlotId == null) return;

                    var pos = new BlockPos(packet.X, packet.Y, packet.Z);
                    if (!MayEditStoredItem(api, player, pos, packet.SlotId)) return;

                    if (BEUniversalDisplay.At(api.World.BlockAccessor, pos) is { } be)
                    {
                        be.AdjustStoredItemHeight(packet.SlotId, packet.Down, packet.StepVoxels, player);
                    }
                })
                .SetMessageHandler<RotateStoredItemPacket>((player, packet) =>
                {
                    if (packet?.SlotId == null) return;

                    var pos = new BlockPos(packet.X, packet.Y, packet.Z);
                    if (!MayEditStoredItem(api, player, pos, packet.SlotId)) return;

                    if (BEUniversalDisplay.At(api.World.BlockAccessor, pos) is { } be)
                    {
                        be.RotateStoredItem(packet.SlotId, player, packet.Reverse, packet.StepDeg);
                    }
                });

            // The per-player pending turn / nudge / size go with the player, so a long-running server does not keep one
            // entry for everyone who ever joined.
            api.Event.PlayerDisconnect += byPlayer =>
            {
                PlacementRotation.Remember(byPlayer?.PlayerUID, 0, pending: false);
                PlacementHeight.Forget(byPlayer?.PlayerUID);
                PlacementScale.Remember(byPlayer?.PlayerUID, 0f);
                PlacementTilt.Forget(byPlayer?.PlayerUID);
            };
        }

        /// <summary>
        /// Server: the checks every "change an item already on a display" packet passes before it is acted on. The
        /// position and slot id come from the client, so: a sane slot id, within 12 blocks (comfortably beyond normal
        /// reach), and LAND CLAIMS: a right-click on a display always asks the claim, and without this the mouse wheel
        /// would let anyone turn, raise or resize the items on a display inside someone else's claim. TryAccess tells
        /// the player why itself.
        /// </summary>
        /// <summary>
        /// Server: open the levitating display's menu for this player (the claim was checked by the click).
        /// </summary>
        public static void OpenFloatMenu(IServerPlayer player, BlockPos pos, string spotId)
        {
            if (player == null || pos == null || spotId == null) return;
            ServerChannel?.SendPacket(new FloatMenuOpenPacket { X = pos.X, Y = pos.Y, Z = pos.Z, SpotId = spotId }, player);
        }

        private static bool MayEditStoredItem(ICoreServerAPI api, IServerPlayer player, BlockPos pos, string slotId)
        {
            if (slotId == null || slotId.Length > 128 || player?.Entity == null) return false;
            if (player.Entity.Pos.AsBlockPos.DistanceTo(pos) > 12) return false;
            return api.World.Claims.TryAccess(player, pos, EnumBlockAccessFlags.Use);
        }

        public override void StartClientSide(ICoreClientAPI api)
        {
            // The wheel's two modifiers, remappable in Controls . No handler: they only matter while the wheel turns
            // (OnMouseWheel -> HotKeyHeld), and pressing one alone must still sprint / sneak as normal.
            // CONTROLS ORDER (the game lists a category's keys in the order they are registered): the adjust key and its
            // cycle, then each adjustment's own key, then the other keys (stack snapping, the outline, display placement)
            api.Input.RegisterHotKey(TurnHotKey, Lang.Get("universaldisplaylib:hotkey-turn"), GlKeys.ControlLeft, HotkeyType.CharacterControls);
            // CYCLE THE ADJUST MODE: this key pressed while the Turn key is held (Sprint + R by default). Pressed alone
            // it is not ours - the handler lets it through.
            api.Input.RegisterHotKey(AdjustModeHotKey, Lang.Get("universaldisplaylib:hotkey-adjustmode"), GlKeys.R, HotkeyType.CharacterControls);
            api.Input.SetHotKeyHandler(AdjustModeHotKey, _ =>
            {
                if (!HotKeyHeld(api, TurnHotKey)) return false;
                // the backwards key held (Shift + R) is its own handler's
                if (HotKeyHeld(api, AdjustModeBackHotKey)) return false;
                Mode = (AdjustMode)(((int)Mode + 1) % ModeLangKeys.Length);
                modeHud?.Update();   // the label under the crosshair changes at once
                return true;
            });
            // AND BACKWARDS (Shift + R by default), next to the forwards key in Controls. The forwards handler steps aside
            // while this binding is held, so the order does not matter for Shift + R.
            api.Input.RegisterHotKey(AdjustModeBackHotKey, Lang.Get("universaldisplaylib:hotkey-adjustmodeback"), GlKeys.R,
                HotkeyType.CharacterControls, false, false, true);
            api.Input.SetHotKeyHandler(AdjustModeBackHotKey, _ =>
            {
                if (!HotKeyHeld(api, TurnHotKey)) return false;
                Mode = (AdjustMode)(((int)Mode + ModeLangKeys.Length - 1) % ModeLangKeys.Length);
                modeHud?.Update();
                return true;
            });

            // EACH ADJUSTMENT'S OWN KEY (held + wheel). No handlers: like the adjust key they only matter while the wheel
            // turns, and pressed alone they do what they always did (Shift sneaks). Height and size on the keys they had
            // before the cycle; turning and the tilts on keys that were free (L, Y, Z).
            api.Input.RegisterHotKey(RotateHotKey, Lang.Get("universaldisplaylib:hotkey-rotate"), GlKeys.L, HotkeyType.CharacterControls);
            api.Input.RegisterHotKey(HeightHotKey, Lang.Get("universaldisplaylib:hotkey-height"), GlKeys.ShiftLeft, HotkeyType.CharacterControls);
            api.Input.RegisterHotKey(SizeHotKey, Lang.Get("universaldisplaylib:hotkey-size"), GlKeys.AltLeft, HotkeyType.CharacterControls);
            api.Input.RegisterHotKey(TiltForwardHotKey, Lang.Get("universaldisplaylib:hotkey-tiltforward"), GlKeys.Y, HotkeyType.CharacterControls);
            api.Input.RegisterHotKey(TiltSidewaysHotKey, Lang.Get("universaldisplaylib:hotkey-tiltsideways"), GlKeys.Z, HotkeyType.CharacterControls);

            // the other keys, after the adjust ones
            StackSnap.StartClient(api);

            // THE MODE BY THE CROSSHAIR while an adjust key is held over something the wheel would adjust
            // (AdjustModeHud)
            modeHud = new AdjustModeHud(api, () => HeldAdjust(api) != null && AdjustTargetUnderAim(api));
            modeHudTick = api.Event.RegisterGameTickListener(_ => modeHud?.Update(), 50);

            // Client-only: guards an IndexOutOfRange crash inside vanilla's own
            // BlockBehaviorDisplay.placingItemsPreview, which our three-surface blocks make reachable. See
            // VanillaDisplayBoundsPatch for the mechanism.
            VanillaDisplayBoundsPatch.Apply(api);

            // Client-only, kept for the whole run: an empty entry in vanilla's clutter mesh cache crashed leaving a
            // world (ShapeCacheExitGuard)
            ShapeCacheExitGuard.Apply(api);

            // Item boxes from what is visible, not from see-through sheet
            VisibleExtent.Start(api);

            // R is the adjust-mode key (with the Turn key held - see AdjustModeHotKey). The lang entry
            // `placement-rotation` is still read by the info-panel fallback in BEUniversalDisplay.GetBlockInfo.

            // Show the footprint outline on demand, whatever PlacementBox is set to. For lining something up precisely
            // without going to the config and back — the setting is the preference, this is "show me while I do this",
            // so it is not persisted and returns to the configured behaviour next session.
            api.Input.RegisterHotKey("windowdisplaybox", Lang.Get("universaldisplaylib:hotkey-outline"),
                GlKeys.B, HotkeyType.CharacterControls);
            api.Input.SetHotKeyHandler("windowdisplaybox", _ =>
            {
                BlockBehaviorDisplaySurfaces.ForceFootprintBox =
                    !BlockBehaviorDisplaySurfaces.ForceFootprintBox;

                api.TriggerIngameError(this, "windowdisplaybox",
                    Lang.Get(BlockBehaviorDisplaySurfaces.ForceFootprintBox
                        ? "universaldisplaylib:placement-box-on"
                        : "universaldisplaylib:placement-box-off"));
                return true;
            });
            // display placement (Ground / Chiseled Block Display) last, when either is installed - its handler is set by
            // OptionalDisplays.GroundToggle, which runs after this mod system
            if (OptionalDisplays.DisplayFeatures.Any(api)) OptionalDisplays.GroundToggle.RegisterHotKey(api);

            // Sprint + mouse wheel — the ONLY way to turn an item, held or placed, since the R key went. Free rotation
            // is why: 24 presses to get round at the default 15°, against one gesture that also goes both ways.
            //
            // A NAMED handler, not a lambda, so Dispose can unsubscribe it. An anonymous subscription with no matching
            // -= accumulates if this mod system is ever set up twice in one process, and the symptom would be the wheel
            // turning an item two or three steps per notch after rejoining a world.
            capi = api;
            api.Event.MouseWheelMove += OnMouseWheel;

            // Both named handlers with a matching -= in Dispose, for the reason above.
            api.Event.AfterActiveSlotChanged += OnActiveSlotChanged;

            // Client-side statics survive leaving a world, so they are cleared here rather than left holding the last
            // world's state: a pending placement angle would otherwise carry over into a new world, and the outline
            // override would still be on with nothing having toggled it.
            PlacementRotation.Local = 0;
                PlacementRotation.LocalPending = false;
            PlacementHeight.Local = 0f;

            // A static outlives a world, and the next server is not necessarily this one. Null means "not told yet",
            // which falls back to our own config.
            PlacementHeight.ServerLimit = null;
            PlacementScale.ServerMinPercent = null;
            PlacementScale.ServerMaxPercent = null;
            PlacementScale.Local = 0f;
            PlacementTilt.LocalForward = PlacementTilt.LocalSideways = 0f;
            Mode = AdjustMode.Turn;
            ServerRules.Forget();
            BlockBehaviorDisplaySurfaces.ForceFootprintBox = false;
            BEUniversalDisplay.LiveClientInstances.Clear();
            BEUniversalDisplay.ForgetBlockLookups();
            DisplaySoundHandler.ResetShared();

            // The size editor's state, both halves. Carrying either into a new world would mean items silently sized
            // from the last one, and a mode left on that nothing visibly switched on — the same class of fault as the
            // four statics found by the audit. The overrides are session-only by design; this is where the session
            // ends.
            TuningFiles.SizesDirty = false;
            BlockBehaviorDisplaySurfaces.SizeOverrides.Clear();
            BlockBehaviorDisplaySurfaces.ForgetDisplayData();
            MeasuredItemSizes.ForgetAll();
            WornShapeMesh.ForgetAll();

            TuningFiles.ResetSession();

            // The folder and file exist from startup, not from the first tuned item, so they can be found and opened
            // before there is anything in them.
            TuningFiles.EnsureFile(api);

            // The tuner window. A CHAT COMMAND rather than a hotkey: it is opened occasionally and deliberately, where
            // the K cycle is the quick in-passing nudge, and a command costs no key binding in a list players scroll
            // through.
            tuner = new GuiDialogItemTuner(api);
            api.ChatCommands.Create("udedit")
                .WithDescription("Open the Window Display item tuner (box size and transform)")
                .HandleWith(_ =>
                {
                    // Opens with NOTHING targeted rather than refusing, so an empty window explains itself. Refusing is
                    // how the size file looked broken when it simply had nothing to say yet.
                    tuner.TryOpen();
                    return TextCommandResult.Success();
                });

            RegisterTransformEditor(api);

            // A see-through copy of the held item inside the outline box. The ONLY per-frame renderer in the mod, so it
            // is behind a config switch and unregisters cleanly.
            if (UniversalDisplayLibConfig.Current?.PlacementGhost == true)
            {
                ghostRenderer = new PlacementGhostRenderer(api);
                api.Event.RegisterRenderer(ghostRenderer, EnumRenderStage.Opaque, "windowdisplayghost");
            }

            ClientChannel = api.Network.RegisterChannel(ChannelName)
                .RegisterMessageType<PlacementRotationPacket>()
                // Registered here as well as on the server: a message type has to be known to BOTH channels. Missing on
                // this side, SendPacket goes nowhere and fails silently.
                .RegisterMessageType<RotateStoredItemPacket>()
                .RegisterMessageType<PlacementHeightPacket>()
                .RegisterMessageType<AdjustStoredItemHeightPacket>()
                .RegisterMessageType<PlacementLimitsPacket>()
                // measured item sizes go to the server (MeasuredItemSizes); registered on both sides like every type
                .RegisterMessageType<MeasuredItemSizePacket>()
                // resize - last, in the same order as the server's list
                .RegisterMessageType<PlacementScalePacket>()
                .RegisterMessageType<AdjustStoredItemScalePacket>()
                // the levitating display's menu - last, in the same order as the server's list
                .RegisterMessageType<FloatMenuOpenPacket>()
                .RegisterMessageType<FloatTunePacket>()
                // the wind's creaks and rattles, played here at this player's volume - last, in the same order as the
                // server's list
                .RegisterMessageType<WindSoundPacket>()
                // the tilt (ItemTilt) - last, in the same order as the server's list
                .RegisterMessageType<PlacementTiltPacket>()
                .RegisterMessageType<AdjustStoredItemTiltPacket>()
                .SetMessageHandler<PlacementTiltPacket>(packet =>
                {
                    PlacementTilt.LocalForward = PlacementTilt.Normalise(packet?.Forward ?? 0f);
                    PlacementTilt.LocalSideways = PlacementTilt.Normalise(packet?.Sideways ?? 0f);
                })
                .SetMessageHandler<WindSoundPacket>(packet => WindSounds.Play(api, packet))
                .SetMessageHandler<FloatMenuOpenPacket>(packet =>
                {
                    if (packet?.SpotId == null) return;
                    var pos = new BlockPos(packet.X, packet.Y, packet.Z);
                    if (BEUniversalDisplay.At(api.World.BlockAccessor, pos) is not { } be) return;
                    floatTuner?.TryClose();
                    floatTuner = new GuiDialogFloatTuner(api, be, packet.SpotId);
                    floatTuner.TryOpen();
                })
                // The server's rule, not ours - see PlacementHeight.Limit.
                .SetMessageHandler<PlacementLimitsPacket>(packet =>
                {
                    if (packet == null) return;

                    ApplyRules(packet);

                    // The grid was built at block load, before we knew any of this, so the value alone changes nothing
                    // - it has to be rebuilt. Returns -1 and does no work when it already matches, which is the usual
                    // case.
                    int rebuilt = BlockBehaviorDisplaySurfaces.RebuildAll(api);
                    if (rebuilt >= 0)
                    {
                        api.Logger.Notification(
                            "[UniversalDisplayLib] Server uses {0} placement; rebuilt {1} block type(s).",
                            packet.PrecisePlacement ? "half-voxel" : "whole-voxel", rebuilt);
                    }
                })
                // The server owns the value after a placement and pushes it back
                .SetMessageHandler<PlacementRotationPacket>(packet =>
                {
                    if (packet?.PlacedSlot != null)
                        PlacementGhostRenderer.PlacementCommitted(new BlockPos(packet.X, packet.Y, packet.Z, packet.Dimension), packet.PlacedSlot);
                    PlacementRotation.Local = PlacementRotation.Normalise(packet?.Deg ?? 0);
                    PlacementRotation.LocalPending = packet?.Pending == true;
                })
                .SetMessageHandler<PlacementHeightPacket>(packet =>
                    PlacementHeight.Local = PlacementHeight.Clamp(packet?.Voxels ?? 0f))
                .SetMessageHandler<PlacementScalePacket>(packet =>
                    PlacementScale.Local = (packet?.Scale ?? 0f) > 0f ? PlacementScale.Clamp(packet.Scale) : 0f);
        }

        /// <summary>
        /// Wires up the in-game transform editor: its tab, and the two event bus listeners that bridge the editor's
        /// flat attribute name to the real value at <c>displayable.&lt;category&gt;.transform</c>.
        ///
        /// **ALL OF IT REGISTERED EXACTLY ONCE, HERE.** `IEventAPI` has no way to remove an event bus listener —
        /// `UnregisterCallback` and `UnregisterGameTickListener` exist, nothing for the bus — so anything registered
        /// per block entity accumulates for the whole session and holds every block entity it captured.
        ///
        /// The set-handler walks <see cref="BEUniversalDisplay.LiveClientInstances"/>, which is maintained by
        /// Initialize and Cleanup and therefore reflects what is loaded now.
        /// </summary>
        private static void RegisterTransformEditor(ICoreClientAPI api)
        {
            // The editor's tab strip is fixed width and every mod registering a transform competes for it, so the title
            // is short on purpose — long ones overflow and the tab renders invisible until hovered.
            if (!GuiDialogTransformEditor.extraTransforms.Any(
                    x => x.AttributeName == BlockBehaviorDisplaySurfaces.TransformTarget))
            {
                GuiDialogTransformEditor.extraTransforms.Add(new TransformConfig
                {
                    Title = "Universal Display",
                    AttributeName = BlockBehaviorDisplaySurfaces.TransformTarget
                });
            }

            api.Event.RegisterEventBusListener((string eventName, ref EnumHandling handling, IAttribute data) =>
            {
                if (data is not TreeAttribute tree) return;
                if (tree.GetString("target") != BlockBehaviorDisplaySurfaces.TransformTarget) return;

                BlockBehaviorDisplaySurfaces.HandleGetTransform(api, tree, ref handling);
            }, 0.5, "ongettransform");

            api.Event.RegisterEventBusListener((string eventName, ref EnumHandling handling, IAttribute data) =>
            {
                if (data is not TreeAttribute tree) return;
                if (tree.GetString("target") != BlockBehaviorDisplaySurfaces.TransformTarget) return;

                // Written to the collectible ONCE — it is shared by every stack of that item, so doing it per window
                // was always redundant work.
                //
                // The write itself lives beside HandleGetTransform rather than here, so the two cannot disagree about
                // which entry they are editing. They did: the get side resolved the category from the aimed window
                // while this side hardcoded the default, and every shipped marker declares `-windowdisplay` — so the
                // editor read `displayable.windowdisplay` and wrote `displayable.shelf`.
                BlockBehaviorDisplaySurfaces.HandleSetTransform(api, tree);

                // ToArray so a window unloading mid-iteration cannot invalidate the set.
                foreach (BEUniversalDisplay be in BEUniversalDisplay.LiveClientInstances.ToArray())
                {
                    be.ApplyTransformEdit();
                }

                // Read the applied value straight back out and write it to item-transforms.txt, so the numbers never
                // have to be copied off the dialog by hand.
                TuningFiles.RecordTransformEdit(api);
            }, 0.5, "onsettransform");
        }

        /// <summary>
        /// Steps the pending angle and tells the server. <paramref name="direction"/> is +1 or -1. Sprint + wheel is
        /// the only caller; a separate method because the send must not be forgotten.
        ///
        /// The server places from what it was last told, so it is told now rather than at placement time — the
        /// placement interaction carries no room for extra data.
        /// </summary>
        private static void RotatePlacement(ICoreClientAPI api, int direction, float seed = 0)
        {
            PlacementRotation.Local = PlacementRotation.Normalise(
                (PlacementRotation.LocalPending ? PlacementRotation.Local : (int)Math.Round(seed)) + direction * PlacementRotation.Step);
            PlacementRotation.LocalPending = true;

            ClientChannel?.SendPacket(new PlacementRotationPacket { Deg = PlacementRotation.Local, Pending = true });

            // The angle in words every notch, as size and tilt say theirs
            SayAdjust(api, "windowdisplayrotate", "universaldisplaylib:placement-rotation", PlacementRotation.Local);
        }

        /// <summary>
        /// Handles one wheel notch, and reports whether it was ours to handle — which is also the gate on consuming the
        /// event. Without that gate the mod would swallow sprint+wheel everywhere in the world, so this answers NO for
        /// anything that is not one of our surfaces.
        /// </summary>
        /// <summary>
        /// Held item + an aim another mod would start a display block on (PlacementGhostRenderer.BareGhostSources).
        /// </summary>
        /// <summary>
        /// Client: the aim is on something Sprint + wheel would adjust - a display, an item on one, or a placing ghost.
        /// </summary>
        internal static bool AdjustTargetUnderAim(ICoreClientAPI api)
        {
            IPlayer player = api?.World?.Player;
            if (player == null) return false;
            if (BEUniversalDisplay.ChisellingToolsHeld(player.InventoryManager?.ActiveHotbarSlot, player)) return false;
            BlockSelection sel = BEUniversalDisplay.WindowSelection(api.World.BlockAccessor, player.CurrentBlockSelection);
            if (sel == null) return false;
            Block block = api.World.BlockAccessor.GetBlock(sel.Position);
            if (block?.GetBehavior<BlockBehaviorDisplaySurfaces>() != null
                || BEUniversalDisplay.At(api.World.BlockAccessor, sel.Position)?.SurfaceBehavior != null) return true;
            return AimsAtBareGhost(api, sel, out _);
        }

        private static bool AimsAtBareGhost(ICoreClientAPI api, BlockSelection sel, out float angle)
        {
            angle = 0;
            ItemSlot held = api.World.Player?.Entity?.RightHandItemSlot;
            if (held == null || held.Empty) return false;
            foreach (var source in PlacementGhostRenderer.BareGhostSources)
                if (source(api, held, sel, out var target, out var onTarget)
                    && WheelTargetsHeldPreview(target, onTarget, held, out angle)) return true;
            return false;
        }

        internal static bool WheelTargetsHeldPreview(BEUniversalDisplay target, BlockSelection selection, ItemSlot held, out float angle)
        {
            angle = 0;
            if (!(held is { Empty: false } && target?.SurfaceBehavior is { } behavior
                && behavior.TryGetGhostOn(target, selection, held, out var loc, out _, out angle, out _))) return false;
            // The ghost's angle includes the surface's own facing - pad and stack previews alike, while the pending
            // turn is kept without it. Taken off only for pads, the first Sprint + wheel notch on a stacked ghost would
            // jump by the facing.
            angle -= target.SurfaceFacingDeg(behavior.GetSurface(loc.SurfaceIndex));
            return true;
        }

        private static bool TryWheelRotate(ICoreClientAPI api, bool forward)
        {
            if (BEUniversalDisplay.ChisellingToolsHeld(api.World.Player?.InventoryManager?.ActiveHotbarSlot, api.World.Player)) return false;
            // as the window owning the aimed box sees it - an item stacked above its shelf is aimed at through a filler
            BlockSelection sel = BEUniversalDisplay.WindowSelection(api.World.BlockAccessor, api.World.Player?.CurrentBlockSelection);
            if (sel == null) return false;

            Block block = api.World.BlockAccessor.GetBlock(sel.Position);
            if (block?.GetBehavior<BlockBehaviorDisplaySurfaces>() == null
                && BEUniversalDisplay.At(api.World.BlockAccessor, sel.Position)?.SurfaceBehavior == null)
            {
                // bare ground a pile would start on (a ghost shows there): turn what is about to be placed
                if (!AimsAtBareGhost(api, sel, out float seed)) return false;
                RotatePlacement(api, forward ? 1 : -1, seed);
                return true;
            }

            DisplaySlotId loc = DisplaySlotId.Decode(sel.SelectionBoxId);
            if (loc == null)
            {
                if (!AimsAtBareGhost(api, sel, out float seed)) return false;
                RotatePlacement(api, forward ? 1 : -1, seed);
                return true;
            }

            if (loc.IsPlacedItem)
            {
                var targetDisplay = BEUniversalDisplay.At(api.World.BlockAccessor, sel.Position);
                var pendingHeld = api.World.Player?.InventoryManager?.ActiveHotbarSlot;
                if (WheelTargetsHeldPreview(targetDisplay, sel, pendingHeld, out float angle))
                {
                    RotatePlacement(api, forward ? 1 : -1, angle);
                    return true;
                }
                // A locked chiselled design does not turn. Said here rather than server-side because only the client
                // can raise an ingame error; the REFUSAL still lives in BEUniversalDisplay.RotateStoredItem, which is
                // what a hand-made packet would meet. This is the message, not the guard.
                //
                // Returns TRUE: the notch was ours and was handled, so the wheel must still be consumed or it falls
                // through to the hotbar and the player's held slot changes every time they try.
                if (BEUniversalDisplay.At(api.World.BlockAccessor, sel.Position) is { } be
                    && be.IsSlotLocked(loc.Encoded))
                {
                    api.TriggerIngameError(api, "displaylocked",
                        Lang.Get("universaldisplaylib:item-locked"));
                    return true;
                }

                // Turning something already on the sill is server state, so it travels as a packet. Sent without
                // waiting for the wrench's usual interaction path, which a wheel notch never enters.
                ClientChannel?.SendPacket(new RotateStoredItemPacket
                {
                    X = sel.Position.X,
                    Y = sel.Position.Y,
                    Z = sel.Position.Z,
                    SlotId = loc.Encoded,
                    Reverse = !forward,

                    // THIS player's step, so turning something already on the shelf moves it by the same amount as
                    // turning the ghost does.
                    StepDeg = PlacementRotation.Step,
                });
                return true;
            }

            // A pad: turn what is about to be placed, which needs something in hand.
            ItemSlot held = api.World.Player?.Entity?.RightHandItemSlot;
            if (held == null || held.Empty) return false;

            var padDisplay = BEUniversalDisplay.At(api.World.BlockAccessor, sel.Position);
            if (!WheelTargetsHeldPreview(padDisplay, sel, held, out float padAngle)) return false;
            RotatePlacement(api, forward ? 1 : -1, padAngle);
            return true;
        }

        /// <summary>
        /// Steps the pending height nudge and tells the server, for the same reason <see cref="RotatePlacement"/> does
        /// — the server places from what it was last told, and the placement interaction carries no room for the value.
        /// </summary>
        /// <summary>
        /// The adjust value by the crosshair (the game's short message line). Skipped when the text cannot be looked up
        /// (no language loaded - the test programs' stand-in game).
        /// </summary>
        private static void SayAdjust(ICoreClientAPI api, string code, string langKey, params object[] args)
        {
            if (api == null) return;
            string text;
            try { text = Lang.Get(langKey, args); }
            catch (Exception) { return; }
            api.TriggerIngameError(api, code, text);
        }

        private static void AdjustPlacementHeight(ICoreClientAPI api, int direction)
        {
            PlacementHeight.Local = PlacementHeight.Clamp(
                PlacementHeight.Local + direction * PlacementHeight.Step);

            ClientChannel?.SendPacket(new PlacementHeightPacket { Voxels = PlacementHeight.Local });

            // The nudge in words every notch, as size and tilt say theirs
            SayAdjust(api, "windowdisplayheight", "universaldisplaylib:placement-height", PlacementHeight.Local);
        }

        /// <summary>
        /// One wheel notch of height, and whether it was ours — the same gate as <see cref="TryWheelRotate"/>, so
        /// sneak+wheel is never swallowed away from one of our surfaces.
        /// </summary>
        private static bool TryWheelHeight(ICoreClientAPI api, bool up)
        {
            if (BEUniversalDisplay.ChisellingToolsHeld(api.World.Player?.InventoryManager?.ActiveHotbarSlot, api.World.Player)) return false;
            // as the window owning the aimed box sees it - an item stacked above its shelf is aimed at through a filler
            BlockSelection sel = BEUniversalDisplay.WindowSelection(api.World.BlockAccessor, api.World.Player?.CurrentBlockSelection);
            if (sel == null) return false;

            Block block = api.World.BlockAccessor.GetBlock(sel.Position);
            if (block?.GetBehavior<BlockBehaviorDisplaySurfaces>() == null
                && BEUniversalDisplay.At(api.World.BlockAccessor, sel.Position)?.SurfaceBehavior == null)
            {
                // bare ground a pile would start on: raise / lower what is about to be placed
                if (!AimsAtBareGhost(api, sel, out _)) return false;
                AdjustPlacementHeight(api, up ? 1 : -1);
                return true;
            }

            DisplaySlotId loc = DisplaySlotId.Decode(sel.SelectionBoxId);
            if (loc == null)
            {
                if (!AimsAtBareGhost(api, sel, out _)) return false;
                AdjustPlacementHeight(api, up ? 1 : -1);
                return true;
            }

            if (loc.IsPlacedItem)
            {
                var targetDisplay = BEUniversalDisplay.At(api.World.BlockAccessor, sel.Position);
                var pendingHeld = api.World.Player?.InventoryManager?.ActiveHotbarSlot;
                if (WheelTargetsHeldPreview(targetDisplay, sel, pendingHeld, out _))
                {
                    AdjustPlacementHeight(api, up ? 1 : -1);
                    return true;
                }
                // The nudge half of the lock message — see TryWheelRotate for why it is said on this side and enforced
                // on the other.
                if (BEUniversalDisplay.At(api.World.BlockAccessor, sel.Position) is { } be
                    && be.IsSlotLocked(loc.Encoded))
                {
                    api.TriggerIngameError(api, "displaylocked",
                        Lang.Get("universaldisplaylib:item-locked"));
                    return true;
                }

                // Moving something already on the sill is server state, so it travels as a packet, exactly as turning
                // one does.
                ClientChannel?.SendPacket(new AdjustStoredItemHeightPacket
                {
                    X = sel.Position.X,
                    Y = sel.Position.Y,
                    Z = sel.Position.Z,
                    SlotId = loc.Encoded,
                    Down = !up,

                    // THIS player's step, for the same reason the rotate packet carries one.
                    StepVoxels = PlacementHeight.Step,
                });
                return true;
            }

            // A pad: nudge what is about to be placed, which needs something in hand.
            ItemSlot held = api.World.Player?.Entity?.RightHandItemSlot;
            if (held == null || held.Empty) return false;

            AdjustPlacementHeight(api, up ? 1 : -1);
            return true;
        }

        /// <summary>Steps the pending tilt and tells the server, as AdjustPlacementScale does.</summary>
        private static void AdjustPlacementTilt(ICoreClientAPI api, int direction, bool sideways)
        {
            int step = direction * PlacementTilt.Step;
            if (sideways) PlacementTilt.LocalSideways = PlacementTilt.Normalise(PlacementTilt.LocalSideways + step);
            else PlacementTilt.LocalForward = PlacementTilt.Normalise(PlacementTilt.LocalForward + step);
            ClientChannel?.SendPacket(new PlacementTiltPacket { Forward = PlacementTilt.LocalForward, Sideways = PlacementTilt.LocalSideways });
            api?.TriggerIngameError(api, "windowdisplaytilt", Lang.Get("universaldisplaylib:placement-tilt",
                (int)Math.Round(PlacementTilt.LocalForward), (int)Math.Round(PlacementTilt.LocalSideways)));
        }

        /// <summary>
        /// One wheel notch of tilt - the gate and the split of <see cref="TryWheelScale"/>: an item already there is
        /// tilted by packet (server state), a pad or bare ground tilts what is about to be placed.
        /// </summary>
        private static bool TryWheelTilt(ICoreClientAPI api, bool up, bool sideways)
        {
            if (BEUniversalDisplay.ChisellingToolsHeld(api.World.Player?.InventoryManager?.ActiveHotbarSlot, api.World.Player)) return false;
            BlockSelection sel = BEUniversalDisplay.WindowSelection(api.World.BlockAccessor, api.World.Player?.CurrentBlockSelection);
            if (sel == null) return false;

            Block block = api.World.BlockAccessor.GetBlock(sel.Position);
            DisplaySlotId loc = DisplaySlotId.Decode(sel.SelectionBoxId);
            if ((block?.GetBehavior<BlockBehaviorDisplaySurfaces>() == null
                 && BEUniversalDisplay.At(api.World.BlockAccessor, sel.Position)?.SurfaceBehavior == null) || loc == null)
            {
                if (!AimsAtBareGhost(api, sel, out _)) return false;
                AdjustPlacementTilt(api, up ? 1 : -1, sideways);
                return true;
            }

            if (loc.IsPlacedItem)
            {
                var targetDisplay = BEUniversalDisplay.At(api.World.BlockAccessor, sel.Position);
                var pendingHeld = api.World.Player?.InventoryManager?.ActiveHotbarSlot;
                if (WheelTargetsHeldPreview(targetDisplay, sel, pendingHeld, out _))
                {
                    AdjustPlacementTilt(api, up ? 1 : -1, sideways);
                    return true;
                }
                if (targetDisplay != null && targetDisplay.IsSlotLocked(loc.Encoded))
                {
                    api.TriggerIngameError(api, "displaylocked", Lang.Get("universaldisplaylib:item-locked"));
                    return true;
                }
                ClientChannel?.SendPacket(new AdjustStoredItemTiltPacket
                {
                    X = sel.Position.X, Y = sel.Position.Y, Z = sel.Position.Z,
                    SlotId = loc.Encoded,
                    Sideways = sideways,
                    Down = !up,
                    StepDeg = PlacementTilt.Step,
                });
                return true;
            }

            ItemSlot held = api.World.Player?.Entity?.RightHandItemSlot;
            if (held == null || held.Empty) return false;
            AdjustPlacementTilt(api, up ? 1 : -1, sideways);
            return true;
        }

        /// <summary>Steps the pending size and tells the server, as AdjustPlacementHeight does.</summary>
        private static void AdjustPlacementScale(ICoreClientAPI api, int direction)
        {
            // from where it is now: the size already wound up, else the held item's own / its kind's remembered size
            float from = PlacementScale.Local > 0f
                ? PlacementScale.Local
                : ItemScale.BaseSize(api.World.Player, api.World.Player?.Entity?.RightHandItemSlot?.Itemstack);
            PlacementScale.Local = PlacementScale.Clamp(from + direction * PlacementScale.Step);
            ClientChannel?.SendPacket(new PlacementScalePacket { Scale = PlacementScale.Local });
            api?.TriggerIngameError(api, "windowdisplayscale",
                Lang.Get("universaldisplaylib:placement-scale", (int)Math.Round(PlacementScale.Local * 100f)));
        }

        /// <summary>
        /// One wheel notch of size - the gate and the split of <see cref="TryWheelHeight"/>: an item already there is
        /// sized by packet (server state), a pad or bare ground sizes what is about to be placed.
        /// </summary>
        private static bool TryWheelScale(ICoreClientAPI api, bool up)
        {
            if (BEUniversalDisplay.ChisellingToolsHeld(api.World.Player?.InventoryManager?.ActiveHotbarSlot, api.World.Player)) return false;
            BlockSelection sel = BEUniversalDisplay.WindowSelection(api.World.BlockAccessor, api.World.Player?.CurrentBlockSelection);
            if (sel == null) return false;

            Block block = api.World.BlockAccessor.GetBlock(sel.Position);
            DisplaySlotId loc = DisplaySlotId.Decode(sel.SelectionBoxId);
            if ((block?.GetBehavior<BlockBehaviorDisplaySurfaces>() == null
                 && BEUniversalDisplay.At(api.World.BlockAccessor, sel.Position)?.SurfaceBehavior == null) || loc == null)
            {
                if (!AimsAtBareGhost(api, sel, out _)) return false;
                AdjustPlacementScale(api, up ? 1 : -1);
                return true;
            }

            if (loc.IsPlacedItem)
            {
                var targetDisplay = BEUniversalDisplay.At(api.World.BlockAccessor, sel.Position);
                var pendingHeld = api.World.Player?.InventoryManager?.ActiveHotbarSlot;
                if (WheelTargetsHeldPreview(targetDisplay, sel, pendingHeld, out _))
                {
                    AdjustPlacementScale(api, up ? 1 : -1);
                    return true;
                }
                if (targetDisplay != null && targetDisplay.IsSlotLocked(loc.Encoded))
                {
                    api.TriggerIngameError(api, "displaylocked", Lang.Get("universaldisplaylib:item-locked"));
                    return true;
                }
                ClientChannel?.SendPacket(new AdjustStoredItemScalePacket
                {
                    X = sel.Position.X, Y = sel.Position.Y, Z = sel.Position.Z,
                    SlotId = loc.Encoded,
                    Down = !up,
                });
                return true;
            }

            ItemSlot held = api.World.Player?.Entity?.RightHandItemSlot;
            if (held == null || held.Empty) return false;
            AdjustPlacementScale(api, up ? 1 : -1);
            return true;
        }

        public override void Dispose()
        {
            // Unsubscribe what was subscribed. Hotkey handlers replace by name, but an event += and a RegisterRenderer
            // both have to be undone by hand.
            if (capi != null)
            {
                // Last chance to save tuned sizes when leaving the world with an axis still selected; see
                // TuningFiles.SizesDirty.
                if (TuningFiles.SizesDirty) TuningFiles.Save(capi, announce: false);

                capi.Event.MouseWheelMove -= OnMouseWheel;
                if (modeHudTick != 0) capi.Event.UnregisterGameTickListener(modeHudTick);
                modeHudTick = 0;
                capi.Event.AfterActiveSlotChanged -= OnActiveSlotChanged;
                VisibleExtent.Stop();

                // TAKE THE RENDERER OUT OF THE LOOP BEFORE DISPOSING IT, and note this runs while capi is still live,
                // which is why it sits inside this block.
                //
                // `IClientEventAPI.UnregisterRenderer(IRenderer, EnumRenderStage)` is the matching call; Dispose()
                // alone does not unregister.
                //
                // Dispose() releases the uploaded MeshRefs while the renderer is still registered, so a frame drawn
                // between the two finds an empty cache and uploads fresh GPU meshes during teardown that nothing will
                // ever free.
                if (ghostRenderer != null)
                {
                    capi.Event.UnregisterRenderer(ghostRenderer, EnumRenderStage.Opaque);
                }

                // Closing it also unregisters its retarget tick listener, which OnGuiClosed owns. Leaving it open
                // across a world change would leave that listener running against a dead world.
                if (tuner?.IsOpened() == true) tuner.TryClose();
                tuner = null;

                capi = null;
            }

            // Explicit: the renderer owns uploaded GPU meshes, and a leaked MeshRef is a crash source rather than
            // merely untidy.
            ghostRenderer?.Dispose();
            modeHud?.TryClose();
            modeHud?.Dispose();
            modeHud = null;
            ghostRenderer = null;

            VanillaDisplayBoundsPatch.Remove();
            base.Dispose();
        }
    }
}
