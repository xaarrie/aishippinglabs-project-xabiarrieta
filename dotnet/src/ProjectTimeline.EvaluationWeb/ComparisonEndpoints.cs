using System.Globalization;
using Microsoft.AspNetCore.Antiforgery;
using ProjectTimeline.Evaluation;

namespace ProjectTimeline.EvaluationWeb;

/// <summary>Represents the wire payload for editing one annotation in a versioned evaluation file.</summary>
public sealed class AnnotationRequest
{
    /// <summary>Gets the selected JSONL path relative to the configured root.</summary>
    public required string File { get; init; }

    /// <summary>Gets the file version the client expects to edit.</summary>
    public required string Version { get; init; }

    /// <summary>Gets the positive entry number shared by the two judge types.</summary>
    public required int Number { get; init; }

    /// <summary>Gets the judge type that determines which field can be edited.</summary>
    public required string JudgeType { get; init; }

    /// <summary>Gets the proposed Human rating; null or empty clears it on a Human edit.</summary>
    public string? Rating { get; init; }

    /// <summary>Gets the proposed LLM correction; null or empty clears it on an LLM edit.</summary>
    public string? Correction { get; init; }

    /// <summary>Gets the replacement explanation for the selected entry.</summary>
    public required string Explanation { get; init; }

    /// <summary>Validates the judge-specific payload and converts it to the corresponding domain edit.</summary>
    public EvaluationAnnotationEdit ToEdit()
    {
        if (string.IsNullOrWhiteSpace(Version) || Explanation is null || Number <= 0)
            throw new ArgumentException("A version, positive Number and non-null Explanation are required.");

        // The other judge's field must be absent or null, even when clearing the editable field.
        return JudgeType switch
        {
            "Human" when Correction is null => new HumanRatingEdit(Number, ParseRating(Rating), Explanation),
            "LLM" when Rating is null => new LlmCorrectionEdit(Number, ParseRating(Correction), Explanation),
            _ => throw new ArgumentException("Edit Human Rating or LLM Correction only; JudgeType must be Human or LLM.")
        };
    }

    /// <summary>Parses the allowed rating literals, treating null and empty as a cleared value.</summary>
    private static EvaluationRating? ParseRating(string? value) => value switch
    {
        null or "" => null,
        "Good" => EvaluationRating.Good,
        "Bad" => EvaluationRating.Bad,
        _ => throw new ArgumentException("Rating and Correction must be Good, Bad or null.")
    };
}

/// <summary>Defines the local comparison API for listing files, reading snapshots, and saving annotations.</summary>
internal static class ComparisonEndpoints
{
    /// <summary>Registers the session, directory, snapshot, and protected annotation routes.</summary>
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
            if (!context.Request.HasJsonContentType())
                return ComparisonHost.Error(415, "Use application/json.");

            var request = await context.Request.ReadFromJsonAsync<AnnotationRequest>(ct)
                ?? throw new ArgumentException("An annotation request is required.");
            var edit = request.ToEdit();
            var store = new EvaluationFileStore(files.ExistingJsonl(request.File));
            // Use the client's version to reject edits based on an out-of-date snapshot.
            return Snapshot(request.File, await store.EditAnnotationAsync(edit, request.Version, ct));
        });
    }

    /// <summary>Projects a snapshot to the browser's JSON shape, including the version for the next save.</summary>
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
