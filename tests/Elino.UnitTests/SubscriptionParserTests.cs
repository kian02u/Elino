using System.Text;
using Elino.Application.Services;
using Elino.Domain.Enums;

namespace Elino.UnitTests;

public sealed class SubscriptionParserTests
{
    private readonly SubscriptionParser _parser = new(new ServerUriParser());

    [Fact]
    public void ParsePayload_Base64UriList_ExtractsAllServers()
    {
        var raw = string.Join("\n",
            "vless://11111111-2222-3333-4444-555555555555@one.example.com:443?security=tls&sni=one.example.com#One",
            "trojan://pass@two.example.com:443?sni=two.example.com#Two");
        var b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(raw)).TrimEnd('='); // test unpadded base64

        var res = _parser.ParsePayload(b64);
        Assert.True(res.Success);
        Assert.Equal(2, res.Value!.Count);
        Assert.Equal("One", res.Value[0].Name);
        Assert.Equal("Two", res.Value[1].Name);
    }

    [Fact]
    public void ParsePayload_ClashYaml_ExtractsSupportedAndWarnsUnsupported()
    {
        const string yaml = """
            proxies:
              - name: Clash-VLESS
                type: vless
                server: de.example.com
                port: 443
                uuid: 11111111-2222-3333-4444-555555555555
                tls: true
                network: ws
                ws-opts:
                  path: /ws
                  headers:
                    Host: de.example.com
              - name: Clash-HY2
                type: hysteria2
                server: fi.example.com
                port: 443
                password: hy2password
                sni: fi.example.com
              - name: UnsupportedNode
                type: snell
                server: x.example.com
                port: 1234
            """;

        var res = _parser.ParsePayload(yaml, "yaml");
        Assert.True(res.Success);
        Assert.Equal(2, res.Value!.Count);
        Assert.Equal(ProtocolType.Vless, res.Value[0].Protocol);
        Assert.Equal(ProtocolType.Hysteria2, res.Value[1].Protocol);
        Assert.Contains(res.Warnings, w => w.Contains("snell", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ParsePayload_SingBoxJsonOutbounds_ExtractsNodes()
    {
        const string json = """
            {
              "outbounds": [
                { "type": "direct", "tag": "direct" },
                { "type": "trojan", "tag": "SG-Trojan", "server": "sg.example.com", "server_port": 443, "password": "pw", "tls": { "enabled": true, "server_name": "sg.example.com" } }
              ]
            }
            """;

        var res = _parser.ParsePayload(json);
        Assert.True(res.Success);
        Assert.Single(res.Value!);
        Assert.Equal("SG-Trojan", res.Value![0].Name);
    }
}
