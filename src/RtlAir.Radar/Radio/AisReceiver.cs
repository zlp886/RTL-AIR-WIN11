using RtlAir.Ais;
using RtlAir.Device;

namespace RtlAir.Radar.Radio;

/// <summary>
/// Connects the device, AIS demodulation and ship tracking. Both AIS channels are received at the same time.
/// Demodulation runs directly on the device's read thread.
/// デバイス、AIS の復調、船の追跡をつなぐ。AIS の 2 つのチャンネルを同時に受信する。
/// 復調はデバイスの読み取りスレッド上でそのまま行う。
/// </summary>
public sealed class AisReceiver : IRadarReceiver
{
    private RtlSdrDevice? _device;
    private long _messages;

    public VesselTracker Tracker { get; } = new();

    public event Action? DeviceLost;

    public bool IsRunning => _device is not null;

    public long MessageCount => Interlocked.Read(ref _messages);

    public MessageLog Log { get; } = new();

    public bool TryTakeLog(out string line) => Log.TryTake(out line);

    public IReadOnlyList<double> SupportedGainsDb { get; private set; } = [];
    public string DeviceModel { get; private set; } = "";
    public string TunerName { get; private set; } = "";

    public void Start(double gainDb)
    {
        if (IsRunning)
        {
            return;
        }
        DeviceModel = RtlSdrDevice.FindFirstDeviceModel() ?? "";
        RtlSdrDevice device = RtlSdrDevice.Open();
        try
        {
            device.SampleRateHz = AisDemodulator.SampleRateHz;
            device.CenterFrequencyHz = (uint)(AisDemodulator.CenterFrequencyHz + AisDemodulator.HardwareOffsetHz);
            device.SetManualGain(gainDb);
            SupportedGainsDb = device.GetSupportedGainsDb();
            TunerName = device.TunerName;

            var demodulator = new AisDemodulator();
            Interlocked.Exchange(ref _messages, 0);
            Tracker.Clear();
            Log.Clear();

            device.StreamFailed += () => DeviceLost?.Invoke();
            device.Start(iq => demodulator.Process(iq, OnMessage));
            _device = device;
        }
        catch
        {
            device.Dispose();
            throw;
        }
    }

    public void Stop()
    {
        _device?.Dispose();
        _device = null;
    }

    public void SetGain(double gainDb) => _device?.SetManualGain(gainDb);

    public void Dispose() => Stop();

    private void OnMessage(AisMessage message, char channel)
    {
        Interlocked.Increment(ref _messages);
        Tracker.Update(message, DateTime.UtcNow);
        Log.Add(MessageLog.Describe(message, channel));
    }
}
