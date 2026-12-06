using System.Net.Http.Json;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Net.Http.Headers;
namespace AeroChat.Services;

public class ApiAuthService : IAuthService
{
    
    static HttpClient? httpClient;

    public ApiAuthService(string http)
    {
        httpClient = new HttpClient
        {
            BaseAddress = new Uri(http)
        };
    }

    public UserProfile? CurrentUser { get; private set; }

    public bool IsAuthenticated => CurrentUser is not null;

    private string? _accessToken;

    public string? AccessToken => _accessToken;

    public event EventHandler<UserProfile?>? AuthStateChanged;

    public async Task<bool>  RegisterAsync(string username, string email, string password, CancellationToken cancellationToken = default)
    {

        var response = await httpClient.PostAsJsonAsync("auth/register", new { name = username, mail = email, password},cancellationToken);
        return response.IsSuccessStatusCode;
    }

    public async Task<bool>  LoginAsync(string email, string password, CancellationToken cancellationToken = default)
    {
        var response = await httpClient.PostAsJsonAsync("auth/login", new {mail = email, password},cancellationToken);

        if (response.IsSuccessStatusCode)
        {
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            _accessToken = json.RootElement.GetProperty("success").GetString();
            CurrentUser = new UserProfile { Email = email };
            AuthStateChanged?.Invoke(this, CurrentUser);
        }
        return response.IsSuccessStatusCode;  
    }


    public Task LogoutAsync(CancellationToken cancellationToken = default)
    {
        CurrentUser = null;
        AuthStateChanged?.Invoke(this, null);
        _accessToken = null;
        return Task.CompletedTask;
        
    }

}
