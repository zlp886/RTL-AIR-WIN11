using System.Numerics;

namespace RtlAir.Dsp;

/// <summary>
/// What a recording looks like: its levels, and whether there is a signal at the center frequency.
/// 録音の状態：レベルと、中心周波数に信号があるかどうか。
/// </summary>
/// <param name="AveragePowerDbfs">
/// Average power relative to full scale.
/// フルスケールを基準にした平均電力。
/// </param>
/// <param name="DcOffsetI">
/// Mean of the I samples, with full scale as 1. A healthy device stays close to 0.
/// I サンプルの平均（フルスケールを 1 とする）。正常なデバイスでは 0 に近い。
/// </param>
/// <param name="DcOffsetQ">
/// Mean of the Q samples.
/// Q サンプルの平均。
/// </param>
/// <param name="ClippedPercent">
/// Share of samples at the edge of the 8-bit range. More than a little means the gain is too high.
/// 8 ビットの範囲の端に達したサンプルの割合。少しでも多ければゲインが高すぎる。
/// </param>
/// <param name="ChannelToNoiseDb">
/// How far the power within ±100kHz of the center stands above the noise floor.
/// 中心から ±100kHz 以内の電力がノイズフロアをどれだけ上回っているか。
/// </param>
public sealed record IqReport(
    double AveragePowerDbfs,
    double DcOffsetI,
    double DcOffsetQ,
    double ClippedPercent,
    double ChannelToNoiseDb)
{
    public SignalVerdict Verdict => ChannelToNoiseDb switch
    {
        >= 20 => SignalVerdict.Clear,
        >= 8 => SignalVerdict.Weak,
        _ => SignalVerdict.None,
    };
}

public enum SignalVerdict
{
    None,
    Weak,
    Clear,
}

/// <summary>
/// Gathers level statistics from 8-bit IQ samples and compares the power inside the channel (±100kHz)
/// with the power outside it, to judge whether there is a station at the center frequency.
/// 8 ビットの IQ サンプルからレベルを集計し、チャンネル内（±100kHz）とチャンネル外の電力を比べて、
/// 中心周波数に放送局があるかを判断する。
/// </summary>
public static class IqAnalysis
{
    private const int FftSize = 1024;

    /// <summary>
    /// Returns null when there is too little data.
    /// データが少なすぎる場合は null を返す。
    /// </summary>
    public static IqReport? Analyze(ReadOnlySpan<byte> data, int sampleRateHz)
    {
        int sampleCount = data.Length / 2;
        if (sampleCount < FftSize)
        {
            return null;
        }

        double sumI = 0, sumQ = 0, sumPower = 0;
        long clipped = 0;
        for (int n = 0; n < sampleCount; n++)
        {
            byte rawI = data[2 * n], rawQ = data[2 * n + 1];
            double i = (rawI - 127.5) / 127.5, q = (rawQ - 127.5) / 127.5;
            sumI += i;
            sumQ += q;
            sumPower += i * i + q * q;
            if (rawI is 0 or 255 || rawQ is 0 or 255)
            {
                clipped++;
            }
        }

        // Averaged power spectrum
        // 平均パワースペクトル
        var window = new double[FftSize];
        for (int k = 0; k < FftSize; k++)
        {
            window[k] = 0.5 - 0.5 * Math.Cos(2 * Math.PI * k / FftSize);
        }
        var spectrum = new double[FftSize];
        var frame = new Complex[FftSize];
        int frames = Math.Min(sampleCount / FftSize, 2000);
        int stride = sampleCount / frames;
        for (int f = 0; f < frames; f++)
        {
            int start = f * stride;
            for (int k = 0; k < FftSize; k++)
            {
                int n = start + k;
                frame[k] = new Complex((data[2 * n] - 127.5) * window[k], (data[2 * n + 1] - 127.5) * window[k]);
            }
            Fft(frame);
            for (int k = 0; k < FftSize; k++)
            {
                spectrum[k] += frame[k].Real * frame[k].Real + frame[k].Imaginary * frame[k].Imaginary;
            }
        }

        double binHz = (double)sampleRateHz / FftSize;
        var inBand = new List<double>();
        var outOfBand = new List<double>();
        for (int k = 0; k < FftSize; k++)
        {
            double offsetHz = Math.Abs((k < FftSize / 2 ? k : k - FftSize) * binHz);
            // The bins right at the center hold the device's DC offset, not a signal.
            // 中心のビンにはデバイスの直流オフセットが入っており、信号ではない。
            if (offsetHz is > 2_000 and <= 100_000)
            {
                inBand.Add(spectrum[k]);
            }
            else if (offsetHz > 150_000)
            {
                outOfBand.Add(spectrum[k]);
            }
        }
        // There may be adjacent stations outside the channel, so a lower quantile is used as the noise floor.
        // チャンネル外には隣接局があるかもしれないので、低めの分位点をノイズフロアとする。
        outOfBand.Sort();
        double noiseFloor = Math.Max(outOfBand[outOfBand.Count / 5], 1e-12);

        return new IqReport(
            AveragePowerDbfs: 10 * Math.Log10(sumPower / sampleCount + 1e-12),
            DcOffsetI: sumI / sampleCount,
            DcOffsetQ: sumQ / sampleCount,
            ClippedPercent: 100.0 * clipped / sampleCount,
            ChannelToNoiseDb: 10 * Math.Log10(inBand.Average() / noiseFloor + 1e-12));
    }

    // In-place radix-2 FFT; the length must be a power of 2.
    // インプレースの基数 2 FFT。長さは 2 のべき乗でなければならない。
    private static void Fft(Complex[] x)
    {
        int n = x.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            int bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1)
            {
                j ^= bit;
            }
            j ^= bit;
            if (i < j)
            {
                (x[i], x[j]) = (x[j], x[i]);
            }
        }
        for (int len = 2; len <= n; len <<= 1)
        {
            Complex step = Complex.FromPolarCoordinates(1, -2 * Math.PI / len);
            for (int i = 0; i < n; i += len)
            {
                Complex w = Complex.One;
                for (int k = 0; k < len / 2; k++)
                {
                    Complex u = x[i + k], v = x[i + k + len / 2] * w;
                    x[i + k] = u + v;
                    x[i + k + len / 2] = u - v;
                    w *= step;
                }
            }
        }
    }
}
