using AeroChat.Shared;

namespace AeroChat.Tests;

public sealed class NetworkDefaultsTests
{
    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(228)]
    [InlineData(443)]
    [InlineData(2499)]
    [InlineData(65001)]
    [InlineData(int.MaxValue)]
    public void IsValidPort_InvalidPort_ReturnsFalse(int port)
    {
        Assert.False(NetworkDefaults.IsValidPort(port));
    }

    [Theory]
    [InlineData(2500)]
    [InlineData(2501)]
    [InlineData(5050)]
    [InlineData(8100)]
    [InlineData(64999)]
    [InlineData(65000)]
    public void IsValidPort_ValidPort_ReturnsTrue(int port)
    {
        Assert.True(NetworkDefaults.IsValidPort(port));
    }
}
