using System.Globalization;
using BCommerce.AirlineService.CoreFares.Models;
using BCommerce.Shared;
using Panel = BCommerce.AirlineService.CoreFares.Mapping.CoreFaresFareRulesHtml.Panel;

namespace BCommerce.AirlineService.CoreFares.Mapping
{
    /// <summary>
    /// Turns a FareRules answer into the platform's fare rules: one <see cref="FareRule"/> per city pair with HTML in
    /// <see cref="FareRule.FareRuleDetail"/>, drawn in the Amadeus design (<see cref="CoreFaresFareRulesHtml"/>). The rule
    /// text is split into one panel per ATPCO category it names (Changes, Cancellations, …). The mini rules
    /// (cancellation/change charges) apply to the whole ticket, so their table is the first panel of the first sector only.
    /// </summary>
    internal static class CoreFaresFareRulesMapper
    {
        private const string MiniRulesHeading = "Cancellation and change charges";
        private const string WholeTextHeading = "Fare Rules";
        private const string CancellationLabel = "Cancellation";
        private const string ChangeLabel = "Change";
        private const string BeforeDeparture = "Before departure";
        private const string AfterDeparture = "After departure";
        private const string Yes = "Yes";
        private const string No = "No";
        private const string NotGiven = "-";
        private const string AllPassengers = "All passengers";
        private const string Cat16Remark = "See the penalty rules (category 16).";
        private const string RemarkSeparator = " ";
        private const char RuleSeparator = '|';
        private const string TextLineBreak = "\n";
        private const string PaxSeparator = " / ";
        private const string PaxTitleSeparator = ": ";
        private const char CityPairSeparator = '-';
        private const int AirportCodeLength = 3;

        private static readonly string[] CancellationTypes = { "Refund", "Cancel", "Cancellation" };
        private static readonly string[] ChangeTypes = { "Exchange", "Change", "Reissue" };
        private static readonly string[] SupplierLineBreaks = { "\r\n", "\\r\\n", "\\n" };
        private static readonly string[] MiniRuleHeaders = { "Passenger", "Rule", "When", "Allowed", "Charge", "Remarks" };

        private static readonly IReadOnlyDictionary<string, string> PaxLabels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["ADT"] = "Adult",
            ["CHD"] = "Child",
            ["INF"] = "Infant"
        };

        /// <summary>
        /// ATPCO category names that start a panel when a rule-text line is exactly one of them. A fixed list: other short
        /// capital lines (staging: "BELOW NOTE") are rule text, never a split.
        /// </summary>
        private static readonly IReadOnlyDictionary<string, string> Categories = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["CHANGES"] = "Changes",
            ["CANCELLATIONS"] = "Cancellations",
            ["CANCELLATION"] = "Cancellation",
            ["PENALTIES"] = "Penalties",
            ["REFUNDS"] = "Refunds"
        };

        public static List<FareRule>? Map(CoreFaresFareRulesResult answer, SearchResult cached, CoreFaresJourneyKey key, out string reason)
        {
            if (!key.IsEchoedBy(answer.SearchIdentifier, answer.FlightOptionId))
            {
                reason = $"fare rules answered option {answer.SearchIdentifier}/{answer.FlightOptionId}, not {key.SearchIdentifier}/{key.FlightOptionId}";
                return null;
            }

            var texts = answer.FareRules?.Where(rule => CoreFaresRuleHtml.HasContent(PlainText(rule.RuleDetails))).ToList() ?? new List<CoreFaresRuleText>();
            var miniRules = answer.MiniRules ?? new List<CoreFaresMiniRule>();
            if (texts.Count == 0 && miniRules.Count == 0)
            {
                reason = "the answer holds neither mini rules nor rule text";
                return null;
            }

            var sectors = texts.Count == 0 ? new List<Sector> { WholeJourney(answer, cached, new List<Panel>()) } : BySector(texts, answer, cached);
            if (miniRules.Count > 0)
            {
                sectors[0].Panels.Insert(0, MiniRulesPanel(miniRules));
            }

            reason = string.Empty;
            return sectors.Select(ToRule).ToList();
        }

        /// <summary>
        /// One sector per city pair, in the order CoreFares lists them. Text with an empty city pair (seen on multi-city) is
        /// shown on the whole-journey route, never with a blank route.
        /// </summary>
        private static List<Sector> BySector(List<CoreFaresRuleText> texts, CoreFaresFareRulesResult answer, SearchResult cached) =>
            texts.GroupBy(text => SectorKey(text.CityPair))
                .Select(sector =>
                {
                    var panels = TextPanels(sector.ToList());
                    string? fareType = FirstNonEmpty(sector.Select(text => text.FareType).ToArray());
                    if (sector.Key.Length == 0)
                    {
                        return WholeJourney(answer, cached, panels) with { FareType = fareType };
                    }

                    var (origin, destination) = SplitCityPair(sector.First().CityPair);
                    string? airline = sector.Select(text => text.AirlineCode).FirstOrDefault(code => !string.IsNullOrWhiteSpace(code)) ?? answer.ValidatingCarrier;
                    return new Sector(origin, destination, airline, panels) { FareType = fareType };
                })
                .ToList();

        /// <summary>The whole journey (first origin to the outbound's last destination): only mini rules, or text with no city pair.</summary>
        private static Sector WholeJourney(CoreFaresFareRulesResult answer, SearchResult cached, List<Panel> panels)
        {
            var outbound = cached.Flights?.FirstOrDefault();
            return new Sector(
                FirstNonEmpty(answer.Origin, outbound?.FirstOrDefault()?.Origin?.AirportCode),
                FirstNonEmpty(answer.Destination, outbound?.LastOrDefault()?.Destination?.AirportCode),
                FirstNonEmpty(answer.ValidatingCarrier, outbound?.FirstOrDefault()?.Airline),
                panels);
        }

        private static FareRule ToRule(Sector sector)
        {
            string origin = Trimmed(sector.Origin).ToUpperInvariant();
            string destination = Trimmed(sector.Destination).ToUpperInvariant();
            string airline = Trimmed(sector.Airline).ToUpperInvariant();
            string route = origin.Length > 0 && destination.Length > 0 ? origin + CityPairSeparator + destination : origin + destination;
            return new FareRule
            {
                Origin = origin,
                Destination = destination,
                Airline = airline,
                FareBasisCode = string.Empty, // CoreFares sends no fare basis
                FareRestriction = string.Empty,
                FareRuleKeyValue = string.Empty,
                FareInfoRef = string.Empty,
                FareRuleDetail = CoreFaresFareRulesHtml.Accordion(airline, route, Trimmed(sector.FareType), sector.Panels)
            };
        }

        /// <summary>
        /// The panels of one sector's text. Passenger types with the same text are shown once; when the texts differ each
        /// panel title starts with its passenger types ("Child: Changes").
        /// </summary>
        private static List<Panel> TextPanels(List<CoreFaresRuleText> sector)
        {
            var sameText = sector.GroupBy(text => Trimmed(text.PaxType).ToUpperInvariant())
                .Select(pax => (Pax: pax.Key, Text: string.Join(TextLineBreak + TextLineBreak, pax.Select(text => PlainText(text.RuleDetails)))))
                .GroupBy(pax => pax.Text, StringComparer.Ordinal)
                .ToList();

            var panels = new List<Panel>();
            foreach (var group in sameText)
            {
                string who = sameText.Count > 1 ? string.Join(PaxSeparator, group.Select(pax => TextPaxLabel(pax.Pax))) + PaxTitleSeparator : string.Empty;
                if (CoreFaresRuleHtml.IsHtml(group.Key))
                {
                    // HTML text (penalty tables, lists) carries its own headings: one panel, shown as formatting.
                    panels.Add(CoreFaresFareRulesHtml.HtmlPanel(who + WholeTextHeading, group.Key));
                    continue;
                }

                panels.AddRange(ByCategory(group.Key).Select(part => CoreFaresFareRulesHtml.TextPanel(who + part.Title, part.Text)));
            }

            return panels;
        }

        /// <summary>The text cut at each category line; text before the first category, or text without one, is "Fare Rules".</summary>
        private static List<(string Title, string Text)> ByCategory(string text)
        {
            var parts = new List<(string Title, List<string> Lines)> { (WholeTextHeading, new List<string>()) };
            foreach (var line in text.Split(TextLineBreak))
            {
                if (Categories.TryGetValue(line.Trim(), out var category))
                {
                    parts.Add((category, new List<string>()));
                    continue;
                }

                parts[^1].Lines.Add(line);
            }

            return parts.Select(part => (part.Title, Text: string.Join(TextLineBreak, part.Lines).Trim()))
                .Where(part => part.Text.Length > 0 || part.Title != WholeTextHeading)
                .ToList();
        }

        private static Panel MiniRulesPanel(List<CoreFaresMiniRule> miniRules) =>
            CoreFaresFareRulesHtml.TablePanel(MiniRulesHeading, MiniRuleHeaders, miniRules.SelectMany(Rows).Select(row => (IReadOnlyList<string>)new[]
            {
                PaxLabel(row.PaxType),
                row.Label,
                When(row.Applicability),
                row.Allowed ? Yes : No,
                Charge(row),
                string.IsNullOrWhiteSpace(row.Remarks) ? NotGiven : row.Remarks
            }));

        /// <summary>A Refund rule is a cancellation row, an Exchange rule a change row; an unknown type shows both.</summary>
        private static IEnumerable<MiniRuleRow> Rows(CoreFaresMiniRule rule)
        {
            bool cancellation = IsOneOf(rule.Type, CancellationTypes);
            bool change = IsOneOf(rule.Type, ChangeTypes);
            if (cancellation || !change)
            {
                yield return new MiniRuleRow(rule.PaxType, CancellationLabel, rule.Applicability, rule.CancelAllowed, rule.CancellationCharge, rule.Currency,
                    Remarks(rule.CancelRemarks, rule.Cat16InfoCancel));
            }

            if (change || !cancellation)
            {
                yield return new MiniRuleRow(rule.PaxType, ChangeLabel, rule.Applicability, rule.ChangeAllowed, rule.ExchangeCharge, rule.Currency,
                    Remarks(rule.ChangeRemarks, rule.Cat16InfoChange));
            }
        }

        /// <summary>The supplier's remark, and a pointer to the penalty text when CoreFares flags that category 16 holds more.</summary>
        private static string? Remarks(string? remarks, bool seeCategory16) =>
            seeCategory16 ? string.Join(RemarkSeparator, new[] { Trimmed(remarks), Cat16Remark }.Where(part => part.Length > 0)) : remarks;

        /// <summary>The charge when the action is allowed, and any non-zero charge even when it is not (every amount CoreFares sends is shown).</summary>
        private static string Charge(MiniRuleRow row) =>
            row.Charge.HasValue && (row.Allowed || row.Charge.Value != 0m)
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

        /// <summary>A rule text's passenger type for a panel title: none given means the text is for every passenger.</summary>
        private static string TextPaxLabel(string paxType) => paxType.Length == 0 ? AllPassengers : PaxLabel(paxType);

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

        /// <summary>
        /// The supplier text with every kind of line break (real, or written out as \n) as one newline, without the '|' separators
        /// CoreFares leaves at its ends (staging: "… HIGHER&lt;br/&gt; ||"); not yet encoded.
        /// </summary>
        private static string PlainText(string? text) =>
            SupplierLineBreaks.Aggregate(Trimmed(text), (current, lineBreak) => current.Replace(lineBreak, TextLineBreak, StringComparison.Ordinal))
                .Trim().Trim(RuleSeparator).Trim();

        private static bool IsOneOf(string? value, string[] candidates) =>
            candidates.Any(candidate => string.Equals(Trimmed(value), candidate, StringComparison.OrdinalIgnoreCase));

        private static string? FirstNonEmpty(params string?[] values) => values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));

        private static string Trimmed(string? value) => value?.Trim() ?? string.Empty;

        private sealed record Sector(string? Origin, string? Destination, string? Airline, List<Panel> Panels)
        {
            public string? FareType { get; init; }
        }

        private sealed record MiniRuleRow(string? PaxType, string Label, string? Applicability, bool Allowed, decimal? Charge, string? Currency, string? Remarks);
    }
}
