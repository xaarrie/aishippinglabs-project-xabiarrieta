using System.Data.Common;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.BusinessLogic.Agents;
using ProjectTimeline.BusinessLogic.Agents.AgentModels;
using ProjectTimeline.DataAccessLogic;

namespace ProjectTimeline.UI.WebApi;

internal static class TimelineFactConversationEndpoints
{
    // Independent wire bound, including JSON escaping/whitespace; decoded history has smaller limits.
    private const int MaxBodyBytes = 262144;

    internal static void MapTimelineFactConversation(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/timelines/{id:guid}/entry-search", HandleAsync).RequireAuthorization();
    }

    private static async Task<IResult> HandleAsync(Guid id, HttpRequest request, ClaimsPrincipal user,
        TimelineFactInformationApplication service, CancellationToken ct)
    {
        if (user.Identity?.IsAuthenticated != true || !Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var actor))
            return Results.Unauthorized();
        try
        {
            if (request.ContentLength > MaxBodyBytes) return TooLarge();
            if (!request.HasJsonContentType())
                return Results.Json(new { code = "UnsupportedMediaType", error = "Provide an application/json request body." }, statusCode: 415);
            // Do not bind a DTO or parse JSON until the bounded read has completed. Unknown-length
            // streams are limited too; consume at most one byte beyond the declared wire ceiling.
            var buffer = new byte[MaxBodyBytes + 1];
            var length = 0;
            while (length < buffer.Length)
            {
                var read = await request.Body.ReadAsync(buffer.AsMemory(length), ct);
                if (read == 0) break;
                length += read;
            }
            if (length > MaxBodyBytes) return TooLarge();
            string question;
            JsonElement history;
            try
            {
                using var document = JsonDocument.Parse(buffer.AsMemory(0, length));
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object) return InvalidRequest();
                var properties = root.EnumerateObject().ToArray();
                if (properties.Length != 2 || properties.Count(x => x.Name == "question") != 1
                    || properties.Count(x => x.Name == "history") != 1
                    || root.GetProperty("question").ValueKind != JsonValueKind.String) return InvalidRequest();
                history = TimelineFactConversation.ValidateAndCopy(root.GetProperty("history"));
                question = root.GetProperty("question").GetString()!;
            }
            // JsonDocument decodes strings lazily: malformed UTF-8 or lone surrogate escapes
            // can throw here after parsing succeeded. Never normalize service/provider failures.
            catch (InvalidOperationException) { return InvalidRequest(); }
            return Results.Ok(await service.SearchConversationAsync(id, actor, question, history, ct));
        }
        catch (JsonException) { return InvalidRequest(); }
        catch (UnauthorizedAccessException) { return Results.Forbid(); }
        catch (KeyNotFoundException) { return Results.NotFound(); }
        catch (ArgumentException e) when (e.ParamName == "history")
        { return Results.BadRequest(new { code = "InvalidHistory", error = "Provide bounded completed user/assistant pairs with only role and content." }); }
        catch (ArgumentException)
        { return Results.BadRequest(new { code = "InvalidQuestion", error = "Provide searchable text of at most 300 characters." }); }
        catch (TimelineFactConflictException)
        { return Results.Conflict(new { code = "EvidenceChanged", error = "Fact state changed. Refresh and search again." }); }
        catch (DbUpdateConcurrencyException)
        { return Results.Conflict(new { code = "EvidenceChanged", error = "Fact state changed. Refresh and search again." }); }
        catch (DbException)
        { return Results.Conflict(new { code = "StorageUnavailable", error = "Fact search storage is unavailable; deployment may be pending." }); }
        catch (TimelineFactInformationTimeoutException)
        { return Results.Json(new { code = "ResearchDeadlineExceeded", error = "Fact research timed out. Retry later." }, statusCode: 504); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        { return Results.Json(new { code = "RequestCanceled", error = "Fact research canceled." }, statusCode: 499); }
        catch (TimelineFactBudgetExceededException)
        { return Results.Json(new { code = "BudgetExceeded", error = "Fact evidence budget exceeded." }, statusCode: 502); }
        catch (TimelineFactInformationSynthesisException)
        { return Results.Json(new { code = "InvalidResearchAnswer", error = "Fact answer unavailable. Retry later." }, statusCode: 502); }
    }

    private static IResult TooLarge() => Results.Json(new { code = "RequestTooLarge", error = "Request body exceeds 262144 bytes." }, statusCode: 413);
    private static IResult InvalidRequest() => Results.BadRequest(new { code = "InvalidRequest", error = "Provide exactly question (string) and history (array) as JSON properties." });
}
