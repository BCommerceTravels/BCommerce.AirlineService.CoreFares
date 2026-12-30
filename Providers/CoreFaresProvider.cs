using BCommerce.AirlineService.CoreFares.Common;
using BCommerce.AirlineService.CoreFares.Mapping;
using BCommerce.AirlineService.CoreFares.Models;
using BCommerce.AirlineService.Shared.Providers;
using BCommerce.Documents.Service;
using BCommerce.Shared;
using BCommerce.Shared.DTOs;
using BCommerce.Shared.Infra.Handler;
using BCommerce.Shared.Models;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace BCommerce.AirlineService.CoreFares.Providers
{
    /// <summary>
    /// Flight provider for CoreFares (Xtream API, https://developers.corefares.net).
    ///
    /// Implemented: authentication, search (one-way, round trip, multi-city), reprice (Validate), fare rules, extra baggage
    /// (from Validate), BookSSR (PreBook), booking (a hold of a non-LCC fare), release PNR (Cancel of that hold) and ticketing
    /// (TicketOrder of that hold). Like GetFares / Seeru it emits RAW supplier-currency amounts and the Airline API's
    /// central pricer converts them. Every other operation answers "not available yet".
    ///
    /// The provider runs only for agents whose session holds a supplier row named "CoreFares"
    /// (ConfigurationHelper.FindSupplier), so it has no effect on any other supplier.
    /// </summary>
    public class CoreFaresProvider : IFlightServiceProvider, ICoreFaresPayNow, ICoreFaresPreBookPriceChange
    {
        /// <summary>Named HttpClient the Airline API registers (gzip + <see cref="HttpClientTimeout"/> ceiling).</summary>
        public const string HttpClientName = CoreFaresConstants.HttpClientName;
        public static readonly TimeSpan HttpClientTimeout = CoreFaresConstants.HttpClientTimeout;

        private readonly IHttpClientFactory _httpClientFactory;
        private readonly IMemoryCache _tokenCache;
        private readonly ILogger<CoreFaresProvider> _logger;
        private readonly IDocumentService _documentService;
        private readonly ICoreFaresPreBookStore _preBookStore;
        private readonly ICoreFaresTicketOrderMarks _ticketOrderMarks;

        /// <param name="cache">The Airline API's tenant-scoped Redis: BookSSR's PreBook token waits there for the booking, and the
        /// "TicketOrder sent" mark of each ticketed booking lives there.</param>
        public CoreFaresProvider(IHttpClientFactory httpClientFactory, IMemoryCache tokenCache, ILogger<CoreFaresProvider> logger, IDocumentService documentService,
            TenantRedisCacheHandler cache)
            : this(httpClientFactory, tokenCache, logger, documentService, new CoreFaresRedisPreBookStore(cache, logger), new CoreFaresRedisTicketOrderMarks(cache, logger))
        {
        }

        /// <summary>Tests: any stores (the DI container only sees the public constructor).</summary>
        internal CoreFaresProvider(IHttpClientFactory httpClientFactory, IMemoryCache tokenCache, ILogger<CoreFaresProvider> logger, IDocumentService documentService,
            ICoreFaresPreBookStore preBookStore, ICoreFaresTicketOrderMarks ticketOrderMarks)
        {
            _httpClientFactory = httpClientFactory;
            _tokenCache = tokenCache;
            _logger = logger;
            _documentService = documentService;
            _preBookStore = preBookStore;
            _ticketOrderMarks = ticketOrderMarks;
        }

        /// <summary>
        /// How <see cref="Ticket"/>'s error answer starts when CoreFares shows the booking as UnConfirmed or Failed: no ticket exists.
        /// The Airline API marks its booking Failed and gives the held amount back (design doc §7h).
        /// </summary>
        public const string NotBookedTicketPrefix = "CoreFares shows this booking as not booked";

        /// <summary>
        /// How <see cref="Ticket"/>'s error answer starts when CoreFares shows the booking as Cancelled: no ticket exists. The Airline
        /// API marks its booking Cancelled and gives the held amount back.
        /// </summary>
        public const string CancelledTicketPrefix = "CoreFares shows this booking as cancelled";

        /// <summary>
        /// True for a <see cref="Ticket"/> refusal that proves nothing was ticketed but says nothing about the booking (it could not be
        /// read, CoreFares could not be signed in to, the ticket order could not be recorded, or our CoreFares settings were missing):
        /// the Airline API's follow-up job tries again instead of giving the money back.
        /// </summary>
        public static bool IsRetryableTicketRefusal(string? error) =>
            !string.IsNullOrWhiteSpace(error)
            && CoreFaresTicketingService.RetryableRefusals.Any(message => error.StartsWith(message, StringComparison.Ordinal));

        public BookingSource ProviderType => BookingSource.CoreFares;

        public ProviderSessionData providerSessionData { get; set; } = new ProviderSessionData();

        #region Search

        public async Task<List<SearchResult>> GetSearchResults(SearchRequest searchRequest)
        {
            string sessionId = LogSessionId();
            _logger.LogInformation("CoreFares search starting. Origin={Origin} Destination={Destination} Type={Type} SessionId={SessionId}",
                searchRequest?.Segments?.FirstOrDefault()?.Origin, searchRequest?.Segments?.FirstOrDefault()?.Destination, searchRequest?.Type, sessionId);

            var supplierRequest = searchRequest == null ? null : CoreFaresSearchRequestMapper.Map(searchRequest);
            var account = ResolveAccount();
            if (supplierRequest == null || account == null)
            {
                return new List<SearchResult>();
            }

            var call = await CreateClient().SearchAsync(account, supplierRequest, Guid.NewGuid().ToString(), sessionId).ConfigureAwait(false);
            if (call == null || call.Options.Count == 0)
            {
                return new List<SearchResult>();
            }

            var outcome = CoreFaresSearchResultMapper.Map(call.Options, new CoreFaresMappingContext(
                searchRequest!, call.CorrelationId, providerSessionData?.AgentCurrency, providerSessionData?.SupplierCurrency, ResolveAirport));
            if (outcome.Skipped.Count > 0)
            {
                _logger.LogWarning("CoreFares options left out. Count={Count} Reasons={Reasons} SessionId={SessionId}",
                    outcome.Skipped.Count, string.Join("; ", outcome.Skipped.Take(10)), sessionId);
            }

            return LimitResultCount(outcome.Results);
        }

        /// <summary>Optional "showresultcount" supplier config: keep only the N cheapest results (same key as GetFares).</summary>
        private List<SearchResult> LimitResultCount(List<SearchResult> results)
        {
            var configured = GetConfig(CoreFaresConstants.ResultCountConfigKey);
            return int.TryParse(configured, out int count) && count > 0
                ? results.OrderBy(r => r.TotalFare).Take(count).ToList()
                : results;
        }

        #endregion

        #region Reprice

        internal const string RepriceSearchAgainMessage = "This fare could not be confirmed with CoreFares. Please search again.";

        /// <summary>
        /// Reprice through CoreFares <c>POST /Air/Validate</c>, under the search's correlation id. The confirmed option is
        /// returned with RAW supplier amounts; the reprice handler prices it and flags a price change by comparing totals.
        /// Anything that does not confirm exactly this option fails closed with "search again".
        /// </summary>
        public async Task<ApiResponseHandler> RePrice(SearchResult results)
        {
            string sessionId = LogSessionId();

            if (results?.Request == null || !CoreFaresJourneyKey.TryParse(results.JourneySellKey, out var key))
            {
                _logger.LogWarning("CoreFares reprice: the cached result carries no CoreFares handles. FlightGuId={FlightGuId} SessionId={SessionId}",
                    results?.FlightGuId, sessionId);
                return new ApiErrorResponse(RepriceSearchAgainMessage);
            }

            var account = ResolveAccount();
            if (account == null)
            {
                return new ApiErrorResponse(RepriceSearchAgainMessage);
            }

            var validateRequest = new CoreFaresOptionRequest { SearchIdentifier = key!.SearchIdentifier, FlightOptionId = key.FlightOptionId, BrandId = key.BrandId };
            var validated = await CreateClient().ValidateAsync(account, validateRequest, key.CorrelationId, sessionId).ConfigureAwait(false);
            if (validated == null)
            {
                _logger.LogWarning("CoreFares reprice: validate gave no usable answer. FlightOptionId={FlightOptionId} SessionId={SessionId}", key.FlightOptionId, sessionId);
                return new ApiErrorResponse(RepriceSearchAgainMessage);
            }

            var context = new CoreFaresMappingContext(results.Request, key.CorrelationId, providerSessionData?.AgentCurrency, providerSessionData?.SupplierCurrency, ResolveAirport);
            var repriced = CoreFaresRepriceMapper.Map(validated, results, key, context, out var reason);
            if (repriced == null)
            {
                _logger.LogWarning("CoreFares reprice refused. Reason={Reason} FlightOptionId={FlightOptionId} SessionId={SessionId}", reason, key.FlightOptionId, sessionId);
                return new ApiErrorResponse(RepriceSearchAgainMessage);
            }

            _logger.LogInformation("CoreFares reprice confirmed. FlightOptionId={FlightOptionId} SupplierTotal={SupplierTotal} SupplierCurrency={SupplierCurrency} SupplierPriceChange={SupplierPriceChange} IsPreBook={IsPreBook} Extras={Extras} SessionId={SessionId}",
                key.FlightOptionId, repriced.Price.SupplierPrice, repriced.Price.SupplierCurrency, validated.IsPriceChange, validated.IsPreBook, validated.Ancillaries?.Count ?? 0, sessionId);
            return new ApiOkResponse(repriced);
        }

        #endregion

        #region Fare rules

        internal const string FareRulesNotAvailableMessage = "Fare rules are not available for this fare.";

        /// <summary>
        /// Fare rules through CoreFares <c>POST /Air/FareRules</c>, under the search's correlation id: one
        /// <see cref="FareRule"/> per sector, the cancellation/change table on the first. The Airline API caches the answer
        /// per fare (FlightFareRuleSource), and the booking treats an error as "no rules" (never a booking failure).
        /// </summary>
        public async Task<ApiResponseHandler> GetFareRuleList(SearchResult results)
        {
            string sessionId = LogSessionId();

            if (results == null || !CoreFaresJourneyKey.TryParse(results.JourneySellKey, out var key))
            {
                _logger.LogWarning("CoreFares fare rules: the result carries no CoreFares handles. FlightGuId={FlightGuId} SessionId={SessionId}",
                    results?.FlightGuId, sessionId);
                return new ApiErrorResponse(FareRulesNotAvailableMessage);
            }

            var account = ResolveAccount();
            if (account == null)
            {
                return new ApiErrorResponse(FareRulesNotAvailableMessage);
            }

            var fareRulesRequest = new CoreFaresOptionRequest { SearchIdentifier = key!.SearchIdentifier, FlightOptionId = key.FlightOptionId, BrandId = key.BrandId };
            var answer = await CreateClient().FareRulesAsync(account, fareRulesRequest, key.CorrelationId, sessionId).ConfigureAwait(false);
            string reason = "no usable answer";
            var rules = answer == null ? null : CoreFaresFareRulesMapper.Map(answer, results, key, out reason);
            if (rules == null)
            {
                _logger.LogWarning("CoreFares fare rules refused. Reason={Reason} FlightOptionId={FlightOptionId} SessionId={SessionId}",
                    reason, key.FlightOptionId, sessionId);
                return new ApiErrorResponse(FareRulesNotAvailableMessage);
            }

            _logger.LogInformation("CoreFares fare rules read. FlightOptionId={FlightOptionId} Sectors={Sectors} MiniRules={MiniRules} SessionId={SessionId}",
                key.FlightOptionId, rules.Count, answer!.MiniRules?.Count ?? 0, sessionId);
            return new ApiOkResponse(rules);
        }

        #endregion

        #region Fare families (FareOffers → Branded Fare)

        internal const string FareOptionsSearchAgainMessage = "Other fares for this flight could not be loaded. Please search again.";
        internal const string FareOptionsNotAvailableMessage = "Other fares are not available for this flight.";

        /// <summary>
        /// The other fare families of a searched fare (FareOffers): <c>POST /Air/BrandedFare</c> under the search's correlation
        /// id, ONLY when that cached fare's Search <c>brandedFare</c> was true (<see cref="SearchResult.IsBrandedFare"/>);
        /// otherwise an empty list, with no supplier call. Each family is a tier on the same flights whose key carries its
        /// <c>brandid</c> for Validate and booking. RAW supplier amounts: the FareOffers handler prices and caches the tiers.
        /// </summary>
        public async Task<ApiResponseHandler> GetFareOptions(SearchResult results)
        {
            string sessionId = LogSessionId();

            if (results?.Request == null || !CoreFaresJourneyKey.TryParse(results.JourneySellKey, out var key))
            {
                _logger.LogWarning("CoreFares fare options: the cached result carries no CoreFares handles. FlightGuId={FlightGuId} SessionId={SessionId}",
                    results?.FlightGuId, sessionId);
                return new ApiErrorResponse(FareOptionsSearchAgainMessage);
            }

            if (!results.IsBrandedFare)
            {
                _logger.LogInformation("CoreFares fare options: the fare has no branded families; Branded Fare not called. FlightOptionId={FlightOptionId} SessionId={SessionId}",
                    key!.FlightOptionId, sessionId);
                return new ApiOkResponse(new List<SearchResult>());
            }

            var account = ResolveAccount();
            if (account == null)
            {
                return new ApiErrorResponse(FareOptionsNotAvailableMessage);
            }

            var request = new CoreFaresBrandedFareRequest { SearchIdentifier = key!.SearchIdentifier, FlightOptionId = key.FlightOptionId };
            var answer = await CreateClient().BrandedFareAsync(account, request, key.CorrelationId, sessionId).ConfigureAwait(false);
            string reason = "no usable answer";
            var outcome = answer == null ? null : CoreFaresBrandedFareMapper.Map(answer, results, key, out reason);
            if (outcome == null)
            {
                _logger.LogWarning("CoreFares fare options refused. Reason={Reason} FlightOptionId={FlightOptionId} SessionId={SessionId}",
                    reason, key.FlightOptionId, sessionId);
                return new ApiErrorResponse(FareOptionsNotAvailableMessage);
            }

            foreach (var skipped in outcome.Skipped)
            {
                _logger.LogInformation("CoreFares fare family left out: {Skipped}. FlightOptionId={FlightOptionId} SessionId={SessionId}", skipped, key.FlightOptionId, sessionId);
            }

            _logger.LogInformation("CoreFares fare options read. FlightOptionId={FlightOptionId} Families={Families} Offered={Offered} SessionId={SessionId}",
                key.FlightOptionId, answer!.FareFamilies?.Count ?? 0, outcome.Tiers.Count, sessionId);
            return new ApiOkResponse(outcome.Tiers);
        }

        #endregion

        #region Booking (hold)

        internal const string PriceAgainMessage = "This CoreFares fare must be priced again before it can be booked. Please price the flight again.";
        public const string LccNotHeldMessage = "This CoreFares fare is a low-cost fare that CoreFares tickets at booking, so it can't be held. Please use Pay Now to book and ticket it.";

        /// <summary>
        /// True when Validate said the fare is LCC: CoreFares then tickets it at Book, so only Pay Now books it: the Airline API
        /// holds the money BEFORE the booking and calls <see cref="AllowTicketAtBooking"/>; Hold refuses it (design doc §7i).
        /// False for a non-LCC fare or unknown facts.
        /// </summary>
        public static bool IssuesTicketAtBooking(string? transactionIdentifier) =>
            CoreFaresValidationFacts.TryRead(transactionIdentifier)?.IsLcc == true;
        internal const string NotConfiguredMessage = "CoreFares is not set up for this agency, so the booking was not sent. Nothing was booked.";

        /// <summary>
        /// Holds a non-LCC CoreFares fare (FlightBook): Book, or ConfirmBook with BookSSR's PreBook token, then GetBooking once.
        /// <paramref name="TransactionIdentifier"/> holds the Validate facts reprice stored. A proven refusal is answered
        /// <see cref="BookingResponseStatus.Failed"/>; an unproven outcome THROWS so the booking-attempt journal records it as
        /// unknown and reconciles it (never Failed on a timeout). See the design doc §7c.
        /// </summary>
        public async Task<ApiResponseHandler> Booking(FlightItinerary itinerary, string TransactionIdentifier, SessionData sessionData)
        {
            IssuedTickets = null;
            bool payNow = _ticketAtBookingAllowed;
            _ticketAtBookingAllowed = false; // one Booking call per permission
            string sessionId = LogSessionId();

            var facts = CoreFaresValidationFacts.TryRead(TransactionIdentifier);
            if (itinerary == null || facts == null || !CoreFaresJourneyKey.TryParse(facts.JourneyKey, out var key))
            {
                _logger.LogWarning("CoreFares booking refused: no Validate facts for this fare. SessionId={SessionId}", sessionId);
                return NotBooked(itinerary, PriceAgainMessage);
            }

            if (facts.IsLcc == null)
            {
                _logger.LogWarning("CoreFares booking refused: Validate did not say whether the fare is LCC. FlightOptionId={FlightOptionId} SessionId={SessionId}",
                    key!.FlightOptionId, sessionId);
                return NotBooked(itinerary, PriceAgainMessage);
            }

            // An LCC fare is ticketed by Book itself (design doc §7i): only Pay Now books it, after holding the money and calling
            // AllowTicketAtBooking. itinerary.IsLCC is no proof: search fills it on every path, Hold included.
            if (facts.IsLcc == true && !payNow)
            {
                _logger.LogWarning("CoreFares booking refused: an LCC fare cannot be held (Pay Now only). FlightOptionId={FlightOptionId} SessionId={SessionId}",
                    key!.FlightOptionId, sessionId);
                return NotBooked(itinerary, LccNotHeldMessage);
            }

            var passengers = CoreFaresPassengerMapper.Map(itinerary.Passenger, facts.BookingRequirement, facts.Ancillaries, out var problem);
            var account = passengers == null ? null : ResolveAccount();
            if (passengers == null || account == null)
            {
                _logger.LogWarning("CoreFares booking refused before sending. PassengerProblem={PassengerProblem} Configured={Configured} SessionId={SessionId}",
                    passengers == null, account != null, sessionId);
                return NotBooked(itinerary, passengers == null ? problem : NotConfiguredMessage);
            }

            var claim = facts.IsPreBook ? await ClaimPreBookAsync(key!, sessionId, passengers).ConfigureAwait(false) : PreBookClaim.None;
            if (claim.PassengersChanged)
            {
                return NotBooked(itinerary, PassengersChangedMessage);
            }

            var service = new CoreFaresBookingService(CreateClient(), _logger);
            var outcome = await service.BookAsync(new CoreFaresBookingContext(account, key!, facts, passengers, sessionId, claim.ConfirmToken)).ConfigureAwait(false);
            return new ApiOkResponse(outcome.Verdict switch
            {
                CoreFaresBookingVerdict.Held => CoreFaresBookingMapper.Held(itinerary, outcome.Booking!),
                CoreFaresBookingVerdict.Issued => IssuedAtBooking(itinerary, outcome.Booking!, sessionId),
                CoreFaresBookingVerdict.Pending => CoreFaresBookingMapper.Pending(itinerary, outcome.Booking!),
                _ => CoreFaresBookingMapper.NotBooked(itinerary, outcome.Message)
            });
        }

        private bool _ticketAtBookingAllowed;

        /// <inheritdoc />
        public void AllowTicketAtBooking() => _ticketAtBookingAllowed = true;

        /// <inheritdoc />
        public Ticket[]? IssuedTickets { get; private set; }

        /// <summary>
        /// An LCC booking GetBooking shows Ticketed: Successful with one numbered ticket per passenger. When a passenger's number
        /// can't be matched, it is answered pending instead (saved In Progress; the follow-up job reads GetBooking again).
        /// </summary>
        private BookingResponse IssuedAtBooking(FlightItinerary itinerary, CoreFaresBooking booking, string sessionId)
        {
            var mapping = CoreFaresTicketMapper.Map(itinerary, booking);
            if (mapping.Tickets.Length == 0 || mapping.WithoutNumber > 0)
            {
                _logger.LogError("CoreFares LCC booking ticketed but ticket numbers could not be matched to every passenger. Passengers={Passengers} WithoutNumber={WithoutNumber} BookingId={BookingId} SessionId={SessionId}",
                    mapping.Tickets.Length, mapping.WithoutNumber, booking.BookingId, sessionId);
                return CoreFaresBookingMapper.Pending(itinerary, booking);
            }

            IssuedTickets = mapping.Tickets;
            return CoreFaresBookingMapper.Issued(itinerary, booking);
        }

        private static ApiResponseHandler NotBooked(FlightItinerary? itinerary, string message) =>
            new ApiOkResponse(CoreFaresBookingMapper.NotBooked(itinerary, message));

        internal const string PassengersChangedMessage = "The passengers or extras changed after CoreFares confirmed them, so the booking was not sent. Nothing was booked. Please continue from the passenger page again.";

        /// <summary>The token BookSSR's PreBook left for this fare, if any; <c>PassengersChanged</c> when it was made for other passengers.</summary>
        private sealed record PreBookClaim(string? ConfirmToken, bool PassengersChanged)
        {
            public static readonly PreBookClaim None = new(null, false);
        }

        /// <summary>
        /// Claims BookSSR's PreBook token (one booking at most uses it). None stored (BookSSR not called, or an expired or lost
        /// entry) → the booking is refused with nothing sent (PreBook only from BookSSR). A token made for other passengers or
        /// extras is spent and the booking refused:
        /// ConfirmBook would book what PreBook was given.
        /// </summary>
        private async Task<PreBookClaim> ClaimPreBookAsync(CoreFaresJourneyKey key, string sessionId, List<CoreFaresBookPassenger> passengers)
        {
            var record = await _preBookStore.ClaimAsync(PreBookKey(sessionId, key)).ConfigureAwait(false);
            if (record == null || string.IsNullOrWhiteSpace(record.ConfirmToken))
            {
                _logger.LogWarning("CoreFares booking: no pre-book token from BookSSR waiting. FlightOptionId={FlightOptionId} SessionId={SessionId}", key.FlightOptionId, sessionId);
                return PreBookClaim.None;
            }

            if (record.PassengersFingerprint != CoreFaresPassengerFingerprint.Of(passengers))
            {
                _logger.LogWarning("CoreFares booking refused: passengers or extras differ from the pre-book. FlightOptionId={FlightOptionId} SessionId={SessionId}", key.FlightOptionId, sessionId);
                return new PreBookClaim(null, true);
            }

            return new PreBookClaim(record.ConfirmToken, false);
        }

        private static string PreBookKey(string sessionId, CoreFaresJourneyKey key) =>
            $"{CoreFaresConstants.PreBookKeyPrefix}:{sessionId}:{key.SearchIdentifier}:{key.FlightOptionId}";

        private static string PreBookPriceChangeKey(string sessionId, CoreFaresJourneyKey key) =>
            $"{CoreFaresConstants.PreBookPriceChangeKeyPrefix}:{sessionId}:{key.SearchIdentifier}:{key.FlightOptionId}";

        #endregion

        #region Extras (baggage) and BookSSR (PreBook)

        internal const string BaggagePriceAgainMessage = "Extra baggage is not available for this fare until it is priced again. Please price the flight again.";
        internal const string PreBookPriceChangedMessage = "The fare changed when CoreFares confirmed it. Nothing was booked. Please search again.";
        internal const string PreBookNotSavedMessage = "The fare was confirmed with CoreFares but could not be kept for the booking. Nothing was booked. Please try again.";

        /// <summary>
        /// The extra baggage Validate offered (stored at reprice), as OneAPI-shaped rows; no supplier call. Charges are in the
        /// supplier currency: the Airline API converts them and adds ancillary revenue.
        /// </summary>
        public Task<ApiResponseHandler> GetBaggageDetails(SearchResult results)
        {
            string sessionId = LogSessionId();
            var facts = CoreFaresValidationFacts.TryRead(results?.TransactionIdentifier);
            if (results == null || facts == null)
            {
                _logger.LogWarning("CoreFares baggage: the fare carries no Validate facts. FlightGuId={FlightGuId} SessionId={SessionId}", results?.FlightGuId, sessionId);
                return Task.FromResult<ApiResponseHandler>(new ApiErrorResponse(BaggagePriceAgainMessage));
            }

            var rows = CoreFaresBaggageMapper.Map(facts.Ancillaries, results.Flights, results.Price?.SupplierCurrency, out var skipped);
            if (skipped.Count > 0)
            {
                _logger.LogWarning("CoreFares extras left out of the baggage list. Count={Count} Reasons={Reasons} SessionId={SessionId}",
                    skipped.Count, string.Join("; ", skipped.Take(10)), sessionId);
            }

            return Task.FromResult<ApiResponseHandler>(new ApiOkResponse(rows));
        }

        /// <summary>
        /// BookSSR for a fare Validate marked <c>isPreBook</c> (the UI calls it only then): PreBook with the passengers and
        /// their extras, then keeps the confirm token for the booking (Redis, tenant-scoped, with the passenger fingerprint).
        /// Any refusal, a new price, or a token that cannot be kept answers an error, so ConfirmBook is never sent for it.
        /// For a fare without <c>isPreBook</c> nothing is sent and the itinerary is answered unchanged (the booking sends Book).
        /// </summary>
        public async Task<ApiResponseHandler> BookSSR(FlightItinerary itinerary, SearchResult results)
        {
            string sessionId = LogSessionId();
            var facts = CoreFaresValidationFacts.TryRead(results?.TransactionIdentifier);
            if (itinerary == null || facts == null || string.IsNullOrWhiteSpace(sessionId) || !CoreFaresJourneyKey.TryParse(facts.JourneyKey, out var key))
            {
                _logger.LogWarning("CoreFares BookSSR refused: no Validate facts or session for this fare. SessionId={SessionId}", sessionId);
                return new ApiErrorResponse(PriceAgainMessage);
            }

            if (!facts.IsPreBook)
            {
                return new ApiOkResponse(CoreFaresBookingMapper.PreBooked(itinerary));
            }

            if (facts.IsLcc == null)
            {
                return new ApiErrorResponse(PriceAgainMessage);
            }

            var passengers = CoreFaresPassengerMapper.Map(itinerary.Passenger, facts.BookingRequirement, facts.Ancillaries, out var problem);
            var account = passengers == null ? null : ResolveAccount();
            if (passengers == null || account == null)
            {
                _logger.LogWarning("CoreFares BookSSR refused before sending. PassengerProblem={PassengerProblem} Configured={Configured} SessionId={SessionId}",
                    passengers == null, account != null, sessionId);
                return new ApiErrorResponse(passengers == null ? problem : NotConfiguredMessage);
            }

            var service = new CoreFaresBookingService(CreateClient(), _logger);
            var preBook = await service.PreBookAsync(new CoreFaresBookingContext(account, key!, facts, passengers, sessionId)).ConfigureAwait(false);
            return await KeepPreBookAsync(preBook, itinerary, key!, sessionId, passengers).ConfigureAwait(false);
        }

        private async Task<ApiResponseHandler> KeepPreBookAsync(CoreFaresPreBookOutcome preBook, FlightItinerary itinerary, CoreFaresJourneyKey key,
            string sessionId, List<CoreFaresBookPassenger> passengers)
        {
            if (preBook.Stop != null)
            {
                bool priceChanged = preBook.Stop.Verdict == CoreFaresBookingVerdict.PriceChanged;
                _logger.LogWarning("CoreFares BookSSR stopped at pre-book. Verdict={Verdict} Detail={Detail} NewFareTotal={NewFareTotal} FlightOptionId={FlightOptionId} SessionId={SessionId}",
                    preBook.Stop.Verdict, preBook.Stop.Message, preBook.NewFareTotal, key.FlightOptionId, sessionId);
                if (priceChanged && await KeepPriceChangeAsync(preBook.NewFareTotal, key, sessionId).ConfigureAwait(false))
                {
                    return new ApiOkResponse(CoreFaresBookingMapper.PriceChanged(itinerary, PreBookPriceChangedMessage));
                }

                return new ApiErrorResponse(priceChanged ? PreBookPriceChangedMessage : preBook.Stop.Message);
            }

            var record = new CoreFaresPreBookRecord { ConfirmToken = preBook.ConfirmToken!, PassengersFingerprint = CoreFaresPassengerFingerprint.Of(passengers) };
            if (!await _preBookStore.SaveAsync(PreBookKey(sessionId, key), record).ConfigureAwait(false))
            {
                return new ApiErrorResponse(PreBookNotSavedMessage);
            }

            _logger.LogInformation("CoreFares BookSSR pre-booked. FlightOptionId={FlightOptionId} Extras={Extras} SessionId={SessionId}",
                key.FlightOptionId, passengers.Sum(p => p.Ancillaries?.Count ?? 0), sessionId);
            return new ApiOkResponse(CoreFaresBookingMapper.PreBooked(itinerary));
        }

        /// <inheritdoc />
        public async Task<bool> ApplyPreBookPriceChangeAsync(SearchResult fare)
        {
            string sessionId = LogSessionId();
            var facts = CoreFaresValidationFacts.TryRead(fare?.TransactionIdentifier);
            if (fare == null || facts == null || string.IsNullOrWhiteSpace(sessionId) || !CoreFaresJourneyKey.TryParse(facts.JourneyKey, out var key))
            {
                _logger.LogWarning("CoreFares pre-book price change not applied: no Validate facts or session for this fare. SessionId={SessionId}", sessionId);
                return false;
            }

            var record = await _preBookStore.ClaimAsync(PreBookPriceChangeKey(sessionId, key!)).ConfigureAwait(false);
            if (record?.NewFareTotal is not { } newFareTotal)
            {
                _logger.LogWarning("CoreFares pre-book price change not applied: no new total waiting. FlightOptionId={FlightOptionId} SessionId={SessionId}", key!.FlightOptionId, sessionId);
                return false;
            }

            if (!CoreFaresPriceChangeSpread.TryApply(fare, facts.TotalFare, newFareTotal, out var reason))
            {
                _logger.LogWarning("CoreFares pre-book price change not applied. Reason={Reason} FlightOptionId={FlightOptionId} SessionId={SessionId}", reason, key!.FlightOptionId, sessionId);
                return false;
            }

            fare.TransactionIdentifier = CoreFaresValidationFacts.WithTotalFare(fare.TransactionIdentifier!, newFareTotal);
            _logger.LogInformation("CoreFares pre-book price change spread over the base fares. ConfirmedTotal={ConfirmedTotal} NewTotal={NewTotal} FlightOptionId={FlightOptionId} SessionId={SessionId}",
                facts.TotalFare, newFareTotal, key!.FlightOptionId, sessionId);
            return true;
        }

        /// <summary>
        /// Keeps PreBook's new fare total until the Airline API applies it (doc §7j). False when there is none to keep (extras were sent, or
        /// PreBook gave no total) or it could not be stored: the price change is then refused as before ("search again").
        /// </summary>
        private async Task<bool> KeepPriceChangeAsync(decimal? newFareTotal, CoreFaresJourneyKey key, string sessionId)
        {
            if (newFareTotal == null)
            {
                return false;
            }

            var record = new CoreFaresPreBookRecord { NewFareTotal = newFareTotal };
            return await _preBookStore.SaveAsync(PreBookPriceChangeKey(sessionId, key), record).ConfigureAwait(false);
        }

        #endregion

        #region Ticketing (TicketOrder)

        internal const string TicketMissingBookingIdMessage = "This booking has no CoreFares booking id, so it can't be ticketed online. Nothing was ticketed.";
        internal const string TicketNotConfiguredMessage = "CoreFares is not set up for this agency, so nothing was ticketed.";

        /// <summary>
        /// Pay Now on a CoreFares hold (design doc §7g): the booking id is the itinerary's SupplierLocatorCode, stored at hold.
        /// An error answer always means nothing was ticketed; an unproven outcome answers InProgress (see
        /// <see cref="CoreFaresTicketingService"/>). <paramref name="ticketData"/> and <paramref name="importResponse"/> are unused.
        /// </summary>
        public async Task<ApiResponseHandler> Ticket(FlightItinerary itineraryDB, Dictionary<string, string> ticketData, object importResponse)
        {
            string sessionId = LogSessionId();
            _logger.LogInformation("CoreFares ticketing starting. PNR={PNR} BookingId={BookingId} SessionId={SessionId}", itineraryDB?.PNR, itineraryDB?.SupplierLocatorCode, sessionId);

            if (itineraryDB == null || !TryReadBookingId(itineraryDB.SupplierLocatorCode, out long bookingId))
            {
                _logger.LogWarning("CoreFares ticketing refused: no usable CoreFares booking id. PNR={PNR} SessionId={SessionId}", itineraryDB?.PNR, sessionId);
                return new ApiErrorResponse(TicketMissingBookingIdMessage);
            }

            var account = ResolveAccount();
            if (account == null)
            {
                return new ApiErrorResponse(TicketNotConfiguredMessage);
            }

            var service = new CoreFaresTicketingService(CreateClient(), _logger, _ticketOrderMarks);
            return await service.TicketAsync(new CoreFaresTicketingContext(account, bookingId, itineraryDB, sessionId)).ConfigureAwait(false);
        }

        /// <summary>
        /// One GetBooking of a CoreFares booking (its bookingId = SupplierLocatorCode), read-only: the Airline API's follow-up of a
        /// hold CoreFares was still confirming (design doc §7h). Never throws for a supplier answer; anything unreadable is
        /// <see cref="CoreFaresBookingState.Unknown"/>.
        /// </summary>
        public async Task<CoreFaresBookingCheck> CheckBookingAsync(string? supplierBookingId)
        {
            string sessionId = LogSessionId();
            var account = TryReadBookingId(supplierBookingId, out long bookingId) ? ResolveAccount() : null;
            if (account == null)
            {
                _logger.LogWarning("CoreFares booking check not sent: no usable booking id or supplier configuration. BookingId={BookingId} SessionId={SessionId}",
                    supplierBookingId, sessionId);
                return CoreFaresBookingCheck.Unknown;
            }

            var operation = CoreFaresBookingService.GetBookingCall with { Path = $"{CoreFaresConstants.GetBookingPath}/{bookingId}" };
            var call = await CreateClient().SendAuthorizedAsync(account, operation, HttpMethod.Get, null, Guid.NewGuid().ToString(), sessionId).ConfigureAwait(false);
            var check = CoreFaresBookingCheck.Of(call.Kind == CoreFaresCallKind.Answered ? CoreFaresBookingService.ReadBooking(call.Body) : null);
            _logger.LogInformation("CoreFares booking check. State={State} Status={Status} BookingId={BookingId} SessionId={SessionId}",
                check.State, check.Status, bookingId, sessionId);
            return check;
        }

        /// <summary>CoreFares' bookingId as we store it (SupplierLocatorCode / the release's pnrType): a positive whole number.</summary>
        private static bool TryReadBookingId(string? stored, out long bookingId) =>
            long.TryParse(stored?.Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out bookingId) && bookingId > 0;

        #endregion

        #region Import PNR (GetBooking)

        internal const string ImportNeedsBookingIdMessage = "Enter the CoreFares booking id (a number) to import a CoreFares booking.";
        internal const string ImportNotConfiguredMessage = "CoreFares is not set up for this agency, so the booking can't be imported.";
        internal const string ImportNotSignedInMessage = "Could not sign in to CoreFares, so the booking can't be imported. Please try again.";
        internal const string ImportNotReadMessage = "The booking could not be read from CoreFares. Please check the booking id and try again.";

        /// <summary>
        /// Import PNR (design doc §7k): ONE GetBooking of the CoreFares booking id the Airline API passes as <paramref name="pnr"/>
        /// (read-only; nothing is changed at CoreFares). Answers [itinerary, tickets, null, fare rows] for a Ticketed booking with a
        /// number for every passenger; otherwise [exception], whose message the Import PNR screen shows. No raw answer is handed
        /// back (index 2 is null), so the import cache holds no copy of CoreFares' passenger data.
        /// </summary>
        public async Task<List<object>> RetrieveItineraryForImport(string pnr)
        {
            string sessionId = LogSessionId();
            if (!TryReadBookingId(pnr, out long bookingId))
            {
                return ImportRefused(ImportNeedsBookingIdMessage, sessionId);
            }

            var account = ResolveAccount();
            if (account == null)
            {
                return ImportRefused(ImportNotConfiguredMessage, sessionId);
            }

            var operation = CoreFaresBookingService.GetBookingCall with { Path = $"{CoreFaresConstants.GetBookingPath}/{bookingId}" };
            var call = await CreateClient().SendAuthorizedAsync(account, operation, HttpMethod.Get, null, Guid.NewGuid().ToString(), sessionId).ConfigureAwait(false);
            if (call.Kind != CoreFaresCallKind.Answered)
            {
                return ImportRefused(call.Kind == CoreFaresCallKind.NotSent ? ImportNotSignedInMessage : ImportNotReadMessage, sessionId);
            }

            var booking = CoreFaresBookingService.ReadBooking(call.Body);
            var details = ReadImportDetails(call.Body);
            if (booking?.Flight == null || details?.Flight == null)
            {
                return ImportRefused(ImportNotReadMessage, sessionId);
            }

            var import = CoreFaresImportMapper.Map(booking, details, ResolveAirport, providerSessionData?.AgentCurrency, out var refusal);
            if (import == null)
            {
                _logger.LogWarning("CoreFares import refused. Status={Status} BookingId={BookingId} Reason={Reason} SessionId={SessionId}",
                    booking.Flight.Status, bookingId, refusal, sessionId);
                return new List<object> { new InvalidOperationException(refusal) };
            }

            _logger.LogInformation("CoreFares import read. BookingId={BookingId} Passengers={Passengers} Segments={Segments} SessionId={SessionId}",
                bookingId, import.Tickets.Length, import.Itinerary.Segments.Length, sessionId);
            return new List<object> { import.Itinerary, import.Tickets, null!, import.FareRows };
        }

        private List<object> ImportRefused(string message, string sessionId)
        {
            _logger.LogWarning("CoreFares import not read. Reason={Reason} SessionId={SessionId}", message, sessionId);
            return new List<object> { new InvalidOperationException(message) };
        }

        /// <summary>The import-only details of a GetBooking answer (in <c>result</c>), or null when unreadable.</summary>
        internal static CoreFaresImportBooking? ReadImportDetails(string? body)
        {
            try
            {
                return string.IsNullOrWhiteSpace(body) ? null : CoreFaresApiClient.ReadResultObject<CoreFaresImportBooking>(body);
            }
            catch (System.Text.Json.JsonException)
            {
                return null; // unreadable: refused as "could not be read", never imported half-mapped
            }
        }

        #endregion

        #region Release PNR (Cancel)

        internal const string ReleasePnrMessage = "PNR Cancelled";
        internal const string MissingBookingIdMessage = "This booking has no CoreFares booking id, so it can't be released online. Nothing was changed.";
        internal const string ReleaseNotConfiguredMessage = "CoreFares is not set up for this agency, so nothing was cancelled.";

        /// <summary>
        /// Release PNR of a CoreFares hold (design doc §7f). The Airline API passes the stored PNR as <paramref name="pnr"/>
        /// (echoed back for its PNR match) and the CoreFares <c>bookingId</c> (SupplierLocatorCode) as <paramref name="pnrType"/>.
        /// Released only when CoreFares shows the booking Cancelled; every other outcome is an error and the booking is left as it is.
        /// </summary>
        public async Task<ApiResponseHandler> CancelFlightItinerary(string pnr, string pnrType)
        {
            string sessionId = LogSessionId();
            _logger.LogInformation("CoreFares release starting. PNR={PNR} BookingId={BookingId} SessionId={SessionId}", pnr, pnrType, sessionId);

            if (!TryReadBookingId(pnrType, out long bookingId))
            {
                _logger.LogWarning("CoreFares release refused: no usable CoreFares booking id. PNR={PNR} SessionId={SessionId}", pnr, sessionId);
                return new ApiErrorResponse(MissingBookingIdMessage);
            }

            var account = ResolveAccount();
            if (account == null)
            {
                return new ApiErrorResponse(ReleaseNotConfiguredMessage);
            }

            var outcome = await new CoreFaresReleaseService(CreateClient(), _logger).ReleaseAsync(account, bookingId, sessionId).ConfigureAwait(false);
            return outcome.Released
                ? new ApiOkResponse(new ReleasePnrResponse { PNR = pnr, Message = ReleasePnrMessage })
                : new ApiErrorResponse(outcome.Message);
        }

        #endregion

        #region Configuration, HTTP and logging

        /// <summary>The configured account, or <c>null</c> (logged) when the supplier row is incomplete.</summary>
        private CoreFaresAccount? ResolveAccount()
        {
            string? baseUrl = null;
            providerSessionData?.SuppEndPoints?.TryGetValue(CoreFaresConstants.BaseUrlEndpointKey, out baseUrl);
            string? userName = SupplierLogin.UserName(providerSessionData?.SuppConfigList, providerSessionData?.UserName);
            string? password = SupplierLogin.Password(providerSessionData?.SuppConfigList, providerSessionData?.Password);

            if (string.IsNullOrWhiteSpace(baseUrl) || string.IsNullOrWhiteSpace(userName) || string.IsNullOrEmpty(password))
            {
                _logger.LogError("CoreFares supplier configuration incomplete. HasBaseUrl={HasBaseUrl} HasUserName={HasUserName} HasPassword={HasPassword} SessionId={SessionId}",
                    !string.IsNullOrWhiteSpace(baseUrl), !string.IsNullOrWhiteSpace(userName), !string.IsNullOrEmpty(password), LogSessionId());
                return null;
            }

            return new CoreFaresAccount(baseUrl, userName, password);
        }

        private CoreFaresApiClient CreateClient() =>
            new(_httpClientFactory.CreateClient(CoreFaresConstants.HttpClientName), _tokenCache, _logger, ArchiveAsync);

        private string? GetConfig(string key)
        {
            string? value = null;
            providerSessionData?.SuppConfigList?.TryGetValue(key, out value);
            return value;
        }

        /// <summary>Master airport when the session has it; otherwise a code-only airport (no per-segment DB call).</summary>
        private Airport ResolveAirport(string? code)
        {
            string airportCode = (code ?? string.Empty).Trim().ToUpperInvariant();
            return providerSessionData?.AirportList?.FirstOrDefault(a => string.Equals(a.AirportCode, airportCode, StringComparison.OrdinalIgnoreCase))
                ?? new Airport
                {
                    AirportCode = airportCode,
                    CityCode = airportCode,
                    CityName = airportCode,
                    AirportName = airportCode,
                    CountryCode = string.Empty,
                    CountryName = string.Empty
                };
        }

        /// <summary>
        /// Supplier archive, laid out as the Amadeus package does it: airlinelogs/{folder}/{name}_{user}_{time}.json, with
        /// one folder per booking (see <see cref="LogFolderPath"/>). <paramref name="content"/> is already masked
        /// (<see cref="CoreFaresLogEntry"/>). An archive failure never fails the call.
        /// </summary>
        private async Task ArchiveAsync(string name, string content)
        {
            try
            {
                var now = DateTime.Now;
                var path = $"{LogFolderPath(now)}/{name}_{providerSessionData?.AppUserId}_{now:ddMMyyyy_HHmmssfff}.json";
                await _documentService.WriteLog(CoreFaresConstants.LogBucket, path, content, "json").ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "CoreFares archive write failed. Name={Name} SessionId={SessionId}", name, LogSessionId());
            }
        }

        /// <summary>
        /// Search and booking calls log to <c>CoreFares/{today}/{SessionId}</c>. Release PNR and ticketing are handed the
        /// booking's stored folder (BCOMFlightItinerary.SupplierLogFolderPath, e.g. "CoreFares/14-Dec-2026/{sessionId}") as
        /// the SessionId, so a value containing '/' is used as it is: those logs then sit with the booking's, under its date.
        /// </summary>
        internal string LogFolderPath(DateTime now)
        {
            var sessionId = (providerSessionData?.SessionId ?? string.Empty).Trim().Trim('/');
            return sessionId.Contains('/') ? sessionId : $"{BookingSource.CoreFares}/{now:dd-MMM-yyyy}/{sessionId}";
        }

        /// <summary>The bare session id (the last part when a log folder was handed over), for our own log lines.</summary>
        internal string LogSessionId()
        {
            var sessionId = (providerSessionData?.SessionId ?? string.Empty).Trim().Trim('/');
            return sessionId[(sessionId.LastIndexOf('/') + 1)..];
        }

        #endregion

        #region Not available yet (later phases)

        private static Task<ApiResponseHandler> NotAvailable(string operation) =>
            Task.FromResult<ApiResponseHandler>(new ApiErrorResponse($"CoreFares: {operation} is not available yet."));

        public Task<ApiResponseHandler> GetMealDetails(SearchResult results) => NotAvailable("meals");

        public Task<ApiResponseHandler> GetBaggageFare(SearchResult result, string[] rph, List<string> paxBaggages, string stateCode, string taxRegNo, Dictionary<string, decimal> paxBagFares)
            => NotAvailable("baggage fare");

        public Task<List<object>> RetrieveItineraryObject(string pnr) => Task.FromResult(new List<object>());

        public Task<ApiResponseHandler> ImportURObject(string pnr) => NotAvailable("import");

        public Task<ApiResponseHandler> GetSeatAvailableSSR(SearchResult results, string sOrigin, string sDestination, SeatAvailabilityResp clsSeatAvailabilityResp, string sPaxNames)
            => NotAvailable("seat map");

        public Task<ApiResponseHandler> RepriceDPCCPNR(FlightItinerary itinerary) => NotAvailable("PNR reprice");

        public Task<ApiResponseHandler> AirAvailabilitySearch(SearchResult results) => NotAvailable("availability");

        public Task<List<object>> RepricePNR(FlightItinerary itinerary) => Task.FromResult(new List<object>());


        public Task<ApiResponseHandler> VoidTicket(string airLocatorCode, string PNR, string universalRecord) => NotAvailable("void");

        public Task<ApiResponseHandler> GenerateModifyURprice(FlightItinerary clsFLI, object priceResponseobj, object URAirResrvObj) => NotAvailable("PNR price update");

        #endregion
    }
}
