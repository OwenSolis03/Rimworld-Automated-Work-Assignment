using System;
using System.Collections.Generic;
using System.Linq;
using Automated_Work_Assignment.Experimental.Heuristics;
using RimWorld;
using UnityEngine;
using Verse;

namespace Automated_Work_Assignment
{
    /// <summary>
    /// Static utility class responsible for the core logic of assigning work priorities to pawns.
    /// It calculates suitability scores, processes exclusion lists, and applies priorities based on
    /// the selected assignment mode (Simple, Expert, or Hybrid).
    /// </summary>
    public static class WorkAssigner
    {
        private const int DefaultPriority = 0;

        /// <summary>
        /// Flag set to true while the automated assignment logic is running,
        /// so Harmony patches can distinguish automated changes from manual player input.
        /// </summary>
        public static bool IsRunningAutomatedRefresh { get; private set; } = false;

        /// <summary>
        /// Internal structure used to sort pawns based on their suitability score and passion.
        /// </summary>
        private struct PawnSuitability 
        { 
            public Pawn pawn; 
            public float score; 
            public Passion passion; 
        }
        
        /// <summary>
        /// Main entry point for the assignment logic.
        /// Iterates through all work types, filters eligible colonists, calculates required counts,
        /// and delegates the specific priority assignment to <see cref="AssignWorkPriorities"/>.
        /// </summary>
        public static void RefreshAssignments()
        {
            AutomatedWork_SaveData saveData = null;
            try
            {
                saveData = AutomatedWorkAssignmentMod.CurrentData;
            }
            catch (Exception ex)
            {
                Log.Error($"[AutoWork] Exception retrieving save data: {ex}");
                return;
            }

            if (saveData == null)
            {
                Log.ErrorOnce("[AutoWork] Per-save data is null in RefreshAssignments.", 1984775);
                return;
            }

            // The ON/OFF switch gates every refresh: daily, the Refresh button, or a heuristic one.
            if (!saveData.modEnabled) return;

            List<WorkTypeDef> workTypesToManage = null;
            try
            {
                workTypesToManage = DefDatabase<WorkTypeDef>.AllDefsListForReading
                    .Where(wtd => wtd != null && wtd.workTags != WorkTags.None)
                    .ToList();
            }
            catch (Exception ex) 
            { 
                Log.Error($"[AutoWork] Exception retrieving WorkTypeDefs: {ex}"); 
                return; 
            }

            if (Find.CurrentMap == null) return;

            // Resolves the Vanilla Skills Expanded passion hooks used by CalculateSuitability.
            // Nothing called it before, so VSE passions were never read. No-op after the first call.
            ModDetector.EnsureReflectionInitialized();

            // PERFORMANCE OPTIMIZATION: Retrieve the ExpertManager once here instead of inside the loop
            ExpertModeRuleManager expertManager = null;
            try
            {
                expertManager = Current.Game.GetComponent<ExpertModeRuleManager>();
            }
            catch (Exception ex)
            {
                Log.Error($"[AutoWork] Failed to retrieve ExpertModeRuleManager: {ex}");
            }

            // Experimental: what the heuristics module learned for this map (null while it is off).
            HeuristicAdjustments heuristics = null;
            if (saveData.enableExperimentalHeuristics)
            {
                try
                {
                    heuristics = Current.Game.GetComponent<HeuristicManager>()?.BuildAdjustments(Find.CurrentMap, saveData);
                }
                catch (Exception ex)
                {
                    Log.Error($"[AutoWork] Failed to build heuristic adjustments: {ex}");
                }
            }

            // Set only around the actual SetPriority calls and always cleared: the early returns
            // above used to leave it stuck on, so later manual changes looked automated.
            IsRunningAutomatedRefresh = true;
            try
            {
                AssignAllWorkTypes(workTypesToManage, saveData, expertManager, heuristics);
            }
            finally
            {
                IsRunningAutomatedRefresh = false;
            }
        }

        /// <summary>
        /// Runs the assignment for every managed work type. Split out of <see cref="RefreshAssignments"/>
        /// so the automated-refresh flag can wrap it in try/finally.
        /// </summary>
        private static void AssignAllWorkTypes(
            List<WorkTypeDef> workTypesToManage,
            AutomatedWork_SaveData saveData,
            ExpertModeRuleManager expertManager,
            HeuristicAdjustments heuristics)
        {
            foreach (WorkTypeDef workType in workTypesToManage)
            {
                try
                {
                    if (workType == null) continue;

                    // Skip work types specifically excluded by the user
                    if (saveData.excludedWorkTypeDefNames != null && saveData.excludedWorkTypeDefNames.Contains(workType.defName))
                    {
                        continue;
                    }

                    List<Pawn> eligibleForThisJob = GetEligibleColonistsForJob(saveData, workType);
                    if (!eligibleForThisJob.Any()) continue;

                    WorkSettingValues workSetting = saveData.GetWorkSetting(workType.defName);
                    if (workSetting == null) 
                    { 
                        Log.ErrorOnce($"[AutoWork] Null workSetting for {workType.defName}", workType.defName.GetHashCode() ^ 1); 
                        continue; 
                    }

                    // Determine how many pawns should be assigned
                    int finalDesiredCount;
                    if (workSetting.usePercentage)
                    {
                        finalDesiredCount = CalculateCountFromPercentage(workSetting.percentage, eligibleForThisJob.Count, saveData.roundUpPercentage);
                    }
                    else
                    {
                        finalDesiredCount = workSetting.count;
                    }
                    finalDesiredCount = Mathf.Min(finalDesiredCount, eligibleForThisJob.Count);
                    
                    if (finalDesiredCount > 0)
                    {
                        AssignWorkPriorities(workType, finalDesiredCount, workSetting, eligibleForThisJob, saveData, expertManager, heuristics);
                    }
                    else
                    {
                        // If desired count is 0, disable this work for all eligible pawns,
                        // except where the player recently chose a priority by hand (heuristics).
                        Dictionary<string, int> pinned = heuristics?.GetPinnedPriorities(workType);
                        foreach (Pawn pawn in eligibleForThisJob)
                        {
                            if (pawn == null) continue;
                            int priority = DefaultPriority;
                            if (pinned != null && !pawn.WorkTypeIsDisabled(workType) && pinned.TryGetValue(pawn.ThingID, out int pinnedPriority))
                            {
                                priority = pinnedPriority;
                            }
                            pawn.workSettings?.SetPriority(workType, priority);
                        }
                    }
                }
                catch (Exception ex)
                {
                    Log.Error($"[AutoWork] Exception processing '{workType?.defName ?? "NULL"}': {ex}");
                }
            }
        }

        /// <summary>
        /// Calculates the number of pawns to assign based on a target percentage.
        /// </summary>
        /// <param name="percentage">The target percentage (0.0 to 1.0).</param>
        /// <param name="totalEligibleCount">The total number of available colonists.</param>
        /// <param name="roundUp">If true, round the fractional result up to the next whole pawn instead of to the nearest.</param>
        /// <returns>The integer count of pawns to assign.</returns>
        private static int CalculateCountFromPercentage(float percentage, int totalEligibleCount, bool roundUp = false)
        {
            if (percentage <= 0f || totalEligibleCount <= 0) return 0;
            if (percentage >= 1f) return totalEligibleCount;
            float rawValue = percentage * totalEligibleCount;
            int calculatedCount = roundUp ? Mathf.CeilToInt(rawValue) : Mathf.RoundToInt(rawValue);
            
            // Ensure at least one pawn is assigned if percentage is positive but calculated count rounded to 0
            return (calculatedCount == 0 && percentage > 0f) ? 1 : Mathf.Min(calculatedCount, totalEligibleCount);
        }

        /// <summary>
        /// Retrieves a list of colonists eligible for general work assignment.
        /// Excludes pawns that are dead, downed, in a mental state, or globally excluded.
        /// PERFORMANCE OPTIMIZATION: Replaced LINQ with foreach loop.
        /// </summary>
        /// <param name="saveData">The current save data containing exclusion lists.</param>
        /// <returns>A list of eligible pawns.</returns>
        public static List<Pawn> GetEligibleColonists(AutomatedWork_SaveData saveData)
        {
            List<Pawn> eligiblePawns = new List<Pawn>();
            List<string> excludedIDs = saveData?.excludedPawnIDs ?? new List<string>();
            bool excludeChildren = saveData?.excludeChildren ?? false;

            if (Find.CurrentMap == null) return eligiblePawns;

            try
            {
                List<Pawn> mapPawns = Find.CurrentMap.mapPawns.FreeColonists;
                for (int i = 0; i < mapPawns.Count; i++)
                {
                    Pawn p = mapPawns[i];
                    if (p != null
                        && p.Spawned
                        && !p.Downed
                        && p.MentalStateDef == null
                        && p.workSettings != null
                        && (!excludeChildren || p.DevelopmentalStage.Adult())
                        && !excludedIDs.Contains(p.ThingID))
                    {
                        eligiblePawns.Add(p);
                    }
                }
                return eligiblePawns;
            }
            catch (Exception ex)
            {
                Log.Error($"[AutoWork] Exception in GetEligibleColonists: {ex}");
                return new List<Pawn>();
            }
        }

        /// <summary>
        /// Retrieves eligible colonists specifically for a target work type.
        /// Applies both global exclusions and per-job exclusions.
        /// PERFORMANCE OPTIMIZATION: Replaced LINQ with foreach loop.
        /// </summary>
        /// <param name="saveData">The current save data.</param>
        /// <param name="workType">The work type being processed.</param>
        /// <returns>A filtered list of eligible pawns.</returns>
        public static List<Pawn> GetEligibleColonistsForJob(AutomatedWork_SaveData saveData, WorkTypeDef workType)
        {
            if (workType == null) return new List<Pawn>();
            
            List<Pawn> eligiblePawns = new List<Pawn>();
            List<string> globalExcludedIDs = saveData?.excludedPawnIDs ?? new List<string>();
            bool excludeChildren = saveData?.excludeChildren ?? false;
            List<string> jobExcludedIDs = new List<string>();
            
            if (saveData?.perJobExcludedPawnIDs != null && 
                saveData.perJobExcludedPawnIDs.TryGetValue(workType.defName, out var jobExclusions))
            {
                jobExcludedIDs = jobExclusions ?? new List<string>();
            }
            
            if (Find.CurrentMap == null) return eligiblePawns;

            try
            {
                List<Pawn> mapPawns = Find.CurrentMap.mapPawns.FreeColonists;
                for (int i = 0; i < mapPawns.Count; i++)
                {
                    Pawn p = mapPawns[i];
                    if (p != null
                        && p.Spawned
                        && !p.Downed
                        && p.MentalStateDef == null
                        && p.workSettings != null
                        && (!excludeChildren || p.DevelopmentalStage.Adult())
                        && !globalExcludedIDs.Contains(p.ThingID)
                        && !jobExcludedIDs.Contains(p.ThingID))
                    {
                        eligiblePawns.Add(p);
                    }
                }
                return eligiblePawns;
            }
            catch (Exception ex)
            {
                Log.Error($"[AutoWork] Exception in GetEligibleColonistsForJob: {ex}");
                return new List<Pawn>();
            }
        }

        /// <summary>
        /// Gets the total count of colonists eligible for general assignments.
        /// Used primarily for UI slider limits.
        /// </summary>
        internal static int GetEligibleColonistCount(AutomatedWork_SaveData saveData)
        {
            if (saveData == null) return 0;
            return GetEligibleColonists(saveData).Count;
        }

        /// <summary>
        /// Calculates a suitability score for a pawn performing a specific work type.
        /// Factors in skill level and passion. Supports vanilla passion values and 
        /// Vanilla Skills Expanded (VSE) custom passion rates via <see cref="ModDetector"/>.
        /// </summary>
        /// <param name="pawn">The pawn to evaluate.</param>
        /// <param name="workType">The work type to check.</param>
        /// <param name="saveData">Save data containing configuration (e.g., passion weight).</param>
        /// <returns>A float score, or -1f if the pawn is incapable.</returns>
        internal static float CalculateSuitability(Pawn pawn, WorkTypeDef workType, AutomatedWork_SaveData saveData)
        {
            try
            {
                if (pawn == null || pawn.skills == null || pawn.WorkTypeIsDisabled(workType)) 
                    return -1f;

                WorkSettingValues workSetting = saveData?.GetWorkSetting(workType.defName);
                // Master Passion (when enabled) is resolved here instead of being written into
                // every WorkSettingValues during the settings UI draw. That draw-loop sync
                // silently skipped work types whose row wasn't rendered (collapsed section /
                // early return), leaving them on a stale per-row weight.
                float passionWeight = (saveData != null && saveData.useMasterPassion)
                    ? saveData.masterPassionWeight
                    : (workSetting?.passionWeight ?? 1f);

                // PERFORMANCE OPTIMIZATION: Use direct indexing instead of LINQ FirstOrDefault
                SkillDef relevantSkillDef = (workType.relevantSkills != null && workType.relevantSkills.Count > 0) 
                    ? workType.relevantSkills[0] : null;

                SkillRecord skill = relevantSkillDef != null ? pawn.skills.GetSkill(relevantSkillDef) : null;
                float score = skill?.Level ?? 1f;

                if (skill != null)
                {
                    // Vanilla passions always use the vanilla table, so installing VSE never changes
                    // how None / Minor / Major pawns are scored.
                    float passionBonus = skill.passion switch
                    {
                        Passion.Major => 5f,
                        Passion.Minor => 2.5f,
                        _ => 0f
                    };

                    // Extra passions added by Vanilla Skills Expanded (enum values past Major) are scored
                    // from their learn rate on the same scale: 5 * (rate - 0.5) reproduces the vanilla
                    // 2.5 / 5 for Minor (1.0x) / Major (1.5x), and gives 0 at or below 0.5x.
                    if (skill.passion > Passion.Major && ModDetector.VSEIsActive && ModDetector.VSEReflectionSuccess)
                    {
                        try 
                        {
                            if (ModDetector.VSE_PassionToDefDelegate != null && ModDetector.VSE_GetLearnRateDelegate != null)
                            {
                                object passionDefObj = ModDetector.VSE_PassionToDefDelegate(skill.passion);
                                if (passionDefObj != null) 
                                {
                                    float learnRateFactor = ModDetector.VSE_GetLearnRateDelegate(passionDefObj);
                                    passionBonus = Mathf.Max(0f, (learnRateFactor - 0.5f) * 5f);
                                }
                            }
                            // Fallback to slower reflection if delegates failed but VSE is present
                            else if (ModDetector.VSE_PassionToDefMethod != null && ModDetector.VSE_LearnRateFactorField != null)
                            {
                                object passionDefObj = ModDetector.VSE_PassionToDefMethod.Invoke(null, new object[] { skill.passion });
                                if (passionDefObj != null && ModDetector.VSE_LearnRateFactorField.GetValue(passionDefObj) is float learnRateFactor)
                                {
                                    passionBonus = Mathf.Max(0f, (learnRateFactor - 0.5f) * 5f);
                                }
                            }
                        } 
                        catch (Exception ex) 
                        { 
                            Log.ErrorOnce($"[AWA] VSE error for {pawn.LabelShortCap},{skill.def.defName}: {ex.Message}", 
                                pawn.thingIDNumber ^ skill.def.shortHash ^ 2028); 
                        }
                    }

                    score += passionBonus * passionWeight;
                }
                
                // Ensure a minimum score for existing skills
                if (score < 1f && relevantSkillDef != null) score = 1f;
                
                // Deterministic tie-breaker based on ThingID to prevent flickering assignments
                score += (pawn.thingIDNumber % 1000) * 0.00001f;
                
                return score;
            } 
            catch (Exception ex) 
            { 
                Log.Error($"[AutoWork] CalculateSuitability failed for {pawn?.ThingID},{workType?.defName}: {ex}"); 
                return -1f; 
            }
        }

        /// <summary>
        /// Applies priority settings to the list of eligible colonists.
        /// Sorts the colonists by suitability/passion and assigns priorities based on the selected mode.
        /// </summary>
        /// <summary>
        /// Maps a suitability rank to a priority inside a contiguous band [top..bottom].
        /// Rank 0 is the best pawn and gets <paramref name="top"/> (the most urgent number);
        /// the remaining pawns are spread evenly toward <paramref name="bottom"/>.
        /// </summary>
        /// <param name="rank">Zero-based position of the pawn in the sorted list (0 = best).</param>
        /// <param name="count">Total number of pawns being spread across the band.</param>
        /// <param name="top">Most urgent priority of the band (lower number).</param>
        /// <param name="bottom">Least urgent priority of the band (higher number).</param>
        internal static int PriorityForRank(int rank, int count, int top, int bottom)
        {
            if (count <= 1 || bottom <= top) return top;
            int bandSize = bottom - top + 1;
            int slot = (int)((long)rank * bandSize / count); // floor
            return top + Mathf.Min(slot, bandSize - 1);
        }

        /// <summary>
        /// Priority for a SELECTED (primary-group) pawn at suitability <paramref name="rank"/>.
        /// Flat <c>workSetting.priority</c> unless the primary band is enabled, in which case the
        /// top-N pawns are spread across [priority .. primaryBandBottom]. "Lead + spread" keeps
        /// rank 0 at the top priority and spreads the rest over [priority+1 .. primaryBandBottom].
        /// </summary>
        private static int ComputePrimaryPriority(int rank, int count, WorkSettingValues workSetting, AutomatedWork_SaveData saveData)
        {
            int top = workSetting.priority;

            if (!saveData.gradualBackupScaling || !saveData.bandPrimaryGroup || workSetting.primaryBandBottom <= top)
                return top;

            if (saveData.primaryBandLeadSpread)
            {
                if (rank == 0 || top + 1 > workSetting.primaryBandBottom) return top;
                return PriorityForRank(rank - 1, count - 1, top + 1, workSetting.primaryBandBottom);
            }

            return PriorityForRank(rank, count, top, workSetting.primaryBandBottom);
        }

        private static void AssignWorkPriorities(
            WorkTypeDef workType,
            int desiredCount,
            WorkSettingValues workSetting,
            List<Pawn> colonists,
            AutomatedWork_SaveData saveData,
            ExpertModeRuleManager expertManager, // ADDED: Passed expertManager directly
            HeuristicAdjustments heuristics)
        {
            if (workType == null || colonists == null || saveData == null || workSetting == null) return;

            int fallbackPriority = workSetting.fallbackPriority;
            int backupBandBottom = workSetting.backupBandBottom;
            
            // 1. Calculate suitability for all candidates
            List<PawnSuitability> suitabilityList = new List<PawnSuitability>();
            
            // PERFORMANCE: Using standard for loop for potential slight speedup on list iteration
            for (int i = 0; i < colonists.Count; i++)
            {
                Pawn pawn = colonists[i];
                if (pawn?.workSettings == null) continue;
                
                float score = CalculateSuitability(pawn, workType, saveData);
                if (score >= 0)
                {
                    Passion passion = Passion.None;
                    // Directly access index 0 safely
                    SkillDef relevantSkillDef = (workType.relevantSkills != null && workType.relevantSkills.Count > 0) 
                        ? workType.relevantSkills[0] : null;

                    if (relevantSkillDef != null)
                    {
                        passion = pawn.skills.GetSkill(relevantSkillDef)?.passion ?? Passion.None;
                    }
                    suitabilityList.Add(new PawnSuitability { pawn = pawn, score = score, passion = passion });
                }
                else 
                { 
                    // Pawn is ineligible (incapable), ensure priority is 0
                    pawn.workSettings.SetPriority(workType, DefaultPriority); 
                }
            }
            
            // 2. Sort candidates based on configuration
            if (saveData.prioritizePassionInExpertMode && saveData.assignmentMode == AutomatedWork_SaveData.AssignmentMode.Expert)
            {
                // Sort by Passion DESC, then Score DESC
                suitabilityList.Sort((a, b) =>
                {
                    int passionComparison = b.passion.CompareTo(a.passion);
                    if (passionComparison != 0) return passionComparison;
                    return b.score.CompareTo(a.score);
                });
            }
            else
            {
                // Default: Sort by Score DESC, then Passion DESC
                suitabilityList.Sort((a, b) =>
                {
                    int scoreComparison = b.score.CompareTo(a.score);
                    if (scoreComparison != 0) return scoreComparison;
                    return b.passion.CompareTo(a.passion);
                });
            }

            // 2b. Experimental heuristics: priorities the player recently set by hand are kept as-is.
            // Those pawns leave the candidate pool; one pinned at least as urgent as this job's
            // priority fills a primary slot, so swapping one cook for another keeps the cook count.
            Dictionary<string, int> pinned = heuristics?.GetPinnedPriorities(workType);
            if (pinned != null)
            {
                for (int i = suitabilityList.Count - 1; i >= 0; i--)
                {
                    Pawn pawn = suitabilityList[i].pawn;
                    if (!pinned.TryGetValue(pawn.ThingID, out int pinnedPriority)) continue;

                    pawn.workSettings.SetPriority(workType, pinnedPriority);
                    if (pinnedPriority > 0 && pinnedPriority <= workSetting.priority) desiredCount--;
                    suitabilityList.RemoveAt(i);
                }
                if (desiredCount < 0) desiredCount = 0;
            }

            // Learned "this job matters more/less right now" nudge: -1, 0 or +1 priority levels.
            int contextShift = heuristics?.GetPriorityShift(workType) ?? 0;

            // 3. Prepare Expert Mode data if needed
            // OPTIMIZATION: expertManager is now passed in, no GetComponent call needed
            bool expertRulesExist = expertManager != null 
                                    && expertManager.workTypeRules.ContainsKey(workType)
                                    && expertManager.workTypeRules[workType].Any();

            HashSet<Pawn> assignedPawns = new HashSet<Pawn>();

            // Denominator for primary-band spreading: how many pawns actually get selected.
            int primaryCount = Mathf.Min(desiredCount, suitabilityList.Count);

            // 4. Assign priorities to top candidates
            for (int i = 0; i < suitabilityList.Count && i < desiredCount; i++)
            {
                Pawn pawnToAssign = suitabilityList[i].pawn;
                int priorityToAssign = DefaultPriority;

                switch (saveData.assignmentMode)
                {
                    case AutomatedWork_SaveData.AssignmentMode.Simple:
                        priorityToAssign = ComputePrimaryPriority(i, primaryCount, workSetting, saveData);
                        break;
                        
                    case AutomatedWork_SaveData.AssignmentMode.Expert:
                        if (expertRulesExist)
                        {
                            // Optimized skill retrieval
                            SkillDef relevantSkill = (workType.relevantSkills != null && workType.relevantSkills.Count > 0)
                                ? workType.relevantSkills[0] : null;
                            
                            int skillLevel;
                            
                            // Fallback to Social if work type has no skill (e.g., Cleaning/Hauling in some mods)
                            if (relevantSkill == null)
                            {
                                relevantSkill = SkillDefOf.Social;
                                skillLevel = pawnToAssign.skills.GetSkill(relevantSkill)?.Level ?? 0;
                                Log.WarningOnce(
                                    $"[AWA] {workType.defName} has no skill. Using Social as fallback.",
                                    workType.defName.GetHashCode() ^ 88734
                                );
                            }
                            else
                            {
                                skillLevel = pawnToAssign.skills.GetSkill(relevantSkill)?.Level ?? 0;
                            }
                            
                            // Find matching rule for skill level
                            // Note: List iteration is fine here as rules list is tiny (max 3-4 items)
                            SkillPriorityRule matchingRule = expertManager.workTypeRules[workType]
                                .FirstOrDefault(rule => skillLevel >= rule.MinSkill && skillLevel <= rule.MaxSkill);
                            
                            priorityToAssign = matchingRule?.Priority ?? DefaultPriority;
                        }
                        else
                        {
                            Log.WarningOnce($"[AWA] Expert Mode active but no rules for {workType.defName}. Using priority 0.", workType.defName.GetHashCode() ^ 77623);
                            priorityToAssign = DefaultPriority;
                        }
                        break;
                        
                    case AutomatedWork_SaveData.AssignmentMode.Hybrid:
                        priorityToAssign = ComputePrimaryPriority(i, primaryCount, workSetting, saveData); // Default to (banded) Simple Mode target

                        if (expertRulesExist)
                        {
                            SkillDef relevantSkill = (workType.relevantSkills != null && workType.relevantSkills.Count > 0)
                                ? workType.relevantSkills[0] : null;
                            
                            int skillLevel;
                            
                            if (relevantSkill == null)
                            {
                                relevantSkill = SkillDefOf.Social;
                                skillLevel = pawnToAssign.skills.GetSkill(relevantSkill)?.Level ?? 0;
                            }
                            else
                            {
                                skillLevel = pawnToAssign.skills.GetSkill(relevantSkill)?.Level ?? 0;
                            }
                            
                            SkillPriorityRule matchingRule = expertManager.workTypeRules[workType]
                                .FirstOrDefault(rule => skillLevel >= rule.MinSkill && skillLevel <= rule.MaxSkill);
                            
                            // If a rule matches, override the Simple priority
                            if (matchingRule != null)
                            {
                                priorityToAssign = matchingRule.Priority;
                            }
                        }
                        break;
                }

                priorityToAssign = HeuristicAdjustments.ApplyShift(priorityToAssign, contextShift);

                // Emergency Priority Override (Doctor/Firefighter)
                if (saveData.forceEmergencyPriorities && 
                    (workType == WorkTypeDefOf.Doctor || workType == WorkTypeDefOf.Firefighter))
                {
                    priorityToAssign = 1;
                }
                
                pawnToAssign?.workSettings?.SetPriority(workType, priorityToAssign);
                if (pawnToAssign != null) assignedPawns.Add(pawnToAssign);
            }
            
            // 5. Apply Fallback Priority to unassigned pawns.
            // suitabilityList is already sorted best -> worst, so the backups list keeps that order.
            List<Pawn> backups = new List<Pawn>();
            foreach (var suitability in suitabilityList)
            {
                if (suitability.pawn != null && !assignedPawns.Contains(suitability.pawn))
                {
                    backups.Add(suitability.pawn);
                }
            }

            // When Gradual Backup Scaling is on (and a real backup priority is set), spread the
            // unselected pawns across the band [fallbackPriority .. backupBandBottom] by rank
            // instead of dropping them all onto the same flat number. With the toggle off, or
            // with fallbackPriority == 0, behaviour is identical to before (flat / disable work).
            bool useBand = saveData.gradualBackupScaling
                           && fallbackPriority >= 1
                           && backupBandBottom > fallbackPriority;

            for (int b = 0; b < backups.Count; b++)
            {
                int priorityToAssign = useBand
                    ? PriorityForRank(b, backups.Count, fallbackPriority, backupBandBottom)
                    : fallbackPriority;
                priorityToAssign = HeuristicAdjustments.ApplyShift(priorityToAssign, contextShift);
                backups[b].workSettings?.SetPriority(workType, priorityToAssign);
            }
        }
    }
}