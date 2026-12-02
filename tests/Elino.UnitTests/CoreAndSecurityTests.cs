using System.Text.Json;
using Elino.Application.Services;
using Elino.Application.Validation;
using Elino.Cores.Abstractions;
using Elino.Cores.SingBox;
using Elino.Cores.Xray;
using Elino.Domain.Entities;
using Elino.Domain.Enums;
using Elino.Infrastructure.Security;

namespace Elino.UnitTests;

public sealed class CoreAndSecurityTests
{
    [Fact]
    public void CoreCompatibility_ValidatesMatrixStrictlyWithoutSilentIgnoring()
    {
        var xray = new XrayCoreAdapter(_ => "xray.exe");
        var singBox = new SingBoxCoreAdapter(_ => "sing-box.exe");

        var hy2 = new ServerProfile { Name = "HY2", Protocol = ProtocolType.Hysteria2, Address = "a.com", Port = 443, Password = "p" };
        Assert.False(xray.ValidateCompatibility(hy2, ConnectionMode.SystemProxy, new DnsSettings()).IsSupported);
        Assert.True(singBox.ValidateCompatibility(hy2, ConnectionMode.Tun, new DnsSettings()).IsSupported);

        var xhttp = new ServerProfile { Name = "XHTTP", Protocol = ProtocolType.Vless, Address = "a.com", Port = 443, Uuid = Guid.NewGuid().ToString(), Transport = TransportType.XHttp };
        Assert.True(xray.ValidateCompatibility(xhttp, ConnectionMode.SystemProxy, new DnsSettings()).IsSupported);
        Assert.False(singBox.ValidateCompatibility(xhttp, ConnectionMode.SystemProxy, new DnsSettings()).IsSupported);
    }

    [Fact]
    public void SingBoxAdapter_GeneratesValid114ConfigWithTunAndProcessSplitTunnel()
    {
        var singBox = new SingBoxCoreAdapter(_ => "sing-box.exe");
        var server = new ServerProfile
        {
            Name = "DE",
            Protocol = ProtocolType.Vless,
            Address = "de.example.com",
            Port = 443,
            Uuid = Guid.NewGuid().ToString(),
            Security = SecurityType.Reality,
            Sni = "www.microsoft.com",
            RealityPublicKey = "pbk123",
            RealityShortId = "abcd"
        };
        var rules = new List<RoutingRule>
        {
            new() { Name = "Bypass Steam", Enabled = true, Action = RoutingAction.Direct, ProcessNames = ["steam.exe"] }
        };
        var dns = new DnsSettings { Mode = DnsMode.DoH, DohUrl = "https://1.1.1.1/dns-query" };

        var json = singBox.GenerateConfigJson(server, new AppSettings(), dns, rules, RoutingMode.RuleBased, ConnectionMode.Tun, "secret123");
        using var doc = JsonDocument.Parse(json);
        Assert.Equal("tun", doc.RootElement.GetProperty("inbounds")[0].GetProperty("type").GetString());
        Assert.Equal("https", doc.RootElement.GetProperty("dns").GetProperty("servers")[1].GetProperty("type").GetString());
        Assert.Contains("steam.exe", json);
    }

    [Fact]
    public void XrayAdapter_GeneratesValidConfigWithStatsAndXhttp()
    {
        var xray = new XrayCoreAdapter(_ => "xray.exe");
        var server = new ServerProfile
        {
            Name = "XHTTP-Node",
            Protocol = ProtocolType.Vless,
            Address = "x.example.com",
            Port = 443,
            Uuid = Guid.NewGuid().ToString(),
            Transport = TransportType.XHttp,
            Security = SecurityType.Tls,
            Path = "/split"
        };

        var json = xray.GenerateConfigJson(server, new AppSettings(), new DnsSettings(), [], RoutingMode.RuleBased, ConnectionMode.SystemProxy);
        using var doc = JsonDocument.Parse(json);
        Assert.Equal("StatsService", doc.RootElement.GetProperty("api").GetProperty("services")[0].GetString());
        Assert.Equal("xhttp", doc.RootElement.GetProperty("outbounds")[0].GetProperty("streamSettings").GetProperty("network").GetString());
    }

    [Fact]
    public void LogRedactor_StripsSecretsFromLogs()
    {
        var redactor = new LogRedactor();
        const string input = "Connecting vless://11111111-2222-3333-4444-555555555555@host:443?pbk=SECRET_PBK Authorization: Bearer mySecretJwt123 https://sub.com/api?token=abc999";
        var clean = redactor.Redact(input);

        Assert.DoesNotContain("11111111-2222-3333-4444-555555555555", clean);
        Assert.DoesNotContain("SECRET_PBK", clean);
        Assert.DoesNotContain("mySecretJwt123", clean);
        Assert.DoesNotContain("abc999", clean);
    }

    [Fact]
    public void SmartServerSelector_NeverSwitchesAwayFromHealthyConnection()
    {
        var settings = new AppSettings { AutoFailoverEnabled = true, FailoverThresholdFailures = 3 };
        Assert.False(SmartServerSelector.ShouldFailover(currentConnectionHealthy: true, consecutiveFailures: 5, settings));
        Assert.False(SmartServerSelector.ShouldFailover(currentConnectionHealthy: false, consecutiveFailures: 2, settings));
        Assert.True(SmartServerSelector.ShouldFailover(currentConnectionHealthy: false, consecutiveFailures: 3, settings));
    }

    [Fact]
    public void ThemeAndSettingsValidators_DetectConflictsAndInvalidInputs()
    {
        var badTheme = new ThemeDefinition { MainBackground = "not-a-hex", WindowOpacity = 0.1 };
        Assert.NotEmpty(ThemeValidator.Validate(badTheme));

        var badSettings = new AppSettings { SocksPort = 10808, HttpPort = 10808 };
        Assert.Contains(ServerProfileValidator.ValidateSettings(badSettings), e => e.Contains("Port conflict"));
    }

    [Fact]
    public void ServerUriParserAndXrayAdapter_MapTlsCertPinningParameters()
    {
        var parser = new ServerUriParser();
        const string uri = "vless://11111111-2222-3333-4444-555555555555@cdn.example.com:443?type=xhttp&security=tls&sni=cdn.example.com&pcs=0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef&vcn=example.com#PinnedNode";
        var parsed = parser.ParseUri(uri);

        Assert.True(parsed.Success);
        Assert.NotNull(parsed.Value);
        Assert.Empty(parsed.Value!.UnsupportedParameters);
        Assert.Equal("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef", parsed.Value.PinnedCertSha256);
        Assert.Equal("example.com", parsed.Value.VerifyPeerCertByName);

        var xray = new XrayCoreAdapter(_ => "xray.exe");
        var json = xray.GenerateConfigJson(parsed.Value, new AppSettings(), new DnsSettings(), [], RoutingMode.RuleBased, ConnectionMode.SystemProxy);
        using var doc = JsonDocument.Parse(json);
        var tlsSettings = doc.RootElement.GetProperty("outbounds")[0].GetProperty("streamSettings").GetProperty("tlsSettings");
        Assert.Equal("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef", tlsSettings.GetProperty("pinnedPeerCertSha256").GetString());
        Assert.Equal("example.com", tlsSettings.GetProperty("verifyPeerCertByName").GetString());
    }
}
