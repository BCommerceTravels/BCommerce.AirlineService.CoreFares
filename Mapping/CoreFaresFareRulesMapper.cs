using System.Globalization;
using System.Net;
using System.Text;
using BCommerce.AirlineService.CoreFares.Models;
using BCommerce.Shared;

namespace BCommerce.AirlineService.CoreFares.Mapping
{
    /// <summary>
    /// Turns a FareRules answer into the platform's fare rules: one <see cref="FareRule"/> per city pair with HTML in
    /// <see cref="FareRule.FareRuleDetail"/> (the shape every supplier sends and the UI renders). Supplier text is always
    /// HTML-encoded. The mini rules (cancellation/change charges) apply to the whole ticket, so their table is put once,
    /// at the top of the first sector.
    /// </summary>
    internal static class CoreFaresFareRulesMapper
    {
        private const string MiniRulesHeading = "Cancellation and change charges";
        private const string CancellationLabel = "Cancellation";
        private const string ChangeLabel = "Change";
        private const string BeforeDeparture = "Before departure";
        private const string AfterDeparture = "After departure";
        private const string Yes = "Yes";
        private const string No = "No";
        private const string NotGiven = "-";
        private const string LineBreak = "<br/>";
        private const char CityPairSeparator = '-';
        private const int AirportCodeLength = 3;

        private static readonly string[] CancellationTypes = { "Refund", "Cancel", "Cancellation" };
        private static readonly string[] ChangeTypes = { "Exchange", "Change", "Reissue" };
        private static readonly string[] SupplierLineBreaks = { "\r\n", "\n", "\\r\\n", "\\n" };

        private static readonly IReadOnlyDictionary<string, string> PaxLabels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["ADT"] = "Adult",
            ["CHD"] = "Child",
            ["INF"] = "Infant"
        };

        public static List<FareRule>? Map(CoreFaresFareRulesResult answer, SearchResult cached, CoreFaresJourneyKey key, out string reason)
        {
            if (!key.IsEchoedBy(answer.SearchIdentifier, answer.FlightOptionId))
            {
                reason = $"fare rules answered option {answer.SearchIdentifier}/{answer.FlightOptionId}, not {key.SearchIdentifier}/{key.FlightOptionId}";
                return null;
            }

            var texts = answer.FareRules?.Where(rule => !string.IsNullOrWhiteSpace(rule.RuleDetails)).ToList() ?? new List<CoreFaresRuleText>();
            var miniRules = answer.MiniRules ?? new List<CoreFaresMiniRule>();
            if (texts.Count == 0 && miniRules.Count == 0)
            {
                reason = "the answer holds neither mini rules nor rule text";
                return null;
            }

            var rules = texts.Count == 0 ? new List<FareRule> { WholeJourney(answer, cached) } : BySector(texts, answer, cached);
            if (miniRules.Count > 0)
            {
                rules[0].FareRuleDetail = MiniRulesTable(miniRules) + rules[0].FareRuleDetail;
            }

            reason = string.Empty;
            return rules;
        }

        /// <summary>
        /// One rule per city pair, in the order CoreFares lists them. Text with an empty city pair (seen on multi-city) is
        /// shown on the whole-journey route, never with a blank route.
        /// </summary>
        private static List<FareRule> BySector(List<CoreFaresRuleText> texts, CoreFaresFareRulesResult answer, SearchResult cached) =>
            texts.GroupBy(text => SectorKey(text.CityPair))
                .Select(sector =>
                {
                    var whole = sector.Key.Length == 0 ? WholeJourney(answer, cached) : null;
                    var (origin, destination) = whole == null ? SplitCityPair(sector.First().CityPair) : (whole.Origin, whole.Destination);
                    return NewRule(origin, destination,
                        sector.Select(text => text.AirlineCode).FirstOrDefault(code => !string.IsNullOrWhiteSpace(code)) ?? answer.ValidatingCarrier,
                        RuleText(sector.ToList()));
                })
                .ToList();

        /// <summary>Only mini rules came back: one rule for the whole journey (first origin to the outbound's last destination).</summary>
        private static FareRule WholeJourney(CoreFaresFareRulesResult answer, SearchResult cached)
        {
            var outbound = cached.Flights?.FirstOrDefault();
            string? origin = FirstNonEmpty(answer.Origin, outbound?.FirstOrDefault()?.Origin?.AirportCode);
            string? destination = FirstNonEmpty(answer.Destination, outbound?.LastOrDefault()?.Destination?.AirportCode);
            string? airline = FirstNonEmpty(answer.ValidatingCarrier, outbound?.FirstOrDefault()?.Airline);
            return NewRule(origin, destination, airline, string.Empty);
        }

        private static FareRule NewRule(string? origin, string? destination, string? airline, string detail) => new()
        {
            Origin = Trimmed(origin).ToUpperInvariant(),
            Destination = Trimmed(destination).ToUpperInvariant(),
            Airline = Trimmed(airline).ToUpperInvariant(),
            FareBasisCode = string.Empty, // CoreFares sends no fare basis
            FareRestriction = string.Empty,
            FareRuleKeyValue = string.Empty,
            FareInfoRef = string.Empty,
            FareRuleDetail = detail
        };

        /// <summary>The rule text of one sector; a heading per passenger type when there is more than one.</summary>
        private static string RuleText(List<CoreFaresRuleText> sector)
        {
            var byPax = sector.GroupBy(text => Trimmed(text.PaxType).ToUpperInvariant()).ToList();
            var html = new StringBuilder();
            foreach (var pax in byPax)
            {
                if (byPax.Count > 1)
                {
                    html.Append("<h4>").Append(Encode(PaxLabel(pax.Key))).Append("</h4>");
                }

                html.Append("<p>").Append(string.Join(LineBreak + LineBreak, pax.Select(text => EncodeText(text.RuleDetails)))).Append("</p>");
            }

            return html.ToString();
        }

        private static string MiniRulesTable(List<CoreFaresMiniRule> miniRules)
        {
            var html = new StringBuilder();
            html.Append("<h4>").Append(MiniRulesHeading).Append("</h4>");
            html.Append("<table><thead><tr><th>Passenger</th><th>Rule</th><th>When</th><th>Allowed</th><th>Charge</th><th>Remarks</th></tr></thead><tbody>");
            foreach (var row in miniRules.SelectMany(Rows))
            {
                html.Append("<tr>")
                    .Append(Cell(PaxLabel(row.PaxType)))
                    .Append(Cell(row.Label))
                    .Append(Cell(When(row.Applicability)))
                    .Append(Cell(row.Allowed ? Yes : No))
                    .Append(Cell(Charge(row)))
                    .Append(Cell(string.IsNullOrWhiteSpace(row.Remarks) ? NotGiven : row.Remarks))
                    .Append("</tr>");
            }

            html.Append("</tbody></table>");
            return html.ToString();
        }

        /// <summary>A Refund rule is a cancellation row, an Exchange rule a change row; an unknown type shows both.</summary>
        private static IEnumerable<MiniRuleRow> Rows(CoreFaresMiniRule rule)
        {
            bool cancellation = IsOneOf(rule.Type, CancellationTypes);
            bool change = IsOneOf(rule.Type, ChangeTypes);
            if (cancellation || !change)
            {
                yield return new MiniRuleRow(rule.PaxType, CancellationLabel, rule.Applicability, rule.CancelAllowed, rule.CancellationCharge, rule.Currency, rule.CancelRemarks);
            }

            if (change || !cancellation)
            {
                yield return new MiniRuleRow(rule.PaxType, ChangeLabel, rule.Applicability, rule.ChangeAllowed, rule.ExchangeCharge, rule.Currency, rule.ChangeRemarks);
            }
        }

        private static string Charge(MiniRuleRow row) =>
            row.Allowed && row.Charge.HasValue
                ? $"{row.Charge.Value.ToString("N2", CultureInfo.InvariantCulture)} {Trimmed(row.Currency).ToUpperInvariant()}".TrimEnd()
                : NotGiven;

        private static string When(string? applicability) => Trimmed(applicability).ToUpperInvariant() switch
        {
            "BEFORE" => BeforeDeparture,
            "AFTER" => AfterDeparture,
            "" => NotGiven,
            _ => Trimmed(applicability)
        };

        private static string PaxLabel(string? paxType)
        {
            string code = Trimmed(paxType);
            return code.Length == 0 ? NotGiven : PaxLabels.TryGetValue(code, out var label) ? label : code;
        }

        /// <summary>"DXB-LHR" and "DXBLHR" are the same sector.</summary>
        private static string SectorKey(string? cityPair) =>
            new string(Trimmed(cityPair).Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();

        private static (string Origin, string Destination) SplitCityPair(string? cityPair)
        {
            string value = Trimmed(cityPair);
            int separator = value.IndexOf(CityPairSeparator);
            if (separator > 0)
            {
                return (value[..separator], value[(separator + 1)..]);
            }

            return value.Length == AirportCodeLength * 2
                ? (value[..AirportCodeLength], value[AirportCodeLength..])
                : (value, string.Empty);
        }

        private static string EncodeText(string? text)
        {
            string encoded = Encode(Trimmed(text));
            return SupplierLineBreaks.Aggregate(encoded, (current, lineBreak) => current.Replace(lineBreak, LineBreak, StringComparison.Ordinal));
        }

        private static string Cell(string text) => "<td>" + Encode(text) + "</td>";

        private static string Encode(string text) => WebUtility.HtmlEncode(text);

        private static bool IsOneOf(string? value, string[] candidates) =>
            candidates.Any(candidate => string.Equals(Trimmed(value), candidate, StringComparison.OrdinalIgnoreCase));

        private static string? FirstNonEmpty(params string?[] values) => values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));

        private static string Trimmed(string? value) => value?.Trim() ?? string.Empty;

        private sealed record MiniRuleRow(string? PaxType, string Label, string? Applicability, bool Allowed, decimal? Charge, string? Currency, string? Remarks);
    }
}
