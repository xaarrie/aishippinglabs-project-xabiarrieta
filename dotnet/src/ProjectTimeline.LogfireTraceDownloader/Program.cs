using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ProjectTimeline.LogfireTraceDownloader;

/// <summary>Downloads one retained trace through the read-only Logfire query API.</summary>
public static class TraceDownloadCommand
{
    public const string Usage = "LogfireTraceDownloader --trace-id <32-hex-characters> --output <new-file.json> [--config-file <path>] [--region eu|us] [--since <ISO-8601>]\nUse LOGFIRE_READ_TOKEN or Logfire__ReadToken, or an explicit configuration file. Never pass tokens as arguments.\nOne query; limits: fewer than 10000 records, 16 MiB response. Existing files are never overwritten.\nExit: 0 success/help, 2 failure, 3 not found, 130 cancellation.";
    private const int MaximumRecords = 10000;
    private const int MaximumBytes = 16 * 1024 * 1024;

    public static async Task<int> Main(string[] args)
    {
        using var cancellation = new CancellationTokenSource();
        ConsoleCancelEventHandler handler = (_, e) => { e.Cancel = true; cancellation.Cancel(); };
        Console.CancelKeyPress += handler;
        try { return await RunAsync(args, Console.Out, Console.Error, cancellationToken: cancellation.Token); }
        finally { Console.CancelKeyPress -= handler; }
    }

    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error,
        Func<string, string?>? environment = null, HttpMessageHandler? transport = null,
        CancellationToken cancellationToken = default)
    {
        string? temporary = null;
        try
        {
            if (args is ["--help"]) { await output.WriteLineAsync(Usage); return 0; }
            var options = new Dictionary<string, string>(StringComparer.Ordinal);
            for (var i = 0; i < args.Length; i += 2)
            {
                if (i + 1 >= args.Length || args[i] is not ("--trace-id" or "--output" or "--config-file" or "--region" or "--since")
                    || string.IsNullOrWhiteSpace(args[i + 1]) || args[i + 1].StartsWith("--", StringComparison.Ordinal)
                    || !options.TryAdd(args[i], args[i + 1])) throw new ArgumentException();
            }
            if (!options.TryGetValue("--trace-id", out var trace) || !Regex.IsMatch(trace, "\\A[0-9a-fA-F]{32}\\z")
                || trace.All(c => c == '0') || !options.TryGetValue("--output", out var destination)) throw new ArgumentException();
            trace = trace.ToLowerInvariant();
            destination = Path.GetFullPath(destination);
            if (File.Exists(destination) || Directory.Exists(destination) || !Directory.Exists(Path.GetDirectoryName(destination))) throw new IOException();
            var region = options.GetValueOrDefault("--region", "eu");
            if (region is not ("eu" or "us")) throw new ArgumentException();
            var since = DateTimeOffset.UnixEpoch;
            if (options.TryGetValue("--since", out var timestamp)
                && !DateTimeOffset.TryParse(timestamp, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out since)) throw new ArgumentException();
            cancellationToken.ThrowIfCancellationRequested();
            var token = ReadToken(environment ?? Environment.GetEnvironmentVariable, options.GetValueOrDefault("--config-file"));
            using var client = transport is null
                ? new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
                : new HttpClient(transport, disposeHandler: false);
            client.Timeout = TimeSpan.FromSeconds(60);
            using var request = new HttpRequestMessage(HttpMethod.Post, $"https://logfire-{region}.pydantic.dev/v2/query");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            request.Content = JsonContent.Create(new
            {
                sql = $"SELECT * FROM records WHERE trace_id = '{trace}' ORDER BY start_timestamp, span_id LIMIT {MaximumRecords}",
                min_timestamp = since.ToUniversalTime().ToString("O"), limit = MaximumRecords
            });
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!response.IsSuccessStatusCode) { await error.WriteLineAsync($"Logfire query failed (HTTP {(int)response.StatusCode})."); return 2; }
            if (response.Content.Headers.ContentLength > MaximumBytes) throw new InvalidDataException();
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var bytes = new MemoryStream(); var buffer = new byte[8192];
            int count;
            while ((count = await stream.ReadAsync(buffer, cancellationToken)) > 0)
            {
                if (bytes.Length + count > MaximumBytes) throw new InvalidDataException();
                bytes.Write(buffer, 0, count);
            }
            using var document = JsonDocument.Parse(bytes.ToArray());
            if (!document.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array) throw new InvalidDataException();
            if (data.GetArrayLength() >= MaximumRecords) { await error.WriteLineAsync("Trace reaches the record limit; no incomplete file was written."); return 2; }
            if (data.GetArrayLength() == 0) { await error.WriteLineAsync("Trace not found in the selected window."); return 3; }
            foreach (var row in data.EnumerateArray())
                if (!row.TryGetProperty("trace_id", out var id) || id.GetString() != trace) throw new InvalidDataException();
            var records = JsonNode.Parse(data.GetRawText());
            Clean(records, token, 0);
            var result = new JsonObject { ["trace_id"] = trace, ["records"] = records };
            var serialized = result.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
            temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
            await using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            await using (var writer = new StreamWriter(file))
                await writer.WriteAsync(serialized.AsMemory(), cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, destination, overwrite: false); temporary = null;
            await output.WriteLineAsync($"Downloaded {data.GetArrayLength()} records."); return 0;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { await error.WriteLineAsync("Download cancelled."); return 130; }
        catch (Exception e) when (e is ArgumentException or FormatException or IOException or InvalidDataException or UnauthorizedAccessException or JsonException or HttpRequestException or InvalidOperationException or OperationCanceledException or RegexMatchTimeoutException)
        { await error.WriteLineAsync("Trace download failed; check arguments, configuration, access and output location."); return 2; }
        finally { if (temporary is not null) { try { File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { } } }
    }

    private static string ReadToken(Func<string, string?> environment, string? config)
    {
        var token = environment("LOGFIRE_READ_TOKEN") ?? environment("Logfire__ReadToken");
        if (!string.IsNullOrWhiteSpace(token)) return token;
        if (config is null) throw new ArgumentException();
        using var document = JsonDocument.Parse(File.ReadAllText(config), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        var root = document.RootElement;
        if (root.TryGetProperty("Logfire", out var settings) && settings.TryGetProperty("ReadToken", out var direct) && !string.IsNullOrWhiteSpace(direct.GetString())) return direct.GetString()!;
        var candidates = new List<string>();
        if (root.TryGetProperty("profiles", out var profiles))
            foreach (var profile in profiles.EnumerateObject())
                if (profile.Value.TryGetProperty("environmentVariables", out var values))
                {
                    var found = values.TryGetProperty("LOGFIRE_READ_TOKEN", out var first) ? first.GetString()
                        : values.TryGetProperty("Logfire__ReadToken", out var second) ? second.GetString() : null;
                    if (!string.IsNullOrWhiteSpace(found)) candidates.Add(found);
                }
        return candidates.Count == 1 ? candidates[0] : throw new ArgumentException();
    }

    private static readonly Regex Credentials = new(@"(?i)\b(?:authorization\s*[:=]\s*(?:""[^""]*""|'[^']*'|(?:(?:basic|bearer)\s+)?[^\s,;]+)|(?:basic|bearer)\s+[^\s""',;]+|(?:password|passwd|pwd|token|secret|api[_-]?key)\s*[:=]\s*(?:""[^""]*""|'[^']*'|[^\s,;]+))", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, TimeSpan.FromSeconds(1));
    private static readonly Regex JsonKeys = new(@"(?<key>""(?:\\.|[^""\\])*"")\s*:", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, TimeSpan.FromSeconds(1));
    private static readonly Regex JsonEscapes = new(@"\\(?:u[0-9a-fA-F]{4}|[""\\/bfnrt])", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, TimeSpan.FromSeconds(1));

    private static string Text(string value, string token) => ContainsCredential(value, token, 0) ? "[REDACTED]" : value;

    private static bool ContainsCredential(string value, string token, int depth)
    {
        if (depth > 32) throw new InvalidDataException();
        if (value.Contains(token, StringComparison.Ordinal) || Credentials.IsMatch(value)) return true;
        foreach (Match match in JsonKeys.Matches(value))
        {
            string? key;
            try { key = JsonSerializer.Deserialize<string>(match.Groups["key"].Value); }
            catch (JsonException) { continue; }
            if (key is not null && Sensitive(key)) return true;
        }
        // Inspect one progressively decoded view, including bare escaped log fragments.
        // Never replace ordinary text with this view; only the detection result is used.
        var decoded = JsonEscapes.Replace(value, match => match.Value[1] switch
        {
            'u' => ((char)Convert.ToInt32(match.Value[2..], 16)).ToString(),
            'b' => ((char)8).ToString(), 'f' => ((char)12).ToString(),
            'n' => ((char)10).ToString(), 'r' => ((char)13).ToString(), 't' => ((char)9).ToString(),
            _ => match.Value[1].ToString()
        });
        return decoded != value && ContainsCredential(decoded, token, depth + 1);
    }
    private static bool Sensitive(string key)
    {
        var normalized = new string(key.Where(char.IsAsciiLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
        return normalized.Contains("password") || normalized.Contains("secret") || normalized.Contains("apikey")
            || new[] { "token", "authorization", "connectionstring", "credentials", "pwd", "passwd" }
                .Any(suffix => normalized.EndsWith(suffix, StringComparison.Ordinal));
    }
    private static void Clean(JsonNode? node, string token, int depth)
    {
        if (depth > 32) throw new InvalidDataException();
        if (node is JsonObject obj)
        {
            foreach (var pair in obj.ToArray())
            {
                if (Text(pair.Key, token) != pair.Key) throw new InvalidDataException();
                if (Sensitive(pair.Key)) obj[pair.Key] = "[REDACTED]";
                else if (pair.Value is JsonValue value && value.TryGetValue<string>(out var text)) obj[pair.Key] = CleanText(text, token, depth);
                else Clean(pair.Value, token, depth + 1);
            }
        }
        else if (node is JsonArray array)
            for (var i = 0; i < array.Count; i++)
                if (array[i] is JsonValue value && value.TryGetValue<string>(out var text)) array[i] = CleanText(text, token, depth);
                else Clean(array[i], token, depth + 1);
    }
    private static string CleanText(string text, string token, int depth)
    {
        if (depth > 32) throw new InvalidDataException();
        var trimmed = text.TrimStart();
        // Recognize a JSON value's opening grammar, not arbitrary brackets in log prefixes.
        if (!Regex.IsMatch(trimmed, "\\A(?:\"|\\{\\s*[\"}]|\\[\\s*(?:[\\[\\{\"\\]0-9-]|true\\b|false\\b|null\\b))",
            RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, TimeSpan.FromSeconds(1))) return Text(text, token);
        var encoded = System.Text.Encoding.UTF8.GetBytes(trimmed);
        var reader = new Utf8JsonReader(encoded, new JsonReaderOptions { MaxDepth = 32 });
        if (!JsonDocument.TryParseValue(ref reader, out var document)) throw new InvalidDataException();
        using (document)
        {
            string cleaned;
            bool changed;
            if (document.RootElement.ValueKind == JsonValueKind.String)
            {
                var original = document.RootElement.GetString()!;
                var replacement = CleanText(original, token, depth + 1);
                changed = replacement != original;
                cleaned = JsonSerializer.Serialize(replacement);
            }
            else
            {
                var original = JsonNode.Parse(document.RootElement.GetRawText())!;
                var replacement = original.DeepClone(); Clean(replacement, token, depth + 1);
                changed = !JsonNode.DeepEquals(original, replacement);
                cleaned = replacement.ToJsonString();
            }
            if (!changed) return Text(text, token);
            var suffix = System.Text.Encoding.UTF8.GetString(encoded.AsSpan((int)reader.BytesConsumed));
            return text[..(text.Length - trimmed.Length)] + cleaned + Text(suffix, token);
        }
    }
}
