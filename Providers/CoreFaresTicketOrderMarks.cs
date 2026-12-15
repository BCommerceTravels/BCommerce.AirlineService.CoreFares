using System.Globalization;
using BCommerce.AirlineService.CoreFares.Common;
using BCommerce.Shared.Infra.Handler;
using Microsoft.Extensions.Logging;

namespace BCommerce.AirlineService.CoreFares.Providers
{
    /// <summary>
    /// Remembers that TicketOrder was (or may have been) sent for a CoreFares booking, so it is never sent twice: by a retry of the
    /// request, by a Queue Ticket, or by the Airline API's follow-up job. Callers for one booking run one after another (the job
    /// starts after the request ends; a booking it follows is parked), so a plain read-then-write is enough.
    /// </summary>
    internal interface ICoreFaresTicketOrderMarks
    {
        /// <summary>True when marked, false when not, null when the store could not be read (logged): then nobody can say it was not sent.</summary>
        Task<bool?> IsMarkedAsync(long bookingId);

        /// <summary>Marks the booking before TicketOrder is sent. False when the mark could not be written (logged): TicketOrder is then not sent.</summary>
        Task<bool> MarkAsync(long bookingId);

        /// <summary>Removes the mark when TicketOrder was provably not received (not sent, or refused), so the booking can be ticketed again.</summary>
        Task ForgetAsync(long bookingId);
    }

    /// <summary><see cref="ICoreFaresTicketOrderMarks"/> on the Airline API's tenant-scoped Redis (keys are prefixed with the tenant).</summary>
    internal sealed class CoreFaresRedisTicketOrderMarks : ICoreFaresTicketOrderMarks
    {
        private const string Marked = "1";

        private readonly TenantRedisCacheHandler _cache;
        private readonly ILogger _logger;

        public CoreFaresRedisTicketOrderMarks(TenantRedisCacheHandler cache, ILogger logger)
        {
            _cache = cache;
            _logger = logger;
        }

        public async Task<bool?> IsMarkedAsync(long bookingId)
        {
            try
            {
                return await _cache.GetRecordAsync<string>(KeyOf(bookingId)).ConfigureAwait(false) == Marked;
            }
            catch (Exception ex)
            {
                // Store boundary: the caller treats an unreadable mark as "may have been sent" and only follows the booking.
                _logger.LogError(ex, "CoreFares ticket-order mark could not be read. BookingId={BookingId}", bookingId);
                return null;
            }
        }

        public async Task<bool> MarkAsync(long bookingId)
        {
            try
            {
                await _cache.SetRecordAsync(KeyOf(bookingId), Marked, CoreFaresConstants.TicketOrderMarkLifetime).ConfigureAwait(false);
                return true;
            }
            catch (Exception ex)
            {
                // Store boundary: the caller does not send TicketOrder ("nothing was ticketed, try again").
                _logger.LogError(ex, "CoreFares ticket-order mark could not be written; ticket order not sent. BookingId={BookingId}", bookingId);
                return false;
            }
        }

        public async Task ForgetAsync(long bookingId)
        {
            try
            {
                await _cache.DeleteRecordAsync(KeyOf(bookingId)).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // Store boundary: a mark left behind only makes a later ticketing of this booking follow instead of order (no double issue).
                _logger.LogError(ex, "CoreFares ticket-order mark could not be removed; a later ticketing of this booking will only follow it. BookingId={BookingId}", bookingId);
            }
        }

        private static string KeyOf(long bookingId) =>
            $"{CoreFaresConstants.TicketOrderMarkKeyPrefix}:{bookingId.ToString(CultureInfo.InvariantCulture)}";
    }
}
