using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace Automated_Work_Assignment
{
    /// <summary>
    /// A static utility class responsible for detecting the presence of specific other mods
    /// that Automated Work Assignment might interact with. It manages compatibility states
    /// and facilitates reflection-based interaction, particularly with Vanilla Skills Expanded (VSE),
    /// to access features without requiring a hard dependency.
    /// </summary>
    [StaticConstructorOnStartup]
    public static class ModDetector
    {
        // --- Public detection flags ---
        
        /// <summary>
        /// Gets a boolean value indicating whether the 'Vanilla Skills Expanded' mod
        /// is currently loaded and active in the game. Determined at startup.
        /// </summary>
        public static bool VSEIsActive { get; private set; }
        
        /// <summary>
        /// Gets a boolean value indicating whether the 'Alpha Skills' mod
        /// is currently loaded and active in the game. Determined at startup.
        /// </summary>
        public static bool AlphaSkillsIsActive { get; private set; }

        /// <summary>
        /// Gets a boolean value indicating whether '[LFS] UI Rethemed - Core' is currently loaded
        /// and active. When it is, <see cref="Skin"/> draws AWA's UI with its style. Determined at startup.
        /// </summary>
        public static bool RethemedCoreIsActive { get; private set; }

        /// <summary>
        /// Gets a boolean value indicating whether '[LFS] UI Rethemed - Work' is currently loaded and active.
        /// It replaces the Work tab, so the mod's buttons move into its title bar. Determined at startup.
        /// </summary>
        public static bool RethemedWorkIsActive { get; private set; }

        // --- VSE Reflection Info (Internal access - used by other parts of this mod) ---
        
        /// <summary>
        /// Cached delegate for VSE's PassionManager.PassionToDef(Passion) method.
        /// Performance optimization: Uses a direct function pointer which is significantly faster than standard Reflection Invoke.
        /// </summary>
        internal static Func<Passion, object> VSE_PassionToDefDelegate { get; private set; } = null;

        /// <summary>
        /// Cached delegate for retrieving VSE's PassionDef.learnRateFactor field.
        /// Wraps the reflection call to handle null checks and type casting safely.
        /// </summary>
        internal static Func<object, float> VSE_GetLearnRateDelegate { get; private set; } = null;

        /// <summary>
        /// DEPRECATED: Kept for backward compatibility but no longer used.
        /// The mod now uses <see cref="VSE_PassionToDefDelegate"/> for improved performance.
        /// </summary>
        internal static MethodInfo VSE_PassionToDefMethod { get; private set; } = null;

        /// <summary>
        /// DEPRECATED: Kept for backward compatibility but no longer used.
        /// The mod now uses <see cref="VSE_GetLearnRateDelegate"/> for field access.
        /// </summary>
        internal static FieldInfo VSE_LearnRateFactorField { get; private set; } = null;

        private static MethodInfo vseIconGetter = null;
        private static readonly Dictionary<Passion, Texture2D> vsePassionIconCache = new Dictionary<Passion, Texture2D>();

        /// <summary>
        /// A private flag ensuring the reflection process to find VSE members is only attempted once
        /// during the application's lifetime to avoid redundant lookups and potential errors.
        /// </summary>
        private static bool reflectionAttempted = false;

        /// <summary>
        /// Gets a boolean value indicating whether the reflection attempt to locate necessary
        /// Vanilla Skills Expanded members (like methods and fields) was successful.
        /// This is false if VSE is inactive or if reflection failed.
        /// </summary>
        internal static bool VSEReflectionSuccess { get; private set; } = false;

        /// <summary>
        /// Static constructor, executed automatically on game startup.
        /// Checks for the presence of Vanilla Skills Expanded and Alpha Skills mods
        /// using their unique identifiers and updates the respective boolean flags.
        /// Logs the detection status for debugging purposes.
        /// </summary>
        static ModDetector()
        {
            // Use ModLister to check if mods with specific package IDs are active.
            VSEIsActive = ModLister.GetActiveModWithIdentifier("vanillaexpanded.skills", true) != null;
            AlphaSkillsIsActive = ModLister.GetActiveModWithIdentifier("sarg.alphaskills", true) != null;
            RethemedCoreIsActive = ModLister.GetActiveModWithIdentifier("LazyFridayStudio.UIRethemed.Core", true) != null;
            RethemedWorkIsActive = ModLister.GetActiveModWithIdentifier("LazyFridayStudio.UIRethemed.Work", true) != null;

            // Log the results to the game's console.
            Log.Message($"[AutoWork] Compatibility: Vanilla Skills Expanded {(VSEIsActive ? "DETECTED" : "NOT detected")}.");
            Log.Message($"[AutoWork] Compatibility: Alpha Skills {(AlphaSkillsIsActive ? "DETECTED" : "NOT detected")}.");
            Log.Message($"[AutoWork] Compatibility: [LFS] UI Rethemed Core {(RethemedCoreIsActive ? "DETECTED" : "NOT detected")}.");
            Log.Message($"[AutoWork] Compatibility: [LFS] UI Rethemed Work {(RethemedWorkIsActive ? "DETECTED" : "NOT detected")}.");

            // Note: Reflection initialization is deferred until actually needed via EnsureReflectionInitialized.
        }

        /// <summary>
        /// Ensures that the reflection process to find Vanilla Skills Expanded (VSE) members
        /// (methods and fields needed for compatibility) has been attempted. This method is designed
        /// to run only once. If VSE is active, it attempts to find the required members using
        /// Harmony's AccessTools and creates delegates for safer access.
        /// Updates <see cref="VSEReflectionSuccess"/> based on the outcome.
        /// Logs warnings or errors if reflection fails.
        /// </summary>
        internal static void EnsureReflectionInitialized()
        {
            // Prevent multiple reflection attempts.
            if (reflectionAttempted) return;
            reflectionAttempted = true;

            // Skip reflection if VSE isn't active.
            if (!VSEIsActive) return;

            try
            {
                // Attempt to get the Type objects for VSE classes by their fully qualified names.
                Type passionManagerType = AccessTools.TypeByName("VSE.Passions.PassionManager");
                Type passionDefType = AccessTools.TypeByName("VSE.Passions.PassionDef");

                // Check if the types were found.
                if (passionManagerType == null || passionDefType == null) {
                    Log.Warning("[AutoWork Compat] Could not find VSE PassionManager or PassionDef type via AccessTools. VSE compatibility features disabled.");
                    VSEReflectionSuccess = false;
                    return; // Stop if types aren't found.
                }

                // Attempt to get the specific method and field using AccessTools.
                VSE_PassionToDefMethod = AccessTools.Method(passionManagerType, "PassionToDef", new Type[] { typeof(Passion) });
                VSE_LearnRateFactorField = AccessTools.Field(passionDefType, "learnRateFactor");
                vseIconGetter = AccessTools.PropertyGetter(passionDefType, "Icon");

                // Create fast delegate for the method if found
                if (VSE_PassionToDefMethod != null)
                {
                    try
                    {
                        // Create a strongly-typed delegate for the static method (Func<Passion, object>)
                        // This allows invoking the method without the overhead of standard reflection
                        VSE_PassionToDefDelegate = (Func<Passion, object>)Delegate.CreateDelegate(
                            typeof(Func<Passion, object>), 
                            VSE_PassionToDefMethod
                        );
                        Log.Message("[AutoWork Compat] VSE PassionToDef delegate created successfully (10-50x faster than Invoke).");
                    }
                    catch (Exception ex)
                    {
                        Log.Warning($"[AutoWork Compat] Failed to create VSE PassionToDef delegate: {ex.Message}. Falling back to MethodInfo.Invoke (slower).");
                        VSE_PassionToDefDelegate = null;
                    }
                }

                // Create helper delegate for the field if found
                if (VSE_LearnRateFactorField != null)
                {
                    try
                    {
                        // Create a lambda delegate that wraps the field access
                        VSE_GetLearnRateDelegate = (obj) => 
                        {
                            if (obj == null) return 1f;
                            var value = VSE_LearnRateFactorField.GetValue(obj);
                            return value is float f ? f : 1f;
                        };
                        Log.Message("[AutoWork Compat] VSE LearnRateFactor delegate created successfully.");
                    }
                    catch (Exception ex)
                    {
                        Log.Warning($"[AutoWork Compat] Failed to create VSE LearnRateFactor delegate: {ex.Message}.");
                        VSE_GetLearnRateDelegate = null;
                    }
                }

                // Check if both delegates were successfully created.
                if (VSE_PassionToDefDelegate != null && VSE_GetLearnRateDelegate != null)
                {
                    VSEReflectionSuccess = true;
                    Log.Message("[AutoWork Compat] VSE reflection delegates fully initialized.");
                }
                else
                {
                    // Log specific warnings if either part failed.
                    if (VSE_PassionToDefDelegate == null) 
                        Log.Warning("[AutoWork Compat] VSE PassionToDef delegate creation failed.");
                    if (VSE_GetLearnRateDelegate == null) 
                        Log.Warning("[AutoWork Compat] VSE LearnRateFactor delegate creation failed.");
                    
                    // Still mark as success if we have the raw MethodInfo/FieldInfo available as fallback
                    VSEReflectionSuccess = (VSE_PassionToDefMethod != null && VSE_LearnRateFactorField != null);
                }

                if (vseIconGetter == null)
                {
                    Log.Warning("[AutoWork Compat] VSE PassionDef.Icon getter not found; passion icons will fall back to vanilla.");
                }
            }
            catch (Exception ex)
            {
                // Catch any unexpected exceptions during the reflection process.
                Log.Error($"[AutoWork Compat] Exception during VSE reflection initialization: {ex}");
                VSEReflectionSuccess = false; // Ensure failure state on exception.
            }
        }

        /// <summary>
        /// Returns the icon texture for <paramref name="passion"/>, using VSE's <c>PassionDef.Icon</c>
        /// when Vanilla Skills Expanded is active (so custom passions like Apathy, Natural and Critical
        /// render instead of disappearing, and Minor/Major match VSE's art). Results are cached per enum
        /// value; falls back to vanilla icons if VSE is inactive or unavailable.
        /// </summary>
        internal static Texture2D GetPassionIcon(Passion passion)
        {
            if (passion == Passion.None) return null;

            if (VSEIsActive)
            {
                EnsureReflectionInitialized();
                if (vsePassionIconCache.TryGetValue(passion, out Texture2D cached))
                {
                    return cached;
                }

                Texture2D resolved = null;
                if (vseIconGetter != null && (VSE_PassionToDefDelegate != null || VSE_PassionToDefMethod != null))
                {
                    try
                    {
                        object passionDefObj = VSE_PassionToDefDelegate != null
                            ? VSE_PassionToDefDelegate(passion)
                            : VSE_PassionToDefMethod.Invoke(null, new object[] { passion });
                        if (passionDefObj != null)
                        {
                            resolved = vseIconGetter.Invoke(passionDefObj, null) as Texture2D;
                        }
                    }
                    catch (Exception ex)
                    {
                        Log.ErrorOnce($"[AutoWork Compat] Failed to read VSE icon for passion '{passion}': {ex.Message}",
                            (int)passion ^ 202914);
                    }
                }

                resolved ??= VanillaPassionIcon(passion);
                vsePassionIconCache[passion] = resolved;
                return resolved;
            }

            return VanillaPassionIcon(passion);
        }

        private static Texture2D VanillaPassionIcon(Passion passion) =>
            passion == Passion.Major ? SkillUI.PassionMajorIcon
                : passion == Passion.Minor ? SkillUI.PassionMinorIcon : null;
    }
}