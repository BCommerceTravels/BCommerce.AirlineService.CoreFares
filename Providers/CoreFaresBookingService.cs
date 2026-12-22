using System.Text.Json;
using BCommerce.AirlineService.CoreFares.Common;
using BCommerce.AirlineService.CoreFares.Mapping;
using BCommerce.AirlineService.CoreFares.Models;
using Microsoft.Extensions.Logging;

namespace BCommerce.AirlineService.CoreFares.Providers
{
    /// <summary>
    /// Thrown when a CoreFares booking call's outcome is not proven (no answer, HTTP 5xx, unreadable answer, a status CoreFares
    /// does not document, tickets on a hold). The Airline API's booking-attempt journal reads an exception as "the supplier may have
    /// acted" and hands the attempt to its reconciler; a returned non-success answer would be read as a refusal instead.
    /// </summary>
    internal sealed class CoreFaresBookingOutcomeUnknownException : Exception
    {
        public CoreFaresBookingOutcomeUnknownException(string message) : base(message)
        {
        }
    }

    internal enum CoreFaresBookingVerdict
    {
        /// <summary>CoreFares holds the booking (status Booked).</summary>
        Held,

        /// <summary>Proven that nothing was booked.</summary>
        Refused,

        /// <summary>An LCC fare that CoreFares ticketed at booking (design doc §7i): the PNR exists and tickets are issued.</summary>
        Issued,

        /// <summary>BookSSR's PreBook answered a new price: no token is kept, so nothing can be booked.</summary>
        PriceChanged,

        /// <summary>
        /// CoreFares accepted the booking (it has a booking id) but its one GetBooking still shows it being confirmed
        /// (BookingInProcess, Pending): not proven booked, not proven refused. The Airline API saves it InProgress and its
        /// follow-up job confirms it.
        /// </summary>
        Pending
    }

    /// <param name="Message">For a refusal, the text the agent sees; for a price change, the supplier amounts (log only).</param>
    internal sealed record CoreFaresBookingOutcome(CoreFaresBookingVerdict Verdict, string Message, CoreFaresBooking? Booking = null);

    /// <param name="ConfirmToken">The token BookSSR's PreBook left (already claimed): the booking then sends only ConfirmBook.</param>
    internal sealed record CoreFaresBookingContext(CoreFaresAccount Account, CoreFaresJourneyKey Key, CoreFaresValidationFacts Facts,
        List<CoreFaresBookPassenger> Passengers, string SessionId, string? ConfirmToken = null);

    /// <param name="Stop">Why ConfirmBook must not follow (refused, no token, new price); null when <paramref name="ConfirmToken"/> is set.</param>
    /// <param name="NewFareTotal">With a <c>PriceChanged</c> stop: PreBook's new fare total (supplier currency) that the Airline API
    /// spreads over the base fares (§7j, no new supplier call); null when it cannot be known safely (extras were sent, or no updated total).</param>
    internal sealed record CoreFaresPreBookOutcome(CoreFaresBookingOutcome? Stop, string? ConfirmToken, decimal? NewFareTotal = null);

    /// <summary>
    /// A CoreFares hold: <c>Book</c>; or, when Validate said <c>isPreBook</c>, <c>ConfirmBook</c> with the token BookSSR's
    /// PreBook left (none: refused, nothing sent); then <c>GetBooking</c> ONCE (design doc §7h). PreBook itself is sent only
    /// by BookSSR (<see cref="PreBookAsync"/>). Book
    /// and ConfirmBook are never re-sent (CoreFares: a resend can duplicate the booking). No cancellation token: a client
    /// disconnect must not abort a booking.
    /// </summary>
    internal sealed class CoreFaresBookingService
    {
        internal const string NotSignedInMessage = "Could not sign in to CoreFares, so the booking was not sent. Nothing was booked. Please try again.";
        internal const string NoPreBookTokenMessage = "CoreFares has not confirmed this fare for these passengers (the confirmation from the passenger page is missing or expired). Nothing was booked. Please continue from the passenger page again.";
        internal const string NoConfirmTokenMessage = "CoreFares did not confirm this fare for booking. Nothing was booked. Please search again.";
        private const int MaxSupplierTextLength = 200;

        private static readonly CoreFaresApiClient.CoreFaresOperation BookCall = new("book", CoreFaresConstants.BookPath,
            CoreFaresConstants.BookCallTimeout, CoreFaresConstants.BookRequestLogName, CoreFaresConstants.BookResponseLogName);

        private static readonly CoreFaresApiClient.CoreFaresOperation PreBookCall = new("pre-book", CoreFaresConstants.PreBookPath,
            CoreFaresConstants.PreBookCallTimeout, CoreFaresConstants.PreBookRequestLogName, CoreFaresConstants.PreBookResponseLogName);

        private static readonly CoreFaresApiClient.CoreFaresOperation ConfirmBookCall = new("confirm-book", CoreFaresConstants.ConfirmBookPath,
            CoreFaresConstants.BookCallTimeout, CoreFaresConstants.ConfirmBookRequestLogName, CoreFaresConstants.ConfirmBookResponseLogName);

        internal static readonly CoreFaresApiClient.CoreFaresOperation GetBookingCall = new("get-booking", CoreFaresConstants.GetBookingPath,
            CoreFaresConstants.GetBookingCallTimeout, CoreFaresConstants.GetBookingRequestLogName, CoreFaresConstants.GetBookingResponseLogName);

        private readonly CoreFaresApiClient _client;
        private readonly ILogger _logger;

        public CoreFaresBookingService(CoreFaresApiClient client, ILogger logger)
        {
            _client = client;
            _logger = logger;
        }

        public async Task<CoreFaresBookingOutcome> BookAsync(CoreFaresBookingContext context)
        {
            var (commitCall, body, stop) = CommitRequest(context);
            if (stop != null)
            {
                return stop;
            }

            var commit = await Send(context, commitCall, HttpMethod.Post, body).ConfigureAwait(false);
            var refusal = RefusalOf(commit, commitCall);
            if (refusal != null)
            {
                return refusal;
            }

            var booking = ReadBooking(commit.Body) ?? throw Unknown($"CoreFares {commitCall.Name} answered without a readable booking; the booking may exist.");
            return await SettleAsync(booking, context).ConfigureAwait(false);
        }

        /// <summary>
        /// The call that commits the booking and its body: ConfirmBook with the token BookSSR's PreBook left, or Book for a fare
        /// without pre-book. PreBook is sent ONLY by BookSSR (owner 2026-12-15), never here: a pre-book fare without a token is
        /// stopped with nothing sent.
        /// </summary>
        private (CoreFaresApiClient.CoreFaresOperation Call, string Body, CoreFaresBookingOutcome? Stop) CommitRequest(CoreFaresBookingContext context)
        {
            if (!string.IsNullOrWhiteSpace(context.ConfirmToken))
            {
                return (ConfirmBookCall, ConfirmBody(context.ConfirmToken), null);
            }

            if (!context.Facts.IsPreBook)
            {
                return (BookCall, BookBody(context), null);
            }

            _logger.LogWarning("CoreFares booking refused: pre-book fare without BookSSR's confirm token; nothing sent. FlightOptionId={FlightOptionId} SessionId={SessionId}",
                context.Key.FlightOptionId, context.SessionId);
            return (ConfirmBookCall, string.Empty, Refused(NoPreBookTokenMessage));
        }

        private static string BookBody(CoreFaresBookingContext context) => JsonSerializer.Serialize(new CoreFaresBookRequest
        {
            SearchIdentifier = context.Key.SearchIdentifier,
            FlightOptionId = context.Key.FlightOptionId,
            BrandId = context.Key.BrandId,
            FlightPassengerList = context.Passengers
        }, CoreFaresApiClient.JsonOptions);

        private static string ConfirmBody(string confirmToken) =>
            JsonSerializer.Serialize(new CoreFaresConfirmBookRequest { ConfirmToken = confirmToken }, CoreFaresApiClient.JsonOptions);

        /// <summary>
        /// PreBook (Book's body, extras included): the confirm token, or the reason to stop (refused, no token, new price).
        /// Nothing is confirmed by it. Sent only by BookSSR; the booking then sends ConfirmBook with the kept token.
        /// </summary>
        public async Task<CoreFaresPreBookOutcome> PreBookAsync(CoreFaresBookingContext context)
        {
            var call = await Send(context, PreBookCall, HttpMethod.Post, BookBody(context)).ConfigureAwait(false);
            if (call.Kind is CoreFaresCallKind.NotSent)
            {
                return new CoreFaresPreBookOutcome(Refused(NotSignedInMessage), null);
            }

            if (call.Kind is not CoreFaresCallKind.Answered)
            {
                // ConfirmBook is never sent after an unanswered or refused PreBook, so no booking is completed.
                _logger.LogWarning("CoreFares pre-book not answered; confirm-book not sent. Kind={Kind} StatusCode={StatusCode} SessionId={SessionId}",
                    call.Kind, (int?)call.Status, context.SessionId);
                // A refusal carries CoreFares' own reason (e.g. "Flight no longer available."), which the agent is shown.
                string? reason = call.Kind is CoreFaresCallKind.Refused ? ReadErrorText(call.Body) : null;
                return new CoreFaresPreBookOutcome(Refused(NotConfirmedMessage(reason)), null);
            }

            var preBook = ReadResult<CoreFaresPreBookResult>(call.Body);
            if (string.IsNullOrWhiteSpace(preBook?.ConfirmToken))
            {
                return new CoreFaresPreBookOutcome(Refused(NoConfirmTokenMessage), null);
            }

            decimal extras = ExtrasTotal(context);
            if (IsNewPrice(preBook, context.Facts.TotalFare, extras))
            {
                return new CoreFaresPreBookOutcome(new CoreFaresBookingOutcome(CoreFaresBookingVerdict.PriceChanged,
                    $"Validate total {context.Facts.TotalFare}, extras {extras}, PreBook total {preBook.ReportedTotal} (supplier currency)"), null,
                    NewFareTotal(preBook, extras));
            }

            return new CoreFaresPreBookOutcome(null, preBook.ConfirmToken);
        }

        /// <summary>
        /// The new fare total spread over the base fares (§7j): PreBook's total less the chosen extras, which it includes (live
        /// staging, 2026-12-21) and which keep their own price. Null (the change is refused) when there is no total or it is not
        /// above the extras.
        /// </summary>
        private static decimal? NewFareTotal(CoreFaresPreBookResult preBook, decimal extras) =>
            preBook.ReportedTotal is { } total && total > extras ? total - extras : null;

        /// <summary>Validate's price of the extras the passengers chose (supplier currency).</summary>
        private static decimal ExtrasTotal(CoreFaresBookingContext context) =>
            context.Passengers.Sum(passenger => passenger.Ancillaries?.Sum(extra => extra.Price) ?? 0m);

        /// <summary>
        /// A new price: PreBook's total is neither the confirmed fare plus the chosen extras nor the fare alone. When a total is
        /// sent the amounts decide, because CoreFares keeps isPriceChange true against its own search price, also on the second
        /// PreBook after the new price was taken (§7j). Without a total (or a confirmed fare to compare with) isPriceChange decides.
        /// </summary>
        private static bool IsNewPrice(CoreFaresPreBookResult preBook, decimal confirmed, decimal extras)
        {
            if (preBook.ReportedTotal is not { } total || confirmed <= 0)
            {
                return preBook.IsPriceChange;
            }

            return !IsSamePrice(total, confirmed + extras) && !IsSamePrice(total, confirmed);
        }

        private static bool IsSamePrice(decimal left, decimal right) => Math.Abs(left - right) <= CoreFaresConstants.PriceTolerance;

        /// <summary>
        /// Reads the booking ONCE after the commit (as for our other suppliers), then decides: Booked is held, UnConfirmed/Failed/Cancelled
        /// is refused, still in progress is pending (the API's follow-up job confirms it), the rest throws.
        /// </summary>
        private async Task<CoreFaresBookingOutcome> SettleAsync(CoreFaresBooking booking, CoreFaresBookingContext context)
        {
            var latest = booking.BookingId > 0 ? await ReadOnceAsync(booking, context).ConfigureAwait(false) : booking;
            string status = latest.Flight?.Status?.Trim() ?? string.Empty;
            bool issuesAtBooking = context.Facts.IsLcc == true;
            switch (CoreFaresBookingStatus.PhaseOf(status))
            {
                case CoreFaresBookingPhase.Held when issuesAtBooking:
                    // LCC: CoreFares tickets it itself; Booked is a step on the way, never a hold.
                    return Pending(latest, context);
                case CoreFaresBookingPhase.Held:
                    return Held(latest, context);
                case CoreFaresBookingPhase.Ticketed when issuesAtBooking:
                    return Issued(latest, context);
                case CoreFaresBookingPhase.NotBooked:
                    _logger.LogWarning("CoreFares did not confirm the booking. Status={Status} BookingId={BookingId} SessionId={SessionId}",
                        status, latest.BookingId, context.SessionId);
                    return Refused($"CoreFares could not confirm the booking (status {status}){SupplierText(latest.ErrorMessage)}. Nothing was booked. Please search again.");
                case CoreFaresBookingPhase.Ticketed:
                    _logger.LogError("CoreFares issued tickets on a hold that was never paid. BookingId={BookingId} Reference={Reference} SessionId={SessionId}",
                        latest.BookingId, latest.ReferenceNumber, context.SessionId);
                    throw Unknown($"CoreFares reports booking {latest.BookingId} ({latest.ReferenceNumber}) as ticketed, but it was only to be held.");
                case CoreFaresBookingPhase.InProgress:
                    return Pending(latest, context);
                default:
                    throw Unknown($"CoreFares answered booking status '{status}' for booking {latest.BookingId}; the outcome is unknown.");
            }
        }

        private CoreFaresBookingOutcome Held(CoreFaresBooking booking, CoreFaresBookingContext context)
        {
            if (booking.BookingId <= 0)
            {
                throw Unknown("CoreFares answered Booked without a booking id; the booking cannot be followed.");
            }

            var flight = booking.Flight!;
            _logger.LogInformation("CoreFares booking held. BookingId={BookingId} Reference={Reference} Pnr={Pnr} TicketTimeLimit={TicketTimeLimit} SupplierPriceChange={SupplierPriceChange} SupplierTotal={SupplierTotal} SessionId={SessionId}",
                booking.BookingId, booking.ReferenceNumber, flight.Pnr, flight.TktTimeLimit, flight.IsPriceChange, flight.TotalFare, context.SessionId);
            return new CoreFaresBookingOutcome(CoreFaresBookingVerdict.Held, string.Empty, booking);
        }

        private CoreFaresBookingOutcome Issued(CoreFaresBooking booking, CoreFaresBookingContext context)
        {
            RequireBookingId(booking);
            _logger.LogInformation("CoreFares LCC booking ticketed at booking. BookingId={BookingId} Reference={Reference} Pnr={Pnr} SupplierTotal={SupplierTotal} SessionId={SessionId}",
                booking.BookingId, booking.ReferenceNumber, booking.Flight?.Pnr, booking.Flight?.TotalFare, context.SessionId);
            return new CoreFaresBookingOutcome(CoreFaresBookingVerdict.Issued, string.Empty, booking);
        }

        /// <summary>Still being confirmed: handed on with its booking id, so the API's follow-up job can read it.</summary>
        private CoreFaresBookingOutcome Pending(CoreFaresBooking booking, CoreFaresBookingContext context)
        {
            RequireBookingId(booking);
            _logger.LogWarning("CoreFares booking still being confirmed; answered pending. BookingId={BookingId} Reference={Reference} Status={Status} SessionId={SessionId}",
                booking.BookingId, booking.ReferenceNumber, booking.Flight?.Status, context.SessionId);
            return new CoreFaresBookingOutcome(CoreFaresBookingVerdict.Pending, string.Empty, booking);
        }

        /// <summary>The one GetBooking after the commit. An unusable answer keeps the commit's own answer.</summary>
        private async Task<CoreFaresBooking> ReadOnceAsync(CoreFaresBooking booking, CoreFaresBookingContext context)
        {
            var operation = GetBookingCall with { Path = $"{CoreFaresConstants.GetBookingPath}/{booking.BookingId}" };
            var call = await Send(context, operation, HttpMethod.Get, null).ConfigureAwait(false);
            var latest = call.Kind == CoreFaresCallKind.Answered ? ReadBooking(call.Body) : null;
            if (latest?.Flight == null)
            {
                _logger.LogWarning("CoreFares get-booking gave no usable answer; the booking answer decides. Kind={Kind} BookingId={BookingId} SessionId={SessionId}",
                    call.Kind, booking.BookingId, context.SessionId);
                return booking;
            }

            return latest.BookingId > 0 ? latest : MergeId(latest, booking);
        }

        /// <summary>A GetBooking answer that omits the passenger list keeps the ids the first answer gave.</summary>
        private static CoreFaresBooking MergeId(CoreFaresBooking latest, CoreFaresBooking previous) => new()
        {
            FlightPassengerList = previous.FlightPassengerList,
            ClientFlightDetails = latest.ClientFlightDetails,
            ErrorMessage = latest.ErrorMessage,
            ErrorDetails = latest.ErrorDetails
        };

        /// <summary>The refusal a non-answered commit call proves, or null when CoreFares answered; throws when nothing is proven.</summary>
        private static CoreFaresBookingOutcome? RefusalOf(CoreFaresCall call, CoreFaresApiClient.CoreFaresOperation operation) => call.Kind switch
        {
            CoreFaresCallKind.Answered => null,
            CoreFaresCallKind.NotSent => Refused(NotSignedInMessage),
            CoreFaresCallKind.Refused => Refused($"CoreFares refused the booking{SupplierText(ReadErrorText(call.Body))} (HTTP {(int?)call.Status}). Nothing was booked."),
            _ => throw Unknown($"CoreFares {operation.Name} gave no answer (HTTP {(int?)call.Status}); the booking may exist.")
        };

        private Task<CoreFaresCall> Send(CoreFaresBookingContext context, CoreFaresApiClient.CoreFaresOperation operation, HttpMethod method, string? body) =>
            _client.SendAuthorizedAsync(context.Account, operation, method, body, context.Key.CorrelationId, context.SessionId);

        /// <summary>The booking object of Book, ConfirmBook or GetBooking (in <c>result</c>, or at the top level as the blueprint shows).</summary>
        internal static CoreFaresBooking? ReadBooking(string? body)
        {
            var inResult = ReadResult<CoreFaresBooking>(body);
            if (inResult?.Flight != null)
            {
                return inResult;
            }

            try
            {
                var topLevel = string.IsNullOrWhiteSpace(body) ? null : JsonSerializer.Deserialize<CoreFaresBooking>(body, CoreFaresApiClient.JsonOptions);
                return topLevel?.Flight != null ? topLevel : inResult;
            }
            catch (JsonException)
            {
                return inResult; // not a booking object at the top level either: the caller decides what an unreadable answer means
            }
        }

        private static T? ReadResult<T>(string? body) where T : class
        {
            try
            {
                return body == null ? null : CoreFaresApiClient.ReadResultObject<T>(body);
            }
            catch (JsonException)
            {
                return null; // unreadable: the caller decides what an unreadable answer means
            }
        }

        /// <summary>CoreFares' own error text of a refused call: <c>result.errorMessage</c>, else the top-level <c>errorMessage</c> or <c>message</c>.</summary>
        internal static string? ReadErrorText(string? body)
        {
            var inResult = ReadResult<CoreFaresBooking>(body)?.ErrorMessage;
            if (!string.IsNullOrWhiteSpace(inResult) || string.IsNullOrWhiteSpace(body))
            {
                return inResult;
            }

            try
            {
                var topLevel = JsonSerializer.Deserialize<CoreFaresErrorBody>(body, CoreFaresApiClient.JsonOptions);
                return string.IsNullOrWhiteSpace(topLevel?.ErrorMessage) ? topLevel?.Message : topLevel.ErrorMessage;
            }
            catch (JsonException)
            {
                return null; // a non-JSON refusal body: the HTTP status still proves the refusal
            }
        }

        /// <summary><see cref="NoConfirmTokenMessage"/>, with CoreFares' own reason when it gave one.</summary>
        internal static string NotConfirmedMessage(string? supplierReason) =>
            $"CoreFares did not confirm this fare for booking{SupplierText(supplierReason?.TrimEnd('.', ' '))}. Nothing was booked. Please search again.";

        internal static string SupplierText(string? text)
        {
            string trimmed = text?.Trim() ?? string.Empty;
            if (trimmed.Length == 0)
            {
                return string.Empty;
            }

            return ": " + (trimmed.Length > MaxSupplierTextLength ? trimmed[..MaxSupplierTextLength] : trimmed);
        }

        private sealed class CoreFaresErrorBody
        {
            [System.Text.Json.Serialization.JsonPropertyName("errorMessage")]
            public string? ErrorMessage { get; init; }

            [System.Text.Json.Serialization.JsonPropertyName("message")]
            public string? Message { get; init; }
        }

        private static CoreFaresBookingOutcome Refused(string message) => new(CoreFaresBookingVerdict.Refused, message);

        private static void RequireBookingId(CoreFaresBooking booking)
        {
            if (booking.BookingId <= 0)
            {
                throw Unknown("CoreFares answered an in-progress booking without a booking id; the booking cannot be followed.");
            }
        }

        private static CoreFaresBookingOutcomeUnknownException Unknown(string message) => new(message);
    }
}
