using BCommerce.AirlineService.CoreFares.Common;
using BCommerce.Shared.Infra.Handler;
using Microsoft.Extensions.Logging;

namespace BCommerce.AirlineService.CoreFares.Providers
{
    /// <summary>
    /// What BookSSR's PreBook leaves for the booking: the token ConfirmBook needs, and a SHA-256 fingerprint of the passenger
    /// list PreBook sent (ConfirmBook books what PreBook was given, so the booking checks it still has the same list).
    /// Holds no credential and no passenger data.
    /// </summary>
    internal sealed class CoreFaresPreBookRecord
    {
        public string ConfirmToken { get; set; } = string.Empty;

        public string PassengersFingerprint { get; set; } = string.Empty;

        /// <summary>
        /// Only on a price-change record (design doc §7j): PreBook's new fare total in the supplier currency, which the Airline API
        /// spreads over the passengers' base fares (ApplyPreBookPriceChangeAsync). Null on a token record.
        /// </summary>
        public decimal? NewFareTotal { get; set; }
    }

    /// <summary>Where a PreBook's confirm token waits for the booking (between the BookSSR and FlightBook requests).</summary>
    internal interface ICoreFaresPreBookStore
    {
        /// <summary>False when the record could not be stored (logged).</summary>
        Task<bool> SaveAsync(string key, CoreFaresPreBookRecord record);

        /// <summary>
        /// Reads and removes the record in one claim: only the caller whose delete removed it gets it, so a token is used by one
        /// booking at most. Null when there is none, another caller claimed it, or the store failed (logged).
        /// </summary>
        Task<CoreFaresPreBookRecord?> ClaimAsync(string key);
    }

    /// <summary>
    /// <see cref="ICoreFaresPreBookStore"/> on the Airline API's tenant-scoped Redis (keys are prefixed with the tenant), so the
    /// token survives a request landing on another pod. Entries expire after <see cref="CoreFaresConstants.PreBookTokenLifetime"/>.
    /// </summary>
    internal sealed class CoreFaresRedisPreBookStore : ICoreFaresPreBookStore
    {
        private readonly TenantRedisCacheHandler _cache;
        private readonly ILogger _logger;

        public CoreFaresRedisPreBookStore(TenantRedisCacheHandler cache, ILogger logger)
        {
            _cache = cache;
            _logger = logger;
        }

        public async Task<bool> SaveAsync(string key, CoreFaresPreBookRecord record)
        {
            try
            {
                await _cache.SetRecordAsync(key, record, CoreFaresConstants.PreBookTokenLifetime).ConfigureAwait(false);
                return true;
            }
            catch (Exception ex)
            {
                // Store boundary: the caller fails the step closed ("please try again"); nothing was confirmed.
                _logger.LogError(ex, "CoreFares pre-book token could not be stored. Key={Key}", key);
                return false;
            }
        }

        public async Task<CoreFaresPreBookRecord?> ClaimAsync(string key)
        {
            try
            {
                var record = await _cache.GetRecordAsync<CoreFaresPreBookRecord>(key).ConfigureAwait(false);
                if (record == null)
                {
                    return null;
                }

                // DEL removes the key for one caller only: that caller owns the token.
                return await _cache.DeleteRecordAsync(key).ConfigureAwait(false) ? record : null;
            }
            catch (Exception ex)
            {
                // Store boundary: the booking falls back to PreBook + ConfirmBook, so no token is ever used twice.
                _logger.LogError(ex, "CoreFares pre-book token could not be read. Key={Key}", key);
                return null;
            }
        }
    }
}
