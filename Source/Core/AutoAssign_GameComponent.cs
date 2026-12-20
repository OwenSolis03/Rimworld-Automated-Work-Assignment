using System;
using RimWorld;
using Verse;

namespace Automated_Work_Assignment
{
    /// <summary>
    /// A RimWorld <see cref="GameComponent"/> that manages the timing of automatic work assignments
    /// for the Automated Work Assignment mod. It uses the <see cref="GameComponentTick"/> method
    /// to check for the start of a new in-game day. If a new day has begun and the daily refresh
    /// feature is enabled in the mod's save-specific settings (stored in <see cref="AutomatedWork_SaveData"/>),
    /// it triggers the <see cref="WorkAssigner.RefreshAssignments"/> method.
    /// It is also responsible for ensuring the ExpertModeRuleManager component is added to the game.
    /// </summary>
    public class AutoAssign_GameComponent : GameComponent
    {
        /// <summary>
        /// Tracks the RimWorld day number (as returned by <see cref="GenDate.DaysPassed"/>)
        /// when the last daily work assignment refresh check was executed. This prevents
        /// multiple checks or refreshes within the same day. Initialized to -1 to ensure
        /// the check runs on the first day loaded or started. Persisted via <see cref="ExposeData"/>.
        /// </summary>
        private int lastCheckDay = -1;
        private int lastHeuristicTick = -1;

        /// <summary>
        /// Initializes a new instance of the <see cref="AutoAssign_GameComponent"/>.
        /// This constructor ensures that the ExpertModeRuleManager is also present in the game's components.
        /// </summary>
        /// <param name="game">The current <see cref="Verse.Game"/> instance this component belongs to.</param>
        public AutoAssign_GameComponent(Game game)
        {
            // A new game (or a loaded one) has its own pawns: detect the skill cap again
            SkillPriorityRule.ResetMaxSkillLevelCache();
            UnfinishedWorkGuard.Clear();
            ColonyOptimizer.ResetReactiveState();

            // Ensure the ExpertModeRuleManager component is attached to the game to handle advanced rules
            if (game.GetComponent<ExpertModeRuleManager>() == null)
            {
                game.components.Add(new ExpertModeRuleManager(game));
            }
            if (game.GetComponent<Experimental.Heuristics.HeuristicManager>() == null)
            {
                game.components.Add(new Experimental.Heuristics.HeuristicManager(game));
            }
        }

        /// <summary>
        /// Executed by the RimWorld game engine on every game tick. This method checks approximately
        /// once per in-game hour (<see cref="GenDate.TicksPerHour"/>) if the current game day
        /// (<see cref="GenDate.DaysPassed"/>) is later than the <see cref="lastCheckDay"/>.
        /// If it is a new day, it updates <see cref="lastCheckDay"/>. It then retrieves the
        /// <see cref="AutomatedWork_SaveData"/> for the current game. If the save data exists
        /// and both the mod (<c>modEnabled</c>) and the daily refresh feature (<c>enableDailyRefresh</c>)
        /// are enabled within that data, it calls <see cref="WorkAssigner.RefreshAssignments()"/>
        /// to update pawn work priorities. Includes basic error logging if the refresh fails.
        /// </summary>
        public override void GameComponentTick()
        {
            base.GameComponentTick();

            // Basic null checks for safety to prevent crashes if game state is invalid
            if (Current.Game == null || Find.TickManager == null) return;

            // Perform the check only once per in-game hour for performance optimization
            if (Find.TickManager.TicksGame % GenDate.TicksPerHour == 0)
            {
                int currentDay = GenDate.DaysPassed;
                
                // Check if a new day has started since the last successful check
                if (currentDay > lastCheckDay)
                {
                    // Update the last check day to the current day to prevent re-running today
                    lastCheckDay = currentDay;

                    // Retrieve the per-save settings component
                    var saveData = Current.Game.GetComponent<AutomatedWork_SaveData>();

                    // Proceed only if settings exist and the relevant features are enabled by the user
                    if (saveData != null && saveData.modEnabled && saveData.enableDailyRefresh)
                    {
                        Log.Message($"[AutoWork] Performing automatic daily check on day {currentDay}...");
                        try
                        {
                            // Trigger the core logic to reassign work priorities based on current settings
                            WorkAssigner.RefreshAssignments();
                        }
                        catch (Exception ex)
                        {
                            // Log any errors that occur during the assignment process to aid debugging
                            Log.Error($"[AutoWork] Exception during automatic daily refresh: {ex}");
                        }
                    }
                }

                // --- Optimized Mode Reactive Refresh (every 2 in-game hours, only on real demand shifts) ---
                if (Find.TickManager.TicksGame % (2 * GenDate.TicksPerHour) == 0)
                {
                    var optSaveData = Current.Game.GetComponent<AutomatedWork_SaveData>();
                    if (optSaveData != null
                        && optSaveData.modEnabled
                        && optSaveData.assignmentMode == AutomatedWork_SaveData.AssignmentMode.Optimized
                        && Find.CurrentMap != null)
                    {
                        try
                        {
                            if (ColonyOptimizer.HasSignificantDemandChange(Find.CurrentMap, optSaveData))
                            {
                                WorkAssigner.RefreshAssignments();
                            }
                        }
                        catch (Exception ex)
                        {
                            Log.ErrorOnce($"[AutoWork] Exception during Optimized reactive refresh: {ex}", 47120937);
                        }
                    }
                }

                // --- Experimental Heuristics Check ---
                var currentSaveData = Current.Game.GetComponent<AutomatedWork_SaveData>();
                if (currentSaveData != null && currentSaveData.enableExperimentalHeuristics)
                {
                    int ticksSinceLast = Find.TickManager.TicksGame - lastHeuristicTick;
                    int freqTicks = currentSaveData.heuristicsUpdateFrequencyHours * GenDate.TicksPerHour;
                    
                    if (lastHeuristicTick == -1 || ticksSinceLast < 0 || ticksSinceLast >= freqTicks)
                    {
                        lastHeuristicTick = Find.TickManager.TicksGame;
                        try
                        {
                            // Re-checks the colony's situation. When the learned nudges for it changed
                            // (food just ran low, winter arrived...), refresh now instead of next day.
                            var hm = Current.Game.GetComponent<Experimental.Heuristics.HeuristicManager>();
                            if (hm != null && Find.CurrentMap != null
                                && hm.PeriodicUpdate(Find.CurrentMap, currentSaveData)
                                && currentSaveData.modEnabled && currentSaveData.heuristicsAutoRefresh)
                            {
                                Log.Message("[AutoWork] Colony situation changed; refreshing with learned adjustments...");
                                WorkAssigner.RefreshAssignments();
                                Messages.Message("AWA_Heuristics_AutoRefreshMessage".Translate(), MessageTypeDefOf.NeutralEvent, false);
                            }
                        }
                        catch (Exception ex)
                        {
                            Log.Error($"[AutoWork] Exception during heuristics refresh: {ex}");
                        }
                    }
                }
            }
        }

        /// <summary>
        /// Part of RimWorld's save/load system. Called by the game engine when saving or loading
        /// the game state. This method saves and loads the value of the <see cref="lastCheckDay"/> field,
        /// ensuring the component correctly remembers when the last daily check occurred across
        /// save/load cycles. Uses <see cref="Scribe_Values.Look{T}(ref T, string, T, bool)"/> for persistence.
        /// </summary>
        public override void ExposeData()
        {
            base.ExposeData();
            // Persist the lastCheckDay field using the standard RimWorld Scribe system
            Scribe_Values.Look(ref lastCheckDay, "lastCheckDay", -1);
            Scribe_Values.Look(ref lastHeuristicTick, "lastHeuristicTick", -1);
        }
    }
}