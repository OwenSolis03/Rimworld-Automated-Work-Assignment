using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using Verse;

namespace Automated_Work_Assignment
{
    /// <summary>
    /// Bridge to [LFS] UI Rethemed - Work, read by reflection so there is no hard dependency.
    /// That mod lets priorities go up to 9 (its default) and gives colonists work templates; AWA
    /// then works natively on that range (see <see cref="WorkSettingValues.MaxPriority"/>), and it
    /// can leave colonists that follow an LFS template alone.
    /// Every lookup fails safe: without the mod, or if its internals change, priorities stay 1-4
    /// and no colonist counts as following a template.
    /// </summary>
    public static class LfsWork
    {
        /// <summary>Highest priority of the base game (P1..P4).</summary>
        public const int VanillaMax = 4;

        /// <summary>Highest priority any supported mod allows; saved values are only checked against this on load.</summary>
        public const int AbsoluteMax = 9;

        private static bool initialized;
        private static Func<int> maxPriorityGetter;
        private static MethodInfo roleOfMethod;
        private static bool failed;

        /// <summary>True when the mod is active and AWA could reach the parts it uses.</summary>
        public static bool Active
        {
            get
            {
                Initialize();
                return !failed && (maxPriorityGetter != null || roleOfMethod != null);
            }
        }

        private static void Initialize()
        {
            if (initialized) return;
            initialized = true;
            if (!ModDetector.RethemedWorkIsActive) return;

            try
            {
                MethodInfo maxGetter = AccessTools.PropertyGetter("UIRethemed.Work.Priorities:Max");
                if (maxGetter != null)
                {
                    maxPriorityGetter = (Func<int>)Delegate.CreateDelegate(typeof(Func<int>), maxGetter);
                }
                roleOfMethod = AccessTools.Method("UIRethemed.Work.Roles:Of", new[] { typeof(Pawn) });

                if (maxPriorityGetter == null) Log.Warning("[AutoWork Compat] UIRethemed.Work.Priorities.Max not found; AWA keeps priorities 1-4 with [LFS] UI Rethemed - Work.");
                if (roleOfMethod == null) Log.Warning("[AutoWork Compat] UIRethemed.Work.Roles.Of not found; AWA can't tell which colonists follow an LFS template.");
                Log.Message($"[AutoWork Compat] [LFS] UI Rethemed - Work bridge ready (priority scale: {(maxPriorityGetter != null ? "yes" : "no")}, templates: {(roleOfMethod != null ? "yes" : "no")}).");
            }
            catch (Exception ex)
            {
                Fail(ex);
            }
        }

        private static void Fail(Exception ex)
        {
            failed = true;
            Log.Warning($"[AutoWork Compat] [LFS] UI Rethemed - Work bridge failed, AWA falls back to priorities 1-4 and ignores LFS templates: {ex}");
        }

        /// <summary>
        /// Highest priority the game uses right now: LFS Work's setting (4-9), or 4 without it.
        /// Read every time, since the player can change it in that mod's settings at any point.
        /// </summary>
        public static int MaxPriority
        {
            get
            {
                if (!Active || maxPriorityGetter == null) return VanillaMax;
                try
                {
                    return Mathf.Clamp(maxPriorityGetter(), VanillaMax, AbsoluteMax);
                }
                catch (Exception ex)
                {
                    Fail(ex);
                    return VanillaMax;
                }
            }
        }

        /// <summary>
        /// Brings a priority on the game's current scale down to the base game's 1-4 (0 stays off),
        /// for code that reasons in "levels" no matter how many the game has.
        /// </summary>
        public static int ToVanillaScale(int gamePriority) => Remap(gamePriority, MaxPriority, VanillaMax);

        /// <summary>
        /// Moves a priority from a 1..<paramref name="from"/> scale to 1..<paramref name="to"/> (0 stays off):
        /// the most and least urgent levels stay at the ends. Same mapping as LFS Work's Priorities.Remap,
        /// so both mods agree on every level (e.g. 1-4 becomes 1, 4, 6, 9 out of 9).
        /// </summary>
        public static int Remap(int priority, int from, int to)
        {
            if (priority <= 0) return 0;
            if (from == to || from <= 1 || to <= 1) return Mathf.Clamp(priority, 1, Mathf.Max(1, to));
            return Mathf.Clamp(Mathf.RoundToInt(1f + (float)((priority - 1) * (to - 1)) / (from - 1)), 1, to);
        }

        /// <summary>True when the pawn has a work template assigned in LFS Work.</summary>
        public static bool FollowsTemplate(Pawn pawn)
        {
            if (pawn == null || !Active || roleOfMethod == null) return false;
            try
            {
                return roleOfMethod.Invoke(null, new object[] { pawn }) != null;
            }
            catch (Exception ex)
            {
                Fail(ex);
                return false;
            }
        }
    }
}
