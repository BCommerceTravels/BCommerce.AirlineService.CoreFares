using System.Net;
using System.Text.Json;
using BCommerce.AirlineService.CoreFares.Mapping;
using BCommerce.AirlineService.CoreFares.Models;
using BCommerce.AirlineService.CoreFares.Providers;
using BCommerce.Shared;
using BCommerce.Shared.Infra.Handler;
using Xunit;

namespace BCommerce.AirlineService.CoreFares.Tests
{
    public class FareRulesTests
    {
        private const string SearchId = "cb4ae8ad-a2e1-4f62-80f5-cd7f951023a4";
        private const long OptionId = 100001;
        private const string Correlation = "search-corr-9";

        private const string MiniRulesJson =
            "[{\"changeAllowed\":true,\"cancelAllowed\":true,\"cancellationCharge\":150.0,\"currency\":\"USD\",\"exchangeCharge\":75.5,\"cancelRemarks\":\"\",\"changeRemarks\":\"\",\"paxtype\":\"ADT\",\"applicability\":\"Before\",\"type\":\"Refund\"}," +
            "{\"changeAllowed\":true,\"cancelAllowed\":true,\"cancellationCharge\":150.0,\"currency\":\"USD\",\"exchangeCharge\":75.5,\"cancelRemarks\":\"\",\"changeRemarks\":\"\",\"paxtype\":\"ADT\",\"applicability\":\"Before\",\"type\":\"Exchange\"}," +
            "{\"changeAllowed\":false,\"cancelAllowed\":false,\"cancellationCharge\":0,\"currency\":\"USD\",\"exchangeCharge\":0,\"cancelRemarks\":\"No show\",\"changeRemarks\":\"\",\"paxtype\":\"ADT\",\"applicability\":\"After\",\"type\":\"Refund\"}]";

        private readonly FakeHttpHandler _handler = new();

        private static CoreFaresJourneyKey Key => new(SearchId, OptionId, Correlation);

        private static SearchResult Cached(string? journeyKey = null) => new()
        {
            FlightGuId = "guid-1",
            ResultBookingSource = BookingSource.CoreFares,
            JourneySellKey = journeyKey ?? Key.Format(),
            Flights = new[]
            {
                new[]
                {
                    new FlightInfo { Airline = "DL", Origin = TestData.Airport("DXB"), Destination = TestData.Airport("AMS") },
                    new FlightInfo { Airline = "DL", Origin = TestData.Airport("AMS"), Destination = TestData.Airport("LHR") }
                }
            }
        };

        private static string Answer(string fareRules, string miniRules = MiniRulesJson, long optionId = OptionId) =>
            "{\"statusCode\":200,\"message\":\"POST Request successful.\",\"result\":{\"searchIdentifier\":\"" + SearchId + "\",\"validatingCarrier\":\"DL\"," +
            "\"origin\":\"DXB\",\"destination\":\"LHR\",\"flightOptionId\":" + optionId + ",\"miniRules\":" + miniRules + ",\"fareRules\":" + fareRules + "}}";

        private static string Text(string cityPair, string details, string pax = "ADT", string airline = "DL") =>
            "{\"paxType\":\"" + pax + "\",\"airlineCode\":\"" + airline + "\",\"cityPair\":\"" + cityPair + "\",\"ruleDetails\":" + JsonSerializer.Serialize(details) + ",\"fareType\":\"PUB\"}";

        private static List<FareRule> Rules(ApiResponseHandler answer) =>
            Assert.IsType<List<FareRule>>(Assert.IsType<ApiOkResponse>(answer).Result);

        private static List<FareRule> MapOrFail(string body)
        {
            var result = CoreFaresApiClient.ReadResultObject<CoreFaresFareRulesResult>(body)!;
            return CoreFaresFareRulesMapper.Map(result, Cached(), Key, out var reason) ?? throw new Xunit.Sdk.XunitException(reason);
        }

        // ---- provider: request, guards, errors ----

        [Fact]
        public async Task FareRules_is_asked_for_the_cached_option_under_the_search_correlation_id()
        {
            _handler.Enqueue(HttpStatusCode.OK, ConfiguredProvider.LoginOk).Enqueue(HttpStatusCode.OK, Answer("[" + Text("DXB-LHR", "Rules") + "]"));

            Rules(await ConfiguredProvider.Over(_handler).GetFareRuleList(Cached()));

            var call = _handler.Requests[1];
            Assert.EndsWith("/Air/FareRules", call.Uri);
            Assert.Equal("Bearer jwt-1", call.Authorization);
            Assert.Equal(Correlation, call.Correlation);
            using var body = JsonDocument.Parse(call.Body!);
            Assert.Equal(SearchId, body.RootElement.GetProperty("searchIdentifier").GetString());
            Assert.Equal(OptionId, body.RootElement.GetProperty("flightOptionId").GetInt64());
            Assert.Equal(JsonValueKind.Null, body.RootElement.GetProperty("brandId").ValueKind);
        }

        [Fact]
        public async Task Unauthorized_fare_rules_logs_in_again_and_retries_once()
        {
            _handler.Enqueue(HttpStatusCode.OK, ConfiguredProvider.LoginOk)
                .Enqueue(HttpStatusCode.Unauthorized, "")
                .Enqueue(HttpStatusCode.OK, ConfiguredProvider.LoginOk)
                .Enqueue(HttpStatusCode.OK, Answer("[" + Text("DXB-LHR", "Rules") + "]"));

            Assert.Single(Rules(await ConfiguredProvider.Over(_handler).GetFareRuleList(Cached())));
            Assert.Equal(4, _handler.Requests.Count);
        }

        [Theory]
        [InlineData(HttpStatusCode.InternalServerError, "oops")]
        [InlineData(HttpStatusCode.OK, "{\"statusCode\":200,\"result\":null}")]
        [InlineData(HttpStatusCode.OK, "not json")]
        [InlineData(HttpStatusCode.OK, "{\"statusCode\":200,\"result\":{\"miniRules\":[],\"fareRules\":[{\"cityPair\":\"DXB-LHR\",\"ruleDetails\":\"  \"}]}}")]
        public async Task No_usable_answer_is_an_error_the_booking_treats_as_no_rules(HttpStatusCode status, string body)
        {
            _handler.Enqueue(HttpStatusCode.OK, ConfiguredProvider.LoginOk).Enqueue(status, body);

            var answer = Assert.IsType<ApiErrorResponse>(await ConfiguredProvider.Over(_handler).GetFareRuleList(Cached()));
            Assert.Equal(CoreFaresProvider.FareRulesNotAvailableMessage, answer.Error);
        }

        [Fact]
        public async Task Rules_of_another_option_are_refused()
        {
            _handler.Enqueue(HttpStatusCode.OK, ConfiguredProvider.LoginOk).Enqueue(HttpStatusCode.OK, Answer("[" + Text("DXB-LHR", "Rules") + "]", optionId: 5));

            Assert.IsType<ApiErrorResponse>(await ConfiguredProvider.Over(_handler).GetFareRuleList(Cached()));
        }

        [Theory]
        [InlineData("")]
        [InlineData("Seeru|a|b|c")]
        [InlineData("CoreFares|s|x|c")]
        public async Task Result_without_CoreFares_handles_is_refused_without_calling_the_supplier(string journeyKey)
        {
            Assert.IsType<ApiErrorResponse>(await ConfiguredProvider.Over(_handler).GetFareRuleList(Cached(journeyKey)));
            Assert.IsType<ApiErrorResponse>(await ConfiguredProvider.Over(_handler).GetFareRuleList(null!));
            Assert.Empty(_handler.Requests);
        }

        // ---- mapping: sectors, mini-rule table, encoding ----

        [Fact]
        public void One_rule_per_city_pair_in_answer_order()
        {
            var rules = MapOrFail(Answer("[" + Text("DXB-LHR", "Out rules") + "," + Text("LHRDXB", "Back rules") + "," + Text("DXB-LHR", "Out more") + "]"));

            Assert.Equal(new[] { ("DXB", "LHR"), ("LHR", "DXB") }, rules.Select(r => (r.Origin, r.Destination)));
            Assert.All(rules, r => Assert.Equal("DL", r.Airline));
            Assert.Contains("Out rules<br/><br/>Out more", rules[0].FareRuleDetail);
            Assert.Contains("Back rules", rules[1].FareRuleDetail);
        }

        [Fact]
        public void Mini_rule_table_is_on_the_first_sector_only_with_charges_as_sent()
        {
            var rules = MapOrFail(Answer("[" + Text("DXB-LHR", "Out") + "," + Text("LHR-DXB", "Back") + "]"));

            var first = rules[0].FareRuleDetail;
            Assert.StartsWith("<h4>Cancellation and change charges</h4><table>", first);
            Assert.Contains("<td>Adult</td><td>Cancellation</td><td>Before departure</td><td>Yes</td><td>150.00 USD</td><td>-</td>", first);
            Assert.Contains("<td>Adult</td><td>Change</td><td>Before departure</td><td>Yes</td><td>75.50 USD</td><td>-</td>", first);
            Assert.Contains("<td>Adult</td><td>Cancellation</td><td>After departure</td><td>No</td><td>-</td><td>No show</td>", first);
            Assert.DoesNotContain("<table>", rules[1].FareRuleDetail);
        }

        [Fact]
        public void Unknown_rule_type_shows_both_cancellation_and_change()
        {
            var mini = "[{\"changeAllowed\":true,\"cancelAllowed\":false,\"exchangeCharge\":20,\"currency\":\"INR\",\"paxtype\":\"CHD\",\"applicability\":\"Anytime\",\"type\":\"Other\"}]";

            var detail = MapOrFail(Answer("[" + Text("DEL-BLR", "x") + "]", mini))[0].FareRuleDetail;

            Assert.Contains("<td>Child</td><td>Cancellation</td><td>Anytime</td><td>No</td><td>-</td>", detail);
            Assert.Contains("<td>Child</td><td>Change</td><td>Anytime</td><td>Yes</td><td>20.00 INR</td>", detail);
        }

        [Fact]
        public void Supplier_text_is_html_encoded_and_line_breaks_kept()
        {
            var rules = MapOrFail(Answer("[" + Text("DXB-LHR", "<script>alert(1)</script>\nPENALTIES\\nCHANGES ANY TIME") + "]", "[]"));

            var detail = rules[0].FareRuleDetail;
            Assert.DoesNotContain("<script>", detail);
            Assert.Contains("&lt;script&gt;alert(1)&lt;/script&gt;<br/>PENALTIES<br/>CHANGES ANY TIME", detail);
        }

        [Fact]
        public void Several_passenger_types_get_a_heading_each()
        {
            var rules = MapOrFail(Answer("[" + Text("DXB-LHR", "adult text") + "," + Text("DXB-LHR", "child text", pax: "CHD") + "]", "[]"));

            Assert.Single(rules);
            Assert.Equal("<h4>Adult</h4><p>adult text</p><h4>Child</h4><p>child text</p>", rules[0].FareRuleDetail);
        }

        [Fact]
        public void Single_passenger_type_has_no_heading()
        {
            var rules = MapOrFail(Answer("[" + Text("DXB-LHR", "adult text") + "]", "[]"));

            Assert.Equal("<p>adult text</p>", rules[0].FareRuleDetail);
            Assert.Equal(string.Empty, rules[0].FareBasisCode);
        }

        [Fact]
        public void Rule_text_with_an_empty_city_pair_is_shown_on_the_whole_journey_route()
        {
            // Staging multi-city 2026-12-15: one text entry with cityPair "".
            var rules = MapOrFail(Answer("[" + Text("", "Non refundable") + "]", "[]"));

            var rule = Assert.Single(rules);
            Assert.Equal(("DXB", "LHR"), (rule.Origin, rule.Destination));
            Assert.Contains("Non refundable", rule.FareRuleDetail);
        }

        [Fact]
        public void Multi_city_rules_per_segment_keep_one_rule_per_city_pair()
        {
            var rules = MapOrFail(Answer("[" + Text("DXB-RUH", "a") + "," + Text("RUH-DEL", "b") + "," + Text("BOM-JED", "c") + "," + Text("JED-DXB", "d") + "]", "[]"));

            Assert.Equal(new[] { "DXB-RUH", "RUH-DEL", "BOM-JED", "JED-DXB" }, rules.Select(r => r.Origin + "-" + r.Destination));
        }

        [Fact]
        public void Only_mini_rules_give_one_rule_for_the_whole_journey()
        {
            var body = "{\"statusCode\":200,\"result\":{\"flightOptionId\":" + OptionId + ",\"miniRules\":" + MiniRulesJson + ",\"fareRules\":[]}}";

            var rules = MapOrFail(body);

            var rule = Assert.Single(rules);
            Assert.Equal(("DXB", "LHR", "DL"), (rule.Origin, rule.Destination, rule.Airline)); // from the cached outbound
            Assert.StartsWith("<h4>Cancellation and change charges</h4>", rule.FareRuleDetail);
        }

        [Fact]
        public void Missing_airline_code_falls_back_to_the_validating_carrier()
        {
            var rules = MapOrFail(Answer("[" + Text("DXB-LHR", "x", airline: "") + "]", "[]"));

            Assert.Equal("DL", rules[0].Airline);
        }
    }
}
