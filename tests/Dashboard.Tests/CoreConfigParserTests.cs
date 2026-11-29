using Dashboard.Core;
using Xunit;

namespace Dashboard.Tests;

public sealed class CoreConfigParserTests
{
    [Theory]
    [InlineData("127.0.0.1:9090", "http://127.0.0.1:9090")]
    [InlineData("0.0.0.0:9090", "http://127.0.0.1:9090")]
    [InlineData(":9090", "http://127.0.0.1:9090")]
    [InlineData("*:9090", "http://127.0.0.1:9090")]
    [InlineData("[::]:9090", "http://[::1]:9090")]
    [InlineData("[::1]:9090", "http://[::1]:9090")]
    [InlineData("http://127.0.0.1:9090/", "http://127.0.0.1:9090")]
    [InlineData("https://localhost:9443/api", "https://localhost:9443")]
    public void NormalizeControllerAddressAcceptsStandardFormats(string input, string expected)
    {
        Assert.Equal(expected, CoreConfigParser.NormalizeControllerAddress(input));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("127.0.0.1")]
    [InlineData("127.0.0.1:99999")]
    [InlineData("127.0.0.1:0")]
    [InlineData("127.0.0.1:abc")]
    public void NormalizeControllerAddressRejectsInvalidValues(string input)
    {
        Assert.Equal("", CoreConfigParser.NormalizeControllerAddress(input));
    }

    [Fact]
    public void ParseMihomoYamlExtractsControllerAndSecretIgnoringCommentsAndIndentedKeys()
    {
        var yaml = """
            # top comment
            port: 7890
            nested:
              external-controller: 10.0.0.1:1111
              secret: wrong-nested
            external-controller: '0.0.0.0:9097' # inline comment
            secret: "my-secret-123" # inline comment
            """;

        var result = CoreConfigParser.ParseMihomoYaml(yaml);

        Assert.Null(result.ErrorCode);
        Assert.Equal("http://127.0.0.1:9097", result.ApiUrl);
        Assert.Equal("my-secret-123", result.Secret);
        Assert.False(result.TunEnabled);
    }

    [Fact]
    public void ParseMihomoYamlDetectsTunEnableBlockAndInlineForms()
    {
        var blockEnabled = CoreConfigParser.ParseMihomoYaml("""
            external-controller: 127.0.0.1:9090
            tun:
              # comment inside tun block
              enable: true # inline comment
              stack: mixed
            dns:
              enable: false
            """);
        Assert.Null(blockEnabled.ErrorCode);
        Assert.True(blockEnabled.TunEnabled);

        var blockDisabled = CoreConfigParser.ParseMihomoYaml("""
            external-controller: 127.0.0.1:9090
            tun:
              enable: false
            dns:
              enable: true
            """);
        Assert.Null(blockDisabled.ErrorCode);
        Assert.False(blockDisabled.TunEnabled);

        var inlineEnabled = CoreConfigParser.ParseMihomoYaml("""
            external-controller: 127.0.0.1:9090
            tun: { enable: true, stack: system }
            """);
        Assert.Null(inlineEnabled.ErrorCode);
        Assert.True(inlineEnabled.TunEnabled);
    }

    [Fact]
    public void ParseMihomoYamlHandlesUnquotedSecretWithInlineComment()
    {
        var yaml = """
            external-controller: 127.0.0.1:9090
            secret: plain#notcomment # real comment
            """;

        var result = CoreConfigParser.ParseMihomoYaml(yaml);

        Assert.Null(result.ErrorCode);
        Assert.Equal("http://127.0.0.1:9090", result.ApiUrl);
        Assert.Equal("plain#notcomment", result.Secret);
    }

    [Fact]
    public void ParseMihomoYamlReportsMissingController()
    {
        var result = CoreConfigParser.ParseMihomoYaml("mixed-port: 7890\n");

        Assert.Equal("controller_missing", result.ErrorCode);
        Assert.Equal("", result.ApiUrl);
    }

    [Fact]
    public void ParseSingBoxJsonExtractsClashApiAndTunEnabled()
    {
        var json = """
            {
              // comments and trailing commas allowed
              "inbounds": [
                { "type": "mixed", "listen": "127.0.0.1", "listen_port": 7890 },
                { "type": "tun", "tag": "tun-in" },
              ],
              "experimental": {
                "clash_api": {
                  "external_controller": "127.0.0.1:9095",
                  "secret": "sb-secret",
                }
              }
            }
            """;

        var result = CoreConfigParser.ParseSingBoxJson(json);

        Assert.Null(result.ErrorCode);
        Assert.Equal("http://127.0.0.1:9095", result.ApiUrl);
        Assert.Equal("sb-secret", result.Secret);
        Assert.True(result.TunEnabled);
    }

    [Fact]
    public void ParseSingBoxJsonDetectsDisabledTunInbound()
    {
        var json = """
            {
              "inbounds": [
                { "type": "tun", "disabled": true },
                { "type": "mixed" }
              ],
              "experimental": {
                "clash_api": {
                  "external_controller": ":9091"
                }
              }
            }
            """;

        var result = CoreConfigParser.ParseSingBoxJson(json);

        Assert.Null(result.ErrorCode);
        Assert.Equal("http://127.0.0.1:9091", result.ApiUrl);
        Assert.Equal("", result.Secret);
        Assert.False(result.TunEnabled);
    }

    [Fact]
    public void ParseSingBoxJsonReportsInvalidJson()
    {
        var result = CoreConfigParser.ParseSingBoxJson("{ broken json");

        Assert.Equal("config_invalid", result.ErrorCode);
        Assert.Null(result.TunEnabled);
    }
}
