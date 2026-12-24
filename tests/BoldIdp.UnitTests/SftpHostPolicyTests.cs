using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using BoldIdp.Application.Integrations;
using BoldIdp.Application.SftpIntake;
using BoldIdp.Domain.SftpIntake;
using BoldIdp.Infrastructure.SftpIntake;
using Microsoft.Extensions.Options;
using Xunit;

namespace BoldIdp.UnitTests;

/// <summary>Work item 0001: SFTP sources and destinations reach a private address only when an administrator listed that server.</summary>
public sealed class SftpHostPolicyTests
{
    private static SftpHostPolicy Policy(string[] answers, params string[] allowed) =>
        new(new SftpHostOptions { AllowedPrivateServers = [.. allowed] }, (_, _) => Task.FromResult(answers.Select(IPAddress.Parse).ToArray()));

    [Theory]
    [InlineData("10.1.2.3")]
    [InlineData("172.20.0.5")]
    [InlineData("192.168.1.7")]
    [InlineData("100.64.0.9")]
    [InlineData("fd12:3456::1")]
    [InlineData("::ffff:10.1.2.3")]
    public async Task Private_addresses_are_refused_unless_the_server_is_listed(string address)
    {
        var refused = await Assert.ThrowsAsync<SftpHostNotAllowedException>(() => Policy([address]).ResolveAsync("files.corp.example", 22));
        Assert.Equal(SftpHostPolicy.PrivateNetworkMessage, refused.Message);
        Assert.Single(await Policy([address], "files.corp.example:22").ResolveAsync("files.corp.example", 22));
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("::1")]
    [InlineData("::ffff:127.0.0.1")]
    [InlineData("0.0.0.0")]
    [InlineData("169.254.169.254")]
    [InlineData("fe80::1")]
    [InlineData("fd00:ec2::254")]
    [InlineData("100.100.100.200")]
    [InlineData("168.63.129.16")]
    public async Task Loopback_link_local_and_metadata_are_refused_even_when_listed(string address)
    {
        var byName = await Assert.ThrowsAsync<SftpHostNotAllowedException>(() => Policy([address], "files.corp.example:22").ResolveAsync("files.corp.example", 22));
        Assert.Equal(SftpHostPolicy.NeverAllowedMessage, byName.Message);
        var entry = address.Contains(':') ? $"[{address}]:22" : $"{address}:22";
        await Assert.ThrowsAsync<SftpHostNotAllowedException>(() => Policy([], entry).ResolveAsync(address, 22));
    }

    [Fact]
    public async Task One_private_address_among_public_ones_is_enough_to_refuse()
    {
        await Assert.ThrowsAsync<SftpHostNotAllowedException>(() => Policy(["93.184.216.34", "10.1.2.3"]).ResolveAsync("sftp.example.com", 22));
        await Assert.ThrowsAsync<SftpHostNotAllowedException>(() => Policy(["10.1.2.3", "127.0.0.1"], "sftp.example.com:22").ResolveAsync("sftp.example.com", 22));
        Assert.Equal(2, (await Policy(["93.184.216.34", "93.184.216.35"]).ResolveAsync("sftp.example.com", 22)).Count);
    }

    [Theory]
    [InlineData("Files.Corp.Example.", 22, true)]
    [InlineData("files.corp.example", 2222, false)]
    [InlineData("other.corp.example", 22, false)]
    [InlineData("sub.files.corp.example", 22, false)]
    [InlineData("10.1.2.3", 22, false)]
    public async Task Only_the_listed_name_and_port_are_allowed(string host, int port, bool allowed) =>
        Assert.Equal(allowed ? null : SftpHostPolicy.PrivateNetworkMessage, await Policy(["10.1.2.3"], "files.corp.example:22").RefusalAsync(host, port));

    [Theory]
    [InlineData("files.corp.example")]
    [InlineData("*.corp.example:22")]
    [InlineData("files.corp.example:0")]
    [InlineData("files.corp.example:ssh")]
    [InlineData("fd12::1:22")]
    [InlineData("")]
    public void A_setting_that_is_not_name_and_port_is_reported(string entry)
    {
        Assert.NotNull(SftpHostPolicy.FirstError(new SftpHostOptions { AllowedPrivateServers = [entry] }));
        Assert.Throws<OptionsValidationException>(() => Policy([], entry));
    }

    [Fact]
    public async Task A_name_that_cannot_be_resolved_does_not_stop_a_save()
    {
        var policy = new SftpHostPolicy(new SftpHostOptions(), (_, _) => throw new SocketException((int)SocketError.HostNotFound));
        Assert.Null(await policy.RefusalAsync("sftp.example.com", 22));
        await Assert.ThrowsAsync<SocketException>(() => policy.ResolveAsync("sftp.example.com", 22));
    }

    [Fact]
    public async Task A_source_is_refused_before_connecting()
    {
        var ex = await Assert.ThrowsAsync<SftpConnectorException>(() => new SshNetSftpConnector(Policy(["10.1.2.3"])).ConnectAsync(Request("files.corp.example", 22)));
        Assert.Equal(SftpErrorCode.HostNotAllowed, ex.Code);
        Assert.Equal(SftpHostPolicy.PrivateNetworkMessage, ex.Message);
    }

    /// <summary>The name does not exist in DNS, so anything but "could not be resolved" proves the checked address was used.</summary>
    [Fact]
    public async Task The_connection_goes_to_the_checked_address_and_the_name_is_looked_up_once()
    {
        var own = NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses).Select(a => a.Address)
            .First(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a) && !a.ToString().StartsWith("169.254.", StringComparison.Ordinal));
        var lookups = 0;
        var policy = new SftpHostPolicy(new SftpHostOptions { AllowedPrivateServers = ["pinned.invalid:1"] }, (_, _) => { lookups++; return Task.FromResult(new[] { own }); });

        var ex = await Assert.ThrowsAsync<SftpConnectorException>(() => new SshNetSftpConnector(policy).ConnectAsync(Request("pinned.invalid", 1)));

        Assert.Contains(ex.Code, new[] { SftpErrorCode.HostUnreachable, SftpErrorCode.Timeout });
        Assert.Equal(1, lookups);
    }

    private static SftpConnectionRequest Request(string host, int port) =>
        new(host, port, "u", SftpAuthMethod.Password, "p", null, null, null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));
}
