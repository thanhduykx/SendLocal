using System.Net;
using SendLocal.Core;

namespace SendLocal.Tests;

public class NetworkTests
{
    [Theory]
    [InlineData("192.168.1.5", true)]
    [InlineData("10.0.0.1", true)]
    [InlineData("172.16.0.1", true)]
    [InlineData("172.31.255.1", true)]
    [InlineData("100.100.0.1", true)]
    [InlineData("127.0.0.1", true)]
    [InlineData("172.32.0.1", false)]
    [InlineData("8.8.8.8", false)]
    [InlineData("100.128.0.1", false)]
    [InlineData("2001:db8::1", false)]
    public void Only_private_addresses_are_local(string address, bool expected) =>
        Assert.Equal(expected, LocalNetwork.IsLocal(IPAddress.Parse(address)));

    [Theory]
    [InlineData("192.168.1.20", 24, "192.168.1.255")]
    [InlineData("172.20.64.1", 20, "172.20.79.255")]
    [InlineData("10.1.2.3", 8, "10.255.255.255")]
    public void Broadcast_address_follows_the_subnet_mask(string address, int prefix, string expected) =>
        Assert.Equal(IPAddress.Parse(expected), LocalNetwork.ToBroadcast(IPAddress.Parse(address), prefix));
}
