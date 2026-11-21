using System.Collections.Concurrent;
using ProtoBuf;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Server;

namespace UniversalDisplayLib
{
    /// <summary>
    /// STACK SNAPPING: a rebindable hotkey switches between free stacking (the default - an item stacked on another
    /// goes where it is aimed on it, overhang allowed) and snapped stacking (it goes on the CENTRE of the item below).
    /// Only where it lands changes: the turn, tilt, height and size are the player's as always
    /// (BEUniversalDisplay.TryResolveFreeStack).
    ///
    /// Built as the display placement key (GroundToggle): the SERVER places, so each change travels as a packet and the
    /// server keeps the players who have it on; off again on every join (the client starts off).
    /// </summary>
    public static class StackSnap
    {
        public const string HotKeyCode = "universaldisplaylib-stacksnap";
        const string Channel = "udstacksnap";

        /// <summary>Client: this player's switch.</summary>
        public static bool ClientOn;

        /// <summary>Server: the players (uid) who have it on.</summary>
        static readonly ConcurrentDictionary<string, bool> serverOn = new();

        static IClientNetworkChannel clientChannel;

        [ProtoContract]
        public class StackSnapPacket
        {
            [ProtoMember(1)] public bool On;
        }

        /// <summary>Both sides, in Start.</summary>
        public static void RegisterChannel(ICoreAPI api)
            => api.Network.RegisterChannel(Channel).RegisterMessageType<StackSnapPacket>();

        public static void StartServer(ICoreServerAPI sapi)
        {
            serverOn.Clear();
            sapi.Network.GetChannel(Channel).SetMessageHandler<StackSnapPacket>((player, p) =>
            {
                if (p.On) serverOn[player.PlayerUID] = true; else serverOn.TryRemove(player.PlayerUID, out _);
            });
            sapi.Event.PlayerDisconnect += player => serverOn.TryRemove(player.PlayerUID, out _);
        }

        public static void StartClient(ICoreClientAPI capi)
        {
            ClientOn = false;
            clientChannel = capi.Network.GetChannel(Channel);
            capi.Input.RegisterHotKey(HotKeyCode, Lang.Get("universaldisplaylib:hotkey-stacksnap"), GlKeys.U, HotkeyType.CharacterControls);
            capi.Input.SetHotKeyHandler(HotKeyCode, _ =>
            {
                ClientOn = !ClientOn;
                clientChannel?.SendPacket(new StackSnapPacket { On = ClientOn });
                capi.TriggerIngameError(capi, "udstacksnap",
                    Lang.Get(ClientOn ? "universaldisplaylib:stacksnap-on" : "universaldisplaylib:stacksnap-off"));
                return true;
            });
        }

        /// <summary>Is stack snapping on for this player, on this side? (Client: the local player's switch.)</summary>
        public static bool IsOn(IWorldAccessor world, IPlayer player)
        {
            if (world == null || player == null) return false;
            return world.Side == EnumAppSide.Server ? serverOn.ContainsKey(player.PlayerUID) : ClientOn;
        }
    }
}
