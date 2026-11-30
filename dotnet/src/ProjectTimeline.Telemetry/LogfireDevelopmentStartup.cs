using System.Globalization;

namespace ProjectTimeline.UI.WebApi;

/// <summary>Sets process-wide diagnostic SDK limits once at Development startup, before any tracing provider.</summary>
public static class LogfireDevelopmentStartup
{
    private static readonly object Gate = new();
    private static bool configured;
    public static void Configure(string environmentName)
    {
        if (!string.Equals(environmentName, Environments.Development, StringComparison.OrdinalIgnoreCase)) return;
        lock (Gate)
        {
            if (configured) return;
            foreach (var key in new[] { "OTEL_ATTRIBUTE_COUNT_LIMIT", "OTEL_SPAN_ATTRIBUTE_COUNT_LIMIT", "OTEL_SPAN_EVENT_COUNT_LIMIT", "OTEL_SPAN_LINK_COUNT_LIMIT", "OTEL_EVENT_ATTRIBUTE_COUNT_LIMIT", "OTEL_LINK_ATTRIBUTE_COUNT_LIMIT", "OTEL_ATTRIBUTE_VALUE_LENGTH_LIMIT", "OTEL_SPAN_ATTRIBUTE_VALUE_LENGTH_LIMIT" })
                Environment.SetEnvironmentVariable(key, int.MaxValue.ToString(CultureInfo.InvariantCulture));
            configured = true;
        }
    }
}
