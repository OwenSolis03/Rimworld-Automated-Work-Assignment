using Verse;

namespace Automated_Work_Assignment
{
    /// <summary>
    /// Defines the configuration settings for a single work type.
    /// Stores preferences for pawn count, priority, percentage mode, and advanced weighting options.
    /// </summary>
    public class WorkSettingValues : IExposable
    {
        /// <summary>
        /// Highest priority number the game accepts right now (1 = most urgent, MaxPriority = least):
        /// 4 in the base game, up to 9 with [LFS] UI Rethemed - Work. Saved settings are rescaled when
        /// it changes (see <see cref="AutomatedWork_SaveData.SyncPriorityScale"/>).
        /// </summary>
        public static int MaxPriority => LfsWork.MaxPriority;

        public int count = 3;
        public int priority = 3;
        public float percentage = 1f;
        public bool usePercentage = false;

        /// <summary>
        /// Determines the weight of passion in the suitability calculation.
        /// 0.0 = Ignore passion completely (skill only).
        /// 1.0 = Default balance.
        /// 2.0 = Double weight.
        /// 3.0 = Maximum emphasis on passion.
        /// </summary>
        public float passionWeight = 1f;

        /// <summary>
        /// Priority assigned to colonists NOT selected for the primary assignment.
        /// 0 = Disable work (default behavior).
        /// 1-MaxPriority = Set backup priority.
        /// Useful for tasks like Hauling/Cleaning where everyone should help if idle.
        /// </summary>
        public int fallbackPriority = 0;

        /// <summary>
        /// Bottom (least urgent) priority of the backup band when
        /// <see cref="AutomatedWork_SaveData.gradualBackupScaling"/> is enabled.
        /// The band spans [<see cref="fallbackPriority"/> .. <see cref="backupBandBottom"/>];
        /// unselected pawns are spread across it by suitability rank instead of all
        /// receiving the same flat <see cref="fallbackPriority"/>.
        /// Ignored while gradual scaling is off, or when <see cref="fallbackPriority"/> is 0.
        /// </summary>
        public int backupBandBottom = MaxPriority;

        /// <summary>
        /// Bottom (least urgent) priority of the PRIMARY band when
        /// <see cref="AutomatedWork_SaveData.gradualBackupScaling"/> and
        /// <see cref="AutomatedWork_SaveData.bandPrimaryGroup"/> are both enabled.
        /// The band spans [<see cref="priority"/> .. <see cref="primaryBandBottom"/>];
        /// the selected (top-N) pawns are spread across it by suitability rank instead of
        /// all receiving the flat <see cref="priority"/>.
        /// Ignored while primary banding is off, or when it is not more urgent than <see cref="priority"/>.
        /// </summary>
        public int primaryBandBottom = MaxPriority;

        public WorkSettingValues() { }

        public WorkSettingValues(int count, int priority)
        {
            this.count = count;
            this.priority = priority;
        }

        public void ExposeData()
        {
            Scribe_Values.Look(ref count, "count", 3);
            Scribe_Values.Look(ref priority, "priority", 3);
            Scribe_Values.Look(ref percentage, "percentage", 1f);
            Scribe_Values.Look(ref usePercentage, "usePercentage", false);
            Scribe_Values.Look(ref passionWeight, "passionWeight", 1f);
            Scribe_Values.Look(ref fallbackPriority, "fallbackPriority", 0);
            // Always written: their natural value depends on the scale. Saves from before scale support
            // left them out when they were 4, the base game's lowest priority.
            Scribe_Values.Look(ref backupBandBottom, "backupBandBottom", LfsWork.VanillaMax, forceSave: true);
            Scribe_Values.Look(ref primaryBandBottom, "primaryBandBottom", LfsWork.VanillaMax, forceSave: true);

            // Post-Load Validation. Only against the highest priority any mod allows: the saved values
            // may be on another scale than the current one, and SyncPriorityScale rescales them.
            if (Scribe.mode == LoadSaveMode.LoadingVars)
            {
                // Selected pawns always get a real priority; Count 0 is how a job is turned off.
                if (priority < 1) priority = 1;
                if (priority > LfsWork.AbsoluteMax) priority = LfsWork.AbsoluteMax;
                if (count < 0) count = 0;
                if (percentage < 0f) percentage = 0f;
                if (percentage > 1f) percentage = 1f;
                if (passionWeight < 0f) passionWeight = 0f;
                if (passionWeight > 3f) passionWeight = 3f;
                if (fallbackPriority < 0) fallbackPriority = 0;
                if (fallbackPriority > LfsWork.AbsoluteMax) fallbackPriority = LfsWork.AbsoluteMax;
                if (backupBandBottom < 0) backupBandBottom = 0;
                if (backupBandBottom > LfsWork.AbsoluteMax) backupBandBottom = LfsWork.AbsoluteMax;
                if (primaryBandBottom > LfsWork.AbsoluteMax) primaryBandBottom = LfsWork.AbsoluteMax;
                // A band bottom is never more urgent than its top.
                if (backupBandBottom < fallbackPriority) backupBandBottom = fallbackPriority;
                if (primaryBandBottom < priority) primaryBandBottom = priority;
            }
        }
    }
}