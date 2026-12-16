using System.Collections.Concurrent;

namespace server.Chats;


public class SipEndpointRegistry
{
    private readonly ConcurrentDictionary<int, string> addresses = new ConcurrentDictionary<int, string>();


    public void Register(int userId, string sipadress)
    {
        addresses[userId] = sipadress;  
    }

    public string? getAdress(int userId)
    {
        
        if (addresses.TryGetValue(userId, out var address))
        {
            return address;
        }
        return null;
    }

    public void Remove(int userId)
    {
        addresses.TryRemove(userId, out _);
    }
}