using System.Net.NetworkInformation;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;
using Watts.Models;
using Watts.Services.Interfaces;

namespace Watts.Services;

public class NetworkService : INetworkService
{
    private readonly ILogger<NetworkService> _logger;
    private readonly object _lock = new();
    private bool _isDisposed;
    private readonly Dictionary<string, (long BytesRecv, long BytesSent, DateTime Timestamp)> _previousStats = new();

    private static readonly string[] FilterOrShimTokens =
    {
        "LightWeight Filter",
        "QoS Packet Scheduler",
        "WFP Native MAC",
        "WFP 802.3",
        "Filter-0000",
        "Npcap Packet Driver",
        "MAC Layer LightWeight"
    };

    /// <summary>
    /// Returns true for Windows NDIS lightweight filter / QoS shims that mirror physical NIC counters.
    /// </summary>
    internal static bool IsFilterOrShimAdapter(string? name, string? description)
    {
        foreach (string token in FilterOrShimTokens)
        {
            if ((!string.IsNullOrEmpty(name) && name.Contains(token, StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrEmpty(description) && description.Contains(token, StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }
        return false;
    }

    public NetworkService(ILogger<NetworkService> logger)
    {
        _logger = logger;
    }

    public NetworkSnapshot GetSnapshot()
    {
        lock (_lock)
        {
            if (_isDisposed) return new NetworkSnapshot();

            double totalRecvSpeed = 0.0;
            double totalSentSpeed = 0.0;
            var adapterList = new List<NetworkAdapterDetail>();
            var activeIds = new HashSet<string>(StringComparer.Ordinal);
            var now = DateTime.UtcNow;

            try
            {
                var interfaces = NetworkInterface.GetAllNetworkInterfaces();
                foreach (var ni in interfaces)
                {
                    try
                    {
                        // Skip loopback, tunnel, and NDIS lightweight filter/QoS shims that mirror physical NIC counters
                        if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                            continue;
                        if (IsFilterOrShimAdapter(ni.Name, ni.Description))
                            continue;

                        activeIds.Add(ni.Id);

                        var stats = ni.GetIPStatistics();
                        long currentRecv = stats.BytesReceived;
                        long currentSent = stats.BytesSent;

                        double recvRate = 0.0;
                        double sentRate = 0.0;

                        if (_previousStats.TryGetValue(ni.Id, out var prev))
                        {
                            double elapsedSec = (now - prev.Timestamp).TotalSeconds;
                            if (elapsedSec > 0.05)
                            {
                                recvRate = Math.Max(0, (currentRecv - prev.BytesRecv) / elapsedSec);
                                sentRate = Math.Max(0, (currentSent - prev.BytesSent) / elapsedSec);
                            }
                        }

                        _previousStats[ni.Id] = (currentRecv, currentSent, now);

                        totalRecvSpeed += recvRate;
                        totalSentSpeed += sentRate;

                        string ip = string.Empty;
                        try
                        {
                            var ipProps = ni.GetIPProperties();
                            var unicast = ipProps.UnicastAddresses.FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork);
                            if (unicast != null)
                            {
                                ip = unicast.Address.ToString();
                            }
                        }
                        catch { }

                        adapterList.Add(new NetworkAdapterDetail
                        {
                            Id = ni.Id,
                            Name = ni.Name,
                            Description = ni.Description,
                            InterfaceType = ni.NetworkInterfaceType.ToString(),
                            SpeedBitsPerSec = ni.Speed,
                            BytesReceivedPerSec = recvRate,
                            BytesSentPerSec = sentRate,
                            TotalBytesReceived = (ulong)Math.Max(0L, currentRecv),
                            TotalBytesSent = (ulong)Math.Max(0L, currentSent),
                            IsOperational = ni.OperationalStatus == OperationalStatus.Up,
                            Ipv4Address = ip
                        });
                    }
                    catch (Exception ex)
                    {
                        _logger.LogTrace(ex, "Error reading network statistics for adapter {AdapterId}.", ni.Id);
                    }
                }

                // Purge stale adapters that are no longer present
                if (_previousStats.Count > activeIds.Count)
                {
                    var staleIds = _previousStats.Keys.Where(id => !activeIds.Contains(id)).ToList();
                    foreach (var staleId in staleIds)
                    {
                        _previousStats.Remove(staleId);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogTrace(ex, "Error enumerating network interfaces.");
            }

            return new NetworkSnapshot
            {
                TotalBytesReceivedPerSec = totalRecvSpeed,
                TotalBytesSentPerSec = totalSentSpeed,
                Adapters = adapterList
            };
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_isDisposed) return;
            _isDisposed = true;
            _previousStats.Clear();
        }
        GC.SuppressFinalize(this);
    }
}
