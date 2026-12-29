using System;
using System.Collections.Generic;
using System.Net;
using LanRelay;

// stdin drives an in-process relay. The listener and its upstream are loopback only.
internal static class ServerTest
{
    static AccessPolicy Policy(string mode)
    {
        switch (mode)
        {
            case "limited":
                return AccessPolicy.Create(AccessMode.Custom, "example.test, 192.0.2.12");
            case "custom":
                return AccessPolicy.Create(AccessMode.Custom, "example.test, 192.0.2.12, github.com");
            case "other":
                return AccessPolicy.Create(AccessMode.Custom, "other.test");
            case "all":
                return AccessPolicy.Create(AccessMode.All, "");
            case "inherit":
                return null;
            default:
                throw new ArgumentException("Unknown test rule");
        }
    }

    static void Control(Relay relay, string command)
    {
        var rows = new List<string>();
        switch (command)
        {
            case "peer":
                Console.WriteLine("PEER " + (relay.Peer ?? ""));
                return;
            case "stats":
                Console.WriteLine("STATS {0} {1} {2}", relay.Active, relay.Bytes, relay.Uploaded);
                return;
            case "devices":
                foreach (var item in relay.Devices())
                    rows.Add(String.Join(",", item.IP, item.Active, item.Downloaded, item.Uploaded, item.LastSeen.Ticks));
                Console.WriteLine("DEVICES " + String.Join(";", rows));
                return;
            case "events":
                foreach (var entry in relay.Events())
                    rows.Add(String.Join(",", entry.Time.Ticks, entry.IP, entry.Protocol, entry.Result, entry.Host, entry.Port));
                Console.WriteLine("EVENTS " + String.Join(";", rows));
                return;
            case "clear":
                relay.ClearEvents();
                break;
            default:
                if (command.StartsWith("device ", StringComparison.Ordinal))
                {
                    string[] args = command.Split(' ');
                    relay.SetDevice(args[1], args[2] == "block", Policy(args[3]));
                }
                else relay.SetPolicy(Policy(command));
                break;
        }
        Console.WriteLine("OK " + command);
    }

    public static int Main(string[] args)
    {
        if (args.Length < 3 || args.Length > 7 || args[0] != "--test-server") return 2;
        var parsed = AccessPolicy.Create(AccessMode.Custom,
            "https://Example.test/a;private.test?q=x,other.test\n*.example.test,192.0.2.12");
        if (parsed.Count != 2 || parsed.RulesText != "example.test" + Environment.NewLine + "192.0.2.12")
            throw new Exception("Pasted URL must contribute only its host");

        var lan = new LanOption {
            Address = IPAddress.Parse("192.168.1.100"),
            Mask = IPAddress.Parse("255.255.255.0"),
            Name = "Test"
        };
        int upstreamPort = Int32.Parse(args[1]);
        string pin = args.Length > 3 ? args[3] : "";
        bool multi = args.Length > 4 && args[4] == "multi";
        bool auth = args.Length > 5 && args[5] == "auth";
        bool preload = args.Length > 6 && args[6] == "preload";
        var policies = preload ? new Dictionary<string, AccessPolicy> {
            { "127.0.0.2", Policy("limited") }, { "127.0.0.3", Policy("all") }
        } : null;
        bool useGost = Environment.GetEnvironmentVariable("LANRELAY_TEST_GOST") == "1";
        using (var gost = useGost ? GostCore.Start("127.0.0.1", upstreamPort) : null)
        using (var relay = new Relay(lan, Int32.Parse(args[2]), "127.0.0.1",
            gost == null ? upstreamPort : gost.Port, pin, true, null, multi,
            auth ? "test-client" : "", auth ? "fixture-only" : "",
            policies, preload ? new[] { "127.0.0.3" } : null))
        {
            Console.WriteLine("READY " + IPAddress.Loopback + ":" + relay.Port);
            string command;
            while (!String.IsNullOrEmpty(command = Console.ReadLine()))
                Control(relay, command);
        }
        return 0;
    }
}
