using IdentityServerProject.Admin.IntegrationTests.Infrastructure;
using IdentityServerProject.Data;
using IdentityServerProject.Data.Adapters;
using IdentityServerProject.Services;
using IdentityServerProject.Services.Users;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Moq;

namespace IdentityServerProject.Admin.IntegrationTests.Users;

/// <summary>
///     Focused adapter tests for <see cref="EfIdentityUserAdministrationStore" /> covering paths that
///     need a mocked <see cref="UserManager{TUser}" /> rather than end-to-end DI resolution - namely,
///     how a mid-sequence Identity failure during unlock is reported without partially applying the
///     remaining step. The rest of the port's behavior is exercised indirectly through
///     <see cref="UserListServiceTests" />, <see cref="UserCreateServiceTests" />, and
///     <see cref="UserDetailsServiceTests" /> via the real (SQLite in-memory) DI container.
/// </summary>
public class EfIdentityUserAdministrationStoreTests : IClassFixture<AdminWebFactory>
{
    private readonly AdminWebFactory _factory;

    public EfIdentityUserAdministrationStoreTests(AdminWebFactory factory)
    {
        _factory = factory;
    }

    private static ApplicationUser MakeUser(string tag, string suffix) => new()
    {
        Id = $"{tag}-user-{suffix}",
        UserName = $"{tag}-username-{suffix}",
        Email = $"{tag}-email-{suffix}@sales.local",
        FullName = $"{tag} User {suffix}",
        LockoutEnabled = true
    };

    [Fact]
    public async Task UnlockUserAsync_SetLockoutFailure_ReturnsIdentityErrorsWithoutResettingAccessFailures()
    {
        ApplicationUser user = MakeUser(Guid.NewGuid().ToString("N"), "lockout-failure");
        Mock<UserManager<ApplicationUser>> userManager = CreateUserManager();
        userManager.Setup(manager => manager.FindByIdAsync(user.Id)).ReturnsAsync(user);
        userManager
            .Setup(manager => manager.SetLockoutEndDateAsync(user, null))
            .ReturnsAsync(IdentityResult.Failed(new IdentityError { Description = "Lockout state update failed." }));

        await _factory.RunInScopeAsync(async sp =>
        {
            var store = new EfIdentityUserAdministrationStore(
                sp.GetRequiredService<ApplicationDbContext>(),
                userManager.Object,
                sp.GetRequiredService<RoleManager<IdentityRole>>(),
                sp.GetRequiredService<TimeProvider>());

            UserUnlockOutcome outcome = await store.UnlockUserAsync(UserId.Create(user.Id));

            Assert.Equal(UserUnlockStatus.Failed, outcome.Result.Status);
            Assert.Equal("Lockout state update failed.", Assert.Single(outcome.Result.Errors));
            Assert.Equal(user.UserName, outcome.TargetName);
            userManager.Verify(manager => manager.ResetAccessFailedCountAsync(It.IsAny<ApplicationUser>()),
                Times.Never);
        });
    }

    [Fact]
    public async Task UnlockUserAsync_ResetAccessFailuresFailure_ReturnsIdentityErrors()
    {
        ApplicationUser user = MakeUser(Guid.NewGuid().ToString("N"), "reset-failure");
        Mock<UserManager<ApplicationUser>> userManager = CreateUserManager();
        userManager.Setup(manager => manager.FindByIdAsync(user.Id)).ReturnsAsync(user);
        userManager
            .Setup(manager => manager.SetLockoutEndDateAsync(user, null))
            .ReturnsAsync(IdentityResult.Success);
        userManager
            .Setup(manager => manager.ResetAccessFailedCountAsync(user))
            .ReturnsAsync(IdentityResult.Failed(new IdentityError { Description = "Access-failure reset failed." }));

        await _factory.RunInScopeAsync(async sp =>
        {
            var store = new EfIdentityUserAdministrationStore(
                sp.GetRequiredService<ApplicationDbContext>(),
                userManager.Object,
                sp.GetRequiredService<RoleManager<IdentityRole>>(),
                sp.GetRequiredService<TimeProvider>());

            UserUnlockOutcome outcome = await store.UnlockUserAsync(UserId.Create(user.Id));

            Assert.Equal(UserUnlockStatus.Failed, outcome.Result.Status);
            Assert.Equal("Access-failure reset failed.", Assert.Single(outcome.Result.Errors));
        });
    }

    [Fact]
    public async Task UnlockUserAsync_UserNotFound_ReturnsNotFoundWithRawIdAsTargetName()
    {
        Mock<UserManager<ApplicationUser>> userManager = CreateUserManager();
        userManager.Setup(manager => manager.FindByIdAsync("missing-user")).ReturnsAsync((ApplicationUser?)null);

        await _factory.RunInScopeAsync(async sp =>
        {
            var store = new EfIdentityUserAdministrationStore(
                sp.GetRequiredService<ApplicationDbContext>(),
                userManager.Object,
                sp.GetRequiredService<RoleManager<IdentityRole>>(),
                sp.GetRequiredService<TimeProvider>());

            UserUnlockOutcome outcome = await store.UnlockUserAsync(UserId.Create("missing-user"));

            Assert.Equal(UserUnlockStatus.NotFound, outcome.Result.Status);
            Assert.Equal("missing-user", outcome.TargetName);
        });
    }

    [Fact]
    public async Task LockoutEvaluation_UsesInjectedTimeProviderForGetUsersAndFindUserDetails()
    {
        string tag = Guid.NewGuid().ToString("N");
        var start = new DateTimeOffset(2026, 10, 15, 14, 0, 0, TimeSpan.Zero);
        DateTimeOffset lockoutEnd = start.AddMinutes(10);
        var fakeTime = new FakeTimeProvider(start);

        ApplicationUser user = MakeUser(tag, "lockout-boundary");
        user.LockoutEnd = lockoutEnd;

        await _factory.RunInScopeAsync(async sp =>
        {
            UserManager<ApplicationUser> userManager = sp.GetRequiredService<UserManager<ApplicationUser>>();
            IdentityResult createResult = await userManager.CreateAsync(user, "P@ssw0rd123456!");
            Assert.True(createResult.Succeeded);
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            var store = new EfIdentityUserAdministrationStore(
                sp.GetRequiredService<ApplicationDbContext>(),
                sp.GetRequiredService<UserManager<ApplicationUser>>(),
                sp.GetRequiredService<RoleManager<IdentityRole>>(),
                fakeTime);

            // Before lockoutEnd: locked out
            ListResult<UserListItem> listBefore =
                await store.GetUsersAsync(new ListQuery(user.UserName, Pagination.From(1, 10)));
            UserListItem listedBefore = Assert.Single(listBefore.Items);
            Assert.True(listedBefore.IsLockedOut);
            Assert.Equal(lockoutEnd, listedBefore.LockoutEnd);

            UserAccountDetails? detailsBefore = await store.FindUserDetailsAsync(UserId.Create(user.Id));
            Assert.NotNull(detailsBefore);
            Assert.True(detailsBefore!.IsLockedOut);

            // Advance to exact lockoutEnd boundary: no longer locked out (strict > comparison)
            fakeTime.Advance(TimeSpan.FromMinutes(10));

            ListResult<UserListItem> listAtBoundary =
                await store.GetUsersAsync(new ListQuery(user.UserName, Pagination.From(1, 10)));
            UserListItem listedAtBoundary = Assert.Single(listAtBoundary.Items);
            Assert.False(listedAtBoundary.IsLockedOut);

            UserAccountDetails? detailsAtBoundary = await store.FindUserDetailsAsync(UserId.Create(user.Id));
            Assert.NotNull(detailsAtBoundary);
            Assert.False(detailsAtBoundary!.IsLockedOut);
        });
    }

    private static Mock<UserManager<ApplicationUser>> CreateUserManager() => new(
        Mock.Of<IUserStore<ApplicationUser>>(),
        null!,
        null!,
        null!,
        null!,
        null!,
        null!,
        null!,
        null!);
}