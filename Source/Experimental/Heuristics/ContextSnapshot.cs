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

        /// <summary>Free colonists on the map; food, medicine and injuries are compared per colonist.</summary>
        public int colonistCount;

        /// <summary>Free colonists currently needing medical rest or tending.</summary>
        public int injuredColonistCount;

        public const int FeatureCount = 8;

        // Base scales per feature: how far apart two situations must be in one feature to count
        // as "somewhat different" (similarity ~0.6 for one unit, ~0.13 for two).
        // Resource features are log-scaled so shortage vs normal is sharp while surplus vs surplus
        // (e.g. 1200 vs 2400 wood) barely changes similarity. Hour of day is ignored on purpose.
        private const float NutritionPerColonistDay = 1.6f;
        private const float FoodLogPivot = 3f;
        private const float MedicineLogPivot = 1.5f;
        private const float WoodLogPivot = 200f;
        private const float SteelLogPivot = 150f;
        private const float ComponentLogPivot = 5f;

        private const float FoodLogScale = 0.55f;
        private const float MedicineLogScale = 0.55f;
        private const float InjuredRatioScale = 0.25f;
        private const float TemperatureScale = 12f;
        private const float SeasonScaleDays = 10f;
        private const float WoodLogScale = 0.65f;
        private const float SteelLogScale = 0.65f;
        private const float ComponentLogScale = 0.65f;

        /// <summary>
        /// Weight given to observed feature variance when adapting scales to a work type's history.
        /// Features that vary widely across the player's past changes get a wider scale so unrelated
        /// resources/seasons don't suppress a consistent trigger (e.g. low food).
        /// </summary>
        private const float VarianceExpansionFactor = 2f;

        private static readonly float[] DefaultScales =
        {
            FoodLogScale,
            MedicineLogScale,
            InjuredRatioScale,
            TemperatureScale,
            SeasonScaleDays,
            WoodLogScale,
            SteelLogScale,
            ComponentLogScale
        };

        private float FoodDays => Mathf.Min(totalNutrition / (Mathf.Max(1, colonistCount) * NutritionPerColonistDay), 30f);
        private float MedicinePerColonist => Mathf.Min(medicineCount / (float)Mathf.Max(1, colonistCount), 10f);
        private float InjuredRatio => Mathf.Clamp01(injuredColonistCount / (float)Mathf.Max(1, colonistCount));

        private float FoodLog => Log1p(FoodDays / FoodLogPivot);
        private float MedicineLog => Log1p(MedicinePerColonist / MedicineLogPivot);
        private float WoodLog => Log1p(Mathf.Min(woodCount, 3000) / WoodLogPivot);
        private float SteelLog => Log1p(Mathf.Min(steelCount, 3000) / SteelLogPivot);
        private float ComponentLog => Log1p(Mathf.Min(componentCount, 60) / ComponentLogPivot);

        private static float Log1p(float x) => (float)Math.Log(1.0 + Math.Max(0.0, x));

        /// <summary>
        /// How alike two situations are, from 1 (same) toward 0 (unrelated), using the default
        /// per-feature scales.
        /// </summary>
        public float SimilarityTo(ContextSnapshot other) => SimilarityTo(other, DefaultScales);

        /// <summary>
        /// How alike two situations are, from 1 (same) toward 0 (unrelated), using custom per-feature
        /// scales (e.g. from <see cref="ComputeAdaptiveScales"/>).
        /// </summary>
        public float SimilarityTo(ContextSnapshot other, float[] scales)
        {
            if (scales == null || scales.Length < FeatureCount) scales = DefaultScales;

            int dayGap = CircularDayGap(dayOfYear, other.dayOfYear);

            float distanceSq = 0f;
            distanceSq += Square((FoodLog - other.FoodLog) / scales[0]);
            distanceSq += Square((MedicineLog - other.MedicineLog) / scales[1]);
            distanceSq += Square((InjuredRatio - other.InjuredRatio) / scales[2]);
            distanceSq += Square((outdoorTemperature - other.outdoorTemperature) / scales[3]);
            distanceSq += Square(dayGap / scales[4]);
            distanceSq += Square((WoodLog - other.WoodLog) / scales[5]);
            distanceSq += Square((SteelLog - other.SteelLog) / scales[6]);
            distanceSq += Square((ComponentLog - other.ComponentLog) / scales[7]);
            return (float)Math.Exp(-0.5 * distanceSq);
        }

        /// <summary>
        /// Computes adaptive per-feature scales from a set of past contexts for one work type.
        /// Features that stayed tightly clustered across those changes keep their tight base scale;
        /// features that varied widely expand proportionally so irrelevant fluctuations don't kill matches.
        /// </summary>
        public static float[] ComputeAdaptiveScales(System.Collections.Generic.IReadOnlyList<ContextSnapshot> samples, System.Collections.Generic.IReadOnlyList<float> weights)
        {
            float[] scales = (float[])DefaultScales.Clone();
            if (samples == null || weights == null || samples.Count < 2 || samples.Count != weights.Count)
            {
                return scales;
            }

            float totalWeight = 0f;
            for (int i = 0; i < weights.Count; i++) totalWeight += weights[i];
            if (totalWeight <= 0.0001f) return scales;

            float[] means = new float[FeatureCount];
            double sinSum = 0.0;
            double cosSum = 0.0;
            double twoPiOverYear = 2.0 * Math.PI / GenDate.DaysPerYear;

            for (int i = 0; i < samples.Count; i++)
            {
                float w = weights[i];
                ContextSnapshot s = samples[i];
                means[0] += w * s.FoodLog;
                means[1] += w * s.MedicineLog;
                means[2] += w * s.InjuredRatio;
                means[3] += w * s.outdoorTemperature;
                means[5] += w * s.WoodLog;
                means[6] += w * s.SteelLog;
                means[7] += w * s.ComponentLog;

                double angle = s.dayOfYear * twoPiOverYear;
                sinSum += w * Math.Sin(angle);
                cosSum += w * Math.Cos(angle);
            }

            for (int f = 0; f < FeatureCount; f++) means[f] /= totalWeight;
            double meanAngle = Math.Atan2(sinSum, cosSum);
            if (meanAngle < 0.0) meanAngle += 2.0 * Math.PI;
            int meanDay = Mathf.RoundToInt((float)(meanAngle / twoPiOverYear)) % GenDate.DaysPerYear;

            float[] variances = new float[FeatureCount];
            for (int i = 0; i < samples.Count; i++)
            {
                float w = weights[i];
                ContextSnapshot s = samples[i];
                variances[0] += w * Square(s.FoodLog - means[0]);
                variances[1] += w * Square(s.MedicineLog - means[1]);
                variances[2] += w * Square(s.InjuredRatio - means[2]);
                variances[3] += w * Square(s.outdoorTemperature - means[3]);
                variances[4] += w * Square(CircularDayGap(s.dayOfYear, meanDay));
                variances[5] += w * Square(s.WoodLog - means[5]);
                variances[6] += w * Square(s.SteelLog - means[6]);
                variances[7] += w * Square(s.ComponentLog - means[7]);
            }

            for (int f = 0; f < FeatureCount; f++)
            {
                float variance = variances[f] / totalWeight;
                scales[f] = Mathf.Sqrt(DefaultScales[f] * DefaultScales[f] + variance * VarianceExpansionFactor);
            }
            return scales;
        }

        private static int CircularDayGap(int dayA, int dayB)
        {
            int gap = Math.Abs(dayA - dayB) % GenDate.DaysPerYear;
            return Math.Min(gap, GenDate.DaysPerYear - gap);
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

            var colonists = map.mapPawns.FreeColonists;
            snapshot.colonistCount = colonists.Count;
            int injured = 0;
            for (int i = 0; i < colonists.Count; i++)
            {
                Pawn pawn = colonists[i];
                if (pawn == null || pawn.Dead) continue;
                if (HealthAIUtility.ShouldSeekMedicalRest(pawn) || (pawn.health != null && pawn.health.HasHediffsNeedingTend()))
                {
                    injured++;
                }
            }
            snapshot.injuredColonistCount = injured;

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
            Scribe_Values.Look(ref injuredColonistCount, "injuredColonistCount", 0);
        }
    }
}
