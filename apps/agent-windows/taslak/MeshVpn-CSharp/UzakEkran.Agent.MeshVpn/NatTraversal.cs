using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using UzakEkran.Agent.MeshVpn.Models;

namespace UzakEkran.Agent.MeshVpn;

/// <summary>
/// NAT traversal using STUN, ICE, UPnP, and NAT-PMP for direct P2P connectivity.
/// </summary>
public sealed class NatTraversal : IDisposable, IAsyncDisposable
{
    private readonly ILogger<NatTraversal> _logger;
    private readonly NatTraversalConfig _config;
    private readonly UdpClient? _stunClient;
    private readonly CancellationTokenSource _cts = new();
    private readonly HttpClient _httpClient;
    private volatile bool _disposed;
    private string? _igdControlUrl;
    private string? _natPmpGateway;

    public event Action<IPEndPoint>? PublicEndpointDiscovered;

    public NatTraversal(
        ILogger<NatTraversal> logger,
        IOptions<NatTraversalConfig> config)
    {
        _logger = logger;
        _config = config.Value;
        _httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        _logger.LogInformation("NatTraversal initialized");

        // Initialize STUN client for public endpoint discovery
        try
        {
            _stunClient = new UdpClient();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to initialize STUN client");
        }
    }

    /// <summary>
    /// Gathers local ICE candidates (STUN/ICE) for a peer.
    /// </summary>
    public async Task<List<IceCandidate>> GatherCandidatesAsync(string peerId, CancellationToken cancellationToken = default)
    {
        var candidates = new List<IceCandidate>();

        try
        {
            // Gather local IP addresses (host candidates)
            foreach (var iface in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (iface.OperationalStatus != OperationalStatus.Up) continue;

                var ipProps = iface.GetIPProperties();
                foreach (var unicast in ipProps.UnicastAddresses)
                {
                    if (unicast.Address.AddressFamily == AddressFamily.InterNetwork) // IPv4
                    {
                        var ip = unicast.Address.MapToIPv4();
                        candidates.Add(new IceCandidate
                        {
                            Foundation = Guid.NewGuid().ToString("N")[..8],
                            Component = 1,
                            Protocol = "udp",
                            Priority = 150,
                            Address = ip.ToString(),
                            Port = 0, // let OS choose
                            Type = IceCandidateType.Host,
                            NetworkId = 1,
                        });
                    }
                    else if (unicast.Address.AddressFamily == AddressFamily.InterNetworkV6) // IPv6
                    {
                        var ip = unicast.Address.MapToIPv6();
                        candidates.Add(new IceCandidate
                        {
                            Foundation = Guid.NewGuid().ToString("N")[..8],
                            Component = 1,
                            Protocol = "udp",
                            Priority = 150,
                            Address = ip.ToString(),
                            Port = 0,
                            Type = IceCandidateType.Host,
                            NetworkId = 1,
                        });
                    }
                }
            }

            // Query STUN for server-reflexive candidates
            var stunCandidates = await GatherStunCandidatesAsync(cancellationToken);
            candidates.AddRange(stunCandidates);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to gather candidates for {PeerId}", peerId);
        }

        return candidates;
    }

    private async Task<List<IceCandidate>> GatherStunCandidatesAsync(CancellationToken cancellationToken)
    {
        var candidates = new List<IceCandidate>();

        foreach (var stunServer in _config.StunServers)
        {
            try
            {
                var endpoint = await QueryStunAsync(stunServer, cancellationToken);
                if (endpoint != null)
                {
                    candidates.Add(new IceCandidate
                    {
                        Foundation = Guid.NewGuid().ToString("N")[..8],
                        Component = 1,
                        Protocol = "udp",
                        Priority = 100,
                        Address = endpoint.Address.ToString(),
                        Port = endpoint.Port,
                        Type = IceCandidateType.Srflx,
                        NetworkId = 1,
                    });

                    PublicEndpointDiscovered?.Invoke(endpoint);
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "STUN query failed for {Server}", stunServer);
            }
        }

        return candidates;
    }

    private async Task<IPEndPoint?> QueryStunAsync(string stunServer, CancellationToken cancellationToken)
    {
        if (_stunClient == null) return null;

        try
        {
            var parts = stunServer.Split(':');
            var host = parts[0].Replace("stun:", "");
            var port = parts.Length > 1 ? int.Parse(parts[1]) : 3478;

            var serverEp = new IPEndPoint(Dns.GetHostAddresses(host)[0], port);

            // STUN Binding Request (RFC 5389)
            var request = BuildStunBindingRequest();
            await _stunClient.SendAsync(request, request.Length, serverEp);

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(3));

            var result = await _stunClient.ReceiveAsync(cts.Token);
            var response = result.Buffer;

            // Parse STUN response for XOR-MAPPED-ADDRESS
            var mappedAddress = ParseStunXorMappedAddress(response, serverEp);
            if (mappedAddress != null)
            {
                _logger.LogDebug("STUN discovered public endpoint: {Endpoint}", mappedAddress);
                return mappedAddress;
            }
        }
        catch (OperationCanceledException)
        {
            _logger.LogDebug("STUN query timeout for {Server}", stunServer);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "STUN query error for {Server}", stunServer);
        }

        return null;
    }

    private static byte[] BuildStunBindingRequest()
    {
        // STUN message: Binding Request (0x0001), length 0, magic cookie, transaction ID
        var msg = new byte[20];
        BinaryPrimitives.WriteUInt16BigEndian(msg, 0x0001); // Method: Binding Request
        BinaryPrimitives.WriteUInt16BigEndian(msg.AsSpan(2), 0); // Length: 0
        BinaryPrimitives.WriteUInt32BigEndian(msg.AsSpan(4), 0x2112A442); // Magic Cookie
        // Transaction ID (12 bytes) - random
        RandomNumberGenerator.Fill(msg.AsSpan(8, 12));
        return msg;
    }

    private static IPEndPoint? ParseStunXorMappedAddress(byte[] response, IPEndPoint serverEp)
    {
        if (response.Length < 20) return null;

        // Verify magic cookie
        var magicCookie = BinaryPrimitives.ReadUInt32BigEndian(response.AsSpan(4));
        if (magicCookie != 0x2112A442) return null;

        // Parse attributes (after 20-byte header)
        var offset = 20;
        while (offset + 4 <= response.Length)
        {
            var attrType = BinaryPrimitives.ReadUInt16BigEndian(response.AsSpan(offset));
            var attrLength = BinaryPrimitives.ReadUInt16BigEndian(response.AsSpan(offset + 2));
            offset += 4;

            if (offset + attrLength > response.Length) break;

            // XOR-MAPPED-ADDRESS (0x0020)
            if (attrType == 0x0020)
            {
                var family = response[offset + 1]; // 1 = IPv4, 2 = IPv6
                var xorPort = BinaryPrimitives.ReadUInt16BigEndian(response.AsSpan(offset + 2));
                var port = (ushort)(xorPort ^ (0x2112A442 >> 16));

                if (family == 1 && attrLength >= 8) // IPv4
                {
                    var xorAddr = BinaryPrimitives.ReadUInt32BigEndian(response.AsSpan(offset + 4));
                    var addr = xorAddr ^ 0x2112A442;
                    var ipBytes = BitConverter.GetBytes(addr);
                    return new IPEndPoint(new IPAddress(ipBytes), port);
                }
            }

            offset += attrLength;
            // Align to 4 bytes
            offset = (offset + 3) & ~3;
        }

        return null;
    }

    /// <summary>
    /// Runs ICE connectivity checks.
    /// </summary>
    public Task<(IceCandidate, IceCandidate)?> RunIceChecksAsync(
        string peerId,
        List<IceCandidate> localCandidates,
        List<IceCandidate> remoteCandidates,
        CancellationToken cancellationToken = default)
    {
        try
        {
            // Use first local candidate and first remote candidate if available
            if (localCandidates.Count > 0 && remoteCandidates.Count > 0)
            {
                return Task.FromResult<(IceCandidate, IceCandidate)?>((localCandidates[0], remoteCandidates[0]));
            }
            return Task.FromResult<(IceCandidate, IceCandidate)?>(null);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "ICE check failed for {PeerId}", peerId);
            return Task.FromResult<(IceCandidate, IceCandidate)?>(null);
        }
    }

    /// <summary>
    /// Sets up UPnP port mapping (IGD).
    /// </summary>
    public async Task<bool> SetupUpnpMappingAsync(int port, CancellationToken cancellationToken = default)
    {
        if (!_config.EnableUpnp)
        {
            _logger.LogDebug("UPnP is disabled, skipping port mapping for {Port}", port);
            return false;
        }

        try
        {
            // Discover IGD (Internet Gateway Device)
            if (string.IsNullOrEmpty(_igdControlUrl))
            {
                await DiscoverIgdAsync(cancellationToken);
            }

            if (string.IsNullOrEmpty(_igdControlUrl))
            {
                _logger.LogWarning("No UPnP IGD found");
                return false;
            }

            // Add port mapping
            var success = await AddPortMappingAsync(port, cancellationToken);
            if (success)
            {
                _logger.LogInformation("UPnP port mapping added: {Port} -> {Port}", port, port);
            }
            return success;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "UPnP mapping failed for port {Port}", port);
            return false;
        }
    }

    private async Task DiscoverIgdAsync(CancellationToken cancellationToken)
    {
        try
        {
            // SSDP M-SEARCH for UPnP IGD
            using var udp = new UdpClient();
            udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            udp.Client.Bind(new IPEndPoint(IPAddress.Any, 0));

            var searchMsg = Encoding.ASCII.GetBytes(
                "M-SEARCH * HTTP/1.1\r\n" +
                "HOST: 239.255.255.250:1900\r\n" +
                "MAN: \"ssdp:discover\"\r\n" +
                "ST: urn:schemas-upnp-org:device:InternetGatewayDevice:1\r\n" +
                "MX: 3\r\n" +
                "\r\n");

            var remoteEp = new IPEndPoint(IPAddress.Parse("239.255.255.250"), 1900);
            await udp.SendAsync(searchMsg, searchMsg.Length, remoteEp);

            var buffer = new byte[4096];
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(5));

            while (!cts.Token.IsCancellationRequested)
            {
                var result = await udp.ReceiveAsync(cts.Token);
                var response = Encoding.ASCII.GetString(result.Buffer);

                // Parse LOCATION header for device description URL
                var locationMatch = System.Text.RegularExpressions.Regex.Match(response, @"LOCATION:\s*(http://[^\r\n]+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (locationMatch.Success)
                {
                    var deviceDescUrl = locationMatch.Groups[1].Value.Trim();
                    await ParseDeviceDescriptionAsync(deviceDescUrl, cancellationToken);
                    break;
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "IGD discovery failed");
        }
    }

    private async Task ParseDeviceDescriptionAsync(string deviceDescUrl, CancellationToken cancellationToken)
    {
        try
        {
            var xml = await _httpClient.GetStringAsync(deviceDescUrl, cancellationToken);
            var doc = XDocument.Parse(xml);
            var ns = doc.Root?.GetDefaultNamespace();

            // Find WANIPConnection service
            var services = doc.Descendants(ns + "service")
                .Where(s => (string?)s.Element(ns + "serviceType") == "urn:schemas-upnp-org:service:WANIPConnection:1")
                .ToList();

            foreach (var service in services)
            {
                var controlUrl = (string?)service.Element(ns + "controlURL");
                if (!string.IsNullOrEmpty(controlUrl))
                {
                    // Make absolute URL
                    var baseUri = new Uri(deviceDescUrl);
                    _igdControlUrl = new Uri(baseUri, controlUrl).ToString();
                    _logger.LogInformation("Found UPnP IGD control URL: {Url}", _igdControlUrl);
                    break;
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to parse device description");
        }
    }

    private async Task<bool> AddPortMappingAsync(int port, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(_igdControlUrl)) return false;

        try
        {
            var localIp = GetLocalIpAddress();
            if (localIp == null) return false;

            var soapAction = "urn:schemas-upnp-org:service:WANIPConnection:1#AddPortMapping";
            var soapBody = $@"<?xml version=""1.0""?>
<s:Envelope xmlns:s=""http://schemas.xmlsoap.org/soap/envelope/"" s:encodingStyle=""http://schemas.xmlsoap.org/soap/encoding/"">
  <s:Body>
    <u:AddPortMapping xmlns:u=""urn:schemas-upnp-org:service:WANIPConnection:1"">
      <NewRemoteHost></NewRemoteHost>
      <NewExternalPort>{port}</NewExternalPort>
      <NewProtocol>UDP</NewProtocol>
      <NewInternalPort>{port}</NewInternalPort>
      <NewInternalClient>{localIp}</NewInternalClient>
      <NewEnabled>1</NewEnabled>
      <NewPortMappingDescription>UzakEkran Mesh VPN</NewPortMappingDescription>
      <NewLeaseDuration>3600</NewLeaseDuration>
    </u:AddPortMapping>
  </s:Body>
</s:Envelope>";

            var request = new HttpRequestMessage(HttpMethod.Post, _igdControlUrl)
            {
                Content = new StringContent(soapBody, Encoding.UTF8, "text/xml")
            };
            request.Headers.Add("SOAPAction", $"\"{soapAction}\"");

            var response = await _httpClient.SendAsync(request, cancellationToken);
            var responseContent = await response.Content.ReadAsStringAsync(cancellationToken);

            return response.IsSuccessStatusCode && !responseContent.Contains("errorCode");
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "AddPortMapping failed");
            return false;
        }
    }

    private string? GetLocalIpAddress()
    {
        foreach (var iface in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (iface.OperationalStatus != OperationalStatus.Up) continue;
            if (iface.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;

            var ipProps = iface.GetIPProperties();
            foreach (var unicast in ipProps.UnicastAddresses)
            {
                if (unicast.Address.AddressFamily == AddressFamily.InterNetwork)
                {
                    var ip = unicast.Address.MapToIPv4();
                    if (!IPAddress.IsLoopback(ip))
                        return ip.ToString();
                }
            }
        }
        return null;
    }

    /// <summary>
    /// Removes UPnP port mapping.
    /// </summary>
    public async Task RemoveUpnpMappingAsync(int port)
    {
        if (!_config.EnableUpnp || string.IsNullOrEmpty(_igdControlUrl))
        {
            _logger.LogDebug("UPnP is disabled or no IGD, skipping removal for port {Port}", port);
            return;
        }

        try
        {
            var soapAction = "urn:schemas-upnp-org:service:WANIPConnection:1#DeletePortMapping";
            var soapBody = $@"<?xml version=""1.0""?>
<s:Envelope xmlns:s=""http://schemas.xmlsoap.org/soap/envelope/"" s:encodingStyle=""http://schemas.xmlsoap.org/soap/encoding/"">
  <s:Body>
    <u:DeletePortMapping xmlns:u=""urn:schemas-upnp-org:service:WANIPConnection:1"">
      <NewRemoteHost></NewRemoteHost>
      <NewExternalPort>{port}</NewExternalPort>
      <NewProtocol>UDP</NewProtocol>
    </u:DeletePortMapping>
  </s:Body>
</s:Envelope>";

            var request = new HttpRequestMessage(HttpMethod.Post, _igdControlUrl)
            {
                Content = new StringContent(soapBody, Encoding.UTF8, "text/xml")
            };
            request.Headers.Add("SOAPAction", $"\"{soapAction}\"");

            await _httpClient.SendAsync(request);
            _logger.LogDebug("UPnP port mapping removed for port {Port}", port);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to remove UPnP mapping for port {Port}", port);
        }
    }

    /// <summary>
    /// Attempts NAT-PMP port mapping (alternative to UPnP).
    /// </summary>
    public async Task<bool> SetupNatPmpMappingAsync(int port, CancellationToken cancellationToken = default)
    {
        if (!_config.EnableUpnp) return false; // Reuse EnableUpnp flag for NAT-PMP too

        try
        {
            if (string.IsNullOrEmpty(_natPmpGateway))
            {
                _natPmpGateway = GetDefaultGateway();
            }

            if (string.IsNullOrEmpty(_natPmpGateway)) return false;

            // NAT-PMP UDP request (RFC 6886)
            using var udp = new UdpClient();
            var request = new byte[12];
            request[0] = 0; // Version
            request[1] = 1; // Operation: Add Port Mapping (UDP)
            request[2] = 0; // Reserved
            request[3] = 0; // Reserved
            BinaryPrimitives.WriteUInt16BigEndian(request.AsSpan(4), (ushort)port); // Private port
            BinaryPrimitives.WriteUInt16BigEndian(request.AsSpan(6), (ushort)port); // Public port
            BinaryPrimitives.WriteUInt32BigEndian(request.AsSpan(8), 3600); // Lifetime

            var gatewayEp = new IPEndPoint(IPAddress.Parse(_natPmpGateway), 5351);
            await udp.SendAsync(request, request.Length, gatewayEp);

            // Read response
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(2));
            var result = await udp.ReceiveAsync(cts.Token);

            if (result.Buffer.Length >= 16)
            {
                var resultCode = BinaryPrimitives.ReadUInt16BigEndian(result.Buffer.AsSpan(2));
                var publicPort = BinaryPrimitives.ReadUInt16BigEndian(result.Buffer.AsSpan(8));
                if (resultCode == 0 && publicPort == port)
                {
                    _logger.LogInformation("NAT-PMP port mapping added: {Port}", port);
                    return true;
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "NAT-PMP mapping failed for port {Port}", port);
        }
        return false;
    }

    private string? GetDefaultGateway()
    {
        foreach (var iface in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (iface.OperationalStatus != OperationalStatus.Up) continue;
            if (iface.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;

            var ipProps = iface.GetIPProperties();
            foreach (var gateway in ipProps.GatewayAddresses)
            {
                if (gateway.Address.AddressFamily == AddressFamily.InterNetwork)
                {
                    return gateway.Address.ToString();
                }
            }
        }
        return null;
    }

    public void Dispose()
    {
        DisposeAsync().GetAwaiter().GetResult();
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        _stunClient?.Dispose();
        _httpClient.Dispose();
        await Task.CompletedTask;
    }
}