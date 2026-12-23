using System.Net;
using JustGitNet.Accounts;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace JustGitNet.Tests;

public class ClientIpTests
{
    private static string? Of(string connection, string? cloudflare = null, params string[] trusted)
    {
        var options = Options.Create(new AppOptions { TrustedProxyNetworks = trusted });
        var context = new DefaultHttpContext
        {
            RequestServices = new ServiceCollection().AddSingleton(new TrustedNetworks(options)).BuildServiceProvider(),
        };
        context.Connection.RemoteIpAddress = IPAddress.Parse(connection);
        if (cloudflare is not null)
        {
            context.Request.Headers["CF-Connecting-IP"] = cloudflare;
        }

        return ClientIp.Of(context)?.ToString();
    }

    [Fact]
    public void Direct_connection_uses_its_own_address() => Assert.Equal("203.0.113.5", Of("203.0.113.5"));

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("10.89.0.4")]
    [InlineData("172.18.0.2")]
    [InlineData("192.168.1.10")]
    [InlineData("::1")]
    [InlineData("fd00::5")]
    [InlineData("::ffff:10.89.0.4")]
    public void Private_networks_may_name_the_visitor(string proxy) =>
        Assert.Equal("203.0.113.5", Of(proxy, "203.0.113.5"));

    [Fact]
    public void Visitors_cannot_name_themselves() => Assert.Equal("198.51.100.9", Of("198.51.100.9", "203.0.113.5"));

    [Fact]
    public void Configured_networks_replace_the_defaults()
    {
        Assert.Equal("203.0.113.5", Of("198.51.100.9", "203.0.113.5", "198.51.100.0/24"));
        Assert.Equal("10.89.0.4", Of("10.89.0.4", "203.0.113.5", "198.51.100.0/24"));
    }

    [Fact]
    public void Unreadable_header_is_ignored() => Assert.Equal("10.89.0.4", Of("10.89.0.4", "not-an-address"));

    [Fact]
    public void Ipv6_visitors_are_grouped_by_network()
    {
        Assert.Equal("2001:db8:1:2::", Of("2001:db8:1:2:aaaa::1"));
        Assert.Equal(Of("2001:db8:1:2:aaaa::1"), Of("2001:db8:1:2:bbbb::2"));
        Assert.NotEqual(Of("2001:db8:1:2::1"), Of("2001:db8:1:3::1"));
    }

    [Fact]
    public void Mapped_ipv4_is_plain_ipv4() => Assert.Equal("203.0.113.5", Of("::ffff:203.0.113.5"));
}
