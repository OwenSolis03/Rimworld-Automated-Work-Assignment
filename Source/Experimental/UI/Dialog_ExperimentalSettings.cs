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

        /// <summary>At most this many in-progress learning patterns are listed; the rest are summarized.</summary>
        private const int MaxLearningLines = 6;

        private struct ChoiceItem
        {
            public string pawnID;
            public string workTypeDefName;
            public string label;
        }

        private struct PatternItem
        {
            public string workTypeDefName;
            public string workLabel;
            public string label;
        }

        // The "what has been learned" summary scans every learned event, so it is rebuilt
        // at most once per second instead of every frame.
        private float nextStatusRealTime = 0f;
        private bool statusHasMap;
        private int statusEventCount;
        private int statusChoiceCount;
        private readonly List<ChoiceItem> statusChoiceItems = new List<ChoiceItem>();
        private readonly List<PatternItem> statusShiftItems = new List<PatternItem>();
        private readonly List<PatternItem> statusLearningItems = new List<PatternItem>();
        private int statusLearningCount;
        private bool dirty;

        /// <summary>Returns true once if the user modified or cleared learned data since the last check.</summary>
        internal bool ConsumeDirty()
        {
            if (!dirty) return false;
            dirty = false;
            return true;
        }

        public override Vector2 InitialSize => new Vector2(620f, 640f);

        /// <summary>No margin while the [LFS] UI Rethemed frame is drawn: it pads its own content.</summary>
        protected override float Margin => Skin.WindowMargin(base.Margin);

        /// <summary>Window title, shown by the vanilla window or the [LFS] UI Rethemed frame.</summary>
        private readonly string title;

        /// <summary>
        /// True when drawn as a section of <see cref="Dialog_AWASettings"/> instead of as its own window:
        /// no close button, the settings window has its own.
        /// </summary>
        private readonly bool embedded;

        public Dialog_ExperimentalSettings(AutomatedWork_SaveData saveData, bool embedded = false)
        {
            this.embedded = embedded;
            this.saveData = saveData;
            forcePause = true;
            doCloseX = true;
            closeOnClickedOutside = true;
            absorbInputAroundWindow = true;
            draggable = true;
            resizeable = true;
            title = "AWA_Experimental_WindowTitle".Translate();
            Skin.ApplyWindowFlags(this, title);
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
            Skin.DoWindow(this, inRect, title, title, DrawContents);
        }

        /// <summary>Draws the settings inside another window (see <see cref="embedded"/>).</summary>
        internal void DrawEmbedded(Rect rect) => DrawContents(rect);

        private void DrawContents(Rect inRect)
        {
            // Keep content clear of the bottom close button so they never overlap.
            float footerHeight = embedded ? 0f : CloseButSize.y + 10f;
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

            Skin.CheckboxLabeled(listing,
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

            if (embedded) return;
            Rect closeButtonRect = new Rect(inRect.width - CloseButSize.x - 5f, inRect.height - CloseButSize.y - 5f, CloseButSize.x, CloseButSize.y);
            if (Skin.Button(closeButtonRect, "CloseButton".Translate()))
            {
                this.Close();
            }
        }

        private void DrawOptions(Listing_Standard listing)
        {
            listing.Gap(6f);

            Skin.CheckboxLabeled(listing,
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
            Skin.CheckboxLabeled(listing,
                "AWA_Heuristics_AdaptContext".Translate(),
                ref saveData.heuristicsAdaptToContext,
                "AWA_Heuristics_AdaptContext_Tooltip".Translate()
            );
            if (saveData.heuristicsAdaptToContext)
            {
                // Leading spaces indent the dependent options under their parent toggle
                Skin.CheckboxLabeled(listing,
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
                for (int i = 0; i < statusChoiceItems.Count; i++)
                {
                    ChoiceItem item = statusChoiceItems[i];
                    if (DrawRemovableRow(listing, "    • " + item.label, "AWA_Heuristics_ForgetChoice_Tooltip".Translate()))
                    {
                        if (manager.ForgetManualChoice(item.pawnID, item.workTypeDefName))
                        {
                            nextStatusRealTime = 0f;
                            dirty = true;
                        }
                    }
                }
                if (statusChoiceCount > statusChoiceItems.Count)
                {
                    GUI.color = Color.gray;
                    Label(listing, "    " + "AWA_Heuristics_More".Translate(statusChoiceCount - statusChoiceItems.Count));
                    GUI.color = Color.white;
                }

                Label(listing, "AWA_Heuristics_AdjustmentsHeader".Translate());
                if (statusShiftItems.Count == 0)
                {
                    GUI.color = Color.gray;
                    Label(listing, "    " + "AWA_Heuristics_NoAdjustments".Translate());
                    GUI.color = Color.white;
                }
                for (int i = 0; i < statusShiftItems.Count; i++)
                {
                    PatternItem item = statusShiftItems[i];
                    if (DrawRemovableRow(listing, "    • " + item.label, "AWA_Heuristics_ForgetPattern_Tooltip".Translate(item.workLabel)))
                    {
                        if (manager.ForgetWorkTypePatterns(Find.CurrentMap, item.workTypeDefName) > 0)
                        {
                            nextStatusRealTime = 0f;
                            dirty = true;
                        }
                    }
                }
                if (statusLearningCount > 0)
                {
                    GUI.color = Color.gray;
                    Label(listing, "    " + "AWA_Heuristics_Learning".Translate(statusLearningCount));
                    GUI.color = Color.white;
                    for (int i = 0; i < statusLearningItems.Count; i++)
                    {
                        PatternItem item = statusLearningItems[i];
                        if (DrawRemovableRow(listing, "        • " + item.label, "AWA_Heuristics_ForgetPattern_Tooltip".Translate(item.workLabel)))
                        {
                            if (manager.ForgetWorkTypePatterns(Find.CurrentMap, item.workTypeDefName) > 0)
                            {
                                nextStatusRealTime = 0f;
                                dirty = true;
                            }
                        }
                    }
                    if (statusLearningCount > statusLearningItems.Count)
                    {
                        GUI.color = Color.gray;
                        Label(listing, "        " + "AWA_Heuristics_More".Translate(statusLearningCount - statusLearningItems.Count));
                        GUI.color = Color.white;
                    }
                }
            }

            listing.Gap();
            Rect clearRect = listing.GetRect(30f);
            clearRect.width = Mathf.Min(clearRect.width, 260f);
            if (Skin.Button(clearRect, "AWA_Heuristics_ClearButton".Translate()))
            {
                Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation(
                    "AWA_Heuristics_ClearConfirm".Translate(),
                    () =>
                    {
                        manager.ClearAll();
                        nextStatusRealTime = 0f;
                        dirty = true;
                    },
                    destructive: true));
            }
        }

        /// <summary>Draws a gray summary line with a small delete button on the right.</summary>
        private static bool DrawRemovableRow(Listing_Standard listing, string text, string deleteTooltip)
        {
            const float iconSize = 20f;
            const float gap = 6f;
            float textWidth = Mathf.Max(40f, listing.ColumnWidth - iconSize - gap);
            float height = Mathf.Max(22f, Text.CalcHeight(text, textWidth));
            Rect row = listing.GetRect(height);
            Rect labelRect = new Rect(row.x, row.y, textWidth, row.height);
            Rect buttonRect = new Rect(row.xMax - iconSize, row.y + (row.height - iconSize) * 0.5f, iconSize, iconSize);

            Color prev = GUI.color;
            GUI.color = Color.gray;
            Widgets.Label(labelRect, text);
            GUI.color = prev;

            bool clicked = Skin.DeleteButton(buttonRect, deleteTooltip);
            listing.Gap(listing.verticalSpacing);
            return clicked;
        }

        private void RebuildStatus(HeuristicManager manager)
        {
            statusChoiceItems.Clear();
            statusShiftItems.Clear();
            statusLearningItems.Clear();
            statusChoiceCount = 0;
            statusLearningCount = 0;

            Map map = Find.CurrentMap;
            statusHasMap = map != null;
            if (!statusHasMap) return;

            statusEventCount = manager.RecordedChangeCount(map);

            // Resolve colonist names across all maps and caravans so traveling colonists don't show raw ThingIDs
            Dictionary<string, Pawn> pawnsByID = new Dictionary<string, Pawn>();
#if RIMWORLD_1_5
            foreach (Pawn pawn in PawnsFinder.AllMapsCaravansAndTravelingTransportPods_Alive_Colonists)
#else
            foreach (Pawn pawn in PawnsFinder.AllMapsCaravansAndTravellingTransporters_Alive_Colonists)
#endif
            {
                if (pawn != null) pawnsByID[pawn.ThingID] = pawn;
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
                string label = "AWA_Heuristics_ChoiceLine".Translate(
                    pawnName,
                    WorkLabel(choice.workTypeDefName),
                    choice.priority > 0 ? "P" + choice.priority : "AWA_Off".Translate().ToString(),
                    choice.RemainingDays(saveData.heuristicsMemoryDays, now).ToString("F1"));
                statusChoiceItems.Add(new ChoiceItem
                {
                    pawnID = choice.pawnID,
                    workTypeDefName = choice.workTypeDefName,
                    label = label
                });
            }

            // Context nudges that apply right now, strongest first, plus in-progress learning patterns
            foreach (KeyValuePair<string, ContextPattern> pattern in manager.ComputeContextPatterns(map)
                         .OrderByDescending(p => Math.Abs(p.Value.Bias)))
            {
                string workLabel = WorkLabel(pattern.Key);
                int shift = pattern.Value.Shift;
                if (shift > 0)
                {
                    statusShiftItems.Add(new PatternItem
                    {
                        workTypeDefName = pattern.Key,
                        workLabel = workLabel,
                        label = "AWA_Heuristics_ShiftUp".Translate(workLabel)
                    });
                }
                else if (shift < 0)
                {
                    statusShiftItems.Add(new PatternItem
                    {
                        workTypeDefName = pattern.Key,
                        workLabel = workLabel,
                        label = "AWA_Heuristics_ShiftDown".Translate(workLabel)
                    });
                }
                else if (pattern.Value.evidence >= 0.5f)
                {
                    statusLearningCount++;
                    if (statusLearningItems.Count < MaxLearningLines)
                    {
                        statusLearningItems.Add(new PatternItem
                        {
                            workTypeDefName = pattern.Key,
                            workLabel = workLabel,
                            label = "AWA_Heuristics_LearningLine".Translate(
                                workLabel,
                                pattern.Value.evidence.ToString("F1"),
                                ContextPattern.MinEvidence.ToString("F1"))
                        });
                    }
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
