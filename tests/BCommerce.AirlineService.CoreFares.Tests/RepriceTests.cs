using System.Net;
using System.Text.Json;
using BCommerce.AirlineService.CoreFares.Mapping;
using BCommerce.AirlineService.CoreFares.Providers;
using BCommerce.Shared;
using BCommerce.Shared.Infra.Handler;
using Xunit;

namespace BCommerce.AirlineService.CoreFares.Tests
{
    public class RepriceTests
    {
        private const string LoginOk = ConfiguredProvider.LoginOk;
        private const string SearchId = "cb4ae8ad-a2e1-4f62-80f5-cd7f951023a4";
        private const long OptionId = 3536;
        private const string Correlation = "search-corr-7";

        private readonly FakeHttpHandler _handler = new();

        private CoreFaresProvider Provider() => ConfiguredProvider.Over(_handler);

        /// <summary>The cached search result the reprice handler hands to the provider (already converted to BHD).</summary>
        private static SearchResult Cached(string? journeyKey = null) => new()
        {
            FlightGuId = "guid-1",
            ResultId = 4,
            UniqueNumber = 9,
            SessionId = "session-1",
            ResultBookingSource = BookingSource.CoreFares,
            JourneySellKey = journeyKey ?? new CoreFaresJourneyKey(SearchId, OptionId, Correlation).Format(),
            Request = TestData.OneWay(),
            TotalFare = 15.10,
            Currency = "BHD"
        };

        private static string ValidateBody(decimal totalFare = 3050.63m, decimal gst = 18.00m, long optionId = OptionId, bool asArray = false, bool isPriceChange = false)
        {
            var result = "{\"isPriceChange\":" + (isPriceChange ? "true" : "false") + ",\"isPreBook\":true,\"ancillaryType\":\"PerSegment\"," +
                "\"passportRequiredAtTicketing\":true,\"bookingRequirement\":[\"Passport\",\"Nationality\"],\"brandName\":null," +
                "\"searchIdentifier\":\"" + SearchId + "\",\"flightOptionId\":" + optionId + ",\"validatingCarrier\":\"6E\"," +
                "\"totalFare\":" + totalFare.ToString(System.Globalization.CultureInfo.InvariantCulture) + ",\"isLCC\":true,\"isNDC\":false," +
                "\"airFlightSegments\":[{\"origin\":\"DEL\",\"destination\":\"BLR\",\"departureDateTime\":\"2026-04-15T19:00:00\",\"arrivalDateTime\":\"2026-04-15T21:55:00\",\"journeyDuration\":\"175\",\"flightNumber\":\"6E2487\",\"marketingAirline\":\"6E\",\"cabinClass\":\"Y\"}]," +
                "\"airCalculatedFlightFares\":[{\"singleAdtBaseFare\":2566.86,\"singleAdtTax\":465.77,\"singleAdtGST\":" + gst.ToString(System.Globalization.CultureInfo.InvariantCulture) + ",\"adtCount\":1,\"branchCurrency\":\"INR\"}]," +
                "\"airbaggageDetails\":[{\"paxType\":\"ADT\",\"cityPair\":\"DELBLR\",\"baggageInfo\":\"15 KGs\",\"cabinBaggageInfo\":\"7 KGs\"}]}";
            return "{\"statusCode\":200,\"message\":\"POST Request successful.\",\"result\":" + (asArray ? "[" + result + "]" : result) + "}";
        }

        [Fact]
        public async Task Validate_is_sent_for_the_cached_option_under_the_search_correlation_id()
        {
            _handler.Enqueue(HttpStatusCode.OK, LoginOk).Enqueue(HttpStatusCode.OK, ValidateBody());

            await Provider().RePrice(Cached());

            var validate = _handler.Requests[1];
            Assert.EndsWith("/Air/Validate", validate.Uri);
            Assert.Equal("Bearer jwt-1", validate.Authorization);
            Assert.Equal(Correlation, validate.Correlation);
            using var body = JsonDocument.Parse(validate.Body!);
            Assert.Equal(SearchId, body.RootElement.GetProperty("searchIdentifier").GetString());
            Assert.Equal(OptionId, body.RootElement.GetProperty("flightOptionId").GetInt64());
            Assert.Equal(JsonValueKind.Null, body.RootElement.GetProperty("brandId").ValueKind);
        }

        [Fact]
        public async Task A_fare_family_is_validated_with_its_brand_id_and_keeps_its_brand_name()
        {
            var tierKey = new CoreFaresJourneyKey(SearchId, OptionId, Correlation, 299299).Format();
            var tier = Cached(tierKey);
            tier.FareType = "ECONOMY VALUE";
            // The tier's one segment (DEL-BLR, as Validate answers it) carries the brand name and features FareOffers set.
            tier.Flights = new[] { new[] { new FlightInfo { SegmentFareType = "ECONOMY VALUE",
                UapiSegmentRefKey = "ECONOMY VALUE includes:\n\n• CHANGEABLE TICKET\n", Inclusions = "Fare: ECONOMY VALUE, Date change: Allowed" } } };

            _handler.Enqueue(HttpStatusCode.OK, LoginOk).Enqueue(HttpStatusCode.OK, ValidateBody());

            var repriced = Assert.IsType<SearchResult>(Assert.IsType<ApiOkResponse>(await Provider().RePrice(tier)).Result);

            Assert.Equal(299299, JsonDocument.Parse(_handler.Requests[1].Body!).RootElement.GetProperty("brandId").GetInt64());
            Assert.Equal(("ECONOMY VALUE", tierKey), (repriced.FareType, repriced.JourneySellKey));
            Assert.NotEmpty(repriced.Flights.SelectMany(g => g));
            Assert.All(repriced.Flights.SelectMany(g => g), segment =>
                Assert.Equal(("ECONOMY VALUE", (string?)null, "ECONOMY VALUE includes:\n\n• CHANGEABLE TICKET\n"),
                    (segment.SegmentFareType, segment.MarketingAgent, segment.UapiSegmentRefKey)));
            Assert.All(repriced.Flights.SelectMany(g => g), segment => Assert.Equal("Fare: ECONOMY VALUE, Date change: Allowed", segment.Inclusions));
            Assert.Contains(tierKey, repriced.TransactionIdentifier); // the booking sends the same brand id
        }

        [Fact]
        public async Task Reprice_keeps_whether_the_searched_fare_has_branded_families()
        {
            var cached = Cached();
            cached.IsBrandedFare = true;
            _handler.Enqueue(HttpStatusCode.OK, LoginOk).Enqueue(HttpStatusCode.OK, ValidateBody());

            var repriced = Assert.IsType<SearchResult>(Assert.IsType<ApiOkResponse>(await Provider().RePrice(cached)).Result);

            Assert.True(repriced.IsBrandedFare);
            Assert.Equal("PUB", repriced.FareType);
            Assert.All(repriced.Flights.SelectMany(g => g), segment => Assert.Null(segment.MarketingAgent)); // a search row has no brand features
        }

        [Fact]
        public async Task Multi_city_reprice_keeps_one_group_per_requested_leg()
        {
            var cached = Cached();
            cached.Request = TestData.MultiCity(("DEL", "BOM"), ("BOM", "BLR"), ("BLR", "DEL"));
            string Segment(string from, string to, bool isReturn) => "{\"origin\":\"" + from + "\",\"destination\":\"" + to + "\",\"isReturn\":" + (isReturn ? "true" : "false") +
                ",\"departureDateTime\":\"2026-04-15T19:00:00\",\"arrivalDateTime\":\"2026-04-15T21:55:00\",\"journeyDuration\":\"175\",\"flightNumber\":\"AI101\",\"marketingAirline\":\"AI\",\"cabinClass\":\"Y\"}";
            string segments = "[" + Segment("DEL", "BOM", false) + "," + Segment("BOM", "BLR", true) + "," + Segment("BLR", "DEL", true) + "]";
            _handler.Enqueue(HttpStatusCode.OK, LoginOk).Enqueue(HttpStatusCode.OK, System.Text.RegularExpressions.Regex.Replace(ValidateBody(), "\"airFlightSegments\":\\[.*?\\]", "\"airFlightSegments\":" + segments));

            var repriced = Assert.IsType<SearchResult>(Assert.IsType<ApiOkResponse>(await Provider().RePrice(cached)).Result);

            Assert.Equal(new[] { "DEL-BOM", "BOM-BLR", "BLR-DEL" }, repriced.Flights.Select(g => g[0].Origin.AirportCode + "-" + g[^1].Destination.AirportCode));
        }

        [Fact]
        public async Task Confirmed_fare_is_returned_raw_with_the_cached_identity_kept()
        {
            _handler.Enqueue(HttpStatusCode.OK, LoginOk).Enqueue(HttpStatusCode.OK, ValidateBody());

            var answer = Assert.IsType<ApiOkResponse>(await Provider().RePrice(Cached()));
            var repriced = Assert.IsType<SearchResult>(answer.Result);

            Assert.Equal(("guid-1", 4, 9, "session-1"), (repriced.FlightGuId, repriced.ResultId, repriced.UniqueNumber, repriced.SessionId));
            Assert.Equal(new CoreFaresJourneyKey(SearchId, OptionId, Correlation).Format(), repriced.JourneySellKey);
            Assert.Equal(BookingSource.CoreFares, repriced.ResultBookingSource);
            Assert.Equal("INR", repriced.Price.SupplierCurrency);
            Assert.Equal(3050.63m, Math.Round(repriced.Price.SupplierPrice, 2));
            Assert.Equal(3050.63, repriced.TotalFare, 2);
            Assert.Equal("15 KGs", repriced.Flights[0][0].DefaultBaggage); // "airbaggageDetails" spelling is read too
            Assert.False(repriced.IsRequiredAncillary);
        }

        [Fact]
        public async Task Validate_facts_are_kept_for_the_booking_steps()
        {
            _handler.Enqueue(HttpStatusCode.OK, LoginOk).Enqueue(HttpStatusCode.OK, ValidateBody(isPriceChange: true));

            var repriced = (SearchResult)((ApiOkResponse)await Provider().RePrice(Cached())).Result;

            using var facts = JsonDocument.Parse(repriced.TransactionIdentifier);
            Assert.True(facts.RootElement.GetProperty("isPreBook").GetBoolean());
            Assert.True(facts.RootElement.GetProperty("passportRequiredAtTicketing").GetBoolean());
            Assert.True(facts.RootElement.GetProperty("isPriceChange").GetBoolean());
            Assert.Equal("PerSegment", facts.RootElement.GetProperty("ancillaryType").GetString());
            Assert.Equal(new[] { "Passport", "Nationality" }, facts.RootElement.GetProperty("bookingRequirement").EnumerateArray().Select(e => e.GetString()));
            Assert.DoesNotContain("jwt-1", repriced.TransactionIdentifier);
        }

        [Fact]
        public async Task Array_shaped_result_from_the_doc_sample_is_accepted()
        {
            _handler.Enqueue(HttpStatusCode.OK, LoginOk).Enqueue(HttpStatusCode.OK, ValidateBody(asArray: true));

            Assert.IsType<ApiOkResponse>(await Provider().RePrice(Cached()));
        }

        [Fact]
        public async Task A_new_supplier_price_is_returned_so_the_handler_sees_the_change()
        {
            _handler.Enqueue(HttpStatusCode.OK, LoginOk).Enqueue(HttpStatusCode.OK, ValidateBody(totalFare: 3100.63m, gst: 68.00m, isPriceChange: true));

            var repriced = (SearchResult)((ApiOkResponse)await Provider().RePrice(Cached())).Result;

            Assert.Equal(3100.63m, Math.Round(repriced.Price.SupplierPrice, 2));
        }

        [Fact]
        public async Task An_answer_for_another_option_is_refused()
        {
            _handler.Enqueue(HttpStatusCode.OK, LoginOk).Enqueue(HttpStatusCode.OK, ValidateBody(optionId: 9999));

            var answer = Assert.IsType<ApiErrorResponse>(await Provider().RePrice(Cached()));
            // Error carries the text in every Shared.Infra version; older packages leave Message at the status default.
            Assert.Equal(CoreFaresProvider.RepriceSearchAgainMessage, answer.Error);
        }

        [Fact]
        public async Task Fare_rows_that_do_not_add_up_are_refused()
        {
            _handler.Enqueue(HttpStatusCode.OK, LoginOk).Enqueue(HttpStatusCode.OK, ValidateBody(totalFare: 5000m));

            Assert.IsType<ApiErrorResponse>(await Provider().RePrice(Cached()));
        }

        [Theory]
        [InlineData(HttpStatusCode.InternalServerError, "oops")]
        [InlineData(HttpStatusCode.OK, "{\"statusCode\":200,\"message\":\"ok\",\"result\":null}")]
        [InlineData(HttpStatusCode.OK, "{\"statusCode\":200,\"result\":[]}")]
        [InlineData(HttpStatusCode.OK, "not json")]
        public async Task No_usable_validate_answer_fails_closed(HttpStatusCode status, string body)
        {
            _handler.Enqueue(HttpStatusCode.OK, LoginOk).Enqueue(status, body);

            Assert.IsType<ApiErrorResponse>(await Provider().RePrice(Cached()));
        }

        [Fact]
        public async Task Unauthorized_validate_logs_in_again_and_retries_once()
        {
            _handler.Enqueue(HttpStatusCode.OK, LoginOk)
                .Enqueue(HttpStatusCode.Unauthorized, "")
                .Enqueue(HttpStatusCode.OK, LoginOk)
                .Enqueue(HttpStatusCode.OK, ValidateBody());

            Assert.IsType<ApiOkResponse>(await Provider().RePrice(Cached()));
            Assert.Equal(4, _handler.Requests.Count);
        }

        [Theory]
        [InlineData("")]
        [InlineData("Seeru|a|b|c")]
        [InlineData("CoreFares|s|not-a-number|c")]
        public async Task Result_without_CoreFares_handles_is_refused_without_calling_the_supplier(string journeyKey)
        {
            Assert.IsType<ApiErrorResponse>(await Provider().RePrice(Cached(journeyKey)));
            Assert.Empty(_handler.Requests);
        }

        [Fact]
        public async Task Missing_result_or_request_is_refused_without_calling_the_supplier()
        {
            var noRequest = Cached();
            noRequest.Request = null;

            Assert.IsType<ApiErrorResponse>(await Provider().RePrice(null!));
            Assert.IsType<ApiErrorResponse>(await Provider().RePrice(noRequest));
            Assert.Empty(_handler.Requests);
        }
    }
}
