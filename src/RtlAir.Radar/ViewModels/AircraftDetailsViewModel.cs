using System.ComponentModel;
using System.Net.Http;
using System.Text.Json;
using RtlAir.Adsb;
using RtlAir.Radar.Localization;

namespace RtlAir.Radar.ViewModels;

/// <summary>
/// The details card of the selected aircraft. What was received over the air comes from the list row;
/// the registration, type, owner and route are looked up in the adsbdb database over the internet.
/// A lookup happens only for an aircraft that was selected, and each answer is kept until the program exits,
/// so the same address or callsign is asked for only once.
/// 選択中の航空機の詳細カード。電波で受信した内容はリストの行から取り、
/// 登録記号・機種・所有者・経路はインターネット経由で adsbdb のデータベースに問い合わせる。
/// 問い合わせるのは選択された航空機だけで、応答はプログラムの終了まで保持するので、
/// 同じアドレスやコールサインを問い合わせるのは 1 回だけ。
/// </summary>
public sealed class AircraftDetailsViewModel : INotifyPropertyChanged, IDisposable
{
    // A failed lookup (no connection, server error) is tried again after this long while the aircraft stays selected.
    // 失敗した問い合わせ（接続なし、サーバーエラー）は、その航空機が選択されている間、この時間が経ってから再試行する。
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(30);

    private readonly AdsbdbClient _client = new();
    private readonly Dictionary<string, Lookup<AircraftInfo>> _aircraft = [];
    private readonly Dictionary<string, Lookup<FlightRoute>> _routes = [];
    private AircraftRow? _row;
    private Lookup<AircraftInfo>? _info;
    private Lookup<FlightRoute>? _route;
    private bool _disposed;

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>
    /// Shows the given aircraft, or hides the card when it is null.
    /// 指定した航空機を表示する。null の場合はカードを隠す。
    /// </summary>
    public void Show(AircraftRow? row)
    {
        _row = row;
        Update();
    }

    /// <summary>
    /// Re-reads the selected row and starts whatever lookup is still missing. Called once per second,
    /// because the callsign often arrives a few seconds after the aircraft was first seen.
    /// 選択中の行を読み直し、まだ行っていない問い合わせを始める。1 秒に 1 回呼ばれる。
    /// コールサインは、航空機を最初に受信してから数秒遅れて届くことが多いため。
    /// </summary>
    public void Update()
    {
        if (_disposed)
        {
            return;
        }
        _info = null;
        _route = null;
        if (_row is { } row)
        {
            string icao = row.Icao;
            _info = Ensure(_aircraft, icao, () => _client.GetAircraftAsync(icao));
            if (AdsbdbClient.NormalizeCallsign(row.Callsign) is { } callsign)
            {
                _route = Ensure(_routes, callsign, () => _client.GetRouteAsync(callsign));
            }
        }
        NotifyAll();
    }

    public void Dispose()
    {
        _disposed = true;
        _client.Dispose();
    }

    public bool IsVisible => _row is not null;

    public string Title => _row?.Title ?? "";

    // ---- Route / 経路 ----

    public bool HasRoute => _route is { State: LookupState.Found };

    /// <summary>
    /// The two airport codes, e.g. "HND → LAX".
    /// 2 つの空港コード（例："HND → LAX"）。
    /// </summary>
    public string RouteText => _route?.Value is { } route
        ? L10n.Format("RouteValue", route.Origin.Code ?? L10n.Get("None"), route.Destination.Code ?? L10n.Get("None"))
        : "";

    public string RouteCitiesText => _route?.Value is { } route
        ? L10n.Format("RouteValue", PlaceName(route.Origin), PlaceName(route.Destination))
        : "";

    public string RouteTooltip => _route?.Value is { } route
        ? L10n.Format("RouteValue", route.Origin.Name ?? PlaceName(route.Origin), route.Destination.Name ?? PlaceName(route.Destination))
        : "";

    /// <summary>
    /// The airline and its own flight number, e.g. "All Nippon Airways · NH106".
    /// 航空会社とその便名（例："All Nippon Airways · NH106"）。
    /// </summary>
    public string AirlineText => _route?.Value is { } route
        ? string.Join(" · ", new[] { route.Airline, route.FlightNumber }.Where(part => !string.IsNullOrEmpty(part)))
        : "";

    public bool HasAirline => AirlineText.Length > 0;

    /// <summary>
    /// Shown in place of the route while there is none: why, or that the lookup is still running.
    /// 経路がない間、代わりに表示する：その理由、または問い合わせ中であること。
    /// </summary>
    public string RouteStatusText => _route switch
    {
        null when _row is null => "",
        null => L10n.Get(string.IsNullOrWhiteSpace(_row?.Callsign) ? "DetailsNoCallsign" : "DetailsRouteUnknown"),
        { State: LookupState.Pending } => L10n.Get("DetailsLooking"),
        { State: LookupState.NotFound } => L10n.Get("DetailsRouteUnknown"),
        { State: LookupState.Failed } => L10n.Get("DetailsFailed"),
        _ => "",
    };

    public bool HasRouteStatus => RouteStatusText.Length > 0;

    // ---- Airframe / 機体 ----

    public string RegistrationText => _info?.Value?.Registration ?? L10n.Get("None");

    public string TypeText
    {
        get
        {
            if (_info?.Value is not { } info)
            {
                return L10n.Get("None");
            }
            // Some entries already have the manufacturer at the start of the type.
            // 機種の先頭にすでにメーカー名が入っているデータもある。
            bool repeat = info.Type is not null && info.Manufacturer is not null
                && info.Type.StartsWith(info.Manufacturer, StringComparison.OrdinalIgnoreCase);
            string text = string.Join(" ", new[] { repeat ? null : info.Manufacturer, info.Type }.Where(part => !string.IsNullOrEmpty(part)));
            return text.Length > 0 ? text : L10n.Get("None");
        }
    }

    public string OwnerText => _info?.Value?.Owner ?? L10n.Get("None");

    public string CountryText => _info?.Value?.Country ?? L10n.Get("None");

    public string AircraftStatusText => _info switch
    {
        { State: LookupState.Pending } => L10n.Get("DetailsLooking"),
        { State: LookupState.NotFound } => L10n.Get("DetailsAircraftUnknown"),
        { State: LookupState.Failed } => L10n.Get("DetailsFailed"),
        _ => "",
    };

    public bool HasAircraftStatus => AircraftStatusText.Length > 0;

    // ---- Received over the air / 電波で受信した内容 ----

    public string IcaoText => _row?.Icao ?? "";

    public string TrackText => _row?.TrackDegrees is { } track ? L10n.Format("TrackValue", track) : L10n.Get("None");

    public string PositionText => _row is { Latitude: { } latitude, Longitude: { } longitude }
        ? L10n.Format("PositionValue", latitude, longitude)
        : L10n.Get("None");

    private static string PlaceName(AirportInfo airport) => airport.City ?? airport.Name ?? airport.Code ?? L10n.Get("None");

    private Lookup<T> Ensure<T>(Dictionary<string, Lookup<T>> cache, string key, Func<Task<T?>> fetch) where T : class
    {
        if (!cache.TryGetValue(key, out Lookup<T>? entry))
        {
            entry = new Lookup<T>();
            cache[key] = entry;
            Run(entry, fetch);
        }
        else if (entry.State == LookupState.Failed && DateTime.UtcNow >= entry.RetryAtUtc)
        {
            entry.State = LookupState.Pending;
            Run(entry, fetch);
        }
        return entry;
    }

    // Started on the interface thread, so everything after the await runs there as well.
    // 画面のスレッドから開始するので、await の後もすべて同じスレッドで動く。
    private async void Run<T>(Lookup<T> entry, Func<Task<T?>> fetch) where T : class
    {
        try
        {
            entry.Value = await fetch();
            entry.State = entry.Value is null ? LookupState.NotFound : LookupState.Found;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or ObjectDisposedException)
        {
            entry.State = LookupState.Failed;
            entry.RetryAtUtc = DateTime.UtcNow + RetryDelay;
        }
        if (!_disposed)
        {
            NotifyAll();
        }
    }

    private void NotifyAll() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));

    private enum LookupState
    {
        Pending,
        Found,
        NotFound,
        Failed,
    }

    private sealed class Lookup<T> where T : class
    {
        public LookupState State { get; set; } = LookupState.Pending;
        public T? Value { get; set; }
        public DateTime RetryAtUtc { get; set; }
    }
}
