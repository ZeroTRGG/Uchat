namespace AeroChat.Shared;

public static class NetworkDefaults
{
    public const string DefaultHost = "127.0.0.1";
    public const int DefaultPort = 5050;
    public const int MinPort = 2500;
    public const int MaxPort = 65000;

    public static bool IsValidPort(int port) => port is >= MinPort and <= MaxPort;
}
