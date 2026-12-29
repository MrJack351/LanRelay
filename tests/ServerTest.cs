using System;
using System.Net;
using LanRelay;

internal static class ServerTest
{
    public static int Main(string[] args)
    {
        if ((args.Length != 3 && args.Length != 4) || args[0] != "--test-server") return 2;
        var parsed = AccessPolicy.Create(AccessMode.Custom,
            "https://Example.test/a;private.test?q=x,other.test\n*.example.test,192.0.2.12");
        if (parsed.Count != 2 || parsed.RulesText != "example.test" + Environment.NewLine + "192.0.2.12")
            throw new Exception("Pasted URL must contribute only its host");
        // Offline tests must never expose the echo server on a real network.
        var lan = new LanOption {
            Address = IPAddress.Parse("192.168.1.100"),
            Mask = IPAddress.Parse("255.255.255.0"),
            Name = "Test"
        };
        string pin = args.Length == 4 ? args[3] : "";
        using (var relay = new Relay(lan, Int32.Parse(args[2]), "127.0.0.1", Int32.Parse(args[1]), pin, true))
        {
            Console.WriteLine("READY " + IPAddress.Loopback + ":" + relay.Port);
            string command;
            while (!String.IsNullOrEmpty(command = Console.ReadLine()))
            {
                switch (command)
                {
                    case "limited":
                        relay.SetPolicy(AccessPolicy.Create(AccessMode.Custom, "example.test, 192.0.2.12"));
                        break;
                    case "custom":
                        relay.SetPolicy(AccessPolicy.Create(AccessMode.Custom, "example.test, 192.0.2.12, github.com"));
                        break;
                    case "all":
                        relay.SetPolicy(AccessPolicy.Create(AccessMode.All, ""));
                        break;
                    case "peer":
                        Console.WriteLine("PEER " + (relay.Peer ?? ""));
                        continue;
                    default:
                        return 2;
                }
                Console.WriteLine("OK " + command);
            }
        }
        return 0;
    }
}
