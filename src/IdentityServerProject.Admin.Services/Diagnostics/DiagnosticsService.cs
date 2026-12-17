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

    public async Task<DiagnosticsModel> GetDiagnosticsAsync(CancellationToken cancellationToken = default)
    {
        Task<(StoreHealthStatus Health, List<ReservedClaimHolder> ReservedClaimHolders)> identityLaneTask =
            CheckIdentityStoreLaneAsync(cancellationToken);
        Task<StoreHealthStatus> configurationStoreTask = CheckStoreAsync(
            "Configuration Store",
            _configurationDbContext.Database.CanConnectAsync,
            _logger,
            cancellationToken);
        Task<StoreHealthStatus> operationalStoreTask = CheckStoreAsync(
            "Operational Store",
            _persistedGrantDbContext.Database.CanConnectAsync,
            _logger,
            cancellationToken);
        Task<KeyMaterialDiagnostics> keyMaterialLaneTask = CheckKeyMaterialLaneAsync(cancellationToken);

        await Task.WhenAll(identityLaneTask, configurationStoreTask, operationalStoreTask, keyMaterialLaneTask);

        (StoreHealthStatus identityHealth, List<ReservedClaimHolder> reservedClaimHolders) = await identityLaneTask;
        StoreHealthStatus configurationHealth = await configurationStoreTask;
        StoreHealthStatus operationalHealth = await operationalStoreTask;
        KeyMaterialDiagnostics keyMaterial = await keyMaterialLaneTask;

        return new DiagnosticsModel
        {
            StoreHealth =
            {
                identityHealth,
                configurationHealth,
                operationalHealth
            },
            SigningKeyId = keyMaterial.SigningKeyId,
            SigningAlgorithm = keyMaterial.SigningAlgorithm,
            ActiveValidationKeys = keyMaterial.ActiveValidationKeys,
            ReservedClaimHolders = reservedClaimHolders
        };
    }

    private async Task<(StoreHealthStatus Health, List<ReservedClaimHolder> ReservedClaimHolders)>
        CheckIdentityStoreLaneAsync(CancellationToken cancellationToken)
    {
        // Keep connectivity and reserved-claim queries strictly sequential because
        // EfIdentityDiagnosticsStore shares one scoped ApplicationDbContext instance.
        StoreHealthStatus health = await CheckStoreAsync(
            "Identity Store",
            _identityStore.CanConnectAsync,
            _logger,
            cancellationToken);

        List<ReservedClaimHolder> reservedClaimHolders;
        try
        {
            reservedClaimHolders = await FindReservedClaimHoldersAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to query reserved claim holders.");
            reservedClaimHolders = [];
        }

        return (health, reservedClaimHolders);
    }

    private async Task<KeyMaterialDiagnostics> CheckKeyMaterialLaneAsync(CancellationToken cancellationToken)
    {
        string? signingKeyId;
        string? signingAlgorithm;
        try
        {
            SigningCredentials? signingCredential =
                await _keyMaterialService.GetSigningCredentialsAsync(null, cancellationToken);
            signingKeyId = signingCredential?.Key.KeyId;
            signingAlgorithm = signingCredential?.Algorithm;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load signing credentials from key material service.");
            signingKeyId = "(error)";
            signingAlgorithm = "(error)";
        }

        List<SigningKeySummary> activeValidationKeys;
        try
        {
            IReadOnlyCollection<SecurityKeyInfo> validationKeys =
                await _keyMaterialService.GetValidationKeysAsync(cancellationToken);
            activeValidationKeys = validationKeys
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
            activeValidationKeys = [];
        }

        return new KeyMaterialDiagnostics(signingKeyId, signingAlgorithm, activeValidationKeys);
    }

    private readonly record struct KeyMaterialDiagnostics(
        string? SigningKeyId,
        string? SigningAlgorithm,
        List<SigningKeySummary> ActiveValidationKeys);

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
    private async Task<List<ReservedClaimHolder>> FindReservedClaimHoldersAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<string> distinctClaimTypes =
            await _identityStore.GetDistinctUserClaimTypesAsync(cancellationToken);

        var reservedClaimTypes = distinctClaimTypes
            .Where(t => _reservedClaimTypes.IsReserved(t))
            .ToList();

        if (reservedClaimTypes.Count == 0)
            return new List<ReservedClaimHolder>();

        IReadOnlyList<ReservedClaimHolder> holders =
            await _identityStore.GetClaimHoldersAsync(reservedClaimTypes, cancellationToken);
        return holders.ToList();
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