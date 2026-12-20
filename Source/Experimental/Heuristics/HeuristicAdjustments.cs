using System;
using System.Collections.Generic;
using UnityEngine;
using Verse;

namespace Automated_Work_Assignment.Experimental.Heuristics
{
    /// <summary>
    /// What the heuristics module wants changed in one refresh. Built once per refresh by
    /// <see cref="HeuristicManager.BuildAdjustments"/> and read by <see cref="WorkAssigner"/>.
    /// </summary>
    public class HeuristicAdjustments
    {
        /// <summary>WorkTypeDef name -> (pawn ThingID -> priority the player chose by hand).</summary>
        private readonly Dictionary<string, Dictionary<string, int>> pinnedByWorkType;

        /// <summary>WorkTypeDef name -> +1 (one level more urgent) or -1 (one level less urgent).</summary>
        private readonly Dictionary<string, int> shiftByWorkType;

        public HeuristicAdjustments(Dictionary<string, Dictionary<string, int>> pinnedByWorkType, Dictionary<string, int> shiftByWorkType)
        {
            this.pinnedByWorkType = pinnedByWorkType;
            this.shiftByWorkType = shiftByWorkType;
        }

        /// <summary>Pawn ThingID -> priority the player recently set by hand for this job, or null if there are none.</summary>
        public Dictionary<string, int> GetPinnedPriorities(WorkTypeDef workType)
        {
            if (pinnedByWorkType == null || workType == null) return null;
            return pinnedByWorkType.TryGetValue(workType.defName, out Dictionary<string, int> pinned) && pinned.Count > 0
                ? pinned
                : null;
        }

        /// <summary>+1 = one level more urgent, -1 = one level less urgent, 0 = leave as computed.</summary>
        public int GetPriorityShift(WorkTypeDef workType)
        {
            if (shiftByWorkType == null || workType == null) return 0;
            return shiftByWorkType.TryGetValue(workType.defName, out int shift) ? shift : 0;
        }

        /// <summary>
        /// Moves <paramref name="priority"/> by <paramref name="shift"/> levels (positive = more urgent),
        /// staying within 1-4. Off (0) stays off: a nudge never puts someone on a job.
        /// </summary>
        public static int ApplyShift(int priority, int shift)
        {
            if (priority <= 0 || shift == 0) return priority;
            // A level is one step of the base game's 1-4; on a wider range ([LFS] UI Rethemed - Work)
            // the same nudge moves proportionally further, e.g. about 3 steps out of 9.
            int max = WorkSettingValues.MaxPriority;
            int steps = Mathf.RoundToInt(shift * (max - 1) / (float)(LfsWork.VanillaMax - 1));
            return Mathf.Clamp(priority - steps, 1, max);
        }
    }

    /// <summary>
    /// How the player tends to change one work type in situations like the current one,
    /// accumulated by <see cref="HeuristicManager.ComputeContextPatterns"/>.
    /// </summary>
    public struct ContextPattern
    {
        /// <summary>Similar past evidence needed before a job is nudged (sum of event weights, ~ events).</summary>
        public const float MinEvidence = 2f;

        /// <summary>Average change, in priority levels, needed before a job is nudged.</summary>
        public const float ShiftThreshold = 0.75f;

        /// <summary>Sum of weight * change, where change is in levels of urgency (positive = more urgent).</summary>
        public float weightedChange;

        /// <summary>Sum of event weights (similarity to now, faded by age).</summary>
        public float evidence;

        /// <summary>
        /// Weighted average change. The +1 in the denominator pulls thin evidence toward 0,
        /// so one or two clicks don't swing a whole job.
        /// </summary>
        public float Bias => weightedChange / (evidence + 1f);

        /// <summary>The nudge this pattern asks for: +1, -1, or 0 while it is still being learned.</summary>
        public int Shift
        {
            get
            {
                if (evidence < MinEvidence || Math.Abs(Bias) < ShiftThreshold) return 0;
                return Bias > 0f ? 1 : -1;
            }
        }
    }
}
