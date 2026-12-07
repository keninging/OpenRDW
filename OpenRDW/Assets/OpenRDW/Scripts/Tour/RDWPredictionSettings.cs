using System;
using UnityEngine;

[Serializable]
public sealed class RDWPredictionSettings
{
    public const int MaximumSampleCount = 64;

    [SerializeField, Range(1, MaximumSampleCount)] private int sampleCount = 20;
    [SerializeField] private int randomSeed = 20_261_207;
    [SerializeField, Range(0.9f, 1.1f)] private float minimumSpeedMultiplier = 0.9f;
    [SerializeField, Range(0.9f, 1.1f)] private float maximumSpeedMultiplier = 1.1f;

    public int SampleCount => Mathf.Clamp(sampleCount, 1, MaximumSampleCount);
    public int RandomSeed => randomSeed;
    public float MinimumSpeedMultiplier => minimumSpeedMultiplier;
    public float MaximumSpeedMultiplier => maximumSpeedMultiplier;

    public RDWPredictionSettings() { }

    public RDWPredictionSettings(int sampleCount, int randomSeed, float minimumSpeedMultiplier = 0.9f,
        float maximumSpeedMultiplier = 1.1f)
    {
        this.sampleCount = sampleCount;
        this.randomSeed = randomSeed;
        this.minimumSpeedMultiplier = minimumSpeedMultiplier;
        this.maximumSpeedMultiplier = maximumSpeedMultiplier;
    }

    internal void ValidateSpeedRange()
    {
        if (!(minimumSpeedMultiplier >= 0.9f && maximumSpeedMultiplier <= 1.1f &&
              minimumSpeedMultiplier <= maximumSpeedMultiplier))
            throw new ArgumentException("Prediction speed bounds must be ordered and inside the baseline 0.9–1.1 range.");
    }
}
