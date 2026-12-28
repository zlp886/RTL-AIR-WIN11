using System.Text;

namespace RtlAir.Ais;

/// <summary>
/// What kind of station sent a message.
/// メッセージを送信した局の種類。
/// </summary>
public enum VesselKind
{
    /// <summary>
    /// A ship with a class A transponder: commercial vessels, which must carry one.
    /// クラス A のトランスポンダーを積んだ船。搭載が義務付けられている商船など。
    /// </summary>
    ClassA,
    /// <summary>
    /// A ship with a class B transponder: mostly small and pleasure craft.
    /// クラス B のトランスポンダーを積んだ船。主に小型船やプレジャーボート。
    /// </summary>
    ClassB,
    /// <summary>
    /// A shore station.
    /// 陸上の基地局。
    /// </summary>
    BaseStation,
    /// <summary>
    /// A buoy, lighthouse or other aid to navigation.
    /// ブイや灯台などの航路標識。
    /// </summary>
    AidToNavigation,
}

/// <summary>
/// One decoded AIS message. A message carries only part of what is known about a ship:
/// positions come every few seconds, the name and destination every few minutes.
/// 復号した AIS メッセージ 1 件。1 件のメッセージには船についての情報の一部しか入っていない：
/// 位置は数秒おき、船名や目的地は数分おきに届く。
/// </summary>
public sealed record AisMessage
{
    /// <summary>
    /// Message type, 1 to 27.
    /// メッセージの種別。1 から 27。
    /// </summary>
    public required int Type { get; init; }

    /// <summary>
    /// The nine-digit identity of the station.
    /// 局の 9 桁の識別番号。
    /// </summary>
    public required uint Mmsi { get; init; }

    public required VesselKind Kind { get; init; }

    public double? Latitude { get; init; }
    public double? Longitude { get; init; }
    public double? SpeedKnots { get; init; }

    /// <summary>
    /// Direction of movement over the ground.
    /// 対地の進行方向。
    /// </summary>
    public double? CourseDegrees { get; init; }

    /// <summary>
    /// Direction the bow points to. Many small craft do not report it.
    /// 船首が向いている方向。小型船の多くは報告しない。
    /// </summary>
    public double? HeadingDegrees { get; init; }

    /// <summary>
    /// 0 under way using engine, 1 at anchor, 5 moored, and so on; 15 means not reported.
    /// 0 は機関で航行中、1 は錨泊中、5 は係留中など。15 は報告なし。
    /// </summary>
    public int? NavigationStatus { get; init; }

    public string? Name { get; init; }
    public string? Callsign { get; init; }

    /// <summary>
    /// Two-digit ship type: 30 fishing, 60 to 69 passenger, 70 to 79 cargo, 80 to 89 tanker, and so on.
    /// 2 桁の船種：30 は漁船、60～69 は旅客船、70～79 は貨物船、80～89 はタンカーなど。
    /// </summary>
    public int? ShipType { get; init; }

    public string? Destination { get; init; }
    public int? LengthMeters { get; init; }
    public int? BeamMeters { get; init; }
    public double? DraughtMeters { get; init; }
}

/// <summary>
/// Decodes the contents of AIS messages. The fields are packed bit by bit, most significant bit first.
/// Handled: 1, 2, 3 (class A position), 4 (base station), 5 (class A name and voyage),
/// 18 and 19 (class B position), 21 (aid to navigation), 24 (class B name and type).
/// AIS メッセージの内容を復号する。フィールドは最上位ビットを先にして、ビット単位で詰められている。
/// 対応：1・2・3（クラス A の位置）、4（基地局）、5（クラス A の船名と航海情報）、
/// 18・19（クラス B の位置）、21（航路標識）、24（クラス B の船名と船種）。
/// </summary>
public static class AisDecoder
{
    /// <summary>
    /// Returns the message type (1 to 27) of a payload, or 0 when it is too short to tell.
    /// ペイロードのメッセージ種別（1～27）を返す。短すぎて分からない場合は 0。
    /// </summary>
    public static int TypeOf(ReadOnlySpan<byte> payload) => payload.Length == 0 ? 0 : payload[0] >> 2;

    /// <summary>
    /// Returns null for a type that is not handled, or a payload too short for its type.
    /// 対応していない種別や、その種別にしては短すぎるペイロードの場合は null を返す。
    /// </summary>
    public static AisMessage? Decode(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 5)
        {
            return null;
        }
        int type = (int)Bits(payload, 0, 6);
        uint mmsi = Bits(payload, 8, 30);
        int bitCount = payload.Length * 8;
        switch (type)
        {
            case 1 or 2 or 3 when bitCount >= 144:
                return WithPosition(new AisMessage
                {
                    Type = type,
                    Mmsi = mmsi,
                    Kind = VesselKind.ClassA,
                    NavigationStatus = (int)Bits(payload, 38, 4),
                    SpeedKnots = Speed(Bits(payload, 50, 10)),
                    CourseDegrees = Course(Bits(payload, 116, 12)),
                    HeadingDegrees = Heading(Bits(payload, 128, 9)),
                }, payload, longitudeAt: 61);

            case 18 or 19 when bitCount >= 144:
                AisMessage classB = WithPosition(new AisMessage
                {
                    Type = type,
                    Mmsi = mmsi,
                    Kind = VesselKind.ClassB,
                    SpeedKnots = Speed(Bits(payload, 46, 10)),
                    CourseDegrees = Course(Bits(payload, 112, 12)),
                    HeadingDegrees = Heading(Bits(payload, 124, 9)),
                }, payload, longitudeAt: 57);
                return type == 19 && bitCount >= 304
                    ? WithDimensions(classB with { Name = Text(payload, 143, 20), ShipType = Type(Bits(payload, 263, 8)) }, payload, 271)
                    : classB;

            case 4 when bitCount >= 136:
                return WithPosition(new AisMessage { Type = type, Mmsi = mmsi, Kind = VesselKind.BaseStation }, payload, longitudeAt: 79);

            case 5 when bitCount >= 304:
                uint draught = Bits(payload, 294, 8);
                return WithDimensions(new AisMessage
                {
                    Type = type,
                    Mmsi = mmsi,
                    Kind = VesselKind.ClassA,
                    Callsign = Text(payload, 70, 7),
                    Name = Text(payload, 112, 20),
                    ShipType = Type(Bits(payload, 232, 8)),
                    DraughtMeters = draught == 0 ? null : draught / 10.0,
                    Destination = Text(payload, 302, 20),
                }, payload, 240);

            case 21 when bitCount >= 224:
                return WithPosition(new AisMessage
                {
                    Type = type,
                    Mmsi = mmsi,
                    Kind = VesselKind.AidToNavigation,
                    // The name can continue after the fixed part of the message.
                    // 名前は、メッセージの固定部分の後ろに続くことがある。
                    Name = NullIfEmpty((Text(payload, 43, 20) ?? "") + (Text(payload, 272, Math.Max(0, (bitCount - 272) / 6)) ?? "")),
                }, payload, longitudeAt: 164);

            case 24 when bitCount >= 160:
                var staticB = new AisMessage { Type = type, Mmsi = mmsi, Kind = VesselKind.ClassB };
                // Part A carries the name, part B the type, callsign and size.
                // パート A は船名、パート B は船種・コールサイン・大きさを運ぶ。
                return Bits(payload, 38, 2) switch
                {
                    0 => staticB with { Name = Text(payload, 40, 20) },
                    1 => WithDimensions(staticB with { ShipType = Type(Bits(payload, 40, 8)), Callsign = Text(payload, 90, 7) }, payload, 132),
                    _ => null,
                };

            default:
                return null;
        }
    }

    /// <summary>
    /// Reads an unsigned field. Bits past the end of the payload read as 0.
    /// 符号なしのフィールドを読む。ペイロードの末尾を越えたビットは 0 として読む。
    /// </summary>
    public static uint Bits(ReadOnlySpan<byte> payload, int start, int length)
    {
        uint value = 0;
        for (int n = start; n < start + length; n++)
        {
            int index = n >> 3;
            uint bit = index < payload.Length ? (uint)(payload[index] >> (7 - (n & 7))) & 1 : 0;
            value = (value << 1) | bit;
        }
        return value;
    }

    private static int Signed(ReadOnlySpan<byte> payload, int start, int length)
    {
        int value = (int)Bits(payload, start, length);
        return (value & (1 << (length - 1))) != 0 ? value - (1 << length) : value;
    }

    // Six-bit characters: 0 to 31 are "@A-Z[\]^_", 32 to 63 are the space, digits and punctuation.
    // An "@" ends the text; the rest is padding.
    // 6 ビット文字：0～31 は「@A-Z[\]^_」、32～63 は空白・数字・記号。
    // 「@」で文字列は終わり、それ以降は詰め物。
    private static string? Text(ReadOnlySpan<byte> payload, int start, int characters)
    {
        var text = new StringBuilder(characters);
        for (int n = 0; n < characters; n++)
        {
            uint value = Bits(payload, start + 6 * n, 6);
            if (value == 0)
            {
                break;
            }
            text.Append((char)(value < 32 ? value + 64 : value));
        }
        return NullIfEmpty(text.ToString());
    }

    private static string? NullIfEmpty(string text)
    {
        string trimmed = text.Trim();
        return trimmed.Length > 0 ? trimmed : null;
    }

    // Longitude (28 bits) and, right after it, latitude (27 bits), in 1/10000 of a minute.
    // 181 and 91 degrees mean "not available".
    // 経度（28 ビット）と、その直後の緯度（27 ビット）。単位は 1/10000 分。
    // 181 度と 91 度は「利用不可」を表す。
    private static AisMessage WithPosition(AisMessage message, ReadOnlySpan<byte> payload, int longitudeAt)
    {
        double longitude = Signed(payload, longitudeAt, 28) / 600_000.0;
        double latitude = Signed(payload, longitudeAt + 28, 27) / 600_000.0;
        return Math.Abs(longitude) <= 180 && Math.Abs(latitude) <= 90
            ? message with { Latitude = latitude, Longitude = longitude }
            : message;
    }

    // Distances from the position antenna to the bow, stern, port side and starboard side.
    // 測位アンテナから船首・船尾・左舷・右舷までの距離。
    private static AisMessage WithDimensions(AisMessage message, ReadOnlySpan<byte> payload, int start)
    {
        int length = (int)(Bits(payload, start, 9) + Bits(payload, start + 9, 9));
        int beam = (int)(Bits(payload, start + 18, 6) + Bits(payload, start + 24, 6));
        return message with { LengthMeters = length > 0 ? length : null, BeamMeters = beam > 0 ? beam : null };
    }

    private static double? Speed(uint raw) => raw >= 1023 ? null : raw / 10.0;

    private static double? Course(uint raw) => raw >= 3600 ? null : raw / 10.0;

    private static double? Heading(uint raw) => raw >= 360 ? null : raw;

    private static int? Type(uint raw) => raw is 0 or > 99 ? null : (int)raw;
}
