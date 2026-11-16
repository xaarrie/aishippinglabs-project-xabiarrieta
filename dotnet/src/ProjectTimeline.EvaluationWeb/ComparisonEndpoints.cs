using System.Globalization;
using Microsoft.AspNetCore.Antiforgery;
using ProjectTimeline.Evaluation;

namespace ProjectTimeline.EvaluationWeb;

public sealed class AnnotationRequest
{
    public required string File { get; init; }
    public required string Version { get; init; }
    public required int Number { get; init; }
    public required string JudgeType { get; init; }
    public string? Rating { get; init; }
    public string? Correction { get; init; }
    public required string Explanation { get; init; }

    public EvaluationAnnotationEdit ToEdit()
    {
        if (string.IsNullOrWhiteSpace(Version) || Explanation is null || Number <= 0)
            throw new ArgumentException("A version, positive Number and non-null Explanation are required.");
        return JudgeType switch
        {
            "Human" when Correction is null => new HumanRatingEdit(Number, ParseRating(Rating), Explanation),
            "LLM" when Rating is null => new LlmCorrectionEdit(Number, ParseRating(Correction), Explanation),
            _ => throw new ArgumentException("Edit Human Rating or LLM Correction only; JudgeType must be Human or LLM.")
        };
    }

    private static EvaluationRating? ParseRating(string? value) => value switch
    {
        null or "" => null,
        "Good" => EvaluationRating.Good,
        "Bad" => EvaluationRating.Bad,
        _ => throw new ArgumentException("Rating and Correction must be Good, Bad or null.")
    };
}

internal static class ComparisonEndpoints
{
    public static void Map(WebApplication app, RootedFiles files)
    {
        app.MapGet("/api/session", (HttpContext context, IAntiforgery antiforgery) =>
            Results.Json(new { token = antiforgery.GetAndStoreTokens(context).RequestToken }));

        app.MapGet("/api/directory", (HttpRequest request) =>
            Results.Json(files.List(request.Query["path"].ToString())));

        app.MapGet("/api/snapshot", async (HttpRequest request, CancellationToken ct) =>
        {
            var relative = request.Query["file"].ToString();
            var store = new EvaluationFileStore(files.ExistingJsonl(relative));
            return Snapshot(relative, await store.ReadAsync(ct));
        });

        // Bind JSON only after explicit antiforgery validation. No raw entry/response editing endpoint exists.
        app.MapPost("/api/annotations", async (HttpContext context, IAntiforgery antiforgery, CancellationToken ct) =>
        {
            await antiforgery.ValidateRequestAsync(context);
            if (!context.Request.HasJsonContentType()) return ComparisonHost.Error(415, "Use application/json.");
            var request = await context.Request.ReadFromJsonAsync<AnnotationRequest>(ct)
                ?? throw new ArgumentException("An annotation request is required.");
            var edit = request.ToEdit();
            var store = new EvaluationFileStore(files.ExistingJsonl(request.File));
            return Snapshot(request.File, await store.EditAnnotationAsync(edit, request.Version, ct));
        });
    }

    private static IResult Snapshot(string file, EvaluationSnapshot snapshot) => Results.Json(new
    {
        file,
        snapshot.Version,
        entries = snapshot.Entries.Select(entry => new
        {
            date = entry.Date.ToString("yyyyMMdd-HH:mm:ss", CultureInfo.InvariantCulture),
            entry.Number,
            entry.Question,
            entry.Category,
            entry.ScenarioType,
            judgeType = entry.JudgeType.ToString(),
            rating = entry.Rating?.ToString(),
            correction = entry.Correction?.ToString(),
            entry.Explanation,
            entry.Input,
            entry.Response
        })
    });
}
