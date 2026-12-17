using System.Text.Json.Serialization;

namespace BCommerce.AirlineService.CoreFares.Models
{
    /// <summary><c>result</c> of <c>POST /Air/FareRules</c>: the option's cancellation/change summary and its rule text.</summary>
    internal sealed class CoreFaresFareRulesResult
    {
        [JsonPropertyName("searchIdentifier")]
        public string? SearchIdentifier { get; init; }

        /// <summary>Echo of the option asked for; 0 when the answer omits it.</summary>
        [JsonPropertyName("flightOptionId")]
        public long FlightOptionId { get; init; }

        [JsonPropertyName("validatingCarrier")]
        public string? ValidatingCarrier { get; init; }

        [JsonPropertyName("origin")]
        public string? Origin { get; init; }

        [JsonPropertyName("destination")]
        public string? Destination { get; init; }

        [JsonPropertyName("miniRules")]
        public List<CoreFaresMiniRule>? MiniRules { get; init; }

        [JsonPropertyName("fareRules")]
        public List<CoreFaresRuleText>? FareRules { get; init; }
    }

    /// <summary>One cancellation (type Refund) or change (type Exchange) condition, before or after departure.</summary>
    internal sealed class CoreFaresMiniRule
    {
        [JsonPropertyName("changeAllowed")]
        public bool ChangeAllowed { get; init; }

        [JsonPropertyName("cancelAllowed")]
        public bool CancelAllowed { get; init; }

        [JsonPropertyName("cancellationCharge")]
        public decimal? CancellationCharge { get; init; }

        [JsonPropertyName("exchangeCharge")]
        public decimal? ExchangeCharge { get; init; }

        [JsonPropertyName("currency")]
        public string? Currency { get; init; }

        [JsonPropertyName("cancelRemarks")]
        public string? CancelRemarks { get; init; }

        [JsonPropertyName("changeRemarks")]
        public string? ChangeRemarks { get; init; }

        /// <summary>True when the cancellation is described further in the penalty rules (ATPCO category 16).</summary>
        [JsonPropertyName("cat16InfoCancel")]
        public bool Cat16InfoCancel { get; init; }

        /// <summary>True when the change is described further in the penalty rules (ATPCO category 16).</summary>
        [JsonPropertyName("cat16InfoChange")]
        public bool Cat16InfoChange { get; init; }

        /// <summary>The doc spells it <c>paxtype</c>; reading is case-insensitive.</summary>
        [JsonPropertyName("paxtype")]
        public string? PaxType { get; init; }

        /// <summary>Before or After (departure).</summary>
        [JsonPropertyName("applicability")]
        public string? Applicability { get; init; }

        /// <summary>Refund / Cancellation, or Exchange / Reissue (staging sends all four).</summary>
        [JsonPropertyName("type")]
        public string? Type { get; init; }
    }

    /// <summary>Free-text fare rule of one passenger type on one city pair.</summary>
    internal sealed class CoreFaresRuleText
    {
        [JsonPropertyName("paxType")]
        public string? PaxType { get; init; }

        [JsonPropertyName("airlineCode")]
        public string? AirlineCode { get; init; }

        /// <summary>e.g. <c>DXB-LHR</c>.</summary>
        [JsonPropertyName("cityPair")]
        public string? CityPair { get; init; }

        [JsonPropertyName("ruleDetails")]
        public string? RuleDetails { get; init; }

        /// <summary>The fare's type when CoreFares names it (staging: "Published"; mostly empty), shown in the title bar.</summary>
        [JsonPropertyName("fareType")]
        public string? FareType { get; init; }
    }
}
