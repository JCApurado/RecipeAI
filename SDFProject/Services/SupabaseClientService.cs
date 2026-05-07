using Supabase;

namespace SDFProject.Services;

public class SupabaseClientService
{
    public Client Client { get; }

    public SupabaseClientService(IConfiguration config)
    {
        var url = config["Supabase:Url"] ?? throw new Exception("Supabase URL not configured");
        var key = config["Supabase:AnonKey"] ?? throw new Exception("Supabase Anon Key not configured");

        Client = new Client(url, key, new SupabaseOptions
        {
            AutoRefreshToken = true,
            AutoConnectRealtime = false // Set true only if you need realtime
        });

        Client.InitializeAsync().GetAwaiter().GetResult();
    }
}