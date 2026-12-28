using RtlAir.Aprs;
using RtlAir.Dsp;

namespace RtlAir.Ais;

/// <summary>
/// Finds AIS messages in 8-bit IQ sampled at 960kHz. Both AIS channels (161.975MHz and 162.025MHz) are only
/// 50kHz apart, so they are in the same samples and are received at the same time.
/// The device must be tuned to <see cref="CenterFrequencyHz"/> plus <see cref="HardwareOffsetHz"/>.
/// 960kHz でサンプリングした 8 ビット IQ から AIS メッセージを見つける。AIS の 2 つのチャンネル
/// （161.975MHz と 162.025MHz）は 50kHz しか離れていないので、同じサンプルの中にあり、同時に受信する。
/// デバイスは <see cref="CenterFrequencyHz"/> に <see cref="HardwareOffsetHz"/> を足した周波数に同調させること。
/// </summary>
public sealed class AisDemodulator
{
    public const uint SampleRateHz = FmBaseband.InputSampleRateHz;
    public const int HardwareOffsetHz = FmBaseband.HardwareOffsetHz;

    /// <summary>
    /// Halfway between the two channels.
    /// 2 つのチャンネルの中間。
    /// </summary>
    public const uint CenterFrequencyHz = 162_000_000;

    private const int ChannelSpacingHz = 50_000;

    private readonly Channel _a = new('A', -ChannelSpacingHz / 2);
    private readonly Channel _b = new('B', ChannelSpacingHz / 2);

    /// <summary>
    /// Number of intact frames found so far, including message types that are not decoded.
    /// これまでに見つけた、壊れていないフレームの数。復号しない種別のメッセージも含む。
    /// </summary>
    public long FramesDecoded => _a.Frames + _b.Frames;

    /// <param name="onMessage">
    /// Called with each decoded message and the channel ("A" or "B") it came in on.
    /// 復号したメッセージごとに、受信したチャンネル（"A" または "B"）とともに呼ばれる。
    /// </param>
    /// <param name="onOther">
    /// Called with the type of each intact message that is not decoded.
    /// 壊れていないが復号しないメッセージごとに、その種別とともに呼ばれる。
    /// </param>
    public void Process(ReadOnlySpan<byte> iq, Action<AisMessage, char> onMessage, Action<int, char>? onOther = null)
    {
        _a.Process(iq, onMessage, onOther);
        _b.Process(iq, onMessage, onOther);
    }

    private sealed class Channel
    {
        // The same frame found again within this time is the same transmission seen by another decider.
        // この時間内に同じフレームがもう一度見つかったら、同じ送信を別の判定器が拾ったもの。
        private const long DuplicateWindowSamples = FmBaseband.OutputSampleRateHz / 10;

        private readonly char _name;
        private readonly FmBaseband _baseband;
        private readonly GmskModem _modem;
        private readonly List<byte[]> _pending = [];
        private readonly List<(byte[] Frame, long Time)> _recent = [];
        private long _time;

        public Channel(char name, int offsetHz)
        {
            _name = name;
            // The modulation index is 0.5, so the two bit values sit 2400Hz either side of the carrier.
            // 変調指数は 0.5 なので、2 つのビット値は搬送波の両側 2400Hz にある。
            _baseband = new FmBaseband(channelCutoffHz: 8_000, deviationHz: 2_400, channelOffsetHz: offsetHz);
            _modem = new GmskModem(_pending.Add);
        }

        public long Frames { get; private set; }

        public void Process(ReadOnlySpan<byte> iq, Action<AisMessage, char> onMessage, Action<int, char>? onOther)
        {
            ReadOnlySpan<float> baseband = _baseband.Process(iq);
            _modem.Process(baseband);
            _time += baseband.Length;
            if (_pending.Count == 0)
            {
                return;
            }

            _recent.RemoveAll(r => _time - r.Time > DuplicateWindowSamples);
            foreach (byte[] frame in _pending)
            {
                if (_recent.Any(r => r.Frame.AsSpan().SequenceEqual(frame)))
                {
                    continue;
                }
                _recent.Add((frame, _time));
                Frames++;

                // On the air every byte goes out least significant bit first, and the framing layer stored the bits
                // that way. The fields of the message are defined most significant bit first, so each byte is turned around.
                // 電波上では各バイトが最下位ビットから送られ、フレーム層はその順でビットを格納している。
                // メッセージのフィールドは最上位ビットを先にして定義されているので、各バイトの向きを反転する。
                var payload = new byte[frame.Length];
                for (int n = 0; n < frame.Length; n++)
                {
                    payload[n] = Reverse(frame[n]);
                }
                if (AisDecoder.Decode(payload) is { } message)
                {
                    onMessage(message, _name);
                }
                else
                {
                    onOther?.Invoke(AisDecoder.TypeOf(payload), _name);
                }
            }
            _pending.Clear();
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
    }
}

/// <summary>
/// 9600 bit/s Gaussian minimum-shift keying as used by AIS: the bits, after NRZI coding and smoothing,
/// modulate the FM carrier directly. There is no scrambler.
/// AIS で使われる 9600 bit/s の GMSK：NRZI 符号化して滑らかにしたビットで、FM の搬送波を直接変調する。
/// スクランブラはない。
/// </summary>
internal sealed class GmskModem
{
    private const int SampleRateHz = FmBaseband.OutputSampleRateHz;

    // A transmission lasts only 27 ms, too short to measure how far off frequency the transmitter is and then
    // correct for it. Instead several deciders run side by side, each assuming a different error
    // (in units of the 2400Hz deviation: about -700Hz, 0 and +700Hz); whichever gets an intact frame wins.
    // 送信は 27 ミリ秒しか続かず、送信機の周波数がどれだけずれているかを測ってから補正するには短すぎる。
    // 代わりに、異なる誤差（2400Hz の偏移を単位として、約 -700Hz・0・+700Hz）を仮定した判定器を並べて動かし、
    // 壊れていないフレームを得られたものを採用する。
    private static readonly float[] Offsets = [-0.3f, 0f, 0.3f];

    private readonly FirDecimator _lowPass = new(FirDesign.LowPass(31, 5_800, SampleRateHz), 1);
    private readonly Slicer[] _slicers;
    private float[] _filtered = [];

    public GmskModem(Action<byte[]> onFrame)
    {
        _slicers = [.. Offsets.Select(offset => new Slicer(offset, onFrame))];
    }

    /// <summary>
    /// Takes the FM discriminator output at 48kHz.
    /// 48kHz の FM 検波器の出力を受け取る。
    /// </summary>
    public void Process(ReadOnlySpan<float> baseband)
    {
        if (_filtered.Length < baseband.Length)
        {
            _filtered = new float[baseband.Length];
        }
        int count = _lowPass.Process(baseband, _filtered);
        for (int n = 0; n < count; n++)
        {
            float sample = _filtered[n];
            foreach (Slicer slicer in _slicers)
            {
                slicer.Process(sample);
            }
        }
    }

    private sealed class Slicer(float offset, Action<byte[]> onFrame)
    {
        // Each transmission starts with only 24 alternating bits to lock on to, so the clock follows quickly.
        // 送信の先頭には同期用の交互ビットが 24 個しかないので、クロックは素早く追従させる。
        private readonly BitClock _clock = new(SampleRateHz / 9600.0, gain: 0.3);
        private readonly HdlcDeframer _deframer = new(onFrame);
        private bool _previousLevel;

        public void Process(float sample)
        {
            if (_clock.Process(sample - offset, out bool level))
            {
                // NRZI: a change is a 0, no change is a 1.
                // NRZI：変化があれば 0、なければ 1。
                _deframer.Bit(level == _previousLevel);
                _previousLevel = level;
            }
        }
    }
}
