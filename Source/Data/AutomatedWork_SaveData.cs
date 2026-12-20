using System.Collections.Generic;
using UnityEngine;
using Verse;

namespace Automated_Work_Assignment
{
    /// <summary>
    /// A RimWorld <see cref="GameComponent"/> dedicated to storing and managing all mod-related settings
    /// that are specific to a particular save game. This component persists configuration data
    /// such as assignment modes, exclusions, and per-job settings within the save file.
    /// </summary>
    public class AutomatedWork_SaveData : GameComponent
    {
        // --- Core Settings ---
        
        public bool modEnabled = true;
        public bool enableDailyRefresh = true;

        /// <summary>
        /// If true, the percentage-to-headcount calculation rounds UP to the next whole pawn
        /// (e.g. 25% of 5 pawns = 2) instead of rounding to the nearest whole number.
        /// </summary>
        public bool roundUpPercentage = false;

        /// <summary>
        /// If true, colonists that are not yet adults (children) are skipped by the automated
        /// assignment system entirely, regardless of the per-pawn exclusion list.
        /// </summary>
        public bool excludeChildren = false;

        /// <summary>
        /// If true, colonists that have a work template assigned in [LFS] UI Rethemed - Work are
        /// left alone: the template decides their priorities, not this mod. Off by default: LFS's own
        /// auto assign gives everyone a template, which would silently leave this mod nobody to manage.
        /// </summary>
        public bool respectLfsTemplates = false;

        /// <summary>
        /// Highest priority the stored priorities (work settings, Expert rules, remembered manual
        /// choices) were set on: 4 in the base game, up to 9 with [LFS] UI Rethemed - Work. When the
        /// game's scale differs, <see cref="SyncPriorityScale"/> rescales them. Saves from before scale
        /// support have no value and were on 1-4.
        /// </summary>
        public int priorityScale = LfsWork.VanillaMax;

        // --- Experimental Settings ---
        public bool enableExperimentalHeuristics = false;
        public int heuristicsUpdateFrequencyHours = 24;

        /// <summary>Keep the priorities the player sets by hand for a while instead of overwriting them.</summary>
        public bool heuristicsRememberManual = true;

        /// <summary>How many in-game days a manual choice is kept (longer when repeated).</summary>
        public int heuristicsMemoryDays = 7;

        /// <summary>Nudge jobs one priority level in situations where the player usually does the same.</summary>
        public bool heuristicsAdaptToContext = true;

        /// <summary>Refresh as soon as a periodic check finds the learned nudges changed, instead of waiting for the next day.</summary>
        public bool heuristicsAutoRefresh = true;

        /// <summary>
        /// Defines the active assignment mode for the automated work system.
        /// </summary>
        public enum AssignmentMode
        {
            /// <summary>
            /// Uses only the simple sliders (Count/Percentage, Priority) for assignments.
            /// </summary>
            Simple,
            /// <summary>
            /// Uses only the detailed skill-based rules defined in Expert Mode.
            /// </summary>
            Expert,
            /// <summary>
            /// Tries to apply Expert Mode rules first; if no rule matches, falls back to Simple Mode settings.
            /// </summary>
            Hybrid,
            /// <summary>
            /// Automatically optimizes job counts and priorities colony-wide using real pawn stats
            /// (skills, passions, body parts, apparel, tools, traits, genes), comparative advantage,
            /// live map demand, and unfinished-work protection.
            /// </summary>
            Optimized
        }
        
        /// <summary>
        /// The currently active mode determining how priorities are calculated.
        /// </summary>
        public AssignmentMode assignmentMode = AssignmentMode.Simple;

        /// <summary>
        /// If true, critical emergency jobs (Doctor, Firefighter) are forced to Priority 1,
        /// overriding other user configurations to ensure colony safety.
        /// </summary>
        public bool forceEmergencyPriorities = true;

        /// <summary>
        /// If true, Expert Mode sorting logic prioritizes Passion over Skill level.
        /// Useful for prioritizing the training of passionate pawns even if their current skill is lower.
        /// </summary>
        public bool prioritizePassionInExpertMode = false;

        // --- UI Simplification Settings ---
        public bool useMasterPassion = false;
        public float masterPassionWeight = 1f;
        public bool combineSimilarWorkTypes = false;
        public bool gradualBackupScaling = false;

        /// <summary>
        /// Sub-option of <see cref="gradualBackupScaling"/>: also spread the SELECTED (top-N)
        /// colonists across a band [<see cref="WorkSettingValues.priority"/> ..
        /// <see cref="WorkSettingValues.primaryBandBottom"/>] instead of a flat priority.
        /// </summary>
        public bool bandPrimaryGroup = false;

        /// <summary>
        /// Primary-band mode: keep the single best pawn at the top priority and spread the
        /// rest across the band below it (one lead + helpers). Only relevant when
        /// <see cref="bandPrimaryGroup"/> is on.
        /// </summary>
        public bool primaryBandLeadSpread = false;

        // --- Work Type Settings ---

        public Dictionary<string, WorkSettingValues> workSettings = new Dictionary<string, WorkSettingValues>();

        // --- Exclusion Lists ---

        /// <summary>
        /// Global list of Pawn ThingIDs that are completely excluded from the automated assignment system.
        /// </summary>
        public List<string> excludedPawnIDs = new List<string>();

        /// <summary>
        /// List of WorkTypeDef names (e.g., "Cooking", "Cleaning") that are excluded from automation.
        /// </summary>
        public List<string> excludedWorkTypeDefNames = new List<string>();

        /// <summary>
        /// Dictionary storing specific pawn exclusions per job type.
        /// Key: WorkTypeDef name. Value: List of excluded Pawn ThingIDs.
        /// </summary>
        public Dictionary<string, List<string>> perJobExcludedPawnIDs = new Dictionary<string, List<string>>();

        // --- Private working lists for Scribe (Serialization) ---
        
        private List<string> workSettingsKeysWorkingList;
        private List<WorkSettingValues> workSettingsValuesWorkingList;
        private List<string> perJobExclusionKeysWorkingList;
        private List<List<string>> perJobExclusionValuesWorkingList;

        public AutomatedWork_SaveData(Game game) { }

        /// <summary>
        /// Retrieves the settings for a specific work type.
        /// If no settings exist for the specified type, a new default instance is created and stored.
        /// </summary>
        /// <param name="workTypeDefName">The defName of the WorkTypeDef to look up.</param>
        /// <returns>The <see cref="WorkSettingValues"/> object for the specified work type.</returns>
        public WorkSettingValues GetWorkSetting(string workTypeDefName)
        {
            if (workSettings == null)
            {
                Log.Warning("[AutoWork] SaveData: workSettings was null in GetWorkSetting. Initializing.");
                workSettings = new Dictionary<string, WorkSettingValues>();
            }

            // Before the range validation below, which would cut values saved on a wider scale
            SyncPriorityScale();

            if (!workSettings.TryGetValue(workTypeDefName, out WorkSettingValues setting))
            {
                setting = new WorkSettingValues();
                // The default priority (3) is meant on the base game's 1-4
                setting.priority = LfsWork.Remap(setting.priority, LfsWork.VanillaMax, WorkSettingValues.MaxPriority);
                workSettings.Add(workTypeDefName, setting);
            }

            // Range validation
            if (setting.priority < 1) setting.priority = 1;
            if (setting.priority > WorkSettingValues.MaxPriority) setting.priority = WorkSettingValues.MaxPriority;
            if (setting.count < 0) setting.count = 0;
            if (setting.percentage < 0f) setting.percentage = 0f;
            if (setting.percentage > 1f) setting.percentage = 1f;
            if (setting.fallbackPriority < 0) setting.fallbackPriority = 0;
            if (setting.fallbackPriority > WorkSettingValues.MaxPriority) setting.fallbackPriority = WorkSettingValues.MaxPriority;
            if (setting.backupBandBottom < setting.fallbackPriority) setting.backupBandBottom = setting.fallbackPriority;
            if (setting.backupBandBottom > WorkSettingValues.MaxPriority) setting.backupBandBottom = WorkSettingValues.MaxPriority;
            if (setting.primaryBandBottom < setting.priority) setting.primaryBandBottom = setting.priority;
            if (setting.primaryBandBottom > WorkSettingValues.MaxPriority) setting.primaryBandBottom = WorkSettingValues.MaxPriority;

            return setting;
        }

        /// <summary>
        /// Rescales every stored priority when the game's priority range changed since they were set
        /// (e.g. [LFS] UI Rethemed - Work added, removed, or its maximum changed), the same way that
        /// mod rescales the colonists' priorities: the most and least urgent levels stay at the ends.
        /// Cheap when nothing changed, so it is called before priorities are read or written.
        /// </summary>
        public void SyncPriorityScale()
        {
            int current = WorkSettingValues.MaxPriority;
            if (priorityScale == current) return;
            int from = Mathf.Clamp(priorityScale, LfsWork.VanillaMax, LfsWork.AbsoluteMax);
            priorityScale = current;
            if (from == current) return;

            try
            {
                if (workSettings != null)
                {
                    foreach (WorkSettingValues setting in workSettings.Values)
                    {
                        if (setting == null) continue;
                        setting.priority = LfsWork.Remap(setting.priority, from, current);
                        setting.fallbackPriority = LfsWork.Remap(setting.fallbackPriority, from, current);
                        setting.backupBandBottom = LfsWork.Remap(setting.backupBandBottom, from, current);
                        setting.primaryBandBottom = LfsWork.Remap(setting.primaryBandBottom, from, current);
                    }
                }

                var expertManager = Current.Game?.GetComponent<ExpertModeRuleManager>();
                if (expertManager?.workTypeRules != null)
                {
                    foreach (List<SkillPriorityRule> rules in expertManager.workTypeRules.Values)
                    {
                        if (rules == null) continue;
                        foreach (SkillPriorityRule rule in rules)
                        {
                            if (rule != null) rule.Priority = LfsWork.Remap(rule.Priority, from, current);
                        }
                    }
                }

                var heuristics = Current.Game?.GetComponent<Experimental.Heuristics.HeuristicManager>();
                if (heuristics != null)
                {
                    foreach (Experimental.Heuristics.PawnWorkPreference choice in heuristics.ManualChoices)
                    {
                        if (choice != null) choice.priority = LfsWork.Remap(choice.priority, from, current);
                    }
                }

                Log.Message($"[AutoWork] Priority range changed from 1-{from} to 1-{current}; saved priorities were rescaled.");
            }
            catch (System.Exception ex)
            {
                Log.Error($"[AutoWork] Exception rescaling saved priorities from 1-{from} to 1-{current}: {ex}");
            }
        }

        /// <summary>
        /// Checks if a specific pawn is excluded from a specific job type.
        /// </summary>
        /// <param name="pawnID">The unique ThingID of the pawn.</param>
        /// <param name="workTypeDefName">The defName of the work type.</param>
        /// <returns>True if the pawn is excluded from this specific job; otherwise, false.</returns>
        public bool IsPawnExcludedFromJob(string pawnID, string workTypeDefName)
        {
            if (perJobExcludedPawnIDs == null) return false;
            if (!perJobExcludedPawnIDs.TryGetValue(workTypeDefName, out var excludedList)) return false;
            return excludedList?.Contains(pawnID) ?? false;
        }

        /// <summary>
        /// Saves and loads the component's data using RimWorld's Scribe system.
        /// </summary>
        public override void ExposeData()
        {
            base.ExposeData();

            // Basic Settings
            Scribe_Values.Look(ref modEnabled, "modEnabled_perSave", true);
            Scribe_Values.Look(ref enableDailyRefresh, "enableDailyRefresh_perSave", true);
            Scribe_Values.Look(ref roundUpPercentage, "roundUpPercentage", false);
            Scribe_Values.Look(ref excludeChildren, "excludeChildren", false);
            Scribe_Values.Look(ref respectLfsTemplates, "respectLfsTemplates", false);
            Scribe_Values.Look(ref priorityScale, "priorityScale", LfsWork.VanillaMax, forceSave: true);

            // Experimental
            Scribe_Values.Look(ref enableExperimentalHeuristics, "enableExperimentalHeuristics", false);
            Scribe_Values.Look(ref heuristicsUpdateFrequencyHours, "heuristicsUpdateFrequencyHours", 24);
            Scribe_Values.Look(ref heuristicsRememberManual, "heuristicsRememberManual", true);
            Scribe_Values.Look(ref heuristicsMemoryDays, "heuristicsMemoryDays", 7);
            Scribe_Values.Look(ref heuristicsAdaptToContext, "heuristicsAdaptToContext", true);
            Scribe_Values.Look(ref heuristicsAutoRefresh, "heuristicsAutoRefresh", true);

            // Advanced Features
            Scribe_Values.Look(ref assignmentMode, "assignmentMode", AssignmentMode.Simple);
            Scribe_Values.Look(ref forceEmergencyPriorities, "forceEmergencyPriorities", true);
            Scribe_Values.Look(ref prioritizePassionInExpertMode, "prioritizePassionInExpertMode", false);

            // UI Simplification Settings
            Scribe_Values.Look(ref useMasterPassion, "useMasterPassion", false);
            Scribe_Values.Look(ref masterPassionWeight, "masterPassionWeight", 1f);
            Scribe_Values.Look(ref combineSimilarWorkTypes, "combineSimilarWorkTypes", false);
            Scribe_Values.Look(ref gradualBackupScaling, "gradualBackupScaling", false);
            Scribe_Values.Look(ref bandPrimaryGroup, "bandPrimaryGroup", false);
            Scribe_Values.Look(ref primaryBandLeadSpread, "primaryBandLeadSpread", false);

            // Global Exclusion Lists
            Scribe_Collections.Look(ref excludedPawnIDs, "excludedPawnIDs_perSave", LookMode.Value);
            Scribe_Collections.Look(ref excludedWorkTypeDefNames, "excludedWorkTypeDefNames_perSave", LookMode.Value);

            // Work Settings
            Scribe_Collections.Look(ref workSettings, "workSettings_perSave", LookMode.Value, LookMode.Deep,
                ref workSettingsKeysWorkingList, ref workSettingsValuesWorkingList);

            // Job-Specific Exclusions
            Scribe_Collections.Look(ref perJobExcludedPawnIDs, "perJobExcludedPawnIDs", 
                LookMode.Value, LookMode.Deep,
                ref perJobExclusionKeysWorkingList, ref perJobExclusionValuesWorkingList);

            // Post-load initialization and null checks
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                if (workSettings == null) workSettings = new Dictionary<string, WorkSettingValues>();
                if (excludedPawnIDs == null) excludedPawnIDs = new List<string>();
                if (excludedWorkTypeDefNames == null) excludedWorkTypeDefNames = new List<string>();
                if (perJobExcludedPawnIDs == null) perJobExcludedPawnIDs = new Dictionary<string, List<string>>();
                heuristicsMemoryDays = UnityEngine.Mathf.Clamp(heuristicsMemoryDays, 1, 60);
                heuristicsUpdateFrequencyHours = UnityEngine.Mathf.Clamp(heuristicsUpdateFrequencyHours, 1, 48);
            }
        }
    }
}