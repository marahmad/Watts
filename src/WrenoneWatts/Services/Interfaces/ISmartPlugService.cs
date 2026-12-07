namespace WrenoneWatts.Services.Interfaces;

public interface ISmartPlugService : IDisposable
{
    (double? Watts, string? DeviceLabel, DateTime TimestampUtc) GetLatestReading();
    Task<(bool Success, double? Watts, string Message)> ProbeEndpointAsync(string provider, string endpoint, CancellationToken ct = default);
}
