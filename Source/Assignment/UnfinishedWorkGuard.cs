using System;
using System.Collections.Generic;
using RimWorld;
using Verse;

namespace Automated_Work_Assignment
{
    /// <summary>
    /// Prevents a pawn from being demoted or removed from a work type while they still have
    /// an <see cref="UnfinishedThing"/> they created for that job. Locks are tied to the exact
    /// <c>thingIDNumber</c>s that existed when the handoff started, so finishing the item
    /// immediately applies the pending priority change without looping on newly started bills.
    /// </summary>
    internal static class UnfinishedWorkGuard
    {
        private class PendingHandoff
        {
            public Pawn pawn;
            public WorkTypeDef workType;
            public HashSet<int> unfinishedThingIDs;
            public int targetPriority;
        }

        private static readonly Dictionary<string, PendingHandoff> activeLocks = new Dictionary<string, PendingHandoff>();
        private static readonly HashSet<string> activeJobHolds = new HashSet<string>();

        private static string Key(string pawnID, string workTypeDefName) => pawnID + "|" + workTypeDefName;

        /// <summary>Clears all transient locks when a save is loaded or a new game starts.</summary>
        internal static void Clear()
        {
            activeLocks.Clear();
            activeJobHolds.Clear();
        }

        /// <summary>
        /// True when any pawn was previously held on a job solely because their <c>CurJob</c>
        /// was in progress, and that job has now ended (so the reactive check can finish the handoff).
        /// </summary>
        internal static bool HasReleasedActiveJobHold(Map map)
        {
            if (activeJobHolds.Count == 0 || map?.mapPawns?.FreeColonists == null) return false;
            List<Pawn> colonists = map.mapPawns.FreeColonists;
            foreach (string key in activeJobHolds)
            {
                int sep = key.IndexOf('|');
                if (sep <= 0) return true;
                string pawnID = key.Substring(0, sep);
                string wtDef = key.Substring(sep + 1);

                Pawn pawn = null;
                for (int i = 0; i < colonists.Count; i++)
                {
                    if (colonists[i]?.ThingID == pawnID) { pawn = colonists[i]; break; }
                }
                if (pawn == null || pawn.CurJob?.workGiverDef?.workType?.defName != wtDef)
                {
                    return true;
                }
            }
            return false;
        }

        private static bool IsCurrentlyDoingWorkType(Pawn pawn, WorkTypeDef workType)
        {
            return pawn?.CurJob?.workGiverDef?.workType == workType;
        }

        /// <summary>
        /// Checks whether <paramref name="pawn"/> should temporarily keep their current priority
        /// for <paramref name="workType"/> instead of being demoted to <paramref name="targetPriority"/>.
        /// When <paramref name="commit"/> is true, registers or updates the lock; preview calls pass false.
        /// </summary>
        internal static bool ShouldHoldCurrentPriority(
            Map map,
            Pawn pawn,
            WorkTypeDef workType,
            int targetPriority,
            bool commit,
            out int heldPriority)
        {
            heldPriority = targetPriority;
            if (map == null || pawn?.workSettings == null || workType == null || pawn.WorkTypeIsDisabled(workType))
            {
                return false;
            }

            int currentPriority = pawn.workSettings.GetPriority(workType);
            string key = Key(pawn.ThingID, workType.defName);

            // Not a demotion (or pawn wasn't doing this job anyway): clear any stale lock
            if (currentPriority <= 0 || (targetPriority > 0 && targetPriority <= currentPriority))
            {
                if (commit)
                {
                    activeLocks.Remove(key);
                    activeJobHolds.Remove(key);
                }
                return false;
            }

            // 1. If a lock already exists for this (pawn, workType), check ONLY the originally locked IDs
            if (activeLocks.TryGetValue(key, out PendingHandoff existing))
            {
                if (HasAnyRemaining(map, existing.unfinishedThingIDs, commit))
                {
                    if (commit)
                    {
                        existing.pawn = pawn;
                        existing.targetPriority = targetPriority;
                    }
                    heldPriority = currentPriority;
                    return true;
                }

                // All originally locked items are gone: release without re-locking on newer items
                if (commit) activeLocks.Remove(key);
                return false;
            }

            // 2. No active lock yet: check if this pawn currently owns unfinished items for this work type
            HashSet<int> matchingIDs = FindUnfinishedIDs(map, pawn, workType);
            if (matchingIDs != null && matchingIDs.Count > 0)
            {
                if (commit)
                {
                    activeLocks[key] = new PendingHandoff
                    {
                        pawn = pawn,
                        workType = workType,
                        unfinishedThingIDs = matchingIDs,
                        targetPriority = targetPriority
                    };
                    activeJobHolds.Remove(key);
                }

                heldPriority = currentPriority;
                return true;
            }

            // 3. Also avoid demoting a pawn mid-job while their CurJob belongs to this work type
            // (e.g. mid-surgery, mid-build, mid-harvest, mid-haul). Released on the next reactive pass once CurJob ends.
            if (IsCurrentlyDoingWorkType(pawn, workType))
            {
                if (commit) activeJobHolds.Add(key);
                heldPriority = currentPriority;
                return true;
            }

            if (commit) activeJobHolds.Remove(key);
            return false;
        }

        /// <summary>
        /// Called from the Harmony postfix on <see cref="UnfinishedThing.Destroy"/>.
        /// Releases any lock waiting on <paramref name="unfinished"/> and immediately applies
        /// the pending priority so the pawn does not start a new bill on the same tick.
        /// </summary>
        internal static void NotifyUnfinishedDestroyed(UnfinishedThing unfinished)
        {
            if (unfinished == null || activeLocks.Count == 0) return;

            int destroyedID = unfinished.thingIDNumber;
            List<string> completedKeys = null;

            foreach (KeyValuePair<string, PendingHandoff> kv in activeLocks)
            {
                PendingHandoff handoff = kv.Value;
                if (handoff.unfinishedThingIDs == null || !handoff.unfinishedThingIDs.Contains(destroyedID)) continue;

                handoff.unfinishedThingIDs.Remove(destroyedID);
                if (handoff.unfinishedThingIDs.Count == 0)
                {
                    if (completedKeys == null) completedKeys = new List<string>();
                    completedKeys.Add(kv.Key);
                }
            }

            if (completedKeys == null) return;

            var saveData = AutomatedWorkAssignmentMod.CurrentData;
            bool applyNow = saveData != null
                && saveData.modEnabled
                && saveData.assignmentMode == AutomatedWork_SaveData.AssignmentMode.Optimized;

            for (int i = 0; i < completedKeys.Count; i++)
            {
                string key = completedKeys[i];
                if (!activeLocks.TryGetValue(key, out PendingHandoff handoff)) continue;
                activeLocks.Remove(key);

                if (applyNow && handoff.pawn != null && !handoff.pawn.Destroyed && handoff.workType != null)
                {
                    WorkAssigner.ApplyAutomatedPriority(handoff.pawn, handoff.workType, handoff.targetPriority);
                }
            }
        }

        private static bool HasAnyRemaining(Map map, HashSet<int> lockedIDs, bool prune)
        {
            if (lockedIDs == null || lockedIDs.Count == 0) return false;

            List<Thing> unfinishedThings = map.listerThings?.ThingsInGroup(ThingRequestGroup.HaulableEver);
            if (unfinishedThings == null || unfinishedThings.Count == 0)
            {
                if (prune) lockedIDs.Clear();
                return false;
            }

            HashSet<int> present = null;
            for (int i = 0; i < unfinishedThings.Count; i++)
            {
                Thing t = unfinishedThings[i];
                if (t != null && !t.Destroyed && lockedIDs.Contains(t.thingIDNumber))
                {
                    if (!prune) return true;
                    if (present == null) present = new HashSet<int>();
                    present.Add(t.thingIDNumber);
                }
            }

            if (prune)
            {
                if (present == null) lockedIDs.Clear();
                else lockedIDs.IntersectWith(present);
            }
            return present != null && present.Count > 0;
        }

        private static HashSet<int> FindUnfinishedIDs(Map map, Pawn pawn, WorkTypeDef workType)
        {
            List<Thing> unfinishedThings = map.listerThings?.ThingsInGroup(ThingRequestGroup.HaulableEver);
            if (unfinishedThings == null || unfinishedThings.Count == 0) return null;

            HashSet<int> result = null;
            for (int i = 0; i < unfinishedThings.Count; i++)
            {
                if (unfinishedThings[i] is UnfinishedThing ut
                    && !ut.Destroyed
                    && ut.Creator == pawn
                    && MatchesWorkType(ut, workType))
                {
                    if (result == null) result = new HashSet<int>();
                    result.Add(ut.thingIDNumber);
                }
            }
            return result;
        }

        private static bool MatchesWorkType(UnfinishedThing ut, WorkTypeDef workType)
        {
            if (ut == null || workType == null) return false;

            try
            {
                // Primary check: the bound work table matches one of this work type's bill WorkGivers
                if (ut.BoundWorkTable is Thing table && table.def != null && workType.workGiversByPriority != null)
                {
                    for (int i = 0; i < workType.workGiversByPriority.Count; i++)
                    {
                        WorkGiverDef wg = workType.workGiversByPriority[i];
                        if (wg?.fixedBillGiverDefs != null && wg.fixedBillGiverDefs.Contains(table.def))
                        {
                            return true;
                        }
                    }
                    return false;
                }

                // Fallback when BoundWorkTable is null (e.g. workbench uninstalled): match recipeUsers or workSkill
                if (ut.Recipe != null)
                {
                    if (ut.Recipe.recipeUsers != null && workType.workGiversByPriority != null)
                    {
                        for (int i = 0; i < workType.workGiversByPriority.Count; i++)
                        {
                            WorkGiverDef wg = workType.workGiversByPriority[i];
                            if (wg?.fixedBillGiverDefs == null) continue;
                            for (int j = 0; j < ut.Recipe.recipeUsers.Count; j++)
                            {
                                if (wg.fixedBillGiverDefs.Contains(ut.Recipe.recipeUsers[j]))
                                {
                                    return true;
                                }
                            }
                        }
                    }

                    if (ut.Recipe.workSkill != null && workType.relevantSkills != null
                        && workType.relevantSkills.Contains(ut.Recipe.workSkill))
                    {
                        return true;
                    }
                }
            }
            catch (Exception ex)
            {
                Log.ErrorOnce($"[AutoWork] Exception matching UnfinishedThing to '{workType.defName}': {ex.Message}",
                    workType.defName.GetHashCode() ^ 719331);
            }

            return false;
        }
    }
}
