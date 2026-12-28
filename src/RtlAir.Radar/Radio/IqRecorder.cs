using System.Globalization;
using System.IO;
using RtlAir.Device;

namespace RtlAir.Radar.Radio;

/// <summary>
/// Records raw IQ samples (8-bit, 960kHz) from the device into a file for a fixed length of time.
/// It is driven the same way as the receivers, so the interface can start and stop it with the same button.
/// デバイスからの生の IQ サンプル（8 ビット、960kHz）を、決まった時間だけファイルに記録する。
/// 受信機と同じ方法で操作できるので、画面側は同じボタンで開始と停止ができる。
/// </summary>
public sealed class IqRecorder : IRadarReceiver
{
    public const int SampleRateHz = 960_000;

    private readonly object _fileLock = new();
    private RtlSdrDevice? _device;
    private FileStream? _file;
    private long _written, _target;
    private bool _completed;

    /// <summary>
    /// Recordings go into the user's documents, not into the program folder, which may not be writable.
    /// 録音はユーザーのドキュメントに保存する。プログラムのフォルダーは書き込めないことがあるため。
    /// </summary>
    public static string Folder { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "RtlAir", "recordings");

    /// <summary>
    /// These three take effect the next time a recording starts.
    /// この 3 つは、次に録音を始めるときに反映される。
    /// </summary>
    public uint FrequencyHz { get; set; } = 80_000_000;
    public double Seconds { get; set; } = 5;
    public bool AutoGain { get; set; }

    /// <summary>
    /// The file of the current or most recent recording.
    /// 現在または直近の録音のファイル。
    /// </summary>
    public string? FilePath { get; private set; }

    public event Action? DeviceLost;

    /// <summary>
    /// The requested length has been recorded. Raised on the device's read thread; the handler should switch
    /// back to the UI thread and then call <see cref="Stop"/>.
    /// 指定した長さを記録し終えた。デバイスの読み取りスレッド上で発生するので、
    /// ハンドラー側は UI スレッドに戻ってから <see cref="Stop"/> を呼ぶこと。
    /// </summary>
    public event Action? Completed;

    public bool IsRunning => _device is not null;

    /// <summary>
    /// Number of bytes written so far.
    /// これまでに書き込んだバイト数。
    /// </summary>
    public long MessageCount => Interlocked.Read(ref _written);

    public double SecondsRecorded => Interlocked.Read(ref _written) / 2.0 / SampleRateHz;

    public IReadOnlyList<double> SupportedGainsDb { get; private set; } = [];
    public string DeviceModel { get; private set; } = "";
    public string TunerName { get; private set; } = "";

    // Nothing is decoded, so there is nothing to log.
    // 何も復号しないので、記録する行はない。
    public bool TryTakeLog(out string line)
    {
        line = "";
        return false;
    }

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
            device.SampleRateHz = SampleRateHz;
            device.CenterFrequencyHz = FrequencyHz;
            if (AutoGain)
            {
                device.SetAutoGain();
            }
            else
            {
                device.SetManualGain(gainDb);
            }
            SupportedGainsDb = device.GetSupportedGainsDb();
            TunerName = device.TunerName;

            Directory.CreateDirectory(Folder);
            FilePath = Path.Combine(Folder, string.Create(CultureInfo.InvariantCulture,
                $"iq_{FrequencyHz / 1e6:F3}MHz_{SampleRateHz / 1000}k_{DateTime.Now:yyyyMMdd_HHmmss}.cu8"));
            _file = new FileStream(FilePath, FileMode.Create, FileAccess.Write, FileShare.Read, 1 << 20);
            _target = (long)(Seconds * SampleRateHz) * 2;
            _completed = false;
            Interlocked.Exchange(ref _written, 0);

            device.StreamFailed += () => DeviceLost?.Invoke();
            device.Start(OnSamples);
            _device = device;
        }
        catch
        {
            device.Dispose();
            CloseFile();
            throw;
        }
    }

    public void Stop()
    {
        _device?.Dispose();
        _device = null;
        CloseFile();
    }

    public void SetGain(double gainDb)
    {
        if (!AutoGain)
        {
            _device?.SetManualGain(gainDb);
        }
    }

    public void Dispose() => Stop();

    private void OnSamples(ReadOnlySpan<byte> iq)
    {
        lock (_fileLock)
        {
            long remaining = _target - _written;
            if (_file is null || remaining <= 0)
            {
                return;
            }
            int take = (int)Math.Min(remaining, iq.Length);
            try
            {
                _file.Write(iq[..take]);
            }
            catch (IOException)
            {
                // A full disk ends the recording early; what was written so far is kept.
                // ディスクがいっぱいになったら録音を早めに終える。そこまでに書き込んだ分は残す。
                _target = _written;
            }
            Interlocked.Add(ref _written, take);
            if (_written < _target || _completed)
            {
                return;
            }
            _completed = true;
        }
        Completed?.Invoke();
    }

    private void CloseFile()
    {
        lock (_fileLock)
        {
            _file?.Dispose();
            _file = null;
        }
    }
}
