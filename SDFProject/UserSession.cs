using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using SDFProject.Models;
using SDFProject.Services;

namespace SDFProject;

/// <summary>
/// Summary of a conversation thread for the History page.
/// </summary>
public record ConversationSummary(
    string ConversationId,
    string Title,
    string LastMessage,
    DateTime LastMessageTime,
    int MessageCount
);

public class UserSession
{
    private readonly SupabaseClientService _supabase;
    private readonly IHttpClientFactory _httpFactory;
    private readonly string _restBase;
    private readonly string _anonKey;
    private readonly string? _authRedirectTo;

    // Stores the user's JWT access token for authenticated Supabase requests
    private string? _accessToken;

    private const string InfoPrefix = "__INFO__:";
    private static string Info(string message) => InfoPrefix + message;

    public string FullName { get; private set; } = string.Empty;
    public string Email { get; private set; } = string.Empty;
    public string? UserId { get; private set; }
    public List<ChatMessage> ChatHistory { get; } = new();
    public bool IsLoggedIn { get; private set; } = false;

    // Preferences
    public string PreferredVoice { get; private set; } = string.Empty;
    public string Theme { get; private set; } = "light";
    public string Language { get; private set; } = "en";

    /// <summary>
    /// The active conversation ID. All new messages are tagged with this.
    /// </summary>
    public string? CurrentConversationId { get; private set; }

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

    // Notifies components when state changes
    public event Action? OnChange;

    public UserSession(SupabaseClientService supabase, IHttpClientFactory httpFactory, IConfiguration config)
    {
        _supabase = supabase;
        _httpFactory = httpFactory;

        var url = config["Supabase:Url"];
        var anonKey = config["Supabase:AnonKey"];
        if (string.IsNullOrWhiteSpace(url)) throw new Exception("Supabase:Url not configured");
        if (string.IsNullOrWhiteSpace(anonKey)) throw new Exception("Supabase:AnonKey not configured");

        _anonKey = anonKey;
        _restBase = url.TrimEnd('/') + "/rest/v1/";

        // Optional: where Supabase should redirect after email confirmation.
        // Set in Render env vars as: Auth__RedirectTo=https://<your-service>.onrender.com
        _authRedirectTo = config["Auth:RedirectTo"];
    }

    private void LoadFromUser(Supabase.Gotrue.User user)
    {
        UserId = user.Id;
        Email = user.Email ?? string.Empty;
        if (user.UserMetadata != null)
        {
            if (user.UserMetadata.TryGetValue("full_name", out var name) && name is not null)
                FullName = name.ToString()!;
            else
                FullName = Email.Split('@')[0];

            if (user.UserMetadata.TryGetValue("preferred_voice", out var voice) && voice is not null)
                PreferredVoice = voice.ToString()!;
            
            // Commenting out metadata theme load to prevent overwriting lookup theme
            // if (user.UserMetadata.TryGetValue("theme", out var theme) && theme is not null)
            //    Theme = theme.ToString()!;

            if (user.UserMetadata.TryGetValue("language", out var lang) && lang is not null)
                Language = lang.ToString()!;
        }
        else
        {
            FullName = Email.Split('@')[0];
        }
        IsLoggedIn = true;

        // Grab the JWT access token from the current session
        _accessToken = _supabase.Client?.Auth?.CurrentSession?.AccessToken;



        OnChange?.Invoke();
    }

    public async Task<string> GetThemeByEmailAsync(string email)
    {
        if (string.IsNullOrWhiteSpace(email)) return Theme;
        try
        {
            var client = CreateSupabaseClient();
            var url = $"user_settings?select=theme&user_email=eq.{Uri.EscapeDataString(email)}";
            var resp = await client.GetAsync(url);
            if (resp.IsSuccessStatusCode)
            {
                var json = await resp.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind == JsonValueKind.Array && doc.RootElement.GetArrayLength() > 0)
                {
                    var theme = doc.RootElement[0].GetProperty("theme").GetString() ?? "light";
                    
                    // Only update and notify if the theme actually changed
                    if (Theme != theme)
                    {
                        Theme = theme;
                        OnChange?.Invoke();
                    }
                    return theme;
                }
            }
        }
        catch { }
        return Theme;
    }

    private async Task LoadPreferencesAsync()
    {
        if (string.IsNullOrEmpty(UserId)) return;
        try
        {
            Console.WriteLine($"[UserSession] Loading preferences from user_settings table for {UserId}...");
            var response = await _supabase.Client.From<UserSetting>()
                .Where(x => x.UserId == UserId)
                .Get();
            
            if (response.Model != null)
            {
                Theme = response.Model.Theme;
                PreferredVoice = response.Model.PreferredVoice;
                Console.WriteLine($"[UserSession] Preferences loaded: Theme={Theme}, Voice={PreferredVoice}");

                // Best-effort: ensure we have an email stored for pre-login theme lookup.
                // This requires a `user_email` column in `user_settings`.
                if (string.IsNullOrWhiteSpace(response.Model.UserEmail) && !string.IsNullOrWhiteSpace(Email))
                {
                    try
                    {
                        response.Model.UserEmail = Email;
                        await _supabase.Client.From<UserSetting>().Upsert(response.Model);
                    }
                    catch { }
                }

                OnChange?.Invoke();
            }
            else
            {
                Console.WriteLine("[UserSession] No settings found in table. Creating defaults...");
                var newSettings = new UserSetting 
                { 
                    UserId = UserId, 
                    UserEmail = Email,
                    Theme = Theme, 
                    PreferredVoice = PreferredVoice 
                };
                await _supabase.Client.From<UserSetting>().Insert(newSettings);
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[UserSession] LoadPreferencesAsync (Table) error: {ex.Message}. Falling back to metadata.");
        }
    }

    private bool _isInitialized = false;

    public async Task InitializeAsync()
    {
        if (_isInitialized) return;

        // Load auth user if available
        try
        {
            var session = _supabase.Client?.Auth?.CurrentSession;
            if (session?.User != null)
            {
                LoadFromUser(session.User);
                await LoadPreferencesAsync();
            }
            _isInitialized = true;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[UserSession] InitializeAsync error: {ex.Message}");
        }
    }

    /// <summary>
    /// Creates an HttpClient that uses the user's JWT for RLS-authenticated requests.
    /// Falls back to anon key if no JWT is available.
    /// </summary>
    private HttpClient CreateSupabaseClient()
    {
        var client = _httpFactory.CreateClient();
        client.BaseAddress = new Uri(_restBase);
        client.DefaultRequestHeaders.Clear();
        client.DefaultRequestHeaders.Add("apikey", _anonKey);

        // Use the user's JWT token if available (required for RLS policies)
        var token = _accessToken ?? _anonKey;
        client.DefaultRequestHeaders.Add("Authorization", $"Bearer {token}");
        client.DefaultRequestHeaders.Add("Accept", "application/json");
        return client;
    }

    // =========================================================================
    //  CONVERSATION MANAGEMENT
    // =========================================================================

    /// <summary>
    /// Starts a new conversation. Generates a fresh UUID and clears local messages.
    /// </summary>
    public void StartNewConversation()
    {
        CurrentConversationId = Guid.NewGuid().ToString();
        ChatHistory.Clear();
        OnChange?.Invoke();
    }

    /// <summary>
    /// Sets the current conversation to the given ID and loads its messages from Supabase.
    /// </summary>
    public async Task LoadConversationAsync(string conversationId)
    {
        if (string.IsNullOrEmpty(UserId)) return;

        CurrentConversationId = conversationId;
        ChatHistory.Clear();

        try
        {
            var client = CreateSupabaseClient();

            // Load messages for this conversation, ordered by created_at
            string filter = conversationId == "default" ? "recipe_id=is.null" : $"recipe_id=eq.{conversationId}";
            string url = $"chat_history?user_id=eq.{UserId}&{filter}&order=created_at.asc";

            var resp = await client.GetAsync(url);
            if (!resp.IsSuccessStatusCode)
            {
                Console.WriteLine($"[UserSession] Failed to load conversation: {resp.StatusCode}");
                var errBody = await resp.Content.ReadAsStringAsync();
                Console.WriteLine($"[UserSession] Response: {errBody}");
                return;
            }

            var json = await resp.Content.ReadAsStringAsync();
            if (string.IsNullOrWhiteSpace(json) || json == "[]")
            {
                OnChange?.Invoke();
                return;
            }

            using var doc = JsonDocument.Parse(json);
            foreach (var el in doc.RootElement.EnumerateArray())
            {
                var role = el.TryGetProperty("role", out var r) ? r.GetString() : null;
                var content = el.TryGetProperty("content", out var c) ? c.GetString() : "";
                DateTime created = DateTime.Now;

                if (el.TryGetProperty("created_at", out var t) && t.ValueKind == JsonValueKind.String)
                {
                    if (!DateTime.TryParse(t.GetString(), out created))
                        created = DateTime.Now;
                }

                bool isUser = string.Equals(role, "user", StringComparison.OrdinalIgnoreCase);
                var timeStr = created.ToLocalTime().ToString("h:mm tt");

                ChatHistory.Add(new ChatMessage(content ?? "", isUser, timeStr, created, conversationId));
            }

            OnChange?.Invoke();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[UserSession] LoadConversationAsync error: {ex.Message}");
        }
    }

    /// <summary>
    /// Fetches a list of all conversations for the current user, grouped by recipe_id.
    /// Returns newest conversations first.
    /// </summary>
    public async Task<List<ConversationSummary>> LoadConversationListAsync()
    {
        var result = new List<ConversationSummary>();
        if (string.IsNullOrEmpty(UserId)) return result;

        try
        {
            var client = CreateSupabaseClient();

            // Fetch all messages for this user, ordered by created_at desc
            string url = $"chat_history?user_id=eq.{UserId}&order=created_at.desc&select=recipe_id,role,content,created_at";

            var resp = await client.GetAsync(url);
            if (!resp.IsSuccessStatusCode)
            {
                Console.WriteLine($"[UserSession] Failed to load conversation list: {resp.StatusCode}");
                var errBody = await resp.Content.ReadAsStringAsync();
                Console.WriteLine($"[UserSession] Response: {errBody}");
                return result;
            }

            var json = await resp.Content.ReadAsStringAsync();
            if (string.IsNullOrWhiteSpace(json) || json == "[]") return result;

            using var doc = JsonDocument.Parse(json);
            var rows = doc.RootElement.EnumerateArray().ToList();

            // Group by recipe_id (conversation_id)
            var groups = new Dictionary<string, List<(string role, string content, DateTime created)>>();

            foreach (var el in rows)
            {
                var convId = el.TryGetProperty("recipe_id", out var rid) && rid.ValueKind == JsonValueKind.String
                    ? rid.GetString() : "default";
                
                if (string.IsNullOrEmpty(convId)) convId = "default";

                var role = el.TryGetProperty("role", out var r) ? r.GetString() ?? "" : "";
                var content = el.TryGetProperty("content", out var c) ? c.GetString() ?? "" : "";
                DateTime created = DateTime.Now;
                if (el.TryGetProperty("created_at", out var t) && t.ValueKind == JsonValueKind.String)
                {
                    DateTime.TryParse(t.GetString(), out created);
                }

                if (!groups.ContainsKey(convId))
                    groups[convId] = new();

                groups[convId].Add((role, content, created));
            }

            foreach (var kv in groups)
            {
                var msgs = kv.Value.OrderBy(m => m.created).ToList();
                var firstUserMsg = msgs.FirstOrDefault(m => m.role == "user");
                var lastMsg = msgs.Last();

                var title = Truncate(firstUserMsg.content, 60);
                if (string.IsNullOrWhiteSpace(title)) title = "New conversation";

                var lastPreview = Truncate(lastMsg.content, 80);

                result.Add(new ConversationSummary(
                    kv.Key,
                    title,
                    lastPreview,
                    lastMsg.created,
                    msgs.Count
                ));
            }

            // Sort by most recent message
            result = result.OrderByDescending(c => c.LastMessageTime).ToList();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[UserSession] LoadConversationListAsync error: {ex.Message}");
        }

        return result;
    }

    /// <summary>
    /// Deletes all messages for a specific conversation from Supabase.
    /// </summary>
    public async Task DeleteConversationAsync(string conversationId)
    {
        if (string.IsNullOrEmpty(UserId)) return;

        try
        {
            var client = CreateSupabaseClient();
            string filter = conversationId == "default" ? "recipe_id=is.null" : $"recipe_id=eq.{conversationId}";
            string url = $"chat_history?user_id=eq.{UserId}&{filter}";
            var resp = await client.DeleteAsync(url);

            if (!resp.IsSuccessStatusCode)
            {
                Console.WriteLine($"[UserSession] Failed to delete conversation: {resp.StatusCode}");
            }

            // If this was the active conversation, clear local state
            if (CurrentConversationId == conversationId)
            {
                ChatHistory.Clear();
                CurrentConversationId = null;
            }

            OnChange?.Invoke();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[UserSession] DeleteConversationAsync error: {ex.Message}");
        }
    }

    // =========================================================================
    //  MESSAGE PERSISTENCE
    // =========================================================================

    /// <summary>
    /// Adds a message to the current conversation and persists it to Supabase.
    /// </summary>
    public async Task AddChatMessageAsync(ChatMessage message)
    {
        // Auto-start a conversation if none exists
        if (string.IsNullOrEmpty(CurrentConversationId))
        {
            CurrentConversationId = Guid.NewGuid().ToString();
        }

        var msg = message;
        if (msg.CreatedAt == default)
        {
            var now = DateTime.Now;
            msg = msg with { CreatedAt = now, Time = now.ToLocalTime().ToString("h:mm tt") };
        }

        // Tag message with current conversation
        msg = msg with { ConversationId = CurrentConversationId };

        ChatHistory.Add(msg);
        OnChange?.Invoke();

        // Only persist if user is logged in
        if (string.IsNullOrEmpty(UserId))
        {
            Console.WriteLine("[UserSession] UserId is null, skipping Supabase persist");
            return;
        }

        // Refresh token if needed
        _accessToken = _supabase.Client?.Auth?.CurrentSession?.AccessToken;

        try
        {
            var client = CreateSupabaseClient();

            // First attempt: include recipe_id as conversation grouping
            var payload = new Dictionary<string, object?>
            {
                ["user_id"] = UserId,
                ["role"] = msg.IsUser ? "user" : "assistant",
                ["content"] = msg.Text,
                ["recipe_id"] = CurrentConversationId,
                ["created_at"] = msg.CreatedAt.ToUniversalTime()
            };

            var req = new HttpRequestMessage(HttpMethod.Post, "chat_history")
            {
                Content = JsonContent.Create(payload)
            };
            req.Headers.Add("Prefer", "return=representation");

            var resp = await client.SendAsync(req);

            if (!resp.IsSuccessStatusCode)
            {
                var error = await resp.Content.ReadAsStringAsync();
                Console.WriteLine($"[UserSession] Supabase POST error: {resp.StatusCode} - {error}");

                // If recipe_id caused a FK violation (23503), retry without it
                if (error.Contains("23503") || error.Contains("foreign key") || error.Contains("violates"))
                {
                    Console.WriteLine("[UserSession] Retrying without recipe_id (FK constraint detected)...");
                    payload["recipe_id"] = null;

                    var retryReq = new HttpRequestMessage(HttpMethod.Post, "chat_history")
                    {
                        Content = JsonContent.Create(payload)
                    };
                    retryReq.Headers.Add("Prefer", "return=representation");

                    // Need a fresh client since the old one was consumed
                    var retryClient = CreateSupabaseClient();
                    var retryResp = await retryClient.SendAsync(retryReq);

                    if (!retryResp.IsSuccessStatusCode)
                    {
                        var retryError = await retryResp.Content.ReadAsStringAsync();
                        Console.WriteLine($"[UserSession] Retry also failed: {retryResp.StatusCode} - {retryError}");
                    }
                    else
                    {
                        Console.WriteLine("[UserSession] ✓ Message saved (without recipe_id)");
                    }
                }
            }
            else
            {
                Console.WriteLine($"[UserSession] ✓ Message saved to conversation {CurrentConversationId?[..8]}...");
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[UserSession] AddChatMessageAsync error: {ex.Message}");
        }
    }

    // Compatibility wrapper (fire-and-forget) for existing UI call sites
    public void AddChatMessage(ChatMessage message) => _ = AddChatMessageAsync(message);

    // Async clear method — clears ALL conversations from Supabase
    public async Task ClearChatHistoryAsync()
    {
        ChatHistory.Clear();
        CurrentConversationId = null;
        OnChange?.Invoke();

        if (string.IsNullOrEmpty(UserId)) return;

        try
        {
            var client = CreateSupabaseClient();
            string url = $"chat_history?user_id=eq.{UserId}";
            var resp = await client.DeleteAsync(url);

            if (!resp.IsSuccessStatusCode)
            {
                Console.WriteLine($"[UserSession] Failed to delete chat history: {resp.StatusCode}");
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[UserSession] ClearChatHistoryAsync error: {ex.Message}");
        }
    }

    // Compatibility wrapper
    public void ClearChatHistory() => _ = ClearChatHistoryAsync();

    // =========================================================================
    //  AUTHENTICATION
    // =========================================================================

    public async Task<string?> LoginAsync(string email, string password)
    {
        // Preserve theme from lookup
        var themeBeforeLogin = Theme;
        try
        {
            var session = await _supabase.Client.Auth.SignIn(email, password);
            if (session?.User != null)
            {
                LoadFromUser(session.User);

                // After loading basic user info, restore the theme we just looked up 
                // so we don't flash white while LoadPreferencesAsync is running
                Theme = themeBeforeLogin;

                await LoadPreferencesAsync();
                return null;
            }
            return "Login failed. Please check your credentials.";
        }
        catch (Exception ex)
        {
            return ParseErrorMessage(ex.Message);
        }
    }

    public async Task<string?> RegisterAsync(string fullName, string email, string password)
    {
        try
        {
            var signUpOptions = new Supabase.Gotrue.SignUpOptions
            {
                Data = new Dictionary<string, object> { { "full_name", fullName } }
            };

            if (!string.IsNullOrWhiteSpace(_authRedirectTo))
            {
                signUpOptions.RedirectTo = _authRedirectTo;
            }

            var response = await _supabase.Client.Auth.SignUp(
                email,
                password,
                signUpOptions);

            if (response?.User != null)
            {
                LoadFromUser(response.User);
                await LoadPreferencesAsync();
                FullName = fullName;
                return null;
            }
            return "Registration failed. Try a different email.";
        }
        catch (Exception ex)
        {
            return ParseErrorMessage(ex.Message);
        }
    }

    public async Task<string?> UpdateProfileAsync(
        string? newName = null, 
        string? newEmail = null, 
        string? newPassword = null,
        string? newVoice = null,
        string? newTheme = null,
        string? newLanguage = null)
    {
        try
        {
            var attrs = new Supabase.Gotrue.UserAttributes();
            bool hasChanges = false;
            var metadata = new Dictionary<string, object>();

            var requestedEmailChange = !string.IsNullOrEmpty(newEmail) && newEmail != Email;

            if (requestedEmailChange)
            {
                attrs.Email = newEmail;
                hasChanges = true;
            }

            if (!string.IsNullOrEmpty(newPassword))
            {
                attrs.Password = newPassword;
                hasChanges = true;
            }

            if (!string.IsNullOrEmpty(newName) && newName != FullName)
            {
                metadata["full_name"] = newName;
                hasChanges = true;
            }
            else metadata["full_name"] = FullName;

            if (newVoice != null && newVoice != PreferredVoice)
            {
                metadata["preferred_voice"] = newVoice;
                hasChanges = true;
            }
            else metadata["preferred_voice"] = PreferredVoice;

            if (newTheme != null && newTheme != Theme)
            {
                metadata["theme"] = newTheme;
                hasChanges = true;
            }
            else metadata["theme"] = Theme;

            if (newLanguage != null && newLanguage != Language)
            {
                metadata["language"] = newLanguage;
                hasChanges = true;
            }
            else metadata["language"] = Language;

            if (!hasChanges) return null;

            attrs.Data = metadata;
            Console.WriteLine($"[UserSession] Updating profile for {UserId}. Metadata keys: {string.Join(", ", metadata.Keys)}");

            // Supabase commonly requires email changes to be confirmed via email.
            // The update call can succeed but the email won't change until the user verifies.
            var updatedUser = await _supabase.Client.Auth.Update(attrs);
            if (updatedUser != null)
            {
                Console.WriteLine("[UserSession] Profile updated successfully in Supabase.");

                // Refresh local session details from Supabase.
                LoadFromUser(updatedUser);

                // Apply local preference values immediately.
                if (newVoice != null) PreferredVoice = newVoice;
                if (newTheme != null) Theme = newTheme;
                if (newLanguage != null) Language = newLanguage;
                if (newName != null) FullName = newName;
                
                // Also update the custom table for easier visibility/management
                try
                {
                    var settings = new UserSetting
                    {
                        UserId = UserId!,
                        UserEmail = Email,
                        Theme = Theme,
                        PreferredVoice = PreferredVoice,
                        UpdatedAt = DateTime.UtcNow
                    };
                    await _supabase.Client.From<UserSetting>().Upsert(settings);
                    Console.WriteLine("[UserSession] user_settings table updated.");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[UserSession] Failed to update user_settings table: {ex.Message}");
                }

                OnChange?.Invoke();

                if (requestedEmailChange)
                {
                    // If email didn't update immediately, it's almost always awaiting verification.
                    if (!string.Equals(Email, newEmail, StringComparison.OrdinalIgnoreCase))
                    {
                        return Info($"Email change requested. Please check {newEmail} for a verification link to complete the update.");
                    }
                }

                return null;
            }
            return "Update failed.";
        }
        catch (Exception ex)
        {
            return ParseErrorMessage(ex.Message);
        }
    }

    public async Task<string?> DeleteAccountAsync()
    {
        if (string.IsNullOrEmpty(UserId)) return "Not logged in.";

        try
        {
            // Note: Client SDK typically doesn't allow self-deletion for security.
            // In a real app, this would call a Supabase Edge Function or a backend service role endpoint.
            // For this project, we'll simulate the process and sign the user out.
            
            // 1. Clear all user data from chat_history (we already have a method for this)
            await ClearChatHistoryAsync();
            
            // 2. Sign out
            await LogoutAsync();
            
            return null;
        }
        catch (Exception ex)
        {
            return ParseErrorMessage(ex.Message);
        }
    }

    public async Task LogoutAsync()
    {
        // Capture current theme before clearing session
        var currentTheme = Theme;

        try
        {
            if (_supabase.Client?.Auth != null)
            {
                await _supabase.Client.Auth.SignOut();
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[UserSession] Logout error: {ex.Message}");
        }

        FullName = string.Empty;
        Email = string.Empty;
        UserId = null;
        _accessToken = null;
        IsLoggedIn = false;
        CurrentConversationId = null;
        ChatHistory.Clear();
        _isInitialized = false;

        // Restore theme so the login page stays dark if it was dark
        Theme = currentTheme;

        OnChange?.Invoke();
    }

    // =========================================================================
    //  HELPERS
    // =========================================================================

    private string ParseErrorMessage(string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return "An unknown error occurred.";
        
        try
        {
            if (message.TrimStart().StartsWith("{"))
            {
                using var doc = JsonDocument.Parse(message);
                if (doc.RootElement.TryGetProperty("msg", out var msgElement) && msgElement.ValueKind == JsonValueKind.String)
                {
                    return msgElement.GetString() ?? message;
                }
                if (doc.RootElement.TryGetProperty("message", out var messageElement) && messageElement.ValueKind == JsonValueKind.String)
                {
                    return messageElement.GetString() ?? message;
                }
                if (doc.RootElement.TryGetProperty("error_description", out var descElement) && descElement.ValueKind == JsonValueKind.String)
                {
                    return descElement.GetString() ?? message;
                }
            }
        }
        catch { }
        
        return message;
    }

    private static string Truncate(string? s, int max)
    {
        if (string.IsNullOrEmpty(s)) return "";
        return s.Length <= max ? s : s[..max].TrimEnd() + "…";
    }
}