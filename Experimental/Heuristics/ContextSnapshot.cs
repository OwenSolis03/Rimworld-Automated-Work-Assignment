using System;
using RimWorld;
using UnityEngine;
using Verse;

namespace Automated_Work_Assignment.Experimental.Heuristics
{
    /// <summary>
    /// Represents the game state at the exact moment a player changes a work priority.
    /// Used by the Heuristic module to understand the context of player decisions.
    /// </summary>
    public struct ContextSnapshot : IExposable
    {
        public int dayOfYear;
        public int hourOfDay;
        public float outdoorTemperature;
        
        // Key resources
        public float totalNutrition;
        public int woodCount;
        public int steelCount;
        public int medicineCount;
        public int componentCount;

        /// <summary>Free colonists on the map; food and medicine are compared per colonist.</summary>
        public int colonistCount;

        // How far apart two situations must be in one feature to count as "somewhat different"
        // (similarity ~0.6 for one unit, ~0.13 for two). Hour of day is ignored on purpose:
        // priorities get changed at any hour.
        private const float NutritionPerColonistDay = 1.6f;
        private const float FoodDaysScale = 4f;
        private const float MedicineScale = 1.5f;
        private const float TemperatureScale = 12f;
        private const float SeasonScaleDays = 10f;
        private const float WoodScale = 400f;
        private const float SteelScale = 300f;
        private const float ComponentScale = 8f;

        private float FoodDays => Mathf.Min(totalNutrition / (Mathf.Max(1, colonistCount) * NutritionPerColonistDay), 30f);
        private float MedicinePerColonist => Mathf.Min(medicineCount / (float)Mathf.Max(1, colonistCount), 10f);

        /// <summary>
        /// How alike two situations are, from 1 (same) toward 0 (unrelated): a Gaussian of the
        /// distance between food days, medicine per colonist, temperature, season and materials.
        /// </summary>
        public float SimilarityTo(ContextSnapshot other)
        {
            int dayGap = Math.Abs(dayOfYear - other.dayOfYear) % GenDate.DaysPerYear;
            dayGap = Math.Min(dayGap, GenDate.DaysPerYear - dayGap); // the year wraps around

            float distanceSq = 0f;
            distanceSq += Square((FoodDays - other.FoodDays) / FoodDaysScale);
            distanceSq += Square((MedicinePerColonist - other.MedicinePerColonist) / MedicineScale);
            distanceSq += Square((outdoorTemperature - other.outdoorTemperature) / TemperatureScale);
            distanceSq += Square(dayGap / SeasonScaleDays);
            distanceSq += Square((Mathf.Min(woodCount, 3000) - Mathf.Min(other.woodCount, 3000)) / WoodScale);
            distanceSq += Square((Mathf.Min(steelCount, 3000) - Mathf.Min(other.steelCount, 3000)) / SteelScale);
            distanceSq += Square((Mathf.Min(componentCount, 60) - Mathf.Min(other.componentCount, 60)) / ComponentScale);
            return (float)Math.Exp(-0.5 * distanceSq);
        }

        private static float Square(float value) => value * value;

        /// <summary>
        /// Captures the current state of the map.
        /// </summary>
        public static ContextSnapshot Capture(Map map)
        {
            ContextSnapshot snapshot = new ContextSnapshot();
            
            snapshot.dayOfYear = GenDate.DayOfYear(Find.TickManager.TicksAbs, Find.WorldGrid.LongLatOf(map.Tile).x);
            snapshot.hourOfDay = GenDate.HourOfDay(Find.TickManager.TicksAbs, Find.WorldGrid.LongLatOf(map.Tile).x);
            snapshot.outdoorTemperature = map.mapTemperature.OutdoorTemp;

            // Gather critical resources using the efficient ResourceCounter
            snapshot.totalNutrition = map.resourceCounter.TotalHumanEdibleNutrition;
            snapshot.woodCount = map.resourceCounter.GetCount(ThingDefOf.WoodLog);
            snapshot.steelCount = map.resourceCounter.GetCount(ThingDefOf.Steel);
            snapshot.medicineCount = map.resourceCounter.GetCount(ThingDefOf.MedicineIndustrial) + 
                                     map.resourceCounter.GetCount(ThingDefOf.MedicineHerbal) + 
                                     map.resourceCounter.GetCount(ThingDefOf.MedicineUltratech);
            snapshot.componentCount = map.resourceCounter.GetCount(ThingDefOf.ComponentIndustrial);
            snapshot.colonistCount = map.mapPawns.FreeColonistsCount;

            return snapshot;
        }

        public void ExposeData()
        {
            Scribe_Values.Look(ref dayOfYear, "dayOfYear", 0);
            Scribe_Values.Look(ref hourOfDay, "hourOfDay", 0);
            Scribe_Values.Look(ref outdoorTemperature, "outdoorTemperature", 0f);
            
            Scribe_Values.Look(ref totalNutrition, "totalNutrition", 0f);
            Scribe_Values.Look(ref woodCount, "woodCount", 0);
            Scribe_Values.Look(ref steelCount, "steelCount", 0);
            Scribe_Values.Look(ref medicineCount, "medicineCount", 0);
            Scribe_Values.Look(ref componentCount, "componentCount", 0);
            Scribe_Values.Look(ref colonistCount, "colonistCount", 0);
        }
    }
}
