using Verse;

namespace Automated_Work_Assignment
{
    /// <summary>
    /// Settings shared by every save. Everything about how work is assigned lives per save in
    /// <see cref="AutomatedWork_SaveData"/>; this only holds preferences about the mod's own UI.
    /// </summary>
    public class AutomatedWork_GlobalSettings : ModSettings
    {
        /// <summary>
        /// Draw AWA's windows and Work tab buttons with the [LFS] UI Rethemed style when its Core is active.
        /// </summary>
        public bool useRethemedStyle = true;

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref useRethemedStyle, "useRethemedStyle", true);
        }
    }
}
