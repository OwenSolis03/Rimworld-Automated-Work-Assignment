using System;
using RimWorld;
using UnityEngine;
using Verse;

namespace Automated_Work_Assignment
{
    /// <summary>
    /// Draws AWA's windows and Work tab buttons with the style of [LFS] UI Rethemed when its Core
    /// is active (and the player has not turned the style off), and with vanilla widgets otherwise.
    /// Every call into UI Rethemed goes through <see cref="RethemedSkin"/>; if its API fails once,
    /// the style is switched off until the game restarts and everything falls back to vanilla.
    /// </summary>
    public static class Skin
    {
        /// <summary>Set after the first failure inside UI Rethemed's API.</summary>
        private static bool broken;

        /// <summary>
        /// True when UI Rethemed Core is active and this build was compiled with its support
        /// (the build needs its DLL; without it the mod stays vanilla).
        /// </summary>
        public static bool Available
        {
            get
            {
#if RETHEMED
                return ModDetector.RethemedCoreIsActive;
#else
                return false;
#endif
            }
        }

        /// <summary>True when AWA should draw with UI Rethemed's style right now.</summary>
        public static bool Themed => !broken && Available && (AutomatedWorkAssignmentMod.Settings?.useRethemedStyle ?? true);

        private static void Fail(Exception ex)
        {
            broken = true;
            // A half-drawn themed widget can leave the GUI state changed
            GUI.color = Color.white;
            Text.Font = GameFont.Small;
            Text.Anchor = TextAnchor.UpperLeft;
            Text.WordWrap = true;
            Log.Warning($"[AutoWork Compat] [LFS] UI Rethemed style failed, falling back to the vanilla UI: {ex}");
        }

        // --- Windows ---

        /// <summary>Window margin: the themed frame draws its own padding, so it needs none.</summary>
        public static float WindowMargin(float vanilla) => Themed ? 0f : vanilla;

        /// <summary>
        /// With the style on, the frame draws background, title and close button itself, so the vanilla
        /// ones are turned off. Call it from the constructor too, so the first frame is already right.
        /// </summary>
        /// <param name="title">The window's title in vanilla, or null for none.</param>
        public static void ApplyWindowFlags(Window window, string title)
        {
            bool themed = Themed;
            window.doWindowBackground = !themed;
            window.drawShadow = !themed;
            window.doCloseX = !themed;
            window.optionalTitle = themed ? null : title;
        }

        /// <summary>
        /// Draws a window's contents. With the style on, it draws the themed frame first and hands
        /// <paramref name="contents"/> the area inside it with its origin at 0, like vanilla does.
        /// </summary>
        /// <param name="title">Title shown in the themed title bar.</param>
        /// <param name="vanillaTitle">Title for the vanilla window, or null for none.</param>
        public static void DoWindow(Window window, Rect inRect, string title, string vanillaTitle, Action<Rect> contents)
        {
            ApplyWindowFlags(window, vanillaTitle);
#if RETHEMED
            if (Themed)
            {
                Rect area;
                try
                {
                    area = RethemedSkin.Frame(window, inRect, title);
                }
                catch (Exception ex)
                {
                    Fail(ex);
                    area = inRect;
                }
                Widgets.BeginGroup(area);
                try
                {
                    contents(area.AtZero());
                }
                finally
                {
                    Widgets.EndGroup();
                }
                return;
            }
#endif
            contents(inRect);
        }

        // --- Widgets ---

        /// <summary>Text button. Returns true when clicked (never while inactive).</summary>
        public static bool Button(Rect rect, string label, string tooltip = null, bool active = true)
        {
            bool clicked = false;
            bool drawn = false;
#if RETHEMED
            if (Themed)
            {
                try
                {
                    clicked = RethemedSkin.Button(rect, label, active);
                    drawn = true;
                }
                catch (Exception ex)
                {
                    Fail(ex);
                }
            }
#endif
            if (!drawn)
            {
                clicked = Widgets.ButtonText(rect, label, active: active) && active;
            }
            if (tooltip != null)
            {
                TooltipHandler.TipRegion(rect, tooltip);
            }
            return clicked;
        }

        /// <summary>Width a <see cref="Button"/> needs to show its whole label.</summary>
        public static float ButtonWidth(string label)
        {
#if RETHEMED
            if (Themed)
            {
                try
                {
                    return RethemedSkin.ButtonWidth(label);
                }
                catch (Exception ex)
                {
                    Fail(ex);
                }
            }
#endif
            GameFont previousFont = Text.Font;
            Text.Font = GameFont.Small;
            float labelWidth = Text.CalcSize(label).x;
            Text.Font = previousFont;
            return Mathf.Ceil(labelWidth + 20f);
        }

        /// <summary>Button colored by an on/off state: green when on, red when off.</summary>
        public static bool StateButton(Rect rect, string label, bool state)
        {
#if RETHEMED
            if (Themed)
            {
                try
                {
                    return RethemedSkin.StateButton(rect, label, state);
                }
                catch (Exception ex)
                {
                    Fail(ex);
                }
            }
#endif
            Color originalColor = GUI.color;
            GUI.color = state ? Color.green : Color.red;
            bool clicked = Widgets.ButtonText(rect, label);
            GUI.color = originalColor;
            return clicked;
        }

        /// <summary>Width an option of <see cref="Choice"/> needs for its label.</summary>
        public static float ChoiceWidth(string label)
        {
#if RETHEMED
            if (Themed)
            {
                try
                {
                    return RethemedSkin.ButtonWidth(label);
                }
                catch (Exception ex)
                {
                    Fail(ex);
                }
            }
#endif
            GameFont previousFont = Text.Font;
            Text.Font = GameFont.Small;
            float labelWidth = Text.CalcSize(label).x;
            Text.Font = previousFont;
            return ChoiceRadioSize + ChoiceRadioGap + labelWidth;
        }

        private const float ChoiceRadioSize = 24f;
        private const float ChoiceRadioGap = 5f;

        /// <summary>
        /// One option of a pick-one selector: a radio button and its label in vanilla, a button that
        /// stays lit while selected with the style on. Returns true when the option is clicked.
        /// </summary>
        public static bool Choice(Rect rect, string label, bool selected, string tooltip = null)
        {
            bool clicked = false;
            bool drawn = false;
#if RETHEMED
            if (Themed)
            {
                try
                {
                    clicked = RethemedSkin.Choice(rect, label, selected);
                    drawn = true;
                }
                catch (Exception ex)
                {
                    Fail(ex);
                }
            }
#endif
            if (!drawn)
            {
                clicked = Widgets.RadioButton(new Vector2(rect.x, rect.y + 3f), selected);
                Widgets.Label(new Rect(rect.x + ChoiceRadioSize + ChoiceRadioGap, rect.y, rect.width - ChoiceRadioSize - ChoiceRadioGap, rect.height), label);
            }
            if (tooltip != null)
            {
                TooltipHandler.TipRegion(rect, tooltip);
            }
            return clicked;
        }

        /// <summary>Checkbox alone, filling <paramref name="rect"/>.</summary>
        public static void Checkbox(Rect rect, ref bool value)
        {
#if RETHEMED
            if (Themed)
            {
                try
                {
                    value = RethemedSkin.Checkbox(rect, value);
                    return;
                }
                catch (Exception ex)
                {
                    Fail(ex);
                }
            }
#endif
            Widgets.Checkbox(rect.position, ref value, rect.width);
        }

        /// <summary>Row with a label on the left and a checkbox on the right; clicking anywhere toggles it.</summary>
        /// <param name="dimmed">Draws the label faded, e.g. for a pawn that cannot do the job.</param>
        public static void CheckboxLabeled(Rect rect, string label, ref bool value, string tooltip = null, bool dimmed = false)
        {
            bool drawn = false;
#if RETHEMED
            if (Themed)
            {
                try
                {
                    value = RethemedSkin.CheckboxLabeled(rect, label, value, dimmed);
                    drawn = true;
                }
                catch (Exception ex)
                {
                    Fail(ex);
                }
            }
#endif
            if (!drawn)
            {
                Color originalColor = GUI.color;
                if (dimmed) GUI.color = Color.gray;
                Widgets.CheckboxLabeled(rect, label, ref value);
                GUI.color = originalColor;
            }
            if (tooltip != null)
            {
                TooltipHandler.TipRegion(rect, tooltip);
            }
        }

        /// <summary>Same as <c>Listing_Standard.CheckboxLabeled</c>, themed when the style is on.</summary>
        public static void CheckboxLabeled(Listing_Standard listing, string label, ref bool value, string tooltip = null)
        {
            if (!Themed)
            {
                listing.CheckboxLabeled(label, ref value, tooltip);
                return;
            }
            GameFont previousFont = Text.Font;
            Text.Font = GameFont.Small;
            float height = Mathf.Max(CheckboxRowHeight, Text.CalcHeight(label, listing.ColumnWidth - CheckboxRowHeight - 8f));
            Text.Font = previousFont;
            CheckboxLabeled(listing.GetRect(height), label, ref value, tooltip);
            listing.Gap(listing.verticalSpacing);
        }

        private const float CheckboxRowHeight = 24f;

        /// <summary>
        /// Clickable header of a collapsible section, with an arrow showing whether it is collapsed.
        /// Returns true when clicked; the caller flips its state.
        /// </summary>
        public static bool SectionHeader(Rect rect, string label, bool collapsed)
        {
#if RETHEMED
            if (Themed)
            {
                try
                {
                    return RethemedSkin.SectionHeader(rect, label, collapsed);
                }
                catch (Exception ex)
                {
                    Fail(ex);
                }
            }
#endif
            Widgets.DrawHighlightIfMouseover(rect);
            GameFont previousFont = Text.Font;
            Text.Font = GameFont.Small;
            Widgets.Label(rect, (collapsed ? "▶ " : "▼ ") + label);
            Text.Font = previousFont;
            return Widgets.ButtonInvisible(rect);
        }

        /// <summary>Panel background; replaces <see cref="Widgets.DrawMenuSection"/>.</summary>
        public static void Section(Rect rect)
        {
#if RETHEMED
            if (Themed)
            {
                try
                {
                    RethemedSkin.Section(rect);
                    return;
                }
                catch (Exception ex)
                {
                    Fail(ex);
                }
            }
#endif
            Widgets.DrawMenuSection(rect);
        }

        /// <summary>Marks the selected row of a list; replaces <see cref="Widgets.DrawHighlightSelected"/>.</summary>
        public static void Selected(Rect rect)
        {
#if RETHEMED
            if (Themed)
            {
                try
                {
                    RethemedSkin.Selected(rect);
                    return;
                }
                catch (Exception ex)
                {
                    Fail(ex);
                }
            }
#endif
            Widgets.DrawHighlightSelected(rect);
        }

        // --- Colors shared by both styles (UI Rethemed's palette reads fine on vanilla windows too) ---

        public static readonly Color Green = new Color32(0x2C, 0xAC, 0x41, 0xFF);
        public static readonly Color Yellow = new Color32(0xAC, 0x97, 0x2C, 0xFF);
        public static readonly Color Red = new Color32(0xAC, 0x3A, 0x2C, 0xFF);
        public static readonly Color Blue = new Color32(0x2C, 0x7A, 0xAC, 0xFF);
        public static readonly Color Gray = new Color32(0x8A, 0x8A, 0x8A, 0xFF);
        public static readonly Color TextGreen = new Color32(0x9B, 0xE5, 0x9B, 0xFF);
        public static readonly Color TextRed = new Color32(0xEE, 0x74, 0x74, 0xFF);
        public static readonly Color TextYellow = new Color32(0xFF, 0xF6, 0x93, 0xFF);
        public static readonly Color TextBlue = new Color32(0x9F, 0xD3, 0xFF, 0xFF);
        public static readonly Color TextDim = new Color(0.7f, 0.7f, 0.7f);
        public static readonly Color TextFaint = new Color(0.56f, 0.56f, 0.56f);
        public static readonly Color Line = new Color32(0x2F, 0x33, 0x37, 0xFF);

        /// <summary>
        /// Color of a priority on a 1..<paramref name="max"/> scale: green for the most urgent, through
        /// yellow, to gray for the least; dark for 0 (off).
        /// </summary>
        public static Color PriorityColor(int priority, int max)
        {
            if (priority <= 0) return Line;
            float t = max <= 1 ? 0f : (priority - 1) / (float)(max - 1);
            return t < 0.5f ? Color.Lerp(Green, Yellow, t * 2f) : Color.Lerp(Yellow, Gray, (t - 0.5f) * 2f);
        }

        /// <summary>Small colored tag holding a short value, such as "P3" or "Off".</summary>
        public static void Chip(Rect rect, string text, Color color)
        {
#if RETHEMED
            if (Themed)
            {
                try
                {
                    RethemedSkin.Chip(rect, text, color);
                    return;
                }
                catch (Exception ex)
                {
                    Fail(ex);
                }
            }
#endif
            TextAnchor previousAnchor = Text.Anchor;
            Text.Anchor = TextAnchor.MiddleCenter;
            Color previousColor = GUI.color;
            GUI.color = color == Line ? TextFaint : color;
            Widgets.Label(rect, text);
            GUI.color = previousColor;
            Text.Anchor = previousAnchor;
        }

        /// <summary>
        /// A value between a "-" and a "+" button: a compact replacement for a slider.
        /// Returns -1 or +1 when a button is clicked, 0 otherwise.
        /// </summary>
        public static int Stepper(Rect rect, string valueText, Color valueColor, string tooltip = null)
        {
            const float buttonWidth = 22f;
            float buttonHeight = Mathf.Min(rect.height, 24f);
            float y = rect.y + (rect.height - buttonHeight) / 2f;
            int delta = 0;
            if (Button(new Rect(rect.x, y, buttonWidth, buttonHeight), "-")) delta = -1;
            if (Button(new Rect(rect.xMax - buttonWidth, y, buttonWidth, buttonHeight), "+")) delta = 1;
            Rect value = new Rect(rect.x + buttonWidth + 3f, y, rect.width - buttonWidth * 2f - 6f, buttonHeight);
            Chip(value, valueText, valueColor);
            if (tooltip != null) TooltipHandler.TipRegion(value, tooltip);
            return delta;
        }

        /// <summary>Entry of a vertical navigation list. Returns true when clicked.</summary>
        public static bool NavItem(Rect rect, string label, bool selected)
        {
#if RETHEMED
            if (Themed)
            {
                try
                {
                    return RethemedSkin.NavItem(rect, label, selected);
                }
                catch (Exception ex)
                {
                    Fail(ex);
                }
            }
#endif
            if (selected) Widgets.DrawHighlightSelected(rect);
            Widgets.DrawHighlightIfMouseover(rect);
            TextAnchor previousAnchor = Text.Anchor;
            Text.Anchor = TextAnchor.MiddleLeft;
            Widgets.Label(new Rect(rect.x + 10f, rect.y, rect.width - 10f, rect.height), label);
            Text.Anchor = previousAnchor;
            return Widgets.ButtonInvisible(rect);
        }

        /// <summary>Rounded tag with a short status, such as "11 covered".</summary>
        public static void Pill(Rect rect, string text, Color textColor, Color background)
        {
#if RETHEMED
            if (Themed)
            {
                try
                {
                    RethemedSkin.Pill(rect, text, textColor, background);
                    return;
                }
                catch (Exception ex)
                {
                    Fail(ex);
                }
            }
#endif
            TextAnchor previousAnchor = Text.Anchor;
            Text.Anchor = TextAnchor.MiddleCenter;
            Color previousColor = GUI.color;
            GUI.color = textColor;
            Widgets.Label(rect, text);
            GUI.color = previousColor;
            Text.Anchor = previousAnchor;
        }

        /// <summary>Width a <see cref="Pill"/> needs for its text.</summary>
        public static float PillWidth(string text)
        {
            GameFont previousFont = Text.Font;
            Text.Font = GameFont.Small;
            float width = Text.CalcSize(text).x;
            Text.Font = previousFont;
            return Mathf.Ceil(width + 22f);
        }

        /// <summary>Search box. Returns true when the text changed.</summary>
        public static bool SearchField(Rect rect, ref string text, string hint)
        {
#if RETHEMED
            if (Themed)
            {
                try
                {
                    string themedText = text ?? string.Empty;
                    bool changed = RethemedSkin.SearchField(rect, ref themedText, hint);
                    text = themedText;
                    return changed;
                }
                catch (Exception ex)
                {
                    Fail(ex);
                }
            }
#endif
            string before = text ?? string.Empty;
            text = Widgets.TextField(rect, before);
            if (text.NullOrEmpty() && !hint.NullOrEmpty())
            {
                Color previousColor = GUI.color;
                GUI.color = TextFaint;
                TextAnchor previousAnchor = Text.Anchor;
                Text.Anchor = TextAnchor.MiddleLeft;
                Widgets.Label(new Rect(rect.x + 6f, rect.y, rect.width - 6f, rect.height), hint);
                Text.Anchor = previousAnchor;
                GUI.color = previousColor;
            }
            return text != before;
        }

        /// <summary>Trash-can icon button. Returns true when clicked.</summary>
        public static bool DeleteButton(Rect rect, string tooltip = null)
        {
            bool clicked = false;
            bool drawn = false;
#if RETHEMED
            if (Themed)
            {
                try
                {
                    clicked = RethemedSkin.DeleteButton(rect);
                    drawn = true;
                }
                catch (Exception ex)
                {
                    Fail(ex);
                }
            }
#endif
            if (!drawn)
            {
                clicked = Widgets.ButtonImage(rect, TexButton.Delete, Color.white, GenUI.SubtleMouseoverColor);
            }
            if (tooltip != null)
            {
                TooltipHandler.TipRegion(rect, tooltip);
            }
            return clicked;
        }
    }
}
