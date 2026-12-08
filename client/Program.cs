using Avalonia;
using System.Net;
using AeroChat.Shared;

namespace AeroChat;

internal static class Program
{
    public static string ServerHost { get; private set; } = NetworkDefaults.DefaultHost;
    public static int ServerPort { get; private set; } = NetworkDefaults.DefaultPort;

    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length != 2)
        {
            Console.Error.WriteLine("Usage: uchat <server_ip> <port>");
            return 1;
        }

        string? host = null;
        int? port = null;

        foreach (var rawArg in args)
        {
            string arg = rawArg.Trim();

            if (int.TryParse(arg, out int parsedPort))
            {
                if (port is not null)
                {
                    Console.Error.WriteLine("Error: Duplicate port argument.");
                    Console.Error.WriteLine("Usage: uchat <server_ip> <port>");
                    return 1;
                }

                if (!NetworkDefaults.IsValidPort(parsedPort))
                {
                    Console.Error.WriteLine($"Error: Port must be between {NetworkDefaults.MinPort} and {NetworkDefaults.MaxPort}.");
                    Console.Error.WriteLine("Usage: uchat <server_ip> <port>");
                    return 1;
                }

                port = parsedPort;
            }
            else if (((arg.Contains('.') || arg.Contains(':')) && IPAddress.TryParse(arg, out _))
                || arg.Equals("localhost", StringComparison.OrdinalIgnoreCase))
            {
                if (host is not null)
                {
                    Console.Error.WriteLine("Error: Duplicate server IP address.");
                    Console.Error.WriteLine("Usage: uchat <server_ip> <port>");
                    return 1;
                }

                host = arg;
            }
            else
            {
                Console.Error.WriteLine($"Error: Invalid argument '{arg}'.");
                Console.Error.WriteLine("Usage: uchat <server_ip> <port>");
                return 1;
            }
        }
        if (host is null || port is null)
        {
            Console.Error.WriteLine("Usage: uchat <server_ip> <port>");
            return 1;
        }

        ServerHost = host;
        ServerPort = port.Value;

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        return 0;
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace();
}
