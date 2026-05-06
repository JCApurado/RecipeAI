using SDFProject;
using SDFProject.Services;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

// Services
builder.Services.AddSingleton<SupabaseClientService>();
builder.Services.AddScoped<UserSession>();
builder.Services.AddScoped<RecipeService>();
builder.Services.AddScoped<DocxService>();
builder.Services.AddHttpClient<GeminiService>();

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}

app.UseHttpsRedirection();
app.UseStaticFiles();
app.UseAntiforgery();

app.MapRazorComponents<SDFProject.Components.App>()
    .AddInteractiveServerRenderMode();

app.Run();