using IdentityServerProject.Mobile.Core.Domain;

namespace IdentityServerProject.Mobile.Core.Services;

public sealed record NoteSummaryItem(Guid Id, string Title, DateTimeOffset UpdatedAt, SyncStatus SyncStatus);

public sealed record NoteHomeSummary(int TotalCount, int PendingCount, IReadOnlyList<NoteSummaryItem> RecentNotes);

public interface INoteService
{
    /// <summary>Notes whose title or body contains <paramref name="term" />; all of them when blank. Most recently edited first.</summary>
    Task<IReadOnlyList<Note>> SearchAsync(string? term, CancellationToken cancellationToken = default);

    /// <summary>Returns note counts and up to <paramref name="recentCount" /> most recently edited note headers without bodies.</summary>
    Task<NoteHomeSummary> GetHomeSummaryAsync(int recentCount = 5, CancellationToken cancellationToken = default);

    Task<Note?> GetAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>Creates the note when <see cref="SyncEntity.Id" /> is empty, otherwise updates it. Returns the stored copy.</summary>
    /// <exception cref="System.ComponentModel.DataAnnotations.ValidationException">The note is not valid.</exception>
    Task<Note> SaveAsync(Note note, CancellationToken cancellationToken = default);

    Task DeleteAsync(Guid id, CancellationToken cancellationToken = default);
}
