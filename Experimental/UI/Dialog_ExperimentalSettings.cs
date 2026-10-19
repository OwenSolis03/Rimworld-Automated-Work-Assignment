using System;
using System.Collections.Generic;
using System.Linq;
using Automated_Work_Assignment.Experimental.Heuristics;
using UnityEngine;
using Verse;
using RimWorld;

namespace Automated_Work_Assignment.Experimental.UI
{
    public class Dialog_ExperimentalSettings : Window
    {
        private AutomatedWork_SaveData saveData;

        // --- Position/Size Persistence ---
        private static Rect? savedWindowRect = null;

        private Vector2 scrollPosition = Vector2.zero;
        private float lastContentHeight = 600f;

        /// <summary>At most this many remembered choices are listed; the rest are summarized.</summary>
        private const int MaxChoiceLines = 8;

        // The "what has been learned" summary scans every learned event, so it is rebuilt
        // at most once per second instead of every frame.
        private float nextStatusRealTime = 0f;
        private bool statusHasMap;
        private int statusEventCount;
        private int statusChoiceCount;
        private readonly List<string> statusChoiceLines = new List<string>();
        private readonly List<string> statusShiftLines = new List<string>();
        private int statusLearningCount;

        public override Vector2 InitialSize => new Vector2(620f, 640f);

        public Dialog_ExperimentalSettings(AutomatedWork_SaveData saveData)
        {
            this.saveData = saveData;
            forcePause = true;
            doCloseX = true;
            closeOnClickedOutside = true;
            absorbInputAroundWindow = true;
            draggable = true;
            resizeable = true;
            optionalTitle = "AWA_Experimental_WindowTitle".Translate();
        }

        /// <summary>
        /// Restores saved window position/size on open.
        /// </summary>
        public override void PostOpen()
        {
            base.PostOpen();
            if (savedWindowRect.HasValue)
            {
                windowRect = savedWindowRect.Value;
            }
        }

        /// <summary>
        /// Saves window position/size on close.
        /// </summary>
        public override void PostClose()
        {
            savedWindowRect = windowRect;
            base.PostClose();
        }

        /// <summary>Listing label that works on both the 1.5 and the 1.6+ Listing_Standard API.</summary>
        private static void Label(Listing_Standard listing, TaggedString text)
        {
#if RIMWORLD_1_6
            listing.Label(text);
#elif RIMWORLD_1_5
            string plain = text;
            Widgets.Label(listing.GetRect(Text.CalcHeight(plain, listing.ColumnWidth)), plain);
            listing.Gap(listing.verticalSpacing);
#endif
        }

        public override void DoWindowContents(Rect inRect)
        {
            // Keep content clear of the bottom close button so they never overlap.
            float footerHeight = CloseButSize.y + 10f;
            Rect outRect = new Rect(inRect.x, inRect.y, inRect.width, inRect.height - footerHeight);
            Rect viewRect = new Rect(0f, 0f, outRect.width - 16f, Mathf.Max(lastContentHeight, outRect.height));

            HeuristicManager manager = Current.Game?.GetComponent<HeuristicManager>();

            Widgets.BeginScrollView(outRect, ref scrollPosition, viewRect);
            Listing_Standard listing = new Listing_Standard();
            listing.Begin(viewRect);

            Text.Font = GameFont.Medium;
            Label(listing, "AWA_Experimental_Title".Translate());
            Text.Font = GameFont.Small;

            listing.GapLine();

            GUI.color = new Color(1f, 0.4f, 0.4f);
            Label(listing, "AWA_Experimental_Warning".Translate());
            GUI.color = Color.white;

            listing.Gap();

            listing.CheckboxLabeled(
                "AWA_EnableExperimentalHeuristics".Translate(),
                ref saveData.enableExperimentalHeuristics,
                "AWA_EnableExperimentalHeuristics_Tooltip".Translate()
            );

            if (saveData.enableExperimentalHeuristics)
            {
                DrawOptions(listing);
            }

            listing.GapLine();
            DrawLearnedStatus(listing, manager);

            listing.End();
            lastContentHeight = listing.CurHeight + 10f;
            Widgets.EndScrollView();

            Rect closeButtonRect = new Rect(inRect.width - CloseButSize.x - 5f, inRect.height - CloseButSize.y - 5f, CloseButSize.x, CloseButSize.y);
            if (Widgets.ButtonText(closeButtonRect, "CloseButton".Translate()))
            {
                this.Close();
            }
        }

        private void DrawOptions(Listing_Standard listing)
        {
            listing.Gap(6f);

            listing.CheckboxLabeled(
                "AWA_Heuristics_RememberManual".Translate(),
                ref saveData.heuristicsRememberManual,
                "AWA_Heuristics_RememberManual_Tooltip".Translate()
            );
            if (saveData.heuristicsRememberManual)
            {
                Label(listing, "    " + "AWA_Heuristics_MemoryDays".Translate(saveData.heuristicsMemoryDays));
                float days = listing.Slider(saveData.heuristicsMemoryDays, 1f, 60f);
                saveData.heuristicsMemoryDays = Mathf.RoundToInt(days);
            }

            listing.Gap(6f);
            listing.CheckboxLabeled(
                "AWA_Heuristics_AdaptContext".Translate(),
                ref saveData.heuristicsAdaptToContext,
                "AWA_Heuristics_AdaptContext_Tooltip".Translate()
            );
            if (saveData.heuristicsAdaptToContext)
            {
                // Leading spaces indent the dependent options under their parent toggle
                listing.CheckboxLabeled(
                    "    " + "AWA_Heuristics_AutoRefresh".Translate(),
                    ref saveData.heuristicsAutoRefresh,
                    "AWA_Heuristics_AutoRefresh_Tooltip".Translate()
                );
                if (saveData.heuristicsAutoRefresh)
                {
                    Label(listing, "    " + "AWA_Experimental_UpdateFreq".Translate(saveData.heuristicsUpdateFrequencyHours));
                    float freq = listing.Slider((float)saveData.heuristicsUpdateFrequencyHours, 1f, 48f);
                    saveData.heuristicsUpdateFrequencyHours = Mathf.RoundToInt(freq);

                    GUI.color = Color.gray;
                    Label(listing, "    " + "AWA_Experimental_CPUWarning".Translate());
                    GUI.color = Color.white;
                }
            }
        }

        /// <summary>
        /// Shows what has been learned so far, also while the module is off (the data stays in
        /// the save), plus the button to forget it.
        /// </summary>
        private void DrawLearnedStatus(Listing_Standard listing, HeuristicManager manager)
        {
            Label(listing, "AWA_Heuristics_LearnedHeader".Translate());
            if (manager == null) return;

            if (RealTime.LastRealTime >= nextStatusRealTime)
            {
                nextStatusRealTime = RealTime.LastRealTime + 1f;
                try
                {
                    RebuildStatus(manager);
                }
                catch (Exception ex)
                {
                    Log.ErrorOnce($"[Heuristics] Failed to build the learned-data summary: {ex}", 50382117);
                }
            }

            if (!statusHasMap)
            {
                GUI.color = Color.gray;
                Label(listing, "AWA_Heuristics_NoMap".Translate());
                GUI.color = Color.white;
            }
            else
            {
                Label(listing, "AWA_Heuristics_EventCount".Translate(statusEventCount));

                Label(listing, "AWA_Heuristics_ChoiceCount".Translate(statusChoiceCount));
                GUI.color = Color.gray;
                foreach (string line in statusChoiceLines)
                {
                    Label(listing, "    • " + line);
                }
                if (statusChoiceCount > statusChoiceLines.Count)
                {
                    Label(listing, "    " + "AWA_Heuristics_More".Translate(statusChoiceCount - statusChoiceLines.Count));
                }
                GUI.color = Color.white;

                Label(listing, "AWA_Heuristics_AdjustmentsHeader".Translate());
                GUI.color = Color.gray;
                if (statusShiftLines.Count == 0)
                {
                    Label(listing, "    " + "AWA_Heuristics_NoAdjustments".Translate());
                }
                foreach (string line in statusShiftLines)
                {
                    Label(listing, "    • " + line);
                }
                if (statusLearningCount > 0)
                {
                    Label(listing, "    " + "AWA_Heuristics_Learning".Translate(statusLearningCount));
                }
                GUI.color = Color.white;
            }

            listing.Gap();
            Rect clearRect = listing.GetRect(30f);
            clearRect.width = Mathf.Min(clearRect.width, 260f);
            if (Widgets.ButtonText(clearRect, "AWA_Heuristics_ClearButton".Translate()))
            {
                Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation(
                    "AWA_Heuristics_ClearConfirm".Translate(),
                    () =>
                    {
                        manager.ClearAll();
                        nextStatusRealTime = 0f;
                    },
                    destructive: true));
            }
        }

        private void RebuildStatus(HeuristicManager manager)
        {
            statusChoiceLines.Clear();
            statusShiftLines.Clear();
            statusChoiceCount = 0;
            statusLearningCount = 0;

            Map map = Find.CurrentMap;
            statusHasMap = map != null;
            if (!statusHasMap) return;

            statusEventCount = manager.RecordedChangeCount(map);

            // Remembered manual choices that are still being kept
            Dictionary<string, Pawn> pawnsByID = new Dictionary<string, Pawn>();
            foreach (Map anyMap in Find.Maps)
            {
                foreach (Pawn pawn in anyMap.mapPawns.FreeColonists)
                {
                    pawnsByID[pawn.ThingID] = pawn;
                }
            }

            int now = Find.TickManager.TicksGame;
            List<PawnWorkPreference> active = manager.ManualChoices
                .Where(c => c.RemainingDays(saveData.heuristicsMemoryDays, now) > 0f)
                .OrderByDescending(c => c.RemainingDays(saveData.heuristicsMemoryDays, now))
                .ToList();
            statusChoiceCount = active.Count;
            foreach (PawnWorkPreference choice in active.Take(MaxChoiceLines))
            {
                string pawnName = pawnsByID.TryGetValue(choice.pawnID, out Pawn pawn) ? pawn.LabelShortCap : choice.pawnID;
                statusChoiceLines.Add("AWA_Heuristics_ChoiceLine".Translate(
                    pawnName,
                    WorkLabel(choice.workTypeDefName),
                    choice.priority > 0 ? "P" + choice.priority : "AWA_Off".Translate().ToString(),
                    choice.RemainingDays(saveData.heuristicsMemoryDays, now).ToString("F1")));
            }

            // Context nudges that apply right now, strongest first
            foreach (KeyValuePair<string, ContextPattern> pattern in manager.ComputeContextPatterns(map)
                         .OrderByDescending(p => Math.Abs(p.Value.Bias)))
            {
                int shift = pattern.Value.Shift;
                if (shift > 0)
                {
                    statusShiftLines.Add("AWA_Heuristics_ShiftUp".Translate(WorkLabel(pattern.Key)));
                }
                else if (shift < 0)
                {
                    statusShiftLines.Add("AWA_Heuristics_ShiftDown".Translate(WorkLabel(pattern.Key)));
                }
                else if (pattern.Value.evidence >= 0.5f)
                {
                    statusLearningCount++;
                }
            }
        }

        private static string WorkLabel(string workTypeDefName)
        {
            WorkTypeDef def = DefDatabase<WorkTypeDef>.GetNamedSilentFail(workTypeDefName);
            return def != null ? def.labelShort.CapitalizeFirst() : workTypeDefName;
        }
    }
}
