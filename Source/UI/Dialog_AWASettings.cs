using System;
using System.Collections.Generic;
using System.Linq;
using Automated_Work_Assignment.Experimental.Heuristics;
using Automated_Work_Assignment.Experimental.UI;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.Sound;

namespace Automated_Work_Assignment
{
    /// <summary>
    /// Standalone settings window for Automated Work Assignment: a sidebar with the sections and the
    /// assignment mode, a compact table with one row per job (how many, priority, backup, passion and
    /// how well it is covered), and a panel for the selected job with a preview of who the next refresh
    /// puts on it, its skill rules and its excluded colonists. Drawn with [LFS] UI Rethemed's style when
    /// that mod is active (see <see cref="Skin"/>), with vanilla widgets otherwise.
    /// Window position and size persist across open/close within a session.
    /// </summary>
    public class Dialog_AWASettings : Window
    {
        private enum Section { Jobs, Rules, Excluded, Experimental }

        // --- Layout ---
        private static readonly Vector2 DefaultSize = new Vector2(1400f, 820f);
        private static readonly Vector2 MinSize = new Vector2(1100f, 600f);
        private const float Gap = 8f;
        private const float TopBarHeight = 34f;
        private const float SidebarWidth = 200f;
        private const float DetailWidth = 340f;
        private const float RowHeight = 40f;
        private const float HeaderHeight = 26f;
        private const float ToggleColumn = 26f;
        private const float AssignedColumn = 104f;
        private const float CountColumn = 150f;
        private const float PriorityColumn = 100f;
        private const float BackupColumn = 100f;
        private const float PassionColumn = 96f;
        private const int MaxCoverageSquares = 10;

        // --- State kept across open/close within a session ---
        private static Rect? savedWindowRect = null;
        private static Section section = Section.Jobs;
        private static string selectedJob = null;
        private static List<WorkTypeDef> cachedRelevantWorkTypes = null;

        private string search = string.Empty;
        private Vector2 jobsScroll = Vector2.zero;
        private Vector2 detailScroll = Vector2.zero;
        private Vector2 rulesScroll = Vector2.zero;
        private Vector2 excludedScroll = Vector2.zero;
        private float detailHeight = 600f;
        private float rulesHeight = 800f;
        private readonly float[] cardHeights = new float[4];
        private Dialog_ExperimentalSettings experimental;

        // --- Preview: what the next refresh would do, rebuilt at most once a second or after an edit ---
        private readonly Dictionary<WorkTypeDef, WorkAssigner.WorkTypePlan> plans = new Dictionary<WorkTypeDef, WorkAssigner.WorkTypePlan>();
        private float plansRealTime = -10f;
        private bool plansDirty = true;

        /// <summary>
        /// Value of the global UI Rethemed toggle when the window opened, so settings are only written if it changed.
        /// </summary>
        private readonly bool useRethemedStyleAtOpen;

        public override Vector2 InitialSize => DefaultSize;

        /// <summary>No margin while the [LFS] UI Rethemed frame is drawn: it pads its own content.</summary>
        protected override float Margin => Skin.WindowMargin(base.Margin);

        /// <summary>
        /// Initializes the window with RimWorld-standard properties.
        /// </summary>
        public Dialog_AWASettings()
        {
            doCloseButton = false;
            absorbInputAroundWindow = false;
            closeOnClickedOutside = false;
            draggable = true;
            resizeable = true;
            Skin.ApplyWindowFlags(this, null);
            useRethemedStyleAtOpen = AutomatedWorkAssignmentMod.Settings?.useRethemedStyle ?? true;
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
        /// Saves window position/size on close, and the global settings if they changed.
        /// </summary>
        public override void PostClose()
        {
            savedWindowRect = windowRect;
            if (AutomatedWorkAssignmentMod.Settings != null && AutomatedWorkAssignmentMod.Settings.useRethemedStyle != useRethemedStyleAtOpen)
            {
                LoadedModManager.GetMod<AutomatedWorkAssignmentMod>()?.WriteSettings();
            }
            base.PostClose();
        }

        /// <summary>
        /// Draws the window, in the [LFS] UI Rethemed frame when that style is on.
        /// </summary>
        public override void DoWindowContents(Rect inRect)
        {
            Skin.DoWindow(this, inRect, "AWA_SettingsCategory".Translate(), null, DrawContents);
        }

        private void DrawContents(Rect inRect)
        {
            // Enforce minimum window size
            if (windowRect.width < MinSize.x) windowRect.width = MinSize.x;
            if (windowRect.height < MinSize.y) windowRect.height = MinSize.y;

            var saveData = AutomatedWorkAssignmentMod.CurrentData;
            // If no save data is available (e.g., main menu), display a warning.
            if (saveData == null)
            {
                Widgets.Label(inRect, "AWA_LoadSaveFirst".Translate());
                return;
            }

            try
            {
                DrawTopBar(new Rect(inRect.x, inRect.y, inRect.width, TopBarHeight), saveData);
                Rect body = new Rect(inRect.x, inRect.y + TopBarHeight + Gap, inRect.width, inRect.height - TopBarHeight - Gap);
                DrawSidebar(new Rect(body.x, body.y, SidebarWidth, body.height), saveData);
                Rect main = new Rect(body.x + SidebarWidth + Gap, body.y, body.width - SidebarWidth - Gap, body.height);
                switch (section)
                {
                    case Section.Jobs: DrawJobs(main, saveData); break;
                    case Section.Rules: DrawRules(main, saveData); break;
                    case Section.Excluded: DrawExcluded(main, saveData); break;
                    case Section.Experimental: DrawExperimental(main, saveData); break;
                }
            }
            catch (Exception ex)
            {
                Log.ErrorOnce($"[AutoWork] Exception drawing the settings window: {ex}", 47120933);
            }
            finally
            {
                GUI.color = Color.white;
                Text.Font = GameFont.Small;
                Text.Anchor = TextAnchor.UpperLeft;
            }
        }

        // ================================================================
        // Top bar and sidebar
        // ================================================================

        private void DrawTopBar(Rect rect, AutomatedWork_SaveData saveData)
        {
            // The themed frame already shows the title in its title bar
            if (!Skin.Themed)
            {
                Text.Font = GameFont.Medium;
                Text.Anchor = TextAnchor.MiddleLeft;
                Widgets.Label(new Rect(rect.x, rect.y, rect.width / 2f, rect.height), "AWA_SettingsCategory".Translate());
                Text.Anchor = TextAnchor.UpperLeft;
                Text.Font = GameFont.Small;
            }

            float x = rect.xMax;
            string refreshLabel = "AWA_RefreshButton".Translate();
            float refreshWidth = Skin.ButtonWidth(refreshLabel) + 10f;
            x -= refreshWidth;
            bool canRefresh = saveData.modEnabled;
            if (Skin.Button(new Rect(x, rect.y + 2f, refreshWidth, rect.height - 4f), refreshLabel,
                    canRefresh ? null : "AWA_RefreshDisabledTooltip".Translate().ToString(), active: canRefresh))
            {
                WorkAssigner.RefreshAssignments();
                plansDirty = true;
            }

            string toggleLabel = saveData.modEnabled ? "AWA_ModOn".Translate() : "AWA_ModOff".Translate();
            float toggleWidth = Mathf.Max(Skin.ButtonWidth("AWA_ModOn".Translate()), Skin.ButtonWidth("AWA_ModOff".Translate())) + 10f;
            x -= toggleWidth + Gap;
            Rect toggleRect = new Rect(x, rect.y + 2f, toggleWidth, rect.height - 4f);
            if (Skin.StateButton(toggleRect, toggleLabel, saveData.modEnabled))
            {
                saveData.modEnabled = !saveData.modEnabled;
                if (saveData.modEnabled) WorkAssigner.RefreshAssignments();
                plansDirty = true;
            }
            TooltipHandler.TipRegion(toggleRect, "AWA_EnableModTooltip".Translate());
        }

        private void DrawSidebar(Rect rect, AutomatedWork_SaveData saveData)
        {
            Skin.Section(rect);
            Rect inner = rect.ContractedBy(8f);
            float y = inner.y;

            int excludedCount = saveData.excludedPawnIDs?.Count ?? 0;
            var items = new (Section section, string label)[]
            {
                (Section.Jobs, "AWA_Nav_Jobs".Translate()),
                (Section.Rules, "AWA_Nav_Rules".Translate()),
                (Section.Excluded, "AWA_Nav_Excluded".Translate(excludedCount)),
                (Section.Experimental, "AWA_Nav_Experimental".Translate()),
            };
            foreach (var item in items)
            {
                if (Skin.NavItem(new Rect(inner.x, y, inner.width, 34f), item.label, section == item.section))
                {
                    section = item.section;
                    SoundDefOf.Click.PlayOneShotOnCamera();
                }
                y += 36f;
            }

            y += 6f;
            Widgets.DrawBoxSolid(new Rect(inner.x, y, inner.width, 1f), Skin.Line);
            y += 10f;
            SmallCaps(new Rect(inner.x + 4f, y, inner.width, 20f), "AWA_HowItDecides".Translate());
            y += 22f;

            var modes = new (AutomatedWork_SaveData.AssignmentMode mode, string label, string tip)[]
            {
                (AutomatedWork_SaveData.AssignmentMode.Simple, "AWA_AssignmentMode_Simple".Translate(), "AWA_AssignmentMode_Simple_Tooltip".Translate()),
                (AutomatedWork_SaveData.AssignmentMode.Expert, "AWA_AssignmentMode_Expert".Translate(), "AWA_AssignmentMode_Expert_Tooltip".Translate()),
                (AutomatedWork_SaveData.AssignmentMode.Hybrid, "AWA_AssignmentMode_Hybrid".Translate(), "AWA_AssignmentMode_Hybrid_Tooltip".Translate()),
                (AutomatedWork_SaveData.AssignmentMode.Optimized, "AWA_AssignmentMode_Optimized".Translate(), "AWA_AssignmentMode_Optimized_Tooltip".Translate()),
            };
            foreach (var mode in modes)
            {
                if (Skin.Choice(new Rect(inner.x, y, inner.width, 30f), mode.label, saveData.assignmentMode == mode.mode, mode.tip))
                {
                    saveData.assignmentMode = mode.mode;
                    plansDirty = true;
                }
                y += 34f;
            }

            // Why the priorities go past 4
            int max = WorkSettingValues.MaxPriority;
            if (max > LfsWork.VanillaMax)
            {
                string note = "AWA_LfsRangeNote".Translate(max);
                Text.Font = GameFont.Tiny;
                float height = Text.CalcHeight(note, inner.width);
                GUI.color = Skin.TextBlue;
                Widgets.Label(new Rect(inner.x + 4f, inner.yMax - height, inner.width - 4f, height), note);
                GUI.color = Color.white;
                Text.Font = GameFont.Small;
            }
        }

        // ================================================================
        // Jobs: table + detail panel
        // ================================================================

        /// <summary>The job rows: one per work type, or per group when similar ones are combined.</summary>
        private static List<List<WorkTypeDef>> JobGroups(AutomatedWork_SaveData saveData)
        {
            if (cachedRelevantWorkTypes == null)
            {
                cachedRelevantWorkTypes = DefDatabase<WorkTypeDef>.AllDefsListForReading
                    .Where(WorkAssigner.IsManagedWorkType)
                    .OrderBy(wtd => wtd.labelShort)
                    .ToList();
            }
            List<WorkTypeDef> relevant = cachedRelevantWorkTypes;
            if (!saveData.combineSimilarWorkTypes)
            {
                return relevant.Select(w => new List<WorkTypeDef> { w }).ToList();
            }

            // Note: Visual consolidation only. Save data still writes per underlying WorkTypeDef.
            var plantsGroup = relevant.Where(w => w.defName == "Growing" || w.defName == "PlantCutting").ToList();
            var craftingGroup = relevant.Where(w => w.defName == "Smithing" || w.defName == "Tailoring" || w.defName == "Crafting").ToList();
            HashSet<WorkTypeDef> grouped = new HashSet<WorkTypeDef>(plantsGroup.Concat(craftingGroup));
            var groups = new List<List<WorkTypeDef>>();
            foreach (var wt in relevant)
            {
                if (!grouped.Contains(wt)) groups.Add(new List<WorkTypeDef> { wt });
                else if (plantsGroup.Count > 0 && plantsGroup[0] == wt) groups.Add(plantsGroup);
                else if (craftingGroup.Count > 0 && craftingGroup[0] == wt) groups.Add(craftingGroup);
            }
            return groups;
        }

        private static string GroupLabel(List<WorkTypeDef> group) =>
            string.Join(" / ", group.Select(w => w.labelShort.CapitalizeFirst()));

        private static string SkillLabel(WorkTypeDef workType) =>
            workType.relevantSkills != null && workType.relevantSkills.Count > 0
                ? string.Join(", ", workType.relevantSkills.Select(s => s.LabelCap.ToString()))
                : "AWA_NoSkill".Translate().ToString();

        private static bool IsManaged(AutomatedWork_SaveData saveData, WorkTypeDef workType) =>
            !(saveData.excludedWorkTypeDefNames?.Contains(workType.defName) ?? false);

        private void RefreshPlans(AutomatedWork_SaveData saveData)
        {
            if (!plansDirty && RealTime.LastRealTime < plansRealTime + 1f) return;
            plansDirty = false;
            plansRealTime = RealTime.LastRealTime;
            plans.Clear();
            try
            {
                saveData.SyncPriorityScale();
                ModDetector.EnsureReflectionInitialized();
                var expertManager = Current.Game?.GetComponent<ExpertModeRuleManager>();
                HeuristicAdjustments heuristics = null;
                if (saveData.enableExperimentalHeuristics && Find.CurrentMap != null)
                {
                    heuristics = Current.Game.GetComponent<HeuristicManager>()?.PreviewAdjustments(Find.CurrentMap, saveData);
                }
                if (saveData.assignmentMode == AutomatedWork_SaveData.AssignmentMode.Optimized)
                {
                    Dictionary<WorkTypeDef, WorkAssigner.WorkTypePlan> optimized = ColonyOptimizer.PlanAllWorkTypes(
                        cachedRelevantWorkTypes ?? new List<WorkTypeDef>(), saveData, heuristics, commitUnfinishedLocks: false);
                    foreach (KeyValuePair<WorkTypeDef, WorkAssigner.WorkTypePlan> kv in optimized)
                    {
                        plans[kv.Key] = kv.Value;
                    }
                }
                else
                {
                    foreach (WorkTypeDef workType in cachedRelevantWorkTypes ?? new List<WorkTypeDef>())
                    {
                        plans[workType] = WorkAssigner.PlanWorkType(workType, saveData, expertManager, heuristics);
                    }
                }
            }
            catch (Exception ex)
            {
                Log.ErrorOnce($"[AutoWork] Exception building the assignment preview: {ex}", 47120934);
            }
        }

        private WorkAssigner.WorkTypePlan PlanOf(WorkTypeDef workType) =>
            workType != null && plans.TryGetValue(workType, out var plan) ? plan : null;

        private void DrawJobs(Rect rect, AutomatedWork_SaveData saveData)
        {
            List<List<WorkTypeDef>> groups = JobGroups(saveData);
            RefreshPlans(saveData);

            List<List<WorkTypeDef>> shown = search.NullOrEmpty()
                ? groups
                : groups.Where(g => GroupLabel(g).IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            if (selectedJob == null || !groups.Any(g => g[0].defName == selectedJob))
            {
                selectedJob = groups.FirstOrDefault()?[0].defName;
            }

            // Toolbar: search + coverage summary
            Rect toolbar = new Rect(rect.x, rect.y, rect.width, 30f);
            Skin.SearchField(new Rect(toolbar.x, toolbar.y, Mathf.Min(260f, toolbar.width / 3f), toolbar.height), ref search, "AWA_SearchJobs".Translate());

            int covered = 0, uncovered = 0;
            foreach (var group in groups)
            {
                if (!IsManaged(saveData, group[0])) continue;
                var plan = PlanOf(group[0]);
                if (plan != null && plan.requested > 0 && plan.assigned == 0) uncovered++;
                else covered++;
            }
            int colonists = WorkAssigner.GetEligibleColonistCount(saveData);
            float px = toolbar.xMax;
            px = DrawPill(px, toolbar, "AWA_Pill_Colonists".Translate(colonists), Color.white, Skin.Line);
            px = DrawPill(px, toolbar, "AWA_Pill_Uncovered".Translate(uncovered),
                uncovered > 0 ? Skin.TextRed : Skin.TextDim, uncovered > 0 ? new Color32(0x40, 0x2C, 0x2E, 0xFF) : (Color)Skin.Line);
            DrawPill(px, toolbar, "AWA_Pill_Covered".Translate(covered), Skin.TextGreen, new Color32(0x2C, 0x40, 0x30, 0xFF));

            Rect content = new Rect(rect.x, toolbar.yMax + Gap, rect.width, rect.height - toolbar.height - Gap);
            Rect tableRect = new Rect(content.x, content.y, content.width - DetailWidth - Gap, content.height);
            Rect detailRect = new Rect(tableRect.xMax + Gap, content.y, DetailWidth, content.height);

            DrawTable(tableRect, shown, saveData);
            var selectedGroup = groups.FirstOrDefault(g => g[0].defName == selectedJob);
            DrawDetail(detailRect, selectedGroup, saveData);
        }

        /// <summary>Draws a pill right-aligned at <paramref name="right"/>; returns where the next one ends.</summary>
        private static float DrawPill(float right, Rect row, string text, Color textColor, Color background)
        {
            float width = Skin.PillWidth(text);
            Skin.Pill(new Rect(right - width, row.y + 2f, width, row.height - 4f), text, textColor, background);
            return right - width - 6f;
        }

        private struct Columns
        {
            public Rect toggle, name, assigned, count, priority, backup, passion;
        }

        private static Columns ColumnsFor(Rect row)
        {
            float fixedWidth = ToggleColumn + AssignedColumn + CountColumn + PriorityColumn + BackupColumn + PassionColumn + Gap * 6f;
            float nameWidth = Mathf.Max(110f, row.width - fixedWidth - 12f);
            float x = row.x + 6f;
            Columns c;
            c.toggle = new Rect(x, row.y, ToggleColumn, row.height); x += ToggleColumn + Gap;
            c.name = new Rect(x, row.y, nameWidth, row.height); x += nameWidth + Gap;
            c.assigned = new Rect(x, row.y, AssignedColumn, row.height); x += AssignedColumn + Gap;
            c.count = new Rect(x, row.y, CountColumn, row.height); x += CountColumn + Gap;
            c.priority = new Rect(x, row.y, PriorityColumn, row.height); x += PriorityColumn + Gap;
            c.backup = new Rect(x, row.y, BackupColumn, row.height); x += BackupColumn + Gap;
            c.passion = new Rect(x, row.y, PassionColumn, row.height);
            return c;
        }

        private void DrawTable(Rect rect, List<List<WorkTypeDef>> groups, AutomatedWork_SaveData saveData)
        {
            Skin.Section(rect);
            Rect inner = rect.ContractedBy(4f);

            // Header
            Columns head = ColumnsFor(new Rect(inner.x, inner.y, inner.width - 16f, HeaderHeight));
            SmallCaps(head.name, "AWA_Col_Job".Translate());
            SmallCaps(head.assigned, "AWA_Col_Assigned".Translate(), "AWA_Col_Assigned_Tooltip".Translate());
            SmallCaps(head.count, "AWA_Col_HowMany".Translate(), "AWA_ToggleCountModeTooltip".Translate());
            SmallCaps(head.priority, "AWA_Col_Priority".Translate());
            SmallCaps(head.backup, "AWA_Col_Backup".Translate(), "AWA_BackupPriority_Tooltip".Translate(WorkSettingValues.MaxPriority));
            SmallCaps(head.passion, "AWA_Col_Passion".Translate(), "AWA_PassionWeight_Tooltip".Translate());
            Widgets.DrawBoxSolid(new Rect(inner.x, inner.y + HeaderHeight, inner.width, 1f), Skin.Line);

            Rect outRect = new Rect(inner.x, inner.y + HeaderHeight + 2f, inner.width, inner.height - HeaderHeight - 2f);
            Rect viewRect = new Rect(0f, 0f, outRect.width - 16f, groups.Count * RowHeight);
            int eligible = WorkAssigner.GetEligibleColonistCount(saveData);
            Widgets.BeginScrollView(outRect, ref jobsScroll, viewRect);
            try
            {
                for (int i = 0; i < groups.Count; i++)
                {
                    Rect row = new Rect(0f, i * RowHeight, viewRect.width, RowHeight);
                    try
                    {
                        DrawJobRow(row, groups[i], i, eligible, saveData);
                    }
                    catch (Exception ex)
                    {
                        Log.ErrorOnce($"[AutoWork] Exception drawing row for '{groups[i]?[0]?.defName ?? "NULL"}': {ex}", (groups[i]?[0]?.defName ?? "").GetHashCode() ^ 47120935);
                    }
                }
            }
            finally
            {
                Widgets.EndScrollView();
            }
        }

        private void DrawJobRow(Rect row, List<WorkTypeDef> group, int index, int eligible, AutomatedWork_SaveData saveData)
        {
            WorkTypeDef workType = group[0];
            WorkSettingValues setting = saveData.GetWorkSetting(workType.defName);
            bool managed = IsManaged(saveData, workType);
            bool selected = workType.defName == selectedJob;
            int max = WorkSettingValues.MaxPriority;

            if (selected) Skin.Selected(row);
            else if (index % 2 == 1) Widgets.DrawLightHighlight(row);
            Columns c = ColumnsFor(row);

            // Selecting: anywhere on the name
            Widgets.DrawHighlightIfMouseover(c.name);
            if (Widgets.ButtonInvisible(c.name))
            {
                selectedJob = workType.defName;
                detailScroll = Vector2.zero;
                SoundDefOf.Click.PlayOneShotOnCamera();
            }

            // Include toggle
            bool include = managed;
            Rect box = new Rect(c.toggle.x, c.toggle.center.y - 10f, 20f, 20f);
            Skin.Checkbox(box, ref include);
            TooltipHandler.TipRegion(box, "AWA_IncludeTaskTooltip".Translate());
            if (include != managed)
            {
                foreach (var wt in group)
                {
                    if (include) saveData.excludedWorkTypeDefNames?.Remove(wt.defName);
                    else
                    {
                        if (saveData.excludedWorkTypeDefNames == null) saveData.excludedWorkTypeDefNames = new List<string>();
                        if (!saveData.excludedWorkTypeDefNames.Contains(wt.defName)) saveData.excludedWorkTypeDefNames.Add(wt.defName);
                    }
                }
                plansDirty = true;
            }

            if (!managed) GUI.color = new Color(1f, 1f, 1f, 0.55f);

            // Name + skill
            Text.Anchor = TextAnchor.LowerLeft;
            Widgets.Label(new Rect(c.name.x, c.name.y, c.name.width, c.name.height / 2f + 2f), GroupLabel(group).Truncate(c.name.width));
            Text.Font = GameFont.Tiny;
            Text.Anchor = TextAnchor.UpperLeft;
            Color nameColor = GUI.color;
            GUI.color = new Color(Skin.TextFaint.r, Skin.TextFaint.g, Skin.TextFaint.b, nameColor.a);
            Widgets.Label(new Rect(c.name.x, c.name.center.y + 1f, c.name.width, c.name.height / 2f), SkillLabel(workType).Truncate(c.name.width));
            GUI.color = nameColor;
            Text.Font = GameFont.Small;
            if (group.Count > 1) TooltipHandler.TipRegion(c.name, "AWA_CombinedRow_Tooltip".Translate());

            // Assigned
            WorkAssigner.WorkTypePlan plan = PlanOf(workType);
            DrawAssigned(c.assigned, plan, managed);

            bool optimized = saveData.assignmentMode == AutomatedWork_SaveData.AssignmentMode.Optimized;
            if (optimized)
            {
                string autoTip = "AWA_Optimized_AutoManaged_Tooltip".Translate();
                string autoLabel = "AWA_Auto".Translate();
                string countAuto = plan != null ? $"{autoLabel} ({plan.requested})" : autoLabel;
                Skin.Chip(new Rect(c.count.x + 12f, c.count.center.y - 12f, c.count.width - 24f, 24f), countAuto, Skin.Line);
                TooltipHandler.TipRegion(c.count, autoTip);
                Skin.Chip(new Rect(c.priority.x + 16f, c.priority.center.y - 12f, c.priority.width - 32f, 24f), autoLabel, Skin.Line);
                TooltipHandler.TipRegion(c.priority, autoTip);
                Skin.Chip(new Rect(c.backup.x + 16f, c.backup.center.y - 12f, c.backup.width - 32f, 24f), autoLabel, Skin.Line);
                TooltipHandler.TipRegion(c.backup, autoTip);
            }
            else
            {
                // How many
                Rect modeRect = new Rect(c.count.x, c.count.center.y - 12f, 26f, 24f);
                if (Skin.Button(modeRect, setting.usePercentage ? "%" : "N", "AWA_ToggleCountModeTooltip".Translate()))
                {
                    bool usePercentage = !setting.usePercentage;
                    foreach (var wt in group) saveData.GetWorkSetting(wt.defName).usePercentage = usePercentage;
                    plansDirty = true;
                }
                Rect countStepper = new Rect(modeRect.xMax + 4f, c.count.y, c.count.width - modeRect.width - 4f, c.count.height);
                string countText = setting.usePercentage ? setting.percentage.ToStringPercent() : setting.count.ToString();
                int countDelta = Skin.Stepper(countStepper, countText, Skin.Gray);
                if (countDelta != 0)
                {
                    foreach (var wt in group)
                    {
                        var ws = saveData.GetWorkSetting(wt.defName);
                        if (ws.usePercentage) ws.percentage = Mathf.Clamp01(Mathf.Round((ws.percentage + countDelta * 0.05f) * 20f) / 20f);
                        else ws.count = Mathf.Clamp(ws.count + countDelta, 0, Mathf.Max(eligible, ws.count));
                    }
                    plansDirty = true;
                }

                // Priority (P1 = most urgent)
                int priorityDelta = Skin.Stepper(c.priority, "P" + setting.priority, Skin.PriorityColor(setting.priority, max), "AWA_PriorityStepper_Tooltip".Translate());
                if (priorityDelta != 0)
                {
                    foreach (var wt in group)
                    {
                        var ws = saveData.GetWorkSetting(wt.defName);
                        ws.priority = Mathf.Clamp(ws.priority + priorityDelta, 1, max);
                        if (ws.primaryBandBottom < ws.priority) ws.primaryBandBottom = ws.priority;
                    }
                    plansDirty = true;
                }

                // Backup (0 = off)
                string backupText = setting.fallbackPriority > 0 ? "P" + setting.fallbackPriority : "AWA_Off".Translate().ToString();
                int backupDelta = Skin.Stepper(c.backup, backupText, Skin.PriorityColor(setting.fallbackPriority, max), "AWA_BackupPriority_Tooltip".Translate(max));
                if (backupDelta != 0)
                {
                    foreach (var wt in group)
                    {
                        var ws = saveData.GetWorkSetting(wt.defName);
                        ws.fallbackPriority = Mathf.Clamp(ws.fallbackPriority + backupDelta, 0, max);
                        if (ws.backupBandBottom < ws.fallbackPriority) ws.backupBandBottom = ws.fallbackPriority;
                    }
                    plansDirty = true;
                }
            }

            // Passion weight (read-only while one global weight is used)
            if (saveData.useMasterPassion)
            {
                Skin.Chip(new Rect(c.passion.x + 22f, c.passion.center.y - 12f, c.passion.width - 44f, 24f),
                    "AWA_Passion_Global".Translate(), Skin.Line);
                TooltipHandler.TipRegion(c.passion, "AWA_MasterPassionActiveLabel".Translate(saveData.masterPassionWeight.ToString("F1")));
            }
            else
            {
                int passionDelta = Skin.Stepper(c.passion, "×" + setting.passionWeight.ToString("F1"),
                    setting.passionWeight >= 1.5f ? Skin.Yellow : Skin.Gray, "AWA_PassionWeight_Tooltip".Translate());
                if (passionDelta != 0)
                {
                    foreach (var wt in group)
                    {
                        var ws = saveData.GetWorkSetting(wt.defName);
                        ws.passionWeight = Mathf.Clamp(Mathf.Round((ws.passionWeight + passionDelta * 0.5f) * 2f) / 2f, 0f, 3f);
                    }
                    plansDirty = true;
                }
            }

            GUI.color = Color.white;
        }

        /// <summary>Coverage: one square per colonist asked for, filled when someone gets the job, plus a short reason.</summary>
        private static void DrawAssigned(Rect rect, WorkAssigner.WorkTypePlan plan, bool managed)
        {
            Text.Font = GameFont.Tiny;
            Rect textRect = new Rect(rect.x, rect.center.y, rect.width, rect.height / 2f);
            if (!managed || plan == null)
            {
                GUI.color = Skin.TextFaint;
                Widgets.Label(textRect, "AWA_Assigned_Manual".Translate());
                GUI.color = Color.white;
                Text.Font = GameFont.Small;
                return;
            }

            int squares = Mathf.Min(plan.requested, MaxCoverageSquares);
            for (int i = 0; i < squares; i++)
            {
                Widgets.DrawBoxSolid(new Rect(rect.x + i * 10f, rect.center.y - 11f, 8f, 8f), i < plan.assigned ? Skin.Green : Skin.Red);
            }

            string text = "AWA_Assigned_Of".Translate(plan.assigned, plan.requested);
            Color color = Skin.TextGreen;
            if (plan.requested == 0)
            {
                color = Skin.TextFaint;
            }
            else if (plan.assigned < plan.requested)
            {
                color = plan.assigned == 0 ? Skin.TextRed : Skin.TextYellow;
                text += " · " + (plan.capable == 0 ? "AWA_Assigned_NobodyCan".Translate().ToString() : "AWA_Assigned_OnlyN".Translate(plan.capable).ToString());
            }
            GUI.color = color;
            Widgets.Label(textRect, text.Truncate(rect.width));
            GUI.color = Color.white;
            Text.Font = GameFont.Small;
            TooltipHandler.TipRegion(rect, "AWA_Col_Assigned_Tooltip".Translate());
        }

        private void DrawDetail(Rect rect, List<WorkTypeDef> group, AutomatedWork_SaveData saveData)
        {
            Skin.Section(rect);
            Rect inner = rect.ContractedBy(10f);
            if (group == null)
            {
                Widgets.Label(inner, "AWA_Detail_SelectJob".Translate());
                return;
            }

            Rect viewRect = new Rect(0f, 0f, inner.width - 16f, Mathf.Max(detailHeight, inner.height));
            Widgets.BeginScrollView(inner, ref detailScroll, viewRect);
            try
            {
                detailHeight = DrawDetailContents(viewRect.width, group, saveData);
            }
            finally
            {
                Widgets.EndScrollView();
            }
        }

        /// <summary>Draws the selected job's panel from the top down; returns its height.</summary>
        private float DrawDetailContents(float width, List<WorkTypeDef> group, AutomatedWork_SaveData saveData)
        {
            WorkTypeDef workType = group[0];
            WorkSettingValues setting = saveData.GetWorkSetting(workType.defName);
            WorkAssigner.WorkTypePlan plan = PlanOf(workType);
            bool managed = IsManaged(saveData, workType);
            int max = WorkSettingValues.MaxPriority;
            float y = 0f;

            // Title, summary and priority chip
            bool optimized = saveData.assignmentMode == AutomatedWork_SaveData.AssignmentMode.Optimized;
            if (optimized)
            {
                Skin.Chip(new Rect(width - 52f, y + 4f, 52f, 26f), "AWA_Auto".Translate(), Skin.Blue);
            }
            else
            {
                Skin.Chip(new Rect(width - 46f, y + 4f, 46f, 26f), "P" + setting.priority, Skin.PriorityColor(setting.priority, max));
            }
            Text.Font = GameFont.Medium;
            Widgets.Label(new Rect(0f, y, width - 58f, 32f), GroupLabel(group).Truncate(width - 58f));
            Text.Font = GameFont.Small;
            y += 32f;
            string summary;
            if (!managed) summary = "AWA_Detail_Summary_Manual".Translate();
            else if (optimized) summary = "AWA_Detail_Summary_Optimized".Translate(plan?.requested ?? 0);
            else
            {
                string who = setting.usePercentage
                    ? "AWA_Detail_Summary_Pct".Translate(setting.percentage.ToStringPercent()).ToString()
                    : "AWA_Detail_Summary_Count".Translate(setting.count).ToString();
                string rest = setting.fallbackPriority > 0
                    ? "AWA_Detail_Summary_Backup".Translate("P" + setting.fallbackPriority).ToString()
                    : "AWA_Detail_Summary_NoBackup".Translate().ToString();
                summary = who + " · " + rest;
            }
            y = Paragraph(y, width, summary, Skin.TextDim, GameFont.Tiny) + 10f;

            if (workType.relevantSkills == null || workType.relevantSkills.Count == 0)
            {
                y = Paragraph(y, width, "AWA_NoSkillWarning".Translate(workType.labelShort), Skin.TextYellow, GameFont.Tiny) + 8f;
            }

            if (!optimized)
            {
                // Priority scale: where the chosen colonists and the backups land
                SmallCaps(new Rect(0f, y, width, 20f), "AWA_Detail_Scale".Translate());
                y += 22f;
                bool bands = saveData.gradualBackupScaling;
                int primaryBottom = bands && saveData.bandPrimaryGroup ? Mathf.Max(setting.priority, setting.primaryBandBottom) : setting.priority;
                int backupBottom = setting.fallbackPriority > 0 ? (bands ? Mathf.Max(setting.fallbackPriority, setting.backupBandBottom) : setting.fallbackPriority) : -1;
                float cell = (width - (max - 1) * 3f) / max;
                for (int p = 1; p <= max; p++)
                {
                    bool inPrimary = managed && p >= setting.priority && p <= primaryBottom;
                    bool inBackup = managed && setting.fallbackPriority > 0 && p >= setting.fallbackPriority && p <= backupBottom;
                    Skin.Chip(new Rect((p - 1) * (cell + 3f), y, cell, 26f), "P" + p, inPrimary ? Skin.Green : (inBackup ? Skin.Blue : Skin.Line));
                }
                y += 32f;
                Text.Font = GameFont.Tiny;
                GUI.color = Skin.TextGreen;
                Widgets.Label(new Rect(0f, y, width / 2f, 18f), "AWA_Detail_Chosen".Translate());
                GUI.color = Skin.TextBlue;
                Widgets.Label(new Rect(width / 2f, y, width / 2f, 18f), "AWA_Detail_Backup".Translate());
                GUI.color = Color.white;
                Text.Font = GameFont.Small;
                y += 22f;

                // Band ends, while gradual priorities are on
                if (bands && managed)
                {
                    if (saveData.bandPrimaryGroup)
                    {
                        int delta = LabeledStepper(ref y, width, "AWA_Detail_ChosenUntil".Translate(), "P" + primaryBottom, Skin.PriorityColor(primaryBottom, max), "AWA_PrimaryBand_Tooltip".Translate());
                        if (delta != 0)
                        {
                            foreach (var wt in group)
                            {
                                var ws = saveData.GetWorkSetting(wt.defName);
                                ws.primaryBandBottom = Mathf.Clamp(Mathf.Max(ws.primaryBandBottom, ws.priority) + delta, ws.priority, max);
                            }
                            plansDirty = true;
                        }
                    }
                    if (setting.fallbackPriority > 0)
                    {
                        int delta = LabeledStepper(ref y, width, "AWA_Detail_BackupUntil".Translate(), "P" + backupBottom, Skin.PriorityColor(backupBottom, max), "AWA_BackupBand_Tooltip".Translate());
                        if (delta != 0)
                        {
                            foreach (var wt in group)
                            {
                                var ws = saveData.GetWorkSetting(wt.defName);
                                ws.backupBandBottom = Mathf.Clamp(Mathf.Max(ws.backupBandBottom, ws.fallbackPriority) + delta, ws.fallbackPriority, max);
                            }
                            plansDirty = true;
                        }
                    }
                    y += 6f;
                }
            }

            // Who will do it: the next refresh's result, best first
            SmallCaps(new Rect(0f, y, width / 2f, 20f), "AWA_Detail_Who".Translate());
            Text.Font = GameFont.Tiny;
            GUI.color = Skin.TextFaint;
            Text.Anchor = TextAnchor.UpperRight;
            Widgets.Label(new Rect(width / 2f, y + 2f, width / 2f, 20f), "AWA_Detail_WhoHint".Translate());
            Text.Anchor = TextAnchor.UpperLeft;
            GUI.color = Color.white;
            Text.Font = GameFont.Small;
            y += 24f;
            y = DrawPreview(y, width, workType, plan, managed);
            y += 10f;

            // Skill rules (Expert and Hybrid)
            if (saveData.assignmentMode == AutomatedWork_SaveData.AssignmentMode.Expert
                || saveData.assignmentMode == AutomatedWork_SaveData.AssignmentMode.Hybrid)
            {
                y = DrawRulesForJob(y, width, workType, saveData) + 10f;
            }

            // Per-job exclusions
            y = DrawJobExclusions(y, width, group, saveData);
            return y + 10f;
        }

        private float DrawPreview(float y, float width, WorkTypeDef workType, WorkAssigner.WorkTypePlan plan, bool managed)
        {
            if (!managed || plan == null)
            {
                return Paragraph(y, width, "AWA_Detail_Summary_Manual".Translate(), Skin.TextFaint, GameFont.Small);
            }
            if (plan.entries.Count == 0)
            {
                return Paragraph(y, width, "AWA_NoEligibleColonists_Tooltip".Translate(), Skin.TextFaint, GameFont.Tiny);
            }

            int max = WorkSettingValues.MaxPriority;
            SkillDef skillDef = workType.relevantSkills != null && workType.relevantSkills.Count > 0 ? workType.relevantSkills[0] : null;
            IEnumerable<WorkAssigner.PlannedPriority> ordered = plan.entries
                .OrderBy(e => e.kind == WorkAssigner.PlanKind.Selected ? 0
                    : e.kind == WorkAssigner.PlanKind.Finishing ? 1
                    : e.kind == WorkAssigner.PlanKind.Pinned ? 2
                    : e.kind == WorkAssigner.PlanKind.Backup ? 3 : 4);
            int rank = 0;
            foreach (var entry in ordered)
            {
                rank++;
                Rect row = new Rect(0f, y, width, 28f);
                if (entry.kind == WorkAssigner.PlanKind.Selected) Widgets.DrawBoxSolid(row, new Color(0.17f, 0.67f, 0.25f, 0.10f));
                else if (entry.kind == WorkAssigner.PlanKind.Finishing) Widgets.DrawBoxSolid(row, new Color(0.85f, 0.68f, 0.18f, 0.12f));
                else if (entry.kind == WorkAssigner.PlanKind.Backup && entry.priority > 0) Widgets.DrawBoxSolid(row, new Color(0.17f, 0.48f, 0.67f, 0.10f));

                Text.Anchor = TextAnchor.MiddleLeft;
                Text.Font = GameFont.Tiny;
                GUI.color = Skin.TextFaint;
                Widgets.Label(new Rect(row.x + 4f, row.y, 22f, row.height), rank.ToString());
                GUI.color = entry.kind == WorkAssigner.PlanKind.Incapable ? Skin.TextFaint : Color.white;
                Text.Font = GameFont.Small;
                Widgets.Label(new Rect(row.x + 28f, row.y, width - 170f, row.height), entry.pawn.LabelShortCap.Truncate(width - 170f));
                GUI.color = Color.white;

                SkillRecord skill = skillDef != null ? entry.pawn.skills?.GetSkill(skillDef) : null;
                if (skill != null && entry.kind != WorkAssigner.PlanKind.Incapable)
                {
                    Texture2D passionIcon = ModDetector.GetPassionIcon(skill.passion);
                    if (passionIcon != null) GUI.DrawTexture(new Rect(width - 136f, row.center.y - 8f, 16f, 16f), passionIcon);
                    Text.Anchor = TextAnchor.MiddleRight;
                    GUI.color = Skin.TextDim;
                    Widgets.Label(new Rect(width - 116f, row.y, 26f, row.height), skill.Level.ToString());
                    GUI.color = Color.white;
                }

                Rect chip = new Rect(width - 82f, row.center.y - 12f, 80f, 24f);
                switch (entry.kind)
                {
                    case WorkAssigner.PlanKind.Incapable:
                        Text.Anchor = TextAnchor.MiddleCenter;
                        Text.Font = GameFont.Tiny;
                        GUI.color = Skin.TextFaint;
                        Widgets.Label(chip, "AWA_Detail_CantDo".Translate());
                        GUI.color = Color.white;
                        Text.Font = GameFont.Small;
                        break;
                    case WorkAssigner.PlanKind.Pinned:
                        Skin.Chip(chip, (entry.priority > 0 ? "P" + entry.priority : "AWA_Off".Translate().ToString()) + " · " + "AWA_Detail_Pinned".Translate(),
                            Skin.PriorityColor(entry.priority, max));
                        break;
                    case WorkAssigner.PlanKind.Finishing:
                        Skin.Chip(chip, (entry.priority > 0 ? "P" + entry.priority : "AWA_Off".Translate().ToString()) + " · " + "AWA_Detail_Finishing".Translate(),
                            Skin.Yellow);
                        break;
                    default:
                        Skin.Chip(new Rect(chip.xMax - 46f, chip.y, 46f, chip.height),
                            entry.priority > 0 ? "P" + entry.priority : "AWA_Off".Translate().ToString(), Skin.PriorityColor(entry.priority, max));
                        break;
                }
                Text.Anchor = TextAnchor.UpperLeft;
                y += 30f;
            }
            return y;
        }

        private float DrawRulesForJob(float y, float width, WorkTypeDef workType, AutomatedWork_SaveData saveData)
        {
            var ruleManager = Current.Game?.GetComponent<ExpertModeRuleManager>();
            if (ruleManager == null) return y;
            if (!ruleManager.workTypeRules.TryGetValue(workType, out List<SkillPriorityRule> rules) || rules == null)
            {
                rules = new List<SkillPriorityRule>();
                ruleManager.workTypeRules[workType] = rules;
            }
            int max = WorkSettingValues.MaxPriority;

            SmallCaps(new Rect(0f, y, width - 90f, 20f), "AWA_Detail_Rules".Translate(), "AWA_ExpertMode_Info".Translate(max));
            if (Skin.Button(new Rect(width - 84f, y - 2f, 84f, 24f), "AWA_Detail_AddRule".Translate(), "AWA_AddRule_Tooltip".Translate()))
            {
                rules.Add(new SkillPriorityRule(0, 5, max));
                rules.Sort((a, b) => a.MinSkill.CompareTo(b.MinSkill));
                plansDirty = true;
            }
            y += 26f;

            if (rules.Count == 0)
            {
                return Paragraph(y, width, "AWA_ExpertMode_NoRulesDefined".Translate(), Skin.TextFaint, GameFont.Tiny);
            }

            // Never narrower than the rules already saved: a narrower range would cut a saved
            // "skill 25" rule down to the detected cap the moment it is drawn.
            int maxSkill = SkillPriorityRule.MaxSkillLevel;
            foreach (var savedRule in rules) if (savedRule != null && savedRule.MaxSkill > maxSkill) maxSkill = savedRule.MaxSkill;

            SkillPriorityRule toDelete = null;
            foreach (var rule in rules)
            {
                if (rule == null) continue;
                Rect row = new Rect(0f, y, width, 30f);
                float stepper = (width - 30f - 26f) / 3f;
                int minDelta = Skin.Stepper(new Rect(row.x, row.y, stepper, row.height), rule.MinSkill.ToString(), Skin.Gray, "AWA_Detail_RuleMin".Translate());
                int maxDelta = Skin.Stepper(new Rect(row.x + stepper + 4f, row.y, stepper, row.height), rule.MaxSkill.ToString(), Skin.Gray, "AWA_Detail_RuleMax".Translate());
                Text.Anchor = TextAnchor.MiddleCenter;
                GUI.color = Skin.TextFaint;
                Widgets.Label(new Rect(row.x + stepper * 2f + 4f, row.y, 22f, row.height), ">");
                GUI.color = Color.white;
                Text.Anchor = TextAnchor.UpperLeft;
                int prioDelta = Skin.Stepper(new Rect(row.x + stepper * 2f + 26f, row.y, stepper, row.height), "P" + rule.Priority, Skin.PriorityColor(rule.Priority, max), "AWA_ExpertMode_Priority".Translate());
                if (Skin.DeleteButton(new Rect(row.xMax - 24f, row.center.y - 12f, 24f, 24f), "AWA_ExpertMode_DeleteRule".Translate()))
                {
                    toDelete = rule;
                }
                if (minDelta != 0 || maxDelta != 0 || prioDelta != 0)
                {
                    rule.MinSkill = Mathf.Clamp(rule.MinSkill + minDelta, 0, maxSkill);
                    rule.MaxSkill = Mathf.Clamp(rule.MaxSkill + maxDelta, 0, maxSkill);
                    // Input Validation: Ensure Min <= Max
                    if (rule.MinSkill > rule.MaxSkill)
                    {
                        if (minDelta != 0) rule.MaxSkill = rule.MinSkill;
                        else rule.MinSkill = rule.MaxSkill;
                    }
                    rule.Priority = Mathf.Clamp(rule.Priority + prioDelta, 1, max);
                    plansDirty = true;
                }
                y += 34f;
            }
            if (toDelete != null)
            {
                rules.Remove(toDelete);
                plansDirty = true;
            }
            // Maintain list order by Min Skill
            rules.Sort((a, b) => a.MinSkill.CompareTo(b.MinSkill));
            return y;
        }

        private float DrawJobExclusions(float y, float width, List<WorkTypeDef> group, AutomatedWork_SaveData saveData)
        {
            SmallCaps(new Rect(0f, y, width, 20f), "AWA_Detail_Never".Translate(), "AWA_JobExclusion_Desc".Translate(group[0].labelShort));
            y += 24f;

            if (!saveData.perJobExcludedPawnIDs.TryGetValue(group[0].defName, out List<string> excluded) || excluded == null)
            {
                excluded = new List<string>();
            }
            List<Pawn> colonists = Find.CurrentMap?.mapPawns?.FreeColonists?.Where(p => p != null && !p.DevelopmentalStage.Baby()).ToList() ?? new List<Pawn>();

            float x = 0f;
            string toRemove = null;
            foreach (string pawnId in excluded)
            {
                Pawn pawn = colonists.FirstOrDefault(p => p.ThingID == pawnId);
                string name = pawn?.LabelShortCap ?? pawnId;
                float chipWidth = Skin.PillWidth(name) + 22f;
                if (x + chipWidth > width) { x = 0f; y += 30f; }
                Rect chip = new Rect(x, y, chipWidth, 26f);
                Skin.Pill(new Rect(chip.x, chip.y, chip.width - 22f, chip.height), name, Skin.TextRed, new Color32(0x40, 0x2C, 0x2E, 0xFF));
                if (Skin.Button(new Rect(chip.xMax - 22f, chip.y + 1f, 22f, 24f), "x"))
                {
                    toRemove = pawnId;
                }
                x += chipWidth + 6f;
            }
            if (toRemove != null)
            {
                foreach (var wt in group)
                {
                    if (saveData.perJobExcludedPawnIDs.TryGetValue(wt.defName, out var list)) list?.Remove(toRemove);
                }
                plansDirty = true;
            }

            string addLabel = "AWA_Detail_AddExclusion".Translate();
            float addWidth = Skin.ButtonWidth(addLabel) + 10f;
            if (x + addWidth > width) { x = 0f; y += 30f; }
            if (Skin.Button(new Rect(x, y, addWidth, 26f), addLabel))
            {
                var options = new List<FloatMenuOption>();
                foreach (Pawn pawn in colonists.OrderBy(p => p.LabelShortCap))
                {
                    if (excluded.Contains(pawn.ThingID)) continue;
                    string label = pawn.LabelShortCap + (pawn.WorkTypeIsDisabled(group[0]) ? " " + "AWA_IncapableSuffix".Translate() : "");
                    options.Add(new FloatMenuOption(label, () =>
                    {
                        foreach (var wt in group)
                        {
                            if (!saveData.perJobExcludedPawnIDs.TryGetValue(wt.defName, out var list) || list == null)
                            {
                                list = new List<string>();
                                saveData.perJobExcludedPawnIDs[wt.defName] = list;
                            }
                            if (!list.Contains(pawn.ThingID)) list.Add(pawn.ThingID);
                        }
                        plansDirty = true;
                    }));
                }
                if (options.Count == 0) options.Add(new FloatMenuOption("AWA_Error_NoPawnList".Translate(), null));
                Find.WindowStack.Add(new FloatMenu(options));
            }
            return y + 30f;
        }

        // ================================================================
        // Colony rules
        // ================================================================

        private void DrawRules(Rect rect, AutomatedWork_SaveData saveData)
        {
            Rect viewRect = new Rect(0f, 0f, rect.width - 16f, Mathf.Max(rulesHeight, rect.height));
            Widgets.BeginScrollView(rect, ref rulesScroll, viewRect);
            try
            {
                float y = 0f;
                Text.Font = GameFont.Medium;
                Widgets.Label(new Rect(0f, y, viewRect.width, 32f), "AWA_Nav_Rules".Translate());
                Text.Font = GameFont.Small;
                y += 32f;
                y = Paragraph(y, viewRect.width, "AWA_Rules_Subtitle".Translate(), Skin.TextDim, GameFont.Small) + 12f;

                bool twoColumns = viewRect.width >= 760f;
                float columnWidth = twoColumns ? (viewRect.width - 16f) / 2f : viewRect.width;
                float left = y, right = y;

                left = Card(0, 0f, left, columnWidth, "AWA_Rules_When".Translate(), cardY => DrawWhenCard(cardY, columnWidth - 28f, saveData));
                left = Card(1, 0f, left, columnWidth, "AWA_Rules_Who".Translate(), cardY => DrawWhoCard(cardY, columnWidth - 28f, saveData));
                float rx = twoColumns ? columnWidth + 16f : 0f;
                if (!twoColumns) right = left;
                right = Card(2, rx, right, columnWidth, "AWA_Rules_How".Translate(), cardY => DrawHowCard(cardY, columnWidth - 28f, saveData));
                if (Skin.Available)
                {
                    right = Card(3, rx, right, columnWidth, "AWA_Rules_Look".Translate(), cardY => DrawLookCard(cardY, columnWidth - 28f));
                }
                rulesHeight = Mathf.Max(left, right) + 10f;
            }
            finally
            {
                Widgets.EndScrollView();
            }
        }

        /// <summary>
        /// A titled card. Its background needs the height before the contents are drawn, so it uses
        /// the height they took last frame (the first frame draws it a little short).
        /// </summary>
        private float Card(int index, float x, float y, float width, string title, Func<float, float> contents)
        {
            Rect background = new Rect(x, y, width, Mathf.Max(cardHeights[index], 60f));
            Skin.Section(background);
            Widgets.BeginGroup(new Rect(x + 14f, y, width - 28f, 100000f));
            float bottom;
            try
            {
                SmallCaps(new Rect(0f, 12f, width - 28f, 20f), title);
                bottom = contents(38f);
            }
            finally
            {
                Widgets.EndGroup();
            }
            cardHeights[index] = bottom + 12f;
            return y + cardHeights[index] + 16f;
        }

        private float DrawWhenCard(float y, float width, AutomatedWork_SaveData saveData)
        {
            y = Option(y, width, "AWA_EnableDailyRefreshLabel".Translate(), "AWA_EnableDailyRefreshTooltip".Translate(), ref saveData.enableDailyRefresh);
            bool before = saveData.forceEmergencyPriorities;
            y = Option(y, width, "AWA_ForceEmergencyPriorities".Translate(), "AWA_ForceEmergencyPriorities_Tooltip".Translate(), ref saveData.forceEmergencyPriorities);
            if (before != saveData.forceEmergencyPriorities) plansDirty = true;
            return y;
        }

        private float DrawWhoCard(float y, float width, AutomatedWork_SaveData saveData)
        {
            bool children = saveData.excludeChildren;
            y = Option(y, width, "AWA_ExcludeChildrenLabel".Translate(), "AWA_ExcludeChildrenTooltip".Translate(), ref saveData.excludeChildren);
            if (children != saveData.excludeChildren) plansDirty = true;

            // Only offered while [LFS] UI Rethemed - Work is active
            if (LfsWork.Active)
            {
                bool templates = saveData.respectLfsTemplates;
                y = Option(y, width, "AWA_RespectLfsTemplates".Translate(), "AWA_RespectLfsTemplates_Tooltip".Translate(), ref saveData.respectLfsTemplates);
                if (templates != saveData.respectLfsTemplates) plansDirty = true;
                if (saveData.respectLfsTemplates)
                {
                    int withTemplate = Find.CurrentMap?.mapPawns?.FreeColonists?.Count(LfsWork.FollowsTemplate) ?? 0;
                    if (withTemplate > 0)
                    {
                        y = Paragraph(y, width, "AWA_LfsTemplatePawnsSkipped".Translate(withTemplate), Skin.TextYellow, GameFont.Tiny) + 6f;
                    }
                }
            }

            string excludedLabel = "AWA_Nav_Excluded".Translate(saveData.excludedPawnIDs?.Count ?? 0);
            if (Skin.Button(new Rect(0f, y, Skin.ButtonWidth(excludedLabel) + 10f, 26f), excludedLabel))
            {
                section = Section.Excluded;
            }
            return y + 30f;
        }

        private float DrawHowCard(float y, float width, AutomatedWork_SaveData saveData)
        {
            bool roundUp = saveData.roundUpPercentage, combine = saveData.combineSimilarWorkTypes;
            bool bands = saveData.gradualBackupScaling, bandPrimary = saveData.bandPrimaryGroup, lead = saveData.primaryBandLeadSpread;
            bool master = saveData.useMasterPassion, passionFirst = saveData.prioritizePassionInExpertMode;

            y = Option(y, width, "AWA_RoundUpPercentageLabel".Translate(), "AWA_RoundUpPercentageTooltip".Translate(), ref saveData.roundUpPercentage);
            y = Option(y, width, "AWA_CombineWorkTypes".Translate(), "AWA_CombineWorkTypes_Tooltip".Translate(), ref saveData.combineSimilarWorkTypes);
            y = Option(y, width, "AWA_GradualBackupScaling".Translate(), "AWA_GradualBackupScaling_Tooltip".Translate(), ref saveData.gradualBackupScaling);
            if (saveData.gradualBackupScaling)
            {
                y = Option(y, width, "AWA_BandPrimaryGroup".Translate(), "AWA_BandPrimaryGroup_Tooltip".Translate(), ref saveData.bandPrimaryGroup, indent: 24f);
                if (saveData.bandPrimaryGroup)
                {
                    y = Option(y, width, "AWA_PrimaryLeadSpread".Translate(), "AWA_PrimaryLeadSpread_Tooltip".Translate(), ref saveData.primaryBandLeadSpread, indent: 48f);
                }
            }
            y = Option(y, width, "AWA_MasterPassion".Translate(), "AWA_MasterPassion_Tooltip".Translate(), ref saveData.useMasterPassion);
            if (saveData.useMasterPassion)
            {
                int delta = LabeledStepper(ref y, width, "    " + "AWA_Rules_GlobalPassion".Translate(), "×" + saveData.masterPassionWeight.ToString("F1"),
                    saveData.masterPassionWeight >= 1.5f ? Skin.Yellow : Skin.Gray, "AWA_PassionWeight_Tooltip".Translate());
                if (delta != 0)
                {
                    saveData.masterPassionWeight = Mathf.Clamp(Mathf.Round((saveData.masterPassionWeight + delta * 0.5f) * 2f) / 2f, 0f, 3f);
                    plansDirty = true;
                }
            }
            if (saveData.assignmentMode == AutomatedWork_SaveData.AssignmentMode.Expert
                || saveData.assignmentMode == AutomatedWork_SaveData.AssignmentMode.Hybrid)
            {
                y = Option(y, width, "AWA_PrioritizePassion".Translate(), "AWA_PrioritizePassion_Tooltip".Translate(), ref saveData.prioritizePassionInExpertMode);
            }

            if (roundUp != saveData.roundUpPercentage || combine != saveData.combineSimilarWorkTypes || bands != saveData.gradualBackupScaling
                || bandPrimary != saveData.bandPrimaryGroup || lead != saveData.primaryBandLeadSpread || master != saveData.useMasterPassion
                || passionFirst != saveData.prioritizePassionInExpertMode)
            {
                plansDirty = true;
            }
            return y;
        }

        private float DrawLookCard(float y, float width)
        {
            if (AutomatedWorkAssignmentMod.Settings == null) return y;
            return Option(y, width, "AWA_UseRethemedStyle".Translate(), "AWA_UseRethemedStyle_Tooltip".Translate(), ref AutomatedWorkAssignmentMod.Settings.useRethemedStyle);
        }

        /// <summary>A toggle with its explanation underneath.</summary>
        private static float Option(float y, float width, string label, string description, ref bool value, float indent = 0f)
        {
            Skin.CheckboxLabeled(new Rect(indent, y, width - indent, 26f), label, ref value);
            y += 26f;
            return Paragraph(y, width, description, Skin.TextFaint, GameFont.Tiny, indent) + 8f;
        }

        // ================================================================
        // Excluded colonists and Experimental
        // ================================================================

        private void DrawExcluded(Rect rect, AutomatedWork_SaveData saveData)
        {
            Text.Font = GameFont.Medium;
            Widgets.Label(new Rect(rect.x, rect.y, rect.width, 32f), "AWA_ExclusionDialogTitle".Translate());
            Text.Font = GameFont.Small;
            float y = Paragraph(rect.y + 32f, rect.xMax, "AWA_ExclusionDialogDesc".Translate(), Skin.TextDim, GameFont.Small, rect.x) + 8f;

            List<Pawn> colonists = Find.CurrentMap?.mapPawns?.FreeColonistsSpawned?
                .Where(p => p != null && !p.DevelopmentalStage.Baby())
                .OrderBy(p => p.LabelCap.ToString())
                .ToList() ?? new List<Pawn>();

            Rect listRect = new Rect(rect.x, y, Mathf.Min(rect.width, 520f), rect.yMax - y);
            Skin.Section(listRect);
            Rect inner = listRect.ContractedBy(8f);
            Rect viewRect = new Rect(0f, 0f, inner.width - 16f, colonists.Count * 32f);
            Widgets.BeginScrollView(inner, ref excludedScroll, viewRect);
            try
            {
                for (int i = 0; i < colonists.Count; i++)
                {
                    Pawn pawn = colonists[i];
                    string pawnId = pawn.ThingID;
                    bool isExcluded = saveData.excludedPawnIDs?.Contains(pawnId) ?? false;
                    bool state = isExcluded;
                    Skin.CheckboxLabeled(new Rect(0f, i * 32f, viewRect.width, 30f), pawn.LabelCap, ref state);
                    if (state != isExcluded)
                    {
                        if (state)
                        {
                            if (saveData.excludedPawnIDs == null) saveData.excludedPawnIDs = new List<string>();
                            if (!saveData.excludedPawnIDs.Contains(pawnId)) saveData.excludedPawnIDs.Add(pawnId);
                        }
                        else
                        {
                            saveData.excludedPawnIDs?.Remove(pawnId);
                        }
                        plansDirty = true;
                    }
                }
            }
            finally
            {
                Widgets.EndScrollView();
            }
        }

        private void DrawExperimental(Rect rect, AutomatedWork_SaveData saveData)
        {
            if (experimental == null) experimental = new Dialog_ExperimentalSettings(saveData, embedded: true);
            bool beforeEnabled = saveData.enableExperimentalHeuristics;
            bool beforeRemember = saveData.heuristicsRememberManual;
            int beforeMemoryDays = saveData.heuristicsMemoryDays;
            bool beforeAdapt = saveData.heuristicsAdaptToContext;
            Widgets.BeginGroup(rect);
            try
            {
                experimental.DrawEmbedded(rect.AtZero());
            }
            finally
            {
                Widgets.EndGroup();
            }
            if (beforeEnabled != saveData.enableExperimentalHeuristics
                || beforeRemember != saveData.heuristicsRememberManual
                || beforeMemoryDays != saveData.heuristicsMemoryDays
                || beforeAdapt != saveData.heuristicsAdaptToContext
                || experimental.ConsumeDirty())
            {
                plansDirty = true;
            }
        }

        // ================================================================
        // Small drawing helpers
        // ================================================================

        /// <summary>Small gray label used for column headers and section titles.</summary>
        private static void SmallCaps(Rect rect, string text, string tooltip = null)
        {
            Text.Font = GameFont.Tiny;
            Text.Anchor = TextAnchor.MiddleLeft;
            GUI.color = Skin.TextFaint;
            Widgets.Label(rect, text.ToUpper());
            GUI.color = Color.white;
            Text.Anchor = TextAnchor.UpperLeft;
            Text.Font = GameFont.Small;
            if (tooltip != null) TooltipHandler.TipRegion(rect, tooltip);
        }

        /// <summary>Wrapped text from <paramref name="y"/> down, between x and <paramref name="width"/>; returns where it ends.</summary>
        private static float Paragraph(float y, float width, string text, Color color, GameFont font, float x = 0f)
        {
            Text.Font = font;
            float height = Text.CalcHeight(text, width - x);
            GUI.color = color;
            Widgets.Label(new Rect(x, y, width - x, height), text);
            GUI.color = Color.white;
            Text.Font = GameFont.Small;
            return y + height;
        }

        /// <summary>A label on the left and a stepper on the right; advances <paramref name="y"/>.</summary>
        private static int LabeledStepper(ref float y, float width, string label, string value, Color color, string tooltip)
        {
            Rect row = new Rect(0f, y, width, 28f);
            Text.Anchor = TextAnchor.MiddleLeft;
            Widgets.Label(new Rect(row.x, row.y, row.width - 124f, row.height), label);
            Text.Anchor = TextAnchor.UpperLeft;
            int delta = Skin.Stepper(new Rect(row.xMax - 116f, row.y, 116f, row.height), value, color, tooltip);
            y += 32f;
            return delta;
        }
    }
}
