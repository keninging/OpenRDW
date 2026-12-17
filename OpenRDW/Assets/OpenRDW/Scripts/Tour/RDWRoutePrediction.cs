using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

public sealed class RDWResetStatistics
{
    public IReadOnlyList<int> ResetCounts { get; }
    public IReadOnlyDictionary<int, int> ResetCountDistribution { get; }
    public double ExpectedResetCount { get; }
    public double ResetProbability { get; }
    public double ResetCountStandardDeviation { get; }
    public double ProbabilityLowerBound { get; }
    public double ProbabilityUpperBound { get; }

    // Precision of the scenario probability estimate, measured as one minus its 95% Wilson interval width.
    public double Confidence => 1d - (ProbabilityUpperBound - ProbabilityLowerBound);

    internal RDWResetStatistics(int[] resetCounts)
    {
        ResetCounts = Array.AsReadOnly(resetCounts);
        var counts = new SortedDictionary<int, int>();
        int withReset = 0;
        int sum = 0;
        foreach (int resets in resetCounts)
        {
            counts.TryGetValue(resets, out int frequency);
            counts[resets] = frequency + 1;
            sum += resets;
            if (resets > 0)
                withReset++;
        }

        ResetCountDistribution = new ReadOnlyDictionary<int, int>(counts);
        int sampleCount = resetCounts.Length;
        ExpectedResetCount = (double)sum / sampleCount;
        ResetProbability = (double)withReset / sampleCount;
        double squaredErrors = 0d;
        foreach (int resets in resetCounts)
            squaredErrors += (resets - ExpectedResetCount) * (resets - ExpectedResetCount);
        ResetCountStandardDeviation = sampleCount > 1 ? Math.Sqrt(squaredErrors / (sampleCount - 1)) : 0d;

        const double z95 = 1.95996398454005d;
        double scale = z95 * z95 / sampleCount;
        double center = (ResetProbability + scale / 2d) / (1d + scale);
        double radius = z95 * Math.Sqrt((ResetProbability * (1d - ResetProbability) + scale / 4d) / sampleCount)
            / (1d + scale);
        ProbabilityLowerBound = Math.Max(0d, center - radius);
        ProbabilityUpperBound = Math.Min(1d, center + radius);
    }
}

public sealed class RDWRoutePrediction
{
    public bool Feasible => Failure == null;
    public string Failure { get; }
    public bool ResourceExhausted { get; }
    public int RequestedSampleCount { get; }
    public IReadOnlyList<float> SampleSpeedMultipliers { get; }
    public IReadOnlyList<RDWRouteEvaluation> Samples { get; }
    public IReadOnlyList<RDWRouteEvaluation> Baseline { get; }
    public RDWResetStatistics Statistics { get; }
    public float MinimumClearance { get; }
    public float MaximumSimulatedSeconds { get; }
    public double ElapsedMilliseconds { get; }
    public RDWMotionModel MotionModel { get; }
    public string MotionModelId => RDWMotionModelIds.ToId(MotionModel);

    internal RDWRoutePrediction(int requested, float[] speeds, RDWRouteEvaluation[] samples,
        RDWRouteEvaluation[] baseline, string failure, double elapsedMilliseconds)
        : this(RDWMotionModel.AutoPilotShadow, requested, speeds, samples, baseline, failure, elapsedMilliseconds)
    {
    }

    internal RDWRoutePrediction(RDWMotionModel motionModel, int requested, float[] speeds,
        RDWRouteEvaluation[] samples, RDWRouteEvaluation[] baseline, string failure,
        double elapsedMilliseconds)
    {
        MotionModel = motionModel;
        RequestedSampleCount = requested;
        SampleSpeedMultipliers = Array.AsReadOnly(speeds);
        Samples = Array.AsReadOnly(samples);
        Baseline = Array.AsReadOnly(baseline);
        Failure = failure;
        if (Feasible)
            Statistics = new RDWResetStatistics(samples.Select(sample => sample.ResetCount).ToArray());

        var evaluations = baseline.Concat(samples);
        ResourceExhausted = evaluations.Any(sample => sample.ResourceExhausted);
        MinimumClearance = evaluations.Select(sample => sample.MinimumClearance).DefaultIfEmpty(float.NaN).Min();
        MaximumSimulatedSeconds = evaluations.Select(sample => sample.SimulatedSeconds).DefaultIfEmpty(0f).Max();
        ElapsedMilliseconds = elapsedMilliseconds;
    }

    public RDWResetStatistics GetSegmentStatistics(int segmentIndex)
    {
        if (!Feasible)
            return null;
        if (segmentIndex < 0 || segmentIndex >= Samples[0].SegmentResetCounts.Count)
            throw new ArgumentOutOfRangeException(nameof(segmentIndex));
        return new RDWResetStatistics(Samples.Select(sample => sample.SegmentResetCounts[segmentIndex]).ToArray());
    }
}
