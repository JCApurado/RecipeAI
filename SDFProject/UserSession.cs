namespace SDFProject;

public class UserSession
{
    public string FullName { get; private set; } = string.Empty;
    public string Email { get; private set; } = string.Empty;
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

    public void Login(string fullName, string email)
    {
        FullName = fullName;
        Email = email;
        IsLoggedIn = true;
        OnChange?.Invoke();
    }

    public void Logout()
    {
        FullName = string.Empty;
        Email = string.Empty;
        IsLoggedIn = false;
        OnChange?.Invoke();
    }
}