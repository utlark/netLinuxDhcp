// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using netLinuxDhcp.nanoFramework.Enums;
using netLinuxDhcp.nanoFramework.Options;
using System.Collections;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using PacketDotNet;
using SharpPcap;
using SharpPcap.LibPcap;

namespace netLinuxDhcp.nanoFramework
{
    /// <summary>
    /// A DHCP Server class.
    /// </summary>
    public class PcapDhcpServer : IDisposable
    {
        // Constants
        private const int DhcpPort = 67;
        private const int DhcpClientPort = 68;

        //private static Socket _dhcplistener;
        //private static Socket _sender;
        
        private LibPcapLiveDevice? _device;

        private readonly OptionCollection _options = new();

        private ArrayList _dhcpIpList;
        private ArrayList _dhcpHardwareAddressList;
        private ArrayList _dhcpLastRequest;
        private bool _islistening;
        private IPAddress _ipAddress;
        private IPAddress _mask;
        private Timer _timer;
        private ushort _timeToLeave;

        /// <summary>
        /// Gets or sets the captive portal URL. If null or empty, this will be ignored.
        /// </summary>
        public string CaptivePortalUrl
        {
            get => _options.GetOrDefault(DhcpOptionCode.CaptivePortal, string.Empty);

            set
            {
                if (string.IsNullOrEmpty(value))
                {
                    _options.Remove(DhcpOptionCode.CaptivePortal);
                }
                else
                {
                    _options.Add(new StringOption(DhcpOptionCode.CaptivePortal, value!));
                }
            }
        }

        /// <summary>
        /// Gets or sets the DNS server to be used by clients. If set to <see cref="IPAddress.Any"/>, this will be ignored.
        /// </summary>
        public IPAddress DnsServer
        {
            get
            {
                var dnsServer = _options.GetOrDefault(DhcpOptionCode.DomainNameServer, IPAddress.Any);
                return !IPAddress.Any.Equals(dnsServer) ? dnsServer : null;
            }

            set
            {
                if (value is null || IPAddress.Any.Equals(value))
                {
                    _options.Remove(DhcpOptionCode.DomainNameServer);
                }
                else
                {
                    _options.Add(new IPAddressOption(DhcpOptionCode.DomainNameServer, value));
                }
            }
        }

        /// <summary>
        /// Gets or sets the gateway to be used by clients. If set to <see cref="IPAddress.Any"/>, this will be ignored.
        /// </summary>
        public IPAddress Gateway
        {
            get
            {
                var gateway = _options.GetOrDefault(DhcpOptionCode.Router, IPAddress.Any);
                return !IPAddress.Any.Equals(gateway) ? gateway : null;
            }

            set
            {
                if (value is null || IPAddress.Any.Equals(value))
                {
                    _options.Remove(DhcpOptionCode.Router);
                }
                else
                {
                    _options.Add(new IPAddressOption(DhcpOptionCode.Router, value));
                }
            }
        }

        /// <summary>
        /// Starts the DHCP Server to start listning.
        /// </summary>
        /// <returns>Returns false in case of error.</returns>
        /// <param name="address">The server IP address.</param>
        /// <param name="mask">The mask used for distributing the IP addess.</param>
        /// <param name="timeToLeave">Default time to leave for bail expiration.</param>
        /// <exception cref="SocketException">Socket exception occurred.</exception>
        /// <exception cref="Exception">An exception occured while setting up the DHCP listner or sender.</exception>
        public bool Start(IPAddress address, IPAddress mask, ushort timeToLeave = 1200)
        {
            if (_device == null)
            {
                try
                {
                    var devices = CaptureDeviceList.Instance;
                    if (devices.Count == 0)
                        throw new Exception("No capture devices found");

                    _device = devices
                        .OfType<LibPcapLiveDevice>()
                        .First(device => device.Addresses.Any(pcapAddress => pcapAddress.Addr is { ipAddress: not null } && pcapAddress.Addr.ipAddress.Equals(address)));

                    _device.OnPacketArrival += RunServer;
                    _device.Open(DeviceModes.Promiscuous);
                    _device.Filter = "udp and (port 67 or 68)";
                    _device.StartCapture();

                    _ipAddress = address;
                    _mask = mask;

                    // make a dynamic ip pool
                    _dhcpIpList = new ArrayList();
                    _dhcpIpList.Add(_ipAddress);
                    _dhcpHardwareAddressList = new ArrayList();
                    _dhcpHardwareAddressList.Add("ESP32");
                    _dhcpLastRequest = new ArrayList();

                    // This one never ever expires
                    _dhcpLastRequest.Add(DateTime.MaxValue);
                    _timeToLeave = timeToLeave;
                    _timer = new Timer(CheckAndCleanList, null, timeToLeave * 1000, timeToLeave * 1000);

                    return true;
                }
                catch (SocketException ex)
                {
                    Console.WriteLine($"DHCP: ** Socket exception occurred: {ex.Message} error code {ex.ErrorCode}!**");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"DHCP: ** Exception occurred: {ex.Message}!**");
                }

                return false;
            }

            // It's already started
            return true;
        }

        private readonly object _dhcpListLock = new object();

        private void CheckAndCleanList(object state)
        {
            lock (_dhcpListLock)
            {
                // Remove items in reverse order to maintain correct indices
                for (int i = _dhcpLastRequest.Count - 1; i >= 0; i--)
                {
                    if ((DateTime)_dhcpLastRequest[i] < DateTime.UtcNow.AddSeconds(-_timeToLeave))
                    {
                        _dhcpIpList.RemoveAt(i);
                        _dhcpHardwareAddressList.RemoveAt(i);
                        _dhcpLastRequest.RemoveAt(i);

                        Console.WriteLine($"Removing expired lease for IP {(IPAddress)_dhcpIpList[i]}");
                    }
                }
            }
        }

        /// <summary>
        /// Stops the listening.
        /// </summary>
        public void Stop()
        {
            _device?.StopCapture();
            _device?.Close();

            _device = null;
            Console.WriteLine($"DHCP: stoped");
        }

        private void RunServer(object _, PacketCapture capture)
        {
            _islistening = true;

            try
            {
                EthernetPacket ethernetPacket;
                UdpPacket udpPacket;

                try
                {
                    var rawCapture = capture.GetPacket();
                    var packet = Packet.ParsePacket(rawCapture.LinkLayerType, rawCapture.Data);

                    ethernetPacket = packet.Extract<EthernetPacket>();
                    if (ethernetPacket is not { Type: EthernetType.IPv4 })
                        return;

                    udpPacket = packet.Extract<UdpPacket>();
                    if (udpPacket == null || (udpPacket.SourcePort != DhcpClientPort && udpPacket.DestinationPort != DhcpPort))
                        return;
                }
                catch
                {
                    return;
                }

                // only parse the message in case we have bytes
                if (udpPacket.PayloadPacket.Bytes.Length > 0)
                {
                    DhcpMessage dhcpReq = MessageBuilder.Parse(udpPacket.PayloadPacket.Bytes);

                    // debug information
                    Console.WriteLine(dhcpReq.ToString());

                    // we only respond to requests
                    if (dhcpReq.OperationCode != DhcpOperation.BootRequest)
                    {
                        return;
                    }

                    switch (dhcpReq.DhcpMessageType)
                    {
                        case DhcpMessageType.Discover:

                            if (!dhcpReq.GatewayIPAddress.Equals(IPAddress.Any))
                            {
                                // We only respond to requests on our subnet
                                return;
                            }

                            if (_dhcpIpList.Count > 254)
                            {
                                // No more available IP Address
                                break;
                            }

                            byte[] yourIp;

                            // Do we have an option asking for a specific IP address?
                            var reqIp = dhcpReq.RequestedIpAddress;
                            if (reqIp != new IPAddress(0))
                            {
                                // We do have a request for an IP, maybe it was connected before
                                if (_dhcpIpList.Contains(reqIp))
                                {
                                    yourIp = reqIp.GetAddressBytes();
                                }
                                else
                                {
                                    yourIp = GetFirstAvailableIp();
                                }
                            }
                            else
                            {
                                yourIp = GetFirstAvailableIp();
                            }

                            dhcpReq.SecondsElapsed = _timeToLeave;

                            // ------------------------------------------------------------------------------------------------------------------------------------------------------------------------
                            var offer = MessageBuilder.CreateOffer(dhcpReq, _ipAddress, new IPAddress(yourIp), _mask, _options);
                            
                            var offerEthernetPacket = new EthernetPacket(_device!.MacAddress, ethernetPacket.SourceHardwareAddress, EthernetType.IPv4);
                            var offerPv4Packet = new IPv4Packet(_ipAddress, offer.ClientIPAddress.Equals(IPAddress.Any) ? IPAddress.Broadcast : offer.ClientIPAddress);
                            var offerUdpPacket = new UdpPacket(DhcpPort, DhcpClientPort);
                            
                            offerEthernetPacket.PayloadPacket = offerPv4Packet;
                            offerPv4Packet.PayloadPacket = offerUdpPacket;
                            offerUdpPacket.PayloadData = offer.GetBytes();
                            
                            offerEthernetPacket.UpdateCalculatedValues();
                            offerPv4Packet.UpdateCalculatedValues();
                            offerUdpPacket.UpdateCalculatedValues();
                            
                            offerUdpPacket.UpdateUdpChecksum();
                            offerPv4Packet.UpdateIPChecksum();

                            _device.SendPacket(offerEthernetPacket);
                            // ------------------------------------------------------------------------------------------------------------------------------------------------------------------------

                            break;

                        case DhcpMessageType.Request:

                            var serverIdentifier = dhcpReq.ServerIdentifier;

                            if (serverIdentifier.Equals(IPAddress.Any))
                            {
                                if (dhcpReq.ClientIPAddress.Equals(IPAddress.Any))
                                {
                                    Console.WriteLine("Received REQUEST without ciaddr, client is INIT-REBOOT");

                                    if (!_dhcpIpList.Contains(dhcpReq.RequestedIpAddress))
                                    {
                                        _dhcpIpList.Add(dhcpReq.RequestedIpAddress);
                                        _dhcpHardwareAddressList.Add(dhcpReq.ClientHardwareAddressAsString);
                                        _dhcpLastRequest.Add(DateTime.UtcNow);
                                    }
                                    
                                    // ------------------------------------------------------------------------------------------------------------------------------------------------------------------------
                                    var ack = MessageBuilder.CreateAck(dhcpReq, _ipAddress, dhcpReq.RequestedIpAddress, _mask, _options);
                                    
                                    var ackEthernetPacket = new EthernetPacket(_device!.MacAddress, ethernetPacket.SourceHardwareAddress, EthernetType.IPv4);
                                    var ackPv4Packet = new IPv4Packet(_ipAddress, ack.ClientIPAddress.Equals(IPAddress.Any) ? IPAddress.Broadcast : ack.ClientIPAddress);
                                    var ackUdpPacket = new UdpPacket(DhcpPort, DhcpClientPort);
                                    
                                    ackEthernetPacket.PayloadPacket = ackPv4Packet;
                                    ackPv4Packet.PayloadPacket = ackUdpPacket;
                                    ackUdpPacket.PayloadData = ack.GetBytes();
                                    
                                    ackEthernetPacket.UpdateCalculatedValues();
                                    ackPv4Packet.UpdateCalculatedValues();
                                    ackUdpPacket.UpdateCalculatedValues();
                                    
                                    ackUdpPacket.UpdateUdpChecksum();
                                    ackPv4Packet.UpdateIPChecksum();

                                    _device.SendPacket(ackEthernetPacket);
                                    // ------------------------------------------------------------------------------------------------------------------------------------------------------------------------
                                }
                                else
                                {
                                    Console.WriteLine($"Received REQUEST with ciaddr, client is RENEWING or REBINDING");

                                    // Find the requested address in the list
                                    lock (_dhcpListLock)
                                    {
                                        // Find the requested address in the list
                                        int inc = -1;
                                        for (int i = 0; i < _dhcpIpList.Count; i++)
                                        {
                                            if (((IPAddress)_dhcpIpList[i]).ToString() == dhcpReq.RequestedIpAddress.ToString())
                                            {
                                                inc = i;
                                                break;
                                            }
                                        }

                                        // Verify we found the IP and the hardware address matches
                                        if (inc >= 0 && inc < _dhcpHardwareAddressList.Count)
                                        {
                                            if ((string)_dhcpHardwareAddressList[inc] == dhcpReq.ClientHardwareAddressAsString)
                                            {
                                                _dhcpLastRequest[inc] = DateTime.UtcNow;

                                                // ------------------------------------------------------------------------------------------------------------------------------------------------------------------------
                                                var ack = MessageBuilder.CreateAck(dhcpReq, _ipAddress, dhcpReq.RequestedIpAddress, _mask, _options);
                                                
                                                var ackEthernetPacket = new EthernetPacket(_device!.MacAddress, ethernetPacket.SourceHardwareAddress, EthernetType.IPv4);
                                                var ackPv4Packet = new IPv4Packet(_ipAddress, ack.ClientIPAddress.Equals(IPAddress.Any) ? IPAddress.Broadcast : ack.ClientIPAddress);
                                                var ackUdpPacket = new UdpPacket(DhcpPort, DhcpClientPort);
                                    
                                                ackEthernetPacket.PayloadPacket = ackPv4Packet;
                                                ackPv4Packet.PayloadPacket = ackUdpPacket;
                                                ackUdpPacket.PayloadData = ack.GetBytes();
                                    
                                                ackEthernetPacket.UpdateCalculatedValues();
                                                ackPv4Packet.UpdateCalculatedValues();
                                                ackUdpPacket.UpdateCalculatedValues();
                                    
                                                ackUdpPacket.UpdateUdpChecksum();
                                                ackPv4Packet.UpdateIPChecksum();

                                                _device.SendPacket(ackEthernetPacket);
                                                // ------------------------------------------------------------------------------------------------------------------------------------------------------------------------
                                            }
                                            else
                                            {
                                                // Hardware address mismatch - send NAK
                                                // ------------------------------------------------------------------------------------------------------------------------------------------------------------------------
                                                var nak = MessageBuilder.CreateNak(dhcpReq, _ipAddress);
                                                
                                                var nakEthernetPacket = new EthernetPacket(_device!.MacAddress, ethernetPacket.SourceHardwareAddress, EthernetType.IPv4);
                                                var nakPv4Packet = new IPv4Packet(_ipAddress, nak.ClientIPAddress.Equals(IPAddress.Any) ? IPAddress.Broadcast : nak.ClientIPAddress);
                                                var nakUdpPacket = new UdpPacket(DhcpPort, DhcpClientPort);
                                                
                                                nakEthernetPacket.PayloadPacket = nakPv4Packet;
                                                nakPv4Packet.PayloadPacket = nakUdpPacket;
                                                nakUdpPacket.PayloadData = nak.GetBytes();
                                                
                                                nakEthernetPacket.UpdateCalculatedValues();
                                                nakPv4Packet.UpdateCalculatedValues();
                                                nakUdpPacket.UpdateCalculatedValues();
                                                
                                                nakUdpPacket.UpdateUdpChecksum();
                                                nakPv4Packet.UpdateIPChecksum();

                                                _device.SendPacket(nakEthernetPacket);
                                                // ------------------------------------------------------------------------------------------------------------------------------------------------------------------------
                                            }
                                        }
                                        else
                                        {
                                            // IP not found in our list - send NAK
                                            Console.WriteLine($"Received RENEW/REBIND for unknown IP {dhcpReq.RequestedIpAddress}");
                                            
                                            // ------------------------------------------------------------------------------------------------------------------------------------------------------------------------
                                            var nak = MessageBuilder.CreateNak(dhcpReq, _ipAddress);
                            
                                            var nakEthernetPacket = new EthernetPacket(_device!.MacAddress, ethernetPacket.SourceHardwareAddress, EthernetType.IPv4);
                                            var nakPv4Packet = new IPv4Packet(_ipAddress, nak.ClientIPAddress.Equals(IPAddress.Any) ? IPAddress.Broadcast : nak.ClientIPAddress);
                                            var nakUdpPacket = new UdpPacket(DhcpPort, DhcpClientPort);
                                                
                                            nakEthernetPacket.PayloadPacket = nakPv4Packet;
                                            nakPv4Packet.PayloadPacket = nakUdpPacket;
                                            nakUdpPacket.PayloadData = nak.GetBytes();
                                                
                                            nakEthernetPacket.UpdateCalculatedValues();
                                            nakPv4Packet.UpdateCalculatedValues();
                                            nakUdpPacket.UpdateCalculatedValues();
                                                
                                            nakUdpPacket.UpdateUdpChecksum();
                                            nakPv4Packet.UpdateIPChecksum();

                                            _device.SendPacket(nakEthernetPacket);
                                            // ------------------------------------------------------------------------------------------------------------------------------------------------------------------------
                                        }
                                    }

                                    break;
                                }

                            }
                            else if (serverIdentifier.Equals(_ipAddress))
                            {
                                Console.WriteLine("Received REQUEST with server identifier, client is SELECTING");
                                
                                // ------------------------------------------------------------------------------------------------------------------------------------------------------------------------
                                var ack = MessageBuilder.CreateAck(dhcpReq, _ipAddress, dhcpReq.RequestedIpAddress, _mask, _options);
                            
                                var ackEthernetPacket = new EthernetPacket(_device!.MacAddress, ethernetPacket.SourceHardwareAddress, EthernetType.IPv4);
                                var ackPv4Packet = new IPv4Packet(_ipAddress, ack.ClientIPAddress.Equals(IPAddress.Any) ? IPAddress.Broadcast : ack.ClientIPAddress);
                                var ackUdpPacket = new UdpPacket(DhcpPort, DhcpClientPort);
                                    
                                ackEthernetPacket.PayloadPacket = ackPv4Packet;
                                ackPv4Packet.PayloadPacket = ackUdpPacket;
                                ackUdpPacket.PayloadData = ack.GetBytes();
                                    
                                ackEthernetPacket.UpdateCalculatedValues();
                                ackPv4Packet.UpdateCalculatedValues();
                                ackUdpPacket.UpdateCalculatedValues();
                                    
                                ackUdpPacket.UpdateUdpChecksum();
                                ackPv4Packet.UpdateIPChecksum();

                                _device.SendPacket(ackEthernetPacket);
                                // ------------------------------------------------------------------------------------------------------------------------------------------------------------------------
                            }

                            break;

                        default:
                            Console.WriteLine($"DHCP: not handled ({dhcpReq.DhcpMessageType}), lenght is: {udpPacket.PayloadPacket.Bytes.Length}, from host: {dhcpReq.HostName}");
                            break;
                    }
                }
                else
                {
                    // free cpu time if no bytes in socket
                    Thread.Sleep(200);
                }
            }
            catch
            {
                //// Just pass this, we want to make sure that this loop always works properly.
            }
        }

        private byte[] GetFirstAvailableIp()
        {
            // increment dynamic ip
            byte[] yourIp = ((IPAddress)_dhcpIpList[0]).GetAddressBytes();

            foreach (IPAddress ip in _dhcpIpList)
            {
                yourIp[3]++;
                if (ip.GetAddressBytes()[3] == yourIp[3])
                {
                    yourIp[3]++;
                }

                if (yourIp[3] == 255)
                {
                    yourIp[3] = 1;
                }
            }

            return yourIp;
        }

        /// <inheritdoc/>
        public void Dispose()
        {
            Stop();
        }
    }
}
