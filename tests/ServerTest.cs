using System;
using System.Net;
using PadRelay;

internal static class ServerTest
{
    public static int Main(string[] args)
    {
        if (args.Length != 3 || args[0] != "--test-server") return 2;
        // Offline tests must never expose the echo server on a real network.
        var lan = new LanOption {
            Address = IPAddress.Parse("192.168.1.100"),
            Mask = IPAddress.Parse("255.255.255.0"),
            Name = "Test"
        };
        using (var relay = new Relay(lan, Int32.Parse(args[2]), "127.0.0.1", Int32.Parse(args[1]), "", true))
        {
            Console.WriteLine("READY " + IPAddress.Loopback + ":" + relay.Port);
            Console.ReadLine();
        }
        return 0;
    }
}
