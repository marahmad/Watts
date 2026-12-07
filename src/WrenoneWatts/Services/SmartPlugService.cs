using System.Globalization;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using WrenoneWatts.Models;
using WrenoneWatts.Services.Interfaces;

namespace WrenoneWatts.Services;

/// <summary>
/// Polls local LAN Wi-Fi energy-monitoring smart plugs (Shelly Gen1/Gen2, Tasmota, TP-Link Kasa,
/// and generic HTTP/Home Assistant JSON endpoints) asynchronously without blocking telemetry ticks.
/// </summary>
public sealed class SmartPlugService : ISmartPlugService
{
    private static readonly HttpClient SharedHttpClient = CreateHttpClient();

    private readonly ILogger<SmartPlugService> _logger;
    private readonly ISettingsService _settingsService;
    private readonly CancellationTokenSource _cts = new();
    private readonly object _stateLock = new();

    private double? _latestWatts;
    private string? _latestLabel;
    private DateTime _latestTimestampUtc = DateTime.MinValue;
    private Task? _pollLoopTask;
    private bool _isDisposed;

    public SmartPlugService(ILogger<SmartPlugService> logger, ISettingsService settingsService)
    {
        _logger = logger;
        _settingsService = settingsService;
        _settingsService.SettingsChanged += OnSettingsChanged;

        if (ShouldPoll(_settingsService.CurrentSettings))
        {
            StartPollingLoop();
        }
    }

    private static HttpClient CreateHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            ConnectTimeout = TimeSpan.FromMilliseconds(1500)
        };
        return new HttpClient(handler)
        {
            Timeout = TimeSpan.FromMilliseconds(1800)
        };
    }

    private static bool ShouldPoll(AppSettings s) =>
        s.EnableSmartPlug &&
        !string.IsNullOrWhiteSpace(s.SmartPlugEndpoint) &&
        !SettingsService.IsCaptureAutomationActive;

    private void OnSettingsChanged(object? sender, AppSettings settings)
    {
        if (ShouldPoll(settings))
        {
            StartPollingLoop();
        }
        else
        {
            lock (_stateLock)
            {
                _latestWatts = null;
                _latestLabel = null;
                _latestTimestampUtc = DateTime.MinValue;
            }
        }
    }

    private void StartPollingLoop()
    {
        lock (_stateLock)
        {
            if (_isDisposed || _pollLoopTask != null) return;
            _pollLoopTask = Task.Run(() => PollLoopAsync(_cts.Token));
        }
    }

    public (double? Watts, string? DeviceLabel, DateTime TimestampUtc) GetLatestReading()
    {
        lock (_stateLock)
        {
            return (_latestWatts, _latestLabel, _latestTimestampUtc);
        }
    }

    private async Task PollLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(2500));
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                var settings = _settingsService.CurrentSettings;
                if (!ShouldPoll(settings))
                {
                    continue;
                }

                try
                {
                    var res = await ProbeEndpointAsync(settings.SmartPlugProvider, settings.SmartPlugEndpoint, ct).ConfigureAwait(false);
                    if (res.Success && res.Watts.HasValue && double.IsFinite(res.Watts.Value))
                    {
                        lock (_stateLock)
                        {
                            _latestWatts = Math.Round(Math.Max(0.0, res.Watts.Value), 1);
                            _latestLabel = $"{settings.SmartPlugProvider} Smart Plug";
                            _latestTimestampUtc = DateTime.UtcNow;
                        }
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogTrace(ex, "Smart plug poll tick failed.");
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    public async Task<(bool Success, double? Watts, string Message)> ProbeEndpointAsync(
        string provider,
        string endpoint,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(endpoint))
        {
            return (false, null, "Enter an IP address, host, or URL first.");
        }

        string normalizedProvider = (provider ?? "ShellyGen2").Trim();
        string trimmed = endpoint.Trim();

        try
        {
            if (normalizedProvider.Equals("TpLinkKasa", StringComparison.OrdinalIgnoreCase))
            {
                string host = ExtractHost(trimmed);
                if (string.IsNullOrWhiteSpace(host))
                {
                    return (false, null, "Invalid IP or hostname for TP-Link Kasa plug.");
                }

                string json = await QueryKasaTcpAsync(host, ct).ConfigureAwait(false);
                if (TryExtractWattsFromJson(json, out double watts, out string? label))
                {
                    return (true, Math.Round(watts, 1), $"Connected ({label ?? "TP-Link Kasa"}): {watts:F1} W");
                }
                return (false, null, "Kasa plug responded, but no emeter power field was found.");
            }

            string url = BuildHttpUrl(normalizedProvider, trimmed);
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                return (false, null, "Endpoint must be a valid LAN IP, host, or http(s) URL.");
            }

            using var req = new HttpRequestMessage(HttpMethod.Get, uri);
            using var resp = await SharedHttpClient.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                return (false, null, $"HTTP {(int)resp.StatusCode} ({resp.ReasonPhrase}) from {uri.Host}");
            }

            string payload = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (TryExtractWattsFromJson(payload, out double httpWatts, out string? httpLabel))
            {
                return (true, Math.Round(httpWatts, 1), $"Connected ({httpLabel ?? normalizedProvider}): {httpWatts:F1} W");
            }

            return (false, null, $"Connected to {uri.Host}, but JSON did not contain a recognized wattage field.");
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            return (false, null, "Connection timed out after 1.8s (check IP/LAN firewall).");
        }
        catch (Exception ex)
        {
            return (false, null, $"Connection error: {ex.Message}");
        }
    }

    private static string ExtractHost(string endpoint)
    {
        if (Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) && !string.IsNullOrWhiteSpace(uri.Host))
        {
            return uri.Host;
        }
        int colonIdx = endpoint.IndexOf(':');
        return colonIdx > 0 ? endpoint[..colonIdx].Trim() : endpoint.Trim();
    }

    private static string BuildHttpUrl(string provider, string endpoint)
    {
        if (endpoint.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            endpoint.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return endpoint;
        }

        string host = endpoint.TrimEnd('/');
        return provider switch
        {
            "ShellyGen2" => $"http://{host}/rpc/Switch.GetStatus?id=0",
            "ShellyGen1" => $"http://{host}/status",
            "Tasmota" => $"http://{host}/cm?cmnd=Status%2010",
            _ => $"http://{host}"
        };
    }

    private static async Task<string> QueryKasaTcpAsync(string host, CancellationToken ct)
    {
        using var tcp = new TcpClient();
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromMilliseconds(1600));

        await tcp.ConnectAsync(host, 9999, timeoutCts.Token).ConfigureAwait(false);
        await using var stream = tcp.GetStream();

        byte[] frame = EncryptKasaTcpFrame("""{"emeter":{"get_realtime":{}}}""");
        await stream.WriteAsync(frame, timeoutCts.Token).ConfigureAwait(false);
        await stream.FlushAsync(timeoutCts.Token).ConfigureAwait(false);

        byte[] lenBuf = new byte[4];
        int readLen = 0;
        while (readLen < 4)
        {
            int n = await stream.ReadAsync(lenBuf.AsMemory(readLen, 4 - readLen), timeoutCts.Token).ConfigureAwait(false);
            if (n == 0) break;
            readLen += n;
        }
        if (readLen < 4) return string.Empty;

        int payloadLen = (lenBuf[0] << 24) | (lenBuf[1] << 16) | (lenBuf[2] << 8) | lenBuf[3];
        if (payloadLen <= 0 || payloadLen > 65536) return string.Empty;

        byte[] cipher = new byte[payloadLen];
        int offset = 0;
        while (offset < payloadLen)
        {
            int n = await stream.ReadAsync(cipher.AsMemory(offset, payloadLen - offset), timeoutCts.Token).ConfigureAwait(false);
            if (n == 0) break;
            offset += n;
        }
        return DecryptKasaPayload(cipher.AsSpan(0, offset));
    }

    /// <summary>
    /// Encrypts a JSON command payload using TP-Link Kasa local TCP autokey XOR framing (4-byte big-endian length prefix).
    /// </summary>
    public static byte[] EncryptKasaTcpFrame(string json)
    {
        byte[] plain = Encoding.UTF8.GetBytes(json);
        byte[] frame = new byte[4 + plain.Length];
        frame[0] = (byte)((plain.Length >> 24) & 0xFF);
        frame[1] = (byte)((plain.Length >> 16) & 0xFF);
        frame[2] = (byte)((plain.Length >> 8) & 0xFF);
        frame[3] = (byte)(plain.Length & 0xFF);

        byte key = 0xAB;
        for (int i = 0; i < plain.Length; i++)
        {
            byte encoded = (byte)(key ^ plain[i]);
            key = encoded;
            frame[4 + i] = encoded;
        }
        return frame;
    }

    /// <summary>
    /// Decrypts a TP-Link Kasa TCP payload encoded with autokey XOR (initial key 0xAB).
    /// </summary>
    public static string DecryptKasaPayload(ReadOnlySpan<byte> cipherBytes)
    {
        if (cipherBytes.IsEmpty) return string.Empty;
        byte[] plain = new byte[cipherBytes.Length];
        byte key = 0xAB;
        for (int i = 0; i < cipherBytes.Length; i++)
        {
            byte decoded = (byte)(key ^ cipherBytes[i]);
            key = cipherBytes[i];
            plain[i] = decoded;
        }
        return Encoding.UTF8.GetString(plain);
    }

    /// <summary>
    /// Extracts instantaneous AC power (Watts) across Shelly Gen1/Gen2, Tasmota, TP-Link Kasa,
    /// Home Assistant REST sensors, and generic HTTP JSON responses.
    /// </summary>
    public static bool TryExtractWattsFromJson(string? json, out double watts, out string? deviceLabel)
    {
        watts = 0.0;
        deviceLabel = null;
        if (string.IsNullOrWhiteSpace(json)) return false;

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;

            if (TryGetString(root, "name", out var explicitName) || TryGetString(root, "friendly_name", out explicitName))
            {
                deviceLabel = explicitName;
            }

            // 1. Shelly Gen2/Plus direct ("apower") or full GetStatus ("switch:0": { "apower": ... })
            if (TryReadDouble(root, "apower", out watts))
            {
                deviceLabel ??= "Shelly Gen2";
                return true;
            }
            foreach (var prop in root.EnumerateObject())
            {
                if (prop.Name.StartsWith("switch:", StringComparison.OrdinalIgnoreCase) &&
                    prop.Value.ValueKind == JsonValueKind.Object &&
                    TryReadDouble(prop.Value, "apower", out watts))
                {
                    deviceLabel ??= "Shelly Gen2";
                    return true;
                }
            }

            // 2. TP-Link Kasa emeter.get_realtime.power_mw or .power
            if (root.TryGetProperty("emeter", out var emeter) &&
                emeter.ValueKind == JsonValueKind.Object &&
                emeter.TryGetProperty("get_realtime", out var realtime) &&
                realtime.ValueKind == JsonValueKind.Object)
            {
                if (TryReadDouble(realtime, "power_mw", out double mw))
                {
                    watts = mw / 1000.0;
                    deviceLabel ??= "TP-Link Kasa";
                    return true;
                }
                if (TryReadDouble(realtime, "power", out watts))
                {
                    deviceLabel ??= "TP-Link Kasa";
                    return true;
                }
            }

            // 3. Tasmota StatusSNS.ENERGY.Power
            if (root.TryGetProperty("StatusSNS", out var sns) &&
                sns.ValueKind == JsonValueKind.Object &&
                sns.TryGetProperty("ENERGY", out var energy) &&
                energy.ValueKind == JsonValueKind.Object &&
                TryReadDouble(energy, "Power", out watts))
            {
                deviceLabel ??= "Tasmota";
                return true;
            }

            // 4. Shelly Gen1 meters[0].power or root.power
            if (root.TryGetProperty("meters", out var meters) &&
                meters.ValueKind == JsonValueKind.Array)
            {
                foreach (var m in meters.EnumerateArray())
                {
                    if (m.ValueKind == JsonValueKind.Object && TryReadDouble(m, "power", out watts))
                    {
                        deviceLabel ??= "Shelly Gen1";
                        return true;
                    }
                }
            }
            if (TryReadDouble(root, "power", out watts))
            {
                deviceLabel ??= "Shelly / JSON";
                return true;
            }

            // 5. Generic JSON / Home Assistant ("watts", "power_w", "active_power", "state")
            if (TryReadDouble(root, "watts", out watts) ||
                TryReadDouble(root, "power_w", out watts) ||
                TryReadDouble(root, "active_power", out watts) ||
                TryReadDouble(root, "state", out watts))
            {
                deviceLabel ??= "HTTP JSON";
                return true;
            }

            if (root.TryGetProperty("attributes", out var attrs) &&
                attrs.ValueKind == JsonValueKind.Object &&
                TryGetString(attrs, "friendly_name", out var haName) &&
                TryReadDouble(root, "state", out watts))
            {
                deviceLabel = haName;
                return true;
            }
        }
        catch
        {
            return false;
        }

        return false;
    }

    private static bool TryGetString(JsonElement obj, string propName, out string? value)
    {
        value = null;
        if (!obj.TryGetProperty(propName, out var el) || el.ValueKind != JsonValueKind.String) return false;
        string? raw = el.GetString();
        if (string.IsNullOrWhiteSpace(raw)) return false;
        value = raw.Trim();
        return true;
    }

    private static bool TryReadDouble(JsonElement obj, string propName, out double value)
    {
        value = 0.0;
        if (!obj.TryGetProperty(propName, out var el)) return false;

        if (el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out double d) && double.IsFinite(d))
        {
            value = Math.Max(0.0, d);
            return true;
        }
        if (el.ValueKind == JsonValueKind.String &&
            double.TryParse(el.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) &&
            double.IsFinite(parsed))
        {
            value = Math.Max(0.0, parsed);
            return true;
        }
        return false;
    }

    public void Dispose()
    {
        lock (_stateLock)
        {
            if (_isDisposed) return;
            _isDisposed = true;
        }

        _settingsService.SettingsChanged -= OnSettingsChanged;
        try { _cts.Cancel(); } catch { }
        try { _pollLoopTask?.Wait(500); } catch { }
        _cts.Dispose();
    }
}
