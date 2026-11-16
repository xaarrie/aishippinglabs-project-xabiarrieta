using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.DataProtection;

namespace ProjectTimeline.EvaluationWeb;

public static class ComparisonHost
{
    public const string CsrfHeader = "X-Evaluation-CSRF";

    public static WebApplication Create(ComparisonOptions options, Action<IWebHostBuilder>? configure = null)
    {
        if (options.Port is < 1 or > 65535) throw new ArgumentException("Invalid port.");
        var files = new RootedFiles(options.Root);
        // No appsettings, environment configuration, user secrets, production services or static directory.
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(ComparisonHost).Assembly.FullName,
            EnvironmentName = "Production"
        });
        builder.WebHost.UseKestrel(server =>
        {
            server.Listen(IPAddress.Loopback, options.Port);
            server.Limits.MaxRequestBodySize = 1024 * 1024;
        });
        configure?.Invoke(builder.WebHost);
        builder.Services.AddRouting();
        builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
        builder.Services.AddAntiforgery(settings =>
        {
            settings.HeaderName = CsrfHeader;
            settings.Cookie.Name = "EvaluationComparison.Csrf";
            settings.Cookie.HttpOnly = true;
            settings.Cookie.SameSite = SameSiteMode.Strict;
            settings.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        });
        builder.Services.ConfigureHttpJsonOptions(settings =>
        {
            settings.SerializerOptions.UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow;
            settings.SerializerOptions.PropertyNameCaseInsensitive = false;
        });
        var app = builder.Build();
        app.Use(async (context, next) =>
        {
            SetHeaders(context.Response);
            var refusal = CheckAuthority(context, options.Port);
            if (refusal is not null)
            {
                await refusal.ExecuteAsync(context);
                return;
            }
            try { await next(context); }
            catch (Exception exception) when (!context.Response.HasStarted && ErrorResult(exception) is not null)
            {
                await ErrorResult(exception)!.ExecuteAsync(context);
            }
        });
        MapAsset(app, "/", "index.html", "text/html; charset=utf-8");
        MapAsset(app, "/app.mjs", "app.mjs", "text/javascript; charset=utf-8");
        MapAsset(app, "/state.mjs", "state.mjs", "text/javascript; charset=utf-8");
        MapAsset(app, "/input.mjs", "input.mjs", "text/javascript; charset=utf-8");
        MapAsset(app, "/styles.css", "styles.css", "text/css; charset=utf-8");
        ComparisonEndpoints.Map(app, files);
        return app;
    }

    private static IResult? CheckAuthority(HttpContext context, int port)
    {
        var request = context.Request;
        if (context.Connection.RemoteIpAddress is { } remote && !IPAddress.IsLoopback(remote))
            return Error(403, "Only loopback clients are allowed.");
        if (request.Host.Port != port || request.Host.Host is not ("localhost" or "127.0.0.1" or "[::1]"))
            return Error(400, "Use the configured loopback host and port.");
        if (request.Scheme != "http") return Error(400, "Use the local HTTP endpoint.");
        var origin = request.Headers.Origin;
        var mutation = !HttpMethods.IsGet(request.Method) && !HttpMethods.IsHead(request.Method);
        var expectedOrigin = "http://" + request.Host.ToUriComponent();
        if ((mutation || origin.Count > 0) &&
            (origin.Count != 1 || !string.Equals(origin[0], expectedOrigin, StringComparison.Ordinal)))
            return Error(403, "A same-origin request is required.");
        if (request.Headers["Sec-Fetch-Site"].ToString() == "cross-site")
            return Error(403, "Cross-site requests are not allowed.");
        return null;
    }

    private static void SetHeaders(HttpResponse response)
    {
        response.Headers.CacheControl = "no-store";
        response.Headers.ContentSecurityPolicy = "default-src 'none'; script-src 'self'; style-src 'self'; connect-src 'self'; base-uri 'none'; frame-ancestors 'none'; form-action 'none'; object-src 'none'";
        response.Headers.XContentTypeOptions = "nosniff";
        response.Headers["Referrer-Policy"] = "no-referrer";
        response.Headers["Cross-Origin-Resource-Policy"] = "same-origin";
        response.Headers["X-Frame-Options"] = "DENY";
    }

    private static void MapAsset(WebApplication app, string route, string resource, string contentType)
    {
        var name = typeof(ComparisonHost).Namespace + ".Assets." + resource;
        app.MapGet(route, () => Results.Stream(
            typeof(ComparisonHost).Assembly.GetManifestResourceStream(name)
                ?? throw new InvalidOperationException("Missing embedded asset."), contentType));
    }

    internal static IResult Error(int status, string message) => Results.Json(new { error = message }, statusCode: status);

    private static IResult? ErrorResult(Exception exception) => exception switch
    {
        Evaluation.EvaluationConcurrencyException => Error(409, "File changed. Reload latest while retaining drafts, then explicitly retry."),
        AntiforgeryValidationException => Error(400, "Antiforgery validation failed. Refresh the session and retry."),
        JsonException or BadHttpRequestException => Error(400, "Invalid annotation JSON request."),
        ArgumentException => Error(400, exception.Message),
        FileNotFoundException or DirectoryNotFoundException or KeyNotFoundException => Error(404, "Selected file, directory or entry no longer exists."),
        FormatException => Error(422, "Invalid evaluation JSONL. " + exception.Message),
        UnauthorizedAccessException => Error(403, "Access denied to the selected file or directory."),
        IOException => Error(503, "File access failed. Drafts have not been discarded; check access and retry."),
        _ => null
    };
}
