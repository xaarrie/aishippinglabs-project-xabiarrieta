using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.OData;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OData.Edm;
using Microsoft.OData.ModelBuilder;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.DataAccessLogic;
using ProjectTimeline.Database;
using ProjectTimeline.UI.WebApi;

// The runtime image includes dotnet, so its own executable can probe without curl or a shell client.
if (args.Length == 1 && args[0] == "--health-probe")
{
    try
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
        using var response = await client.GetAsync("http://127.0.0.1:8080/health/ready");
        Environment.ExitCode = response.IsSuccessStatusCode ? 0 : 1;
    }
    catch { Environment.ExitCode = 1; }
    return;
}

var builder = WebApplication.CreateBuilder(args);
LogfireDevelopmentStartup.Configure(builder.Environment.EnvironmentName);
builder.Services.AddLogfireTelemetry(builder.Configuration, builder.Environment);
var connection = builder.Configuration.GetConnectionString("ProjectTimeline")
    ?? "Host=localhost;Database=projecttimeline;Username=postgres";
var jwtKey = builder.Configuration["Authentication:SigningKey"]
    ?? throw new InvalidOperationException("Authentication:SigningKey must be configured for local startup.");
builder.Services.AddDbContext<ProjectTimelineDbContext>(
    o => o.UseNpgsql(connection, npgsql => npgsql.MigrationsAssembly("ProjectTimeline.Database")));
builder.Services.AddScoped<TimelineService>();
builder.Services.AddTimelineFacts(builder.Configuration);
// Search shares the host telemetry policy and resolves its embedding provider only on demand.
builder.Services.AddScoped<TimelineFactInformationApplication>(sp => new(
    sp.GetRequiredService<ProjectTimelineDbContext>(),
    telemetryOptions: sp.GetRequiredService<ProjectTimeline.BusinessLogic.Agents.Framework.AgentTelemetryOptions>(),
    embeddingClient: TimelineFactSearchEmbeddingClient.Create(
        builder.Configuration,
        sp.GetRequiredService<ProjectTimeline.BusinessLogic.Agents.Framework.AgentTelemetryOptions>())));
builder.Services.AddScoped<ProjectService>();
builder.Services.AddScoped<ProjectTimelineProvisioning>();
builder.Services.AddScoped<RecoveryService>();
builder.Services.AddScoped<ProjectAuthorization>();
builder.Services.AddScoped<IAuthorizationHandler, CurrentUserAdminHandler>();
builder.Services.AddScoped<IMergeReviewService, MergeReviewService>();
builder.Services.AddSingleton<IRecoveryOutbox, FileRecoveryOutbox>();
builder.Services.AddSingleton<ArtifactStorage>();
builder.Services.AddScoped<EntryDocumentService>();

// Configure the query surface and the bearer claims used by downstream authorization.
builder.Services.AddControllers()
    .AddOData(o => o.AddRouteComponents("odata", GetEdmModel()).Select().Filter().OrderBy().Count().SetMaxTop(100));
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(o => o.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuer = false,
        ValidateAudience = false,
        ValidateIssuerSigningKey = true,
        IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey)),
        RoleClaimType = ClaimTypes.Role,
        NameClaimType = ClaimTypes.NameIdentifier,
        ValidateLifetime = true
    });
builder.Services.AddAuthorization(o => o.AddPolicy(
    "Admin", p => p.RequireAuthenticatedUser().AddRequirements(new AdminRequirement())));
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p.AllowAnyOrigin().AllowAnyHeader().AllowAnyMethod()));

var app = builder.Build();
app.UseTimelineFactBodyBounds();
app.UseCors();
app.UseDefaultFiles();
app.UseStaticFiles();
app.UseRouting();
app.UseAuthentication();
app.Use(async (context, next) =>
{
    if (context.User.Identity?.IsAuthenticated == true
        && Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
    {
        // Recheck the account and replace token roles before authorization evaluates the request.
        var db = context.RequestServices.GetRequiredService<ProjectTimelineDbContext>();
        var current = await db.Users.AsNoTracking().Include(x => x.UserRole)
            .SingleOrDefaultAsync(x => x.Id == userId && x.IsActive);
        if (current is null)
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        var identity = (ClaimsIdentity)context.User.Identity;
        foreach (var claim in identity.FindAll(ClaimTypes.Role).ToList())
            identity.RemoveClaim(claim);
        identity.AddClaim(new Claim(ClaimTypes.Role, current.UserRole.RoleName));
    }
    await next();
});
app.UseAuthorization();
app.MapControllers();

using (var scope = app.Services.CreateScope())
{
    try
    {
        // Finish schema migration and seeding before the host starts serving requests.
        var db = scope.ServiceProvider.GetRequiredService<ProjectTimelineDbContext>();
        var password = builder.Configuration["PROJECT_TIMELINE_ADMIN_PASSWORD"];
        await DatabaseSetup.MigrateAndSeedAsync(
            db, string.IsNullOrWhiteSpace(password) ? null : PasswordService.Hash(password));
        await DemoDataBootstrap.SeedAsync(db,
            builder.Configuration.GetValue("PROJECT_TIMELINE_DEMO", false), CancellationToken.None);
    }
    catch
    {
        // Do not log connection/provider details or serve a fact flow over an incomplete schema.
        app.Logger.LogCritical("Database initialization failed. Deployment pending: verify schema and official pgvector installation before startup.");
        throw new InvalidOperationException("Database initialization failed; schema deployment is required before serving requests.");
    }
}

app.MapGet("/health/ready", ContainerReadiness.CheckAsync).AllowAnonymous();

app.MapPost("/api/auth/login", async (LoginRequest request, ProjectTimelineDbContext db) =>
{
    var user = await db.Users.Include(x => x.UserRole)
        .SingleOrDefaultAsync(x => x.Email == request.Email.Trim().ToLowerInvariant() && x.IsActive);
    if (user is null || !PasswordService.Verify(request.Password, user.PasswordHash))
        return Results.Unauthorized();

    var claims = new List<Claim>
    {
        new(ClaimTypes.NameIdentifier, user.Id.ToString()),
        new(ClaimTypes.Email, user.Email)
    };
    claims.Add(new Claim(ClaimTypes.Role, user.UserRole.RoleName));
    // Issue a signed, time-limited token only after verifying the active account's password.
    var token = new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
        claims: claims,
        expires: DateTime.UtcNow.AddHours(8),
        signingCredentials: new SigningCredentials(
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey)), SecurityAlgorithms.HmacSha256)));
    return Results.Ok(new { token, user = ApiMappers.ToDto(user) });
});

app.MapPost("/api/auth/recovery", async (RecoveryRequest request, RecoveryService recovery, CancellationToken ct) =>
{
    // Use the same success message whether or not the account exists.
    await recovery.RequestAsync(request.Email, ct);
    return Results.Ok(new { message = "If the account exists, recovery instructions were delivered through the configured local recovery channel." });
});

app.MapPost("/api/auth/recovery/reset", async (RecoveryResetRequest request, RecoveryService recovery, CancellationToken ct) =>
    await recovery.ResetAsync(request.Token, request.NewPassword, ct)
        ? Results.Ok(new { message = "Password reset completed." })
        : Results.BadRequest(new { error = "The recovery token is invalid, expired, or already used." }));

app.MapGet("/api/me", async (ClaimsPrincipal principal, ProjectTimelineDbContext db) =>
{
    var id = UserId(principal);
    var u = await db.Users.Include(x => x.UserRole).SingleOrDefaultAsync(x => x.Id == id);
    return u is null ? Results.NotFound() : Results.Ok(ApiMappers.ToDto(u));
}).RequireAuthorization();

app.MapPut("/api/me", async (UpdateProfileRequest request, ClaimsPrincipal principal, ProjectTimelineDbContext db) =>
{
    if (string.IsNullOrWhiteSpace(request.DisplayName) || request.DisplayName.Trim().Length > 160)
        return Results.BadRequest(new { error = "Display name is required and must be at most 160 characters." });
    var u = await db.Users.FindAsync(UserId(principal));
    if (u is null)
        return Results.NotFound();

    u.DisplayName = request.DisplayName.Trim();
    // A missing or blank password leaves the stored password unchanged.
    if (!string.IsNullOrWhiteSpace(request.Password))
        u.PasswordHash = PasswordService.Hash(request.Password);
    await db.SaveChangesAsync();
    return Results.Ok(new { u.Id, u.Email, u.DisplayName });
}).RequireAuthorization();

// Account administration uses the named policy; selectable roles come from the role catalog.
app.MapGet("/api/admin/roles", async (ProjectTimelineDbContext db) => Results.Ok(await db.UserRoles.AsNoTracking()
    .Where(x => RoleCatalog.SelectableCodes.Contains(x.RoleName))
    .OrderBy(x => x.RoleName)
    .Select(x => ApiMappers.ToDto(x))
    .ToListAsync())).RequireAuthorization("Admin");

app.MapGet("/api/admin/users", async (ProjectTimelineDbContext db) => Results.Ok(await db.Users
    .Include(x => x.UserRole)
    .Select(x => ApiMappers.ToDto(x))
    .ToListAsync())).RequireAuthorization("Admin");

app.MapGet("/api/admin/users/{id:guid}", async (Guid id, ProjectTimelineDbContext db) =>
{
    var u = await db.Users.AsNoTracking().Include(x => x.UserRole).SingleOrDefaultAsync(x => x.Id == id);
    return u is null ? Results.NotFound() : Results.Ok(ApiMappers.ToDto(u));
}).RequireAuthorization("Admin");

app.MapPost("/api/admin/users", async (CreateUserRequest r, ProjectTimelineDbContext db) =>
{
    var role = await db.UserRoles.SingleOrDefaultAsync(x => x.Id == r.IDUserRole && RoleCatalog.SelectableCodes.Contains(x.RoleName));
    if (role is null)
        return Results.BadRequest(new { error = "The selected user role is invalid." });
    if (string.IsNullOrWhiteSpace(r.Email) || string.IsNullOrWhiteSpace(r.Password)
        || await db.Users.AnyAsync(x => x.Email == r.Email.ToLower()))
        return Results.BadRequest(new { error = "Email must be unique and password is required." });

    var u = new User
    {
        Email = r.Email.Trim().ToLowerInvariant(),
        DisplayName = r.DisplayName.Trim(),
        PasswordHash = PasswordService.Hash(r.Password),
        IsActive = r.IsActive,
        IDUserRole = role.Id,
        UserRole = role
    };
    db.Users.Add(u);
    await db.SaveChangesAsync();
    return Results.Created($"/api/admin/users/{u.Id}", ApiMappers.ToDto(u));
}).RequireAuthorization("Admin");

app.MapPut("/api/admin/users/{id:guid}", async (Guid id, UpdateUserRequest r, ProjectTimelineDbContext db) =>
{
    var u = await db.Users.Include(x => x.UserRole).SingleOrDefaultAsync(x => x.Id == id);
    if (u is null)
        return Results.NotFound();
    var role = await db.UserRoles.SingleOrDefaultAsync(x => x.Id == r.IDUserRole && RoleCatalog.SelectableCodes.Contains(x.RoleName));
    if (role is null)
        return Results.BadRequest(new { error = "The selected user role is invalid." });

    u.DisplayName = r.DisplayName.Trim();
    u.IsActive = r.IsActive;
    if (!string.IsNullOrWhiteSpace(r.Password))
        u.PasswordHash = PasswordService.Hash(r.Password);
    u.IDUserRole = role.Id;
    u.UserRole = role;
    await db.SaveChangesAsync();
    return Results.Ok(ApiMappers.ToDto(u));
}).RequireAuthorization("Admin");

app.MapDelete("/api/admin/users/{id:guid}", async (Guid id, ProjectTimelineDbContext db) =>
{
    var u = await db.Users.FindAsync(id);
    if (u is null)
        return Results.NotFound();

    // Deactivate the account instead of deleting its record and references.
    u.IsActive = false;
    await db.SaveChangesAsync();
    return Results.NoContent();
}).RequireAuthorization("Admin");

app.MapGet("/api/projects", async (ClaimsPrincipal principal, ProjectTimelineDbContext db) =>
{
    var id = UserId(principal);
    // Non-admins see only projects they own or participate in.
    var q = IsAdmin(principal)
        ? db.Projects.AsNoTracking()
        : db.Projects.AsNoTracking().Where(p => p.OwnerId == id || p.Participants.Any(x => x.UserId == id));
    return Results.Ok(await q.Select(x => new ProjectDto(
        x.Id, x.Code, x.Name, x.Description, x.OwnerId, x.Owner.DisplayName, x.PrimaryTimelineId, x.CreatedAtUtc, x.UpdatedAtUtc))
        .ToListAsync());
}).RequireAuthorization();

app.MapGet("/api/projects/{id:guid}", async (
    Guid id, ClaimsPrincipal principal, ProjectTimelineDbContext db, ProjectAuthorization authorization) =>
{
    if (!await authorization.CanReadAsync(id, UserId(principal), IsAdmin(principal)))
        return Results.Forbid();

    var project = await db.Projects.AsNoTracking().Include(x => x.Owner).SingleOrDefaultAsync(x => x.Id == id);
    return project is null ? Results.NotFound() : Results.Ok(ApiMappers.ToDto(project));
}).RequireAuthorization();

app.MapPost("/api/projects", async (CreateProjectRequest r, ClaimsPrincipal p, ProjectService service, CancellationToken ct) =>
{
    try
    {
        // Let the service create the project and its related state together.
        var x = await service.CreateAsync(UserId(p), r.Code, r.Name, r.Description, ct);
        return Results.Created($"/api/projects/{x.Id}", ApiMappers.ToDto(x));
    }
    catch (Exception e) when (e is ArgumentException or DbUpdateException)
    {
        return Results.BadRequest(new { error = e.Message });
    }
}).RequireAuthorization();

app.MapProjectTimelines();

app.MapDelete("/api/projects/{id:guid}", async (
    Guid id, ClaimsPrincipal p, ProjectTimelineDbContext db, ProjectAuthorization authorization) =>
{
    if (!await authorization.CanManageAsync(id, UserId(p), IsAdmin(p)))
        return Results.Forbid();
    var x = await db.Projects.FindAsync(id);
    if (x is null)
        return Results.NotFound();

    db.Projects.Remove(x);
    await db.SaveChangesAsync();
    return Results.NoContent();
}).RequireAuthorization();

app.MapGet("/api/projects/{id:guid}/collaborator-users", async (
    Guid id, ClaimsPrincipal p, ProjectTimelineDbContext db, ProjectAuthorization authorization) =>
{
    if (!await authorization.CanManageAsync(id, UserId(p), IsAdmin(p)))
        return Results.Forbid();

    return Results.Ok(await db.Users.AsNoTracking()
        .Where(x => x.IsActive)
        .OrderBy(x => x.DisplayName)
        .Select(x => new CollaboratorUserDto(x.Id, x.Email, x.DisplayName))
        .ToListAsync());
}).RequireAuthorization();

app.MapPost("/api/projects/{id:guid}/participants", async (
    Guid id, AddParticipantRequest r, ClaimsPrincipal p, ProjectTimelineDbContext db, ProjectAuthorization authorization) =>
{
    if (!await authorization.CanManageAsync(id, UserId(p), IsAdmin(p)))
        return Results.Forbid();
    var u = await db.Users.SingleOrDefaultAsync(x => x.Id == r.UserId && x.IsActive);
    if (u is null || r.ProjectRoleName is not ("Creator" or "Reviewer" or "Contributor"))
        return Results.BadRequest(new { error = "User or project role is invalid." });
    if (await db.ProjectParticipants.AnyAsync(x => x.ProjectId == id && x.UserId == u.Id))
        return Results.Conflict();

    // A project role is separate from the user's global account role.
    db.ProjectParticipants.Add(new ProjectParticipant
    {
        ProjectId = id,
        UserId = u.Id,
        ProjectRoleName = r.ProjectRoleName,
        IsInvited = false
    });
    await db.SaveChangesAsync();
    return Results.Ok();
}).RequireAuthorization();

app.MapGet("/api/projects/{id:guid}/participants", async (
    Guid id, ClaimsPrincipal p, ProjectTimelineDbContext db, ProjectAuthorization authorization) =>
{
    if (!await authorization.CanReadAsync(id, UserId(p), IsAdmin(p)))
        return Results.Forbid();

    return Results.Ok(await db.ProjectParticipants.AsNoTracking()
        .Where(x => x.ProjectId == id)
        .Select(x => new ParticipantDto(x.Id, x.ProjectId, x.UserId, x.User.Email, x.User.DisplayName, x.ProjectRoleName))
        .ToListAsync());
}).RequireAuthorization();

app.MapPut("/api/projects/{projectId:guid}/participants/{participantId:guid}", async (
    Guid projectId, Guid participantId, UpdateParticipantRequest r, ClaimsPrincipal p,
    ProjectTimelineDbContext db, ProjectAuthorization authorization) =>
{
    if (!await authorization.CanManageAsync(projectId, UserId(p), IsAdmin(p))
        || r.ProjectRoleName is not ("Creator" or "Reviewer" or "Contributor"))
        return Results.Forbid();
    var x = await db.ProjectParticipants.SingleOrDefaultAsync(x => x.Id == participantId && x.ProjectId == projectId);
    if (x is null)
        return Results.NotFound();

    x.ProjectRoleName = r.ProjectRoleName;
    await db.SaveChangesAsync();
    return Results.Ok();
}).RequireAuthorization();

app.MapDelete("/api/projects/{projectId:guid}/participants/{participantId:guid}", async (
    Guid projectId, Guid participantId, ClaimsPrincipal p, ProjectTimelineDbContext db, ProjectAuthorization authorization) =>
{
    if (!await authorization.CanManageAsync(projectId, UserId(p), IsAdmin(p)))
        return Results.Forbid();
    var x = await db.ProjectParticipants.Include(x => x.Project)
        .SingleOrDefaultAsync(x => x.Id == participantId && x.ProjectId == projectId);
    if (x is null)
        return Results.NotFound();
    // Apply the owner's collaborator protection before removing the scoped participant.
    if (!ProjectService.CanRemoveParticipant(x.Project, x))
        return Results.Conflict(new { error = "The current project owner cannot be removed as a collaborator." });

    db.ProjectParticipants.Remove(x);
    await db.SaveChangesAsync();
    return Results.NoContent();
}).RequireAuthorization();

app.MapGet("/api/projects/{id:guid}/timelines", async (
    Guid id, ClaimsPrincipal p, ProjectTimelineDbContext db, ProjectAuthorization authorization) =>
{
    if (!await authorization.CanReadAsync(id, UserId(p), IsAdmin(p)))
        return Results.Forbid();

    return Results.Ok(await db.Timelines.AsNoTracking()
        .Where(x => x.ProjectId == id)
        .Select(x => new TimelineDto(x.Id, x.ProjectId, x.Code, x.Name, x.Project.Code, x.Project.Name, x.CreatedAtUtc, x.UpdatedAtUtc))
        .ToListAsync());
}).RequireAuthorization();

app.MapGet("/api/timelines", async (ClaimsPrincipal p, ProjectTimelineDbContext db) =>
{
    var userId = UserId(p);
    var administrator = IsAdmin(p);
    var query = db.Timelines.AsNoTracking().Where(x =>
        administrator || x.Project.OwnerId == userId || x.Project.Participants.Any(y => y.UserId == userId));
    return Results.Ok(await query.Select(x => new
    {
        x.Id,
        x.ProjectId,
        x.Code,
        x.Name,
        x.CreatedAtUtc,
        x.UpdatedAtUtc,
        ProjectCode = x.Project.Code,
        ProjectName = x.Project.Name
    }).ToListAsync());
}).RequireAuthorization();

app.MapPost("/api/projects/{id:guid}/timelines", async (
    Guid id, CreateTimelineRequest r, ClaimsPrincipal p, ProjectTimelineDbContext db, ProjectAuthorization authorization) =>
{
    if (!await authorization.CanWriteAsync(id, UserId(p), IsAdmin(p)))
        return Results.Forbid();
    var project = await db.Projects.SingleOrDefaultAsync(x => x.Id == id);
    if (project is null)
        return Results.NotFound();

    var x = new Timeline
    {
        ProjectId = id,
        Project = project,
        Code = r.Code.Trim().ToUpperInvariant(),
        Name = r.Name.Trim()
    };
    // Validate the normalized values that would actually be stored.
    if (x.Code.Length is < 1 or > 32 || x.Name.Length is < 1 or > 160)
        return Results.BadRequest();
    db.Timelines.Add(x);
    await db.SaveChangesAsync();
    return Results.Created($"/api/timelines/{x.Id}", ApiMappers.ToDto(x));
}).RequireAuthorization();

app.MapGet("/api/timelines/{id:guid}", async (
    Guid id, ClaimsPrincipal p, ProjectTimelineDbContext db, ProjectAuthorization authorization) =>
{
    var timeline = await db.Timelines.AsNoTracking().Include(x => x.Project).SingleOrDefaultAsync(x => x.Id == id);
    if (timeline is null)
        return Results.NotFound();
    if (!await authorization.CanReadAsync(timeline.ProjectId, UserId(p), IsAdmin(p)))
        return Results.Forbid();
    return Results.Ok(ApiMappers.ToDto(timeline));
}).RequireAuthorization();

app.MapPut("/api/timelines/{id:guid}", async (
    Guid id, UpdateTimelineRequest r, ClaimsPrincipal p, ProjectTimelineDbContext db, ProjectAuthorization authorization) =>
{
    var x = await db.Timelines.FindAsync(id);
    if (x is null)
        return Results.NotFound();
    if (!await authorization.CanWriteAsync(x.ProjectId, UserId(p), IsAdmin(p)))
        return Results.Forbid();

    x.Name = r.Name.Trim();
    await db.SaveChangesAsync();
    return Results.Ok(ApiMappers.ToDto(x));
}).RequireAuthorization();

app.MapDelete("/api/timelines/{id:guid}", async (
    Guid id, ClaimsPrincipal p, ProjectTimelineDbContext db, ProjectAuthorization authorization) =>
{
    var x = await db.Timelines.FindAsync(id);
    if (x is null)
        return Results.NotFound();
    if (!await authorization.CanWriteAsync(x.ProjectId, UserId(p), IsAdmin(p)))
        return Results.Forbid();

    db.Timelines.Remove(x);
    await db.SaveChangesAsync();
    return Results.NoContent();
}).RequireAuthorization();

app.MapGet("/api/timelines/{id:guid}/entries", async (
    Guid id, ClaimsPrincipal p, ProjectTimelineDbContext db, ProjectAuthorization authorization) =>
{
    var project = await db.Timelines.Where(x => x.Id == id).Select(x => x.ProjectId).SingleOrDefaultAsync();
    if (project == Guid.Empty || !await authorization.CanReadAsync(project, UserId(p), IsAdmin(p)))
        return Results.Forbid();

    // The list response needs author and attachment summaries, but returns only a content preview.
    var entries = await db.TimelineEntries.AsNoTracking()
        .Include(x => x.Author)
        .Include(x => x.Artifacts)
        .Where(x => x.TimelineId == id)
        .OrderBy(x => x.EntryNumber)
        .ToListAsync();
    return Results.Ok(entries.Select(ApiMappers.ToListDto));
}).RequireAuthorization();

app.MapGet("/api/entries/{id:guid}", async (
    Guid id, Guid? projectId, Guid? timelineId, ClaimsPrincipal p, ProjectTimelineDbContext db, ProjectAuthorization authorization) =>
{
    var entry = await db.TimelineEntries.AsNoTracking()
        .Include(x => x.Timeline)
        .Include(x => x.Author)
        .Include(x => x.Artifacts)
        .SingleOrDefaultAsync(x => x.Id == id);
    if (entry is null)
        return Results.NotFound();
    // Optional scope values must match the stored entry; they do not grant access.
    if ((timelineId.HasValue && timelineId.Value != entry.TimelineId)
        || (projectId.HasValue && projectId.Value != entry.Timeline.ProjectId))
        return Results.NotFound();
    if (!await authorization.CanReadAsync(entry.Timeline.ProjectId, UserId(p), IsAdmin(p)))
        return Results.Forbid();

    return Results.Ok(ApiMappers.ToDetailDto(entry));
}).RequireAuthorization();

app.MapPost("/api/timelines/{id:guid}/entries", async (
    Guid id, CreateEntryRequest r, ClaimsPrincipal p, TimelineService service, ProjectTimelineDbContext db,
    ProjectAuthorization authorization, CancellationToken ct) =>
{
    var project = await db.Timelines.Where(x => x.Id == id).Select(x => x.ProjectId).SingleOrDefaultAsync(ct);
    if (project == Guid.Empty || !await authorization.CanWriteAsync(project, UserId(p), IsAdmin(p), ct))
        return Results.Forbid();

    try
    {
        var x = await service.AddEntryAsync(id, UserId(p), r.Title, r.Content, ct);
        return Results.Created($"/api/entries/{x.Id}", ApiMappers.ToDto(x));
    }
    catch (Exception e) when (e is ArgumentException or KeyNotFoundException)
    {
        return Results.BadRequest(new { error = e.Message });
    }
}).RequireAuthorization();

app.MapPut("/api/entries/{id:guid}", async (
    Guid id, UpdateEntryRequest r, ClaimsPrincipal p, ProjectTimelineDbContext db, ProjectAuthorization authorization) =>
{
    if (r.AuthorId.HasValue && !IsAdmin(p))
        return Results.Forbid();
    var x = await db.TimelineEntries.Include(e => e.Timeline).Include(e => e.Author).SingleOrDefaultAsync(e => e.Id == id);
    if (x is null)
        return Results.NotFound();
    if (!await authorization.CanWriteAsync(x.Timeline.ProjectId, UserId(p), IsAdmin(p)))
        return Results.Forbid();

    try
    {
        // Validate the entry fields before changing the tracked entry or looking up a replacement author.
        TimelineService.ValidateEntry(r.Title, r.Content, r.Status);
        if (r.AuthorId.HasValue)
        {
            var author = await db.Users.SingleOrDefaultAsync(u => u.Id == r.AuthorId.Value && u.IsActive);
            if (author is null)
                return Results.BadRequest(new { error = "The selected entry author is invalid." });
            x.AuthorId = author.Id;
            x.Author = author;
        }

        x.Title = r.Title.Trim();
        x.Content = r.Content.Trim();
        x.Status = r.Status.Trim();
        await db.SaveChangesAsync();
        return Results.Ok(ApiMappers.ToDto(x));
    }
    catch (TimelineFactConflictException)
    {
        return Results.Conflict(new { error = "Accepted reconciliation locks the source. Create a new entry for corrections." });
    }
    catch (DbUpdateConcurrencyException)
    {
        return Results.Conflict(new { error = "Entry changed concurrently. Refresh before editing." });
    }
    catch (ArgumentException e)
    {
        return Results.BadRequest(new { error = e.Message });
    }
}).RequireAuthorization();

app.MapDelete("/api/entries/{id:guid}", async (
    Guid id, ClaimsPrincipal p, ProjectTimelineDbContext db, TimelineService service,
    ProjectAuthorization authorization, CancellationToken ct) =>
{
    var x = await db.TimelineEntries.Include(e => e.Timeline).SingleOrDefaultAsync(e => e.Id == id, ct);
    if (x is null)
        return Results.NotFound();
    if (!await authorization.CanWriteAsync(x.Timeline.ProjectId, UserId(p), IsAdmin(p), ct))
        return Results.Forbid();

    try
    {
        // Use the service so deletion respects snapshot and fact evidence constraints.
        await service.DeleteEntryAsync(id, ct);
        return Results.NoContent();
    }
    catch (TimelineEntrySnapshotConflictException e)
    {
        return Results.Conflict(new { error = e.Message });
    }
    catch (TimelineFactConflictException)
    {
        return Results.Conflict(new { error = "Entry processing evidence must be preserved." });
    }
}).RequireAuthorization();

app.MapTimelineFactInformation();

app.MapGet("/api/timelines/{id:guid}/snapshots", async (
    Guid id, ClaimsPrincipal p, ProjectTimelineDbContext db, ProjectAuthorization authorization, CancellationToken ct) =>
{
    var project = await db.Timelines.Where(x => x.Id == id).Select(x => x.ProjectId).SingleOrDefaultAsync(ct);
    if (project == Guid.Empty)
        return Results.NotFound();
    if (!await authorization.CanReadAsync(project, UserId(p), IsAdmin(p), ct))
        return Results.Forbid();

    var snapshots = await db.TimelineSnapshots.AsNoTracking()
        .Include(x => x.Entries).ThenInclude(x => x.Entry)
        .Where(x => x.TimelineId == id)
        .OrderByDescending(x => x.SnapshotNumber)
        .ToListAsync(ct);
    return Results.Ok(snapshots.Select(ApiMappers.ToDto));
}).RequireAuthorization();

app.MapPost("/api/timelines/{id:guid}/snapshots", async (
    Guid id, CreateSnapshotRequest r, ClaimsPrincipal p, TimelineService service, ProjectTimelineDbContext db,
    ProjectAuthorization authorization, CancellationToken ct) =>
{
    var project = await db.Timelines.Where(x => x.Id == id).Select(x => x.ProjectId).SingleOrDefaultAsync(ct);
    if (project == Guid.Empty)
        return Results.NotFound();
    if (!await authorization.CanWriteAsync(project, UserId(p), IsAdmin(p), ct))
        return Results.Forbid();

    try
    {
        var snapshot = await service.CreateSnapshotAsync(id, r.SummaryContent, r.EntryIds, ct);
        // Load linked entries so the response can sort their IDs by entry number.
        await db.Entry(snapshot).Collection(x => x.Entries).Query().Include(x => x.Entry).LoadAsync(ct);
        return Results.Created($"/api/timelines/{id}/snapshots/{snapshot.Id}", ApiMappers.ToDto(snapshot));
    }
    catch (ArgumentException e)
    {
        return Results.BadRequest(new { error = e.Message });
    }
}).RequireAuthorization();

LegacyArtifactUploadEndpoints.MapLegacyArtifactUpload(app);

app.MapGet("/api/entries/{id:guid}/artifacts", async (
    Guid id, ClaimsPrincipal p, ProjectTimelineDbContext db, ProjectAuthorization authorization) =>
{
    var entry = await db.TimelineEntries.AsNoTracking().Include(x => x.Timeline).SingleOrDefaultAsync(x => x.Id == id);
    if (entry is null)
        return Results.NotFound();
    if (!await authorization.CanReadAsync(entry.Timeline.ProjectId, UserId(p), IsAdmin(p)))
        return Results.Forbid();

    return Results.Ok(await db.TimelineArtifacts.AsNoTracking()
        .Where(x => x.EntryId == id)
        .Select(x => new ArtifactDto(x.Id, x.EntryId, x.FileName, x.ContentType, x.Length, x.CreatedAtUtc))
        .ToListAsync());
}).RequireAuthorization();

app.MapGet("/api/artifacts/{id:guid}", async (
    Guid id, ClaimsPrincipal p, ProjectTimelineDbContext db, ArtifactStorage storage,
    ProjectAuthorization authorization, CancellationToken ct) =>
{
    var a = await db.TimelineArtifacts.Include(x => x.Entry).ThenInclude(x => x.Timeline).ThenInclude(x => x.Project)
        .SingleOrDefaultAsync(x => x.Id == id, ct);
    if (a is null)
        return Results.NotFound();
    if (!await authorization.CanReadAsync(a.Entry.Timeline.ProjectId, UserId(p), IsAdmin(p), ct))
        return Results.Forbid();

    try
    {
        // Resolve the file from stored metadata through the storage boundary, not from user input.
        var path = storage.GetSafePath(a.Entry.Timeline.Project.Code, a.Entry.Timeline.Code, a.Entry.EntryNumber, a.RelativePath);
        return !File.Exists(path) ? Results.NotFound() : Results.File(path, a.ContentType, a.FileName);
    }
    catch (ArgumentException)
    {
        return Results.BadRequest();
    }
}).RequireAuthorization();

app.MapDelete("/api/artifacts/{id:guid}", async (
    Guid id, ClaimsPrincipal p, ProjectTimelineDbContext db, ArtifactStorage storage, ProjectAuthorization authorization) =>
{
    var a = await db.TimelineArtifacts.Include(x => x.Entry).ThenInclude(x => x.Timeline).ThenInclude(x => x.Project)
        .SingleOrDefaultAsync(x => x.Id == id);
    if (a is null)
        return Results.NotFound();
    if (!await authorization.CanWriteAsync(a.Entry.Timeline.ProjectId, UserId(p), IsAdmin(p)))
        return Results.Forbid();

    storage.Delete(a.Entry.Timeline.Project.Code, a.Entry.Timeline.Code, a.Entry.EntryNumber, a.RelativePath);
    db.TimelineArtifacts.Remove(a);
    await db.SaveChangesAsync();
    return Results.NoContent();
}).RequireAuthorization();

// Merge review delegates access checks and state changes to the service.
app.MapPost("/api/timelines/{id:guid}/merge-reviews", async (
    Guid id, MergeReviewRequest request, ClaimsPrincipal p, IMergeReviewService service, CancellationToken ct) =>
{
    try
    {
        return Results.Created($"/api/merge-reviews", await service.CreateAsync(request with { TimelineId = id }, UserId(p), IsAdmin(p), ct));
    }
    catch (UnauthorizedAccessException)
    {
        return Results.Forbid();
    }
    catch (ArgumentException e)
    {
        return Results.BadRequest(new { error = e.Message });
    }
}).RequireAuthorization();

app.MapGet("/api/timelines/{id:guid}/merge-reviews", async (
    Guid id, ClaimsPrincipal p, IMergeReviewService service, CancellationToken ct) =>
{
    try
    {
        return Results.Ok(await service.ListAsync(id, UserId(p), IsAdmin(p), ct));
    }
    catch (UnauthorizedAccessException)
    {
        return Results.Forbid();
    }
}).RequireAuthorization();

app.MapPatch("/api/merge-reviews/{id:guid}", async (
    Guid id, MergeReviewStatusRequest request, ClaimsPrincipal p, IMergeReviewService service, CancellationToken ct) =>
{
    try
    {
        var result = await service.UpdateStatusAsync(id, request.Status, UserId(p), IsAdmin(p), ct);
        return result is null ? Results.NotFound() : Results.Ok(result);
    }
    catch (UnauthorizedAccessException)
    {
        return Results.Forbid();
    }
    catch (ArgumentException e)
    {
        return Results.BadRequest(new { error = e.Message });
    }
}).RequireAuthorization();

app.MapPost("/api/projects/{id:guid}/rag/index", (
    Guid id, RagIndexRequest request, ClaimsPrincipal p, ProjectAuthorization authorization, CancellationToken ct) =>
    RagNotImplementedAsync(id, request, p, authorization, ct)).RequireAuthorization();
app.MapPost("/api/projects/{id:guid}/rag/query", (
    Guid id, RagQueryRequest request, ClaimsPrincipal p, ProjectAuthorization authorization, CancellationToken ct) =>
    RagNotImplementedAsync(id, request, p, authorization, ct)).RequireAuthorization();
app.MapPost("/api/projects/{id:guid}/lifecycle-analysis", (
    Guid id, LifecycleSnapshotRequest request, ClaimsPrincipal p, ProjectAuthorization authorization, CancellationToken ct) =>
    RagNotImplementedAsync(id, request, p, authorization, ct)).RequireAuthorization();

app.MapTimelineFacts();
app.MapEntryDocuments();
// Let the client router handle unmatched paths that do not look like filenames.
app.MapFallbackToFile("index.html");
app.Run();

// Expose the project DTO, not the persistence entity, as the OData entity set.
static IEdmModel GetEdmModel()
{
    var b = new ODataConventionModelBuilder();
    b.EntitySet<ProjectDto>("Projects");
    return b.GetEdmModel();
}

// Read the user ID from the bearer principal's configured name identifier claim.
static Guid UserId(ClaimsPrincipal p) => Guid.Parse(p.FindFirstValue(ClaimTypes.NameIdentifier)!);

// Read the admin role after request middleware has refreshed the principal's role.
static bool IsAdmin(ClaimsPrincipal p) => p.IsInRole("Admin");

// Check project read access even for routes whose operation is not yet implemented.
static async Task<IResult> RagNotImplementedAsync(
    Guid projectId, object request, ClaimsPrincipal principal, ProjectAuthorization authorization, CancellationToken ct) =>
    await authorization.CanReadAsync(projectId, UserId(principal), IsAdmin(principal), ct)
        ? Results.StatusCode(StatusCodes.Status501NotImplemented)
        : Results.Forbid();

/// <summary>Exposes the Web API entry point as a named type for host integration tests.</summary>
public partial class Program { }

/// <summary>Registers the legacy artifact upload endpoint.</summary>
public static class LegacyArtifactUploadEndpoints
{
    /// <summary>Registers the legacy authenticated artifact upload route.</summary>
    public static void MapLegacyArtifactUpload(IEndpointRouteBuilder app)
    {
        app.MapPost("/api/entries/{id:guid}/artifacts", async (
            Guid id, IFormFile? file, ClaimsPrincipal p, ProjectTimelineDbContext db, ArtifactStorage storage,
            ProjectAuthorization authorization, CancellationToken ct) =>
        {
            var e = await db.TimelineEntries.Include(x => x.Timeline).ThenInclude(x => x.Project)
                .SingleOrDefaultAsync(x => x.Id == id, ct);
            if (e is null)
                return Results.NotFound();
            if (!await authorization.CanWriteAsync(e.Timeline.ProjectId, Guid.Parse(p.FindFirstValue(ClaimTypes.NameIdentifier)!), p.IsInRole("Admin"), ct))
                return Results.Forbid();
            if (file is null)
                return Results.BadRequest(new { error = "A non-empty artifact file is required." });

            string? storageName = null;
            try
            {
                // Save bytes first, then persist the returned storage name with normalized metadata.
                await using var input = file.OpenReadStream();
                storageName = await storage.SaveAsync(
                    e.Timeline.Project.Code, e.Timeline.Code, e.EntryNumber, file.FileName, file.ContentType, file.Length, input, ct);
                var a = new TimelineArtifact
                {
                    EntryId = id,
                    FileName = Path.GetFileName(file.FileName),
                    RelativePath = storageName,
                    ContentType = file.ContentType.Split(';', 2)[0].Trim().ToLowerInvariant(),
                    Length = file.Length
                };
                db.TimelineArtifacts.Add(a);
                await db.SaveChangesAsync(ct);
                return Results.Ok(ApiMappers.ToSummary(a));
            }
            catch (ArgumentException ex)
            {
                // If storage succeeded but a later step failed, clean up the saved bytes before replying.
                if (storageName is not null)
                    storage.Delete(e.Timeline.Project.Code, e.Timeline.Code, e.EntryNumber, storageName);
                return Results.BadRequest(new { error = ex.Message });
            }
            catch
            {
                if (storageName is not null)
                    storage.Delete(e.Timeline.Project.Code, e.Timeline.Code, e.EntryNumber, storageName);
                throw;
            }
        // Only an explicit bearer header authenticates this route; ambient cookies must never
        // authorize it, including if another authentication scheme is registered later.
        }).RequireAuthorization(new AuthorizeAttribute { AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme })
            .DisableAntiforgery();
    }
}
