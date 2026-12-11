using System.Net;
using System.Text.Json;
using BCommerce.AirlineService.CoreFares.Mapping;
using BCommerce.AirlineService.CoreFares.Models;
using BCommerce.Shared;
using BCommerce.Shared.Infra.Handler;
using Xunit;

namespace BCommerce.AirlineService.CoreFares.Tests
{
    /// <summary>One fare per flight at search, and the fare families through FareOffers → Branded Fare (design doc §7e).</summary>
    public class BrandedFareTests
    {
        private const string SearchId = "cb4ae8ad-a2e1-4f62-80f5-cd7f951023a4";
        private const long OptionId = 3536;
        private const string Correlation = "corr-1";

        private readonly FakeHttpHandler _handler = new();

        private static CoreFaresFlightOption Option(long optionId = OptionId, decimal adultBase = 2566.86m, bool? branded = true, string flight = "6E2487") => new()
        {
            SearchIdentifier = SearchId,
            FlightOptionId = optionId,
            ValidatingCarrier = "6E",
            IsLcc = false,
            BrandedFare = branded,
            TotalFare = adultBase + 465.77m + 18.00m,
            Segments = new List<CoreFaresSegment> { TestData.Seg("DEL", "BLR", flight) },
            Fares = new List<CoreFaresCalculatedFare>
            {
                new() { SingleAdtBaseFare = adultBase, SingleAdtTax = 465.77m, SingleAdtGst = 18.00m, AdtCount = 1, BranchCurrency = "INR" }
            },
            Baggage = new List<CoreFaresBaggage> { new() { PaxType = "ADT", CityPair = "DELBLR", BaggageInfo = "15 KGs", CabinBaggageInfo = "7 KGs" } }
        };

        private static CoreFaresMappingOutcome Search(params CoreFaresFlightOption[] options) =>
            CoreFaresSearchResultMapper.Map(options, new CoreFaresMappingContext(TestData.OneWay(), Correlation, "BHD", "USD", TestData.Airport));

        /// <summary>The cached search row FareOffers is asked about.</summary>
        private static SearchResult Searched(bool branded = true) => Search(Option(branded: branded)).Results.Single();

        private static string Family(long? brandId, string? brandName, decimal adultBase, string bookingClass = "R", decimal? totalBase = null, string baggage = "") =>
            "{" + (brandId == null ? "" : "\"brandid\":" + brandId + ",") + "\"cabinClass\":\"Economy\",\"bookingClass\":\"" + bookingClass + "\"," +
            "\"baggageDetails\":[" + baggage + "]," +
            "\"airCalculatedFlightFare\":[{\"singleAdtBaseFare\":" + Num(adultBase) + ",\"singleAdtTax\":465.77,\"adtCount\":1,\"singleAdtGST\":18.00," +
            "\"totalBaseFare\":" + Num(totalBase ?? adultBase) + ",\"totalTax\":465.77,\"branchCurrency\":\"INR\"}]," +
            "\"brandFeature\":[" + (brandName == null ? "" : "{\"brandName\":\"" + brandName + "\",\"brandFeatureDesc\":[]}") + "]}";

        private static string Num(decimal value) => value.ToString(System.Globalization.CultureInfo.InvariantCulture);

        private static string BrandedAnswer(long optionId = OptionId, params string[] families) =>
            "{\"statusCode\":200,\"message\":\"POST Request successful.\",\"result\":[{\"searchIdentifier\":\"" + SearchId + "\",\"flightOptionId\":" + optionId +
            ",\"fareFamilies\":[" + string.Join(",", families) + "]}]}";

        /// <summary>The searched fare itself, a named family with its own class and baggage, and an unnamed family.</summary>
        private static string[] StagingLikeFamilies() => new[]
        {
            Family(298298, "Publish", 2566.86m),
            Family(299299, "ECONOMY VALUE", 3000m, bookingClass: "S",
                baggage: "{\"paxType\":\"ADT\",\"origin\":\"DEL\",\"destination\":\"BLR\",\"cityPair\":\"\",\"baggageInfo\":\"25 KG\",\"cabinBaggageInfo\":\"SB\"}"),
            Family(300300, null, 3200m, bookingClass: "")
        };

        private static List<SearchResult> Tiers(ApiResponseHandler answer) =>
            Assert.IsType<List<SearchResult>>(Assert.IsType<ApiOkResponse>(answer).Result);

        // ---- search: one fare per flight, branded flag ----

        [Fact]
        public void Search_keeps_only_the_cheapest_option_of_the_same_flights()
        {
            var outcome = Search(Option(optionId: 1, adultBase: 3000m), Option(optionId: 2), Option(optionId: 3, adultBase: 2600m));

            var kept = Assert.Single(outcome.Results);
            Assert.Equal("2", kept.SolutionId);
            Assert.Equal(2, outcome.Skipped.Count(s => s.Contains("same flights", StringComparison.Ordinal)));
        }

        [Fact]
        public void Search_keeps_the_first_of_two_equal_fares_and_every_different_flight()
        {
            var outcome = Search(Option(optionId: 1), Option(optionId: 2), Option(optionId: 3, flight: "6E5000"));

            Assert.Equal(new[] { "1", "3" }, outcome.Results.Select(r => r.SolutionId));
        }

        [Theory]
        [InlineData(true, true)]
        [InlineData(false, false)]
        [InlineData(null, false)]
        public void Search_marks_a_fare_with_branded_families(bool? brandedFare, bool expected) =>
            Assert.Equal(expected, Search(Option(branded: brandedFare)).Results.Single().IsBrandedFare);

        // ---- FareOffers: when Branded Fare is called ----

        [Fact]
        public async Task A_fare_without_branded_families_gets_an_empty_answer_and_Branded_Fare_is_never_called()
        {
            var tiers = Tiers(await ConfiguredProvider.Over(_handler).GetFareOptions(Searched(branded: false)));

            Assert.Empty(tiers);
            Assert.Empty(_handler.Requests);
        }

        [Fact]
        public async Task A_result_without_CoreFares_handles_is_refused_without_a_call()
        {
            var searched = Searched();
            searched.JourneySellKey = "not-a-key";

            var answer = Assert.IsType<ApiErrorResponse>(await ConfiguredProvider.Over(_handler).GetFareOptions(searched));

            Assert.Equal(Providers.CoreFaresProvider.FareOptionsSearchAgainMessage, answer.Error);
            Assert.Empty(_handler.Requests);
        }

        [Fact]
        public async Task Branded_Fare_is_asked_for_the_searched_option_only_under_the_search_correlation_id()
        {
            _handler.Enqueue(HttpStatusCode.OK, ConfiguredProvider.LoginOk).Enqueue(HttpStatusCode.OK, BrandedAnswer(families: StagingLikeFamilies()));

            Tiers(await ConfiguredProvider.Over(_handler).GetFareOptions(Searched()));

            var call = _handler.Requests[1];
            Assert.EndsWith("/Air/BrandedFare", call.Uri);
            Assert.Equal("Bearer jwt-1", call.Authorization);
            Assert.Equal(Correlation, call.Correlation);
            using var body = JsonDocument.Parse(call.Body!);
            Assert.Equal(SearchId, body.RootElement.GetProperty("searchIdentifier").GetString());
            Assert.Equal(OptionId, body.RootElement.GetProperty("flightOptionId").GetInt64());
            Assert.False(body.RootElement.TryGetProperty("brandId", out _));
        }

        // ---- FareOffers: the tiers ----

        [Fact]
        public async Task Each_family_but_the_searched_fare_becomes_a_tier_on_the_same_flights()
        {
            _handler.Enqueue(HttpStatusCode.OK, ConfiguredProvider.LoginOk).Enqueue(HttpStatusCode.OK, BrandedAnswer(families: StagingLikeFamilies()));
            var searched = Searched();

            var tiers = Tiers(await ConfiguredProvider.Over(_handler).GetFareOptions(searched));

            Assert.Equal(new[] { "ECONOMY VALUE", "Brand 300300" }, tiers.Select(t => t.FareType));
            var value = tiers[0];
            Assert.NotEqual(searched.FlightGuId, value.FlightGuId);
            Assert.Equal(new CoreFaresJourneyKey(SearchId, OptionId, Correlation, 299299).Format(), value.JourneySellKey);
            Assert.Equal(BookingSource.CoreFares, value.ResultBookingSource);
            Assert.False(value.IsBrandedFare);
            Assert.Equal(3483.77, value.TotalFare, 2);
            Assert.Equal(3483.77m, value.Price.SupplierPrice);
            Assert.Equal("INR", value.Price.SupplierCurrency);
            Assert.Equal(1m, value.Price.RateOfExchange);
            Assert.Same(searched.Request, value.Request);

            var segment = value.Flights[0][0];
            Assert.Equal(("6E", "2487", "S", "Economy"), (segment.Airline, segment.FlightNumber, segment.BookingClass, segment.CabinClass));
            Assert.Equal(("25 KG", "SB"), (segment.DefaultBaggage, segment.CarryOnBaggage));
            Assert.Equal(("R", "15 KGs"), (searched.Flights[0][0].BookingClass, searched.Flights[0][0].DefaultBaggage)); // the search row is untouched
        }

        [Fact]
        public async Task A_family_without_its_own_class_or_baggage_keeps_the_searched_ones()
        {
            _handler.Enqueue(HttpStatusCode.OK, ConfiguredProvider.LoginOk).Enqueue(HttpStatusCode.OK, BrandedAnswer(families: StagingLikeFamilies()));

            var unnamed = Tiers(await ConfiguredProvider.Over(_handler).GetFareOptions(Searched()))[1];

            Assert.Equal(("R", "15 KGs", "7 KGs"), (unnamed.Flights[0][0].BookingClass, unnamed.Flights[0][0].DefaultBaggage, unnamed.Flights[0][0].CarryOnBaggage));
        }

        [Fact]
        public void A_family_at_the_searched_price_in_another_class_is_offered()
        {
            var outcome = CoreFaresBrandedFareMapper.Map(Read(BrandedAnswer(families: Family(7, "Same price", 2566.86m, bookingClass: "Q"))),
                Searched(), new CoreFaresJourneyKey(SearchId, OptionId, Correlation), out _)!;

            Assert.Equal("Same price", Assert.Single(outcome.Tiers).FareType);
        }

        [Fact]
        public void Families_that_cannot_be_priced_exactly_are_left_out()
        {
            var outcome = CoreFaresBrandedFareMapper.Map(
                Read(BrandedAnswer(families: new[] { Family(null, "No id", 3000m), Family(8, "Rows disagree", 3000m, totalBase: 3100m), Family(9, "Fine", 3000m, bookingClass: "S") })),
                Searched(), new CoreFaresJourneyKey(SearchId, OptionId, Correlation), out _)!;

            Assert.Equal("Fine", Assert.Single(outcome.Tiers).FareType);
            Assert.Equal(2, outcome.Skipped.Count);
        }

        [Fact]
        public async Task An_answer_for_another_option_is_refused()
        {
            _handler.Enqueue(HttpStatusCode.OK, ConfiguredProvider.LoginOk).Enqueue(HttpStatusCode.OK, BrandedAnswer(optionId: 999, families: StagingLikeFamilies()));

            var answer = Assert.IsType<ApiErrorResponse>(await ConfiguredProvider.Over(_handler).GetFareOptions(Searched()));

            Assert.Equal(Providers.CoreFaresProvider.FareOptionsNotAvailableMessage, answer.Error);
        }

        [Fact]
        public async Task A_failed_Branded_Fare_call_is_answered_not_available()
        {
            _handler.Enqueue(HttpStatusCode.OK, ConfiguredProvider.LoginOk).Enqueue(HttpStatusCode.InternalServerError, "{\"message\":\"boom\"}");

            var answer = Assert.IsType<ApiErrorResponse>(await ConfiguredProvider.Over(_handler).GetFareOptions(Searched()));

            Assert.Equal(Providers.CoreFaresProvider.FareOptionsNotAvailableMessage, answer.Error);
        }

        [Fact]
        public async Task Fare_rules_of_a_tier_are_asked_with_its_brand_id()
        {
            var tier = Searched();
            tier.JourneySellKey = new CoreFaresJourneyKey(SearchId, OptionId, Correlation, 299299).Format();
            _handler.Enqueue(HttpStatusCode.OK, ConfiguredProvider.LoginOk).Enqueue(HttpStatusCode.InternalServerError, "{}");

            await ConfiguredProvider.Over(_handler).GetFareRuleList(tier);

            Assert.Equal(299299, JsonDocument.Parse(_handler.Requests[1].Body!).RootElement.GetProperty("brandId").GetInt64());
        }

        // ---- journey key ----

        [Fact]
        public void A_brand_id_rides_on_the_key_as_a_fifth_part()
        {
            var key = new CoreFaresJourneyKey(SearchId, OptionId, Correlation, 299299);

            Assert.Equal($"CoreFares|{SearchId}|{OptionId}|{Correlation}|299299", key.Format());
            Assert.True(CoreFaresJourneyKey.TryParse(key.Format(), out var parsed));
            Assert.Equal(key, parsed);
            Assert.True(CoreFaresJourneyKey.TryParse($"CoreFares|{SearchId}|{OptionId}|{Correlation}", out var plain));
            Assert.Null(plain!.BrandId);
        }

        [Theory]
        [InlineData("CoreFares|s|1|c|not-a-number")]
        [InlineData("CoreFares|s|1|c|")]
        [InlineData("CoreFares|s|1|c|5|6")]
        public void A_malformed_brand_part_is_not_a_key(string value) =>
            Assert.False(CoreFaresJourneyKey.TryParse(value, out _));

        private static CoreFaresBrandedFareResult Read(string body) =>
            Providers.CoreFaresApiClient.ReadResultObject<CoreFaresBrandedFareResult>(body)!;
    }
}
