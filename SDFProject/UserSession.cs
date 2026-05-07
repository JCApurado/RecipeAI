using Microsoft.JSInterop;
using SDFProject.Services;
using SDFProject.Models;
using Supabase.Gotrue;

namespace SDFProject;

public class UserSession
{
    private readonly SupabaseClientService _supabaseService;

    public string FullName { get; private set; } = string.Empty;
    public string Email { get; private set; } = string.Empty;
    public bool IsLoggedIn { get; private set; } = false;
    public string? UserId { get; private set; }
    public List<ChatMessage> ChatHistory { get; } = new();

    public string Initials => IsLoggedIn && !string.IsNullOrWhiteSpace(FullName)
        ? string.Concat(FullName.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Take(2).Select(w => char.ToUpper(w[0]).ToString()))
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

    public UserSession(SupabaseClientService supabaseService)
    {
        _supabaseService = supabaseService;
    }

    // REMOVE the async keyword since there's no await:
    public Task InitializeAsync()
    {
        try
        {
            var session = _supabaseService.Client.Auth.CurrentSession;
            if (session?.User != null)
                LoadFromUser(session.User);
        }
        catch { }
        OnChange?.Invoke();
        return Task.CompletedTask;
    }

    private void LoadFromUser(User user)
    {
        UserId = user.Id;
        Email = user.Email ?? string.Empty;
        // Pull display name from metadata if set, otherwise derive from email
        if (user.UserMetadata != null && user.UserMetadata.ContainsKey("full_name"))
            FullName = user.UserMetadata["full_name"]?.ToString() ?? Email.Split('@')[0];
        else
            FullName = Email.Split('@')[0];
        IsLoggedIn = true;
    }

    public async Task<string?> LoginAsync(string email, string password)
    {
        try
        {
            var session = await _supabaseService.Client.Auth.SignIn(email, password);
            if (session?.User != null)
            {
                LoadFromUser(session.User);
                OnChange?.Invoke();
                return null; // success
            }
            return "Login failed. Please try again.";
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
            var response = await _supabaseService.Client.Auth.SignUp(email, password, new Supabase.Gotrue.SignUpOptions
            {
                Data = new Dictionary<string, object> { { "full_name", fullName } }
            });

            if (response?.User != null)
            {
                FullName = fullName;
                Email = email;
                UserId = response.User.Id;
                IsLoggedIn = true;
                OnChange?.Invoke();
                return null;
            }
            return "Registration failed.";
        }
        catch (Exception ex) { return ex.Message; }
    }

    public async Task LogoutAsync()
    {
        try { await _supabaseService.Client.Auth.SignOut(); } catch { }
        FullName = Email = string.Empty;
        UserId = null;
        IsLoggedIn = false;
        OnChange?.Invoke();
    }

    // Keep old synchronous Login for backward compat with current Login/Register pages
    // (you'll replace those too below)
    public void Login(string fullName, string email)
    {
        FullName = fullName;
        Email = email;
        IsLoggedIn = true;
        OnChange?.Invoke();
    }

    public void Logout()
    {
        _ = LogoutAsync();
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