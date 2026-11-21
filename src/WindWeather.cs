using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace UniversalDisplayLib
{
    /// <summary>
    /// WINDOWS IN THE WIND. In a strong breeze or a storm, windows with open sky beside them WOBBLE - rock a little
    /// open and back, on each player's screen only (WindWobble.cs) - and CREAK now and then (this system, on the
    /// server).
    ///
    /// How often they creak is the WindWindowFrequency setting (0 = no creaks, 5 = normal, 10 = twice as often) - the
    /// same setting sets the pace of the Halloween windows (HalloweenWindows.Paced). The glass rattle comes at the
    /// normal pace; how loud each is, is each player's Wind creak / Wind rattle volume (WindSounds), and the rocking is
    /// each player's WindRocking.
    /// </summary>
    public class WindWeather : ModSystem
    {
        /// <summary>
        /// BY THE WIND PATTERN, NOT THE LIVE SPEED. The game's patterns (game/config/windpatterns): still 0, light
        /// breeze 0.15, medium 0.3, strong breeze 0.6 (+-0.15), storm 1 - and the live speed has large gust noise on
        /// top, so a medium breeze can gust past any speed line. A region whose pattern is at least this strong moves
        /// windows (a modded pattern too).
        /// </summary>
        const float StrongPattern = 0.5f, StrongBreeze = 0.6f, Storm = 1.0f;
        /// <summary>
        /// The game's light breeze pattern: the breeze and rumble loops start here, very quietly (LevelAt).
        /// </summary>
        const float LightBreeze = 0.15f;
        /// <summary>
        /// How far from a player a window may be picked to creak or rattle - inside the sounds' own reach (creak 16,
        /// rattle 12), so a pick is never spent on a window nobody can hear. Nearer windows are picked more often
        /// (NearestFirst).
        /// </summary>
        const int RangeBlocks = 12;
        /// <summary>
        /// Seconds between creaks near one player at the normal pace - a strong breeze, then a full storm. The way
        /// between follows the wind strength SQUARED (Paced), so a breeze stays calm and the last stretch into a storm
        /// gets busy.
        /// </summary>
        const float CreakAtStrong = 20f, CreakAtStorm = 2.5f;
        /// <summary>
        /// A LATCHED window strains against its latch: on top of the ordinary creaks, latched windows near a player get
        /// extra creaks of their own at this share of the creak pace (0.5 = half as many again). The creak frequency
        /// setting scales these too, so 0 still means none.
        /// </summary>
        const float LatchedExtraPace = 0.5f;
        /// <summary>Seconds between glass rattles near one player at the normal pace.</summary>
        const float RattleAtStrong = 30f, RattleAtStorm = 3.5f;
        /// <summary>
        /// After a gust's burst, the ordinary creaks and rattles near that player wait at least this long (the lull).
        /// </summary>
        const int LullMs = 3000;
        /// <summary>The world second the gust check last looked at (server).</summary>
        double gustCheckedTo = double.NaN;

        ICoreServerAPI sapi;
        /// <summary>Each side's weather system, found once at start (singleplayer runs both in one process).</summary>
        static WeatherSystemBase serverWeather, clientWeather;
        /// <summary>
        /// The game's temporal storm system on the client (it is sent each storm's strength and end).
        /// </summary>
        static SystemTemporalStability clientTemporal;
        /// <summary>
        /// The storm's last part, in days, when the game says it "seems to be waning" - the grime clears from there.
        /// </summary>
        const double StormWaningDays = 0.02;
        readonly Random rnd = new();
        readonly Dictionary<string, long> nextCreakAt = new();
        readonly Dictionary<string, long> nextRattleAt = new();
        readonly Dictionary<string, long> nextLatchedCreakAt = new();
        WobbleRenderer wobbleRenderer;

        /// <summary>
        /// THE BREEZE: a quiet draught through the gaps of the nearest shut, unlatched window the wind is rocking. ONE
        /// shared loop for the whole game, never one per window: it plays at the player's head, as loud as that window
        /// is near (HeadFade), easing in and out with the wind, as the player comes and goes, and as the window is
        /// opened or latched. At the player's Wind creak volume. Sound sounds/wind/draught.ogg, a seamless loop.
        ///
        /// THE RUMBLE: the same for the nearest shut window that does not move - latched, or unlatched in a light or
        /// medium breeze: a low rumble (sounds/wind/rumble.ogg) under a muffled whoosh of the game's own wind. Both
        /// loops follow the wind from a light breeze up (LoopGoal, LevelAt). At most three wind loops ever play.
        /// </summary>
        const float BreezeRange = 10f;
        const float BreezeVolume = 0.13f, BreezeGustSwell = 0.35f;
        // the rumble a touch under the breeze: measured loudness (EBU R128) draught.ogg -23.9 LUFS, rumble.ogg -23.4
        // LUFS, so 0.10 puts it about 2 dB under the breeze
        const float RumbleVolume = 0.10f, RumbleGustSwell = 0.35f;
        readonly WindLoop breeze = new("universaldisplaylib:sounds/wind/draught");
        readonly WindLoop rumble = new("universaldisplaylib:sounds/wind/rumble");
        // THE WHOOSH under the rumble: the GAME'S OWN wind loop (game:sounds/environment/wind - played, not copied into
        // the mod), muffled by the game's low-pass (SoundParams.LowPassFilter, 0-1, 1 = none). The rumble plays at
        // RumbleShare and the whoosh at WhooshShare of the still-window volume - a 0.8 : 0.6 mix by each file's
        // measured loudness (rumble.ogg rms 0.078, wind.ogg 0.023), so together they are as loud as the rumble on its
        // own.
        readonly WindLoop whoosh = new("game:sounds/environment/wind", lowPass: 0.3f);
        const float RumbleShare = 0.8f, WhooshShare = 2.04f;
        long breezeListener;

        /// <summary>
        /// One shared wind loop at the player's head: started when wanted, eased to its volume, stopped when silent.
        /// </summary>
        sealed class WindLoop
        {
            readonly string location;
            readonly float lowPass;
            ILoadedSound sound;
            float volume;
            public WindLoop(string location, float lowPass = 1f) { this.location = location; this.lowPass = lowPass; }

            /// <summary><paramref name="goal"/> 0: fade out, and stop once silent.</summary>
            public void Tick(ICoreClientAPI capi, float goal, float dt)
            {
                volume += (goal - volume) * Math.Min(1f, dt * 1.5f);
                if (goal <= 0f && volume < 0.005f) { Stop(); return; }
                if (sound == null)
                {
                    if (goal <= 0f) return;
                    sound = capi.World.LoadSound(new SoundParams
                    {
                        Location = new AssetLocation(location),
                        LowPassFilter = lowPass,
                        ShouldLoop = true,
                        DisposeOnFinish = false,
                        RelativePosition = true,   // at the player's head, like the rain on glass; HeadFade does the distance
                        Position = new Vec3f(0, 0, 0),
                        Range = BreezeRange,
                        Volume = 0f
                    });
                    if (sound == null) return;
                    sound.Start();
                }
                sound.SetVolume(volume);
            }

            public void Stop()
            {
                if (sound != null) { sound.Stop(); sound.Dispose(); sound = null; }
                volume = 0f;
            }
        }
        GlassLayerRenderer layerRenderer;
        ICoreClientAPI capi;

        public override void StartServerSide(ICoreServerAPI api)
        {
            sapi = api;
            serverWeather = api.ModLoader.GetModSystem<WeatherSystemServer>();
            api.Event.RegisterGameTickListener(Tick, 2000, 2000);
            api.Event.RegisterGameTickListener(GustTick, 250, 250);
            api.Event.PlayerDisconnect += p => { nextCreakAt.Remove(p.PlayerUID); nextRattleAt.Remove(p.PlayerUID); nextLatchedCreakAt.Remove(p.PlayerUID); };
        }

        public override void StartClientSide(ICoreClientAPI api)
        {
            capi = api;
            clientWeather = api.ModLoader.GetModSystem<WeatherSystemClient>();
            clientTemporal = api.ModLoader.GetModSystem<SystemTemporalStability>();
            BEUniversalDisplay.Wobbling.Clear();
            BEUniversalDisplay.LatchedInWind.Clear();
            BEUniversalDisplay.ShutInWind.Clear();
            BEUniversalDisplay.ForgetAllGlass();
            wobbleRenderer = new WobbleRenderer();
            api.Event.RegisterRenderer(wobbleRenderer, EnumRenderStage.Before, "universaldisplaylib-wobble");
            BEUniversalDisplay.Layered.Clear();
            layerRenderer = new GlassLayerRenderer(api);
            api.Event.RegisterRenderer(layerRenderer, EnumRenderStage.AfterOIT, "universaldisplaylib-glasslayer");
            breezeListener = api.Event.RegisterGameTickListener(BreezeTick, 250, 250);
        }

        /// <summary>
        /// Client, four times a second: how loud the breeze and the rumble should be, each eased towards it.
        /// </summary>
        void BreezeTick(float dt)
        {
            if (capi?.World?.Player?.Entity == null) return;
            // the player's own Wind volume - its own slider, apart from the creaks (a sound that keeps going is the one people turn down)
            float setting = UniversalDisplayLibConfig.Current?.WindLoopSoundVolumeValue ?? 1f;
            var me = capi.World.Player.Entity.Pos;

            // the gust blowing at the player now - lets the sound cap open up a little during one (WindSounds.MayPlay)
            float here = StrengthAt(capi, me.AsBlockPos);
            WindSounds.GustNow = here >= 0f ? WindGusts.At(capi.World, here) : 0f;

            // the BREEZE (the draught through the gaps): the nearest shut, unlatched window ROCKING - a strong breeze
            // or more (LoopStrength >= 0). The RUMBLE: the nearest shut window that does NOT move - a latched one at
            // any wind, or an unlatched one in a light or medium breeze.
            BEUniversalDisplay draughty = Nearest(BEUniversalDisplay.ShutInWind, be => !be.Latched && be.LoopStrength >= 0f);
            BEUniversalDisplay still = Closer(Nearest(BEUniversalDisplay.LatchedInWind, be => be.Latched),
                                              Nearest(BEUniversalDisplay.ShutInWind, be => !be.Latched && be.LoopStrength < 0f));
            breeze.Tick(capi, setting > 0f ? LoopGoal(draughty, BreezeVolume, BreezeGustSwell) * setting : 0f, dt);
            float stillGoal = setting > 0f ? LoopGoal(still, RumbleVolume, RumbleGustSwell) * setting : 0f;
            rumble.Tick(capi, stillGoal * RumbleShare, dt);
            whoosh.Tick(capi, stillGoal * WhooshShare, dt);
        }

        /// <summary>
        /// Client: the nearest window within BreezeRange in <paramref name="windows"/> that passes <paramref
        /// name="wanted"/>.
        /// </summary>
        BEUniversalDisplay Nearest(IEnumerable<BEUniversalDisplay> windows, System.Func<BEUniversalDisplay, bool> wanted)
        {
            var me = capi.World.Player.Entity.Pos;
            BEUniversalDisplay nearest = null;
            double nearestSq = BreezeRange * BreezeRange;
            foreach (BEUniversalDisplay be in windows)
            {
                if (be?.Pos == null || be.Gone || be.LoopLevel < 0f || !wanted(be)) continue;
                double sq = me.SquareDistanceTo(be.Pos.X + 0.5, be.Pos.Y + 0.5, be.Pos.Z + 0.5);
                if (sq <= nearestSq) { nearest = be; nearestSq = sq; }
            }
            return nearest;
        }

        /// <summary>Client: whichever of two windows (either may be null) is nearer the player.</summary>
        BEUniversalDisplay Closer(BEUniversalDisplay a, BEUniversalDisplay b)
        {
            if (a == null || b == null) return a ?? b;
            var me = capi.World.Player.Entity.Pos;
            return me.SquareDistanceTo(a.Pos.X + 0.5, a.Pos.Y + 0.5, a.Pos.Z + 0.5) <= me.SquareDistanceTo(b.Pos.X + 0.5, b.Pos.Y + 0.5, b.Pos.Z + 0.5) ? a : b;
        }

        /// <summary>
        /// Client: a loop's volume for this window - louder in a stronger wind, swelling in a gust, by its distance.
        /// </summary>
        float LoopGoal(BEUniversalDisplay window, float volume, float gustSwell)
        {
            if (window == null) return 0f;
            double wx = window.Pos.X + 0.5, wy = window.Pos.Y + 0.5, wz = window.Pos.Z + 0.5;
            float level = Math.Clamp(window.LoopLevel, 0f, 1f);
            // THE WHOLE RANGE OF THE WIND: by the wind LEVEL (a light breeze 0 to a storm 1), SQUARED on a floor - 8%
            // in a light breeze, 11% medium, 34% a strong breeze, 62% between that and a storm, all of it only in a
            // full storm. Gusts (storms only) swell it on top.
            return volume * (0.08f + 0.92f * level * level) * (1f + gustSwell * WindGusts.At(capi.World, window.LoopStrength))
                   * WindSounds.HeadFade(capi, wx, wy, wz, BreezeRange) * WindSounds.NearBoost(capi, wx, wy, wz);
        }

        void StopLoops()
        {
            breeze.Stop();
            rumble.Stop();
            whoosh.Stop();
        }

        public override void Dispose()
        {
            if (sapi != null) serverWeather = null;
            if (capi != null) { clientWeather = null; clientTemporal = null; }
            if (capi != null && wobbleRenderer != null) capi.Event.UnregisterRenderer(wobbleRenderer, EnumRenderStage.Before);
            if (capi != null && layerRenderer != null) capi.Event.UnregisterRenderer(layerRenderer, EnumRenderStage.AfterOIT);
            if (capi != null && breezeListener != 0) { capi.Event.UnregisterGameTickListener(breezeListener); breezeListener = 0; }
            StopLoops();
            BEUniversalDisplay.LatchedInWind.Clear();
            BEUniversalDisplay.ShutInWind.Clear();
            BEUniversalDisplay.Layered.Clear();
            BEUniversalDisplay.Wobbling.Clear();
        }

        /// <summary>The pace from the setting: 1 normal, 0 never, 2 at the most.</summary>
        public static float Pace => Math.Clamp(UniversalDisplayLibConfig.Current?.WindWindowFrequency ?? 5, 0, 10) / 5f;


        void Tick(float dt)
        {
            float pace = Pace;
            if (pace <= 0f) { nextCreakAt.Clear(); nextLatchedCreakAt.Clear(); }
            long now = sapi.World.ElapsedMilliseconds;
            foreach (IPlayer p in sapi.World.AllOnlinePlayers)
            {
                if (p is not IServerPlayer sp || sp.ConnectionState != EnumClientState.Playing || p.Entity == null) continue;
                float strength = StrengthAt(sapi, p.Entity.Pos.AsBlockPos);
                if (strength < 0f) { nextCreakAt.Remove(p.PlayerUID); nextRattleAt.Remove(p.PlayerUID); nextLatchedCreakAt.Remove(p.PlayerUID); continue; }

                // glass knocking in its frame, on its own timer at the normal pace (each player's Wind rattle volume, 0
                // = off)
                if (!nextRattleAt.TryGetValue(p.PlayerUID, out long rattleAt)) nextRattleAt[p.PlayerUID] = now + Paced(strength, 1f, RattleAtStrong, RattleAtStorm);
                else if (now >= rattleAt)
                {
                    nextRattleAt[p.PlayerUID] = now + Paced(strength, 1f, RattleAtStrong, RattleAtStorm);
                    Rattle(p);
                }

                // a window creaking in the wind - latched ones too, the wood still moves
                if (pace <= 0f) continue;
                if (!nextCreakAt.TryGetValue(p.PlayerUID, out long creakAt)) nextCreakAt[p.PlayerUID] = now + Paced(strength, pace);
                else if (now >= creakAt)
                {
                    nextCreakAt[p.PlayerUID] = now + Paced(strength, pace);
                    Creak(p, latchedOnly: false);
                }

                // latched windows strain against the latch - extra creaks from them only
                if (!nextLatchedCreakAt.TryGetValue(p.PlayerUID, out long latchedAt)) nextLatchedCreakAt[p.PlayerUID] = now + Paced(strength, pace * LatchedExtraPace);
                else if (now >= latchedAt)
                {
                    nextLatchedCreakAt[p.PlayerUID] = now + Paced(strength, pace * LatchedExtraPace);
                    Creak(p, latchedOnly: true);
                }
            }
        }

        /// <summary>
        /// Either side: how strong the wind pattern is over this spot - 0 a strong breeze up to 1 a storm, -1 when it
        /// is weaker than a strong breeze (nothing moves). Its region's pattern from the game's weather simulation.
        /// </summary>
        public static float StrengthAt(ICoreAPI api, BlockPos pos)
        {
            // looked up once at start: searching the mod systems is costly
            WeatherSystemBase weather = api.Side == EnumAppSide.Server ? serverWeather : clientWeather;
            if (weather == null) return -1f;
            int size = api.World.BlockAccessor.RegionSize;
            float avg = weather.getOrCreateWeatherSimForRegion(pos.X / size, pos.Z / size)?.CurWindPattern?.config?.Strength?.avg ?? 0f;
            if (avg < StrongPattern) return -1f;
            return Math.Clamp((avg - StrongBreeze) / (Storm - StrongBreeze), 0f, 1f);
        }

        /// <summary>
        /// Either side: the wind's LEVEL over this spot for the breeze and rumble loops - 0 a light breeze up to 1 a
        /// storm, -1 when it is calmer than a light breeze. Its region's pattern, like StrengthAt (which starts at a
        /// strong breeze).
        /// </summary>
        public static float LevelAt(ICoreAPI api, BlockPos pos)
        {
            WeatherSystemBase weather = api.Side == EnumAppSide.Server ? serverWeather : clientWeather;
            if (weather == null) return -1f;
            int size = api.World.BlockAccessor.RegionSize;
            float avg = weather.getOrCreateWeatherSimForRegion(pos.X / size, pos.Z / size)?.CurWindPattern?.config?.Strength?.avg ?? 0f;
            if (avg < LightBreeze - 0.05f) return -1f;
            return Math.Clamp((avg - LightBreeze) / (Storm - LightBreeze), 0f, 1f);
        }

        /// <summary>
        /// Either side: how hard it is raining or snowing at this spot now, 0 to 1 (the game's weather; 0 if unknown).
        /// </summary>
        public static float PrecipitationAt(ICoreAPI api, BlockPos pos)
        {
            WeatherSystemBase weather = api.Side == EnumAppSide.Server ? serverWeather : clientWeather;
            return weather?.GetPrecipitation(pos.X + 0.5, pos.Y + 0.5, pos.Z + 0.5) ?? 0f;
        }

        /// <summary>
        /// Client: how thick the temporal storm grime is now, 0 none to 1 the thickest. By the storm's strength - the
        /// game sets it per storm, light 0.53-0.63, medium 0.67-0.77, heavy 0.9-1.0 (vssurvivalmod
        /// TemporalStability.cs) - so a light storm leaves a thin film, a heavy one near-solid grime; it covers the
        /// whole window either way. 0 when there is no storm, and from the WANING (the storm's last StormWaningDays) so
        /// the grime clears back as the storm ends.
        /// </summary>
        public static float StormGrimeThickness(ICoreAPI api)
        {
            TemporalStormRunTimeData storm = clientTemporal?.StormData;
            if (storm == null || !storm.nowStormActive) return 0f;
            if (storm.stormActiveTotalDays - api.World.Calendar.TotalDays < StormWaningDays) return 0f;
            return Math.Clamp((storm.stormGlitchStrength - 0.45f) / 0.55f, 0.15f, 1f);
        }

        /// <summary>
        /// The wait to the next creak: 20 s (a strong breeze) down to 6 s (a storm), divided by the pace, give or take
        /// a third.
        /// </summary>
        long Paced(float s, float pace) => Paced(s, pace, CreakAtStrong, CreakAtStorm);

        long Paced(float s, float pace, float atStrong, float atStorm)
        {
            float seconds = atStrong + (atStorm - atStrong) * s * s;
            return (long)(seconds * 1000f / pace * (0.67f + (float)rnd.NextDouble() * 0.66f));
        }

        /// <summary>A window with glass and open sky beside it, near the player, rattles.</summary>
        void Rattle(IPlayer p)
        {
            foreach (BEUniversalDisplay be in NearestFirst(p, BEUniversalDisplay.ServerWindowsNear(p.Entity.Pos.AsBlockPos, RangeBlocks)
                         .Where(be => be.ExposedToWeather(out _) && StrengthAt(sapi, be.Pos) >= 0f)))
                if (be.WindRattle(rnd, StrengthAt(sapi, be.Pos))) return;
        }

        /// <summary>
        /// A window with open sky beside it, near the player, creaks without moving (only a latched one: latchedOnly).
        /// </summary>
        void Creak(IPlayer p, bool latchedOnly)
        {
            foreach (BEUniversalDisplay be in NearestFirst(p, BEUniversalDisplay.ServerWindowsNear(p.Entity.Pos.AsBlockPos, RangeBlocks)
                         .Where(be => (!latchedOnly || be.Latched) && be.ExposedToWeather(out _) && StrengthAt(sapi, be.Pos) >= 0f)))
                if (be.WindCreak(rnd, StrengthAt(sapi, be.Pos))) return;
        }

        /// <summary>
        /// Server, four times a second: did a gust just start (WindGusts - the same moments on every game)? For each
        /// player in it, a BURST: 2-4 of the windows nearest them (more in a stronger storm) rattle or creak within
        /// about a second, then the ordinary creaks and rattles there hold off for a lull.
        /// </summary>
        void GustTick(float dt)
        {
            double to = WindGusts.WorldSeconds(sapi.World), from = gustCheckedTo;
            gustCheckedTo = to;
            if (double.IsNaN(from)) return;
            long now = sapi.World.ElapsedMilliseconds;
            foreach (IPlayer p in sapi.World.AllOnlinePlayers)
            {
                if (p is not IServerPlayer sp || sp.ConnectionState != EnumClientState.Playing || p.Entity == null) continue;
                float strength = StrengthAt(sapi, p.Entity.Pos.AsBlockPos);
                if (strength < WindGusts.From || !WindGusts.Started(from, to, strength)) continue;
                Burst(p, strength, now);
            }
        }

        void Burst(IPlayer p, float strength, long now)
        {
            bool creaks = Pace > 0f;
            int count = 2 + (rnd.NextDouble() < strength ? 1 : 0) + (rnd.NextDouble() < strength * 0.5 ? 1 : 0);
            foreach (BEUniversalDisplay be in NearestFirst(p, BEUniversalDisplay.ServerWindowsNear(p.Entity.Pos.AsBlockPos, RangeBlocks)
                         .Where(be => be.ExposedToWeather(out _) && StrengthAt(sapi, be.Pos) >= 0f)).Take(count).ToList())
            {
                BEUniversalDisplay window = be;
                sapi.Event.RegisterCallback(_ =>
                {
                    float s = StrengthAt(sapi, window.Pos);
                    if (s < 0f) return;
                    bool rattled = rnd.NextDouble() < 0.6 && window.WindRattle(rnd, s);
                    if (!rattled && creaks) window.WindCreak(rnd, s);
                }, rnd.Next(0, 1200));
            }
            // the lull: the ordinary timers wait until the gust has passed
            long lull = now + LullMs + rnd.Next(1500);
            if (nextCreakAt.TryGetValue(p.PlayerUID, out long c) && c < lull) nextCreakAt[p.PlayerUID] = lull;
            if (nextRattleAt.TryGetValue(p.PlayerUID, out long r) && r < lull) nextRattleAt[p.PlayerUID] = lull;
        }

        /// <summary>
        /// The windows in a random order that favours the nearest: each one's distance from the player times a random
        /// 0.5-1.5, smallest first - a window 3 blocks away comes before one 9 away most of the time, but not always.
        /// </summary>
        IEnumerable<BEUniversalDisplay> NearestFirst(IPlayer p, IEnumerable<BEUniversalDisplay> windows)
        {
            var at = p.Entity.Pos;
            return windows.OrderBy(be => Math.Sqrt(at.SquareDistanceTo(be.Pos.X + 0.5, be.Pos.Y + 0.5, be.Pos.Z + 0.5)) * (0.5 + rnd.NextDouble()));
        }
    }
}
