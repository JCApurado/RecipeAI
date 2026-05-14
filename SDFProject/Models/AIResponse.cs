namespace SDFProject.Models;

public class AIResponse
{
    public string Text { get; set; } = string.Empty;
    public List<string> ImageUrls { get; set; } = new();
}
