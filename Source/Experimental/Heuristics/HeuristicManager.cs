using System;
using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace Automated_Work_Assignment.Experimental.Heuristics
{
    /// <summary>
    /// Central manager for the Experimental Heuristics Module.
    /// Learns from the priorities the player changes by hand in the Work tab, in two ways:
    /// 1. Manual choices: the priority the player set for a pawn and job is remembered for a
    ///    while, and every refresh keeps it instead of overwriting it.
    /// 2. Context patterns: when the player keeps making a job more (or less) urgent in similar
    ///    situations (food, medicine, injuries, temperature, season, materials), that job is moved
    ///    one priority level whenever such a situation comes back.
    /// </summary>
    public class HeuristicManager : GameComponent
    {
        /// <summary>
        /// Clicks on the same Work tab cell closer together than this (real seconds) are one change,
        /// so cycling a cell 3 -> 2 -> 1 is learned as a single 3 -> 1 change.
        /// </summary>
        private const float ClickBurstSeconds = 1.5f;

        /// <summary>
        /// A player clicks one cell per frame. More new changes than this in one frame is a bulk
        /// operation (pasting a pawn's priorities, toggling manual priorities) and is not learned from.
        /// </summary>
        private const int MaxChangesPerFrame = 3;

        /// <summary>Old lessons fade: an event's weight halves every this many in-game days.</summary>
        private const float EventHalfLifeDays = 30f;

        /// <summary>
        /// Expired manual choices are kept this many memory lengths longer, so making the same
        /// choice again (after the mod went back to its own pick) makes it last longer.
        /// </summary>
        private const float ForgetAfterExpiryFactor = 2f;

        private Dictionary<string, PlayerProfile> profilesByBiome = new Dictionary<string, PlayerProfile>();
        private List<PawnWorkPreference> manualChoices = new List<PawnWorkPreference>();

        // --- Transient state (not saved) ---

        /// <summary>A burst of clicks on one Work tab cell that has not settled yet.</summary>
        private class PendingChange
        {
            public Pawn pawn;
            public Map map;
            public WorkTypeDef workType;
            public int fromPriority;
            public int toPriority;
            public ContextSnapshot context;
            public float lastRealTime;
            public int frame;
        }

        private readonly Dictionary<string, PendingChange> pendingChanges = new Dictionary<string, PendingChange>();
        private int currentFrame = -1;
        private int changesThisFrame = 0;
        private int bulkFrame = -1;

        /// <summary>Map uniqueID -> work type shifts the last refresh used, to notice when the situation changes.</summary>
        private readonly Dictionary<int, Dictionary<string, int>> lastAppliedShifts = new Dictionary<int, Dictionary<string, int>>();

        public HeuristicManager(Game game) { }

        /// <summary>Stored manual choices, including expired ones not forgotten yet.</summary>
        public IReadOnlyList<PawnWorkPreference> ManualChoices => manualChoices;

        public override void ExposeData()
        {
            base.ExposeData();

            // Clicks still settling are learned now, so saving right after a change doesn't lose it
            if (Scribe.mode == LoadSaveMode.Saving) FlushPendingChanges(true);

            Scribe_Collections.Look(ref profilesByBiome, "profilesByBiome", LookMode.Value, LookMode.Deep);
            Scribe_Collections.Look(ref manualChoices, "manualChoices", LookMode.Deep);
            if (profilesByBiome == null)
            {
                profilesByBiome = new Dictionary<string, PlayerProfile>();
            }
            if (manualChoices == null)
            {
                manualChoices = new List<PawnWorkPreference>();
            }
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                manualChoices.RemoveAll(c => c == null || c.pawnID == null || c.workTypeDefName == null);
            }
        }

        /// <summary>Runs every frame, also while paused (the Work tab is usually used paused).</summary>
        public override void GameComponentUpdate()
        {
            if (pendingChanges.Count > 0) FlushPendingChanges(false);
        }

        /// <summary>
        /// Gets or creates a profile for the current map's biome.
        /// </summary>
        public PlayerProfile GetCurrentProfile(Map map)
        {
            if (map == null) return null;

            string biomeName = map.Biome.defName;
            if (!profilesByBiome.ContainsKey(biomeName))
            {
                Tile tile = Find.WorldGrid[map.Tile];
                profilesByBiome[biomeName] = new PlayerProfile(map.Biome, tile);
            }
            return profilesByBiome[biomeName];
        }

        /// <summary>Number of manual changes learned on this map's biome.</summary>
        public int RecordedChangeCount(Map map)
        {
            return GetCurrentProfile(map)?.learningEvents.Count ?? 0;
        }

        /// <summary>
        /// Called when the player changes a priority in the Work tab. Changes are buffered per cell
        /// and learned once the clicks on that cell stop (see <see cref="ClickBurstSeconds"/>).
        /// </summary>
        public void OnPlayerChangedPriority(Pawn pawn, WorkTypeDef workType, int previousPriority, int newPriority)
        {
            Map map = pawn?.Map;
            if (map == null || workType == null) return;

            int frame = RealTime.frameCount;
            if (frame == bulkFrame) return;

            string key = pawn.ThingID + "|" + workType.defName;
            if (pendingChanges.TryGetValue(key, out PendingChange change))
            {
                // Another click on the same cell: keep where it started, update where it ends
                change.toPriority = newPriority;
                change.lastRealTime = RealTime.LastRealTime;
                return;
            }

            if (frame != currentFrame)
            {
                currentFrame = frame;
                changesThisFrame = 0;
            }
            if (++changesThisFrame > MaxChangesPerFrame)
            {
                // Bulk operation: drop what this frame started and ignore the rest of it
                bulkFrame = frame;
                List<string> startedThisFrame = new List<string>();
                foreach (KeyValuePair<string, PendingChange> pending in pendingChanges)
                {
                    if (pending.Value.frame == frame) startedThisFrame.Add(pending.Key);
                }
                foreach (string startedKey in startedThisFrame)
                {
                    pendingChanges.Remove(startedKey);
                }
                return;
            }

            pendingChanges[key] = new PendingChange
            {
                pawn = pawn,
                map = map,
                workType = workType,
                fromPriority = previousPriority,
                toPriority = newPriority,
                context = ContextSnapshot.Capture(map),
                lastRealTime = RealTime.LastRealTime,
                frame = frame
            };
        }

        /// <summary>Learns every buffered change whose clicks have settled, or all of them when <paramref name="force"/> is set.</summary>
        private void FlushPendingChanges(bool force)
        {
            if (pendingChanges.Count == 0) return;

            float now = RealTime.LastRealTime;
            List<string> settled = null;
            foreach (KeyValuePair<string, PendingChange> pending in pendingChanges)
            {
                if (!force && now - pending.Value.lastRealTime < ClickBurstSeconds) continue;
                if (settled == null) settled = new List<string>();
                settled.Add(pending.Key);
            }
            if (settled == null) return;

            foreach (string key in settled)
            {
                PendingChange change = pendingChanges[key];
                pendingChanges.Remove(key);
                try
                {
                    Learn(change);
                }
                catch (Exception ex)
                {
                    Log.Error($"[Heuristics] Failed to learn a manual priority change: {ex}");
                }
            }
        }

        private void Learn(PendingChange change)
        {
            // Clicked back to where it started: nothing to learn
            if (change.toPriority == change.fromPriority || change.pawn == null || change.pawn.Destroyed) return;
            if (change.map == null || change.map.Biome == null) return;

            int now = Find.TickManager.TicksGame;
            int scale = WorkSettingValues.MaxPriority;
            GetCurrentProfile(change.map)?.RecordEvent(new LearningEvent(
                change.context, change.workType.defName, change.fromPriority, change.toPriority, change.pawn.ThingID, now, scale));
            RememberChoice(change.pawn.ThingID, change.workType.defName, change.toPriority, now);

            if (Prefs.DevMode)
            {
                Log.Message($"[Heuristics] Learned manual change: {change.pawn.LabelShort} {change.workType.defName} {change.fromPriority} -> {change.toPriority} (scale 1-{scale}).");
            }
        }

        private void RememberChoice(string pawnID, string workTypeDefName, int priority, int tick)
        {
            foreach (PawnWorkPreference choice in manualChoices)
            {
                if (choice.pawnID != pawnID || choice.workTypeDefName != workTypeDefName) continue;

                // Making the same choice again makes it last longer; a different value starts over
                choice.strength = choice.priority == priority
                    ? Math.Min(choice.strength + 1, PawnWorkPreference.MaxStrength)
                    : 1;
                choice.priority = priority;
                choice.lastTick = tick;
                return;
            }
            manualChoices.Add(new PawnWorkPreference(pawnID, workTypeDefName, priority, tick));
        }

        private void PruneManualChoices(int memoryDays, int nowTick)
        {
            float forgetAfterDays = memoryDays * ForgetAfterExpiryFactor;
            manualChoices.RemoveAll(c => c.RemainingDays(memoryDays, nowTick) < -forgetAfterDays);
        }

        /// <summary>
        /// Collects what the current refresh should change on <paramref name="map"/>: the
        /// remembered manual choices and the context nudges, each only if enabled in the settings.
        /// Commits the computed shifts as the baseline for <see cref="PeriodicUpdate"/>.
        /// </summary>
        public HeuristicAdjustments BuildAdjustments(Map map, AutomatedWork_SaveData data)
        {
            return BuildAdjustmentsInternal(map, data, commit: true);
        }

        /// <summary>
        /// Read-only preview of what <see cref="BuildAdjustments"/> would return right now,
        /// without mutating <see cref="lastAppliedShifts"/> or pruning/flushing state.
        /// Used by the settings window preview so opening Settings never suppresses auto-refresh.
        /// </summary>
        public HeuristicAdjustments PreviewAdjustments(Map map, AutomatedWork_SaveData data)
        {
            return BuildAdjustmentsInternal(map, data, commit: false);
        }

        private HeuristicAdjustments BuildAdjustmentsInternal(Map map, AutomatedWork_SaveData data, bool commit)
        {
            if (map == null || data == null) return null;

            int now = Find.TickManager.TicksGame;
            if (commit)
            {
                FlushPendingChanges(true); // a click right before pressing Refresh still counts
                PruneManualChoices(data.heuristicsMemoryDays, now);
            }

            Dictionary<string, Dictionary<string, int>> pinned = null;
            if (data.heuristicsRememberManual)
            {
                pinned = new Dictionary<string, Dictionary<string, int>>();
                foreach (PawnWorkPreference choice in manualChoices)
                {
                    if (choice.RemainingDays(data.heuristicsMemoryDays, now) <= 0f) continue;
                    if (!pinned.TryGetValue(choice.workTypeDefName, out Dictionary<string, int> byPawn))
                    {
                        byPawn = new Dictionary<string, int>();
                        pinned[choice.workTypeDefName] = byPawn;
                    }
                    byPawn[choice.pawnID] = choice.priority;
                }
            }

            Dictionary<string, int> shifts = data.heuristicsAdaptToContext
                ? ComputeShifts(map)
                : new Dictionary<string, int>();
            if (commit)
            {
                lastAppliedShifts[map.uniqueID] = shifts;
            }

            return new HeuristicAdjustments(pinned, shifts);
        }

        /// <summary>
        /// How the player changed each work type in situations like the current one on <paramref name="map"/>.
        /// Every learned change counts by how similar its situation was to now (with per-work-type
        /// adaptive feature scales so unrelated resource/season swings don't hide a consistent trigger),
        /// faded by its age.
        /// </summary>
        public Dictionary<string, ContextPattern> ComputeContextPatterns(Map map)
        {
            Dictionary<string, ContextPattern> patterns = new Dictionary<string, ContextPattern>();
            PlayerProfile profile = GetCurrentProfile(map);
            if (profile == null || profile.learningEvents.Count == 0) return patterns;

            ContextSnapshot current = ContextSnapshot.Capture(map);
            int nowTick = Find.TickManager.TicksGame;

            // Group valid events by work type first so each work type adapts its feature scales
            // to the features that actually stayed consistent across its own history.
            Dictionary<string, List<LearningEvent>> byWorkType = new Dictionary<string, List<LearningEvent>>();
            Dictionary<string, List<ContextSnapshot>> contextsByWorkType = new Dictionary<string, List<ContextSnapshot>>();
            Dictionary<string, List<float>> ageWeightsByWorkType = new Dictionary<string, List<float>>();
            Dictionary<string, List<int>> changesByWorkType = new Dictionary<string, List<int>>();

            foreach (LearningEvent learned in profile.learningEvents)
            {
                // Events saved by the earlier skeleton have no "before" priority, so no direction to learn
                if (learned == null || learned.previousPriority < 0 || learned.workTypeDefName == null) continue;

                // Capped at 2 levels so switching a job fully off doesn't outweigh everything else
                int change = Mathf.Clamp(
                    Urgency(learned.newPriority, learned.priorityScale) - Urgency(learned.previousPriority, learned.priorityScale),
                    -2, 2);
                if (change == 0) continue;

                float ageDays = Mathf.Max(0f, (nowTick - learned.tick) / (float)GenDate.TicksPerDay);
                float ageWeight = (float)Math.Pow(0.5, ageDays / EventHalfLifeDays);
                if (ageWeight < 0.01f) continue;

                if (!byWorkType.TryGetValue(learned.workTypeDefName, out List<LearningEvent> list))
                {
                    list = new List<LearningEvent>();
                    byWorkType[learned.workTypeDefName] = list;
                    contextsByWorkType[learned.workTypeDefName] = new List<ContextSnapshot>();
                    ageWeightsByWorkType[learned.workTypeDefName] = new List<float>();
                    changesByWorkType[learned.workTypeDefName] = new List<int>();
                }
                list.Add(learned);
                contextsByWorkType[learned.workTypeDefName].Add(learned.context);
                ageWeightsByWorkType[learned.workTypeDefName].Add(ageWeight);
                changesByWorkType[learned.workTypeDefName].Add(change);
            }

            foreach (KeyValuePair<string, List<LearningEvent>> entry in byWorkType)
            {
                string workType = entry.Key;
                List<ContextSnapshot> contexts = contextsByWorkType[workType];
                List<float> ageWeights = ageWeightsByWorkType[workType];
                List<int> changes = changesByWorkType[workType];
                float[] scales = ContextSnapshot.ComputeAdaptiveScales(contexts, ageWeights);

                ContextPattern pattern = default;
                for (int i = 0; i < contexts.Count; i++)
                {
                    float weight = current.SimilarityTo(contexts[i], scales) * ageWeights[i];
                    if (weight < 0.01f) continue;
                    pattern.weightedChange += weight * changes[i];
                    pattern.evidence += weight;
                }
                if (pattern.evidence > 0f)
                {
                    patterns[workType] = pattern;
                }
            }

            return patterns;
        }

        /// <summary>WorkTypeDef name -> nudge (+1/-1) for every pattern strong enough to apply now.</summary>
        private Dictionary<string, int> ComputeShifts(Map map)
        {
            Dictionary<string, int> shifts = new Dictionary<string, int>();
            foreach (KeyValuePair<string, ContextPattern> pattern in ComputeContextPatterns(map))
            {
                int shift = pattern.Value.Shift;
                if (shift != 0) shifts[pattern.Key] = shift;
            }
            return shifts;
        }

        /// <summary>
        /// Periodic pass (every "check every N hours"): forgets old manual choices and reports
        /// whether the context nudges for <paramref name="map"/> differ from the ones the last
        /// refresh used, i.e. whether refreshing now would assign something different.
        /// </summary>
        public bool PeriodicUpdate(Map map, AutomatedWork_SaveData data)
        {
            if (data == null) return false;

            FlushPendingChanges(false);
            PruneManualChoices(data.heuristicsMemoryDays, Find.TickManager.TicksGame);
            if (map == null || !data.heuristicsAdaptToContext) return false;

            Dictionary<string, int> shifts = ComputeShifts(map);
            if (!lastAppliedShifts.TryGetValue(map.uniqueID, out Dictionary<string, int> applied))
            {
                // First check since loading: the current situation is the baseline
                lastAppliedShifts[map.uniqueID] = shifts;
                return false;
            }
            return !SameShifts(applied, shifts);
        }

        /// <summary>Forgets a single remembered manual choice for one pawn and work type.</summary>
        public bool ForgetManualChoice(string pawnID, string workTypeDefName)
        {
            if (string.IsNullOrEmpty(pawnID) || string.IsNullOrEmpty(workTypeDefName)) return false;
            pendingChanges.Remove(pawnID + "|" + workTypeDefName);
            return manualChoices.RemoveAll(c => c != null && c.pawnID == pawnID && c.workTypeDefName == workTypeDefName) > 0;
        }

        /// <summary>Forgets all learned context events for one work type in the map's biome.</summary>
        public int ForgetWorkTypePatterns(Map map, string workTypeDefName)
        {
            if (map == null || string.IsNullOrEmpty(workTypeDefName)) return 0;
            PlayerProfile profile = GetCurrentProfile(map);
            int removed = profile?.RemoveEventsForWorkType(workTypeDefName) ?? 0;
            if (lastAppliedShifts.TryGetValue(map.uniqueID, out Dictionary<string, int> applied))
            {
                applied.Remove(workTypeDefName);
            }
            return removed;
        }

        /// <summary>Forgets everything learned in this save.</summary>
        public void ClearAll()
        {
            profilesByBiome.Clear();
            manualChoices.Clear();
            pendingChanges.Clear();
            lastAppliedShifts.Clear();
        }

        /// <summary>
        /// How urgent a priority is: P1 = 4 ... P4 = 1, off = 0. Recorded priorities are converted
        /// from the scale that was active when they were recorded back to 1-4, so a learned nudge
        /// means the same even if the player later changes the [LFS] UI Rethemed - Work range.
        /// </summary>
        private static int Urgency(int priority, int priorityScale)
        {
            int fromScale = Mathf.Clamp(priorityScale, LfsWork.VanillaMax, LfsWork.AbsoluteMax);
            priority = LfsWork.Remap(priority, fromScale, LfsWork.VanillaMax);
            return priority <= 0 ? 0 : LfsWork.VanillaMax + 1 - priority;
        }

        private static bool SameShifts(Dictionary<string, int> a, Dictionary<string, int> b)
        {
            if (a.Count != b.Count) return false;
            foreach (KeyValuePair<string, int> entry in a)
            {
                if (!b.TryGetValue(entry.Key, out int other) || other != entry.Value) return false;
            }
            return true;
        }
    }
}
