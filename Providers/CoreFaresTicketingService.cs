using System.Globalization;
using System.Text.Json;
using BCommerce.AirlineService.CoreFares.Common;
using BCommerce.AirlineService.CoreFares.Mapping;
using BCommerce.AirlineService.CoreFares.Models;
using BCommerce.Shared;
using BCommerce.Shared.Infra.Handler;
using BCommerce.Shared.Models;
using Microsoft.Extensions.Logging;

namespace BCommerce.AirlineService.CoreFares.Providers
{
    internal sealed record CoreFaresTicketingContext(CoreFaresAccount Account, long BookingId, FlightItinerary Itinerary, string SessionId);

    /// <summary>
    /// Ticketing of a CoreFares booking (design doc §7g, §7h): GetBooking (the check before ordering); once Booked, TicketOrder at
    /// most ONCE per booking (<see cref="ICoreFaresTicketOrderMarks"/>), then GetBooking ONCE. There are no polling loops: whatever
    /// is still moving is answered "in progress" and the Airline API's follow-up job calls again later. Answers (read by the Airline
    /// API's attempt journal and its follow-up job, TicketAnswerKind.CompleteSupplierResponse):
    /// <list type="bullet">
    /// <item>an error answer ONLY when TicketOrder was not sent or CoreFares refused it or reports the booking not ticketable —
    /// proof that no ticket exists, so the API gives the money back. UnConfirmed / Failed start with
    /// <see cref="CoreFaresProvider.NotBookedTicketPrefix"/>, Cancelled with <see cref="CoreFaresProvider.CancelledTicketPrefix"/>;
    /// a refusal <see cref="CoreFaresProvider.IsRetryableTicketRefusal"/> recognises may be tried again;</item>
    /// <item><see cref="TicketingResponseStatus.Successful"/> with one ticket number per passenger;</item>
    /// <item><see cref="TicketingResponseStatus.InProgress"/> without tickets for every unproven outcome — the money is kept and the
    /// booking is followed up; a later call reads the booking again and never resends TicketOrder.</item>
    /// </list>
    /// No cancellation token: a client disconnect must not leave a half-done ticketing.
    /// </summary>
    internal sealed class CoreFaresTicketingService
    {
        internal const string NotReadMessage = "The booking could not be read from CoreFares, so nothing was ticketed. Please try again.";
        internal const string NotSignedInMessage = "Could not sign in to CoreFares, so nothing was ticketed. Please try again.";
        internal const string LccMessage = "This is a low-cost (LCC) booking, which CoreFares tickets itself at booking; it can't be ticketed here.";
        internal const string InProgressMessage = "CoreFares is still confirming this booking and its tickets. The amount stays held, and the booking is updated automatically; please check it again shortly.";
        internal const string TicketedMessage = "PNR Ticket Success";
        internal const string UnmatchedPassengerForPassportMessage = "A CoreFares passenger could not be matched to this booking's passengers, so their passport details could not be sent.";
        internal const string NoPassengersForPassportsMessage = "CoreFares returned no passengers for this booking, so passport details could not be sent.";
        internal const string NotMarkedMessage = "The ticket order could not be recorded, so it was not sent to CoreFares. Nothing was ticketed. Please try again.";

        private static readonly CoreFaresApiClient.CoreFaresOperation TicketOrderCall = new("ticket-order", CoreFaresConstants.TicketOrderPath,
            CoreFaresConstants.TicketOrderCallTimeout, CoreFaresConstants.TicketOrderRequestLogName, CoreFaresConstants.TicketOrderResponseLogName);

        /// <summary>
        /// Refusals that prove nothing was ticketed in THIS call but say nothing about the booking: a later call may succeed. "Not set
        /// up" is our own supplier settings failing (CoreFares was never asked; QGKTSZ 2026-12-17: the follow-up's session had no login
        /// while CoreFares was still issuing), so it never releases the money of an order that may already be at CoreFares.
        /// </summary>
        internal static readonly string[] RetryableRefusals = { NotReadMessage, NotSignedInMessage, NotMarkedMessage, CoreFaresProvider.TicketNotConfiguredMessage };

        private readonly CoreFaresApiClient _client;
        private readonly ILogger _logger;
        private readonly ICoreFaresTicketOrderMarks _marks;

        public CoreFaresTicketingService(CoreFaresApiClient client, ILogger logger, ICoreFaresTicketOrderMarks marks)
        {
            _client = client;
            _logger = logger;
            _marks = marks;
        }

        public async Task<ApiResponseHandler> TicketAsync(CoreFaresTicketingContext context)
        {
            var current = await ReadBookingAsync(context).ConfigureAwait(false);
            if (current?.Flight == null)
            {
                return await UnreadAsync(context).ConfigureAwait(false);
            }

            string status = current.Flight.Status?.Trim() ?? string.Empty;
            switch (CoreFaresBookingStatus.PhaseOf(status))
            {
                case CoreFaresBookingPhase.Ticketed:
                    _logger.LogInformation("CoreFares ticketing: booking already ticketed; ticket order not resent. BookingId={BookingId} SessionId={SessionId}", context.BookingId, context.SessionId);
                    return Ticketed(current, context);
                case CoreFaresBookingPhase.Held when current.Flight.IsLcc == true:
                    // LCC: CoreFares tickets it itself (design doc §7i); a TicketOrder is never sent, so it is waited for.
                    _logger.LogInformation("CoreFares ticketing: LCC booking not yet ticketed by CoreFares; answered in progress. BookingId={BookingId} SessionId={SessionId}",
                        context.BookingId, context.SessionId);
                    return InProgress(current);
                case CoreFaresBookingPhase.Held:
                    return await OrderOnceAsync(current, context).ConfigureAwait(false);
                case CoreFaresBookingPhase.NotBooked:
                    return NotBooked(current, context);
                default:
                    // Still being booked or ticketed, or a status CoreFares does not document: never refused unproven.
                    _logger.LogInformation("CoreFares ticketing: booking still moving; answered in progress. Status={Status} BookingId={BookingId} SessionId={SessionId}",
                        status, context.BookingId, context.SessionId);
                    return InProgress(current);
            }
        }

        /// <summary>
        /// The first read failed. Without a TicketOrder sent for this booking nothing can be ticketed (only TicketOrder tickets a
        /// non-LCC hold), so the answer is "nothing was ticketed"; with one sent (or not known) it is "in progress".
        /// </summary>
        private async Task<ApiResponseHandler> UnreadAsync(CoreFaresTicketingContext context)
        {
            if (context.Itinerary.IsLCC)
            {
                // An LCC booking is ticketed by Book itself (design doc §7i): an unread booking may already hold tickets.
                _logger.LogError("CoreFares ticketing: LCC booking not readable; amount kept, follow up. BookingId={BookingId} SessionId={SessionId}", context.BookingId, context.SessionId);
                return InProgress(null);
            }

            if (await _marks.IsMarkedAsync(context.BookingId).ConfigureAwait(false) == false)
            {
                _logger.LogWarning("CoreFares ticketing: booking not readable; ticket order not sent. BookingId={BookingId} SessionId={SessionId}", context.BookingId, context.SessionId);
                return Refused(NotReadMessage);
            }

            _logger.LogError("CoreFares ticketing: booking not readable after a ticket order; amount kept, follow up. BookingId={BookingId} SessionId={SessionId}", context.BookingId, context.SessionId);
            return InProgress(null);
        }

        /// <summary>
        /// CoreFares shows the booking as not booked: UnConfirmed / Failed (<see cref="CoreFaresProvider.NotBookedTicketPrefix"/>) or
        /// Cancelled (<see cref="CoreFaresProvider.CancelledTicketPrefix"/>). No ticket was issued, before or after a TicketOrder of ours.
        /// </summary>
        private ApiResponseHandler NotBooked(CoreFaresBooking booking, CoreFaresTicketingContext context)
        {
            string status = booking.Flight?.Status?.Trim() ?? string.Empty;
            string prefix = CoreFaresBookingStatus.IsCancelled(status)
                ? CoreFaresProvider.CancelledTicketPrefix
                : CoreFaresProvider.NotBookedTicketPrefix;
            _logger.LogWarning("CoreFares ticketing refused: booking not booked. Status={Status} BookingId={BookingId} SessionId={SessionId}", status, context.BookingId, context.SessionId);
            return Refused($"{prefix} (status {status}){CoreFaresBookingService.SupplierText(booking.ErrorMessage)}. Nothing was ticketed.");
        }

        /// <summary>
        /// A Booked booking: when no TicketOrder was sent for it, checks what CoreFares requires, marks it, sends TicketOrder and reads
        /// the booking once. When one was sent (or the mark cannot be read), answers in progress: TicketOrder is never sent twice.
        /// </summary>
        private async Task<ApiResponseHandler> OrderOnceAsync(CoreFaresBooking booking, CoreFaresTicketingContext context)
        {
            var marked = await _marks.IsMarkedAsync(context.BookingId).ConfigureAwait(false);
            if (marked != false)
            {
                _logger.LogInformation("CoreFares ticketing: a ticket order was already sent (or may have been); answered in progress. Marked={Marked} BookingId={BookingId} SessionId={SessionId}",
                    marked, context.BookingId, context.SessionId);
                return InProgress(booking);
            }

            var refusal = RefusalBeforeOrder(booking, context, out var request);
            if (refusal != null)
            {
                return refusal;
            }

            if (!await _marks.MarkAsync(context.BookingId).ConfigureAwait(false))
            {
                return Refused(NotMarkedMessage);
            }

            var call = await _client.SendAuthorizedAsync(context.Account, TicketOrderCall, HttpMethod.Post,
                JsonSerializer.Serialize(request, CoreFaresApiClient.JsonOptions), NewCorrelationId(), context.SessionId).ConfigureAwait(false);
            switch (call.Kind)
            {
                case CoreFaresCallKind.NotSent:
                    await _marks.ForgetAsync(context.BookingId).ConfigureAwait(false);
                    return Refused(NotSignedInMessage);
                case CoreFaresCallKind.Refused:
                    _logger.LogWarning("CoreFares refused the ticket order. StatusCode={StatusCode} BookingId={BookingId} SessionId={SessionId}",
                        (int?)call.Status, context.BookingId, context.SessionId);
                    await _marks.ForgetAsync(context.BookingId).ConfigureAwait(false);
                    return Refused($"CoreFares refused the ticketing{CoreFaresBookingService.SupplierText(CoreFaresBookingService.ReadErrorText(call.Body))}. Nothing was ticketed.");
                case CoreFaresCallKind.Answered:
                    return await AfterOrderAsync(CoreFaresBookingService.ReadBooking(call.Body), context).ConfigureAwait(false);
                default:
                    // No proof either way: TicketOrder may have been received, so it is never resent (the mark stays); GetBooking decides.
                    _logger.LogWarning("CoreFares ticket order not answered; reading the booking. StatusCode={StatusCode} BookingId={BookingId} SessionId={SessionId}",
                        (int?)call.Status, context.BookingId, context.SessionId);
                    return await AfterOrderAsync(null, context).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// The one GetBooking after TicketOrder (TicketOrder's own answer when GetBooking gives none): Ticketed = tickets, not booked =
        /// refused, anything else (still Booked, TicketInProcess, unreadable) = in progress, for the follow-up job.
        /// </summary>
        private async Task<ApiResponseHandler> AfterOrderAsync(CoreFaresBooking? orderAnswer, CoreFaresTicketingContext context)
        {
            var latest = await ReadBookingAsync(context).ConfigureAwait(false) is { Flight: not null } read ? read : orderAnswer;
            string status = latest?.Flight?.Status?.Trim() ?? string.Empty;
            switch (CoreFaresBookingStatus.PhaseOf(status))
            {
                case CoreFaresBookingPhase.Ticketed:
                    return Ticketed(latest!, context);
                case CoreFaresBookingPhase.NotBooked:
                    return NotBooked(latest!, context);
                default:
                    _logger.LogWarning("CoreFares ticketing not finished after the ticket order; amount kept, follow up. Status={Status} BookingId={BookingId} SessionId={SessionId}",
                        status, context.BookingId, context.SessionId);
                    return InProgress(latest);
            }
        }

        /// <summary>Why TicketOrder must not be sent (LCC, a new fare, a missing passport), or null with the request to send.</summary>
        private ApiResponseHandler? RefusalBeforeOrder(CoreFaresBooking booking, CoreFaresTicketingContext context, out CoreFaresTicketOrderRequest request)
        {
            request = new CoreFaresTicketOrderRequest { BookingId = context.BookingId };
            var flight = booking.Flight!;
            if (flight.IsLcc == true)
            {
                return Refused(LccMessage);
            }

            if (flight.IsPriceChange)
            {
                // Never accepted automatically: the agent must agree to a new fare (owner open item: a CoreFares price-acceptance screen).
                _logger.LogWarning("CoreFares ticketing refused: the fare changed at CoreFares. SupplierTotal={SupplierTotal} BookingId={BookingId} SessionId={SessionId}",
                    flight.TotalFare, context.BookingId, context.SessionId);
                return Refused($"CoreFares changed the fare of this booking (new total {flight.TotalFare?.ToString("0.00", CultureInfo.InvariantCulture)} in the supplier currency). " +
                    "Nothing was ticketed. Please contact support to re-price or release the booking.");
            }

            var passports = PassportsOfEveryPassenger(booking, context.Itinerary, out var problem);
            if (passports == null)
            {
                _logger.LogWarning("CoreFares ticketing refused: passport details missing. BookingId={BookingId} SessionId={SessionId}", context.BookingId, context.SessionId);
                return Refused(problem + " Nothing was ticketed.");
            }

            request = new CoreFaresTicketOrderRequest { BookingId = context.BookingId, PassengerPassportDetails = passports };
            return null;
        }

        /// <summary>
        /// Passport entries for EVERY CoreFares passenger (owner 2026-12-15: always sent, even when given at Book and whatever
        /// <c>passportRequiredAtTicketing</c> says), taken from the itinerary passenger with the same name and pax type; null
        /// with <paramref name="problem"/> when CoreFares lists no passengers or one entry cannot be built (fail closed).
        /// </summary>
        private static List<CoreFaresPassportDetail>? PassportsOfEveryPassenger(CoreFaresBooking booking, FlightItinerary itinerary, out string problem)
        {
            var theirPassengers = (booking.FlightPassengerList ?? new List<CoreFaresBookedPassenger>()).Where(p => p != null).ToList();
            if (theirPassengers.Count == 0)
            {
                problem = NoPassengersForPassportsMessage;
                return null;
            }

            problem = string.Empty;
            var ours = itinerary.Passenger ?? Array.Empty<FlightPassenger>();
            var passports = new List<CoreFaresPassportDetail>();
            var matched = new HashSet<int>(); // one of ours per CoreFares passenger: same-name travellers never share a passport
            foreach (var theirs in theirPassengers)
            {
                int index = OursFor(theirs, ours, matched);
                if (index < 0)
                {
                    problem = UnmatchedPassengerForPassportMessage;
                    return null;
                }

                var passport = CoreFaresPassengerMapper.PassportAtTicketing(ours[index], theirs.PaxId, index + 1, out problem);
                if (passport == null)
                {
                    return null;
                }

                matched.Add(index);
                passports.Add(passport);
            }

            return passports;
        }

        /// <summary>Position of the first not-yet-matched itinerary passenger with the same name and pax type, or -1.</summary>
        private static int OursFor(CoreFaresBookedPassenger theirs, FlightPassenger[] ours, HashSet<int> matched)
        {
            var name = CoreFaresTicketMapper.NameKey(theirs.FirstName, theirs.LastName);
            for (int index = 0; index < ours.Length; index++)
            {
                if (!matched.Contains(index) && ours[index] != null && CoreFaresTicketMapper.NameKey(ours[index].FirstName, ours[index].LastName) == name
                    && string.Equals(CoreFaresPassengerMapper.PaxTypeOf(ours[index].Type), theirs.PaxType?.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    return index;
                }
            }

            return -1;
        }

        private ApiResponseHandler Ticketed(CoreFaresBooking booking, CoreFaresTicketingContext context)
        {
            var mapping = CoreFaresTicketMapper.Map(context.Itinerary, booking);
            if (mapping.Tickets.Length == 0 || mapping.WithoutNumber > 0)
            {
                // Tickets exist at CoreFares, but not one per passenger here: never saved without numbers; followed up instead.
                _logger.LogError("CoreFares booking ticketed but ticket numbers could not be matched to every passenger. Passengers={Passengers} WithoutNumber={WithoutNumber} BookingId={BookingId} Reference={Reference} SessionId={SessionId}",
                    mapping.Tickets.Length, mapping.WithoutNumber, context.BookingId, booking.ReferenceNumber, context.SessionId);
                return InProgress(booking);
            }

            _logger.LogInformation("CoreFares booking ticketed. Tickets={Tickets} BookingId={BookingId} SessionId={SessionId}", mapping.Tickets.Length, context.BookingId, context.SessionId);
            return new ApiOkResponse(new TicketingResponse
            {
                Status = TicketingResponseStatus.Successful,
                Message = TicketedMessage,
                PNR = CoreFaresBookingMapper.PnrOf(booking),
                Tickets = mapping.Tickets
            });
        }

        private static ApiResponseHandler InProgress(CoreFaresBooking? booking) => new ApiOkResponse(new TicketingResponse
        {
            Status = TicketingResponseStatus.InProgress,
            Message = InProgressMessage,
            PNR = booking == null ? null : CoreFaresBookingMapper.PnrOf(booking)
        });

        private static ApiResponseHandler Refused(string message) => new ApiErrorResponse(message);

        private async Task<CoreFaresBooking?> ReadBookingAsync(CoreFaresTicketingContext context)
        {
            var operation = CoreFaresBookingService.GetBookingCall with { Path = $"{CoreFaresConstants.GetBookingPath}/{context.BookingId}" };
            var call = await _client.SendAuthorizedAsync(context.Account, operation, HttpMethod.Get, null, NewCorrelationId(), context.SessionId).ConfigureAwait(false);
            return call.Kind == CoreFaresCallKind.Answered ? CoreFaresBookingService.ReadBooking(call.Body) : null;
        }

        /// <summary>Ticketing runs long after the search, so it has no search correlation id; CoreFares does not check it (staging 12-09).</summary>
        private static string NewCorrelationId() => Guid.NewGuid().ToString();
    }
}
