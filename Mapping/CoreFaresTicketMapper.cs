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

        public static CoreFaresTicketMapping Map(FlightItinerary itinerary, CoreFaresBooking booking)
        {
            var ours = itinerary.Passenger ?? Array.Empty<FlightPassenger>();
            var theirs = (booking.FlightPassengerList ?? new List<CoreFaresBookedPassenger>()).Where(p => p != null).ToList();
            var matches = MatchByName(ours, theirs);
            MatchByPosition(ours, theirs, matches);

            var tickets = ours.Select((passenger, index) => ToTicket(itinerary, passenger,
                matches.TryGetValue(index, out var match) ? TicketNumberOf(match) : null, booking.ReferenceNumber)).ToArray();
            return new CoreFaresTicketMapping(tickets, tickets.Count(t => string.IsNullOrWhiteSpace(t.TicketNumber)));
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

        private static Ticket ToTicket(FlightItinerary itinerary, FlightPassenger passenger, string? ticketNumber, string? reference) => new()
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
            TicketNumber = ticketNumber ?? string.Empty,
            ValidatingAriline = itinerary.ValidatingAirlineCode,
            TicketAdvisory = reference?.Trim() ?? string.Empty
        };

        private static string? TicketNumberOf(CoreFaresBookedPassenger passenger) =>
            passenger.Tickets?.Select(t => t?.TicketNumber?.Trim()).FirstOrDefault(n => !string.IsNullOrEmpty(n));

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
