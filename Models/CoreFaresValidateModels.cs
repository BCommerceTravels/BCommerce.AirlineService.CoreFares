using System.Text.Json.Serialization;

namespace BCommerce.AirlineService.CoreFares.Models
{
    /// <summary>
    /// <c>result</c> of the Validate response: the confirmed option (same fields as a search option) plus the facts the
    /// booking steps depend on.
    /// </summary>
    internal sealed class CoreFaresValidateResult
    {
        [JsonPropertyName("isPriceChange")]
        public bool IsPriceChange { get; init; }

        /// <summary>True: book with PreBook then ConfirmBook; false: book with Book.</summary>
        [JsonPropertyName("isPreBook")]
        public bool IsPreBook { get; init; }

        /// <summary>PerSegment, PerItinerary or PerBooking.</summary>
        [JsonPropertyName("ancillaryType")]
        public string? AncillaryType { get; init; }

        [JsonPropertyName("passportRequiredAtTicketing")]
        public bool PassportRequiredAtTicketing { get; init; }

        /// <summary>Passport, Nationality, PassportWithIssueDate, PassportAtTicketing, None.</summary>
        [JsonPropertyName("bookingRequirement")]
        public List<string>? BookingRequirement { get; init; }

        [JsonPropertyName("brandName")]
        public string? BrandName { get; init; }

        [JsonPropertyName("searchIdentifier")]
        public string? SearchIdentifier { get; init; }

        [JsonPropertyName("flightOptionId")]
        public long FlightOptionId { get; init; }

        [JsonPropertyName("validatingCarrier")]
        public string? ValidatingCarrier { get; init; }

        [JsonPropertyName("totalFare")]
        public decimal TotalFare { get; init; }

        [JsonPropertyName("isLCC")]
        public bool? IsLcc { get; init; }

        [JsonPropertyName("isNDC")]
        public bool? IsNdc { get; init; }

        [JsonPropertyName("airFlightSegments")]
        public List<CoreFaresSegment>? Segments { get; init; }

        [JsonPropertyName("airCalculatedFlightFares")]
        public List<CoreFaresCalculatedFare>? Fares { get; init; }

        /// <summary>The doc spells it both airBaggageDetails and airbaggageDetails; names are read case-insensitively.</summary>
        [JsonPropertyName("airBaggageDetails")]
        public List<CoreFaresBaggage>? Baggage { get; init; }

        /// <summary>The paid extras this fare can carry (CoreFares spells it <c>ancilliaries</c>).</summary>
        [JsonPropertyName("ancilliaries")]
        public List<CoreFaresAncillary>? Ancillaries { get; init; }

        /// <summary>
        /// The confirmed option in the search shape, so it is mapped by the same code as search. An omitted echo of the
        /// handles is filled from the ones that were sent.
        /// </summary>
        public CoreFaresFlightOption ToOption(string sentSearchIdentifier, long sentFlightOptionId) => new()
        {
            SearchIdentifier = string.IsNullOrWhiteSpace(SearchIdentifier) ? sentSearchIdentifier : SearchIdentifier,
            FlightOptionId = FlightOptionId == 0 ? sentFlightOptionId : FlightOptionId,
            ValidatingCarrier = ValidatingCarrier,
            TotalFare = TotalFare,
            IsLcc = IsLcc,
            IsNdc = IsNdc,
            Segments = Segments,
            Fares = Fares,
            Baggage = Baggage
        };
    }

    /// <summary>
    /// Validate facts kept on the repriced result (<c>SearchResult.TransactionIdentifier</c>) for the booking steps.
    /// Holds no credential.
    /// </summary>
    internal sealed class CoreFaresValidationFacts
    {
        [JsonPropertyName("isPreBook")]
        public bool IsPreBook { get; init; }

        [JsonPropertyName("bookingRequirement")]
        public List<string> BookingRequirement { get; init; } = new();

        [JsonPropertyName("passportRequiredAtTicketing")]
        public bool PassportRequiredAtTicketing { get; init; }

        [JsonPropertyName("ancillaryType")]
        public string? AncillaryType { get; init; }

        [JsonPropertyName("brandName")]
        public string? BrandName { get; init; }

        [JsonPropertyName("isNDC")]
        public bool IsNdc { get; init; }

        [JsonPropertyName("isPriceChange")]
        public bool SupplierReportedPriceChange { get; init; }

        /// <summary>The CoreFares handles (<c>CoreFares|searchIdentifier|flightOptionId|correlationId</c>): Booking gets only the itinerary.</summary>
        [JsonPropertyName("journeyKey")]
        public string? JourneyKey { get; init; }

        /// <summary>
        /// CoreFares tickets an LCC booking by itself. Null when Validate did not say: a hold then fails closed (treated as LCC).
        /// </summary>
        [JsonPropertyName("isLCC")]
        public bool? IsLcc { get; init; }

        /// <summary>The total Validate confirmed, in the supplier currency: PreBook's updatedTotalFare is compared with it.</summary>
        [JsonPropertyName("totalFare")]
        public decimal TotalFare { get; init; }

        /// <summary>
        /// The paid extras Validate offered (supplier currency). GetBaggageDetails lists them and the booking sends the chosen
        /// ones back from here, never with a client amount.
        /// </summary>
        [JsonPropertyName("ancillaries")]
        public List<CoreFaresAncillary> Ancillaries { get; init; } = new();

        /// <summary>Reads the facts reprice stored in <c>SearchResult.TransactionIdentifier</c>; null when absent or not facts.</summary>
        public static CoreFaresValidationFacts? TryRead(string? stored)
        {
            if (string.IsNullOrWhiteSpace(stored))
            {
                return null;
            }

            try
            {
                return System.Text.Json.JsonSerializer.Deserialize<CoreFaresValidationFacts>(stored, Providers.CoreFaresApiClient.JsonOptions);
            }
            catch (System.Text.Json.JsonException)
            {
                return null; // not facts written by reprice: the caller refuses the booking ("price the flight again")
            }
        }

        /// <summary>
        /// The stored facts with another <c>totalFare</c> (a PreBook price change spread over the fare, doc §7j), every other fact as
        /// stored, so the next PreBook is compared with the new total.
        /// </summary>
        public static string WithTotalFare(string stored, decimal totalFare)
        {
            var facts = System.Text.Json.Nodes.JsonNode.Parse(stored)!.AsObject();
            facts["totalFare"] = totalFare;
            return facts.ToJsonString(Providers.CoreFaresApiClient.JsonOptions);
        }

        public static CoreFaresValidationFacts From(CoreFaresValidateResult result, string journeyKey) => new()
        {
            JourneyKey = journeyKey,
            IsLcc = result.IsLcc,
            TotalFare = result.TotalFare,
            IsPreBook = result.IsPreBook,
            BookingRequirement = result.BookingRequirement?.Where(r => !string.IsNullOrWhiteSpace(r)).ToList() ?? new List<string>(),
            PassportRequiredAtTicketing = result.PassportRequiredAtTicketing,
            AncillaryType = result.AncillaryType,
            BrandName = result.BrandName,
            IsNdc = result.IsNdc == true,
            SupplierReportedPriceChange = result.IsPriceChange,
            Ancillaries = result.Ancillaries?.Where(a => !string.IsNullOrWhiteSpace(a?.ProductCode)).ToList() ?? new List<CoreFaresAncillary>()
        };
    }
}
