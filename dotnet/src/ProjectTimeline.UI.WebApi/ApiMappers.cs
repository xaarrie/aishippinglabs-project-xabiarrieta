using ProjectTimeline.BusinessLogic;
using ProjectTimeline.DataAccessLogic;

namespace ProjectTimeline.UI.WebApi;

/// <summary>Projects persisted entities into the response shapes used by the API.</summary>
public static class ApiMappers
{
    /// <summary>Uses the role name for both role fields in the API response.</summary>
    public static UserRoleDto ToDto(UserRole x) => new(x.Id, x.RoleName, x.RoleName);

    /// <summary>Maps account details and the loaded role without exposing the password hash.</summary>
    public static UserDto ToDto(User x) => new(
        x.Id, x.Email, x.DisplayName, x.IsActive, x.IDUserRole, x.UserRole.RoleName, x.UserRole.RoleName);

    /// <summary>Maps project metadata, including the owner display name and primary timeline.</summary>
    public static ProjectDto ToDto(Project x) => new(
        x.Id, x.Code, x.Name, x.Description, x.OwnerId, x.Owner.DisplayName, x.PrimaryTimelineId, x.CreatedAtUtc, x.UpdatedAtUtc);

    /// <summary>Maps a timeline together with the identifying details of its parent project.</summary>
    public static TimelineDto ToDto(Timeline x) => new(
        x.Id, x.ProjectId, x.Code, x.Name, x.Project.Code, x.Project.Name, x.CreatedAtUtc, x.UpdatedAtUtc);

    /// <summary>Maps entry content and author details for an entry mutation response.</summary>
    public static EntryDto ToDto(TimelineEntry x) => new(
        x.Id, x.TimelineId, x.EntryNumber, x.Title, x.Content, x.Status, x.AuthorId, x.Author.DisplayName, x.CreatedAtUtc, x.UpdatedAtUtc);

    /// <summary>Maps an entry with preview text, author display details, and attachment summaries.</summary>
    public static EntryListDto ToListDto(TimelineEntry x) => new(
        x.Id, x.TimelineId, x.EntryNumber, x.Title,
        Preview(x.Content),
        x.Status,
        new AuthorDisplayDto(x.Author.Id, x.Author.DisplayName),
        x.Artifacts.Select(ToSummary).ToList(),
        x.CreatedAtUtc, x.UpdatedAtUtc);

    /// <summary>Maps an entry with full text, author display details, and attachment summaries.</summary>
    public static EntryDetailDto ToDetailDto(TimelineEntry x) => new(
        x.Id, x.TimelineId, x.EntryNumber, x.Title, x.Content, x.Status,
        new AuthorDisplayDto(x.Author.Id, x.Author.DisplayName),
        x.Artifacts.Select(ToSummary).ToList(),
        x.CreatedAtUtc, x.UpdatedAtUtc);

    /// <summary>Maps attachment metadata without its parent entry ID or storage path.</summary>
    public static ArtifactSummaryDto ToSummary(TimelineArtifact x) => new(
        x.Id, x.FileName, x.ContentType, x.Length, x.CreatedAtUtc);

    /// <summary>Truncates text longer than 500 Unicode scalar values to 499 followed by an ellipsis.</summary>
    private static string Preview(string content)
    {
        // Count runes rather than UTF-16 code units so the preview cannot split a surrogate pair.
        var runes = content.EnumerateRunes().ToArray();
        return runes.Length <= 500
            ? content
            : string.Concat(runes.Take(499).Select(r => r.ToString())) + "…";
    }

    /// <summary>Maps attachment metadata with its parent entry ID but without its storage path.</summary>
    public static ArtifactDto ToDto(TimelineArtifact x) => new(
        x.Id, x.EntryId, x.FileName, x.ContentType, x.Length, x.CreatedAtUtc);

    /// <summary>Maps snapshot metadata with entry IDs in entry-number order.</summary>
    public static SnapshotDto ToDto(TimelineSnapshot x) => new(
        x.Id, x.TimelineId, x.SnapshotNumber, x.CapturedAtUtc, x.SummaryContent,
        x.Entries.OrderBy(y => y.Entry.EntryNumber).Select(y => y.EntryId).ToList(),
        x.CreatedAtUtc, x.UpdatedAtUtc);
}
