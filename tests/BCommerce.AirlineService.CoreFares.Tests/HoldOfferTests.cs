using System.Net;
using BCommerce.AirlineService.CoreFares.Mapping;
using BCommerce.AirlineService.CoreFares.Providers;
using BCommerce.Shared;
using BCommerce.Shared.Infra.Handler;
using Xunit;

namespace BCommerce.AirlineService.CoreFares.Tests
{
    /// <summary>
    /// Whether the reprice answer lets the payment page offer Hold (<c>IsHoldAllowed</c>): an LCC fare is Pay Now only
    /// (design doc §7i), so it never offers Hold; every other fare does (non-LCC or unknown, with or without extras).
    /// </summary>
    public class HoldOfferTests
    {
        private const string SearchId = "f331ba65-eed9-430c-acd3-c855e8756259";
        private const string NoExtras = "[]";
        private const string OneExtra = "[{\"segmentIndex\":-1,\"productCode\":\"OB_BAGGAGE_20KG\",\"productName\":\"OutBoundBaggage\",\"price\":861.0}]";

        private readonly FakeHttpHandler _handler = new();

        private static CoreFaresJourneyKey Key => new(SearchId, 1, "search-corr-9");

        private static string ValidateBody(string isLccJson, string ancillaries) =>
            "{\"statusCode\":200,\"result\":[{\"isPriceChange\":false,\"isPreBook\":false,\"ancillaryType\":\"PerItinerary\"," +
            "\"bookingRequirement\":[\"None\"],\"searchIdentifier\":\"" + SearchId + "\",\"flightOptionId\":1,\"validatingCarrier\":\"6E\",\"totalFare\":341.71," +
            isLccJson +
            "\"airFlightSegments\":[{\"isReturn\":false,\"origin\":\"DEL\",\"destination\":\"DXB\",\"departureDateTime\":\"2027-01-22T17:35:00\"," +
            "\"arrivalDateTime\":\"2027-01-22T20:25:00\",\"journeyDuration\":\"260\",\"flightNumber\":\"1463\",\"marketingAirline\":\"6E\",\"bookingClass\":\"RR\",\"cabinClass\":\"Economy\"}]," +
            "\"airCalculatedFlightFares\":[{\"singleAdtBaseFare\":37.55,\"singleAdtTax\":304.16,\"adtCount\":1,\"branchCurrency\":\"AED\"}]," +
            "\"ancilliaries\":" + ancillaries + "}]}";

        private async Task<SearchResult> Reprice(string isLccJson, string ancillaries)
        {
            _handler.Enqueue(HttpStatusCode.OK, ConfiguredProvider.LoginOk);
            _handler.Enqueue(HttpStatusCode.OK, ValidateBody(isLccJson, ancillaries));
            var cached = new SearchResult
            {
                FlightGuId = "guid-1",
                SessionId = "session-1",
                ResultBookingSource = BookingSource.CoreFares,
                JourneySellKey = Key.Format(),
                Request = TestData.OneWay("DEL", "DXB")
            };
            var answer = Assert.IsType<ApiOkResponse>(await ConfiguredProvider.Over(_handler).RePrice(cached));
            return Assert.IsType<SearchResult>(answer.Result);
        }

        [Fact]
        public async Task An_LCC_fare_is_never_offered_Hold()
        {
            var repriced = await Reprice("\"isLCC\":true,", NoExtras);

            Assert.False(repriced.IsHoldAllowed);
            Assert.True(repriced.IsLCC);
        }

        [Fact]
        public async Task An_LCC_fare_with_extras_is_not_offered_Hold_either()
        {
            var repriced = await Reprice("\"isLCC\":true,", OneExtra);

            Assert.False(repriced.IsHoldAllowed);
        }

        [Fact]
        public async Task A_non_LCC_fare_without_extras_is_offered_Hold()
        {
            var repriced = await Reprice("\"isLCC\":false,", NoExtras);

            Assert.True(repriced.IsHoldAllowed);
        }

        [Fact]
        public async Task A_non_LCC_fare_with_extras_is_offered_Hold_too()
        {
            var repriced = await Reprice("\"isLCC\":false,", OneExtra);

            Assert.True(repriced.IsHoldAllowed);
            Assert.True(repriced.IsRequiredAncillary);
        }

        [Fact]
        public async Task A_fare_whose_LCC_flag_is_missing_still_offers_Hold()
        {
            var repriced = await Reprice(string.Empty, NoExtras);

            Assert.True(repriced.IsHoldAllowed);
        }

        [Theory]
        [InlineData(false, true)]
        [InlineData(true, false)]
        [InlineData(null, true)]
        public void Hold_is_hidden_only_when_the_fare_is_LCC(bool? isLcc, bool expected) =>
            Assert.Equal(expected, CoreFaresRepriceMapper.CanBeHeld(isLcc));
    }
}
