using BCommerce.AirlineService.CoreFares.Common;
using BCommerce.AirlineService.CoreFares.Models;
using Microsoft.Extensions.Logging;

namespace BCommerce.AirlineService.CoreFares.Providers
{
    /// <param name="Released">True only when CoreFares shows the booking <c>Cancelled</c>.</param>
    /// <param name="Message">When not released, the text the agent sees.</param>
    internal sealed record CoreFaresReleaseOutcome(bool Released, string Message)
    {
        public static readonly CoreFaresReleaseOutcome Done = new(true, string.Empty);

        public static CoreFaresReleaseOutcome NotReleased(string message) => new(false, message);
    }

    /// <summary>
    /// Release PNR of a CoreFares hold (design doc §7f): read the booking, cancel it only while it is a non-LCC
    /// <c>Booked</c> hold, and count it released only when CoreFares shows <c>Cancelled</c>. Cancel is sent at most once per
    /// release; an unconfirmed cancel is checked with GetBooking, and a retry finds it cancelled. No cancellation token: a
    /// client disconnect must not leave a half-done release.
    /// </summary>
    internal sealed class CoreFaresReleaseService
    {
        internal const string NotReadMessage = "The booking could not be read from CoreFares, so nothing was cancelled. Please try again.";
        internal const string LccMessage = "CoreFares does not allow a low-cost (LCC) booking to be cancelled.";
        internal const string TicketedMessage = "CoreFares shows tickets issued or in progress for this booking, so it can't be released. Use void or refund instead.";
        internal const string NotSignedInMessage = "Could not sign in to CoreFares, so nothing was cancelled. Please try again.";
        internal const string NotConfirmedMessage = "CoreFares did not confirm the cancellation. Please check the booking and try again.";

        private static readonly CoreFaresApiClient.CoreFaresOperation CancelCall = new("cancel", CoreFaresConstants.CancelPath,
            CoreFaresConstants.CancelCallTimeout, CoreFaresConstants.CancelRequestLogName, CoreFaresConstants.CancelResponseLogName);

        private readonly CoreFaresApiClient _client;
        private readonly ILogger _logger;

        public CoreFaresReleaseService(CoreFaresApiClient client, ILogger logger)
        {
            _client = client;
            _logger = logger;
        }

        public async Task<CoreFaresReleaseOutcome> ReleaseAsync(CoreFaresAccount account, long bookingId, string sessionId)
        {
            var current = await ReadBookingAsync(account, bookingId, sessionId).ConfigureAwait(false);
            if (current?.Flight == null)
            {
                _logger.LogWarning("CoreFares release: booking not readable; cancel not sent. BookingId={BookingId} SessionId={SessionId}", bookingId, sessionId);
                return CoreFaresReleaseOutcome.NotReleased(NotReadMessage);
            }

            var refusal = RefusalBeforeCancel(current.Flight, bookingId, sessionId);
            if (refusal != null)
            {
                return refusal;
            }

            return await CancelAsync(account, bookingId, sessionId).ConfigureAwait(false);
        }

        /// <summary>
        /// Why Cancel must not be sent for the booking as CoreFares shows it now, or null for a non-LCC <c>Booked</c> hold.
        /// Already <c>Cancelled</c> answers released (a retry after an unconfirmed cancel).
        /// </summary>
        private CoreFaresReleaseOutcome? RefusalBeforeCancel(CoreFaresBookedFlight flight, long bookingId, string sessionId)
        {
            string status = flight.Status?.Trim() ?? string.Empty;
            if (CoreFaresBookingStatus.IsCancelled(status))
            {
                _logger.LogInformation("CoreFares release: booking already cancelled at CoreFares; cancel not sent. BookingId={BookingId} SessionId={SessionId}", bookingId, sessionId);
                return CoreFaresReleaseOutcome.Done;
            }

            if (flight.IsLcc == true)
            {
                _logger.LogWarning("CoreFares release refused: LCC booking. BookingId={BookingId} Status={Status} SessionId={SessionId}", bookingId, status, sessionId);
                return CoreFaresReleaseOutcome.NotReleased(LccMessage);
            }

            var phase = CoreFaresBookingStatus.PhaseOf(status);
            if (phase == CoreFaresBookingPhase.Held)
            {
                return null;
            }

            _logger.LogWarning("CoreFares release refused: booking is not a hold. BookingId={BookingId} Status={Status} SessionId={SessionId}", bookingId, status, sessionId);
            return phase is CoreFaresBookingPhase.Ticketed or CoreFaresBookingPhase.InProgress
                ? CoreFaresReleaseOutcome.NotReleased(TicketedMessage)
                : CoreFaresReleaseOutcome.NotReleased($"CoreFares shows this booking as '{status}', so it can't be released. Nothing was changed.");
        }

        private async Task<CoreFaresReleaseOutcome> CancelAsync(CoreFaresAccount account, long bookingId, string sessionId)
        {
            var operation = CancelCall with { Path = $"{CoreFaresConstants.CancelPath}/{bookingId}" };
            var call = await _client.SendAuthorizedAsync(account, operation, HttpMethod.Get, null, NewCorrelationId(), sessionId).ConfigureAwait(false);

            if (call.Kind == CoreFaresCallKind.NotSent)
            {
                return CoreFaresReleaseOutcome.NotReleased(NotSignedInMessage);
            }

            if (call.Kind == CoreFaresCallKind.Answered && CoreFaresBookingStatus.IsCancelled(CoreFaresBookingService.ReadBooking(call.Body)?.Flight?.Status))
            {
                _logger.LogInformation("CoreFares release complete. BookingId={BookingId} SessionId={SessionId}", bookingId, sessionId);
                return CoreFaresReleaseOutcome.Done;
            }

            if (call.Kind == CoreFaresCallKind.Refused)
            {
                _logger.LogWarning("CoreFares refused the cancel. BookingId={BookingId} StatusCode={StatusCode} SessionId={SessionId}", bookingId, (int?)call.Status, sessionId);
                return CoreFaresReleaseOutcome.NotReleased(
                    $"CoreFares refused the cancellation{CoreFaresBookingService.SupplierText(CoreFaresBookingService.ReadErrorText(call.Body))}. Nothing was changed.");
            }

            return await ConfirmAfterUnprovenCancelAsync(account, bookingId, call, sessionId).ConfigureAwait(false);
        }

        /// <summary>Cancel gave no proof either way (no answer, 5xx, unreadable or another status): GetBooking decides.</summary>
        private async Task<CoreFaresReleaseOutcome> ConfirmAfterUnprovenCancelAsync(CoreFaresAccount account, long bookingId, CoreFaresCall cancel, string sessionId)
        {
            var latest = await ReadBookingAsync(account, bookingId, sessionId).ConfigureAwait(false);
            if (CoreFaresBookingStatus.IsCancelled(latest?.Flight?.Status))
            {
                _logger.LogInformation("CoreFares release confirmed by get-booking after an unproven cancel. BookingId={BookingId} CancelKind={CancelKind} SessionId={SessionId}",
                    bookingId, cancel.Kind, sessionId);
                return CoreFaresReleaseOutcome.Done;
            }

            _logger.LogError("CoreFares cancel not confirmed; booking left as it is for follow-up. BookingId={BookingId} CancelKind={CancelKind} CancelStatusCode={CancelStatusCode} LatestStatus={LatestStatus} SessionId={SessionId}",
                bookingId, cancel.Kind, (int?)cancel.Status, latest?.Flight?.Status, sessionId);
            return CoreFaresReleaseOutcome.NotReleased(NotConfirmedMessage);
        }

        private async Task<CoreFaresBooking?> ReadBookingAsync(CoreFaresAccount account, long bookingId, string sessionId)
        {
            var operation = CoreFaresBookingService.GetBookingCall with { Path = $"{CoreFaresConstants.GetBookingPath}/{bookingId}" };
            var call = await _client.SendAuthorizedAsync(account, operation, HttpMethod.Get, null, NewCorrelationId(), sessionId).ConfigureAwait(false);
            return call.Kind == CoreFaresCallKind.Answered ? CoreFaresBookingService.ReadBooking(call.Body) : null;
        }

        /// <summary>A release runs long after the search, so it has no search correlation id; CoreFares does not check it (staging 12-09).</summary>
        private static string NewCorrelationId() => Guid.NewGuid().ToString();
    }
}
