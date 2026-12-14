using System.Text.Json.Serialization;

namespace BCommerce.AirlineService.CoreFares.Models
{
    /// <summary>Body of <c>POST /Air/BrandedFare</c>: the searched option only (no brandId).</summary>
    internal sealed class CoreFaresBrandedFareRequest
    {
        [JsonPropertyName("searchIdentifier")]
        public string? SearchIdentifier { get; init; }

        [JsonPropertyName("flightOptionId")]
        public long FlightOptionId { get; init; }
    }

    /// <summary>The <c>result</c> of <c>POST /Air/BrandedFare</c>: the fare families of one searched option.</summary>
    internal sealed class CoreFaresBrandedFareResult
    {
        [JsonPropertyName("searchIdentifier")]
        public string? SearchIdentifier { get; init; }

        [JsonPropertyName("flightOptionId")]
        public long FlightOptionId { get; init; }

        [JsonPropertyName("fareFamilies")]
        public List<CoreFaresFareFamily>? FareFamilies { get; init; }
    }

    /// <summary>One branded fare family. <c>brandid</c> is sent back as Validate / Fare Rules / PreBook / Book <c>brandId</c>.</summary>
    internal sealed class CoreFaresFareFamily
    {
        [JsonPropertyName("brandid")]
        public long? BrandId { get; init; }

        [JsonPropertyName("cabinClass")]
        public string? CabinClass { get; init; }

        [JsonPropertyName("bookingClass")]
        public string? BookingClass { get; init; }

        [JsonPropertyName("baggageDetails")]
        public List<CoreFaresBaggage>? Baggage { get; init; }

        [JsonPropertyName("airCalculatedFlightFare")]
        public List<CoreFaresCalculatedFare>? Fares { get; init; }

        [JsonPropertyName("brandFeature")]
        public List<CoreFaresBrandFeature>? Features { get; init; }
    }

    internal sealed class CoreFaresBrandFeature
    {
        [JsonPropertyName("brandName")]
        public string? BrandName { get; init; }

        [JsonPropertyName("brandFeatureDesc")]
        public List<CoreFaresBrandFeatureDesc>? Descriptions { get; init; }
    }

    /// <summary>One feature included in a fare family (e.g. serviceGroup "SA", commercialName "PRE RESERVED SEAT ASSIGNMENT").</summary>
    internal sealed class CoreFaresBrandFeatureDesc
    {
        [JsonPropertyName("serviceGroup")]
        public string? ServiceGroup { get; init; }

        [JsonPropertyName("commercialName")]
        public string? CommercialName { get; init; }
    }
}
