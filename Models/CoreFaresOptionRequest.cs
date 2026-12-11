using System.Text.Json.Serialization;

namespace BCommerce.AirlineService.CoreFares.Models
{
    /// <summary>
    /// Body of the calls that act on one search option: <c>POST /Air/Validate</c> and <c>POST /Air/FareRules</c>.
    /// </summary>
    internal sealed class CoreFaresOptionRequest
    {
        [JsonPropertyName("searchIdentifier")]
        public string? SearchIdentifier { get; init; }

        [JsonPropertyName("flightOptionId")]
        public long FlightOptionId { get; init; }

        /// <summary>The selected branded fare family (FareOffers tier); null for the searched fare (sent as null, as documented).</summary>
        [JsonPropertyName("brandId")]
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public long? BrandId { get; init; }
    }
}
