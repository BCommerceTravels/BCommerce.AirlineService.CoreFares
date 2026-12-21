namespace BCommerce.AirlineService.CoreFares.Common
{
    /// <summary>
    /// Fixed values of the CoreFares Xtream API and the supplier configuration keys this package reads.
    ///
    /// Supplier configuration for the "CoreFares" supplier row (filled into providerSessionData by the Airline API):
    ///   Endpoint EndType "BaseUrl" -> e.g. https://xtreamapi-staging.corefares.net
    ///   UserName / Password columns -> the CoreFares API login (never in code or config files)
    ///   Config AppKey "showresultcount" (optional) -> keep only the N cheapest results
    /// </summary>
    internal static class CoreFaresConstants
    {
        /// <summary>Deadline of every supplier call: 3 minutes (owner, 2026-12-13).</summary>
        internal static readonly TimeSpan SupplierCallTimeout = TimeSpan.FromSeconds(180);

        /// <summary>Name of the IHttpClientFactory client the Airline API registers for this supplier.</summary>
        internal const string HttpClientName = "CoreFares";

        /// <summary>Hard ceiling on the named client; each call also carries its own deadline, the same 3 minutes.</summary>
        internal static readonly TimeSpan HttpClientTimeout = SupplierCallTimeout;

        /// <summary>Deadline of the login call.</summary>
        internal static readonly TimeSpan AuthCallTimeout = SupplierCallTimeout;

        /// <summary>Deadline of the search call.</summary>
        internal static readonly TimeSpan SearchCallTimeout = SupplierCallTimeout;

        /// <summary>Deadline of the validate (reprice) call: one option, so well below search.</summary>
        internal static readonly TimeSpan ValidateCallTimeout = SupplierCallTimeout;

        /// <summary>Deadline of the fare-rules call.</summary>
        internal static readonly TimeSpan FareRulesCallTimeout = SupplierCallTimeout;

        /// <summary>Deadline of the branded-fare call (FareOffers): one option, while the user waits on More Fares.</summary>
        internal static readonly TimeSpan BrandedFareCallTimeout = SupplierCallTimeout;

        /// <summary>Deadline of Book and ConfirmBook. Never re-sent when it passes.</summary>
        internal static readonly TimeSpan BookCallTimeout = SupplierCallTimeout;

        /// <summary>Deadline of PreBook (no booking is confirmed by it).</summary>
        internal static readonly TimeSpan PreBookCallTimeout = SupplierCallTimeout;

        /// <summary>Deadline of one GetBooking poll.</summary>
        internal static readonly TimeSpan GetBookingCallTimeout = SupplierCallTimeout;

        /// <summary>Deadline of Cancel (release of a held booking). Never re-sent when it passes: GetBooking decides.</summary>
        internal static readonly TimeSpan CancelCallTimeout = SupplierCallTimeout;

        /// <summary>Deadline of TicketOrder. Never re-sent when it passes: GetBooking decides.</summary>
        internal static readonly TimeSpan TicketOrderCallTimeout = SupplierCallTimeout;

        /// <summary>
        /// How long the "TicketOrder sent" mark of a booking lives: far past the follow-up job (45 minutes) and any queue-ticket retry.
        /// </summary>
        internal static readonly TimeSpan TicketOrderMarkLifetime = TimeSpan.FromDays(7);

        /// <summary>Redis key prefix of the "TicketOrder sent" mark: <c>{prefix}:{bookingId}</c>.</summary>
        internal const string TicketOrderMarkKeyPrefix = "CoreFaresTicketOrder";

        /// <summary>PreBook's updated total may differ from Validate's by this much (rounding) without being a price change.</summary>
        internal const decimal PriceTolerance = 0.01m;

        /// <summary>
        /// How long BookSSR's PreBook token waits for the booking. Inside the 30 minutes the search's correlation id lives; the
        /// token's own validity is not documented (open with CoreFares).
        /// </summary>
        internal static readonly TimeSpan PreBookTokenLifetime = TimeSpan.FromMinutes(25);

        /// <summary>Redis key prefix of a waiting PreBook token: <c>{prefix}:{sessionId}:{searchIdentifier}:{flightOptionId}</c>.</summary>
        internal const string PreBookKeyPrefix = "CoreFaresPreBook";

        /// <summary>
        /// Redis key prefix of a PreBook price change waiting for the Airline API to apply it to the session fare (design doc §7j):
        /// <c>{prefix}:{sessionId}:{searchIdentifier}:{flightOptionId}</c>. Same lifetime as the token.
        /// </summary>
        internal const string PreBookPriceChangeKeyPrefix = "CoreFaresPreBookPriceChange";

        /// <summary>The smallest share of a PreBook price difference given to one passenger's base fare (two decimals).</summary>
        internal const decimal PriceSpreadUnit = 0.01m;

        /// <summary>A <c>segmentIndex</c> of -1: the extra is not tied to one segment (PerItinerary / PerBooking).</summary>
        internal const int WholeDirectionSegmentIndex = -1;

        /// <summary>Direction markers of an extra not tied to a segment: product code prefix, else product name prefix.</summary>
        internal const string OnwardCodePrefix = "OB_";
        internal const string ReturnCodePrefix = "IB_";
        internal const string OnwardNamePrefix = "OutBound";
        internal const string ReturnNamePrefix = "InBound";

        /// <summary><c>BaggageResponse.AncillaryType</c> of a bag chosen in the main baggage dropdown (2 = check-in extras).</summary>
        internal const long BaggageAncillaryType = 1;

        /// <summary>The JWT lives 30 minutes; it is reused for 28 so it never expires mid-call.</summary>
        internal static readonly TimeSpan TokenLifetime = TimeSpan.FromMinutes(30);
        internal static readonly TimeSpan TokenSafetyMargin = TimeSpan.FromMinutes(2);

        internal const string BaseUrlEndpointKey = "BaseUrl";
        internal const string ResultCountConfigKey = "showresultcount";

        internal const string AuthPath = "api/Auth/login";
        internal const string SearchPath = "Air/Search";
        internal const string ValidatePath = "Air/Validate";
        internal const string FareRulesPath = "Air/FareRules";
        internal const string BrandedFarePath = "Air/BrandedFare";
        internal const string BookPath = "Air/Book";
        internal const string PreBookPath = "Air/PreBook";
        internal const string ConfirmBookPath = "Air/ConfirmBook";
        internal const string GetBookingPath = "Air/GetBooking";
        internal const string CancelPath = "Air/Cancel";
        internal const string TicketOrderPath = "Air/TicketOrder";

        internal const string CorrelationHeader = "X-Correlation-ID";

        /// <summary>
        /// The auth header CoreFares reads: <c>Token: Bearer &lt;jwt&gt;</c> (staging 2026-12-09: <c>Authorization: Bearer</c> is
        /// refused with "The token field is required", and a token without the scheme with "Token validation failed").
        /// </summary>
        internal const string TokenHeader = "Token";
        internal const string TokenScheme = "Bearer";
        internal const string JsonMediaType = "application/json";

        internal const string TravelTypeOneWay = "OneWay";
        internal const string TravelTypeRoundTrip = "RoundTrip";
        internal const string TravelTypeMultiCity = "MultiCity";

        internal const string CabinEconomy = "Economy";
        internal const string CabinPremiumEconomy = "PremiumEconomy";
        internal const string CabinBusiness = "Business";
        internal const string CabinFirst = "First";

        internal const string PaxTypeAdult = "ADT";
        internal const string DirectOnlyMaxStops = "0";
        internal const string DefaultFareType = "PUB";

        /// <summary>Cabin baggage shown when CoreFares sends none: the platform's wording for "the airline decides".</summary>
        internal const string AirlinePolicyCabinBaggage = "As Per Airline Policy";

        /// <summary>CoreFares' <c>cabinBaggageInfo</c> code for a standard hand bag, and the text shown for it (owner 2026-12-17).</summary>
        internal const string StandardCabinBaggageCode = "SB";

        internal const string StandardCabinBaggage = "Standard Baggage";

        /// <summary>Prefix of <c>SearchResult.JourneySellKey</c> for results built by this package.</summary>
        internal const string JourneyKeyPrefix = "CoreFares";

        /// <summary>Supplier archive (MinIO) bucket shared by every airline supplier.</summary>
        internal const string LogBucket = "airlinelogs";
        internal const string SearchRequestLogName = "SearchRequest";
        internal const string SearchResponseLogName = "SearchResponse";
        internal const string AuthRequestLogName = "AuthRequest";
        internal const string AuthResponseLogName = "AuthResponse";
        internal const string ValidateRequestLogName = "ValidateRequest";
        internal const string ValidateResponseLogName = "ValidateResponse";
        internal const string FareRulesRequestLogName = "FareRulesRequest";
        internal const string FareRulesResponseLogName = "FareRulesResponse";
        internal const string BrandedFareRequestLogName = "BrandedFareRequest";
        internal const string BrandedFareResponseLogName = "BrandedFareResponse";
        internal const string BookRequestLogName = "BookRequest";
        internal const string BookResponseLogName = "BookResponse";
        internal const string PreBookRequestLogName = "PreBookRequest";
        internal const string PreBookResponseLogName = "PreBookResponse";
        internal const string ConfirmBookRequestLogName = "ConfirmBookRequest";
        internal const string ConfirmBookResponseLogName = "ConfirmBookResponse";
        internal const string GetBookingRequestLogName = "GetBookingRequest";
        internal const string GetBookingResponseLogName = "GetBookingResponse";
        internal const string CancelRequestLogName = "CancelRequest";
        internal const string CancelResponseLogName = "CancelResponse";
        internal const string TicketOrderRequestLogName = "TicketOrderRequest";
        internal const string TicketOrderResponseLogName = "TicketOrderResponse";
    }
}
