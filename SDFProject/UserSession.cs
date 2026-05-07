using Microsoft.JSInterop;
using SDFProject.Services;
using Supabase.Gotrue;

namespace SDFProject;

public class UserSession
{
    public string FullName { get; private set; } = string.Empty;
    public string Email { get; private set; } = string.Empty;
    public string? UserId { get; private set; }
    public List<ChatMessage> ChatHistory { get; } = new();
    public bool IsLoggedIn { get; private set; } = false;

    public string Initials => IsLoggedIn && FullName.Length > 0
        ? string.Concat(FullName.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Take(2)
            .Select(w => w[0].ToString().ToUpper()))
        : "?";

    public string Greeting
    {
        get
        {
            var hour = DateTime.Now.Hour;
            if (hour < 12) return "Good morning";
            if (hour < 17) return "Good afternoon";
            return "Good evening";
        }
    }

    public event Action? OnChange;

    // Called by Login.razor
    public Task<string?> LoginAsync(string email, string password)
    {
        // TODO: Replace with real DB authentication
        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(password))
            return Task.FromResult<string?>("Please fill in all fields.");

        var name = email.Split('@')[0];
        var displayName = char.ToUpper(name[0]) + (name.Length > 1 ? name[1..] : "");
        Login(displayName, email);
        return Task.FromResult<string?>(null); // null = success
    }

    // Called by Register.razor
    public Task<string?> RegisterAsync(string fullName, string email, string password)
    {
        // TODO: Replace with real DB registration
        if (string.IsNullOrWhiteSpace(fullName) || string.IsNullOrWhiteSpace(email))
            return Task.FromResult<string?>("Please fill in all fields.");

        Login(fullName, email);
        return Task.FromResult<string?>(null); // null = success
    }

    // Called by Login.razor OnInitializedAsync
    public Task InitializeAsync()
    {
        // TODO: Restore session from storage/cookie if needed
        return Task.CompletedTask;
    }

    public void Login(string fullName, string email)
    {
        FullName = fullName;
        Email = email;
        IsLoggedIn = true;
        UserId = Guid.NewGuid().ToString(); // TODO: Replace with real user ID from Supabase auth
        OnChange?.Invoke();
    }

    public void Logout()
    {
        FullName = string.Empty;
        Email = string.Empty;
        IsLoggedIn = false;
        UserId = null;
        OnChange?.Invoke();
    }

    public void AddChatMessage(ChatMessage message)
    {
        ChatHistory.Add(message);
    }

    public void ClearChatHistory()
    {
        ChatHistory.Clear();
    }
}