#if RETHEMED
using System.Runtime.CompilerServices;
using RimWorld;
using UIRethemed.Core;
using UnityEngine;
using Verse;
using Verse.Sound;

namespace Automated_Work_Assignment
{
    /// <summary>
    /// The only calls into [LFS] UI Rethemed Core. Reached only through <see cref="Skin"/> while the mod is
    /// active. Signatures use no UI Rethemed types, and nothing is inlined, so a missing or changed API
    /// throws inside Skin's try blocks instead of breaking the methods that call Skin.
    /// </summary>
    internal static class RethemedSkin
    {
        private const float TitleHeight = 36f;
        private const float Pad = 12f;
        private const float TickSize = 20f;

        // Salts keep the hover animations of these widgets apart from UI Rethemed's own
        private const int HeaderSalt = 63101;
        private const int RowSalt = 63102;
        private const int NavSalt = 63103;

        private const string SearchControl = "AWA_SearchJobs";

        /// <summary>Ticks of the same group can be painted by dragging across them, like UI Rethemed's own lists.</summary>
        private static readonly object TickGroup = new object();

        /// <summary>When each window was first drawn, for the opening animation of its title bar.</summary>
        private static readonly ConditionalWeakTable<Window, StrongBox<float>> openedAt = new ConditionalWeakTable<Window, StrongBox<float>>();

        /// <summary>Background, title bar with close button, and border; returns the content area.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static Rect Frame(Window window, Rect inRect, string title)
        {
            float age = float.MaxValue;
            if (ThemeMotion.On)
            {
                age = ThemeMotion.Now - openedAt.GetValue(window, _ => new StrongBox<float>(ThemeMotion.Now)).Value;
            }
            Rounded.WindowBackground(inRect);
            Rect titleBar = new Rect(inRect.x, inRect.y, inRect.width, TitleHeight);
            CoreWidgets.TitleBar(titleBar, null, title ?? string.Empty, age, () => window.Close());
            Rounded.Border(inRect, Rounded.WindowBorderColor);
            return new Rect(inRect.x, titleBar.yMax, inRect.width, inRect.height - TitleHeight).ContractedBy(Pad);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static bool Button(Rect rect, string label, bool active) =>
            CoreWidgets.Button(rect, label, enabled: active);

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static float ButtonWidth(string label) => CoreWidgets.ButtonWidth(label, false);

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static bool StateButton(Rect rect, string label, bool state) =>
            CoreWidgets.Button(rect, label, accent: state ? Theme.HighlightGreen : Theme.HighlightRed, on: true);

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static bool Choice(Rect rect, string label, bool selected) =>
            CoreWidgets.Button(rect, label, accent: Theme.HighlightGreen, on: selected);

        /// <summary>Returns the new value.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static bool Checkbox(Rect rect, bool value) =>
            CoreWidgets.Tick(rect, TickGroup, value, Theme.HighlightGreen) ?? value;

        /// <summary>Label on the left, tick box on the right like vanilla. Returns the new value.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static bool CheckboxLabeled(Rect rect, string label, bool value, bool dimmed)
        {
            float hover = ThemeMotion.Hover(rect, RowSalt, Mouse.IsOver(rect));
            if (hover > 0f)
            {
                Rounded.Fill(rect, new Color(1f, 1f, 1f, 0.05f * hover));
            }
            Rect box = new Rect(rect.xMax - TickSize - 2f, Mathf.Round(rect.center.y - TickSize / 2f), TickSize, TickSize);
            Rect labelRect = new Rect(rect.x, rect.y, box.x - rect.x - 6f, rect.height);
            Theme.Label(labelRect, label, TextAnchor.MiddleLeft, dimmed ? Theme.TextFaint : Color.Lerp(Theme.TextBright, Color.white, hover), GameFont.Small);

            bool? ticked = CoreWidgets.Tick(box, TickGroup, value, Theme.HighlightGreen);
            if (ticked.HasValue) return ticked.Value;
            if (Widgets.ButtonInvisible(labelRect))
            {
                (value ? SoundDefOf.Checkbox_TurnedOff : SoundDefOf.Checkbox_TurnedOn).PlayOneShotOnCamera();
                return !value;
            }
            return value;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static bool SectionHeader(Rect rect, string label, bool collapsed)
        {
            float hover = ThemeMotion.Hover(rect, HeaderSalt, Mouse.IsOver(rect));
            if (hover > 0f)
            {
                Rounded.Fill(rect, new Color(1f, 1f, 1f, 0.05f * hover));
            }
            Rect icon = new Rect(rect.x + 2f, Mathf.Round(rect.center.y - 8f), 16f, 16f);
            GUI.color = Color.Lerp(Theme.TextDim, Color.white, hover);
            CoreWidgets.DrawIcon(icon, collapsed ? CoreWidgets.CollapsedTex : CoreWidgets.ExpandedTex);
            GUI.color = Color.white;
            CoreWidgets.Line(new Rect(icon.xMax + 6f, rect.y, rect.xMax - icon.xMax - 8f, rect.height), label, Theme.TextBright);
            return Widgets.ButtonInvisible(rect);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void Section(Rect rect) => Rounded.Fill(rect, Theme.BGLight);

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void Selected(Rect rect) => CoreWidgets.LitFace(rect, Theme.HighlightGreen, 0f);

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void Chip(Rect rect, string text, Color color)
        {
            bool off = color == Skin.Line;
            Rounded.Fill(rect, off ? Theme.BGDark : new Color(color.r, color.g, color.b, 0.22f));
            Rounded.Border(rect, off ? Theme.BGLight : color);
            CoreWidgets.Line(rect, text, off ? Theme.TextFaint : Color.white, GameFont.Small, TextAnchor.MiddleCenter);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static bool NavItem(Rect rect, string label, bool selected)
        {
            float hover = ThemeMotion.Hover(rect, NavSalt, Mouse.IsOver(rect));
            if (selected)
            {
                CoreWidgets.LitFace(rect, Theme.HighlightGreen, hover);
            }
            else if (hover > 0f)
            {
                Rounded.Fill(rect, new Color(1f, 1f, 1f, 0.05f * hover));
            }
            CoreWidgets.Line(new Rect(rect.x + 12f, rect.y, rect.width - 16f, rect.height), label,
                selected ? Color.white : Color.Lerp(Theme.TextDim, Color.white, hover));
            return Widgets.ButtonInvisible(rect);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void Pill(Rect rect, string text, Color textColor, Color background)
        {
            Rounded.Fill(rect, background);
            CoreWidgets.Line(rect, text, textColor, GameFont.Small, TextAnchor.MiddleCenter);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static bool SearchField(Rect rect, ref string text, string hint) =>
            UIRethemed.Core.SearchField.Draw(rect, ref text, SearchControl, hint);

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static bool DeleteButton(Rect rect) =>
            CoreWidgets.IconButton(rect, CoreWidgets.DeleteTex, null);
    }
}
#endif
