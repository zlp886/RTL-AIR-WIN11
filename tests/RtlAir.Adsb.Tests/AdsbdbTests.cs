using System.Net;
using RtlAir.Adsb;
using Xunit;

namespace RtlAir.Adsb.Tests;

/// <summary>
/// The sample answers have the same shape as what api.adsbdb.com returns. No test touches the network.
/// サンプルの応答は api.adsbdb.com が返すものと同じ形をしている。どのテストもネットワークには接続しない。
/// </summary>
public class AdsbdbTests
{
    private const string AircraftJson = """
        {"response":{"aircraft":{"type":"A321 231SL","icao_type":"A321","manufacturer":"Airbus","mode_s":"A0F1BB",
        "registration":"N160AN","registered_owner_country_iso_name":"US","registered_owner_country_name":"United States",
        "registered_owner_operator_flag_code":"AAL","registered_owner":"American Airlines","url_photo":null,
        "url_photo_thumbnail":null}}}
        """;

    private const string RouteJson = """
        {"response":{"flightroute":{"callsign":"ANA106","callsign_icao":"ANA106","callsign_iata":"NH106",
        "airline":{"name":"All Nippon Airways","icao":"ANA","iata":"NH","country":"Japan","country_iso":"JP","callsign":"ALL NIPPON"},
        "origin":{"country_iso_name":"JP","country_name":"Japan","elevation":35,"iata_code":"HND","icao_code":"RJTT",
        "latitude":35.5523,"longitude":139.78,"municipality":"Tokyo","name":"Tokyo Haneda International Airport"},
        "destination":{"country_iso_name":"US","country_name":"United States","elevation":125,"iata_code":"LAX","icao_code":"KLAX",
        "latitude":33.9425,"longitude":-118.408,"municipality":"Los Angeles","name":"Los Angeles International Airport"}}}}
        """;

    [Fact]
    public void ParsesAircraft()
    {
        AircraftInfo? info = AdsbdbClient.ParseAircraft(AircraftJson);

        Assert.NotNull(info);
        Assert.Equal("N160AN", info.Registration);
        Assert.Equal("A321 231SL", info.Type);
        Assert.Equal("Airbus", info.Manufacturer);
        Assert.Equal("American Airlines", info.Owner);
        Assert.Equal("United States", info.Country);
    }

    [Fact]
    public void ParsesRoute()
    {
        FlightRoute? route = AdsbdbClient.ParseRoute(RouteJson);

        Assert.NotNull(route);
        Assert.Equal("All Nippon Airways", route.Airline);
        Assert.Equal("NH106", route.FlightNumber);
        Assert.Equal("HND", route.Origin.Code);
        Assert.Equal("Tokyo", route.Origin.City);
        Assert.Equal("LAX", route.Destination.Code);
        Assert.Equal("Los Angeles International Airport", route.Destination.Name);
    }

    [Fact]
    public void RouteWithoutAirlineStillParses()
    {
        string json = RouteJson.Replace("\"airline\":{", "\"airline\":null,\"ignored\":{");

        FlightRoute? route = AdsbdbClient.ParseRoute(json);

        Assert.NotNull(route);
        Assert.Null(route.Airline);
        Assert.Equal("HND", route.Origin.Code);
    }

    [Fact]
    public void AirportFallsBackToFourLetterCode()
    {
        var airport = new AirportInfo(Iata: null, Icao: "RJTT", Name: null, City: null, Country: null);

        Assert.Equal("RJTT", airport.Code);
    }

    [Theory]
    [InlineData("""{"response":"unknown aircraft"}""")]
    [InlineData("""{"response":{}}""")]
    [InlineData("""[]""")]
    public void AnswerWithoutDataGivesNull(string json)
    {
        Assert.Null(AdsbdbClient.ParseAircraft(json));
        Assert.Null(AdsbdbClient.ParseRoute(json));
    }

    [Theory]
    [InlineData("ANA106  ", "ANA106")]
    [InlineData("jal123", "JAL123")]
    [InlineData("JA01AB", "JA01AB")]
    [InlineData("AB", null)]
    [InlineData("JAL 123", null)]
    [InlineData("AB#123", null)]
    [InlineData("../v0/x", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void NormalizesCallsign(string? received, string? expected)
    {
        Assert.Equal(expected, AdsbdbClient.NormalizeCallsign(received));
    }

    [Fact]
    public async Task RequestsTheExpectedAddresses()
    {
        var handler = new StubHandler(request => request.RequestUri!.AbsolutePath.StartsWith("/v0/aircraft/", StringComparison.Ordinal)
            ? (HttpStatusCode.OK, AircraftJson)
            : (HttpStatusCode.OK, RouteJson));
        using var client = new AdsbdbClient(handler);

        AircraftInfo? info = await client.GetAircraftAsync("a0f1bb");
        FlightRoute? route = await client.GetRouteAsync("ANA106 ");

        Assert.Equal("N160AN", info?.Registration);
        Assert.Equal("LAX", route?.Destination.Code);
        Assert.Equal(
            ["https://api.adsbdb.com/v0/aircraft/A0F1BB", "https://api.adsbdb.com/v0/callsign/ANA106"],
            handler.Requested);
    }

    [Fact]
    public async Task UnknownGivesNullAndServerErrorThrows()
    {
        HttpStatusCode status = HttpStatusCode.NotFound;
        var handler = new StubHandler(_ => (status, """{"response":"unknown aircraft"}"""));
        using var client = new AdsbdbClient(handler);

        Assert.Null(await client.GetAircraftAsync("DE0001"));
        Assert.Null(await client.GetRouteAsync("DEMO1"));

        status = HttpStatusCode.TooManyRequests;
        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAircraftAsync("DE0001"));
    }

    [Fact]
    public async Task InvalidInputIsNeverSent()
    {
        var handler = new StubHandler(_ => (HttpStatusCode.OK, AircraftJson));
        using var client = new AdsbdbClient(handler);

        Assert.Null(await client.GetAircraftAsync("XYZ"));
        Assert.Null(await client.GetRouteAsync("JAL 123"));
        Assert.Empty(handler.Requested);
    }

    private sealed class StubHandler(Func<HttpRequestMessage, (HttpStatusCode Status, string Body)> respond) : HttpMessageHandler
    {
        public List<string> Requested { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requested.Add(request.RequestUri!.AbsoluteUri);
            (HttpStatusCode status, string body) = respond(request);
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
        }
    }
}
