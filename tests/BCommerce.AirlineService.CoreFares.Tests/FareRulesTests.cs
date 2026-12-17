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
            "{\"paxType\":\"" + pax + "\",\"airlineCode\":\"" + airline + "\",\"cityPair\":\"" + cityPair + "\",\"ruleDetails\":" + JsonSerializer.Serialize(details) + ",\"fareType\":\"\"}";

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

        // ---- mapping: sectors, Amadeus-style accordion, categories, mini-rule panel, encoding ----

        private static string Summary(string title) => ">" + title + "</summary>";

        private static int Panels(string detail) => detail.Split("<details class='fare-rule-panel'").Length - 1;

        [Fact]
        public void One_rule_per_city_pair_in_answer_order()
        {
            var rules = MapOrFail(Answer("[" + Text("DXB-LHR", "Out rules") + "," + Text("LHRDXB", "Back rules") + "," + Text("DXB-LHR", "Out more") + "]"));

            Assert.Equal(new[] { ("DXB", "LHR"), ("LHR", "DXB") }, rules.Select(r => (r.Origin, r.Destination)));
            Assert.All(rules, r => Assert.Equal("DL", r.Airline));
            Assert.Contains("Out rules\n\nOut more</pre>", rules[0].FareRuleDetail);
            Assert.Contains("Back rules</pre>", rules[1].FareRuleDetail);
        }

        [Fact]
        public void Each_sector_is_an_Amadeus_style_accordion_with_airline_and_route_in_the_title_bar()
        {
            var detail = MapOrFail(Answer("[" + Text("DXB-LHR", "Non refundable") + "]", "[]"))[0].FareRuleDetail;

            Assert.StartsWith("<div class='fare-rule-accordion' style='margin-bottom:16px;font-family:Arial,Helvetica,sans-serif;border:1px solid #d0d7e2;border-radius:6px;overflow:hidden;'>" +
                "<div class='fare-rule-title' style='background:#18407B;color:#fff;padding:10px 14px;font-size:14px;'><strong>DL</strong> &nbsp;|&nbsp; <span>DXB-LHR</span></div>" +
                "<details class='fare-rule-panel' open style='border-top:1px solid #e2e6ee;'>", detail);
            Assert.Contains(Summary("Fare Rules") + "<pre style='white-space:pre-wrap;font-size:12px;margin:0;padding:10px 14px;background:#fff;'>Non refundable</pre></details>", detail);
            Assert.EndsWith("</details></div>", detail);
        }

        [Fact]
        public void The_rule_text_gets_one_panel_per_category_only_the_first_open()
        {
            // As staging 2026-12-17 (AI DEL-LKO): CHANGES, CANCELLATIONS, and a "BELOW NOTE" line that is rule text, not a category.
            var text = "CHANGES\nCHARGE INR 3500 FOR REISSUE.\nCANCELLATIONS\nCHARGE INR 5000 FOR CANCEL/REFUND.\nPLS REFER\nBELOW NOTE\n---\nDEATH WAIVER.";

            var detail = MapOrFail(Answer("[" + Text("DEL-LKO", text, airline: "") + "]", "[]"))[0].FareRuleDetail;

            Assert.Equal(2, Panels(detail));
            Assert.Contains("<details class='fare-rule-panel' open style='border-top:1px solid #e2e6ee;'><summary", detail);
            Assert.Contains(Summary("Changes") + "<pre style='white-space:pre-wrap;font-size:12px;margin:0;padding:10px 14px;background:#fff;'>CHARGE INR 3500 FOR REISSUE.</pre>", detail);
            Assert.Contains(Summary("Cancellations") + "<pre style='white-space:pre-wrap;font-size:12px;margin:0;padding:10px 14px;background:#fff;'>CHARGE INR 5000 FOR CANCEL/REFUND.\nPLS REFER\nBELOW NOTE\n---\nDEATH WAIVER.</pre>", detail);
            Assert.Contains("<details class='fare-rule-panel' style='border-top:1px solid #e2e6ee;'><summary", detail);
            Assert.DoesNotContain(Summary("Fare Rules"), detail);
        }

        [Fact]
        public void Text_before_the_first_category_is_its_own_Fare_Rules_panel()
        {
            var detail = MapOrFail(Answer("[" + Text("DXB-LHR", "VALID FOR TRAVEL\n  penalties  \nNON REFUNDABLE") + "]", "[]"))[0].FareRuleDetail;

            Assert.Contains(Summary("Fare Rules") + "<pre style='white-space:pre-wrap;font-size:12px;margin:0;padding:10px 14px;background:#fff;'>VALID FOR TRAVEL</pre>", detail);
            Assert.Contains(Summary("Penalties"), detail);
            Assert.True(detail.IndexOf(Summary("Fare Rules")) < detail.IndexOf(Summary("Penalties")));
        }

        [Fact]
        public void Mini_rule_table_is_the_first_panel_of_the_first_sector_only_with_charges_as_sent()
        {
            var rules = MapOrFail(Answer("[" + Text("DXB-LHR", "Out") + "," + Text("LHR-DXB", "Back") + "]"));

            var first = rules[0].FareRuleDetail;
            Assert.Contains("<details class='fare-rule-panel' open style='border-top:1px solid #e2e6ee;'>" +
                "<summary style='cursor:pointer;list-style:none;padding:9px 14px;background:#eef2f8;font-weight:bold;font-size:13px;color:#18407B;'>Cancellation and change charges</summary><div", first);
            Assert.True(first.IndexOf(Summary("Cancellation and change charges")) < first.IndexOf(Summary("Fare Rules")));
            var cells = Cells(first);
            Assert.Contains("Adult|Cancellation|Before departure|Yes|150.00 USD|-", cells);
            Assert.Contains("Adult|Change|Before departure|Yes|75.50 USD|-", cells);
            Assert.Contains("Adult|Cancellation|After departure|No|-|No show", cells);
            Assert.DoesNotContain("<table", rules[1].FareRuleDetail);
            Assert.Equal(1, Panels(rules[1].FareRuleDetail));
        }

        [Fact]
        public void Unknown_rule_type_shows_both_cancellation_and_change()
        {
            var mini = "[{\"changeAllowed\":true,\"cancelAllowed\":false,\"exchangeCharge\":20,\"currency\":\"INR\",\"paxtype\":\"CHD\",\"applicability\":\"Anytime\",\"type\":\"Other\"}]";

            var cells = Cells(MapOrFail(Answer("[" + Text("DEL-BLR", "x") + "]", mini))[0].FareRuleDetail);

            Assert.Contains("Child|Cancellation|Anytime|No|-|-", cells);
            Assert.Contains("Child|Change|Anytime|Yes|20.00 INR|-", cells);
        }

        [Fact]
        public void Supplier_text_is_html_encoded_and_line_breaks_kept()
        {
            var rules = MapOrFail(Answer("[" + Text("DXB-LHR", "<script>alert(1)</script>\nNOTE\\nCHANGES ANY TIME") + "]",
                "[{\"changeAllowed\":true,\"cancelAllowed\":true,\"paxtype\":\"<b>\",\"type\":\"Refund\",\"cancelRemarks\":\"<img src=x>\"}]"));

            var detail = rules[0].FareRuleDetail;
            Assert.DoesNotContain("<script>", detail);
            Assert.DoesNotContain("<img", detail);
            Assert.DoesNotContain("<b>", detail);
            Assert.Contains("&lt;script&gt;alert(1)&lt;/script&gt;\nNOTE\nCHANGES ANY TIME</pre>", detail);
            Assert.Contains("&lt;img src=x&gt;", detail);
        }

        [Fact]
        public void Passenger_types_with_the_same_text_are_shown_once()
        {
            var rules = MapOrFail(Answer("[" + Text("DXB-LHR", "CHANGES\nsame") + "," + Text("DXB-LHR", "CHANGES\nsame", pax: "CHD") + "]", "[]"));

            Assert.Equal(1, Panels(rules[0].FareRuleDetail));
            Assert.Contains(Summary("Changes"), rules[0].FareRuleDetail);
        }

        [Fact]
        public void Passenger_types_with_different_texts_get_their_type_in_each_panel_title()
        {
            var rules = MapOrFail(Answer("[" + Text("DXB-LHR", "CHANGES\nadult text") + "," + Text("DXB-LHR", "CHANGES\nchild text", pax: "CHD") + "," +
                Text("DXB-LHR", "CHANGES\nadult text", pax: "INF") + "]", "[]"));

            var detail = Assert.Single(rules).FareRuleDetail;
            Assert.Equal(2, Panels(detail));
            Assert.Contains(Summary("Adult / Infant: Changes") + "<pre style='white-space:pre-wrap;font-size:12px;margin:0;padding:10px 14px;background:#fff;'>adult text</pre>", detail);
            Assert.Contains(Summary("Child: Changes") + "<pre style='white-space:pre-wrap;font-size:12px;margin:0;padding:10px 14px;background:#fff;'>child text</pre>", detail);
        }

        [Fact]
        public void No_fare_basis_is_invented()
        {
            var rules = MapOrFail(Answer("[" + Text("DXB-LHR", "adult text") + "]", "[]"));

            Assert.Equal(string.Empty, rules[0].FareBasisCode);
        }

        [Fact]
        public void Rule_text_with_an_empty_city_pair_is_shown_on_the_whole_journey_route()
        {
            // Staging multi-city 2026-12-15: one text entry with cityPair "".
            var rules = MapOrFail(Answer("[" + Text("", "Non refundable") + "]", "[]"));

            var rule = Assert.Single(rules);
            Assert.Equal(("DXB", "LHR"), (rule.Origin, rule.Destination));
            Assert.Contains("<span>DXB-LHR</span>", rule.FareRuleDetail);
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
            Assert.Equal(1, Panels(rule.FareRuleDetail));
            Assert.Contains(Summary("Cancellation and change charges"), rule.FareRuleDetail);
        }

        [Fact]
        public void Missing_airline_code_falls_back_to_the_validating_carrier()
        {
            var rules = MapOrFail(Answer("[" + Text("DXB-LHR", "x", airline: "") + "]", "[]"));

            Assert.Equal("DL", rules[0].Airline);
            Assert.Contains("<strong>DL</strong>", rules[0].FareRuleDetail);
        }

        // ---- everything CoreFares sends is shown (staging FareRules answers, RustFS logs 2026-12-11..17) ----

        [Fact]
        public void An_HTML_rule_text_is_shown_as_formatting_with_only_allow_listed_tags_and_no_supplier_attributes()
        {
            // As QR MCT-DOH on staging: bold, a bordered penalty table with rowspan, lists, a fieldset, &emsp; and the supplier's </br>.
            var html = "<b>These Are Non Refundable Fares.</b></br><table border='1'><tr><th>Sector</th><th>Type</th></tr>" +
                       "<tr><th rowspan='3'>MCT-DOH</th><td>Reissue</td></tr></table><br /><ul><li><b>Maximum Stay</b><br>Fare Component <b>OJBHP1RE</b>&emsp; Sector</li></ul>" +
                       "<fieldset><legend><b>Adult</b></legend>text</fieldset><br/> ||";

            var detail = MapOrFail(Answer("[" + Text("MCT-DOH", html, pax: "") + "]", "[]"))[0].FareRuleDetail;

            Assert.Equal(1, Panels(detail));
            Assert.Contains(Summary("Fare Rules") + "<div style='font-size:12px;margin:0;padding:10px 14px;background:#fff;overflow-x:auto;'><b>These Are Non Refundable Fares.</b><br/>" +
                "<table style='border-collapse:collapse;margin:6px 0;font-size:12px;'><tr>", detail);
            Assert.Contains("<th rowspan='3' style='border:1px solid #d0d7e2;", detail);
            Assert.Contains(">Reissue</td></tr></table><br/><ul><li><b>Maximum Stay</b><br/>Fare Component <b>OJBHP1RE</b>&emsp; Sector</li></ul>", detail);
            Assert.Contains("<fieldset style='border:1px solid #e2e6ee;margin:6px 0;padding:6px 10px;'><legend><b>Adult</b></legend>text</fieldset><br/></div>", detail);
            Assert.DoesNotContain("border='1'", detail);
            Assert.DoesNotContain("||", detail);
        }

        [Fact]
        public void Tags_and_attributes_outside_the_allow_list_stay_visible_as_text_and_never_run()
        {
            var html = "<b onclick='steal()'>Fare</b><script>alert(1)</script><img src=x onerror=alert(1)><a href='javascript:x'>link</a>" +
                       "<td style='background:url(x)' rowspan='2' colspan=\"x\">cell</td>&lt;b&gt;";

            var detail = MapOrFail(Answer("[" + Text("DXB-LHR", html) + "]", "[]"))[0].FareRuleDetail;

            Assert.Contains("<b>Fare</b>", detail);
            Assert.Contains("&lt;script&gt;alert(1)&lt;/script&gt;", detail);
            Assert.Contains("&lt;img src=x onerror=alert(1)&gt;", detail);
            Assert.Contains("&lt;a href=&#39;javascript:x&#39;&gt;link&lt;/a&gt;", detail);
            Assert.Contains("<td rowspan='2' style='border:1px solid #d0d7e2;padding:4px 6px;text-align:left;vertical-align:top;'>cell</td>", detail);
            Assert.Contains("&lt;b&gt;", detail); // the supplier's own escaped text stays text
            foreach (var tag in new[] { "onclick", "steal()", "<script", "<img", "<a ", "url(x)" })
            {
                Assert.DoesNotContain(tag, detail);
            }
        }

        [Theory]
        [InlineData("<br/> <br/> ||")]
        [InlineData("  ||  ")]
        [InlineData("<br/>&nbsp;")]
        public void A_rule_text_with_nothing_to_read_is_not_shown(string junk)
        {
            var rules = MapOrFail(Answer("[" + Text("DXB-LKO", junk, pax: "") + "," + Text("LKO-DEL", "Real text") + "]", "[]"));

            var rule = Assert.Single(rules);
            Assert.Equal(("LKO", "DEL"), (rule.Origin, rule.Destination));
        }

        [Fact]
        public void Only_texts_with_nothing_to_read_and_no_mini_rules_are_no_rules()
        {
            var result = CoreFaresApiClient.ReadResultObject<CoreFaresFareRulesResult>(Answer("[" + Text("DXB-LKO", "<br/> <br/> ||", pax: "") + "]", "[]"))!;

            Assert.Null(CoreFaresFareRulesMapper.Map(result, Cached(), Key, out var reason));
            Assert.NotEmpty(reason);
        }

        [Fact]
        public void The_supplier_s_unavailable_notice_is_shown_as_sent()
        {
            var detail = MapOrFail(Answer("[" + Text("", "Detailed rules for this flight are not available from the supplier", pax: "", airline: "") + "]", "[]"))[0].FareRuleDetail;

            Assert.Contains(">Detailed rules for this flight are not available from the supplier</pre>", detail);
        }

        [Fact]
        public void A_charge_on_a_row_that_is_not_allowed_is_still_shown_and_a_zero_one_is_not()
        {
            var mini = "[{\"changeAllowed\":false,\"cancelAllowed\":false,\"cancellationCharge\":31400,\"exchangeCharge\":0,\"currency\":\"\",\"paxtype\":\"\",\"applicability\":\"\",\"type\":\"Cancellation\"}," +
                       "{\"changeAllowed\":false,\"cancelAllowed\":false,\"cancellationCharge\":0,\"exchangeCharge\":0,\"currency\":\"INR\",\"paxtype\":\"ADT\",\"applicability\":\"After\",\"type\":\"Reissue\"}]";

            var cells = Cells(MapOrFail(Answer("[" + Text("MCT-DOH", "x") + "]", mini))[0].FareRuleDetail);

            Assert.Contains("-|Cancellation|-|No|31,400.00|-", cells);
            Assert.Contains("Adult|Change|After departure|No|-|-", cells);
        }

        [Fact]
        public void A_category_16_flag_adds_a_pointer_to_the_penalty_rules_after_the_supplier_s_remark()
        {
            var mini = "[{\"changeAllowed\":true,\"cancelAllowed\":true,\"cancellationCharge\":10,\"exchangeCharge\":5,\"currency\":\"AED\",\"cat16InfoCancel\":true,\"cancelRemarks\":\"Per sector\"," +
                       "\"cat16InfoChange\":true,\"changeRemarks\":\"\",\"paxtype\":\"ADT\",\"applicability\":\"Before\",\"type\":\"Other\"}]";

            var cells = Cells(MapOrFail(Answer("[" + Text("DXB-LHR", "x") + "]", mini))[0].FareRuleDetail);

            Assert.Contains("Adult|Cancellation|Before departure|Yes|10.00 AED|Per sector See the penalty rules (category 16).", cells);
            Assert.Contains("Adult|Change|Before departure|Yes|5.00 AED|See the penalty rules (category 16).", cells);
        }

        [Fact]
        public void A_fare_type_CoreFares_names_is_shown_in_the_title_bar_after_the_route()
        {
            var detail = MapOrFail(Answer("[" + Text("DXB-LHR", "x").Replace("\"fareType\":\"\"", "\"fareType\":\"Published\"") + "]", "[]"))[0].FareRuleDetail;

            Assert.Contains("<strong>DL</strong> &nbsp;|&nbsp; <span>DXB-LHR</span> &nbsp;|&nbsp; <span>Published</span></div>", detail);
        }

        [Fact]
        public void A_text_for_every_passenger_next_to_a_different_adult_text_is_titled_All_passengers()
        {
            var detail = MapOrFail(Answer("[" + Text("DXB-LHR", "general", pax: "") + "," + Text("DXB-LHR", "adult only") + "]", "[]"))[0].FareRuleDetail;

            Assert.Contains(Summary("All passengers: Fare Rules"), detail);
            Assert.Contains(Summary("Adult: Fare Rules"), detail);
        }

        /// <summary>Each table row's cell texts joined with '|', so a check reads like the row it describes.</summary>
        private static List<string> Cells(string detail) =>
            System.Text.RegularExpressions.Regex.Matches(detail, "<tr>(.*?)</tr>").Skip(1)
                .Select(row => string.Join("|", System.Text.RegularExpressions.Regex.Matches(row.Groups[1].Value, "<td[^>]*>(.*?)</td>").Select(cell => cell.Groups[1].Value)))
                .ToList();
    }
}
