using System.Net;
using netLinuxDhcp.nanoFramework;
using netLinuxDhcp.sinGuLink;

namespace netLinuxDhcp;

public static class Program
{
    public static async Task Main(string[] args)
    {
        if (args.Length != 1)
        {
            Console.WriteLine("Usgae: LinuxDhcp --singlink / --nanoFramework");
            return;
        }

        switch (args[0])
        {
            case "--singlink":
            {
                var sinDhcpServer = new DhcpServer(IPAddress.Parse("30.0.0.64"), IPAddress.Parse("30.0.0.100"), IPAddress.Parse("30.0.0.150"));
                sinDhcpServer.Start();
                break;
            }
            case "--nanoFramework":
            {
                var nanoDhcpServer = new PcapDhcpServer();
                Console.WriteLine($"Start successful: {nanoDhcpServer.Start(IPAddress.Parse("30.0.0.64"), IPAddress.Parse("255.255.0.0"))}");
                break;
            }
        }

        while (true)
            await Task.Delay(1);
        // ReSharper disable once FunctionNeverReturns
    }
}