using System;

namespace SDFProject.Models;

public record ChatMessage(string Text, bool IsUser, string Time, DateTime CreatedAt = default, string? ConversationId = null, IReadOnlyList<string>? ImageUrls = null);
