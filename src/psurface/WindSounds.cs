using System;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace UniversalDisplayLib
{
    /// <summary>
    /// Server to client: a window near you creaks or rattles in the wind. The server picks the window and the moment
    /// (WindWeather); each player's game plays it, so their own Wind creak / Wind rattle volume applies - like the open
    /// / close and rain sounds.
    /// </summary>
    [ProtoBuf.ProtoContract(ImplicitFields = ProtoBuf.ImplicitFields.AllPublic)]
    public class WindSoundPacket
    {
        public int X, Y, Z;
        /// <summary>WindSounds.Creak or WindSounds.Rattle.</summary>
        public int Kind;
        /// <summary>The wind's strength there: 0 a strong breeze, 1 a storm.</summary>
        public float Strength;
        public int Seed;
    }

    /// <summary>Client: the wind's creaks and glass rattles, at the player's own volume settings.</summary>
    public static class WindSounds
    {
        public const int Creak = 0, Rattle = 1;

        /// <summary>How far the server sends them; also how far they carry.</summary>
        public const float CreakRange = 16f, RattleRange = 12f;

        /// <summary>
        /// A creak's volume (plus up to 0.1) at the default setting - raised a little to sit with the rattle.
        /// </summary>
        const float CreakVolume = 0.5f;

        /// <summary>The first knock's volume in a strong breeze; the rest are 40-70% of it.</summary>
        const float RattleVolume = 0.3f;
        /// <summary>How much louder the rattle is in a full storm (+50%).</summary>
        const float RattleLouderInStorm = 0.5f;
        /// <summary>The crystal ring's share of each knock's volume.</summary>
        const float RattleRingShare = 0.15f;

        // NO PILE-UP OF SOUND. Every wind sound a player's game plays (these, and the rocking windows' creaks, taps and
        // bangs - WindWobble) asks MayPlay first. A sound from a window further away than it carries is not played and
        // does not use up the allowance; the rest share MaxPerSecond - so a storm over a street of 100 windows plays at
        // most a few sounds a second, and those come from the windows near the player. Each is a one-off sound the game
        // frees when it ends (PlaySoundAt), so nothing is held.

        /// <summary>
        /// The most wind sounds one player's game plays in a second - a little more while a gust is blowing.
        /// </summary>
        const int MaxPerSecond = 6, MaxPerSecondInGust = 8;
        /// <summary>
        /// Client: the gust blowing at the player now, 0 to 1 (set by WindWeather.BreezeTick from WindGusts).
        /// </summary>
        public static float GustNow;
        /// <summary>How much louder the wind's creaks, taps and bangs are in a full storm (+40%).</summary>
        public const float StormLouder = 0.4f;
        static long second;
        static int playedThisSecond;

        /// <summary>Within this many blocks a wind sound gets louder, up to NearLouder more right next to it.</summary>
        const float NearBlocks = 4f;
        const float NearLouder = 0.35f;

        /// <summary>
        /// Client: whether a wind sound at (x, y, z) carrying <paramref name="range"/> blocks may play now.
        /// </summary>
        public static bool MayPlay(ICoreClientAPI capi, double x, double y, double z, float range)
        {
            var me = capi?.World?.Player?.Entity?.Pos;
            if (me == null || me.SquareDistanceTo(x, y, z) > range * range) return false;
            long now = Environment.TickCount64 / 1000;
            if (now != second) { second = now; playedThisSecond = 0; }
            if (playedThisSecond >= (GustNow > 0.5f ? MaxPerSecondInGust : MaxPerSecond)) return false;
            playedThisSecond++;
            return true;
        }

        // WHERE EACH WIND SOUND PLAYS: the CONSTANT ones - the breeze and the rumble loops - at the player's HEAD
        // (RelativePosition, like the rain on glass), so a sound that keeps going never sits in one ear; HeadFade gives
        // them their distance (full within HeadFull blocks, nothing at the range, like the singing fish). The ONE-OFFS
        // - creaks, rattles, the rocking creak, taps, bangs - at the WINDOW (PlayAtWindow), heard from where they come
        // from, faded by the game, freed by it when they end.

        /// <summary>Within this many blocks of the window a head sound plays at full volume.</summary>
        const float HeadFull = 2f;

        /// <summary>
        /// Client: 1 within HeadFull blocks of (x, y, z), falling away to 0 at <paramref name="range"/> blocks.
        /// </summary>
        public static float HeadFade(ICoreClientAPI capi, double x, double y, double z, float range)
        {
            var me = capi?.World?.Player?.Entity?.Pos;
            if (me == null) return 0f;
            double d = Math.Sqrt(me.SquareDistanceTo(x, y, z));
            if (d <= HeadFull) return 1f;
            double f = 1 - (d - HeadFull) / Math.Max(0.1, range - HeadFull);
            return f <= 0 ? 0f : (float)Math.Pow(f, 1.5);
        }

        /// <summary>
        /// Client: a one-off wind sound AT the window (x, y, z) - the game fades it with distance and frees it when it
        /// ends; a little louder up close (NearBoost).
        /// </summary>
        public static void PlayAtWindow(ICoreClientAPI capi, AssetLocation sound, double x, double y, double z, float pitch, float range, float volume)
        {
            capi.World.PlaySoundAt(sound, x, y, z, null, pitch, range, volume * NearBoost(capi, x, y, z));
        }

        /// <summary>
        /// Client: a wind sound's volume multiplier for how close the player is - 1 from NearBlocks out, rising evenly
        /// to 1 + NearLouder within a block. On top of the game's own fade with distance, which is gentle up close.
        /// </summary>
        public static float NearBoost(ICoreClientAPI capi, double x, double y, double z)
        {
            var me = capi?.World?.Player?.Entity?.Pos;
            if (me == null) return 1f;
            double d = Math.Sqrt(me.SquareDistanceTo(x, y, z));
            return 1f + NearLouder * (float)Math.Clamp((NearBlocks - d) / (NearBlocks - 1f), 0.0, 1.0);
        }

        static readonly string[] Creaks = { "woodcreak_1", "woodcreak_2", "woodcreak_3", "woodcreak_4" };

        public static void Play(ICoreClientAPI capi, WindSoundPacket packet)
        {
            if (capi == null || packet == null) return;
            UniversalDisplayLibConfig config = UniversalDisplayLibConfig.Current;
            float setting = packet.Kind == Rattle ? config?.WindRattleSoundVolumeValue ?? 1f : config?.WindCreakSoundVolumeValue ?? 1f;
            if (setting <= 0f) return;
            var rnd = new Random(packet.Seed);
            double x = packet.X + 0.5, y = packet.Y + 0.5, z = packet.Z + 0.5;
            if (!MayPlay(capi, x, y, z, packet.Kind == Rattle ? RattleRange : CreakRange)) return;
            if (packet.Kind == Rattle) PlayRattle(capi, rnd, x, y, z, Math.Clamp(packet.Strength, 0f, 1f), setting);
            else
                PlayAtWindow(capi, new AssetLocation("game:sounds/block/creak/" + Creaks[rnd.Next(Creaks.Length)]), x, y, z,
                    0.9f + (float)rnd.NextDouble() * 0.2f, CreakRange,
                    (CreakVolume + (float)rnd.NextDouble() * 0.1f) * setting * (1f + StormLouder * Math.Clamp(packet.Strength, 0f, 1f)));
        }

        /// <summary>
        /// A pane not quite secure in its frame, knocked by the wind - 2 or 3 soft knocks 300-650 ms apart, the first
        /// the firmest. Each knock is the barrel thump played a little high with a faint, low crystal ring on it. The
        /// stronger the wind the louder.
        /// </summary>
        static void PlayRattle(ICoreClientAPI capi, Random rnd, double x, double y, double z, float strength, float setting)
        {
            float loud = RattleVolume * (1f + RattleLouderInStorm * strength) * setting;

            void Knock(int at, float volume)
            {
                float thumpPitch = 1.65f + (float)rnd.NextDouble() * 0.2f, ringPitch = 0.75f + (float)rnd.NextDouble() * 0.2f;
                void Sound()
                {
                    PlayAtWindow(capi, new AssetLocation("game:sounds/block/barrel"), x, y, z, thumpPitch, RattleRange, volume);
                    PlayAtWindow(capi, new AssetLocation("game:sounds/block/chandelier-hit"), x, y, z, ringPitch, RattleRange, volume * RattleRingShare);
                }
                if (at <= 0) Sound();
                else capi.Event.RegisterCallback(_ => Sound(), at);
            }

            int knocks = 2 + rnd.Next(2), delay = 0;
            for (int k = 0; k < knocks; k++)
            {
                float volume = loud * (k == 0 ? 1f : 0.4f + (float)rnd.NextDouble() * 0.3f);
                Knock(delay, volume);
                delay += 300 + rnd.Next(350);
            }
        }
    }
}
