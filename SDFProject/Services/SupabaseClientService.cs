using Supabase;

namespace SDFProject.Services;

public class SupabaseClientService
{
    public Client Client { get; }

    public SupabaseClientService(IConfiguration config)
    {
        var url = config["Supabase:Url"];
        var key = config["Supabase:AnonKey"];

        if (string.IsNullOrWhiteSpace(url))
            throw new Exception("Supabase URL not configured. Set Supabase__Url (env var) or Supabase:Url in appsettings.Development.json / user-secrets.");

        if (string.IsNullOrWhiteSpace(key))
            throw new Exception("Supabase Anon Key not configured. Set Supabase__AnonKey (env var) or Supabase:AnonKey in appsettings.Development.json / user-secrets.");

        Client = new Client(url, key, new SupabaseOptions
        {
            AutoRefreshToken = true,
            AutoConnectRealtime = false // Set true only if you need realtime
        });

        Client.InitializeAsync().GetAwaiter().GetResult();
    }
}