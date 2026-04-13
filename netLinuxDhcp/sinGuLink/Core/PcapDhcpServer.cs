using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using PacketDotNet;
using SharpPcap;
using SharpPcap.LibPcap;

namespace netLinuxDhcp.sinGuLink.Core;

public abstract class PcapDhcpServer
{
    private const int ListeningPort = 67;
    private const int ReplyPort = 68;

    /// <summary>
    ///     Gets a value indicating whether the DHCP server is currently running.
    /// </summary>
    public bool IsRunning => _device != null;

    /// <summary>
    ///     Gets a value indicating whether the server can be started, i.e. if the listening interface is currently up.
    /// </summary>
    public bool CanStart => NetworkInterface.GetAllNetworkInterfaces()
        .Any(n => n.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
                  n.Supports(NetworkInterfaceComponent.IPv4) &&
                  n.OperationalStatus == OperationalStatus.Up &&
                  n.GetIPProperties().UnicastAddresses.Any(a => _localAddress.Equals(a.Address) && _subnetMask.Equals(a.IPv4Mask)));

    /// <summary>
    ///     Starts the DHCP server.
    /// </summary>
    public virtual void Start()
    {
        lock (_controlSync)
        {
            if (IsRunning)
                return;

            var devices = CaptureDeviceList.Instance;
            if (devices.Count == 0)
                throw new Exception("No capture devices found");

            _device = devices
                .OfType<LibPcapLiveDevice>()
                .First(device => device.Addresses.Any(address => address.Addr is { ipAddress: not null } && address.Addr.ipAddress.Equals(_localAddress)));

            _device.OnPacketArrival += OnPacketReceive;
            _device.Open(DeviceModes.Promiscuous);
            _device.Filter = "udp and (port 67 or 68)";
            _device.StartCapture();
        }
    }

    /// <summary>
    ///     Stops the DHCP server.
    /// </summary>
    public virtual void Stop()
    {
        lock (_controlSync)
        {
            _device?.StopCapture();
            _device?.Close();

            _device = null;
        }
    }

    #region Private

    private readonly IPAddress _localAddress;
    private readonly IPAddress _subnetMask;

    private readonly Lock _controlSync = new();

    private LibPcapLiveDevice? _device;

    private void OnPacketReceive(object _, PacketCapture capture)
    {
        UdpPacket udpPacket;

        try
        {
            var rawCapture = capture.GetPacket();
            udpPacket = Packet.ParsePacket(rawCapture.LinkLayerType, rawCapture.Data).Extract<UdpPacket>();
            if (udpPacket == null || (udpPacket.SourcePort != ReplyPort && udpPacket.DestinationPort != ListeningPort))
                return;
        }
        catch
        {
            return;
        }

        DhcpMessage message;

        try
        {
            message = new DhcpMessage(udpPacket.PayloadPacket.Bytes);
        }
        catch (Exception ex)
        {
            OnMessageError(ex);
            return;
        }

        if (!message.RelayAgentIPAddress.Equals(IPAddress.Any))
        {
            OnMessageError(new DhcpMessageException("Relayed DHCP messages are not supported.", message));
            return;
        }

        if (message.OpCode != DhcpOpcode.BootRequest)
        {
            OnMessageError(new DhcpMessageException("Invalid op code.", message));
            return;
        }

        switch (message.Options.MessageType)
        {
            case DhcpMessageType.Discover:
                var discoverResult = OnDiscoverReceived(message);
                if (discoverResult != null)
                    SendResponse(discoverResult.CreateMessage());
                break;
            case DhcpMessageType.Request:
                if (message.Options.ServerIdentifier?.Equals(_localAddress) == false)
                    return;
                var requestResult = OnRequestReceived(message);
                if (requestResult != null)
                    SendResponse(requestResult.CreateMessage());
                break;
            case DhcpMessageType.Release:
                OnReleaseReceived(message);
                break;
            case DhcpMessageType.Decline:
                OnDeclineReceived(message);
                break;
            default:
                OnMessageError(new DhcpMessageException("Invalid DhcpMessageType received.", message));
                break;
        }
    }

    private void SendResponse(DhcpMessage message)
    {
        if (message.Options.MessageType is DhcpMessageType.Offer or DhcpMessageType.Acknowledge)
            message.Options.SetValue(DhcpOption.SubnetMask, _subnetMask);
        else if (message.Options.MessageType != DhcpMessageType.NoAcknowledge)
            throw new DhcpMessageException($"Cannot send '{message.Options.MessageType}' messages from a server.", message);

        message.Options.SetValue(DhcpOption.ServerIdentifier, _localAddress);

        if (message.Options.MessageType is DhcpMessageType.Offer or DhcpMessageType.Acknowledge)
        {
            message.NextServerIPAddress = _localAddress;

            message.Options.SetValue(DhcpOption.Router, _localAddress);
            message.Options.SetValue(DhcpOption.DomainNameServer, _localAddress);

            message.Options.SetValue(DhcpOption.BroadcastAddress, GetBroadcastAddress(_localAddress, _subnetMask));

            message.Options.SetValue(DhcpOption.IPAddressLeaseTime, (uint)TimeSpan.FromMinutes(15).TotalSeconds);
            message.Options.SetValue(DhcpOption.RenewalTimeValue_T1, (uint)TimeSpan.FromMinutes(15).TotalSeconds);
            message.Options.SetValue(DhcpOption.RebindingTimeValue_T2, (uint)TimeSpan.FromMinutes(15).TotalSeconds);
        }

        try
        {
            var ethernetPacket = new EthernetPacket(_device!.MacAddress, message.Flags == 0x8000 ? PhysicalAddress.Parse("ff:ff:ff:ff:ff:ff") : message.ClientMacAddress, EthernetType.IPv4);
            var ipv4Packet = new IPv4Packet(_localAddress, message.ClientIPAddress.Equals(IPAddress.Any) ? IPAddress.Broadcast : message.ClientIPAddress);
            var udpPacket = new UdpPacket(ListeningPort, ReplyPort);

            ethernetPacket.PayloadPacket = ipv4Packet;
            ipv4Packet.PayloadPacket = udpPacket;
            udpPacket.PayloadData = message.GetBytes();

            ethernetPacket.UpdateCalculatedValues();
            ipv4Packet.UpdateCalculatedValues();
            udpPacket.UpdateCalculatedValues();

            udpPacket.UpdateUdpChecksum();
            ipv4Packet.UpdateIPChecksum();

            _device.SendPacket(ethernetPacket);

            OnResponseSent(message);
        }
        catch (SocketException ex)
        {
            OnSocketError(ex);
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private static IPAddress GetBroadcastAddress(IPAddress address, IPAddress mask) =>
        new(BitConverter.GetBytes(BitConverter.ToUInt32(address.GetAddressBytes(), 0) | ~BitConverter.ToUInt32(mask.GetAddressBytes(), 0)));

    #endregion

    protected PcapDhcpServer(IPAddress listeningAddress, IPAddress subnetMask)
    {
        if (listeningAddress.AddressFamily != AddressFamily.InterNetwork)
            throw new ArgumentException("Only IPv4 addresses are supported.", nameof(listeningAddress));

        if (subnetMask.AddressFamily != AddressFamily.InterNetwork)
            throw new ArgumentException("Only IPv4 subnet masks are supported.", nameof(subnetMask));

        _localAddress = listeningAddress;
        _subnetMask = subnetMask;
    }

    /// <summary>
    ///     This method is called when a discover message is received.
    /// </summary>
    /// <param name="message">The discover message received.</param>
    /// <returns>An offer message to respond with, otherwise null for no response.</returns>
    protected abstract DhcpDiscoverResult? OnDiscoverReceived(DhcpMessage message);

    /// <summary>
    ///     This method is called when a request message is received.
    /// </summary>
    /// <param name="message">The request message received.</param>
    /// <returns>The acknowledgment or no-acknowledge message to respond with, otherwise null for no response.</returns>
    protected abstract DhcpRequestResult? OnRequestReceived(DhcpMessage message);

    /// <summary>
    ///     This method is called when a decline message is received.
    /// </summary>
    /// <param name="message">The decline message received.</param>
    protected abstract void OnDeclineReceived(DhcpMessage message);

    /// <summary>
    ///     This method is called when a release message is received.
    /// </summary>
    /// <param name="message">The release message received.</param>
    protected abstract void OnReleaseReceived(DhcpMessage message);

    /// <summary>
    ///     This method is called when an inform message is received.
    /// </summary>
    /// <param name="message">The inform message received.</param>
    protected abstract void OnInformReceived(DhcpMessage message);

    /// <summary>
    ///     This method is called anytime a response has been successfully sent.
    /// </summary>
    /// <param name="message">The response sent.</param>
    protected abstract void OnResponseSent(DhcpMessage message);

    /// <summary>
    ///     This method is called anytime a socket error occurs during communication. Socket errors cause the DHCP server to be stopped.
    /// </summary>
    /// <param name="ex">The SocketException that caused the error to occur.</param>
    protected abstract void OnSocketError(SocketException ex);

    /// <summary>
    ///     This method is called anytime a message is received that contains errors.
    /// </summary>
    /// <param name="ex">The exception that occured during received message parsing.</param>
    protected abstract void OnMessageError(Exception ex);
}