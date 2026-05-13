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

    // Stores the user's JWT access token for authenticated Supabase requests
    private string? _accessToken;

    public string FullName { get; private set; } = string.Empty;
    public string Email { get; private set; } = string.Empty;
    public string? UserId { get; private set; }
    public List<ChatMessage> ChatHistory { get; } = new();
    public bool IsLoggedIn { get; private set; } = false;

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

        var url = config["Supabase:Url"] ?? throw new Exception("Supabase:Url not configured");
        _anonKey = config["Supabase:AnonKey"] ?? throw new Exception("Supabase:AnonKey not configured");
        _restBase = url.TrimEnd('/') + "/rest/v1/";
    }

    private void LoadFromUser(Supabase.Gotrue.User user)
    {
        UserId = user.Id;
        Email = user.Email ?? string.Empty;
        if (user.UserMetadata != null &&
            user.UserMetadata.TryGetValue("full_name", out var name) &&
            name is not null)
            FullName = name.ToString()!;
        else
            FullName = Email.Split('@')[0];
        IsLoggedIn = true;

        // Grab the JWT access token from the current session
        _accessToken = _supabase.Client?.Auth?.CurrentSession?.AccessToken;

        OnChange?.Invoke();
    }

    public async Task InitializeAsync()
    {
        // Load auth user if available
        try
        {
            var session = _supabase.Client?.Auth?.CurrentSession;
            if (session?.User != null)
            {
                LoadFromUser(session.User);
            }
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
        try
        {
            var session = await _supabase.Client.Auth.SignIn(email, password);
            if (session?.User != null)
            {
                LoadFromUser(session.User);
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
                    Data = new Dictionary<string, object> { { "full_name", fullName } }
                });

            if (response?.User != null)
            {
                LoadFromUser(response.User);
                FullName = fullName;
                return null;
            }
            return "Registration failed. Try a different email.";
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    public async Task LogoutAsync()
    {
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
        OnChange?.Invoke();
    }

    // =========================================================================
    //  HELPERS
    // =========================================================================

    private static string Truncate(string? s, int max)
    {
        if (string.IsNullOrEmpty(s)) return "";
        return s.Length <= max ? s : s[..max].TrimEnd() + "…";
    }
}