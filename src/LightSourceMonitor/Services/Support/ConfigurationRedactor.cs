using System.Text.Json;

namespace LightSourceMonitor.Services.Support;

public static class ConfigurationRedactor
{
    public static string RedactJson(string json, bool excludeRuntimeState = false)
    {
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        });
        return JsonSerializer.Serialize(RedactElement(document.RootElement, excludeRuntimeState), new JsonSerializerOptions { WriteIndented = true });
    }

    private static object? RedactElement(JsonElement element, bool excludeRuntimeState) => element.ValueKind switch
    {
        JsonValueKind.Object => element.EnumerateObject()
            .Where(property => !excludeRuntimeState || !IsRuntimeState(property.Name))
            .ToDictionary(
                property => property.Name,
                property => IsSensitive(property.Name) ? "***" : RedactElement(property.Value, excludeRuntimeState)),
        JsonValueKind.Array => element.EnumerateArray().Select(item => RedactElement(item, excludeRuntimeState)).ToList(),
        JsonValueKind.String => element.GetString(),
        JsonValueKind.Number => element.Clone(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => null
    };

    private static bool IsRuntimeState(string propertyName) => propertyName.Equals("lastDailyHealthReportDate", StringComparison.OrdinalIgnoreCase)
        || propertyName.Equals("lastDailyHealthSuccessAt", StringComparison.OrdinalIgnoreCase)
        || propertyName.Equals("lastPdSyncedId", StringComparison.OrdinalIgnoreCase)
        || propertyName.Equals("lastWmSyncedId", StringComparison.OrdinalIgnoreCase)
        || propertyName.Equals("lastWbaSyncedId", StringComparison.OrdinalIgnoreCase);

    private static bool IsSensitive(string propertyName)
    {
        var normalized = propertyName.Replace("_", "").Replace("-", "");
        return normalized.Equals("apikey", StringComparison.OrdinalIgnoreCase)
            || normalized.Equals("recipients", StringComparison.OrdinalIgnoreCase)
            || normalized.Equals("password", StringComparison.OrdinalIgnoreCase)
            || normalized.Equals("connectionstring", StringComparison.OrdinalIgnoreCase)
            || normalized.EndsWith("secret", StringComparison.OrdinalIgnoreCase)
            || normalized.EndsWith("token", StringComparison.OrdinalIgnoreCase);
    }
}
