using RtlAir.Dsp;
using Xunit;

namespace RtlAir.Dsp.Tests;

public class IqAnalysisTests
{
    private const int SampleRateHz = 960_000;

    // Noise, plus an optional FM-like signal spread over ±60kHz around the center.
    // 雑音に、中心の ±60kHz に広がる FM 風の信号を必要に応じて加えたもの。
    private static byte[] Synthesize(double signalAmplitude, double noise, double dcOffset = 0, double seconds = 0.5)
    {
        var random = new Random(3);
        int count = (int)(seconds * SampleRateHz);
        var iq = new byte[2 * count];
        double phase = 0;
        for (int n = 0; n < count; n++)
        {
            phase += 2 * Math.PI * 60_000 * Math.Sin(2 * Math.PI * 1_000 * n / SampleRateHz) / SampleRateHz;
            double i = signalAmplitude * Math.Cos(phase) + noise * Gaussian(random) + dcOffset;
            double q = signalAmplitude * Math.Sin(phase) + noise * Gaussian(random);
            iq[2 * n] = (byte)Math.Clamp(Math.Round(127.5 + i), 0, 255);
            iq[2 * n + 1] = (byte)Math.Clamp(Math.Round(127.5 + q), 0, 255);
        }
        return iq;
    }

    private static double Gaussian(Random random) =>
        Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) * Math.Cos(2 * Math.PI * random.NextDouble());

    [Fact]
    public void StrongSignalIsClear()
    {
        IqReport? report = IqAnalysis.Analyze(Synthesize(signalAmplitude: 60, noise: 3), SampleRateHz);

        Assert.NotNull(report);
        Assert.Equal(SignalVerdict.Clear, report.Verdict);
        Assert.Equal(0, report.ClippedPercent);
    }

    [Fact]
    public void NoiseAloneIsNoSignal()
    {
        IqReport? report = IqAnalysis.Analyze(Synthesize(signalAmplitude: 0, noise: 10), SampleRateHz);

        Assert.NotNull(report);
        Assert.Equal(SignalVerdict.None, report.Verdict);
        Assert.InRange(report.ChannelToNoiseDb, -3, 3);
    }

    [Fact]
    public void ReportsOverload()
    {
        IqReport? report = IqAnalysis.Analyze(Synthesize(signalAmplitude: 150, noise: 3), SampleRateHz);

        Assert.NotNull(report);
        Assert.True(report.ClippedPercent > 10);
    }

    [Fact]
    public void ReportsDcOffset()
    {
        IqReport? report = IqAnalysis.Analyze(Synthesize(signalAmplitude: 40, noise: 3, dcOffset: 12.75), SampleRateHz);

        Assert.NotNull(report);
        Assert.InRange(report.DcOffsetI, 0.05, 0.15);
        Assert.InRange(report.DcOffsetQ, -0.03, 0.03);
    }

    [Fact]
    public void FullScaleToneIsZeroDbfs()
    {
        // A constant-amplitude signal that just reaches full scale has a power of 0 dBFS.
        // ちょうどフルスケールに達する一定振幅の信号の電力は 0 dBFS。
        IqReport? report = IqAnalysis.Analyze(Synthesize(signalAmplitude: 127, noise: 0), SampleRateHz);

        Assert.NotNull(report);
        Assert.InRange(report.AveragePowerDbfs, -0.3, 0.3);
    }

    [Fact]
    public void TooLittleDataGivesNull()
    {
        Assert.Null(IqAnalysis.Analyze(new byte[1000], SampleRateHz));
    }
}
