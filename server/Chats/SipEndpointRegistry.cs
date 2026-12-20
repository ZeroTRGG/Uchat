namespace server.Chats;

public sealed class SipEndpointRegistry
{
    private readonly Dictionary<int, Dictionary<string, string?>> connections = new();
    private long revision;

    public PresenceDto? Connect(int userId, string connectionId)
    {
        lock (connections)
        {
            if (!connections.TryGetValue(userId, out var devices))
                connections[userId] = devices = new();
            devices.Add(connectionId, null);
            return devices.Count == 1 ? new(userId, true, ++revision) : null;
        }
    }

    public PresenceDto? Disconnect(int userId, string connectionId)
    {
        lock (connections)
        {
            if (!connections.TryGetValue(userId, out var devices) ||
                !devices.Remove(connectionId) || devices.Count > 0) return null;
            connections.Remove(userId);
            return new(userId, false, ++revision);
        }
    }

    public PresenceDto Snapshot(int userId)
    {
        lock (connections)
            return new(userId, connections.ContainsKey(userId), revision);
    }

    public void Register(int userId, string connectionId, string address)
    {
        lock (connections)
            connections[userId][connectionId] = address;
    }

    public string? GetAddress(int userId)
    {
        lock (connections)
            return connections.GetValueOrDefault(userId)?.Values.LastOrDefault(address => address != null);
    }
}
