namespace WingSim.Simulation.Weather;

/// <summary>
/// An HTTP handler that never reaches the network: every request fails as an unreachable host would. Handed to the
/// real-weather sources (<see cref="AviationWeatherSource"/>, <see cref="GfsFieldSource"/>, <see cref="EcmwfFieldSource"/>)
/// to replay a frozen weather snapshot: each then takes the path it already has for a failed request, its cache, so a
/// capture of the owner's real weather shows the same clouds on any day and nothing is downloaded or overwritten.
/// </summary>
public sealed class OfflineHttpHandler : HttpMessageHandler
{
    /// <summary>The message of every refused request.</summary>
    public const string Message = "offline: replaying a frozen weather snapshot";

    /// <inheritdoc />
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        Task.FromException<HttpResponseMessage>(new HttpRequestException(Message));

    /// <summary>A client over this handler, for the weather sources.</summary>
    public static HttpClient CreateClient() => new(new OfflineHttpHandler(), disposeHandler: true);
}
