using System.Text.Json.Serialization;

namespace BCommerce.AirlineService.CoreFares.Models
{
    /// <summary>
    /// One paid extra (e.g. extra baggage) as CoreFares offers it in Validate's <c>ancilliaries[]</c> and expects it back in
    /// <c>flightPassengerList[].ancilliaries</c>. The price is in the supplier (account) currency.
    /// </summary>
    internal sealed class CoreFaresAncillary
    {
        /// <summary>The segment the item belongs to; -1 when it is not tied to one segment (PerItinerary / PerBooking).</summary>
        [JsonPropertyName("segmentIndex")]
        public int SegmentIndex { get; init; }

        /// <summary>The bookable code, e.g. <c>OB_BAGGAGE_20KG</c>.</summary>
        [JsonPropertyName("productCode")]
        public string? ProductCode { get; init; }

        /// <summary>e.g. <c>OutBoundBaggage</c>.</summary>
        [JsonPropertyName("productName")]
        public string? ProductName { get; init; }

        [JsonPropertyName("price")]
        public decimal Price { get; init; }
    }
}
