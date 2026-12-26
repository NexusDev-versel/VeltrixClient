using System.Text.Json;
using System.Text.Json.Serialization;

namespace VeltrixClient;

internal static class XrayConfig
{
    internal const string TunAddress = "172.30.251.1";

    internal static string Create(VlessServer server, int port, bool tun, string[]? directDomains = null,
        string[]? directIps = null, bool hasIpv6 = true, int? probePort = null)
    {
        var options = new Dictionary<string, object> { ["network"] = server.Network, ["security"] = server.Security };
        if (server.Security == "reality")
            options["realitySettings"] = new
            {
                serverName = server.Get("sni"),
                fingerprint = server.Get("fp", "chrome"),
                password = server.Get("pbk"),
                shortId = server.Get("sid"),
                spiderX = server.Get("spx", "/")
            };
        if (server.Security == "tls")
            options["tlsSettings"] = new
            {
                serverName = server.Get("sni", server.Host),
                fingerprint = server.Get("fp", "chrome"),
                alpn = server.Get("alpn") is { Length: > 0 } alpn ? alpn.Split(',', StringSplitOptions.TrimEntries) : null
            };
        if (server.Network == "xhttp")
            options["xhttpSettings"] = new
            {
                host = server.Get("host", server.Host),
                path = server.Get("path", "/"),
                mode = server.Get("mode", "auto"),
                extra = ReadExtra(server.Get("extra"))
            };

        var sniffing = new { enabled = true, destOverride = new[] { "http", "tls", "quic" }, routeOnly = true };
        var inbounds = new List<object>
        {
            new { tag = tun || probePort == port ? "probe" : "local", listen = "127.0.0.1", port, protocol = "http", settings = new { }, sniffing }
        };
        if (probePort.HasValue && probePort != port)
            inbounds.Add(new { tag = "probe", listen = "127.0.0.1", port = probePort.Value, protocol = "http", settings = new { } });
        if (tun)
            inbounds.Add(new
            {
                tag = "tun", protocol = "tun", sniffing,
                settings = new
                {
                    name = "Veltrix", mtu = 1500,
                    gateway = new[] { TunAddress + "/30", "fd7d:346c:a927::1/126" },
                    // This address is on-link only on the tunnel. It cannot collide with a DNS
                    // server configured on the physical adapter (Windows also queries that one).
                    dns = new[] { "172.30.251.2" },
                    autoSystemRoutingTable = new[] { "0.0.0.0/0", "::/0" },
                    autoOutboundsInterface = "auto",
                    autoSystemWfpBlockLeak = new[] { "dns", "misconfigtun" }
                }
            });
        var vpn = new
        {
            tag = "proxy", protocol = "vless",
            settings = new
            {
                address = server.Host, port = server.Port,
                id = server.Id, encryption = "none",
                flow = tun && server.Get("flow") == "xtls-rprx-vision" ? "xtls-rprx-vision-udp443" : server.Get("flow")
            },
            streamSettings = options
        };
        List<object> outbounds = [vpn, new { tag = "direct", protocol = "freedom" }];
        List<object> rules = [
            new { type = "field", inboundTag = new[] { "resolver", "probe" }, outboundTag = "proxy" }
        ];
        if (tun)
        {
            // DNS from Windows must work even when the relay drops UDP. Never re-route
            // the DoH resolver itself into this DNS handler or into a user bypass rule.
            outbounds.Add(new
            {
                tag = "dns-internal", protocol = "dns",
                settings = new
                {
                    rules = hasIpv6 ? null : new[] { new { action = "return", qType = 28, rCode = 0 } }
                }
            });
            rules.Add(new { type = "field", inboundTag = new[] { "tun" }, port = "53",
                network = "tcp,udp", outboundTag = "dns-internal" });
        }
        string[] domains = ["domain:ru", "domain:su", "domain:xn--p1ai", "geosite:category-ru",
            .. (directDomains ?? []).Select(domain => "domain:" + domain)];
        string[] ips = ["geoip:private", "geoip:ru", .. directIps ?? []];
        rules.Add(new { type = "field", domain = domains, outboundTag = "direct" });
        rules.Add(new { type = "field", ip = ips, outboundTag = "direct" });
        var config = new
        {
            log = new { loglevel = "warning" },
            inbounds,
            // Xray sends unmatched traffic through the first outbound, after IPIfNonMatch's second pass.
            outbounds,
            dns = new
            {
                servers = new[] { "https://1.1.1.1/dns-query", "https://8.8.8.8/dns-query" },
                queryStrategy = tun && !hasIpv6 ? "UseIPv4" : "UseIP",
                tag = "resolver"
            },
            routing = new
            {
                domainStrategy = "IPIfNonMatch",
                rules
            }
        };
        return JsonSerializer.Serialize(config, new JsonSerializerOptions { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull });
    }

    // Only transport fields from an XHTTP share link may enter the elevated process.
    private static Dictionary<string, JsonElement>? ReadExtra(string raw)
    {
        if (string.IsNullOrEmpty(raw)) return null;
        var extra = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(raw) ?? throw new FormatException();
        foreach (var (key, value) in extra)
        {
            if (value.ValueKind is JsonValueKind.Object or JsonValueKind.Array ||
                key is not ("scMaxBufferedPosts" or "scMaxEachPostBytes" or "seqKey" or "seqPlacement" or "serverMaxHeaderBytes" or
                    "sessionIDKey" or "sessionIDLength" or "sessionIDPlacement" or "sessionIDTable" or "uplinkDataKey" or
                    "uplinkDataPlacement" or "uplinkHTTPMethod" or "xPaddingBytes" or "xPaddingHeader" or "xPaddingKey" or
                    "xPaddingMethod" or "xPaddingObfsMode" or "xPaddingPlacement" or "noGRPCHeader" or "noSSEHeader"))
                throw new FormatException();
        }
        return extra;
    }
}
