using SDFProject;
using SDFProject.Services;
using Microsoft.AspNetCore.HttpOverrides;

var builder = WebApplication.CreateBuilder(args);

// Render (and most PaaS) run behind a reverse proxy that terminates TLS.
// Forwarded headers ensure ASP.NET Core knows the original scheme (https) and client IP.
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    // Trust the proxy headers from any source (Render's proxy IPs are not fixed).
    options.KnownNetworks.Clear();
    options.KnownProxies.Clear();
});

// Enable detailed Blazor errors for debugging
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents(options =>
    {
        options.DetailedErrors = builder.Environment.IsDevelopment();
    });

// Services
builder.Services.AddSingleton<SupabaseClientService>();
builder.Services.AddScoped<UserSession>();
builder.Services.AddScoped<RecipeService>();
builder.Services.AddScoped<DocxService>();
builder.Services.AddHttpClient<GeminiService>();
builder.Services.AddHttpClient<UnsplashService>();
builder.Services.AddServerSideBlazor(opt =>
{
    opt.DetailedErrors = builder.Environment.IsDevelopment();
    opt.DisconnectedCircuitMaxRetained = 100;
    opt.DisconnectedCircuitRetentionPeriod = TimeSpan.FromMinutes(10);
    opt.JSInteropDefaultCallTimeout = TimeSpan.FromMinutes(2);
});

var app = builder.Build();

app.UseForwardedHeaders();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}

// In Render, TLS is terminated at the proxy and the app usually only listens on HTTP.
// Enabling HTTPS redirection inside the container can cause warnings/redirect issues.
if (app.Environment.IsDevelopment())
{
    app.UseHttpsRedirection();
}
app.UseStaticFiles();
app.UseAntiforgery();

app.MapRazorComponents<SDFProject.Components.App>()
    .AddInteractiveServerRenderMode();

app.Run();