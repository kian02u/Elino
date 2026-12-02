using System.Text;
using Elino.Application.Services;
using Elino.Domain.Enums;

namespace Elino.UnitTests;

public sealed class ServerUriParserTests
{
    private readonly ServerUriParser _parser = new();

    [Fact]
    public void ParseUri_VlessRealityVision_ParsesAllFieldsAndPreservesUnsupported()
    {
        const string uri = "vless://11111111-2222-3333-4444-555555555555@de.example.com:443?type=tcp&security=reality&sni=www.microsoft.com&fp=chrome&pbk=PubKey123&sid=abcd12&flow=xtls-rprx-vision&customUnknown=42#Frankfurt%2001";
        var res = _parser.ParseUri(uri);

        Assert.True(res.Success);
        Assert.NotNull(res.Value);
        Assert.Equal(ProtocolType.Vless, res.Value!.Protocol);
        Assert.Equal("de.example.com", res.Value.Address);
        Assert.Equal(443, res.Value.Port);
        Assert.Equal("11111111-2222-3333-4444-555555555555", res.Value.Uuid);
        Assert.Equal(SecurityType.Reality, res.Value.Security);
        Assert.Equal("www.microsoft.com", res.Value.Sni);
        Assert.Equal("PubKey123", res.Value.RealityPublicKey);
        Assert.Equal("abcd12", res.Value.RealityShortId);
        Assert.Equal("xtls-rprx-vision", res.Value.Flow);
        Assert.Equal("Frankfurt 01", res.Value.Name);
        Assert.Contains("customUnknown", res.Value.UnsupportedParameters);
    }

    [Fact]
    public void ParseUri_VmessBase64_ParsesAndRoundTrips()
    {
        const string json = """{"v":"2","ps":"Tokyo WS","add":"jp.example.com","port":"443","id":"aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee","aid":"0","net":"ws","type":"none","host":"cdn.jp.example.com","path":"/ws","tls":"tls","sni":"cdn.jp.example.com"}""";
        var uri = "vmess://" + Convert.ToBase64String(Encoding.UTF8.GetBytes(json));

        var res = _parser.ParseUri(uri);
        Assert.True(res.Success);
        Assert.Equal(ProtocolType.Vmess, res.Value!.Protocol);
        Assert.Equal(TransportType.WebSocket, res.Value.Transport);
        Assert.Equal(SecurityType.Tls, res.Value.Security);
        Assert.Equal("/ws", res.Value.Path);

        var reEncoded = _parser.ToShareUri(res.Value);
        var reparsed = _parser.ParseUri(reEncoded);
        Assert.True(reparsed.Success);
        Assert.Equal("Tokyo WS", reparsed.Value!.Name);
    }

    [Fact]
    public void ParseUri_Hysteria2TuicShadowsocksWireGuard_AllParseCleanly()
    {
        var hy2 = _parser.ParseUri("hy2://secretPass@hy.example.com:8443?sni=hy.example.com&obfs=salamander&obfs-password=obfsKey&upmbps=50&downmbps=200#HY2");
        Assert.True(hy2.Success);
        Assert.Equal(ProtocolType.Hysteria2, hy2.Value!.Protocol);
        Assert.Equal("salamander", hy2.Value.ObfsType);
        Assert.Equal(200, hy2.Value.DownMbps);

        var tuic = _parser.ParseUri("tuic://11111111-2222-3333-4444-555555555555:tuicPass@tuic.example.com:443?congestion_control=bbr&udp_relay_mode=quic&alpn=h3#TUIC");
        Assert.True(tuic.Success);
        Assert.Equal(ProtocolType.Tuic, tuic.Value!.Protocol);
        Assert.Equal("bbr", tuic.Value.CongestionControl);

        var cred = Convert.ToBase64String("aes-256-gcm:ssPass123"u8);
        var ss = _parser.ParseUri($"ss://{cred}@ss.example.com:8388#SS-Node");
        Assert.True(ss.Success);
        Assert.Equal(ProtocolType.Shadowsocks, ss.Value!.Protocol);
        Assert.Equal("aes-256-gcm", ss.Value.Method);

        var wg = _parser.ParseUri("wireguard://privKeyBase64@wg.example.com:51820?publickey=peerPubKeyBase64&address=172.16.0.2/32&mtu=1280&reserved=1,2,3#WG");
        Assert.True(wg.Success);
        Assert.Equal(ProtocolType.WireGuard, wg.Value!.Protocol);
        Assert.Equal(1280, wg.Value.WireGuardMtu);
        Assert.Equal(new byte[] { 1, 2, 3 }, wg.Value.WireGuardReserved);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-a-uri")]
    [InlineData("exec://rm -rf /")]
    [InlineData("vless://missing-at-host.com:443")]
    [InlineData("vless://11111111-2222-3333-4444-555555555555@evil\nhost:443")]
    public void ParseUri_InvalidOrMaliciousInput_FailsWithError(string badUri)
    {
        var res = _parser.ParseUri(badUri);
        Assert.False(res.Success);
        Assert.NotEmpty(res.Errors);
    }

    [Fact]
    public void DuplicateDetection_EndpointKeyMatchesIdenticalNodes()
    {
        var a = _parser.ParseUri("trojan://pass123@nl.example.com:443?sni=nl.example.com#NodeA").Value!;
        var b = _parser.ParseUri("trojan://pass123@nl.example.com:443?sni=nl.example.com#NodeB").Value!;
        Assert.Equal(a.GetEndpointKey(), b.GetEndpointKey());
    }
}
