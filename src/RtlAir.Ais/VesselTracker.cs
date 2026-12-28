namespace RtlAir.Ais;

/// <summary>
/// What is currently known about one ship or station, pieced together from its messages.
/// 1 隻の船（または局）について現在分かっていること。その船のメッセージをつなぎ合わせて作る。
/// </summary>
public sealed class Vessel(uint mmsi)
{
    public uint Mmsi { get; } = mmsi;
    public VesselKind Kind { get; internal set; }
    public string? Name { get; internal set; }
    public string? Callsign { get; internal set; }
    public int? ShipType { get; internal set; }
    public string? Destination { get; internal set; }
    public int? LengthMeters { get; internal set; }
    public int? BeamMeters { get; internal set; }
    public double? DraughtMeters { get; internal set; }
    public double? Latitude { get; internal set; }
    public double? Longitude { get; internal set; }
    public double? SpeedKnots { get; internal set; }
    public double? CourseDegrees { get; internal set; }
    public double? HeadingDegrees { get; internal set; }
    public int? NavigationStatus { get; internal set; }
    public DateTime LastSeenUtc { get; internal set; }
    public long MessageCount { get; internal set; }

    public Vessel Clone() => (Vessel)MemberwiseClone();
}

/// <summary>
/// Aggregates individual messages into a list of ships. Thread-safe.
/// メッセージを 1 件ずつ集約して船の一覧にする。スレッドセーフ。
/// </summary>
public sealed class VesselTracker
{
    private readonly Dictionary<uint, Vessel> _vessels = [];
    private readonly object _lock = new();

    /// <summary>
    /// How long without a message before a ship is removed from the list.
    /// A ship at anchor reports its position only every three minutes.
    /// メッセージを受信しない状態がどれだけ続いたら船を一覧から外すか。
    /// 錨泊中の船は 3 分に 1 回しか位置を報告しない。
    /// </summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromMinutes(10);

    public void Update(AisMessage message, DateTime nowUtc)
    {
        lock (_lock)
        {
            if (!_vessels.TryGetValue(message.Mmsi, out Vessel? vessel))
            {
                vessel = new Vessel(message.Mmsi);
                _vessels.Add(message.Mmsi, vessel);
            }
            vessel.LastSeenUtc = nowUtc;
            vessel.MessageCount++;
            vessel.Kind = message.Kind;
            if (message.Latitude is not null)
            {
                vessel.Latitude = message.Latitude;
                vessel.Longitude = message.Longitude;
                // These belong to the position: a new position without a course means the ship is not reporting one now.
                // これらは位置に付随する：進路のない新しい位置が来たら、その船は今は進路を報告していないということ。
                vessel.SpeedKnots = message.SpeedKnots;
                vessel.CourseDegrees = message.CourseDegrees;
                vessel.HeadingDegrees = message.HeadingDegrees;
                vessel.NavigationStatus = message.NavigationStatus ?? vessel.NavigationStatus;
            }
            // The rest arrives in separate messages, minutes apart, so what is already known is kept.
            // 残りは別のメッセージで数分おきに届くので、すでに分かっているものは残す。
            vessel.Name = message.Name ?? vessel.Name;
            vessel.Callsign = message.Callsign ?? vessel.Callsign;
            vessel.ShipType = message.ShipType ?? vessel.ShipType;
            vessel.Destination = message.Destination ?? vessel.Destination;
            vessel.LengthMeters = message.LengthMeters ?? vessel.LengthMeters;
            vessel.BeamMeters = message.BeamMeters ?? vessel.BeamMeters;
            vessel.DraughtMeters = message.DraughtMeters ?? vessel.DraughtMeters;
        }
    }

    /// <summary>
    /// Removes ships that have timed out and returns a copy of the current list.
    /// タイムアウトした船を取り除き、現在の一覧のコピーを返す。
    /// </summary>
    public IReadOnlyList<Vessel> Snapshot(DateTime nowUtc)
    {
        lock (_lock)
        {
            foreach (uint mmsi in _vessels.Where(p => nowUtc - p.Value.LastSeenUtc > Timeout).Select(p => p.Key).ToList())
            {
                _vessels.Remove(mmsi);
            }
            return [.. _vessels.Values.Select(v => v.Clone())];
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _vessels.Clear();
        }
    }
}
