using System;
using UnityEngine;

[Serializable]
public sealed class TourOnlineAdaptationSettings
{
    [SerializeField, Min(0.1f)] private float highErrorThreshold = 1f;
    [SerializeField, Min(1)] private int consecutiveErrorLimit = 2;
    [SerializeField, Min(1)] private int additionalSamples = 10;
    [SerializeField, Range(1, RDWPredictionSettings.MaximumSampleCount)] private int maximumSamples = 40;

    internal float HighErrorThreshold => highErrorThreshold > 0f && !float.IsInfinity(highErrorThreshold) ? highErrorThreshold : 1f;
    internal int ConsecutiveErrorLimit => Math.Max(1, consecutiveErrorLimit);
    internal int AdditionalSamples => Math.Min(RDWPredictionSettings.MaximumSampleCount, Math.Max(1, additionalSamples));
    internal int MaximumSamples => Math.Min(RDWPredictionSettings.MaximumSampleCount, Math.Max(1, maximumSamples));
}

[Serializable]
internal sealed class TourCalibrationBin
{
    public double lowerBound;
    public double upperBound;
    public int count;
    public double meanForecast;
    public double observedFrequency;
}

internal sealed class TourPredictionFeedback
{
    private const int BinCount = 5;

    private struct BinTotals
    {
        public int Count;
        public double Forecast;
        public int Occurrences;
    }

    private readonly BinTotals[] bins = new BinTotals[BinCount];
    private int observations;
    private int probabilityObservations;
    private int confidenceObservations;
    private int consecutiveHighErrors;
    private int increasedSampleCount;
    private double absoluteErrors;
    private double probabilitySquaredErrors;
    private double confidenceSum;

    public int GetSampleCount(int baselineSamples) => Math.Max(baselineSamples, increasedSampleCount);

    public bool Observe(double expected, double? probability, double? confidence, int actual, bool allowAdaptation,
        int baselineSamples, TourOnlineAdaptationSettings settings, TourSessionLog.Entry entry)
    {
        entry.resetCountError = -1d;
        entry.segmentBrierScore = -1d;
        bool increased = false;
        if (expected >= 0d && !double.IsInfinity(expected) && actual >= 0)
        {
            double error = actual - expected;
            double absoluteError = Math.Abs(error);
            entry.resetCountError = error;
            observations++;
            absoluteErrors += absoluteError;
            if (IsUnitInterval(probability))
                entry.segmentBrierScore = ObserveProbability(probability.Value, actual > 0);
            if (IsUnitInterval(confidence))
            {
                confidenceSum += confidence.Value;
                confidenceObservations++;
            }

            if (settings != null)
            {
                consecutiveHighErrors = absoluteError >= settings.HighErrorThreshold ? consecutiveHighErrors + 1 : 0;
                int samples = GetSampleCount(baselineSamples);
                if (allowAdaptation && consecutiveHighErrors >= settings.ConsecutiveErrorLimit && samples < settings.MaximumSamples)
                {
                    increasedSampleCount = Math.Min(settings.MaximumSamples, samples + settings.AdditionalSamples);
                    consecutiveHighErrors = 0;
                    increased = true;
                }
            }
        }
        else
        {
            // A missing or aborted observation breaks the consecutive run.
            consecutiveHighErrors = 0;
        }

        WriteFields(entry);
        entry.nextPredictionSampleCount = GetSampleCount(baselineSamples);
        entry.sampleCountIncreased = increased;
        return increased;
    }

    public void AddTrialFields(TourSessionLog.Entry entry)
    {
        WriteFields(entry);
        if (probabilityObservations == 0)
            return;

        entry.probabilityCalibrationBins = new TourCalibrationBin[BinCount];
        double weightedGap = 0d;
        for (int index = 0; index < BinCount; index++)
        {
            var totals = bins[index];
            var bin = new TourCalibrationBin
            {
                lowerBound = (double)index / BinCount,
                upperBound = (double)(index + 1) / BinCount,
                count = totals.Count,
                meanForecast = totals.Count > 0 ? totals.Forecast / totals.Count : -1d,
                observedFrequency = totals.Count > 0 ? (double)totals.Occurrences / totals.Count : -1d
            };
            entry.probabilityCalibrationBins[index] = bin;
            if (totals.Count > 0)
                weightedGap += totals.Count * Math.Abs(bin.meanForecast - bin.observedFrequency);
        }

        entry.probabilityCalibrationEce = weightedGap / probabilityObservations;
    }

    private double ObserveProbability(double probability, bool occurred)
    {
        int outcome = occurred ? 1 : 0;
        int index = Math.Min(BinCount - 1, (int)(probability * BinCount));
        bins[index].Count++;
        bins[index].Forecast += probability;
        bins[index].Occurrences += outcome;
        double error = (probability - outcome) * (probability - outcome);
        probabilitySquaredErrors += error;
        probabilityObservations++;
        return error;
    }

    private void WriteFields(TourSessionLog.Entry entry)
    {
        entry.predictionObservationCount = observations;
        entry.probabilityObservationCount = probabilityObservations;
        entry.resetCountMae = observations > 0 ? absoluteErrors / observations : -1d;
        entry.brierScore = probabilityObservations > 0 ? probabilitySquaredErrors / probabilityObservations : -1d;
        entry.meanPredictionConfidence = confidenceObservations > 0 ? confidenceSum / confidenceObservations : -1d;
        entry.probabilityCalibrationEce = -1d;
        entry.consecutiveHighPredictionErrors = consecutiveHighErrors;
    }

    private static bool IsUnitInterval(double? value) => value.HasValue && value.Value >= 0d && value.Value <= 1d;
}
