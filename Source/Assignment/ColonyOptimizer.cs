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
    /// Colony-wide automatic work optimizer (<see cref="AutomatedWork_SaveData.AssignmentMode.Optimized"/>).
    /// Scores every eligible pawn against every managed work type using live RimWorld stats
    /// (which aggregate skills, body parts/capacities, apparel, tools, traits, genes and hediffs)
    /// plus passion bonuses (including VSE), estimates live map demand per job, allocates primary
    /// roles by comparative advantage with per-pawn workload balancing, and protects pawns with
    /// unfinished work via <see cref="UnfinishedWorkGuard"/>.
    /// </summary>
    internal static class ColonyOptimizer
    {
        private enum JobCategory
        {
            EmergencyUniversal, // Firefighter, Patient, PatientBedRest, BasicWorker
            EmergencySelected,  // Doctor, Childcare
            Production,         // Cooking, Growing, Construction, Research, Crafting, etc.
            Maintenance         // Hauling, Cleaning
        }

        private struct JobDemand
        {
            public WorkTypeDef workType;
            public JobCategory category;
            public int requested;
            public int urgencyRank; // lower = allocated earlier
            public bool riskGated;  // avoid assigning low-skill backups when primaries exist
            public bool hasLiveDemand;
        }

        private static readonly Dictionary<int, long> lastCommittedSignature = new Dictionary<int, long>();

        /// <summary>Clears cached reactive demand signatures on save load / new game.</summary>
        internal static void ResetReactiveState()
        {
            lastCommittedSignature.Clear();
        }

        /// <summary>
        /// Cheap periodic check (called every 2 in-game hours in Optimized mode): returns true when
        /// colony demand buckets changed meaningfully (new bills, haul backlog, filth, prisoners,
        /// colonists, injuries, designations) or when a deferred active-job hold just finished.
        /// </summary>
        internal static bool HasSignificantDemandChange(Map map, AutomatedWork_SaveData saveData)
        {
            if (map == null || saveData == null) return false;
            if (UnfinishedWorkGuard.HasReleasedActiveJobHold(map)) return true;

            List<WorkTypeDef> workTypes = DefDatabase<WorkTypeDef>.AllDefsListForReading
                .Where(WorkAssigner.IsManagedWorkType)
                .ToList();
            MapSignals signals = MapSignals.Capture(map, workTypes);
            int eligibleCount = WorkAssigner.GetEligibleColonistCount(saveData);
            long sig = signals.ComputeSignature(eligibleCount);

            if (!lastCommittedSignature.TryGetValue(map.uniqueID, out long prev))
            {
                lastCommittedSignature[map.uniqueID] = sig;
                return false;
            }
            return sig != prev;
        }

        /// <summary>
        /// Computes a full colony plan across all managed work types.
        /// Used both by <see cref="WorkAssigner.AssignAllWorkTypes"/> (<paramref name="commitUnfinishedLocks"/> = true)
        /// and by <see cref="Dialog_AWASettings"/> preview (<paramref name="commitUnfinishedLocks"/> = false).
        /// </summary>
        internal static Dictionary<WorkTypeDef, WorkAssigner.WorkTypePlan> PlanAllWorkTypes(
            List<WorkTypeDef> workTypes,
            AutomatedWork_SaveData saveData,
            HeuristicAdjustments heuristics,
            bool commitUnfinishedLocks)
        {
            var plans = new Dictionary<WorkTypeDef, WorkAssigner.WorkTypePlan>();
            if (workTypes == null || saveData == null) return plans;

            Map map = Find.CurrentMap;
            int maxPriority = WorkSettingValues.MaxPriority;
            int secondaryPrimaryPrio = Mathf.Clamp(1 + (maxPriority - 1) / 4, 2, maxPriority); // P2 on 1-4, P3 on 1-9
            int tier2Prio = LfsWork.Remap(2, LfsWork.VanillaMax, maxPriority);                  // P2 on 1-4, P4 on 1-9
            int backupTop = LfsWork.Remap(3, LfsWork.VanillaMax, maxPriority);                  // P3 on 1-4, P6 on 1-9
            int maintTop = maxPriority <= LfsWork.VanillaMax ? maxPriority : Mathf.Max(backupTop + 1, maxPriority - 2); // P4 on 1-4, P7 on 1-9

            // 1. Collect managed (non-excluded) work types and their eligible pawns
            var activeJobs = new List<WorkTypeDef>();
            var eligibleByJob = new Dictionary<WorkTypeDef, List<Pawn>>();
            var capableByJob = new Dictionary<WorkTypeDef, List<Pawn>>();
            var pinnedByJob = new Dictionary<WorkTypeDef, Dictionary<string, int>>();

            int maxEligibleCount = 0;
            for (int i = 0; i < workTypes.Count; i++)
            {
                WorkTypeDef wt = workTypes[i];
                if (wt == null) continue;
                if (saveData.excludedWorkTypeDefNames != null && saveData.excludedWorkTypeDefNames.Contains(wt.defName))
                {
                    continue;
                }

                activeJobs.Add(wt);
                List<Pawn> eligible = WorkAssigner.GetEligibleColonistsForJob(saveData, wt);
                eligibleByJob[wt] = eligible;
                if (eligible.Count > maxEligibleCount) maxEligibleCount = eligible.Count;

                var capable = new List<Pawn>(eligible.Count);
                for (int p = 0; p < eligible.Count; p++)
                {
                    Pawn pawn = eligible[p];
                    if (pawn != null && !pawn.WorkTypeIsDisabled(wt)) capable.Add(pawn);
                }
                capableByJob[wt] = capable;
                pinnedByJob[wt] = heuristics?.GetPinnedPriorities(wt);
            }

            if (activeJobs.Count == 0) return plans;

            // 2. Snapshot live map signals once for all jobs
            MapSignals signals = MapSignals.Capture(map, activeJobs);
            if (commitUnfinishedLocks && map != null)
            {
                lastCommittedSignature[map.uniqueID] = signals.ComputeSignature(maxEligibleCount);
            }

            // 3. Build real effectiveness matrix score[pawn, job] and per-job/per-pawn maxima
            var scores = new Dictionary<WorkTypeDef, Dictionary<Pawn, float>>();
            var jobBest = new Dictionary<WorkTypeDef, float>();
            var pawnBestProduction = new Dictionary<Pawn, float>();

            for (int i = 0; i < activeJobs.Count; i++)
            {
                WorkTypeDef wt = activeJobs[i];
                var jobScores = new Dictionary<Pawn, float>();
                float best = 0f;
                List<Pawn> capable = capableByJob[wt];
                bool isProduction = ClassifyCategory(wt) == JobCategory.Production;

                for (int p = 0; p < capable.Count; p++)
                {
                    Pawn pawn = capable[p];
                    float s = CalculateEffectiveScore(pawn, wt, saveData);
                    jobScores[pawn] = s;
                    if (s > best) best = s;
                    if (isProduction)
                    {
                        if (!pawnBestProduction.TryGetValue(pawn, out float cur) || s > cur)
                        {
                            pawnBestProduction[pawn] = s;
                        }
                    }
                }
                scores[wt] = jobScores;
                jobBest[wt] = best > 0.01f ? best : 1f;
            }

            // 4. Estimate live demand for every active work type
            var demands = new Dictionary<WorkTypeDef, JobDemand>();
            for (int i = 0; i < activeJobs.Count; i++)
            {
                WorkTypeDef wt = activeJobs[i];
                int eligibleCount = eligibleByJob[wt].Count;
                demands[wt] = EstimateDemand(wt, signals, eligibleCount, capableByJob[wt].Count);
            }

            // 5. Track how many primary roles each pawn has been assigned (for workload balancing)
            var assignedPrimaries = new Dictionary<Pawn, int>();
            var selectedByJob = new Dictionary<WorkTypeDef, List<Pawn>>();
            foreach (WorkTypeDef wt in activeJobs)
            {
                selectedByJob[wt] = new List<Pawn>();
            }

            // Count already-pinned high-priority pawns toward each job's demand
            var remainingDemand = new Dictionary<WorkTypeDef, int>();
            foreach (WorkTypeDef wt in activeJobs)
            {
                int req = demands[wt].requested;
                Dictionary<string, int> pinned = pinnedByJob[wt];
                if (pinned != null)
                {
                    foreach (Pawn pawn in capableByJob[wt])
                    {
                        if (pinned.TryGetValue(pawn.ThingID, out int pp) && pp > 0 && pp <= secondaryPrimaryPrio)
                        {
                            req--;
                            if (demands[wt].category == JobCategory.Production || demands[wt].category == JobCategory.Maintenance)
                            {
                                assignedPrimaries[pawn] = (assignedPrimaries.TryGetValue(pawn, out int c) ? c : 0) + 1;
                            }
                        }
                    }
                }
                remainingDemand[wt] = Mathf.Max(0, req);
            }

            // 6. Allocate EmergencySelected (Doctor, Childcare) first, then Production, then Maintenance
            // Scarcity-first + round-robin passes so every urgent job gets its #1 specialist before any job gets #2.
            List<WorkTypeDef> allocatableJobs = activeJobs
                .Where(wt => demands[wt].category != JobCategory.EmergencyUniversal && remainingDemand[wt] > 0)
                .OrderBy(wt => demands[wt].urgencyRank)
                .ThenBy(wt => capableByJob[wt].Count)
                .ToList();

            int maxPass = allocatableJobs.Count > 0 ? allocatableJobs.Max(wt => remainingDemand[wt]) : 0;
            int softPrimaryCap = maxEligibleCount <= 4 ? 3 : (maxEligibleCount <= 8 ? 2 : 2);

            for (int pass = 0; pass < maxPass; pass++)
            {
                for (int j = 0; j < allocatableJobs.Count; j++)
                {
                    WorkTypeDef wt = allocatableJobs[j];
                    if (remainingDemand[wt] <= 0) continue;

                    JobDemand jd = demands[wt];
                    List<Pawn> capable = capableByJob[wt];
                    Dictionary<string, int> pinned = pinnedByJob[wt];
                    List<Pawn> alreadySelected = selectedByJob[wt];
                    Dictionary<Pawn, float> jobScores = scores[wt];
                    float bestForJob = jobBest[wt];

                    Pawn bestPawn = null;
                    float bestMetric = float.NegativeInfinity;

                    for (int p = 0; p < capable.Count; p++)
                    {
                        Pawn pawn = capable[p];
                        if (alreadySelected.Contains(pawn)) continue;
                        if (pinned != null && pinned.ContainsKey(pawn.ThingID)) continue;

                        float raw = jobScores[pawn];
                        if (raw <= 0f) continue;

                        // Extra primary slots (#2, #3...) only take pawns who clear the per-job risk/efficiency
                        // bar — otherwise leave the slot unfilled so those hands aren't wasted botching crops/ore/walls.
                        bool isExtraSlot = alreadySelected.Count > 0;
                        if (isExtraSlot && jd.category != JobCategory.Maintenance && !IsSafeForExtraRole(pawn, wt))
                        {
                            continue;
                        }

                        int load = assignedPrimaries.TryGetValue(pawn, out int l) ? l : 0;
                        float metric;

                        if (jd.category == JobCategory.EmergencySelected)
                        {
                            // For Doctor/Childcare: raw competence dominates, mild load damping
                            metric = raw / (1f + 0.15f * load);
                        }
                        else if (jd.category == JobCategory.Maintenance)
                        {
                            // For dedicated Hauling/Cleaning: prefer fast pawns who are NOT overloaded with skilled jobs
                            float specStrength = pawnBestProduction.TryGetValue(pawn, out float pb) ? pb : 1f;
                            float freeFactor = 1f / (1f + 0.9f * load + 0.04f * specStrength);
                            metric = (raw / bestForJob) * freeFactor;
                        }
                        else
                        {
                            // Production: comparative advantage (how good for this job + how well it matches pawn's best skill)
                            float bestForPawn = pawnBestProduction.TryGetValue(pawn, out float pb) && pb > 0.01f ? pb : raw;
                            float advantage = (raw / bestForJob) * 0.65f + (raw / bestForPawn) * 0.35f;
                            float loadPenalty = 1f + 0.65f * load;
                            if (load >= softPrimaryCap) loadPenalty *= 1.6f;
                            metric = advantage / loadPenalty;
                        }

                        if (metric > bestMetric)
                        {
                            bestMetric = metric;
                            bestPawn = pawn;
                        }
                    }

                    if (bestPawn != null)
                    {
                        alreadySelected.Add(bestPawn);
                        remainingDemand[wt]--;
                        if (jd.category == JobCategory.Production || jd.category == JobCategory.Maintenance)
                        {
                            assignedPrimaries[bestPawn] = (assignedPrimaries.TryGetValue(bestPawn, out int c) ? c : 0) + 1;
                        }
                    }
                    else
                    {
                        remainingDemand[wt] = 0;
                    }
                }
            }

            // 7. Build per-job WorkTypePlan with priorities, heuristics, and UnfinishedWorkGuard protection
            var pawnPrimaryOrdinal = new Dictionary<Pawn, int>();

            for (int i = 0; i < activeJobs.Count; i++)
            {
                WorkTypeDef wt = activeJobs[i];
                JobDemand jd = demands[wt];
                List<Pawn> eligible = eligibleByJob[wt];
                Dictionary<string, int> pinned = pinnedByJob[wt];
                Dictionary<Pawn, float> jobScores = scores[wt];
                int contextShift = heuristics?.GetPriorityShift(wt) ?? 0;

                var plan = new WorkAssigner.WorkTypePlan
                {
                    requested = jd.requested,
                    capable = capableByJob[wt].Count
                };

                // Incapable pawns always get 0
                for (int p = 0; p < eligible.Count; p++)
                {
                    Pawn pawn = eligible[p];
                    if (pawn != null && pawn.WorkTypeIsDisabled(wt))
                    {
                        plan.entries.Add(new WorkAssigner.PlannedPriority(pawn, 0, WorkAssigner.PlanKind.Incapable));
                    }
                }

                // Pinned pawns (heuristics manual memory)
                var handled = new HashSet<Pawn>();
                if (pinned != null)
                {
                    List<Pawn> sortedCapable = capableByJob[wt].OrderByDescending(p => jobScores[p]).ToList();
                    for (int p = 0; p < sortedCapable.Count; p++)
                    {
                        Pawn pawn = sortedCapable[p];
                        if (pinned.TryGetValue(pawn.ThingID, out int pinnedPrio))
                        {
                            plan.entries.Add(new WorkAssigner.PlannedPriority(pawn, pinnedPrio, WorkAssigner.PlanKind.Pinned));
                            handled.Add(pawn);
                            if (pinnedPrio > 0 && pinnedPrio <= secondaryPrimaryPrio) plan.assigned++;
                        }
                    }
                }

                if (jd.category == JobCategory.EmergencyUniversal)
                {
                    int universalPrio = UniversalPriority(wt, maxPriority, saveData);
                    universalPrio = HeuristicAdjustments.ApplyShift(universalPrio, contextShift);
                    if (saveData.forceEmergencyPriorities && wt == WorkTypeDefOf.Firefighter)
                    {
                        universalPrio = 1;
                    }

                    List<Pawn> sortedCapable = capableByJob[wt].OrderByDescending(p => jobScores[p]).ToList();
                    for (int p = 0; p < sortedCapable.Count; p++)
                    {
                        Pawn pawn = sortedCapable[p];
                        if (handled.Contains(pawn)) continue;
                        plan.entries.Add(new WorkAssigner.PlannedPriority(pawn, universalPrio, WorkAssigner.PlanKind.Selected));
                        plan.assigned++;
                    }

                    plans[wt] = plan;
                    continue;
                }

                // Selected primaries (ordered best -> worst by effective score)
                List<Pawn> selected = selectedByJob[wt].OrderByDescending(p => jobScores[p]).ToList();
                for (int s = 0; s < selected.Count; s++)
                {
                    Pawn pawn = selected[s];
                    if (handled.Contains(pawn)) continue;
                    handled.Add(pawn);

                    int prio;
                    if (jd.category == JobCategory.EmergencySelected)
                    {
                        prio = 1;
                    }
                    else if (!jd.hasLiveDemand)
                    {
                        // Core job kept ready before zones/benches/orders exist: P2 (or P4 on LFS)
                        int ordinal = pawnPrimaryOrdinal.TryGetValue(pawn, out int o) ? o : 0;
                        pawnPrimaryOrdinal[pawn] = ordinal + 1;
                        prio = ordinal == 0 ? tier2Prio : Mathf.Min(maxPriority, tier2Prio + (maxPriority > LfsWork.VanillaMax ? 1 : 0));
                    }
                    else
                    {
                        int ordinal = pawnPrimaryOrdinal.TryGetValue(pawn, out int o) ? o : 0;
                        pawnPrimaryOrdinal[pawn] = ordinal + 1;
                        prio = ordinal == 0 ? 1 : secondaryPrimaryPrio;
                    }

                    prio = HeuristicAdjustments.ApplyShift(prio, contextShift);
                    if (saveData.forceEmergencyPriorities && wt == WorkTypeDefOf.Doctor)
                    {
                        prio = 1;
                    }

                    // Protect unfinished work if this would still be a demotion relative to current priority
                    if (UnfinishedWorkGuard.ShouldHoldCurrentPriority(map, pawn, wt, prio, commitUnfinishedLocks, out int heldPrio))
                    {
                        plan.entries.Add(new WorkAssigner.PlannedPriority(pawn, heldPrio, WorkAssigner.PlanKind.Finishing));
                    }
                    else
                    {
                        plan.entries.Add(new WorkAssigner.PlannedPriority(pawn, prio, WorkAssigner.PlanKind.Selected));
                    }
                    plan.assigned++;
                }

                // Backups (remaining capable pawns, sorted best -> worst)
                List<Pawn> backups = capableByJob[wt]
                    .Where(p => !handled.Contains(p))
                    .OrderByDescending(p => jobScores[p])
                    .ToList();

                bool hasPrimary = selected.Count > 0 || plan.assigned > 0;
                bool hasBetterAlternative = hasPrimary || backups.Count > 1;
                for (int b = 0; b < backups.Count; b++)
                {
                    Pawn pawn = backups[b];
                    int targetPrio = ComputeBackupPriority(wt, jd, pawn, b, backups.Count, hasPrimary, hasBetterAlternative, backupTop, maintTop, maxPriority);
                    if (targetPrio > 0)
                    {
                        targetPrio = HeuristicAdjustments.ApplyShift(targetPrio, contextShift);
                    }

                    if (UnfinishedWorkGuard.ShouldHoldCurrentPriority(map, pawn, wt, targetPrio, commitUnfinishedLocks, out int heldPrio))
                    {
                        plan.entries.Add(new WorkAssigner.PlannedPriority(pawn, heldPrio, WorkAssigner.PlanKind.Finishing));
                    }
                    else
                    {
                        plan.entries.Add(new WorkAssigner.PlannedPriority(pawn, targetPrio, WorkAssigner.PlanKind.Backup));
                    }
                }

                plans[wt] = plan;
            }

            return plans;
        }

        private static int ComputeBackupPriority(
            WorkTypeDef wt,
            JobDemand jd,
            Pawn pawn,
            int backupRank,
            int backupCount,
            bool hasPrimary,
            bool hasBetterAlternative,
            int backupTop,
            int maintTop,
            int maxPriority)
        {
            // Maintenance (Hauling / Cleaning): everyone capable helps in the bottom band when idle,
            // stepping up to backupTop (P3) when there is moderate live hauling/cleaning backlog.
            if (jd.category == JobCategory.Maintenance)
            {
                int top = jd.hasLiveDemand && backupRank == 0 ? backupTop : maintTop;
                return WorkAssigner.PriorityForRank(backupRank, backupCount, top, maxPriority);
            }

            SkillDef primarySkill = wt.relevantSkills != null && wt.relevantSkills.Count > 0 ? wt.relevantSkills[0] : null;
            SkillRecord rec = primarySkill != null ? pawn.skills?.GetSkill(primarySkill) : null;
            bool safeForJob = IsSafeForExtraRole(pawn, wt);
            bool isCompetentOrPassionate = safeForJob && (rec == null || rec.Level >= 5 || rec.passion != Passion.None);

            // Risk/efficiency gate across all skilled jobs: never put botch-prone or painfully slow pawns
            // onto secondary/backup slots when a better colonist already covers the job.
            if (!safeForJob && (hasPrimary || backupRank > 0 || hasBetterAlternative))
            {
                return 0;
            }

            // Situational jobs with no live demand (e.g. 0 prisoners, 0 babies, no fishing zone, no bills):
            // keep only the single best competent/passionate specialist ready at P3 (tier3), and leave everyone else off (0).
            if (!jd.hasLiveDemand)
            {
                if (!hasPrimary && backupRank == 0 && isCompetentOrPassionate)
                {
                    return backupTop;
                }
                return 0;
            }

            int maxBackups = Mathf.Max(2, backupCount / 2);
            if (jd.riskGated && backupRank >= maxBackups) return 0;

            return WorkAssigner.PriorityForRank(backupRank, Math.Min(backupCount, maxBackups), backupTop, maxPriority);
        }

        // ================================================================
        // Effectiveness scoring (skills + passions + real RimWorld stats)
        // ================================================================

        /// <summary>
        /// Evaluates how effective <paramref name="pawn"/> actually is at <paramref name="workType"/>,
        /// combining skill level, passion (including VSE), and live RimWorld stats (body parts,
        /// capacities, apparel, tools, traits, genes, hediffs).
        /// </summary>
        internal static float CalculateEffectiveScore(Pawn pawn, WorkTypeDef workType, AutomatedWork_SaveData saveData)
        {
            if (pawn == null || pawn.skills == null || pawn.WorkTypeIsDisabled(workType)) return -1f;

            try
            {
                WorkSettingValues workSetting = saveData?.GetWorkSetting(workType.defName);
                float passionWeight = (saveData != null && saveData.useMasterPassion)
                    ? saveData.masterPassionWeight
                    : (workSetting?.passionWeight ?? 1f);

                float baseScore;
                if (workType.relevantSkills != null && workType.relevantSkills.Count > 0)
                {
                    // Primary skill carries 75% weight when multiple skills exist (e.g. Hunting: Shooting + Animals)
                    float weightedLevel = 0f;
                    float totalWeight = 0f;
                    float bestPassionBonus = 0f;

                    for (int i = 0; i < workType.relevantSkills.Count; i++)
                    {
                        SkillDef sDef = workType.relevantSkills[i];
                        SkillRecord rec = pawn.skills.GetSkill(sDef);
                        if (rec == null) continue;

                        float w = i == 0 ? 0.75f : 0.25f / Math.Max(1, workType.relevantSkills.Count - 1);
                        weightedLevel += rec.Level * w;
                        totalWeight += w;

                        float pb = WorkAssigner.GetPassionBonus(pawn, rec);
                        if (i == 0 || pb > bestPassionBonus) bestPassionBonus = i == 0 ? pb : Mathf.Max(bestPassionBonus, pb * 0.5f);
                    }

                    float skillLevel = totalWeight > 0f ? weightedLevel / totalWeight : 1f;
                    baseScore = skillLevel + 2f + bestPassionBonus * passionWeight;
                }
                else
                {
                    baseScore = 10f;
                }

                float statFactor = Mathf.Clamp(GetWorkStatFactor(pawn, workType), 0.15f, 4.0f);
                float score = baseScore * statFactor;
                score += (pawn.thingIDNumber % 1000) * 0.00001f;
                return score;
            }
            catch (Exception ex)
            {
                Log.ErrorOnce($"[AutoWork] ColonyOptimizer score failed for {pawn?.ThingID},{workType?.defName}: {ex.Message}",
                    (pawn?.thingIDNumber ?? 0) ^ (workType?.defName?.GetHashCode() ?? 0) ^ 51829);
                return WorkAssigner.CalculateSuitability(pawn, workType, saveData);
            }
        }

        private static StatDef cookSpeedStat;
        private static StatDef butcherEfficiencyStat;
        private static bool extraStatsResolved;

        private static void EnsureExtraStats()
        {
            if (extraStatsResolved) return;
            extraStatsResolved = true;
            cookSpeedStat = DefDatabase<StatDef>.GetNamedSilentFail("CookSpeed");
            butcherEfficiencyStat = DefDatabase<StatDef>.GetNamedSilentFail("ButcheryFleshEfficiency");
        }

        private static float GetWorkStatFactor(Pawn pawn, WorkTypeDef workType)
        {
            EnsureExtraStats();
            string def = workType.defName;
            float globalWork = SafeStat(pawn, StatDefOf.WorkSpeedGlobal, 1f);

            switch (def)
            {
                case "Doctor":
                {
                    float tendSpeed = SafeStat(pawn, StatDefOf.MedicalTendSpeed, 1f);
                    float tendQual = SafeStat(pawn, StatDefOf.MedicalTendQuality, 1f);
                    float surg = SafeStat(pawn, StatDefOf.MedicalSurgerySuccessChance, 1f);
                    return Mathf.Pow(Mathf.Max(0.05f, tendSpeed * tendQual * surg), 0.5f);
                }
                case "Warden":
                {
                    float social = SafeStat(pawn, StatDefOf.SocialImpact, 1f);
                    float neg = SafeStat(pawn, StatDefOf.NegotiationAbility, 1f);
                    return Mathf.Sqrt(Mathf.Max(0.05f, social * neg));
                }
                case "Handling":
                {
                    float gatherSpeed = SafeStat(pawn, StatDefOf.AnimalGatherSpeed, 1f);
                    float gatherYield = SafeStat(pawn, StatDefOf.AnimalGatherYield, 1f);
                    float tame = SafeStat(pawn, StatDefOf.TameAnimalChance, 0.5f) / 0.5f;
                    float train = SafeStat(pawn, StatDefOf.TrainAnimalChance, 0.5f) / 0.5f;
                    return Mathf.Pow(Mathf.Max(0.05f, gatherSpeed * gatherYield * tame * train), 0.35f);
                }
                case "Cooking":
                {
                    float speed = SafeStat(pawn, cookSpeedStat, globalWork);
                    float butcher = SafeStat(pawn, butcherEfficiencyStat, 1f);
                    float poison = SafeStat(pawn, StatDefOf.FoodPoisonChance, 0.02f);
                    float safety = 1f / (1f + Mathf.Max(0f, poison) * 15f);
                    return Mathf.Pow(Mathf.Max(0.05f, speed * butcher), 0.6f) * safety;
                }
                case "Hunting":
                {
                    float acc = SafeStat(pawn, StatDefOf.ShootingAccuracyPawn, 0.8f);
                    float stealth = SafeStat(pawn, StatDefOf.HuntingStealth, 1f);
                    float move = SafeStat(pawn, StatDefOf.MoveSpeed, 4.6f) / 4.6f;
                    float weaponBonus = pawn.equipment?.Primary?.def?.IsRangedWeapon == true ? 1.25f : 0.7f;
                    return Mathf.Pow(Mathf.Max(0.05f, acc * stealth * move), 0.6f) * weaponBonus;
                }
                case "Construction":
                {
                    float speed = SafeStat(pawn, StatDefOf.ConstructionSpeed, 1f);
                    float success = SafeStat(pawn, StatDefOf.ConstructSuccessChance, 1f);
                    return Mathf.Pow(Mathf.Max(0.05f, speed * success), 0.7f);
                }
                case "Growing":
                case "PlantCutting":
                {
                    float speed = SafeStat(pawn, StatDefOf.PlantWorkSpeed, 1f);
                    float yield = SafeStat(pawn, StatDefOf.PlantHarvestYield, 1f);
                    return Mathf.Pow(Mathf.Max(0.05f, speed * yield), 0.7f);
                }
                case "Mining":
                {
                    float speed = SafeStat(pawn, StatDefOf.MiningSpeed, 1f);
                    float yield = SafeStat(pawn, StatDefOf.MiningYield, 1f);
                    return Mathf.Pow(Mathf.Max(0.05f, speed * yield), 0.7f);
                }
                case "Smithing":
                case "Tailoring":
                case "Crafting":
                case "Art":
                {
                    float labor = SafeStat(pawn, StatDefOf.GeneralLaborSpeed, 1f);
                    // Damped so speed bionics boost a good crafter without overriding item-quality skill
                    return Mathf.Pow(Mathf.Max(0.05f, labor * globalWork), 0.55f);
                }
                case "Research":
                {
                    float speed = SafeStat(pawn, StatDefOf.ResearchSpeed, 1f);
                    return Mathf.Pow(Mathf.Max(0.05f, speed), 0.8f);
                }
                case "Hauling":
                {
                    float move = SafeStat(pawn, StatDefOf.MoveSpeed, 4.6f) / 4.6f;
                    float carry = SafeStat(pawn, StatDefOf.CarryingCapacity, 75f) / 75f;
                    return Mathf.Max(0.15f, move * carry);
                }
                case "Cleaning":
                case "Firefighter":
                case "BasicWorker":
                case "Patient":
                case "PatientBedRest":
                {
                    float move = SafeStat(pawn, StatDefOf.MoveSpeed, 4.6f) / 4.6f;
                    return Mathf.Max(0.15f, move * Mathf.Pow(Mathf.Max(0.1f, globalWork), 0.5f));
                }
                default:
                {
                    // Modded or DLC work types: Global work speed still reflects bionics, apparel, tools & traits
                    return Mathf.Pow(Mathf.Max(0.1f, globalWork), 0.7f);
                }
            }
        }

        /// <summary>
        /// Evaluates whether <paramref name="pawn"/> meets the real stat/yield/safety threshold
        /// to take an additional primary slot (#2, #3...) or backup slot for <paramref name="workType"/>
        /// without causing botched work, crop/ore loss, food poisoning, or wasted colonist hours.
        /// Passionate pawns get a slightly relaxed bar so they can still train when reasonably safe.
        /// </summary>
        private static bool IsSafeForExtraRole(Pawn pawn, WorkTypeDef workType)
        {
            if (pawn == null || workType == null) return false;
            EnsureExtraStats();

            SkillDef primarySkill = workType.relevantSkills != null && workType.relevantSkills.Count > 0 ? workType.relevantSkills[0] : null;
            SkillRecord rec = primarySkill != null ? pawn.skills?.GetSkill(primarySkill) : null;
            int level = rec?.Level ?? 0;
            bool hasPassion = rec != null && WorkAssigner.GetPassionBonus(pawn, rec) > 0f;

            switch (workType.defName)
            {
                case "Growing":
                case "PlantCutting":
                {
                    float yield = SafeStat(pawn, StatDefOf.PlantHarvestYield, 1f);
                    float speed = SafeStat(pawn, StatDefOf.PlantWorkSpeed, 1f);
                    return hasPassion ? (yield >= 0.70f && speed >= 0.55f) : (yield >= 0.80f && speed >= 0.65f);
                }
                case "Mining":
                {
                    float yield = SafeStat(pawn, StatDefOf.MiningYield, 1f);
                    float speed = SafeStat(pawn, StatDefOf.MiningSpeed, 1f);
                    return hasPassion ? (yield >= 0.70f && speed >= 0.55f) : (yield >= 0.80f && speed >= 0.65f);
                }
                case "Construction":
                {
                    float success = SafeStat(pawn, StatDefOf.ConstructSuccessChance, 1f);
                    float speed = SafeStat(pawn, StatDefOf.ConstructionSpeed, 1f);
                    return hasPassion ? (success >= 0.75f && speed >= 0.55f) : (success >= 0.85f && speed >= 0.65f);
                }
                case "Cooking":
                {
                    float poison = SafeStat(pawn, StatDefOf.FoodPoisonChance, 0.02f);
                    return hasPassion ? (poison <= 0.045f && level >= 3) : (poison <= 0.03f && level >= 4);
                }
                case "Doctor":
                {
                    float qual = SafeStat(pawn, StatDefOf.MedicalTendQuality, 1f);
                    return hasPassion ? (qual >= 0.45f && level >= 3) : (qual >= 0.60f && level >= 5);
                }
                case "Handling":
                {
                    float yield = SafeStat(pawn, StatDefOf.AnimalGatherYield, 1f);
                    return hasPassion ? (yield >= 0.70f && level >= 2) : (yield >= 0.80f && level >= 4);
                }
                case "Smithing":
                case "Tailoring":
                case "Crafting":
                case "Art":
                {
                    float labor = SafeStat(pawn, StatDefOf.GeneralLaborSpeed, 1f);
                    return hasPassion ? (level >= 3 && labor >= 0.55f) : (level >= 5 && labor >= 0.65f);
                }
                case "Hunting":
                {
                    float acc = SafeStat(pawn, StatDefOf.ShootingAccuracyPawn, 0.8f);
                    return hasPassion ? (level >= 3 && acc >= 0.55f) : (level >= 5 && acc >= 0.70f);
                }
                case "Hauling":
                case "Cleaning":
                case "Firefighter":
                case "BasicWorker":
                case "Patient":
                case "PatientBedRest":
                    return true;
                default:
                {
                    if (primarySkill == null) return true;
                    float globalWork = SafeStat(pawn, StatDefOf.WorkSpeedGlobal, 1f);
                    return hasPassion ? (level >= 2 && globalWork >= 0.55f) : (level >= 4 && globalWork >= 0.65f);
                }
            }
        }

        private static float SafeStat(Pawn pawn, StatDef stat, float fallback)
        {
            if (pawn == null || stat == null) return fallback;
            try
            {
                float val = pawn.GetStatValue(stat);
                return float.IsNaN(val) || float.IsInfinity(val) ? fallback : val;
            }
            catch
            {
                return fallback;
            }
        }

        // ================================================================
        // Live map demand estimation
        // ================================================================

        private class MapSignals
        {
            public int mouths;
            public int injuredOrSick;
            public int prisoners;
            public int animals;
            public int babies;
            public int growCells;
            public int researchBenches;
            public bool hasResearchProject;
            public int blueprintsAndFrames;
            public int mineDesignations;
            public int cutDesignations;
            public int huntDesignations;
            public int fishingZones;
            public int darkStudyTargets;
            public int haulableItems;
            public int homeFilth;
            public Dictionary<WorkTypeDef, int> activeBillTables = new Dictionary<WorkTypeDef, int>();

            /// <summary>
            /// Coarse bucketed hash of colony demand so small fluctuations (e.g. 14 vs 15 items)
            /// do not trigger priority thrashing, while real transitions (0 -> 1 prisoners, 0 -> 12
            /// haulables, new active bills, colonist count change) trigger a clean reactive refresh.
            /// </summary>
            public long ComputeSignature(int eligibleColonists)
            {
                int activeBillsSum = 0;
                foreach (int count in activeBillTables.Values) activeBillsSum += Math.Min(count, 4);

                long h = 17L;
                h = h * 31 + eligibleColonists;
                h = h * 31 + Bucket(injuredOrSick, 1, 3);
                h = h * 31 + Bucket(prisoners, 1, 5);
                h = h * 31 + Bucket(babies, 1, 3);
                h = h * 31 + Bucket(animals, 1, 11);
                h = h * 31 + Bucket(growCells, 1, 91, 181);
                h = h * 31 + Bucket(blueprintsAndFrames, 1, 13, 25);
                h = h * 31 + Bucket(mineDesignations, 1, 16);
                h = h * 31 + Bucket(cutDesignations, 1, 16);
                h = h * 31 + Bucket(huntDesignations, 1, 5);
                h = h * 31 + (hasResearchProject ? Math.Min(researchBenches, 4) : 0);
                h = h * 31 + Bucket(haulableItems, 4, 12, 25);
                h = h * 31 + Bucket(homeFilth, 6, 15, 30);
                h = h * 31 + activeBillsSum;
                h = h * 31 + (fishingZones > 0 ? 1 : 0);
                h = h * 31 + (darkStudyTargets > 0 ? 1 : 0);
                return h;
            }

            private static int Bucket(int value, int t1, int t2)
            {
                if (value < t1) return 0;
                if (value < t2) return 1;
                return 2;
            }

            private static int Bucket(int value, int t1, int t2, int t3)
            {
                if (value < t1) return 0;
                if (value < t2) return 1;
                if (value < t3) return 2;
                return 3;
            }

            public static MapSignals Capture(Map map, List<WorkTypeDef> workTypes)
            {
                var s = new MapSignals();
                if (map == null) return s;

                try
                {
                    s.mouths = map.mapPawns?.FreeColonistsAndPrisonersSpawnedCount ?? 0;
                    s.prisoners = map.mapPawns?.PrisonersOfColonyCount ?? 0;
                    s.animals = map.mapPawns?.SpawnedColonyAnimals?.Count ?? 0;

                    List<Pawn> colonists = map.mapPawns?.FreeColonists;
                    if (colonists != null)
                    {
                        for (int i = 0; i < colonists.Count; i++)
                        {
                            Pawn p = colonists[i];
                            if (p == null) continue;
                            if (p.DevelopmentalStage.Baby()) s.babies++;
                            if (p.health != null && p.health.HasHediffsNeedingTend()) s.injuredOrSick++;
                        }
                    }

                    // Growing zones, fishing zones + plant growers
                    if (map.zoneManager?.AllZones != null)
                    {
                        for (int i = 0; i < map.zoneManager.AllZones.Count; i++)
                        {
                            Zone z = map.zoneManager.AllZones[i];
                            if (z is Zone_Growing zg)
                            {
                                s.growCells += zg.Cells.Count;
                            }
                            else if (z != null && z.GetType().Name.IndexOf("Fishing", StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                s.fishingZones++;
                            }
                        }
                    }
                    if (map.listerBuildings != null)
                    {
                        foreach (Building_PlantGrower grower in map.listerBuildings.AllBuildingsColonistOfClass<Building_PlantGrower>())
                        {
                            if (grower != null) s.growCells += grower.OccupiedRect().Area;
                        }
                        s.researchBenches = map.listerBuildings.AllBuildingsColonistOfClass<Building_ResearchBench>().Count();

                        // Detect Anomaly holding platforms / studyable dark structures without hard DLC references
                        List<Building> allBuildings = map.listerBuildings.allBuildingsColonist;
                        if (allBuildings != null)
                        {
                            for (int i = 0; i < allBuildings.Count; i++)
                            {
                                string dn = allBuildings[i]?.def?.defName;
                                if (dn != null && (dn.IndexOf("HoldingPlatform", StringComparison.OrdinalIgnoreCase) >= 0
                                    || dn.IndexOf("BioferriteHarvester", StringComparison.OrdinalIgnoreCase) >= 0))
                                {
                                    s.darkStudyTargets++;
                                }
                            }
                        }
                    }

                    s.hasResearchProject = Find.ResearchManager?.GetProject() != null;

                    if (map.listerThings != null)
                    {
                        s.blueprintsAndFrames =
                            (map.listerThings.ThingsInGroup(ThingRequestGroup.Blueprint)?.Count ?? 0)
                            + (map.listerThings.ThingsInGroup(ThingRequestGroup.BuildingFrame)?.Count ?? 0);
                    }

                    if (map.designationManager?.AllDesignations != null)
                    {
                        List<Designation> desigs = map.designationManager.AllDesignations;
                        for (int i = 0; i < desigs.Count; i++)
                        {
                            DesignationDef def = desigs[i]?.def;
                            if (def == DesignationDefOf.Mine) s.mineDesignations++;
                            else if (def == DesignationDefOf.CutPlant || def == DesignationDefOf.HarvestPlant) s.cutDesignations++;
                            else if (def == DesignationDefOf.Hunt) s.huntDesignations++;
                        }
                    }

                    // Unforbidden items waiting to be hauled (only counts if at least one storage group exists)
                    if (map.haulDestinationManager?.AllGroupsListInPriorityOrder != null
                        && map.haulDestinationManager.AllGroupsListInPriorityOrder.Count > 0
                        && map.listerHaulables != null)
                    {
                        var haulables = map.listerHaulables.ThingsPotentiallyNeedingHauling();
                        if (haulables != null)
                        {
                            foreach (Thing t in haulables)
                            {
                                if (t != null && !t.Destroyed && !t.IsForbidden(Faction.OfPlayer))
                                {
                                    s.haulableItems++;
                                }
                            }
                        }
                    }

                    // Filth inside the home area
                    s.homeFilth = map.listerFilthInHomeArea?.FilthInHomeArea?.Count ?? 0;

                    // Count work tables with at least one active bill per WorkTypeDef (supports modded tables too)
                    if (map.listerBuildings != null && workTypes != null)
                    {
                        var billGiverToWorkType = new Dictionary<ThingDef, WorkTypeDef>();
                        for (int i = 0; i < workTypes.Count; i++)
                        {
                            WorkTypeDef wt = workTypes[i];
                            if (wt?.workGiversByPriority == null) continue;
                            for (int g = 0; g < wt.workGiversByPriority.Count; g++)
                            {
                                WorkGiverDef wg = wt.workGiversByPriority[g];
                                if (wg?.fixedBillGiverDefs == null) continue;
                                for (int d = 0; d < wg.fixedBillGiverDefs.Count; d++)
                                {
                                    ThingDef td = wg.fixedBillGiverDefs[d];
                                    if (td != null && !billGiverToWorkType.ContainsKey(td))
                                    {
                                        billGiverToWorkType[td] = wt;
                                    }
                                }
                            }
                        }

                        foreach (Building_WorkTable table in map.listerBuildings.AllBuildingsColonistOfClass<Building_WorkTable>())
                        {
                            if (table?.BillStack == null || !billGiverToWorkType.TryGetValue(table.def, out WorkTypeDef wt)) continue;
                            bool hasActiveBill = false;
                            for (int b = 0; b < table.BillStack.Count; b++)
                            {
                                Bill bill = table.BillStack[b];
                                if (bill != null && !bill.suspended && bill.ShouldDoNow())
                                {
                                    hasActiveBill = true;
                                    break;
                                }
                            }
                            if (hasActiveBill)
                            {
                                s.activeBillTables[wt] = (s.activeBillTables.TryGetValue(wt, out int cur) ? cur : 0) + 1;
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    Log.ErrorOnce($"[AutoWork] ColonyOptimizer failed to capture map signals: {ex.Message}", 51830);
                }

                return s;
            }
        }

        private static JobCategory ClassifyCategory(WorkTypeDef wt)
        {
            switch (wt.defName)
            {
                case "Firefighter":
                case "Patient":
                case "PatientBedRest":
                case "BasicWorker":
                    return JobCategory.EmergencyUniversal;
                case "Doctor":
                case "Childcare":
                    return JobCategory.EmergencySelected;
                case "Hauling":
                case "Cleaning":
                    return JobCategory.Maintenance;
                default:
                    return JobCategory.Production;
            }
        }

        private static int UniversalPriority(WorkTypeDef wt, int maxPriority, AutomatedWork_SaveData saveData)
        {
            switch (wt.defName)
            {
                case "Firefighter":
                case "Patient":
                    return 1;
                case "PatientBedRest":
                case "BasicWorker":
                    return LfsWork.Remap(2, LfsWork.VanillaMax, maxPriority);
                default:
                    return 1;
            }
        }

        private static JobDemand EstimateDemand(WorkTypeDef wt, MapSignals s, int eligibleCount, int capableCount)
        {
            JobCategory category = ClassifyCategory(wt);
            var d = new JobDemand
            {
                workType = wt,
                category = category,
                requested = 0,
                urgencyRank = 50,
                riskGated = false,
                hasLiveDemand = true
            };

            if (eligibleCount <= 0 || capableCount <= 0)
            {
                d.hasLiveDemand = false;
                return d;
            }

            int activeTables = s.activeBillTables.TryGetValue(wt, out int t) ? t : 0;

            switch (wt.defName)
            {
                case "Firefighter":
                case "Patient":
                case "PatientBedRest":
                case "BasicWorker":
                    d.requested = capableCount;
                    d.urgencyRank = 0;
                    break;

                case "Doctor":
                {
                    int minDocs = eligibleCount >= 3 ? 2 : 1;
                    int bySize = Mathf.CeilToInt(eligibleCount / 4f);
                    int emergencyBump = s.injuredOrSick >= 3 ? 1 : 0;
                    d.requested = Mathf.Clamp(Mathf.Max(minDocs, bySize) + emergencyBump, 1, Mathf.Max(2, eligibleCount / 2));
                    d.urgencyRank = 1;
                    d.riskGated = true;
                    break;
                }

                case "Childcare":
                    d.requested = s.babies > 0 ? Mathf.Clamp(Mathf.CeilToInt(s.babies / 2f), 1, Mathf.Max(1, eligibleCount / 3)) : 0;
                    d.hasLiveDemand = s.babies > 0;
                    d.urgencyRank = 2;
                    break;

                case "Cooking":
                {
                    int mouths = Math.Max(s.mouths, eligibleCount);
                    int byMouths = Mathf.Clamp(Mathf.CeilToInt(mouths / 8f), 1, Mathf.Max(1, eligibleCount / 3));
                    d.requested = activeTables > 0 ? Math.Max(byMouths, Math.Min(activeTables, Math.Max(1, eligibleCount / 3))) : byMouths;
                    d.urgencyRank = 10;
                    d.riskGated = true;
                    break;
                }

                case "Growing":
                    d.hasLiveDemand = s.growCells > 0;
                    d.requested = s.growCells > 0
                        ? Mathf.Clamp(Mathf.CeilToInt(s.growCells / 90f), 1, Mathf.Max(1, eligibleCount / 2))
                        : 1;
                    d.urgencyRank = 15;
                    break;

                case "Construction":
                    d.hasLiveDemand = s.blueprintsAndFrames > 0;
                    d.requested = s.blueprintsAndFrames > 0
                        ? Mathf.Clamp(Mathf.CeilToInt(s.blueprintsAndFrames / 12f), 1, Mathf.Max(1, eligibleCount / 2))
                        : 1;
                    d.urgencyRank = 18;
                    d.riskGated = true;
                    break;

                case "Warden":
                    d.hasLiveDemand = s.prisoners > 0;
                    d.requested = s.prisoners > 0
                        ? Mathf.Clamp(Mathf.CeilToInt(s.prisoners / 4f), 1, Mathf.Max(1, eligibleCount / 3))
                        : 0;
                    d.urgencyRank = 20;
                    break;

                case "Handling":
                    d.hasLiveDemand = s.animals > 0;
                    d.requested = s.animals > 0
                        ? Mathf.Clamp(Mathf.CeilToInt(s.animals / 10f), 1, Mathf.Max(1, eligibleCount / 3))
                        : 0;
                    d.urgencyRank = 22;
                    d.riskGated = true;
                    break;

                case "Research":
                    d.hasLiveDemand = s.researchBenches > 0 && s.hasResearchProject;
                    d.requested = d.hasLiveDemand
                        ? Mathf.Clamp(s.researchBenches, 1, Mathf.Max(1, eligibleCount / 3))
                        : 1;
                    d.urgencyRank = 25;
                    break;

                case "Crafting":
                    d.hasLiveDemand = activeTables > 0;
                    d.requested = activeTables > 0
                        ? Mathf.Clamp(activeTables, 1, Mathf.Max(1, eligibleCount / 3))
                        : 1;
                    d.urgencyRank = 28;
                    d.riskGated = true;
                    break;

                case "Smithing":
                case "Tailoring":
                case "Art":
                    d.hasLiveDemand = activeTables > 0;
                    d.requested = activeTables > 0
                        ? Mathf.Clamp(activeTables, 1, Mathf.Max(1, eligibleCount / 3))
                        : 0;
                    d.urgencyRank = wt.defName == "Art" ? 38 : 30;
                    d.riskGated = true;
                    break;

                case "Mining":
                    d.hasLiveDemand = s.mineDesignations > 0;
                    d.requested = s.mineDesignations > 0
                        ? Mathf.Clamp(Mathf.CeilToInt(s.mineDesignations / 15f), 1, Mathf.Max(1, eligibleCount / 2))
                        : 1;
                    d.urgencyRank = 32;
                    d.riskGated = true;
                    break;

                case "Hunting":
                    d.hasLiveDemand = s.huntDesignations > 0;
                    d.requested = s.huntDesignations > 0
                        ? Mathf.Clamp(Mathf.CeilToInt(s.huntDesignations / 4f), 1, Mathf.Max(1, eligibleCount / 3))
                        : 0;
                    d.urgencyRank = 34;
                    d.riskGated = true;
                    break;

                case "PlantCutting":
                    d.hasLiveDemand = s.cutDesignations > 0;
                    d.requested = s.cutDesignations > 0
                        ? Mathf.Clamp(Mathf.CeilToInt(s.cutDesignations / 15f), 1, Mathf.Max(1, eligibleCount / 2))
                        : 1;
                    d.urgencyRank = 36;
                    break;

                case "DarkStudy":
                    d.hasLiveDemand = s.darkStudyTargets > 0;
                    d.requested = s.darkStudyTargets > 0 ? 1 : 0;
                    d.urgencyRank = 40;
                    break;

                case "Fishing":
                    d.hasLiveDemand = s.fishingZones > 0;
                    d.requested = s.fishingZones > 0 ? Mathf.Clamp(s.fishingZones, 1, Mathf.Max(1, eligibleCount / 3)) : 0;
                    d.urgencyRank = 42;
                    break;

                case "Hauling":
                {
                    int byBacklog = s.haulableItems >= 12
                        ? Mathf.Clamp(Mathf.CeilToInt(s.haulableItems / 20f), 1, Mathf.Max(1, eligibleCount / 3))
                        : 0;
                    int bySize = eligibleCount >= 5 ? Mathf.Max(1, eligibleCount / 6) : 0;
                    d.hasLiveDemand = s.haulableItems >= 4;
                    d.requested = Math.Max(byBacklog, bySize);
                    d.urgencyRank = s.haulableItems >= 25 ? 24 : 70;
                    break;
                }

                case "Cleaning":
                {
                    int byFilth = s.homeFilth >= 15
                        ? Mathf.Clamp(Mathf.CeilToInt(s.homeFilth / 25f), 1, Mathf.Max(1, eligibleCount / 4))
                        : 0;
                    int bySize = eligibleCount >= 6 ? Mathf.Max(1, eligibleCount / 6) : 0;
                    d.hasLiveDemand = s.homeFilth >= 6;
                    d.requested = Math.Max(byFilth, bySize);
                    d.urgencyRank = s.homeFilth >= 30 ? 26 : 75;
                    break;
                }

                default:
                    // Modded or DLC work types: only take primary slots when there are active bill tables
                    d.hasLiveDemand = activeTables > 0;
                    d.requested = activeTables > 0
                        ? Mathf.Clamp(activeTables, 1, Mathf.Max(1, eligibleCount / 3))
                        : 0;
                    d.urgencyRank = 45;
                    break;
            }

            d.requested = Mathf.Min(d.requested, capableCount);
            return d;
        }
    }
}
