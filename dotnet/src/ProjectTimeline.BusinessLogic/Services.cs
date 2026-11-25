using System.Security.Cryptography;
using System.Text;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using ProjectTimeline.DataAccessLogic;

namespace ProjectTimeline.BusinessLogic;

/// <summary>Provides the authenticated account and subject value for token issuance.</summary>
/// <param name="User">The authenticated account.</param>
/// <param name="TokenSubject">The value to use as the token subject.</param>
public sealed record LoginResult(User User, string TokenSubject);

/// <summary>Derives and verifies stored password hashes.</summary>
public static class PasswordService
{
    /// <summary>Derives a hash with a fresh salt and encodes both in the stored password format.</summary>
    public static string Hash(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var key = Rfc2898DeriveBytes.Pbkdf2(password, salt, 120_000, HashAlgorithmName.SHA256, 32);
        return $"v1.{Convert.ToBase64String(salt)}.{Convert.ToBase64String(key)}";
    }

    /// <summary>Checks a password against the stored salt and hash, returning false if decoding fails.</summary>
    public static bool Verify(string password, string encoded)
    {
        try
        {
            var p = encoded.Split('.');
            if (p.Length != 3)
                return false;

            var key = Rfc2898DeriveBytes.Pbkdf2(password, Convert.FromBase64String(p[1]), 120_000, HashAlgorithmName.SHA256, 32);
            // Compare the derived bytes without short-circuiting on the first differing byte.
            return CryptographicOperations.FixedTimeEquals(key, Convert.FromBase64String(p[2]));
        }
        catch
        {
            return false;
        }
    }
}

/// <summary>Accepts password recovery links for delivery.</summary>
public interface IRecoveryOutbox
{
    /// <summary>Submits a recovery link for the given recipient.</summary>
    Task DeliverAsync(string recipient, string recoveryLink, CancellationToken ct);
}

/// <summary>Writes each recovery message to a separate JSON file instead of sending email directly.</summary>
public sealed class FileRecoveryOutbox(IConfiguration configuration) : IRecoveryOutbox
{
    /// <inheritdoc />
    public async Task DeliverAsync(string recipient, string recoveryLink, CancellationToken ct)
    {
        var directory = configuration["Recovery:OutboxPath"] ?? Path.Combine(AppContext.BaseDirectory, "recovery-outbox");
        Directory.CreateDirectory(directory);
        var file = Path.Combine(directory, $"{DateTime.UtcNow:yyyyMMddHHmmssfff}-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(file, JsonSerializer.Serialize(new { recipient, recoveryLink }), ct);
    }
}

/// <summary>Issues expiring password recovery links and applies valid reset requests.</summary>
public sealed class RecoveryService(ProjectTimelineDbContext db, IRecoveryOutbox outbox, IConfiguration configuration)
{
    /// <summary>Queues a recovery link for an active account, or returns without action if none matches.</summary>
    public async Task RequestAsync(string email, CancellationToken ct)
    {
        var user = await db.Users.SingleOrDefaultAsync(x => x.Email == email.Trim().ToLowerInvariant() && x.IsActive, ct);
        if (user is null)
            return;

        // Save the token hash before delivering the link that contains the original token.
        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).Replace('+', '-').Replace('/', '_').TrimEnd('=');
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
        db.PasswordRecoveryStates.Add(new PasswordRecoveryState
        {
            UserId = user.Id,
            TokenHash = hash,
            ExpiresAtUtc = DateTime.UtcNow.AddMinutes(configuration.GetValue("Recovery:LifetimeMinutes", 30))
        });
        await db.SaveChangesAsync(ct);
        var baseUrl = configuration["Recovery:BaseUrl"] ?? "http://localhost:5000";
        await outbox.DeliverAsync(user.Email, $"{baseUrl.TrimEnd('/')}/?recoveryToken={Uri.EscapeDataString(token)}", ct);
    }

    /// <summary>Updates the password and marks the recovery state used if the reset request is valid.</summary>
    public async Task<bool> ResetAsync(string token, string newPassword, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(token) || string.IsNullOrWhiteSpace(newPassword) || newPassword.Length < 12)
            return false;

        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
        var state = await db.PasswordRecoveryStates.Include(x => x.User).SingleOrDefaultAsync(x => x.TokenHash == hash && !x.IsUsed, ct);
        if (state is null || state.ExpiresAtUtc <= DateTime.UtcNow || !state.User.IsActive)
            return false;

        state.User.PasswordHash = PasswordService.Hash(newPassword);
        state.IsUsed = true;
        await db.SaveChangesAsync(ct);
        return true;
    }
}

/// <summary>Checks access to an existing project using ownership, membership, and the caller's administrator flag.</summary>
public sealed class ProjectAuthorization(ProjectTimelineDbContext db)
{
    /// <summary>Allows project reads by an administrator, the owner, or any participant.</summary>
    public Task<bool> CanReadAsync(Guid projectId, Guid userId, bool administrator, CancellationToken ct = default) =>
        AccessAsync(projectId, userId, administrator, null, ct);

    /// <summary>Allows project writes by an administrator, the owner, or a Creator or Contributor participant.</summary>
    public Task<bool> CanWriteAsync(Guid projectId, Guid userId, bool administrator, CancellationToken ct = default) =>
        AccessAsync(projectId, userId, administrator, new[] { "Creator", "Contributor" }, ct);

    /// <summary>Allows project management only by an administrator or the owner.</summary>
    public Task<bool> CanManageAsync(Guid projectId, Guid userId, bool administrator, CancellationToken ct = default) =>
        db.Projects.AnyAsync(x => x.Id == projectId && (administrator || x.OwnerId == userId), ct);

    /// <summary>Checks project access; a null role filter admits participants regardless of their project role.</summary>
    private Task<bool> AccessAsync(Guid projectId, Guid userId, bool administrator, string[]? roles, CancellationToken ct) =>
        db.Projects.AnyAsync(x => x.Id == projectId
            && (administrator || x.OwnerId == userId
                || x.Participants.Any(y => y.UserId == userId && (roles == null || roles.Contains(y.ProjectRoleName)))), ct);
}

/// <summary>Requires a current, active administrator account.</summary>
public sealed class AdminRequirement : Microsoft.AspNetCore.Authorization.IAuthorizationRequirement;

/// <summary>Signals that an entry cannot be deleted because a snapshot references it.</summary>
public sealed class TimelineEntrySnapshotConflictException() : InvalidOperationException("Timeline entries that belong to a snapshot cannot be deleted.");

/// <summary>Verifies the administrator requirement against the current account in the database.</summary>
public sealed class CurrentUserAdminHandler(ProjectTimelineDbContext db) : Microsoft.AspNetCore.Authorization.AuthorizationHandler<AdminRequirement>
{
    /// <summary>Satisfies the requirement only when the subject identifies an active Admin user.</summary>
    protected override async Task HandleRequirementAsync(Microsoft.AspNetCore.Authorization.AuthorizationHandlerContext context, AdminRequirement requirement)
    {
        // Use the claim as an identity lookup, not as proof of the user's current role.
        var value = context.User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (Guid.TryParse(value, out var userId)
            && await db.Users.AnyAsync(x => x.Id == userId && x.IsActive && x.UserRole.RoleName == "Admin"))
            context.Succeed(requirement);
    }
}

/// <summary>Validates and persists timeline entries and snapshots.</summary>
public sealed class TimelineService(ProjectTimelineDbContext db)
{
    /// <summary>Rejects blank entry fields and fields whose trimmed text exceeds the corresponding length limit.</summary>
    public static void ValidateEntry(string title, string content, string status)
    {
        if (string.IsNullOrWhiteSpace(title) || title.Trim().Length > 200
            || string.IsNullOrWhiteSpace(content) || content.Trim().Length > 20000
            || string.IsNullOrWhiteSpace(status) || status.Trim().Length > 30)
            throw new ArgumentException("Entry title, content, or status is invalid.");
    }

    /// <summary>Appends a numbered entry for an active author and queues its fact extraction job.</summary>
    public async Task<TimelineEntry> AddEntryAsync(Guid timelineId, Guid authorId, string title, string content, CancellationToken ct)
    {
        ValidateEntry(title, content, "Draft");

        // On a relational provider, include both number allocation and persistence in the serializable transaction.
        await using var tx = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct)
            : null;
        var timeline = await db.Timelines.Include(x => x.Project).SingleOrDefaultAsync(x => x.Id == timelineId, ct)
            ?? throw new KeyNotFoundException("Timeline not found.");
        var author = await db.Users.SingleOrDefaultAsync(x => x.Id == authorId && x.IsActive, ct)
            ?? throw new KeyNotFoundException("Author not found.");
        var number = (await db.TimelineEntries.Where(x => x.TimelineId == timelineId).MaxAsync(x => (int?)x.EntryNumber, ct) ?? 0) + 1;
        var entry = new TimelineEntry
        {
            TimelineId = timeline.Id,
            Timeline = timeline,
            AuthorId = author.Id,
            Author = author,
            EntryNumber = number,
            Title = title.Trim(),
            Content = content.Trim()
        };
        ValidateEntry(entry.Title, entry.Content, entry.Status);
        db.TimelineEntries.Add(entry);

        // Save the entry and its pending extraction job together.
        db.TimelineFactJobs.Add(TimelineFactProcessing.NewExtractionJob(entry));
        await db.SaveChangesAsync(ct);
        if (tx is not null)
            await tx.CommitAsync(ct);
        return entry;
    }

    /// <summary>Checks direct project ownership without applying role or administrator overrides.</summary>
    public async Task<bool> IsProjectOwnerAsync(Guid projectId, Guid userId, CancellationToken ct) =>
        await db.Projects.AnyAsync(x => x.Id == projectId && x.OwnerId == userId, ct);

    /// <summary>Captures a non-empty set of entries in a numbered snapshot for the given timeline.</summary>
    public async Task<TimelineSnapshot> CreateSnapshotAsync(Guid timelineId, string? summary, IReadOnlyList<Guid> entryIds, CancellationToken ct)
    {
        var timeline = await db.Timelines.SingleOrDefaultAsync(x => x.Id == timelineId, ct)
            ?? throw new KeyNotFoundException("Timeline not found.");
        var ids = entryIds.Distinct().ToArray();
        var entries = await db.TimelineEntries
            .Where(x => x.TimelineId == timelineId && ids.Contains(x.Id))
            .OrderBy(x => x.EntryNumber)
            .ToListAsync(ct);
        if (ids.Length == 0 || entries.Count != ids.Length)
            throw new ArgumentException("Snapshots require one or more entries from this timeline.");

        // Without a supplied summary, combine the entries in timeline order.
        var content = string.IsNullOrWhiteSpace(summary)
            ? string.Join("\n\n", entries.Select(x => $"Entry {x.EntryNumber}: {x.Title}\n{x.Content}"))
            : summary.Trim();
        if (content.Length > 20000)
            throw new ArgumentException("Snapshot summary must be at most 20000 characters.");

        var number = (await db.TimelineSnapshots.Where(x => x.TimelineId == timelineId).MaxAsync(x => (int?)x.SnapshotNumber, ct) ?? 0) + 1;
        var snapshot = new TimelineSnapshot
        {
            TimelineId = timelineId,
            Timeline = timeline,
            SnapshotNumber = number,
            CapturedAtUtc = DateTime.UtcNow,
            SummaryContent = content
        };
        snapshot.Entries = entries.Select(x => new TimelineSnapshotEntry { Snapshot = snapshot, Entry = x, EntryId = x.Id }).ToList();
        db.TimelineSnapshots.Add(snapshot);
        await db.SaveChangesAsync(ct);
        return snapshot;
    }

    /// <summary>Deletes an existing entry unless snapshot or fact processing records protect it.</summary>
    public async Task DeleteEntryAsync(Guid entryId, CancellationToken ct)
    {
        var entry = await db.TimelineEntries.SingleOrDefaultAsync(x => x.Id == entryId, ct)
            ?? throw new KeyNotFoundException("Entry not found.");
        if (await db.TimelineSnapshotEntries.AnyAsync(x => x.EntryId == entryId, ct))
            throw new TimelineEntrySnapshotConflictException();
        if (await db.TimelineFacts.AnyAsync(x => x.EntryId == entryId, ct)
            || await db.TimelineFactProposals.AnyAsync(x => x.EntryId == entryId, ct)
            || await db.TimelineFactJobs.AnyAsync(x => x.EntryId == entryId, ct))
            throw new TimelineFactConflictException("Entry source is protected by fact evidence or processing state.");

        db.TimelineEntries.Remove(entry);
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>Creates projects with their initial roles and timeline and defines the owner-removal guard.</summary>
public sealed class ProjectService(ProjectTimelineDbContext db)
{
    /// <summary>Checks whether the participant is someone other than the project owner.</summary>
    public static bool CanRemoveParticipant(Project project, ProjectParticipant participant) =>
        participant.UserId != project.OwnerId;

    /// <summary>Creates a project for an active owner, assigns the Creator role, and sets the default primary timeline.</summary>
    public async Task<Project> CreateAsync(Guid ownerId, string code, string name, string? description, CancellationToken ct)
    {
        var owner = await db.Users.SingleOrDefaultAsync(x => x.Id == ownerId && x.IsActive, ct)
            ?? throw new KeyNotFoundException("Owner not found.");
        await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;
        var project = new Project
        {
            OwnerId = ownerId,
            Owner = owner,
            Code = code.Trim().ToUpperInvariant(),
            Name = name.Trim(),
            Description = description?.Trim()
        };
        project.Participants.Add(new ProjectParticipant { UserId = ownerId, User = owner, ProjectRoleName = "Creator" });
        foreach (var role in new[] { "Creator", "Reviewer", "Contributor" })
            project.Roles.Add(new ProjectRole { Name = role });

        var timeline = ProjectTimelineProvisioning.AddDefaultTimeline(project);
        db.Projects.Add(project);

        // Break the existing circular project/primary-timeline FK dependency inside one transaction.
        await db.SaveChangesAsync(ct);
        project.PrimaryTimelineId = timeline.Id;
        project.PrimaryTimeline = timeline;
        await db.SaveChangesAsync(ct);
        if (tx is not null)
            await tx.CommitAsync(ct);
        return project;
    }
}
