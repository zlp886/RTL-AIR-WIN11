using System.Collections.Concurrent;
using System.Globalization;
using RtlAir.Adsb;
using RtlAir.Ais;
using RtlAir.Aprs;

namespace RtlAir.Radar.Radio;

/// <summary>
/// One line of text per decoded message, written on the device's read thread and collected by the interface.
/// The lines are raw data for looking at what comes in, so they use numbers, units and symbols only and
/// are the same in every interface language.
/// 復号したメッセージ 1 件につき 1 行の文字列。デバイスの読み取りスレッドで書き込み、画面側が回収する。
/// 受信内容を確認するための生データなので、数値・単位・記号だけで書き、どの表示言語でも同じ内容になる。
/// </summary>
public sealed class MessageLog
{
    // When the interface cannot keep up, new lines are dropped; the list on screen is only a sample anyway.
    // 画面側の回収が追いつかないときは、新しい行を捨てる。画面のリストはもともと抜粋にすぎない。
    private const int Capacity = 400;

    private readonly ConcurrentQueue<string> _lines = new();

    public void Add(string line)
    {
        if (_lines.Count < Capacity)
        {
            _lines.Enqueue(line);
        }
    }

    public bool TryTake(out string line) => _lines.TryDequeue(out line!);

    public void Clear() => _lines.Clear();

    public static string Describe(AdsbMessage message)
    {
        var parts = new List<string> { Time(), message.IcaoHex, Invariant($"TC{message.TypeCode,-2}") };
        if (!string.IsNullOrWhiteSpace(message.Callsign))
        {
            parts.Add(message.Callsign.Trim());
        }
        if (message.AltitudeFeet is { } altitude)
        {
            parts.Add(Invariant($"{altitude} ft"));
        }
        if (message.GroundSpeedKnots is { } speed)
        {
            parts.Add(Invariant($"{speed:F0} kt"));
        }
        if (message.TrackDegrees is { } track)
        {
            parts.Add(Invariant($"{track:F0}°"));
        }
        if (message.VerticalRateFpm is { } rate)
        {
            parts.Add(Invariant($"{rate:+0;-0;0} ft/min"));
        }
        if (message.Position is { } position)
        {
            // The position is still in its compact form here; latitude and longitude need two messages or a reference point.
            // この時点では位置はまだ圧縮形式のまま。緯度と経度にするには、メッセージ 2 件か基準点が必要。
            parts.Add(Invariant($"CPR{(position.IsOdd ? 1 : 0)} {position.Latitude:F5} {position.Longitude:F5}"));
        }
        return string.Join("  ", parts);
    }

    public static string Describe(AprsPacket packet) => $"{Time()}  {packet}";

    public static string Describe(AisMessage message, char channel)
    {
        var parts = new List<string> { Time(), Invariant($"{channel} #{message.Type,-2}"), Invariant($"{message.Mmsi:D9}") };
        if (message is { Latitude: { } latitude, Longitude: { } longitude })
        {
            parts.Add(Invariant($"{latitude:F4}, {longitude:F4}"));
        }
        if (message.SpeedKnots is { } speed)
        {
            parts.Add(Invariant($"{speed:F1} kn"));
        }
        if (message.CourseDegrees is { } course)
        {
            parts.Add(Invariant($"{course:F0}°"));
        }
        if (message.Name is not null)
        {
            parts.Add($"\"{message.Name}\"");
        }
        if (message.Callsign is not null)
        {
            parts.Add($"[{message.Callsign}]");
        }
        if (message.Destination is not null)
        {
            parts.Add($"→ \"{message.Destination}\"");
        }
        if (message.LengthMeters is { } length)
        {
            parts.Add(Invariant($"{length} m"));
        }
        return string.Join("  ", parts);
    }

    private static string Time() => DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture);

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
