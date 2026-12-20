using System;
using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;

namespace Automated_Work_Assignment
{
    /// <summary>
    /// Represents a single rule defining a work priority based on a specific skill level range.
    /// Instances of this class are used within the <see cref="ExpertModeRuleManager"/> to determine
    /// the appropriate priority for a pawn's work type based on their relevant skill.
    /// Implements <see cref="IExposable"/> to allow saving and loading with the game state
    /// using RimWorld's Scribe system.
    /// </summary>
    public class SkillPriorityRule : IExposable
    {
        /// <summary>Vanilla skill cap.</summary>
        public const int VanillaMaxSkillLevel = 20;

        /// <summary>
        /// Upper bound used only to sanity-check saved rules. Saved values are not clamped to the
        /// detected cap: detection can't work while a save loads (no pawns are spawned yet), so it
        /// used to fall back to 20 and cut every rule above 20 on each load.
        /// </summary>
        private const int AbsoluteMaxSkillLevel = 100;

        private static int? _cachedMaxSkillLevel = null;

        /// <summary>
        /// Gets the maximum skill level cap for the current game.
        /// Defaults to 20 (Vanilla), but attempts to dynamically detect higher limits
        /// if mods like "Endless Growth" or "Duck's Insane Skills" are active.
        /// Cached once pawns have actually been inspected; reset for each game by
        /// <see cref="ResetMaxSkillLevelCache"/>.
        /// </summary>
        public static int MaxSkillLevel
        {
            get
            {
                if (_cachedMaxSkillLevel.HasValue) return _cachedMaxSkillLevel.Value;

                int highestSkill = 0;
                bool sawSkills = false;
                try
                {
                    // Detect the actual max skill level from currently spawned pawns
                    // This handles cases where mods raise the cap dynamically or via settings
                    List<Map> maps = Current.Game?.Maps;
                    if (maps != null)
                    {
                        foreach (Map map in maps)
                        {
                            foreach (Pawn pawn in map.mapPawns.AllPawnsSpawned)
                            {
                                List<SkillRecord> skills = pawn?.skills?.skills;
                                if (skills == null) continue;
                                foreach (SkillRecord skill in skills)
                                {
                                    if (skill == null) continue;
                                    sawSkills = true;
                                    if (skill.Level > highestSkill) highestSkill = skill.Level;
                                }
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    Log.Warning($"[AWA] Could not detect max skill level: {ex.Message}. Using vanilla cap of {VanillaMaxSkillLevel}.");
                }

                // Nothing spawned yet (main menu, or the save is still loading): answer with the
                // vanilla cap but don't cache it, so a later call can still detect extended skills.
                if (!sawSkills) return VanillaMaxSkillLevel;

                int cap = VanillaMaxSkillLevel;
                if (highestSkill > VanillaMaxSkillLevel)
                {
                    // Use detected max + buffer (10), capped at 50 to prevent extreme values/overflows
                    cap = Math.Min(highestSkill + 10, 50);
                    Log.Message($"[AWA] Detected extended skills (highest: {highestSkill}). Using skill cap of {cap}");
                }
                _cachedMaxSkillLevel = cap;
                return cap;
            }
        }

        /// <summary>
        /// Forgets the detected cap so each game (new or loaded) detects its own.
        /// Called when the mod's game components are created for a new game.
        /// </summary>
        internal static void ResetMaxSkillLevelCache()
        {
            _cachedMaxSkillLevel = null;
        }

        /// <summary>
        /// The minimum skill level (inclusive) required for this rule to apply.
        /// Range: 0 to <see cref="MaxSkillLevel"/>.
        /// </summary>
        public int MinSkill = 0;
        
        /// <summary>
        /// The maximum skill level (inclusive) required for this rule to apply.
        /// Range: 0 to <see cref="MaxSkillLevel"/>.
        /// </summary>
        public int MaxSkill = 20;
        
        /// <summary>
        /// The work priority level (1-4, where 1 is highest) to be assigned 
        /// if the pawn's skill falls within the [MinSkill, MaxSkill] range.
        /// </summary>
        public int Priority = 3;

        /// <summary>
        /// Initializes a new instance of the <see cref="SkillPriorityRule"/> class with default values.
        /// Required for Scribe serialization.
        /// </summary>
        public SkillPriorityRule() { }

        /// <summary>
        /// Initializes a new instance of the <see cref="SkillPriorityRule"/> class with specific constraints.
        /// Automatically clamps values to valid ranges.
        /// </summary>
        /// <param name="min">Minimum skill level.</param>
        /// <param name="max">Maximum skill level.</param>
        /// <param name="prio">Priority level (1 to the game's current maximum).</param>
        public SkillPriorityRule(int min, int max, int prio)
        {
            MinSkill = Mathf.Clamp(min, 0, MaxSkillLevel);
            MaxSkill = Mathf.Clamp(max, 0, MaxSkillLevel);
            Priority = Mathf.Clamp(prio, 1, WorkSettingValues.MaxPriority);

            if (MinSkill > MaxSkill)
            {
                MinSkill = MaxSkill;
            }
        }

        /// <summary>
        /// Saves or loads the rule data.
        /// Includes post-load validation to ensure rules remain valid even if mods change.
        /// </summary>
        public void ExposeData()
        {
            Scribe_Values.Look(ref MinSkill, "minSkill", 0);
            Scribe_Values.Look(ref MaxSkill, "maxSkill", 20);
            Scribe_Values.Look(ref Priority, "priority", 3);

            // Post-load validation
            if (Scribe.mode == LoadSaveMode.LoadingVars || 
                Scribe.mode == LoadSaveMode.ResolvingCrossRefs || 
                Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                // Only a sanity clamp: the detected cap isn't known yet while loading (see AbsoluteMaxSkillLevel)
                MinSkill = Mathf.Clamp(MinSkill, 0, AbsoluteMaxSkillLevel);
                MaxSkill = Mathf.Clamp(MaxSkill, 0, AbsoluteMaxSkillLevel);
                // Only the highest any mod allows: the save may be on another scale, SyncPriorityScale rescales it
                Priority = Mathf.Clamp(Priority, 1, LfsWork.AbsoluteMax);

                if (MinSkill > MaxSkill)
                {
                    MinSkill = MaxSkill;
                }
            }
        }
    }
}