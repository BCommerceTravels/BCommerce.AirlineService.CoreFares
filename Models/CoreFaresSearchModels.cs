using System.Text.Json.Serialization;

namespace BCommerce.AirlineService.CoreFares.Models
{
    /// <summary>Body of <c>POST /Air/Search</c> (one-way, round trip and multi-city share the endpoint).</summary>
    internal sealed class CoreFaresSearchRequest
    {
        [JsonPropertyName("departureDateTime")]
        public string? DepartureDateTime { get; init; }

        [JsonPropertyName("origin")]
        public string? Origin { get; init; }

        [JsonPropertyName("destination")]
        public string? Destination { get; init; }

        [JsonPropertyName("returnDateTime")]
        public string? ReturnDateTime { get; init; }

        [JsonPropertyName("adultCount")]
        public int AdultCount { get; init; }

        [JsonPropertyName("childCount")]
        public int ChildCount { get; init; }

        [JsonPropertyName("infantCount")]
        public int InfantCount { get; init; }

        [JsonPropertyName("cabinClass")]
        public string? CabinClass { get; init; }

        [JsonPropertyName("includeCarrier")]
        public string IncludeCarrier { get; init; } = string.Empty;

        [JsonPropertyName("excludeCarrier")]
        public string ExcludeCarrier { get; init; } = string.Empty;

        [JsonPropertyName("airTravelType")]
        public string? AirTravelType { get; init; }

        [JsonPropertyName("isMultiDestination")]
        public bool IsMultiDestination { get; init; }

        [JsonPropertyName("multiCitySegments")]
        public List<CoreFaresMultiCitySegment>? MultiCitySegments { get; init; }
    }

    internal sealed class CoreFaresMultiCitySegment
    {
        [JsonPropertyName("origin")]
        public string? Origin { get; init; }

        [JsonPropertyName("destination")]
        public string? Destination { get; init; }

        [JsonPropertyName("departureDate")]
        public string? DepartureDate { get; init; }
    }

    /// <summary>One priced flight option of the search response (<c>result[]</c>).</summary>
    internal sealed class CoreFaresFlightOption
    {
        [JsonPropertyName("searchIdentifier")]
        public string? SearchIdentifier { get; init; }

        [JsonPropertyName("flightOptionId")]
        public long FlightOptionId { get; init; }

        [JsonPropertyName("itineraryUniqueReference")]
        public string? ItineraryUniqueReference { get; init; }

        [JsonPropertyName("validatingCarrier")]
        public string? ValidatingCarrier { get; init; }

        [JsonPropertyName("adtCount")]
        public int AdtCount { get; init; }

        [JsonPropertyName("chdCount")]
        public int ChdCount { get; init; }

        [JsonPropertyName("infCount")]
        public int InfCount { get; init; }

        [JsonPropertyName("totalFare")]
        public decimal TotalFare { get; init; }

        [JsonPropertyName("origin")]
        public string? Origin { get; init; }

        [JsonPropertyName("destination")]
        public string? Destination { get; init; }

        [JsonPropertyName("isLCC")]
        public bool? IsLcc { get; init; }

        [JsonPropertyName("isNDC")]
        public bool? IsNdc { get; init; }

        [JsonPropertyName("brandedFare")]
        public bool? BrandedFare { get; init; }

        [JsonPropertyName("airFlightSegments")]
        public List<CoreFaresSegment>? Segments { get; init; }

        [JsonPropertyName("airCalculatedFlightFares")]
        public List<CoreFaresCalculatedFare>? Fares { get; init; }

        [JsonPropertyName("airBaggageDetails")]
        public List<CoreFaresBaggage>? Baggage { get; init; }
    }

    internal sealed class CoreFaresSegment
    {
        [JsonPropertyName("isReturn")]
        public bool IsReturn { get; init; }

        [JsonPropertyName("origin")]
        public string? Origin { get; init; }

        [JsonPropertyName("destination")]
        public string? Destination { get; init; }

        [JsonPropertyName("departureDateTime")]
        public DateTime? DepartureDateTime { get; init; }

        [JsonPropertyName("arrivalDateTime")]
        public DateTime? ArrivalDateTime { get; init; }

        /// <summary>Minutes, sent as a string (e.g. "175").</summary>
        [JsonPropertyName("journeyDuration")]
        public string? JourneyDuration { get; init; }

        [JsonPropertyName("flightNumber")]
        public string? FlightNumber { get; init; }

        [JsonPropertyName("operatingAirline")]
        public string? OperatingAirline { get; init; }

        [JsonPropertyName("marketingAirline")]
        public string? MarketingAirline { get; init; }

        [JsonPropertyName("equipmentType")]
        public string? EquipmentType { get; init; }

        [JsonPropertyName("bookingClass")]
        public string? BookingClass { get; init; }

        [JsonPropertyName("cabinClass")]
        public string? CabinClass { get; init; }

        [JsonPropertyName("departureTerminal")]
        public string? DepartureTerminal { get; init; }

        [JsonPropertyName("arrivalTerminal")]
        public string? ArrivalTerminal { get; init; }
    }

    /// <summary>Per-passenger-type fare of an option. GST is an absolute amount, part of <c>totalFare</c>.</summary>
    internal sealed class CoreFaresCalculatedFare
    {
        [JsonPropertyName("singleAdtBaseFare")]
        public decimal SingleAdtBaseFare { get; init; }

        [JsonPropertyName("singleAdtTax")]
        public decimal SingleAdtTax { get; init; }

        [JsonPropertyName("singleAdtGST")]
        public decimal SingleAdtGst { get; init; }

        [JsonPropertyName("adtCount")]
        public int AdtCount { get; init; }

        [JsonPropertyName("singleChdBaseFare")]
        public decimal SingleChdBaseFare { get; init; }

        [JsonPropertyName("singleChdTax")]
        public decimal SingleChdTax { get; init; }

        [JsonPropertyName("singleChdGST")]
        public decimal SingleChdGst { get; init; }

        [JsonPropertyName("chdCount")]
        public int ChdCount { get; init; }

        [JsonPropertyName("singleInfBaseFare")]
        public decimal SingleInfBaseFare { get; init; }

        [JsonPropertyName("singleInfTax")]
        public decimal SingleInfTax { get; init; }

        [JsonPropertyName("singleInfGST")]
        public decimal SingleInfGst { get; init; }

        [JsonPropertyName("infCount")]
        public int InfCount { get; init; }

        [JsonPropertyName("branchCurrency")]
        public string? BranchCurrency { get; init; }

        /// <summary>Sum of the base fares, when sent (Branded Fare): a cross-check of the per-type rows.</summary>
        [JsonPropertyName("totalBaseFare")]
        public decimal? TotalBaseFare { get; init; }
    }

    internal sealed class CoreFaresBaggage
    {
        [JsonPropertyName("paxType")]
        public string? PaxType { get; init; }

        [JsonPropertyName("cityPair")]
        public string? CityPair { get; init; }

        [JsonPropertyName("origin")]
        public string? Origin { get; init; }

        [JsonPropertyName("destination")]
        public string? Destination { get; init; }

        [JsonPropertyName("baggageInfo")]
        public string? BaggageInfo { get; init; }

        [JsonPropertyName("cabinBaggageInfo")]
        public string? CabinBaggageInfo { get; init; }
    }
}
