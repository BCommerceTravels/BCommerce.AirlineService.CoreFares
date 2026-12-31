using System.Text.Json;
using BCommerce.AirlineService.CoreFares.Models;
using BCommerce.AirlineService.CoreFares.Providers;
using BCommerce.Shared;

namespace BCommerce.AirlineService.CoreFares.Mapping
{
    /// <summary>
    /// Turns a Validate answer into the repriced <see cref="SearchResult"/>. The confirmed option is mapped by the search
    /// mapper (RAW supplier amounts; the reprice handler prices them and flags a price change by comparing totals), then
    /// the cached result's identity is carried over and Validate's booking facts are attached.
    /// </summary>
    internal static class CoreFaresRepriceMapper
    {
        public static SearchResult? Map(CoreFaresValidateResult validated, SearchResult cached, CoreFaresJourneyKey key,
            CoreFaresMappingContext context, out string reason)
        {
            if (!key.IsEchoedBy(validated.SearchIdentifier, validated.FlightOptionId))
            {
                reason = $"validate answered option {validated.SearchIdentifier}/{validated.FlightOptionId}, not {key.SearchIdentifier}/{key.FlightOptionId}";
                return null;
            }

            var option = validated.ToOption(key.SearchIdentifier, key.FlightOptionId);
            var outcome = CoreFaresSearchResultMapper.Map(new[] { option }, context);
            var repriced = outcome.Results.SingleOrDefault();
            if (repriced == null)
            {
                reason = outcome.Skipped.FirstOrDefault() ?? "the confirmed fare could not be mapped";
                return null;
            }

            repriced.FlightGuId = cached.FlightGuId;
            repriced.JourneySellKey = key.Format();
            repriced.SessionId = cached.SessionId;
            repriced.ResultId = cached.ResultId;
            repriced.JSessionId = cached.JSessionId;
            repriced.UniqueNumber = cached.UniqueNumber;
            // A fare family (FareOffers tier) keeps its brand name; Validate does not resend brandedFare.
            repriced.FareType = cached.FareType ?? repriced.FareType;
            KeepBrandOnSegments(repriced.Flights, cached.Flights);
            repriced.IsBrandedFare = cached.IsBrandedFare;
            var facts = CoreFaresValidationFacts.From(validated, repriced.JourneySellKey);
            // Extras offered → the pax page lists them (GetBaggageDetails reads them back from these facts).
            bool hasExtras = facts.Ancillaries.Count > 0;
            repriced.IsBaggageIncluded = hasExtras;
            repriced.IsRequiredAncillary = hasExtras;
            // isPreBook → the UI calls BookSSR (PreBook) before the booking.
            repriced.IsPreBookRequired = facts.IsPreBook;
            repriced.IsHoldAllowed = CanBeHeld(facts.IsLcc, hasExtras);
            repriced.TransactionIdentifier = JsonSerializer.Serialize(facts, CoreFaresApiClient.JsonOptions);
            reason = string.Empty;
            return repriced;
        }

        /// <summary>
        /// Whether the payment page may offer Hold (the reprice handler prefers this over the BCOMSupplier table). An LCC
        /// fare is ticketed by Book itself, so it is Pay Now only (design doc §7i); an unknown <c>isLCC</c> is refused at
        /// booking, so it is not offered either. A fare with extras is not offered Hold, as the screen did before.
        /// </summary>
        internal static bool CanBeHeld(bool? isLcc, bool hasExtras) => isLcc == false && !hasExtras;

        /// <summary>
        /// A fare family's brand name (<c>SegmentFareType</c>) and included features (<c>UapiSegmentRefKey</c>; <c>MarketingAgent</c>
        /// on a tier cached before 2026-12-24) stay on the
        /// segment at the same group / segment position: Validate rebuilds the segments without them.
        /// </summary>
        private static void KeepBrandOnSegments(FlightInfo[][]? repriced, FlightInfo[][]? cached)
        {
            if (repriced == null || cached == null)
            {
                return;
            }

            for (int group = 0; group < Math.Min(repriced.Length, cached.Length); group++)
            {
                var cachedGroup = cached[group] ?? Array.Empty<FlightInfo>();
                var repricedGroup = repriced[group] ?? Array.Empty<FlightInfo>();
                for (int segment = 0; segment < Math.Min(repricedGroup.Length, cachedGroup.Length); segment++)
                {
                    KeepBrand(repricedGroup[segment], cachedGroup[segment]);
                }
            }
        }

        private static void KeepBrand(FlightInfo? repriced, FlightInfo? cached)
        {
            if (repriced == null || cached == null)
            {
                return;
            }

            repriced.SegmentFareType = string.IsNullOrWhiteSpace(cached.SegmentFareType) ? repriced.SegmentFareType : cached.SegmentFareType;
            repriced.MarketingAgent = string.IsNullOrWhiteSpace(cached.MarketingAgent) ? repriced.MarketingAgent : cached.MarketingAgent;
            repriced.UapiSegmentRefKey = string.IsNullOrWhiteSpace(cached.UapiSegmentRefKey) ? repriced.UapiSegmentRefKey : cached.UapiSegmentRefKey;
            repriced.Inclusions = string.IsNullOrWhiteSpace(cached.Inclusions) ? repriced.Inclusions : cached.Inclusions;
        }
    }
}
