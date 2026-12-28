using System.Net;
using System.Text.Json;

namespace RtlAir.Adsb;

/// <summary>
/// What the adsbdb database knows about one airframe.
/// adsbdb のデータベースにある、機体 1 機についての情報。
/// </summary>
public sealed record AircraftInfo(
    string? Registration,
    string? Type,
    string? Manufacturer,
    string? Owner,
    string? Country);

/// <summary>
/// One end of a flight route.
/// 飛行経路の片方の端。
/// </summary>
public sealed record AirportInfo(string? Iata, string? Icao, string? Name, string? City, string? Country)
{
    /// <summary>
    /// The three-letter code if there is one, otherwise the four-letter code.
    /// 3 文字のコードがあればそれを、なければ 4 文字のコードを返す。
    /// </summary>
    public string? Code => !string.IsNullOrEmpty(Iata) ? Iata : Icao;
}

/// <summary>
/// The route that adsbdb has on record for a callsign. It is the scheduled route of that flight number,
/// not something the aircraft transmitted.
/// adsbdb がコールサインに対して記録している経路。その便名の予定経路であり、
/// 航空機が送信した情報ではない。
/// </summary>
public sealed record FlightRoute(string? Airline, string? FlightNumber, AirportInfo Origin, AirportInfo Destination);

/// <summary>
/// Looks up aircraft and routes in the public adsbdb database (https://www.adsbdb.com). Needs an internet connection.
/// Each lookup sends the address or the callsign of one received aircraft to that service.
/// 公開データベース adsbdb（https://www.adsbdb.com）で機体と経路を調べる。インターネット接続が必要。
/// 調べるたびに、受信した航空機 1 機のアドレスまたはコールサインをそのサービスへ送信する。
/// </summary>
public sealed class AdsbdbClient : IDisposable
{
    private const string BaseAddress = "https://api.adsbdb.com/v0/";

    private readonly HttpClient _http;

    public AdsbdbClient(HttpMessageHandler? handler = null)
    {
        _http = handler is null ? new HttpClient() : new HttpClient(handler);
        _http.BaseAddress = new Uri(BaseAddress);
        _http.Timeout = TimeSpan.FromSeconds(10);
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("RtlAirRadar");
    }

    /// <summary>
    /// Looks up an airframe by its 24-bit address written as six hexadecimal digits.
    /// Returns null when the database does not know it; throws <see cref="HttpRequestException"/> when the lookup itself fails.
    /// 16 進 6 桁で書いた 24 ビットアドレスから機体を調べる。
    /// データベースにない場合は null を返す。問い合わせ自体が失敗した場合は <see cref="HttpRequestException"/> を投げる。
    /// </summary>
    public async Task<AircraftInfo?> GetAircraftAsync(string icaoHex, CancellationToken cancellation = default)
    {
        if (!IsValidIcao(icaoHex))
        {
            return null;
        }
        string? json = await GetAsync($"aircraft/{icaoHex.ToUpperInvariant()}", cancellation).ConfigureAwait(false);
        return json is null ? null : ParseAircraft(json);
    }

    /// <summary>
    /// Looks up the route of a callsign such as "ANA106".
    /// Returns null when the database does not know it; throws <see cref="HttpRequestException"/> when the lookup itself fails.
    /// "ANA106" のようなコールサインから経路を調べる。
    /// データベースにない場合は null を返す。問い合わせ自体が失敗した場合は <see cref="HttpRequestException"/> を投げる。
    /// </summary>
    public async Task<FlightRoute?> GetRouteAsync(string callsign, CancellationToken cancellation = default)
    {
        if (NormalizeCallsign(callsign) is not { } normalized)
        {
            return null;
        }
        string? json = await GetAsync($"callsign/{normalized}", cancellation).ConfigureAwait(false);
        return json is null ? null : ParseRoute(json);
    }

    public void Dispose() => _http.Dispose();

    public static bool IsValidIcao(string? icaoHex) =>
        icaoHex is { Length: 6 } && icaoHex.All(Uri.IsHexDigit);

    /// <summary>
    /// Trims a received callsign and returns it in upper case, or null when it cannot be a flight number
    /// (too short, or with characters other than letters and digits), so that it is never put into a request.
    /// 受信したコールサインの空白を取り除き、大文字にして返す。便名になり得ない場合
    /// （短すぎる、英数字以外を含む）は null を返し、問い合わせに使わない。
    /// </summary>
    public static string? NormalizeCallsign(string? callsign)
    {
        string trimmed = (callsign ?? "").Trim().ToUpperInvariant();
        return trimmed.Length is >= 4 and <= 8 && trimmed.All(char.IsAsciiLetterOrDigit) ? trimmed : null;
    }

    /// <summary>
    /// Reads the answer to an aircraft lookup. Returns null when the answer has no aircraft in it.
    /// 機体の問い合わせの応答を読む。応答に機体が含まれない場合は null を返す。
    /// </summary>
    public static AircraftInfo? ParseAircraft(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        if (!TryGetObject(document.RootElement, "response", out JsonElement response)
            || !TryGetObject(response, "aircraft", out JsonElement aircraft))
        {
            return null;
        }
        return new AircraftInfo(
            Registration: Text(aircraft, "registration"),
            Type: Text(aircraft, "type"),
            Manufacturer: Text(aircraft, "manufacturer"),
            Owner: Text(aircraft, "registered_owner"),
            Country: Text(aircraft, "registered_owner_country_name"));
    }

    /// <summary>
    /// Reads the answer to a callsign lookup. Returns null when the answer has no route in it.
    /// コールサインの問い合わせの応答を読む。応答に経路が含まれない場合は null を返す。
    /// </summary>
    public static FlightRoute? ParseRoute(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        if (!TryGetObject(document.RootElement, "response", out JsonElement response)
            || !TryGetObject(response, "flightroute", out JsonElement route)
            || !TryGetObject(route, "origin", out JsonElement origin)
            || !TryGetObject(route, "destination", out JsonElement destination))
        {
            return null;
        }
        string? airline = TryGetObject(route, "airline", out JsonElement airlineElement) ? Text(airlineElement, "name") : null;
        return new FlightRoute(airline, Text(route, "callsign_iata"), ParseAirport(origin), ParseAirport(destination));
    }

    private static AirportInfo ParseAirport(JsonElement airport) => new(
        Iata: Text(airport, "iata_code"),
        Icao: Text(airport, "icao_code"),
        Name: Text(airport, "name"),
        City: Text(airport, "municipality"),
        Country: Text(airport, "country_name"));

    // Null means "not in the database": the service answers 404 for an unknown address or callsign
    // and 400 for one it considers malformed.
    // null は「データベースにない」を表す。このサービスは、知らないアドレスやコールサインには 404、
    // 形式が不正とみなしたものには 400 を返す。
    private async Task<string?> GetAsync(string path, CancellationToken cancellation)
    {
        using HttpResponseMessage response = await _http.GetAsync(path, cancellation).ConfigureAwait(false);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.BadRequest)
        {
            return null;
        }
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(cancellation).ConfigureAwait(false);
    }

    private static bool TryGetObject(JsonElement parent, string name, out JsonElement value)
    {
        value = default;
        return parent.ValueKind == JsonValueKind.Object
            && parent.TryGetProperty(name, out value)
            && value.ValueKind == JsonValueKind.Object;
    }

    private static string? Text(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            && value.GetString() is { Length: > 0 } text
            ? text.Trim()
            : null;
}
