using System.Net;
using System.Net.NetworkInformation;

namespace netLinuxDhcp.sinGuLink;

public class IpAddressMap
{
    public IpAddressMap(IPAddress startIp, IPAddress endIp)
    {
        _startIp = startIp;
        _endIp = endIp;

        _current = ToUint(_startIp);
    }

    public IPAddress this[PhysicalAddress mac]
    {
        set
        {
            if (_macToIp.TryGetValue(mac, out var oldIp))
                _ipToMac.Remove(oldIp);

            _macToIp[mac] = value;
            _ipToMac[value] = mac;
        }
    }

    public bool TryGetValue(PhysicalAddress mac, out IPAddress ip) => _macToIp.TryGetValue(mac, out ip!);

    public bool TryGetValue(IPAddress ip, out PhysicalAddress mac) => _ipToMac.TryGetValue(ip, out mac!);

    public bool Contains(PhysicalAddress mac, IPAddress ip) => _macToIp.TryGetValue(mac, out var mappedIp) && mappedIp.Equals(ip);

    public bool Remove(PhysicalAddress mac, IPAddress ip)
    {
        if (!_macToIp.TryGetValue(mac, out var mappedIp))
            return false;

        if (!mappedIp.Equals(ip))
            return false;

        _macToIp.Remove(mac);
        _ipToMac.Remove(ip);
        return true;
    }

    public IPAddress GetNextAvailableIpAddress()
    {
        var end = ToUint(_endIp);
        for (var i = 0u; i <= end - ToUint(_startIp); i++)
        {
            var candidate = FromUint(_current);

            _current++;

            if (_current > end)
                _current = ToUint(_startIp);

            if (!_ipToMac.ContainsKey(candidate))
                return candidate;
        }

        throw new InvalidOperationException("No available IP addresses.");
    }

    #region Private

    private readonly Dictionary<PhysicalAddress, IPAddress> _macToIp = new();
    private readonly Dictionary<IPAddress, PhysicalAddress> _ipToMac = new();

    private readonly IPAddress _startIp;
    private readonly IPAddress _endIp;

    private uint _current;

    private static uint ToUint(IPAddress ip)
    {
        var bytes = ip.GetAddressBytes();
        if (BitConverter.IsLittleEndian)
            Array.Reverse(bytes);

        return BitConverter.ToUInt32(bytes, 0);
    }

    private static IPAddress FromUint(uint value)
    {
        var bytes = BitConverter.GetBytes(value);
        if (BitConverter.IsLittleEndian)
            Array.Reverse(bytes);

        return new IPAddress(bytes);
    }

    #endregion
}