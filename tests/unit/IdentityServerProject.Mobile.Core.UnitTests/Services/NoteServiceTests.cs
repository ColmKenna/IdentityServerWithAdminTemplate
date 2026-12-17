using System.ComponentModel.DataAnnotations;
using IdentityServerProject.Mobile.Core.Components;
using IdentityServerProject.Mobile.Core.Data;
using IdentityServerProject.Mobile.Core.Domain;
using IdentityServerProject.Mobile.Core.Services;
using IdentityServerProject.Mobile.Core.UnitTests.Infrastructure;

namespace IdentityServerProject.Mobile.Core.UnitTests.Services;

public sealed class NoteServiceTests : IAsyncLifetime
{
    private readonly ClientHarness app = new();

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await app.DisposeAsync();

    [Fact]
    public async Task Save_NewNote_GetsAnIdAndIsQueuedForSync()
    {
        Note saved = await app.Notes.SaveAsync(new Note { Title = "Shopping list" });

        Assert.NotEqual(Guid.Empty, saved.Id);
        Assert.Equal(SyncStatus.Pending, saved.SyncStatus);
        Assert.Null(saved.ServerVersion);
        Assert.Equal(app.Time.GetUtcNow(), saved.CreatedAt);
        Assert.Equal("Shopping list", (await app.Notes.GetAsync(saved.Id))!.Title);
    }

    [Fact]
    public async Task Save_TrimsTextAndStoresABlankBodyAsNull()
    {
        Note saved = await app.Notes.SaveAsync(new Note { Title = "  Shopping list  ", Body = "   " });

        Assert.Equal("Shopping list", saved.Title);
        Assert.Null(saved.Body);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Save_WithoutATitle_IsRefused(string title)
    {
        await Assert.ThrowsAsync<ValidationException>(() => app.Notes.SaveAsync(new Note { Title = title }));

        Assert.Empty(await app.Notes.SearchAsync(null));
    }

    [Fact]
    public async Task Save_ATitleThatIsTooLong_IsRefused()
    {
        await Assert.ThrowsAsync<ValidationException>(() => app.Notes.SaveAsync(new Note { Title = new string('x', 201) }));
    }

    [Fact]
    public async Task Save_Existing_UpdatesTheRecordAndRequeuesIt()
    {
        Note created = await app.AddNoteAsync("Shopping list");
        await app.MarkEverythingSyncedAsync("v1");
        app.Time.Advance(TimeSpan.FromMinutes(5));

        Note edit = (await app.Notes.GetAsync(created.Id))!;
        edit.Title = "Weekly shop";
        await app.Notes.SaveAsync(edit);

        Note stored = (await app.Notes.GetAsync(created.Id))!;
        Assert.Equal("Weekly shop", stored.Title);
        Assert.Equal(SyncStatus.Pending, stored.SyncStatus);
        Assert.Equal("v1", stored.ServerVersion);
        Assert.Equal(created.CreatedAt, stored.CreatedAt);
        Assert.Equal(app.Time.GetUtcNow(), stored.UpdatedAt);
    }

    [Fact]
    public async Task Save_AnEditClearsTheServersPreviousRefusal()
    {
        Note created = await app.AddNoteAsync();
        await using (MobileDbContext context = await app.Database.OpenAsync())
        {
            (await context.Notes.SingleAsync()).SyncError = "Title already exists";
            await context.SaveChangesAsync();
        }

        Note edit = (await app.Notes.GetAsync(created.Id))!;
        edit.Title = "Different title";
        await app.Notes.SaveAsync(edit);

        Assert.Null((await app.Notes.GetAsync(created.Id))!.SyncError);
    }

    [Fact]
    public async Task Save_OfANoteThatNoLongerExists_IsRefused()
    {
        await Assert.ThrowsAsync<ValidationException>(() =>
            app.Notes.SaveAsync(new Note { Id = Guid.NewGuid(), Title = "Ghost" }));
    }

    [Fact]
    public async Task Search_MatchesTitleAndBody_IgnoringCase_MostRecentlyEditedFirst()
    {
        await app.AddNoteAsync("Harbour trip", "Bring a coat");
        app.Time.Advance(TimeSpan.FromMinutes(1));
        await app.AddNoteAsync("Packing", "Tickets for the HARBOUR ferry");
        app.Time.Advance(TimeSpan.FromMinutes(1));
        await app.AddNoteAsync("Unrelated");

        Assert.Equal(["Unrelated", "Packing", "Harbour trip"], (await app.Notes.SearchAsync(null)).Select(n => n.Title));
        Assert.Equal(["Packing", "Harbour trip"], (await app.Notes.SearchAsync("harbour")).Select(n => n.Title));
    }

    [Fact]
    public async Task Search_TreatsPercentAndUnderscoreLiterally()
    {
        await app.AddNoteAsync("100% done");
        await app.AddNoteAsync("Plain title");

        Assert.Equal(["100% done"], (await app.Notes.SearchAsync("%")).Select(n => n.Title));
        Assert.Empty(await app.Notes.SearchAsync("_"));
    }

    [Fact]
    public async Task SearchPage_RespectsSkipAndTakeBounds_ReturnsTotalCount_AndOrdersMostRecentFirst()
    {
        for (int i = 1; i <= 10; i++)
        {
            app.Time.Advance(TimeSpan.FromMinutes(1));
            await app.AddNoteAsync($"Note {i:D2}", $"Body {i:D2}");
        }

        NoteSummaryPage page1 = await app.Notes.SearchPageAsync(null, skip: 0, take: 3);
        NoteSummaryPage page2 = await app.Notes.SearchPageAsync(null, skip: 3, take: 4);
        NoteSummaryPage page3 = await app.Notes.SearchPageAsync(null, skip: 9, take: 5);

        Assert.Equal(10, page1.TotalCount);
        Assert.Equal(["Note 10", "Note 09", "Note 08"], page1.Items.Select(n => n.Title));

        Assert.Equal(10, page2.TotalCount);
        Assert.Equal(["Note 07", "Note 06", "Note 05", "Note 04"], page2.Items.Select(n => n.Title));

        Assert.Equal(10, page3.TotalCount);
        Assert.Equal(["Note 01"], page3.Items.Select(n => n.Title));
    }

    [Fact]
    public async Task SearchPage_MatchesTitleAndBody_IgnoringCase_AndTreatsWildcardsLiterally()
    {
        await app.AddNoteAsync("Harbour 100%", "Bring a coat");
        app.Time.Advance(TimeSpan.FromMinutes(1));
        await app.AddNoteAsync("Packing", "Tickets for the HARBOUR_ferry");
        app.Time.Advance(TimeSpan.FromMinutes(1));
        await app.AddNoteAsync("Unrelated", "Nothing matching here");

        NoteSummaryPage harbour = await app.Notes.SearchPageAsync("harbour", skip: 0, take: 10);
        NoteSummaryPage percent = await app.Notes.SearchPageAsync("%", skip: 0, take: 10);
        NoteSummaryPage underscore = await app.Notes.SearchPageAsync("_", skip: 0, take: 10);

        Assert.Equal(2, harbour.TotalCount);
        Assert.Equal(["Packing", "Harbour 100%"], harbour.Items.Select(n => n.Title));

        Assert.Equal(1, percent.TotalCount);
        Assert.Equal(["Harbour 100%"], percent.Items.Select(n => n.Title));

        Assert.Equal(1, underscore.TotalCount);
        Assert.Equal(["Packing"], underscore.Items.Select(n => n.Title));
    }

    [Fact]
    public async Task SearchPage_ProjectsBoundedBodyPreview_MatchingFormatExcerptForAllBodyShapes()
    {
        string singleLineShort = "Short single-line note";
        string singleLineExact80 = new('a', 80);
        string multiLine = "First line of multi-line note\r\n" + new string('m', 3500);
        string long4000 = string.Concat(Enumerable.Repeat("word ", 800)); // 4,000 chars

        (string Title, string? Body)[] cases =
        [
            ("Null body", null),
            ("Single line short", singleLineShort),
            ("Single line 80", singleLineExact80),
            ("Multi line", multiLine),
            ("Long 4000", long4000)
        ];

        Dictionary<Guid, Note> saved = [];
        foreach ((string title, string? body) in cases)
        {
            app.Time.Advance(TimeSpan.FromMinutes(1));
            Note note = await app.AddNoteAsync(title, body);
            saved[note.Id] = note;
        }

        NoteSummaryPage page = await app.Notes.SearchPageAsync(null, skip: 0, take: 10);

        Assert.Equal(cases.Length, page.TotalCount);
        Assert.Equal(cases.Length, page.Items.Count);
        foreach (NoteSummary summary in page.Items)
        {
            Note full = saved[summary.Id];
            if (summary.BodyPreview is not null)
            {
                Assert.True(summary.BodyPreview.Length <= NoteService.BodyPreviewLength);
            }

            Assert.Equal(Format.Excerpt(full.Body), Format.Excerpt(summary.BodyPreview));
        }
    }

    [Fact]
    public async Task SearchPage_HandlesBoundaryArgumentsGracefully()
    {
        await app.AddNoteAsync("Only note", "Body");

        NoteSummaryPage zeroTake = await app.Notes.SearchPageAsync(null, skip: 0, take: 0);
        NoteSummaryPage pastEnd = await app.Notes.SearchPageAsync(null, skip: 5, take: 10);
        NoteSummaryPage negativeArgs = await app.Notes.SearchPageAsync(null, skip: -3, take: -2);

        Assert.Equal(1, zeroTake.TotalCount);
        Assert.Empty(zeroTake.Items);

        Assert.Equal(1, pastEnd.TotalCount);
        Assert.Empty(pastEnd.Items);

        Assert.Equal(1, negativeArgs.TotalCount);
        Assert.Empty(negativeArgs.Items);
    }

    [Fact]
    public async Task Delete_ANoteTheServerNeverSaw_RemovesIt()
    {
        Note note = await app.AddNoteAsync();
        Note other = await app.AddNoteAsync("Other");

        await app.Notes.DeleteAsync(note.Id);

        Assert.Null(await app.RawAsync<Note>(note.Id));
        Assert.NotNull(await app.RawAsync<Note>(other.Id));
    }

    [Fact]
    public async Task Delete_ANoteTheServerKnows_LeavesATombstoneToReportLater()
    {
        Note note = await app.AddNoteAsync();
        await app.MarkEverythingSyncedAsync();

        await app.Notes.DeleteAsync(note.Id);

        Note tombstone = (await app.RawAsync<Note>(note.Id))!;
        Assert.True(tombstone.IsDeleted);
        Assert.Equal(SyncStatus.Pending, tombstone.SyncStatus);
        Assert.Empty(await app.Notes.SearchAsync(null));
        Assert.Null(await app.Notes.GetAsync(note.Id));
    }

    [Fact]
    public async Task EveryEdit_AnnouncesALocalChange()
    {
        List<ChangeOrigin> raised = [];
        app.DataChanges.Changed += raised.Add;

        Note note = await app.AddNoteAsync();
        await app.Notes.DeleteAsync(note.Id);

        Assert.Equal([ChangeOrigin.Local, ChangeOrigin.Local], raised);
    }
}
