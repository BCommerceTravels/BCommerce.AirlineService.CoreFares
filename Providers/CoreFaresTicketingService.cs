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
    /// Ticketing of a held CoreFares booking (design doc §7g): GetBooking, then TicketOrder ONCE for a non-LCC Booked hold, then
    /// GetBooking until Ticketed. Answers (read by the Airline API's attempt journal, TicketAnswerKind.CompleteSupplierResponse):
    /// <list type="bullet">
    /// <item>an error answer ONLY when nothing was sent or CoreFares refused or reports the booking not ticketable — proof that no
    /// ticket exists, so the API gives the money back;</item>
    /// <item><see cref="TicketingResponseStatus.Successful"/> with one ticket number per passenger;</item>
    /// <item><see cref="TicketingResponseStatus.InProgress"/> without tickets for every unproven outcome — the money is kept and
    /// the attempt is followed up; a later retry reads the booking again and never resends TicketOrder.</item>
    /// </list>
    /// No cancellation token: a client disconnect must not leave a half-done ticketing.
    /// </summary>
    internal sealed class CoreFaresTicketingService
    {
        internal const string NotReadMessage = "The booking could not be read from CoreFares, so nothing was ticketed. Please try again.";
        internal const string NotSignedInMessage = "Could not sign in to CoreFares, so nothing was ticketed. Please try again.";
        internal const string LccMessage = "This is a low-cost (LCC) booking, which CoreFares tickets itself at booking; it can't be ticketed here.";
        internal const string InProgressMessage = "CoreFares is still issuing the tickets. The amount stays held; please check the booking again shortly.";
        internal const string TicketedMessage = "PNR Ticket Success";

        private static readonly CoreFaresApiClient.CoreFaresOperation TicketOrderCall = new("ticket-order", CoreFaresConstants.TicketOrderPath,
            CoreFaresConstants.TicketOrderCallTimeout, CoreFaresConstants.TicketOrderRequestLogName, CoreFaresConstants.TicketOrderResponseLogName);

        private readonly CoreFaresApiClient _client;
        private readonly ILogger _logger;
        private readonly Func<TimeSpan, Task> _delay;

        public CoreFaresTicketingService(CoreFaresApiClient client, ILogger logger, Func<TimeSpan, Task> delay)
        {
            _client = client;
            _logger = logger;
            _delay = delay;
        }

        public async Task<ApiResponseHandler> TicketAsync(CoreFaresTicketingContext context)
        {
            var current = await ReadBookingAsync(context).ConfigureAwait(false);
            if (current?.Flight == null)
            {
                _logger.LogWarning("CoreFares ticketing: booking not readable; ticket order not sent. BookingId={BookingId} SessionId={SessionId}", context.BookingId, context.SessionId);
                return Refused(NotReadMessage);
            }

            string status = current.Flight.Status?.Trim() ?? string.Empty;
            switch (CoreFaresBookingStatus.PhaseOf(status))
            {
                case CoreFaresBookingPhase.Ticketed:
                    _logger.LogInformation("CoreFares ticketing: booking already ticketed; ticket order not resent. BookingId={BookingId} SessionId={SessionId}", context.BookingId, context.SessionId);
                    return Ticketed(current, context);
                case CoreFaresBookingPhase.InProgress:
                    return await FollowAsync(current, context).ConfigureAwait(false);
                case CoreFaresBookingPhase.Held:
                    return await OrderAsync(current, context).ConfigureAwait(false);
                default:
                    _logger.LogWarning("CoreFares ticketing refused: booking not ticketable. Status={Status} BookingId={BookingId} SessionId={SessionId}", status, context.BookingId, context.SessionId);
                    return Refused($"CoreFares shows this booking as '{status}', so it can't be ticketed. Nothing was ticketed.");
            }
        }

        /// <summary>A Booked hold: checks what CoreFares requires, then sends TicketOrder once and follows the booking.</summary>
        private async Task<ApiResponseHandler> OrderAsync(CoreFaresBooking booking, CoreFaresTicketingContext context)
        {
            var refusal = RefusalBeforeOrder(booking, context, out var request);
            if (refusal != null)
            {
                return refusal;
            }

            var call = await _client.SendAuthorizedAsync(context.Account, TicketOrderCall, HttpMethod.Post,
                JsonSerializer.Serialize(request, CoreFaresApiClient.JsonOptions), NewCorrelationId(), context.SessionId).ConfigureAwait(false);
            switch (call.Kind)
            {
                case CoreFaresCallKind.NotSent:
                    return Refused(NotSignedInMessage);
                case CoreFaresCallKind.Refused:
                    _logger.LogWarning("CoreFares refused the ticket order. StatusCode={StatusCode} BookingId={BookingId} SessionId={SessionId}",
                        (int?)call.Status, context.BookingId, context.SessionId);
                    return Refused($"CoreFares refused the ticketing{CoreFaresBookingService.SupplierText(CoreFaresBookingService.ReadErrorText(call.Body))}. Nothing was ticketed.");
                case CoreFaresCallKind.Answered:
                    return await FollowAsync(CoreFaresBookingService.ReadBooking(call.Body) ?? booking, context).ConfigureAwait(false);
                default:
                    // No proof either way: TicketOrder may have been received, so it is never resent; GetBooking decides.
                    _logger.LogWarning("CoreFares ticket order not answered; following the booking. StatusCode={StatusCode} BookingId={BookingId} SessionId={SessionId}",
                        (int?)call.Status, context.BookingId, context.SessionId);
                    return await FollowAsync(booking, context).ConfigureAwait(false);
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

            if (!flight.PassportRequiredAtTicketing)
            {
                return null;
            }

            var passports = PassportsStillNeeded(booking, context.Itinerary, out var problem);
            if (passports == null)
            {
                _logger.LogWarning("CoreFares ticketing refused: passport details missing. BookingId={BookingId} SessionId={SessionId}", context.BookingId, context.SessionId);
                return Refused(problem + " Nothing was ticketed.");
            }

            request = new CoreFaresTicketOrderRequest { BookingId = context.BookingId, PassengerPassportDetails = passports.Count == 0 ? null : passports };
            return null;
        }

        /// <summary>
        /// Passport entries for CoreFares passengers without a passport (given at Book ones are not resent), taken from the
        /// itinerary passenger with the same name and pax type; null with <paramref name="problem"/> when one cannot be built.
        /// </summary>
        private static List<CoreFaresPassportDetail>? PassportsStillNeeded(CoreFaresBooking booking, FlightItinerary itinerary, out string problem)
        {
            problem = string.Empty;
            var ours = itinerary.Passenger ?? Array.Empty<FlightPassenger>();
            var passports = new List<CoreFaresPassportDetail>();
            foreach (var theirs in (booking.FlightPassengerList ?? new List<CoreFaresBookedPassenger>()).Where(p => p != null && string.IsNullOrWhiteSpace(p.PassportNumber)))
            {
                int index = Array.FindIndex(ours, p => CoreFaresTicketMapper.NameKey(p.FirstName, p.LastName) == CoreFaresTicketMapper.NameKey(theirs.FirstName, theirs.LastName)
                    && string.Equals(CoreFaresPassengerMapper.PaxTypeOf(p.Type), theirs.PaxType?.Trim(), StringComparison.OrdinalIgnoreCase));
                if (index < 0)
                {
                    problem = "CoreFares needs passport details for a passenger that could not be matched to this booking's passengers.";
                    return null;
                }

                var passport = CoreFaresPassengerMapper.PassportAtTicketing(ours[index], theirs.PaxId, index + 1, out problem);
                if (passport == null)
                {
                    return null;
                }

                passports.Add(passport);
            }

            return passports;
        }

        /// <summary>Reads the booking until Ticketed (tickets), a final not-ticketed status (refused) or the polls run out (in progress).</summary>
        private async Task<ApiResponseHandler> FollowAsync(CoreFaresBooking latest, CoreFaresTicketingContext context)
        {
            for (int poll = 0; ; poll++)
            {
                string status = latest.Flight?.Status?.Trim() ?? string.Empty;
                switch (CoreFaresBookingStatus.PhaseOf(status))
                {
                    case CoreFaresBookingPhase.Ticketed:
                        return Ticketed(latest, context);
                    case CoreFaresBookingPhase.NotBooked:
                        _logger.LogWarning("CoreFares did not ticket the booking. Status={Status} BookingId={BookingId} SessionId={SessionId}", status, context.BookingId, context.SessionId);
                        return Refused($"CoreFares did not issue the tickets (status {status}){CoreFaresBookingService.SupplierText(latest.ErrorMessage)}. Nothing was ticketed.");
                }

                if (poll >= CoreFaresConstants.TicketingMaxPolls)
                {
                    _logger.LogError("CoreFares ticketing not finished after polling; amount kept, follow up. Status={Status} BookingId={BookingId} SessionId={SessionId}",
                        status, context.BookingId, context.SessionId);
                    return InProgress(latest);
                }

                await _delay(CoreFaresConstants.BookingPollInterval).ConfigureAwait(false);
                latest = await ReadBookingAsync(context).ConfigureAwait(false) is { Flight: not null } read ? read : latest;
            }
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

        private static ApiResponseHandler InProgress(CoreFaresBooking booking) => new ApiOkResponse(new TicketingResponse
        {
            Status = TicketingResponseStatus.InProgress,
            Message = InProgressMessage,
            PNR = CoreFaresBookingMapper.PnrOf(booking)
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
