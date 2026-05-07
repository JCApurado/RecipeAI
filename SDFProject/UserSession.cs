using SDFProject.Services;
using SDFProject.Models;

namespace SDFProject;

public class UserSession
{
    private readonly SupabaseClientService _supabase;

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

    public UserSession(SupabaseClientService supabase)
    {
        _supabase = supabase;
    }

    private void LoadFromUser(Supabase.Gotrue.User user)
    {
        UserId = user.Id;
        Email = user.Email ?? string.Empty;
        if (user.UserMetadata != null &&
            user.UserMetadata.TryGetValue("full_name", out var name) &&
            name != null)
            FullName = name.ToString()!;
        else
            FullName = Email.Split('@')[0];
        IsLoggedIn = true;
    }

    public Task InitializeAsync()
    {
        try
        {
            var session = _supabase.Client.Auth.CurrentSession;
            if (session?.User != null)
                LoadFromUser(session.User);
        }
        catch { }
        return Task.CompletedTask;
    }

    public async Task<string?> LoginAsync(string email, string password)
    {
        try
        {
            var session = await _supabase.Client.Auth.SignIn(email, password);
            if (session?.User != null)
            {
                LoadFromUser(session.User);
                OnChange?.Invoke();
                return null;
            }
            return "Login failed. Please check your credentials.";
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    public async Task<string?> RegisterAsync(string fullName, string email, string password)
    {
        try
        {
            var response = await _supabase.Client.Auth.SignUp(
                email,
                password,
                new Supabase.Gotrue.SignUpOptions
                {
                    Data = new Dictionary<string, object>
                    {
                        { "full_name", fullName }
                    }
                });

            if (response?.User != null)
            {
                LoadFromUser(response.User);
                FullName = fullName;
                OnChange?.Invoke();
                return null;
            }
            return "Registration failed. Try a different email.";
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    public void Login(string fullName, string email)
    {
        FullName = fullName;
        Email = email;
        IsLoggedIn = true;
        OnChange?.Invoke();
    }

    public async void Logout()
    {
        try { await _supabase.Client.Auth.SignOut(); } catch { }
        FullName = string.Empty;
        Email = string.Empty;
        UserId = null;
        IsLoggedIn = false;
        OnChange?.Invoke();
    }

    public void AddChatMessage(ChatMessage message) => ChatHistory.Add(message);
    public void ClearChatHistory() => ChatHistory.Clear();
}