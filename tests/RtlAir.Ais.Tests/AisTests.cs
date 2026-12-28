using RtlAir.Ais;
using Xunit;

namespace RtlAir.Ais.Tests;

/// <summary>
/// The sample sentences and their expected values are the widely published examples from the
/// "AIVDM/AIVDO protocol decoding" document of the GPSD project. Each sentence carries a checksum,
/// which is verified, so a mistyped sample cannot go unnoticed.
/// サンプルの文と期待値は、GPSD プロジェクトの文書「AIVDM/AIVDO protocol decoding」で広く公開されている例。
/// 各文にはチェックサムが付いており、それを検証しているので、サンプルの写し間違いは見逃されない。
/// </summary>
public class AisTests
{
    private const string PositionA = "!AIVDM,1,1,,B,177KQJ5000G?tO`K>RA1wUbN0TKH,0*5C";
    private const string PositionB = "!AIVDM,1,1,,A,B52K>;h00Fc>jpUlNV@ikwpUoP06,0*4C";
    private const string BaseStation = "!AIVDM,1,1,,A,403OviQuMGCqWrRO9>E6fE700@GO,0*4D";
    private const string StaticB1 = "!AIVDM,1,1,,A,H42O55i18tMET00000000000000,2*6D";
    private const string StaticB2 = "!AIVDM,1,1,,A,H42O55lti4hhhilD3nink000?050,0*40";
    private static readonly string[] StaticA =
    [
        "!AIVDM,2,1,1,A,55?MbV02;H;s<HtKR20EHE:0@T4@Dn2222222216L961O5Gf0NSQEp6ClRp8,0*1C",
        "!AIVDM,2,2,1,A,88888888880,2*25",
    ];

    private static AisMessage Decode(params string[] sentences)
    {
        byte[]? payload = AisNmea.Payload(sentences);
        Assert.NotNull(payload);
        AisMessage? message = AisDecoder.Decode(payload);
        Assert.NotNull(message);
        return message;
    }

    [Fact]
    public void DecodesClassAPosition()
    {
        AisMessage message = Decode(PositionA);

        Assert.Equal(1, message.Type);
        Assert.Equal(477553000u, message.Mmsi);
        Assert.Equal(VesselKind.ClassA, message.Kind);
        Assert.Equal(5, message.NavigationStatus);
        Assert.Equal(0.0, message.SpeedKnots);
        Assert.Equal(47.582833, message.Latitude!.Value, 5);
        Assert.Equal(-122.345833, message.Longitude!.Value, 5);
        Assert.Equal(51.0, message.CourseDegrees);
        Assert.Equal(181.0, message.HeadingDegrees);
    }

    [Fact]
    public void DecodesClassBPosition()
    {
        AisMessage message = Decode(PositionB);

        Assert.Equal(18, message.Type);
        Assert.Equal(338087471u, message.Mmsi);
        Assert.Equal(VesselKind.ClassB, message.Kind);
        Assert.Equal(0.1, message.SpeedKnots);
        Assert.Equal(40.68454, message.Latitude!.Value, 5);
        Assert.Equal(-74.07213, message.Longitude!.Value, 5);
        Assert.Equal(79.6, message.CourseDegrees);
        // 511 means the heading is not available.
        // 511 は船首方位が利用不可であることを表す。
        Assert.Null(message.HeadingDegrees);
    }

    [Fact]
    public void DecodesNameAndVoyage()
    {
        AisMessage message = Decode(StaticA);

        Assert.Equal(5, message.Type);
        Assert.Equal(351759000u, message.Mmsi);
        Assert.Equal("3FOF8", message.Callsign);
        Assert.Equal("EVER DIADEM", message.Name);
        Assert.Equal(70, message.ShipType);
        Assert.Equal(295, message.LengthMeters);
        Assert.Equal(32, message.BeamMeters);
        Assert.Equal(12.2, message.DraughtMeters);
        Assert.Equal("NEW YORK", message.Destination);
        Assert.Null(message.Latitude);
    }

    [Fact]
    public void DecodesClassBNameInTwoParts()
    {
        AisMessage partA = Decode(StaticB1);
        AisMessage partB = Decode(StaticB2);

        Assert.Equal(271041815u, partA.Mmsi);
        Assert.Equal("PROGUY", partA.Name);
        Assert.Equal(271041815u, partB.Mmsi);
        Assert.Equal(60, partB.ShipType);
        Assert.Equal("TC6163", partB.Callsign);
        Assert.Equal(15, partB.LengthMeters);
        Assert.Equal(5, partB.BeamMeters);
    }

    [Fact]
    public void DecodesBaseStation()
    {
        AisMessage message = Decode(BaseStation);

        Assert.Equal(4, message.Type);
        Assert.Equal(3669702u, message.Mmsi);
        Assert.Equal(VesselKind.BaseStation, message.Kind);
        Assert.Equal(36.883767, message.Latitude!.Value, 5);
        Assert.Equal(-76.352362, message.Longitude!.Value, 5);
    }

    [Fact]
    public void PositionNotAvailableGivesNoPosition()
    {
        // The same message with longitude 181 degrees and latitude 91 degrees.
        // 同じメッセージで、経度を 181 度、緯度を 91 度にしたもの。
        byte[] payload = AisNmea.Payload(PositionA)!;
        SetBits(payload, 61, 28, 181 * 600_000);
        SetBits(payload, 89, 27, 91 * 600_000);

        AisMessage? message = AisDecoder.Decode(payload);

        Assert.NotNull(message);
        Assert.Null(message.Latitude);
        Assert.Null(message.Longitude);
    }

    [Theory]
    [InlineData("!AIVDM,1,1,,B,177KQJ5000G?tO`K>RA1wUbN0TKH,0*5D")]
    [InlineData("!AIVDM,1,1,,B,177KQJ5000G?tO`K>RA1wUbN0TKH,0")]
    [InlineData("$GPGGA,123519,4807.038,N,01131.000,E,1,08,0.9,545.4,M,46.9,M,,*47")]
    [InlineData("")]
    public void RejectsBadSentences(string sentence)
    {
        Assert.Null(AisNmea.Payload(sentence));
    }

    [Fact]
    public void ShortOrUnknownPayloadGivesNull()
    {
        byte[] payload = AisNmea.Payload(PositionA)!;

        Assert.Null(AisDecoder.Decode(payload.AsSpan(0, 10)));
        Assert.Null(AisDecoder.Decode([]));
        // Type 8 (binary broadcast) is not decoded.
        // 種別 8（バイナリ放送）は復号しない。
        SetBits(payload, 0, 6, 8);
        Assert.Null(AisDecoder.Decode(payload));
        Assert.Equal(8, AisDecoder.TypeOf(payload));
    }

    [Fact]
    public void TrackerCombinesPositionAndName()
    {
        var tracker = new VesselTracker();
        DateTime now = new(2026, 12, 28, 0, 0, 0, DateTimeKind.Utc);
        AisMessage position = Decode(PositionA) with { Mmsi = 351759000 };

        tracker.Update(position, now);
        tracker.Update(Decode(StaticA), now.AddSeconds(30));
        tracker.Update(position with { SpeedKnots = 12.5, CourseDegrees = null }, now.AddSeconds(40));

        Vessel vessel = Assert.Single(tracker.Snapshot(now.AddSeconds(41)));
        Assert.Equal("EVER DIADEM", vessel.Name);
        Assert.Equal("NEW YORK", vessel.Destination);
        Assert.Equal(47.582833, vessel.Latitude!.Value, 5);
        Assert.Equal(12.5, vessel.SpeedKnots);
        Assert.Null(vessel.CourseDegrees);
        Assert.Equal(3, vessel.MessageCount);
    }

    [Fact]
    public void TrackerDropsSilentVessels()
    {
        var tracker = new VesselTracker();
        DateTime now = new(2026, 12, 28, 0, 0, 0, DateTimeKind.Utc);
        tracker.Update(Decode(PositionA), now);

        Assert.Single(tracker.Snapshot(now.AddMinutes(9)));
        Assert.Empty(tracker.Snapshot(now.AddMinutes(11)));
    }

    // ---- From radio samples to messages / 無線のサンプルからメッセージまで ----

    [Fact]
    public void ReceivesBothChannelsAtOnce()
    {
        double[] iq = TestSignal.Silence(0.25);
        // Two different ships transmit at the same moment, one on each channel.
        // 2 隻の別々の船が、それぞれのチャンネルで同じ瞬間に送信する。
        TestSignal.Add(iq, TestSignal.Gmsk(AisNmea.Payload(PositionA)!), TestSignal.ChannelAHz, startSeconds: 0.1);
        TestSignal.Add(iq, TestSignal.Gmsk(AisNmea.Payload(PositionB)!), TestSignal.ChannelBHz, startSeconds: 0.1);

        List<(AisMessage Message, char Channel)> received = TestSignal.Receive(TestSignal.Quantize(iq));

        Assert.Equal(2, received.Count);
        Assert.Contains(received, r => r.Channel == 'A' && r.Message.Mmsi == 477553000 && r.Message.HeadingDegrees == 181);
        Assert.Contains(received, r => r.Channel == 'B' && r.Message.Mmsi == 338087471 && r.Message.CourseDegrees == 79.6);
    }

    [Fact]
    public void ReceivesALongMessage()
    {
        double[] iq = TestSignal.Silence(0.25);
        TestSignal.Add(iq, TestSignal.Gmsk(AisNmea.Payload(StaticA)!), TestSignal.ChannelBHz, startSeconds: 0.08);

        (AisMessage message, char channel) = Assert.Single(TestSignal.Receive(TestSignal.Quantize(iq)));

        Assert.Equal('B', channel);
        Assert.Equal("EVER DIADEM", message.Name);
        Assert.Equal("NEW YORK", message.Destination);
    }

    [Theory]
    [InlineData(-600)]
    [InlineData(-300)]
    [InlineData(300)]
    [InlineData(600)]
    public void ReceivesWhenWeakAndOffFrequency(double offsetHz)
    {
        double[] iq = TestSignal.Silence(0.25);
        TestSignal.Add(iq, TestSignal.Gmsk(AisNmea.Payload(PositionA)!), TestSignal.ChannelAHz, startSeconds: 0.1,
            amplitude: 20, offsetHz: offsetHz);

        (AisMessage message, _) = Assert.Single(TestSignal.Receive(TestSignal.Quantize(iq, noise: 12)));

        Assert.Equal(477553000u, message.Mmsi);
    }

    [Fact]
    public void ReceivesTransmissionsInConsecutiveSlots()
    {
        double[] iq = TestSignal.Silence(0.3);
        byte[] first = AisNmea.Payload(PositionA)!, second = AisNmea.Payload(PositionB)!;
        // One slot is 26.67 ms; the second ship starts in the slot right after the first.
        // 1 スロットは 26.67 ミリ秒。2 隻目は 1 隻目の直後のスロットで送信を始める。
        TestSignal.Add(iq, TestSignal.Gmsk(first), TestSignal.ChannelAHz, startSeconds: 0.1);
        TestSignal.Add(iq, TestSignal.Gmsk(second), TestSignal.ChannelAHz, startSeconds: 0.1 + 0.02667, amplitude: 25, offsetHz: 400);

        List<(AisMessage Message, char Channel)> received = TestSignal.Receive(TestSignal.Quantize(iq));

        Assert.Equal([477553000u, 338087471u], received.Select(r => r.Message.Mmsi));
    }

    [Fact]
    public void UndecodedTypesAreReportedSeparately()
    {
        byte[] payload = AisNmea.Payload(PositionA)!;
        SetBits(payload, 0, 6, 8);
        double[] iq = TestSignal.Silence(0.25);
        TestSignal.Add(iq, TestSignal.Gmsk(payload), TestSignal.ChannelAHz, startSeconds: 0.1);
        var others = new List<int>();

        Assert.Empty(TestSignal.Receive(TestSignal.Quantize(iq), others));
        Assert.Equal([8], others);
    }

    [Fact]
    public void NoiseAloneGivesNothing()
    {
        var others = new List<int>();

        Assert.Empty(TestSignal.Receive(TestSignal.Quantize(TestSignal.Silence(5), noise: 20), others));
        Assert.Empty(others);
    }

    private static void SetBits(byte[] payload, int start, int length, int value)
    {
        for (int n = 0; n < length; n++)
        {
            int position = start + n;
            byte mask = (byte)(0x80 >> (position & 7));
            if ((value >> (length - 1 - n) & 1) != 0)
            {
                payload[position >> 3] |= mask;
            }
            else
            {
                payload[position >> 3] &= (byte)~mask;
            }
        }
    }
}
