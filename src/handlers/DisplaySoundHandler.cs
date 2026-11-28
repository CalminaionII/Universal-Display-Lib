using System;
using System.Collections.Generic;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace UniversalDisplayLib
{
    internal class DisplaySoundHandler
    {
        // Typed as BlockEntity, not BEWindowStorageLib: this only ever touches Pos, Block and Api, so both the legacy
        // and the psurface block entities can share one implementation rather than the psurface path growing a copy.
        private readonly BlockEntity _be;
        private readonly ICoreClientAPI _capi;

        private static readonly Dictionary<string, (BlockPos owner, ILoadedSound sound)> SharedSounds = new();

        private const float FadeSpeed = 1.5f;
        private const float SmoothSpeed = 0.08f;

        public DisplaySoundHandler(BlockEntity be, ICoreClientAPI capi)
        {
            _be = be;
            _capi = capi;
        }

        /// <summary>
        /// A sound named by the block's own JSON, or the given fallback.
        ///
        /// **This is what makes the lib usable for something that is not a window.** A cabinet does not swoosh and a
        /// drawer does not sound like rain on glass, so every sound the lib plays is nameable per block:
        ///
        /// <code> attributes: {
        ///   "displaySounds": {
        ///     "toggle": "game:sounds/block/door",       // open / close
        ///     "rain":   "game:sounds/environment/rain"  // while rained on
        ///   }
        /// } </code>
        ///
        /// Absent keys keep the default sounds.
        ///
        /// **A domain-less path resolves in the DECLARING BLOCK'S domain, not `game:`** A modder writing
        /// `"sounds/block/mine"` means their own asset. Write `game:` explicitly for a vanilla one.
        /// </summary>
        private AssetLocation SoundFor(string key, string fallback)
            => SoundFor(_be?.Block, key, fallback);

        /// <summary>
        /// The static form, so the block entity and the swap helper resolve sounds through the SAME code rather than
        /// each growing a copy of the lookup — a value derived in more than one place is this codebase's named
        /// recurring bug.
        /// </summary>
        public static AssetLocation SoundFor(Block block, string key, string fallback)
            => DeclaredSound(block, key) ?? new AssetLocation(fallback);

        /// <summary>
        /// The sound a block ASKED for, or null when it named none — no fallback.
        ///
        /// **This is what makes rain opt-in.** Every other sound has a sensible default: a block that opens should make
        /// some noise even if its author never thought about it. Rain does not work that way — patter on glass is a
        /// property of a WINDOW, and a cabinet or a crate has no business playing it just because nobody said
        /// otherwise. So the rain path asks this, and silence is the answer for anything that has not declared a rain
        /// sound.
        ///
        /// Deleting the `rain` line is the off switch.
        /// </summary>
        public static AssetLocation DeclaredSound(Block block, string key)
        {
            string declared = block?.Attributes?["displaySounds"]?[key]?.AsString(null);
            if (string.IsNullOrWhiteSpace(declared)) return null;

            return AssetLocation.Create(declared, block.Code?.Domain ?? "game");
        }

        /// <summary>
        /// Plays the open/close sound at the block's position — a swoosh unless the block names something else.
        /// </summary>
        /// <remarks>
        /// <paramref name="solid"/>: the panes that moved do not seal a room (shutters, display doors) - the
        /// `toggleSolid` sound (a door) instead of the glassy `toggle` one. Played HERE, on each client, for every pane
        /// change, so each player's "Open / close volume" setting applies - including 0, off. </remarks>
        /// <summary>
        /// A pane's own open or close sound (FrameBoxGroup.OpenSound / CloseSound), at the player's open/close volume.
        /// </summary>
        public void PlayPaneSound(string sound)
        {
            if (_capi == null || string.IsNullOrWhiteSpace(sound)) return;
            float volume = UniversalDisplayLibConfig.Current?.OpenCloseSoundVolumeValue ?? 1f;
            if (volume <= 0f) return;
            _capi.World.PlaySoundAt(
                AssetLocation.Create(sound, _be?.Block?.Code?.Domain ?? "game"),
                _be.Pos.X + 0.5f, _be.Pos.Y + 0.5f, _be.Pos.Z + 0.5f,
                null, randomizePitch: true, range: 16f, volume: volume
            );
        }

        public void PlaySlideSound(bool solid = false)
        {
            if (_capi == null) return;
            float volume = UniversalDisplayLibConfig.Current?.OpenCloseSoundVolumeValue ?? 1f;
            if (volume <= 0f) return;
            _capi.World.PlaySoundAt(
                solid ? SoundFor("toggleSolid", "game:sounds/block/door") : SoundFor("toggle", "game:sounds/effect/swoosh"),
                _be.Pos.X + 0.5f, _be.Pos.Y + 0.5f, _be.Pos.Z + 0.5f,
                null, randomizePitch: true, range: 16f, volume: (solid ? 1f : 0.8f) * volume
            );
        }

        /// <summary>
        /// Called from OnClientTick — manages the shared rain sound.
        /// </summary>
        public void Tick()
        {
            TickSharedRainSound();
        }

        /// <summary>
        /// Fades the shared rain sound toward its current target volume. Called from the FromTreeAttributes enqueue so
        /// volume stays correct after a network sync.
        /// </summary>
        public void FadeSharedSoundsToCurrentTarget()
        {
            if (SharedSounds.TryGetValue("rain", out var rainEntry)
                && rainEntry.sound != null && !rainEntry.sound.IsDisposed && rainEntry.sound.IsPlaying)
            {
                float target = ComputeTargetRainVolume(rainEntry.owner);
                rainEntry.sound.FadeTo(target, FadeSpeed, (_) => { });
            }
        }

        /// <summary>
        /// Drops the shared rain sound outright. Called from <c>StartClientSide</c>, because <see cref="SharedSounds"/>
        /// is a static and statics outlive a world.
        ///
        /// The entry is normally removed by the owning window's <see cref="Dispose"/> on unload, so this is usually a
        /// no-op — but ONE window owns the sound and every other window's tick bails out early while that entry looks
        /// alive (<c>existing.owner != _be.Pos</c>, so nobody else may stop it). Carry a stale entry into a second
        /// world and its <c>owner</c> is a position no window there matches, so the rain sound can neither be stopped
        /// nor replaced for the rest of the session.
        /// </summary>
        public static void ResetShared()
        {
            foreach (var entry in SharedSounds.Values)
            {
                // The old world's audio system is already gone, so this can throw. Swallowed rather than logged: there
                // is no api to log through at this point and a failure to tidy up a dead sound must not stop the client
                // starting.
                try
                {
                    if (entry.sound != null && !entry.sound.IsDisposed)
                    {
                        entry.sound.Stop();
                        entry.sound.Dispose();
                    }
                }
                catch (Exception) { }
            }

            SharedSounds.Clear();
        }

        /// <summary>
        /// Stops and disposes any rain sound owned by this window. Called from CleanupClient.
        /// </summary>
        public void Dispose()
        {
            if (SharedSounds.TryGetValue("rain", out var rainEntry) && rainEntry.owner == _be.Pos)
            {
                TryDisposeSound(rainEntry.sound);
                SharedSounds.Remove("rain");
            }
        }

        // ── Private ──────────────────────────────────────────────────────────

        private void TickSharedRainSound()
        {
            if (SharedSounds.TryGetValue("rain", out var existing))
            {
                bool soundAlive = existing.sound != null && !existing.sound.IsDisposed && existing.sound.IsPlaying;

                if (soundAlive)
                {
                    // Only the owner keeps it going, or every loaded display would re-level the one rain sound 4 times
                    // a second. A rained-on window NEARER the player takes it over (the volume follows the owner's
                    // distance, like the wind's loops), and another takes over once the owner lets it go.
                    if (existing.owner != _be.Pos)
                    {
                        if (DistanceSq(_be.Pos) + 0.25 >= DistanceSq(existing.owner) || !ShouldPlayRain()) return;
                        existing = (_be.Pos.Copy(), existing.sound);
                        SharedSounds["rain"] = existing;
                    }

                    existing.sound.SetPosition(_capi.World.Player.Entity.Pos.XYZFloat);

                    float target = ComputeTargetRainVolume(existing.owner);
                    existing.sound.SetVolume(GameMath.Lerp(existing.sound.Params.Volume, target, SmoothSpeed));

                    if (!ShouldPlayRain())
                    {
                        existing.sound.FadeOutAndStop(FadeSpeed);
                        SharedSounds.Remove("rain");
                        DisposeAfterFade(existing.sound);
                    }
                    return;
                }

                TryDisposeSound(existing.sound);
                SharedSounds.Remove("rain");
            }

            if (!ShouldPlayRain()) return;

            ILoadedSound newSound = _capi.World.LoadSound(new SoundParams()
            {
                Location = DeclaredSound(_be?.Block, "rain"),
                ShouldLoop = true,
                Position = _capi.World.Player.Entity.Pos.XYZFloat,
                DisposeOnFinish = false,
                Volume = ComputeTargetRainVolume(_be.Pos),
                Pitch = 1.0f
            });

            if (newSound != null)
            {
                newSound.Start();
                SharedSounds["rain"] = (_be.Pos, newSound);
            }
        }

        // Volume 0 is the off switch — the separate EnableRainSound flag said the same thing twice, so it went with the
        // config cleanup. Cheapest checks first: most displays name no rain sound and stop at the second.
        private bool ShouldPlayRain()
            => UniversalDisplayLibConfig.Current.RainSoundVolume > 0
               && DeclaredSound(_be?.Block, "rain") != null
               && PlayerNearThisBlock(RainRange)
               && IsRainedOn(_be.Pos);

        /// <summary>
        /// How far the rain on glass is heard: full within a couple of blocks of the window, fading to nothing here - the
        /// same reach and fade as the wind's loops (WindSounds.HeadFade), so the window sounds behave alike.
        /// </summary>
        private const float RainRange = 10f;

        private double DistanceSq(BlockPos pos)
        {
            Vec3d p = _capi.World.Player.Entity.Pos.XYZ;
            double dx = p.X - (pos.X + 0.5), dy = p.Y - (pos.Y + 0.5), dz = p.Z - (pos.Z + 0.5);
            return dx * dx + dy * dy + dz * dz;
        }

        private bool PlayerNearThisBlock(float range)
        {
            if (_capi == null) return false;
            Vec3d playerPos = _capi.World.Player.Entity.Pos.XYZ;
            double dx = playerPos.X - (_be.Pos.X + 0.5);
            double dy = playerPos.Y - (_be.Pos.Y + 0.5);
            double dz = playerPos.Z - (_be.Pos.Z + 0.5);
            return (dx * dx + dy * dy + dz * dz) <= (range * range);
        }

        private bool IsRainedOn(BlockPos pos)
        {
            if (_capi == null) return false;
            ClimateCondition cond = _capi.World.BlockAccessor.GetClimateAt(pos, EnumGetClimateMode.NowValues);
            if (cond == null || cond.Rainfall <= 0.1f || cond.Temperature <= 3f) return false;
            // a display: heard exactly where the rain drops show on its glass (GlassOpenToWeather - open sky beside it,
            // under cover only with Covered Windows Get Rain And Snow, an External Shutter in front only while open)
            if (_be is BEUniversalDisplay window)
                return window.GlassOpenToWeather(leavesCover: true, precipitation: true);
            return _capi.World.BlockAccessor.GetRainMapHeightAt(pos) <= pos.Y ||
                   _capi.World.BlockAccessor.GetDistanceToRainFall(pos, 3) <= 2;
        }

        private float ComputeTargetRainVolume(BlockPos ownerPos)
        {
            ClimateCondition cond = _capi.World.BlockAccessor.GetClimateAt(ownerPos, EnumGetClimateMode.NowValues);
            float intensity = Math.Clamp(cond?.Rainfall ?? 0f, 0f, 1.5f);
            // quieter the further the player is from the window, like the wind's loops
            float fade = WindSounds.HeadFade(_capi, ownerPos.X + 0.5, ownerPos.Y + 0.5, ownerPos.Z + 0.5, RainRange);
            return Math.Clamp(UniversalDisplayLibConfig.Current.RainSoundVolumeValue * intensity * fade, 0f, 2f);
        }

        /// <summary>
        /// Frees a sound once its fade-out has had time to finish. The rain loop is loaded with DisposeOnFinish false
        /// and a faded-out sound has not "finished", so without this every stop of the rain (it ending, or the player
        /// walking out of range) left one sound behind for the rest of the session.
        /// </summary>
        private void DisposeAfterFade(ILoadedSound sound)
        {
            if (sound == null || _capi == null) return;
            int ms = (int)(FadeSpeed * 1000f) + 500;
            _capi.Event.RegisterCallback(_ => TryDisposeSound(sound), ms);
        }

        private void TryDisposeSound(ILoadedSound sound)
        {
            if (sound == null) return;
            try
            {
                if (!sound.IsDisposed)
                {
                    sound.Stop();
                    sound.Dispose();
                }
            }
            catch (Exception e)
            {
                _be.Api?.Logger.Warning($"[UniversalDisplayLib] Error disposing sound: {e.Message}");
            }
        }
    }
}