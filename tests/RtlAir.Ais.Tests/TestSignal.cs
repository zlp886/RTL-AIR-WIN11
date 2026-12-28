using RtlAir.Ais;
using RtlAir.Aprs;

namespace RtlAir.Ais.Tests;

/// <summary>
/// Builds what a ship's transponder would send, so that the receiving side can be tested without a radio.
/// 船のトランスポンダーが送るはずのものを組み立てる。無線機なしで受信側をテストするためのもの。
/// </summary>
internal static class TestSignal
{
    private const int SampleRateHz = 960_000;
    private const int SamplesPerBit = SampleRateHz / 9600;
    private const double DeviationHz = 2_400;
    // The receiver expects the middle of the two channels a quarter of the sample rate above the center.
    // 受信側は、2 つのチャンネルの中間が中心からサンプルレートの 4 分の 1 だけ上にあることを前提にしている。
    private const double MiddleHz = SampleRateHz / 4.0;

    public const double ChannelAHz = -25_000, ChannelBHz = 25_000;

    /// <summary>
    /// The levels of one transmission: 24 alternating bits, a flag, the message with its check sequence
    /// and stuffed zeros, a flag; then NRZI coding.
    /// 送信 1 回分のレベル：交互ビット 24 個、フラグ、チェックシーケンスと挿入された 0 を含むメッセージ、フラグ。
    /// その後 NRZI 符号化する。
    /// </summary>
    public static List<bool> Levels(byte[] payload)
    {
        var bits = new List<bool>();
        for (int n = 0; n < 24; n++)
        {
            bits.Add(n % 2 == 1);
        }
        void Flag()
        {
            for (int n = 0; n < 8; n++)
            {
                bits.Add((0x7E >> n & 1) != 0);
            }
        }

        Flag();
        // Each byte goes out least significant bit first; the check sequence is computed over the bytes in that form.
        // 各バイトは最下位ビットから送られる。チェックシーケンスはその形のバイト列に対して計算する。
        byte[] frame = [.. payload.Select(Reverse)];
        ushort fcs = (ushort)~Fcs.Register(frame);
        int ones = 0;
        foreach (byte value in (byte[])[.. frame, (byte)fcs, (byte)(fcs >> 8)])
        {
            for (int n = 0; n < 8; n++)
            {
                bool bit = (value >> n & 1) != 0;
                bits.Add(bit);
                ones = bit ? ones + 1 : 0;
                if (ones == 5)
                {
                    bits.Add(false);
                    ones = 0;
                }
            }
        }
        Flag();

        var levels = new List<bool>();
        bool level = false;
        foreach (bool bit in bits)
        {
            if (!bit)
            {
                level = !level;
            }
            levels.Add(level);
        }
        return levels;
    }

    /// <summary>
    /// The modulating signal: the levels as a square wave, smoothed by a Gaussian filter with a bandwidth of 0.4 times the bit rate.
    /// 変調信号：レベルを矩形波にし、帯域幅がビットレートの 0.4 倍のガウスフィルタで滑らかにしたもの。
    /// </summary>
    public static double[] Gmsk(byte[] payload)
    {
        List<bool> levels = Levels(payload);
        double sigma = Math.Sqrt(Math.Log(2)) / (2 * Math.PI * 0.4) * SamplesPerBit;
        int half = (int)Math.Ceiling(3 * sigma);
        var kernel = new double[2 * half + 1];
        for (int k = -half; k <= half; k++)
        {
            kernel[k + half] = Math.Exp(-0.5 * k * k / (sigma * sigma));
        }
        double total = kernel.Sum();

        int length = levels.Count * SamplesPerBit;
        var output = new double[length];
        for (int n = 0; n < length; n++)
        {
            double sum = 0;
            for (int k = -half; k <= half; k++)
            {
                int index = Math.Clamp(n + k, 0, length - 1);
                sum += kernel[k + half] * (levels[index / SamplesPerBit] ? 1 : -1);
            }
            output[n] = sum / total;
        }
        return output;
    }

    /// <summary>
    /// Returns 8-bit IQ with noise only, as long as the given number of seconds.
    /// 雑音だけの 8 ビット IQ を、指定した秒数の長さで返す。
    /// </summary>
    public static double[] Silence(double seconds) => new double[2 * (int)(seconds * SampleRateHz)];

    /// <summary>
    /// Adds one transmission to the given IQ (interleaved I and Q, not yet quantized).
    /// 指定した IQ（I と Q を交互に並べたもの。量子化前）に送信を 1 回分加える。
    /// </summary>
    public static void Add(double[] iq, double[] modulation, double channelHz, double startSeconds,
        double amplitude = 40, double offsetHz = 0)
    {
        int start = (int)(startSeconds * SampleRateHz);
        double phase = 0;
        for (int k = 0; k < modulation.Length && start + k < iq.Length / 2; k++)
        {
            phase += 2 * Math.PI * (MiddleHz + channelHz + offsetHz + DeviationHz * modulation[k]) / SampleRateHz;
            iq[2 * (start + k)] += amplitude * Math.Cos(phase);
            iq[2 * (start + k) + 1] += amplitude * Math.Sin(phase);
        }
    }

    public static byte[] Quantize(double[] iq, double noise = 8, int seed = 1)
    {
        var random = new Random(seed);
        var bytes = new byte[iq.Length];
        for (int n = 0; n < iq.Length; n++)
        {
            bytes[n] = (byte)Math.Clamp(Math.Round(127.5 + iq[n] + noise * Gaussian(random)), 0, 255);
        }
        return bytes;
    }

    /// <summary>
    /// Feeds the IQ to a demodulator in blocks the size the device delivers, and returns what it found.
    /// デバイスが渡すのと同じ大きさのブロックで IQ を復調器に与え、見つかったものを返す。
    /// </summary>
    public static List<(AisMessage Message, char Channel)> Receive(byte[] iq, List<int>? others = null)
    {
        var demodulator = new AisDemodulator();
        var messages = new List<(AisMessage, char)>();
        const int Block = 32768;
        for (int offset = 0; offset < iq.Length; offset += Block)
        {
            demodulator.Process(iq.AsSpan(offset, Math.Min(Block, iq.Length - offset)),
                (message, channel) => messages.Add((message, channel)), (type, _) => others?.Add(type));
        }
        return messages;
    }

    private static byte Reverse(byte value)
    {
        int result = 0;
        for (int n = 0; n < 8; n++)
        {
            result = (result << 1) | (value >> n & 1);
        }
        return (byte)result;
    }

    private static double Gaussian(Random random) =>
        Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) * Math.Cos(2 * Math.PI * random.NextDouble());
}
