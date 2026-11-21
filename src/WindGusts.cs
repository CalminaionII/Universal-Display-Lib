using System;
using Vintagestory.API.Common;

namespace UniversalDisplayLib
{
    /// <summary>
    /// GUSTS IN A STORM. From about half way to a storm the wind comes in gusts: a quick rise, a moment at its
    /// strongest, a slower fall, then a lull. WHEN they come is worked out from the WORLD CLOCK (the server keeps every
    /// player's in step) and a fixed hash, so the server and every player's game agree without sending anything: the
    /// server's burst of creaks and rattles (WindWeather.Burst) lands as everyone's windows are pushed hardest
    /// (WindWobble) and the breeze swells (WindWeather.BreezeTick). The stronger the wind, the more of the time slots
    /// hold a gust and the harder it blows.
    /// </summary>
    public static class WindGusts
    {
        /// <summary>One possible gust per this many seconds.</summary>
        const double Slot = 9.0;
        /// <summary>The wind strength (0 a strong breeze, 1 a storm) where gusts begin.</summary>
        public const float From = 0.4f;
        /// <summary>A gust's shape, in seconds: rising, at its strongest, falling.</summary>
        const double Rise = 0.5, Hold = 1.0, Fall = 2.5;

        /// <summary>
        /// Real seconds by the WORLD clock - the game's calendar turned back into real seconds by the speed of time.
        /// </summary>
        public static double WorldSeconds(IWorldAccessor world)
        {
            IGameCalendar cal = world.Calendar;
            double gameSecondsPerReal = Math.Max(0.001, cal.SpeedOfTime * cal.CalendarSpeedMul);
            return cal.TotalHours * 3600.0 / gameSecondsPerReal;
        }

        /// <summary>
        /// How hard a gust is blowing at world second <paramref name="t"/> for wind strength <paramref name="s"/>: 0
        /// none, up to 1.
        /// </summary>
        public static float At(double t, float s)
        {
            if (s < From) return 0f;
            long slot = (long)Math.Floor(t / Slot);
            float best = 0f;
            for (long k = slot - 1; k <= slot; k++)   // a gust started late in the slot before may still be falling
            {
                if (!HasGust(k, s)) continue;
                float e = Shape(t - StartOf(k));
                if (e > best) best = e;
            }
            return best * (0.6f + 0.4f * s);
        }

        public static float At(IWorldAccessor world, float s) => world == null ? 0f : At(WorldSeconds(world), s);

        /// <summary>
        /// Whether a gust STARTED after world second <paramref name="from"/> and up to <paramref name="to"/>.
        /// </summary>
        public static bool Started(double from, double to, float s)
        {
            if (s < From || to <= from || to - from > Slot * 4) return false;
            for (long k = (long)Math.Floor(from / Slot); k <= (long)Math.Floor(to / Slot); k++)
            {
                if (!HasGust(k, s)) continue;
                double start = StartOf(k);
                if (start > from && start <= to) return true;
            }
            return false;
        }

        /// <summary>A slot holds a gust: about one in six at the start, about nine in ten in a full storm.</summary>
        static bool HasGust(long slot, float s)
        {
            float chance = 0.15f + 0.75f * Math.Clamp((s - From) / (1f - From), 0f, 1f);
            return Hash(slot, 1) < chance;
        }

        /// <summary>When in its slot a gust starts - anywhere but the last few seconds, so it can run out.</summary>
        static double StartOf(long slot) => slot * Slot + Hash(slot, 2) * (Slot - Rise - Hold - 1.0);

        static float Shape(double since)
        {
            if (since < 0) return 0f;
            if (since < Rise) return (float)(since / Rise);
            if (since < Rise + Hold) return 1f;
            double f = (since - Rise - Hold) / Fall;
            return f >= 1 ? 0f : (float)((1 - f) * (1 - f));
        }

        /// <summary>0 to 1 from a slot number (FNV-1a by hand - the same in every game process).</summary>
        static float Hash(long slot, int salt)
        {
            unchecked
            {
                uint h = 2166136261;
                ulong v = (ulong)slot ^ ((ulong)salt << 56);
                for (int i = 0; i < 8; i++) { h ^= (byte)(v >> (i * 8)); h *= 16777619; }
                return h / (float)uint.MaxValue;
            }
        }
    }
}
