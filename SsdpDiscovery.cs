using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Xml.Linq;

namespace DenonTray;

// Finds Denon/Marantz receivers via SSDP (UPnP discovery): multicast an
// M-SEARCH, collect LOCATION headers from responses, fetch each device
// description XML and filter on manufacturer.
//
// Two empirically-required details (tested against an AVR-X4800H):
// - The search must go out from every local interface; a socket bound to
//   0.0.0.0 multicasts via the default route, which on a multi-homed PC
//   (VPN/Hyper-V/WSL adapters) is often not the LAN.
// - The receiver ignores targeted ST searches but answers "ssdp:all", so we
//   sweep broadly and let the description fetch filter by manufacturer.
static class SsdpDiscovery
{
    // Udn is the device's stable UPnP uuid — it survives DHCP address changes.
    public sealed record Receiver(string Name, string Host, string Udn)
    {
        public override string ToString() => $"{Name} — {Host}";
    }

    public static async Task<List<Receiver>> FindAsync(TimeSpan listenTime)
    {
        var locals = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up &&
                        n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork)
            .Select(a => a.Address)
            .Distinct()
            .ToList();
        if (locals.Count == 0) locals.Add(IPAddress.Any);

        var perInterface = await Task.WhenAll(locals.Select(a => SearchFromAsync(a, listenTime)));
        var locations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var set in perInterface) locations.UnionWith(set);

        // A receiver answers with several locations (one per service/port);
        // fetch them all in parallel, then dedupe by host.
        return await FilterReceiversAsync(locations);
    }

    static async Task<HashSet<string>> SearchFromAsync(IPAddress local, TimeSpan listenTime)
    {
        var locations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var udp = new UdpClient(new IPEndPoint(local, 0));
            var multicast = new IPEndPoint(IPAddress.Parse("239.255.255.250"), 1900);
            byte[] msg = Encoding.ASCII.GetBytes(
                "M-SEARCH * HTTP/1.1\r\n" +
                "HOST: 239.255.255.250:1900\r\n" +
                "MAN: \"ssdp:discover\"\r\n" +
                "MX: 3\r\n" +
                "ST: ssdp:all\r\n\r\n");
            // UDP is lossy; send the search twice
            await udp.SendAsync(msg, msg.Length, multicast);
            await udp.SendAsync(msg, msg.Length, multicast);

            var deadline = DateTime.UtcNow + listenTime;
            while (DateTime.UtcNow < deadline)
            {
                var receive = udp.ReceiveAsync();
                var done = await Task.WhenAny(receive, Task.Delay(deadline - DateTime.UtcNow));
                if (done != receive) break;
                string response = Encoding.ASCII.GetString((await receive).Buffer);
                foreach (string line in response.Split("\r\n"))
                {
                    if (line.StartsWith("LOCATION:", StringComparison.OrdinalIgnoreCase))
                        locations.Add(line["LOCATION:".Length..].Trim());
                }
            }
        }
        catch
        {
            // interface without multicast (e.g. some VPN adapters) — skip it
        }
        return locations;
    }

    static async Task<List<Receiver>> FilterReceiversAsync(HashSet<string> locations)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
        var fetched = await Task.WhenAll(locations.Select(loc => DescribeAsync(http, loc)));

        var byHost = new Dictionary<string, Receiver>();
        foreach (var r in fetched)
            if (r is not null && !byHost.ContainsKey(r.Host))
                byHost[r.Host] = r;
        return [.. byHost.Values];
    }

    static async Task<Receiver?> DescribeAsync(HttpClient http, string location)
    {
        try
        {
            var uri = new Uri(location);
            var doc = XDocument.Parse(await http.GetStringAsync(uri));
            XNamespace ns = "urn:schemas-upnp-org:device-1-0";
            var device = doc.Root?.Element(ns + "device");
            string manufacturer = device?.Element(ns + "manufacturer")?.Value ?? "";
            if (!manufacturer.Contains("Denon", StringComparison.OrdinalIgnoreCase) &&
                !manufacturer.Contains("Marantz", StringComparison.OrdinalIgnoreCase))
                return null;

            string friendly = device?.Element(ns + "friendlyName")?.Value?.Trim() ?? "";
            string model = device?.Element(ns + "modelName")?.Value?.Trim() ?? "";
            string name = (friendly, model) switch
            {
                ("", "") => "Receiver",
                ("", _) => model,
                (_, "") => friendly,
                _ when friendly.Contains(model, StringComparison.OrdinalIgnoreCase) => friendly,
                _ => $"{friendly} ({model})",
            };
            string udn = device?.Element(ns + "UDN")?.Value?.Trim() ?? "";
            return new Receiver(name, uri.Host, udn);
        }
        catch
        {
            return null; // unreachable or non-UPnP responder
        }
    }
}
