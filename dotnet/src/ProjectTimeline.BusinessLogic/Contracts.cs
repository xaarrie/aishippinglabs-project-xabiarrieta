namespace ProjectTimeline.BusinessLogic;

/// <summary>Credentials submitted to sign in.</summary>
/// <param name="Email">The account email address.</param>
/// <param name="Password">The submitted password.</param>
public sealed record LoginRequest(string Email, string Password);

/// <summary>Requests a password recovery link.</summary>
/// <param name="Email">The account email address.</param>
public sealed record RecoveryRequest(string Email);

/// <summary>Submits a password reset using a recovery token.</summary>
/// <param name="Token">The token from the recovery link.</param>
/// <param name="NewPassword">The replacement password.</param>
public sealed record RecoveryResetRequest(string Token, string NewPassword);

/// <summary>Provides the initial details for a user account.</summary>
/// <param name="Email">The account email address.</param>
/// <param name="DisplayName">The name shown to other users.</param>
/// <param name="Password">The initial password.</param>
/// <param name="IDUserRole">The ID of the assigned user role.</param>
/// <param name="IsActive">Whether the account starts enabled.</param>
public sealed record CreateUserRequest(string Email, string DisplayName, string Password, Guid IDUserRole, bool IsActive = true);

/// <summary>Updates an existing user's account details.</summary>
/// <param name="DisplayName">The name shown to other users.</param>
/// <param name="Password">An optional replacement password.</param>
/// <param name="IsActive">Whether the account is enabled.</param>
/// <param name="IDUserRole">The ID of the assigned user role.</param>
public sealed record UpdateUserRequest(string DisplayName, string? Password, bool IsActive, Guid IDUserRole);

/// <summary>Provides the initial details for a project.</summary>
/// <param name="Code">The project code.</param>
/// <param name="Name">The project display name.</param>
/// <param name="Description">An optional explanation of the project.</param>
public sealed record CreateProjectRequest(string Code, string Name, string? Description);

/// <summary>Updates project details, including optional owner and primary timeline selections.</summary>
/// <param name="Name">The project display name.</param>
/// <param name="Description">An optional explanation of the project.</param>
/// <param name="OwnerId">The requested owner ID, if supplied.</param>
/// <param name="PrimaryTimelineId">The requested primary timeline ID, if supplied.</param>
public sealed record UpdateProjectRequest(string Name, string? Description, Guid? OwnerId = null, Guid? PrimaryTimelineId = null);

/// <summary>Provides the initial identity and display name for a timeline.</summary>
/// <param name="Code">The timeline code within the project.</param>
/// <param name="Name">The timeline display name.</param>
public sealed record CreateTimelineRequest(string Code, string Name);

/// <summary>Renames a timeline.</summary>
/// <param name="Name">The new timeline display name.</param>
public sealed record UpdateTimelineRequest(string Name);

/// <summary>Represents the request body for creating a timeline entry.</summary>
/// <param name="Title">The entry headline.</param>
/// <param name="Content">The entry body.</param>
/// <param name="Status">The request field defaults to Draft; the create endpoint does not use it to set the status.</param>
public sealed record CreateEntryRequest(string Title, string Content, string Status = "Draft");

/// <summary>Provides the content, status, and optional author selection for an entry update.</summary>
/// <param name="Title">The revised entry headline.</param>
/// <param name="Content">The revised entry body.</param>
/// <param name="Status">The requested entry status.</param>
/// <param name="AuthorId">The requested author ID, if supplied.</param>
public sealed record UpdateEntryRequest(string Title, string Content, string Status, Guid? AuthorId = null);

/// <summary>Selects the entries to include in a new timeline snapshot.</summary>
/// <param name="SummaryContent">An optional summary; the timeline service can derive one from the selected entries.</param>
/// <param name="EntryIds">The IDs of the timeline entries to capture.</param>
public sealed record CreateSnapshotRequest(string? SummaryContent, IReadOnlyList<Guid> EntryIds);

/// <summary>Describes a captured timeline snapshot and its selected entries.</summary>
/// <param name="Id">The snapshot ID.</param>
/// <param name="TimelineId">The ID of the timeline captured.</param>
/// <param name="SnapshotNumber">The sequence number within the timeline.</param>
/// <param name="CapturedAtUtc">The UTC capture time.</param>
/// <param name="SummaryContent">The stored snapshot summary.</param>
/// <param name="EntryIds">The IDs of the entries in the snapshot.</param>
/// <param name="CreatedAtUtc">The UTC creation time of the record.</param>
/// <param name="UpdatedAtUtc">The UTC time of the last record update.</param>
public sealed record SnapshotDto(
    Guid Id, Guid TimelineId, int SnapshotNumber, DateTime CapturedAtUtc,
    string SummaryContent, IReadOnlyList<Guid> EntryIds, DateTime CreatedAtUtc, DateTime UpdatedAtUtc);

/// <summary>Updates the current user's profile.</summary>
/// <param name="DisplayName">The new display name.</param>
/// <param name="Password">An optional replacement password.</param>
public sealed record UpdateProfileRequest(string DisplayName, string? Password);

/// <summary>Assigns a user a role on a project.</summary>
/// <param name="UserId">The ID of the user to add.</param>
/// <param name="ProjectRoleName">The project-specific role to assign.</param>
public sealed record AddParticipantRequest(Guid UserId, string ProjectRoleName);

/// <summary>Changes the role of an existing project participant.</summary>
/// <param name="ProjectRoleName">The new project-specific role.</param>
public sealed record UpdateParticipantRequest(string ProjectRoleName);

/// <summary>Identifies a user-level role and its display name.</summary>
/// <param name="Id">The role ID.</param>
/// <param name="Code">The machine-readable role code.</param>
/// <param name="Name">The role display name.</param>
public sealed record UserRoleDto(Guid Id, string Code, string Name);

/// <summary>Exposes account and role information without the stored password hash.</summary>
/// <param name="Id">The user ID.</param>
/// <param name="Email">The account email address.</param>
/// <param name="DisplayName">The public-facing account name within the application.</param>
/// <param name="IsActive">Whether the account is enabled.</param>
/// <param name="IDUserRole">The ID of the assigned user role.</param>
/// <param name="RoleCode">The machine-readable code of the assigned role.</param>
/// <param name="RoleName">The assigned role's display name.</param>
public sealed record UserDto(Guid Id, string Email, string DisplayName, bool IsActive, Guid IDUserRole, string RoleCode, string RoleName);

/// <summary>Exposes project details together with its owner and primary timeline reference.</summary>
/// <param name="Id">The project ID.</param>
/// <param name="Code">The project code.</param>
/// <param name="Name">The project display name.</param>
/// <param name="Description">The optional project description.</param>
/// <param name="OwnerId">The ID of the project owner.</param>
/// <param name="OwnerDisplayName">The owner's display name.</param>
/// <param name="PrimaryTimelineId">The ID of the primary timeline, when set.</param>
/// <param name="CreatedAtUtc">The UTC creation time.</param>
/// <param name="UpdatedAtUtc">The UTC time of the last update.</param>
public sealed record ProjectDto(
    Guid Id, string Code, string Name, string? Description, Guid OwnerId, string OwnerDisplayName,
    Guid? PrimaryTimelineId, DateTime CreatedAtUtc, DateTime UpdatedAtUtc);

/// <summary>Exposes a timeline and identifying details for its parent project.</summary>
/// <param name="Id">The timeline ID.</param>
/// <param name="ProjectId">The parent project's ID.</param>
/// <param name="Code">The timeline code within the project.</param>
/// <param name="Name">The timeline display name.</param>
/// <param name="ProjectCode">The parent project's code.</param>
/// <param name="ProjectName">The parent project's display name.</param>
/// <param name="CreatedAtUtc">The UTC creation time.</param>
/// <param name="UpdatedAtUtc">The UTC time of the last update.</param>
public sealed record TimelineDto(
    Guid Id, Guid ProjectId, string Code, string Name, string ProjectCode, string ProjectName,
    DateTime CreatedAtUtc, DateTime UpdatedAtUtc);

/// <summary>Identifies an entry's author for display.</summary>
/// <param name="Id">The author's user ID.</param>
/// <param name="DisplayName">The author's display name.</param>
public sealed record AuthorDisplayDto(Guid Id, string DisplayName);

/// <summary>Exposes attachment metadata when the parent entry is already known.</summary>
/// <param name="Id">The artifact ID.</param>
/// <param name="FileName">The displayed file name.</param>
/// <param name="ContentType">The recorded media type.</param>
/// <param name="Length">The recorded length in bytes.</param>
/// <param name="CreatedAtUtc">The UTC creation time.</param>
public sealed record ArtifactSummaryDto(Guid Id, string FileName, string ContentType, long Length, DateTime CreatedAtUtc);

/// <summary>Represents an entry in a list, with a preview instead of the full body.</summary>
/// <param name="Id">The entry ID.</param>
/// <param name="TimelineId">The ID of the containing timeline.</param>
/// <param name="EntryNumber">The sequence number within the timeline.</param>
/// <param name="Title">The entry headline.</param>
/// <param name="Preview">The entry body preview.</param>
/// <param name="Status">The entry's current status.</param>
/// <param name="Author">The author's display information.</param>
/// <param name="Artifacts">Metadata for the attached artifacts.</param>
/// <param name="CreatedAtUtc">The UTC creation time.</param>
/// <param name="UpdatedAtUtc">The UTC time of the last update.</param>
public sealed record EntryListDto(
    Guid Id, Guid TimelineId, int EntryNumber, string Title, string Preview, string Status,
    AuthorDisplayDto Author, IReadOnlyList<ArtifactSummaryDto> Artifacts, DateTime CreatedAtUtc, DateTime UpdatedAtUtc);

/// <summary>Represents the full entry body with author and attachment details.</summary>
/// <param name="Id">The entry ID.</param>
/// <param name="TimelineId">The ID of the containing timeline.</param>
/// <param name="EntryNumber">The sequence number within the timeline.</param>
/// <param name="Title">The entry headline.</param>
/// <param name="Content">The full entry body.</param>
/// <param name="Status">The entry's current status.</param>
/// <param name="Author">The author's display information.</param>
/// <param name="Artifacts">Metadata for the attached artifacts.</param>
/// <param name="CreatedAtUtc">The UTC creation time.</param>
/// <param name="UpdatedAtUtc">The UTC time of the last update.</param>
public sealed record EntryDetailDto(
    Guid Id, Guid TimelineId, int EntryNumber, string Title, string Content, string Status,
    AuthorDisplayDto Author, IReadOnlyList<ArtifactSummaryDto> Artifacts, DateTime CreatedAtUtc, DateTime UpdatedAtUtc);

/// <summary>Represents an entry with flat author fields and no attachment collection.</summary>
/// <param name="Id">The entry ID.</param>
/// <param name="TimelineId">The ID of the containing timeline.</param>
/// <param name="EntryNumber">The sequence number within the timeline.</param>
/// <param name="Title">The entry headline.</param>
/// <param name="Content">The full entry body.</param>
/// <param name="Status">The entry's current status.</param>
/// <param name="AuthorId">The author's user ID.</param>
/// <param name="AuthorDisplayName">The author's display name.</param>
/// <param name="CreatedAtUtc">The UTC creation time.</param>
/// <param name="UpdatedAtUtc">The UTC time of the last update.</param>
public sealed record EntryDto(
    Guid Id, Guid TimelineId, int EntryNumber, string Title, string Content, string Status,
    Guid AuthorId, string AuthorDisplayName, DateTime CreatedAtUtc, DateTime UpdatedAtUtc);

/// <summary>Exposes attachment metadata along with the ID of the parent entry.</summary>
/// <param name="Id">The artifact ID.</param>
/// <param name="EntryId">The ID of the entry that owns the artifact.</param>
/// <param name="FileName">The displayed file name.</param>
/// <param name="ContentType">The recorded media type.</param>
/// <param name="Length">The recorded length in bytes.</param>
/// <param name="CreatedAtUtc">The UTC creation time.</param>
public sealed record ArtifactDto(Guid Id, Guid EntryId, string FileName, string ContentType, long Length, DateTime CreatedAtUtc);

/// <summary>Connects a project membership to a user and their role in that project.</summary>
/// <param name="Id">The participant record ID.</param>
/// <param name="ProjectId">The project ID.</param>
/// <param name="UserId">The participant's user ID.</param>
/// <param name="Email">The participant's account email address.</param>
/// <param name="DisplayName">The participant's display name.</param>
/// <param name="ProjectRoleName">The role assigned within this project.</param>
public sealed record ParticipantDto(Guid Id, Guid ProjectId, Guid UserId, string Email, string DisplayName, string ProjectRoleName);

/// <summary>Identifies a user in collaborator selection.</summary>
/// <param name="Id">The user's ID.</param>
/// <param name="Email">The user's account email address.</param>
/// <param name="DisplayName">The user's display name.</param>
public sealed record CollaboratorUserDto(Guid Id, string Email, string DisplayName);

// Provider-neutral contracts. Implementations may be added without coupling the business layer to an AI vendor.

/// <summary>Identifies the source version to index for retrieval-augmented generation (RAG).</summary>
/// <param name="ProjectId">The project to index.</param>
/// <param name="TimelineId">The timeline to index, if a specific one is requested.</param>
/// <param name="SourceVersion">The version of the source material to index.</param>
public sealed record RagIndexRequest(Guid ProjectId, Guid? TimelineId, string SourceVersion);

/// <summary>Reports the outcome of a RAG indexing request.</summary>
/// <param name="ProjectId">The project associated with the index operation.</param>
/// <param name="TimelineId">The associated timeline, if one was specified.</param>
/// <param name="Status">The reported indexing status.</param>
/// <param name="CompletedAtUtc">The UTC completion time, when available.</param>
public sealed record RagIndexResult(Guid ProjectId, Guid? TimelineId, string Status, DateTime? CompletedAtUtc);

/// <summary>Requests relevant indexed material for a project query.</summary>
/// <param name="ProjectId">The project to search.</param>
/// <param name="Query">The search text.</param>
/// <param name="MaxResults">The requested upper limit on returned hits.</param>
public sealed record RagQueryRequest(Guid ProjectId, string Query, int MaxResults = 10);

/// <summary>Reports a RAG query's status and retrieved excerpts.</summary>
/// <param name="ProjectId">The project that was searched.</param>
/// <param name="Query">The submitted search text.</param>
/// <param name="Hits">The returned matches.</param>
/// <param name="Status">The reported query status.</param>
public sealed record RagQueryResult(Guid ProjectId, string Query, IReadOnlyList<RagQueryHit> Hits, string Status);

/// <summary>Describes a scored excerpt returned by RAG retrieval.</summary>
/// <param name="Source">The reference to the matching source.</param>
/// <param name="Excerpt">The text retrieved from that source.</param>
/// <param name="Score">The relevance score reported by the provider.</param>
public sealed record RagQueryHit(string Source, string Excerpt, double Score);

/// <summary>Requests a lifecycle analysis for a versioned timeline snapshot.</summary>
/// <param name="ProjectId">The project containing the timeline.</param>
/// <param name="TimelineId">The timeline being analyzed.</param>
/// <param name="SnapshotVersion">The version of the snapshot to analyze.</param>
public sealed record LifecycleSnapshotRequest(Guid ProjectId, Guid TimelineId, string SnapshotVersion);

/// <summary>Reports findings from a timeline snapshot lifecycle analysis.</summary>
/// <param name="ProjectId">The project containing the analyzed timeline.</param>
/// <param name="TimelineId">The analyzed timeline.</param>
/// <param name="Status">The reported analysis status.</param>
/// <param name="AnalyzedAtUtc">The UTC analysis time, when available.</param>
/// <param name="Findings">The findings reported by the analysis.</param>
public sealed record LifecycleSnapshotReadModel(
    Guid ProjectId, Guid TimelineId, string Status, DateTime? AnalyzedAtUtc, IReadOnlyList<string> Findings);

/// <summary>Requests a check for inconsistencies in a versioned timeline snapshot.</summary>
/// <param name="ProjectId">The project containing the timeline.</param>
/// <param name="TimelineId">The timeline being checked.</param>
/// <param name="SnapshotVersion">The version of the snapshot to check.</param>
public sealed record IncongruityAnalysisRequest(Guid ProjectId, Guid TimelineId, string SnapshotVersion);

/// <summary>Reports the status and findings of a timeline inconsistency check.</summary>
/// <param name="ProjectId">The project containing the analyzed timeline.</param>
/// <param name="TimelineId">The analyzed timeline.</param>
/// <param name="Status">The reported analysis status.</param>
/// <param name="Findings">The inconsistencies reported by the analysis.</param>
public sealed record IncongruityAnalysisReadModel(Guid ProjectId, Guid TimelineId, string Status, IReadOnlyList<string> Findings);

/// <summary>Defines provider-neutral indexing for retrieval-augmented generation.</summary>
public interface IRagIndexService
{
    /// <summary>Indexes the requested source version and reports the indexing status.</summary>
    Task<RagIndexResult> IndexAsync(RagIndexRequest request, CancellationToken ct);
}

/// <summary>Defines provider-neutral querying against a retrieval index.</summary>
public interface IRagQueryService
{
    /// <summary>Retrieves relevant excerpts for the supplied project query.</summary>
    Task<RagQueryResult> QueryAsync(RagQueryRequest request, CancellationToken ct);
}

/// <summary>Defines provider-neutral analysis of project timeline snapshots.</summary>
public interface ILifecycleAnalysisService
{
    /// <summary>Analyzes the lifecycle represented by the requested snapshot version.</summary>
    Task<LifecycleSnapshotReadModel> AnalyzeSnapshotAsync(LifecycleSnapshotRequest request, CancellationToken ct);

    /// <summary>Looks for inconsistencies in the requested snapshot version.</summary>
    Task<IncongruityAnalysisReadModel> AnalyzeIncongruitiesAsync(IncongruityAnalysisRequest request, CancellationToken ct);
}

/// <summary>Submits a summary for review on a timeline.</summary>
/// <param name="TimelineId">The timeline the review concerns.</param>
/// <param name="Summary">The review summary.</param>
public sealed record MergeReviewRequest(Guid TimelineId, string Summary);

/// <summary>Requests a change to a merge review's status.</summary>
/// <param name="Status">The requested status.</param>
public sealed record MergeReviewStatusRequest(string Status);

/// <summary>Exposes the review summary, current status, and authorship.</summary>
/// <param name="Id">The merge review ID.</param>
/// <param name="TimelineId">The timeline the review concerns.</param>
/// <param name="AuthorId">The user who submitted the review.</param>
/// <param name="Summary">The stored review summary.</param>
/// <param name="Status">The current review status.</param>
/// <param name="CreatedAtUtc">The UTC creation time.</param>
/// <param name="UpdatedAtUtc">The UTC time of the last update.</param>
public sealed record MergeReviewDto(
    Guid Id, Guid TimelineId, Guid AuthorId, string Summary, string Status, DateTime CreatedAtUtc, DateTime UpdatedAtUtc);

/// <summary>Defines merge-review operations scoped to timelines and their projects.</summary>
public interface IMergeReviewService
{
    /// <summary>Creates a review after checking the author's write access to the timeline's project.</summary>
    Task<MergeReviewDto> CreateAsync(MergeReviewRequest request, Guid authorId, bool administrator, CancellationToken ct);

    /// <summary>Lists the timeline's reviews newest first after checking the caller's project read access.</summary>
    Task<IReadOnlyList<MergeReviewDto>> ListAsync(Guid timelineId, Guid userId, bool administrator, CancellationToken ct);

    /// <summary>Changes a review's status after checking project write access, or returns null if the review is missing.</summary>
    Task<MergeReviewDto?> UpdateStatusAsync(Guid id, string status, Guid userId, bool administrator, CancellationToken ct);
}
