using System;
using RimWorld;
using Verse;

namespace Automated_Work_Assignment.Experimental.Heuristics
{
    /// <summary>
    /// A priority the player set by hand for one pawn and one job. While it is remembered, every
    /// refresh keeps it instead of overwriting it. Making the same choice again after the mod
    /// stopped keeping it makes it last longer the next time.
    /// </summary>
    public class PawnWorkPreference : IExposable
    {
        public const int MaxStrength = 3;

        public string pawnID;
        public string workTypeDefName;
        public int priority;

        /// <summary>1 + how many times the player repeated this same choice, up to <see cref="MaxStrength"/>.</summary>
        public int strength = 1;

        /// <summary>Game tick of the last time the player made this choice.</summary>
        public int lastTick;

        public PawnWorkPreference() { }

        public PawnWorkPreference(string pawnID, string workTypeDefName, int priority, int tick)
        {
            this.pawnID = pawnID;
            this.workTypeDefName = workTypeDefName;
            this.priority = priority;
            this.lastTick = tick;
        }

        /// <summary>
        /// In-game days this choice is still kept (negative once it has expired). It lasts
        /// <paramref name="memoryDays"/>, twice that when repeated once and about 2.6x when
        /// repeated twice: memoryDays * log2(2 * strength).
        /// </summary>
        public float RemainingDays(int memoryDays, int nowTick)
        {
            float lifetimeDays = memoryDays * (float)Math.Log(2.0 * Math.Max(1, strength), 2.0);
            float ageDays = (nowTick - lastTick) / (float)GenDate.TicksPerDay;
            return lifetimeDays - ageDays;
        }

        public void ExposeData()
        {
            Scribe_Values.Look(ref pawnID, "pawnID");
            Scribe_Values.Look(ref workTypeDefName, "workTypeDefName");
            Scribe_Values.Look(ref priority, "priority", 0);
            Scribe_Values.Look(ref strength, "strength", 1);
            Scribe_Values.Look(ref lastTick, "lastTick", 0);
        }
    }
}
