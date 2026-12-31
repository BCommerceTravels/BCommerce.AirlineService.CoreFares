using System.Globalization;
using BCommerce.AirlineService.CoreFares.Common;
using BCommerce.AirlineService.CoreFares.Models;
using BCommerce.Shared;
using BCommerce.Shared.Models;
using FareRule = BCommerce.Shared.FareRule;

namespace BCommerce.AirlineService.CoreFares.Mapping
{
    /// <summary>What the mapper needs besides the supplier options.</summary>
    internal sealed record CoreFaresMappingContext(
        SearchRequest Request,
        string CorrelationId,
        string? AgentCurrency,
        string? FallbackSupplierCurrency,
        Func<string?, Airport> ResolveAirport);

    /// <summary>Mapped results, plus the options left out and why (logged by the provider).</summary>
    internal sealed record CoreFaresMappingOutcome(List<SearchResult> Results, List<string> Skipped);

    /// <summary>
    /// Maps CoreFares search options to platform <see cref="SearchResult"/>s, mirroring GetFares / Seeru:
    /// RAW supplier-currency amounts with the <c>Sup*</c> stamps set (the central document pricer converts them
    /// once), one flight group per journey leg, and the CoreFares handles in <c>JourneySellKey</c>.
    /// An option that cannot be priced exactly is left out, never offered at a guessed price.
    /// </summary>
    internal static class CoreFaresSearchResultMapper
    {
        private const decimal TotalTolerance = 0.01m;

        public static CoreFaresMappingOutcome Map(IEnumerable<CoreFaresFlightOption> options, CoreFaresMappingContext context)
        {
            var results = new List<SearchResult>();
            var skipped = new List<string>();
            bool directOnly = context.Request.MaxStops == CoreFaresConstants.DirectOnlyMaxStops;

            foreach (var option in options)
            {
                var result = MapOption(option, context, out var reason);
                if (result == null)
                {
                    skipped.Add($"{option.FlightOptionId}: {reason}");
                }
                else if (directOnly && result.Flights.Any(group => group.Length > 1))
                {
                    skipped.Add($"{option.FlightOptionId}: has a connection and the search asked for direct flights only");
                }
                else
                {
                    results.Add(result);
                }
            }

            return new CoreFaresMappingOutcome(CheapestPerFlights(results, skipped), skipped);
        }

        /// <summary>
        /// One fare per flight (owner rule): options with the same flights keep only the lowest total (the first listed on a
        /// tie); the other fare families are loaded through FareOffers. The dropped options are recorded in <paramref name="skipped"/>.
        /// </summary>
        internal static List<SearchResult> CheapestPerFlights(List<SearchResult> results, List<string> skipped)
        {
            var kept = new List<SearchResult>(results.Count);
            var keptByFlights = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var result in results)
            {
                string flights = FlightsKey(result);
                if (!keptByFlights.TryGetValue(flights, out int index))
                {
                    keptByFlights.Add(flights, kept.Count);
                    kept.Add(result);
                    continue;
                }

                var dropped = result;
                if (result.TotalFare < kept[index].TotalFare)
                {
                    dropped = kept[index];
                    kept[index] = result;
                }

                skipped.Add($"{dropped.SolutionId}: same flights as option {kept[index].SolutionId} at a lower or equal fare");
            }

            return kept;
        }

        /// <summary>Every segment's marketing carrier, flight number and departure, in journey order.</summary>
        private static string FlightsKey(SearchResult result) => string.Join('+', result.Flights
            .SelectMany(group => group)
            .Select(f => $"{f.Airline}{f.FlightNumber}@{f.DepartureTime.ToString("yyyy-MM-ddTHH:mm", CultureInfo.InvariantCulture)}"));

        private static SearchResult? MapOption(CoreFaresFlightOption option, CoreFaresMappingContext context, out string reason)
        {
            var segments = option.Segments?.Where(s => s != null).ToList();
            if (segments is not { Count: > 0 })
            {
                reason = "no segments";
                return null;
            }

            if (string.IsNullOrWhiteSpace(option.SearchIdentifier))
            {
                reason = "no searchIdentifier";
                return null;
            }

            var fare = option.Fares?.FirstOrDefault(f => f != null);
            string? supplierCurrency = string.IsNullOrWhiteSpace(fare?.BranchCurrency) ? context.FallbackSupplierCurrency : fare!.BranchCurrency;
            if (fare == null || string.IsNullOrWhiteSpace(supplierCurrency))
            {
                reason = "no fare or no supplier currency";
                return null;
            }

            var breakdown = BuildFareBreakdown(fare, context.Request);
            double baseFare = breakdown.Sum(f => f.SupBaseFare);
            double totalFare = breakdown.Sum(f => f.SupplierFare);
            if (breakdown.Count == 0 || Math.Abs((decimal)totalFare - option.TotalFare) > TotalTolerance)
            {
                reason = $"fare rows ({totalFare.ToString(CultureInfo.InvariantCulture)}) do not add up to totalFare ({option.TotalFare.ToString(CultureInfo.InvariantCulture)})";
                return null;
            }

            var groups = SplitIntoGroups(segments, context.Request, context.ResolveAirport);
            if (groups == null)
            {
                reason = "its segments could not be matched to the requested multi-city legs";
                return null;
            }

            var positions = SegmentPositions(segments);
            var flights = new FlightInfo[groups.Count][];
            for (int g = 0; g < groups.Count; g++)
            {
                flights[g] = BuildGroup(groups[g], g, option.Baggage, context.ResolveAirport, positions);
            }

            string airline = FirstNonEmpty(option.ValidatingCarrier, segments[0].MarketingAirline, segments[0].OperatingAirline);
            double tax = totalFare - baseFare;
            reason = string.Empty;
            return new SearchResult
            {
                Request = context.Request,
                FlightGuId = Guid.NewGuid().ToString(),
                ResultBookingSource = BookingSource.CoreFares,
                SourceName = BookingSource.CoreFares.ToString(),
                JourneySellKey = new CoreFaresJourneyKey(option.SearchIdentifier!, option.FlightOptionId, context.CorrelationId).Format(),
                SolutionKey = option.SearchIdentifier,
                SolutionId = option.FlightOptionId.ToString(CultureInfo.InvariantCulture),
                Flights = flights,
                Airline = airline,
                ValidatingAirline = airline,
                IsLCC = option.IsLcc == true,
                // Its fare families are loaded on demand through FareOffers (CoreFares BrandedFare).
                IsBrandedFare = option.BrandedFare == true,
                // Search carries no refund flag (only Fare Rules does), so the fare is not presented as refundable.
                NonRefundable = true,
                EticketEligible = true,
                FareType = CoreFaresConstants.DefaultFareType,
                FareRules = new List<FareRule>(),
                FareBreakdown = breakdown.ToArray(),
                BaseFare = baseFare,
                Tax = tax,
                TotalFare = totalFare,
                Currency = context.AgentCurrency,
                Price = new PriceAccounts
                {
                    AccPriceType = PriceType.PublishedFare,
                    // RAW supplier-currency amounts; the central pricer sets the real rate and converts.
                    RateOfExchange = 1m,
                    Currency = context.AgentCurrency,
                    SupplierCurrency = supplierCurrency,
                    SupplierPrice = (decimal)totalFare,
                    BaseFare = (decimal)baseFare,
                    Tax = (decimal)tax,
                    PublishedFare = (decimal)baseFare,
                    SupBaseFare = (decimal)baseFare,
                    SupBaseTax = (decimal)tax,
                    TaxBreakups = new List<TaxBreakup>()
                }
            };
        }

        /// <summary>One row per passenger type searched; GST is folded into tax (it is part of totalFare).</summary>
        internal static List<Fare> BuildFareBreakdown(CoreFaresCalculatedFare fare, SearchRequest request)
        {
            var rows = new List<Fare>();
            AddRow(rows, PassengerType.Adult, Count(fare.AdtCount, request.AdultCount), fare.SingleAdtBaseFare, fare.SingleAdtTax + fare.SingleAdtGst);
            AddRow(rows, PassengerType.Child, Count(fare.ChdCount, request.ChildCount), fare.SingleChdBaseFare, fare.SingleChdTax + fare.SingleChdGst);
            AddRow(rows, PassengerType.Infant, Count(fare.InfCount, request.InfantCount), fare.SingleInfBaseFare, fare.SingleInfTax + fare.SingleInfGst);
            return rows;
        }

        private static int Count(int supplierCount, int requestCount) => supplierCount > 0 ? supplierCount : Math.Max(0, requestCount);

        private static void AddRow(List<Fare> rows, PassengerType type, int count, decimal singleBase, decimal singleTax)
        {
            if (count <= 0)
            {
                return;
            }

            double rowBase = (double)(singleBase * count);
            double rowTax = (double)(singleTax * count);
            double rowTotal = (double)((singleBase + singleTax) * count);
            rows.Add(new Fare
            {
                PassengerType = type,
                PassengerCount = count,
                BaseFare = rowBase,
                TotalFare = rowTotal,
                SupplierFare = rowTotal,
                SupplierTax = rowTax,
                SupBaseFare = rowBase,
                SupBaseTax = rowTax,
                FareType = CoreFaresConstants.DefaultFareType
            });
        }

        /// <summary>
        /// Flight groups (the outer dimension of <c>SearchResult.Flights</c>). Multi-city: one group per requested OD,
        /// closed when a segment lands at that OD's destination (same airport or same city); <c>isReturn</c> is not used,
        /// as CoreFares does not mark multi-city legs with it (design doc §6a). Null when the legs cannot be matched.
        /// Otherwise outbound (isReturn=false) and return.
        /// </summary>
        internal static List<List<CoreFaresSegment>>? SplitIntoGroups(List<CoreFaresSegment> segments, SearchRequest request, Func<string?, Airport> resolveAirport)
        {
            var ods = request.Segments?.Where(s => s != null).ToArray() ?? Array.Empty<FlightSegment>();
            bool multiCity = ods.Length > 1
                && CoreFaresSearchRequestMapper.ResolveTravelType(request.Type, ods) == CoreFaresConstants.TravelTypeMultiCity;
            if (!multiCity)
            {
                return segments.GroupBy(s => s.IsReturn).OrderBy(g => g.Key).Select(g => g.ToList()).ToList();
            }

            var groups = SplitByRequestedDestinations(segments, ods, resolveAirport);
            return groups.Count == ods.Length ? groups : null;
        }

        private static List<List<CoreFaresSegment>> SplitByRequestedDestinations(List<CoreFaresSegment> segments, FlightSegment[] ods, Func<string?, Airport> resolveAirport)
        {
            var groups = new List<List<CoreFaresSegment>>();
            int next = 0;
            foreach (var od in ods)
            {
                var current = new List<CoreFaresSegment>();
                while (next < segments.Count)
                {
                    var segment = segments[next++];
                    current.Add(segment);
                    if (SamePlace(segment.Destination, od?.Destination, resolveAirport))
                    {
                        break;
                    }
                }

                if (current.Count > 0)
                {
                    groups.Add(current);
                }
            }

            // Segments past the last requested destination stay visible on the last journey.
            if (next < segments.Count && groups.Count > 0)
            {
                groups[^1].AddRange(segments.Skip(next));
            }

            return groups;
        }

        /// <summary>
        /// Each segment's 1-based position in CoreFares' segment list: its <c>FareInfoKey</c>. Validate's ancillary
        /// <c>segmentIndex</c> counts in the same list, and the UI matches baggage rows to segments on <c>FareInfoKey</c>.
        /// </summary>
        private static Dictionary<CoreFaresSegment, int> SegmentPositions(List<CoreFaresSegment> segments)
        {
            var positions = new Dictionary<CoreFaresSegment, int>(ReferenceEqualityComparer.Instance);
            for (int i = 0; i < segments.Count; i++)
            {
                positions[segments[i]] = i + 1;
            }

            return positions;
        }

        private static FlightInfo[] BuildGroup(List<CoreFaresSegment> group, int groupIndex, List<CoreFaresBaggage>? baggage, Func<string?, Airport> resolveAirport,
            IReadOnlyDictionary<CoreFaresSegment, int> positions)
        {
            string journeyPair = Code(group[0].Origin) + Code(group[^1].Destination);
            var flights = new FlightInfo[group.Count];
            for (int i = 0; i < group.Count; i++)
            {
                var segment = group[i];
                var allowance = FindAdultBaggage(baggage, Code(segment.Origin) + Code(segment.Destination), journeyPair);
                var duration = ParseMinutes(segment.JourneyDuration);
                string marketing = Code(segment.MarketingAirline);
                flights[i] = new FlightInfo
                {
                    Group = groupIndex,
                    SegmentId = i,
                    FareInfoKey = positions[segment].ToString(CultureInfo.InvariantCulture),
                    Airline = marketing,
                    OperatingCarrier = FirstNonEmpty(segment.OperatingAirline, marketing),
                    FlightNumber = StripCarrierPrefix(segment.FlightNumber, marketing),
                    Origin = resolveAirport(segment.Origin),
                    Destination = resolveAirport(segment.Destination),
                    DepartureTime = segment.DepartureDateTime ?? default,
                    ArrivalTime = segment.ArrivalDateTime ?? default,
                    Duration = duration,
                    AccumulatedDuration = duration,
                    BookingClass = segment.BookingClass ?? string.Empty,
                    CabinClass = segment.CabinClass ?? string.Empty,
                    DepTerminal = segment.DepartureTerminal ?? string.Empty,
                    ArrTerminal = segment.ArrivalTerminal ?? string.Empty,
                    Craft = segment.EquipmentType?.Trim() ?? string.Empty,
                    DefaultBaggage = Trimmed(allowance?.BaggageInfo),
                    BaggageWeight = Trimmed(allowance?.BaggageInfo),
                    CarryOnBaggage = CabinBaggage(allowance),
                    Stops = group.Count - 1,
                    StopOver = i < group.Count - 1,
                    ETicketEligible = true,
                    FlightStatus = FlightStatus.Confirmed
                };
                flights[i].Inclusions = CoreFaresInclusions.Build(null, flights[i].DefaultBaggage, flights[i].CarryOnBaggage); // display only
            }

            return flights;
        }

        /// <summary>Adult allowance for the leg's city pair, else for the journey pair, else the first adult entry.</summary>
        /// <summary>The supplier's cabin allowance as shown ("1PC", "7 KG", "SB" as Standard Baggage), or the airline-policy text when CoreFares sends none.</summary>
        internal static string CabinBaggage(CoreFaresBaggage? allowance) =>
            CabinBaggageText(allowance?.CabinBaggageInfo) ?? CoreFaresConstants.AirlinePolicyCabinBaggage;

        /// <summary>A CoreFares cabin value as shown: "SB" (any case) is Standard Baggage, empty is none (null), anything else verbatim.</summary>
        internal static string? CabinBaggageText(string? cabinBaggageInfo)
        {
            var cabin = Trimmed(cabinBaggageInfo);
            return string.Equals(cabin, CoreFaresConstants.StandardCabinBaggageCode, StringComparison.OrdinalIgnoreCase)
                ? CoreFaresConstants.StandardCabinBaggage
                : cabin;
        }

        internal static CoreFaresBaggage? FindAdultBaggage(List<CoreFaresBaggage>? baggage, string segmentPair, string journeyPair)
        {
            var adult = baggage?
                .Where(b => b != null && string.Equals(b.PaxType, CoreFaresConstants.PaxTypeAdult, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (adult is not { Count: > 0 })
            {
                return null;
            }

            return adult.FirstOrDefault(b => SameCode(PairOf(b), segmentPair))
                ?? adult.FirstOrDefault(b => SameCode(PairOf(b), journeyPair))
                ?? adult[0];
        }

        internal static string PairOf(CoreFaresBaggage b) =>
            string.IsNullOrWhiteSpace(b.CityPair) ? Code(b.Origin) + Code(b.Destination) : b.CityPair!.Replace("-", string.Empty);

        internal static string StripCarrierPrefix(string? flightNumber, string carrier)
        {
            string number = (flightNumber ?? string.Empty).Replace(" ", string.Empty).Trim();
            return carrier.Length > 0 && number.Length > carrier.Length && number.StartsWith(carrier, StringComparison.OrdinalIgnoreCase)
                ? number[carrier.Length..]
                : number;
        }

        private static TimeSpan ParseMinutes(string? minutes) =>
            int.TryParse(minutes, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) && value > 0
                ? TimeSpan.FromMinutes(value)
                : TimeSpan.Zero;

        internal static string? Trimmed(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

        private static string FirstNonEmpty(params string?[] values) =>
            values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim().ToUpperInvariant() ?? string.Empty;

        private static string Code(string? code) => (code ?? string.Empty).Trim().ToUpperInvariant();

        /// <summary>
        /// The airport a segment lands at is the requested place: the same code, or the same city (BOM searched, NMI landed;
        /// a city code such as LON searched, LHR landed). Unknown airports resolve to their own code.
        /// </summary>
        private static bool SamePlace(string? landed, string? requested, Func<string?, Airport> resolveAirport)
        {
            string landedCode = Code(landed);
            string requestedCode = Code(requested);
            if (landedCode.Length == 0 || requestedCode.Length == 0)
            {
                return false;
            }

            if (landedCode == requestedCode)
            {
                return true;
            }

            string landedCity = CityOf(landedCode, resolveAirport);
            return landedCity == requestedCode || landedCity == CityOf(requestedCode, resolveAirport);
        }

        private static bool SameCode(string? left, string? right) =>
            string.Equals(Code(left), Code(right), StringComparison.Ordinal);

        private static string CityOf(string code, Func<string?, Airport> resolveAirport) =>
            Code(resolveAirport(code)?.CityCode) is { Length: > 0 } city ? city : code;
    }
}
