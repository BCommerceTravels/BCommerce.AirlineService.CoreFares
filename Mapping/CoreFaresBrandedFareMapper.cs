using System.Globalization;
using System.Text.Json;
using BCommerce.AirlineService.CoreFares.Common;
using BCommerce.AirlineService.CoreFares.Models;
using BCommerce.AirlineService.CoreFares.Providers;
using BCommerce.Shared;
using BCommerce.Shared.Models;
using FareRule = BCommerce.Shared.FareRule;

namespace BCommerce.AirlineService.CoreFares.Mapping
{
    /// <summary>The fare families to offer, and the ones left out and why (logged by the provider).</summary>
    internal sealed record CoreFaresBrandedFareOutcome(List<SearchResult> Tiers, List<string> Skipped);

    /// <summary>
    /// Turns a Branded Fare answer into FareOffers tiers: one <see cref="SearchResult"/> per fare family, on the searched
    /// option's flights (Branded Fare sends no segments) with the family's class, baggage and fare. RAW supplier amounts, as
    /// at search: the FareOffers handler prices them. The family that is the searched fare itself is left out (already shown).
    /// </summary>
    internal static class CoreFaresBrandedFareMapper
    {
        private const decimal Tolerance = 0.01m;
        private const string UnnamedBrand = "Brand {0}";
        private const string FeaturesHeading = " includes:";
        private const string FeatureBullet = "• ";

        /// <summary>The web shows only the text after a <c>|</c> in <c>SegmentFareType</c>, so a brand name never carries one.</summary>
        private const string UiFareTypeSeparator = "|";
        private const string UiSafeSeparator = "/";

        /// <returns>The tiers, or <c>null</c> when the answer is for another option.</returns>
        public static CoreFaresBrandedFareOutcome? Map(CoreFaresBrandedFareResult answer, SearchResult searched, CoreFaresJourneyKey key, out string reason)
        {
            if (!key.IsEchoedBy(answer.SearchIdentifier, answer.FlightOptionId))
            {
                reason = $"branded fare answered option {answer.SearchIdentifier}/{answer.FlightOptionId}, not {key.SearchIdentifier}/{key.FlightOptionId}";
                return null;
            }

            var tiers = new List<SearchResult>();
            var skipped = new List<string>();
            foreach (var family in answer.FareFamilies?.Where(f => f != null) ?? Enumerable.Empty<CoreFaresFareFamily>())
            {
                var tier = MapFamily(family, searched, key, out string why);
                if (tier == null)
                {
                    skipped.Add($"{family.BrandId?.ToString(CultureInfo.InvariantCulture) ?? "no brandid"}: {why}");
                }
                else if (IsSearchedFare(tier, searched))
                {
                    skipped.Add($"{family.BrandId}: the searched fare itself (already shown)");
                }
                else
                {
                    tiers.Add(tier);
                }
            }

            reason = string.Empty;
            return new CoreFaresBrandedFareOutcome(tiers, skipped);
        }

        private static SearchResult? MapFamily(CoreFaresFareFamily family, SearchResult searched, CoreFaresJourneyKey key, out string reason)
        {
            if (family.BrandId is not { } brandId)
            {
                reason = "no brandid";
                return null;
            }

            var fare = family.Fares?.FirstOrDefault(f => f != null);
            string? supplierCurrency = string.IsNullOrWhiteSpace(fare?.BranchCurrency) ? searched.Price?.SupplierCurrency : fare!.BranchCurrency;
            if (fare == null || string.IsNullOrWhiteSpace(supplierCurrency))
            {
                reason = "no fare or no supplier currency";
                return null;
            }

            var breakdown = CoreFaresSearchResultMapper.BuildFareBreakdown(fare, searched.Request);
            decimal baseFare = breakdown.Sum(f => (decimal)f.SupBaseFare);
            decimal totalFare = breakdown.Sum(f => (decimal)f.SupplierFare);
            if (breakdown.Count == 0 || totalFare <= 0)
            {
                reason = "no priced passenger row";
                return null;
            }

            if (fare.TotalBaseFare is { } sentBase && Math.Abs(sentBase - baseFare) > Tolerance)
            {
                reason = $"base rows ({baseFare.ToString(CultureInfo.InvariantCulture)}) do not add up to totalBaseFare ({sentBase.ToString(CultureInfo.InvariantCulture)})";
                return null;
            }

            reason = string.Empty;
            decimal tax = totalFare - baseFare;
            string brandName = BrandName(family, brandId);
            return new SearchResult
            {
                Request = searched.Request,
                FlightGuId = Guid.NewGuid().ToString(),
                ResultBookingSource = BookingSource.CoreFares,
                SourceName = BookingSource.CoreFares.ToString(),
                JourneySellKey = (key with { BrandId = brandId }).Format(),
                SolutionKey = searched.SolutionKey,
                SolutionId = searched.SolutionId,
                Flights = FamilyFlights(searched.Flights, family, brandName),
                Airline = searched.Airline,
                ValidatingAirline = searched.ValidatingAirline,
                IsLCC = searched.IsLCC,
                NonRefundable = true,
                EticketEligible = searched.EticketEligible,
                FareType = brandName,
                FareRules = new List<FareRule>(),
                FareBreakdown = breakdown.ToArray(),
                BaseFare = (double)baseFare,
                Tax = (double)tax,
                TotalFare = (double)totalFare,
                Currency = searched.Currency,
                // A fare family never opens further families.
                IsBrandedFare = false,
                Price = new PriceAccounts
                {
                    AccPriceType = PriceType.PublishedFare,
                    // RAW supplier-currency amounts; the central pricer sets the real rate and converts.
                    RateOfExchange = 1m,
                    Currency = searched.Currency,
                    SupplierCurrency = supplierCurrency,
                    SupplierPrice = totalFare,
                    BaseFare = baseFare,
                    Tax = tax,
                    PublishedFare = baseFare,
                    SupBaseFare = baseFare,
                    SupBaseTax = tax,
                    TaxBreakups = new List<TaxBreakup>()
                }
            };
        }

        /// <summary>
        /// The searched flights (a copy) with, on every segment, the family's booking / cabin class, its adult baggage, its
        /// brand name (<c>SegmentFareType</c>: the fare type the web shows) and its included features in <c>UapiSegmentRefKey</c>
        /// (the web's fare-details popup); <c>MarketingAgent</c> stays empty (owner 2026-12-24).
        /// </summary>
        private static FlightInfo[][] FamilyFlights(FlightInfo[][]? searched, CoreFaresFareFamily family, string brandName)
        {
            var flights = JsonSerializer.Deserialize<FlightInfo[][]>(JsonSerializer.Serialize(searched ?? Array.Empty<FlightInfo[]>()))
                ?? Array.Empty<FlightInfo[]>();
            string segmentFareType = brandName.Replace(UiFareTypeSeparator, UiSafeSeparator);
            string? features = FeaturesText(family, brandName);
            foreach (var group in flights.Where(g => g is { Length: > 0 }))
            {
                string journeyPair = AirportCode(group[0].Origin) + AirportCode(group[^1].Destination);
                foreach (var segment in group)
                {
                    segment.SegmentFareType = segmentFareType;
                    segment.MarketingAgent = null;
                    segment.UapiSegmentRefKey = features;
                    segment.BookingClass = CoreFaresSearchResultMapper.Trimmed(family.BookingClass) ?? segment.BookingClass;
                    segment.CabinClass = CoreFaresSearchResultMapper.Trimmed(family.CabinClass) ?? segment.CabinClass;
                    var allowance = CoreFaresSearchResultMapper.FindAdultBaggage(family.Baggage,
                        AirportCode(segment.Origin) + AirportCode(segment.Destination), journeyPair);
                    if (allowance != null)
                    {
                        segment.DefaultBaggage = CoreFaresSearchResultMapper.Trimmed(allowance.BaggageInfo);
                        segment.BaggageWeight = segment.DefaultBaggage;
                        segment.CarryOnBaggage = CoreFaresSearchResultMapper.CabinBaggage(allowance);
                    }

                    segment.Inclusions = CoreFaresInclusions.Build(segmentFareType, segment.DefaultBaggage, segment.CarryOnBaggage, family); // display only
                }
            }

            return flights;
        }

        /// <summary>Same supplier total and the same booking class as the searched option: the fare the search already shows.</summary>
        /// <remarks>Compared on the fare rows' supplier stamps (<c>SupBaseFare</c> + <c>SupBaseTax</c>), which search pricing never rewrites.</remarks>
        private static bool IsSearchedFare(SearchResult tier, SearchResult searched)
        {
            decimal? searchedTotal = SupplierTotal(searched);
            return searchedTotal != null
                && Math.Abs(SupplierTotal(tier)!.Value - searchedTotal.Value) <= Tolerance
                && string.Equals(FirstClass(tier), FirstClass(searched), StringComparison.OrdinalIgnoreCase);
        }

        private static decimal? SupplierTotal(SearchResult result) => result.FareBreakdown is { Length: > 0 } rows
            ? rows.Where(r => r != null).Sum(r => (decimal)r.SupBaseFare + (decimal)r.SupBaseTax)
            : null;

        private static string FirstClass(SearchResult result) =>
            result.Flights?.SelectMany(g => g ?? Array.Empty<FlightInfo>()).FirstOrDefault()?.BookingClass?.Trim() ?? string.Empty;

        private static string BrandName(CoreFaresFareFamily family, long brandId) =>
            CoreFaresSearchResultMapper.Trimmed(family.Features?.FirstOrDefault(f => !string.IsNullOrWhiteSpace(f?.BrandName))?.BrandName)
            ?? string.Format(CultureInfo.InvariantCulture, UnnamedBrand, brandId);

        /// <summary>
        /// "&lt;brand&gt; includes:" and one "• &lt;commercialName&gt;" line per distinct feature of every <c>brandFeature</c> entry
        /// (the Amadeus format the web already shows); <c>null</c> when the family lists none.
        /// </summary>
        internal static string? FeaturesText(CoreFaresFareFamily family, string brandName)
        {
            var names = (family.Features ?? Enumerable.Empty<CoreFaresBrandFeature?>())
                .SelectMany(f => f?.Descriptions ?? Enumerable.Empty<CoreFaresBrandFeatureDesc?>())
                .Select(d => CoreFaresSearchResultMapper.Trimmed(d?.CommercialName))
                .OfType<string>()
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (names.Count == 0)
            {
                return null;
            }

            var text = new System.Text.StringBuilder().Append(brandName).Append(FeaturesHeading).Append("\n\n");
            foreach (var name in names)
            {
                text.Append(FeatureBullet).Append(name).Append('\n');
            }

            return text.ToString();
        }

        private static string AirportCode(Airport? airport) => (airport?.AirportCode ?? string.Empty).Trim().ToUpperInvariant();
    }
}
