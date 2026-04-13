using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using netLinuxDhcp.sinGuLink.Core;

namespace netLinuxDhcp.sinGuLink;

public class DhcpServer(IPAddress listeningAddress, IPAddress rangeStart, IPAddress rangeEnd) : PcapDhcpServer(listeningAddress, SubnetMask)
{
    public event Action<PhysicalAddress> DiscoverReceived = delegate { };

    public event Action Disconnected = delegate { };

    public override void Start()
    {
        Console.WriteLine("Starting server...");
        base.Start();
        Console.WriteLine("Started.");
    }

    public override void Stop()
    {
        Console.WriteLine("Stopping server...");
        base.Stop();
        Console.WriteLine("Stopped.");
    }

    public PhysicalAddress? GetMacAddress(IPAddress ip)
    {
        lock (_syncRoot)
        {
            if (_clientMap.TryGetValue(ip, out var mac))
                return mac;
        }

        return null;
    }

    #region Private

    private static readonly IPAddress SubnetMask = IPAddress.Parse("255.255.0.0");

    private readonly Lock _syncRoot = new();

    private readonly IpAddressMap _clientMap = new(rangeStart, rangeEnd);

    #endregion

    protected override DhcpDiscoverResult? OnDiscoverReceived(DhcpMessage message)
    {
        Console.WriteLine(message);

        IPAddress ip;
        var mac = message.ClientMacAddress;

        lock (_syncRoot)
        {
            if (!_clientMap.TryGetValue(mac, out ip))
            {
                try
                {
                    ip = _clientMap.GetNextAvailableIpAddress();
                }
                catch
                {
                    Console.WriteLine("No more IP addresses available.");
                    return null;
                }

                _clientMap[mac] = ip;
            }
        }

        DiscoverReceived.Invoke(mac);
        return DhcpDiscoverResult.CreateOffer(message, ip, uint.MaxValue);
    }

    protected override DhcpRequestResult OnRequestReceived(DhcpMessage message)
    {
        Console.WriteLine(message);

        var ip = message.Options.RequestedIpAddress;
        var mac = message.ClientMacAddress;

        if (ip == null)
            return DhcpRequestResult.CreateNoAcknowledgement(message, "No requested IP address provided");

        lock (_syncRoot)
        {
            if (!_clientMap.Contains(mac, ip))
                return DhcpRequestResult.CreateNoAcknowledgement(message, "No matching offer found.");
        }

        return DhcpRequestResult.CreateAcknowledgement(message, ip, uint.MaxValue);
    }

    protected override void OnReleaseReceived(DhcpMessage message) => Console.WriteLine(message);

    protected override void OnDeclineReceived(DhcpMessage message)
    {
        Console.WriteLine(message);

        var ip = message.Options.RequestedIpAddress;
        var mac = message.ClientMacAddress;

        if (ip == null)
            return;
        Console.WriteLine("Purge requested for client record: {0} / {1}.", mac, ip);

        lock (_syncRoot)
        {
            if (_clientMap.Remove(mac, ip))
                Console.WriteLine("Purged client record: {0} / {1}.", mac, ip);
        }
    }

    protected override void OnInformReceived(DhcpMessage message) => Console.WriteLine(message);

    protected override void OnResponseSent(DhcpMessage message) => Console.WriteLine(message);

    protected override void OnMessageError(Exception ex)
    {
        Console.WriteLine("Bad message received.");
        Console.WriteLine(ex.Message);

        if (ex.InnerException != null)
            Console.WriteLine(ex.InnerException.Message);
    }

    protected override void OnSocketError(SocketException ex)
    {
        Console.WriteLine("Socket error.");
        Console.WriteLine(ex.Message);

        if (ex.InnerException != null)
            Console.WriteLine(ex.InnerException.Message);
        Disconnected.Invoke();
    }
}