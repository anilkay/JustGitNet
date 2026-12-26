using System.Text;
using JustGitNet.Git;

namespace JustGitNet.Tests;

public class PushCommandsTests
{
    private static readonly string A = new('a', 40);
    private static readonly string B = new('b', 40);
    private static readonly string Zero = new('0', 40);

    private static string Packet(string line) => $"{Encoding.UTF8.GetByteCount(line) + 4:x4}{line}";

    private static Task<PushCommands> Read(string text) => Read(new MemoryStream(Encoding.UTF8.GetBytes(text)));

    private static Task<PushCommands> Read(Stream stream) => PushCommands.ReadAsync(stream, CancellationToken.None);

    [Fact]
    public async Task Reads_commands_and_stops_at_the_pack()
    {
        var list = Packet($"{A} {B} refs/heads/main\0 report-status side-band-64k agent=git/2") + Packet($"{B} {Zero} refs/heads/şifre\n") + "0000";
        var stream = new MemoryStream(Encoding.UTF8.GetBytes(list + "PACK"));

        var push = await Read(stream);

        Assert.Equal([new RefCommand(A, B, "refs/heads/main"), new RefCommand(B, Zero, "refs/heads/şifre")], push.Commands);
        Assert.Equal([false, true], push.Commands.Select(c => c.IsDelete));
        Assert.True(push.SideBand);
        Assert.Equal(list, Encoding.UTF8.GetString(push.Raw));
        Assert.Equal("PACK", new StreamReader(stream).ReadToEnd());
    }

    [Theory]
    [InlineData("report-status")]
    [InlineData("side-band-64kx")]
    public async Task Notices_when_there_is_no_side_band(string capabilities)
    {
        Assert.False((await Read(Packet($"{A} {B} refs/heads/main\0{capabilities}") + "0000")).SideBand);
    }

    [Theory]
    [InlineData("report-status atomic agent=git/2", true)]
    [InlineData("report-status agent=atomic", false)]
    public async Task Notices_an_atomic_push(string capabilities, bool expected) =>
        Assert.Equal(expected, (await Read(Packet($"{A} {B} refs/heads/main\0{capabilities}") + "0000")).Atomic);

    [Fact]
    public async Task Probe_has_no_commands()
    {
        var push = await Read("0000");
        Assert.Empty(push.Commands);
        Assert.Equal("0000"u8.ToArray(), push.Raw);
    }

    [Fact]
    public async Task Shallow_lines_are_kept_but_are_not_commands()
    {
        var list = Packet($"shallow {A}\n") + Packet($"{A} {B} refs/heads/main\0report-status") + "0000";
        var push = await Read(list);
        Assert.Single(push.Commands);
        Assert.Equal(list, Encoding.UTF8.GetString(push.Raw));
    }

    public static TheoryData<string> Malformed =>
    [
        "",
        "00",
        "zzzz",
        "+010",
        "0001",
        "0002",
        "0003",
        "0004",
        "ffff",
        Packet($"{A} {B} refs/heads/main"), // no flush at the end
        Packet($"{A} {B}") + "0000",
        Packet($"{A} refs/heads/main") + "0000",
        Packet($"{A} {B} ") + "0000",
        Packet($"{A}  {B} refs/heads/main") + "0000",
        Packet($"{A} {B[1..]}g refs/heads/main") + "0000",
        Packet($"{A} {B} refs/heads/ma\nin") + "0000",
        Packet($"{A} {B} refs/heads/main\n\0report-status") + "0000",
        Packet($"{A} {B} refs/heads/\u001b[31m") + "0000",
        Packet($"push-cert\0report-status") + "0000",

        // git stops reading at the second NUL.
        Packet($"{A} {B} refs/heads/main\0report-status\0 atomic") + "0000",
        Packet($"{A} {B} refs/heads/main\0report-status\tatomic") + "0000",
    ];

    [Theory, MemberData(nameof(Malformed))]
    public Task Refuses_malformed_input(string text) => Assert.ThrowsAsync<InvalidDataException>(() => Read(text));

    // The first two would take back a rule about what a push may not touch.
    [Theory]
    [InlineData("!refs/heads/main")]
    [InlineData("^refs/heads/main")]
    [InlineData("!^refs/heads/main")]
    [InlineData("HEAD")]
    [InlineData("REFS/heads/main")]
    [InlineData("refs/")]
    [InlineData("refs/heads/")]
    [InlineData("refs//heads/main")]
    [InlineData("refs/heads//main")]
    [InlineData("refs/heads/a..b")]
    [InlineData("refs/heads/../main")]
    [InlineData("refs/heads/.a")]
    [InlineData("refs/heads/a.")]
    [InlineData("refs/heads/a.lock")]
    [InlineData("refs/heads/a.lock/b")]
    [InlineData("refs/heads/a@{b")]
    [InlineData("refs/heads/a b")]
    [InlineData("refs/heads/a~b")]
    [InlineData("refs/heads/a^b")]
    [InlineData("refs/heads/a:b")]
    [InlineData("refs/heads/a?b")]
    [InlineData("refs/heads/a*b")]
    [InlineData("refs/heads/a[b")]
    [InlineData("refs/heads/a\\b")]
    public Task Refuses_names_that_git_has_no_ref_for(string name) =>
        Assert.ThrowsAsync<InvalidDataException>(() => Read(Packet($"{A} {B} refs/heads/dev\0report-status") + Packet($"{A} {B} {name}") + "0000"));

    [Theory]
    [InlineData("refs/heads/!acil")]
    [InlineData("refs/heads/a@b")]
    [InlineData("refs/heads/@")]
    [InlineData("refs/heads/a.b/c-d_e")]
    [InlineData("refs/heads/özellik/şifre")]
    [InlineData("refs/tags/v1.0")]
    [InlineData("refs/stash")]
    public async Task Takes_every_name_that_git_takes(string name) =>
        Assert.Equal(name, Assert.Single((await Read(Packet($"{A} {B} {name}\0report-status") + "0000")).Commands).RefName);

    [Fact]
    public Task Refuses_names_that_are_not_utf8()
    {
        byte[] line = [.. Encoding.ASCII.GetBytes($"0059{A} {B} refs/heads/"), 0xff, 0xfe, 0xfd, .. "0000"u8];
        line[2] = (byte)'6';
        line[3] = (byte)'4';
        Assert.Equal(0x64, line.Length - 4);
        return Assert.ThrowsAsync<InvalidDataException>(() => Read(new MemoryStream(line)));
    }

    [Fact]
    public Task Refuses_an_endless_list()
    {
        var line = Encoding.ASCII.GetBytes(Packet($"{A} {B} refs/heads/{new string('x', 900)}"));
        var list = new MemoryStream();
        while (list.Length <= 8 * 1024 * 1024)
        {
            list.Write(line);
        }

        list.Write("0000"u8);
        list.Position = 0;
        return Assert.ThrowsAsync<InvalidDataException>(() => Read(list));
    }
}
