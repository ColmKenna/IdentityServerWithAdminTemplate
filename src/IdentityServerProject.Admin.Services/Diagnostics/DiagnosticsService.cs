using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.Models;
using Duende.IdentityServer.Services;
using IdentityServerProject.Services.Users;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;

namespace IdentityServerProject.Services.Diagnostics;

public class DiagnosticsService(
    IIdentityDiagnosticsStore identityStore,
    ConfigurationDbContext configurationDbContext,
    PersistedGrantDbContext persistedGrantDbContext,
    IKeyMaterialService keyMaterialService,
    ReservedClaimTypePolicy reservedClaimTypes,
    ILogger<DiagnosticsService> logger) : IDiagnosticsService
{
    private readonly ConfigurationDbContext _configurationDbContext = configurationDbContext;
    private readonly IIdentityDiagnosticsStore _identityStore = identityStore;
    private readonly IKeyMaterialService _keyMaterialService = keyMaterialService;
    private readonly ILogger<DiagnosticsService> _logger = logger;
    private readonly PersistedGrantDbContext _persistedGrantDbContext = persistedGrantDbContext;
    private readonly ReservedClaimTypePolicy _reservedClaimTypes = reservedClaimTypes;

    public Task<DiagnosticsModel> GetDiagnosticsAsync(CancellationToken cancellationToken = default) =>
        GetDiagnosticsAsync(IIdentityDiagnosticsStore.DefaultMaxClaimHolders, cancellationToken);

    public Task<DiagnosticsModel> GetDiagnosticsAsync(
        int maxReservedClaimHolders,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxReservedClaimHolders);
        return GetDiagnosticsCoreAsync(includeHolders: true, maxReservedClaimHolders, cancellationToken);
    }

    public Task<DiagnosticsModel> GetDashboardDiagnosticsAsync(CancellationToken cancellationToken = default) =>
        GetDiagnosticsCoreAsync(includeHolders: false, maxReservedClaimHolders: 0, cancellationToken);

    private async Task<DiagnosticsModel> GetDiagnosticsCoreAsync(
        bool includeHolders,
        int maxReservedClaimHolders,
        CancellationToken cancellationToken)
    {
        var model = new DiagnosticsModel
        {
            StoreHealth =
            {
                await CheckStoreAsync("Identity Store", _identityStore.CanConnectAsync, _logger, cancellationToken),
                await CheckStoreAsync("Configuration Store", _configurationDbContext.Database.CanConnectAsync, _logger,
                    cancellationToken),
                await CheckStoreAsync("Operational Store", _persistedGrantDbContext.Database.CanConnectAsync, _logger,
                    cancellationToken)
            }
        };

        try
        {
            SigningCredentials? signingCredential =
                await _keyMaterialService.GetSigningCredentialsAsync(null, cancellationToken);
            model.SigningKeyId = signingCredential?.Key.KeyId;
            model.SigningAlgorithm = signingCredential?.Algorithm;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load signing credentials from key material service.");
            model.SigningKeyId = "(error)";
            model.SigningAlgorithm = "(error)";
        }

        if (includeHolders)
        {
            try
            {
                IReadOnlyCollection<SecurityKeyInfo> validationKeys =
                    await _keyMaterialService.GetValidationKeysAsync(cancellationToken);
                model.ActiveValidationKeys = validationKeys
                    .Select(k => new SigningKeySummary
                    {
                        KeyId = k.Key.KeyId ?? "(unknown)",
                        Algorithm = k.SigningAlgorithm,
                        IsX509Certificate = k.Key is X509SecurityKey
                    })
                    .ToList();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load validation keys from key material service.");
                model.ActiveValidationKeys = [];
            }
        }

        try
        {
            if (includeHolders)
            {
                ClaimHoldersPage page =
                    await FindReservedClaimHoldersAsync(maxReservedClaimHolders, cancellationToken);
                model.ReservedClaimHolders = page.Holders.ToList();
                model.TotalReservedClaimHolders = page.TotalCount;
            }
            else
            {
                model.TotalReservedClaimHolders = await CountReservedClaimHoldersAsync(cancellationToken);
                model.ReservedClaimHolders = [];
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to query reserved claim holders.");
            model.ReservedClaimHolders = [];
            model.TotalReservedClaimHolders = 0;
        }

        return model;
    }

    /// <summary>
    ///     Reports user claims whose type the admin claim editor refuses to create — claims written
    ///     before that guard existed, or outside the admin UI.
    /// </summary>
    /// <remarks>
    ///     The reserved check is ordinal case-insensitive with a prefix rule, which no provider
    ///     translates to SQL reliably (SQLite compares strings case-sensitively by default, SQL Server
    ///     follows the column collation). So the distinct claim types are read first — a small set
    ///     whatever the row count — filtered in memory against the authoritative policy, and only the
    ///     matching types are then fetched with their holders.
    /// </remarks>
    private async Task<List<string>> FindReservedClaimTypesAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<string> distinctClaimTypes =
            await _identityStore.GetDistinctUserClaimTypesAsync(cancellationToken);

        return distinctClaimTypes
            .Where(t => _reservedClaimTypes.IsReserved(t))
            .ToList();
    }

    private async Task<int> CountReservedClaimHoldersAsync(CancellationToken cancellationToken)
    {
        List<string> reservedClaimTypes = await FindReservedClaimTypesAsync(cancellationToken);
        if (reservedClaimTypes.Count == 0)
            return 0;

        return await _identityStore.CountClaimHoldersAsync(reservedClaimTypes, cancellationToken);
    }

    private async Task<ClaimHoldersPage> FindReservedClaimHoldersAsync(
        int maxReservedClaimHolders,
        CancellationToken cancellationToken)
    {
        List<string> reservedClaimTypes = await FindReservedClaimTypesAsync(cancellationToken);
        if (reservedClaimTypes.Count == 0)
            return new ClaimHoldersPage([], 0);

        return await _identityStore.GetClaimHoldersAsync(
            reservedClaimTypes, maxReservedClaimHolders, cancellationToken);
    }

    private static async Task<StoreHealthStatus> CheckStoreAsync(
        string name,
        Func<CancellationToken, Task<bool>> canConnect,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        try
        {
            bool connected = await canConnect(cancellationToken);
            return new StoreHealthStatus
            {
                Name = name,
                IsHealthy = connected,
                Detail = connected ? "Connected" : "Unable to connect to the store."
            };
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Exception occurred while checking connectivity for store '{StoreName}'.", name);
            return new StoreHealthStatus
            {
                Name = name,
                IsHealthy = false,
                Detail = "An error occurred while checking store health."
            };
        }
    }
}