using System.Net;
using JustGitNet.Accounts;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace JustGitNet.Tests;

public class ClientIpTests
{
    private static string? Of(string connection, string? cloudflare = null, params string[] trusted)
    {
        var options = Options.Create(new AppOptions { TrustedProxyNetworks = trusted });
        var context = new DefaultHttpContext
        {
            RequestServices = new ServiceCollection().AddSingleton(new TrustedNetworks(options, NullLogger<TrustedNetworks>.Instance)).BuildServiceProvider(),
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
    [InlineData("::1")]
    [InlineData("::ffff:127.0.0.1")]
    public void This_machine_may_name_the_visitor(string proxy) =>
        Assert.Equal("203.0.113.5", Of(proxy, "203.0.113.5"));

    [Theory]
    [InlineData("10.89.0.4")]
    [InlineData("172.18.0.2")]
    [InlineData("192.168.7.10")]
    [InlineData("fd00:0:0:0::")]
    public void Neighbours_in_a_private_network_may_not_unless_told_so(string neighbour)
    {
        Assert.Equal(neighbour.Replace("fd00:0:0:0::", "fd00::"), Of(neighbour, "203.0.113.5"));
        Assert.Equal("203.0.113.5", Of(neighbour, "203.0.113.5", "10.89.0.0/24", "172.18.0.0/16", "192.168.7.10/32", "fd00::/64"));
    }

    [Fact]
    public void Unknown_proxy_is_told_to_the_log_once()
    {
        var log = new Lines();
        var networks = new TrustedNetworks(Options.Create(new AppOptions()), log);
        void Come(string connection, string? header)
        {
            var context = new DefaultHttpContext();
            context.Connection.RemoteIpAddress = IPAddress.Parse(connection);
            if (header is not null)
            {
                context.Request.Headers[header] = "203.0.113.5";
            }

            networks.Notice(context);
        }

        Come("10.89.0.4", null);
        Come("127.0.0.1", "X-Forwarded-For");
        Assert.Empty(log);
        Come("::ffff:10.89.0.4", "X-Forwarded-For");
        Come("10.89.0.4", "CF-Connecting-IP");
        Assert.Contains("10.89.0.4 sends", Assert.Single(log));

        // Whoever comes from many addresses cannot fill the log.
        for (var i = 0; i < 100; i++)
        {
            Come($"10.89.1.{i}", "X-Forwarded-For");
        }

        Assert.Equal(10, log.Count);
    }

    private sealed class Lines : List<string>, ILogger<TrustedNetworks>
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel level) => true;

        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? error, Func<TState, Exception?, string> format) => Add(format(state, error));
    }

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
