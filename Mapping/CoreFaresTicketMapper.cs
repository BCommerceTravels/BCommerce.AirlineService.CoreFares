using BCommerce.AirlineService.CoreFares.Models;
using BCommerce.Shared;
using BCommerce.Shared.Models;

namespace BCommerce.AirlineService.CoreFares.Mapping
{
    /// <summary>The tickets of a Ticketed booking, one per itinerary passenger, and how many passengers got no ticket number.</summary>
    internal sealed record CoreFaresTicketMapping(Ticket[] Tickets, int WithoutNumber);

    /// <summary>
    /// Maps a Ticketed CoreFares booking onto our passengers (design doc §7g): the number comes from the CoreFares passenger
    /// with the same first + last name (letters only, case-insensitive) and pax type, else the passenger at the same position
    /// among that pax type when both sides have the same count of it. A passenger with no match keeps an empty number and is
    /// counted: the caller never saves a ticket without its number.
    /// </summary>
    internal static class CoreFaresTicketMapper
    {
        internal const string TicketedStatus = "Ticketed";
        internal const string ConjunctionSeparator = "/";

        public static CoreFaresTicketMapping Map(FlightItinerary itinerary, CoreFaresBooking booking)
        {
            var ours = itinerary.Passenger ?? Array.Empty<FlightPassenger>();
            var matches = MatchPassengers(ours, booking);

            var baggage = booking.Flight?.AirBaggageDetails;
            var tickets = ours.Select((passenger, index) => ToTicket(itinerary, passenger,
                matches.TryGetValue(index, out var match) ? TicketNumbersOf(match) : Array.Empty<string>(), booking.ReferenceNumber, baggage)).ToArray();
            ApplyCabinBaggage(itinerary, ours, baggage);
            ApplyPaidBaggage(itinerary, ours, matches);
            return new CoreFaresTicketMapping(tickets, tickets.Count(t => string.IsNullOrWhiteSpace(t.TicketNumber)));
        }

        /// <summary>Each of our passengers (by index) and the CoreFares passenger it is: same name + pax type, else same position among that pax type.</summary>
        private static Dictionary<int, CoreFaresBookedPassenger> MatchPassengers(FlightPassenger[] ours, CoreFaresBooking booking)
        {
            var theirs = (booking.FlightPassengerList ?? new List<CoreFaresBookedPassenger>()).Where(p => p != null).ToList();
            var matches = MatchByName(ours, theirs);
            MatchByPosition(ours, theirs, matches);
            return matches;
        }

        /// <summary>
        /// Each passenger's paid baggage (the e-ticket's "Paid" column reads <c>BaggageCode</c>, one entry per segment, comma-separated)
        /// takes what GetBooking booked for it (owner 2026-12-17): <c>extraBaggage</c> entry k on segment k when CoreFares gives one per
        /// segment, a journey's entry on each of its segments when it gives one per journey; quantity 0 = none on that flight; an empty
        /// list = none booked. No <c>extraBaggage</c> field, an unmatched passenger or any other entry count keeps the passenger page's
        /// value. Never priced from here: the amount was priced and charged before Book.
        /// </summary>
        private static void ApplyPaidBaggage(FlightItinerary itinerary, FlightPassenger[] ours, Dictionary<int, CoreFaresBookedPassenger> matches)
        {
            var segments = SegmentsOf(itinerary);
            if (segments.Count == 0)
            {
                return;
            }

            for (int index = 0; index < ours.Length; index++)
            {
                if (ours[index] != null && matches.TryGetValue(index, out var theirs) && PaidPerSegment(theirs.ExtraBaggage, segments) is { } paid)
                {
                    ours[index].BaggageCode = string.Join(",", paid);
                }
            }
        }

        /// <summary>The paid bag of each segment, or null when the entries can't be placed on the segments (the passenger page's value then stays).</summary>
        internal static IReadOnlyList<string>? PaidPerSegment(List<CoreFaresExtraBaggage>? extras, IReadOnlyList<FlightInfo> segments)
        {
            if (extras == null)
            {
                return null;
            }

            if (extras.Count == 0)
            {
                return segments.Select(_ => string.Empty).ToList();
            }

            if (extras.Count == segments.Count)
            {
                return extras.Select(PaidText).ToList();
            }

            var journeys = segments.Select(s => s.Group).Distinct().ToList();
            return extras.Count == journeys.Count
                ? segments.Select(s => PaidText(extras[journeys.IndexOf(s.Group)])).ToList()
                : null;
        }

        /// <summary>"5 KG" for quantity 5 in KG; empty for no entry or a zero quantity (the e-ticket shows "Nil Baggage").</summary>
        private static string PaidText(CoreFaresExtraBaggage? extra) =>
            extra?.Quantity is decimal quantity && quantity > 0
                ? $"{quantity.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)} {extra.BaggageUnit?.Trim().ToUpperInvariant()}".TrimEnd()
                : string.Empty;

        /// <summary>
        /// The baggage CoreFares booked, for a held (or still-confirming) booking (owner 2026-12-17): every passenger's fare rows
        /// (<see cref="PtcDetailsOf"/>) from the same GetBooking answer, and each passenger's hand and paid baggage set as at
        /// ticketing (<see cref="ApplyCabinBaggage"/>, <see cref="ApplyPaidBaggage"/>). Queue Ticket saves no rows of its own, so these are what the e-ticket shows later.
        /// </summary>
        internal static List<SegmentPTCDetail> BookedBaggageRows(FlightItinerary itinerary, CoreFaresBooking booking)
        {
            var ours = (itinerary.Passenger ?? Array.Empty<FlightPassenger>()).Where(p => p != null).ToArray();
            var baggage = booking.Flight?.AirBaggageDetails;
            ApplyCabinBaggage(itinerary, ours, baggage);
            ApplyPaidBaggage(itinerary, ours, MatchPassengers(ours, booking));
            return ours.SelectMany(passenger => PtcDetailsOf(itinerary, passenger, baggage)).ToList();
        }

        private static Dictionary<int, CoreFaresBookedPassenger> MatchByName(FlightPassenger[] ours, List<CoreFaresBookedPassenger> theirs)
        {
            var matches = new Dictionary<int, CoreFaresBookedPassenger>();
            for (int index = 0; index < ours.Length; index++)
            {
                var passenger = ours[index];
                var match = theirs.FirstOrDefault(t => !matches.ContainsValue(t)
                    && string.Equals(t.PaxType?.Trim(), PaxType(passenger), StringComparison.OrdinalIgnoreCase)
                    && NameKey(t.FirstName, t.LastName) is { Length: > 0 } key
                    && key == NameKey(passenger.FirstName, passenger.LastName));
                if (match != null)
                {
                    matches[index] = match;
                }
            }

            return matches;
        }

        /// <summary>Passengers no name matched: the k-th of a pax type takes CoreFares' k-th of it, only when both sides have the same count.</summary>
        private static void MatchByPosition(FlightPassenger[] ours, List<CoreFaresBookedPassenger> theirs, Dictionary<int, CoreFaresBookedPassenger> matches)
        {
            foreach (var type in ours.Select(PaxType).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var ourIndexes = Enumerable.Range(0, ours.Length).Where(i => string.Equals(PaxType(ours[i]), type, StringComparison.OrdinalIgnoreCase)).ToList();
                var theirOfType = theirs.Where(t => string.Equals(t.PaxType?.Trim(), type, StringComparison.OrdinalIgnoreCase)).ToList();
                if (ourIndexes.Count != theirOfType.Count)
                {
                    continue;
                }

                for (int k = 0; k < ourIndexes.Count; k++)
                {
                    if (!matches.ContainsKey(ourIndexes[k]) && !matches.ContainsValue(theirOfType[k]))
                    {
                        matches[ourIndexes[k]] = theirOfType[k];
                    }
                }
            }
        }

        /// <summary>
        /// The passenger's ticket: the first number is <c>TicketNumber</c>; further numbers (conjunction tickets, e.g. a long
        /// multi-city journey) go to <c>ConjunctionNumber</c> joined with <see cref="ConjunctionSeparator"/>, so none is lost.
        /// </summary>
        private static Ticket ToTicket(FlightItinerary itinerary, FlightPassenger passenger, IReadOnlyList<string> ticketNumbers, string? reference,
            List<CoreFaresBaggage>? baggage) => new()
        {
            CreatedBy = itinerary.CreatedBy,
            CreatedOn = DateTime.Now,
            IssueDate = DateTime.Now,
            ETicket = true,
            FlightId = itinerary.FlightId,
            PaxId = passenger.PaxId,
            PaxFirstName = passenger.FirstName,
            PaxLastName = passenger.LastName,
            PaxType = passenger.Type,
            Price = passenger.Price,
            Status = TicketedStatus,
            TicketNumber = ticketNumbers.FirstOrDefault() ?? string.Empty,
            ConjunctionNumber = string.Join(ConjunctionSeparator, ticketNumbers.Skip(1)),
            ValidatingAriline = itinerary.ValidatingAirlineCode,
            TicketAdvisory = reference?.Trim() ?? string.Empty,
            PtcDetail = PtcDetailsOf(itinerary, passenger, baggage)
        };

        /// <summary>
        /// The passenger's fare row per flight (SegmentPTCDetail): never null, as the Airline API's booking save adds every ticket's
        /// rows (a null list made it throw, so a Ticketed booking was not saved). One row per segment, keyed like the API attaches
        /// them (segment id + origin + destination airport). The baggage is GetBooking's only (what CoreFares booked), never
        /// search's: no checked bag booked for that flight and pax type leaves it empty (the e-ticket then shows "Airline Policy"),
        /// no hand bag shows "As Per Airline Policy", and "SB" shows Standard Baggage.
        /// CoreFares gives no fare basis, so it stays empty; no FlightKey either (FlightInfo computes it and throws without a
        /// flight number).
        /// </summary>
        internal static List<SegmentPTCDetail> PtcDetailsOf(FlightItinerary itinerary, FlightPassenger passenger, List<CoreFaresBaggage>? baggage)
        {
            var segments = SegmentsOf(itinerary);
            return segments.Select(segment =>
            {
                var booked = BookedBaggage(baggage, PaxType(passenger), segment, segments);
                return new SegmentPTCDetail
                {
                    SegmentId = segment.SegmentId,
                    PaxType = PaxType(passenger),
                    FareBasis = string.Empty,
                    NVA = segment.Origin?.AirportCode ?? string.Empty,
                    NVB = segment.Destination?.AirportCode ?? string.Empty,
                    Baggage = CoreFaresSearchResultMapper.Trimmed(booked?.BaggageInfo) ?? string.Empty,
                    CarryOnBaggage = CoreFaresSearchResultMapper.CabinBaggage(booked)
                };
            }).ToList();
        }

        /// <summary>
        /// Each passenger's hand baggage (the e-ticket reads <c>CabinBaggage</c>, one entry per segment, comma-separated) takes
        /// what GetBooking booked; on a flight GetBooking names none for, the passenger page's entry is kept (owner 2026-12-16).
        /// GetBooking naming none at all leaves the passenger page's value exactly as it was.
        /// </summary>
        private static void ApplyCabinBaggage(FlightItinerary itinerary, FlightPassenger[] passengers, List<CoreFaresBaggage>? baggage)
        {
            var segments = SegmentsOf(itinerary);
            if (segments.Count == 0)
            {
                return;
            }

            foreach (var passenger in passengers.Where(p => p != null))
            {
                var booked = segments.Select(segment =>
                    CoreFaresSearchResultMapper.CabinBaggageText(BookedBaggage(baggage, PaxType(passenger), segment, segments)?.CabinBaggageInfo)).ToList();
                if (booked.All(cabin => cabin == null))
                {
                    continue;
                }

                var entered = passenger.CabinBaggage?.Split(',') ?? Array.Empty<string>();
                passenger.CabinBaggage = string.Join(",", booked.Select((cabin, index) => cabin ?? (index < entered.Length ? entered[index] : string.Empty)));
            }
        }

        private static List<FlightInfo> SegmentsOf(FlightItinerary itinerary) =>
            (itinerary.Segments ?? Array.Empty<FlightInfo>()).Where(segment => segment != null).ToList();

        /// <summary>
        /// GetBooking's baggage row for this pax type (CHD and CNN are the same) on this flight: the segment's city pair, else
        /// its journey's (first origin to last destination of the same group), as CoreFares states it either way.
        /// </summary>
        internal static CoreFaresBaggage? BookedBaggage(List<CoreFaresBaggage>? baggage, string paxType, FlightInfo segment, IReadOnlyList<FlightInfo> segments)
        {
            var rows = baggage?.Where(b => b != null && SamePaxType(b.PaxType, paxType)).ToList();
            if (rows is not { Count: > 0 })
            {
                return null;
            }

            var journey = segments.Where(s => s.Group == segment.Group).ToList();
            string segmentPair = Code(segment.Origin?.AirportCode) + Code(segment.Destination?.AirportCode);
            string journeyPair = Code(journey[0].Origin?.AirportCode) + Code(journey[^1].Destination?.AirportCode);
            return rows.FirstOrDefault(b => Code(CoreFaresSearchResultMapper.PairOf(b)) == segmentPair)
                ?? rows.FirstOrDefault(b => Code(CoreFaresSearchResultMapper.PairOf(b)) == journeyPair);
        }

        private static bool SamePaxType(string? theirs, string ours)
        {
            string code = Code(theirs) == "CNN" ? "CHD" : Code(theirs);
            return code == Code(ours);
        }

        private static string Code(string? value) => (value ?? string.Empty).Trim().ToUpperInvariant();

        /// <summary>The passenger's distinct ticket numbers, in CoreFares' order.</summary>
        private static string[] TicketNumbersOf(CoreFaresBookedPassenger passenger) =>
            passenger.Tickets?.Select(t => t?.TicketNumber?.Trim()).Where(n => !string.IsNullOrEmpty(n)).Select(n => n!).Distinct(StringComparer.Ordinal).ToArray()
            ?? Array.Empty<string>();

        private static string PaxType(FlightPassenger passenger) => CoreFaresPassengerMapper.PaxTypeOf(passenger.Type);

        /// <summary>First + last name, letters only, upper case: "Arun  Kumar" and "ARUN KUMAR" match; empty when there are no letters.</summary>
        internal static string NameKey(string? firstName, string? lastName)
        {
            string first = Letters(firstName);
            string last = Letters(lastName);
            return first.Length + last.Length == 0 ? string.Empty : $"{first}|{last}";
        }

        private static string Letters(string? value) =>
            new((value ?? string.Empty).Where(char.IsLetter).Select(char.ToUpperInvariant).ToArray());
    }
}
