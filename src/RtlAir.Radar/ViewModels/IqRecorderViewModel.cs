using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows.Input;
using RtlAir.Dsp;
using RtlAir.Radar.Localization;
using RtlAir.Radar.Radio;

namespace RtlAir.Radar.ViewModels;

/// <summary>
/// The IQ recording page: what to record, how far the recording has got, and what the recorded file looks like.
/// IQ 録音のページ：何を録音するか、録音がどこまで進んだか、録音したファイルがどんな状態か。
/// </summary>
public sealed class IqRecorderViewModel : INotifyPropertyChanged
{
    // The tuning range of the RTL-SDR Blog V4 without its upconverter, and a length that keeps the file below about 120 MB.
    // RTL-SDR Blog V4 のアップコンバーターを使わない場合の同調範囲と、ファイルが約 120 MB を超えない長さ。
    private const double MinFrequencyMhz = 24, MaxFrequencyMhz = 1766;
    private const double MinSeconds = 1, MaxSeconds = 60;

    private readonly IqRecorder _recorder;
    private string _frequencyText = "80.0";
    private string _secondsText = "5";
    private bool _autoGain;
    private bool _canEdit = true;
    private bool _isAnalyzing;
    private bool _hasResult;
    private bool _tooShort;
    private IqReport? _report;
    private int _analysisRun;

    public IqRecorderViewModel(IqRecorder recorder)
    {
        _recorder = recorder;
        OpenFolderCommand = new RelayCommand(OpenFolder);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ICommand OpenFolderCommand { get; }

    public string FrequencyText
    {
        get => _frequencyText;
        set => _frequencyText = value ?? "";
    }

    public string SecondsText
    {
        get => _secondsText;
        set => _secondsText = value ?? "";
    }

    /// <summary>
    /// Lets the tuner choose its own gain. The gain slider is ignored while this is on.
    /// チューナーにゲインを自動で決めさせる。オンの間、ゲインのスライダーは無視される。
    /// </summary>
    public bool AutoGain
    {
        get => _autoGain;
        set
        {
            _autoGain = value;
            NotifyAll();
        }
    }

    /// <summary>
    /// False while a recording is running, when the settings cannot be changed.
    /// 録音中は false。その間は設定を変更できない。
    /// </summary>
    public bool CanEdit
    {
        get => _canEdit;
        set
        {
            _canEdit = value;
            NotifyAll();
        }
    }

    public double FrequencyMhz => _recorder.FrequencyHz / 1e6;

    /// <summary>
    /// Reads the two input boxes and hands the settings to the recorder. Returns false when they are not usable.
    /// 2 つの入力欄を読み取り、設定を録音側に渡す。使えない値の場合は false を返す。
    /// </summary>
    public bool TryApply()
    {
        if (!TryParse(_frequencyText, out double mhz) || mhz < MinFrequencyMhz || mhz > MaxFrequencyMhz
            || !TryParse(_secondsText, out double seconds) || seconds < MinSeconds || seconds > MaxSeconds)
        {
            return false;
        }
        _recorder.FrequencyHz = (uint)Math.Round(mhz * 1e6);
        _recorder.Seconds = seconds;
        _recorder.AutoGain = _autoGain;
        return true;
    }

    public void OnStarted()
    {
        _analysisRun++;
        _hasResult = false;
        _isAnalyzing = false;
        _report = null;
        NotifyAll();
    }

    /// <summary>
    /// The recording ended (on its own or by the Stop button): examine the file in the background.
    /// 録音が終わった（自動で、または停止ボタンで）：バックグラウンドでファイルを調べる。
    /// </summary>
    public async void OnStopped()
    {
        if (_recorder.FilePath is not { } path)
        {
            return;
        }
        int run = ++_analysisRun;
        _hasResult = true;
        _isAnalyzing = true;
        NotifyAll();

        IqReport? report = null;
        try
        {
            report = await Task.Run(() => IqAnalysis.Analyze(File.ReadAllBytes(path), IqRecorder.SampleRateHz));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
        // Another recording may have started while this one was being examined.
        // 調べている間に次の録音が始まっていることがある。
        if (run != _analysisRun)
        {
            return;
        }
        _report = report;
        _tooShort = report is null;
        _isAnalyzing = false;
        NotifyAll();
    }

    /// <summary>
    /// Called several times a second while recording, to move the progress bar.
    /// 録音中、1 秒に数回呼ばれる。進行状況のバーを動かすため。
    /// </summary>
    public void Tick() => NotifyAll();

    /// <summary>
    /// Makes the page re-read every text, e.g. after a language change.
    /// ページの文字列をすべて読み直させる（言語を切り替えた後など）。
    /// </summary>
    public void Refresh() => NotifyAll();

    public bool IsRecording => _recorder.IsRunning;

    public double ProgressPercent => _recorder.Seconds > 0
        ? Math.Clamp(100 * _recorder.SecondsRecorded / _recorder.Seconds, 0, 100)
        : 0;

    public string ProgressText => L10n.Format("IqProgress", _recorder.SecondsRecorded, _recorder.Seconds);

    public bool HasResult => _hasResult;

    public bool IsAnalyzing => _isAnalyzing;

    public bool HasReport => _hasResult && _report is not null;

    public string FilePath => _recorder.FilePath ?? "";

    /// <summary>
    /// One line below the file name: still working, or why there are no numbers.
    /// ファイル名の下の 1 行：まだ処理中であること、または数値がない理由。
    /// </summary>
    public string NoteText => _isAnalyzing
        ? L10n.Get("IqAnalyzing")
        : _hasResult && _report is null ? L10n.Get(_tooShort ? "IqTooShort" : "None") : "";

    public bool HasNote => NoteText.Length > 0;

    public string LengthText => L10n.Format("IqLengthValue", _recorder.SecondsRecorded, _recorder.MessageCount / 1e6);

    public string PowerText => _report is { } r ? L10n.Format("IqPowerValue", r.AveragePowerDbfs) : "";

    public string DcText => _report is { } r ? L10n.Format("IqDcValue", r.DcOffsetI, r.DcOffsetQ) : "";

    public string ClippedText => _report is { } r ? L10n.Format("IqClippedValue", r.ClippedPercent) : "";

    public string ChannelText => _report is { } r ? L10n.Format("IqChannelValue", r.ChannelToNoiseDb) : "";

    public string VerdictText => _report?.Verdict switch
    {
        SignalVerdict.Clear => L10n.Get("IqVerdictClear"),
        SignalVerdict.Weak => L10n.Get("IqVerdictWeak"),
        SignalVerdict.None => L10n.Get("IqVerdictNone"),
        _ => "",
    };

    // The decimal separator typed by the user may follow the Windows regional format or be a plain point.
    // ユーザーが入力する小数点は、Windows の地域設定に従う場合も、単なるピリオドの場合もある。
    private static bool TryParse(string text, out double value) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value)
        || double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);

    private static void OpenFolder()
    {
        try
        {
            Directory.CreateDirectory(IqRecorder.Folder);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(IqRecorder.Folder) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception)
        {
            // Not being able to open the folder is not worth an error message; the path is shown on the page.
            // フォルダーを開けなくてもエラーを出すほどではない。パスはページに表示されている。
        }
    }

    private void NotifyAll() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
}
